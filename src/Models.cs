using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace CalQuick
{
    public enum CalendarProvider
    {
        Local,
        Outlook,
        Google,
        Holidays,
        IcsUrl,
        IcsFile
    }

    public sealed class ConnectedCalendar
    {
        public string Id { get; set; } = string.Empty;
        public CalendarProvider Provider { get; set; } = CalendarProvider.Local;
        public string AccountEmail { get; set; } = string.Empty;
        public string RemoteCalendarId { get; set; } = "primary";
        public string SourceUrl { get; set; } = string.Empty;
        public string LocalIcsPath { get; set; } = string.Empty;
        public string Alias { get; set; } = "Local";
        public string ColorHex { get; set; } = "#60CDFF";
        public bool Visible { get; set; } = true;
        public bool DefaultTarget { get; set; } = false;
        public bool IsReadOnly { get; set; } = false;
        public bool NeedsReconnect { get; set; } = false;
        public DateTime? LastSyncedUtc { get; set; } = null;
    }

    public sealed class CalendarEvent
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Title { get; set; } = string.Empty;
        public DateTime StartLocal { get; set; }
        public DateTime EndLocal { get; set; }
        public bool IsAllDay { get; set; }
        public List<string> CalendarIds { get; set; } = new List<string>();
        public Dictionary<string, string> RemoteEventIds { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public int DurationMinutes => IsAllDay
            ? 0
            : Math.Max(5, (int)Math.Round((EndLocal - StartLocal).TotalMinutes));
    }

    public sealed class ParsedScheduleDraft
    {
        public string Title { get; init; } = "New Schedule";
        public DateTime TargetDate { get; init; }
        public int? StartMinutes { get; init; } // null when IsAllDay
        public int DurationMinutes { get; init; } = 30; // 0 when IsAllDay
        public bool IsAllDay => DurationMinutes == 0;
        public int AllDayDays { get; init; } = 1; // "Jan 5-7" is one all-day event over 3 days
        public bool IsGuessedTime { get; init; }
        public List<string> TargetCalendarIds { get; init; } = new List<string>();
    }

    /// <summary>
    /// An event deleted in CalQuick but not yet at Google or Outlook: either Undo is still possible,
    /// or the provider could not be reached and the delete is tried again at the next sync.
    /// </summary>
    public sealed class PendingDelete
    {
        public CalendarEvent Event { get; set; } = new CalendarEvent();
        public DateTime DeletedUtc { get; set; }
    }

    public enum SyncState { Synced, Offline, SignInNeeded, Busy }

    public sealed record SyncResult(SyncState State, IReadOnlyList<string> Calendars)
    {
        public SyncResult(SyncState state) : this(state, Array.Empty<string>()) { }
    }

    public sealed class CachedCalendarData
    {
        public DateTime? LastSyncedUtc { get; set; }
        public List<CalendarEvent> Events { get; set; } = new List<CalendarEvent>();
        public List<PendingDelete> PendingDeletes { get; set; } = new List<PendingDelete>();
        public int IcsVersion { get; set; } // raised when .ics files must be read again after an update
    }

    public sealed class WidgetSettings
    {
        public double? Left { get; set; }
        public double? Top { get; set; }
        public int LeftPx { get; set; }
        public int TopPx { get; set; }
        public bool HasPixelPosition { get; set; }
        public bool HasPosition { get; set; }

        public double WidthDip { get; set; } = 380.0;
        public double? CustomHeightDip { get; set; } = null;
        public double DrawerWidthDip { get; set; } = 276.0;
        public bool DrawerOpen { get; set; } = false;

        public bool AlwaysOnTop { get; set; } = true;
        public bool StartMinimized { get; set; } = false;
        public bool LastWindowVisible { get; set; } = true;
        public bool StartWeekOnMonday { get; set; } = true;
        public bool UpcomingAlertEnabled { get; set; } = true;
        public int UpcomingAlertMinutes { get; set; } = 15;
        public string DefaultNoTimeMode { get; set; } = "NextHalfHour"; // "NextHalfHour" or "AllDay"
        public bool HotkeysEnabled { get; set; } = true;
        public string ThemePreference { get; set; } = "Auto";

        // Optional OAuth Desktop Client IDs (user-configurable in Settings -> OAuth Setup)
        public string OutlookClientId { get; set; } = string.Empty;
        public string GoogleClientId { get; set; } = string.Empty;
        // Legacy plaintext field: migrated into DPAPI TokenVault on startup and omitted when null.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? GoogleClientSecret { get; set; } = null;

        public Dictionary<string, int> MonitorScalePercent { get; set; } =
            new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        public List<ConnectedCalendar> Calendars { get; set; } = new List<ConnectedCalendar>();
    }
}
