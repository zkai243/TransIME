using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace TransIme.Core.Translation;

/// <summary>
/// Built-in offline Neural Machine Translation provider powered by CTranslate2 int8 + SentencePiece.
/// Runs a persistent, lazy-loaded local worker process (no internet, no API key required).
/// Supports both Chinese -> English and English -> Chinese.
/// </summary>
public sealed class LocalNmtTranslationProvider : ITranslationProvider, IDisposable
{
    private const long IdleShutdownMs = 15 * 60 * 1000; // Reclaim RAM after 15 min idle
    private readonly string _workerScriptPath;
    private readonly string _modelsRootDir;
    private readonly string _appBaseDir;
    private readonly SemaphoreSlim _ioLock = new(1, 1);
    private readonly Timer _idleTimer;

    private Process? _workerProcess;
    private StreamWriter? _stdin;
    private StreamReader? _stdout;
    private Task<string?>? _pendingReadTask;
    private IntPtr _jobHandle;
    private long _lastUsedTick;
    private string _lastStderrLine = string.Empty;
    private bool _disposed;

    public string ProviderName => "本地离线翻译 (内置 CTranslate2)";

    public bool IsModelAvailable =>
        File.Exists(_workerScriptPath) &&
        Directory.Exists(Path.Combine(_modelsRootDir, "zh_en")) &&
        Directory.Exists(Path.Combine(_modelsRootDir, "en_zh"));

    public LocalNmtTranslationProvider(string? baseDirectory = null)
    {
        _appBaseDir = baseDirectory ?? AppContext.BaseDirectory;
        _workerScriptPath = Path.Combine(_appBaseDir, "nmt", "nmt_worker.py");
        _modelsRootDir = Path.Combine(_appBaseDir, "nmt-models");
        _idleTimer = new Timer(_ => TryReclaimIdleWorker(), null, TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(2));
    }

    private void TryReclaimIdleWorker()
    {
        if (_disposed || _workerProcess == null) return;
        long lastTick = Interlocked.Read(ref _lastUsedTick);
        if (lastTick == 0 || (Environment.TickCount64 - lastTick) < IdleShutdownMs) return;

        if (!_ioLock.Wait(0)) return;
        try
        {
            if (!_disposed && _workerProcess != null &&
                (Environment.TickCount64 - Interlocked.Read(ref _lastUsedTick)) >= IdleShutdownMs)
            {
                RestartWorker();
            }
        }
        catch { }
        finally
        {
            _ioLock.Release();
        }
    }

    /// <summary>
    /// Silently pre-warms BOTH zh_en and en_zh CTranslate2 models in the background so the first
    /// Tab translation in either direction responds in ~60 ms instead of cold loading.
    /// </summary>
    public async Task WarmupAsync(CancellationToken cancellationToken = default)
    {
        if (!IsModelAvailable || _disposed) return;
        try
        {
            await TranslateAsync(new TranslationRequest(-1, "你好", 0, TranslationDirection.ZhToEn), cancellationToken);
            await TranslateAsync(new TranslationRequest(-2, "hello", 0, TranslationDirection.EnToZh), cancellationToken);
        }
        catch { }
    }

