using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace CalQuick
{
    public sealed record HolidayPreset(
        string Code,
        string Alias,
        string Label,
        string DisplayName,
        string ColorHex,
        string FeedUrl);

    /// <summary>
    /// Zero-dependency RFC 5545 (.ics / iCalendar) parser and fetcher powering:
    /// 1) 1-click Country Public Holidays,
    /// 2) External .ics / webcal:// URL subscriptions,
    /// 3) Offline local .ics file imports.
    /// </summary>
    public sealed class IcsCalendarClient
    {
        public static readonly IReadOnlyList<HolidayPreset> HolidayPresets = new[]
        {
            new HolidayPreset("de", "DE", "Germany (DE)", "Feiertage in Deutschland", "#FB7185",
                "https://calendar.google.com/calendar/ical/de.german%23holiday%40group.v.calendar.google.com/public/basic.ics"),
            new HolidayPreset("th", "TH", "Thailand (TH)", "วันหยุดในประเทศไทย", "#FBBF24",
                "https://calendar.google.com/calendar/ical/th.th%23holiday%40group.v.calendar.google.com/public/basic.ics"),
            new HolidayPreset("us", "US", "United States", "US Public Holidays", "#A78BFA",
                "https://calendar.google.com/calendar/ical/en.usa%23holiday%40group.v.calendar.google.com/public/basic.ics"),
            new HolidayPreset("gb", "UK", "United Kingdom", "UK Bank Holidays", "#3B82F6",
                "https://calendar.google.com/calendar/ical/en.uk%23holiday%40group.v.calendar.google.com/public/basic.ics"),
            new HolidayPreset("jp", "JP", "Japan", "Japan Public Holidays", "#F472B6",
                "https://calendar.google.com/calendar/ical/en.japanese%23holiday%40group.v.calendar.google.com/public/basic.ics"),
            new HolidayPreset("sg", "SG", "Singapore", "Singapore Public Holidays", "#2DD4BF",
                "https://calendar.google.com/calendar/ical/en.singapore%23holiday%40group.v.calendar.google.com/public/basic.ics")
        };

        private static readonly Regex UnfoldRx = new Regex(@"\r?\n[ \t]", RegexOptions.Compiled);
        private static readonly Regex DurationRx = new Regex(
            @"^(?<sign>-)?P(?:(?<w>\d+)W)?(?:(?<d>\d+)D)?(?:T(?:(?<h>\d+)H)?(?:(?<m>\d+)M)?(?:(?<s>\d+)S)?)?$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private readonly HttpClient _http;

        public IcsCalendarClient(HttpClient http)
        {
            _http = http;
        }

        public static string NormalizeIcsUrl(string rawUrl)
        {
            string trimmed = (rawUrl ?? string.Empty).Trim();
            if (trimmed.StartsWith("webcals://", StringComparison.OrdinalIgnoreCase))
                trimmed = "https://" + trimmed.Substring("webcals://".Length);
            else if (trimmed.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase))
                trimmed = "https://" + trimmed.Substring("webcal://".Length);

            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            {
                throw new InvalidOperationException("Enter a valid https:// or webcal:// .ics feed URL.");
            }
            return uri.AbsoluteUri;
        }

        public async Task<string> FetchIcsTextAsync(string rawUrl, CancellationToken ct)
        {
            string url = NormalizeIcsUrl(rawUrl);
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("User-Agent", "CalQuick/1.6");
            using var resp = await _http.SendAsync(req, ct);
            resp.EnsureSuccessStatusCode();
            // Always decode explicitly as UTF-8 so German umlauts and Thai script render cleanly
            byte[] bytes = await resp.Content.ReadAsByteArrayAsync(ct);
            string text = DecodeUtf8(bytes);
            ValidateIcsText(text);
            return text;
        }

        public static string DecodeUtf8(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) return string.Empty;
            int offset = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
            return Encoding.UTF8.GetString(bytes, offset, bytes.Length - offset);
        }

        public static void ValidateIcsText(string text)
        {
            if (string.IsNullOrWhiteSpace(text) ||
                text.IndexOf("BEGIN:VCALENDAR", StringComparison.OrdinalIgnoreCase) < 0)
            {
                throw new InvalidOperationException("Feed does not contain a valid iCalendar (BEGIN:VCALENDAR).");
            }
        }

        public static string? ExtractCalendarName(string icsText)
        {
            if (string.IsNullOrWhiteSpace(icsText)) return null;
            string unfolded = UnfoldRx.Replace(icsText, string.Empty);
            foreach (string rawLine in unfolded.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
            {
                string line = rawLine.Trim();
                if (line.Equals("BEGIN:VEVENT", StringComparison.OrdinalIgnoreCase))
                    break;
                if (line.StartsWith("X-WR-CALNAME", StringComparison.OrdinalIgnoreCase))
                {
                    int colon = line.IndexOf(':');
                    if (colon > 0 && colon + 1 < line.Length)
                    {
                        string name = UnescapeIcsText(line.Substring(colon + 1)).Trim();
                        if (!string.IsNullOrWhiteSpace(name)) return name;
                    }
                }
            }
            return null;
        }

        /// <summary>The years read from holiday and .ics calendars.</summary>
        public static (int First, int Last) LoadedYears() => (DateTime.Today.Year - 1, DateTime.Today.Year + 1);

        public static List<CalendarEvent> ParseIcs(
            string icsText,
            string localCalendarId,
            DateTime? windowStartLocal = null,
            DateTime? windowEndLocal = null)
        {
            ValidateIcsText(icsText);

            var (firstYear, lastYear) = LoadedYears();
            DateTime winStart = (windowStartLocal ?? new DateTime(firstYear, 1, 1)).Date;
            DateTime winEnd = (windowEndLocal ?? new DateTime(lastYear, 12, 31, 23, 59, 59));

            string unfolded = UnfoldRx.Replace(icsText, string.Empty);
            string[] lines = unfolded.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);

            var parsed = new List<ParsedVEvent>();
            ParsedVEvent current = new ParsedVEvent();
            bool inEvent = false;
            int nestedDepth = 0;

            foreach (string rawLine in lines)
            {
                string line = rawLine.TrimEnd('\r');
                if (string.IsNullOrWhiteSpace(line)) continue;

                if (line.Equals("BEGIN:VEVENT", StringComparison.OrdinalIgnoreCase))
                {
                    inEvent = true;
                    nestedDepth = 0;
                    current = new ParsedVEvent();
                    continue;
                }

                if (!inEvent) continue;

                if (line.Equals("END:VEVENT", StringComparison.OrdinalIgnoreCase))
                {
                    inEvent = false;
                    if (current.Start.HasValue) parsed.Add(current);
                    continue;
                }

                if (line.StartsWith("BEGIN:", StringComparison.OrdinalIgnoreCase))
                {
                    nestedDepth++;
                    continue;
                }
                if (line.StartsWith("END:", StringComparison.OrdinalIgnoreCase))
                {
                    if (nestedDepth > 0) nestedDepth--;
                    continue;
                }
                if (nestedDepth > 0) continue; // Ignore nested VALARM blocks

                if (!TrySplitProperty(line, out string propName, out var propParams, out string propValue))
                    continue;

                switch (propName)
                {
                    case "UID":
                        current.Uid = propValue.Trim();
                        break;
                    case "SUMMARY":
                        current.Summary = UnescapeIcsText(propValue).Trim();
                        break;
                    case "STATUS":
                        current.Status = propValue.Trim();
                        break;
                    case "RRULE":
                        current.Rule = propValue.Trim();
                        break;
                    case "DURATION":
                        current.Duration = propValue.Trim();
                        break;
                    case "DTSTART":
                        current.Start = (propValue.Trim(), propParams);
                        break;
                    case "DTEND":
                        current.End = (propValue.Trim(), propParams);
                        break;
                    case "RECURRENCE-ID":
                        current.RecurrenceId = (propValue.Trim(), propParams);
                        break;
                    case "EXDATE":
                        foreach (string v in propValue.Split(',')) current.ExDates.Add((v.Trim(), propParams));
                        break;
                    case "RDATE":
                        // PERIOD values are "start/end"; only the start is needed here
                        foreach (string v in propValue.Split(',')) current.RDates.Add((v.Split('/')[0].Trim(), propParams));
                        break;
                }
            }

            // A changed or cancelled single date replaces that date of its series
            var replacedDates = parsed
                .Where(e => e.RecurrenceId.HasValue && !string.IsNullOrWhiteSpace(e.Uid))
                .ToLookup(e => e.Uid, e => e.RecurrenceId!.Value, StringComparer.Ordinal);

            var results = new List<CalendarEvent>();
            foreach (var ev in parsed)
            {
                if (string.Equals(ev.Status, "CANCELLED", StringComparison.OrdinalIgnoreCase)) continue;
                if (!ev.RecurrenceId.HasValue && !string.IsNullOrWhiteSpace(ev.Uid)) ev.ExDates.AddRange(replacedDates[ev.Uid]);
                EmitParsedEvent(results, localCalendarId, ev, winStart, winEnd);
            }
            return results;
        }

        private sealed class ParsedVEvent
        {
            public string Uid = string.Empty;
            public string Summary = string.Empty;
            public string Status = string.Empty;
            public string Rule = string.Empty;
            public string Duration = string.Empty;
            public (string Value, Dictionary<string, string> Params)? Start;
            public (string Value, Dictionary<string, string> Params)? End;
            public (string Value, Dictionary<string, string> Params)? RecurrenceId;
            public readonly List<(string Value, Dictionary<string, string> Params)> ExDates = new List<(string Value, Dictionary<string, string> Params)>();
            public readonly List<(string Value, Dictionary<string, string> Params)> RDates = new List<(string Value, Dictionary<string, string> Params)>();
        }

        private static void EmitParsedEvent(
            List<CalendarEvent> results,
            string localCalendarId,
            ParsedVEvent ev,
            DateTime winStart,
            DateTime winEnd)
        {
            if (!TryParseIcsWallTime(ev.Start!.Value.Value, ev.Start.Value.Params, out DateTime startWall, out bool isAllDay, out TimeZoneInfo? zone))
                return;
            string title = string.IsNullOrWhiteSpace(ev.Summary) ? "(No title)" : ev.Summary;
            string uid = ev.Uid;
            DateTime startLocal = WallToLocal(startWall, zone);

            DateTime endLocal;
            if (ev.End.HasValue && TryParseIcsDateTime(ev.End.Value.Value, ev.End.Value.Params, out DateTime parsedEnd, out bool endAllDay))
            {
                endLocal = parsedEnd;
                if (isAllDay || endAllDay)
                {
                    isAllDay = true;
                    startLocal = startLocal.Date;
                    endLocal = endLocal.Date > startLocal ? endLocal.Date : startLocal.AddDays(1);
                }
                else if (endLocal <= startLocal)
                {
                    endLocal = startLocal.AddMinutes(30);
                }
            }
            else if (TryParseDuration(ev.Duration, out TimeSpan dur) && dur > TimeSpan.Zero)
            {
                endLocal = isAllDay
                    ? startLocal.Date.AddDays(Math.Max(1, (int)Math.Ceiling(dur.TotalDays)))
                    : startLocal.Add(dur);
            }
            else
            {
                endLocal = isAllDay ? startLocal.Date.AddDays(1) : startLocal.AddHours(1);
            }

            TimeSpan span = endLocal - startLocal;
            string safeUid = string.IsNullOrWhiteSpace(uid) ? $"{title}|{startLocal:yyyyMMddHHmm}" : uid;

            var rule = string.IsNullOrWhiteSpace(ev.Rule) || ev.RecurrenceId.HasValue ? null : IcsRecurrence.TryParse(ev.Rule);
            bool isSeries = rule != null || ev.RDates.Count > 0;
            string baseId = $"ics:{localCalendarId}:{safeUid}";
            if (ev.RecurrenceId.HasValue) baseId += ":" + ev.RecurrenceId.Value.Value;

            var skipTimes = new HashSet<DateTime>();
            var skipDays = new HashSet<DateTime>();
            if (isSeries)
            {
                foreach (var ex in ev.ExDates)
                {
                    if (!TryParseIcsDateTime(ex.Value, ex.Params, out DateTime exLocal, out bool exAllDay)) continue;
                    if (exAllDay || isAllDay) skipDays.Add(exLocal.Date); else skipTimes.Add(exLocal);
                }
            }

            void Add(DateTime occStart)
            {
                if (skipTimes.Contains(occStart) || skipDays.Contains(occStart.Date)) return;
                DateTime occEnd = isAllDay
                    ? occStart.Date.AddDays(Math.Max(1, (int)Math.Round(span.TotalDays)))
                    : occStart.Add(span);
                if (occEnd <= winStart || occStart > winEnd) return;
                results.Add(new CalendarEvent
                {
                    Id = isSeries ? $"{baseId}:{occStart:yyyyMMddHHmm}" : baseId,
                    Title = title,
                    StartLocal = occStart,
                    EndLocal = occEnd,
                    IsAllDay = isAllDay,
                    CalendarIds = new List<string> { localCalendarId }
                });
            }

            if (rule == null)
            {
                Add(startLocal);
            }
            else
            {
                DateTime? untilLocal = null;
                bool untilIsDay = false;
                if (rule.Until != null && TryParseIcsDateTime(rule.Until, ev.Start.Value.Params.TryGetValue("TZID", out string? tzid)
                        ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["TZID"] = tzid }
                        : new Dictionary<string, string>(), out DateTime u, out bool dateOnly))
                {
                    untilLocal = u;
                    untilIsDay = dateOnly || isAllDay;
                }

                foreach (DateTime wall in rule.Expand(startWall, w =>
                {
                    if (untilLocal.HasValue && (untilIsDay ? w.Date > untilLocal.Value.Date : WallToLocal(w, zone) > untilLocal.Value)) return true;
                    return w > winEnd.AddDays(2); // a little extra, because time zones can move the date
                }))
                {
                    Add(WallToLocal(wall, zone));
                }
            }

            foreach (var extra in ev.RDates)
            {
                if (TryParseIcsDateTime(extra.Value, extra.Params, out DateTime extraLocal, out _))
                    Add(isAllDay ? extraLocal.Date : extraLocal);
            }
        }

        private static bool TrySplitProperty(string line, out string name, out Dictionary<string, string> parameters, out string value)
        {
            name = string.Empty;
            parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            value = string.Empty;

            bool inQuotes = false;
            int colon = -1;
            for (int i = 0; i < line.Length; i++)
            {
                char ch = line[i];
                if (ch == '"') inQuotes = !inQuotes;
                else if (ch == ':' && !inQuotes)
                {
                    colon = i;
                    break;
                }
            }
            if (colon <= 0) return false;

            string left = line.Substring(0, colon);
            value = line.Substring(colon + 1);

            string[] segments = left.Split(';');
            name = segments[0].Trim().ToUpperInvariant();
            for (int i = 1; i < segments.Length; i++)
            {
                int eq = segments[i].IndexOf('=');
                if (eq > 0)
                {
                    string pk = segments[i].Substring(0, eq).Trim().ToUpperInvariant();
                    string pv = segments[i].Substring(eq + 1).Trim().Trim('"');
                    parameters[pk] = pv;
                }
            }
            return !string.IsNullOrEmpty(name);
        }

        public static bool TryParseIcsDateTime(
            string rawValue,
            Dictionary<string, string> parameters,
            out DateTime localDateTime,
            out bool isAllDay)
        {
            localDateTime = default;
            if (!TryParseIcsWallTime(rawValue, parameters, out DateTime wall, out isAllDay, out TimeZoneInfo? zone)) return false;
            localDateTime = WallToLocal(wall, zone);
            return true;
        }

        /// <summary>Reads the time as written, plus its time zone. Null zone means "this PC's time".</summary>
        private static bool TryParseIcsWallTime(
            string rawValue,
            Dictionary<string, string> parameters,
            out DateTime wall,
            out bool isAllDay,
            out TimeZoneInfo? zone)
        {
            wall = default;
            isAllDay = false;
            zone = null;
            string v = (rawValue ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(v)) return false;

            bool forceDate = parameters.TryGetValue("VALUE", out string? valType) &&
                             string.Equals(valType, "DATE", StringComparison.OrdinalIgnoreCase);
            if (forceDate || (v.Length == 8 && v.All(char.IsDigit)))
            {
                isAllDay = true;
                return DateTime.TryParseExact(v.Substring(0, Math.Min(8, v.Length)), "yyyyMMdd",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out wall);
            }

            bool isUtc = v.EndsWith("Z", StringComparison.OrdinalIgnoreCase);
            if (isUtc) v = v.Substring(0, v.Length - 1);
            if (!DateTime.TryParseExact(v, new[] { "yyyyMMdd'T'HHmmss", "yyyyMMdd'T'HHmm" },
                CultureInfo.InvariantCulture, DateTimeStyles.None, out wall))
                return false;

            if (isUtc) zone = TimeZoneInfo.Utc;
            else if (parameters.TryGetValue("TZID", out string? tzid) && !string.IsNullOrWhiteSpace(tzid) &&
                     TimeZoneInfo.TryFindSystemTimeZoneById(tzid, out var found))
                zone = found;
            return true;
        }

        private static DateTime WallToLocal(DateTime wall, TimeZoneInfo? zone)
        {
            if (zone == null) return DateTime.SpecifyKind(wall, DateTimeKind.Local);
            wall = DateTime.SpecifyKind(wall, DateTimeKind.Unspecified);
            if (zone.IsInvalidTime(wall)) wall = wall.AddHours(1); // the hour skipped when clocks go forward
            return DateTime.SpecifyKind(TimeZoneInfo.ConvertTime(wall, zone, TimeZoneInfo.Local), DateTimeKind.Local);
        }

        private static bool TryParseDuration(string raw, out TimeSpan duration)
        {
            duration = TimeSpan.Zero;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            var m = DurationRx.Match(raw.Trim());
            if (!m.Success) return false;
            int weeks = m.Groups["w"].Success ? int.Parse(m.Groups["w"].Value, CultureInfo.InvariantCulture) : 0;
            int days = m.Groups["d"].Success ? int.Parse(m.Groups["d"].Value, CultureInfo.InvariantCulture) : 0;
            int hours = m.Groups["h"].Success ? int.Parse(m.Groups["h"].Value, CultureInfo.InvariantCulture) : 0;
            int mins = m.Groups["m"].Success ? int.Parse(m.Groups["m"].Value, CultureInfo.InvariantCulture) : 0;
            int secs = m.Groups["s"].Success ? int.Parse(m.Groups["s"].Value, CultureInfo.InvariantCulture) : 0;
            duration = new TimeSpan(weeks * 7 + days, hours, mins, secs);
            if (m.Groups["sign"].Success) duration = -duration;
            return true;
        }

        public static string UnescapeIcsText(string input)
        {
            if (string.IsNullOrEmpty(input) || input.IndexOf('\\') < 0)
                return input;

            var sb = new StringBuilder(input.Length);
            for (int i = 0; i < input.Length; i++)
            {
                if (input[i] == '\\' && i + 1 < input.Length)
                {
                    char next = input[++i];
                    switch (next)
                    {
                        case 'n':
                        case 'N':
                            sb.Append(' ');
                            break;
                        case ',':
                        case ';':
                        case '\\':
                            sb.Append(next);
                            break;
                        default:
                            sb.Append(next);
                            break;
                    }
                }
                else
                {
                    sb.Append(input[i]);
                }
            }
            return sb.ToString();
        }
    }
}
