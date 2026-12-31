using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows;

namespace CalQuick
{
    public static class Program
    {
        private const string MutexName = @"Local\CalQuick_Net8_SingleInstance_Mutex";
        private const string ShowEventName = @"Local\CalQuick_Net8_ShowWindow_Event";
        private const string ExitEventName = @"Local\CalQuick_Net8_Exit_Event";

        [STAThread]
        public static void Main(string[] args)
        {
            if (args.Length > 0 && string.Equals(args[0], "--selftest", StringComparison.OrdinalIgnoreCase))
            {
                Environment.ExitCode = RunSelfTests();
                return;
            }

            using var mutex = new Mutex(true, MutexName, out bool createdNew);
            if (!createdNew)
            {
                try
                {
                    using var ev = EventWaitHandle.OpenExisting(ShowEventName);
                    ev.Set();
                }
                catch { }
                return;
            }

            using var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
            using var exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ExitEventName);

            var app = new Application
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown
            };

            var window = new MainWindow();

            var watcher = new Thread(() =>
            {
                var handles = new WaitHandle[] { showEvent, exitEvent };
                while (true)
                {
                    int idx = WaitHandle.WaitAny(handles);
                    if (app.Dispatcher.HasShutdownStarted) break;
                    if (idx == 0)
                        app.Dispatcher.BeginInvoke(() => window.BringToFront());
                    else if (idx == 1)
                    {
                        app.Dispatcher.BeginInvoke(() =>
                        {
                            window.PrepareShutdown();
                            app.Shutdown();
                        });
                        break;
                    }
                }
            })
            {
                IsBackground = true
            };
            watcher.Start();

