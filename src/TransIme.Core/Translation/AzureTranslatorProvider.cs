using System.Net;
using System.Text;
using System.Text.Json;
using TransIme.Core.Config;
using TransIme.Core.Security;

namespace TransIme.Core.Translation;

/// <summary>
/// Cloud translation adapter for Azure AI Translator REST API v3.0.
/// Endpoint: POST {AzureEndpoint}/translate?api-version=3.0&amp;from=...&amp;to=...
/// Headers: Ocp-Apim-Subscription-Key (+ Ocp-Apim-Subscription-Region when configured).
/// </summary>
public sealed class AzureTranslatorProvider : ITranslationProvider, IDisposable
{
    private readonly Func<AppSettings> _settingsAccessor;
    private readonly DpapiSecretStore _secretStore;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;

    public string ProviderName => "Azure Translator API v3";

    public AzureTranslatorProvider(
        Func<AppSettings> settingsAccessor,
        DpapiSecretStore secretStore,
        HttpClient? httpClient = null)
    {
        _settingsAccessor = settingsAccessor;
        _secretStore = secretStore;
        _ownsHttpClient = httpClient == null;
        _httpClient = httpClient ?? new HttpClient();
    }

    public async Task<TranslationResult> TranslateAsync(
        TranslationRequest request,
        CancellationToken cancellationToken)
    {
        var settings = _settingsAccessor();
        string? apiKey = _secretStore.LoadApiKey(DpapiSecretStore.ChannelAzure);
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return new TranslationResult(
                request.RequestId,
                Success: false,
                TranslatedText: string.Empty,
                ErrorMessage: "未配置 Azure 翻译 API Key（请在控制台「云端 API 配置」中保存密钥，草稿已保留）");
        }

        string baseEndpoint = string.IsNullOrWhiteSpace(settings.AzureEndpoint)
            ? "https://api.cognitive.microsofttranslator.com"
            : settings.AzureEndpoint.Trim().TrimEnd('/');

        string targetLang = string.IsNullOrWhiteSpace(settings.TargetLanguage) ? "en" : settings.TargetLanguage.Trim().ToLowerInvariant();
        string query = request.Direction == TranslationDirection.EnToZh
            ? "api-version=3.0&to=zh-Hans"
            : $"api-version=3.0&from=zh-Hans&to={Uri.EscapeDataString(targetLang)}";

        string url = baseEndpoint.Contains("/translate", StringComparison.OrdinalIgnoreCase)
            ? (baseEndpoint.Contains('?') ? $"{baseEndpoint}&{query}" : $"{baseEndpoint}?{query}")
            : $"{baseEndpoint}/translate?{query}";

        int timeoutSec = Math.Clamp(settings.TimeoutSeconds, 3, 60);
        int maxRetries = Math.Clamp(settings.MaxRetries, 0, 3);

        string payloadJson = JsonSerializer.Serialize(new[] { new { Text = request.SourceText } });
        string lastError = "未知网络错误";

        for (int attempt = 0; attempt <= maxRetries; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSec));

            using var httpReq = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(payloadJson, Encoding.UTF8, "application/json")
            };
            httpReq.Headers.Add("Ocp-Apim-Subscription-Key", apiKey);

            string region = settings.AzureRegion?.Trim() ?? string.Empty;
            if (!string.IsNullOrEmpty(region))
            {
                httpReq.Headers.Add("Ocp-Apim-Subscription-Region", region);
            }

            try
            {
                using var resp = await _httpClient.SendAsync(httpReq, timeoutCts.Token);
                string body = await resp.Content.ReadAsStringAsync(timeoutCts.Token);

                if (resp.IsSuccessStatusCode)
                {
                    string? translated = ExtractAzureTranslation(body);
                    if (!string.IsNullOrWhiteSpace(translated))
                    {
                        return new TranslationResult(request.RequestId, true, translated.Trim());
                    }

                    return new TranslationResult(
                        request.RequestId,
                        false,
                        string.Empty,
                        "Azure 翻译返回内容为空，请重试（草稿已保留）");
                }

                if (resp.StatusCode == HttpStatusCode.Unauthorized || resp.StatusCode == HttpStatusCode.Forbidden)
                {
                    return new TranslationResult(
                        request.RequestId,
                        false,
                        string.Empty,
                        $"Azure 认证失败 (HTTP {(int)resp.StatusCode})，请检查 Key 与区域 (Region) 是否与 Azure 门户一致（草稿已保留）");
                }

                if (resp.StatusCode == (HttpStatusCode)429)
                {
                    lastError = "Azure 翻译触发限流 (HTTP 429)，请稍后重试（草稿已保留）";
                    if (attempt < maxRetries)
                    {
                        TimeSpan delay = GetRetryAfterDelay(resp, TimeSpan.FromMilliseconds(500 * (attempt + 1)));
                        await Task.Delay(delay, cancellationToken);
                        continue;
                    }
                    return new TranslationResult(request.RequestId, false, string.Empty, lastError);
                }

                lastError = $"Azure 翻译接口异常 (HTTP {(int)resp.StatusCode})，请检查终结点与区域配置（草稿已保留）";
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
                lastError = $"Azure 翻译请求超时 ({timeoutSec}s)，请按 Enter 重试（草稿已保留）";
            }
            catch (JsonException)
            {
                return new TranslationResult(
                    request.RequestId,
                    false,
                    string.Empty,
                    "Azure 返回格式异常（非有效 JSON），请检查终结点或网络代理（草稿已保留）");
            }
            catch (HttpRequestException)
            {
                lastError = "无法连接到 Azure 翻译服务，请检查网络或终结点地址（草稿已保留）";
                if (attempt < maxRetries)
                {
                    await Task.Delay(300, cancellationToken);
                    continue;
                }
            }
        }

        return new TranslationResult(request.RequestId, false, string.Empty, lastError);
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

    private static string? ExtractAzureTranslation(string responseJson)
    {
        using var doc = JsonDocument.Parse(responseJson);
        if (doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() > 0)
        {
            var first = doc.RootElement[0];
            if (first.TryGetProperty("translations", out var translations) &&
                translations.ValueKind == JsonValueKind.Array &&
                translations.GetArrayLength() > 0 &&
                translations[0].TryGetProperty("text", out var textProp))
            {
                return textProp.GetString();
            }
        }
        return null;
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }
}
