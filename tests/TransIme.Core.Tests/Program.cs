using System.IO.Pipes;
using System.Net;
using System.Text;
using System.Text.Json;
using TransIme.Core.Config;
using TransIme.Core.History;
using TransIme.Core.InputEngine;
using TransIme.Core.Ipc;
using TransIme.Core.Protocol;
using TransIme.Core.Security;
using TransIme.Core.Selection;
using TransIme.Core.StateMachine;
using TransIme.Core.Translation;

namespace TransIme.Core.Tests;

internal static class Program
{
    private const uint VK_TAB = 0x09;
    private const uint VK_RETURN = 0x0D;
    private const uint VK_ESCAPE = 0x1B;
    private const uint VK_SPACE = 0x20;

    private static async Task<int> Main(string[] args)
    {
        bool skipExternalAssets = args.Any(a => a.Equals("--skip-external-assets", StringComparison.OrdinalIgnoreCase));

        var tests = new (string Name, Func<Task> Run, bool RequiresExternalAssets)[]
        {
            ("1. NormalFlow_DefaultChineseCommit_AndShortcutTranslateThenSpaceCommit", TestNormalFlowAsync, false),
            ("2. Failure_PreservesChineseDraft_AndAllowsRetry", TestFailurePreservesDraftAsync, false),
            ("3. CancelDuringSlowTranslation_PreservesDraft_AndDiscardsLateResult", TestCancelDiscardsLateResultAsync, false),
            ("4. OutOfOrderResponses_OlderSlowResponseNeverOverwritesNewerPreview", TestOutOfOrderGuardAsync, false),
            ("5. ContextChange_BlocksAutoCommit_UntilUserReconfirms", TestContextChangeGuardAsync, false),
            ("6. CurrentUserAclNamedPipe_FullRoundtrip", TestNamedPipeRoundtripAsync, false),
            ("7. DpapiSecretStore_EncryptsOnDisk_AndRoundtrips", TestDpapiSecretStoreAsync, false),
            ("8. OpenAiCompatibleProvider_HandlesOk429And401", TestCloudProviderAsync, false),
            ("9. NativeLibrimeEngine_ProducesRealChineseCandidates", TestNativeLibrimeAsync, true),
            ("10. EcdictLocalDictionary_LoadsCoreCsv_AndResolvesWordsAndInflections", TestEcdictDictionaryAsync, true),
            ("11. SelectionTranslationService_RoutesWordsLocally_AndSentencesToTranslator", TestSelectionRoutingAsync, true),
            ("12. ClipboardRestoreGuard_NeverOverwritesUserUpdatedClipboard", TestClipboardRestoreGuardAsync, false),
            ("13. AzureTranslatorProvider_SendsOcpApimHeaders_AndParsesV3Response", TestAzureTranslatorAsync, false),
            ("14. LocalNmtProvider_TranslatesZhToEn_AndEnToZh_CompletelyOffline", TestLocalNmtOfflineAsync, true),
            ("15. SymbolsAndPunctuation_CommitChinesePunctuation_AndPagingWorks", TestSymbolsAndBackspaceAsync, false),
            ("16. ToggleEnglishMode_PassesThroughAllKeys_AndSwitchesBackCleanly", TestToggleEnglishModeAsync, false),
            ("17. CustomTranslateShortcut_TriggersTranslation_AndSpaceCommitsEnglish", TestCustomTranslateShortcutAsync, false),
            ("18. LocalNmtProvider_CancelMidFlight_NeverDesyncsSubsequentTranslation", TestLocalNmtCancelResilienceAsync, true),
            ("19. MultiChannelDpapi_IsolatesKeys_AndLoopbackOllamaNeedsNoApiKey", TestMultiChannelSecretsAndLoopbackAsync, false),
            ("20. CrossWindowSameContextVersion_DifferentHwnd_BlocksBlindAutoCommit", TestHwndCollisionContextGuardAsync, false),
            ("21. LocalNmtProvider_MultiLineParagraphBatching_AndEnglishSpacePreservation", TestLocalNmtParagraphAndSpacingAsync, true),
            ("22. UnicodeSurrogatePairBackspace_DeletesCompleteGraphemeWithoutBrokenUtf16", TestUnicodeGraphemeBackspaceAsync, false),
            ("23. MainlandImePolish_ShiftUpper_DigitHalfWidthPunct_CtrlPeriod_ArrowSelect_DraftMode", TestMainlandImePolishAsync, false),
            ("24. EnToZhInputMode_AutoDetect_AndSingleWordEcdictToggle", TestEnToZhInputAndEcdictToggleAsync, true),
            ("25. BidirectionalSelection_GlossaryProtection_AndLlmThinkTagCleaning", TestV040FeaturesAsync, false),
            ("26. PerAppModeMemory_PanguSpacing_AndHistoryStore", TestV050FeaturesAsync, false),
            ("27. TranslationLruCache_ServesRepeatedLookups_AndHonorsBypassCache", TestTranslationLruCacheAsync, false),
            ("28. MixedLanguageDetection_DefaultModeSwitch_Traditional_AndSmartCandidates", TestV060FeaturesAsync, false),
            ("29. VModeCalculator_ChineseNumberRmb_AndVocabularyStarring", TestV070FeaturesAsync, false),
            ("30. CloudErrorFallbackToOfflineNmt_HistoryMerge_AndSymbolCandidates", TestV080FeaturesAsync, false),
            ("31. RawEnglishThenNumpadOrAsciiSymbol_NeverLeaksOutOfOrder_AndCommitsTogether", TestRawEnglishSymbolCommitAsync, false),
            ("32. CodeNamingCycling_WindowSwitchDismissesComposing_AndZeroCandidateSpaceCommit", TestV090FeaturesAsync, false),
            ("33. PerAppModePersistence_TrayModeMemory_AndDefaultEnglishApps", TestPerAppModePersistenceAndDefaultAppsAsync, false),
            ("34. V093Optimizations_CacheEndpointIsolation_RetryAfter429_AndPerAppClearImport", TestV093OptimizationsAsync, false),
            ("35. V094Optimizations_EcdictStemsAndAtomicSwap_HistoryMultiEntryUnstar_AndAtomicSaves", TestV094OptimizationsAsync, false),
            ("36. V100PreReleaseAudit_GlossaryDollarSign_AcronymNaming_InvalidJsonResilience_AndAzureRetryAfter", TestV100PreReleaseAuditAsync, false),
            ("37. V104PagingEnhancements_CommaPeriodPaging_AndVerticalLeftRightPaging", TestV104PagingEnhancementsAsync, false),
            ("38. ScreenshotOcrTextProcessor_MergesWrappedLines_ScoresLanguages_AndNormalizesAllCaps", TestScreenshotOcrTextProcessorAsync, false),
        };

        int passed = 0;
        int skipped = 0;
        foreach (var (name, run, requiresExternalAssets) in tests)
        {
            if (skipExternalAssets && requiresExternalAssets)
            {
                Console.WriteLine($"[SKIP] {name} (--skip-external-assets)");
                skipped++;
                continue;
            }
            try
            {
                await run();
                Console.WriteLine($"[PASS] {name}");
                passed++;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[FAIL] {name}: {ex.Message}");
                return 1;
            }
        }

        Console.WriteLine($"\nAll {passed}/{tests.Length - skipped} acceptance tests PASSED (skipped={skipped}).");
        return 0;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static TsfRequest KeyDown(uint vk, long ctx = 1, bool ctrl = false) => new()
    {
        Type = "key_down",
        VkCode = vk,
        Ctrl = ctrl,
        ContextVersion = ctx,
        Hwnd = 1001
    };

    private static void TypePinyin(InputSessionStateMachine sm, string pinyin, long ctx = 1)
    {
        foreach (char c in pinyin.ToUpperInvariant())
        {
            var r = sm.HandleRequest(KeyDown((uint)c, ctx));
            Require(r.EatKey, $"Expected letter '{c}' to be eaten");
            Require(!r.ShouldCommit, "Pinyin letters must not commit prematurely while composing");
        }
    }

    private static async Task WaitUntilPhaseAsync(InputSessionStateMachine sm, SessionPhase target, int timeoutMs = 3000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (sm.GetSnapshot().Phase == target) return;
            await Task.Delay(15);
        }
        Require(sm.GetSnapshot().Phase == target, $"Timed out waiting for phase {target}, actual={sm.GetSnapshot().Phase}");
    }

    private static async Task TestNormalFlowAsync()
    {
        var mock = new MockTranslationProvider { Mode = MockTranslationMode.Normal, NormalDelayMs = 30 };
        using var sm = new InputSessionStateMachine(new BuiltinPinyinEngine(), mock);

        // 1. Default Mainland China IME behavior: Space commits Chinese directly!
        TypePinyin(sm, "nihao");
        var zhCommit = sm.HandleRequest(KeyDown(VK_SPACE));
        Require(zhCommit.EatKey && zhCommit.ShouldCommit && zhCommit.CommitText == "你好",
            $"Expected default Space to commit Chinese '你好', got '{zhCommit.CommitText}'");
        Require(sm.GetSnapshot().Phase == SessionPhase.Idle, "Phase must return to Idle after Chinese commit");

        // 2. Enter commits raw pinyin letters directly (like Sogou / MS Pinyin)
        TypePinyin(sm, "hello");
        var rawEnter = sm.HandleRequest(KeyDown(VK_RETURN));
        Require(rawEnter.EatKey && rawEnter.ShouldCommit && rawEnter.CommitText == "hello",
            $"Expected Enter to commit raw pinyin 'hello', got '{rawEnter.CommitText}'");

        // 3. Shortcut (Tab) triggers English translation, then Space commits English exactly once!
        TypePinyin(sm, "nihaoshijie");
        var tabReply = sm.HandleRequest(KeyDown(VK_TAB));
        Require(tabReply.EatKey && !tabReply.ShouldCommit, "Tab should trigger async translate without committing");
        Require(sm.GetSnapshot().ChineseDraft == "你好世界", $"Draft mismatch: '{sm.GetSnapshot().ChineseDraft}'");

        await WaitUntilPhaseAsync(sm, SessionPhase.PreviewReady);
        Require(sm.GetSnapshot().EnglishPreview == "Hello, world.", "Unexpected English preview");

        var spaceCommit = sm.HandleRequest(KeyDown(VK_SPACE));
        Require(spaceCommit.ShouldCommit && spaceCommit.CommitText == "Hello, world.", "Space must commit English preview");
        Require(sm.GetSnapshot().Phase == SessionPhase.Idle, "Phase must return to Idle after English commit");

        var space2 = sm.HandleRequest(KeyDown(VK_SPACE));
        Require(!space2.ShouldCommit && string.IsNullOrEmpty(space2.CommitText), "Repeated Space after Idle must NOT commit twice");
    }

    private static async Task TestFailurePreservesDraftAsync()
    {
        var mock = new MockTranslationProvider { Mode = MockTranslationMode.Failure };
        using var sm = new InputSessionStateMachine(new BuiltinPinyinEngine(), mock);

        TypePinyin(sm, "nihao");
        sm.HandleRequest(KeyDown(VK_TAB));

        await WaitUntilPhaseAsync(sm, SessionPhase.Error);
        Require(sm.GetSnapshot().ChineseDraft == "你好", "Chinese draft must be preserved on error");

        mock.Mode = MockTranslationMode.Normal;
        mock.NormalDelayMs = 30;
        sm.HandleRequest(KeyDown(VK_SPACE));

        await WaitUntilPhaseAsync(sm, SessionPhase.PreviewReady);
        Require(sm.GetSnapshot().EnglishPreview.Contains("你好"), "Retry after error should produce preview");
    }

    private static async Task TestCancelDiscardsLateResultAsync()
    {
        var mock = new MockTranslationProvider { Mode = MockTranslationMode.Slow, SlowDelayMs = 200 };
        using var sm = new InputSessionStateMachine(new BuiltinPinyinEngine(), mock);

        TypePinyin(sm, "nihao");
        sm.HandleRequest(KeyDown(VK_TAB));
        Require(sm.GetSnapshot().Phase == SessionPhase.Translating, "Expected Translating");

        sm.HandleRequest(KeyDown(VK_ESCAPE));
        Require(sm.GetSnapshot().Phase == SessionPhase.Composing, "Esc must return to Composing");
        Require(sm.GetSnapshot().ChineseDraft == "你好", "Esc must preserve Chinese draft");

        await Task.Delay(300);
        Require(sm.GetSnapshot().Phase == SessionPhase.Composing, "Late result must NOT change phase after cancel");
        Require(string.IsNullOrEmpty(sm.GetSnapshot().EnglishPreview), "Late result must NOT populate preview");
    }

    private static async Task TestOutOfOrderGuardAsync()
    {
        var mock = new MockTranslationProvider { Mode = MockTranslationMode.OutOfOrder };
        using var sm = new InputSessionStateMachine(new BuiltinPinyinEngine(), mock);

        TypePinyin(sm, "nihao");
        sm.HandleRequest(KeyDown(VK_TAB));
        await Task.Delay(40);

        TypePinyin(sm, "shijie");
        sm.HandleRequest(KeyDown(VK_TAB));

        await WaitUntilPhaseAsync(sm, SessionPhase.PreviewReady, timeoutMs: 1200);
        Require(sm.GetSnapshot().EnglishPreview == "Hello, world.", "Expected newer Request #2 result");

        await Task.Delay(1900);
        Require(sm.GetSnapshot().Phase == SessionPhase.PreviewReady, "Phase must remain PreviewReady");
        Require(sm.GetSnapshot().EnglishPreview == "Hello, world.", "Older slow Request #1 must NOT overwrite Request #2");
    }

