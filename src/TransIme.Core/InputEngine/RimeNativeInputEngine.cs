using System.Runtime.InteropServices;
using System.Text;

namespace TransIme.Core.InputEngine;

/// <summary>
/// Thread-safe P/Invoke adapter for librime (rime.dll, BSD-3-Clause).
/// Automatically usable once rime.dll and Rime schema data are placed in the runtime directory.
/// </summary>
public sealed class RimeNativeInputEngine : IChineseInputEngine
{
    private const string RimeDll = "rime.dll";
    private readonly string _sharedDataDir;
    private readonly string _userDataDir;
    private readonly object _rimeLock = new();
    private nuint _sessionId;
    private string _currentSchemaId;
    private int _pageSize = 5;
    private string _pinyin = string.Empty;
    private List<CandidateItem> _candidates = [];
    private bool _disposed;

    public string EngineName
    {
        get
        {
            lock (_rimeLock)
            {
                return _currentSchemaId == "transime_flypy"
                    ? "librime (小鹤双拼 · 简体)"
                    : "librime (简体全拼)";
            }
        }
    }

    public string CurrentSchemaId
    {
        get { lock (_rimeLock) return _currentSchemaId; }
    }

    public string UserDataDir => _userDataDir;

    public string PinyinBuffer
    {
        get { lock (_rimeLock) return _pinyin; }
    }

    public IReadOnlyList<CandidateItem> Candidates
    {
        get { lock (_rimeLock) return _candidates.ToArray(); }
    }

    public static bool IsAvailable(string baseDirectory)
    {
        return File.Exists(Path.Combine(baseDirectory, RimeDll));
    }

    public RimeNativeInputEngine(string sharedDataDir, string userDataDir, string schemaId = "transime_pinyin", int initialPageSize = 5)
    {
        _sharedDataDir = sharedDataDir;
        _userDataDir = userDataDir;
        _currentSchemaId = string.IsNullOrWhiteSpace(schemaId) ? "transime_pinyin" : schemaId;
        _pageSize = Math.Clamp(initialPageSize, 5, 9);

        Directory.CreateDirectory(userDataDir);
        EnsureUserCustomDictExists(userDataDir);
        EnsureInitialPageSizeCustomYaml(userDataDir, _pageSize);

        var traits = CreateTraits(sharedDataDir, userDataDir);
        RimeSetup(ref traits);
        RimeInitialize(ref traits);
        if (RimeStartMaintenance(1) != 0)
        {
            RimeJoinMaintenanceThread();
        }
        _sessionId = RimeCreateSession();
        if (_sessionId != 0)
        {
            RimeSelectSchema(_sessionId, _currentSchemaId);
        }
    }

    public bool SwitchSchema(string schemaId)
    {
        lock (_rimeLock)
        {
            if (_disposed || _sessionId == 0 || string.IsNullOrWhiteSpace(schemaId)) return false;
            ClearLocked();
            bool ok = RimeSelectSchema(_sessionId, schemaId) != 0;
            if (ok)
            {
                _currentSchemaId = schemaId;
            }
            return ok;
        }
    }

    /// <summary>
    /// Imports a Rime .dict.yaml or tab-separated "词条\t拼音[\t权重]" .txt dictionary file
    /// into %LOCALAPPDATA%\TransIME\rime-user\user_custom.dict.yaml and redeploys librime.
    /// </summary>
    public int ImportCustomDictionary(string sourceFilePath)
    {
        if (!File.Exists(sourceFilePath)) return 0;

        var newLines = new List<string>();
        bool inYamlHeader = false;
        bool sawHeaderEnd = false;

        foreach (string rawLine in File.ReadLines(sourceFilePath))
        {
            string line = rawLine.Trim();
            if (string.IsNullOrEmpty(line) || line.StartsWith('#')) continue;
            if (line == "---") { inYamlHeader = true; continue; }
            if (line == "...") { inYamlHeader = false; sawHeaderEnd = true; continue; }
            if (inYamlHeader && !sawHeaderEnd) continue;

            // Accept standard Rime tab-separated entries (word\tpinyin[\tweight])
            if (line.Contains('\t'))
            {
                newLines.Add(line);
            }
            else
            {
                // Also accept space-separated "词条 拼音"
                int idx = line.IndexOf(' ');
                if (idx > 0 && idx < line.Length - 1)
                {
                    string word = line[..idx].Trim();
                    string code = line[(idx + 1)..].Trim();
                    if (!string.IsNullOrEmpty(word) && !string.IsNullOrEmpty(code))
                    {
                        newLines.Add($"{word}\t{code}\t1000");
                    }
                }
            }
        }

        if (newLines.Count > 0)
        {
            lock (_rimeLock)
            {
                if (_disposed) return 0;
                EnsureUserCustomDictExists(_userDataDir);
                string targetPath = Path.Combine(_userDataDir, "user_custom.dict.yaml");
                File.AppendAllLines(targetPath, newLines, new UTF8Encoding(false));
                RedeployLocked();
            }
        }

        return newLines.Count;
    }

