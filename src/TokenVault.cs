using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace CalQuick
{
    public sealed class OAuthTokenRecord
    {
        public string AccessToken { get; set; } = string.Empty;
        public string RefreshToken { get; set; } = string.Empty;
        public DateTime ExpiresAtUtc { get; set; }
    }

    /// <summary>
    /// Zero-dependency Windows DPAPI encrypted token vault (crypt32.dll CryptProtectData / CryptUnprotectData,
    /// CurrentUser scope) storing OAuth tokens in portable calquick-tokens.bin without writing plaintext secrets to calquick-settings.json.
    /// </summary>
    public sealed class TokenVault
    {
        private readonly object _sync = new object();
        private readonly string _vaultPath;
        private Dictionary<string, OAuthTokenRecord> _tokens = new Dictionary<string, OAuthTokenRecord>(StringComparer.OrdinalIgnoreCase);

        private const string SecretKeyPrefix = "__secret:";
        private const uint CryptProtectUiForbidden = 0x01;
        private static readonly byte[] EntropyBytes = Encoding.UTF8.GetBytes("CalQuick.DPAPI.TokenVault.v1");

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
            ref DataBlob pOptionalEntropy,
            IntPtr pvReserved,
            IntPtr pPromptStruct,
            uint dwFlags,
            out DataBlob pDataOut);

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptUnprotectData(
            ref DataBlob pDataIn,
            IntPtr ppszDataDescr,
            ref DataBlob pOptionalEntropy,
            IntPtr pvReserved,
            IntPtr pPromptStruct,
            uint dwFlags,
            out DataBlob pDataOut);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr hMem);

        public TokenVault(string? customPath = null)
        {
            _vaultPath = customPath ?? SettingsManager.ActiveTokenVaultPath;
            Load();
        }

        public OAuthTokenRecord? Get(string calendarId)
        {
            lock (_sync)
            {
                return _tokens.TryGetValue(calendarId, out var rec) ? rec : null;
            }
        }

        public bool Set(string calendarId, OAuthTokenRecord record)
        {
            lock (_sync)
            {
                _tokens[calendarId] = record;
                return SaveInternal();
            }
        }

        public bool Remove(string calendarId)
        {
            lock (_sync)
            {
                if (_tokens.Remove(calendarId))
                    return SaveInternal();
                return true;
            }
        }

        public string GetSecret(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return string.Empty;
            string key = SecretKeyPrefix + name.Trim();
            lock (_sync)
            {
                return _tokens.TryGetValue(key, out var rec) ? (rec.AccessToken ?? string.Empty) : string.Empty;
            }
        }

        public bool SetSecret(string name, string? value)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;
            string key = SecretKeyPrefix + name.Trim();
            string cleaned = (value ?? string.Empty).Trim();
            lock (_sync)
            {
                if (string.IsNullOrEmpty(cleaned))
                {
                    if (_tokens.Remove(key))
                        return SaveInternal();
                    return true;
                }
                _tokens[key] = new OAuthTokenRecord
                {
                    AccessToken = cleaned,
                    RefreshToken = string.Empty,
                    ExpiresAtUtc = DateTime.MaxValue
                };
                return SaveInternal();
            }
        }

        private void Load()
        {
            lock (_sync)
            {
                try
                {
                    if (!File.Exists(_vaultPath)) return;
                    byte[] encrypted = File.ReadAllBytes(_vaultPath);
                    if (encrypted.Length == 0) return;
                    byte[]? plain = Unprotect(encrypted);
                    if (plain == null) return;
                    string json = Encoding.UTF8.GetString(plain);
                    var map = JsonSerializer.Deserialize<Dictionary<string, OAuthTokenRecord>>(json, SettingsManager.JsonOptions);
                    if (map != null)
                        _tokens = new Dictionary<string, OAuthTokenRecord>(map, StringComparer.OrdinalIgnoreCase);
                }
                catch { }
            }
        }

        private bool SaveInternal()
        {
            string? tmpPath = null;
            try
            {
                string? dir = Path.GetDirectoryName(_vaultPath);
                if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
                byte[] plain = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(_tokens, SettingsManager.JsonOptions));
                byte[]? encrypted = Protect(plain);
                if (encrypted == null) return false;
                tmpPath = _vaultPath + "." + Environment.ProcessId + ".tmp";
                File.WriteAllBytes(tmpPath, encrypted);
                File.Move(tmpPath, _vaultPath, overwrite: true);
                return true;
            }
            catch
            {
                if (!string.IsNullOrEmpty(tmpPath))
                {
                    try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
                }
                return false;
            }
        }

        public static byte[]? Protect(byte[] plain)
        {
            DataBlob inBlob = default, entBlob = default, outBlob = default;
            try
            {
                inBlob = MakeBlob(plain);
                entBlob = MakeBlob(EntropyBytes);
                if (!CryptProtectData(ref inBlob, "CalQuickTokens", ref entBlob, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out outBlob))
                    return null;

                byte[] result = new byte[outBlob.cbData];
                Marshal.Copy(outBlob.pbData, result, 0, outBlob.cbData);
                return result;
            }
            finally
            {
                FreeManagedBlob(inBlob);
                FreeManagedBlob(entBlob);
                if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
            }
        }

        public static byte[]? Unprotect(byte[] encrypted)
        {
            DataBlob inBlob = default, entBlob = default, outBlob = default;
            try
            {
                inBlob = MakeBlob(encrypted);
                entBlob = MakeBlob(EntropyBytes);
                if (!CryptUnprotectData(ref inBlob, IntPtr.Zero, ref entBlob, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out outBlob))
                    return null;

                byte[] result = new byte[outBlob.cbData];
                Marshal.Copy(outBlob.pbData, result, 0, outBlob.cbData);
                return result;
            }
            finally
            {
                FreeManagedBlob(inBlob);
                FreeManagedBlob(entBlob);
                if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
            }
        }

        private static DataBlob MakeBlob(byte[] bytes)
        {
            IntPtr ptr = Marshal.AllocHGlobal(bytes.Length);
            Marshal.Copy(bytes, 0, ptr, bytes.Length);
            return new DataBlob { cbData = bytes.Length, pbData = ptr };
        }

        private static void FreeManagedBlob(DataBlob blob)
        {
            if (blob.pbData != IntPtr.Zero) Marshal.FreeHGlobal(blob.pbData);
        }
    }
}
