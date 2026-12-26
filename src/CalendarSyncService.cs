using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CalQuick
{
    public sealed class UpcomingEventAlert
    {
        public CalendarEvent Event { get; init; } = null!;
        public int MinutesUntilStart { get; init; }
        public string PillText => MinutesUntilStart <= 0
            ? $"Now · {ShortTitle(Event.Title)}"
            : $"{MinutesUntilStart}m · {ShortTitle(Event.Title)}";

        private static string ShortTitle(string t)
        {
            string s = (t ?? "Event").Trim();
            return s.Length <= 14 ? s : s.Substring(0, 13).TrimEnd() + "…";
        }
    }

    public sealed class CalendarSyncService : IDisposable
    {
        private const string GoogleClientSecretVaultName = "google_client_secret";

        private readonly WidgetSettings _settings;
        private readonly HttpClient _http;
        private readonly TokenVault _vault;
        private readonly OAuthLoopbackService _oauth;
        private readonly OutlookCalendarClient _outlook;
        private readonly GoogleCalendarClient _google;
        private readonly object _sync = new object();
        private readonly ConcurrentDictionary<string, SemaphoreSlim> _tokenLocks =
            new ConcurrentDictionary<string, SemaphoreSlim>(StringComparer.OrdinalIgnoreCase);
        private readonly CancellationTokenSource _lifetimeCts = new CancellationTokenSource();

        private List<CalendarEvent> _events = new List<CalendarEvent>();
        private DateTime? _lastSyncedUtc;
        private int _isSyncingFlag;
        private bool _disposed;

        public event Action? EventsChanged;
        public event Action<string>? SyncStatusChanged;

        public DateTime? LastSyncedUtc => _lastSyncedUtc;
        public bool IsSyncing => Volatile.Read(ref _isSyncingFlag) != 0;

        public CalendarSyncService(WidgetSettings settings)
        {
            _settings = settings;
            _http = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
            _vault = new TokenVault();
            _oauth = new OAuthLoopbackService(_http);
            _outlook = new OutlookCalendarClient(_http);
            _google = new GoogleCalendarClient(_http);
            MigrateLegacySecretsToVault();
            LoadCache();
        }

        private void MigrateLegacySecretsToVault()
        {
            if (_settings.GoogleClientSecret == null) return;
            if (!string.IsNullOrWhiteSpace(_settings.GoogleClientSecret))
            {
                if (!_vault.SetSecret(GoogleClientSecretVaultName, _settings.GoogleClientSecret))
                    return;
            }
            _settings.GoogleClientSecret = null;
            SettingsManager.Save(_settings);
        }

        public string GetGoogleClientSecret() => _vault.GetSecret(GoogleClientSecretVaultName);

        public bool SetGoogleClientSecret(string? secret)
        {
            bool ok = _vault.SetSecret(GoogleClientSecretVaultName, secret);
            if (ok && _settings.GoogleClientSecret != null)
            {
                _settings.GoogleClientSecret = null;
                SettingsManager.Save(_settings);
            }
            return ok;
        }

        public List<CalendarEvent> GetEventsForDate(DateTime date, ISet<string> visibleCalendarIds)
        {
            DateTime d = date.Date;
            lock (_sync)
            {
                return _events
                    .Where(ev => ev.CalendarIds.Any(id => visibleCalendarIds.Contains(id)))
                    .Where(ev => EventOccursOnDate(ev, d))
                    .OrderByDescending(ev => ev.IsAllDay)
                    .ThenBy(ev => ev.StartLocal)
                    .ToList();
            }
        }

        public List<string> GetDotColorsForDate(DateTime date, IReadOnlyList<ConnectedCalendar> calendars)
        {
            var visibleMap = calendars.Where(c => c.Visible).ToDictionary(c => c.Id, c => c.ColorHex, StringComparer.OrdinalIgnoreCase);
            if (visibleMap.Count == 0) return new List<string>();
            DateTime d = date.Date;
            var colors = new List<string>(3);
            lock (_sync)
            {
                foreach (var ev in _events)
                {
                    if (!EventOccursOnDate(ev, d)) continue;
                    foreach (string cid in ev.CalendarIds)
                    {
                        if (visibleMap.TryGetValue(cid, out string? hex) && !colors.Contains(hex, StringComparer.OrdinalIgnoreCase))
                        {
                            colors.Add(hex);
                            if (colors.Count >= 3) return colors;
                        }
                    }
                }
            }
            return colors;
        }

        public UpcomingEventAlert? GetUpcomingAlert(DateTime nowLocal, int leadMinutes, ISet<string> visibleCalendarIds)
        {
            lock (_sync)
            {
                var next = _events
                    .Where(ev => !ev.IsAllDay && ev.CalendarIds.Any(id => visibleCalendarIds.Contains(id)))
                    .Where(ev => ev.EndLocal > nowLocal && ev.StartLocal <= nowLocal.AddMinutes(leadMinutes) && ev.StartLocal >= nowLocal.AddMinutes(-5))
                    .OrderBy(ev => ev.StartLocal)
                    .FirstOrDefault();

                if (next == null) return null;
                int mins = (int)Math.Ceiling((next.StartLocal - nowLocal).TotalMinutes);
                return new UpcomingEventAlert { Event = next, MinutesUntilStart = Math.Max(0, mins) };
            }
        }

        public CalendarEvent? GetNextEventToday(DateTime nowLocal, ISet<string> visibleCalendarIds)
        {
            lock (_sync)
            {
                return _events
                    .Where(ev => !ev.IsAllDay && ev.StartLocal.Date == nowLocal.Date && ev.EndLocal > nowLocal && ev.CalendarIds.Any(id => visibleCalendarIds.Contains(id)))
                    .OrderBy(ev => ev.StartLocal)
                    .FirstOrDefault();
            }
        }

        public async Task<ConnectedCalendar> ConnectOutlookPersonalAsync(CancellationToken ct = default)
        {
            string clientId = (_settings.OutlookClientId ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(clientId))
                throw new InvalidOperationException("Enter your Outlook.com App Client ID in Settings → OAuth Setup first.");

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token, ct);
            var token = await _oauth.AuthenticatePkceAsync(
                OutlookCalendarClient.AuthEndpoint,
                OutlookCalendarClient.TokenEndpoint,
                clientId,
                clientSecret: null,
                OutlookCalendarClient.Scopes,
                linked.Token,
                loopbackHost: "localhost",
                includeGoogleOfflineParams: false);

            string email = await _outlook.GetAccountEmailAsync(token.AccessToken, linked.Token);
            string id = "outlook-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            if (!_vault.Set(id, token))
                throw new InvalidOperationException("Failed to encrypt and save Outlook OAuth token.");

            var cal = new ConnectedCalendar
            {
                Id = id,
                Provider = CalendarProvider.Outlook,
                AccountEmail = email,
                RemoteCalendarId = "primary",
                Alias = BuildUniqueAlias("Outlook"),
                ColorHex = NextUnusedColor("#60CDFF"),
                Visible = true,
                DefaultTarget = !_settings.Calendars.Any(c => c.Provider != CalendarProvider.Local)
            };

            RemoveUnusedPlaceholderLocalCalendar();
            _settings.Calendars.Add(cal);
            SettingsManager.Save(_settings);
            await SyncAllAsync(linked.Token);
            return cal;
        }

        public async Task<ConnectedCalendar> ConnectGoogleAsync(CancellationToken ct = default)
        {
            string clientId = (_settings.GoogleClientId ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(clientId))
                throw new InvalidOperationException("Enter your Google OAuth Client ID in Settings → OAuth Setup first.");

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token, ct);
            string googleSecret = GetGoogleClientSecret();
            var token = await _oauth.AuthenticatePkceAsync(
                GoogleCalendarClient.AuthEndpoint,
                GoogleCalendarClient.TokenEndpoint,
                clientId,
                string.IsNullOrWhiteSpace(googleSecret) ? null : googleSecret,
                GoogleCalendarClient.Scopes,
                linked.Token,
                loopbackHost: "127.0.0.1",
                includeGoogleOfflineParams: true);

            string email = await _google.GetPrimaryEmailAsync(token.AccessToken, linked.Token);
            string id = "google-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            if (!_vault.Set(id, token))
                throw new InvalidOperationException("Failed to encrypt and save Google OAuth token.");

            var cal = new ConnectedCalendar
            {
                Id = id,
                Provider = CalendarProvider.Google,
                AccountEmail = email,
                RemoteCalendarId = "primary",
                Alias = BuildUniqueAlias("Google"),
                ColorHex = NextUnusedColor("#6EE7B7"),
                Visible = true,
                DefaultTarget = !_settings.Calendars.Any(c => c.Provider != CalendarProvider.Local)
            };

            RemoveUnusedPlaceholderLocalCalendar();
            _settings.Calendars.Add(cal);
            SettingsManager.Save(_settings);
            await SyncAllAsync(linked.Token);
            return cal;
        }

        public void DisconnectCalendar(string calendarId)
        {
            _vault.Remove(calendarId);
            _settings.Calendars.RemoveAll(c => string.Equals(c.Id, calendarId, StringComparison.OrdinalIgnoreCase));
            if (_settings.Calendars.Count == 0)
            {
                _settings.Calendars.Add(new ConnectedCalendar
                {
                    Id = "local-primary",
                    Provider = CalendarProvider.Local,
                    AccountEmail = "Local (Offline)",
                    RemoteCalendarId = "local",
                    Alias = "Local",
                    ColorHex = "#60CDFF",
                    Visible = true,
                    DefaultTarget = true
                });
            }
            if (!_settings.Calendars.Any(c => c.DefaultTarget))
                _settings.Calendars[0].DefaultTarget = true;

            lock (_sync)
            {
                foreach (var ev in _events)
                {
                    ev.CalendarIds.RemoveAll(id => string.Equals(id, calendarId, StringComparison.OrdinalIgnoreCase));
                    ev.RemoteEventIds.Remove(calendarId);
                }
                _events.RemoveAll(ev => ev.CalendarIds.Count == 0);
            }
            SettingsManager.Save(_settings);
            SaveCache();
            EventsChanged?.Invoke();
        }

        public async Task<CalendarEvent> CreateEventAsync(ParsedScheduleDraft draft)
        {
            DateTime startLocal = draft.IsAllDay
                ? draft.TargetDate.Date
                : draft.TargetDate.Date.AddMinutes(draft.StartMinutes ?? 9 * 60);
            DateTime endLocal = draft.IsAllDay
                ? draft.TargetDate.Date.AddDays(1)
                : startLocal.AddMinutes(draft.DurationMinutes);

            var ev = new CalendarEvent
            {
                Id = Guid.NewGuid().ToString("N"),
                Title = draft.Title,
                StartLocal = startLocal,
                EndLocal = endLocal,
                IsAllDay = draft.IsAllDay,
                CalendarIds = draft.TargetCalendarIds.Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            };

            // Optimistic local insert for instant UI response
            lock (_sync) { _events.Add(ev); }
            SaveCache();
            EventsChanged?.Invoke();

            // Parallel cloud creation across all selected cloud calendars
            List<string> targetIds;
            lock (_sync) { targetIds = ev.CalendarIds.ToList(); }
            var calSnapshot = _settings.Calendars.ToList();

            var tasks = new List<Task>();
            foreach (string cid in targetIds)
            {
                var cal = calSnapshot.FirstOrDefault(c => string.Equals(c.Id, cid, StringComparison.OrdinalIgnoreCase));
                if (cal == null || cal.Provider == CalendarProvider.Local) continue;

                tasks.Add(Task.Run(async () =>
                {
                    try
                    {
                        string? access = await GetValidAccessTokenAsync(cal, _lifetimeCts.Token);
                        if (string.IsNullOrEmpty(access)) return;

                        string remoteId = cal.Provider == CalendarProvider.Outlook
                            ? await _outlook.CreateEventAsync(access, ev, _lifetimeCts.Token)
                            : await _google.CreateEventAsync(access, cal.RemoteCalendarId, ev, _lifetimeCts.Token);

                        if (!string.IsNullOrEmpty(remoteId))
                        {
                            lock (_sync) { ev.RemoteEventIds[cal.Id] = remoteId; }
                        }
                    }
                    catch
                    {
                        SyncStatusChanged?.Invoke($"Cloud save failed for {cal.Alias} (kept locally)");
                    }
                }));
            }

            if (tasks.Count > 0)
            {
                await Task.WhenAll(tasks);
                SaveCache();
            }
            return ev;
        }

        public async Task RestoreEventAsync(CalendarEvent ev)
        {
            List<string> targetIds;
            lock (_sync)
            {
                if (!_events.Any(x => x.Id == ev.Id))
                    _events.Add(ev);
                targetIds = ev.CalendarIds.ToList();
            }
            SaveCache();
            EventsChanged?.Invoke();

            var calSnapshot = _settings.Calendars.ToList();
            // Re-post to cloud providers if needed
            foreach (string cid in targetIds)
            {
                var cal = calSnapshot.FirstOrDefault(c => string.Equals(c.Id, cid, StringComparison.OrdinalIgnoreCase));
                if (cal == null || cal.Provider == CalendarProvider.Local) continue;
                try
                {
                    string? access = await GetValidAccessTokenAsync(cal, _lifetimeCts.Token);
                    if (string.IsNullOrEmpty(access)) continue;
                    string remoteId = cal.Provider == CalendarProvider.Outlook
                        ? await _outlook.CreateEventAsync(access, ev, _lifetimeCts.Token)
                        : await _google.CreateEventAsync(access, cal.RemoteCalendarId, ev, _lifetimeCts.Token);
                    if (!string.IsNullOrEmpty(remoteId))
                        lock (_sync) { ev.RemoteEventIds[cal.Id] = remoteId; }
                }
                catch { }
            }
            SaveCache();
        }

        public async Task DeleteEventAsync(CalendarEvent ev)
        {
            List<KeyValuePair<string, string>> remoteRefs;
            lock (_sync)
            {
                remoteRefs = ev.RemoteEventIds.ToList();
                _events.RemoveAll(x => string.Equals(x.Id, ev.Id, StringComparison.OrdinalIgnoreCase));
            }
            SaveCache();
            EventsChanged?.Invoke();

            var calSnapshot = _settings.Calendars.ToList();
            var tasks = new List<Task>();
            foreach (var kv in remoteRefs)
            {
                var cal = calSnapshot.FirstOrDefault(c => string.Equals(c.Id, kv.Key, StringComparison.OrdinalIgnoreCase));
                if (cal == null || cal.Provider == CalendarProvider.Local) continue;
                string remoteId = kv.Value;
                tasks.Add(Task.Run(async () =>
                {
                    try
                    {
                        string? access = await GetValidAccessTokenAsync(cal, _lifetimeCts.Token);
                        if (string.IsNullOrEmpty(access)) return;
                        if (cal.Provider == CalendarProvider.Outlook)
                            await _outlook.DeleteEventAsync(access, remoteId, _lifetimeCts.Token);
                        else
                            await _google.DeleteEventAsync(access, cal.RemoteCalendarId, remoteId, _lifetimeCts.Token);
                    }
                    catch { }
                }));
            }
            if (tasks.Count > 0) await Task.WhenAll(tasks);
        }

        public async Task SyncAllAsync(CancellationToken ct = default)
        {
            if (_disposed) return;
            if (Interlocked.CompareExchange(ref _isSyncingFlag, 1, 0) != 0) return;

            try
            {
                var allCalsSnapshot = _settings.Calendars.ToList();
                var cloudCals = allCalsSnapshot.Where(c => c.Provider != CalendarProvider.Local).ToList();
                if (cloudCals.Count == 0)
                {
                    _lastSyncedUtc = DateTime.UtcNow;
                    SyncStatusChanged?.Invoke("Local");
                    return;
                }

                SyncStatusChanged?.Invoke("Syncing…");
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token, ct);
                DateTime startUtc = DateTime.UtcNow.AddDays(-45);
                DateTime endUtc = DateTime.UtcNow.AddDays(95);

                var fetchedAll = new List<CalendarEvent>();
                var succeededCloudIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                bool anyTransientError = false;
                bool anyAuthChanged = false;

                foreach (var cal in cloudCals)
                {
                    bool prevReconnect = cal.NeedsReconnect;
                    try
                    {
                        string? access = await GetValidAccessTokenAsync(cal, linked.Token);
                        if (string.IsNullOrEmpty(access))
                        {
                            cal.NeedsReconnect = true;
                            if (cal.NeedsReconnect != prevReconnect) anyAuthChanged = true;
                            continue;
                        }

                        var list = cal.Provider == CalendarProvider.Outlook
                            ? await _outlook.FetchEventsAsync(access, cal.Id, startUtc, endUtc, linked.Token)
                            : await _google.FetchEventsAsync(access, cal.Id, cal.RemoteCalendarId, startUtc, endUtc, linked.Token);

                        cal.NeedsReconnect = false;
                        if (cal.NeedsReconnect != prevReconnect) anyAuthChanged = true;
                        succeededCloudIds.Add(cal.Id);
                        fetchedAll.AddRange(list);
                    }
                    catch (OAuthAuthException)
                    {
                        cal.NeedsReconnect = true;
                        if (cal.NeedsReconnect != prevReconnect) anyAuthChanged = true;
                    }
                    catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Unauthorized)
                    {
                        cal.NeedsReconnect = true;
                        if (cal.NeedsReconnect != prevReconnect) anyAuthChanged = true;
                    }
                    catch (OperationCanceledException) when (_disposed || ct.IsCancellationRequested)
                    {
                        return;
                    }
                    catch
                    {
                        // Transient network / 5xx error: keep cached events & do NOT falsely flag NeedsReconnect
                        anyTransientError = true;
                    }
                }

                if (anyAuthChanged)
                    SettingsManager.Save(_settings);

                var localOnlyIds = new HashSet<string>(
                    allCalsSnapshot.Where(c => c.Provider == CalendarProvider.Local).Select(c => c.Id),
                    StringComparer.OrdinalIgnoreCase);

                lock (_sync)
                {
                    _events = MergeSyncedEvents(_events, fetchedAll, localOnlyIds, succeededCloudIds);
                }

                _lastSyncedUtc = DateTime.UtcNow;
                SaveCache();
                EventsChanged?.Invoke();
                SyncStatusChanged?.Invoke(anyTransientError ? "Offline (cached)" : "Synced");
            }
            finally
            {
                Interlocked.Exchange(ref _isSyncingFlag, 0);
            }
        }

        /// <summary>
        /// Merges freshly fetched cloud events with existing local cache while preserving:
        /// 1) purely local events,
        /// 2) locally created cloud events that failed to upload yet (missing RemoteEventIds entry),
        /// 3) cached events for cloud calendars whose fetch did not succeed this cycle.
        /// </summary>
        public static List<CalendarEvent> MergeSyncedEvents(
            IEnumerable<CalendarEvent> existingEvents,
            IEnumerable<CalendarEvent> fetchedCloudEvents,
            ISet<string> localCalendarIds,
            ISet<string> succeededCloudCalendarIds)
        {
            var preserved = new List<CalendarEvent>();
            foreach (var ev in existingEvents)
            {
                var keepCalIds = new List<string>();
                foreach (string cid in ev.CalendarIds)
                {
                    bool isLocal = localCalendarIds.Contains(cid);
                    bool cloudSucceeded = succeededCloudCalendarIds.Contains(cid);
                    bool isPendingUpload = !isLocal && !ev.RemoteEventIds.ContainsKey(cid);

                    if (isLocal || !cloudSucceeded || isPendingUpload)
                        keepCalIds.Add(cid);
                }

                if (keepCalIds.Count > 0)
                {
                    var keepRemote = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var kv in ev.RemoteEventIds)
                    {
                        if (keepCalIds.Contains(kv.Key, StringComparer.OrdinalIgnoreCase))
                            keepRemote[kv.Key] = kv.Value;
                    }
                    preserved.Add(new CalendarEvent
                    {
                        Id = ev.Id,
                        Title = ev.Title,
                        StartLocal = ev.StartLocal,
                        EndLocal = ev.EndLocal,
                        IsAllDay = ev.IsAllDay,
                        CalendarIds = keepCalIds,
                        RemoteEventIds = keepRemote
                    });
                }
            }

            return DeduplicateEvents(preserved.Concat(fetchedCloudEvents));
        }

        /// <summary>
        /// Deduplicates events posted to multiple calendars (matching Title + StartLocal + IsAllDay)
        /// into one clean CalendarEvent carrying multiple CalendarIds and RemoteEventIds.
        /// </summary>
        public static List<CalendarEvent> DeduplicateEvents(IEnumerable<CalendarEvent> source)
        {
            var bySig = new Dictionary<string, CalendarEvent>(StringComparer.OrdinalIgnoreCase);
            var list = new List<CalendarEvent>();

            foreach (var ev in source)
            {
                string sig = $"{ev.Title.Trim()}|{ev.StartLocal:yyyyMMddHHmm}|{ev.IsAllDay}";
                if (bySig.TryGetValue(sig, out var existing))
                {
                    foreach (string cid in ev.CalendarIds)
                    {
                        if (!existing.CalendarIds.Contains(cid, StringComparer.OrdinalIgnoreCase))
                            existing.CalendarIds.Add(cid);
                    }
                    foreach (var kv in ev.RemoteEventIds)
                        existing.RemoteEventIds[kv.Key] = kv.Value;
                }
                else
                {
                    var clone = new CalendarEvent
                    {
                        Id = ev.Id,
                        Title = ev.Title,
                        StartLocal = ev.StartLocal,
                        EndLocal = ev.EndLocal,
                        IsAllDay = ev.IsAllDay,
                        CalendarIds = ev.CalendarIds.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                        RemoteEventIds = new Dictionary<string, string>(ev.RemoteEventIds, StringComparer.OrdinalIgnoreCase)
                    };
                    bySig[sig] = clone;
                    list.Add(clone);
                }
            }
            return list;
        }

        private async Task<string?> GetValidAccessTokenAsync(ConnectedCalendar cal, CancellationToken ct)
        {
            var tok = _vault.Get(cal.Id);
            if (tok == null) return null;
            if (!string.IsNullOrEmpty(tok.AccessToken) && tok.ExpiresAtUtc > DateTime.UtcNow.AddMinutes(5))
                return tok.AccessToken;
            if (string.IsNullOrEmpty(tok.RefreshToken)) return null;

            var gate = _tokenLocks.GetOrAdd(cal.Id, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(ct);
            try
            {
                // Re-check after acquiring per-calendar lock in case another task already refreshed
                tok = _vault.Get(cal.Id);
                if (tok == null) return null;
                if (!string.IsNullOrEmpty(tok.AccessToken) && tok.ExpiresAtUtc > DateTime.UtcNow.AddMinutes(5))
                    return tok.AccessToken;
                if (string.IsNullOrEmpty(tok.RefreshToken)) return null;

                string tokenUrl = cal.Provider == CalendarProvider.Outlook ? OutlookCalendarClient.TokenEndpoint : GoogleCalendarClient.TokenEndpoint;
                string clientId = cal.Provider == CalendarProvider.Outlook ? _settings.OutlookClientId.Trim() : _settings.GoogleClientId.Trim();
                string googleSecret = cal.Provider == CalendarProvider.Google ? GetGoogleClientSecret() : string.Empty;
                string? secret = !string.IsNullOrWhiteSpace(googleSecret) ? googleSecret : null;
                string? scope = cal.Provider == CalendarProvider.Outlook ? OutlookCalendarClient.Scopes : null;

                if (string.IsNullOrWhiteSpace(clientId)) return null;
                var refreshed = await _oauth.RefreshTokenAsync(tokenUrl, clientId, secret, tok.RefreshToken, scope, ct);
                _vault.Set(cal.Id, refreshed);
                return refreshed.AccessToken;
            }
            finally
            {
                gate.Release();
            }
        }

        private void RemoveUnusedPlaceholderLocalCalendar()
        {
            var local = _settings.Calendars.FirstOrDefault(c => c.Provider == CalendarProvider.Local && c.Id == "local-primary");
            if (local == null) return;
            lock (_sync)
            {
                bool hasLocalEvents = _events.Any(e => e.CalendarIds.Contains(local.Id, StringComparer.OrdinalIgnoreCase));
                if (!hasLocalEvents) _settings.Calendars.Remove(local);
            }
        }

        private string BuildUniqueAlias(string baseAlias)
        {
            if (!_settings.Calendars.Any(c => string.Equals(c.Alias, baseAlias, StringComparison.OrdinalIgnoreCase)))
                return baseAlias;
            for (int i = 2; i < 20; i++)
            {
                string candidate = $"{baseAlias} {i}";
                if (!_settings.Calendars.Any(c => string.Equals(c.Alias, candidate, StringComparison.OrdinalIgnoreCase)))
                    return candidate;
            }
            return baseAlias;
        }

        private string NextUnusedColor(string preferred)
        {
            if (!_settings.Calendars.Any(c => string.Equals(c.ColorHex, preferred, StringComparison.OrdinalIgnoreCase)))
                return preferred;
            foreach (string hex in ThemePalette.CalendarColorCycle)
            {
                if (!_settings.Calendars.Any(c => string.Equals(c.ColorHex, hex, StringComparison.OrdinalIgnoreCase)))
                    return hex;
            }
            return preferred;
        }

        private static bool EventOccursOnDate(CalendarEvent ev, DateTime date)
        {
            if (ev.IsAllDay)
                return date >= ev.StartLocal.Date && date < ev.EndLocal.Date;
            return ev.StartLocal.Date == date || (ev.StartLocal.Date < date && ev.EndLocal > date);
        }

        private void LoadCache()
        {
            try
            {
                string path = SettingsManager.ActiveCachePath;
                if (!File.Exists(path)) return;
                var data = JsonSerializer.Deserialize<CachedCalendarData>(File.ReadAllText(path), SettingsManager.JsonOptions);
                if (data == null) return;
                lock (_sync)
                {
                    _events = data.Events ?? new List<CalendarEvent>();
                    _lastSyncedUtc = data.LastSyncedUtc;
                }
            }
            catch { }
        }

        private void SaveCache()
        {
            try
            {
                CachedCalendarData snap;
                lock (_sync)
                {
                    snap = new CachedCalendarData
                    {
                        LastSyncedUtc = _lastSyncedUtc,
                        Events = _events.Select(ev => new CalendarEvent
                        {
                            Id = ev.Id,
                            Title = ev.Title,
                            StartLocal = ev.StartLocal,
                            EndLocal = ev.EndLocal,
                            IsAllDay = ev.IsAllDay,
                            CalendarIds = ev.CalendarIds.ToList(),
                            RemoteEventIds = new Dictionary<string, string>(ev.RemoteEventIds, StringComparer.OrdinalIgnoreCase)
                        }).ToList()
                    };
                }
                SettingsManager.WriteAtomicText(
                    SettingsManager.ActiveCachePath,
                    JsonSerializer.Serialize(snap, SettingsManager.JsonOptions));
            }
            catch { }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _lifetimeCts.Cancel(); } catch { }
            _lifetimeCts.Dispose();
            _http.Dispose();
            foreach (var gate in _tokenLocks.Values)
            {
                try { gate.Dispose(); } catch { }
            }
            _tokenLocks.Clear();
        }
    }
}
