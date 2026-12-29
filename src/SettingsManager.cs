using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace CalQuick
{
    public static class SettingsManager
    {
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string AppRunName = "CalQuick";

        public static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true,
            Converters = { new JsonStringEnumConverter() }
        };

        private static string PortableDir =>
            Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;

        private static string FallbackDir =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CalQuick");

        private static string? _activeDir;
        private static bool _legacyMigrated;
        private static readonly object MigrationLock = new object();

        public static string ActiveDataDir
        {
            get
            {
                if (_activeDir == null)
                {
                    _activeDir = IsDirectoryWritable(PortableDir) ? PortableDir : FallbackDir;
                }
                EnsureLegacyFilesMigrated(_activeDir);
                return _activeDir;
            }
        }

        public static string ActiveSettingsPath => Path.Combine(ActiveDataDir, "calquick-settings.json");
        public static string ActiveCachePath => Path.Combine(ActiveDataDir, "calquick-cache.json");
        public static string ActiveTokenVaultPath => Path.Combine(ActiveDataDir, "calquick-tokens.bin");
        public static string ActiveImportsDir => Path.Combine(ActiveDataDir, "calquick-imports");

        private static void EnsureLegacyFilesMigrated(string dir)
        {
            if (_legacyMigrated) return;
            lock (MigrationLock)
            {
                if (_legacyMigrated) return;
                _legacyMigrated = true;
                MigrateLegacyFilesInDirectory(dir);
            }
        }

        internal static void MigrateLegacyFilesInDirectory(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;

            try
            {
                string newSettings = Path.Combine(dir, "calquick-settings.json");
                string oldSettings = Path.Combine(dir, "settings.json");
                if (!File.Exists(newSettings) && File.Exists(oldSettings) && LooksLikeCalQuickSettings(oldSettings))
                    File.Copy(oldSettings, newSettings, overwrite: false);
            }
            catch { }

            try
            {
                string newCache = Path.Combine(dir, "calquick-cache.json");
                string oldCache = Path.Combine(dir, "cache.json");
                if (!File.Exists(newCache) && File.Exists(oldCache) && LooksLikeCalQuickCache(oldCache))
                    File.Copy(oldCache, newCache, overwrite: false);
            }
            catch { }

            try
            {
                string newTokens = Path.Combine(dir, "calquick-tokens.bin");
                string oldTokens = Path.Combine(dir, "tokens.bin");
                if (!File.Exists(newTokens) && File.Exists(oldTokens))
                {
                    byte[] raw = File.ReadAllBytes(oldTokens);
                    if (raw.Length > 0 && TokenVault.Unprotect(raw) != null)
                        File.Copy(oldTokens, newTokens, overwrite: false);
                }
            }
            catch { }

            try
            {
                string newImports = Path.Combine(dir, "calquick-imports");
                string oldImports = Path.Combine(dir, "imports");
                if (!Directory.Exists(newImports) && Directory.Exists(oldImports))
                {
                    string[] icsFiles = Directory.GetFiles(oldImports, "*.ics");
                    if (icsFiles.Length > 0)
                    {
                        Directory.CreateDirectory(newImports);
                        foreach (string src in icsFiles)
                        {
                            string dest = Path.Combine(newImports, Path.GetFileName(src));
                            if (!File.Exists(dest))
                                File.Copy(src, dest, overwrite: false);
                        }
                    }
                }
            }
            catch { }
        }

        internal static bool LooksLikeCalQuickSettings(string filePath)
        {
            try
            {
                string raw = File.ReadAllText(filePath);
                using var doc = JsonDocument.Parse(raw);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (prop.Name.Equals("Calendars", StringComparison.OrdinalIgnoreCase) ||
                        prop.Name.Equals("DrawerWidthDip", StringComparison.OrdinalIgnoreCase) ||
                        prop.Name.Equals("StartWeekOnMonday", StringComparison.OrdinalIgnoreCase) ||
                        prop.Name.Equals("UpcomingAlertMinutes", StringComparison.OrdinalIgnoreCase) ||
                        prop.Name.Equals("OutlookClientId", StringComparison.OrdinalIgnoreCase) ||
                        prop.Name.Equals("GoogleClientId", StringComparison.OrdinalIgnoreCase) ||
                        prop.Name.Equals("DefaultNoTimeMode", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
                return false;
            }
            catch
            {
                return false;
            }
        }

        internal static bool LooksLikeCalQuickCache(string filePath)
        {
            try
            {
                string raw = File.ReadAllText(filePath);
                using var doc = JsonDocument.Parse(raw);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (prop.Name.Equals("Events", StringComparison.OrdinalIgnoreCase) &&
                        prop.Value.ValueKind == JsonValueKind.Array)
                    {
                        return true;
                    }
                }
                return false;
            }
            catch
            {
                return false;
            }
        }

        private static bool IsDirectoryWritable(string dir)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(dir)) return false;
                Directory.CreateDirectory(dir);
                string probe = Path.Combine(dir, ".cq_write_probe_" + Environment.ProcessId + ".tmp");
                using (File.Create(probe, 1, FileOptions.DeleteOnClose)) { }
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static WidgetSettings Load()
        {
            try
            {
                string path = ActiveSettingsPath;
                WidgetSettings? settings = null;
                if (File.Exists(path))
                {
                    string json = File.ReadAllText(path);
                    settings = JsonSerializer.Deserialize<WidgetSettings>(json, JsonOptions);
                }
                settings ??= new WidgetSettings();
                Normalize(settings);
                return settings;
            }
            catch
            {
                var fallback = new WidgetSettings();
                Normalize(fallback);
                return fallback;
            }
        }

        private static void Normalize(WidgetSettings s)
        {
            s.ThemePreference = NormalizeThemePreference(s.ThemePreference);
            s.WidthDip = (double.IsNaN(s.WidthDip) || double.IsInfinity(s.WidthDip) || s.WidthDip <= 0)
                ? 380.0
                : Math.Clamp(s.WidthDip, 340.0, 760.0);

            if (s.CustomHeightDip.HasValue)
            {
                double h = s.CustomHeightDip.Value;
                s.CustomHeightDip = (double.IsNaN(h) || double.IsInfinity(h) || h < 240.0)
                    ? null
                    : Math.Clamp(h, 260.0, 900.0);
            }

            s.DrawerWidthDip = (double.IsNaN(s.DrawerWidthDip) || double.IsInfinity(s.DrawerWidthDip) || s.DrawerWidthDip <= 0)
                ? 276.0
                : Math.Clamp(s.DrawerWidthDip, 240.0, 420.0);

            s.UpcomingAlertMinutes = s.UpcomingAlertMinutes switch
            {
                <= 5 => 5,
                <= 10 => 10,
                _ => 15
            };

            s.DefaultNoTimeMode = string.Equals(s.DefaultNoTimeMode, "AllDay", StringComparison.OrdinalIgnoreCase)
                ? "AllDay"
                : "NextHalfHour";

            s.MonitorScalePercent = s.MonitorScalePercent == null
                ? new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, int>(s.MonitorScalePercent, StringComparer.OrdinalIgnoreCase);

            s.Calendars ??= new List<ConnectedCalendar>();
            foreach (var c in s.Calendars)
            {
                if (!string.IsNullOrWhiteSpace(c.LocalIcsPath))
                {
                    if (c.LocalIcsPath.StartsWith("imports/", StringComparison.OrdinalIgnoreCase))
                        c.LocalIcsPath = "calquick-imports/" + c.LocalIcsPath.Substring("imports/".Length);
                    else if (c.LocalIcsPath.StartsWith("imports\\", StringComparison.OrdinalIgnoreCase))
                        c.LocalIcsPath = "calquick-imports/" + c.LocalIcsPath.Substring("imports\\".Length);
                }

                if (c.Provider is CalendarProvider.Holidays or CalendarProvider.IcsUrl or CalendarProvider.IcsFile)
                {
                    c.IsReadOnly = true;
                    c.DefaultTarget = false;
                }
                // v1.6: upgrade legacy en.german / en.th holiday presets to localized de.german / th.th feeds
                if (c.Provider == CalendarProvider.Holidays)
                {
                    if (string.Equals(c.Id, "holidays-de", StringComparison.OrdinalIgnoreCase) &&
                        c.SourceUrl.Contains("en.german%23holiday", StringComparison.OrdinalIgnoreCase))
                    {
                        c.SourceUrl = "https://calendar.google.com/calendar/ical/de.german%23holiday%40group.v.calendar.google.com/public/basic.ics";
                        if (string.Equals(c.AccountEmail, "Germany Public Holidays", StringComparison.OrdinalIgnoreCase))
                            c.AccountEmail = "Feiertage in Deutschland";
                        c.LastSyncedUtc = null;
                    }
                    else if (string.Equals(c.Id, "holidays-th", StringComparison.OrdinalIgnoreCase) &&
                             c.SourceUrl.Contains("en.th%23holiday", StringComparison.OrdinalIgnoreCase))
                    {
                        c.SourceUrl = "https://calendar.google.com/calendar/ical/th.th%23holiday%40group.v.calendar.google.com/public/basic.ics";
                        if (string.Equals(c.AccountEmail, "Thailand Public Holidays", StringComparison.OrdinalIgnoreCase))
                            c.AccountEmail = "วันหยุดในประเทศไทย";
                        c.LastSyncedUtc = null;
                    }
                }
            }

            if (!s.Calendars.Any(c => !c.IsReadOnly))
            {
                // Always provide a ready-to-use writable Local calendar until cloud accounts are linked
                s.Calendars.Insert(0, new ConnectedCalendar
                {
                    Id = "local-primary",
                    Provider = CalendarProvider.Local,
                    AccountEmail = "Local (Offline)",
                    RemoteCalendarId = "local",
                    Alias = "Local",
                    ColorHex = "#60CDFF",
                    Visible = true,
                    DefaultTarget = true,
                    IsReadOnly = false
                });
            }

            if (!s.Calendars.Any(c => !c.IsReadOnly && c.DefaultTarget))
            {
                var firstWritable = s.Calendars.First(c => !c.IsReadOnly);
                firstWritable.DefaultTarget = true;
            }
        }

        public static string NormalizeThemePreference(string? preference)
        {
            if (string.Equals(preference, "Dark", StringComparison.OrdinalIgnoreCase)) return "Dark";
            if (string.Equals(preference, "Light", StringComparison.OrdinalIgnoreCase)) return "Light";
            return "Auto";
        }

        private static readonly object SaveLock = new object();

        public static void WriteAtomicText(string path, string content)
        {
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
            string tmpPath = path + "." + Environment.ProcessId + "." + Guid.NewGuid().ToString("N").Substring(0, 6) + ".tmp";
            try
            {
                File.WriteAllText(tmpPath, content);
                File.Move(tmpPath, path, overwrite: true);
            }
            catch
            {
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
                throw;
            }
        }

        public static void Save(WidgetSettings settings)
        {
            try
            {
                lock (SaveLock)
                {
                    string json = JsonSerializer.Serialize(settings, JsonOptions);
                    WriteAtomicText(ActiveSettingsPath, json);
                }
            }
            catch { }
        }

        public static bool IsStartWithWindowsEnabled()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false);
                object? val = key?.GetValue(AppRunName);
                return val != null && !string.IsNullOrWhiteSpace(val.ToString());
            }
            catch
            {
                return false;
            }
        }

        public static bool SetStartWithWindows(bool enable)
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true);
                if (key == null) return false;
                if (enable)
                {
                    string? exePath = Environment.ProcessPath;
                    if (string.IsNullOrWhiteSpace(exePath)) return false;
                    key.SetValue(AppRunName, $"\"{exePath}\"");
                }
                else
                {
                    key.DeleteValue(AppRunName, false);
                }
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
