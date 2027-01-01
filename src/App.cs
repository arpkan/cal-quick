using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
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

        /// <summary>Delete and Undo with a pretend Google calendar. Nothing leaves this PC.</summary>
        private static void RunDeleteUndoTests(Action<bool, string> check)
        {
            var settings = new WidgetSettings
            {
                Calendars = new List<ConnectedCalendar>
                {
                    new ConnectedCalendar { Id = "g", Provider = CalendarProvider.Google, Alias = "Personal", Visible = true }
                }
            };
            var day = new DateTime(2027, 1, 15, 14, 30, 0);
            CalendarEvent Make(string id) => new CalendarEvent
            {
                Id = id, Title = id, StartLocal = day, EndLocal = day.AddHours(1),
                CalendarIds = new List<string> { "g" },
                RemoteEventIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["g"] = "remote-" + id }
            };
            var all = new[] { "undo", "send", "offline", "gone", "refused" };
            File.WriteAllText(SettingsManager.ActiveCachePath, System.Text.Json.JsonSerializer.Serialize(
                new CachedCalendarData { Events = all.Select(Make).ToList() }));

            var sent = new List<string>();
            var messages = new List<string>();
            Func<ConnectedCalendar, string, Task> server = (_, remoteId) =>
            {
                lock (sent) sent.Add(remoteId);
                return remoteId switch
                {
                    "remote-offline" => throw new System.Net.Http.HttpRequestException("no internet"),
                    "remote-gone" => throw new System.Net.Http.HttpRequestException("gone", null, System.Net.HttpStatusCode.Gone),
                    "remote-refused" => throw new System.Net.Http.HttpRequestException("no", null, System.Net.HttpStatusCode.Forbidden),
                    _ => Task.CompletedTask
                };
            };
            var visible = new HashSet<string> { "g" };
            var wait = TimeSpan.FromMilliseconds(200);

            using (var sync = new CalendarSyncService(settings) { RemoteDeleteOverride = server })
            {
                sync.DeleteFailed += messages.Add;
                string Shown() => string.Join(" ", sync.GetEventsForDate(day.Date, visible).Select(e => e.Title).OrderBy(x => x));
                CalendarEvent Find(string id) => sync.GetEventsForDate(day.Date, visible).First(e => e.Id == id);

                var undo = Find("undo");
                Task pending = Task.Run(() => sync.DeleteEventAsync(undo, wait));
                System.Threading.SpinWait.SpinUntil(() => !Shown().Contains("undo"), 2000);
                bool hidden = !Shown().Contains("undo");
                bool filtered = sync.WithoutDeleted(new[] { Make("undo"), Make("send") }).Count == 1;
                bool undone = sync.TryUndoDelete(undo);
                pending.Wait(5000);
                check(hidden && filtered && undone && sent.Count == 0 && Find("undo").RemoteEventIds["g"] == "remote-undo",
                    "Undo after delete keeps the original event and tells the calendar nothing");

                var gone = Find("send");
                Task.Run(() => sync.DeleteEventAsync(gone, wait)).Wait(5000);
                check(sent.SequenceEqual(new[] { "remote-send" }) && !Shown().Contains("send") && !sync.TryUndoDelete(Make("send"))
                      && sync.WithoutDeleted(new[] { Make("send") }).Count == 0,
                    "A delete is sent once, after the Undo time");

                foreach (string id in new[] { "gone", "refused", "offline" })
                {
                    var ev = Find(id);
                    Task.Run(() => sync.DeleteEventAsync(ev, TimeSpan.Zero)).Wait(5000);
                }
                check(messages.Count == 2 && messages[0].Contains("didn't allow") && messages[1].Contains("try again"),
                    $"A failed delete says so ({string.Join(" | ", messages)})");
                check(sync.WithoutDeleted(new[] { Make("offline"), Make("refused"), Make("gone") }).Select(e => e.Id).SequenceEqual(new[] { "refused" }),
                    "An unsent delete stays hidden, a refused one comes back");
            }

            // After a restart the unsent delete is still remembered
            using (var again = new CalendarSyncService(settings) { RemoteDeleteOverride = server })
            {
                check(again.WithoutDeleted(new[] { Make("offline") }).Count == 0
                      && !again.GetEventsForDate(day.Date, visible).Any(e => e.Id == "offline"),
                    "An unsent delete survives closing CalQuick");
            }

            // Several days typed at once become one event with the right end
            using (var local = new CalendarSyncService(new WidgetSettings()))
            {
                var draft = NaturalTimeParser.Parse("Trip 5-7 Jan", day, new DateTime(2026, 12, 31, 10, 0, 0), new List<ConnectedCalendar>());
                var trip = Task.Run(() => local.CreateEventAsync(draft)).GetAwaiter().GetResult();
                check(trip.IsAllDay && trip.StartLocal == new DateTime(2027, 1, 5) && trip.EndLocal == new DateTime(2027, 1, 8), "\"Trip 5-7 Jan\" lasts three days");
            }
            File.Delete(SettingsManager.ActiveCachePath);
        }

        private static void RunRepeatingIcsTests(Action<bool, string> check)
        {
            static List<CalendarEvent> Parse(string body, DateTime from, DateTime to) =>
                IcsCalendarClient.ParseIcs("BEGIN:VCALENDAR\r\n" + body.Replace("\n", "\r\n") + "\r\nEND:VCALENDAR\r\n", "ics", from, to);

            // Expected days inside January to April 2027, for an event starting on the given day at 09:00 PC time
            foreach (var (name, start, rule, want) in new[]
            {
                ("daily, 3 times", "20270104", "FREQ=DAILY;COUNT=3", "01-04 01-05 01-06"),
                ("every other day until", "20270104", "FREQ=DAILY;INTERVAL=2;UNTIL=20270110", "01-04 01-06 01-08 01-10"),
                ("weekdays", "20270107", "FREQ=DAILY;BYDAY=MO,TU,WE,TH,FR;COUNT=4", "01-07 01-08 01-11 01-12"),
                ("weekly", "20270401", "FREQ=WEEKLY", "04-01 04-08 04-15 04-22 04-29"),
                ("weekly from years ago", "20050103", "FREQ=WEEKLY;INTERVAL=13", "03-08"),
                ("Tuesday and Thursday, every 2 weeks", "20270105", "FREQ=WEEKLY;INTERVAL=2;BYDAY=TU,TH;COUNT=4", "01-05 01-07 01-19 01-21"),
                ("monthly on the 31st", "20270131", "FREQ=MONTHLY", "01-31 03-31"),
                ("second Tuesday", "20270112", "FREQ=MONTHLY;BYDAY=2TU", "01-12 02-09 03-09 04-13"),
                ("last Friday", "20270129", "FREQ=MONTHLY;BYDAY=-1FR", "01-29 02-26 03-26 04-30"),
                ("last day of the month", "20270131", "FREQ=MONTHLY;BYMONTHDAY=-1", "01-31 02-28 03-31 04-30"),
                ("last working day", "20270129", "FREQ=MONTHLY;BYDAY=MO,TU,WE,TH,FR;BYSETPOS=-1", "01-29 02-26 03-31 04-30"),
                ("yearly, third Monday in January", "20200120", "FREQ=YEARLY;BYMONTH=1;BYDAY=3MO", "01-18"),
                ("unsupported rule shows the first event", "20270104", "FREQ=HOURLY", "01-04"),
            })
            {
                var list = Parse($"BEGIN:VEVENT\nUID:r\nDTSTART:{start}T090000\nDTEND:{start}T100000\nRRULE:{rule}\nSUMMARY:R\nEND:VEVENT",
                    new DateTime(2027, 1, 1), new DateTime(2027, 4, 30, 23, 59, 59));
                string got = string.Join(" ", list.Select(e => e.StartLocal.ToString("MM-dd")));
                check(got == want && list.All(e => e.StartLocal.Hour == 9 && e.DurationMinutes == 60) && list.Select(e => e.Id).Distinct().Count() == list.Count,
                    $"Repeating .ics: {name}" + (got == want ? "" : $" -> {got} (expected {want})"));
            }

            // Moved, cancelled and removed dates of a weekly meeting, with the moved date listed before the series
            var changed = Parse(
                "BEGIN:VEVENT\nUID:w\nRECURRENCE-ID:20270111T090000\nDTSTART:20270112T140000\nDTEND:20270112T150000\nSUMMARY:Moved\nEND:VEVENT\n" +
                "BEGIN:VEVENT\nUID:w\nDTSTART:20270104T090000\nDTEND:20270104T100000\nRRULE:FREQ=WEEKLY;COUNT=5\nEXDATE:20270118T090000\nSUMMARY:Weekly\nEND:VEVENT\n" +
                "BEGIN:VEVENT\nUID:w\nRECURRENCE-ID:20270125T090000\nSTATUS:CANCELLED\nDTSTART:20270125T090000\nSUMMARY:Weekly\nEND:VEVENT",
                new DateTime(2027, 1, 1), new DateTime(2027, 12, 31));
            string changedGot = string.Join(" ", changed.OrderBy(e => e.StartLocal).Select(e => $"{e.Title}:{e.StartLocal:MM-dd}"));
            check(changedGot == "Weekly:01-04 Moved:01-12 Weekly:02-01", $"Repeating .ics: moved, cancelled and removed dates ({changedGot})");

            // 09:00 in New York must stay 09:00 there after the clocks change on 14 March 2027
            var ny = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
            var dst = Parse("BEGIN:VEVENT\nUID:ny\nDTSTART;TZID=America/New_York:20270308T090000\nDTEND;TZID=America/New_York:20270308T093000\nRRULE:FREQ=WEEKLY;UNTIL=20270322T130000Z\nSUMMARY:NY\nEND:VEVENT",
                new DateTime(2027, 1, 1), new DateTime(2027, 12, 31));
            check(dst.Count == 3 && dst.All(e => TimeZoneInfo.ConvertTime(e.StartLocal, TimeZoneInfo.Local, ny).TimeOfDay == new TimeSpan(9, 0, 0)),
                "Repeating .ics: keeps its local time when the clocks change");

            var allDay = Parse("BEGIN:VEVENT\nUID:ad\nDTSTART;VALUE=DATE:20270104\nDTEND;VALUE=DATE:20270106\nRRULE:FREQ=WEEKLY;UNTIL=20270118\nEXDATE;VALUE=DATE:20270111\nSUMMARY:Bin\nEND:VEVENT",
                new DateTime(2027, 1, 1), new DateTime(2027, 12, 31));
            check(allDay.Count == 2 && allDay.All(e => e.IsAllDay && (e.EndLocal - e.StartLocal).Days == 2) && allDay[1].StartLocal == new DateTime(2027, 1, 18),
                "Repeating .ics: all-day events over two days");
        }

        /// <summary>Thai and German phrases, on the same Thursday 31 December 2026, 10:07, with English and local Windows settings.</summary>
        private static void RunOtherLanguagePhraseTests(List<ConnectedCalendar> cals, Action<bool, string> check)
        {
            var now = new DateTime(2026, 12, 31, 10, 7, 0);
            var thai = new (string Input, string Want)[]
            {
                // Days
                ("นัดหมอพรุ่งนี้บ่ายสามโมงครึ่ง", "นัดหมอ|2027-01-01|15:30|30"),
                ("ตีกอล์ฟ มะรืนนี้ 7 โมงเช้า", "ตีกอล์ฟ|2027-01-02|07:00|30"),
                ("ประชุม วันศุกร์ 9:00", "ประชุม|2027-01-01|09:00|30"),
                ("ประชุมวันศุกร์หน้า 9 โมงเช้า", "ประชุม|2027-01-08|09:00|30"),
                ("ประชุมศุกร์นี้ 10.30 น.", "ประชุม|2027-01-01|10:30|30"),
                ("นัดวันพุธหน้าร้าน 10 โมง", "นัด หน้าร้าน|2027-01-06|10:00|30"),
                ("ประชุมอาทิตย์หน้า 9:00", "ประชุม|2027-01-07|09:00|30"),
                ("ส่งงาน อีก 3 วัน 9:00", "ส่งงาน|2027-01-03|09:00|30"),
                ("ประชุมทีม ทุกวันจันทร์ 9:00", "ประชุมทีม ทุกวันจันทร์|2027-01-04|09:00|30"),
                ("วิ่ง เสาร์-อาทิตย์ 6 โมงเช้า", "วิ่ง เสาร์-อาทิตย์|2027-01-02|06:00|30"),
                ("พบคุณจันทร์ พรุ่งนี้ 10:00", "พบคุณจันทร์|2027-01-01|10:00|30"),
                // Dates and Thai years
                ("ประชุม15มค 14:30", "ประชุม|2027-01-15|14:30|30"),
                ("ประชุม วันศุกร์ที่ 15 มกราคม 2570 เวลา 14.30 น.", "ประชุม|2027-01-15|14:30|30"),
                ("ประชุม 15 มกรา 70 บ่ายโมง", "ประชุม|2027-01-15|13:00|30"),
                ("ประชุม 15 ก.พ. 14 น.", "ประชุม|2027-02-15|14:00|30"),
                ("ประชุม 15/1/2570 14:30", "ประชุม|2027-01-15|14:30|30"),
                ("ประชุม 15/1/70 14:30", "ประชุม|2027-01-15|14:30|30"),
                ("ประชุม 15/1/27 14:30", "ประชุม|2027-01-15|14:30|30"),
                ("Meeting 15/1/2570 9:00", "Meeting|2027-01-15|09:00|30"),
                ("ประชุม วันที่ 5 9 โมง", "ประชุม|2027-01-05|09:00|30"),
                ("เที่ยวเชียงใหม่ 5-7 ม.ค.", "เที่ยวเชียงใหม่|2027-01-05|day3|0"),
                ("เที่ยวญี่ปุ่น 30 ม.ค. ถึง 2 ก.พ.", "เที่ยวญี่ปุ่น|2027-01-30|day4|0"),
                ("ลาพักร้อน พรุ่งนี้ ทั้งวัน", "ลาพักร้อน|2027-01-01|day1|0"),
                // Thai digits
                ("ห้อง ๕ ประชุม ๑๕/๑/๒๕๗๐ ๑๔:๓๐", "ห้อง ๕ ประชุม|2027-01-15|14:30|30"),
                ("ประชุม ๙-๑๑", "ประชุม|2026-12-31|09:00|120"),
                // The Thai clock
                ("ประชุม14:30", "ประชุม|2026-12-31|14:30|30"),
                ("ประชุม3pmพรุ่งนี้", "ประชุม|2027-01-01|15:00|30"),
                ("กินข้าวเย็นนี้ 6 โมง", "กินข้าว|2026-12-31|18:00|30"),
                ("วิ่งพรุ่งนี้เช้า 6 โมง", "วิ่ง|2027-01-01|06:00|30"),
                ("ประชุม 3 โมง", "ประชุม|2026-12-31|15:00|30"),
                ("กินข้าว 2 ทุ่มครึ่ง", "กินข้าว|2026-12-31|20:30|30"),
                ("ประชุมเที่ยงครึ่ง", "ประชุม|2026-12-31|12:30|30"),
                ("กินข้าวเที่ยงกับแม่ พรุ่งนี้", "กินข้าวเที่ยงกับแม่|2027-01-01|12:00|30"),
                ("ดูหนังคืนนี้", "ดูหนัง|2026-12-31|20:00?|30"),
                ("ดูบอลคืนนี้ตี 2", "ดูบอล|2027-01-01|02:00|30"),
                ("เคาท์ดาวน์ เที่ยงคืน", "เคาท์ดาวน์|2027-01-01|00:00|30"),
                ("ไปห้างบ่ายนี้", "ไปห้าง บ่ายนี้|2026-12-31|14:00?|30"),
                // Lengths and ranges
                ("ประชุมบ่าย 2-4", "ประชุม|2026-12-31|14:00|120"),
                ("ประชุม 9-11 โมง", "ประชุม|2026-12-31|09:00|120"),
                ("ประชุม 9 โมงถึงเที่ยง", "ประชุม|2026-12-31|09:00|180"),
                ("ประชุม 9.00-10.30 น.", "ประชุม|2026-12-31|09:00|90"),
                ("ปาร์ตี้ 2-4 ทุ่ม", "ปาร์ตี้|2026-12-31|20:00|120"),
                ("ประชุม 14:30 1 ชม. 30 นาที", "ประชุม|2026-12-31|14:30|90"),
                ("ประชุม 14:30 ชั่วโมงครึ่ง", "ประชุม|2026-12-31|14:30|90"),
                ("ประชุม 14:30 ครึ่งชั่วโมง", "ประชุม|2026-12-31|14:30|30"),
                ("โทรหาแม่ อีก 2 ชั่วโมง", "โทรหาแม่|2026-12-31|12:10|30"),
                // Not dates or times
                ("กินข้าว 3-4 คน 1 ทุ่ม", "กินข้าว 3-4 คน|2026-12-31|19:00|30"),
                ("จ่ายค่าไฟ 850.50 บาท พรุ่งนี้", "จ่ายค่าไฟ 850.50 บาท|2027-01-01|09:00?|30"),
                ("\"วันศุกร์ 13\" พรุ่งนี้ 2 ทุ่ม", "วันศุกร์ 13|2027-01-01|20:00|30"),
            };
            var german = new (string Input, string Want)[]
            {
                // Days. "morgen" is tomorrow or morning
                ("Zahnarzt morgen um 15 Uhr", "Zahnarzt|2027-01-01|15:00|30"),
                ("Zahnarzt morgen früh um 8", "Zahnarzt|2027-01-01|08:00|30"),
                ("Zahnarzt Montag Morgen 9 Uhr", "Zahnarzt|2027-01-04|09:00|30"),
                ("Guten Morgen Kaffee 9 Uhr", "Guten Morgen Kaffee|2026-12-31|09:00|30"),
                ("Meeting übermorgen 9 Uhr", "Meeting|2027-01-02|09:00|30"),
                ("Meeting Montag 10:00", "Meeting|2027-01-04|10:00|30"),
                ("Meeting nächste Woche Mittwoch 9 Uhr", "Meeting|2027-01-06|09:00|30"),
                ("Meeting nächste Woche 9 Uhr", "Meeting|2027-01-07|09:00|30"),
                ("Do 14 Uhr Arzt", "Arzt|2027-01-07|14:00|30"),
                ("Yoga jeden Montag 18 Uhr", "Yoga jeden Montag|2027-01-04|18:00|30"),
                ("Miete zahlen in einer Woche", "Miete zahlen|2027-01-07|09:00?|30"),
                ("Bericht bis Freitag 17 Uhr", "Bericht|2027-01-01|17:00|30"),
                // Dates
                ("Zahnarzt 15. Januar 14:30", "Zahnarzt|2027-01-15|14:30|30"),
                ("Zahnarzt am Freitag, den 15. Januar 2027 um 14.30 Uhr", "Zahnarzt|2027-01-15|14:30|30"),
                ("Zahnarzt Fr 15.1. 9:00", "Zahnarzt|2027-01-15|09:00|30"),
                ("Arzt, 12.2., 8:15 Uhr", "Arzt|2027-02-12|08:15|30"),
                ("Termin am 5. 9.30 Uhr", "Termin|2027-01-05|09:30|30"),
                ("Urlaub vom 5. bis 7. Januar", "Urlaub|2027-01-05|day3|0"),
                ("Urlaub 5.-7.1.", "Urlaub|2027-01-05|day3|0"),
                ("Urlaub 30. Januar bis 2. Februar", "Urlaub|2027-01-30|day4|0"),
                ("Urlaub von Montag bis Mittwoch", "Urlaub|2027-01-04|day3|0"),
                ("Urlaub ganztägig", "Urlaub|2026-12-31|day1|0"),
                // Times
                ("Essen Freitag 19-21 Uhr", "Essen|2027-01-01|19:00|120"),
                ("Essen Freitagabend 8 Uhr", "Essen|2027-01-01|20:00|30"),
                ("Essen heute Abend", "Essen|2026-12-31|20:00?|30"),
                ("Kino abends", "Kino|2026-12-31|20:00?|30"),
                ("Treffen morgen Mittag", "Treffen|2027-01-01|12:00?|30"),
                ("Kino heute halb 8", "Kino|2026-12-31|19:30|30"),
                ("Kino morgen um halb neun", "Kino|2027-01-01|08:30|30"),
                ("Kino Viertel vor 8 abends", "Kino|2026-12-31|19:45|30"),
                ("Handwerker zwischen 9 und 11 Uhr", "Handwerker|2026-12-31|09:00|120"),
                ("Meeting von 2 bis 4", "Meeting|2026-12-31|14:00|120"),
                ("Kaffee um drei mit Anna", "Kaffee mit Anna|2026-12-31|15:00|30"),
                ("Treffen um 9 am Montag", "Treffen|2027-01-04|09:00|30"),
                ("Treffen heute 12:00 am Bahnhof", "Treffen am Bahnhof|2026-12-31|12:00|30"),
                ("Party heute Nacht um 2", "Party|2027-01-01|02:00|30"),
                ("Silvester Mitternacht", "Silvester|2027-01-01|00:00|30"),
                // Lengths
                ("Meeting 10 Uhr 1,5 Stunden", "Meeting|2026-12-31|10:00|90"),
                ("Meeting 10 Uhr eine halbe Stunde", "Meeting|2026-12-31|10:00|30"),
                ("Meeting 10 Uhr 1 Std. 30 Min.", "Meeting|2026-12-31|10:00|90"),
                ("Mama anrufen in 2 Stunden", "Mama anrufen|2026-12-31|12:10|30"),
                // Not dates or times
                ("Essen mit 3-4 Personen 19 Uhr", "Essen mit 3-4 Personen|2026-12-31|19:00|30"),
                ("Elternabend Dienstag 19 Uhr", "Elternabend|2027-01-05|19:00|30"),
                ("Mittag mit Anna morgen 12:30", "Mittag mit Anna|2027-01-01|12:30|30"),
                // English that looks a little German
                ("Do laundry", "Do laundry|2026-12-31|10:30?|30"),
                ("Call Mai 3pm", "Call Mai|2026-12-31|15:00|30"),
                ("Lunch with Juli 1pm", "Lunch with Juli|2026-12-31|13:00|30"),
            };
            var before = CultureInfo.CurrentCulture;
            try
            {
                foreach (var (language, windows, cases) in new[]
                {
                    ("Thai", "en-GB", thai), ("Thai", "th-TH", thai), ("German", "en-GB", german), ("German", "de-DE", german)
                })
                {
                    CultureInfo.CurrentCulture = new CultureInfo(windows);
                    var wrong = new List<string>();
                    foreach (var (input, want) in cases)
                    {
                        string got;
                        try
                        {
                            var r = NaturalTimeParser.Parse(input, now.Date, now, cals);
                            string start = r.IsAllDay ? "day" + r.AllDayDays : $"{r.StartMinutes / 60:00}:{r.StartMinutes % 60:00}" + (r.IsGuessedTime ? "?" : "");
                            got = $"{r.Title}|{r.TargetDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}|{start}|{r.DurationMinutes}";
                        }
                        catch (Exception ex) { got = ex.GetType().Name; }
                        if (got != want) wrong.Add($"\"{input}\" -> {got} (expected {want})");
                    }
                    if (language == "German")
                    {
                        var mo = NaturalTimeParser.Parse("Mo 10:00 Zahnarzt", now.Date, now, cals);
                        string want = windows == "de-DE" ? "Zahnarzt 4" : "Mo Zahnarzt 31";
                        if ($"{mo.Title} {mo.TargetDate.Day}" != want) wrong.Add($"\"Mo 10:00 Zahnarzt\" -> {mo.Title} {mo.TargetDate.Day} (expected {want})");
                    }
                    check(wrong.Count == 0, $"{language} quick add, {cases.Length} phrases, {windows} Windows" + (wrong.Count == 0 ? "" : ": " + string.Join("; ", wrong)));
                }
            }
            finally { CultureInfo.CurrentCulture = before; }
        }

        /// <summary>Typed phrase -> title, date, start and length. Thursday 31 December 2026, 10:07.</summary>
        private static void RunParserPhraseTests(List<ConnectedCalendar> cals, Action<bool, string> check)
        {
            var now = new DateTime(2026, 12, 31, 10, 7, 0);
            // start: "HH:mm", "day" (all day) or "auto" (no time typed)
            var cases = new (string Input, string Title, string Date, string Start, int Minutes)[]
            {
                // Dates
                ("Dentist 15 Jan 3pm", "Dentist", "2027-01-15", "15:00", 30),
                ("Dentist Jan 15 14:30 1h", "Dentist", "2027-01-15", "14:30", 60),
                ("Dentist on Fri, 15th January at 3pm", "Dentist", "2027-01-15", "15:00", 30),
                ("Dentist 2027-01-15 14:30", "Dentist", "2027-01-15", "14:30", 30),
                ("Dentist 15.01. 9:00", "Dentist", "2027-01-15", "09:00", 30),
                ("Dentist 15.01.2027 9:00", "Dentist", "2027-01-15", "09:00", 30),
                ("Dentist 1/15 3pm", "Dentist", "2027-01-15", "15:00", 30),
                ("Dentist 15/1 3pm", "Dentist", "2027-01-15", "15:00", 30),
                ("Party 31 Dec 8pm", "Party", "2026-12-31", "20:00", 30),
                ("Leap 29 Feb all day", "Leap", "2028-02-29", "day", 0),
                ("Renew passport March 3, 2028", "Renew passport", "2028-03-03", "auto", 30),
                ("Invoice in 3 days 9:00", "Invoice", "2027-01-03", "09:00", 30),
                ("Dentist next Monday 9am", "Dentist", "2027-01-04", "09:00", 30),
                ("Dentist Monday 9am", "Dentist", "2027-01-04", "09:00", 30),
                ("Dentist next Sunday 9am", "Dentist", "2027-01-10", "09:00", 30),
                ("Lunch on Friday 12:00", "Lunch", "2027-01-01", "12:00", 30),
                // Times and lengths
                ("Lunch with Sam at 3pm", "Lunch with Sam", "2026-12-31", "15:00", 30),
                ("Lunch noon", "Lunch", "2026-12-31", "12:00", 30),
                ("Lunch tomorrow at noon 1h", "Lunch", "2027-01-01", "12:00", 60),
                ("Movie tonight", "Movie", "2026-12-31", "20:00", 30),
                ("Movie tonight at 9", "Movie", "2026-12-31", "21:00", 30),
                ("Call Bob at 3", "Call Bob", "2026-12-31", "15:00", 30),
                ("Call at 10 with Bob", "Call with Bob", "2026-12-31", "10:00", 30),
                ("Call mum in 2 hours", "Call mum", "2026-12-31", "12:10", 30),
                ("Tea in 20 min", "Tea", "2026-12-31", "10:30", 30),
                ("Workshop 14:00 2 hours", "Workshop", "2026-12-31", "14:00", 120),
                ("Standup 9:00 for 15 minutes", "Standup", "2026-12-31", "09:00", 15),
                ("Review 9:00 1h30m", "Review", "2026-12-31", "09:00", 90),
                ("Review 9:00 1h 30m", "Review", "2026-12-31", "09:00", 90),
                ("Review 9:00 1 hour 30 minutes", "Review", "2026-12-31", "09:00", 90),
                ("Review 9:00 1h30", "Review", "2026-12-31", "09:00", 90),
                ("Review 9:00 1.5h", "Review", "2026-12-31", "09:00", 90),
                ("Dentist 14h30", "Dentist", "2026-12-31", "14:30", 30),
                ("Shop 3 to 5pm", "Shop", "2026-12-31", "15:00", 120),
                ("Shop from 9:00 to 10:30", "Shop", "2026-12-31", "09:00", 90),
                ("Coffee 3 p.m.", "Coffee", "2026-12-31", "15:00", 30),
                ("Yoga 7am", "Yoga", "2026-12-31", "07:00", 30),
                // A plain number range gives way to a clear time
                ("Dinner 3-4 people 7pm", "Dinner 3-4 people", "2026-12-31", "19:00", 30),
                ("Score 3-1 recap 8pm", "Score 3-1 recap", "2026-12-31", "20:00", 30),
                ("Dinner 3-4 people 19:00 2h", "Dinner 3-4 people", "2026-12-31", "19:00", 120),
                ("Dinner 7pm 3-4 people", "Dinner 3-4 people", "2026-12-31", "19:00", 30),
                ("Dinner 3-4 people at 7", "Dinner 3-4 people", "2026-12-31", "19:00", 30),
                ("Lunch 3-4 people noon", "Lunch 3-4 people", "2026-12-31", "12:00", 30),
                ("Dinner 3-4 people 7-9pm", "Dinner 3-4 people", "2026-12-31", "19:00", 120),
                ("Lunch tmr 11-1pm", "Lunch", "2027-01-01", "11:00", 120),
                ("Meeting 10-11", "Meeting", "2026-12-31", "10:00", 60),
                ("Meeting 10-11:30", "Meeting", "2026-12-31", "10:00", 90),
                // Words that look like dates or times but are not
                ("Buy sun cream", "Buy sun cream", "2026-12-31", "auto", 30),
                ("Enjoy the sun", "Enjoy the sun", "2026-12-31", "auto", 30),
                ("Brunch sun 11:00", "Brunch", "2027-01-03", "11:00", 30),
                ("Call Jan 3pm", "Call Jan", "2026-12-31", "15:00", 30),
                ("Call Jan 5-7pm", "Call Jan", "2026-12-31", "17:00", 120),
                ("Lunch with May 12:30", "Lunch with May", "2026-12-31", "12:30", 30),
                ("Lunch at 5 Guys", "Lunch at 5 Guys", "2026-12-31", "auto", 30),
                ("Plan 24/7 support", "Plan 24/7 support", "2026-12-31", "auto", 30),
                ("Buy 1/2 kg flour", "Buy 1/2 kg flour", "2026-12-31", "auto", 30),
                ("Dinner for 10 to 12 people", "Dinner for 10 to 12 people", "2026-12-31", "auto", 30),
                ("Read \"15 Jan\" report 3pm", "Read 15 Jan report", "2026-12-31", "15:00", 30),
                ("Fix 31 Feb bug", "Fix 31 Feb bug", "2026-12-31", "auto", 30),
            };
            foreach (var c in cases)
            {
                var r = NaturalTimeParser.Parse(c.Input, now.Date, now, cals, monthFirst: true);
                string start = r.IsAllDay ? "day" : r.IsGuessedTime && c.Start == "auto" ? "auto" : $"{r.StartMinutes / 60:00}:{r.StartMinutes % 60:00}";
                string got = $"{r.Title} | {r.TargetDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)} | {start} | {r.DurationMinutes}";
                string want = $"{c.Title} | {c.Date} | {c.Start} | {c.Minutes}";
                check(got == want && r.AllDayDays == 1, $"Parse \"{c.Input}\"" + (got == want ? "" : $" -> {got} (expected {want})"));
            }

            foreach (var (input, title, from, days) in new[]
            {
                ("Trip Jan 5-7", "Trip", "2027-01-05", 3),
                ("Trip 5-7 Jan", "Trip", "2027-01-05", 3),
                ("Trip Dec 30 - Jan 2", "Trip", "2027-12-30", 4),
                ("Trip from 15.01. to 17.01.", "Trip", "2027-01-15", 3),
                ("Fair Jan 5-7 9:00-17:00", "Fair 9:00-17:00", "2027-01-05", 3),
            })
            {
                var r = NaturalTimeParser.Parse(input, now.Date, now, cals);
                check(r.IsAllDay && r.AllDayDays == days && r.Title == title && r.TargetDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) == from,
                    $"Parse several days \"{input}\" -> {r.Title} | {r.TargetDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)} | {r.AllDayDays} days");
            }

            var us = NaturalTimeParser.Parse("Dentist 2/3 3pm", now.Date, now, cals, monthFirst: true);
            var eu = NaturalTimeParser.Parse("Dentist 2/3 3pm", now.Date, now, cals, monthFirst: false);
            check(us.TargetDate == new DateTime(2027, 2, 3) && eu.TargetDate == new DateTime(2027, 3, 2), "2/3 follows the Windows date order");

            try
            {
                NaturalTimeParser.Use24HourOverride = false;
                check(NaturalTimeParser.FormatMinutes(870) == "2:30pm" && NaturalTimeParser.FormatMinutes(0) == "12am" && NaturalTimeParser.FormatMinutes(720) == "12pm"
                      && NaturalTimeParser.FormatTimeRange(870, 930) == "2:30–3:30pm" && NaturalTimeParser.FormatTimeRange(690, 750) == "11:30am–12:30pm",
                      "12-hour times");
                NaturalTimeParser.Use24HourOverride = true;
                check(NaturalTimeParser.FormatTimeRange(870, 930) == "14:30–15:30", "24-hour times");
            }
            finally { NaturalTimeParser.Use24HourOverride = null; }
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

            RunParserPhraseTests(cals, Check);
            // English works the same on a German or Thai Windows
            var windowsCulture = CultureInfo.CurrentCulture;
            foreach (string windows in new[] { "de-DE", "th-TH" })
            {
                CultureInfo.CurrentCulture = new CultureInfo(windows);
                int phrases = 0;
                var wrong = new List<string>();
                RunParserPhraseTests(cals, (ok, name) => { phrases++; if (!ok) wrong.Add(name); });
                CultureInfo.CurrentCulture = windowsCulture;
                Check(wrong.Count == 0, $"English quick add, {phrases} checks, {windows} Windows" + (wrong.Count == 0 ? "" : ": " + string.Join("; ", wrong)));
            }
            RunOtherLanguagePhraseTests(cals, Check);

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

            RunRepeatingIcsTests(Check);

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

            Check(MainWindow.YearPageStart(2026) == 2020 && MainWindow.YearPageStart(2020) == 2020 && MainWindow.YearPageStart(2031) == 2020
                  && MainWindow.YearPageStart(2032) == 2032 && MainWindow.YearPageStart(2019) == 2008 && MainWindow.YearPageStart(1900) == 1900,
                "Year pages always start at the same years");

            var rangeStart = new DateTime(2026, 11, 16, 0, 0, 0, DateTimeKind.Utc);
            var rangeParts = OutlookCalendarClient.SplitRange(rangeStart, rangeStart.AddDays(2000), 365);
            Check(rangeParts.Count == 6 && rangeParts[0].From == rangeStart && rangeParts[^1].To == rangeStart.AddDays(2000)
                  && rangeParts.TrueForAll(p => p.To > p.From && (p.To - p.From).TotalDays <= 365 && p.To.Kind == DateTimeKind.Utc)
                  && Enumerable.Range(1, 5).All(i => rangeParts[i].From == rangeParts[i - 1].To)
                  && OutlookCalendarClient.SplitRange(rangeStart, rangeStart.AddDays(140), 365).Count == 1,
                "A long Outlook date range is split into parts of a year without gaps");

            // Use an empty temporary data folder so the test window never reads or writes real settings
            string testDir = Path.Combine(Path.GetTempPath(), "calquick-selftest-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(testDir);
            List<string> missingModals, signIn, unnamed, picker, pickerCompact, dayClicks, dayClicksCompact, weekScroll;
            try
            {
                SettingsManager.OverrideDataDir = testDir;
                RunDeleteUndoTests(Check);
                missingModals = MainWindow.RunEmbeddedSettingsSelfTest();
                signIn = MainWindow.RunSignInButtonSelfTest();
                unnamed = MainWindow.RunSpokenNamesSelfTest();
                picker = MainWindow.RunMonthPickerSelfTest(compact: false);
                pickerCompact = MainWindow.RunMonthPickerSelfTest(compact: true);
                dayClicks = MainWindow.RunDayClickSelfTest(compact: false);
                dayClicksCompact = MainWindow.RunDayClickSelfTest(compact: true);
                weekScroll = MainWindow.RunWeekScrollSelfTest();
            }
            finally
            {
                SettingsManager.OverrideDataDir = null;
                try { Directory.Delete(testDir, recursive: true); } catch { }
            }
            Check(missingModals.Count == 0, $"Outlook, Google and Holidays pop-ups open inside PopDeck (missing: {string.Join(", ", missingModals)})");

            Check(signIn.Count == 0, $"The Google and Microsoft sign-in buttons follow their logo, wording and color rules (wrong: {string.Join("; ", signIn)})");
            Check(unnamed.Count == 0, $"Screen readers can name every button and text box (missing: {string.Join(", ", unnamed)})");
            Check(picker.Count == 0, $"Month and year pickers (wrong: {string.Join("; ", picker)})");
            Check(pickerCompact.Count == 0, $"Month and year pickers in PopDeck's compact view (wrong: {string.Join("; ", pickerCompact)})");
            Check(dayClicks.Count == 0, $"A second click on a day or the today tile closes the agenda (wrong: {string.Join("; ", dayClicks)})");
            Check(dayClicksCompact.Count == 0, $"The same in PopDeck's compact view (wrong: {string.Join("; ", dayClicksCompact)})");
            Check(MainWindow.WeekStart(new DateTime(2027, 1, 3), true) == new DateTime(2026, 12, 28) && MainWindow.WeekStart(new DateTime(2027, 1, 3), false) == new DateTime(2027, 1, 3)
                  && MainWindow.MainMonth(new DateTime(2026, 12, 14), 5) == new DateTime(2026, 12, 1) && MainWindow.MainMonth(new DateTime(2026, 12, 21), 5) == new DateTime(2027, 1, 1),
                "Weeks that cross a year start on the right day and get the right month name");
            Check(weekScroll.Count == 0, $"The days scroll week by week with the wheel or a finger (wrong: {string.Join("; ", weekScroll)})");

            string reportPath = Path.Combine(Path.GetTempPath(), "calquick-selftest.txt");
            File.WriteAllText(reportPath, sb.ToString());
            return failures == 0 ? 0 : 1;
        }
    }
}