    private static async Task TestContextChangeGuardAsync()
    {
        var mock = new MockTranslationProvider { Mode = MockTranslationMode.Normal, NormalDelayMs = 30 };
        using var sm = new InputSessionStateMachine(new BuiltinPinyinEngine(), mock);

        TypePinyin(sm, "nihaoshijie", ctx: 10);
        sm.HandleRequest(KeyDown(VK_TAB, ctx: 10));

        await WaitUntilPhaseAsync(sm, SessionPhase.PreviewReady);

        sm.HandleRequest(new TsfRequest
        {
            Type = "context_changed",
            ContextVersion = 11,
            Hwnd = 2002,
            Reason = "focus_changed"
        });
        Require(sm.GetSnapshot().Phase == SessionPhase.ContextInvalidated, "Context change must invalidate auto-commit");

        var rebindReply = sm.HandleRequest(KeyDown(VK_SPACE, ctx: 11));
        Require(!rebindReply.ShouldCommit, "First Space after focus change must NOT blindly commit");
        Require(sm.GetSnapshot().Phase == SessionPhase.PreviewReady, "First Space should re-bind to new context");

        var commitReply = sm.HandleRequest(KeyDown(VK_SPACE, ctx: 11));
        Require(commitReply.ShouldCommit && commitReply.ContextVersion == 11 && commitReply.CommitText == "Hello, world.",
            "Second Space after re-bind should commit to new context");
    }

