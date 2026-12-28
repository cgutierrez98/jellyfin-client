using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using JellyfinClient.Models;

namespace JellyfinClient.Services;

public sealed class SessionStore
{
    private const string DpapiPrefix = "dpapi:";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _filePath;
    private readonly bool _useDpapi;
    private readonly Dictionary<string, string> _protectedCache = new(StringComparer.Ordinal);

    public SessionStore(string? filePath = null, bool useDpapi = true)
    {
        _filePath = filePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "JellyfinClient",
            "session.json");
        _useDpapi = useDpapi;
    }

    public string FilePath => _filePath;

    public SessionData Load()
    {
        try
        {
            if (!File.Exists(_filePath))
            {
                return new SessionData();
            }

            var json = File.ReadAllText(_filePath);
            var data = JsonSerializer.Deserialize<SessionData>(json, JsonOptions) ?? new SessionData();
            if (string.IsNullOrWhiteSpace(data.DeviceId))
            {
                data.DeviceId = Guid.NewGuid().ToString("N");
            }

            if (!string.IsNullOrEmpty(data.AccessToken) && data.AccessToken.StartsWith(DpapiPrefix, StringComparison.Ordinal))
            {
                data.AccessToken = UnprotectString(data.AccessToken[DpapiPrefix.Length..]);
            }

            foreach (var acc in data.SavedAccounts)
            {
                if (!string.IsNullOrEmpty(acc.AccessToken) && acc.AccessToken.StartsWith(DpapiPrefix, StringComparison.Ordinal))
                {
                    acc.AccessToken = UnprotectString(acc.AccessToken[DpapiPrefix.Length..]);
                }
            }

            return data;
        }
        catch (Exception ex)
        {
            AppLogger.Error("Error loading session.json", ex);
            return new SessionData();
        }
    }

    public void Save(SessionData session)
    {
        var dir = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        // Encrypt AccessToken on disk without mutating the in-memory session object.
        var originalToken = session.AccessToken;
        var originalAccountTokens = session.SavedAccounts.Select(a => a.AccessToken).ToList();
        try
        {
            if (_useDpapi && !string.IsNullOrEmpty(originalToken) && !originalToken.StartsWith(DpapiPrefix, StringComparison.Ordinal))
            {
                var protectedVal = ProtectStringCached(originalToken);
                if (!string.IsNullOrEmpty(protectedVal))
                {
                    session.AccessToken = DpapiPrefix + protectedVal;
                }
            }

            if (_useDpapi)
            {
                for (var i = 0; i < session.SavedAccounts.Count; i++)
                {
                    var tok = originalAccountTokens[i];
                    if (!string.IsNullOrEmpty(tok) && !tok.StartsWith(DpapiPrefix, StringComparison.Ordinal))
                    {
                        var p = ProtectStringCached(tok);
                        if (!string.IsNullOrEmpty(p))
                        {
                            session.SavedAccounts[i].AccessToken = DpapiPrefix + p;
                        }
                    }
                }
            }

            var json = JsonSerializer.Serialize(session, JsonOptions);
            var tempPath = _filePath + ".tmp";
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, _filePath, overwrite: true);
        }
        finally
        {
            session.AccessToken = originalToken;
            for (var i = 0; i < session.SavedAccounts.Count && i < originalAccountTokens.Count; i++)
            {
                session.SavedAccounts[i].AccessToken = originalAccountTokens[i];
            }
        }
    }

    public void ClearAuth(SessionData session)
    {
        session.AccessToken = string.Empty;
        session.UserId = string.Empty;
        session.UserName = string.Empty;
        Save(session);
    }

    private string ProtectStringCached(string plainText)
    {
        if (_protectedCache.TryGetValue(plainText, out var cached))
        {
            return cached;
        }
        var protectedVal = ProtectString(plainText);
        if (!string.IsNullOrEmpty(protectedVal) && _protectedCache.Count < 32)
        {
            _protectedCache[plainText] = protectedVal;
        }
        return protectedVal;
    }

    private static string ProtectString(string plainText)
    {
        if (!OperatingSystem.IsWindows())
        {
            return string.Empty;
        }

        var inputBytes = Encoding.UTF8.GetBytes(plainText);
        var inBlob = AllocBlob(inputBytes);
        var outBlob = new DataBlob();
        try
        {
            if (CryptProtectData(ref inBlob, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, out outBlob))
            {
                var output = new byte[outBlob.cbData];
                Marshal.Copy(outBlob.pbData, output, 0, outBlob.cbData);
                return Convert.ToBase64String(output);
            }
        }
        catch
        {
            // Fallback silently.
        }
        finally
        {
            FreeBlob(inBlob);
            if (outBlob.pbData != IntPtr.Zero)
            {
                LocalFree(outBlob.pbData);
            }
        }

        return string.Empty;
    }

    private static string UnprotectString(string base64Cipher)
    {
        if (!OperatingSystem.IsWindows())
        {
            return string.Empty;
        }

        byte[] cipherBytes;
        try
        {
            cipherBytes = Convert.FromBase64String(base64Cipher);
        }
        catch
        {
            return string.Empty;
        }

        var inBlob = AllocBlob(cipherBytes);
        var outBlob = new DataBlob();
        try
        {
            if (CryptUnprotectData(ref inBlob, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, out outBlob))
            {
                var output = new byte[outBlob.cbData];
                Marshal.Copy(outBlob.pbData, output, 0, outBlob.cbData);
                return Encoding.UTF8.GetString(output);
            }
        }
        catch
        {
            // Return empty so user is prompted to re-authenticate.
        }
        finally
        {
            FreeBlob(inBlob);
            if (outBlob.pbData != IntPtr.Zero)
            {
                LocalFree(outBlob.pbData);
            }
        }

        return string.Empty;
    }

    private static DataBlob AllocBlob(byte[] bytes)
    {
        var ptr = Marshal.AllocHGlobal(bytes.Length);
        Marshal.Copy(bytes, 0, ptr, bytes.Length);
        return new DataBlob { cbData = bytes.Length, pbData = ptr };
    }

    private static void FreeBlob(DataBlob blob)
    {
        if (blob.pbData != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(blob.pbData);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(
        ref DataBlob pDataIn,
        string? szDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        uint dwFlags,
        out DataBlob pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(
        ref DataBlob pDataIn,
        IntPtr ppszDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        uint dwFlags,
        out DataBlob pDataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);
}
