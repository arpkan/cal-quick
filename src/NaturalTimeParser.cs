using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace CalQuick
{
    public static partial class NaturalTimeParser
    {
        private static readonly Regex QuotedRx = new Regex("\"([^\"]+)\"", RegexOptions.Compiled);
        private static readonly Regex BothAllRx = new Regex(@"@(both|all)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private const RegexOptions Rx = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled;
        private const string NoMoney = @"(?<![$€£¥\w.])";
        private const string AmPm = @"(?:am|pm|a\.m\.?|p\.m\.?)";
        private const string MonthNames = @"jan(?:uary)?|feb(?:ruary)?|mar(?:ch)?|apr(?:il)?|may|june?|july?|aug(?:ust)?|sept?(?:ember)?|oct(?:ober)?|nov(?:ember)?|dec(?:ember)?";
        private const string WeekdayNames = @"mon(?:day)?|tue(?:s|sday)?|wed(?:nesday)?|thu(?:r|rs|rsday)?|fri(?:day)?|sat(?:urday)?|sun(?:day)?";
        // A day number must not be the start of a clock time ("Call Jan 3pm", "Lunch with May 12:30")
        private const string NotATime = @"(?![0-9:]|\.[0-9]|\s*" + AmPm + @"\b)";

        private static readonly Regex TmrRx = new Regex(@"\b(?:on\s+)?(?:tmr|tomorrow)\b", Rx);
        private static readonly Regex TodayRx = new Regex(@"\btoday\b", Rx);
        private static readonly Regex TonightRx = new Regex(@"\btonight\b", Rx);
        private static readonly Regex InDaysRx = new Regex(@"\bin\s+([0-9]{1,3}|an?|one|two|three)\s+(days?|weeks?)\b", Rx);
        // "Buy sun cream", "Sat nav" and "in the sun" are not weekdays
        private static readonly Regex WeekdayRx = new Regex(
            @"(?<!\bthe\s)\b(?:on\s+)?(?:(next|this)\s+)?(" + WeekdayNames + @")\b" +
            @"(?!(?<=\bsun)[\s-]*(?:cream|screen|block|hats?|glasses|light|set|rise|tan|lotion|beds?|dress|burn|shades?|protection|flowers?|dried|oil|room|roof|loungers?|bath\w*|salutations?)\b)" +
            @"(?!(?<=\bsat)[\s-]*(?:nav|phone|tv|exams?|tests?|prep|scores?)\b)", Rx);

        private static readonly Regex DateRx = new Regex(
            @"(?<![\w$€£¥/.-])(?:" +
            @"(?<y>(?:19|20)[0-9][0-9])[-/](?<m>[0-9]{1,2})[-/](?<d>[0-9]{1,2})(?![0-9:/-])" +
            @"|(?<d>[0-9]{1,2})(?:st|nd|rd|th|\.)?\s*(?:of\s+)?(?<mon>" + MonthNames + @")\b\.?(?:,?\s+(?<y>20[0-9][0-9])\b(?!:))?" +
            @"|(?<mon>" + MonthNames + @")\b\.?\s*(?<d>[0-9]{1,2})(?:st|nd|rd|th)?" + NotATime + @"(?:,?\s+(?<y>20[0-9][0-9])\b(?!:))?" +
            @"|(?<d>[0-9]{1,2})\.(?<m>[0-9]{1,2})\.(?<y>20[0-9][0-9]|[0-9][0-9](?![0-9]|:))?(?!\w)" +
            @"|(?<s1>[0-9]{1,2})/(?<s2>[0-9]{1,2})(?:/(?<y>20[0-9][0-9]|[0-9][0-9]))?(?![\w/]|\s*(?:kg|g|lbs?|oz|cups?|l|litres?|liters?|pints?|tsp|tbsp|miles?|km|hours?|hrs?|days?|price|off)\b)" +
            @")", Rx);
        // "Jan 5-7" and "5-7 Jan"
        private static readonly Regex DayToDayRx = new Regex(
            @"(?<![\w$€£¥/.-])(?:" +
            @"(?<mon>" + MonthNames + @")\b\.?\s*(?<d>[0-9]{1,2})(?:st|nd|rd|th)?\s*(?:[-–]|to|until|till)\s*(?<d2>[0-9]{1,2})(?:st|nd|rd|th)?" + NotATime +
            @"|(?<d>[0-9]{1,2})(?:st|nd|rd|th|\.)?\s*(?:[-–]|to|until|till)\s*(?<d2>[0-9]{1,2})(?:st|nd|rd|th|\.)?\s*(?<mon>" + MonthNames + @")\b\.?" +
            @")(?:,?\s+(?<y>20[0-9][0-9])\b(?!:))?", Rx);
        private static readonly Regex DateSepRx = new Regex(@"\G\s*(?:[-–]|\bto\b|\buntil\b|\btill\b)\s*", Rx);
        private static readonly Regex DatePrefixRx = new Regex(@"\b(?:(?:on|from)\s+)?(?:(?:" + WeekdayNames + @")\b\.?,?\s*)?$|\b(?:on|from)\s+$", Rx);
        private static readonly Regex DateSuffixRx = new Regex(@"\G\s*,?\s*\((?:" + WeekdayNames + @")\)", Rx);

        private static readonly Regex AllDayRx = new Regex(@"\ball[\s-]?day\b", Rx);
        private static readonly Regex RangeRx = new Regex(@"(?<![$€£¥])\b(?:from\s+|at\s+)?(?<![$€£¥0-9.:])([0-9]{1,2})(?:[:.]([0-9]{2}))?\s*(am|pm)?\s*[-–]\s*([0-9]{1,2})(?:[:.]([0-9]{2}))?\s*(am|pm)?\b", Rx);
        // With words ("3 to 5pm") at least one side must look like a time, so "10 to 12 people" stays a title
        private static readonly Regex WordRangeRx = new Regex(@"(?<![$€£¥])\b(?:from\s+|at\s+)?(?<![$€£¥0-9.:])([0-9]{1,2})(?:[:.]([0-9]{2}))?\s*(am|pm)?\s+(?:to|until|till)\s+([0-9]{1,2})(?:[:.]([0-9]{2}))?\s*(am|pm)?\b", Rx);
        private static readonly Regex Time12Rx = new Regex(@"(?<![$€£¥])\b(?:(?:at|from)\s+)?(?<![$€£¥0-9.:])(1[0-2]|[1-9])(?:[:.]([0-9]{2}))?\s*(am|pm|a\.m\.?|p\.m\.?)(?!\w)", Rx);
        private static readonly Regex Time24Rx = new Regex(@"(?<![$€£¥])\b(?:(?:at|from)\s+)?(?<![$€£¥0-9.:])([01]?[0-9]|2[0-3]):([0-5][0-9])\b", Rx);
        // "14h30" is a clock time; "1h30" is a length
        private static readonly Regex TimeHRx = new Regex(@"\b(?:at\s+([01]?[0-9]|2[0-3])|([5-9]|0[0-9]|1[0-9]|2[0-3]))h([0-5][0-9])\b", Rx);
        private static readonly Regex NoonRx = new Regex(@"\b(?:at\s+)?(?:12\s*)?noon\b", Rx);
        // "at 3" only at the end or before a joining word, so "Lunch at 5 Guys" stays a title
        private static readonly Regex AtHourRx = new Regex(@"\bat\s+([0-9]{1,2})(?=\s*$|\s*,|\s+(?:for|with|on|in|and|to)\b)", Rx);
        private const string HourUnit = @"(?:hours?|hrs?|h)";
        private const string MinUnit = @"(?:minutes?|mins?|m)";
        private const string DurCore =
            @"(?:(?<h>[0-9]+(?:\.[0-9]+)?)\s*" + HourUnit + @"\s*(?:and\s+)?(?<m>[0-5]?[0-9])\s*" + MinUnit +
            @"|(?<h>[0-9]+)h(?<m>[0-5][0-9])|(?<h>[0-9]+(?:\.[0-9]+)?)\s*" + HourUnit + @"|(?<m>[0-9]+(?:\.[0-9]+)?)\s*" + MinUnit +
            @"|(?<half>half\s+an\s+hour)|(?<one>an\s+hour))\b";
        private static readonly Regex InTimeRx = new Regex(@"\bin\s+" + DurCore, Rx);
        private static readonly Regex DurRx = new Regex(@"(?<![$€£¥0-9.])\b(?:for\s+)?" + DurCore, Rx);
        private static readonly Regex MultiSpaceRx = new Regex(@"\s+", RegexOptions.Compiled);
        private static readonly ConcurrentDictionary<string, Regex> AliasRxCache = new ConcurrentDictionary<string, Regex>(StringComparer.OrdinalIgnoreCase);

        private static Regex GetAliasRegex(ConnectedCalendar c)
        {
            string key = $"{c.Provider}|{c.Alias}";
            return AliasRxCache.GetOrAdd(key, _ =>
            {
                string pat = @"@(" + Regex.Escape(c.Alias);
                if (c.Provider == CalendarProvider.Outlook) pat += "|outlook|work|ms";
                else if (c.Provider == CalendarProvider.Google) pat += "|google|gcal|personal";
                else if (c.Provider == CalendarProvider.Local) pat += "|local";
                pat += @")\b";
                return new Regex(pat, RegexOptions.IgnoreCase | RegexOptions.Compiled);
            });
        }

        public static ParsedScheduleDraft Parse(
            string rawInput,
            DateTime selectedDate,
            DateTime nowLocal,
            IReadOnlyList<ConnectedCalendar> calendars,
            string defaultNoTimeMode = "NextHalfHour",
            int? overrideStartMinutes = null,
            int? overrideDurationMinutes = null,
            IReadOnlyList<string>? overrideCalendarIds = null,
            bool? monthFirst = null)
        {
            string text = (rawInput ?? string.Empty).Trim();
            DateTime targetDate = selectedDate.Date;
            int? startMin = null;
            int durMin = 30;
            bool explicitTime = false;
            bool tonight = false;
            int allDayDays = 1;
            List<string>? parsedCalIds = null;

            // 1. Protect double-quoted substrings from token stripping
            var quoted = new List<string>();
            text = QuotedRx.Replace(text, m =>
            {
                quoted.Add(m.Groups[1].Value);
                return $"__Q{quoted.Count - 1}__";
            });

            // 2. Calendar tags (@both, @all, @outlook, @google, or custom @alias) — writable calendars only
            var writableCalendars = calendars.Where(c => !c.IsReadOnly).ToList();
            if (BothAllRx.IsMatch(text))
            {
                parsedCalIds = writableCalendars.Select(c => c.Id).ToList();
                text = BothAllRx.Replace(text, string.Empty).Trim();
            }
            else if (writableCalendars.Count > 0)
            {
                var matched = new List<string>();
                foreach (var c in writableCalendars)
                {
                    var rx = GetAliasRegex(c);
                    if (rx.IsMatch(text))
                    {
                        if (!matched.Contains(c.Id, StringComparer.OrdinalIgnoreCase))
                            matched.Add(c.Id);
                        text = rx.Replace(text, string.Empty).Trim();
                    }
                }
                if (matched.Count > 0) parsedCalIds = matched;
            }

            // Thai and German dates and times become numbers, so the steps below can read them
            text = TranslateThai(text, nowLocal.Date, quoted, out int dayShift, out int? suggested);
            text = TranslateGerman(text, nowLocal.Date, quoted, ref dayShift, ref suggested);

            // 3. Dates: "in 2 hours", then a calendar date, then today / tonight / tomorrow / weekday
            var mIn = InTimeRx.Match(text);
            if (mIn.Success && ReadDuration(mIn) is int inMinutes && inMinutes > 0)
            {
                DateTime at = nowLocal.AddMinutes(inMinutes);
                int rounded = (int)Math.Ceiling((at - at.Date).TotalMinutes / 5.0) * 5;
                at = at.Date.AddMinutes(rounded);
                targetDate = at.Date;
                startMin = at.Hour * 60 + at.Minute;
                explicitTime = true;
                text = Cut(text, mIn.Index, mIn.Length);
            }
            else if (TryTakeDate(ref text, nowLocal.Date, monthFirst ?? RegionPutsMonthFirst(), out DateTime firstDay, out DateTime lastDay))
            {
                targetDate = firstDay;
                allDayDays = (lastDay - firstDay).Days + 1;
            }
            else if (InDaysRx.Match(text) is { Success: true } mDays)
            {
                int n = mDays.Groups[1].Value.ToLowerInvariant() switch
                {
                    "a" or "an" or "one" => 1,
                    "two" => 2,
                    "three" => 3,
                    var digits => int.Parse(digits, CultureInfo.InvariantCulture)
                };
                if (mDays.Groups[2].Value.StartsWith("w", StringComparison.OrdinalIgnoreCase)) n *= 7;
                targetDate = nowLocal.Date.AddDays(n);
                text = Cut(text, mDays.Index, mDays.Length);
            }
            else if (TmrRx.IsMatch(text))
            {
                targetDate = nowLocal.Date.AddDays(1);
                text = TmrRx.Replace(text, " ").Trim();
            }
            else if (TonightRx.IsMatch(text))
            {
                targetDate = nowLocal.Date;
                tonight = true;
                text = TonightRx.Replace(text, " ").Trim();
            }
            else if (TodayRx.IsMatch(text))
            {
                targetDate = nowLocal.Date;
                text = TodayRx.Replace(text, " ").Trim();
            }
            else
            {
                var wdMatch = WeekdayRx.Match(text);
                if (wdMatch.Success)
                {
                    DayOfWeek want = ParseDayOfWeek(wdMatch.Groups[2].Value);
                    if (string.Equals(wdMatch.Groups[1].Value, "next", StringComparison.OrdinalIgnoreCase))
                    {
                        // "next Friday" is the Friday of next week (weeks start on Monday)
                        DateTime nextMonday = nowLocal.Date.AddDays(7 - ((int)nowLocal.DayOfWeek + 6) % 7);
                        targetDate = nextMonday.AddDays(((int)want + 6) % 7);
                    }
                    else
                    {
                        int diff = ((int)want - (int)nowLocal.DayOfWeek + 7) % 7;
                        if (diff == 0) diff = 7;
                        targetDate = nowLocal.Date.AddDays(diff);
                    }
                    text = Cut(text, wdMatch.Index, wdMatch.Length);
                }
            }

            targetDate = targetDate.AddDays(dayShift);

            // 4. All-day vs Time Range vs Single Time + Duration
            if (allDayDays > 1)
            {
                // Several days ("Jan 5-7"): one all-day event. A typed clock time stays in the title.
                durMin = 0;
                explicitTime = true;
                text = AllDayRx.Replace(text, " ").Trim();
            }
            else if (AllDayRx.IsMatch(text))
            {
                durMin = 0;
                explicitTime = true;
                text = AllDayRx.Replace(text, string.Empty).Trim();
            }
            else
            {
                // "7-9pm" and "10-11:30" are clearly times. A bare "3-4" is one only when nothing clearer is typed,
                // so "Dinner 3-4 people 7pm" is at 7pm.
                static bool IsClear(Match m) => m.Groups[2].Success || m.Groups[3].Success || m.Groups[5].Success || m.Groups[6].Success;
                var mRange = RangeRx.Match(text);
                if (mRange.Success && !IsClear(mRange))
                {
                    var bare = mRange;
                    while (mRange.Success && !IsClear(mRange)) mRange = mRange.NextMatch();
                    bool clearTime = Time12Rx.IsMatch(text) || Time24Rx.IsMatch(text) || TimeHRx.IsMatch(text)
                                     || NoonRx.IsMatch(text) || AtHourRx.IsMatch(text);
                    if (!mRange.Success && !clearTime) mRange = bare;
                }
                if (!mRange.Success)
                {
                    var mWords = WordRangeRx.Match(text);
                    if (mWords.Success && IsClear(mWords))
                        mRange = mWords;
                }
                if (!explicitTime && mRange.Success)
                {
                    int h1 = int.Parse(mRange.Groups[1].Value, CultureInfo.InvariantCulture);
                    int min1 = mRange.Groups[2].Success ? int.Parse(mRange.Groups[2].Value, CultureInfo.InvariantCulture) : 0;
                    string ap1 = mRange.Groups[3].Value.ToLowerInvariant();

                    int h2 = int.Parse(mRange.Groups[4].Value, CultureInfo.InvariantCulture);
                    int min2 = mRange.Groups[5].Success ? int.Parse(mRange.Groups[5].Value, CultureInfo.InvariantCulture) : 0;
                    string ap2 = mRange.Groups[6].Value.ToLowerInvariant();

                    if (string.IsNullOrEmpty(ap1) && !string.IsNullOrEmpty(ap2))
                    {
                        bool crossesNoonOrMidnight = (h1 < 12 && h1 > h2) || (h1 < 12 && h2 == 12);
                        ap1 = crossesNoonOrMidnight ? (ap2 == "pm" ? "am" : "pm") : ap2;
                    }
                    if (ap1 == "pm" && h1 < 12) h1 += 12;
                    if (ap1 == "am" && h1 == 12) h1 = 0;
                    if (ap2 == "pm" && h2 < 12) h2 += 12;
                    if (ap2 == "am" && h2 == 12) h2 = 0;

                    if (h1 >= 0 && h1 <= 23 && h2 >= 0 && h2 <= 23 && min1 < 60 && min2 < 60)
                    {
                        int sMin = h1 * 60 + min1;
                        startMin = sMin;
                        int endMin = h2 * 60 + min2;
                        if (endMin > sMin)
                            durMin = Math.Clamp(endMin - sMin, 5, 720);
                        else if (endMin < sMin)
                            durMin = Math.Clamp((endMin + 1440) - sMin, 5, 720);
                        else
                            durMin = 60;
                        explicitTime = true;
                        text = Cut(text, mRange.Index, mRange.Length);
                    }
                }

                if (!explicitTime)
                {
                    var m12 = Time12Rx.Match(text);
                    if (m12.Success)
                    {
                        int h = int.Parse(m12.Groups[1].Value, CultureInfo.InvariantCulture);
                        int mm = m12.Groups[2].Success ? int.Parse(m12.Groups[2].Value, CultureInfo.InvariantCulture) : 0;
                        string ap = m12.Groups[3].Value.ToLowerInvariant().Replace(".", string.Empty);
                        if (ap == "pm" && h < 12) h += 12;
                        if (ap == "am" && h == 12) h = 0;
                        if (mm < 60)
                        {
                            startMin = h * 60 + mm;
                            explicitTime = true;
                            text = Cut(text, m12.Index, m12.Length);
                        }
                    }
                    else
                    {
                        var m24 = Time24Rx.Match(text);
                        if (m24.Success)
                        {
                            int h = int.Parse(m24.Groups[1].Value, CultureInfo.InvariantCulture);
                            int mm = int.Parse(m24.Groups[2].Value, CultureInfo.InvariantCulture);
                            if (h <= 23 && mm < 60)
                            {
                                startMin = h * 60 + mm;
                                explicitTime = true;
                                text = Cut(text, m24.Index, m24.Length);
                            }
                        }
                    }
                }

                if (!explicitTime)
                {
                    var mH = TimeHRx.Match(text);
                    if (mH.Success)
                    {
                        string hour = mH.Groups[1].Success ? mH.Groups[1].Value : mH.Groups[2].Value;
                        startMin = int.Parse(hour, CultureInfo.InvariantCulture) * 60 + int.Parse(mH.Groups[3].Value, CultureInfo.InvariantCulture);
                        explicitTime = true;
                        text = Cut(text, mH.Index, mH.Length);
                    }
                    else if (NoonRx.Match(text) is { Success: true } mNoon)
                    {
                        startMin = 12 * 60;
                        explicitTime = true;
                        text = Cut(text, mNoon.Index, mNoon.Length);
                    }
                }

                var mDur = DurRx.Match(text);
                if (mDur.Success && ReadDuration(mDur) is int parsedMins && parsedMins > 0)
                {
                    durMin = Math.Clamp(parsedMins, 5, 720);
                    text = Cut(text, mDur.Index, mDur.Length);
                }

                if (!explicitTime)
                {
                    // "at 3" means the afternoon; "tonight at 9" means the evening
                    var mAt = AtHourRx.Match(text);
                    if (mAt.Success)
                    {
                        int h = int.Parse(mAt.Groups[1].Value, CultureInfo.InvariantCulture);
                        if (h is >= 1 and <= 23)
                        {
                            if (h <= 7 || (tonight && h < 12)) h += 12;
                            startMin = h * 60;
                            explicitTime = true;
                            text = Cut(text, mAt.Index, mAt.Length);
                        }
                    }
                }
            }

            // 5. Restore quoted strings
            for (int i = 0; i < quoted.Count; i++)
            {
                text = text.Replace($"__Q{i}__", quoted[i], StringComparison.Ordinal);
            }
            text = MultiSpaceRx.Replace(text, " ").Trim();

            // 6. Apply interactive chip overrides
            if (overrideStartMinutes.HasValue)
            {
                startMin = Math.Clamp(overrideStartMinutes.Value, 0, 23 * 60 + 55);
                explicitTime = true;
            }
            if (overrideDurationMinutes.HasValue)
            {
                durMin = overrideDurationMinutes.Value == 0 ? 0 : Math.Clamp(overrideDurationMinutes.Value, 5, 720);
            }

            var writableIdSet = new HashSet<string>(writableCalendars.Select(c => c.Id), StringComparer.OrdinalIgnoreCase);
            List<string> finalCalIds;
            if (overrideCalendarIds != null && overrideCalendarIds.Count > 0)
            {
                finalCalIds = overrideCalendarIds.Where(id => writableIdSet.Contains(id)).ToList();
            }
            else if (parsedCalIds != null && parsedCalIds.Count > 0)
            {
                finalCalIds = parsedCalIds.Where(id => writableIdSet.Contains(id)).ToList();
            }
            else
            {
                finalCalIds = new List<string>();
            }

            if (finalCalIds.Count == 0)
            {
                var defaults = writableCalendars.Where(c => c.DefaultTarget).Select(c => c.Id).ToList();
                finalCalIds = defaults.Count > 0
                    ? defaults
                    : (writableCalendars.Count > 0 ? new List<string> { writableCalendars[0].Id } : new List<string>());
            }

            // 7. Smart fallback when no time was typed
            bool guessedTime = false;
            if (durMin != 0 && !startMin.HasValue)
            {
                if (string.Equals(defaultNoTimeMode, "AllDay", StringComparison.OrdinalIgnoreCase) && !overrideDurationMinutes.HasValue)
                {
                    durMin = 0;
                }
                else
                {
                    guessedTime = true;
                    if (tonight && nowLocal.Hour < 20)
                    {
                        startMin = 20 * 60;
                    }
                    else if (suggested is int offer && (targetDate > nowLocal.Date || offer > nowLocal.Hour * 60 + nowLocal.Minute))
                    {
                        startMin = offer;
                    }
                    else if (targetDate == nowLocal.Date)
                    {
                        int curTotal = nowLocal.Hour * 60 + nowLocal.Minute;
                        int nextHalf = ((curTotal / 30) + 1) * 30;
                        if (nextHalf >= 1440)
                        {
                            targetDate = targetDate.AddDays(1);
                            startMin = 0;
                        }
                        else
                        {
                            startMin = nextHalf;
                        }
                    }
                    else
                    {
                        startMin = 9 * 60; // 09:00 on future dates
                    }
                }
            }

            return new ParsedScheduleDraft
            {
                Title = string.IsNullOrWhiteSpace(text) ? "New Schedule" : text,
                TargetDate = targetDate,
                StartMinutes = durMin == 0 ? null : startMin,
                DurationMinutes = durMin,
                AllDayDays = allDayDays,
                IsGuessedTime = guessedTime,
                TargetCalendarIds = finalCalIds
            };
        }

        /// <summary>Tests and screenshots can force 12- or 24-hour times. Null follows the Windows setting.</summary>
        internal static bool? Use24HourOverride { get; set; }

        public static bool Use24Hour =>
            Use24HourOverride ?? CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern.Contains('H');

        public static string FormatMinutes(int totalMinutes)
        {
            int m = ((totalMinutes % 1440) + 1440) % 1440;
            if (Use24Hour) return $"{m / 60:00}:{m % 60:00}";
            return Clock12(m) + (m < 720 ? "am" : "pm");
        }

        public static string FormatTime(DateTime time) => FormatMinutes(time.Hour * 60 + time.Minute);

        /// <summary>"14:30–15:30", or "2:30–3:30pm" when Windows uses 12-hour times.</summary>
        public static string FormatTimeRange(int startMinutes, int endMinutes)
        {
            int s = ((startMinutes % 1440) + 1440) % 1440;
            int e = ((endMinutes % 1440) + 1440) % 1440;
            bool sameHalf = !Use24Hour && (s < 720) == (e < 720);
            return $"{(sameHalf ? Clock12(s) : FormatMinutes(s))}–{FormatMinutes(e)}";
        }

        private static string Clock12(int m)
        {
            int h = m / 60 % 12;
            if (h == 0) h = 12;
            return m % 60 == 0 ? h.ToString(CultureInfo.InvariantCulture) : $"{h}:{m % 60:00}";
        }

        /// <summary>1/15 or 15/1: follows the short date order set in Windows.</summary>
        internal static bool RegionPutsMonthFirst()
        {
            string p = CultureInfo.CurrentCulture.DateTimeFormat.ShortDatePattern;
            int month = p.IndexOf('M'), day = p.IndexOf('d');
            return month >= 0 && day >= 0 && month < day;
        }

        private static string Cut(string text, int index, int length) =>
            (text.Substring(0, index) + " " + text.Substring(index + length)).Trim();

        private static int? ReadDuration(Match m)
        {
            if (m.Groups["half"].Success) return 30;
            if (m.Groups["one"].Success) return 60;
            double total = 0;
            if (m.Groups["h"].Success && double.TryParse(m.Groups["h"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double h)) total += h * 60.0;
            if (m.Groups["m"].Success && double.TryParse(m.Groups["m"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double min)) total += min;
            return total > 0 && total < 1_000_000 ? (int)Math.Round(total) : null;
        }

        /// <summary>Takes the first calendar date (or range of dates) out of the text.</summary>
        private static bool TryTakeDate(ref string text, DateTime today, bool monthFirst, out DateTime first, out DateTime last)
        {
            first = last = default;
            int index, end;
            var days = DayToDayRx.Match(text);
            if (days.Success
                && ResolveDate(days, "d", today, monthFirst) is DateTime from
                && ResolveDate(days, "d2", from, monthFirst) is DateTime until
                && until > from && (until - from).Days <= 366 && until.Month == from.Month)
            {
                (first, last, index, end) = (from, until, days.Index, days.Index + days.Length);
            }
            else
            {
                Match m = DateRx.Match(text);
                DateTime? start = null;
                while (m.Success)
                {
                    // "Call Jan 5-7pm" is a clock range, not 5 January
                    var clock = RangeRx.Match(text, m.Groups["d"].Success ? m.Groups["d"].Index : m.Index);
                    bool startsClock = m.Groups["mon"].Success && m.Groups["mon"].Index < m.Groups["d"].Index
                                       && clock.Success && clock.Index == m.Groups["d"].Index
                                       && (clock.Groups[3].Success || clock.Groups[6].Success || clock.Groups[5].Success);
                    start = startsClock ? null : ResolveDate(m, "d", today, monthFirst);
                    if (start.HasValue) break;
                    m = DateRx.Match(text, m.Index + 1);
                }
                if (!start.HasValue) return false;

                (first, last, index, end) = (start.Value, start.Value, m.Index, m.Index + m.Length);
                var sep = DateSepRx.Match(text, end);
                if (sep.Success)
                {
                    var second = DateRx.Match(text, sep.Index + sep.Length);
                    if (second.Success && second.Index == sep.Index + sep.Length
                        && ResolveDate(second, "d", first, monthFirst) is DateTime stop
                        && stop > first && (stop - first).Days <= 366)
                    {
                        last = stop;
                        end = second.Index + second.Length;
                    }
                }
            }

            var suffix = DateSuffixRx.Match(text, end);
            if (suffix.Success) end = suffix.Index + suffix.Length;
            var prefix = DatePrefixRx.Match(text.Substring(0, index));
            if (prefix.Success) index = prefix.Index;
            text = Cut(text, index, end - index);
            return true;
        }

        /// <summary>A date without a year means the next one, counted from <paramref name="notBefore"/>.</summary>
        private static DateTime? ResolveDate(Match m, string dayGroup, DateTime notBefore, bool monthFirst)
        {
            int month, day;
            if (m.Groups["s1"].Success)
            {
                int a = int.Parse(m.Groups["s1"].Value, CultureInfo.InvariantCulture);
                int b = int.Parse(m.Groups["s2"].Value, CultureInfo.InvariantCulture);
                if (a == 24 && b == 7 && !m.Groups["y"].Success) return null; // "24/7 support"
                (month, day) = monthFirst ? (a, b) : (b, a);
                if (month > 12 && day <= 12) (month, day) = (day, month);
            }
            else
            {
                day = int.Parse(m.Groups[dayGroup].Value, CultureInfo.InvariantCulture);
                month = m.Groups["mon"].Success
                    ? "janfebmaraprmayjunjulaugsepoctnovdec".IndexOf(m.Groups["mon"].Value.Substring(0, 3).ToLowerInvariant(), StringComparison.Ordinal) / 3 + 1
                    : int.Parse(m.Groups["m"].Value, CultureInfo.InvariantCulture);
            }
            if (month is < 1 or > 12 || day is < 1 or > 31) return null;

            if (m.Groups["y"].Success)
            {
                int year = int.Parse(m.Groups["y"].Value, CultureInfo.InvariantCulture);
                if (year < 100) year += 2000;
                return day <= DateTime.DaysInMonth(year, month) ? new DateTime(year, month, day) : null;
            }
            for (int y = notBefore.Year; y <= notBefore.Year + 8; y++)
            {
                if (day > DateTime.DaysInMonth(y, month)) continue;
                var d = new DateTime(y, month, day);
                if (d >= notBefore) return d;
            }
            return null;
        }

        public static string FormatDuration(int minutes)
        {
            if (minutes <= 0) return "All day";
            if (minutes % 60 == 0) return $"{minutes / 60}h";
            if (minutes % 30 == 0 && minutes > 60) return $"{(minutes / 60.0).ToString("0.#", CultureInfo.InvariantCulture)}h";
            if (minutes > 60) return $"{minutes / 60}h{minutes % 60}m";
            return $"{minutes}m";
        }

        private static DayOfWeek ParseDayOfWeek(string s)
        {
            return s.ToLowerInvariant().Substring(0, 3) switch
            {
                "sun" => DayOfWeek.Sunday,
                "mon" => DayOfWeek.Monday,
                "tue" => DayOfWeek.Tuesday,
                "wed" => DayOfWeek.Wednesday,
                "thu" => DayOfWeek.Thursday,
                "fri" => DayOfWeek.Friday,
                _ => DayOfWeek.Saturday
            };
        }
    }
}