    public void ConfigurePreferences(bool fuzzyPinyin, int pageSize)
    {
        lock (_rimeLock)
        {
            if (_disposed) return;
            _pageSize = Math.Clamp(pageSize, 5, 9);

            string defaultCustomPath = Path.Combine(_userDataDir, "default.custom.yaml");
            File.WriteAllText(defaultCustomPath, BuildDefaultCustomYaml(_pageSize), new UTF8Encoding(false));

            string pinyinCustomPath = Path.Combine(_userDataDir, "transime_pinyin.custom.yaml");
            if (fuzzyPinyin)
            {
                string fuzzyYaml = """
patch:
  speller/algebra/+:
    - derive/^([zcs])h/$1/
    - derive/^([zcs])([^h])/$1h$2/
    - derive/^l/n/
    - derive/^n/l/
    - derive/([aei])n$/$1ng/
    - derive/([aei])ng$/$1n/
""";
                File.WriteAllText(pinyinCustomPath, fuzzyYaml, new UTF8Encoding(false));
            }
            else if (File.Exists(pinyinCustomPath))
            {
                try { File.Delete(pinyinCustomPath); } catch { }
            }

            RedeployLocked();
        }
    }

    public void Redeploy()
    {
        lock (_rimeLock)
        {
            if (_disposed) return;
            RedeployLocked();
        }
    }

    private void RedeployLocked()
    {
        ClearLocked();
        if (_sessionId != 0)
        {
            RimeDestroySession(_sessionId);
            _sessionId = 0;
        }
        RimeFinalize();

        var traits = CreateTraits(_sharedDataDir, _userDataDir);
        RimeInitialize(ref traits);
        if (RimeStartMaintenance(1) != 0)
        {
            RimeJoinMaintenanceThread();
        }
        _sessionId = RimeCreateSession();
        if (_sessionId != 0)
        {
            RimeSelectSchema(_sessionId, _currentSchemaId);
        }
    }

    private static void EnsureUserCustomDictExists(string userDataDir)
    {
        string path = Path.Combine(userDataDir, "user_custom.dict.yaml");
        if (!File.Exists(path))
        {
            File.WriteAllText(path,
                "# TransIME user custom dictionary\n---\nname: user_custom\nversion: \"1.0\"\nsort: by_weight\n...\n",
                new UTF8Encoding(false));
        }
    }

    private static string BuildDefaultCustomYaml(int pageSize) =>
        $"patch:\n  schema_list:\n    - schema: transime_pinyin\n    - schema: transime_flypy\n  \"menu/page_size\": {pageSize}\n";

    private static void EnsureInitialPageSizeCustomYaml(string userDataDir, int pageSize)
    {
        try
        {
            string defaultCustomPath = Path.Combine(userDataDir, "default.custom.yaml");
            string desiredYaml = BuildDefaultCustomYaml(pageSize);
            if (!File.Exists(defaultCustomPath) || File.ReadAllText(defaultCustomPath) != desiredYaml)
            {
                File.WriteAllText(defaultCustomPath, desiredYaml, new UTF8Encoding(false));
            }
        }
        catch
        {
        }
    }

    private static RimeTraits CreateTraits(string sharedDataDir, string userDataDir) => new()
    {
        DataSize = Marshal.SizeOf<RimeTraits>() - sizeof(int),
        SharedDataDir = sharedDataDir,
        UserDataDir = userDataDir,
        DistributionName = "TransIME",
        DistributionCodeName = "TransIME",
        DistributionVersion = "1.0.0",
        AppName = "rime.transime"
    };

