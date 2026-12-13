using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using TransIme.Core.Config;
using TransIme.Core.Security;

namespace TransIme.Core.Translation;

/// <summary>
/// Cloud translation adapter for any OpenAI-compatible /v1/chat/completions endpoint
/// (OpenAI, DeepSeek, SiliconFlow, Qwen/DashScope, Gemini OpenAI endpoint, Ollama, etc.).
/// Enforces translation-only output, timeout, transient retry, rate-limit (429) guidance,
/// and strict cancellation propagation.
/// </summary>
public sealed class OpenAiCompatibleTranslationProvider : IStreamingTranslationProvider, IDisposable
{
    private const string SystemPromptZhToEn =
        "You are a professional Chinese-to-English translator. " +
        "Translate the user's Chinese text into natural, idiomatic English. " +
        "Preserve numbers, URLs, code snippets, and technical terms accurately. " +
        "Return ONLY the translated English text with no explanations, no quotes, and no markdown.";

    private const string SystemPromptEnToZh =
        "You are a professional English-to-Chinese translator. " +
        "Translate the user's English word, phrase, or sentence into clear, natural Simplified Chinese. " +
        "Preserve code identifiers, URLs, and numbers accurately. " +
        "Return ONLY the Simplified Chinese translation with no extra commentary or markdown.";

    private readonly Func<AppSettings> _settingsAccessor;
    private readonly DpapiSecretStore _secretStore;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;

    public string ProviderName => "OpenAI-Compatible Cloud API";

    public OpenAiCompatibleTranslationProvider(
        Func<AppSettings> settingsAccessor,
        DpapiSecretStore secretStore,
        HttpClient? httpClient = null)
    {
        _settingsAccessor = settingsAccessor;
        _secretStore = secretStore;
        _ownsHttpClient = httpClient == null;
        _httpClient = httpClient ?? new HttpClient();
    }

    public Task<TranslationResult> TranslateAsync(
        TranslationRequest request,
        CancellationToken cancellationToken)
    {
        return TranslateStreamingAsync(request, onPartialText: null, cancellationToken);
    }

    public async Task<TranslationResult> TranslateStreamingAsync(
        TranslationRequest request,
        Action<string>? onPartialText,
        CancellationToken cancellationToken)
    {
        var settings = _settingsAccessor();
        string baseUrl = settings.ApiBaseUrl.Trim().TrimEnd('/');
        string? apiKey = _secretStore.LoadApiKey(DpapiSecretStore.ChannelOpenAi);
        bool isLoopback = Uri.TryCreate(baseUrl, UriKind.Absolute, out var parsedUri) && parsedUri.IsLoopback;
        if (string.IsNullOrWhiteSpace(apiKey) && !isLoopback)
        {
            return new TranslationResult(
                request.RequestId,
                Success: false,
                TranslatedText: string.Empty,
                ErrorMessage: "未配置云端 API Key（请在控制台「云端 API 配置」中保存密钥，草稿已保留）");
        }

        string endpoint = baseUrl.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)
            ? baseUrl
            : $"{baseUrl}/chat/completions";

        int timeoutSec = Math.Clamp(settings.TimeoutSeconds, 3, 60);
        int maxRetries = Math.Clamp(settings.MaxRetries, 0, 3);
        bool useStream = onPartialText != null;

        string systemPrompt = BuildSystemPrompt(request.Direction, settings);

        var payloadObj = new
        {
            model = settings.ModelName,
            temperature = 0.2,
            stream = useStream,
            messages = new[]
            {
                new { role = "system", content = systemPrompt },
                new { role = "user", content = request.SourceText }
            }
        };
        string payloadJson = JsonSerializer.Serialize(payloadObj);

        string lastError = "未知网络错误";

