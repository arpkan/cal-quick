using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace CalQuick
{
    /// <summary>
    /// Expands an RFC 5545 RRULE into start times. Works in the event's own wall-clock time,
    /// so a weekly 09:00 meeting stays at 09:00 when the clocks change.
    /// </summary>
    internal sealed class IcsRecurrence
    {
        private const int MaxPeriods = 60_000; // over 160 years of daily events

        private enum Frequency { Daily, Weekly, Monthly, Yearly }

        private Frequency _freq;
        private int _interval = 1;
        private int? _count;
        private string? _until;
        private DayOfWeek _weekStart = DayOfWeek.Monday;
        private readonly List<(int Ordinal, DayOfWeek Day)> _byDay = new List<(int, DayOfWeek)>();
        private readonly List<int> _byMonthDay = new List<int>();
        private readonly List<int> _byMonth = new List<int>();
        private readonly List<int> _bySetPos = new List<int>();

        public string? Until => _until;

        /// <summary>Returns null for rules CalQuick does not support, so the caller can show the first event only.</summary>
        public static IcsRecurrence? TryParse(string rrule)
        {
            var r = new IcsRecurrence();
            bool hasFreq = false;
            foreach (string part in rrule.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = part.IndexOf('=');
                if (eq <= 0) continue;
                string key = part.Substring(0, eq).Trim().ToUpperInvariant();
                string value = part.Substring(eq + 1).Trim().ToUpperInvariant();
                switch (key)
                {
                    case "FREQ":
                        if (value is not ("DAILY" or "WEEKLY" or "MONTHLY" or "YEARLY")) return null;
                        r._freq = Enum.Parse<Frequency>(value, ignoreCase: true);
                        hasFreq = true;
                        break;
                    case "INTERVAL":
                        if (!TryInt(value, out int interval) || interval < 1) return null;
                        r._interval = interval;
                        break;
                    case "COUNT":
                        if (!TryInt(value, out int count) || count < 1) return null;
                        r._count = count;
                        break;
                    case "UNTIL":
                        r._until = value;
                        break;
                    case "WKST":
                        if (!TryDay(value, out r._weekStart)) return null;
                        break;
                    case "BYDAY":
                        foreach (string item in value.Split(',', StringSplitOptions.RemoveEmptyEntries))
                        {
                            string s = item.Trim();
                            if (s.Length < 2 || !TryDay(s.Substring(s.Length - 2), out DayOfWeek day)) return null;
                            int ordinal = 0;
                            if (s.Length > 2 && !TryInt(s.Substring(0, s.Length - 2), out ordinal)) return null;
                            r._byDay.Add((ordinal, day));
                        }
                        break;
                    case "BYMONTHDAY":
                        if (!TryInts(value, r._byMonthDay)) return null;
                        break;
                    case "BYMONTH":
                        if (!TryInts(value, r._byMonth)) return null;
                        break;
                    case "BYSETPOS":
                        if (!TryInts(value, r._bySetPos)) return null;
                        break;
                    case "BYWEEKNO":
                    case "BYYEARDAY":
                    case "BYHOUR":
                    case "BYMINUTE":
                    case "BYSECOND":
                        return null;
                }
            }
            return hasFreq ? r : null;
        }

        /// <summary>
        /// Start times in order, beginning with <paramref name="start"/>, until <paramref name="stop"/> says enough.
        /// COUNT is applied here; the caller applies UNTIL and the visible window through <paramref name="stop"/>.
        /// </summary>
        public IEnumerable<DateTime> Expand(DateTime start, Func<DateTime, bool> stop)
        {
            if (stop(start)) yield break;
            yield return start;
            int emitted = 1;

            for (int i = 0; i < MaxPeriods; i++)
            {
                List<DateTime>? days = DaysInPeriod(start.Date, i);
                if (days == null) yield break;
                foreach (DateTime day in days)
                {
                    DateTime at = day + start.TimeOfDay;
                    if (at <= start) continue;
                    if (_count.HasValue && emitted >= _count.Value) yield break;
                    if (stop(at)) yield break;
                    emitted++;
                    yield return at;
                }
                // A rule can match nothing for a while (29 February), so also stop on the period itself
                if (days.Count == 0 && PeriodStart(start.Date, i) is DateTime p && p > start && stop(p + start.TimeOfDay)) yield break;
            }
        }

        private DateTime? PeriodStart(DateTime first, int index)
        {
            try
            {
                long step = (long)index * _interval;
                if (step > 200_000) return null;
                return _freq switch
                {
                    Frequency.Daily => first.AddDays(step),
                    Frequency.Weekly => first.AddDays(-DaysAfterWeekStart(first.DayOfWeek) + step * 7),
                    Frequency.Monthly => new DateTime(first.Year, first.Month, 1).AddMonths((int)step),
                    _ => new DateTime(first.Year, 1, 1).AddYears((int)step)
                };
            }
            catch (ArgumentOutOfRangeException) { return null; }
        }

        private List<DateTime>? DaysInPeriod(DateTime first, int index)
        {
            if (PeriodStart(first, index) is not DateTime p || p.Year > 9000) return null;
            var days = new List<DateTime>();
            switch (_freq)
            {
                case Frequency.Daily:
                    if (MonthAllowed(p) && MonthDayAllowed(p) && (_byDay.Count == 0 || _byDay.Any(d => d.Day == p.DayOfWeek)))
                        days.Add(p);
                    break;

                case Frequency.Weekly:
                    for (int i = 0; i < 7; i++)
                    {
                        DateTime d = p.AddDays(i);
                        bool match = _byDay.Count == 0 ? d.DayOfWeek == first.DayOfWeek : _byDay.Any(x => x.Day == d.DayOfWeek);
                        if (match && MonthAllowed(d)) days.Add(d);
                    }
                    break;

                case Frequency.Monthly:
                    if (MonthAllowed(p)) AddDaysOfMonth(days, p, first.Day);
                    break;

                case Frequency.Yearly:
                    if (_byDay.Count > 0 && _byMonth.Count == 0 && _byMonthDay.Count == 0)
                    {
                        AddWeekdays(days, p, p.AddYears(1)); // "the 20th Monday of the year"
                        break;
                    }
                    IEnumerable<int> months = _byMonth.Count > 0 ? _byMonth
                        : _byMonthDay.Count > 0 ? Enumerable.Range(1, 12)
                        : new[] { first.Month };
                    foreach (int m in months.Where(m => m is >= 1 and <= 12))
                        AddDaysOfMonth(days, new DateTime(p.Year, m, 1), first.Day);
                    break;
            }

            days = days.Distinct().OrderBy(d => d).ToList();
            if (_bySetPos.Count == 0) return days;
            return _bySetPos
                .Select(pos => pos > 0 ? pos - 1 : days.Count + pos)
                .Where(i => i >= 0 && i < days.Count)
                .Distinct().OrderBy(i => i)
                .Select(i => days[i]).ToList();
        }

        private void AddDaysOfMonth(List<DateTime> days, DateTime month, int defaultDay)
        {
            int length = DateTime.DaysInMonth(month.Year, month.Month);
            if (_byDay.Count > 0)
            {
                var found = new List<DateTime>();
                AddWeekdays(found, month, month.AddMonths(1));
                days.AddRange(found.Where(MonthDayAllowed));
            }
            else if (_byMonthDay.Count > 0)
            {
                foreach (int raw in _byMonthDay)
                {
                    int day = raw > 0 ? raw : length + 1 + raw;
                    if (day >= 1 && day <= length) days.Add(month.AddDays(day - 1));
                }
            }
            else if (defaultDay <= length) // months without a 31st are skipped, as the standard says
            {
                days.Add(month.AddDays(defaultDay - 1));
            }
        }

        private void AddWeekdays(List<DateTime> days, DateTime from, DateTime to)
        {
            foreach (var (ordinal, day) in _byDay)
            {
                var all = new List<DateTime>();
                for (DateTime d = from.AddDays(((int)day - (int)from.DayOfWeek + 7) % 7); d < to; d = d.AddDays(7)) all.Add(d);
                if (ordinal == 0) days.AddRange(all);
                else
                {
                    int i = ordinal > 0 ? ordinal - 1 : all.Count + ordinal;
                    if (i >= 0 && i < all.Count) days.Add(all[i]);
                }
            }
        }

        private int DaysAfterWeekStart(DayOfWeek day) => ((int)day - (int)_weekStart + 7) % 7;

        private bool MonthAllowed(DateTime d) => _byMonth.Count == 0 || _byMonth.Contains(d.Month);

        private bool MonthDayAllowed(DateTime d) =>
            _byMonthDay.Count == 0 || _byMonthDay.Contains(d.Day) || _byMonthDay.Contains(d.Day - DateTime.DaysInMonth(d.Year, d.Month) - 1);

        private static bool TryInt(string s, out int value) =>
            int.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);

        private static bool TryInts(string s, List<int> target)
        {
            foreach (string part in s.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!TryInt(part.Trim(), out int v) || v == 0) return false;
                target.Add(v);
            }
            return true;
        }

        private static bool TryDay(string s, out DayOfWeek day)
        {
            int i = Array.IndexOf(new[] { "SU", "MO", "TU", "WE", "TH", "FR", "SA" }, s);
            day = i < 0 ? DayOfWeek.Monday : (DayOfWeek)i;
            return i >= 0;
        }
    }
}
