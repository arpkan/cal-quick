using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CalQuick
{
    /// <summary>
    /// Google Calendar API v3 REST client using OAuth 2.0 PKCE loopback tokens.
    /// </summary>
    public sealed class GoogleCalendarClient
    {
        public const string AuthEndpoint = "https://accounts.google.com/o/oauth2/v2/auth";
        public const string TokenEndpoint = "https://oauth2.googleapis.com/token";
        // Narrowest scopes that work: events on calendars the user owns, plus the email address shown in Settings.
        // Google verifies this exact list, so any change here needs a new OAuth verification.
        public const string EventsScope = "https://www.googleapis.com/auth/calendar.events.owned";
        public const string Scopes = EventsScope + " https://www.googleapis.com/auth/userinfo.email";
        public const string EventsScopeMissingMessage = "CalQuick can't see your calendar yet. Click + Google again and tick the calendar box.";

        private readonly HttpClient _http;

        public GoogleCalendarClient(HttpClient http)
        {
            _http = http;
        }

        public async Task<string> GetAccountEmailAsync(string accessToken, CancellationToken ct)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, "https://www.googleapis.com/oauth2/v2/userinfo");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var resp = await _http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return "gmail.com";
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            if (doc.RootElement.TryGetProperty("email", out var emailEl) && !string.IsNullOrWhiteSpace(emailEl.GetString()))
                return emailEl.GetString()!;
            return "gmail.com";
        }

        public async Task<List<CalendarEvent>> FetchEventsAsync(
            string accessToken,
            string localCalendarId,
            string remoteCalendarId,
            DateTime rangeStartUtc,
            DateTime rangeEndUtc,
            CancellationToken ct)
        {
            var results = new List<CalendarEvent>();
            string calId = string.IsNullOrWhiteSpace(remoteCalendarId) ? "primary" : remoteCalendarId;
            string baseUrl =
                $"https://www.googleapis.com/calendar/v3/calendars/{Uri.EscapeDataString(calId)}/events" +
                $"?timeMin={Uri.EscapeDataString(rangeStartUtc.ToString("o", CultureInfo.InvariantCulture))}" +
                $"&timeMax={Uri.EscapeDataString(rangeEndUtc.ToString("o", CultureInfo.InvariantCulture))}" +
                $"&singleEvents=true&orderBy=startTime&maxResults=250";

            string? pageToken = null;
            for (int page = 0; page < 40; page++)
            {
                string url = string.IsNullOrEmpty(pageToken)
                    ? baseUrl
                    : baseUrl + "&pageToken=" + Uri.EscapeDataString(pageToken);

                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
                using var resp = await _http.SendAsync(req, ct);
                resp.EnsureSuccessStatusCode();

                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                if (doc.RootElement.TryGetProperty("items", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in arr.EnumerateArray())
                    {
                        if (item.TryGetProperty("status", out var st) && string.Equals(st.GetString(), "cancelled", StringComparison.OrdinalIgnoreCase))
                            continue;

                        string remoteId = item.TryGetProperty("id", out var idEl) ? (idEl.GetString() ?? string.Empty) : string.Empty;
                        string title = item.TryGetProperty("summary", out var sumEl) ? (sumEl.GetString() ?? "(No title)") : "(No title)";

                        var startObj = item.GetProperty("start");
                        var endObj = item.GetProperty("end");
                        bool isAllDay = startObj.TryGetProperty("date", out _);

                        DateTime start = ParseGoogleDate(startObj, isAllDay);
                        DateTime end = ParseGoogleDate(endObj, isAllDay);

                        var ev = new CalendarEvent
                        {
                            Id = $"google:{remoteId}",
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

                if (doc.RootElement.TryGetProperty("nextPageToken", out var nextEl) && !string.IsNullOrWhiteSpace(nextEl.GetString()))
                    pageToken = nextEl.GetString();
                else
                    break;
            }
            return results;
        }

        public async Task<string> CreateEventAsync(string accessToken, string remoteCalendarId, CalendarEvent ev, CancellationToken ct)
        {
            string calId = string.IsNullOrWhiteSpace(remoteCalendarId) ? "primary" : remoteCalendarId;
            DateTime exclusiveEndDate = ev.EndLocal.Date > ev.StartLocal.Date
                ? ev.EndLocal.Date
                : ev.StartLocal.Date.AddDays(1);

            object payload = ev.IsAllDay
                ? new
                {
                    summary = ev.Title,
                    start = new { date = ev.StartLocal.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) },
                    end = new { date = exclusiveEndDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) }
                }
                : new
                {
                    summary = ev.Title,
                    start = new { dateTime = new DateTimeOffset(ev.StartLocal).ToString("o", CultureInfo.InvariantCulture) },
                    end = new { dateTime = new DateTimeOffset(ev.EndLocal).ToString("o", CultureInfo.InvariantCulture) }
                };

            using var req = new HttpRequestMessage(HttpMethod.Post, $"https://www.googleapis.com/calendar/v3/calendars/{Uri.EscapeDataString(calId)}/events");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
            using var resp = await _http.SendAsync(req, ct);
            resp.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            return doc.RootElement.TryGetProperty("id", out var idEl) ? (idEl.GetString() ?? string.Empty) : string.Empty;
        }

        public async Task DeleteEventAsync(string accessToken, string remoteCalendarId, string remoteEventId, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(remoteEventId)) return;
            string calId = string.IsNullOrWhiteSpace(remoteCalendarId) ? "primary" : remoteCalendarId;
            using var req = new HttpRequestMessage(HttpMethod.Delete, $"https://www.googleapis.com/calendar/v3/calendars/{Uri.EscapeDataString(calId)}/events/{Uri.EscapeDataString(remoteEventId)}");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var resp = await _http.SendAsync(req, ct);
            resp.EnsureSuccessStatusCode();
        }

        private static DateTime ParseGoogleDate(JsonElement obj, bool isAllDay)
        {
            if (isAllDay && obj.TryGetProperty("date", out var dEl) && DateTime.TryParse(dEl.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                return d.Date;
            if (obj.TryGetProperty("dateTime", out var dtEl) && DateTimeOffset.TryParse(dtEl.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var dto))
                return dto.LocalDateTime;
            return DateTime.Today;
        }
    }
}
