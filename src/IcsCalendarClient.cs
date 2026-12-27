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

        public static List<CalendarEvent> ParseIcs(
            string icsText,
            string localCalendarId,
            DateTime? windowStartLocal = null,
            DateTime? windowEndLocal = null)
        {
            ValidateIcsText(icsText);

            int curYear = DateTime.Today.Year;
            DateTime winStart = (windowStartLocal ?? new DateTime(curYear - 1, 1, 1)).Date;
            DateTime winEnd = (windowEndLocal ?? new DateTime(curYear + 1, 12, 31, 23, 59, 59));

            string unfolded = UnfoldRx.Replace(icsText, string.Empty);
            string[] lines = unfolded.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);

            var results = new List<CalendarEvent>();
            bool inEvent = false;
            int nestedDepth = 0;

            string uid = string.Empty;
            string summary = string.Empty;
            string status = string.Empty;
            string rrule = string.Empty;
            string durationRaw = string.Empty;
            (string Value, Dictionary<string, string> Params)? dtStart = null;
            (string Value, Dictionary<string, string> Params)? dtEnd = null;

            foreach (string rawLine in lines)
            {
                string line = rawLine.TrimEnd('\r');
                if (string.IsNullOrWhiteSpace(line)) continue;

                if (line.Equals("BEGIN:VEVENT", StringComparison.OrdinalIgnoreCase))
                {
                    inEvent = true;
                    nestedDepth = 0;
                    uid = string.Empty;
                    summary = string.Empty;
                    status = string.Empty;
                    rrule = string.Empty;
                    durationRaw = string.Empty;
                    dtStart = null;
                    dtEnd = null;
                    continue;
                }

                if (!inEvent) continue;

                if (line.Equals("END:VEVENT", StringComparison.OrdinalIgnoreCase))
                {
                    inEvent = false;
                    if (!string.Equals(status, "CANCELLED", StringComparison.OrdinalIgnoreCase) && dtStart.HasValue)
                    {
                        EmitParsedEvent(
                            results,
                            localCalendarId,
                            uid,
                            string.IsNullOrWhiteSpace(summary) ? "(No title)" : summary,
                            dtStart.Value,
                            dtEnd,
                            durationRaw,
                            rrule,
                            winStart,
                            winEnd);
                    }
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
                        uid = propValue.Trim();
                        break;
                    case "SUMMARY":
                        summary = UnescapeIcsText(propValue).Trim();
                        break;
                    case "STATUS":
                        status = propValue.Trim();
                        break;
                    case "RRULE":
                        rrule = propValue.Trim();
                        break;
                    case "DURATION":
                        durationRaw = propValue.Trim();
                        break;
                    case "DTSTART":
                        dtStart = (propValue.Trim(), propParams);
                        break;
                    case "DTEND":
                        dtEnd = (propValue.Trim(), propParams);
                        break;
                }
            }

            return results;
        }

        private static void EmitParsedEvent(
            List<CalendarEvent> results,
            string localCalendarId,
            string uid,
            string title,
            (string Value, Dictionary<string, string> Params) dtStart,
            (string Value, Dictionary<string, string> Params)? dtEnd,
            string durationRaw,
            string rrule,
            DateTime winStart,
            DateTime winEnd)
        {
            if (!TryParseIcsDateTime(dtStart.Value, dtStart.Params, out DateTime startLocal, out bool isAllDay))
                return;

            DateTime endLocal;
            if (dtEnd.HasValue && TryParseIcsDateTime(dtEnd.Value.Value, dtEnd.Value.Params, out DateTime parsedEnd, out bool endAllDay))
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
            else if (TryParseDuration(durationRaw, out TimeSpan dur) && dur > TimeSpan.Zero)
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

            if (!string.IsNullOrWhiteSpace(rrule) &&
                TryParseYearlyRule(rrule, out int interval, out int? count, out DateTime? untilLocal))
            {
                int occurrences = 0;
                int maxYear = Math.Min(winEnd.Year + 1, untilLocal?.Year ?? (winEnd.Year + 1));
                for (int y = startLocal.Year; y <= maxYear; y += interval)
                {
                    if (startLocal.Month == 2 && startLocal.Day == 29 && !DateTime.IsLeapYear(y))
                        continue;

                    DateTime occStart = new DateTime(y, startLocal.Month, startLocal.Day,
                        startLocal.Hour, startLocal.Minute, startLocal.Second, DateTimeKind.Local);
                    if (untilLocal.HasValue && occStart > untilLocal.Value)
                        break;

                    occurrences++;
                    if (count.HasValue && occurrences > count.Value)
                        break;

                    DateTime occEnd = isAllDay
                        ? occStart.Date.AddDays(Math.Max(1, (int)Math.Round(span.TotalDays)))
                        : occStart.Add(span);

                    if (occEnd > winStart && occStart <= winEnd)
                    {
                        results.Add(new CalendarEvent
                        {
                            Id = $"ics:{localCalendarId}:{safeUid}:{y}",
                            Title = title,
                            StartLocal = occStart,
                            EndLocal = occEnd,
                            IsAllDay = isAllDay,
                            CalendarIds = new List<string> { localCalendarId }
                        });
                    }
                }
                return;
            }

            if (endLocal > winStart && startLocal <= winEnd)
            {
                results.Add(new CalendarEvent
                {
                    Id = $"ics:{localCalendarId}:{safeUid}",
                    Title = title,
                    StartLocal = startLocal,
                    EndLocal = endLocal,
                    IsAllDay = isAllDay,
                    CalendarIds = new List<string> { localCalendarId }
                });
            }
        }

        private static bool TryParseYearlyRule(string rrule, out int interval, out int? count, out DateTime? untilLocal)
        {
            interval = 1;
            count = null;
            untilLocal = null;

            bool isYearly = false;
            foreach (string part in rrule.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = part.IndexOf('=');
                if (eq <= 0) continue;
                string k = part.Substring(0, eq).Trim().ToUpperInvariant();
                string v = part.Substring(eq + 1).Trim();
                if (k == "FREQ" && string.Equals(v, "YEARLY", StringComparison.OrdinalIgnoreCase))
                    isYearly = true;
                else if (k == "INTERVAL" && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int iv) && iv > 0)
                    interval = iv;
                else if (k == "COUNT" && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int c) && c > 0)
                    count = c;
                else if (k == "UNTIL" && TryParseIcsDateTime(v, new Dictionary<string, string>(), out DateTime u, out _))
                    untilLocal = u;
            }
            return isYearly;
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
            isAllDay = false;
            string v = (rawValue ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(v)) return false;

            bool forceDate = parameters.TryGetValue("VALUE", out string? valType) &&
                             string.Equals(valType, "DATE", StringComparison.OrdinalIgnoreCase);

            if (forceDate || (v.Length == 8 && v.All(char.IsDigit)))
            {
                if (DateTime.TryParseExact(v.Substring(0, Math.Min(8, v.Length)), "yyyyMMdd",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime d))
                {
                    localDateTime = DateTime.SpecifyKind(d.Date, DateTimeKind.Local);
                    isAllDay = true;
                    return true;
                }
                return false;
            }

            if (v.EndsWith("Z", StringComparison.OrdinalIgnoreCase))
            {
                string core = v.Substring(0, v.Length - 1);
                if (DateTime.TryParseExact(core, new[] { "yyyyMMdd'T'HHmmss", "yyyyMMdd'T'HHmm" },
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime utcDt))
                {
                    localDateTime = DateTime.SpecifyKind(utcDt, DateTimeKind.Utc).ToLocalTime();
                    return true;
                }
                return false;
            }

            if (DateTime.TryParseExact(v, new[] { "yyyyMMdd'T'HHmmss", "yyyyMMdd'T'HHmm" },
                CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime parsed))
            {
                if (parameters.TryGetValue("TZID", out string? tzid) && !string.IsNullOrWhiteSpace(tzid))
                {
                    try
                    {
                        if (TimeZoneInfo.TryFindSystemTimeZoneById(tzid, out var srcTz))
                        {
                            localDateTime = TimeZoneInfo.ConvertTime(DateTime.SpecifyKind(parsed, DateTimeKind.Unspecified), srcTz, TimeZoneInfo.Local);
                            return true;
                        }
                    }
                    catch { }
                }
                localDateTime = DateTime.SpecifyKind(parsed, DateTimeKind.Local);
                return true;
            }

            return false;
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
