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

            var app = new Application
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown
            };

            var window = new MainWindow();

            var watcher = new Thread(() =>
            {
                while (true)
                {
                    showEvent.WaitOne();
                    if (app.Dispatcher.HasShutdownStarted) break;
                    app.Dispatcher.BeginInvoke(() => window.BringToFront());
                }
            })
            {
                IsBackground = true
            };
            watcher.Start();

            app.SessionEnding += (_, _) => window.PrepareShutdown();
            window.Show();
            app.Run(window);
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

            string reportPath = Path.Combine(Path.GetTempPath(), "calquick-selftest.txt");
            File.WriteAllText(reportPath, sb.ToString());
            return failures == 0 ? 0 : 1;
        }
    }
}
