using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace CalQuick
{
    public static class NaturalTimeParser
    {
        private static readonly Regex QuotedRx = new Regex("\"([^\"]+)\"", RegexOptions.Compiled);
        private static readonly Regex BothAllRx = new Regex(@"@(both|all)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex TmrRx = new Regex(@"\b(tmr|tomorrow)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex TodayRx = new Regex(@"\btoday\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex WeekdayRx = new Regex(@"\b(mon|monday|tue|tues|tuesday|wed|wednesday|thu|thur|thurs|thursday|fri|friday|sat|saturday|sun|sunday)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex AllDayRx = new Regex(@"\ball[\s-]?day\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex RangeRx = new Regex(@"(?<![$€£¥])\b(\d{1,2})(?:[:.](\d{2}))?\s*(am|pm)?\s*[-–]\s*(\d{1,2})(?:[:.](\d{2}))?\s*(am|pm)?\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex Time12Rx = new Regex(@"(?<![$€£¥])\b(1[0-2]|[1-9])(?:[:.](\d{2}))?\s*(am|pm)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex Time24Rx = new Regex(@"(?<![$€£¥])\b([01]?\d|2[0-3]):([0-5]\d)\b", RegexOptions.Compiled);
        private static readonly Regex DurRx = new Regex(@"\b(\d+(?:\.\d+)?)\s*(hrs?|h|mins?|m)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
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
            IReadOnlyList<string>? overrideCalendarIds = null)
        {
            string text = (rawInput ?? string.Empty).Trim();
            DateTime targetDate = selectedDate.Date;
            int? startMin = null;
            int durMin = 30;
            bool explicitTime = false;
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

            // 3. Relative dates (today / tmr / weekday)
            if (TmrRx.IsMatch(text))
            {
                targetDate = nowLocal.Date.AddDays(1);
                text = TmrRx.Replace(text, string.Empty).Trim();
            }
            else if (TodayRx.IsMatch(text))
            {
                targetDate = nowLocal.Date;
                text = TodayRx.Replace(text, string.Empty).Trim();
            }
            else
            {
                var wdMatch = WeekdayRx.Match(text);
                if (wdMatch.Success)
                {
                    DayOfWeek want = ParseDayOfWeek(wdMatch.Groups[1].Value);
                    int diff = ((int)want - (int)nowLocal.DayOfWeek + 7) % 7;
                    if (diff == 0) diff = 7;
                    targetDate = nowLocal.Date.AddDays(diff);
                    text = WeekdayRx.Replace(text, string.Empty, 1).Trim();
                }
            }

            // 4. All-day vs Time Range vs Single Time + Duration
            if (AllDayRx.IsMatch(text))
            {
                durMin = 0;
                explicitTime = true;
                text = AllDayRx.Replace(text, string.Empty).Trim();
            }
            else
            {
                var mRange = RangeRx.Match(text);
                if (mRange.Success)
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
                        text = text.Remove(mRange.Index, mRange.Length).Trim();
                    }
                }

                if (!explicitTime)
                {
                    var m12 = Time12Rx.Match(text);
                    if (m12.Success)
                    {
                        int h = int.Parse(m12.Groups[1].Value, CultureInfo.InvariantCulture);
                        int mm = m12.Groups[2].Success ? int.Parse(m12.Groups[2].Value, CultureInfo.InvariantCulture) : 0;
                        string ap = m12.Groups[3].Value.ToLowerInvariant();
                        if (ap == "pm" && h < 12) h += 12;
                        if (ap == "am" && h == 12) h = 0;
                        if (mm < 60)
                        {
                            startMin = h * 60 + mm;
                            explicitTime = true;
                            text = text.Remove(m12.Index, m12.Length).Trim();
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
                                text = text.Remove(m24.Index, m24.Length).Trim();
                            }
                        }
                    }
                }

                var mDur = DurRx.Match(text);
                if (mDur.Success && double.TryParse(mDur.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double num) && num > 0)
                {
                    string unit = mDur.Groups[2].Value.ToLowerInvariant();
                    int parsedMins = unit.StartsWith("h") ? (int)Math.Round(num * 60.0) : (int)Math.Round(num);
                    durMin = Math.Clamp(parsedMins, 5, 720);
                    text = text.Remove(mDur.Index, mDur.Length).Trim();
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
                    if (targetDate == nowLocal.Date)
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
                IsGuessedTime = guessedTime,
                TargetCalendarIds = finalCalIds
            };
        }

        public static string FormatMinutes(int totalMinutes)
        {
            int m = ((totalMinutes % 1440) + 1440) % 1440;
            return $"{m / 60:00}:{m % 60:00}";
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
