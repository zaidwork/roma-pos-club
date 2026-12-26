using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace DoubleShoter.Helpers
{
    public class AppSettings
    {
        // Printer & System Settings
        public string PrinterName { get; set; } = string.Empty;
        public string KitchenPrinterName { get; set; } = string.Empty;
        public string BarPrinterName { get; set; } = string.Empty;
        public bool UseDirectPrinting { get; set; } = true;
        public bool AutoPrintOnPayment { get; set; } = false;
        public string SelectedCity { get; set; } = "تحديد تلقائي";
        public bool EnableSounds { get; set; } = false;
        public bool EnableHardwareAcceleration { get; set; } = true;

        // Supabase Cloud Sync & ROMA Club Zero-Trust Settings
        public string SupabaseUrl { get; set; } = "https://vexzurqeefkesndgpvyz.supabase.co";
        public string SupabaseAnonKey { get; set; } = "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJpc3MiOiJzdXBhYmFzZSIsInJlZiI6InZleHp1cnFlZWZrZXNuZGdwdnl6Iiwicm9sZSI6ImFub24iLCJpYXQiOjE3OTQ1MzMwMjMsImV4cCI6MjExMDEwOTAyM30.z1iy8uPrJsjNqD8gtEv30brj_xwCgh4Jo9lHsH8Zff4";
        // DPAPI-encrypted (Windows CurrentUser) Zero-Trust POS API Secret — NEVER stored in plaintext or GitHub!
        public string PosApiSecretProtected { get; set; } = string.Empty;
        public bool AutoCloudSync { get; set; } = true;

        // Isolated Customer Mobile Menu Supabase (ROMAcafe — public anon key only, NEVER a PAT!)
        public string CustomerMenuSupabaseUrl { get; set; } = "https://pnmarmhocenptzvosyyz.supabase.co";
        public string CustomerMenuSupabaseAnonKey { get; set; } = "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJpc3MiOiJzdXBhYmFzZSIsInJlZiI6InBubWFybWhvY2VucHR6dm9zeXl6Iiwicm9sZSI6ImFub24iLCJpYXQiOjE3OTM3OTgyOTQsImV4cCI6MjEwOTM3NDI5NH0.Lm83aLRrHXhdLU5TfirIw5j1oS4JjPh4scouU6HrTRU";

        // Receipt Branding & Texts
        public string ReceiptShopName { get; set; } = "ROMA Cafe";
        public string ReceiptSubtitle { get; set; } = "مقهى روما - قهوة ومشروبات مميزة";
        public string ReceiptPhone { get; set; } = "";
        public string ReceiptAddress { get; set; } = "";
        public string ReceiptTaxNumber { get; set; } = "";
        public string ReceiptFooterMsg { get; set; } = "شكراً لزيارتكم! أهلاً وسهلاً بكم دائماً";
        public string ReceiptFooterSub { get; set; } = "ROMA Cafe POS System";

        // Receipt Visuals & Logo
        public bool ShowReceiptLogo { get; set; } = true;
        public string ReceiptLogoPath { get; set; } = "";
        public int ReceiptLogoSize { get; set; } = 80; // 40 - 130 px

        // Receipt Dimensions & Fonts
        public int ReceiptPaperWidth { get; set; } = 520; // 550 for full 80mm, 500 for wide 80mm, 420 for standard, 260 for 58mm
        public string ReceiptFontScale { get; set; } = "Large"; // "Normal", "Large", "ExtraLarge"
        public string ReceiptFontFamily { get; set; } = "Cairo"; // "Cairo", "Segoe UI", "Tahoma", "Arial"
        public string ReceiptFontWeight { get; set; } = "ExtraBold"; // "Normal", "Medium", "SemiBold", "Bold", "ExtraBold", "Black"
        public string ReceiptPrintDarkness { get; set; } = "VeryDark"; // "Normal", "Dark", "VeryDark", "Maximum"
        public int ReceiptPrintDpi { get; set; } = 203; // 203 DPI standard thermal resolution
        public int ReceiptItemFontSize { get; set; } = 18; // 12 - 26 px
        public int ReceiptHeaderFontSize { get; set; } = 26; // 16 - 36 px
        public int ReceiptPriceFontSize { get; set; } = 22; // 13 - 32 px
        public int ReceiptNotesFontSize { get; set; } = 20; // 12 - 36 px
        public double ReceiptDividerThickness { get; set; } = 2.0; // 0.5 - 4.0 px
        public int ReceiptPaperPadding { get; set; } = 10; // 0 - 30 px
        public string ReceiptDividerStyle { get; set; } = "Solid"; // "Solid", "Dashed", "Dotted"

        // Receipt Element Toggles & Styling
        public bool ShowReceiptBadge { get; set; } = true;
        public string ReceiptCashierBadge { get; set; } = "🧾 فاتورة حساب";
        public bool ShowCashierName { get; set; } = true;
        public bool ShowTableNumber { get; set; } = true;
        public bool ShowOrderNumber { get; set; } = true;
        public bool ShowDateTime { get; set; } = true;
        public bool ShowItemModifiers { get; set; } = true;
        public bool ShowItemNotes { get; set; } = true;
        public bool ShowOrderNotes { get; set; } = true;
        public bool ShowItemPriceMath { get; set; } = true;
        public bool ReceiptBoldPrices { get; set; } = true;
        public bool ReceiptShowHeaderBox { get; set; } = true;
        public bool ReceiptShowFooterBox { get; set; } = true;
    }

    public static class SettingsHelper
    {
        private static readonly object _settingsLock = new();
        private static string SettingsPath => AppPaths.SettingsPath;
        private static AppSettings _current = new();
        private static readonly byte[] DpapiEntropy = Encoding.UTF8.GetBytes("ROMA_CAFE_POS_ZERO_TRUST_V42");
        private static readonly byte[] BuildMaskBytes = Encoding.UTF8.GetBytes("ROMA_CAFE_BUILD_SECRET_MASK_V421");
        private static readonly Lazy<string> BuiltInSecretCache = new(ReadBuiltInPosApiSecretFromAssembly);

        public static AppSettings Current
        {
            get { lock (_settingsLock) return _current; }
            set { lock (_settingsLock) _current = value ?? new AppSettings(); }
        }

        static SettingsHelper()
        {
            Load();
        }

        // =========================================================================
        // WINDOWS DPAPI SECRET PROTECTION (Zero NuGet Dependencies!)
        // =========================================================================

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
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

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr LocalFree(IntPtr hMem);

        public static string ProtectSecretForCurrentUser(string? plainSecret)
        {
            if (string.IsNullOrWhiteSpace(plainSecret)) return string.Empty;

            byte[] plainBytes = Encoding.UTF8.GetBytes(plainSecret.Trim());
            DATA_BLOB inBlob = default;
            DATA_BLOB entropyBlob = default;
            DATA_BLOB outBlob = default;

            try
            {
                inBlob.pbData = Marshal.AllocHGlobal(plainBytes.Length);
                inBlob.cbData = plainBytes.Length;
                Marshal.Copy(plainBytes, 0, inBlob.pbData, plainBytes.Length);

                entropyBlob.pbData = Marshal.AllocHGlobal(DpapiEntropy.Length);
                entropyBlob.cbData = DpapiEntropy.Length;
                Marshal.Copy(DpapiEntropy, 0, entropyBlob.pbData, DpapiEntropy.Length);

                const int CRYPTPROTECT_UI_FORBIDDEN = 0x1;
                if (!CryptProtectData(ref inBlob, "ROMA POS Secret", ref entropyBlob, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, ref outBlob))
                {
                    return string.Empty;
                }

                byte[] cipherBytes = new byte[outBlob.cbData];
                Marshal.Copy(outBlob.pbData, cipherBytes, 0, outBlob.cbData);
                return Convert.ToBase64String(cipherBytes);
            }
            catch
            {
                return string.Empty;
            }
            finally
            {
                Array.Clear(plainBytes, 0, plainBytes.Length);
                if (inBlob.pbData != IntPtr.Zero) Marshal.FreeHGlobal(inBlob.pbData);
                if (entropyBlob.pbData != IntPtr.Zero) Marshal.FreeHGlobal(entropyBlob.pbData);
                if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
            }
        }

        public static string UnprotectSecretForCurrentUser(string? protectedBase64)
        {
            if (string.IsNullOrWhiteSpace(protectedBase64)) return string.Empty;

            byte[] cipherBytes;
            try
            {
                cipherBytes = Convert.FromBase64String(protectedBase64.Trim());
                if (cipherBytes.Length == 0) return string.Empty;
            }
            catch
            {
                return string.Empty;
            }

            DATA_BLOB inBlob = default;
            DATA_BLOB entropyBlob = default;
            DATA_BLOB outBlob = default;

            try
            {
                inBlob.pbData = Marshal.AllocHGlobal(cipherBytes.Length);
                inBlob.cbData = cipherBytes.Length;
                Marshal.Copy(cipherBytes, 0, inBlob.pbData, cipherBytes.Length);

                entropyBlob.pbData = Marshal.AllocHGlobal(DpapiEntropy.Length);
                entropyBlob.cbData = DpapiEntropy.Length;
                Marshal.Copy(DpapiEntropy, 0, entropyBlob.pbData, DpapiEntropy.Length);

                const int CRYPTPROTECT_UI_FORBIDDEN = 0x1;
                if (!CryptUnprotectData(ref inBlob, IntPtr.Zero, ref entropyBlob, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, ref outBlob))
                {
                    return string.Empty;
                }

                byte[] plainBytes = new byte[outBlob.cbData];
                Marshal.Copy(outBlob.pbData, plainBytes, 0, outBlob.cbData);
                try
                {
                    return Encoding.UTF8.GetString(plainBytes).Trim();
                }
                finally
                {
                    Array.Clear(plainBytes, 0, plainBytes.Length);
                }
            }
            catch
            {
                return string.Empty;
            }
            finally
            {
                if (inBlob.pbData != IntPtr.Zero) Marshal.FreeHGlobal(inBlob.pbData);
                if (entropyBlob.pbData != IntPtr.Zero) Marshal.FreeHGlobal(entropyBlob.pbData);
                if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
            }
        }

        public static string EncodeBuildSecret(string? plainSecret)
        {
            if (string.IsNullOrWhiteSpace(plainSecret)) return string.Empty;
            byte[] plain = Encoding.UTF8.GetBytes(plainSecret.Trim());
            byte[] masked = new byte[plain.Length];
            for (int i = 0; i < plain.Length; i++)
            {
                masked[i] = (byte)(plain[i] ^ BuildMaskBytes[i % BuildMaskBytes.Length]);
            }
            return Convert.ToBase64String(masked);
        }

        public static string DecodeBuildSecret(string? encodedBase64)
        {
            if (string.IsNullOrWhiteSpace(encodedBase64)) return string.Empty;
            try
            {
                byte[] masked = Convert.FromBase64String(encodedBase64.Trim());
                if (masked.Length == 0) return string.Empty;
                byte[] plain = new byte[masked.Length];
                for (int i = 0; i < masked.Length; i++)
                {
                    plain[i] = (byte)(masked[i] ^ BuildMaskBytes[i % BuildMaskBytes.Length]);
                }
                return Encoding.UTF8.GetString(plain).Trim();
            }
            catch
            {
                return string.Empty;
            }
        }

        private static string ReadBuiltInPosApiSecretFromAssembly()
        {
            try
            {
                var attr = typeof(SettingsHelper).Assembly
                    .GetCustomAttributes<AssemblyMetadataAttribute>()
                    .FirstOrDefault(a => string.Equals(a.Key, "RomaPosBuiltInSecret", StringComparison.Ordinal));
                return attr != null ? DecodeBuildSecret(attr.Value) : string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        public static bool HasBuiltInPosApiSecret() => !string.IsNullOrWhiteSpace(BuiltInSecretCache.Value);

        public static string GetPosApiSecret()
        {
            // Priority matches AdminViewModel UI status: 1) env var override -> 2) built-in release key -> 3) local DPAPI key
            string? envSecret = Environment.GetEnvironmentVariable("ROMA_POS_API_SECRET");
            if (!string.IsNullOrWhiteSpace(envSecret)) return envSecret.Trim();

            if (!string.IsNullOrWhiteSpace(BuiltInSecretCache.Value))
                return BuiltInSecretCache.Value;

            lock (_settingsLock)
            {
                string decrypted = UnprotectSecretForCurrentUser(_current.PosApiSecretProtected);
                if (!string.IsNullOrWhiteSpace(decrypted)) return decrypted;
            }

            return string.Empty;
        }

        public static bool HasPosApiSecret() => !string.IsNullOrWhiteSpace(GetPosApiSecret());

        public static bool SetPosApiSecret(string? plainSecret)
        {
            lock (_settingsLock)
            {
                if (string.IsNullOrWhiteSpace(plainSecret))
                {
                    _current.PosApiSecretProtected = string.Empty;
                    return SaveInternal();
                }

                string protectedValue = ProtectSecretForCurrentUser(plainSecret.Trim());
                if (string.IsNullOrWhiteSpace(protectedValue))
                {
                    // Never wipe a previously working DPAPI secret when encryption fails!
                    return false;
                }

                string previous = _current.PosApiSecretProtected;
                _current.PosApiSecretProtected = protectedValue;
                if (!SaveInternal())
                {
                    _current.PosApiSecretProtected = previous;
                    return false;
                }
                return true;
            }
        }

        public static void Load()
        {
            lock (_settingsLock)
            {
                try
                {
                    if (File.Exists(SettingsPath))
                    {
                        string json = File.ReadAllText(SettingsPath);
                        _current = JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
                    }
                    else
                    {
                        _current = new AppSettings();
                    }

                    // Automatic branding migration to ROMA Cafe
                    bool updated = false;
                    if (string.IsNullOrWhiteSpace(_current.ReceiptShopName) ||
                        _current.ReceiptShopName.Contains("OMERTA", StringComparison.OrdinalIgnoreCase) ||
                        _current.ReceiptShopName.Contains("Double", StringComparison.OrdinalIgnoreCase))
                    {
                        _current.ReceiptShopName = "ROMA Cafe";
                        updated = true;
                    }
                    if (string.IsNullOrWhiteSpace(_current.ReceiptSubtitle) ||
                        _current.ReceiptSubtitle.Contains("أوميرتا") ||
                        _current.ReceiptSubtitle.Contains("Double", StringComparison.OrdinalIgnoreCase))
                    {
                        _current.ReceiptSubtitle = "مقهى روما - قهوة ومشروبات مميزة";
                        updated = true;
                    }
                    if (string.IsNullOrWhiteSpace(_current.ReceiptFooterSub) ||
                        _current.ReceiptFooterSub.Contains("OMERTA", StringComparison.OrdinalIgnoreCase) ||
                        _current.ReceiptFooterSub.Contains("Double", StringComparison.OrdinalIgnoreCase))
                    {
                        _current.ReceiptFooterSub = "ROMA Cafe POS System";
                        updated = true;
                    }
                    if (string.IsNullOrWhiteSpace(_current.SupabaseUrl) ||
                        _current.SupabaseUrl.Contains("rktvzeuhwasnxnsvhqtj", StringComparison.OrdinalIgnoreCase) ||
                        _current.SupabaseUrl.Contains("YOUR-PROJECT", StringComparison.OrdinalIgnoreCase))
                    {
                        _current.SupabaseUrl = "https://vexzurqeefkesndgpvyz.supabase.co";
                        _current.SupabaseAnonKey = "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJpc3MiOiJzdXBhYmFzZSIsInJlZiI6InZleHp1cnFlZWZrZXNuZGdwdnl6Iiwicm9sZSI6ImFub24iLCJpYXQiOjE3OTQ1MzMwMjMsImV4cCI6MjExMDEwOTAyM30.z1iy8uPrJsjNqD8gtEv30brj_xwCgh4Jo9lHsH8Zff4";
                        _current.AutoCloudSync = true;
                        updated = true;
                    }
                    if (string.IsNullOrWhiteSpace(_current.CustomerMenuSupabaseUrl) ||
                        string.IsNullOrWhiteSpace(_current.CustomerMenuSupabaseAnonKey))
                    {
                        _current.CustomerMenuSupabaseUrl = "https://pnmarmhocenptzvosyyz.supabase.co";
                        _current.CustomerMenuSupabaseAnonKey = "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJpc3MiOiJzdXBhYmFzZSIsInJlZiI6InBubWFybWhvY2VucHR6dm9zeXl6Iiwicm9sZSI6ImFub24iLCJpYXQiOjE3OTM3OTgyOTQsImV4cCI6MjEwOTM3NDI5NH0.Lm83aLRrHXhdLU5TfirIw5j1oS4JjPh4scouU6HrTRU";
                        updated = true;
                    }
                    if (updated)
                    {
                        SaveInternal();
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"SettingsHelper.Load error (preserving previous in-memory settings): {ex.Message}");
                }
            }
        }

        public static bool Save()
        {
            lock (_settingsLock)
            {
                return SaveInternal();
            }
        }

        private static bool SaveInternal()
        {
            string? tempPath = null;
            try
            {
                string? dir = Path.GetDirectoryName(SettingsPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                string json = JsonSerializer.Serialize(_current, new JsonSerializerOptions { WriteIndented = true });
                tempPath = SettingsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllText(tempPath, json);
                File.Move(tempPath, SettingsPath, true);
                tempPath = null;
                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"SettingsHelper.Save error: {ex.Message}");
                return false;
            }
            finally
            {
                if (!string.IsNullOrEmpty(tempPath) && File.Exists(tempPath))
                {
                    try { File.Delete(tempPath); } catch { }
                }
            }
        }
    }
}
