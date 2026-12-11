using System.Runtime.InteropServices;
using System.Text;

namespace TransIme.Core.Security;

/// <summary>
/// Encrypts and stores API keys per channel using native Windows DPAPI
/// (crypt32.dll CryptProtectData, CurrentUser scope).
/// Zero NuGet dependencies. Keys are never stored in source code, plain-text config, or logs.
/// </summary>
public sealed class DpapiSecretStore
{
    public const string ChannelDefault = "default";
    public const string ChannelOpenAi = "openai";
    public const string ChannelAzure = "azure";

    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("TransIME.ApiKey.v1");
    private readonly string _directory;
    private readonly string _legacySecretFilePath;

    public DpapiSecretStore(string? customDirectory = null)
    {
        _directory = customDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "TransIME");
        Directory.CreateDirectory(_directory);
        _legacySecretFilePath = Path.Combine(_directory, "apikey.dpapi");
    }

    public bool HasSecret =>
        File.Exists(_legacySecretFilePath) ||
        HasSecretFor(ChannelOpenAi) ||
        HasSecretFor(ChannelAzure);

    public bool HasSecretFor(string channel)
    {
        string path = GetSecretFilePath(channel);
        return File.Exists(path) || File.Exists(_legacySecretFilePath);
    }

    public void SaveApiKey(string apiKey, string channel = ChannelDefault)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            DeleteApiKey(channel);
            return;
        }

        string targetPath = GetSecretFilePath(channel);
        byte[] plainBytes = Encoding.UTF8.GetBytes(apiKey.Trim());
        try
        {
            byte[] encryptedBytes = Protect(plainBytes, Entropy);
            string tempPath = targetPath + ".tmp";
            File.WriteAllBytes(tempPath, encryptedBytes);
            File.Move(tempPath, targetPath, overwrite: true);
        }
        finally
        {
            Array.Clear(plainBytes);
        }
    }

    public string? LoadApiKey(string channel = ChannelDefault)
    {
        string primaryPath = GetSecretFilePath(channel);
        if (File.Exists(primaryPath))
        {
            string? val = TryLoadFromPath(primaryPath);
            if (!string.IsNullOrEmpty(val)) return val;
        }

        // Seamless backwards-compatibility fallback to v0.1.0 single-slot apikey.dpapi
        if (primaryPath != _legacySecretFilePath && File.Exists(_legacySecretFilePath))
        {
            return TryLoadFromPath(_legacySecretFilePath);
        }

        return null;
    }

    public void DeleteApiKey(string channel = ChannelDefault)
    {
        if (string.Equals(channel, ChannelDefault, StringComparison.OrdinalIgnoreCase))
        {
            TryDeleteFile(_legacySecretFilePath);
            return;
        }

        TryDeleteFile(GetSecretFilePath(channel));
    }

    public void DeleteAllApiKeys()
    {
        TryDeleteFile(_legacySecretFilePath);
        TryDeleteFile(GetSecretFilePath(ChannelOpenAi));
        TryDeleteFile(GetSecretFilePath(ChannelAzure));
    }

    private string GetSecretFilePath(string channel)
    {
        if (string.IsNullOrWhiteSpace(channel) ||
            string.Equals(channel, ChannelDefault, StringComparison.OrdinalIgnoreCase))
        {
            return _legacySecretFilePath;
        }

        string safe = channel.Trim().ToLowerInvariant();
        return Path.Combine(_directory, $"apikey_{safe}.dpapi");
    }

    private static string? TryLoadFromPath(string path)
    {
        try
        {
            byte[] encryptedBytes = File.ReadAllBytes(path);
            byte[] plainBytes = Unprotect(encryptedBytes, Entropy);
            try
            {
                return Encoding.UTF8.GetString(plainBytes);
            }
            finally
            {
                Array.Clear(plainBytes);
            }
        }
        catch
        {
            return null;
        }
    }

    private static void TryDeleteFile(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    private static byte[] Protect(byte[] data, byte[] entropy)
    {
        var dataIn = CreateBlob(data);
        var entropyBlob = CreateBlob(entropy);
        var dataOut = new DATA_BLOB();

        try
        {
            if (!CryptProtectData(ref dataIn, "TransIME API Key", ref entropyBlob, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, ref dataOut))
            {
                throw new InvalidOperationException($"CryptProtectData failed with Win32 error {Marshal.GetLastWin32Error()}");
            }

            byte[] result = new byte[dataOut.cbData];
            Marshal.Copy(dataOut.pbData, result, 0, dataOut.cbData);
            return result;
        }
        finally
        {
            FreeBlob(ref dataIn);
            FreeBlob(ref entropyBlob);
            if (dataOut.pbData != IntPtr.Zero) LocalFree(dataOut.pbData);
        }
    }

    private static byte[] Unprotect(byte[] encryptedData, byte[] entropy)
    {
        var dataIn = CreateBlob(encryptedData);
        var entropyBlob = CreateBlob(entropy);
        var dataOut = new DATA_BLOB();

        try
        {
            if (!CryptUnprotectData(ref dataIn, IntPtr.Zero, ref entropyBlob, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, ref dataOut))
            {
                throw new InvalidOperationException($"CryptUnprotectData failed with Win32 error {Marshal.GetLastWin32Error()}");
            }

            byte[] result = new byte[dataOut.cbData];
            Marshal.Copy(dataOut.pbData, result, 0, dataOut.cbData);
            return result;
        }
        finally
        {
            FreeBlob(ref dataIn);
            FreeBlob(ref entropyBlob);
            if (dataOut.pbData != IntPtr.Zero)
            {
                ZeroNativeMemory(dataOut.pbData, dataOut.cbData);
                LocalFree(dataOut.pbData);
            }
        }
    }

    private static DATA_BLOB CreateBlob(byte[] bytes)
    {
        IntPtr ptr = Marshal.AllocHGlobal(bytes.Length);
        Marshal.Copy(bytes, 0, ptr, bytes.Length);
        return new DATA_BLOB { cbData = bytes.Length, pbData = ptr };
    }

    private static void ZeroNativeMemory(IntPtr ptr, int length)
    {
        if (ptr == IntPtr.Zero || length <= 0) return;
        for (int i = 0; i < length; i++)
        {
            Marshal.WriteByte(ptr, i, 0);
        }
    }

    private static void FreeBlob(ref DATA_BLOB blob)
    {
        if (blob.pbData != IntPtr.Zero)
        {
            ZeroNativeMemory(blob.pbData, blob.cbData);
            Marshal.FreeHGlobal(blob.pbData);
            blob.pbData = IntPtr.Zero;
            blob.cbData = 0;
        }
    }

    private const int CRYPTPROTECT_UI_FORBIDDEN = 0x1;

    [StructLayout(LayoutKind.Sequential)]
    private struct DATA_BLOB
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(
        ref DATA_BLOB pDataIn,
        string? szDataDescr,
        ref DATA_BLOB pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        ref DATA_BLOB pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(
        ref DATA_BLOB pDataIn,
        IntPtr ppszDataDescr,
        ref DATA_BLOB pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        ref DATA_BLOB pDataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);
}
