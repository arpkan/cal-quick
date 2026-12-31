using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CalQuick
{
    /// <summary>
    /// Microsoft Graph REST client targeting free personal Outlook.com accounts
    /// (https://login.microsoftonline.com/consumers/oauth2/v2.0, public-client PKCE).
    /// </summary>
    public sealed class OutlookCalendarClient
    {
        public const string AuthEndpoint = "https://login.microsoftonline.com/consumers/oauth2/v2.0/authorize";
        public const string TokenEndpoint = "https://login.microsoftonline.com/consumers/oauth2/v2.0/token";
        public const string Scopes = "offline_access Calendars.ReadWrite User.Read";

        private readonly HttpClient _http;

        public OutlookCalendarClient(HttpClient http)
        {
            _http = http;
        }

        public async Task<string> GetAccountEmailAsync(string accessToken, CancellationToken ct)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, "https://graph.microsoft.com/v1.0/me?$select=mail,userPrincipalName");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var resp = await _http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return "outlook.com";
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            var root = doc.RootElement;
            if (root.TryGetProperty("mail", out var m) && !string.IsNullOrWhiteSpace(m.GetString()))
                return m.GetString()!;
            if (root.TryGetProperty("userPrincipalName", out var u) && !string.IsNullOrWhiteSpace(u.GetString()))
                return u.GetString()!;
            return "outlook.com";
        }

        /// <summary>Outlook can refuse a long date range in one request, so it is asked for a year at a time.</summary>
        public async Task<List<CalendarEvent>> FetchEventsAsync(
            string accessToken,
            string localCalendarId,
            DateTime rangeStartUtc,
            DateTime rangeEndUtc,
            CancellationToken ct)
        {
            var all = new List<CalendarEvent>();
            foreach (var (from, to) in SplitRange(rangeStartUtc, rangeEndUtc, 365))
                all.AddRange(await FetchRangeAsync(accessToken, localCalendarId, from, to, ct));
            // An event that runs from one part into the next is in both
            return all.GroupBy(ev => ev.Id, StringComparer.Ordinal).SelectMany(g => g.Key == "outlook:" ? g : g.Take(1)).ToList();
        }

        internal static List<(DateTime From, DateTime To)> SplitRange(DateTime from, DateTime to, int maxDays)
        {
            var parts = new List<(DateTime From, DateTime To)>();
            for (DateTime start = from; start < to; start = start.AddDays(maxDays))
                parts.Add((start, start.AddDays(maxDays) < to ? start.AddDays(maxDays) : to));
            return parts;
        }

        private async Task<List<CalendarEvent>> FetchRangeAsync(
            string accessToken,
            string localCalendarId,
            DateTime rangeStartUtc,
            DateTime rangeEndUtc,
            CancellationToken ct)
        {
            var results = new List<CalendarEvent>();
            string? nextUrl =
                $"https://graph.microsoft.com/v1.0/me/calendarView" +
                $"?startDateTime={Uri.EscapeDataString(rangeStartUtc.ToString("o", CultureInfo.InvariantCulture))}" +
                $"&endDateTime={Uri.EscapeDataString(rangeEndUtc.ToString("o", CultureInfo.InvariantCulture))}" +
                $"&$select=id,subject,start,end,isAllDay&$top=200";

            for (int page = 0; page < 40 && !string.IsNullOrWhiteSpace(nextUrl); page++)
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, nextUrl);
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
                req.Headers.Add("Prefer", $"outlook.timezone=\"{TimeZoneInfo.Local.Id}\"");

                using var resp = await _http.SendAsync(req, ct);
                resp.EnsureSuccessStatusCode();
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                if (doc.RootElement.TryGetProperty("value", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in arr.EnumerateArray())
                    {
                        string remoteId = item.TryGetProperty("id", out var idEl) ? (idEl.GetString() ?? string.Empty) : string.Empty;
                        string title = item.TryGetProperty("subject", out var subjEl) ? (subjEl.GetString() ?? "(No title)") : "(No title)";
                        bool isAllDay = item.TryGetProperty("isAllDay", out var adEl) && adEl.GetBoolean();

                        DateTime start = ParseGraphDateTime(item.GetProperty("start"), isAllDay);
                        DateTime end = ParseGraphDateTime(item.GetProperty("end"), isAllDay);

                        var ev = new CalendarEvent
                        {
                            Id = $"outlook:{remoteId}",
                            Title = string.IsNullOrWhiteSpace(title) ? "(No title)" : title,
                            StartLocal = start,
                            EndLocal = end,
                            IsAllDay = isAllDay,
                            CalendarIds = new List<string> { localCalendarId }
                        };
                        if (!string.IsNullOrEmpty(remoteId))
                            ev.RemoteEventIds[localCalendarId] = remoteId;
                        results.Add(ev);
                    }
                }

                if (doc.RootElement.TryGetProperty("@odata.nextLink", out var nextEl) &&
                    Uri.TryCreate(nextEl.GetString(), UriKind.Absolute, out var nextUri) &&
                    nextUri.Scheme == Uri.UriSchemeHttps &&
                    string.Equals(nextUri.Host, "graph.microsoft.com", StringComparison.OrdinalIgnoreCase))
                {
                    nextUrl = nextUri.AbsoluteUri;
                }
                else
                {
                    nextUrl = null;
                }
            }
            return results;
        }

        public async Task<string> CreateEventAsync(string accessToken, CalendarEvent ev, CancellationToken ct)
        {
            string tz = TimeZoneInfo.Local.Id;
            DateTime exclusiveEndDate = ev.EndLocal.Date > ev.StartLocal.Date
                ? ev.EndLocal.Date
                : ev.StartLocal.Date.AddDays(1);

            object payload = ev.IsAllDay
                ? new
                {
                    subject = ev.Title,
                    isAllDay = true,
                    start = new { dateTime = ev.StartLocal.Date.ToString("yyyy-MM-ddT00:00:00", CultureInfo.InvariantCulture), timeZone = tz },
                    end = new { dateTime = exclusiveEndDate.ToString("yyyy-MM-ddT00:00:00", CultureInfo.InvariantCulture), timeZone = tz }
                }
                : new
                {
                    subject = ev.Title,
                    isAllDay = false,
                    start = new { dateTime = ev.StartLocal.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture), timeZone = tz },
                    end = new { dateTime = ev.EndLocal.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture), timeZone = tz }
                };

            using var req = new HttpRequestMessage(HttpMethod.Post, "https://graph.microsoft.com/v1.0/me/events");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
            using var resp = await _http.SendAsync(req, ct);
            resp.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            return doc.RootElement.TryGetProperty("id", out var idEl) ? (idEl.GetString() ?? string.Empty) : string.Empty;
        }

        public async Task DeleteEventAsync(string accessToken, string remoteEventId, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(remoteEventId)) return;
            using var req = new HttpRequestMessage(HttpMethod.Delete, $"https://graph.microsoft.com/v1.0/me/events/{Uri.EscapeDataString(remoteEventId)}");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var resp = await _http.SendAsync(req, ct);
            resp.EnsureSuccessStatusCode();
        }

        private static DateTime ParseGraphDateTime(JsonElement dtObj, bool isAllDay)
        {
            string s = dtObj.TryGetProperty("dateTime", out var el) ? (el.GetString() ?? string.Empty) : string.Empty;
            if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var parsed))
                return isAllDay ? parsed.Date : parsed;
            return DateTime.Today;
        }
    }
}
