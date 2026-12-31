using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace CalQuick
{
    /// <summary>
    /// Thai dates and times. Each one is rewritten as plain numbers ("พรุ่งนี้ บ่าย 3 โมง" -> "2027-01-01 15:00")
    /// and the main parser reads the result, so English input never goes through these rules.
    /// </summary>
    public static partial class NaturalTimeParser
    {
        private const RegexOptions ThRx = RegexOptions.CultureInvariant | RegexOptions.Compiled;
        private const string Th = @"\u0E00-\u0E7F";
        private static readonly Regex ThaiRx = new Regex("[" + Th + "]", ThRx);

        // Number words up to 12. "ห้าง", "ห้าม", "สามี" and "เก้าอี้" only start like numbers.
        private const string ThWordNum = @"สิบเอ็ด|สิบสอง|สิบ|หนึ่ง|สอง|สาม(?!ี)|สี่|ห้า(?!ง|ม)|หก|เจ็ด|แปด|เก้า(?!อี้)";
        private const string ThNum = @"(?:[0-9]{1,2}|" + ThWordNum + ")";
        private const string ThNotCount = @"(?![0-9]|[.:/][0-9]|\s*(?:วัน|นาที|ชั่วโมง|ชม))";
        // "3-4 คน" and "850.50 บาท" are amounts, never times
        private static readonly Regex ThCountRx = new Regex(@"(?<![0-9.:/-])[0-9][0-9.,]*(?:\s*[-–]\s*[0-9][0-9.,]*)?\s*(?:คน|ท่าน|ที่นั่ง|ห้อง|ชิ้น|บาท|กล่อง|แก้ว|ขวบ)", ThRx);

        private static readonly string[] ThMonths =
        {
            @"มกรา(?:คม)?", @"กุมภา(?:พันธ์)?", @"มีนา(?:คม)?", @"เมษา(?:ยน)?", @"พฤษภา(?:คม)?", @"มิถุนา(?:ยน)?",
            @"กรกฎา(?:คม)?", @"สิงหา(?:คม)?", @"กันยา(?:ยน)?", @"ตุลา(?:คม)?", @"พฤศจิกา(?:ยน)?", @"ธันวา(?:คม)?"
        };
        private static readonly string[] ThShortMonths =
        {
            @"ม\.?ค", @"ก\.?พ", @"มี\.?ค", @"เม\.?ย", @"พ\.?ค", @"มิ\.?ย", @"ก\.?ค", @"ส\.?ค", @"ก\.?ย", @"ต\.?ค", @"พ\.?ย", @"ธ\.?ค"
        };
        private static readonly string[] ThWeekdays = { "อาทิตย์", "จันทร์", "อังคาร", "พุธ", "พฤหัส(?:บดี|ฯ)?", "ศุกร์", "เสาร์" };
        private static readonly string ThWd = string.Join("|", ThWeekdays);
        // Short names ("ม.ค.", "มค") need a dot or a gap after them
        private static readonly string ThMon = "(?:" + string.Join("|", ThMonths) + "|(?:" + string.Join("|", ThShortMonths) + @")(?:\.|(?![" + Th + "])))";
        private static readonly string ThDayPrefix = @"(?:(?:ใน)?(?:วัน)?(?:" + ThWd + @")\s*,?\s*)?(?:(?:ใน)?(?:วัน)?ที่\s*)?";

        private static string ThDate(string n) =>
            ThDayPrefix + @"(?<![0-9.:/])(?<d" + n + @">[0-9]{1,2})(?:\s*(?:[-–]|ถึง)\s*(?:วันที่\s*)?(?<e" + n + @">[0-9]{1,2}))?\s*(?:เดือน\s*)?(?<m" + n + ">" + ThMon + @")" +
            @"(?:\s*(?:ปี\s*)?(?:พ\.?\s?ศ\.?\s*)?(?:(?<y" + n + @">2[45][0-9]{2}|20[0-9]{2})|(?<y" + n + @">[6-9][0-9])(?!\s*(?:คน|บาท|นาที|ชั่วโมง|ชม)))(?![0-9:]|\.[0-9]))?";

        private static readonly Regex ThDateRx = new Regex(ThDate("1") + @"(?:\s*(?:[-–]|ถึง)\s*" + ThDate("2") + ")?", ThRx);
        private static readonly Regex ThNumericDateRx = new Regex(
            ThDayPrefix + @"(?<![0-9A-Za-z$€£¥฿/.-])(?<date>[0-9]{1,2}/[0-9]{1,2}(?:/(?:[0-9]{4}|[0-9]{2}))?|[0-9]{1,2}\.[0-9]{1,2}\.(?:[0-9]{4}|[0-9]{2})|[0-9]{4}-[0-9]{1,2}-[0-9]{1,2})(?![0-9/])", ThRx);
        // Thai (Buddhist) years, whatever the language around them: 15/1/2570 and 2570-01-15
        private static readonly Regex BuddhistYearRx = new Regex(
            @"(?<![0-9/.-])(?:(?<a>[0-9]{1,2}(?<sep>[/.-])[0-9]{1,2}\k<sep>)(?<y>2[45][0-9]{2})(?![0-9])|(?<y>2[45][0-9]{2})(?<b>-[0-9]{1,2}-[0-9]{1,2})(?![0-9]))", ThRx);
        private static readonly Regex ShortYearRx = new Regex(@"(?<![0-9/.-])(?<a>[0-9]{1,2}(?<sep>[/.])[0-9]{1,2}\k<sep>)(?<y>[0-9]{2})(?![0-9:/])", ThRx);

        private static readonly Regex ThInRx = new Regex(@"อีก\s*(?<n>[0-9]{1,3}|" + ThWordNum + @")\s*(?<u>วัน|สัปดาห์|อาทิตย์|เดือน)", ThRx);
        private static readonly Regex ThRelativeRx = new Regex(@"(?<tonight>คืนนี้)|(?<today>วันนี้)|(?<tmr>พรุ่งนี้|พรุงนี้|พรุ้งนี้)|(?<after>มะรืน(?:นี้)?)", ThRx);
        private static readonly Regex ThPartTodayRx = new Regex(@"(?:ตอน)?(?<p>เช้า|บ่าย|เย็น|ค่ำ)(?:วัน)?นี้", ThRx);
        private static readonly Regex ThDayOnlyRx = new Regex(@"(?:ใน)?วัน(?:" + ThWd + @")?\s*ที่\s*(?<d>[0-9]{1,2})(?![0-9]|[.:/-][0-9])", ThRx);
        // "วันพุธหน้า" is next Wednesday, "วันพุธหน้าร้าน" is Wednesday in front of the shop
        private const string ThNext = @"หน้า(?!ร้าน|บ้าน|ตึก|โรง|ห้อง|ออฟฟิศ|ที่ทำ|ฝน|ร้อน|หนาว)";
        private static readonly Regex ThWeekdayRx = new Regex(
            @"(?<every>ทุก\s*)?(?:(?:ใน)?วัน(?<wd>" + ThWd + @")|(?<wd>จันทร์|อังคาร|พุธ|พฤหัส(?:บดี|ฯ)?|ศุกร์|เสาร์)(?=\s*(?:นี้|" + ThNext + @"))" +
            @"|(?<![" + Th + @"]|(?:คุณ|พี่|น้อง|ป้า|ยาย)\s)(?<wd>จันทร์|อังคาร|พุธ|พฤหัส(?:บดี|ฯ)?|ศุกร์|เสาร์)(?=$|[^" + Th + @"]|[-–]?อาทิตย์))" +
            @"(?<weekend>\s*[-–]?\s*(?:วัน)?อาทิตย์(?!\s*(?:นี้|" + ThNext + @")))?" +
            @"(?:\s*(?<next>(?:สัปดาห์|อาทิตย์)?" + ThNext + @")|\s*(?:สัปดาห์|อาทิตย์)?นี้)?", ThRx);
        private static readonly Regex ThNextWeekRx = new Regex(@"(?:สัปดาห์|อาทิตย์)" + ThNext, ThRx);
        private static readonly Regex ThAllDayRx = new Regex(@"(?:ตลอด)?ทั้งวัน|ตลอดวัน", ThRx);

        private const string ThHour = @"(?:ชั่วโมง|ช\.?ม\.?)";
        private static readonly Regex ThDurRx = new Regex(
            @"(?<in>อีก\s*)?(?:(?:เป็นเวลา|นาน|ใช้เวลา)\s*)?(?:(?<half>ครึ่ง)\s*" + ThHour +
            @"|(?<![0-9.:])(?<h>[0-9]{1,2}(?:\.[0-9]+)?|" + ThWordNum + @")\s*" + ThHour + @"(?:\s*(?<plus>ครึ่ง)|\s*(?<m>[0-9]{1,2})\s*นาที)?" +
            @"|(?<onehalf>ชั่วโมงครึ่ง)|(?<![0-9.:])(?<m>[0-9]{1,3})\s*นาที)", ThRx);

        // One clock time. The Thai clock counts 1-5 ทุ่ม from 7pm, and ตี is the small hours.
        private static string ThTime(string n) =>
            @"(?:(?:เวลา|ตอน|ช่วง|ตั้งแต่)\s*){0,2}(?:" +
            @"(?<mid" + n + @">เที่ยงคืน)" +
            @"|(?<noon" + n + @">(?<!ข้าว|มื้อ|อาหาร|พัก|ก่อน|หลัง)เที่ยง(?:วัน|ตรง)?(?!ธรรม|แท้))" + ThMinutes(n) +
            @"|(?<dawn" + n + @">(?<!ร์)ตี)\s*(?<h" + n + ">" + ThNum + ")" + ThNotCount + ThMinutes(n) +
            @"|(?<h" + n + ">" + ThNum + @")\s*(?<thum" + n + @">ทุ่ม)(?:ตรง)?" + ThMinutes(n) +
            @"|(?:(?<p" + n + @">เช้า|บ่าย|เย็น|ค่ำ)\s*)?(?<![0-9.:])(?<h" + n + ">" + ThNum + @")\s*(?<mong" + n + @">โมง)\s*(?:ตรง)?(?<p" + n + @">เช้า|บ่าย|เย็น)?" + ThMinutes(n) + @"(?:\s*(?<p" + n + @">เช้า|บ่าย|เย็น))?" +
            @"|(?<one" + n + @">บ่ายโมง)(?:ตรง)?" + ThMinutes(n) +
            @"|(?:(?<p" + n + @">เช้า|บ่าย|เย็น|ค่ำ)\s*)?(?<![0-9.:/$€£¥฿]|(?:เวอร์ชัน|รุ่น|[vV])\s?)(?<h" + n + @">[0-9]{1,2})(?<clock" + n + @">[:.])(?<min" + n + @">[0-5][0-9])(?![0-9]|[.:/][0-9]|\s*(?:บาท|กม|กก|ก\.|เมตร|ลิตร|ล้าน|%|am|pm|AM|PM))(?:\s*(?:น\.|น(?![" + Th + @"])|นาฬิกา))?(?:\s*(?<p" + n + @">เช้า|บ่าย|เย็น)(?![" + Th + @"]))?" +
            @"|(?<![0-9.:/])(?<h" + n + @">[0-9]{1,2})\s*(?<clock" + n + @">น\.|น(?![" + Th + @"])|นาฬิกา)" +
            @"|(?<p" + n + @">บ่าย)\s*(?<h" + n + ">" + ThNum + ")" + ThNotCount + @"(?:\s*(?<half" + n + ">ครึ่ง))?" +
            ")";
        private static string ThMinutes(string n) =>
            @"(?:\s*(?<half" + n + @">ครึ่ง)(?!ชั่วโมง|\s*ช\.?ม)|\s*(?<min" + n + @">[0-5]?[0-9])\s*นาที|\s*(?<min" + n + @">[0-5][0-9])" + ThNotCount + @"(?!\s*(?:[" + Th + @"]*(?:โมง|ทุ่ม)|น\.|[-–]|[a-zA-Z])))?";

        private const string ThTo = @"\s*(?:[-–]|(?:จน)?ถึง)\s*";
        private static readonly Regex ThTimeRx = new Regex(ThTime("1") + "(?:" + ThTo + ThTime("2") + ")?", ThRx);
        // "9-11 โมง", "2-4 ทุ่ม", "บ่าย 2-4", "9-11 น."
        private static readonly Regex ThSharedUnitRx = new Regex(
            @"(?:(?:เวลา|ตอน|ช่วง|ตั้งแต่)\s*){0,2}(?:(?<p>เช้า|บ่าย|เย็น|ค่ำ)\s*)?(?<![0-9.:/])(?<a>" + ThNum + ")" + ThTo + "(?<b>" + ThNum + @")\s*(?:(?<u>โมง|ทุ่ม)\s*(?<p>เช้า|บ่าย|เย็น)?|(?<u>น\.|น(?![" + Th + @"])|นาฬิกา))" +
            @"|(?:(?:ตอน|ช่วง)\s*)?(?<p>บ่าย)\s*(?<a>" + ThNum + ")" + ThTo + "(?<b>" + ThNum + ")" + ThNotCount, ThRx);
        // Thai is written without spaces, so "ประชุม3pm" needs a gap before the English rules can see it
        private static readonly Regex ThGluedRx = new Regex(@"(?<![a-zA-Z0-9.:/$€£¥฿])([0-9]{1,2}(?::[0-9]{2})?\s?(?:am|pm|hrs?|h|mins?))(?![a-zA-Z0-9])", ThRx | RegexOptions.IgnoreCase);

        private static readonly Regex ThBareRangeRx = new Regex(@"(?<!\S)[0-9]{1,2}\s*[-–]\s*[0-9]{1,2}(?!\S)", ThRx);
        private static readonly Regex ThLunchRx = new Regex(@"(?:ข้าว|มื้อ|อาหาร|พัก)เที่ยง", ThRx);

        /// <summary>Rewrites Thai dates and times as numbers. dayShift is 1 when a time falls after midnight of the named day.</summary>
        private static string TranslateThai(string text, DateTime today, List<string> quoted, out int dayShift, out int? suggested)
        {
            int shift = 0;
            dayShift = 0;
            suggested = null;
            text = ReplaceFolded(text, BuddhistYearRx, m =>
                m.Groups["a"].Value + (ThInt(m.Groups["y"].Value) - 543).ToString(CultureInfo.InvariantCulture) + m.Groups["b"].Value);
            bool thai = ThaiRx.IsMatch(text);
            if (thai || CultureInfo.CurrentCulture.Calendar is ThaiBuddhistCalendar)
            {
                // "15/1/70" is 2570 (2027) and "15/1/27" is 2027: take the year closer to today
                text = ReplaceFolded(text, ShortYearRx, m =>
                {
                    int y = ThInt(m.Groups["y"].Value), western = 2000 + y, buddhist = 1957 + y;
                    int year = Math.Abs(buddhist - today.Year) < Math.Abs(western - today.Year) ? buddhist : western;
                    return m.Groups["a"].Value + year.ToString(CultureInfo.InvariantCulture);
                });
            }
            if (!thai) return text;

            string Keep(string words) { quoted.Add(words); return $" __Q{quoted.Count - 1}__ "; }
            string original = text;
            text = ReplaceFolded(text, ThCountRx, m => Keep(original.Substring(m.Index, m.Length)));
            Match partToday = ThPartTodayRx.Match(text);
            if (partToday.Success) // "เย็นนี้ 6 โมง" -> today, "เย็น 6 โมง"
                text = text.Remove(partToday.Index, partToday.Length).Insert(partToday.Index, " วันนี้ " + partToday.Groups["p"].Value);

            // Dates, clearest first. Only one is used, like in English.
            bool tonight = false;
            string Day(DateTime d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            _ = Take(ref text, ThDateRx, m => ReadThaiDate(m, today))
                || Take(ref text, ThNumericDateRx, m => m.Groups["date"].Value)
                || Take(ref text, ThInRx, m =>
                {
                    int n = ThInt(m.Groups["n"].Value);
                    return Day(m.Groups["u"].Value switch
                    {
                        "วัน" => today.AddDays(n),
                        "เดือน" => today.AddMonths(n),
                        _ => today.AddDays(7 * n)
                    });
                })
                || Take(ref text, ThRelativeRx, m =>
                {
                    if (m.Groups["tonight"].Success) { tonight = true; return "tonight"; }
                    return Day(today.AddDays(m.Groups["tmr"].Success ? 1 : m.Groups["after"].Success ? 2 : 0));
                })
                || Take(ref text, ThDayOnlyRx, m => NextDayOfMonth(ThInt(m.Groups["d"].Value), today) is DateTime d ? Day(d) : null)
                || Take(ref text, ThWeekdayRx, m =>
                {
                    string day = Day(ComingWeekday(FindIn(ThWeekdays, m.Groups["wd"].Value), m.Groups["next"].Success, today));
                    if (!m.Groups["every"].Success && !m.Groups["weekend"].Success) return day;
                    // "ทุกวันจันทร์" and "เสาร์-อาทิตย์" mean more than one day, so the words stay in the title
                    return Keep(m.Value) + day;
                })
                || Take(ref text, ThNextWeekRx, _ => Day(today.AddDays(7)));

            if (!Take(ref text, ThAllDayRx, _ => "all day"))
            {
                string Clock(int min) => $"{min / 60:00}:{min % 60:00}";
                bool found = Take(ref text, ThSharedUnitRx, m =>
                    {
                        string unit = m.Groups["u"].Value, part = m.Groups["p"].Value;
                        int? a = ThaiHour(ThInt(m.Groups["a"].Value), unit, part), b = ThaiHour(ThInt(m.Groups["b"].Value), unit, part);
                        return a is int from && b is int to ? $"{Clock(from * 60)}-{Clock(to * 60)}" : null;
                    })
                    || Take(ref text, ThTimeRx, m =>
                    {
                        if (ReadThaiTime(m, "1") is not int from) return null;
                        bool pastMidnight = m.Groups["mid1"].Success || (tonight && from < 6 * 60);
                        string clock = Clock(from);
                        if (m.Groups["h2"].Success || m.Groups["mid2"].Success || m.Groups["noon2"].Success || m.Groups["one2"].Success)
                        {
                            if (ReadThaiTime(m, "2") is not int to) return null;
                            clock += "-" + Clock(to);
                        }
                        if (pastMidnight) shift = 1;
                        return clock;
                    });
                if (!found && partToday.Success)
                {
                    int at = text.IndexOf(" " + partToday.Groups["p"].Value, StringComparison.Ordinal);
                    if (at >= 0) text = text.Remove(at, 1 + partToday.Groups["p"].Length).Insert(at, Keep(partToday.Value));
                    suggested = partToday.Groups["p"].Value switch { "เช้า" => 9 * 60, "บ่าย" => 14 * 60, "เย็น" => 18 * 60, _ => 19 * 60 };
                }
                if (!found && ThLunchRx.IsMatch(text) && !Time12Rx.IsMatch(text)) text += " 12:00";
            }

            Take(ref text, ThDurRx, m =>
            {
                double minutes = m.Groups["half"].Success ? 30 : m.Groups["onehalf"].Success ? 90 : 0;
                if (m.Groups["h"].Success)
                    minutes = 60 * (double.TryParse(m.Groups["h"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double h) ? h : ThInt(m.Groups["h"].Value));
                if (m.Groups["plus"].Success) minutes += 30;
                if (m.Groups["m"].Success) minutes += ThInt(m.Groups["m"].Value);
                return (m.Groups["in"].Success ? "in " : "") + ((int)minutes).ToString(CultureInfo.InvariantCulture) + "m";
            });

            dayShift = shift;
            text = ReplaceFolded(text, ThBareRangeRx, m => m.Value);
            return ReplaceFolded(text, ThGluedRx, m => " " + m.Value + " ");
        }

        private static string? ReadThaiDate(Match m, DateTime today)
        {
            int? Year(string n)
            {
                if (!m.Groups["y" + n].Success) return null;
                int y = ThInt(m.Groups["y" + n].Value);
                return y < 100 ? y + 1957 : y >= 2400 ? y - 543 : y;
            }
            DateTime? Resolve(string dayGroup, string monthGroup, int? year, DateTime notBefore)
            {
                int day = ThInt(m.Groups[dayGroup].Value);
                string name = m.Groups[monthGroup].Value.TrimEnd('.');
                int month = Math.Max(FindIn(ThMonths, name), FindIn(ThShortMonths, name)) + 1;
                return ResolveDay(day, month, year, notBefore);
            }

            bool two = m.Groups["d2"].Success;
            bool span = !two && m.Groups["e1"].Success;
            if (two && (m.Groups["e1"].Success || m.Groups["e2"].Success)) return null;
            DateTime? first = Resolve("d1", "m1", Year("1") ?? (two && Year("2") is int y2 ? y2 : null), today);
            if (first == null) return null;
            string text = first.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (!two && !span) return text;
            DateTime? last = two ? Resolve("d2", "m2", Year("2"), first.Value) : Resolve("e1", "m1", first.Value.Year, first.Value);
            return last > first ? text + " - " + last.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null;
        }

        private static int? ReadThaiTime(Match m, string n)
        {
            bool Has(string g) => m.Groups[g + n].Success;
            int minutes = Has("half") ? 30 : Has("min") ? ThInt(m.Groups["min" + n].Value) : 0;
            if (minutes > 59) return null;
            if (Has("mid")) return 0;
            if (Has("noon")) return 12 * 60 + minutes;
            if (Has("one")) return 13 * 60 + minutes;
            string unit = Has("dawn") ? "ตี" : Has("thum") ? "ทุ่ม" : Has("mong") ? "โมง" : Has("clock") ? "น." : "";
            return ThaiHour(ThInt(m.Groups["h" + n].Value), unit, m.Groups["p" + n].Value) is int hour ? hour * 60 + minutes : null;
        }

        private static int? ThaiHour(int h, string unit, string part)
        {
            bool afternoon = part is "บ่าย" or "เย็น" or "ค่ำ";
            switch (unit)
            {
                case "ตี": return h is >= 1 and <= 6 ? h : null;
                case "ทุ่ม": return h is >= 1 and <= 5 ? h + 18 : null;
                case "โมง":
                    if (h is < 1 or > 11) return h is >= 12 and <= 23 ? h : null;
                    if (part == "เช้า") return h < 6 ? h + 6 : h; // the older "3 โมงเช้า" is 9:00
                    // On its own, 1-6 โมง is the afternoon, like "at 3" in English
                    return afternoon || h <= 6 ? h + 12 : h;
                case "":
                    return h is >= 1 and <= 11 ? h + 12 : h == 12 ? 12 : null;
                default:
                    if (h > 23) return null;
                    return afternoon && h is >= 1 and < 12 ? h + 12 : h;
            }
        }

        /// <summary>The date in the given year, or the next one from notBefore on. Null if it does not exist.</summary>
        private static DateTime? ResolveDay(int day, int month, int? year, DateTime notBefore)
        {
            if (month is < 1 or > 12 || day is < 1 or > 31) return null;
            for (int y = year ?? notBefore.Year; y <= (year ?? notBefore.Year + 8); y++)
                if (day <= DateTime.DaysInMonth(y, month) && (year != null || new DateTime(y, month, day) >= notBefore))
                    return new DateTime(y, month, day);
            return null;
        }

        private static DateTime? NextDayOfMonth(int day, DateTime today)
        {
            if (day is < 1 or > 31) return null;
            for (var month = new DateTime(today.Year, today.Month, 1); ; month = month.AddMonths(1))
                if (day <= DateTime.DaysInMonth(month.Year, month.Month) && month.AddDays(day - 1) >= today)
                    return month.AddDays(day - 1);
        }

        /// <summary>want: 0 = Sunday. nextWeek: the one in next week (weeks start on Monday), otherwise the first one after today.</summary>
        private static DateTime ComingWeekday(int want, bool nextWeek, DateTime today) => today.AddDays(nextWeek
            ? 7 - ((int)today.DayOfWeek + 6) % 7 + (want + 6) % 7
            : (want - (int)today.DayOfWeek + 6) % 7 + 1);

        private static int FindIn(string[] patterns, string name) => Array.FindIndex(patterns, p => Regex.IsMatch(name, "^(?:" + p + ")$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));

        private static int ThInt(string s) => s switch
        {
            "หนึ่ง" => 1, "สอง" => 2, "สาม" => 3, "สี่" => 4, "ห้า" => 5, "หก" => 6, "เจ็ด" => 7,
            "แปด" => 8, "เก้า" => 9, "สิบ" => 10, "สิบเอ็ด" => 11, "สิบสอง" => 12,
            _ => int.Parse(s, CultureInfo.InvariantCulture)
        };

        /// <summary>Thai digits as 0-9, same length, so a match here has the same position in the typed text.</summary>
        private static string FoldDigits(string s)
        {
            var sb = new StringBuilder(s);
            for (int i = 0; i < sb.Length; i++)
                if (sb[i] is >= '๐' and <= '๙') sb[i] = (char)('0' + (sb[i] - '๐'));
            return sb.ToString();
        }

        private static bool Take(ref string text, Regex rx, Func<Match, string?> read)
        {
            for (var m = rx.Match(FoldDigits(text)); m.Success; m = m.NextMatch())
            {
                if (read(m) is not string value) continue;
                text = text.Substring(0, m.Index) + " " + value + " " + text.Substring(m.Index + m.Length);
                return true;
            }
            return false;
        }

        private static string ReplaceFolded(string text, Regex rx, Func<Match, string> with)
        {
            var sb = new StringBuilder();
            int from = 0;
            foreach (Match m in rx.Matches(FoldDigits(text)))
            {
                sb.Append(text, from, m.Index - from).Append(with(m));
                from = m.Index + m.Length;
            }
            return sb.Append(text, from, text.Length - from).ToString();
        }
    }
}
