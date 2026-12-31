using System;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapDeck.Contracts;

namespace CalQuick
{
    public sealed class CalQuickSnapModule : ISnapWidgetModule
    {
        private MainWindow? _hostWindow;
        private ISnapHostContext? _host;
        private bool _disposed;

        public int ContractApiVersion => SnapContractVersion.Current;
        public string Id => "calquick";
        public string DisplayName => "CalQuick";
        public string Version => "1.13.0";
        public string DefaultHotkey => "Ctrl+Alt+K";
        public string AccentColorHex => "#A78BFA";
        public bool SupportsSideDrawer => true;

        public event Action<WidgetBadgeState>? BadgeChanged;

        public ImageSource? GetIcon()
        {
            try
            {
                using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("CalQuick.assets.calquick.png");
                if (stream == null) return null;
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = stream;
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
            catch
            {
                return null;
            }
        }

        public void Initialize(ISnapHostContext host)
        {
            _host = host;
            SettingsManager.OverrideDataDir = host.ActiveDataDir;
            _hostWindow = new MainWindow(isEmbeddedHost: true);
            _hostWindow.EmbeddedBadgeChanged += (severity, pill, tooltip, hasAlert) =>
            {
                var mapped = severity switch
                {
                    1 => WidgetBadgeSeverity.Active,
                    2 => WidgetBadgeSeverity.Warning,
                    3 => WidgetBadgeSeverity.Error,
                    _ => WidgetBadgeSeverity.None
                };
                BadgeChanged?.Invoke(new WidgetBadgeState
                {
                    Severity = mapped,
                    PillText = pill,
                    Tooltip = tooltip,
                    HasAlert = hasAlert
                });
            };
            _hostWindow.EmbeddedCloseSettingsRequested += () => host.RequestSettingsToggle();
            _hostWindow.EmbeddedSideDrawerToggleRequested += () => host.RequestSideDrawerToggle();
            _hostWindow.EmbeddedToastRequested += (msg, lbl, cb, ms) => host.ShowToast(msg, lbl, cb, ms);
            _hostWindow.ApplyEmbeddedTheme(host.IsLightTheme);
        }

        public FrameworkElement CreateMainView()
        {
            if (_hostWindow == null) throw new InvalidOperationException("Module not initialized.");
            return _hostWindow.DetachEmbeddedMainView();
        }

        public FrameworkElement? CreateSideDrawer() => _hostWindow?.DetachEmbeddedSideDrawerView();

        public FrameworkElement? CreateSettingsView() => _hostWindow?.DetachEmbeddedSettingsView();

        public void ApplyTheme(bool isLight) => _hostWindow?.ApplyEmbeddedTheme(isLight);

        public void SetCompactMode(bool isCompact) => _hostWindow?.SetEmbeddedCompactMode(isCompact);

        public void OnHeaderPillClicked() => _host?.RequestSideDrawerToggle();

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _hostWindow?.DisposeEmbeddedHost();
            _hostWindow = null;
        }
    }
}
