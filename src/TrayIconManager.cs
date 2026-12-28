using System;
using System.Collections.Generic;
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;

namespace CalQuick
{
    public sealed class TrayIconManager : IDisposable
    {
        private readonly NotifyIcon _notifyIcon;
        private readonly Icon _iconNormal;
        private readonly Icon _iconAlert;
        private readonly ContextMenuStrip _menu;
        private readonly Font _boldFont;
        private bool _alertActive;
        private bool _disposed;

        public event Action? ToggleShowRequested;
        public event Action? QuickAddRequested;
        public event Action? SyncNowRequested;
        public event Action? ToggleTopmostRequested;
        public event Action? ToggleStartupRequested;
        public event Action? ToggleStartMinimizedRequested;
        public event Action? ResetPositionAndSizeRequested;
        public event Action? ExitRequested;

        public Func<string>? GetNextEventSummary;
        public Func<bool>? GetTopmostState;
        public Func<bool>? GetStartupState;
        public Func<bool>? GetStartMinimizedState;

        public TrayIconManager()
        {
            _iconNormal = LoadEmbeddedIcon("CalQuick.assets.calquick.ico");
            _iconAlert = LoadEmbeddedIcon("CalQuick.assets.calquick-alert.ico");
            _menu = new ContextMenuStrip();
            _boldFont = new Font(_menu.Font, FontStyle.Bold);
            _menu.Opening += (_, _) => RebuildMenu();

            _notifyIcon = new NotifyIcon
            {
                Icon = _iconNormal,
                Text = "CalQuick",
                ContextMenuStrip = _menu,
                Visible = true
            };

            _notifyIcon.MouseClick += (_, e) =>
            {
                if (e.Button == MouseButtons.Left)
                    ToggleShowRequested?.Invoke();
            };
        }

        public void SetUpcomingAlert(string? summary)
        {
            if (_disposed) return;
            bool hasAlert = !string.IsNullOrWhiteSpace(summary);
            if (_alertActive != hasAlert)
            {
                _alertActive = hasAlert;
                _notifyIcon.Icon = hasAlert ? _iconAlert : _iconNormal;
            }
            string tip = hasAlert ? $"CalQuick — {summary}" : "CalQuick";
            _notifyIcon.Text = tip.Length <= 63 ? tip : tip.Substring(0, 62) + "…";
        }

        private void RebuildMenu()
        {
            var oldItems = new List<ToolStripItem>(_menu.Items.Count);
            foreach (ToolStripItem item in _menu.Items) oldItems.Add(item);
            _menu.Items.Clear();
            foreach (var old in oldItems) old.Dispose();

            var showItem = new ToolStripMenuItem("Show / Hide CalQuick") { Font = _boldFont };
            showItem.Click += (_, _) => ToggleShowRequested?.Invoke();
            _menu.Items.Add(showItem);

            var quickAddItem = new ToolStripMenuItem("Quick Add Event…");
            quickAddItem.Click += (_, _) => QuickAddRequested?.Invoke();
            _menu.Items.Add(quickAddItem);

            _menu.Items.Add(new ToolStripSeparator());

            string nextText = GetNextEventSummary?.Invoke() ?? "No more events today";
            _menu.Items.Add(new ToolStripMenuItem(nextText) { Enabled = false });

            var syncItem = new ToolStripMenuItem("Sync Calendars Now");
            syncItem.Click += (_, _) => SyncNowRequested?.Invoke();
            _menu.Items.Add(syncItem);

            _menu.Items.Add(new ToolStripSeparator());

            var topItem = new ToolStripMenuItem("Always on Top") { Checked = GetTopmostState?.Invoke() == true };
            topItem.Click += (_, _) => ToggleTopmostRequested?.Invoke();
            _menu.Items.Add(topItem);

            var startItem = new ToolStripMenuItem("Start with Windows") { Checked = GetStartupState?.Invoke() == true };
            startItem.Click += (_, _) => ToggleStartupRequested?.Invoke();
            _menu.Items.Add(startItem);

            var startMinItem = new ToolStripMenuItem("Start Minimized") { Checked = GetStartMinimizedState?.Invoke() == true };
            startMinItem.Click += (_, _) => ToggleStartMinimizedRequested?.Invoke();
            _menu.Items.Add(startMinItem);

            var resetItem = new ToolStripMenuItem("Reset Position & Size");
            resetItem.Click += (_, _) => ResetPositionAndSizeRequested?.Invoke();
            _menu.Items.Add(resetItem);

            _menu.Items.Add(new ToolStripSeparator());

            var exitItem = new ToolStripMenuItem("Exit");
            exitItem.Click += (_, _) => ExitRequested?.Invoke();
            _menu.Items.Add(exitItem);
        }

        private static Icon LoadEmbeddedIcon(string resourceName)
        {
            try
            {
                using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName);
                if (stream != null)
                    return new Icon(stream, SystemInformation.SmallIconSize);
            }
            catch { }
            return (Icon)SystemIcons.Application.Clone();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _menu.Dispose();
            _boldFont.Dispose();
            _iconNormal.Dispose();
            _iconAlert.Dispose();
        }
    }
}