    private static async Task TestNamedPipeRoundtripAsync()
    {
        var mock = new MockTranslationProvider { Mode = MockTranslationMode.Normal, NormalDelayMs = 20 };
        using var sm = new InputSessionStateMachine(new BuiltinPinyinEngine(), mock);
        string isolatedPipeName = $"TransImePipe_Test_{Guid.NewGuid():N}";
        using var server = new NamedPipeServer(sm.HandleRequest, isolatedPipeName);
        server.Start();

        await Task.Delay(100);

        using var client = new NamedPipeClientStream(".", server.PipeName, PipeDirection.InOut);
        await client.ConnectAsync(2000);

        using var writer = new StreamWriter(client, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
        using var reader = new StreamReader(client, new UTF8Encoding(false), leaveOpen: true);

        async Task<HostReply> SendAsync(TsfRequest req)
        {
            await writer.WriteLineAsync(JsonSerializer.Serialize(req));
            string? line = await reader.ReadLineAsync();
            Require(line != null, "Pipe server returned null");
            var reply = JsonSerializer.Deserialize<HostReply>(line!);
            Require(reply != null, "Failed to deserialize HostReply");
            return reply!;
        }

        foreach (char c in "NIHAO")
        {
            var r = await SendAsync(new TsfRequest { Type = "key_down", VkCode = c, ContextVersion = 5 });
            Require(r.EatKey && !r.ShouldCommit, "Pinyin key over pipe must be eaten without committing");
        }

        var tabReply = await SendAsync(new TsfRequest { Type = "key_down", VkCode = VK_TAB, ContextVersion = 5 });
        Require(tabReply.EatKey && !tabReply.ShouldCommit, "Tab over pipe must start async translation");

        await Task.Delay(150);

        var spaceReply = await SendAsync(new TsfRequest { Type = "key_down", VkCode = VK_SPACE, ContextVersion = 5 });
        Require(spaceReply.ShouldCommit && spaceReply.ContextVersion == 5 && spaceReply.CommitText.Contains("你好"),
            "Space over pipe must return verified English commit");
    }

    private static Task TestDpapiSecretStoreAsync()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "TransImeDpapiTest_" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new DpapiSecretStore(tempDir);
            Require(!store.HasSecret, "New store should have no secret");

            const string testKey = "sk-test-secret-1234567890";
            store.SaveApiKey(testKey);
            Require(store.HasSecret, "Secret should exist after save");

            // Verify on-disk file is encrypted (must NOT contain plaintext key!)
            string rawDisk = Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(tempDir, "apikey.dpapi")));
            Require(!rawDisk.Contains(testKey, StringComparison.Ordinal), "DPAPI file must not contain plaintext key");

            Require(store.LoadApiKey() == testKey, "Loaded secret mismatch");

            store.DeleteApiKey();
            Require(!store.HasSecret && store.LoadApiKey() == null, "Secret should be deleted");
            return Task.CompletedTask;
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    private sealed class StubHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, int, HttpResponseMessage> _responder;
        private int _calls;

        public StubHttpHandler(Func<HttpRequestMessage, int, HttpResponseMessage> responder)
        {
            _responder = responder;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            int call = Interlocked.Increment(ref _calls);
            return Task.FromResult(_responder(request, call));
        }
    }

    private static async Task TestCloudProviderAsync()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "TransImeCloudTest_" + Guid.NewGuid().ToString("N"));
        try
        {
            var secretStore = new DpapiSecretStore(tempDir);
            secretStore.SaveApiKey("sk-unit-test");

            var settings = new AppSettings
            {
                Backend = TranslationBackendKind.OpenAiCompatible,
                ApiBaseUrl = "https://mock.local/v1",
                ModelName = "test-model",
                TimeoutSeconds = 5,
                MaxRetries = 1
            };

            // 1. First call returns 429 rate-limit, retry returns 200 OK
            var handler = new StubHttpHandler((req, call) =>
            {
                Require(req.Headers.Authorization?.Parameter == "sk-unit-test", "Bearer token missing");
                if (call == 1)
                {
                    return new HttpResponseMessage((HttpStatusCode)429) { Content = new StringContent("rate limited") };
                }
                string okJson = """{"choices":[{"message":{"content":"Good morning, everyone."}}]}""";
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(okJson, Encoding.UTF8, "application/json")
                };
            });

            using var httpClient = new HttpClient(handler);
            using var provider = new OpenAiCompatibleTranslationProvider(() => settings, secretStore, httpClient);

            var res = await provider.TranslateAsync(new TranslationRequest(1, "大家早上好", 1), CancellationToken.None);
            Require(res.Success && res.TranslatedEnglish == "Good morning, everyone.", "Expected retry after 429 to succeed");

            // 2. 401 unauthorized returns clear user-facing error without crashing
            var unauthHandler = new StubHttpHandler((_, _) => new HttpResponseMessage(HttpStatusCode.Unauthorized));
            using var unauthClient = new HttpClient(unauthHandler);
            using var unauthProvider = new OpenAiCompatibleTranslationProvider(() => settings, secretStore, unauthClient);
            var res401 = await unauthProvider.TranslateAsync(new TranslationRequest(2, "测试", 1), CancellationToken.None);
            Require(!res401.Success && (res401.ErrorMessage?.Contains("401") ?? false), "Expected HTTP 401 guidance");
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    private static Task TestNativeLibrimeAsync()
    {
        string baseDir = AppContext.BaseDirectory;
        string sharedDataDir = Path.Combine(baseDir, "rime-data");
        Require(RimeNativeInputEngine.IsAvailable(baseDir), $"rime.dll not found in {baseDir}");
        Require(Directory.Exists(sharedDataDir), $"rime-data not found in {sharedDataDir}");

        string userDir = Path.Combine(Path.GetTempPath(), "TransImeRimeTest_" + Guid.NewGuid().ToString("N"));
        try
        {
            using var engine = new RimeNativeInputEngine(sharedDataDir, userDir, "transime_pinyin");
            foreach (char c in "weiwo")
            {
                engine.FeedAsciiLetter(c);
            }

            Require(engine.Candidates.Count > 0, "librime transime_pinyin returned 0 candidates for 'weiwo'");
            string? selectedPinyin = engine.SelectCandidate(0);
            Require(selectedPinyin == "为我", $"Expected Simplified Chinese '为我', got '{selectedPinyin}'");

            // Switch live to Xiaohe Flypy double-pinyin (小鹤双拼): "nihc" -> "你好", "wwwo" -> "为我"
            Require(engine.SwitchSchema("transime_flypy"), "Failed to switch to transime_flypy");
            foreach (char c in "nihc")
            {
                engine.FeedAsciiLetter(c);
            }
            string? selectedFlypy = engine.SelectCandidate(0);
            Require(selectedFlypy == "你好", $"Expected Flypy 'nihc' -> '你好', got '{selectedFlypy}'");

            // Regression: ConfigurePreferences must preserve schema_list in user default.custom.yaml
            engine.SwitchSchema("transime_pinyin");
            engine.ConfigurePreferences(fuzzyPinyin: true, pageSize: 7);
            foreach (char c in "weiwo")
            {
                engine.FeedAsciiLetter(c);
            }
            Require(engine.Candidates.Count > 0, "librime returned 0 candidates after ConfigurePreferences(fuzzy=true, pageSize=7)");
            string? selectedAfterPrefs = engine.SelectCandidate(0);
            Require(selectedAfterPrefs == "为我", $"Expected '为我' after ConfigurePreferences, got '{selectedAfterPrefs}'");

            Console.WriteLine($"    (librime Simplified Pinyin 'weiwo' -> {selectedPinyin}; Flypy 'nihc' -> {selectedFlypy}; post-ConfigurePreferences -> {selectedAfterPrefs})");
            return Task.CompletedTask;
        }
        finally
        {
            if (Directory.Exists(userDir))
            {
                try { Directory.Delete(userDir, recursive: true); } catch { }
            }
        }
    }

    private static Task TestEcdictDictionaryAsync()
    {
        string csvPath = Path.Combine(AppContext.BaseDirectory, "ecdict", "ecdict-core.csv");
        Require(File.Exists(csvPath), $"ecdict-core.csv not found at {csvPath}");

        var dict = new EcdictLocalDictionary();
        int count = dict.LoadFromCsv(csvPath);
        Require(count > 50_000, $"Expected > 50,000 ECDICT entries, got {count}");

        var hello = dict.LookupWord("Hello");
        Require(hello != null && hello.Translation.Contains("喂") || (hello != null && !string.IsNullOrWhiteSpace(hello.Translation)),
            "Expected 'Hello' in ECDICT");

        var arch = dict.LookupWord("ARCHITECTURE.");
        Require(arch != null && arch.Translation.Contains("建筑"), "Expected 'architecture' in ECDICT");

        var running = dict.LookupWord("running");
        Require(running != null && !string.IsNullOrWhiteSpace(running.Translation), "Expected inflected 'running' lookup");

        var studies = dict.LookupWord("studies");
        Require(studies != null && !string.IsNullOrWhiteSpace(studies.Translation), "Expected inflected 'studies' lookup");

        Require(dict.LookupWord("hello world") == null, "Multi-word phrase must NOT match single-word lookup");
        Console.WriteLine($"    (ECDICT loaded {count:N0} entries; 'architecture' -> {arch!.Translation.Split('\n')[0]})");
        return Task.CompletedTask;
    }

    private static async Task TestSelectionRoutingAsync()
    {
        string csvPath = Path.Combine(AppContext.BaseDirectory, "ecdict", "ecdict-core.csv");
        var dict = new EcdictLocalDictionary();
        dict.LoadFromCsv(csvPath);

        var mock = new MockTranslationProvider { Mode = MockTranslationMode.Normal, NormalDelayMs = 15 };
        var svc = new SelectionTranslationService(dict, mock);

        // Single word -> local ECDICT (instant, zero network)
        var wordRes = await svc.TranslateSelectionAsync("algorithm", CancellationToken.None);
        Require(wordRes.Success && wordRes.Engine == SelectionSourceEngine.LocalEcdict,
            "Single word should resolve locally via ECDICT");

        // Sentence -> EN-to-ZH translation service
        var sentRes = await svc.TranslateSelectionAsync("This is a test sentence.", CancellationToken.None);
        Require(sentRes.Success && sentRes.Engine == SelectionSourceEngine.CloudOrMockEnToZh &&
                sentRes.ChineseResult.Contains("[模拟英译中]"),
            "Sentence should route to EN->ZH translation service");
    }

    private static Task TestClipboardRestoreGuardAsync()
    {
        Require(SelectionTranslationService.ShouldRestoreClipboard(42, 42),
            "Should restore clipboard when sequence number is unchanged");
        Require(!SelectionTranslationService.ShouldRestoreClipboard(42, 43),
            "Must NOT overwrite clipboard when user modified it externally");
        Require(!SelectionTranslationService.ShouldRestoreClipboard(0, 0),
            "Must NOT restore when sequence number is invalid");
        return Task.CompletedTask;
    }

    private static async Task TestAzureTranslatorAsync()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "TransImeAzureTest_" + Guid.NewGuid().ToString("N"));
        try
        {
            var secretStore = new DpapiSecretStore(tempDir);
            secretStore.SaveApiKey("azure-test-key-001");

            var settings = new AppSettings
            {
                Backend = TranslationBackendKind.AzureTranslator,
                AzureEndpoint = "https://api.cognitive.microsofttranslator.com",
                AzureRegion = "eastasia",
                TimeoutSeconds = 5,
                MaxRetries = 0
            };

            var handler = new StubHttpHandler((req, _) =>
            {
                Require(req.Headers.GetValues("Ocp-Apim-Subscription-Key").First() == "azure-test-key-001",
                    "Missing Ocp-Apim-Subscription-Key header");
                Require(req.Headers.GetValues("Ocp-Apim-Subscription-Region").First() == "eastasia",
                    "Missing Ocp-Apim-Subscription-Region header");

                string uri = req.RequestUri!.ToString();
                string replyText = uri.Contains("to=en") ? "Hello, world." : "你好，世界。";
                string okJson = "[{\"translations\":[{\"text\":\"" + replyText + "\",\"to\":\"en\"}]}]";
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(okJson, Encoding.UTF8, "application/json")
                };
            });

            using var httpClient = new HttpClient(handler);
            using var azure = new AzureTranslatorProvider(() => settings, secretStore, httpClient);

            var zhToEn = await azure.TranslateAsync(new TranslationRequest(1, "你好世界", 1, TranslationDirection.ZhToEn), CancellationToken.None);
            Require(zhToEn.Success && zhToEn.TranslatedText == "Hello, world.", "Azure ZH->EN failed");

            var enToZh = await azure.TranslateAsync(new TranslationRequest(2, "Hello, world.", 1, TranslationDirection.EnToZh), CancellationToken.None);
            Require(enToZh.Success && enToZh.TranslatedText == "你好，世界。", "Azure EN->ZH failed");
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    private static async Task TestLocalNmtOfflineAsync()
    {
        using var nmt = new LocalNmtTranslationProvider();
        Require(nmt.IsModelAvailable, "Local NMT models not found in test output directory");

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var zhToEn = await nmt.TranslateAsync(
            new TranslationRequest(101, "今天天气很好，我们去散步吧。", 1, TranslationDirection.ZhToEn),
            CancellationToken.None);
        long ms1 = sw.ElapsedMilliseconds;
        Require(zhToEn.Success && !string.IsNullOrWhiteSpace(zhToEn.TranslatedText),
            $"Offline ZH->EN failed: {zhToEn.ErrorMessage}");

        sw.Restart();
        var zhToEnWarm = await nmt.TranslateAsync(
            new TranslationRequest(102, "这是一个完全离线的翻译输入法。", 1, TranslationDirection.ZhToEn),
            CancellationToken.None);
        long msWarm = sw.ElapsedMilliseconds;
        Require(zhToEnWarm.Success && !string.IsNullOrWhiteSpace(zhToEnWarm.TranslatedText) && !zhToEnWarm.TranslatedText.Contains('\u2581'),
            $"Offline warm ZH->EN failed or contained metaspace: {zhToEnWarm.TranslatedText} / {zhToEnWarm.ErrorMessage}");

        var enToZh = await nmt.TranslateAsync(
            new TranslationRequest(103, "The weather is nice today.", 1, TranslationDirection.EnToZh),
            CancellationToken.None);
        Require(enToZh.Success && !string.IsNullOrWhiteSpace(enToZh.TranslatedText) && !enToZh.TranslatedText.Contains('\u2581'),
            $"Offline EN->ZH failed or contained metaspace: {enToZh.TranslatedText} / {enToZh.ErrorMessage}");

        Console.WriteLine($"    (Offline NMT cold={ms1}ms, warm={msWarm}ms | ZH->EN: '{zhToEnWarm.TranslatedText}' | EN->ZH: '{enToZh.TranslatedText}')");
    }

    private static Task TestSymbolsAndBackspaceAsync()
    {
        var mock = new MockTranslationProvider { Mode = MockTranslationMode.Normal, NormalDelayMs = 20 };
        using var sm = new InputSessionStateMachine(new BuiltinPinyinEngine(), mock);

        // 1. Idle Chinese punctuation commits full-width punctuation immediately
        var idleComma = sm.HandleRequest(KeyDown(0xBC));
        Require(idleComma.EatKey && idleComma.ShouldCommit && idleComma.CommitText == "，",
            $"Expected idle ',' to commit '，', got '{idleComma.CommitText}'");

        // 2. Type "nihao" (pinyin active) and press '=' (0xBB) -> must be eaten (paging), NEVER leak
        foreach (char c in "NIHAO")
        {
            sm.HandleRequest(KeyDown((uint)c));
        }
        var eqWhilePinyin = sm.HandleRequest(KeyDown(0xBB));
        Require(eqWhilePinyin.EatKey && !eqWhilePinyin.ShouldCommit, "'=' during pinyin must be eaten for paging");

        // 3. Press comma ',' while composing -> commits "你好，" immediately (Mainland China IME behavior)
        var commaCommit = sm.HandleRequest(KeyDown(0xBC));
        Require(commaCommit.EatKey && commaCommit.ShouldCommit && commaCommit.CommitText == "你好，",
            $"Expected '你好，', got '{commaCommit.CommitText}'");
        Require(sm.GetSnapshot().Phase == SessionPhase.Idle, "Phase should return to Idle after punctuation commit");

        // 4. In translation draft mode (after Tab + Esc), punctuation stays in draft and Backspace deletes it
        TypePinyin(sm, "nihao");
        sm.HandleRequest(KeyDown(VK_TAB));
        sm.HandleRequest(KeyDown(VK_ESCAPE));
        var draftComma = sm.HandleRequest(KeyDown(0xBC));
        Require(draftComma.EatKey && !draftComma.ShouldCommit, "',' in translation draft mode must stay in draft");
        Require(sm.GetSnapshot().ChineseDraft == "你好，", $"Expected '你好，', got '{sm.GetSnapshot().ChineseDraft}'");

        var bsReply = sm.HandleRequest(KeyDown(0x08));
        Require(bsReply.EatKey && !bsReply.ShouldCommit, "Backspace must be eaten");
        Require(sm.GetSnapshot().ChineseDraft == "你好", $"Expected '你好' after Backspace, got '{sm.GetSnapshot().ChineseDraft}'");
        return Task.CompletedTask;
    }

    private static Task TestToggleEnglishModeAsync()
    {
        var mock = new MockTranslationProvider { Mode = MockTranslationMode.Normal, NormalDelayMs = 20 };
        using var sm = new InputSessionStateMachine(new BuiltinPinyinEngine(), mock);

        // Toggle to English mode via Shift-tap ("toggle_ascii_mode")
        sm.HandleRequest(new TsfRequest { Type = "toggle_ascii_mode", ContextVersion = 1 });
        Require(sm.IsEnglishDirectMode, "Expected English direct mode after toggle");

        // All English letters, space, Enter must pass through untouched (EatKey == false)
        var aReply = sm.HandleRequest(KeyDown('A'));
        Require(!aReply.EatKey && !aReply.ShouldCommit, "Letter 'A' in English mode must pass through to target app");
        var spReply = sm.HandleRequest(KeyDown(VK_SPACE));
        Require(!spReply.EatKey, "Space in English mode must pass through");

        // Toggle back to Chinese->English mode via Ctrl+Space
        var backReply = sm.HandleRequest(KeyDown(VK_SPACE, ctrl: true));
        Require(backReply.EatKey && !sm.IsEnglishDirectMode, "Ctrl+Space should switch back to Chinese->English mode");

        // Now 'N' starts Chinese composing again
        var nReply = sm.HandleRequest(KeyDown('N'));
        Require(nReply.EatKey && sm.GetSnapshot().Phase == SessionPhase.Composing, "Expected Chinese composing after switching back");
        return Task.CompletedTask;
    }

    private static async Task TestCustomTranslateShortcutAsync()
    {
        var mock = new MockTranslationProvider { Mode = MockTranslationMode.Normal, NormalDelayMs = 20 };
        var settings = new AppSettings
        {
            TranslateModifiers = 0x0002, // Ctrl
            TranslateVk = (uint)'J'      // Ctrl + J
        };
        using var sm = new InputSessionStateMachine(new BuiltinPinyinEngine(), mock, () => settings);

        TypePinyin(sm, "nihao");
        var ctrlJ = sm.HandleRequest(new TsfRequest
        {
            Type = "key_down",
            VkCode = (uint)'J',
            Ctrl = true,
            ContextVersion = 1,
            Hwnd = 1001
        });
        Require(ctrlJ.EatKey && !ctrlJ.ShouldCommit, "Custom Ctrl+J must trigger async translation");
        await WaitUntilPhaseAsync(sm, SessionPhase.PreviewReady);

        var spaceCommit = sm.HandleRequest(KeyDown(VK_SPACE));
        Require(spaceCommit.EatKey && spaceCommit.ShouldCommit && spaceCommit.CommitText.Contains("你好"),
            $"Expected Space to commit translated English, got '{spaceCommit.CommitText}'");
        Require(sm.GetSnapshot().Phase == SessionPhase.Idle, "Phase must reset to Idle");
    }

    private static async Task TestLocalNmtCancelResilienceAsync()
    {
        using var nmt = new LocalNmtTranslationProvider();
        Require(nmt.IsModelAvailable, "Local NMT models not found in test output directory");

        // Warm up zh2en worker
        var warm = await nmt.TranslateAsync(
            new TranslationRequest(200, "你好", 1, TranslationDirection.ZhToEn),
            CancellationToken.None);
        Require(warm.Success, "Warmup NMT call failed");

        // Trigger a longer ZH->EN translation and cancel mid-flight after 5ms so stdin was sent
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(5));
        bool wasCancelled = false;
        try
        {
            await nmt.TranslateAsync(
                new TranslationRequest(
                    201,
                    "在复杂的异步输入法系统中，如果用户中途按下取消键，下一句翻译绝对不能读到上一句残留的英文译文。",
                    1,
                    TranslationDirection.ZhToEn),
                cts.Token);
        }
        catch (OperationCanceledException)
        {
            wasCancelled = true;
        }

        // Immediately send a completely different EN->ZH request (id=202) and ensure it receives Chinese, NOT req#201's English!
        var followUp = await nmt.TranslateAsync(
            new TranslationRequest(202, "Good morning!", 1, TranslationDirection.EnToZh),
            CancellationToken.None);
        Require(followUp.Success && followUp.RequestId == 202, $"Follow-up NMT request failed: {followUp.ErrorMessage}");
        bool hasCjk = followUp.TranslatedText.Any(ch => ch >= 0x4E00 && ch <= 0x9FFF);
        Require(hasCjk, $"Desync detected! Expected Chinese for req#202 (cancelled={wasCancelled}), got '{followUp.TranslatedText}'");
    }

    private static async Task TestMultiChannelSecretsAndLoopbackAsync()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "TransImeMultiKeyTest_" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new DpapiSecretStore(tempDir);
            store.SaveApiKey("sk-openai-111", DpapiSecretStore.ChannelOpenAi);
            store.SaveApiKey("az-key-222", DpapiSecretStore.ChannelAzure);

            Require(store.LoadApiKey(DpapiSecretStore.ChannelOpenAi) == "sk-openai-111", "OpenAI channel key overwritten");
            Require(store.LoadApiKey(DpapiSecretStore.ChannelAzure) == "az-key-222", "Azure channel key mismatch");

            // Delete OpenAI key and verify loopback Ollama URL works WITHOUT any API key saved
            store.DeleteApiKey(DpapiSecretStore.ChannelOpenAi);
            Require(store.LoadApiKey(DpapiSecretStore.ChannelOpenAi) == null, "OpenAI key should be deleted");
            Require(store.LoadApiKey(DpapiSecretStore.ChannelAzure) == "az-key-222", "Azure key must remain intact");

            var ollamaSettings = new AppSettings
            {
                Backend = TranslationBackendKind.OpenAiCompatible,
                ApiBaseUrl = "http://127.0.0.1:11434/v1",
                ModelName = "qwen2.5:7b",
                TimeoutSeconds = 5,
                MaxRetries = 0
            };

            var handler = new StubHttpHandler((req, _) =>
            {
                Require(req.Headers.Authorization == null, "Loopback without API key should omit Authorization header");
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"choices":[{"message":{"content":"Hello from local Ollama."}}]}""", Encoding.UTF8, "application/json")
                };
            });

            using var http = new HttpClient(handler);
            using var provider = new OpenAiCompatibleTranslationProvider(() => ollamaSettings, store, http);
            var res = await provider.TranslateAsync(new TranslationRequest(301, "你好", 1), CancellationToken.None);
            Require(res.Success && res.TranslatedText == "Hello from local Ollama.", $"Loopback keyless call failed: {res.ErrorMessage}");
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    private static async Task TestHwndCollisionContextGuardAsync()
    {
        var mock = new MockTranslationProvider { Mode = MockTranslationMode.Normal, NormalDelayMs = 20 };
        using var sm = new InputSessionStateMachine(new BuiltinPinyinEngine(), mock);

        // Window A: ContextVersion = 5, Hwnd = 1001
        TypePinyin(sm, "nihao", ctx: 5);
        var tabReply = sm.HandleRequest(KeyDown(VK_TAB, ctx: 5));
        Require(tabReply.AsciiMode == false && tabReply.SessionActive, "Expected active Chinese session");
        await WaitUntilPhaseAsync(sm, SessionPhase.PreviewReady);

        // User switches to Window B which ALSO happens to have local ContextVersion = 5, but Hwnd = 2002!
        var spaceOtherWindow = sm.HandleRequest(new TsfRequest
        {
            Type = "key_down",
            VkCode = VK_SPACE,
            ContextVersion = 5,
            Hwnd = 2002
        });
        Require(!spaceOtherWindow.ShouldCommit, "Different Hwnd with same ContextVersion must NOT blindly auto-commit");
        Require(sm.GetSnapshot().Phase == SessionPhase.ContextInvalidated, "Expected ContextInvalidated on Hwnd mismatch");

        // Explicit re-bind + confirm in Window B (ctx=5, Hwnd=2002)
        var rebind = sm.HandleRequest(new TsfRequest { Type = "key_down", VkCode = VK_SPACE, ContextVersion = 5, Hwnd = 2002 });
        Require(!rebind.ShouldCommit && sm.GetSnapshot().Phase == SessionPhase.PreviewReady, "Expected rebind on first Space");
        var confirm = sm.HandleRequest(new TsfRequest { Type = "key_down", VkCode = VK_SPACE, ContextVersion = 5, Hwnd = 2002 });
        Require(confirm.ShouldCommit && confirm.CommitText.Contains("你好"), "Expected commit after explicit rebind");
    }

    private static async Task TestLocalNmtParagraphAndSpacingAsync()
    {
        using var nmt = new LocalNmtTranslationProvider();
        Require(nmt.IsModelAvailable, "Local NMT models not found in test output directory");

        string paragraph = "The weather is great today. Let us go outside for a walk.\nWelcome to Windows 11 Pro!";
        var res = await nmt.TranslateAsync(
            new TranslationRequest(401, paragraph, 1, TranslationDirection.EnToZh),
            CancellationToken.None);

        Require(res.Success && !string.IsNullOrWhiteSpace(res.TranslatedText), $"Paragraph EN->ZH failed: {res.ErrorMessage}");
        string[] lines = res.TranslatedText.Split('\n');
        Require(lines.Length == 2 && !string.IsNullOrWhiteSpace(lines[0]) && !string.IsNullOrWhiteSpace(lines[1]),
            $"Expected 2 translated lines preserved, got: '{res.TranslatedText}'");
        if (res.TranslatedText.Contains("Windows", StringComparison.OrdinalIgnoreCase) &&
            res.TranslatedText.Contains("11", StringComparison.Ordinal))
        {
            Require(res.TranslatedText.Contains("Windows 11", StringComparison.OrdinalIgnoreCase),
                $"Expected space preserved between 'Windows' and '11', got: '{res.TranslatedText}'");
        }
    }

    private sealed class SurrogateTestInputEngine : IChineseInputEngine
    {
        private string _buf = string.Empty;
        public string EngineName => "SurrogateStub";
        public string PinyinBuffer => _buf;
        public IReadOnlyList<CandidateItem> Candidates =>
            string.IsNullOrEmpty(_buf) ? [] : [new CandidateItem("你好🚀", _buf.Length)];
        public bool FeedAsciiLetter(char c) { _buf += c; return true; }
        public bool Backspace() { if (_buf.Length == 0) return false; _buf = _buf[..^1]; return true; }
        public bool PageNext() => false;
        public bool PagePrev() => false;
        public string? SelectCandidate(int index) { if (_buf.Length == 0) return null; _buf = string.Empty; return "你好🚀"; }
        public void Clear() => _buf = string.Empty;
        public void Dispose() { }
    }

    private static Task TestUnicodeGraphemeBackspaceAsync()
    {
        var mock = new MockTranslationProvider();
        using var sm = new InputSessionStateMachine(new SurrogateTestInputEngine(), mock);

        sm.HandleRequest(KeyDown('A'));
        sm.HandleRequest(KeyDown(VK_TAB));
        sm.HandleRequest(KeyDown(VK_ESCAPE));
        Require(sm.GetSnapshot().ChineseDraft == "你好🚀", $"Expected '你好🚀', got '{sm.GetSnapshot().ChineseDraft}'");

        // Single Backspace must remove the entire 2-char UTF-16 surrogate pair '🚀', leaving valid UTF-16 "你好"
        sm.HandleRequest(KeyDown(0x08));
        string afterBs = sm.GetSnapshot().ChineseDraft;
        Require(afterBs == "你好", $"Expected '你好' after single Backspace on surrogate pair, got '{afterBs}' (len={afterBs.Length})");
        return Task.CompletedTask;
    }

    private static async Task TestMainlandImePolishAsync()
    {
        var mock = new MockTranslationProvider { Mode = MockTranslationMode.Normal, NormalDelayMs = 20 };
        using var sm = new InputSessionStateMachine(new BuiltinPinyinEngine(), mock);

        // 1. Shift + Letter while Idle passes straight through (uppercase English like 'API')
        var shiftA = sm.HandleRequest(new TsfRequest { Type = "key_down", VkCode = 'A', Shift = true, ContextVersion = 1, Hwnd = 1001 });
        Require(!shiftA.EatKey && !shiftA.ShouldCommit, "Shift+A when Idle must pass through as uppercase English");

        // 2. Smart half-width '.' and ':' after digit (3.14, 19:30)
        var d3 = sm.HandleRequest(KeyDown('3'));
        Require(!d3.EatKey, "Digit '3' when Idle must pass through");
        var dotAfterDigit = sm.HandleRequest(KeyDown(0xBE)); // '.'
        Require(!dotAfterDigit.EatKey && !dotAfterDigit.ShouldCommit, "'.' immediately after digit must pass through half-width");

        var d9 = sm.HandleRequest(KeyDown('9'));
        Require(!d9.EatKey, "Digit '9' when Idle must pass through");
        var colonAfterDigit = sm.HandleRequest(new TsfRequest { Type = "key_down", VkCode = 0xBA, Shift = true, ContextVersion = 1, Hwnd = 1001 }); // ':'
        Require(!colonAfterDigit.EatKey && !colonAfterDigit.ShouldCommit, "':' immediately after digit must pass through half-width");

        // Regular '.' (not after digit) commits full-width '。'
        var normalPeriod = sm.HandleRequest(KeyDown(0xBE));
        Require(normalPeriod.EatKey && normalPeriod.ShouldCommit && normalPeriod.CommitText == "。",
            $"Expected '。', got '{normalPeriod.CommitText}'");

        // 3. Ctrl + . toggles half-width punctuation mode
        var togglePunct = sm.HandleRequest(new TsfRequest { Type = "key_down", VkCode = 0xBE, Ctrl = true, ContextVersion = 1, Hwnd = 1001 });
        Require(togglePunct.EatKey && sm.IsHalfWidthPunctuation, "Ctrl+. must enable half-width punctuation");
        var halfComma = sm.HandleRequest(KeyDown(0xBC));
        Require(!halfComma.EatKey, "Comma in half-width punctuation mode must pass through");
        sm.HandleRequest(new TsfRequest { Type = "key_down", VkCode = 0xBE, Ctrl = true, ContextVersion = 1, Hwnd = 1001 });
        Require(!sm.IsHalfWidthPunctuation, "Second Ctrl+. must restore full-width Chinese punctuation");

        // 4. Arrow Down moves highlighted candidate index and Space commits that candidate ('拟好')
        TypePinyin(sm, "nihao");
        Require(sm.GetSnapshot().SelectedCandidateIndex == 0, "Initial candidate index must be 0");
        sm.HandleRequest(KeyDown(0x28)); // VK_DOWN
        Require(sm.GetSnapshot().SelectedCandidateIndex == 1, "VK_DOWN must move candidate index to 1");
        var commitSecond = sm.HandleRequest(KeyDown(VK_SPACE));
        Require(commitSecond.ShouldCommit && commitSecond.CommitText == "拟好",
            $"Expected Space to commit highlighted 2nd candidate '拟好', got '{commitSecond.CommitText}'");

        // 5. Persistent multi-clause draft mode (Ctrl + Shift + E) accumulates Chinese + punctuation, then Tab translates & Space commits
        var toggleDraft = sm.HandleRequest(new TsfRequest { Type = "key_down", VkCode = 'E', Ctrl = true, Shift = true, ContextVersion = 1, Hwnd = 1001 });
        Require(toggleDraft.EatKey && sm.IsPersistentDraftMode, "Ctrl+Shift+E must enable persistent draft mode");

        TypePinyin(sm, "nihao");
        var s1 = sm.HandleRequest(KeyDown(VK_SPACE));
        Require(!s1.ShouldCommit && sm.GetSnapshot().ChineseDraft == "你好", "Space in draft mode must accumulate without committing");
        var c1 = sm.HandleRequest(KeyDown(0xBC)); // '，'
        Require(!c1.ShouldCommit && sm.GetSnapshot().ChineseDraft == "你好，", "Comma in draft mode must accumulate '你好，'");
        TypePinyin(sm, "shijie");
        sm.HandleRequest(KeyDown(VK_SPACE));
        Require(sm.GetSnapshot().ChineseDraft == "你好，世界", $"Expected '你好，世界', got '{sm.GetSnapshot().ChineseDraft}'");

        sm.HandleRequest(KeyDown(VK_TAB));
        await WaitUntilPhaseAsync(sm, SessionPhase.PreviewReady);

        // Retranslate on Tab in PreviewReady
        long prevReqId = sm.GetSnapshot().ActiveRequestId;
        sm.HandleRequest(KeyDown(VK_TAB));
        await WaitUntilPhaseAsync(sm, SessionPhase.PreviewReady);
        Require(sm.GetSnapshot().ActiveRequestId > prevReqId, "Tab in PreviewReady must trigger re-translation");

        var commitDraftEn = sm.HandleRequest(KeyDown(VK_SPACE));
        Require(commitDraftEn.ShouldCommit && commitDraftEn.CommitText.Contains("你好，世界"),
            $"Expected translated English commit, got '{commitDraftEn.CommitText}'");
    }

    private static async Task TestEnToZhInputAndEcdictToggleAsync()
    {
        string csvPath = Path.Combine(AppContext.BaseDirectory, "ecdict", "ecdict-core.csv");
        var dict = new EcdictLocalDictionary();
        dict.LoadFromCsv(csvPath);

        var mock = new MockTranslationProvider { Mode = MockTranslationMode.Normal, NormalDelayMs = 20 };
        var settings = new AppSettings
        {
            EnableEnToZhInputMode = true,
            ShowEcdictInSingleWordTranslate = true
        };
        using var sm = new InputSessionStateMachine(new BuiltinPinyinEngine(), mock, () => settings, dict);

        // 1. Ctrl+Shift+C must NOT be eaten (reserved for terminal copy / DevTools); Ctrl+Shift+Q toggles En->Zh mode
        var ctrlShiftC = sm.HandleRequest(new TsfRequest { Type = "key_down", VkCode = 'C', Ctrl = true, Shift = true, ContextVersion = 1, Hwnd = 1001 });
        Require(!ctrlShiftC.EatKey && !sm.IsEnToZhInputMode, "Ctrl+Shift+C must pass through to terminal/DevTools");

        var toggle = sm.HandleRequest(new TsfRequest { Type = "key_down", VkCode = 'Q', Ctrl = true, Shift = true, ContextVersion = 1, Hwnd = 1001 });
        Require(toggle.EatKey && toggle.EnToZhMode && sm.IsEnToZhInputMode, "Ctrl+Shift+Q must enable En->Zh input mode");

        // 2. Single English word with ECDICT mode ON -> instant PreviewReady with DictionaryHint + Esc clears DictionaryHint
        foreach (char c in "ALGORITHM")
        {
            var r = sm.HandleRequest(KeyDown((uint)c));
            Require(r.EatKey && !r.ShouldCommit, "English letter in En->Zh mode must accumulate in draft");
        }
        Require(sm.GetSnapshot().ChineseDraft == "algorithm", $"Expected 'algorithm', got '{sm.GetSnapshot().ChineseDraft}'");

        sm.HandleRequest(KeyDown(VK_TAB));
        var snapDict = sm.GetSnapshot();
        Require(snapDict.Phase == SessionPhase.PreviewReady, "Single-word ECDICT lookup should be instant PreviewReady");
        Require(!string.IsNullOrWhiteSpace(snapDict.DictionaryHint), "Expected ECDICT DictionaryHint to be populated");
        Require(snapDict.EnglishPreview.Contains("算法"), $"Expected concise Chinese '算法', got '{snapDict.EnglishPreview}'");

        // Pressing Esc must clear DictionaryHint while preserving draft
        sm.HandleRequest(KeyDown(VK_ESCAPE));
        Require(string.IsNullOrEmpty(sm.GetSnapshot().DictionaryHint), "Esc must clear DictionaryHint");
        Require(sm.GetSnapshot().ChineseDraft == "algorithm", "Esc must preserve English draft");

        // Re-translate and commit concise word
        sm.HandleRequest(KeyDown(VK_TAB));
        var commitWord = sm.HandleRequest(KeyDown(VK_SPACE));
        Require(commitWord.ShouldCommit && commitWord.CommitText == snapDict.EnglishPreview, "Space must commit concise Chinese word");

        // 3. Single English word with ECDICT mode OFF -> routes to translator with empty DictionaryHint
        settings.ShowEcdictInSingleWordTranslate = false;
        foreach (char c in "ALGORITHM")
        {
            sm.HandleRequest(KeyDown((uint)c));
        }
        sm.HandleRequest(KeyDown(VK_TAB));
        await WaitUntilPhaseAsync(sm, SessionPhase.PreviewReady);
        var snapDirect = sm.GetSnapshot();
        Require(string.IsNullOrEmpty(snapDirect.DictionaryHint), "ECDICT hint must be empty when ShowEcdictInSingleWordTranslate=false");
        Require(snapDirect.EnglishPreview.Contains("[模拟英译中]"), $"Expected translator En->Zh output, got '{snapDirect.EnglishPreview}'");
        sm.HandleRequest(KeyDown(VK_SPACE));

        // 4. Digit start + CapsLock uppercase in En->Zh mode ("3 API")
        sm.HandleRequest(KeyDown('3'));
        sm.HandleRequest(KeyDown(VK_SPACE));
        foreach (char c in "API")
        {
            sm.HandleRequest(new TsfRequest { Type = "key_down", VkCode = c, CapsLock = true, ContextVersion = 1, Hwnd = 1001 });
        }
        Require(sm.GetSnapshot().ChineseDraft == "3 API", $"Expected '3 API', got '{sm.GetSnapshot().ChineseDraft}'");
        sm.HandleRequest(KeyDown(VK_TAB));
        await WaitUntilPhaseAsync(sm, SessionPhase.PreviewReady);
        var commitSent = sm.HandleRequest(KeyDown(VK_SPACE));
        Require(commitSent.ShouldCommit && commitSent.CommitText.Contains("[模拟英译中]") && commitSent.CommitText.Contains("3 API"),
            $"Expected En->Zh sentence commit, got '{commitSent.CommitText}'");

        // 5. Disabling EnableEnToZhInputMode cleanly prevents Ctrl+Shift+Q activation
        settings.EnableEnToZhInputMode = false;
        var disabledToggle = sm.HandleRequest(new TsfRequest { Type = "key_down", VkCode = 'Q', Ctrl = true, Shift = true, ContextVersion = 1, Hwnd = 1001 });
        Require(!sm.IsEnToZhInputMode && !disabledToggle.EnToZhMode, "En->Zh mode must be disabled when EnableEnToZhInputMode=false");
    }

    private static async Task TestV040FeaturesAsync()
    {
        // 1. Bidirectional selection lookup: Chinese selection -> ZH->EN, English selection -> EN->ZH
        var dict = new EcdictLocalDictionary();
        var mock = new MockTranslationProvider { Mode = MockTranslationMode.Normal, NormalDelayMs = 15 };
        var svc = new SelectionTranslationService(dict, mock);

        var zhSel = await svc.TranslateSelectionAsync("你好世界", CancellationToken.None);
        Require(zhSel.Success && zhSel.Engine == SelectionSourceEngine.CloudOrMockZhToEn && zhSel.ChineseResult == "Hello, world.",
            $"Expected Chinese selection to route ZH->EN -> 'Hello, world.', got '{zhSel.ChineseResult}' ({zhSel.Engine})");

        var enSel = await svc.TranslateSelectionAsync("Good morning everyone.", CancellationToken.None);
        Require(enSel.Success && enSel.Engine == SelectionSourceEngine.CloudOrMockEnToZh && enSel.ChineseResult.Contains("[模拟英译中]"),
            $"Expected English selection to route EN->ZH, got '{enSel.ChineseResult}' ({enSel.Engine})");

        // 2. Glossary parsing, term protection, and restoration
        var entries = GlossaryHelper.Parse("反重力 -> Antigravity\n豆包 = Doubao\n# comment");
        Require(entries.Count == 2, $"Expected 2 glossary entries, got {entries.Count}");
        var (protectedText, map) = GlossaryHelper.ProtectTerms("我在反重力和豆包里打字", entries);
        Require(!protectedText.Contains("反重力") && !protectedText.Contains("豆包") && map.Count == 2,
            $"Expected glossary terms protected, got '{protectedText}'");
        string restored = GlossaryHelper.RestoreTerms("I type in " + map[0].Token + " and " + map[1].Token, map);
        Require(restored.Contains("Antigravity") && restored.Contains("Doubao"),
            $"Expected glossary terms restored, got '{restored}'");

        // 3. LLM <think> tag & stray quote stripping
        string rawLlm = "<think>Let me translate this carefully...</think>\n\"Hello, world!\"";
        string cleaned = GlossaryHelper.CleanLlmOutput(rawLlm);
        Require(cleaned == "Hello, world!", $"Expected 'Hello, world!', got '{cleaned}'");
    }

    private static Task TestV050FeaturesAsync()
    {
        // 1. Pangu spacing
        Require(PanguSpacingHelper.Apply("使用TransIME输入法v0.5") == "使用 TransIME 输入法 v0.5",
            $"Unexpected Pangu spacing: '{PanguSpacingHelper.Apply("使用TransIME输入法v0.5")}'");

        // 2. Per-app input mode memory
        var mock = new MockTranslationProvider();
        var settings = new AppSettings { EnablePerAppModeMemory = true };
        string? Resolver(ulong hwnd) => hwnd switch { 1001 => "windowsterminal", 2002 => "wechat", 3003 => "workbuddy", _ => null };
        using var sm = new InputSessionStateMachine(new BuiltinPinyinEngine(), mock, () => settings, null, Resolver);
        int snapshotCount = 0;
        sm.SnapshotChanged += _ => snapshotCount++;

        // Focus terminal -> switch to English direct mode
        sm.HandleRequest(new TsfRequest { Type = "context_changed", ContextVersion = 1, Hwnd = 1001, Reason = "focus" });
        sm.HandleRequest(new TsfRequest { Type = "toggle_ascii_mode", ContextVersion = 1, Hwnd = 1001 });
        Require(sm.IsEnglishDirectMode, "Expected English direct mode in terminal");

        // Switch from terminal (English) to unrecorded app (WorkBuddy) and then to WeChat without toggling in WorkBuddy:
        // WorkBuddy must NOT be polluted into remembered English mode.
        sm.HandleRequest(new TsfRequest { Type = "context_changed", ContextVersion = 2, Hwnd = 3003, Reason = "focus" });
        sm.HandleRequest(new TsfRequest { Type = "context_changed", ContextVersion = 3, Hwnd = 2002, Reason = "focus" });
        sm.HandleRequest(new TsfRequest { Type = "toggle_ascii_mode", ContextVersion = 3, Hwnd = 2002 });
        Require(!sm.IsEnglishDirectMode, "Expected Chinese mode in WeChat");

        // Returning to unrecorded WorkBuddy from WeChat (Chinese) must stay Chinese (not polluted to English!)
        sm.HandleRequest(new TsfRequest { Type = "context_changed", ContextVersion = 4, Hwnd = 3003, Reason = "focus" });
        Require(!sm.IsEnglishDirectMode, "Unrecorded app should not be polluted into English mode");

        // Switch back to terminal -> should auto-restore English direct mode AND notify snapshot for tray icon refresh!
        int beforeRestoreSnapshots = snapshotCount;
        sm.HandleRequest(new TsfRequest { Type = "context_changed", ContextVersion = 5, Hwnd = 1001, Reason = "focus" });
        Require(sm.IsEnglishDirectMode, "Expected auto-restored English mode when returning to terminal");
        Require(snapshotCount > beforeRestoreSnapshots, "Expected SnapshotChanged notification when auto-restoring per-app mode");

        // Switch back to WeChat -> should auto-restore Chinese mode AND notify snapshot!
        beforeRestoreSnapshots = snapshotCount;
        sm.HandleRequest(new TsfRequest { Type = "context_changed", ContextVersion = 6, Hwnd = 2002, Reason = "focus" });
        Require(!sm.IsEnglishDirectMode, "Expected auto-restored Chinese mode when returning to WeChat");
        Require(snapshotCount > beforeRestoreSnapshots, "Expected SnapshotChanged notification when restoring Chinese mode");

        // 3. TranslationHistoryStore persistence & CSV export
        string tempDir = Path.Combine(Path.GetTempPath(), "TransImeHistoryTest_" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new TranslationHistoryStore(tempDir);
            store.Add("algorithm", "算法", "EN→ZH", "ECDICT", isWord: true);
            store.Add("algorithm", "算法", "EN→ZH", "ECDICT", isWord: true); // duplicate ignored
            store.Add("你好世界", "Hello, world.", "ZH→EN", "LocalNmt", isWord: false);
            Require(store.GetAll().Count == 2, $"Expected 2 deduplicated history entries, got {store.GetAll().Count}");

            var reloaded = new TranslationHistoryStore(tempDir);
            Require(reloaded.GetAll().Count == 2 && reloaded.GetAll()[0].Source == "你好世界", "History persistence failed");

            string csvOut = Path.Combine(tempDir, "export.csv");
            reloaded.ExportCsv(csvOut);
            string csvText = File.ReadAllText(csvOut);
            Require(csvText.Contains("algorithm") && csvText.Contains("Hello, world."), "CSV export missing entries");
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }

        return Task.CompletedTask;
    }

    private static async Task TestTranslationLruCacheAsync()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "TransImeCacheTest_" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new DpapiSecretStore(tempDir);
            store.SaveApiKey("sk-cache-test", DpapiSecretStore.ChannelOpenAi);
            var settings = new AppSettings
            {
                Backend = TranslationBackendKind.OpenAiCompatible,
                ApiBaseUrl = "https://mock.local/v1",
                ModelName = "test-model",
                TimeoutSeconds = 5,
                MaxRetries = 0
            };

            int httpCalls = 0;
            var handler = new StubHttpHandler((_, _) =>
            {
                int n = Interlocked.Increment(ref httpCalls);
                string json = "{\"choices\":[{\"message\":{\"content\":\"Result #" + n + "\"}}]}";
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                };
            });

            using var http = new HttpClient(handler);
            using var openAi = new OpenAiCompatibleTranslationProvider(() => settings, store, http);
            using var azure = new AzureTranslatorProvider(() => settings, store, http);
            using var nmt = new LocalNmtTranslationProvider(tempDir);
            var mock = new MockTranslationProvider();
            var switchable = new SwitchableTranslationProvider(() => settings, mock, openAi, azure, nmt);

            var r1 = await switchable.TranslateAsync(new TranslationRequest(1, "你好", 1), CancellationToken.None);
            Require(r1.Success && r1.TranslatedText == "Result #1" && httpCalls == 1, "First call should hit provider");

            // Second identical call must hit LRU cache (0 additional HTTP calls)
            var r2 = await switchable.TranslateAsync(new TranslationRequest(2, "你好", 1), CancellationToken.None);
            Require(r2.Success && r2.TranslatedText == "Result #1" && httpCalls == 1, $"Expected cache hit, httpCalls={httpCalls}");

            // BypassCache = true (retranslate) must force a fresh call
            var r3 = await switchable.TranslateAsync(new TranslationRequest(3, "你好", 1, BypassCache: true), CancellationToken.None);
            Require(r3.Success && r3.TranslatedText == "Result #2" && httpCalls == 2, $"Expected BypassCache to re-fetch, httpCalls={httpCalls}");
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    private static async Task TestV060FeaturesAsync()
    {
        // 1. Mixed English-dominant text with embedded Chinese "(模糊音)" MUST route to EN->ZH (regression for user screenshot!)
        string mixedEn = "No Fuzzy Pinyin (模糊音) Settings: No UI toggles for common pairs like z/zh, c/ch, s/sh (even though librime supports them).";
        Require(!SelectionTranslationService.IsPrimarilyChinese(mixedEn), "English text with 3 Chinese chars must NOT be classified as Chinese");
        Require(SelectionTranslationService.IsPrimarilyChinese("我在Antigravity里打字"), "Chinese text with 1 English word must be classified as Chinese");

        var dict = new EcdictLocalDictionary();
        var mock = new MockTranslationProvider { Mode = MockTranslationMode.Normal, NormalDelayMs = 15 };
        var svc = new SelectionTranslationService(dict, mock);
        var mixedRes = await svc.TranslateSelectionAsync(mixedEn, CancellationToken.None);
        Require(mixedRes.Success && mixedRes.Engine == SelectionSourceEngine.CloudOrMockEnToZh,
            $"Expected mixed English sentence to route EN->ZH, got {mixedRes.Engine}");

        // 2. DirectChineseCommitByDefault = false restores original draft-first mode
        var settings = new AppSettings { DirectChineseCommitByDefault = false };
        using var sm = new InputSessionStateMachine(new BuiltinPinyinEngine(), mock, () => settings);
        TypePinyin(sm, "nihao");
        var draftSpace = sm.HandleRequest(KeyDown(VK_SPACE));
        Require(!draftSpace.ShouldCommit && sm.GetSnapshot().ChineseDraft == "你好",
            "When DirectChineseCommitByDefault=false, Space must accumulate Chinese in draft instead of committing");

        // Switching DirectChineseCommitByDefault back to true commits immediately
        settings.DirectChineseCommitByDefault = true;
        sm.HandleRequest(KeyDown(VK_ESCAPE)); // clear draft
        TypePinyin(sm, "nihao");
        var directSpace = sm.HandleRequest(KeyDown(VK_SPACE));
        Require(directSpace.ShouldCommit && directSpace.CommitText == "你好",
            "When DirectChineseCommitByDefault=true, Space must commit Chinese immediately");

        // 3. Traditional Chinese conversion & Ctrl+Shift+F toggle
        string trad = ChineseTextHelper.ToTraditionalChinese("欢迎使用输入法");
        Require(trad == "歡迎使用輸入法", $"Expected '歡迎使用輸入法', got '{trad}'");

        var tradToggle = sm.HandleRequest(new TsfRequest { Type = "key_down", VkCode = 'F', Ctrl = true, Shift = true, ContextVersion = 1, Hwnd = 1001 });
        Require(tradToggle.EatKey && sm.IsTraditionalChinese, "Ctrl+Shift+F must enable Traditional Chinese");
        TypePinyin(sm, "shurufa");
        var tradCommit = sm.HandleRequest(KeyDown(VK_SPACE));
        Require(tradCommit.ShouldCommit && tradCommit.CommitText == "輸入法",
            $"Expected Traditional '輸入法', got '{tradCommit.CommitText}'");

        // 4. Smart dynamic candidates (rq -> date, sj -> time, kaixin -> 😄)
        var rq = ChineseTextHelper.GetDynamicCandidates("rq", new DateTime(2026, 12, 10, 22, 15, 0));
        Require(rq.Any(c => c.Text == "2026年12月10日"), "Expected 'rq' to produce formatted Chinese date");
        var emoji = ChineseTextHelper.GetDynamicCandidates("kaixin");
        Require(emoji.Any(c => c.Text == "😄"), "Expected 'kaixin' to produce 😄 emoji");
    }

    private static Task TestV070FeaturesAsync()
    {
        // 1. 'v' mode inline calculator & Chinese number / RMB uppercase
        var numCands = ChineseTextHelper.GetVModeCandidates("v1234");
        Require(numCands.Any(c => c.Text == "一千二百三十四"), "Expected lowercase Chinese '一千二百三十四'");
        Require(numCands.Any(c => c.Text == "壹仟贰佰叁拾肆"), "Expected uppercase Chinese '壹仟贰佰叁拾肆'");
        Require(numCands.Any(c => c.Text == "壹仟贰佰叁拾肆元整"), "Expected RMB uppercase '壹仟贰佰叁拾肆元整'");

        var rmbCands = ChineseTextHelper.GetVModeCandidates("v123.45");
        Require(rmbCands.Any(c => c.Text == "壹佰贰拾叁元肆角伍分"), "Expected RMB '壹佰贰拾叁元肆角伍分'");

        var mathCands = ChineseTextHelper.GetVModeCandidates("v(15+25)*3");
        Require(mathCands.Count >= 2 && mathCands[0].Text == "120" && mathCands[1].Text == "(15+25)*3=120",
            $"Unexpected math candidates: {string.Join(", ", mathCands.Select(c => c.Text))}");

        var powCands = ChineseTextHelper.GetVModeCandidates("v2^10");
        Require(powCands.Any(c => c.Text == "1024"), "Expected 2^10 == 1024");

        // 2. End-to-end 'v' mode through InputSessionStateMachine (v1234 + Space -> 一千二百三十四, v2+3 + Space -> 5)
        var settings = new AppSettings { DirectChineseCommitByDefault = true };
        using var sm = new InputSessionStateMachine(new BuiltinPinyinEngine(), new MockTranslationProvider(), () => settings);
        sm.HandleRequest(KeyDown('V'));
        sm.HandleRequest(KeyDown('1'));
        sm.HandleRequest(KeyDown('2'));
        sm.HandleRequest(KeyDown('3'));
        sm.HandleRequest(KeyDown('4'));
        Require(sm.GetSnapshot().PinyinBuffer == "v1234", $"Expected PinyinBuffer 'v1234', got '{sm.GetSnapshot().PinyinBuffer}'");
        var vCommit = sm.HandleRequest(KeyDown(VK_SPACE));
        Require(vCommit.ShouldCommit && vCommit.CommitText == "一千二百三十四",
            $"Expected v1234 commit '一千二百三十四', got '{vCommit.CommitText}'");

        sm.HandleRequest(KeyDown('V'));
        sm.HandleRequest(KeyDown('2'));
        sm.HandleRequest(new TsfRequest { Type = "key_down", VkCode = 0xBB, Shift = true, ContextVersion = 1, Hwnd = 1001 }); // '+'
        sm.HandleRequest(KeyDown('3'));
        var mathCommit = sm.HandleRequest(KeyDown(VK_SPACE));
        Require(mathCommit.ShouldCommit && mathCommit.CommitText == "5",
            $"Expected v2+3 commit '5', got '{mathCommit.CommitText}'");

        // 3. Vocabulary starring persistence & CSV export
        string tempDir = Path.Combine(Path.GetTempPath(), "TransImeV070Test_" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new TranslationHistoryStore(tempDir);
            store.Add("algorithm", "n. 算法", "EN→ZH", "ECDICT", isWord: true);
            Require(!store.IsStarred("algorithm"), "New history entry should not be starred by default");
            bool starred = store.ToggleStar("algorithm", "n. 算法", "EN→ZH", "ECDICT", isWord: true);
            Require(starred && store.IsStarred("algorithm"), "ToggleStar must mark word as starred");

            var reloaded = new TranslationHistoryStore(tempDir);
            Require(reloaded.IsStarred("algorithm"), "Starred state must persist across restarts");
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }

        return Task.CompletedTask;
    }

    private static async Task TestV080FeaturesAsync()
    {
        // 1. Symbol & circled-number dynamic candidates (jiantou / fuhao / xuhao)
        var arrows = ChineseTextHelper.GetDynamicCandidates("jiantou");
        Require(arrows.Any(c => c.Text == "→") && arrows.Any(c => c.Text == "↓"), "Expected arrow candidates for 'jiantou'");
        var nums = ChineseTextHelper.GetDynamicCandidates("xuhao");
        Require(nums.Any(c => c.Text == "①") && nums.Any(c => c.Text == "⑤"), "Expected circled numbers for 'xuhao'");

        // 2. TranslationHistoryStore.MergeEntries deduplication & star preservation
        string tempDir = Path.Combine(Path.GetTempPath(), "TransImeV080Test_" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new TranslationHistoryStore(tempDir);
            store.Add("latency", "n. 延迟", "EN→ZH", "ECDICT", isWord: true);
            var incoming = new[]
            {
                new HistoryEntry(DateTime.UtcNow, "latency", "n. 延迟", "EN→ZH", "ECDICT", true, IsStarred: true),
                new HistoryEntry(DateTime.UtcNow, "throughput", "n. 吞吐量", "EN→ZH", "ECDICT", true, IsStarred: true)
            };
            int merged = store.MergeEntries(incoming);
            Require(merged == 2, $"Expected 2 merged updates (star upgrade + new item), got {merged}");
            Require(store.IsStarred("latency") && store.IsStarred("throughput"), "Both merged entries must be starred");
            Require(store.GetAll().Count == 2, $"Expected 2 deduplicated entries, got {store.GetAll().Count}");

            // 3. Automatic Cloud -> Offline NMT fallback when Cloud returns HTTP 500
            var secretStore = new DpapiSecretStore(tempDir);
            secretStore.SaveApiKey("sk-fallback-test", DpapiSecretStore.ChannelOpenAi);
            var settings = new AppSettings
            {
                Backend = TranslationBackendKind.OpenAiCompatible,
                ApiBaseUrl = "https://mock.local/v1",
                ModelName = "test-model",
                MaxRetries = 0,
                FallbackToLocalNmtOnCloudError = true
            };

            var failingHandler = new StubHttpHandler((_, _) =>
                new HttpResponseMessage(HttpStatusCode.InternalServerError)
                {
                    Content = new StringContent("{\"error\":\"upstream down\"}", Encoding.UTF8, "application/json")
                });

            string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
            string hostOutDir = Path.Combine(repoRoot, "src", "TransIme.Host", "bin", "Release", "net8.0-windows");
            using var http = new HttpClient(failingHandler);
            using var openAi = new OpenAiCompatibleTranslationProvider(() => settings, secretStore, http);
            using var azure = new AzureTranslatorProvider(() => settings, secretStore, http);
            using var nmt = new LocalNmtTranslationProvider(hostOutDir);
            var switchable = new SwitchableTranslationProvider(() => settings, new MockTranslationProvider(), openAi, azure, nmt);

            if (nmt.IsModelAvailable)
            {
                var fb = await switchable.TranslateAsync(new TranslationRequest(1, "你好世界", 1), CancellationToken.None);
                Require(fb.Success && !string.IsNullOrWhiteSpace(fb.TranslatedText),
                    $"Expected seamless fallback to offline NMT when cloud returned 500, got error: {fb.ErrorMessage}");
            }
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    private static Task TestRawEnglishSymbolCommitAsync()
    {
        // Regression for screenshot: typing "github" then Numpad '.' (0x6E) or regular '.' (0xBE)
        // must NOT leak '.' into the app while leaving "github" stuck in PinyinBuffer!
        var settings = new AppSettings { DirectChineseCommitByDefault = true };
        using var sm = new InputSessionStateMachine(new BuiltinPinyinEngine(), new MockTranslationProvider(), () => settings);

        TypePinyin(sm, "github");
        var testNumpadDot = sm.HandleRequest(new TsfRequest { Type = "test_key_down", VkCode = 0x6E, ContextVersion = 1, Hwnd = 1001 });
        Require(testNumpadDot.EatKey, "Numpad '.' (VK_DECIMAL) must be eaten during active composing session");

        var commitNumpadDot = sm.HandleRequest(new TsfRequest { Type = "key_down", VkCode = 0x6E, ContextVersion = 1, Hwnd = 1001 });
        Require(commitNumpadDot.EatKey && commitNumpadDot.ShouldCommit && commitNumpadDot.CommitText == "github." && !commitNumpadDot.SessionActive,
            $"Expected 'github.' committed together and session Idle, got commit='{commitNumpadDot.CommitText}' active={commitNumpadDot.SessionActive}");

        // Regular '.' after raw English "github" (0 Chinese candidates) must commit ASCII "github." (not "github。")
        TypePinyin(sm, "github");
        var commitDot = sm.HandleRequest(new TsfRequest { Type = "key_down", VkCode = 0xBE, ContextVersion = 1, Hwnd = 1001 });
        Require(commitDot.ShouldCommit && commitDot.CommitText == "github.",
            $"Expected ASCII 'github.' instead of full-width period, got '{commitDot.CommitText}'");

        // '-' after raw English "trans" (0 Chinese candidates) must commit "trans-" instead of being swallowed by PagePrev
        TypePinyin(sm, "trans");
        var commitHyphen = sm.HandleRequest(new TsfRequest { Type = "key_down", VkCode = 0xBD, ContextVersion = 1, Hwnd = 1001 });
        Require(commitHyphen.ShouldCommit && commitHyphen.CommitText == "trans-",
            $"Expected 'trans-', got '{commitHyphen.CommitText}'");

        return Task.CompletedTask;
    }

    private static async Task TestV090FeaturesAsync()
    {
        // 1. CodeNamingFormatter unit checks
        Require(CodeNamingFormatter.Format("The user permission management", CodeNamingStyle.CamelCase) == "userPermissionManagement", "Expected camelCase");
        Require(CodeNamingFormatter.Format("User permission management", CodeNamingStyle.PascalCase) == "UserPermissionManagement", "Expected PascalCase");
        Require(CodeNamingFormatter.Format("User permission management", CodeNamingStyle.SnakeCase) == "user_permission_management", "Expected snake_case");
        Require(CodeNamingFormatter.Format("User permission management", CodeNamingStyle.KebabCase) == "user-permission-management", "Expected kebab-case");
        Require(CodeNamingFormatter.Format("User permission management", CodeNamingStyle.ConstantCase) == "USER_PERMISSION_MANAGEMENT", "Expected CONSTANT_CASE");

        // 2. Ctrl+K code-naming cycle in PreviewReady + Space commit ("你好世界" -> "Hello, world." -> helloWorld / HELLO_WORLD)
        var settings = new AppSettings { DirectChineseCommitByDefault = false };
        var mock = new MockTranslationProvider { Mode = MockTranslationMode.Normal, NormalDelayMs = 15 };
        using var sm = new InputSessionStateMachine(new BuiltinPinyinEngine(), mock, () => settings);

        TypePinyin(sm, "nihao");
        sm.HandleRequest(KeyDown(VK_SPACE));
        TypePinyin(sm, "shijie");
        sm.HandleRequest(KeyDown(VK_TAB));
        await WaitUntilPhaseAsync(sm, SessionPhase.PreviewReady);

        var ctrlK = new TsfRequest { Type = "key_down", VkCode = 'K', Ctrl = true, ContextVersion = 1, Hwnd = 1001 };
        sm.HandleRequest(ctrlK); // camelCase -> "helloWorld"
        Require(sm.GetSnapshot().EnglishPreview == "helloWorld", $"Expected 'helloWorld', got '{sm.GetSnapshot().EnglishPreview}'");
        sm.HandleRequest(ctrlK); // PascalCase -> "HelloWorld"
        Require(sm.GetSnapshot().EnglishPreview == "HelloWorld", $"Expected 'HelloWorld', got '{sm.GetSnapshot().EnglishPreview}'");
        sm.HandleRequest(ctrlK); // snake_case -> "hello_world"
        Require(sm.GetSnapshot().EnglishPreview == "hello_world", $"Expected 'hello_world', got '{sm.GetSnapshot().EnglishPreview}'");
        sm.HandleRequest(ctrlK); // kebab-case -> "hello-world"
        Require(sm.GetSnapshot().EnglishPreview == "hello-world", $"Expected 'hello-world', got '{sm.GetSnapshot().EnglishPreview}'");
        sm.HandleRequest(ctrlK); // CONSTANT_CASE -> "HELLO_WORLD"
        Require(sm.GetSnapshot().EnglishPreview == "HELLO_WORLD", $"Expected 'HELLO_WORLD', got '{sm.GetSnapshot().EnglishPreview}'");
        var commitConst = sm.HandleRequest(KeyDown(VK_SPACE));
        Require(commitConst.ShouldCommit && commitConst.CommitText == "HELLO_WORLD", $"Expected 'HELLO_WORLD' committed, got '{commitConst.CommitText}'");

        // 3. Switching to another window dismisses unfinished Composing popup (no ghost candidate bar!)
        settings.DirectChineseCommitByDefault = true;
        TypePinyin(sm, "nihao");
        Require(sm.GetSnapshot().IsVisible && sm.GetSnapshot().Phase == SessionPhase.Composing, "Should be Composing");
        sm.HandleRequest(new TsfRequest { Type = "context_changed", ContextVersion = 2, Hwnd = 2002, Reason = "focus_changed" });
        Require(!sm.GetSnapshot().IsVisible && sm.GetSnapshot().Phase == SessionPhase.Idle,
            "Switching to a different HWND during Composing must dismiss stale popup");

        // 4. Zero-candidate raw English (simulating real librime on "github") commits "github" cleanly on Space!
        using var smZero = new InputSessionStateMachine(new ZeroCandidateStubEngine(), mock, () => settings);
        TypePinyin(smZero, "github");
        var zeroSpace = smZero.HandleRequest(KeyDown(VK_SPACE));
        Require(zeroSpace.ShouldCommit && zeroSpace.CommitText == "github" && !zeroSpace.SessionActive,
            $"Expected zero-candidate Space to commit 'github' and exit, got commit='{zeroSpace.CommitText}' active={zeroSpace.SessionActive}");
    }

    private static Task TestPerAppModePersistenceAndDefaultAppsAsync()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "TransImeAppModesTest_" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new PerAppModeStore(tempDir);
            var settings = new AppSettings
            {
                EnablePerAppModeMemory = true,
                DefaultEnglishApps = "powershell.exe, cmd"
            };
            string? Resolver(ulong hwnd) => hwnd switch
            {
                1001 => "powershell",
                2002 => "wechat",
                3003 => "workbuddy",
                4004 => "cmd",
                _ => null
            };

            using (var sm1 = new InputSessionStateMachine(new BuiltinPinyinEngine(), new MockTranslationProvider(), () => settings, null, Resolver, store))
            {
                int snapshots = 0;
                sm1.SnapshotChanged += _ => snapshots++;

                // 1. DefaultEnglishApps preset auto-switches powershell to English direct mode + refreshes tray snapshot
                sm1.HandleRequest(new TsfRequest { Type = "context_changed", ContextVersion = 1, Hwnd = 1001, Reason = "focus" });
                Require(sm1.IsEnglishDirectMode, "Expected powershell to auto-enter English mode via DefaultEnglishApps");
                Require(snapshots > 0, "Expected SnapshotChanged when DefaultEnglishApps switched mode");

                // 2. Tray UI switch in WorkBuddy records into persistent per-app memory
                sm1.HandleRequest(new TsfRequest { Type = "context_changed", ContextVersion = 2, Hwnd = 3003, Reason = "focus" });
                sm1.SetInputModeFromUi(englishDirect: false, persistentDraft: false, enToZh: false);
                Require(!sm1.IsEnglishDirectMode, "Expected WorkBuddy switched to Chinese via tray");

                // 3. Explicit user toggle in powershell overrides DefaultEnglishApps preset to Chinese
                sm1.HandleRequest(new TsfRequest { Type = "context_changed", ContextVersion = 3, Hwnd = 1001, Reason = "focus" });
                Require(sm1.IsEnglishDirectMode, "Expected powershell still English via preset");
                sm1.HandleRequest(new TsfRequest { Type = "toggle_ascii_mode", ContextVersion = 3, Hwnd = 1001 });
                Require(!sm1.IsEnglishDirectMode, "Expected explicit toggle to switch powershell to Chinese");

                // 4. Explicit English toggle in WeChat
                sm1.HandleRequest(new TsfRequest { Type = "context_changed", ContextVersion = 4, Hwnd = 2002, Reason = "focus" });
                sm1.SetInputModeFromUi(englishDirect: true, persistentDraft: false, enToZh: false);
            }

            // 5. Simulate full process restart with a brand-new PerAppModeStore + InputSessionStateMachine
            var reloadedStore = new PerAppModeStore(tempDir);
            using (var sm2 = new InputSessionStateMachine(new BuiltinPinyinEngine(), new MockTranslationProvider(), () => settings, null, Resolver, reloadedStore))
            {
                // WeChat remembered as English across restart (even though it was set via tray!)
                sm2.HandleRequest(new TsfRequest { Type = "context_changed", ContextVersion = 1, Hwnd = 2002, Reason = "focus" });
                Require(sm2.IsEnglishDirectMode, "Expected persisted English mode for WeChat after restart");

                // WorkBuddy remembered as Chinese across restart
                sm2.HandleRequest(new TsfRequest { Type = "context_changed", ContextVersion = 2, Hwnd = 3003, Reason = "focus" });
                Require(!sm2.IsEnglishDirectMode, "Expected persisted Chinese mode for WorkBuddy after restart");

                // cmd matches DefaultEnglishApps preset -> auto-switches to English
                sm2.HandleRequest(new TsfRequest { Type = "context_changed", ContextVersion = 3, Hwnd = 4004, Reason = "focus" });
                Require(sm2.IsEnglishDirectMode, "Expected cmd to auto-enter English via DefaultEnglishApps after restart");

                // powershell explicit override (Chinese) takes precedence over DefaultEnglishApps across restart!
                sm2.HandleRequest(new TsfRequest { Type = "context_changed", ContextVersion = 4, Hwnd = 1001, Reason = "focus" });
                Require(!sm2.IsEnglishDirectMode, "Expected persisted explicit Chinese override for powershell to beat DefaultEnglishApps");
            }
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }

        return Task.CompletedTask;
    }

    private static async Task TestV093OptimizationsAsync()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "TransImeV093Test_" + Guid.NewGuid().ToString("N"));
        try
        {
            // 1. SwitchableTranslationProvider cache must isolate different ApiBaseUrls even with same ModelName
            var secretStore = new DpapiSecretStore(tempDir);
            var settings = new AppSettings
            {
                Backend = TranslationBackendKind.OpenAiCompatible,
                ApiBaseUrl = "http://127.0.0.1:11434/v1",
                ModelName = "shared-model",
                MaxRetries = 1,
                TimeoutSeconds = 5,
                FallbackToLocalNmtOnCloudError = false
            };

            int callCount = 0;
            var handler = new StubHttpHandler((req, _) =>
            {
                callCount++;
                string host = req.RequestUri?.Host ?? "";
                if (host == "127.0.0.1" && callCount == 1)
                {
                    // Return HTTP 429 with Retry-After header once to verify Retry-After handling
                    var rateLimit = new HttpResponseMessage((HttpStatusCode)429)
                    {
                        Content = new StringContent("{\"error\":\"rate limited\"}", Encoding.UTF8, "application/json")
                    };
                    rateLimit.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromMilliseconds(200));
                    return rateLimit;
                }
                string reply = req.RequestUri?.Port == 11434 ? "From endpoint A" : "From endpoint B";
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($"{{\"choices\":[{{\"message\":{{\"content\":\"{reply}\"}}}}]}}", Encoding.UTF8, "application/json")
                };
            });

            using var http = new HttpClient(handler);
            using var openAi = new OpenAiCompatibleTranslationProvider(() => settings, secretStore, http);
            using var azure = new AzureTranslatorProvider(() => settings, secretStore, http);
            using var nmt = new LocalNmtTranslationProvider(tempDir);
            var switchable = new SwitchableTranslationProvider(() => settings, new MockTranslationProvider(), openAi, azure, nmt);

            var r1 = await switchable.TranslateAsync(new TranslationRequest(1, "测试端点缓存隔离", 1), CancellationToken.None);
            Require(r1.Success && r1.TranslatedText == "From endpoint A", $"Expected endpoint A after 429 retry, got '{r1.TranslatedText}' ({r1.ErrorMessage})");
            Require(callCount == 2, $"Expected 2 calls (1st 429 + 2nd OK), got {callCount}");

            // Same endpoint should hit cache (no extra HTTP call)
            var r1Cached = await switchable.TranslateAsync(new TranslationRequest(2, "测试端点缓存隔离", 1), CancellationToken.None);
            Require(r1Cached.Success && r1Cached.TranslatedText == "From endpoint A" && callCount == 2,
                $"Expected cache hit on endpoint A, calls={callCount}");

            // Switching ApiBaseUrl with identical ModelName must bypass endpoint A cache!
            settings.ApiBaseUrl = "http://127.0.0.1:22434/v1";
            var r2 = await switchable.TranslateAsync(new TranslationRequest(3, "测试端点缓存隔离", 1), CancellationToken.None);
            Require(r2.Success && r2.TranslatedText == "From endpoint B" && callCount == 3,
                $"Expected fresh call to endpoint B, got '{r2.TranslatedText}' calls={callCount}");

            // 2. Per-app mode Export / Clear / Import roundtrip
            var appStore = new PerAppModeStore(tempDir);
            string? Resolver(ulong hwnd) => hwnd switch { 10 => "code", 20 => "wechat", _ => null };
            using var sm = new InputSessionStateMachine(new BuiltinPinyinEngine(), new MockTranslationProvider(), () => settings, null, Resolver, appStore);
            sm.HandleRequest(new TsfRequest { Type = "context_changed", ContextVersion = 1, Hwnd = 10, Reason = "focus" });
            sm.SetInputModeFromUi(englishDirect: true, persistentDraft: false, enToZh: false);
            var exported = sm.ExportPerAppModes();
            Require(exported.Count == 1 && exported["code"], "Expected exported per-app mode for 'code'");

            int cleared = sm.ClearPerAppModes();
            Require(cleared == 1 && sm.ExportPerAppModes().Count == 0, "Expected ClearPerAppModes to empty remembered modes");

            int imported = sm.ImportPerAppModes(exported);
            Require(imported == 1 && sm.ExportPerAppModes()["code"], "Expected ImportPerAppModes to restore 'code'");
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    private static Task TestV094OptimizationsAsync()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "TransImeV094Test_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempDir);

            // 1. Expanded ECDICT stemmer (doubled -ed, possessives, -er/-est/-ier/-iest) + atomic reload swap
            string csvPath = Path.Combine(tempDir, "mini-ecdict.csv");
            File.WriteAllText(csvPath,
                "word,phonetic,definition,translation,pos,collins,oxford,tag\n" +
                "stop,stɔp,,v. 停止,,,,\n" +
                "commit,kə'mit,,v. 提交,,,,\n" +
                "user,'ju:zə,,n. 用户,,,,\n" +
                "fast,fɑ:st,,adj. 快速的,,,,\n" +
                "easy,'i:zi,,adj. 容易的,,,,\n" +
                "big,big,,adj. 大的,,,,\n",
                new UTF8Encoding(false));

            var dict = new EcdictLocalDictionary();
            Require(dict.LoadFromCsv(csvPath) == 6, "Expected 6 mini-ECDICT entries");
            Require(dict.LookupWord("stopped")?.Word == "stop", "Expected 'stopped' -> 'stop'");
            Require(dict.LookupWord("committed")?.Word == "commit", "Expected 'committed' -> 'commit'");
            Require(dict.LookupWord("user's")?.Word == "user", "Expected \"user's\" -> 'user'");
            Require(dict.LookupWord("faster")?.Word == "fast", "Expected 'faster' -> 'fast'");
            Require(dict.LookupWord("easier")?.Word == "easy", "Expected 'easier' -> 'easy'");
            Require(dict.LookupWord("biggest")?.Word == "big", "Expected 'biggest' -> 'big'");

            // 2. Multi-entry ToggleStar unstarring (unstar must clear ALL entries for that word)
            var history = new TranslationHistoryStore(tempDir);
            history.Add("algorithm", "算法（旧）", "EN→ZH", "ECDICT", isWord: true);
            Require(history.ToggleStar("algorithm", "算法（旧）", "EN→ZH", "ECDICT", isWord: true), "Expected first star -> true");
            history.Add("algorithm", "算法（新）", "EN→ZH", "ECDICT", isWord: true);
            Require(history.GetAll().Count == 2 && history.IsStarred("algorithm"), "Expected 2 entries both starred");
            bool afterUnstar = history.ToggleStar("algorithm", "算法（新）", "EN→ZH", "ECDICT", isWord: true);
            Require(!afterUnstar && !history.IsStarred("algorithm"), "Expected unstar to clear ALL matching entries");
            Require(!File.Exists(Path.Combine(tempDir, "history.json.tmp")), "Atomic history save should leave no .tmp file");

            // 3. Atomic SettingsStore save leaves no .tmp file and roundtrips cleanly
            var settingsStore = new SettingsStore(tempDir);
            var s = new AppSettings { DefaultEnglishApps = "windowsterminal,pwsh", CandidatePageSize = 7 };
            settingsStore.Save(s);
            Require(!File.Exists(Path.Combine(tempDir, "settings.json.tmp")), "Atomic settings save should leave no .tmp file");
            var loadedSettings = settingsStore.Load();
            Require(loadedSettings.DefaultEnglishApps == "windowsterminal,pwsh" && loadedSettings.CandidatePageSize == 7,
                "Atomic SettingsStore roundtrip failed");
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }

        return Task.CompletedTask;
    }

    private static async Task TestV100PreReleaseAuditAsync()
    {
        // 1. Glossary target containing '$' ($100, $HOME, $&, $$) must be restored literally (no regex substitution!)
        var entries = GlossaryHelper.Parse("预算 -> $100\n目录 -> $HOME\n匹配 -> $&\n双元 -> $$");
        var (prot, map) = GlossaryHelper.ProtectTerms("查看目录和预算还有匹配与双元", entries);
        string restored = GlossaryHelper.RestoreTerms(prot, map);
        Require(restored == "查看$HOME和$100还有$&与$$", $"Glossary literal '$' corrupted: got '{restored}'");

        // 2. Acronym boundary splitting in CodeNamingFormatter ("HTTPRequest", "XMLParser", "getURLPath")
        Require(CodeNamingFormatter.Format("HTTPRequest", CodeNamingStyle.SnakeCase) == "http_request",
            $"Expected 'http_request', got '{CodeNamingFormatter.Format("HTTPRequest", CodeNamingStyle.SnakeCase)}'");
        Require(CodeNamingFormatter.Format("HTTPRequest", CodeNamingStyle.CamelCase) == "httpRequest",
            $"Expected 'httpRequest', got '{CodeNamingFormatter.Format("HTTPRequest", CodeNamingStyle.CamelCase)}'");
        Require(CodeNamingFormatter.Format("XMLParser", CodeNamingStyle.KebabCase) == "xml-parser",
            $"Expected 'xml-parser', got '{CodeNamingFormatter.Format("XMLParser", CodeNamingStyle.KebabCase)}'");
        Require(CodeNamingFormatter.Format("getURLPath", CodeNamingStyle.ConstantCase) == "GET_URL_PATH",
            $"Expected 'GET_URL_PATH', got '{CodeNamingFormatter.Format("getURLPath", CodeNamingStyle.ConstantCase)}'");

        // 3. Non-JSON HTTP 200 (e.g. corporate captive portal HTML) must return clean failure without throwing JsonException,
        //    and Azure HTTP 429 must honor Retry-After and succeed on retry.
        string tempDir = Path.Combine(Path.GetTempPath(), "TransImeV100Test_" + Guid.NewGuid().ToString("N"));
        try
        {
            var secretStore = new DpapiSecretStore(tempDir);
            secretStore.SaveApiKey("fake-openai-key", DpapiSecretStore.ChannelOpenAi);
            secretStore.SaveApiKey("fake-azure-key", DpapiSecretStore.ChannelAzure);

            var settings = new AppSettings
            {
                ApiBaseUrl = "https://mock.local/v1",
                ModelName = "test-model",
                AzureEndpoint = "https://mock.azure.local",
                AzureRegion = "eastasia",
                MaxRetries = 1,
                TimeoutSeconds = 5
            };

            var htmlHandler = new StubHttpHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("<html><body>Captive Portal Login</body></html>", Encoding.UTF8, "text/html")
            });
            using (var httpHtml = new HttpClient(htmlHandler))
            using (var openAi = new OpenAiCompatibleTranslationProvider(() => settings, secretStore, httpHtml))
            using (var azure = new AzureTranslatorProvider(() => settings, secretStore, httpHtml))
            {
                var rOpenAi = await openAi.TranslateAsync(new TranslationRequest(1, "测试", 1), CancellationToken.None);
                Require(!rOpenAi.Success && (rOpenAi.ErrorMessage?.Contains("JSON") == true), $"Expected clean JSON error for OpenAI, got: {rOpenAi.ErrorMessage}");

                var rAzure = await azure.TranslateAsync(new TranslationRequest(2, "测试", 1), CancellationToken.None);
                Require(!rAzure.Success && (rAzure.ErrorMessage?.Contains("JSON") == true), $"Expected clean JSON error for Azure, got: {rAzure.ErrorMessage}");
            }

            int azureCalls = 0;
            var azureRetryHandler = new StubHttpHandler((_, _) =>
            {
                azureCalls++;
                if (azureCalls == 1)
                {
                    var rl = new HttpResponseMessage((HttpStatusCode)429) { Content = new StringContent("{}") };
                    rl.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromMilliseconds(200));
                    return rl;
                }
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("[{\"translations\":[{\"text\":\"Hello Azure\"}]}]", Encoding.UTF8, "application/json")
                };
            });
            using (var httpAzure = new HttpClient(azureRetryHandler))
            using (var azure = new AzureTranslatorProvider(() => settings, secretStore, httpAzure))
            {
                var rOk = await azure.TranslateAsync(new TranslationRequest(3, "你好", 1), CancellationToken.None);
                Require(rOk.Success && rOk.TranslatedText == "Hello Azure" && azureCalls == 2,
                    $"Expected Azure 429 Retry-After retry to succeed on 2nd call, got ok={rOk.Success} calls={azureCalls}");
            }
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    private static Task TestV104PagingEnhancementsAsync()
    {
        var mock = new MockTranslationProvider { Mode = MockTranslationMode.Normal, NormalDelayMs = 10 };
        var settings = new AppSettings
        {
            DirectChineseCommitByDefault = true,
            EnableCommaPeriodPaging = false,
            VerticalCandidateLayout = false
        };
        var engine = new PagedStubEngine();
        using var sm = new InputSessionStateMachine(engine, mock, () => settings);

        // 1. When EnableCommaPeriodPaging=false, '.' commits candidate 1 + '。'
        TypePinyin(sm, "miao");
        var dotCommit = sm.HandleRequest(KeyDown(0xBE)); // VK_OEM_PERIOD
        Require(dotCommit.ShouldCommit && dotCommit.CommitText == "秒。",
            $"Expected '.' with comma/period paging OFF to commit '秒。', got '{dotCommit.CommitText}'");

        // 2. When EnableCommaPeriodPaging=true, '.' flips to page 2 and ',' flips back to page 1
        settings.EnableCommaPeriodPaging = true;
        TypePinyin(sm, "miao");
        Require(sm.GetSnapshot().Candidates[0].Text == "秒", "Page 1 first candidate must be '秒'");
        var pageNextDot = sm.HandleRequest(KeyDown(0xBE)); // VK_OEM_PERIOD
        Require(!pageNextDot.ShouldCommit && sm.GetSnapshot().Candidates[0].Text == "妙妙",
            $"Expected '.' to flip to page 2 ('妙妙'), got '{string.Join(",", sm.GetSnapshot().Candidates.Select(c => c.Text))}'");
        var pagePrevComma = sm.HandleRequest(KeyDown(0xBC)); // VK_OEM_COMMA
        Require(!pagePrevComma.ShouldCommit && sm.GetSnapshot().Candidates[0].Text == "秒",
            "Expected ',' to flip back to page 1 ('秒')");

        // 3. In VerticalCandidateLayout=true, VK_RIGHT/VK_LEFT flip pages while VK_DOWN moves index
        settings.VerticalCandidateLayout = true;
        sm.HandleRequest(KeyDown(0x28)); // VK_DOWN
        Require(sm.GetSnapshot().SelectedCandidateIndex == 1, "VK_DOWN in vertical layout must move index to 1");
        sm.HandleRequest(KeyDown(0x27)); // VK_RIGHT
        Require(sm.GetSnapshot().Candidates[0].Text == "妙妙" && sm.GetSnapshot().SelectedCandidateIndex == 0,
            "VK_RIGHT in vertical layout must flip to page 2 and reset index to 0");
        sm.HandleRequest(KeyDown(0x25)); // VK_LEFT
        Require(sm.GetSnapshot().Candidates[0].Text == "秒",
            "VK_LEFT in vertical layout must flip back to page 1");

        // 4. 以词定字: '[' selects first char, ']' selects last char of highlighted multi-char word
        sm.HandleRequest(KeyDown(0xBE)); // flip to page 2 -> "妙妙" / "苗" (let's use a 2-different-char word via Page2[0]="妙苗"?)
        var esc = sm.HandleRequest(KeyDown(VK_ESCAPE));
        Require(esc.EatKey, "Esc must clear composing");

        // Use BuiltinPinyinEngine with "nihao" ("你好", "拟好") to test '[' -> '你' and ']' -> '好'
        using var smWord = new InputSessionStateMachine(new BuiltinPinyinEngine(), mock, () => settings);
        TypePinyin(smWord, "nihao");
        var leftBracket = smWord.HandleRequest(KeyDown(0xDB)); // VK_OEM_4 '['
        Require(leftBracket.ShouldCommit && leftBracket.CommitText == "你",
            $"Expected '[' on '你好' to commit first char '你', got '{leftBracket.CommitText}'");

        TypePinyin(smWord, "nihao");
        var rightBracket = smWord.HandleRequest(KeyDown(0xDD)); // VK_OEM_6 ']'
        Require(rightBracket.ShouldCommit && rightBracket.CommitText == "好",
            $"Expected ']' on '你好' to commit last char '好', got '{rightBracket.CommitText}'");
        return Task.CompletedTask;
    }

    private static async Task TestScreenshotOcrTextProcessorAsync()
    {
        // 1. Wrapped multi-line certificate heading merges cleanly, while smaller key-value line breaks onto new line
        var certLines = new OcrLineInfo[]
        {
            new("OCCUPATIONAL HEALTH AND SAFETY", 32, 50, 860, 42),
            new("MANAGEMENT SYSTEM CERTIFICATE", 45, 140, 845, 42),
            new("CERTIFICATE NO:103925S0003R0S", 180, 210, 460, 24)
        };
        string mergedCert = OcrTextProcessor.MergeOcrLines(certLines);
        string[] mergedParts = mergedCert.Replace("\r\n", "\n").Split('\n');
        Require(mergedParts.Length == 2, $"Expected 2 logical lines after merge, got {mergedParts.Length}: '{mergedCert}'");
        Require(mergedParts[0] == "OCCUPATIONAL HEALTH AND SAFETY MANAGEMENT SYSTEM CERTIFICATE",
            $"Expected wrapped title lines merged, got '{mergedParts[0]}'");
        Require(mergedParts[1] == "CERTIFICATE NO:103925S0003R0S",
            $"Expected smaller key-value line preserved on separate line, got '{mergedParts[1]}'");

        // 2. Paragraph break, bullet list, hyphenation, and CJK line joining
        string dehyphen = OcrTextProcessor.MergeOcrLines([
            new OcrLineInfo("Quality manage-", 0, 0, 200, 20),
            new OcrLineInfo("ment system", 0, 26, 180, 20)
        ]);
        Require(dehyphen == "Quality management system", $"Expected de-hyphenation, got '{dehyphen}'");

        string cjkMerged = OcrTextProcessor.MergeOcrLines([
            new OcrLineInfo("职 业 健 康 安 全", 0, 0, 200, 24),
            new OcrLineInfo("管 理 体 系 证 书", 0, 32, 200, 24)
        ]);
        Require(cjkMerged == "职业健康安全管理体系证书", $"Expected CJK spaces cleaned and lines merged, got '{cjkMerged}'");

        string bulletKept = OcrTextProcessor.MergeOcrLines([
            new OcrLineInfo("First item", 0, 0, 120, 20),
            new OcrLineInfo("• Second item", 0, 24, 140, 20)
        ]);
        Require(bulletKept.Contains('\n'), $"Expected bullet list item on new line, got '{bulletKept}'");

        // 3. Engine/candidate scoring: clean en-US beats garbled zh-Hans "(XEIJPATIONAL" with AND without dictionary
        var miniDict = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "occupational", "health", "and", "safety", "management", "system", "certificate"
        };
        const string cleanEn = "OCCUPATIONAL HEALTH AND SAFETY MANAGEMENT SYSTEM CERTIFICATE";
        const string garbledZh = "(XEIJPATIONAL HEALTH AND SAFETY MANAGEMENT SYSTEM CERTIFICATE";

        double enWithDict = OcrTextProcessor.ScoreCandidate(cleanEn, "en-US", miniDict.Contains);
        double zhWithDict = OcrTextProcessor.ScoreCandidate(garbledZh, "zh-Hans-CN", miniDict.Contains);
        Require(enWithDict > zhWithDict + 30.0,
            $"Expected clean en-US ({enWithDict:F1}) to decisively beat garbled zh-Hans ({zhWithDict:F1})");

        double enNoDict = OcrTextProcessor.ScoreCandidate(cleanEn, "en-US");
        double zhNoDict = OcrTextProcessor.ScoreCandidate(garbledZh, "zh-Hans-CN");
        Require(enNoDict > zhNoDict + 20.0,
            $"Expected clean en-US ({enNoDict:F1}) to beat garbled zh-Hans ({zhNoDict:F1}) even without dictionary");

        // Isolated CJK hallucination ("口CCUPATIONAL") must lose to clean en-US
        double hallucinatedCjk = OcrTextProcessor.ScoreCandidate("口CCUPATIONAL HEALTH AND SAFETY", "zh-Hans-CN", miniDict.Contains);
        double cleanShortEn = OcrTextProcessor.ScoreCandidate("OCCUPATIONAL HEALTH AND SAFETY", "en-US", miniDict.Contains);
        Require(cleanShortEn > hallucinatedCjk,
            $"Expected clean en-US ({cleanShortEn:F1}) to beat isolated CJK hallucination ({hallucinatedCjk:F1})");

        // Pure Chinese and mixed CJK+EN must still pick zh-Hans over en-US
        double pureZh = OcrTextProcessor.ScoreCandidate("职业健康安全管理体系证书", "zh-Hans-CN", miniDict.Contains);
        double enOnZh = OcrTextProcessor.ScoreCandidate("lH| R#A T2M", "en-US", miniDict.Contains);
        Require(pureZh > enOnZh + 40.0, $"Expected zh-Hans ({pureZh:F1}) to beat en-US gibberish ({enOnZh:F1}) on Chinese text");

        double mixedZh = OcrTextProcessor.ScoreCandidate("ISO 45001 职业健康安全管理体系", "zh-Hans-CN", miniDict.Contains);
        double mixedEn = OcrTextProcessor.ScoreCandidate("ISO 45001 1H3M T2A", "en-US", miniDict.Contains);
        Require(mixedZh > mixedEn + 30.0, $"Expected zh-Hans ({mixedZh:F1}) to win on mixed CJK+EN ({mixedEn:F1})");

        // 4. Retry trigger detection
        Require(OcrTextProcessor.NeedsEnhancedRetry(garbledZh, miniDict.Contains),
            "Garbled '(XEIJPATIONAL...' must trigger enhanced grayscale retry");
        Require(!OcrTextProcessor.NeedsEnhancedRetry(cleanEn, miniDict.Contains),
            "Clean dictionary-verified English must NOT need retry");
        Require(!OcrTextProcessor.NeedsEnhancedRetry("Occupational health (and safety)", miniDict.Contains),
            "Balanced multi-word parentheticals must NOT falsely trigger retry");

        // 5. ALL-CAPS normalization for translation (preserves acronyms, serials, and normal casing)
        string normTitle = OcrTextProcessor.NormalizeAllCapsForTranslation(cleanEn);
        Require(normTitle == "Occupational health and safety management system certificate",
            $"Unexpected ALL-CAPS normalization: '{normTitle}'");

        string normWithAcronym = OcrTextProcessor.NormalizeAllCapsForTranslation("ISO 45001 OCCUPATIONAL HEALTH AND SAFETY");
        Require(normWithAcronym == "ISO 45001 occupational health and safety",
            $"Expected ISO and 45001 preserved, got '{normWithAcronym}'");

        Require(OcrTextProcessor.NormalizeAllCapsForTranslation("HTTP API JSON") == "HTTP API JSON",
            "Short technical acronyms must stay uppercase");
        Require(OcrTextProcessor.NormalizeAllCapsForTranslation("Normal Mixed Case Text.") == "Normal Mixed Case Text.",
            "Normal mixed-case text must be untouched");

        // 6. End-to-end SelectionTranslationService sends sentence-case to translator while preserving SourceEnglish
        string? capturedTranslateInput = null;
        var stubTranslator = new CapturingTranslator(req =>
        {
            capturedTranslateInput = req.SourceText;
            return new TranslationResult(req.RequestId, true, "职业健康安全管理体系证书");
        });
        var selSvc = new SelectionTranslationService(new EcdictLocalDictionary(), stubTranslator);
        var selRes = await selSvc.TranslateSelectionAsync(cleanEn, CancellationToken.None);
        Require(selRes.Success && selRes.SourceEnglish == cleanEn,
            "Popup SourceEnglish must preserve original uppercase OCR text");
        Require(capturedTranslateInput == "Occupational health and safety management system certificate",
            $"Translator must receive normalized sentence-case input, got '{capturedTranslateInput}'");
    }

    private sealed class CapturingTranslator : ITranslationProvider
    {
        private readonly Func<TranslationRequest, TranslationResult> _handler;
        public CapturingTranslator(Func<TranslationRequest, TranslationResult> handler) => _handler = handler;
        public string ProviderName => "CapturingStub";
        public Task<TranslationResult> TranslateAsync(TranslationRequest request, CancellationToken cancellationToken)
            => Task.FromResult(_handler(request));
    }

    private sealed class PagedStubEngine : IChineseInputEngine
    {
        private static readonly CandidateItem[] Page1 = [new("秒", 4), new("妙", 4)];
        private static readonly CandidateItem[] Page2 = [new("妙妙", 4), new("苗", 4)];
        private int _page;

        public string EngineName => "PagedStub";
        public string PinyinBuffer { get; private set; } = string.Empty;
        public IReadOnlyList<CandidateItem> Candidates => string.IsNullOrEmpty(PinyinBuffer) ? [] : (_page == 0 ? Page1 : Page2);
        public bool FeedAsciiLetter(char c) { PinyinBuffer += char.ToLowerInvariant(c); _page = 0; return true; }
        public bool Backspace() { if (PinyinBuffer.Length == 0) return false; PinyinBuffer = PinyinBuffer[..^1]; return true; }
        public bool PageNext() { if (_page >= 1) return false; _page++; return true; }
        public bool PagePrev() { if (_page <= 0) return false; _page--; return true; }
        public string? SelectCandidate(int index)
        {
            var list = Candidates;
            if (index < 0 || index >= list.Count) return null;
            string text = list[index].Text;
            Clear();
            return text;
        }
        public void Clear() { PinyinBuffer = string.Empty; _page = 0; }
        public void Dispose() { }
    }

    private sealed class ZeroCandidateStubEngine : IChineseInputEngine
    {
        public string EngineName => "ZeroCandStub";
        public string PinyinBuffer { get; private set; } = string.Empty;
        public IReadOnlyList<CandidateItem> Candidates => [];
        public bool FeedAsciiLetter(char c) { PinyinBuffer += char.ToLowerInvariant(c); return true; }
        public bool Backspace() { if (PinyinBuffer.Length == 0) return false; PinyinBuffer = PinyinBuffer[..^1]; return true; }
        public bool PageNext() => false;
        public bool PagePrev() => false;
        public string? SelectCandidate(int index) => null;
        public void Clear() => PinyinBuffer = string.Empty;
        public void Dispose() { }
    }
}