    public bool FeedAsciiLetter(char c)
    {
        lock (_rimeLock)
        {
            if (_disposed || _sessionId == 0 || !char.IsAsciiLetter(c)) return false;
            bool handled = RimeProcessKey(_sessionId, char.ToLowerInvariant(c), 0) != 0;
            RefreshContextLocked();
            return handled;
        }
    }

    public bool Backspace()
    {
        lock (_rimeLock)
        {
            if (_disposed || _sessionId == 0 || string.IsNullOrEmpty(_pinyin)) return false;
            bool handled = RimeProcessKey(_sessionId, 0xff08, 0) != 0; // XK_BackSpace
            RefreshContextLocked();
            return handled;
        }
    }

    public bool PageNext()
    {
        lock (_rimeLock)
        {
            if (_disposed || _sessionId == 0 || string.IsNullOrEmpty(_pinyin)) return false;
            bool handled = RimeProcessKey(_sessionId, 0xff56, 0) != 0; // XK_Page_Down
            RefreshContextLocked();
            return handled;
        }
    }

    public bool PagePrev()
    {
        lock (_rimeLock)
        {
            if (_disposed || _sessionId == 0 || string.IsNullOrEmpty(_pinyin)) return false;
            bool handled = RimeProcessKey(_sessionId, 0xff55, 0) != 0; // XK_Page_Up
            RefreshContextLocked();
            return handled;
        }
    }

    public string? SelectCandidate(int index)
    {
        lock (_rimeLock)
        {
            if (_disposed || _sessionId == 0 || index < 0 || index >= _candidates.Count) return null;
            RimeSelectCandidateOnCurrentPage(_sessionId, (nuint)index);

            string? committed = ReadCommitTextLocked();
            RefreshContextLocked();
            return committed;
        }
    }

    public void Clear()
    {
        lock (_rimeLock)
        {
            if (_disposed) return;
            ClearLocked();
        }
    }

    private void ClearLocked()
    {
        if (_sessionId != 0)
        {
            RimeClearComposition(_sessionId);
        }
        _pinyin = string.Empty;
        _candidates.Clear();
    }

    private string? ReadCommitTextLocked()
    {
        var commit = new RimeCommit { DataSize = Marshal.SizeOf<RimeCommit>() - sizeof(int) };
        if (RimeGetCommit(_sessionId, ref commit) != 0)
        {
            try
            {
                return commit.Text != IntPtr.Zero ? Marshal.PtrToStringUTF8(commit.Text) : null;
            }
            finally
            {
                RimeFreeCommit(ref commit);
            }
        }
        return null;
    }

    private void RefreshContextLocked()
    {
        _candidates = [];
        _pinyin = string.Empty;

        var ctx = new RimeContext { DataSize = Marshal.SizeOf<RimeContext>() - sizeof(int) };
        if (RimeGetContext(_sessionId, ref ctx) != 0)
        {
            try
            {
                if (ctx.Composition.Preedit != IntPtr.Zero)
                {
                    _pinyin = Marshal.PtrToStringUTF8(ctx.Composition.Preedit) ?? string.Empty;
                }

                if (ctx.Menu.NumCandidates > 0 && ctx.Menu.Candidates != IntPtr.Zero)
                {
                    int stride = Marshal.SizeOf<RimeCandidate>();
                    int count = Math.Min(ctx.Menu.NumCandidates, _pageSize);
                    for (int i = 0; i < count; i++)
                    {
                        var cand = Marshal.PtrToStructure<RimeCandidate>(ctx.Menu.Candidates + i * stride);
                        string? text = cand.Text != IntPtr.Zero ? Marshal.PtrToStringUTF8(cand.Text) : null;
                        if (!string.IsNullOrEmpty(text))
                        {
                            _candidates.Add(new CandidateItem(text, _pinyin.Length));
                        }
                    }
                }
            }
            finally
            {
                RimeFreeContext(ref ctx);
            }
        }
    }