        for (int attempt = 0; attempt <= maxRetries; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSec));

            using var httpReq = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new StringContent(payloadJson, Encoding.UTF8, "application/json")
            };
            if (!string.IsNullOrWhiteSpace(apiKey))
            {
                httpReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            }

            try
            {
                var completionOption = useStream
                    ? HttpCompletionOption.ResponseHeadersRead
                    : HttpCompletionOption.ResponseContentRead;
                using var resp = await _httpClient.SendAsync(httpReq, completionOption, timeoutCts.Token);

                if (resp.IsSuccessStatusCode)
                {
                    string mediaType = resp.Content.Headers.ContentType?.MediaType ?? string.Empty;
                    if (useStream && mediaType.Contains("event-stream", StringComparison.OrdinalIgnoreCase))
                    {
                        string streamed = await ReadSseStreamAsync(resp, onPartialText!, timeoutCts.Token);
                        string cleanedStream = GlossaryHelper.CleanLlmOutput(streamed);
                        if (!string.IsNullOrWhiteSpace(cleanedStream))
                        {
                            return new TranslationResult(request.RequestId, true, cleanedStream);
                        }
                        return new TranslationResult(
                            request.RequestId,
                            false,
                            string.Empty,
                            "云端返回内容为空，请重试（草稿已保留）");
                    }

                    string body = await resp.Content.ReadAsStringAsync(timeoutCts.Token);
                    string? translated = ExtractAssistantContent(body);
                    string cleaned = GlossaryHelper.CleanLlmOutput(translated ?? string.Empty);
                    if (!string.IsNullOrWhiteSpace(cleaned))
                    {
                        return new TranslationResult(request.RequestId, true, cleaned);
                    }

                    return new TranslationResult(
                        request.RequestId,
                        false,
                        string.Empty,
                        "云端返回内容为空，请重试（草稿已保留）");
                }

                if (resp.StatusCode == HttpStatusCode.Unauthorized || resp.StatusCode == HttpStatusCode.Forbidden)
                {
                    return new TranslationResult(
                        request.RequestId,
                        false,
                        string.Empty,
                        $"API 认证失败 (HTTP {(int)resp.StatusCode})，请检查本机密钥与权限（草稿已保留）");
                }

                if (resp.StatusCode == (HttpStatusCode)429)
                {
                    lastError = "云端接口触发限流 (HTTP 429)，请稍后按 Enter 重试（草稿已保留）";
                    if (attempt < maxRetries)
                    {
                        TimeSpan delay = GetRetryAfterDelay(resp, TimeSpan.FromMilliseconds(500 * (attempt + 1)));
                        await Task.Delay(delay, cancellationToken);
                        continue;
                    }
                    return new TranslationResult(request.RequestId, false, string.Empty, lastError);
                }

                lastError = $"云端接口异常 (HTTP {(int)resp.StatusCode})，请重试（草稿已保留）";
                if ((int)resp.StatusCode >= 500 && attempt < maxRetries)
                {
                    await Task.Delay(300 * (attempt + 1), cancellationToken);
                    continue;
                }

                return new TranslationResult(request.RequestId, false, string.Empty, lastError);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                lastError = $"云端请求超时 ({timeoutSec}s)，请按 Enter 重试或 Esc 返回编辑（草稿已保留）";
                if (attempt < maxRetries)
                {
                    continue;
                }
            }
            catch (JsonException)
            {
                return new TranslationResult(
                    request.RequestId,
                    false,
                    string.Empty,
                    "云端返回格式异常（非有效 JSON），请检查接口地址或网络代理（草稿已保留）");
            }
            catch (HttpRequestException)
            {
                lastError = "网络连接失败，请检查网络或接口地址（草稿已保留）";
                if (attempt < maxRetries)
                {
                    await Task.Delay(300, cancellationToken);
                    continue;
                }
            }
        }

        return new TranslationResult(request.RequestId, false, string.Empty, lastError);
    }

    private static string BuildSystemPrompt(TranslationDirection direction, AppSettings settings)
    {
        string basePrompt;
        if (direction == TranslationDirection.EnToZh)
        {
            basePrompt = SystemPromptEnToZh;
        }
        else
        {
            string targetCode = (settings.TargetLanguage ?? "en").Trim().ToLowerInvariant();
            if (targetCode == "en" || string.IsNullOrEmpty(targetCode))
            {
                basePrompt = SystemPromptZhToEn;
            }
            else
            {
                string langName = targetCode switch
                {
                    "ja" => "Japanese",
                    "ko" => "Korean",
                    "fr" => "French",
                    "de" => "German",
                    "es" => "Spanish",
                    "ru" => "Russian",
                    _ => "English"
                };
                basePrompt =
                    $"You are a professional Chinese-to-{langName} translator. " +
                    $"Translate the user's Chinese text into natural, idiomatic {langName}. " +
                    "Preserve numbers, URLs, code snippets, and technical terms accurately. " +
                    $"Return ONLY the translated {langName} text with no explanations, no quotes, and no markdown.";
            }
        }

        var sb = new StringBuilder(basePrompt);

        string toneInstruction = settings.Tone switch
        {
            TranslationTone.FormalEmail => " Use a polite, concise, professional business email tone.",
            TranslationTone.CasualChat => " Use a relaxed, natural, everyday conversational tone.",
            TranslationTone.TechnicalDocs => " Use precise, idiomatic software engineering and GitHub documentation terminology.",
            _ => string.Empty
        };
        if (!string.IsNullOrEmpty(toneInstruction))
        {
            sb.Append(toneInstruction);
        }

        var glossary = GlossaryHelper.Parse(settings.GlossaryText);
        if (glossary.Count > 0)
        {
            sb.Append(" Strictly follow this glossary for proper nouns and domain terms: ");
            sb.Append(string.Join("; ", glossary.Select(g => $"\"{g.Source}\" -> \"{g.Target}\"")));
            sb.Append('.');
        }

        return sb.ToString();
    }

    private static async Task<string> ReadSseStreamAsync(
        HttpResponseMessage resp,
        Action<string> onPartialText,
        CancellationToken cancellationToken)
    {
        var sb = new StringBuilder();
        long lastEmitTick = 0;

        await using var stream = await resp.Content.ReadAsStreamAsync(cancellationToken);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        while (!cancellationToken.IsCancellationRequested)
        {
            string? line = await reader.ReadLineAsync(cancellationToken);
            if (line == null) break;
            if (!line.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) continue;

            string data = line[5..].Trim();
            if (string.IsNullOrEmpty(data)) continue;
            if (string.Equals(data, "[DONE]", StringComparison.Ordinal)) break;

            string? delta = ExtractDeltaContent(data);
            if (string.IsNullOrEmpty(delta)) continue;

            sb.Append(delta);
            long now = Environment.TickCount64;
            if (now - lastEmitTick >= 40)
            {
                lastEmitTick = now;
                string rawSoFar = sb.ToString();
                // Suppress partial preview while inside an unclosed <think> reasoning block
                int openThink = rawSoFar.LastIndexOf("<think>", StringComparison.OrdinalIgnoreCase);
                int closeThink = rawSoFar.LastIndexOf("</think>", StringComparison.OrdinalIgnoreCase);
                if (openThink >= 0 && closeThink < openThink) continue;

                string cleaned = GlossaryHelper.CleanLlmOutput(rawSoFar);
                if (!string.IsNullOrWhiteSpace(cleaned))
                {
                    onPartialText(cleaned);
                }
            }
        }

        return sb.ToString();
    }

    private static string? ExtractDeltaContent(string chunkJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(chunkJson);
            if (doc.RootElement.TryGetProperty("choices", out var choices) &&
                choices.ValueKind == JsonValueKind.Array &&
                choices.GetArrayLength() > 0)
            {
                var first = choices[0];
                if (first.TryGetProperty("delta", out var delta) &&
                    delta.TryGetProperty("content", out var content) &&
                    content.ValueKind == JsonValueKind.String)
                {
                    return content.GetString();
                }
            }
        }
        catch { }
        return null;
    }

    private static string? ExtractAssistantContent(string responseJson)
    {
        using var doc = JsonDocument.Parse(responseJson);
        if (doc.RootElement.TryGetProperty("choices", out var choices) &&
            choices.ValueKind == JsonValueKind.Array &&
            choices.GetArrayLength() > 0)
        {
            var first = choices[0];
            if (first.TryGetProperty("message", out var msg) &&
                msg.TryGetProperty("content", out var content))
            {
                return content.GetString();
            }
        }
        return null;
    }

    private static TimeSpan GetRetryAfterDelay(HttpResponseMessage resp, TimeSpan fallback)
    {
        var retryAfter = resp.Headers.RetryAfter;
        if (retryAfter != null)
        {
            TimeSpan? candidate = retryAfter.Delta
                ?? (retryAfter.Date.HasValue ? retryAfter.Date.Value - DateTimeOffset.UtcNow : null);
            if (candidate.HasValue)
            {
                double ms = Math.Clamp(candidate.Value.TotalMilliseconds, 200, 3000);
                return TimeSpan.FromMilliseconds(ms);
            }
        }
        return fallback;
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }
}
