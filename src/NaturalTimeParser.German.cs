using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace CalQuick
{
    /// <summary>
    /// German dates and times, rewritten as plain numbers for the main parser ("morgen um halb 9" -> "2027-01-01 08:30").
    /// Only text with a clearly German date or time word gets here, so English input is not affected.
    /// </summary>
    public static partial class NaturalTimeParser
    {
        private const RegexOptions DeRx = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled;
        private static readonly string[] DeMonths =
        {
            "januar|jänner|jan", "februar|feber|feb", "märz|maerz|mär|mrz", "april|apr", "mai", "juni|jun",
            "juli|jul", "august|aug", "september|sept|sep", "oktober|okt", "november|nov", "dezember|dez"
        };
        private static readonly string[] DeWeekdays =
        {
            "sonntag|so", "montag|mo", "dienstag|di", "mittwoch|mi", "donnerstag|do", "freitag|fr", "samstag|sonnabend|sa"
        };
        private static readonly string DeMon = "(?:" + string.Join("|", DeMonths) + ")";
        private const string DeWd = "(?:sonntag|montag|dienstag|mittwoch|donnerstag|freitag|samstag|sonnabend)";
        // "do" and "so" are English words and "Mi" is a note, so short names count only with a capital, before a date or time
        private const string DeShortWd = @"(?-i:Mo|Di|Mi|Do|Fr|Sa|So)\b\.?";
        private const string DePart = "(?:früh|frueh|vormittags?|nachmittags?|mittags?|morgens?|abends?|nachts?)";
        private const string DeAfterPart = @"(?:\s+(?:am\s+|in\s+der\s+)?(?<p{0}>früh|frueh|vormittags|nachmittags|mittags|morgens|abends|nachts|(?<=am\s)(?:morgen|vormittag|nachmittag|abend)|(?<=der\s)nacht)\b)?";
        private const string DeWordNum = "zwei|drei|vier|fünf|fuenf|sechs|sieben|acht|neun|zehn|elf|zwölf|zwoelf";
        private const string DeHour = "(?:[0-9]{1,2}|eins?|" + DeWordNum + ")";
        private const string DeTo = @"\s*(?:[-–]|\bbis\b)\s*";
        private const string DeCount = @"(?:[0-9]{1,3}|ein(?:e[rmn]?)?|" + DeWordNum + ")";

        private static readonly Regex GermanRx = new Regex(
            @"\b(?:" + DeWd + "s?" + DePart + "?|heute|morgen|übermorgen|uebermorgen|uhr|halb|(?:drei)?viertel|mitternacht|mittags|abends|morgens|nachts|vormittags|nachmittags" +
            @"|(?:nächste[nrs]?|naechste[nrs]?|kommende[nrs]?)|ganztägig\w*|ganztaegig\w*|ganztags|ganzen?\s+tag|stunden?|std|minuten|tagen|wochen|bis|vom" +
            @"|(?:um|von|ab|gegen|zwischen)\s+(?:[0-9]|" + DeHour + @"\b))\b|\b[0-9]{1,2}\.?\s*(?:januar|jänner|februar|märz|maerz|mrz|mai|juni|juli|oktober|okt|dezember|dez)\b" +
            @"|\bin\s+" + DeCount + @"\s+(?:tag|woche|monat)|\b(?-i:Mo|Di|Mi|Do|Fr|Sa|So)\b\.?,?\s*[0-9]{1,2}\.|\b[0-9]{1,2}\.\s?[-–]\s?[0-9]{1,2}\.", DeRx);

        private static readonly Regex DeCountRx = new Regex(@"(?<![0-9.:/-])[0-9][0-9.,]*(?:\s*(?:[-–]|bis)\s*[0-9][0-9.,]*)?\s*(?:(?:personen|leute|gäste|kinder|plätze|stück|euro|eur|km|kg)\b|€)", DeRx);

        private static readonly string DeBeforeDate =
            @"(?:\b(?:am|ab|vom|von|bis|zum|den|der)\s+)?(?:\b(?:" + DeWd + @"|" + DeShortWd + @"),?\s*)?(?:\b(?:den|der|dem|am)\s+)?(?<![0-9.:/,-])";
        private static string DeDate(string n) =>
            DeBeforeDate + @"(?<d" + n + @">[0-9]{1,2})(?:\.?\s*(?:[-–]|bis(?:\s+zum)?)\s*(?<e" + n + @">[0-9]{1,2}))?" +
            @"(?:\.?\s*(?<m" + n + ">" + DeMon + @")\b\.?(?:,?\s+(?<y" + n + @">20[0-9]{2})\b(?!:))?" +
            @"|\.\s?(?<m" + n + @">[0-9]{1,2})\.(?:(?<y" + n + @">20[0-9]{2}|[0-9]{2})(?![0-9:]|\s*uhr))?)(?![0-9])";
        private static readonly Regex DeDateRx = new Regex(@"(?:,\s*)?" + DeDate("1") + @"(?:\s*(?:[-–]|\bbis\b(?:\s+zum)?)\s*" + DeDate("2") + ")?,?", DeRx);
        private static readonly Regex DeDayOnlyRx = new Regex(
            @"\b(?:(?:am|ab|bis\s+zum)\s+)(?:" + DeWd + @",?\s+(?:den\s+|dem\s+)?)?(?<d>[0-9]{1,2})\.(?![0-9]|\s*" + DeMon + @"\b|\s?[0-9]{1,2}\.(?![0-9]{2}\s*uhr))", DeRx);
        private static readonly Regex DeInDaysRx = new Regex(@"\bin\s+(?<n>" + DeCount + @")\s+(?<u>tag|woche|monat)(?:e[n]?|n)?\b", DeRx);

        // "morgen" is tomorrow, but not in "guten Morgen", "jeden Morgen" or "am Morgen"
        private const string DeTomorrow = @"(?<![-]|\b(?:guten|jeden|am|der|den|dem|diesen|vom|gegen|heute|" + DeWd + @")\s)\bmorgen\b(?!-)";
        private static readonly Regex DeRelativeRx = new Regex(
            @"(?:\b(?:ab|bis|für)\s+)?(?:(?<after>\b(?:übermorgen|uebermorgen)\b)|(?<today>\bheute\b)|(?<tmr>" + DeTomorrow + @"))(?:\s+(?<p>" + DePart + @")\b(?!-))?", DeRx);
        private const string DeNextWeek = @"(?:nächste[rn]?|naechste[rn]?|kommende[rn]?)\s+woche";
        private static readonly Regex DeWeekdayRx = new Regex(
            @"(?:\b(?:am|ab|bis|zum|für)\s+)?(?:(?<next>\b" + DeNextWeek + @")\s+(?:am\s+)?|(?<every>\bjeden\s+)|\b(?:(?<next>nächste[nrm]?|naechste[nrm]?)|kommende[nrm]?|diese[nrm]?)\s+)?" +
            @"\b(?:(?<wd>" + DeWd + @")(?:(?<every>s)\b|(?:\s*(?<p>" + DePart + @"))?\b(?!-))|(?<wd>(?-i:Mo|Di|Mi|Do|Fr|Sa|So))\b\.?(?=\s*,?\s*(?:um\s+)?[0-9]{1,2}(?:[:.][0-9]{2}|\s*uhr|\s*[-–]\s*[0-9]{1,2}\s*uhr)))" +
            @"(?:\s+(?<next>" + DeNextWeek + @"\b))?", DeRx);
        private static readonly Regex DeWeekdaysRx = new Regex(@"(?:\bvon\s+)?\b(?<a>" + DeWd + @")" + DeTo + @"\b(?<b>" + DeWd + @")\b(?!-)", DeRx);
        private static readonly Regex DeNextWeekRx = new Regex(@"\b" + DeNextWeek + @"\b", DeRx);
        private static readonly Regex DeAllDayRx = new Regex(@"\b(?:ganztägig\w*|ganztaegig\w*|ganztags|(?:den\s+)?ganze[nr]?\s+tag)\b", DeRx);

        private const string DeHours = @"(?:stunden?|std\b\.?)";
        private const string DeMinutes = @"(?:minuten?|min\b\.?)";
        private static readonly Regex DeDurRx = new Regex(
            @"(?:\b(?:(?<in>in)|für|ca\.?|etwa)\s+)?(?:" +
            @"(?:\bein(?:e[rn]?)?\s+)?\b(?<half>halben?)\s+" + DeHours +
            @"|\b(?<onehalf>anderthalb|eineinhalb)\s+" + DeHours +
            @"|(?<![0-9.,:])\b(?<h>[0-9]{1,2}(?:[.,][0-9]+)?|" + DeCount + @")\s*" + DeHours + @"(?:\s*(?:und\s+)?(?<m>[0-9]{1,2})\s*" + DeMinutes + ")?" +
            @"|(?<![0-9.,:])\b(?<m>[0-9]{1,3})\s*" + DeMinutes + @")(?!\w)", DeRx);

        private const string DeBeforeTime = @"(?:\b(?:um|ab|gegen|von|bis|ca\.?|punkt)\s+)*";
        private const string DeNotCount = @"(?![0-9]|[.:,/][0-9]|\.\s?[0-9]{1,2}\.|\s*(?:tage|wochen|monate|stunden?|std|minuten?|min|m|h|jahre|mal|prozent|%)\b)";
        private static string DeTime(string n) =>
            @"(?:\b(?<p" + n + @">vormittags|nachmittags|mittags|morgens|abends|nachts)\s+)?" + DeBeforeTime + "(?:" +
            @"\b(?<mid" + n + @">mitternacht)\b" +
            @"|\b(?:(?<half" + n + @">halb)|(?<past" + n + @">viertel\s+nach)|(?<to" + n + @">viertel\s+vor|dreiviertel))\s+(?<h" + n + ">" + DeHour + @")\b" + DeNotCount + @"(?:\s*uhr\b)?" +
            @"|(?<![0-9.:,/$€£-]|[0-9]\s*[-–]\s*)\b(?<h" + n + ">" + DeHour + @")(?:[:.](?<min" + n + @">[0-5][0-9]))?\s*(?<uhr" + n + @">uhr)\b(?:\s+(?<min" + n + @">[0-5][0-9])" + DeNotCount + @"(?!\s*uhr))?" +
            @"|(?<![0-9.:,/$€£])\b(?<h" + n + @">[0-9]{1,2})(?<uhr" + n + @">:)(?<min" + n + @">[0-5][0-9])(?![0-9:]|\s*(?:am|pm)\s*$)" +
            ")" + DeAfterPart.Replace("{0}", n);
        private static readonly Regex DeTimeRx = new Regex(DeTime("1") + "(?:" + DeTo + DeTime("2") + ")?", DeRx);
        // "19-21 Uhr", "von 9 bis 10:30 Uhr", and without "Uhr" only after "von"
        private static readonly Regex DeRangeRx = new Regex(
            @"(?:\b(?<p>vormittags|nachmittags|mittags|morgens|abends|nachts)\s+)?(?:(?<von>\bvon\s+)|(?<und>\bzwischen\s+)|\bab\s+|\bum\s+)?(?<![0-9.:,/$€£-])\b(?<a>" + DeHour + @")(?:[:.](?<am>[0-5][0-9]))?(?(und)\s+und\s+|" + DeTo + ")" +
            @"\b(?<b>" + DeHour + @")(?:[:.](?<bm>[0-5][0-9]))?(?:\s*(?<uhr>uhr)\b|(?(von)\b" + DeNotCount + @"|(?(und)\b" + DeNotCount + @"|(?!))))" + DeAfterPart.Replace("{0}", ""), DeRx);
        // "um 3", like "at 3" in English: only at the end or before a joining word
        private static readonly Regex DeAtHourRx = new Regex(
            @"(?:\b(?<p>vormittags|nachmittags|mittags|morgens|abends|nachts)\s+)?\b(?:um|ab|gegen)\s+(?<h1>[0-9]{1,2}|eins|" + DeWordNum + @")(?=\s*$|\s*,|\s+(?:mit|bei|beim|im|in|für|zum|zur|und|am|auf)\b|\s+(?:__Q|[0-9]{4}-))", DeRx);
        private static readonly Regex DeNoonRx = new Regex(@"\b(?:mittags|(?:um|gegen)\s+mittag)\b", DeRx);
        private static readonly Regex DePartOnlyRx = new Regex(@"\b(?:vormittags|nachmittags|morgens|abends|nachts)\b", DeRx);
        // The "am" in "10:00 am Bahnhof" means "at the"
        private static readonly Regex DeAmRx = new Regex(@"\bam(?=\s+(?:\p{L}|__Q))", DeRx);

        /// <summary>Rewrites German dates and times as numbers. suggested is the time to offer when only "Abend" or similar was typed.</summary>
        private static string TranslateGerman(string text, DateTime today, List<string> quoted, ref int dayShift, ref int? suggested)
        {
            // "Mo 10:00" has no German word, so it is Monday only on a German Windows
            bool german = GermanRx.IsMatch(text)
                || (CultureInfo.CurrentCulture.TwoLetterISOLanguageName == "de" && DeWeekdayRx.IsMatch(text));
            if (!german) return text;
            int shift = 0;
            string part = "";
            string Keep(string words) { quoted.Add(words); return $" __Q{quoted.Count - 1}__ "; }
            string Day(DateTime d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string Clock(int min) => $"{min / 60:00}:{min % 60:00}";

            text = DeCountRx.Replace(text, m => Keep(m.Value));

            // Lengths first, so "in 2 Stunden" and "halbe Stunde" are not read as times
            Take(ref text, DeDurRx, m =>
            {
                double minutes = m.Groups["half"].Success ? 30 : m.Groups["onehalf"].Success ? 90 : 0;
                if (m.Groups["h"].Success)
                    minutes = 60 * (double.TryParse(m.Groups["h"].Value.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double h) ? h : DeInt(m.Groups["h"].Value));
                if (m.Groups["m"].Success) minutes += DeInt(m.Groups["m"].Value);
                return minutes < 1 ? null : (m.Groups["in"].Success ? "in " : "") + ((int)minutes).ToString(CultureInfo.InvariantCulture) + "m";
            });

            _ = Take(ref text, DeDateRx, m => ReadGermanDate(m, today))
                || Take(ref text, DeInDaysRx, m =>
                {
                    int n = DeInt(m.Groups["n"].Value);
                    return Day(m.Groups["u"].Value.ToLowerInvariant() switch
                    {
                        "tag" => today.AddDays(n),
                        "woche" => today.AddDays(7 * n),
                        _ => today.AddMonths(n)
                    });
                })
                || Take(ref text, DeRelativeRx, m =>
                {
                    part = m.Groups["p"].Value;
                    return Day(today.AddDays(m.Groups["tmr"].Success ? 1 : m.Groups["after"].Success ? 2 : 0));
                })
                || Take(ref text, DeDayOnlyRx, m => NextDayOfMonth(DeInt(m.Groups["d"].Value), today) is DateTime d ? Day(d) : null)
                || Take(ref text, DeWeekdaysRx, m =>
                {
                    DateTime from = ComingWeekday(FindIn(DeWeekdays, m.Groups["a"].Value), false, today);
                    DateTime to = ComingWeekday(FindIn(DeWeekdays, m.Groups["b"].Value), false, from);
                    return to < from.AddDays(7) ? Day(from) + " - " + Day(to) : null;
                })
                || Take(ref text, DeWeekdayRx, m =>
                {
                    part = m.Groups["p"].Value;
                    string day = Day(ComingWeekday(FindIn(DeWeekdays, m.Groups["wd"].Value), m.Groups["next"].Success, today));
                    // "jeden Montag" and "montags" mean more than one day, so the words stay in the title
                    return m.Groups["every"].Success ? Keep(m.Value) + day : day;
                })
                || Take(ref text, DeNextWeekRx, _ => Day(today.AddDays(7)));

            if (!Take(ref text, DeAllDayRx, _ => "all day"))
            {
                bool found = Take(ref text, DeRangeRx, m =>
                    {
                        string p = m.Groups["p"].Success ? m.Groups["p"].Value : part;
                        bool uhr = m.Groups["uhr"].Success;
                        int a = DeInt(m.Groups["a"].Value), b = DeInt(m.Groups["b"].Value);
                        if (GermanHour(a, p, !uhr) is not int from || GermanHour(b, p, false) is not int to) return null;
                        // "von 2 bis 4" and "von 11 bis 1" without "Uhr" end after they start
                        if (!uhr && to <= from && to < 12) to += 12;
                        int fromMin = m.Groups["am"].Success ? DeInt(m.Groups["am"].Value) : 0, toMin = m.Groups["bm"].Success ? DeInt(m.Groups["bm"].Value) : 0;
                        return Clock(from * 60 + fromMin) + "-" + Clock(to * 60 + toMin);
                    })
                    || Take(ref text, DeTimeRx, m =>
                    {
                        if (ReadGermanTime(m, "1", part, out bool nextDay) is not int from) return null;
                        string clock = Clock(from);
                        if (m.Groups["h2"].Success || m.Groups["mid2"].Success)
                        {
                            if (ReadGermanTime(m, "2", part, out _) is not int to) return null;
                            clock += "-" + Clock(to);
                        }
                        if (nextDay) shift = 1;
                        return clock;
                    })
                    || Take(ref text, DeAtHourRx, m =>
                    {
                        string p = m.Groups["p"].Success ? m.Groups["p"].Value : part;
                        if (GermanHour(DeInt(m.Groups["h1"].Value), p, true) is not int h) return null;
                        if (h < 6 && !m.Groups["p"].Success && GermanPart(part) == "nacht") shift = 1; // "heute Nacht um 2"
                        return Clock(h * 60);
                    })
                    || Take(ref text, DeNoonRx, _ => "12:00");
                if (!found && part.Length == 0) // "Kino abends"
                    Take(ref text, DePartOnlyRx, m => { part = m.Value; return ""; });
                if (!found) suggested ??= GermanPart(part) switch
                {
                    "früh" => 8 * 60, "morgen" => 9 * 60, "vormittag" => 10 * 60, "mittag" => 12 * 60,
                    "nachmittag" => 15 * 60, "abend" => 20 * 60, "nacht" => 22 * 60, _ => null
                };
            }

            dayShift += shift;
            return DeAmRx.Replace(text, m => Keep(m.Value));
        }

        private static string? ReadGermanDate(Match m, DateTime today)
        {
            int? Year(string n) => !m.Groups["y" + n].Success ? null : DeInt(m.Groups["y" + n].Value) is var y && y < 100 ? y + 2000 : y;
            int Month(string n) => char.IsAsciiDigit(m.Groups["m" + n].Value[0]) ? DeInt(m.Groups["m" + n].Value) : FindIn(DeMonths, m.Groups["m" + n].Value) + 1;

            bool two = m.Groups["d2"].Success, span = m.Groups["e1"].Success;
            if (two && (span || m.Groups["e2"].Success)) return null;
            int? year = Year("1") ?? (two ? Year("2") : null);
            if (ResolveDay(DeInt(m.Groups["d1"].Value), Month("1"), year, today) is not DateTime first) return null;
            string text = first.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (!two && !span) return text;
            DateTime? last = two
                ? ResolveDay(DeInt(m.Groups["d2"].Value), Month("2"), Year("2"), first)
                : ResolveDay(DeInt(m.Groups["e1"].Value), Month("1"), first.Year, first);
            return last > first ? text + " - " + last.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null;
        }

        private static int? ReadGermanTime(Match m, string n, string dayPart, out bool nextDay)
        {
            nextDay = m.Groups["mid" + n].Success;
            if (nextDay) return 0;
            bool own = m.Groups["p" + n].Success;
            string part = own ? m.Groups["p" + n].Value : dayPart;
            int h = DeInt(m.Groups["h" + n].Value), minutes = m.Groups["min" + n].Success ? DeInt(m.Groups["min" + n].Value) : 0;
            bool spoken = !m.Groups["uhr" + n].Success;
            if (spoken)
            {
                // "halb 8" is 7:30, "Viertel vor 8" is 7:45
                minutes = m.Groups["past" + n].Success ? 15 : m.Groups["half" + n].Success ? 30 : 45;
                if (h is < 1 or > 24) return null;
                if (!m.Groups["past" + n].Success) h = h == 1 ? 12 : h - 1;
            }
            if (GermanHour(h, part, spoken) is not int hour) return null;
            string p = GermanPart(part);
            nextDay = p == "nacht" && hour < 6 && (h == 12 || !own) || p == "abend" && hour == 0;
            return hour * 60 + minutes;
        }

        /// <summary>The hour of the day. spoken: no "Uhr", so 1-7 means the afternoon, like "at 3" in English.</summary>
        private static int? GermanHour(int h, string part, bool spoken)
        {
            if (h > 23) return h == 24 ? 0 : null;
            switch (GermanPart(part))
            {
                case "früh" or "morgen" or "vormittag": return h;
                case "mittag" or "nachmittag": return h is >= 1 and <= 7 ? h + 12 : h;
                case "abend": return h is >= 4 and <= 11 ? h + 12 : h == 12 ? 0 : h;
                case "nacht": return h is >= 8 and <= 11 ? h + 12 : h == 12 ? 0 : h;
                default: return spoken && h is >= 1 and <= 7 ? h + 12 : h;
            }
        }

        private static string GermanPart(string word)
        {
            word = word.ToLowerInvariant();
            return word == "frueh" ? "früh" : word.EndsWith('s') ? word[..^1] : word;
        }

        private static int DeInt(string s) => s.ToLowerInvariant() switch
        {
            "zwei" => 2, "drei" => 3, "vier" => 4, "fünf" or "fuenf" => 5, "sechs" => 6, "sieben" => 7,
            "acht" => 8, "neun" => 9, "zehn" => 10, "elf" => 11, "zwölf" or "zwoelf" => 12,
            var w when w.StartsWith("ein", StringComparison.Ordinal) => 1,
            var digits => int.Parse(digits, CultureInfo.InvariantCulture)
        };
    }
}