            app.SessionEnding += (_, _) => window.PrepareShutdown();
            if (window.ShouldStartMinimized)
            {
                window.StartHiddenInTray();
                app.Run();
            }
            else
            {
                window.Show();
                app.Run(window);
            }
        }

        private static int RunSelfTests()
        {
            var sb = new StringBuilder();
            int failures = 0;

            void Check(bool cond, string name)
            {
                sb.AppendLine($"{(cond ? "PASS" : "FAIL")} - {name}");
                if (!cond) failures++;
            }

            var cals = new List<ConnectedCalendar>
            {
                new ConnectedCalendar { Id = "outlook", Provider = CalendarProvider.Outlook, Alias = "Outlook", DefaultTarget = true },
                new ConnectedCalendar { Id = "google", Provider = CalendarProvider.Google, Alias = "Google", DefaultTarget = false }
            };
            var now = new DateTime(2026, 12, 26, 14, 10, 0);

            var p1 = NaturalTimeParser.Parse("Dentist 14:30 1h @google", now.Date, now, cals);
            Check(p1.Title == "Dentist" && p1.StartMinutes == 870 && p1.DurationMinutes == 60 && p1.TargetCalendarIds.Count == 1 && p1.TargetCalendarIds[0] == "google", "Parse 24h + 1h + @google");

            var p2 = NaturalTimeParser.Parse("Meeting 20mins @both", now.Date, now, cals);
            Check(p2.Title == "Meeting" && p2.DurationMinutes == 20 && p2.TargetCalendarIds.Count == 2 && p2.IsGuessedTime, "Parse 20mins + @both + fallback time");

            var p3 = NaturalTimeParser.Parse("Design Sync 10-11:30", now.Date, now, cals);
            Check(p3.Title == "Design Sync" && p3.StartMinutes == 600 && p3.DurationMinutes == 90, "Parse time range 10-11:30");

            var p4 = NaturalTimeParser.Parse("Call Alex tmr 2:30pm", now.Date, now, cals);
            Check(p4.Title == "Call Alex" && p4.TargetDate == now.Date.AddDays(1) && p4.StartMinutes == 870, "Parse relative tmr + 12h");

            var p5 = NaturalTimeParser.Parse("Review \"Q1 2026\" 15:00", now.Date, now, cals);
            Check(p5.Title == "Review Q1 2026" && p5.StartMinutes == 900, "Parse quoted title preservation");

            var p6 = NaturalTimeParser.Parse("Day off all day @all", now.Date, now, cals);
            Check(p6.Title == "Day off" && p6.IsAllDay && p6.TargetCalendarIds.Count == 2, "Parse all day + @all");

            // Edge-case time ranges & false-positive prevention
            var p7 = NaturalTimeParser.Parse("Lunch 11-1pm", now.Date, now, cals);
            Check(p7.Title == "Lunch" && p7.StartMinutes == 660 && p7.DurationMinutes == 120, "Parse AM-to-PM range 11-1pm (11:00-13:00)");

            var p8 = NaturalTimeParser.Parse("Workshop 2-4pm", now.Date, now, cals);
            Check(p8.Title == "Workshop" && p8.StartMinutes == 840 && p8.DurationMinutes == 120, "Parse PM-to-PM range 2-4pm (14:00-16:00)");

            var p9 = NaturalTimeParser.Parse("Standup 11-12pm", now.Date, now, cals);
            Check(p9.Title == "Standup" && p9.StartMinutes == 660 && p9.DurationMinutes == 60, "Parse noon-crossing range 11-12pm (11:00-12:00)");

            var p10 = NaturalTimeParser.Parse("Deploy 23:00-01:00", now.Date, now, cals);
            Check(p10.Title == "Deploy" && p10.StartMinutes == 1380 && p10.DurationMinutes == 120, "Parse overnight 24h range 23:00-01:00 (2h)");

            var p11 = NaturalTimeParser.Parse("Maintenance 11pm-1am", now.Date, now, cals);
            Check(p11.Title == "Maintenance" && p11.StartMinutes == 1380 && p11.DurationMinutes == 120, "Parse overnight 12h range 11pm-1am (2h)");

            var p12 = NaturalTimeParser.Parse("Pay $12.50", now.Date, now, cals);
            Check(p12.Title == "Pay $12.50" && p12.IsGuessedTime, "Do not parse currency $12.50 as time");

            var p13 = NaturalTimeParser.Parse("Release v1.05 notes", now.Date, now, cals);
            Check(p13.Title == "Release v1.05 notes" && p13.IsGuessedTime, "Do not parse version v1.05 as time");

            var lateNow = new DateTime(2026, 12, 26, 23, 45, 0);
            var p14 = NaturalTimeParser.Parse("Late reminder", lateNow.Date, lateNow, cals);
            Check(p14.TargetDate == lateNow.Date.AddDays(1) && p14.StartMinutes == 0 && p14.IsGuessedTime, "Late-night 23:45 fallback rolls to next day 00:00");

            // Test DPAPI encryption round-trip + TokenVault secret persistence
            byte[] secret = Encoding.UTF8.GetBytes("sample-refresh-token-12345");
            byte[]? enc = TokenVault.Protect(secret);
            byte[]? dec = enc != null ? TokenVault.Unprotect(enc) : null;
            Check(dec != null && Encoding.UTF8.GetString(dec) == "sample-refresh-token-12345", "Windows DPAPI Protect/Unprotect round-trip");

            string tmpVault = Path.Combine(Path.GetTempPath(), $"calquick-vault-test-{Guid.NewGuid():N}.bin");
            try
            {
                var v1 = new TokenVault(tmpVault);
                bool saved = v1.SetSecret("google_client_secret", "gsec-xyz-987");
                var v2 = new TokenVault(tmpVault);
                bool loadedOk = v2.GetSecret("google_client_secret") == "gsec-xyz-987";
                v2.SetSecret("google_client_secret", null);
                var v3 = new TokenVault(tmpVault);
                bool clearedOk = v3.GetSecret("google_client_secret") == string.Empty;
                Check(saved && loadedOk && clearedOk, "TokenVault DPAPI secret set/reload/clear round-trip");
            }
            finally
            {
                try { if (File.Exists(tmpVault)) File.Delete(tmpVault); } catch { }
            }

            // Test dual-calendar deduplication
            var ev1 = new CalendarEvent { Title = "Dentist", StartLocal = new DateTime(2026, 12, 26, 14, 30, 0), EndLocal = new DateTime(2026, 12, 26, 15, 30, 0), CalendarIds = new List<string> { "outlook" }, RemoteEventIds = new Dictionary<string, string> { ["outlook"] = "r1" } };
            var ev2 = new CalendarEvent { Title = "Dentist", StartLocal = new DateTime(2026, 12, 26, 14, 30, 0), EndLocal = new DateTime(2026, 12, 26, 15, 30, 0), CalendarIds = new List<string> { "google" }, RemoteEventIds = new Dictionary<string, string> { ["google"] = "r2" } };
            var dedup = CalendarSyncService.DeduplicateEvents(new[] { ev1, ev2 });
            Check(dedup.Count == 1 && dedup[0].CalendarIds.Count == 2 && dedup[0].RemoteEventIds.Count == 2, "Multi-calendar event deduplication");

            // Test sync merge preserves local, pending cloud upload, and offline-failed cloud events while pruning deleted synced events
            var localEv = new CalendarEvent { Id = "l1", Title = "Local Note", StartLocal = now, EndLocal = now.AddMinutes(30), CalendarIds = new List<string> { "local-primary" } };
            var pendingCloudEv = new CalendarEvent { Id = "p1", Title = "Pending Upload", StartLocal = now.AddHours(1), EndLocal = now.AddHours(2), CalendarIds = new List<string> { "google" } }; // no RemoteEventIds["google"]
            var deletedRemoteEv = new CalendarEvent { Id = "d1", Title = "Deleted Remotely", StartLocal = now.AddHours(2), EndLocal = now.AddHours(3), CalendarIds = new List<string> { "google" }, RemoteEventIds = new Dictionary<string, string> { ["google"] = "g-old" } };
            var offlineCachedEv = new CalendarEvent { Id = "o1", Title = "Outlook Cached", StartLocal = now.AddHours(3), EndLocal = now.AddHours(4), CalendarIds = new List<string> { "outlook" }, RemoteEventIds = new Dictionary<string, string> { ["outlook"] = "o-1" } };
            var freshGoogleEv = new CalendarEvent { Id = "f1", Title = "Fresh Google", StartLocal = now.AddHours(4), EndLocal = now.AddHours(5), CalendarIds = new List<string> { "google" }, RemoteEventIds = new Dictionary<string, string> { ["google"] = "g-new" } };

            var merged = CalendarSyncService.MergeSyncedEvents(
                existingEvents: new[] { localEv, pendingCloudEv, deletedRemoteEv, offlineCachedEv },
                fetchedCloudEvents: new[] { freshGoogleEv },
                localCalendarIds: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "local-primary" },
                succeededCloudCalendarIds: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "google" });

            bool mergeOk = merged.Count == 4
                && merged.Exists(e => e.Title == "Local Note")
                && merged.Exists(e => e.Title == "Pending Upload")
                && merged.Exists(e => e.Title == "Outlook Cached")
                && merged.Exists(e => e.Title == "Fresh Google")
                && !merged.Exists(e => e.Title == "Deleted Remotely");
            Check(mergeOk, "Sync merge preserves local, pending cloud, & transient-offline events");

            // Test read-only Holiday/ICS exclusion in NaturalTimeParser
            var calsWithHol = new List<ConnectedCalendar>
            {
                new ConnectedCalendar { Id = "outlook", Provider = CalendarProvider.Outlook, Alias = "Outlook", DefaultTarget = true, IsReadOnly = false },
                new ConnectedCalendar { Id = "google", Provider = CalendarProvider.Google, Alias = "Google", DefaultTarget = false, IsReadOnly = false },
                new ConnectedCalendar { Id = "holidays-de", Provider = CalendarProvider.Holidays, Alias = "DE", DefaultTarget = false, IsReadOnly = true }
            };
            var pRoBoth = NaturalTimeParser.Parse("Team Lunch 12:00 @both", now.Date, now, calsWithHol);
            var pRoTag = NaturalTimeParser.Parse("Holiday Trip 10:00 @DE", now.Date, now, calsWithHol);
            Check(pRoBoth.TargetCalendarIds.Count == 2 && !pRoBoth.TargetCalendarIds.Contains("holidays-de")
                  && pRoTag.TargetCalendarIds.Count == 1 && pRoTag.TargetCalendarIds[0] == "outlook",
                  "NaturalTimeParser excludes read-only Holiday/ICS calendars from @both and @alias");

            // Test webcal:// normalization
            string normUrl = IcsCalendarClient.NormalizeIcsUrl("webcal://example.com/holidays/basic.ics");
            Check(normUrl == "https://example.com/holidays/basic.ics", "ICS webcal:// URL normalizes to https://");

            // Test RFC 5545 .ics parsing (line unfolding, unescaping, exclusive DTEND, UTC, VALARM ignore, YEARLY RRULE, CANCELLED)
            string sampleIcs =
                "BEGIN:VCALENDAR\r\n" +
                "VERSION:2.0\r\n" +
                "X-WR-CALNAME:Germany\\, Public Holidays\r\n" +
                "BEGIN:VEVENT\r\n" +
                "UID:xmas-2026\r\n" +
                "DTSTART;VALUE=DATE:20261225\r\n" +
                "DTEND;VALUE=DATE:20261226\r\n" +
                "SUMMARY:1st Day of\r\n" +
                "  Christmas\\, DE\r\n" +
                "BEGIN:VALARM\r\n" +
                "SUMMARY:ALARM SHOULD BE IGNORED\r\n" +
                "END:VALARM\r\n" +
                "END:VEVENT\r\n" +
                "BEGIN:VEVENT\r\n" +
                "UID:utc-sync-1\r\n" +
                "DTSTART:20261226T140000Z\r\n" +
                "DTEND:20261226T153000Z\r\n" +
                "SUMMARY:Global Sync\\; Q4\r\n" +
                "END:VEVENT\r\n" +
                "BEGIN:VEVENT\r\n" +
                "UID:yearly-nyd\r\n" +
                "DTSTART;VALUE=DATE:20240101\r\n" +
                "DTEND;VALUE=DATE:20240102\r\n" +
                "RRULE:FREQ=YEARLY\r\n" +
                "SUMMARY:New Year's Day\r\n" +
                "END:VEVENT\r\n" +
                "BEGIN:VEVENT\r\n" +
                "UID:cancelled-1\r\n" +
                "STATUS:CANCELLED\r\n" +
                "DTSTART;VALUE=DATE:20261227\r\n" +
                "SUMMARY:Cancelled Event\r\n" +
                "END:VEVENT\r\n" +
                "END:VCALENDAR\r\n";

            var icsEvents = IcsCalendarClient.ParseIcs(
                sampleIcs,
                "holidays-de",
                new DateTime(2025, 1, 1),
                new DateTime(2027, 12, 31));

            var xmas = icsEvents.Find(e => e.Title == "1st Day of Christmas, DE");
            bool xmasOk = xmas != null && xmas.IsAllDay && xmas.StartLocal.Date == new DateTime(2026, 12, 25) && xmas.EndLocal.Date == new DateTime(2026, 12, 26);
            Check(xmasOk, "ICS parses folded SUMMARY, unescaping, exclusive all-day DTEND, and ignores VALARM");

            var utcEv = icsEvents.Find(e => e.Title == "Global Sync; Q4");
            DateTime expectedUtcLocal = new DateTime(2026, 12, 26, 14, 0, 0, DateTimeKind.Utc).ToLocalTime();
            Check(utcEv != null && !utcEv.IsAllDay && utcEv.StartLocal == expectedUtcLocal && utcEv.DurationMinutes == 90,
                  "ICS parses UTC timestamps into local time with accurate duration");

            int yearlyCount = icsEvents.FindAll(e => e.Title == "New Year's Day").Count;
            bool noCancelled = !icsEvents.Exists(e => e.Title == "Cancelled Event");
            Check(yearlyCount == 3 && noCancelled, "ICS expands RRULE:FREQ=YEARLY across active window and skips CANCELLED");

            // Test read-only remote feed refresh replaces stale ICS events cleanly
            var oldHol = new CalendarEvent { Id = "ics:holidays-de:old", Title = "Old Holiday", StartLocal = now.Date, EndLocal = now.Date.AddDays(1), IsAllDay = true, CalendarIds = new List<string> { "holidays-de" } };
            var newHol = new CalendarEvent { Id = "ics:holidays-de:new", Title = "Fresh Holiday", StartLocal = now.Date, EndLocal = now.Date.AddDays(1), IsAllDay = true, CalendarIds = new List<string> { "holidays-de" } };
            var mergedRo = CalendarSyncService.MergeSyncedEvents(
                existingEvents: new[] { oldHol },
                fetchedCloudEvents: new[] { newHol },
                localCalendarIds: new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                succeededCloudCalendarIds: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "holidays-de" },
                readOnlyCalendarIds: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "holidays-de" });
            Check(mergedRo.Count == 1 && mergedRo[0].Title == "Fresh Holiday", "Read-only remote ICS refresh replaces stale events cleanly");

            // Test explicit UTF-8 decoding with BOM + German umlauts + Thai script + localized preset URLs
            string utf8IcsRaw =
                "BEGIN:VCALENDAR\r\nVERSION:2.0\r\n" +
                "BEGIN:VEVENT\r\nUID:de-1\r\nDTSTART;VALUE=DATE:20261225\r\nDTEND;VALUE=DATE:20261226\r\nSUMMARY:Heiligabend / Tag der Deutschen Einheit (Größe & Straße)\r\nEND:VEVENT\r\n" +
                "BEGIN:VEVENT\r\nUID:th-1\r\nDTSTART;VALUE=DATE:20261205\r\nDTEND;VALUE=DATE:20261206\r\nSUMMARY:วันพ่อแห่งชาติ · วันสงกรานต์\r\nEND:VEVENT\r\n" +
                "END:VCALENDAR\r\n";
            byte[] utf8WithBom = new byte[] { 0xEF, 0xBB, 0xBF };
            byte[] payloadBytes = Encoding.UTF8.GetBytes(utf8IcsRaw);
            byte[] combined = new byte[utf8WithBom.Length + payloadBytes.Length];
            Buffer.BlockCopy(utf8WithBom, 0, combined, 0, utf8WithBom.Length);
            Buffer.BlockCopy(payloadBytes, 0, combined, utf8WithBom.Length, payloadBytes.Length);
            string decodedUtf8 = IcsCalendarClient.DecodeUtf8(combined);
            var utf8Events = IcsCalendarClient.ParseIcs(decodedUtf8, "holidays-th", new DateTime(2026, 1, 1), new DateTime(2026, 12, 31));
            var dePreset = IcsCalendarClient.HolidayPresets[0];
            var thPreset = IcsCalendarClient.HolidayPresets[1];
            bool utf8Ok = utf8Events.Exists(e => e.Title.Contains("Größe & Straße"))
                          && utf8Events.Exists(e => e.Title == "วันพ่อแห่งชาติ · วันสงกรานต์")
                          && dePreset.FeedUrl.Contains("de.german%23holiday")
                          && thPreset.FeedUrl.Contains("th.th%23holiday");
            Check(utf8Ok, "ICS explicit UTF-8 (BOM + German/Thai script) & localized DE/TH holiday presets");

            // Test StartMinimized vs LastWindowVisible startup state resolution
            var sDefault = new WidgetSettings();
            var sForceMin = new WidgetSettings { StartMinimized = true, LastWindowVisible = true };
            var sLastHidden = new WidgetSettings { StartMinimized = false, LastWindowVisible = false };
            bool startStateOk = !MainWindow.ComputeShouldStartMinimized(sDefault)
                                && MainWindow.ComputeShouldStartMinimized(sForceMin)
                                && MainWindow.ComputeShouldStartMinimized(sLastHidden);
            Check(startStateOk, "StartMinimized & LastWindowVisible startup visibility logic");

            // Test pure-portable collision-free storage paths (beside exe only, no %APPDATA%)
            string exeDir = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
            bool pathsOk = string.Equals(SettingsManager.ActiveDataDir, exeDir, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(Path.GetFileName(SettingsManager.ActiveSettingsPath), "calquick-settings.json", StringComparison.Ordinal)
                        && string.Equals(Path.GetFileName(SettingsManager.ActiveCachePath), "calquick-cache.json", StringComparison.Ordinal)
                        && string.Equals(Path.GetFileName(SettingsManager.ActiveTokenVaultPath), "calquick-tokens.bin", StringComparison.Ordinal)
                        && string.Equals(Path.GetFileName(SettingsManager.ActiveImportsDir), "calquick-imports", StringComparison.Ordinal);
            Check(pathsOk, "Pure-portable calquick-* storage paths resolve beside exe");

            // Test v1.10 OAuthDefaults credential resolution precedence (user override -> built-in release default)
            var outDefault = OAuthDefaults.ResolveOutlookCredentials("", "builtin-outlook-id");
            var outOverride = OAuthDefaults.ResolveOutlookCredentials("custom-outlook-id", "builtin-outlook-id");
            var outEmpty = OAuthDefaults.ResolveOutlookCredentials("", "");
            bool outlookOAuthOk = outDefault.ClientId == "builtin-outlook-id" && outDefault.UsingBuiltIn
                               && outOverride.ClientId == "custom-outlook-id" && !outOverride.UsingBuiltIn
                               && outEmpty.ClientId == string.Empty && !outEmpty.UsingBuiltIn;
            Check(outlookOAuthOk, "OAuthDefaults Outlook credential resolution (custom override -> built-in default)");

            var gDefault = OAuthDefaults.ResolveGoogleCredentials("", "", "builtin-g-id", "builtin-g-sec");
            var gOverrideWithSec = OAuthDefaults.ResolveGoogleCredentials("custom-g-id", "custom-g-sec", "builtin-g-id", "builtin-g-sec");
            var gOverrideNoSec = OAuthDefaults.ResolveGoogleCredentials("custom-g-id", "", "builtin-g-id", "builtin-g-sec");
            bool googleOAuthOk = gDefault.ClientId == "builtin-g-id" && gDefault.ClientSecret == "builtin-g-sec" && gDefault.UsingBuiltIn
                              && gOverrideWithSec.ClientId == "custom-g-id" && gOverrideWithSec.ClientSecret == "custom-g-sec" && !gOverrideWithSec.UsingBuiltIn
                              && gOverrideNoSec.ClientId == "custom-g-id" && gOverrideNoSec.ClientSecret == null && !gOverrideNoSec.UsingBuiltIn;
            Check(googleOAuthOk, "OAuthDefaults Google credential resolution (never mixes built-in secret with custom Client ID)");

            Check(GoogleCalendarClient.Scopes == "https://www.googleapis.com/auth/calendar.events.owned https://www.googleapis.com/auth/userinfo.email",
                "Google sign-in asks only for owned-calendar events and the email address");
            const string emailOnly = "email https://www.googleapis.com/auth/userinfo.email openid";
            Check(OAuthLoopbackService.IsRequiredScopeMissing(emailOnly, GoogleCalendarClient.EventsScope)
                  && OAuthLoopbackService.IsRequiredScopeMissing(emailOnly + " " + GoogleCalendarClient.EventsScope + ".readonly", GoogleCalendarClient.EventsScope)
                  && !OAuthLoopbackService.IsRequiredScopeMissing(emailOnly + " " + GoogleCalendarClient.EventsScope, GoogleCalendarClient.EventsScope)
                  && !OAuthLoopbackService.IsRequiredScopeMissing(null, GoogleCalendarClient.EventsScope)
                  && !OAuthLoopbackService.IsRequiredScopeMissing(emailOnly, null),
                "Google sign-in without the calendar box ticked is detected");

            var broken = new ConnectedCalendar { Id = "outlook-1", Provider = CalendarProvider.Outlook, AccountEmail = "Me@example.com", NeedsReconnect = true };
            var healthy = new ConnectedCalendar { Id = "outlook-2", Provider = CalendarProvider.Outlook, AccountEmail = "other@example.com" };
            var sameProvider = new[] { healthy, broken };
            Check(CalendarSyncService.FindBrokenConnection(sameProvider, CalendarProvider.Outlook, "me@example.com") == broken
                  && CalendarSyncService.FindBrokenConnection(sameProvider, CalendarProvider.Outlook, "other@example.com") == null
                  && CalendarSyncService.FindBrokenConnection(sameProvider, CalendarProvider.Google, "me@example.com") == null,
                "Signing in again repairs only the broken calendar of the same account");

            // Use an empty temporary data folder so the test window never reads or writes real settings
            string testDir = Path.Combine(Path.GetTempPath(), "calquick-selftest-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(testDir);
            List<string> missingModals;
            try
            {
                SettingsManager.OverrideDataDir = testDir;
                missingModals = MainWindow.RunEmbeddedSettingsSelfTest();
            }
            finally
            {
                SettingsManager.OverrideDataDir = null;
                try { Directory.Delete(testDir, recursive: true); } catch { }
            }
            Check(missingModals.Count == 0, $"Outlook, Google and Holidays pop-ups open inside SnapDeck (missing: {string.Join(", ", missingModals)})");

            string reportPath = Path.Combine(Path.GetTempPath(), "calquick-selftest.txt");
            File.WriteAllText(reportPath, sb.ToString());
            return failures == 0 ? 0 : 1;
        }
    }
}