    public void Dispose()
    {
        lock (_rimeLock)
        {
            if (_disposed) return;
            _disposed = true;
            if (_sessionId != 0)
            {
                RimeDestroySession(_sessionId);
                _sessionId = 0;
            }
            RimeFinalize();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RimeTraits
    {
        public int DataSize;
        [MarshalAs(UnmanagedType.LPUTF8Str)] public string SharedDataDir;
        [MarshalAs(UnmanagedType.LPUTF8Str)] public string UserDataDir;
        [MarshalAs(UnmanagedType.LPUTF8Str)] public string DistributionName;
        [MarshalAs(UnmanagedType.LPUTF8Str)] public string DistributionCodeName;
        [MarshalAs(UnmanagedType.LPUTF8Str)] public string DistributionVersion;
        [MarshalAs(UnmanagedType.LPUTF8Str)] public string AppName;
        public int MinLogLevel;
        [MarshalAs(UnmanagedType.LPUTF8Str)] public string? LogDir;
        [MarshalAs(UnmanagedType.LPUTF8Str)] public string? PrebuiltDataDir;
        [MarshalAs(UnmanagedType.LPUTF8Str)] public string? StagingDir;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RimeCommit
    {
        public int DataSize;
        public IntPtr Text;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RimeComposition
    {
        public int Length;
        public int CursorPos;
        public int SelStart;
        public int SelEnd;
        public IntPtr Preedit;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RimeCandidate
    {
        public IntPtr Text;
        public IntPtr Comment;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RimeMenu
    {
        public int PageSize;
        public int PageNo;
        public int IsLastPage;
        public int HighlightedCandidateIndex;
        public int NumCandidates;
        public IntPtr Candidates;
        public IntPtr SelectKeys;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RimeContext
    {
        public int DataSize;
        public RimeComposition Composition;
        public RimeMenu Menu;
        public IntPtr CommitTextPreview;
        public IntPtr SelectLabels;
    }

    [DllImport(RimeDll, CallingConvention = CallingConvention.Cdecl)]
    private static extern void RimeSetup(ref RimeTraits traits);

    [DllImport(RimeDll, CallingConvention = CallingConvention.Cdecl)]
    private static extern void RimeInitialize(ref RimeTraits traits);

    [DllImport(RimeDll, CallingConvention = CallingConvention.Cdecl)]
    private static extern void RimeFinalize();

    [DllImport(RimeDll, CallingConvention = CallingConvention.Cdecl)]
    private static extern int RimeStartMaintenance(int fullCheck);

    [DllImport(RimeDll, CallingConvention = CallingConvention.Cdecl)]
    private static extern void RimeJoinMaintenanceThread();

    [DllImport(RimeDll, CallingConvention = CallingConvention.Cdecl)]
    private static extern int RimeSelectSchema(nuint sessionId, [MarshalAs(UnmanagedType.LPUTF8Str)] string schemaId);

    [DllImport(RimeDll, CallingConvention = CallingConvention.Cdecl)]
    private static extern nuint RimeCreateSession();

    [DllImport(RimeDll, CallingConvention = CallingConvention.Cdecl)]
    private static extern int RimeDestroySession(nuint sessionId);

    [DllImport(RimeDll, CallingConvention = CallingConvention.Cdecl)]
    private static extern int RimeProcessKey(nuint sessionId, int keycode, int mask);

    [DllImport(RimeDll, CallingConvention = CallingConvention.Cdecl)]
    private static extern int RimeSelectCandidateOnCurrentPage(nuint sessionId, nuint index);

    [DllImport(RimeDll, CallingConvention = CallingConvention.Cdecl)]
    private static extern void RimeClearComposition(nuint sessionId);

    [DllImport(RimeDll, CallingConvention = CallingConvention.Cdecl)]
    private static extern int RimeGetCommit(nuint sessionId, ref RimeCommit commit);

    [DllImport(RimeDll, CallingConvention = CallingConvention.Cdecl)]
    private static extern int RimeFreeCommit(ref RimeCommit commit);

    [DllImport(RimeDll, CallingConvention = CallingConvention.Cdecl)]
    private static extern int RimeGetContext(nuint sessionId, ref RimeContext context);

    [DllImport(RimeDll, CallingConvention = CallingConvention.Cdecl)]
    private static extern int RimeFreeContext(ref RimeContext context);
}