    public async Task<TranslationResult> TranslateAsync(
        TranslationRequest request,
        CancellationToken cancellationToken)
    {
        if (!IsModelAvailable)
        {
            return new TranslationResult(
                request.RequestId,
                Success: false,
                TranslatedText: string.Empty,
                ErrorMessage: "本地离线翻译模型未就绪（请确认 nmt-models 目录存在）");
        }

        await _ioLock.WaitAsync(cancellationToken);
        try
        {
            Interlocked.Exchange(ref _lastUsedTick, Environment.TickCount64);
            EnsureWorkerStarted();

            string dir = request.Direction == TranslationDirection.EnToZh ? "en2zh" : "zh2en";
            string reqJson = JsonSerializer.Serialize(new
            {
                id = request.RequestId,
                dir,
                text = request.SourceText
            });

            await _stdin!.WriteLineAsync(reqJson.AsMemory(), cancellationToken);
            await _stdin.FlushAsync(cancellationToken);

            // Read loop drains any stale responses from previously cancelled requests without
            // corrupting StreamReader state or forcing an expensive model reload.
            while (true)
            {
                _pendingReadTask ??= _stdout!.ReadLineAsync();

                string? respLine;
                try
                {
                    respLine = await _pendingReadTask.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
                }
                catch (TimeoutException)
                {
                    RestartWorker();
                    return new TranslationResult(
                        request.RequestId,
                        Success: false,
                        TranslatedText: string.Empty,
                        ErrorMessage: "本地离线翻译响应超时，已自动重启引擎，请重试（草稿已保留）");
                }

                _pendingReadTask = null;

                if (string.IsNullOrWhiteSpace(respLine))
                {
                    string diag = BuildWorkerExitDiagnostic();
                    RestartWorker();
                    return new TranslationResult(
                        request.RequestId,
                        Success: false,
                        TranslatedText: string.Empty,
                        ErrorMessage: diag);
                }

                using var doc = JsonDocument.Parse(respLine);
                if (doc.RootElement.TryGetProperty("id", out var idProp) &&
                    idProp.ValueKind == JsonValueKind.Number &&
                    idProp.TryGetInt64(out long respId) &&
                    respId != request.RequestId)
                {
                    // Discard stale response belonging to an earlier cancelled request
                    continue;
                }

                bool ok = doc.RootElement.TryGetProperty("ok", out var okProp) && okProp.GetBoolean();
                if (ok && doc.RootElement.TryGetProperty("text", out var textProp))
                {
                    return new TranslationResult(
                        request.RequestId,
                        Success: true,
                        TranslatedText: textProp.GetString() ?? string.Empty);
                }

                string err = doc.RootElement.TryGetProperty("error", out var errProp)
                    ? (errProp.GetString() ?? "未知错误")
                    : "离线翻译失败";

                return new TranslationResult(
                    request.RequestId,
                    Success: false,
                    TranslatedText: string.Empty,
                    ErrorMessage: $"本地离线翻译异常：{err}");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            RestartWorker();
            return new TranslationResult(
                request.RequestId,
                Success: false,
                TranslatedText: string.Empty,
                ErrorMessage: $"本地离线翻译失败：{ex.Message}（草稿已保留）");
        }
        finally
        {
            _ioLock.Release();
        }
    }

    private void EnsureWorkerStarted()
    {
        if (_workerProcess is { HasExited: false } && _stdin != null && _stdout != null)
        {
            return;
        }

        RestartWorker();

        // Prefer bundled portable python if present next to app, else fall back to system python
        string bundledPy = Path.Combine(_appBaseDir, "python-embed", "python.exe");
        string fallbackBundledPy = Path.Combine(AppContext.BaseDirectory, "python-embed", "python.exe");
        string pythonExe = File.Exists(bundledPy)
            ? bundledPy
            : (File.Exists(fallbackBundledPy) ? fallbackBundledPy : "python");

        var psi = new ProcessStartInfo
        {
            FileName = pythonExe,
            Arguments = $"-u \"{_workerScriptPath}\" \"{_modelsRootDir}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false)
        };

        _lastStderrLine = string.Empty;
        var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start local NMT worker process.");
        // Continuously drain stderr asynchronously so OS pipe buffer (4 KB) can never fill and deadlock Python
        proc.ErrorDataReceived += (_, args) =>
        {
            if (!string.IsNullOrWhiteSpace(args.Data))
            {
                _lastStderrLine = args.Data.Trim();
            }
        };
        proc.BeginErrorReadLine();

        TryAssignProcessToKillOnCloseJob(proc.Handle);

        _workerProcess = proc;
        _stdin = proc.StandardInput;
        _stdout = proc.StandardOutput;
        _pendingReadTask = null;
    }

    private string BuildWorkerExitDiagnostic()
    {
        int? exitCode = null;
        try
        {
            if (_workerProcess is { HasExited: true })
            {
                exitCode = _workerProcess.ExitCode;
            }
        }
        catch { }

        string stderr = _lastStderrLine;
        bool isMissingDll =
            exitCode == unchecked((int)0xC0000135) ||
            stderr.Contains("DLL load failed", StringComparison.OrdinalIgnoreCase) ||
            stderr.Contains("vcruntime", StringComparison.OrdinalIgnoreCase) ||
            stderr.Contains("ImportError", StringComparison.OrdinalIgnoreCase);

        if (isMissingDll)
        {
            return "本地离线翻译引擎缺少系统运行库（请安装微软 VC++ 2015–2022 x64 运行库，或先切换至云端 API）";
        }

        return exitCode.HasValue
            ? $"本地离线翻译引擎意外退出（code={exitCode.Value}），已自动重启，请重试（草稿已保留）"
            : "本地离线翻译引擎无响应，已自动重启，请重试（草稿已保留）";
    }

    private void TryAssignProcessToKillOnCloseJob(IntPtr processHandle)
    {
        try
        {
            if (_jobHandle == IntPtr.Zero)
            {
                IntPtr job = CreateJobObjectW(IntPtr.Zero, null);
                if (job != IntPtr.Zero)
                {
                    var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
                    info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
                    int size = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
                    if (SetInformationJobObject(job, JobObjectExtendedLimitInformation, ref info, (uint)size))
                    {
                        _jobHandle = job;
                    }
                    else
                    {
                        CloseHandle(job);
                    }
                }
            }

            if (_jobHandle != IntPtr.Zero)
            {
                AssignProcessToJobObject(_jobHandle, processHandle);
            }
        }
        catch
        {
            // Best-effort guard; normal RestartWorker/Dispose still terminates child process.
        }
    }

    private void RestartWorker()
    {
        _pendingReadTask = null;
        try { _stdin?.Dispose(); } catch { }
        try { _stdout?.Dispose(); } catch { }
        if (_workerProcess != null)
        {
            try
            {
                if (!_workerProcess.HasExited)
                {
                    _workerProcess.Kill(entireProcessTree: true);
                }
            }
            catch { }
            _workerProcess.Dispose();
        }
        _stdin = null;
        _stdout = null;
        _workerProcess = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _idleTimer.Dispose(); } catch { }
        RestartWorker();
        if (_jobHandle != IntPtr.Zero)
        {
            CloseHandle(_jobHandle);
            _jobHandle = IntPtr.Zero;
        }
        _ioLock.Dispose();
    }

    private const int JobObjectExtendedLimitInformation = 9;
    private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x00002000;

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize;
        public nuint MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public nuint ProcessMemoryLimit;
        public nuint JobMemoryLimit;
        public nuint PeakProcessMemoryUsed;
        public nuint PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObjectW(IntPtr lpJobAttributes, string? lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(
        IntPtr hJob,
        int jobObjectInfoClass,
        ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION lpJobObjectInfo,
        uint cbJobObjectInfoLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);
}
