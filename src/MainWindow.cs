using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using Path = System.Windows.Shapes.Path;

namespace CalQuick
{
    public sealed class MainWindow : Window
    {
        private const double ShadowMarginDip = 10.0;
        private const double DrawerGapDip = 8.0;

        private readonly WidgetSettings _settings;
        private readonly CalendarSyncService _sync;
        private readonly HotkeyManager _hotkeys;
        private readonly TrayIconManager? _tray;
        private readonly bool _isEmbeddedHost;
        private Grid? _embeddedMainHost;
        private ScrollViewer? _embeddedMainScroll;
        private Border? _embeddedSideHost;
        private Grid? _embeddedSettingsHost;

        public event Action<int, string?, string?, bool>? EmbeddedBadgeChanged;
        public event Action? EmbeddedCloseSettingsRequested;
        public event Action? EmbeddedSideDrawerToggleRequested;
        public event Action<string, string?, Action?, int>? EmbeddedToastRequested;

        private readonly DispatcherTimer _savePosTimer;
        private readonly DispatcherTimer _saveAliasTimer;
        private readonly DispatcherTimer _toastTimer;
        private readonly DispatcherTimer _alertTickTimer;
        private readonly DispatcherTimer _bgSyncTimer;

        private readonly ScaleTransform _uiScale = new ScaleTransform(1.0, 1.0);
        private string _activeMonitorKey = @"\\.\DISPLAY1";
        private int _currentScalePercent = 100;

        private IntPtr _hwnd;
        private HwndSource? _wndSource;
        private bool _isRestoringPosition;
        private bool _isMovingWindow;
        private bool _isResizing;
        private bool _aliasDirty;
        private DateTime _lastKnownToday = DateTime.Today;
        private DateTime _lastShownMonth;

        private bool _isLightTheme;
        private bool _settingsOpen;
        private bool _drawerOpen;
        private (DateTime Day, long At) _lastDayClick = (DateTime.MinValue, 0);
        private bool _drawerOnLeft = true;
        private bool _allowClose;
        private bool _backgroundServicesStarted;
        private string? _settingsModal; // null | "holidays" | "outlook" | "google" | "color:<calId>"
        private string _icsUrlDraft = string.Empty;
        private bool _isAddingRemoteFeed;

        [Flags]
        private enum ResizeEdge
        {
            None = 0,
            Left = 1,
            Right = 2,
            Top = 4,
            Bottom = 8,
            DrawerOuter = 16
        }

        private sealed class ResizeDragSession
        {
            public ResizeEdge Edges { get; init; }
            public POINT StartCursorPx { get; init; }
            public RECT StartRectPx { get; init; }
            public RECT WorkAreaPx { get; init; }
            public double StartWidthDip { get; init; }
            public double StartHeightDip { get; init; }
            public double StartDrawerWidthDip { get; init; }
            public double DpiScaleX { get; init; }
            public double DpiScaleY { get; init; }
            public double UiScale { get; init; }
        }

        private ResizeDragSession? _activeResize;
        private Path? _resizeGripVisual;

        // Calendar navigation state
        private int _displayYear;
        private int _displayMonth;
        private DateTime _selectedDate;

        // Scrolling by weeks: the first day shown, or null while a whole month is shown
        private DateTime? _scrollTop;
        private int _shownRows;
        private int _wheelRest;
        private double _dragRest, _dragTotal, _dragY;
        private int _dragFinger = -1;
        private long _boardMovedAt;

        // Style 1 Quick-Add state
        private int? _overrideStartMin;
        private int? _overrideDurMin;
        private List<string>? _overrideCalIds;
        private bool _timePickerOpen;
        private bool _calPickerOpen;

        // Undo state
        private (bool IsAdd, CalendarEvent Event)? _pendingUndo;

        // Root & shell elements
        private Grid _shellGrid = null!;
        private ColumnDefinition _colLeft = null!;
        private ColumnDefinition _colGap = null!;
        private ColumnDefinition _colRight = null!;

        private Border _monthCard = null!;
        private DropShadowEffect _monthShadow = null!;
        private Border _agendaDrawer = null!;
        private DropShadowEffect _drawerShadow = null!;
        private Thumb _drawerOuterThumb = null!;

        // Header elements
        private Grid _titleDragArea = null!;
        private Button _todayTileBtn = null!;
        private Border _todayTileHeaderBand = null!;
        private TextBlock _todayTileDow = null!;
        private TextBlock _todayTileDay = null!;
        private Ellipse _statusDot = null!;
        private TextBlock _monthTitleText = null!;
        private TextBlock _monthYearText = null!;
        private Button _alertPillBtn = null!;
        private TextBlock _alertPillText = null!;
        private Button _drawerBtn = null!;
        private Path _drawerBtnIcon = null!;
        private Button _pinBtn = null!;
        private Path _pinBtnIcon = null!;
        private Button _settingsBtn = null!;
        private Path _settingsBtnIcon = null!;

        // Main view & subview containers
        private ScrollViewer _mainScroll = null!;
        private Grid _mainViewGrid = null!;
        private Border _settingsView = null!;
        private Border _monthGridContainer = null!;
        private WrapPanel _monthCalendarsLegend = null!;
        private UniformGrid _daysGrid = null!;
        private UniformGrid _pickerGrid = null!;
        private NamedButton _monthTitleBtn = null!;
        private Button _prevBtn = null!;
        private Button _nextBtn = null!;
        private HeaderPicker _picker = HeaderPicker.None;
        private int _pickerYear;
        private int _pickerPageStart;
        private string? _lastFarMonthNote;

        // Quick-add bar & Style 1 floating card
        private Grid _quickAddRow = null!;
        private bool _embeddedCompactMode;
        private Border _quickInputBorder = null!;
        private TextBox _quickInputBox = null!;
        private TextBlock _quickPlaceholder = null!;
        private Button _quickClearBtn = null!;
        private Border _parsedCardBorder = null!;
        private Grid _parsedCardHost = null!;

        // Side Drawer elements
        private TextBlock _drawerDayTitle = null!;
        private TextBlock _drawerCountBadge = null!;
        private StackPanel _drawerEventsList = null!;
        private WrapPanel _drawerLegendPanel = null!;
        private Button _drawerSyncBtn = null!;
        private TextBlock _drawerSyncLabel = null!;

        // Settings dynamic elements
        private StackPanel _settingsCalendarsPanel = null!;
        private TextBlock _settingsCalCountText = null!;
        private Border _settingsOverlayScrim = null!;
        private Grid _settingsOverlayHost = null!;
        private TextBlock _settingsMonitorLabel = null!;
        private TextBlock _settingsScalePctText = null!;
        private TextBlock _themeStatusTag = null!;
        private readonly List<(int Pct, Button Btn, TextBlock Lbl)> _scalePresetButtons = new();
        private readonly List<(string Mode, Button Btn, TextBlock Lbl)> _themeButtons = new();
        private readonly List<(int Mins, Button Btn, TextBlock Lbl)> _alertLeadButtons = new();
        private StackPanel _alertLeadRow = null!;
        private Button _swAlert = null!, _swMonday = null!, _swStartup = null!, _swStartMin = null!, _swHotkeys = null!;

        // Toast overlay
        private Border _toastBorder = null!;
        private TextBlock _toastText = null!;
        private Button _toastUndoBtn = null!;

        private static readonly FontFamily UiFont = new FontFamily("Segoe UI Variable Text, Segoe UI");
        private static readonly Style KeyboardFocusStyle = CreateKeyboardFocusStyle();
        private static readonly int[] QuickStartSlots = { 9 * 60, 10 * 60, 11 * 60, 13 * 60, 14 * 60, 15 * 60, 16 * 60, 18 * 60 };

        // Crisp 24x24 vector icon paths (AudioRoute & CamTune sibling geometry; v1.6 smooth 8-tooth Fluent gear)
        private const string GeoPanel = "M3,4 H21 V20 H3 Z M9,4 V20";
        private const string GeoPin = "M12,17 L12,22 M9,10.8 C9,11.6 8.5,12.2 7.9,12.5 L6.1,13.4 C5.4,13.8 5,14.5 5,15.2 L5,16 L19,16 L19,15.2 C19,14.5 18.6,13.8 17.9,13.4 L16.1,12.5 C15.5,12.2 15,11.6 15,10.8 L15,6 L16,5 L16,4 L8,4 L8,5 L9,6 Z";
        private const string GeoGear = "M12,8.8 A3.2,3.2 0 1,0 12,15.2 A3.2,3.2 0 1,0 12,8.8 Z M19.4,15 a1.65,1.65 0 0,0 .33,1.82 l.06,.06 a2,2 0 1,1 -2.83,2.83 l-.06,-.06 a1.65,1.65 0 0,0 -1.82,-.33 a1.65,1.65 0 0,0 -1,1.51 V21 a2,2 0 1,1 -4,0 v-.09 A1.65,1.65 0 0,0 9,19.4 a1.65,1.65 0 0,0 -1.82,.33 l-.06,.06 a2,2 0 1,1 -2.83,-2.83 l.06,-.06 a1.65,1.65 0 0,0 .33,-1.82 a1.65,1.65 0 0,0 -1.51,-1 H3 a2,2 0 1,1 0,-4 h.09 A1.65,1.65 0 0,0 4.6,9 a1.65,1.65 0 0,0 -.33,-1.82 l-.06,-.06 a2,2 0 1,1 2.83,-2.83 l.06,.06 a1.65,1.65 0 0,0 1.82,.33 h.01 a1.65,1.65 0 0,0 1,-1.51 V3 a2,2 0 1,1 4,0 v.09 a1.65,1.65 0 0,0 1,1.51 h.01 a1.65,1.65 0 0,0 1.82,-.33 l.06,-.06 a2,2 0 1,1 2.83,2.83 l-.06,.06 a1.65,1.65 0 0,0 -.33,1.82 v.01 a1.65,1.65 0 0,0 1.51,1 H21 a2,2 0 1,1 0,4 h-.09 a1.65,1.65 0 0,0 -1.51,1 Z";
        private const string GeoMinimize = "M6,12 L18,12";
        private const string GeoChevLeft = "M15,6 L9,12 L15,18";
        private const string GeoChevRight = "M9,6 L15,12 L9,18";
        private const string GeoCal = "M3,5 H21 V21 H3 Z M16,2 V6 M8,2 V6 M3,10 H21";
        private const string GeoClock = "M12,3 A9,9 0 1,0 12,21 A9,9 0 1,0 12,3 Z M12,7 V12 L15,14";
        private const string GeoCheck = "M4,12.5 L9,17.5 L20,6.5";

        #region Win32 Multi-Monitor & Pixel Positioning Interop

        private const uint MonitorDefaultToNearest = 2;
        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoZOrder = 0x0004;
        private const uint SwpNoActivate = 0x0010;
        private const int WmEnterSizeMove = 0x0231;
        private const int WmExitSizeMove = 0x0232;

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct MONITORINFOEX
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string szDevice;
        }

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll")]
        private static extern uint GetDoubleClickTime();

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX lpmi);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        #endregion

        public MainWindow() : this(isEmbeddedHost: false) { }

        internal MainWindow(bool isEmbeddedHost)
        {
            _isEmbeddedHost = isEmbeddedHost;
            _settings = SettingsManager.Load();
            _sync = new CalendarSyncService(_settings);
            _hotkeys = new HotkeyManager();
            _tray = isEmbeddedHost ? null : new TrayIconManager();

            DateTime today = DateTime.Today;
            _displayYear = today.Year;
            _displayMonth = today.Month;
            _selectedDate = today;
            _drawerOpen = _settings.DrawerOpen;

            _savePosTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            _savePosTimer.Tick += (_, _) => { _savePosTimer.Stop(); SavePhysicalPosition(); };

            _saveAliasTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _saveAliasTimer.Tick += (_, _) => { _saveAliasTimer.Stop(); FlushPendingAliasSave(); };

            _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2300) };
            _toastTimer.Tick += (_, _) =>
            {
                _toastTimer.Stop();
                _pendingUndo = null;
                if (_toastBorder != null)
                {
                    _toastBorder.Visibility = Visibility.Collapsed;
                    _toastBorder.IsHitTestVisible = false;
                }
            };

            _alertTickTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
            _alertTickTimer.Tick += (_, _) => OnPeriodicClockTick();

            _bgSyncTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(5) };
            _bgSyncTimer.Tick += (_, _) => _ = _sync.SyncAllAsync();

            ConfigureWindow();
            ApplyThemeResources();
            ApplyScrollBarResources();
            BuildUi();
            ApplyThemeVisuals();
            WireEvents();

            RebuildMonthGrid();
            RebuildDrawerContent();
            UpdateUpcomingAlertUi();
        }

        private void ConfigureWindow()
        {
            Title = "CalQuick";
            WindowStartupLocation = WindowStartupLocation.Manual;
            SizeToContent = SizeToContent.WidthAndHeight;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = _settings.AlwaysOnTop;
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;
            Icon = LoadEmbeddedWindowIcon();
        }

        private static ImageSource? LoadEmbeddedPngImage(string resourceName)
        {
            try
            {
                using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName);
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

        private static ImageSource? LoadEmbeddedWindowIcon()
        {
            try
            {
                using var stream = Assembly.GetExecutingAssembly()
                    .GetManifestResourceStream("CalQuick.assets.calquick.ico");
                if (stream == null) return null;
                var frame = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                frame.Freeze();
                return frame;
            }
            catch
            {
                return null;
            }
        }

        private void ApplyThemeResources()
        {
            _isLightTheme = ThemePalette.ResolveIsLight(_settings.ThemePreference);
            ThemePalette.ApplyToResources(Resources, _isLightTheme);
        }

        private void ApplyThemeVisuals()
        {
            var palette = _isLightTheme ? ThemePalette.Light : ThemePalette.Dark;
            if (_monthShadow != null) _monthShadow.Opacity = palette.ShadowOpacity;
            if (_drawerShadow != null) _drawerShadow.Opacity = palette.ShadowOpacity;
            UpdateTodayHeroHeader();
            UpdateHeaderButtonStates();
            UpdateThemeButtonsUi();
            UpdateScaleUi();
            RebuildParsedStrip();
        }

        #region UI Construction

        private void BuildUi()
        {
            var rootHost = new Grid
            {
                LayoutTransform = _uiScale,
                Margin = new Thickness(ShadowMarginDip)
            };

            _shellGrid = new Grid();
            _colLeft = new ColumnDefinition { Width = GridLength.Auto };
            _colGap = new ColumnDefinition { Width = new GridLength(0) };
            _colRight = new ColumnDefinition { Width = GridLength.Auto };
            _shellGrid.ColumnDefinitions.Add(_colLeft);
            _shellGrid.ColumnDefinitions.Add(_colGap);
            _shellGrid.ColumnDefinitions.Add(_colRight);

            _monthCard = BuildMonthCard();
            _agendaDrawer = BuildAgendaDrawer();
            _agendaDrawer.SetBinding(HeightProperty, new Binding(nameof(ActualHeight))
            {
                Source = _monthCard,
                Mode = BindingMode.OneWay
            });

            _shellGrid.Children.Add(_agendaDrawer);
            _shellGrid.Children.Add(_monthCard);
            ApplyDrawerPlacement(animateShift: false);

            rootHost.Children.Add(_shellGrid);
            Content = rootHost;
        }

        private Border BuildMonthCard()
        {
            _monthShadow = new DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 20,
                ShadowDepth = 5,
                Direction = 270,
                Opacity = 0.58
            };

            var card = new Border
            {
                Width = _settings.WidthDip,
                Height = _settings.CustomHeightDip ?? double.NaN,
                CornerRadius = new CornerRadius(14),
                BorderThickness = new Thickness(1),
                Effect = _monthShadow,
                SnapsToDevicePixels = true
            };
            BindRes(card, Border.BackgroundProperty, "BrushCardBg");
            BindRes(card, Border.BorderBrushProperty, "BrushCardBorder");

            var overlayRoot = new Grid();

            var layoutGrid = new Grid { Margin = new Thickness(12, 10, 12, 12) };
            layoutGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            layoutGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            // 1. Header bar
            var header = BuildHeaderBar();
            Grid.SetRow(header, 0);
            layoutGrid.Children.Add(header);

            // 2. Scrollable Body (Main Month View OR Locked-Height Settings View)
            _mainScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                PanningMode = PanningMode.VerticalOnly
            };

            var bodyHost = new Grid();
            _mainViewGrid = BuildMainMonthView();
            _settingsView = BuildSettingsView();
            _settingsView.Visibility = Visibility.Collapsed;

            bodyHost.Children.Add(_mainViewGrid);
            bodyHost.Children.Add(_settingsView);
            _mainScroll.Content = bodyHost;

            Grid.SetRow(_mainScroll, 1);
            layoutGrid.Children.Add(_mainScroll);
            overlayRoot.Children.Add(layoutGrid);

            // 3. Layer 10: Floating Style 1 Live-Parsed Event Card Preview
            _parsedCardBorder = new Border
            {
                Visibility = Visibility.Collapsed,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(12, 0, 12, 48),
                CornerRadius = new CornerRadius(11),
                BorderThickness = new Thickness(1),
                Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 18, ShadowDepth = 4, Opacity = 0.45 }
            };
            BindRes(_parsedCardBorder, Border.BackgroundProperty, "BrushPopoverBg");
            BindRes(_parsedCardBorder, Border.BorderBrushProperty, "BrushSectionBorder");
            _parsedCardHost = new Grid();
            _parsedCardBorder.Child = _parsedCardHost;
            Panel.SetZIndex(_parsedCardBorder, 10);
            overlayRoot.Children.Add(_parsedCardBorder);

            // 3b. Layer 20: Floating Settings Overlay Scrim & Popover Host (CamTune parity)
            _settingsOverlayScrim = new Border
            {
                Visibility = Visibility.Collapsed,
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(12),
                SnapsToDevicePixels = true
            };
            BindRes(_settingsOverlayScrim, Border.BackgroundProperty, "BrushScrimBg");
            _settingsOverlayScrim.MouseLeftButtonDown += (_, e) =>
            {
                if (e.OriginalSource == _settingsOverlayScrim)
                {
                    CloseSettingsModal();
                    e.Handled = true;
                }
            };
            _settingsOverlayHost = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Center
            };
            _settingsOverlayScrim.Child = _settingsOverlayHost;
            Panel.SetZIndex(_settingsOverlayScrim, 20);
            overlayRoot.Children.Add(_settingsOverlayScrim);

            // 4. Layer 30: Non-Resizing Floating Toast Overlay (with 4.5s Undo button)
            _toastBorder = new Border
            {
                Visibility = Visibility.Collapsed,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(12, 0, 12, 12),
                Padding = new Thickness(11, 6, 9, 6),
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                IsHitTestVisible = false
            };
            BindRes(_toastBorder, Border.BackgroundProperty, "BrushToastBg");
            BindRes(_toastBorder, Border.BorderBrushProperty, "BrushAccent");

            var toastGrid = new Grid();
            toastGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            toastGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _toastText = new TextBlock
            {
                FontFamily = UiFont,
                FontSize = 11.5,
                FontWeight = FontWeights.Medium,
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxHeight = 48,
                VerticalAlignment = VerticalAlignment.Center
            };
            BindRes(_toastText, TextBlock.ForegroundProperty, "BrushToastText");
            Grid.SetColumn(_toastText, 0);
            toastGrid.Children.Add(_toastText);

            var undoLbl = new TextBlock { Text = "Undo", FontFamily = UiFont, FontSize = 11, FontWeight = FontWeights.SemiBold };
            BindRes(undoLbl, TextBlock.ForegroundProperty, "BrushAccentFg");
            _toastUndoBtn = CreateRoundedButton(undoLbl, cornerRadius: 6, padding: new Thickness(8, 2, 8, 2));
            _toastUndoBtn.Margin = new Thickness(8, 0, 0, 0);
            _toastUndoBtn.Visibility = Visibility.Collapsed;
            BindRes(_toastUndoBtn, Control.BackgroundProperty, "BrushAccent");
            BindRes(_toastUndoBtn, Control.BorderBrushProperty, "BrushAccent");
            _toastUndoBtn.Click += (_, _) => _ = UndoLastActionAsync();
            Grid.SetColumn(_toastUndoBtn, 1);
            toastGrid.Children.Add(_toastUndoBtn);

            _toastBorder.Child = toastGrid;
            Panel.SetZIndex(_toastBorder, 30);
            overlayRoot.Children.Add(_toastBorder);

            // 5. Free 2-Axis Edge & Corner Resize Thumbs + Bottom-Right Visual Cue
            AttachResizeGrips(overlayRoot);

            card.Child = overlayRoot;
            return card;
        }

        private Grid BuildHeaderBar()
        {
            var header = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _titleDragArea = new Grid { Background = Brushes.Transparent, Cursor = Cursors.SizeAll };
            _titleDragArea.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _titleDragArea.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _titleDragArea.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _titleDragArea.MouseLeftButtonDown += (_, e) =>
            {
                if (e.ButtonState == MouseButtonState.Pressed && !IsInsideButton(e.OriginalSource as DependencyObject))
                {
                    try { DragMove(); } catch { }
                }
            };

            // AudioRoute & CamTune parity: 20x20 PNG app logo with 8x8 status dot tucked at top-right corner
            var headerLogoHost = new Grid
            {
                Width = 22,
                Height = 20,
                Margin = new Thickness(0, 0, 7, 0),
                VerticalAlignment = VerticalAlignment.Center
            };

            var headerLogoSrc = LoadEmbeddedPngImage("CalQuick.assets.calquick.png");
            if (headerLogoSrc != null)
            {
                var appIconImg = new Image
                {
                    Source = headerLogoSrc,
                    Width = 20,
                    Height = 20,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Center,
                    SnapsToDevicePixels = true
                };
                RenderOptions.SetBitmapScalingMode(appIconImg, BitmapScalingMode.HighQuality);
                headerLogoHost.Children.Add(appIconImg);
            }

            _statusDot = new Ellipse
            {
                Width = 8,
                Height = 8,
                StrokeThickness = 1.5,
                HorizontalAlignment = headerLogoSrc != null ? HorizontalAlignment.Right : HorizontalAlignment.Center,
                VerticalAlignment = headerLogoSrc != null ? VerticalAlignment.Top : VerticalAlignment.Center,
                Margin = headerLogoSrc != null ? new Thickness(0, -1, -1, 0) : new Thickness(0)
            };
            BindRes(_statusDot, Shape.FillProperty, "BrushSuccess");
            BindRes(_statusDot, Shape.StrokeProperty, "BrushCardBg");
            headerLogoHost.Children.Add(_statusDot);

            Grid.SetColumn(headerLogoHost, 0);
            _titleDragArea.Children.Add(headerLogoHost);

            // App title ("CalQuick") — 13 px SemiBold matching AudioRoute & CamTune
            var appTitle = new TextBlock
            {
                Text = "CalQuick",
                FontFamily = UiFont,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            BindRes(appTitle, TextBlock.ForegroundProperty, "BrushTextPrimary");
            Grid.SetColumn(appTitle, 1);
            _titleDragArea.Children.Add(appTitle);

            // Upcoming Meeting Alert Pill (hidden unless meeting within lead window)
            var pillStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var pillDot = new Ellipse { Width = 6, Height = 6, Margin = new Thickness(0, 0, 5, 0) };
            BindRes(pillDot, Shape.FillProperty, "BrushWarning");
            _alertPillText = new TextBlock
            {
                FontFamily = UiFont,
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 105
            };
            BindRes(_alertPillText, TextBlock.ForegroundProperty, "BrushWarning");
            pillStack.Children.Add(pillDot);
            pillStack.Children.Add(_alertPillText);

            _alertPillBtn = CreateRoundedButton(pillStack, cornerRadius: 9, padding: new Thickness(7, 2, 7, 2));
            _alertPillBtn.Margin = new Thickness(6, 0, 4, 0);
            _alertPillBtn.HorizontalAlignment = HorizontalAlignment.Left;
            _alertPillBtn.VerticalAlignment = VerticalAlignment.Center;
            _alertPillBtn.Visibility = Visibility.Collapsed;
            BindRes(_alertPillBtn, Control.BackgroundProperty, "BrushWarningBg");
            BindRes(_alertPillBtn, Control.BorderBrushProperty, "BrushWarning");
            _alertPillBtn.Click += (_, _) => JumpToTodayAndOpenDrawer();
            Grid.SetColumn(_alertPillBtn, 2);
            _titleDragArea.Children.Add(_alertPillBtn);

            Grid.SetColumn(_titleDragArea, 0);
            header.Children.Add(_titleDragArea);

            // Right header buttons: Agenda Drawer | Pin | Settings | Hide
            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            (_drawerBtn, _drawerBtnIcon) = CreateHeaderIconButton(GeoPanel, "Toggle Side-Docked Day Agenda");
            _drawerBtn.Click += (_, _) => ToggleDrawer();

            (_pinBtn, _pinBtnIcon) = CreateHeaderIconButton(GeoPin, "Always on Top");
            _pinBtn.Margin = new Thickness(4, 0, 0, 0);
            _pinBtn.Click += (_, _) => SetTopmost(!Topmost);

            (_settingsBtn, _settingsBtnIcon) = CreateHeaderIconButton(GeoGear, "Settings & Connected Calendars");
            _settingsBtn.Margin = new Thickness(4, 0, 0, 0);
            _settingsBtn.Click += (_, _) => ToggleSettings();

            var (hideBtn, _) = CreateHeaderIconButton(GeoMinimize, "Hide to Tray (Ctrl+Alt+K)");
            hideBtn.Margin = new Thickness(4, 0, 0, 0);
            hideBtn.Click += (_, _) => HideToTray();

            btnRow.Children.Add(_drawerBtn);
            btnRow.Children.Add(_pinBtn);
            btnRow.Children.Add(_settingsBtn);
            btnRow.Children.Add(hideBtn);

            Grid.SetColumn(btnRow, 1);
            header.Children.Add(btnRow);

            return header;
        }

        private Grid BuildMainMonthView()
        {
            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // 1. Compact Month Grid Card
            _monthGridContainer = new Border
            {
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 7, 8, 7),
                Margin = new Thickness(0, 0, 0, 8)
            };
            BindRes(_monthGridContainer, Border.BackgroundProperty, "BrushSystemSectionBg");
            BindRes(_monthGridContainer, Border.BorderBrushProperty, "BrushSectionBorder");

            var monthStack = new Grid();
            monthStack.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            monthStack.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            // Single Compact Top Row: [SAT 26 Today Tile] + ‹ December 2026 › on left | Connected Calendars (● Alias) on right
            var navHost = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            navHost.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            navHost.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            navHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            navHost.PreviewMouseWheel += (_, e) => { StepHeader(e.Delta > 0 ? -1 : 1); e.Handled = true; };

            // Left: Theme-matched 2-tone Fluent Calendar Mini-Tile acting as the "Jump to Today" button
            var tileGrid = new Grid { Width = 30, Height = 28 };
            tileGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(10) });
            tileGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            _todayTileHeaderBand = new Border { CornerRadius = new CornerRadius(5, 5, 0, 0) };
            _todayTileDow = new TextBlock
            {
                FontFamily = UiFont,
                FontSize = 7,
                FontWeight = FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            _todayTileHeaderBand.Child = _todayTileDow;
            Grid.SetRow(_todayTileHeaderBand, 0);
            tileGrid.Children.Add(_todayTileHeaderBand);

            _todayTileDay = new TextBlock
            {
                FontFamily = UiFont,
                FontSize = 12,
                FontWeight = FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, -1, 0, 0)
            };
            Typography.SetNumeralAlignment(_todayTileDay, FontNumeralAlignment.Tabular);
            BindRes(_todayTileDay, TextBlock.ForegroundProperty, "BrushTextPrimary");
            Grid.SetRow(_todayTileDay, 1);
            tileGrid.Children.Add(_todayTileDay);

            _todayTileBtn = CreateRoundedButton(tileGrid, cornerRadius: 6, padding: new Thickness(0));
            _todayTileBtn.Width = 32;
            _todayTileBtn.Height = 30;
            _todayTileBtn.Margin = new Thickness(0, 0, 6, 0);
            _todayTileBtn.VerticalAlignment = VerticalAlignment.Center;
            BindRes(_todayTileBtn, Control.BackgroundProperty, "BrushControlBg");
            _todayTileBtn.ToolTip = "Jump to Today · click again to close the agenda";
            AutomationProperties.SetName(_todayTileBtn, "Jump to Today");
            _todayTileBtn.Click += (_, _) => OnTodayTileClicked();
            Grid.SetColumn(_todayTileBtn, 0);
            navHost.Children.Add(_todayTileBtn);

            // Middle: Style A Stacked Editorial — ‹ [December / 2026] ›
            var navLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var (prevBtn, _) = CreateHeaderIconButton(GeoChevLeft, "Previous month", size: 19);
            prevBtn.Background = Brushes.Transparent;
            prevBtn.BorderBrush = Brushes.Transparent;
            prevBtn.Click += (_, _) => StepHeader(-1);
            _prevBtn = prevBtn;

            var monthYearStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            _monthTitleText = new TextBlock
            {
                FontFamily = UiFont,
                FontSize = 13.5,
                FontWeight = FontWeights.Bold,
                LineHeight = 15,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                VerticalAlignment = VerticalAlignment.Center
            };
            BindRes(_monthTitleText, TextBlock.ForegroundProperty, "BrushTextPrimary");

            _monthYearText = new TextBlock
            {
                FontFamily = UiFont,
                FontSize = 9.5,
                FontWeight = FontWeights.SemiBold,
                LineHeight = 11,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                Margin = new Thickness(0, 1, 0, 0),
                Opacity = 0.86
            };
            Typography.SetNumeralAlignment(_monthYearText, FontNumeralAlignment.Tabular);
            BindRes(_monthYearText, TextBlock.ForegroundProperty, "BrushTextSecondary");
            monthYearStack.Children.Add(_monthTitleText);
            monthYearStack.Children.Add(_monthYearText);
            _monthTitleText.HorizontalAlignment = HorizontalAlignment.Center;
            _monthYearText.HorizontalAlignment = HorizontalAlignment.Center;

            // Wide enough for the longest month name, so the arrows stay under the pointer
            _monthTitleBtn = CreateRoundedButton(monthYearStack, cornerRadius: 6, padding: new Thickness(2, 0, 2, 0));
            _monthTitleBtn.MinWidth = 82;
            _monthTitleBtn.Height = 30;
            _monthTitleBtn.VerticalAlignment = VerticalAlignment.Center;
            _monthTitleBtn.Background = Brushes.Transparent;
            _monthTitleBtn.BorderBrush = Brushes.Transparent;
            _monthTitleBtn.Click += (_, _) => OnMonthTitleClicked();

            var (nextBtn, _) = CreateHeaderIconButton(GeoChevRight, "Next month", size: 19);
            nextBtn.Background = Brushes.Transparent;
            nextBtn.BorderBrush = Brushes.Transparent;
            nextBtn.Click += (_, _) => StepHeader(1);
            _nextBtn = nextBtn;

            navLeft.Children.Add(prevBtn);
            navLeft.Children.Add(_monthTitleBtn);
            navLeft.Children.Add(nextBtn);
            Grid.SetColumn(navLeft, 1);
            navHost.Children.Add(navLeft);

            // Right: Connected Calendars (● Alias), right-aligned and wraps neatly within the 30px row if 3+ calendars
            _monthCalendarsLegend = new WrapPanel
            {
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0)
            };
            Grid.SetColumn(_monthCalendarsLegend, 2);
            navHost.Children.Add(_monthCalendarsLegend);

            Grid.SetRow(navHost, 0);
            monthStack.Children.Add(navHost);

            _daysGrid = new UniformGrid { Columns = 7, Background = Brushes.Transparent }; // the gaps between days scroll too
            SetUpWeekScrolling();
            Grid.SetRow(_daysGrid, 1);
            monthStack.Children.Add(_daysGrid);

            // Lies over the hidden days, so the card keeps its size
            _pickerGrid = new UniformGrid { Visibility = Visibility.Collapsed };
            _pickerGrid.PreviewMouseWheel += (_, e) => { StepHeader(e.Delta > 0 ? -1 : 1); e.Handled = true; };
            Grid.SetRow(_pickerGrid, 1);
            monthStack.Children.Add(_pickerGrid);
            _monthGridContainer.PreviewKeyDown += (_, e) =>
            {
                if (e.Key != Key.Escape || _picker == HeaderPicker.None) return;
                ClosePicker();
                e.Handled = true;
            };
            _monthGridContainer.IsVisibleChanged += (_, e) => { if (e.NewValue is false) ClosePicker(); };

            _monthGridContainer.Child = monthStack;
            Grid.SetRow(_monthGridContainer, 0);
            grid.Children.Add(_monthGridContainer);

            // 2. Permanent Bottom 1-Line Quick-Add Input Bar
            _quickAddRow = new Grid();
            _quickAddRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _quickAddRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var quickRow = _quickAddRow;

            _quickInputBorder = new Border
            {
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 0, 4, 0),
                Height = 30
            };
            BindRes(_quickInputBorder, Border.BackgroundProperty, "BrushControlBg");
            BindRes(_quickInputBorder, Border.BorderBrushProperty, "BrushControlBorder");

            var inpGrid = new Grid();
            inpGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            inpGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _quickPlaceholder = new TextBlock
            {
                FontFamily = UiFont,
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                IsHitTestVisible = false,
                Opacity = 0.7
            };
            BindRes(_quickPlaceholder, TextBlock.ForegroundProperty, "BrushTextSecondary");
            Grid.SetColumn(_quickPlaceholder, 0);
            inpGrid.Children.Add(_quickPlaceholder);

            _quickInputBox = new TextBox
            {
                FontFamily = UiFont,
                FontSize = 12,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(0)
            };
            BindRes(_quickInputBox, Control.ForegroundProperty, "BrushTextPrimary");
            BindRes(_quickInputBox, TextBoxBase.CaretBrushProperty, "BrushTextPrimary");
            _quickInputBox.TextChanged += (_, _) => OnQuickInputChanged();
            _quickInputBox.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    e.Handled = true;
                    _ = CommitQuickAddAsync();
                }
                else if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    ClearQuickAdd();
                    Keyboard.ClearFocus();
                }
            };
            AutomationProperties.SetName(_quickInputBox, "Quick add");
            Grid.SetColumn(_quickInputBox, 0);
            inpGrid.Children.Add(_quickInputBox);

            var clrLbl = new TextBlock { Text = "✕", FontFamily = UiFont, FontSize = 11 };
            BindRes(clrLbl, TextBlock.ForegroundProperty, "BrushTextSecondary");
            _quickClearBtn = CreateRoundedButton(clrLbl, cornerRadius: 5, padding: new Thickness(5, 2, 5, 2));
            _quickClearBtn.Background = Brushes.Transparent;
            _quickClearBtn.BorderBrush = Brushes.Transparent;
            _quickClearBtn.Visibility = Visibility.Collapsed;
            _quickClearBtn.ToolTip = "Clear (Esc)";
            _quickClearBtn.Click += (_, _) => ClearQuickAdd();
            Grid.SetColumn(_quickClearBtn, 1);
            inpGrid.Children.Add(_quickClearBtn);

            _quickInputBorder.Child = inpGrid;
            Grid.SetColumn(_quickInputBorder, 0);
            quickRow.Children.Add(_quickInputBorder);

            var addLbl = new TextBlock { Text = "+ Add", FontFamily = UiFont, FontSize = 11.5, FontWeight = FontWeights.SemiBold };
            BindRes(addLbl, TextBlock.ForegroundProperty, "BrushAccentFg");
            var addBtn = CreateRoundedButton(addLbl, cornerRadius: 8, padding: new Thickness(10, 0, 10, 0));
            addBtn.Height = 30;
            addBtn.Margin = new Thickness(6, 0, 0, 0);
            addBtn.ToolTip = "Add schedule (Enter)";
            BindRes(addBtn, Control.BackgroundProperty, "BrushAccent");
            BindRes(addBtn, Control.BorderBrushProperty, "BrushAccent");
            addBtn.Click += (_, _) => _ = CommitQuickAddAsync();
            Grid.SetColumn(addBtn, 1);
            quickRow.Children.Add(addBtn);

            Grid.SetRow(quickRow, 1);
            grid.Children.Add(quickRow);

            UpdateQuickPlaceholder();
            return grid;
        }

        private Border BuildAgendaDrawer()
        {
            _drawerShadow = new DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 20,
                ShadowDepth = 5,
                Direction = 270,
                Opacity = 0.58
            };

            var card = new Border
            {
                Width = _settings.DrawerWidthDip,
                MinHeight = 260,
                CornerRadius = new CornerRadius(14),
                BorderThickness = new Thickness(1),
                Effect = _drawerShadow,
                SnapsToDevicePixels = true,
                Visibility = _drawerOpen ? Visibility.Visible : Visibility.Collapsed
            };
            BindRes(card, Border.BackgroundProperty, "BrushCardBg");
            BindRes(card, Border.BorderBrushProperty, "BrushCardBorder");

            var overlay = new Grid();
            var inner = new Grid { Margin = new Thickness(12, 10, 12, 10) };
            inner.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            inner.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            inner.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // Top row: Selected date + count + close X
            var hdr = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var titleWrap = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _drawerDayTitle = new TextBlock { FontFamily = UiFont, FontSize = 12.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            BindRes(_drawerDayTitle, TextBlock.ForegroundProperty, "BrushTextPrimary");

            var countBadgeBorder = new Border { CornerRadius = new CornerRadius(5), Padding = new Thickness(5, 1, 5, 1), Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            BindRes(countBadgeBorder, Border.BackgroundProperty, "BrushControlBg");
            _drawerCountBadge = new TextBlock { FontFamily = UiFont, FontSize = 10.5 };
            BindRes(_drawerCountBadge, TextBlock.ForegroundProperty, "BrushTextSecondary");
            countBadgeBorder.Child = _drawerCountBadge;

            titleWrap.Children.Add(_drawerDayTitle);
            titleWrap.Children.Add(countBadgeBorder);
            Grid.SetColumn(titleWrap, 0);
            hdr.Children.Add(titleWrap);

            var closeLbl = new TextBlock { Text = "✕", FontFamily = UiFont, FontSize = 11.5 };
            BindRes(closeLbl, TextBlock.ForegroundProperty, "BrushTextSecondary");
            var closeBtn = CreateRoundedButton(closeLbl, cornerRadius: 6, padding: new Thickness(5, 2, 5, 2));
            closeBtn.Background = Brushes.Transparent;
            closeBtn.BorderBrush = Brushes.Transparent;
            closeBtn.ToolTip = "Close the day list";
            closeBtn.Click += (_, _) => ToggleDrawer(forceOpen: false);
            Grid.SetColumn(closeBtn, 1);
            hdr.Children.Add(closeBtn);

            Grid.SetRow(hdr, 0);
            inner.Children.Add(hdr);

            // Middle: Scrollable events list (scales naturally with MonthCard height via bound drawer Height)
            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                PanningMode = PanningMode.VerticalOnly
            };
            _drawerEventsList = new StackPanel();
            scroll.Content = _drawerEventsList;
            Grid.SetRow(scroll, 1);
            inner.Children.Add(scroll);

            // Bottom Footer: Calendar legend + Sync button (no duplicate add button)
            var footerBorder = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 7, 0, 0), Margin = new Thickness(0, 6, 0, 0) };
            BindRes(footerBorder, Border.BorderBrushProperty, "BrushSectionBorder");
            var footerGrid = new Grid();
            footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _drawerLegendPanel = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(_drawerLegendPanel, 0);
            footerGrid.Children.Add(_drawerLegendPanel);

            _drawerSyncLabel = new TextBlock { Text = "↻ Synced", FontFamily = UiFont, FontSize = 11, FontWeight = FontWeights.Medium };
            BindRes(_drawerSyncLabel, TextBlock.ForegroundProperty, "BrushAccent");
            _drawerSyncBtn = CreateRoundedButton(_drawerSyncLabel, cornerRadius: 6, padding: new Thickness(6, 2, 6, 2));
            _drawerSyncBtn.Background = Brushes.Transparent;
            _drawerSyncBtn.BorderBrush = Brushes.Transparent;
            _drawerSyncBtn.ToolTip = "Sync connected calendars now";
            _drawerSyncBtn.Click += (_, _) => _ = TriggerManualSyncAsync();
            Grid.SetColumn(_drawerSyncBtn, 1);
            footerGrid.Children.Add(_drawerSyncBtn);

            footerBorder.Child = footerGrid;
            Grid.SetRow(footerBorder, 2);
            inner.Children.Add(footerBorder);

            overlay.Children.Add(inner);

            // Outer resize grip for Drawer width (Win32 GetCursorPos + SetWindowPos zero-jitter anchoring)
            _drawerOuterThumb = CreateResizeThumb(Cursors.SizeWE, width: 7, height: double.NaN);
            _drawerOuterThumb.Margin = new Thickness(0, 12, 0, 12);
            _drawerOuterThumb.DragStarted += (_, _) => OnResizeDragStarted(ResizeEdge.DrawerOuter);
            _drawerOuterThumb.DragDelta += (_, _) => OnResizeDragDelta();
            _drawerOuterThumb.DragCompleted += (_, _) => OnResizeDragCompleted();
            overlay.Children.Add(_drawerOuterThumb);

            card.Child = overlay;
            return card;
        }

        private Border BuildSettingsView()
        {
            var outer = new Border
            {
                CornerRadius = new CornerRadius(11),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10)
            };
            BindRes(outer, Border.BackgroundProperty, "BrushSectionBg");
            BindRes(outer, Border.BorderBrushProperty, "BrushSectionBorder");

            var stack = new StackPanel();

            // Top bar: <- Back | SETTINGS
            var topBar = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });

            var backLbl = new TextBlock { Text = "← Back", FontFamily = UiFont, FontSize = 11.5, FontWeight = FontWeights.Medium };
            BindRes(backLbl, TextBlock.ForegroundProperty, "BrushTextPrimary");
            var backBtn = CreateRoundedButton(backLbl, cornerRadius: 6, padding: new Thickness(8, 4, 8, 4));
            BindRes(backBtn, Control.BackgroundProperty, "BrushControlBg");
            BindRes(backBtn, Control.BorderBrushProperty, "BrushSectionBorder");
            backBtn.Click += (_, _) => ToggleSettings(forceOpen: false);
            Grid.SetColumn(backBtn, 0);
            topBar.Children.Add(backBtn);

            var title = new TextBlock { Text = "SETTINGS", FontFamily = UiFont, FontSize = 11.5, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            BindRes(title, TextBlock.ForegroundProperty, "BrushTextSecondary");
            Grid.SetColumn(title, 1);
            topBar.Children.Add(title);
            stack.Children.Add(topBar);

            // 1. Connected Calendars & Aliases Card (Floating Popovers for all actions)
            var calCard = CreateSettingsGroupCard();
            var calStack = new StackPanel();
            var calHdrRow = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            calHdrRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            calHdrRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var calHdr = new TextBlock { Text = "CONNECTED CALENDARS", FontFamily = UiFont, FontSize = 10.5, FontWeight = FontWeights.SemiBold };
            BindRes(calHdr, TextBlock.ForegroundProperty, "BrushAccent");
            Grid.SetColumn(calHdr, 0);
            calHdrRow.Children.Add(calHdr);

            _settingsCalCountText = new TextBlock { FontFamily = UiFont, FontSize = 10.5 };
            BindRes(_settingsCalCountText, TextBlock.ForegroundProperty, "BrushTextSecondary");
            Grid.SetColumn(_settingsCalCountText, 1);
            calHdrRow.Children.Add(_settingsCalCountText);
            calStack.Children.Add(calHdrRow);

            _settingsCalendarsPanel = new StackPanel();
            calStack.Children.Add(_settingsCalendarsPanel);

            var connectRow = new UniformGrid { Columns = 3, Margin = new Thickness(0, 6, 0, 0) };
            var outLbl = new TextBlock { Text = "+ Outlook", FontFamily = UiFont, FontSize = 10.5, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
            BindRes(outLbl, TextBlock.ForegroundProperty, "BrushAccent");
            var outBtn = CreateRoundedButton(outLbl, cornerRadius: 6, padding: new Thickness(4, 5, 4, 5));
            outBtn.Margin = new Thickness(0, 0, 3, 0);
            BindRes(outBtn, Control.BackgroundProperty, "BrushAccentBg");
            BindRes(outBtn, Control.BorderBrushProperty, "BrushAccent");
            outBtn.Click += (_, _) => OpenSettingsModal("outlook");

            var gooLbl = new TextBlock { Text = "+ Google", FontFamily = UiFont, FontSize = 10.5, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
            BindRes(gooLbl, TextBlock.ForegroundProperty, "BrushSuccess");
            var gooBtn = CreateRoundedButton(gooLbl, cornerRadius: 6, padding: new Thickness(4, 5, 4, 5));
            gooBtn.Margin = new Thickness(2, 0, 2, 0);
            BindRes(gooBtn, Control.BackgroundProperty, "BrushSuccessBg");
            BindRes(gooBtn, Control.BorderBrushProperty, "BrushSuccess");
            gooBtn.Click += (_, _) => OpenSettingsModal("google");

            var holLbl = new TextBlock { Text = "+ Holidays / ICS", FontFamily = UiFont, FontSize = 10.5, FontWeight = FontWeights.Medium, HorizontalAlignment = HorizontalAlignment.Center };
            BindRes(holLbl, TextBlock.ForegroundProperty, "BrushTextPrimary");
            var holBtn = CreateRoundedButton(holLbl, cornerRadius: 6, padding: new Thickness(3, 5, 3, 5));
            holBtn.Margin = new Thickness(3, 0, 0, 0);
            BindRes(holBtn, Control.BackgroundProperty, "BrushSectionBg");
            BindRes(holBtn, Control.BorderBrushProperty, "BrushSectionBorder");
            holBtn.Click += (_, _) => OpenSettingsModal("holidays");

            connectRow.Children.Add(outBtn);
            connectRow.Children.Add(gooBtn);
            connectRow.Children.Add(holBtn);
            calStack.Children.Add(connectRow);

            calCard.Child = calStack;
            stack.Children.Add(calCard);

            // 2. General Fluent Toggle Switches
            var swCard = CreateSettingsGroupCard();
            var swStack = new StackPanel();

            _swAlert = BuildFluentSwitchRow("Upcoming Meeting Alert", "At the top of CalQuick and on the tray icon", _settings.UpcomingAlertEnabled, on =>
            {
                _settings.UpcomingAlertEnabled = on;
                SettingsManager.Save(_settings);
                _alertLeadRow.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
                UpdateUpcomingAlertUi();
            });
            swStack.Children.Add(_swAlert);

            _alertLeadRow = new StackPanel { Margin = new Thickness(0, 2, 0, 6), Visibility = _settings.UpcomingAlertEnabled ? Visibility.Visible : Visibility.Collapsed };
            var leadGrid = new UniformGrid { Columns = 3 };
            foreach (int mins in new[] { 5, 10, 15 })
            {
                int m = mins;
                var l = new TextBlock { Text = $"{m} min", FontFamily = UiFont, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center };
                var b = CreateRoundedButton(l, cornerRadius: 6, padding: new Thickness(4, 3, 4, 3));
                b.Margin = new Thickness(m == 5 ? 0 : 3, 0, m == 15 ? 0 : 3, 0);
                b.Click += (_, _) => { _settings.UpcomingAlertMinutes = m; SettingsManager.Save(_settings); UpdateAlertLeadButtons(); UpdateUpcomingAlertUi(); };
                _alertLeadButtons.Add((m, b, l));
                leadGrid.Children.Add(b);
            }
            _alertLeadRow.Children.Add(leadGrid);
            swStack.Children.Add(_alertLeadRow);
            swStack.Children.Add(CreateHairline());

            _swMonday = BuildFluentSwitchRow("Start Week on Monday", null, _settings.StartWeekOnMonday, on =>
            {
                _settings.StartWeekOnMonday = on;
                SettingsManager.Save(_settings);
                RebuildMonthGrid();
            });
            swStack.Children.Add(_swMonday);

            if (!_isEmbeddedHost)
            {
                swStack.Children.Add(CreateHairline());

                _swStartup = BuildFluentSwitchRow("Start with Windows", null, SettingsManager.IsStartWithWindowsEnabled(), on =>
                {
                    bool ok = SettingsManager.SetStartWithWindows(on);
                    bool actual = SettingsManager.IsStartWithWindowsEnabled();
                    UpdateFluentSwitchVisual(_swStartup, actual);
                    ShowToast(ok ? (actual ? "Start with Windows enabled" : "Start with Windows disabled") : "Failed updating Windows startup");
                });
                swStack.Children.Add(_swStartup);
                swStack.Children.Add(CreateHairline());

                _swStartMin = BuildFluentSwitchRow("Start Minimized to Tray", "Start hidden in tray; otherwise remember last state", _settings.StartMinimized, on =>
                {
                    _settings.StartMinimized = on;
                    SettingsManager.Save(_settings);
                    ShowToast(on ? "Start minimized enabled" : "Start minimized disabled (remembers last state)");
                });
                swStack.Children.Add(_swStartMin);
                swStack.Children.Add(CreateHairline());

                _swHotkeys = BuildFluentSwitchRow("Global Hotkey", "Ctrl+Alt+K show / hide", _settings.HotkeysEnabled, on =>
                {
                    _settings.HotkeysEnabled = on;
                    SettingsManager.Save(_settings);
                    ApplyHotkeys();
                });
                swStack.Children.Add(_swHotkeys);
            }

            swCard.Child = swStack;
            stack.Children.Add(swCard);

            // 3. UI Size (This Monitor) — AudioRoute parity [ - ] % [ + ] + 3 presets
            var scaleCard = CreateSettingsGroupCard();
            var scaleStack = new StackPanel();
            var scaleHdr = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            scaleHdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            scaleHdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var sTitle = new TextBlock { Text = "UI SIZE (THIS MONITOR)", FontFamily = UiFont, FontSize = 10.5, FontWeight = FontWeights.SemiBold };
            BindRes(sTitle, TextBlock.ForegroundProperty, "BrushAccent");
            _settingsMonitorLabel = new TextBlock { Text = "Display 1", FontFamily = UiFont, FontSize = 10.5 };
            BindRes(_settingsMonitorLabel, TextBlock.ForegroundProperty, "BrushTextSecondary");
            Grid.SetColumn(sTitle, 0);
            Grid.SetColumn(_settingsMonitorLabel, 1);
            scaleHdr.Children.Add(sTitle);
            scaleHdr.Children.Add(_settingsMonitorLabel);
            scaleStack.Children.Add(scaleHdr);

            var stepperGrid = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            stepperGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
            stepperGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            stepperGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });

            var minusBtn = CreateRoundedButton(new TextBlock { Text = "−", FontSize = 15, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center }, 7, new Thickness(0, 3, 0, 3));
            BindRes(minusBtn, Control.BackgroundProperty, "BrushSectionBg");
            BindRes(minusBtn, Control.BorderBrushProperty, "BrushSectionBorder");
            BindRes(minusBtn, Control.ForegroundProperty, "BrushTextPrimary");
            minusBtn.ToolTip = "Smaller (Ctrl -)";
            minusBtn.Click += (_, _) => AdjustScale(-10);

            _settingsScalePctText = new TextBlock { Text = "100%", FontFamily = UiFont, FontSize = 12, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
            Typography.SetNumeralAlignment(_settingsScalePctText, FontNumeralAlignment.Tabular);
            BindRes(_settingsScalePctText, TextBlock.ForegroundProperty, "BrushTextPrimary");
            var resetScaleBtn = CreateRoundedButton(_settingsScalePctText, 7, new Thickness(0, 5, 0, 5));
            resetScaleBtn.Margin = new Thickness(6, 0, 6, 0);
            resetScaleBtn.Background = Brushes.Transparent;
            BindRes(resetScaleBtn, Control.BorderBrushProperty, "BrushSectionBorder");
            resetScaleBtn.ToolTip = "Tap to reset to 100% (Ctrl 0)";
            resetScaleBtn.Click += (_, _) => SetCurrentMonitorScale(100, save: true);

            var plusBtn = CreateRoundedButton(new TextBlock { Text = "+", FontSize = 15, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center }, 7, new Thickness(0, 3, 0, 3));
            BindRes(plusBtn, Control.BackgroundProperty, "BrushSectionBg");
            BindRes(plusBtn, Control.BorderBrushProperty, "BrushSectionBorder");
            BindRes(plusBtn, Control.ForegroundProperty, "BrushTextPrimary");
            plusBtn.ToolTip = "Larger (Ctrl +)";
            plusBtn.Click += (_, _) => AdjustScale(10);

            Grid.SetColumn(minusBtn, 0);
            Grid.SetColumn(resetScaleBtn, 1);
            Grid.SetColumn(plusBtn, 2);
            stepperGrid.Children.Add(minusBtn);
            stepperGrid.Children.Add(resetScaleBtn);
            stepperGrid.Children.Add(plusBtn);
            scaleStack.Children.Add(stepperGrid);

            var presetGrid = new UniformGrid { Columns = 3 };
            foreach (var (pct, label) in new[] { (100, "100% Normal"), (125, "125% Touch"), (145, "145% Large") })
            {
                int p = pct;
                var lbl = new TextBlock { Text = label, FontFamily = UiFont, FontSize = 10.5, HorizontalAlignment = HorizontalAlignment.Center };
                var btn = CreateRoundedButton(lbl, 6, new Thickness(2, 4, 2, 4));
                btn.Margin = new Thickness(p == 100 ? 0 : 3, 0, p == 145 ? 0 : 3, 0);
                btn.Click += (_, _) => SetCurrentMonitorScale(p, save: true);
                _scalePresetButtons.Add((p, btn, lbl));
                presetGrid.Children.Add(btn);
            }
            scaleStack.Children.Add(presetGrid);
            scaleCard.Child = scaleStack;
            if (!_isEmbeddedHost) stack.Children.Add(scaleCard);

            // 4. Appearance (Auto / Dark / Light) with live Windows theme status tag (AudioRoute & CamTune parity)
            var themeCard = CreateSettingsGroupCard();
            var themeStack = new StackPanel();
            var themeHdr = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            themeHdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            themeHdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var thTitle = new TextBlock { Text = "APPEARANCE", FontFamily = UiFont, FontSize = 10.5, FontWeight = FontWeights.SemiBold };
            BindRes(thTitle, TextBlock.ForegroundProperty, "BrushAccent");
            _themeStatusTag = new TextBlock { FontFamily = UiFont, FontSize = 10.5, VerticalAlignment = VerticalAlignment.Center };
            BindRes(_themeStatusTag, TextBlock.ForegroundProperty, "BrushTextSecondary");
            Grid.SetColumn(thTitle, 0);
            Grid.SetColumn(_themeStatusTag, 1);
            themeHdr.Children.Add(thTitle);
            themeHdr.Children.Add(_themeStatusTag);
            themeStack.Children.Add(themeHdr);

            var themeGrid = new UniformGrid { Columns = 3 };
            foreach (string mode in new[] { "Auto", "Dark", "Light" })
            {
                string m = mode;
                var lbl = new TextBlock { Text = m, FontFamily = UiFont, FontSize = 11.5, HorizontalAlignment = HorizontalAlignment.Center };
                var btn = CreateRoundedButton(lbl, 6, new Thickness(4, 5, 4, 5));
                btn.Margin = new Thickness(m == "Auto" ? 0 : 3, 0, m == "Light" ? 0 : 3, 0);
                btn.Click += (_, _) =>
                {
                    _settings.ThemePreference = m;
                    SettingsManager.Save(_settings);
                    ApplyThemeResources();
                    ApplyThemeVisuals();
                    string detail = m == "Auto" ? $"Auto ({(_isLightTheme ? "Light" : "Dark")})" : m;
                    ShowToast($"Theme: {detail}");
                };
                _themeButtons.Add((m, btn, lbl));
                themeGrid.Children.Add(btn);
            }
            themeStack.Children.Add(themeGrid);
            themeCard.Child = themeStack;
            if (!_isEmbeddedHost) stack.Children.Add(themeCard);

            // 5. Utility Footer Row
            if (!_isEmbeddedHost)
            {
                var utilGrid = new UniformGrid { Columns = 2, Margin = new Thickness(0, 2, 0, 0) };
                var resetLbl = new TextBlock { Text = "Reset Position & Size", FontFamily = UiFont, FontSize = 11.5, HorizontalAlignment = HorizontalAlignment.Center };
                BindRes(resetLbl, TextBlock.ForegroundProperty, "BrushTextPrimary");
                var resetBtn = CreateRoundedButton(resetLbl, 7, new Thickness(6, 6, 6, 6));
                resetBtn.Margin = new Thickness(0, 0, 4, 0);
                BindRes(resetBtn, Control.BackgroundProperty, "BrushControlBg");
                BindRes(resetBtn, Control.BorderBrushProperty, "BrushSectionBorder");
                resetBtn.Click += (_, _) => ResetPositionAndSize();

                var quitLbl = new TextBlock { Text = "Quit App", FontFamily = UiFont, FontSize = 11.5, FontWeight = FontWeights.Medium, HorizontalAlignment = HorizontalAlignment.Center };
                BindRes(quitLbl, TextBlock.ForegroundProperty, "BrushError");
                var quitBtn = CreateRoundedButton(quitLbl, 7, new Thickness(6, 6, 6, 6));
                quitBtn.Margin = new Thickness(4, 0, 0, 0);
                BindRes(quitBtn, Control.BackgroundProperty, "BrushControlBg");
                BindRes(quitBtn, Control.BorderBrushProperty, "BrushSectionBorder");
                quitBtn.Click += (_, _) => QuitApp();

                utilGrid.Children.Add(resetBtn);
                utilGrid.Children.Add(quitBtn);
                stack.Children.Add(utilGrid);
            }
            else
            {
                var hostNote = new TextBlock
                {
                    Text = "Window behavior, appearance, hotkeys, and UI size are managed in PopDeck Settings.",
                    FontFamily = UiFont,
                    FontSize = 10.5,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(2, 2, 2, 0)
                };
                BindRes(hostNote, TextBlock.ForegroundProperty, "BrushTextSecondary");
                stack.Children.Add(hostNote);
            }

            stack.Children.Add(CreateVersionLine());
            outer.Child = stack;
            UpdateAlertLeadButtons();
            return outer;
        }

        /// <summary>Last line of Settings: the version that is running.</summary>
        private static string VersionText => $"CalQuick version {typeof(MainWindow).Assembly.GetName().Version?.ToString(3)}";

        private static TextBlock CreateVersionLine()
        {
            var line = new TextBlock
            {
                Text = VersionText,
                FontFamily = UiFont,
                FontSize = 10.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 8, 0, 0)
            };
            BindRes(line, TextBlock.ForegroundProperty, "BrushTextSecondary");
            return line;
        }

        private void AttachResizeGrips(Grid host)
        {
            Thumb MakeGrip(ResizeEdge edges, Cursor cursor, double w, double h, HorizontalAlignment ha, VerticalAlignment va, Thickness margin, bool allowDoubleClick = false, bool highlightCorner = false)
            {
                var t = CreateResizeThumb(cursor, w, h);
                t.HorizontalAlignment = ha;
                t.VerticalAlignment = va;
                t.Margin = margin;
                if (allowDoubleClick)
                {
                    t.ToolTip = "Drag to resize · Double-click for Auto-fit height";
                    t.PreviewMouseLeftButtonDown += (_, e) =>
                    {
                        if (e.ClickCount == 2)
                        {
                            ResetHeightToAutoFit();
                            e.Handled = true;
                        }
                    };
                }
                if (highlightCorner)
                {
                    t.MouseEnter += (_, _) =>
                    {
                        if (!_isResizing && _resizeGripVisual != null)
                        {
                            _resizeGripVisual.Opacity = 1.0;
                            BindRes(_resizeGripVisual, Shape.StrokeProperty, "BrushAccent");
                        }
                    };
                    t.MouseLeave += (_, _) =>
                    {
                        if (!_isResizing && _resizeGripVisual != null)
                        {
                            _resizeGripVisual.Opacity = 0.45;
                            BindRes(_resizeGripVisual, Shape.StrokeProperty, "BrushTextSecondary");
                        }
                    };
                }
                t.DragStarted += (_, _) => OnResizeDragStarted(edges);
                t.DragDelta += (_, _) => OnResizeDragDelta();
                t.DragCompleted += (_, _) => OnResizeDragCompleted();
                Panel.SetZIndex(t, 40);
                return t;
            }

            // Subtle bottom-right visual grip cue
            _resizeGripVisual = CreateVectorIcon("M9,4.5 L4.5,9 M9,7.8 L7.8,9", 10, "BrushTextSecondary", strokeWidth: 1.3);
            _resizeGripVisual.HorizontalAlignment = HorizontalAlignment.Right;
            _resizeGripVisual.VerticalAlignment = VerticalAlignment.Bottom;
            _resizeGripVisual.Margin = new Thickness(0, 0, 4, 4);
            _resizeGripVisual.Opacity = 0.45;
            _resizeGripVisual.IsHitTestVisible = false;

            host.Children.Add(_resizeGripVisual);
            // 4 Edges
            host.Children.Add(MakeGrip(ResizeEdge.Left, Cursors.SizeWE, 7, double.NaN, HorizontalAlignment.Left, VerticalAlignment.Stretch, new Thickness(0, 12, 0, 12)));
            host.Children.Add(MakeGrip(ResizeEdge.Right, Cursors.SizeWE, 7, double.NaN, HorizontalAlignment.Right, VerticalAlignment.Stretch, new Thickness(0, 12, 0, 12)));
            host.Children.Add(MakeGrip(ResizeEdge.Top, Cursors.SizeNS, double.NaN, 7, HorizontalAlignment.Stretch, VerticalAlignment.Top, new Thickness(12, 0, 12, 0)));
            host.Children.Add(MakeGrip(ResizeEdge.Bottom, Cursors.SizeNS, double.NaN, 7, HorizontalAlignment.Stretch, VerticalAlignment.Bottom, new Thickness(12, 0, 12, 0), allowDoubleClick: true));
            // 4 Corners
            host.Children.Add(MakeGrip(ResizeEdge.Left | ResizeEdge.Top, Cursors.SizeNWSE, 12, 12, HorizontalAlignment.Left, VerticalAlignment.Top, new Thickness(0)));
            host.Children.Add(MakeGrip(ResizeEdge.Right | ResizeEdge.Top, Cursors.SizeNESW, 12, 12, HorizontalAlignment.Right, VerticalAlignment.Top, new Thickness(0)));
            host.Children.Add(MakeGrip(ResizeEdge.Left | ResizeEdge.Bottom, Cursors.SizeNESW, 12, 12, HorizontalAlignment.Left, VerticalAlignment.Bottom, new Thickness(0)));
            host.Children.Add(MakeGrip(ResizeEdge.Right | ResizeEdge.Bottom, Cursors.SizeNWSE, 14, 14, HorizontalAlignment.Right, VerticalAlignment.Bottom, new Thickness(0), allowDoubleClick: true, highlightCorner: true));
        }

        #endregion

        #region Events, Sync & Lifecycle

        public bool ShouldStartMinimized => ComputeShouldStartMinimized(_settings);

        public static bool ComputeShouldStartMinimized(WidgetSettings settings) =>
            settings.StartMinimized || !settings.LastWindowVisible;

        public void StartHiddenInTray()
        {
            // Ensure HWND is created so SourceInitialized attaches WndProc, registers global hotkey,
            // and starts background sync/alerts without showing or flashing the window.
            new WindowInteropHelper(this).EnsureHandle();
        }

        private void StartBackgroundServicesOnce()
        {
            if (_backgroundServicesStarted) return;
            _backgroundServicesStarted = true;
            _alertTickTimer.Start();
            _bgSyncTimer.Start();
            _ = _sync.SyncAllAsync();
        }

        private void WireEvents()
        {
            SourceInitialized += (_, _) =>
            {
                _hwnd = new WindowInteropHelper(this).Handle;
                _wndSource = HwndSource.FromHwnd(_hwnd);
                _wndSource?.AddHook(WndProc);
                _hotkeys.Attach(this);
                RestorePositionAndMonitorScale();
                ApplyHotkeys();
                StartBackgroundServicesOnce();
            };

            Loaded += (_, _) =>
            {
                StartBackgroundServicesOnce();
            };

            ContentRendered += (_, _) =>
            {
                // Re-assert saved physical pixel coordinates once WPF finishes first layout/DPI pass
                if (_settings.HasPixelPosition)
                    RestorePositionAndMonitorScale();
            };

            LocationChanged += (_, _) =>
            {
                if (!IsLoaded || _isRestoringPosition || _isMovingWindow || _isResizing) return;
                _savePosTimer.Stop();
                _savePosTimer.Start();
            };

            PreviewKeyDown += (_, e) =>
            {
                // not with Alt: Ctrl+Alt is AltGr, which types characters such as } and ~
                if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) == ModifierKeys.Control)
                {
                    if (e.Key == Key.OemPlus || e.Key == Key.Add) { AdjustScale(10); e.Handled = true; }
                    else if (e.Key == Key.OemMinus || e.Key == Key.Subtract) { AdjustScale(-10); e.Handled = true; }
                    else if (e.Key == Key.D0 || e.Key == Key.NumPad0) { SetCurrentMonitorScale(100, save: true); e.Handled = true; }
                }
                else if (e.Key == Key.Escape)
                {
                    if (_settingsModal != null) { CloseSettingsModal(); e.Handled = true; }
                    else if (_settingsOpen) { ToggleSettings(forceOpen: false); e.Handled = true; }
                    else if (_picker != HeaderPicker.None) { ClosePicker(); e.Handled = true; }
                    else if (!string.IsNullOrWhiteSpace(_quickInputBox.Text)) { ClearQuickAdd(); e.Handled = true; }
                }
            };

            Closing += (_, e) =>
            {
                if (!_allowClose)
                {
                    e.Cancel = true;
                    HideToTray();
                    return;
                }
                Cleanup();
            };

            SystemEvents.UserPreferenceChanged += OnSystemPreferenceChanged;
            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

            _sync.EventsChanged += () => Dispatcher.BeginInvoke(() =>
            {
                RebuildMonthGrid();
                RebuildDrawerContent();
                UpdateUpcomingAlertUi();
            });
            _sync.SyncStatusChanged += status => Dispatcher.BeginInvoke(() =>
            {
                if (_drawerSyncLabel != null) _drawerSyncLabel.Text = $"↻ {status}";
                UpdateUpcomingAlertUi();
            });

            _sync.DeleteFailed += message => Dispatcher.BeginInvoke(() => ShowToast(message, plainToastMs: 6000));

            _hotkeys.HotkeyPressed += id => Dispatcher.BeginInvoke(() =>
            {
                if (id == HotkeyManager.HotkeyToggleShow)
                {
                    if (IsVisible) HideToTray(); else BringToFront();
                }
            });

            if (_tray != null)
            {
                _tray.ToggleShowRequested += () => Dispatcher.BeginInvoke(() => { if (IsVisible) HideToTray(); else BringToFront(); });
                _tray.QuickAddRequested += () => Dispatcher.BeginInvoke(() =>
                {
                    BringToFront();
                    if (_settingsOpen) ToggleSettings(forceOpen: false);
                    _quickInputBox.Focus();
                });
                _tray.SyncNowRequested += () => Dispatcher.BeginInvoke(() => _ = TriggerManualSyncAsync());
                _tray.ToggleTopmostRequested += () => Dispatcher.BeginInvoke(() => SetTopmost(!Topmost));
                _tray.ToggleStartupRequested += () => Dispatcher.BeginInvoke(() =>
                {
                    bool next = !SettingsManager.IsStartWithWindowsEnabled();
                    SettingsManager.SetStartWithWindows(next);
                    if (_swStartup != null) UpdateFluentSwitchVisual(_swStartup, SettingsManager.IsStartWithWindowsEnabled());
                });
                _tray.ToggleStartMinimizedRequested += () => Dispatcher.BeginInvoke(() =>
                {
                    _settings.StartMinimized = !_settings.StartMinimized;
                    SettingsManager.Save(_settings);
                    if (_swStartMin != null) UpdateFluentSwitchVisual(_swStartMin, _settings.StartMinimized);
                });
                _tray.ResetPositionAndSizeRequested += () => Dispatcher.BeginInvoke(ResetPositionAndSize);
                _tray.ExitRequested += () => Dispatcher.BeginInvoke(QuitApp);

                _tray.GetTopmostState = () => Topmost;
                _tray.GetStartupState = SettingsManager.IsStartWithWindowsEnabled;
                _tray.GetStartMinimizedState = () => _settings.StartMinimized;
                _tray.GetNextEventSummary = () =>
                {
                    var vis = GetVisibleCalendarIdSet();
                    var next = _sync.GetNextEventToday(DateTime.Now, vis);
                    return next == null
                        ? "No more events today"
                        : $"Next: {NaturalTimeParser.FormatTime(next.StartLocal)} {next.Title}";
                };
            }
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WmEnterSizeMove)
            {
                _isMovingWindow = true;
            }
            else if (msg == WmExitSizeMove)
            {
                _isMovingWindow = false;
                Dispatcher.BeginInvoke(() =>
                {
                    SyncScaleForCurrentMonitor();
                    ClampToActiveMonitorWorkArea();
                    SavePhysicalPosition();
                });
            }
            return IntPtr.Zero;
        }

        private void OnPeriodicClockTick()
        {
            DateTime nowToday = DateTime.Today;
            if (nowToday != _lastKnownToday)
            {
                DateTime prevToday = _lastKnownToday;
                _lastKnownToday = nowToday;
                if (_selectedDate.Date == prevToday)
                {
                    _selectedDate = nowToday;
                    if (_scrollTop == null) ShowWholeMonth(nowToday); // do not move weeks someone is looking at
                }
                RebuildMonthGrid();
                RebuildDrawerContent();
                UpdateQuickPlaceholder();
                RebuildParsedStrip();
            }
            UpdateUpcomingAlertUi();
        }

        private void OnSystemPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            if (e.Category != UserPreferenceCategory.General) return;
            Dispatcher.BeginInvoke(() =>
            {
                if (string.Equals(_settings.ThemePreference, "Auto", StringComparison.OrdinalIgnoreCase))
                {
                    ApplyThemeResources();
                    ApplyThemeVisuals();
                }
            });
        }

        private void OnDisplaySettingsChanged(object? sender, EventArgs e)
        {
            Dispatcher.BeginInvoke(() =>
            {
                SyncScaleForCurrentMonitor();
                ClampToActiveMonitorWorkArea();
            });
        }

        private void ApplyHotkeys()
        {
            var failed = _hotkeys.SetEnabled(_settings.HotkeysEnabled);
            if (failed.Count > 0)
                ShowToast($"Hotkey conflict: {string.Join(", ", failed)}");
        }

        public void BringToFront()
        {
            if (!_settings.LastWindowVisible)
            {
                _settings.LastWindowVisible = true;
                SettingsManager.Save(_settings);
            }
            if (!IsVisible) Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
        }

        private void HideToTray()
        {
            SavePhysicalPosition();
            if (_settings.LastWindowVisible)
            {
                _settings.LastWindowVisible = false;
                SettingsManager.Save(_settings);
            }
            CloseSettingsModal();
            _pendingUndo = null;
            _toastBorder.Visibility = Visibility.Collapsed;
            _toastBorder.IsHitTestVisible = false;
            Hide();
        }

        internal FrameworkElement DetachEmbeddedMainView()
        {
            if (_embeddedMainHost != null) return _embeddedMainHost;

            if (_mainViewGrid.Parent is Panel p1) p1.Children.Remove(_mainViewGrid);
            if (_parsedCardBorder.Parent is Panel p2) p2.Children.Remove(_parsedCardBorder);
            if (_toastBorder.Parent is Panel p4) p4.Children.Remove(_toastBorder);

            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                PanningMode = PanningMode.VerticalOnly,
                Content = _mainViewGrid
            };

            _embeddedMainScroll = scroll;
            PassScrollingToHostBoard(scroll);

            _embeddedMainHost = new Grid();
            System.Windows.Documents.TextElement.SetFontFamily(_embeddedMainHost, UiFont);
            _embeddedMainHost.Children.Add(scroll);
            _embeddedMainHost.Children.Add(_parsedCardBorder);
            _embeddedMainHost.Children.Add(_toastBorder);
            ThemePalette.ApplyToResources(_embeddedMainHost.Resources, _isLightTheme);

            _alertTickTimer.Start();
            _bgSyncTimer.Start();
            _ = _sync.SyncAllAsync();
            RebuildMonthGrid();
            UpdateUpcomingAlertUi();
            return _embeddedMainHost;
        }

        internal void SetEmbeddedCompactMode(bool isCompact)
        {
            if (!_isEmbeddedHost) return;
            if (_embeddedCompactMode == isCompact) return;
            ClosePicker();
            _embeddedCompactMode = isCompact;
            ShowWholeMonth(_selectedDate); // compact shows the week of the selected day
            if (_quickAddRow != null)
                _quickAddRow.Visibility = Visibility.Visible;
            if (_monthGridContainer != null)
                _monthGridContainer.Margin = new Thickness(0, 0, 0, 8);
            RebuildMonthGrid();
        }

        internal FrameworkElement DetachEmbeddedSideDrawerView()
        {
            if (_embeddedSideHost != null) return _embeddedSideHost;

            UIElement? child = _agendaDrawer.Child;
            _agendaDrawer.Child = null;
            _embeddedSideHost = new Border { Child = child };
            ThemePalette.ApplyToResources(_embeddedSideHost.Resources, _isLightTheme);
            RebuildDrawerContent();
            return _embeddedSideHost;
        }

        internal FrameworkElement DetachEmbeddedSettingsView()
        {
            if (_embeddedSettingsHost != null) return _embeddedSettingsHost;

            if (_settingsView.Parent is Panel p) p.Children.Remove(_settingsView);
            if (_settingsOverlayScrim.Parent is Panel ps) ps.Children.Remove(_settingsOverlayScrim);
            _settingsView.Visibility = Visibility.Visible;
            RebuildSettingsCalendarList();

            // Host Settings modals (_settingsOverlayScrim) directly inside _embeddedSettingsHost (SD-04)
            _embeddedSettingsHost = new Grid();
            System.Windows.Documents.TextElement.SetFontFamily(_embeddedSettingsHost, UiFont);
            _embeddedSettingsHost.Children.Add(_settingsView);
            _embeddedSettingsHost.Children.Add(_settingsOverlayScrim);
            ThemePalette.ApplyToResources(_embeddedSettingsHost.Resources, _isLightTheme);
            return _embeddedSettingsHost;
        }

        internal void ApplyEmbeddedTheme(bool isLight)
        {
            _isLightTheme = isLight;
            ThemePalette.ApplyToResources(Resources, isLight);
            if (_embeddedMainHost != null) ThemePalette.ApplyToResources(_embeddedMainHost.Resources, isLight);
            if (_embeddedSideHost != null) ThemePalette.ApplyToResources(_embeddedSideHost.Resources, isLight);
            if (_embeddedSettingsHost != null) ThemePalette.ApplyToResources(_embeddedSettingsHost.Resources, isLight);
            ApplyThemeVisuals();
            RebuildMonthGrid();
            RebuildDrawerContent();
        }

        internal void DisposeEmbeddedHost()
        {
            _allowClose = true;
            Cleanup();
            try { Close(); } catch { }
        }

        public void PrepareShutdown()
        {
            _allowClose = true;
            Cleanup();
        }

        private void QuitApp()
        {
            _allowClose = true;
            Close();
            Application.Current?.Shutdown();
        }

        private void Cleanup()
        {
            SystemEvents.UserPreferenceChanged -= OnSystemPreferenceChanged;
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            _savePosTimer.Stop();
            _saveAliasTimer.Stop();
            _toastTimer.Stop();
            _alertTickTimer.Stop();
            _bgSyncTimer.Stop();
            FlushPendingAliasSave();
            SavePhysicalPosition();
            _wndSource?.RemoveHook(WndProc);
            _hotkeys.Dispose();
            _tray?.Dispose();
            _sync.Dispose();
        }

        private void FlushPendingAliasSave()
        {
            if (!_aliasDirty) return;
            _aliasDirty = false;
            SettingsManager.Save(_settings);
        }

        #endregion

        #region Month Grid, Side Drawer & Style 1 Quick-Add

        private HashSet<string> GetVisibleCalendarIdSet() =>
            new HashSet<string>(_settings.Calendars.Where(c => c.Visible).Select(c => c.Id), StringComparer.OrdinalIgnoreCase);

        private void StepMonth(int delta)
        {
            if (_embeddedCompactMode)
            {
                // From the week on screen, which can be another one than the selected day's
                int weekday = (_selectedDate.Date - WeekStart(_selectedDate, _settings.StartWeekOnMonday)).Days;
                _selectedDate = FirstShownDay.AddDays(weekday + delta * 7);
                ShowWholeMonth(_selectedDate);
            }
            else
            {
                var dt = new DateTime(_displayYear, _displayMonth, 1).AddMonths(delta);
                SetShownMonth(dt.Year, dt.Month);
            }
            RebuildMonthGrid();
            RebuildDrawerContent();
            UpdateQuickPlaceholder();
            RebuildParsedStrip();
        }

        /// <summary>Shows a month and keeps the selected day number, or the month's last day if it is shorter.</summary>
        private void SetShownMonth(int year, int month)
        {
            ShowWholeMonth(new DateTime(year, month, 1));
            _selectedDate = new DateTime(year, month, Math.Min(_selectedDate.Day, DateTime.DaysInMonth(year, month)));
        }

        /// <summary>Shows the month of a day from its first week and ends scrolling by weeks.</summary>
        private void ShowWholeMonth(DateTime day)
        {
            _displayYear = day.Year;
            _displayMonth = day.Month;
            _scrollTop = null;
            _wheelRest = 0;
        }

        /// <summary>The first day of the week a day is in.</summary>
        internal static DateTime WeekStart(DateTime day, bool startOnMonday) =>
            day.Date.AddDays(-(startOnMonday ? ((int)day.DayOfWeek + 6) % 7 : (int)day.DayOfWeek));

        /// <summary>The month with the most days in these weeks; the earlier one if two have the same.</summary>
        internal static DateTime MainMonth(DateTime top, int rows) =>
            Enumerable.Range(0, rows * 7).Select(i => top.AddDays(i)).GroupBy(d => new DateTime(d.Year, d.Month, 1))
                .OrderByDescending(g => g.Count()).ThenBy(g => g.Key).First().Key;

        /// <summary>The first day on screen, also when it belongs to the month before.</summary>
        private DateTime FirstShownDay => _scrollTop
            ?? WeekStart(_embeddedCompactMode ? _selectedDate : new DateTime(_displayYear, _displayMonth, 1), _settings.StartWeekOnMonday);

        private bool IsDayShown(DateTime day) =>
            !_embeddedCompactMode && day.Date >= FirstShownDay && day.Date < FirstShownDay.AddDays(_shownRows * 7);

        /// <summary>Moves the days by whole weeks. The number of rows, the selected day and the agenda stay as they are.</summary>
        private void ScrollWeeks(int weeks)
        {
            if (weeks == 0 || _shownRows == 0) return;
            DateTime first = FirstShownDay;
            if (first.Year < FirstPickYear || first.Year > LastPickYear) return;
            DateTime top = first.AddDays(weeks * 7);
            if (top < new DateTime(FirstPickYear, 1, 1) || top.AddDays(_shownRows * 7) > new DateTime(LastPickYear, 12, 31)) return;
            _scrollTop = top;
            DateTime month = MainMonth(top, _shownRows);
            _displayYear = month.Year;
            _displayMonth = month.Month;
            RebuildMonthGrid();
        }

        private bool CanScrollWeeks => _picker == HeaderPicker.None;

        private ScrollViewer OwnScroll => _embeddedMainScroll ?? _mainScroll;

        /// <summary>PopDeck's All Docked board, which scrolls as a whole; null in every other place.</summary>
        private ScrollViewer? HostBoard()
        {
            if (_embeddedMainHost == null) return null;
            for (DependencyObject? el = VisualTreeHelper.GetParent(_embeddedMainHost); el != null; el = VisualTreeHelper.GetParent(el))
                if (el is ScrollViewer board) return board;
            return null;
        }

        private static bool CanMove(ScrollViewer sv, bool down) =>
            down ? sv.VerticalOffset < sv.ScrollableHeight - 0.5 : sv.VerticalOffset > 0.5;

        /// <summary>
        /// The wheel, a touchpad or a finger moves the days week by week. In a card too small to show everything,
        /// the card itself scrolls to its end first, so the Quick-Add row can always be reached.
        /// </summary>
        private void SetUpWeekScrolling()
        {
            _daysGrid.PreviewMouseWheel += (_, e) =>
            {
                if (!CanScrollWeeks || CanMove(OwnScroll, down: e.Delta < 0)) return;
                // The board is being scrolled and the days only passed under the pointer: let it go on
                if (Environment.TickCount64 - _boardMovedAt < BoardScrollPauseMs) return;
                e.Handled = true;
                if (Math.Sign(e.Delta) != Math.Sign(_wheelRest)) _wheelRest = 0;
                _wheelRest += e.Delta; // touchpads send many small steps
                int notches = _wheelRest / Mouse.MouseWheelDeltaForOneLine;
                _wheelRest -= notches * Mouse.MouseWheelDeltaForOneLine;
                ScrollWeeks(-notches);
            };

            DisableTouchGestures(_daysGrid);
            _daysGrid.PreviewTouchDown += (_, e) =>
            {
                if (_daysGrid.AreAnyTouchesCaptured) return; // one finger drags
                _daysGrid.IsManipulationEnabled = CanScrollWeeks;
                _dragFinger = _daysGrid.IsManipulationEnabled ? e.TouchDevice.Id : -1;
                _dragY = e.GetTouchPoint(OwnScroll).Position.Y;
                _dragRest = _dragTotal = 0;
            };
            // The finger's own position is used, because a quick swipe can end before WPF reports any manipulation
            void Follow(TouchEventArgs e)
            {
                if (e.TouchDevice.Id != _dragFinger) return;
                double y = e.GetTouchPoint(OwnScroll).Position.Y;
                DragWeeks(y - _dragY);
                _dragY = y;
            }
            _daysGrid.PreviewTouchMove += (_, e) => Follow(e);
            _daysGrid.PreviewTouchUp += (_, e) => { Follow(e); if (e.TouchDevice.Id == _dragFinger) _dragFinger = -1; };
            _daysGrid.ManipulationStarting += (_, e) =>
            {
                e.ManipulationContainer = OwnScroll;
                e.Mode = ManipulationModes.TranslateY;
                e.Handled = true;
            };
            _daysGrid.ManipulationDelta += (_, e) =>
            {
                e.Handled = true;
                if (e.IsInertial) DragWeeks(e.DeltaManipulation.Translation.Y);
            };
            _daysGrid.ManipulationInertiaStarting += (_, e) =>
            {
                e.Handled = true;
                if (_dragTotal < TapSlopDip)
                {
                    e.Cancel(); // a tap: only a cancelled touch becomes a click on the day
                    return;
                }
                double speed = Math.Clamp(e.InitialVelocities.LinearVelocity.Y, -MaxFlickSpeed, MaxFlickSpeed);
                e.TranslationBehavior.InitialVelocity = new Vector(0, speed);
                e.TranslationBehavior.DesiredDeceleration = 0.003;
            };
        }

        private const double MaxFlickSpeed = 1.0; // DIP per ms: the hardest flick goes on for about 5 weeks
        private const double TapSlopDip = 10;

        /// <summary>Each row the finger moves is one week, so the finger stays on the same day.</summary>
        private void DragWeeks(double dy)
        {
            bool wasTap = _dragTotal < TapSlopDip;
            _dragTotal = Math.Max(_dragTotal, Math.Abs(_dragRest + dy));
            _dragRest += dy;
            if (wasTap && _dragTotal < TapSlopDip) return;

            var card = OwnScroll;
            if (CanMove(card, down: _dragRest < 0))
            {
                double offset = Math.Clamp(card.VerticalOffset - _dragRest, 0, card.ScrollableHeight);
                _dragRest += offset - card.VerticalOffset;
                card.ScrollToVerticalOffset(offset);
                card.UpdateLayout();
                if (CanMove(card, down: _dragRest < 0)) return;
            }
            double rowHeight = _daysGrid.ActualHeight / (_shownRows + 1); // one more for the weekday names
            if (rowHeight < 1) return;
            int rows = (int)Math.Truncate(_dragRest / rowHeight);
            _dragRest -= rows * rowHeight;
            ScrollWeeks(-rows);
        }

        private const int BoardScrollPauseMs = 400;

        /// <summary>
        /// A scroll area keeps the wheel and the finger even with nothing to scroll. On PopDeck's board they are passed on,
        /// so the board also moves with the pointer on this card. Only the days keep them.
        /// </summary>
        private void PassScrollingToHostBoard(ScrollViewer own)
        {
            _mainViewGrid.MouseWheel += (_, e) =>
            {
                if (e.Handled || CanMove(own, down: e.Delta < 0) || HostBoard() is not { } board) return;
                e.Handled = true;
                board.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent, Source = own });
            };
            ScrollViewer? watched = null;
            void OnBoardScrolled(object sender, ScrollChangedEventArgs e)
            {
                if (ReferenceEquals(e.OriginalSource, sender) && e.VerticalChange != 0) _boardMovedAt = Environment.TickCount64;
            }
            void Watch(ScrollViewer? board)
            {
                if (watched != null) watched.ScrollChanged -= OnBoardScrolled;
                watched = board;
                if (watched != null) watched.ScrollChanged += OnBoardScrolled;
            }
            own.Loaded += (_, _) => Watch(HostBoard());
            own.Unloaded += (_, _) => Watch(null);
            own.PreviewTouchDown += (_, _) =>
                own.PanningMode = own.ScrollableHeight < 0.5 && HostBoard() != null ? PanningMode.None : PanningMode.VerticalOnly;
        }

        private enum HeaderPicker { None, Months, Years }

        private const int FirstPickYear = 1900, LastPickYear = 2199, YearsPerPage = 12;

        /// <summary>Pages of 12 years that always start at the same years, such as 2020 to 2031.</summary>
        internal static int YearPageStart(int year) => year - (((year - 2020) % YearsPerPage) + YearsPerPage) % YearsPerPage;

        /// <summary>The arrows and the scroll wheel move by what is shown: months, years or pages of years.</summary>
        private void StepHeader(int delta)
        {
            switch (_picker)
            {
                case HeaderPicker.Months:
                    _pickerYear = Math.Clamp(_pickerYear + delta, FirstPickYear, LastPickYear);
                    RebuildPicker();
                    break;
                case HeaderPicker.Years:
                    _pickerPageStart = Math.Clamp(_pickerPageStart + delta * YearsPerPage, YearPageStart(FirstPickYear), YearPageStart(LastPickYear));
                    RebuildPicker();
                    break;
                default:
                    StepMonth(delta);
                    break;
            }
        }

        /// <summary>Days, then the months of a year, then a page of years, and back to the months.</summary>
        private void OnMonthTitleClicked()
        {
            if (_picker == HeaderPicker.Months)
            {
                _pickerPageStart = YearPageStart(_pickerYear);
                _picker = HeaderPicker.Years;
            }
            else
            {
                if (_picker == HeaderPicker.None) _pickerYear = Math.Clamp(_displayYear, FirstPickYear, LastPickYear);
                _picker = HeaderPicker.Months;
            }
            RebuildPicker(focusCurrent: true);
        }

        private void ClosePicker()
        {
            if (_picker == HeaderPicker.None) return;
            bool hadFocus = _pickerGrid.IsKeyboardFocusWithin;
            _picker = HeaderPicker.None;
            _daysGrid.Visibility = Visibility.Visible;
            _pickerGrid.Visibility = Visibility.Collapsed;
            _pickerGrid.Children.Clear();
            UpdateMonthTitle();
            if (hadFocus) _monthTitleBtn.Focus();
        }

        private void RebuildPicker(bool focusCurrent = false)
        {
            UpdateMonthTitle();
            focusCurrent |= _pickerGrid.IsKeyboardFocusWithin;
            _pickerGrid.Children.Clear();
            // PopDeck's compact view shows one week, which leaves room for two rows
            _pickerGrid.Rows = _embeddedCompactMode ? 2 : 4;
            _pickerGrid.Columns = _embeddedCompactMode ? 6 : 3;
            DateTime today = DateTime.Today;

            for (int i = 0; i < 12; i++)
            {
                NamedButton btn;
                if (_picker == HeaderPicker.Months)
                {
                    int month = i + 1, year = _pickerYear;
                    var first = new DateTime(year, month, 1);
                    btn = CreatePickerButton(first.ToString("MMM", CultureInfo.InvariantCulture), first.ToString("MMMM yyyy", CultureInfo.InvariantCulture),
                        isSel: year == _displayYear && month == _displayMonth, isNow: year == today.Year && month == today.Month);
                    btn.Click += (_, _) =>
                    {
                        SetShownMonth(year, month);
                        ClosePicker();
                        RebuildMonthGrid();
                        RebuildDrawerContent();
                        UpdateQuickPlaceholder();
                        RebuildParsedStrip();
                    };
                }
                else
                {
                    int year = _pickerPageStart + i;
                    string text = year.ToString(CultureInfo.InvariantCulture);
                    btn = CreatePickerButton(text, text, isSel: year == _pickerYear, isNow: year == today.Year);
                    btn.IsEnabled = year is >= FirstPickYear and <= LastPickYear;
                    btn.Opacity = btn.IsEnabled ? 1.0 : 0.26;
                    btn.Click += (_, _) =>
                    {
                        _pickerYear = year;
                        _picker = HeaderPicker.Months;
                        RebuildPicker(focusCurrent: true);
                    };
                }
                _pickerGrid.Children.Add(btn);
            }
            _pickerGrid.Visibility = Visibility.Visible;
            _daysGrid.Visibility = Visibility.Hidden; // still takes its space

            if (focusCurrent)
            {
                var buttons = _pickerGrid.Children.OfType<NamedButton>().Where(b => b.IsEnabled).ToList();
                (buttons.FirstOrDefault(b => b.SpokenName().Contains("selected", StringComparison.Ordinal)) ?? buttons.FirstOrDefault())?.Focus();
            }
        }

        private NamedButton CreatePickerButton(string text, string spoken, bool isSel, bool isNow)
        {
            var label = new TextBlock
            {
                Text = text,
                FontFamily = UiFont,
                FontSize = _embeddedCompactMode ? 11.5 : 13.5,
                FontWeight = isSel || isNow ? FontWeights.Bold : FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            Typography.SetNumeralAlignment(label, FontNumeralAlignment.Tabular);
            BindRes(label, TextBlock.ForegroundProperty, isSel ? "BrushAccentFg" : "BrushDayInk");
            var btn = CreateRoundedButton(label, cornerRadius: 6, padding: new Thickness(0));
            btn.Margin = new Thickness(1);
            ApplyCellState(btn, isSel, isNow);
            AutomationProperties.SetName(btn, spoken + (isNow ? ", now" : string.Empty) + (isSel ? ", selected" : string.Empty));
            return btn;
        }

        /// <summary>Selected: filled. Today, this month or this year: outlined.</summary>
        private static void ApplyCellState(Button btn, bool isSel, bool isNow)
        {
            btn.BorderThickness = new Thickness(isNow && !isSel ? 1.5 : 1);
            if (isSel || isNow)
            {
                BindRes(btn, Control.BackgroundProperty, isSel ? "BrushAccent" : "BrushAccentBg");
                BindRes(btn, Control.BorderBrushProperty, "BrushAccent");
            }
            else
            {
                btn.Background = Brushes.Transparent;
                btn.BorderBrush = Brushes.Transparent;
            }
        }

        private void UpdateMonthTitle()
        {
            if (_monthTitleBtn == null) return;
            string title, below, tip, unit;
            switch (_picker)
            {
                case HeaderPicker.Months:
                    title = _pickerYear.ToString(CultureInfo.InvariantCulture);
                    below = "Pick a month";
                    tip = "Pick a year";
                    unit = "year";
                    break;
                case HeaderPicker.Years:
                    title = $"{_pickerPageStart}–{_pickerPageStart + YearsPerPage - 1}";
                    below = "Pick a year";
                    tip = "Back to months";
                    unit = "12 years";
                    break;
                default:
                    var shown = new DateTime(_displayYear, _displayMonth, 1);
                    title = shown.ToString("MMMM", CultureInfo.InvariantCulture);
                    below = string.Join("\u200A", shown.ToString("yyyy", CultureInfo.InvariantCulture).ToCharArray());
                    tip = "Pick a month or year";
                    unit = _embeddedCompactMode ? "week" : "month";
                    break;
            }
            _monthTitleText.Text = title;
            _monthYearText.Text = below;
            _monthTitleBtn.ToolTip = tip;
            string spoken = _picker == HeaderPicker.None ? $"{title} {_displayYear}" : title;
            AutomationProperties.SetName(_monthTitleBtn, $"{spoken}, {char.ToLowerInvariant(tip[0])}{tip[1..]}");
            _prevBtn.ToolTip = $"Previous {unit}";
            _nextBtn.ToolTip = $"Next {unit}";
        }

        private bool IsAgendaOpen => _isEmbeddedHost ? _embeddedSideHost?.IsVisible == true : _drawerOpen;

        /// <summary>
        /// True for the second half of a double-click on the same day, which must not undo the first half.
        /// Timed here because opening the agenda can move the window, and then Windows no longer counts a double-click.
        /// </summary>
        private bool IsDoubleClickOnDay(DateTime day)
        {
            long now = Environment.TickCount64;
            bool isDouble = _lastDayClick.Day == day && now - _lastDayClick.At < GetDoubleClickTime();
            _lastDayClick = (day, now);
            return isDouble;
        }

        private void OnDayClicked(DateTime day)
        {
            if (IsDoubleClickOnDay(day)) return;
            if (IsAgendaOpen && day == _selectedDate.Date)
            {
                ToggleDrawer(forceOpen: false);
                return;
            }

            _selectedDate = day;
            if (_embeddedCompactMode) ShowWholeMonth(day);
            if (!_drawerOpen) ToggleDrawer(forceOpen: true);
            RebuildMonthGrid();
            RebuildDrawerContent();
            UpdateQuickPlaceholder();
            RebuildParsedStrip();
        }

        /// <summary>Goes to today; closes the agenda only when today is already what is shown.</summary>
        private void OnTodayTileClicked()
        {
            DateTime today = DateTime.Today;
            if (IsDoubleClickOnDay(today)) return;
            bool showsToday = _selectedDate.Date == today && _displayYear == today.Year && _displayMonth == today.Month
                && _scrollTop == null && _picker == HeaderPicker.None && !_settingsOpen;
            if (IsAgendaOpen && showsToday) ToggleDrawer(forceOpen: false);
            else JumpToTodayAndOpenDrawer();
        }

        private void JumpToTodayAndOpenDrawer()
        {
            ClosePicker();
            DateTime today = DateTime.Today;
            ShowWholeMonth(today);
            _selectedDate = today;
            if (_settingsOpen) ToggleSettings(forceOpen: false);
            if (!_drawerOpen) ToggleDrawer(forceOpen: true);
            RebuildMonthGrid();
            RebuildDrawerContent();
            UpdateQuickPlaceholder();
            RebuildParsedStrip();
        }

        private void UpdateTodayHeroHeader()
        {
            DateTime today = DateTime.Today;
            var (dayAccent, dayFg) = ThemePalette.GetWeekdayTileBrushes(today.DayOfWeek, _isLightTheme);
            if (_todayTileHeaderBand != null)
                _todayTileHeaderBand.Background = dayAccent;
            if (_todayTileBtn != null)
                _todayTileBtn.BorderBrush = dayAccent;
            if (_todayTileDow != null)
            {
                _todayTileDow.Text = today.ToString("ddd", CultureInfo.InvariantCulture).ToUpperInvariant();
                _todayTileDow.Foreground = dayFg;
            }
            if (_todayTileDay != null)
                _todayTileDay.Text = today.Day.ToString(CultureInfo.InvariantCulture);

            UpdateMonthTitle();
        }

        private void ToggleCalendarVisibility(ConnectedCalendar cal, bool rebuildSettings)
        {
            if (cal.Visible && _settings.Calendars.Count(c => c.Visible) <= 1)
            {
                ShowToast("At least one calendar must stay visible");
                return;
            }
            cal.Visible = !cal.Visible;
            SettingsManager.Save(_settings);
            if (rebuildSettings) RebuildSettingsCalendarList();
            RebuildMonthGrid();
            RebuildDrawerContent();
            UpdateUpcomingAlertUi();
        }

        private void RebuildMonthCalendarsLegend()
        {
            if (_monthCalendarsLegend == null) return;
            _monthCalendarsLegend.Children.Clear();
            foreach (var cal in _settings.Calendars)
            {
                var item = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                item.Children.Add(new Ellipse
                {
                    Width = 6.5,
                    Height = 6.5,
                    Fill = ThemePalette.BrushFromHex(cal.ColorHex),
                    Margin = new Thickness(0, 0, 4, 0),
                    VerticalAlignment = VerticalAlignment.Center
                });
                var lbl = new TextBlock
                {
                    Text = cal.Alias,
                    FontFamily = UiFont,
                    FontSize = 10.5,
                    FontWeight = cal.Visible ? FontWeights.Medium : FontWeights.Normal,
                    VerticalAlignment = VerticalAlignment.Center
                };
                BindRes(lbl, TextBlock.ForegroundProperty, cal.Visible ? "BrushTextPrimary" : "BrushTextSecondary");
                item.Children.Add(lbl);

                var btn = CreateRoundedButton(item, cornerRadius: 5, padding: new Thickness(3, 1, 3, 1));
                btn.Margin = new Thickness(3, 0, 0, 0);
                btn.Background = Brushes.Transparent;
                btn.BorderBrush = Brushes.Transparent;
                btn.Opacity = cal.Visible ? 1.0 : 0.42;
                btn.ToolTip = cal.Visible ? $"{cal.Alias} ({cal.AccountEmail}) · Click to hide" : $"{cal.Alias} (hidden) · Click to show";
                AutomationProperties.SetName(btn, $"Show {cal.Alias} calendar");
                btn.IsOn = cal.Visible;
                var capturedCal = cal;
                btn.Click += (_, _) => ToggleCalendarVisibility(capturedCal, rebuildSettings: false);
                _monthCalendarsLegend.Children.Add(btn);
            }
        }

        /// <summary>Google and Outlook events further away are loaded when their month is opened.</summary>
        private void LoadShownMonth()
        {
            var month = new DateTime(_displayYear, _displayMonth, 1);
            if (month == _lastShownMonth) return;
            _lastShownMonth = month;
            if (_backgroundServicesStarted || _embeddedMainHost != null) _ = _sync.EnsureMonthLoadedAsync(month);

            string? note = _sync.FarMonthNote(month);
            if (note != null && note != _lastFarMonthNote) ShowToast(note, plainToastMs: 4500);
            _lastFarMonthNote = note;
        }

        private void RebuildMonthGrid()
        {
            UpdateTodayHeroHeader();
            RebuildMonthCalendarsLegend();
            LoadShownMonth();
            bool keepFocus = _daysGrid.IsKeyboardFocusWithin; // the clicked day is about to be redrawn
            int focusIndex = keepFocus && Keyboard.FocusedElement is UIElement focused ? _daysGrid.Children.IndexOf(focused) : -1;
            _daysGrid.Children.Clear();

            string[] headers = _settings.StartWeekOnMonday
                ? new[] { "MO", "TU", "WE", "TH", "FR", "SA", "SU" }
                : new[] { "SU", "MO", "TU", "WE", "TH", "FR", "SA" };

            foreach (string w in headers)
            {
                bool isWeekendCol = w == "SA" || w == "SU";
                var tb = new TextBlock
                {
                    Text = w,
                    FontFamily = UiFont,
                    FontSize = 9.5,
                    FontWeight = FontWeights.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 0, 3),
                    Opacity = isWeekendCol ? 0.82 : 0.58
                };
                BindRes(tb, TextBlock.ForegroundProperty, isWeekendCol ? "BrushWeekendText" : "BrushTextSecondary");
                _daysGrid.Children.Add(tb);
            }

            DateTime today = DateTime.Today;
            DateTime top = FirstShownDay;
            if (_embeddedCompactMode) _shownRows = 1; // PopDeck's compact card
            else if (_scrollTop == null)
                _shownRows = ((new DateTime(_displayYear, _displayMonth, 1) - top).Days + DateTime.DaysInMonth(_displayYear, _displayMonth) + 6) / 7;
            var cells = Enumerable.Range(0, _shownRows * 7).Select(i => top.AddDays(i))
                .Select(d => (Date: d, Outside: d.Month != _displayMonth)).ToList();

            // Prominent responsive day numbers: 13.5 pt SemiBold (14 pt Bold Today/Selected) at 380xAuto,
            // scaling smoothly up to 17.5 pt as the card is widened or stretched taller.
            double widthBoost = Math.Max(0.0, (_settings.WidthDip - 380.0) / 55.0);
            double heightBoost = _settings.CustomHeightDip.HasValue
                ? Math.Max(0.0, (_settings.CustomHeightDip.Value - 310.0) / 45.0)
                : 0.0;
            double respBoost = Math.Min(4.0, Math.Max(widthBoost, heightBoost));
            double baseNumSize = Math.Round(13.5 + respBoost, 1);
            double highlightNumSize = Math.Round(baseNumSize + 0.5, 1);
            double cellH = Math.Round(29.0 + respBoost * 2.4);

            foreach (var cell in cells)
            {
                bool isSel = cell.Date == _selectedDate.Date;
                bool isToday = cell.Date == today;
                bool isWeekend = cell.Date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
                var dots = _sync.GetDotColorsForDate(cell.Date, _settings.Calendars);

                var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
                var num = new TextBlock
                {
                    Text = cell.Date.Day.ToString(CultureInfo.InvariantCulture),
                    FontFamily = UiFont,
                    FontSize = isSel || isToday ? highlightNumSize : baseNumSize,
                    FontWeight = (isSel || isToday) ? FontWeights.Bold : (cell.Outside ? FontWeights.Medium : FontWeights.SemiBold),
                    HorizontalAlignment = HorizontalAlignment.Center
                };
                Typography.SetNumeralAlignment(num, FontNumeralAlignment.Tabular);
                string numBrushKey = isSel
                    ? "BrushAccentFg"
                    : (cell.Outside ? "BrushTextSecondary" : (isWeekend ? "BrushWeekendText" : "BrushDayInk"));
                BindRes(num, TextBlock.ForegroundProperty, numBrushKey);
                stack.Children.Add(num);

                var dotRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Height = 5, Margin = new Thickness(0, 1, 0, 0) };
                foreach (string hex in dots)
                {
                    var dEl = new Ellipse { Width = 4.5, Height = 4.5, Margin = new Thickness(1, 0, 1, 0) };
                    if (isSel) BindRes(dEl, Shape.FillProperty, "BrushAccentFg");
                    else dEl.Fill = ThemePalette.BrushFromHex(hex);
                    dotRow.Children.Add(dEl);
                }
                stack.Children.Add(dotRow);

                var btn = CreateRoundedButton(stack, cornerRadius: 6, padding: new Thickness(0));
                btn.Height = cellH;
                btn.Margin = new Thickness(1);
                btn.Opacity = cell.Outside && !isSel ? 0.8 : 1.0;

                ApplyCellState(btn, isSel, isToday);

                int eventCount = dots.Count == 0 ? 0 : _sync.GetEventsForDate(cell.Date, GetVisibleCalendarIdSet()).Count;
                AutomationProperties.SetName(btn, cell.Date.ToString("dddd, MMMM d, yyyy", CultureInfo.InvariantCulture)
                    + (isToday ? ", today" : string.Empty)
                    + (isSel ? ", selected" : string.Empty)
                    + (eventCount == 0 ? string.Empty : eventCount == 1 ? ", 1 event" : $", {eventCount} events"));

                DateTime captured = cell.Date;
                btn.Click += (_, _) => OnDayClicked(captured);

                _daysGrid.Children.Add(btn);
                if (isSel && keepFocus) btn.Focus();
            }
            // The selected day was scrolled away: stay in the same place of the grid
            if (keepFocus && !_daysGrid.IsKeyboardFocusWithin && focusIndex >= 0 && focusIndex < _daysGrid.Children.Count)
                _daysGrid.Children[focusIndex].Focus();
        }

        private void RebuildDrawerContent()
        {
            _drawerDayTitle.Text = _selectedDate.ToString("ddd, MMM d", CultureInfo.InvariantCulture);
            var visIds = GetVisibleCalendarIdSet();
            var events = _sync.GetEventsForDate(_selectedDate, visIds);
            _drawerCountBadge.Text = events.Count.ToString(CultureInfo.InvariantCulture);

            _drawerEventsList.Children.Clear();
            if (events.Count == 0)
            {
                string? farNote = _sync.FarMonthNote(_selectedDate);
                var empty = new TextBlock
                {
                    Text = $"No schedules on {_selectedDate:MMM d}.\n" + (farNote ?? "Type in the bottom bar to add one."),
                    FontFamily = UiFont,
                    FontSize = 11.5,
                    TextAlignment = TextAlignment.Center,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(8, 28, 8, 8)
                };
                BindRes(empty, TextBlock.ForegroundProperty, "BrushTextSecondary");
                _drawerEventsList.Children.Add(empty);
            }
            else
            {
                foreach (var ev in events)
                {
                    _drawerEventsList.Children.Add(CreateAgendaEventRow(ev, visIds));
                }
            }

            _drawerLegendPanel.Children.Clear();
            foreach (var cal in _settings.Calendars.Where(c => c.Visible))
            {
                var item = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
                item.Children.Add(new Ellipse { Width = 7, Height = 7, Fill = ThemePalette.BrushFromHex(cal.ColorHex), Margin = new Thickness(0, 0, 4, 0) });
                var lbl = new TextBlock { Text = cal.Alias, FontFamily = UiFont, FontSize = 10.5 };
                BindRes(lbl, TextBlock.ForegroundProperty, "BrushTextSecondary");
                item.Children.Add(lbl);
                _drawerLegendPanel.Children.Add(item);
            }
        }

        private Border CreateAgendaEventRow(CalendarEvent ev, ISet<string> visIds)
        {
            var rowBorder = new Border
            {
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 6, 6, 6),
                Margin = new Thickness(0, 0, 0, 5)
            };
            BindRes(rowBorder, Border.BackgroundProperty, "BrushControlBg");
            BindRes(rowBorder, Border.BorderBrushProperty, "BrushSectionBorder");

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var visibleEvCals = ev.CalendarIds
                .Where(id => visIds.Contains(id))
                .Select(cid => _settings.Calendars.FirstOrDefault(c => string.Equals(c.Id, cid, StringComparison.OrdinalIgnoreCase)))
                .Where(c => c != null)
                .Cast<ConnectedCalendar>()
                .ToList();
            bool isReadOnlyEv = visibleEvCals.Count > 0 && visibleEvCals.All(c => c.IsReadOnly);

            var dots = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0) };
            foreach (var cal in visibleEvCals)
            {
                dots.Children.Add(new Ellipse { Width = 7, Height = 7, Fill = ThemePalette.BrushFromHex(cal.ColorHex), Margin = new Thickness(0, 0, 2, 0), ToolTip = cal.Alias });
            }
            Grid.SetColumn(dots, 0);
            grid.Children.Add(dots);

            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var title = new TextBlock
            {
                Text = ev.Title,
                FontFamily = UiFont,
                FontSize = 12,
                FontWeight = FontWeights.Medium,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            BindRes(title, TextBlock.ForegroundProperty, "BrushTextPrimary");
            info.Children.Add(title);

            string timeText = ev.IsAllDay
                ? "All day"
                : $"{NaturalTimeParser.FormatTimeRange((int)ev.StartLocal.TimeOfDay.TotalMinutes, (int)ev.EndLocal.TimeOfDay.TotalMinutes)} · {NaturalTimeParser.FormatDuration(ev.DurationMinutes)}";
            var sub = new TextBlock { Text = timeText, FontFamily = UiFont, FontSize = 10.5 };
            Typography.SetNumeralAlignment(sub, FontNumeralAlignment.Tabular);
            BindRes(sub, TextBlock.ForegroundProperty, "BrushTextSecondary");
            info.Children.Add(sub);

            Grid.SetColumn(info, 1);
            grid.Children.Add(info);

            if (isReadOnlyEv)
            {
                string tagText = visibleEvCals[0].Provider == CalendarProvider.Holidays ? "Holiday" : "Read-only";
                var roTag = new Border
                {
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(5, 1.5, 5, 1.5),
                    Margin = new Thickness(6, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                BindRes(roTag, Border.BackgroundProperty, "BrushSectionBg");
                var roLbl = new TextBlock { Text = tagText, FontFamily = UiFont, FontSize = 9.5 };
                BindRes(roLbl, TextBlock.ForegroundProperty, "BrushTextSecondary");
                roTag.Child = roLbl;
                Grid.SetColumn(roTag, 2);
                grid.Children.Add(roTag);
            }
            else
            {
                var delLbl = new TextBlock { Text = "×", FontFamily = UiFont, FontSize = 13 };
                BindRes(delLbl, TextBlock.ForegroundProperty, "BrushTextSecondary");
                var delBtn = CreateRoundedButton(delLbl, cornerRadius: 5, padding: new Thickness(5, 1, 5, 1));
                delBtn.Background = Brushes.Transparent;
                delBtn.BorderBrush = Brushes.Transparent;
                AutomationProperties.SetName(delBtn, $"Delete {ev.Title}");
                delBtn.ToolTip = ev.CalendarIds.Count > 1 ? "Delete from all its calendars" : "Delete event";
                var captured = ev;
                delBtn.Click += (_, _) => _ = DeleteEventWithUndoAsync(captured);
                Grid.SetColumn(delBtn, 2);
                grid.Children.Add(delBtn);
            }

            rowBorder.Child = grid;
            return rowBorder;
        }

        private void UpdateQuickPlaceholder()
        {
            if (_quickPlaceholder == null) return;
            _quickPlaceholder.Text = $"Quick add {_selectedDate:MMM d}: Dentist {(NaturalTimeParser.Use24Hour ? "14:30" : "2:30pm")} 1h…";
        }

        private void OnQuickInputChanged()
        {
            bool hasText = !string.IsNullOrWhiteSpace(_quickInputBox.Text);
            _quickPlaceholder.Visibility = hasText ? Visibility.Collapsed : Visibility.Visible;
            _quickClearBtn.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;
            BindRes(_quickInputBorder, Border.BorderBrushProperty, hasText ? "BrushAccent" : "BrushControlBorder");
            if (!hasText)
            {
                _overrideStartMin = null;
                _overrideDurMin = null;
                _overrideCalIds = null;
                _timePickerOpen = false;
                _calPickerOpen = false;
            }
            RebuildParsedStrip();
        }

        private void ClearQuickAdd()
        {
            _overrideStartMin = null;
            _overrideDurMin = null;
            _overrideCalIds = null;
            _timePickerOpen = false;
            _calPickerOpen = false;
            _quickInputBox.Text = string.Empty;
            RebuildParsedStrip();
        }

        private ParsedScheduleDraft CurrentDraft() => NaturalTimeParser.Parse(
            _quickInputBox.Text,
            _selectedDate,
            DateTime.Now,
            _settings.Calendars,
            _settings.DefaultNoTimeMode,
            _overrideStartMin,
            _overrideDurMin,
            _overrideCalIds);

        private void RebuildParsedStrip()
        {
            if (_parsedCardBorder == null) return;
            if (_settingsOpen || string.IsNullOrWhiteSpace(_quickInputBox.Text))
            {
                _parsedCardBorder.Visibility = Visibility.Collapsed;
                return;
            }

            var writableCals = GetWritableCalendars();
            var draft = CurrentDraft();
            var selectedCals = draft.TargetCalendarIds
                .Select(id => writableCals.FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase)))
                .Where(c => c != null)
                .Cast<ConnectedCalendar>()
                .ToList();
            if (selectedCals.Count == 0 && writableCals.Count > 0)
                selectedCals.Add(writableCals[0]);

            var firstColorHex = selectedCals.Count > 0 ? selectedCals[0].ColorHex : "#60CDFF";
            var firstBrush = ThemePalette.BrushFromHex(firstColorHex);
            var firstTint = ThemePalette.BrushFromHex(firstColorHex, alpha: 42);
            bool isMulti = selectedCals.Count > 1;
            bool allSelected = selectedCals.Count == writableCals.Count && writableCals.Count > 1;

            _parsedCardHost.Children.Clear();

            var container = new Grid();
            container.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3.5) });
            container.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            // Left 3.5px accent stripe (solid or vertical gradient when multiple calendars selected)
            Brush stripeBrush;
            if (isMulti)
            {
                var grad = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
                for (int i = 0; i < selectedCals.Count; i++)
                {
                    double off = selectedCals.Count == 1 ? 0 : (double)i / (selectedCals.Count - 1);
                    grad.GradientStops.Add(new GradientStop(ThemePalette.BrushFromHex(selectedCals[i].ColorHex).Color, off));
                }
                stripeBrush = grad;
            }
            else stripeBrush = firstBrush;

            var stripe = new Border { Background = stripeBrush, CornerRadius = new CornerRadius(10, 0, 0, 10) };
            Grid.SetColumn(stripe, 0);
            container.Children.Add(stripe);

            var content = new StackPanel { Margin = new Thickness(9, 8, 9, 8) };

            // ROW 1: Parsed Title + Single Smart Calendar Pill (v1.1)
            var row1 = new Grid();
            row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row1.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var titleTb = new TextBlock
            {
                Text = draft.Title,
                FontFamily = UiFont,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            BindRes(titleTb, TextBlock.ForegroundProperty, "BrushTextPrimary");
            Grid.SetColumn(titleTb, 0);
            row1.Children.Add(titleTb);

            var pillContent = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            foreach (var c in selectedCals.Take(3))
            {
                pillContent.Children.Add(new Ellipse { Width = 6, Height = 6, Fill = ThemePalette.BrushFromHex(c.ColorHex), Margin = new Thickness(0, 0, 3, 0) });
            }
            string pillText = allSelected
                ? "All"
                : (selectedCals.Count == 1 ? selectedCals[0].Alias : $"{selectedCals.Count} cals");
            var pillLbl = new TextBlock
            {
                Text = writableCals.Count >= 3 ? $"{pillText} ▾" : pillText,
                FontFamily = UiFont,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold
            };
            if (isMulti) BindRes(pillLbl, TextBlock.ForegroundProperty, "BrushTextPrimary");
            else pillLbl.Foreground = firstBrush;
            pillContent.Children.Add(pillLbl);

            var calPillBtn = CreateRoundedButton(pillContent, cornerRadius: 10, padding: new Thickness(7, 2, 7, 2));
            calPillBtn.Margin = new Thickness(8, 0, 0, 0);
            calPillBtn.Background = isMulti ? (Brush)FindResource("BrushControlBg") : firstTint;
            calPillBtn.BorderBrush = isMulti ? (Brush)FindResource("BrushAccent") : firstBrush;
            calPillBtn.ToolTip = writableCals.Count == 2
                ? "Click to switch: first calendar, second calendar, both"
                : "Click to choose calendars";
            calPillBtn.Click += (_, _) => OnCalendarPillClick();
            Grid.SetColumn(calPillBtn, 1);
            row1.Children.Add(calPillBtn);
            content.Children.Add(row1);

            // Optional inline multi-check row when 3+ writable calendars connected and pill clicked
            if (_calPickerOpen && writableCals.Count >= 3)
            {
                var multiRow = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
                foreach (var cal in writableCals)
                {
                    bool act = draft.TargetCalendarIds.Contains(cal.Id, StringComparer.OrdinalIgnoreCase);
                    var sp = new StackPanel { Orientation = Orientation.Horizontal };
                    sp.Children.Add(new Ellipse { Width = 6, Height = 6, Fill = ThemePalette.BrushFromHex(cal.ColorHex), Opacity = act ? 1.0 : 0.4, Margin = new Thickness(0, 0, 4, 0) });
                    var l = new TextBlock { Text = cal.Alias, FontFamily = UiFont, FontSize = 10.5, FontWeight = act ? FontWeights.SemiBold : FontWeights.Normal };
                    if (act) l.Foreground = ThemePalette.BrushFromHex(cal.ColorHex);
                    else BindRes(l, TextBlock.ForegroundProperty, "BrushTextSecondary");
                    sp.Children.Add(l);

                    var cb = CreateRoundedButton(sp, 6, new Thickness(6, 2, 6, 2));
                    cb.Margin = new Thickness(0, 0, 4, 4);
                    cb.Background = act ? ThemePalette.BrushFromHex(cal.ColorHex, 36) : (Brush)FindResource("BrushControlBg");
                    cb.BorderBrush = act ? ThemePalette.BrushFromHex(cal.ColorHex) : (Brush)FindResource("BrushControlBorder");
                    string cid = cal.Id;
                    cb.Click += (_, _) => ToggleMultiTargetCal(cid);
                    multiRow.Children.Add(cb);
                }

                var allBtnLbl = new TextBlock { Text = "All", FontFamily = UiFont, FontSize = 10.5, FontWeight = FontWeights.SemiBold };
                BindRes(allBtnLbl, TextBlock.ForegroundProperty, allSelected ? "BrushAccentFg" : "BrushTextPrimary");
                var allBtn = CreateRoundedButton(allBtnLbl, 6, new Thickness(7, 2, 7, 2));
                allBtn.Margin = new Thickness(0, 0, 0, 4);
                BindRes(allBtn, Control.BackgroundProperty, allSelected ? "BrushAccent" : "BrushControlBg");
                BindRes(allBtn, Control.BorderBrushProperty, allSelected ? "BrushAccent" : "BrushControlBorder");
                allBtn.Click += (_, _) => { _overrideCalIds = GetWritableCalendars().Select(c => c.Id).ToList(); RebuildParsedStrip(); };
                multiRow.Children.Add(allBtn);

                content.Children.Add(multiRow);
            }

            // ROW 2: Strictly Single-Line Date | Time + Fixed 4-Slot Duration Bar
            var row2 = new Grid { Margin = new Thickness(0, 7, 0, 0) };
            row2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row2.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var metaLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            metaLeft.Children.Add(CreateVectorIcon(GeoCal, 11, "BrushTextSecondary", 1.8));
            var dateTb = new TextBlock
            {
                Text = FormatDraftDate(draft),
                FontFamily = UiFont,
                FontSize = 11.5,
                Margin = new Thickness(4, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            BindRes(dateTb, TextBlock.ForegroundProperty, "BrushTextSecondary");
            metaLeft.Children.Add(dateTb);

            var divLine = new Border { Width = 1, Height = 12, Margin = new Thickness(0, 0, 6, 0) };
            BindRes(divLine, Border.BackgroundProperty, "BrushSectionBorder");
            metaLeft.Children.Add(divLine);

            string timeStr = draft.IsAllDay
                ? "All day"
                : NaturalTimeParser.FormatTimeRange(draft.StartMinutes ?? 540, (draft.StartMinutes ?? 540) + draft.DurationMinutes);

            var timeStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var clkIcon = CreateVectorIcon(GeoClock, 11, "BrushAccent", 1.8);
            clkIcon.Stroke = firstBrush;
            timeStack.Children.Add(clkIcon);
            var timeTb = new TextBlock
            {
                Text = $"{timeStr} ▾",
                FontFamily = UiFont,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = firstBrush,
                Margin = new Thickness(4, 0, 0, 0),
                TextWrapping = TextWrapping.NoWrap
            };
            Typography.SetNumeralAlignment(timeTb, FontNumeralAlignment.Tabular);
            timeStack.Children.Add(timeTb);

            var timeBtn = CreateRoundedButton(timeStack, 6, new Thickness(6, 2, 6, 2));
            timeBtn.Background = draft.IsGuessedTime ? Brushes.Transparent : firstTint;
            timeBtn.BorderBrush = draft.IsGuessedTime ? firstBrush : Brushes.Transparent;
            timeBtn.ToolTip = "Click to change · Scroll to move by 15 minutes";
            timeBtn.Click += (_, _) => { _timePickerOpen = !_timePickerOpen; if (_timePickerOpen) _calPickerOpen = false; RebuildParsedStrip(); };
            timeBtn.PreviewMouseWheel += (_, e) => { NudgeStartTime(e.Delta > 0 ? 15 : -15); e.Handled = true; };
            metaLeft.Children.Add(timeBtn);

            Grid.SetColumn(metaLeft, 0);
            row2.Children.Add(metaLeft);

            // Fixed 4-slot duration bar (30m | 1h | Day | [Custom or ...])
            var durGroupBorder = new Border { CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Padding = new Thickness(2), VerticalAlignment = VerticalAlignment.Center };
            BindRes(durGroupBorder, Border.BackgroundProperty, "BrushControlBg");
            BindRes(durGroupBorder, Border.BorderBrushProperty, "BrushControlBorder");
            var durRow = new StackPanel { Orientation = Orientation.Horizontal };

            foreach (var (mins, label) in new[] { (30, "30m"), (60, "1h"), (0, "Day") })
            {
                int m = mins;
                bool act = draft.DurationMinutes == m;
                var l = new TextBlock { Text = label, FontFamily = UiFont, FontSize = 10.5, FontWeight = act ? FontWeights.SemiBold : FontWeights.Normal };
                if (act) l.Foreground = firstBrush; else BindRes(l, TextBlock.ForegroundProperty, "BrushTextSecondary");
                var b = CreateRoundedButton(l, 4, new Thickness(5, 2, 5, 2));
                b.Background = act ? firstTint : Brushes.Transparent;
                b.BorderBrush = Brushes.Transparent;
                b.Click += (_, _) => { _overrideDurMin = m; RebuildParsedStrip(); };
                durRow.Children.Add(b);
            }

            bool isCustomDur = draft.DurationMinutes != 30 && draft.DurationMinutes != 60 && draft.DurationMinutes != 0;
            var slot4Lbl = new TextBlock
            {
                Text = isCustomDur ? NaturalTimeParser.FormatDuration(draft.DurationMinutes) : "⋯",
                FontFamily = UiFont,
                FontSize = 10.5,
                FontWeight = isCustomDur ? FontWeights.SemiBold : FontWeights.Normal
            };
            if (isCustomDur) slot4Lbl.Foreground = firstBrush;
            else BindRes(slot4Lbl, TextBlock.ForegroundProperty, "BrushTextSecondary");
            var slot4Btn = CreateRoundedButton(slot4Lbl, 4, new Thickness(isCustomDur ? 5 : 4, 2, isCustomDur ? 5 : 4, 2));
            slot4Btn.Background = isCustomDur ? firstTint : Brushes.Transparent;
            slot4Btn.BorderBrush = Brushes.Transparent;
            slot4Btn.ToolTip = "More lengths and start times";
            slot4Btn.Click += (_, _) => { _timePickerOpen = !_timePickerOpen; if (_timePickerOpen) _calPickerOpen = false; RebuildParsedStrip(); };
            durRow.Children.Add(slot4Btn);

            durGroupBorder.Child = durRow;
            Grid.SetColumn(durGroupBorder, 1);
            row2.Children.Add(durGroupBorder);
            content.Children.Add(row2);

            // Expandable 1-Row 5-Duration Strip + 4x2 Quick Start Time Grid
            if (_timePickerOpen)
            {
                var pickerBorder = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Margin = new Thickness(0, 8, 0, 0), Padding = new Thickness(0, 7, 0, 0) };
                BindRes(pickerBorder, Border.BorderBrushProperty, "BrushSectionBorder");
                var pickerStack = new StackPanel();

                // 1-Row Duration Strip (15m | 30m | 1h | 2h | Day)
                var dLine = new Grid { Margin = new Thickness(0, 0, 0, 7) };
                dLine.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                dLine.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var dLbl = new TextBlock { Text = "Duration", FontFamily = UiFont, FontSize = 10.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
                BindRes(dLbl, TextBlock.ForegroundProperty, "BrushTextSecondary");
                Grid.SetColumn(dLbl, 0);
                dLine.Children.Add(dLbl);

                var dGrid = new UniformGrid { Columns = 5 };
                foreach (var (mins, label) in new[] { (15, "15m"), (30, "30m"), (60, "1h"), (120, "2h"), (0, "Day") })
                {
                    int m = mins;
                    bool act = draft.DurationMinutes == m;
                    var tl = new TextBlock { Text = label, FontFamily = UiFont, FontSize = 10.5, FontWeight = act ? FontWeights.SemiBold : FontWeights.Normal, HorizontalAlignment = HorizontalAlignment.Center };
                    BindRes(tl, TextBlock.ForegroundProperty, act ? "BrushAccentFg" : "BrushTextPrimary");
                    var tb = CreateRoundedButton(tl, 5, new Thickness(2, 3, 2, 3));
                    tb.Margin = new Thickness(2, 0, 2, 0);
                    BindRes(tb, Control.BackgroundProperty, act ? "BrushAccent" : "BrushControlBg");
                    BindRes(tb, Control.BorderBrushProperty, act ? "BrushAccent" : "BrushControlBorder");
                    tb.Click += (_, _) => { _overrideDurMin = m; RebuildParsedStrip(); };
                    dGrid.Children.Add(tb);
                }
                Grid.SetColumn(dGrid, 1);
                dLine.Children.Add(dGrid);
                pickerStack.Children.Add(dLine);

                // Start Time Header + -15m / +15m nudge
                var tHdr = new Grid { Margin = new Thickness(0, 0, 0, 5) };
                tHdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                tHdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var tLbl = new TextBlock { Text = "Quick Start Time", FontFamily = UiFont, FontSize = 10.5, VerticalAlignment = VerticalAlignment.Center };
                BindRes(tLbl, TextBlock.ForegroundProperty, "BrushTextSecondary");
                Grid.SetColumn(tLbl, 0);
                tHdr.Children.Add(tLbl);

                var nudgePanel = new StackPanel { Orientation = Orientation.Horizontal };
                foreach (var (delta, label) in new[] { (-15, "−15m"), (15, "+15m") })
                {
                    int d = delta;
                    var nl = new TextBlock { Text = label, FontFamily = UiFont, FontSize = 10.5 };
                    BindRes(nl, TextBlock.ForegroundProperty, "BrushTextPrimary");
                    var nb = CreateRoundedButton(nl, 5, new Thickness(6, 2, 6, 2));
                    nb.Margin = new Thickness(4, 0, 0, 0);
                    BindRes(nb, Control.BackgroundProperty, "BrushControlBg");
                    BindRes(nb, Control.BorderBrushProperty, "BrushControlBorder");
                    nb.Click += (_, _) => NudgeStartTime(d);
                    nudgePanel.Children.Add(nb);
                }
                Grid.SetColumn(nudgePanel, 1);
                tHdr.Children.Add(nudgePanel);
                pickerStack.Children.Add(tHdr);

                // 4x2 Quick Start Time Grid
                var slotsGrid = new UniformGrid { Columns = 4 };
                foreach (int mins in QuickStartSlots)
                {
                    int m = mins;
                    bool act = !draft.IsAllDay && draft.StartMinutes == m;
                    var sl = new TextBlock { Text = NaturalTimeParser.FormatMinutes(m), FontFamily = UiFont, FontSize = 11, FontWeight = act ? FontWeights.SemiBold : FontWeights.Normal, HorizontalAlignment = HorizontalAlignment.Center };
                    Typography.SetNumeralAlignment(sl, FontNumeralAlignment.Tabular);
                    BindRes(sl, TextBlock.ForegroundProperty, act ? "BrushAccentFg" : "BrushTextPrimary");
                    var sb = CreateRoundedButton(sl, 5, new Thickness(2, 4, 2, 4));
                    sb.Margin = new Thickness(2);
                    BindRes(sb, Control.BackgroundProperty, act ? "BrushAccent" : "BrushControlBg");
                    BindRes(sb, Control.BorderBrushProperty, act ? "BrushAccent" : "BrushControlBorder");
                    sb.Click += (_, _) =>
                    {
                        _overrideStartMin = m;
                        if (_overrideDurMin == 0) _overrideDurMin = 30;
                        _timePickerOpen = false;
                        RebuildParsedStrip();
                    };
                    slotsGrid.Children.Add(sb);
                }
                pickerStack.Children.Add(slotsGrid);
                pickerBorder.Child = pickerStack;
                content.Children.Add(pickerBorder);
            }

            Grid.SetColumn(content, 1);
            container.Children.Add(content);
            _parsedCardHost.Children.Add(container);
            _parsedCardBorder.Visibility = Visibility.Visible;
        }

        /// <summary>"Jan 5", "Jan 5–7", "Jan 30–Feb 2", with the year when it is not this year or the next few months.</summary>
        private static string FormatDraftDate(ParsedScheduleDraft draft)
        {
            DateTime from = draft.TargetDate;
            string text = from.ToString("MMM d", CultureInfo.InvariantCulture);
            DateTime to = from;
            if (draft.IsAllDay && draft.AllDayDays > 1)
            {
                to = from.AddDays(draft.AllDayDays - 1);
                text += "–" + to.ToString(to.Month == from.Month ? "%d" : "MMM d", CultureInfo.InvariantCulture);
            }
            bool farAway = Math.Abs((from - DateTime.Today).TotalDays) > 180 && from.Year != DateTime.Today.Year;
            return farAway ? $"{text}, {to.Year}" : text;
        }

        private List<ConnectedCalendar> GetWritableCalendars() =>
            _settings.Calendars.Where(c => !c.IsReadOnly).ToList();

        private void OnCalendarPillClick()
        {
            var all = GetWritableCalendars().Select(c => c.Id).ToList();
            if (all.Count <= 1) return;
            if (all.Count == 2)
            {
                var cur = CurrentDraft().TargetCalendarIds;
                if (cur.Count == 1 && string.Equals(cur[0], all[0], StringComparison.OrdinalIgnoreCase))
                    _overrideCalIds = new List<string> { all[1] };
                else if (cur.Count == 1 && string.Equals(cur[0], all[1], StringComparison.OrdinalIgnoreCase))
                    _overrideCalIds = new List<string> { all[0], all[1] };
                else
                    _overrideCalIds = new List<string> { all[0] };
                _calPickerOpen = false;
                RebuildParsedStrip();
            }
            else
            {
                _calPickerOpen = !_calPickerOpen;
                if (_calPickerOpen) _timePickerOpen = false;
                RebuildParsedStrip();
            }
        }

        private void ToggleMultiTargetCal(string calId)
        {
            var cur = CurrentDraft().TargetCalendarIds.ToList();
            int idx = cur.FindIndex(id => string.Equals(id, calId, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
            {
                if (cur.Count <= 1) { ShowToast("At least one calendar must stay selected"); return; }
                cur.RemoveAt(idx);
            }
            else cur.Add(calId);
            _overrideCalIds = cur;
            RebuildParsedStrip();
        }

        private void NudgeStartTime(int deltaMinutes)
        {
            var cur = CurrentDraft();
            int baseMin = cur.StartMinutes ?? (9 * 60);
            _overrideStartMin = Math.Clamp(baseMin + deltaMinutes, 0, 23 * 60 + 45);
            if (_overrideDurMin == 0) _overrideDurMin = 30;
            RebuildParsedStrip();
        }

        private async Task CommitQuickAddAsync()
        {
            if (string.IsNullOrWhiteSpace(_quickInputBox.Text))
            {
                _quickInputBox.Focus();
                return;
            }
            var draft = CurrentDraft();
            ClearQuickAdd();
            var created = await _sync.CreateEventAsync(draft);

            ClosePicker();
            if (!IsDayShown(draft.TargetDate)) ShowWholeMonth(draft.TargetDate);
            _selectedDate = draft.TargetDate;
            if (!_drawerOpen) ToggleDrawer(forceOpen: true);

            RebuildMonthGrid();
            RebuildDrawerContent();
            UpdateQuickPlaceholder();
            UpdateUpcomingAlertUi();

            var targets = created.CalendarIds
                .Select(id => _settings.Calendars.FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase)))
                .OfType<ConnectedCalendar>().ToList();
            var notSaved = targets
                .Where(c => c.Provider != CalendarProvider.Local && !created.RemoteEventIds.ContainsKey(c.Id))
                .Select(c => c.Alias).ToList();
            ShowToast(notSaved.Count > 0
                    ? $"\"{created.Title}\" is only on this PC. Couldn't reach {string.Join(" and ", notSaved)}."
                    : $"Added \"{created.Title}\" → {string.Join(" + ", targets.Select(c => c.Alias))}",
                undoPayload: (true, created));
        }

        private async Task DeleteEventWithUndoAsync(CalendarEvent ev)
        {
            // Google and Outlook are told only after the Undo message is gone
            Task sending = _sync.DeleteEventAsync(ev, CalendarSyncService.UndoWindow);
            UpdateUpcomingAlertUi();
            ShowToast($"Deleted \"{ev.Title}\"", undoPayload: (false, ev));
            await sending;
        }

        private async Task UndoLastActionAsync()
        {
            if (!_pendingUndo.HasValue) return;
            var (isAdd, ev) = _pendingUndo.Value;
            _pendingUndo = null;
            _toastBorder.Visibility = Visibility.Collapsed;
            _toastBorder.IsHitTestVisible = false;

            if (isAdd)
            {
                await _sync.DeleteEventAsync(ev);
                ShowToast($"Undid \"{ev.Title}\"");
            }
            else
            {
                if (_sync.TryUndoDelete(ev))
                {
                    ShowToast($"Restored \"{ev.Title}\"");
                }
                else
                {
                    var failed = await _sync.RestoreEventAsync(ev);
                    ShowToast(failed.Count > 0
                        ? $"\"{ev.Title}\" is only on this PC. Couldn't reach {string.Join(" and ", failed)}."
                        : $"Added \"{ev.Title}\" again with its title and time only", plainToastMs: 5000);
                }
            }
            UpdateUpcomingAlertUi();
        }

        private async Task TriggerManualSyncAsync()
        {
            var result = await _sync.SyncAllAsync(forceIcsRefresh: true);
            string names = string.Join(" and ", result.Calendars);
            switch (result.State)
            {
                case SyncState.Synced: ShowToast("Calendars synced"); break;
                case SyncState.Busy: ShowToast("Already syncing…"); break;
                case SyncState.SignInNeeded: ShowToast($"Sign in to {names} again in Settings", plainToastMs: 5000); break;
                default: ShowToast($"Couldn't reach {names}. Showing the last saved events.", plainToastMs: 5000); break;
            }
        }

        private void UpdateUpcomingAlertUi()
        {
            UpdateTodayHeroHeader();
            var vis = GetVisibleCalendarIdSet();
            bool hasAuthError = _settings.Calendars.Any(c => c.NeedsReconnect);
            var alert = _settings.UpcomingAlertEnabled
                ? _sync.GetUpcomingAlert(DateTime.Now, _settings.UpcomingAlertMinutes, vis)
                : null;

            if (alert != null)
            {
                _alertPillText.Text = alert.PillText;
                _alertPillBtn.Visibility = Visibility.Visible;
                BindRes(_statusDot, Shape.FillProperty, "BrushWarning");
                _statusDot.ToolTip = $"Upcoming: {alert.PillText}";
                _tray?.SetUpcomingAlert(alert.PillText);
                if (_isEmbeddedHost)
                {
                    EmbeddedBadgeChanged?.Invoke(2, alert.PillText, $"Upcoming: {alert.PillText}", true);
                }
            }
            else
            {
                _alertPillBtn.Visibility = Visibility.Collapsed;
                BindRes(_statusDot, Shape.FillProperty, hasAuthError ? "BrushError" : "BrushSuccess");
                _statusDot.ToolTip = hasAuthError ? "Sign in to a calendar again in Settings" : "Calendars OK";
                _tray?.SetUpcomingAlert(null);
                if (_isEmbeddedHost)
                {
                    EmbeddedBadgeChanged?.Invoke(
                        hasAuthError ? 3 : 1,
                        null,
                        hasAuthError ? "Sign in to a calendar again" : "Calendars OK",
                        hasAuthError);
                }
            }
        }

        #endregion

        #region Side Drawer & Locked-Height Settings

        private void ToggleDrawer(bool? forceOpen = null)
        {
            if (_isEmbeddedHost)
            {
                bool sideVisible = _embeddedSideHost != null && _embeddedSideHost.IsVisible;
                if (forceOpen == null || (forceOpen.Value && !sideVisible) || (!forceOpen.Value && sideVisible))
                {
                    EmbeddedSideDrawerToggleRequested?.Invoke();
                }
                return;
            }
            bool next = forceOpen ?? !_drawerOpen;
            if (next == _drawerOpen) return;

            _drawerOpen = next;
            _settings.DrawerOpen = next;
            SettingsManager.Save(_settings);

            ApplyDrawerPlacement(animateShift: IsLoaded);
            UpdateHeaderButtonStates();
            if (_drawerOpen) RebuildDrawerContent();
        }

        private void ApplyDrawerPlacement(bool animateShift)
        {
            double uiScale = Math.Max(0.85, _currentScalePercent / 100.0);
            var dpi = _hwnd != IntPtr.Zero ? VisualTreeHelper.GetDpi(this) : new DpiScale(1.0, 1.0);
            double dpiX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
            int shiftPx = (int)Math.Round((_settings.DrawerWidthDip + DrawerGapDip) * uiScale * dpiX);

            if (_drawerOpen)
            {
                RECT beforeRect = default;
                bool hasRect = animateShift && _hwnd != IntPtr.Zero && GetWindowRect(_hwnd, out beforeRect);
                if (hasRect && TryGetActiveMonitorInfo(out MONITORINFOEX mi))
                {
                    int spaceLeft = beforeRect.Left - mi.rcWork.Left;
                    int spaceRight = mi.rcWork.Right - beforeRect.Right;
                    _drawerOnLeft = spaceLeft >= shiftPx || spaceLeft >= spaceRight;
                }

                Grid.SetColumn(_agendaDrawer, _drawerOnLeft ? 0 : 2);
                Grid.SetColumn(_monthCard, _drawerOnLeft ? 2 : 0);
                _colGap.Width = new GridLength(DrawerGapDip);
                _drawerOuterThumb.HorizontalAlignment = _drawerOnLeft ? HorizontalAlignment.Left : HorizontalAlignment.Right;
                _agendaDrawer.Visibility = Visibility.Visible;

                if (hasRect)
                {
                    UpdateLayout();
                    if (_drawerOnLeft && GetWindowRect(_hwnd, out RECT afterRect))
                    {
                        int widthDeltaPx = (afterRect.Right - afterRect.Left) - (beforeRect.Right - beforeRect.Left);
                        int targetX = beforeRect.Left - Math.Max(0, widthDeltaPx);
                        SetWindowPos(_hwnd, IntPtr.Zero, targetX, beforeRect.Top, 0, 0,
                            SwpNoSize | SwpNoZOrder | SwpNoActivate);
                    }
                    ClampToActiveMonitorWorkArea();
                    SavePhysicalPosition();
                }
            }
            else
            {
                bool wasOnLeft = _drawerOnLeft;
                RECT beforeRect = default;
                bool hasRect = animateShift && _hwnd != IntPtr.Zero && GetWindowRect(_hwnd, out beforeRect);

                _agendaDrawer.Visibility = Visibility.Collapsed;
                _colGap.Width = new GridLength(0);
                Grid.SetColumn(_monthCard, 0);
                Grid.SetColumn(_agendaDrawer, 2);

                if (hasRect)
                {
                    UpdateLayout();
                    if (wasOnLeft && GetWindowRect(_hwnd, out RECT afterRect))
                    {
                        int widthDeltaPx = (beforeRect.Right - beforeRect.Left) - (afterRect.Right - afterRect.Left);
                        int targetX = beforeRect.Left + Math.Max(0, widthDeltaPx);
                        SetWindowPos(_hwnd, IntPtr.Zero, targetX, beforeRect.Top, 0, 0,
                            SwpNoSize | SwpNoZOrder | SwpNoActivate);
                    }
                    ClampToActiveMonitorWorkArea();
                    SavePhysicalPosition();
                }
            }
        }

        private void ToggleSettings(bool? forceOpen = null)
        {
            if (_isEmbeddedHost)
            {
                CloseSettingsModal();
                FlushPendingAliasSave();
                EmbeddedCloseSettingsRequested?.Invoke();
                return;
            }
            bool next = forceOpen ?? !_settingsOpen;
            if (next == _settingsOpen) return;
            _settingsOpen = next;
            CloseSettingsModal();

            if (_settingsOpen)
            {
                if (!_settings.CustomHeightDip.HasValue && _mainScroll.ActualHeight > 120)
                    _mainScroll.Height = _mainScroll.ActualHeight;
                _parsedCardBorder.Visibility = Visibility.Collapsed;
                _mainViewGrid.Visibility = Visibility.Collapsed;
                _settingsView.Visibility = Visibility.Visible;
                RebuildSettingsCalendarList();
                UpdateFluentSwitchVisual(_swStartup, SettingsManager.IsStartWithWindowsEnabled());
                UpdateFluentSwitchVisual(_swStartMin, _settings.StartMinimized);
                UpdateScaleUi();
                UpdateThemeButtonsUi();
            }
            else
            {
                FlushPendingAliasSave();
                _settingsView.Visibility = Visibility.Collapsed;
                _mainViewGrid.Visibility = Visibility.Visible;
                _mainScroll.Height = double.NaN;
                RebuildMonthGrid();
                RebuildDrawerContent();
                RebuildParsedStrip();
            }
            UpdateHeaderButtonStates();
        }

        private void OpenSettingsModal(string modal)
        {
            if (!_settingsOpen && !_isEmbeddedHost) return;
            _settingsModal = modal;
            RebuildSettingsOverlay();
        }

        private void CloseSettingsModal()
        {
            if (_settingsModal == null && (_settingsOverlayScrim == null || _settingsOverlayScrim.Visibility == Visibility.Collapsed))
                return;
            _settingsModal = null;
            if (_settingsOverlayScrim != null)
                _settingsOverlayScrim.Visibility = Visibility.Collapsed;
            _settingsOverlayHost?.Children.Clear();
        }

        private static string FormatProviderSubtitle(ConnectedCalendar cal)
        {
            if (cal.NeedsReconnect) return $"{cal.Provider} · Sign in again";
            return cal.Provider switch
            {
                CalendarProvider.Holidays => "Public holidays · Read-only",
                CalendarProvider.IcsUrl => "Calendar link · Read-only",
                CalendarProvider.IcsFile => "Calendar file · Read-only",
                CalendarProvider.Local => "Only on this PC",
                _ => $"{cal.Provider} · Connected"
            };
        }

        private void RebuildSettingsCalendarList()
        {
            if (_settingsCalCountText != null)
                _settingsCalCountText.Text = $"{_settings.Calendars.Count} linked";

            _settingsCalendarsPanel.Children.Clear();
            foreach (var cal in _settings.Calendars.ToList())
            {
                var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(62) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var calBrush = ThemePalette.BrushFromHex(cal.ColorHex);
                var chkBtn = CreateRoundedButton(cal.Visible ? CreateVectorIcon(GeoCheck, 11, "BrushAccentFg", 2.5) : new Border(), 5, new Thickness(0));
                chkBtn.Width = 18; chkBtn.Height = 18;
                chkBtn.Margin = new Thickness(0, 0, 5, 0);
                chkBtn.Background = cal.Visible ? calBrush : Brushes.Transparent;
                chkBtn.BorderBrush = cal.Visible ? calBrush : (Brush)FindResource("BrushCardBorder");
                AutomationProperties.SetName(chkBtn, $"Show {cal.Alias} calendar");
                chkBtn.IsOn = cal.Visible;
                chkBtn.ToolTip = cal.Visible ? "Hide calendar" : "Show calendar";
                string cid = cal.Id;
                chkBtn.Click += (_, _) => ToggleCalendarVisibility(cal, rebuildSettings: true);
                Grid.SetColumn(chkBtn, 0);
                row.Children.Add(chkBtn);

                // Clickable dot color swatch trigger (opens floating popover)
                var dotInner = new Ellipse
                {
                    Width = 9,
                    Height = 9,
                    Fill = calBrush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                var colorBtn = CreateRoundedButton(dotInner, 9, new Thickness(0));
                colorBtn.Width = 18;
                colorBtn.Height = 18;
                colorBtn.Margin = new Thickness(0, 0, 6, 0);
                colorBtn.Background = Brushes.Transparent;
                BindRes(colorBtn, Control.BorderBrushProperty, "BrushSectionBorder");
                colorBtn.ToolTip = "Choose calendar dot color";
                AutomationProperties.SetName(colorBtn, $"Choose color for {cal.Alias}");
                colorBtn.Click += (_, _) => OpenSettingsModal($"color:{cid}");
                Grid.SetColumn(colorBtn, 1);
                row.Children.Add(colorBtn);

                var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
                var emailTb = new TextBlock { Text = cal.AccountEmail, FontFamily = UiFont, FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis };
                BindRes(emailTb, TextBlock.ForegroundProperty, cal.Visible ? "BrushTextPrimary" : "BrushTextSecondary");
                var subTb = new TextBlock { Text = FormatProviderSubtitle(cal), FontFamily = UiFont, FontSize = 10 };
                BindRes(subTb, TextBlock.ForegroundProperty, cal.NeedsReconnect ? "BrushError" : "BrushTextSecondary");
                info.Children.Add(emailTb);
                info.Children.Add(subTb);
                Grid.SetColumn(info, 2);
                row.Children.Add(info);

                var aliasBox = new TextBox
                {
                    Text = cal.Alias,
                    FontFamily = UiFont,
                    FontSize = 11,
                    MaxLength = 12,
                    Padding = new Thickness(4, 3, 4, 3),
                    BorderThickness = new Thickness(1),
                    TextAlignment = TextAlignment.Center,
                    VerticalContentAlignment = VerticalAlignment.Center,
                    ToolTip = cal.IsReadOnly ? "Short name shown next to the color dots" : "Short name. Type @name to add an event to this calendar"
                };
                AutomationProperties.SetName(aliasBox, $"Short name for {cal.AccountEmail}");
                BindRes(aliasBox, Control.BackgroundProperty, "BrushSectionBg");
                BindRes(aliasBox, Control.BorderBrushProperty, "BrushControlBorder");
                BindRes(aliasBox, Control.ForegroundProperty, "BrushTextPrimary");
                BindRes(aliasBox, TextBoxBase.CaretBrushProperty, "BrushTextPrimary");
                aliasBox.TextChanged += (_, _) =>
                {
                    cal.Alias = string.IsNullOrWhiteSpace(aliasBox.Text) ? cal.Provider.ToString() : aliasBox.Text.Trim();
                    _aliasDirty = true;
                    _saveAliasTimer.Stop();
                    _saveAliasTimer.Start();
                    RebuildMonthCalendarsLegend();
                    RebuildDrawerContent();
                };
                aliasBox.LostFocus += (_, _) =>
                {
                    _saveAliasTimer.Stop();
                    FlushPendingAliasSave();
                };
                Grid.SetColumn(aliasBox, 3);
                row.Children.Add(aliasBox);

                if (cal.IsReadOnly)
                {
                    var lockBadge = new TextBlock
                    {
                        Text = "🔒",
                        FontSize = 10,
                        Opacity = 0.65,
                        Width = 20,
                        TextAlignment = TextAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        ToolTip = "Read-only: new events can't be added here"
                    };
                    BindRes(lockBadge, TextBlock.ForegroundProperty, "BrushTextSecondary");
                    Grid.SetColumn(lockBadge, 4);
                    row.Children.Add(lockBadge);
                }
                else
                {
                    var starLbl = new TextBlock { Text = cal.DefaultTarget ? "★" : "☆", FontSize = 13 };
                    BindRes(starLbl, TextBlock.ForegroundProperty, cal.DefaultTarget ? "BrushWarning" : "BrushTextSecondary");
                    var starBtn = CreateRoundedButton(starLbl, 5, new Thickness(4, 1, 4, 1));
                    starBtn.Background = Brushes.Transparent; starBtn.BorderBrush = Brushes.Transparent;
                    starBtn.ToolTip = "Default calendar for new events";
                    AutomationProperties.SetName(starBtn, $"Add new events to {cal.Alias}");
                    starBtn.IsOn = cal.DefaultTarget;
                    starBtn.Click += (_, _) =>
                    {
                        if (cal.DefaultTarget && _settings.Calendars.Count(c => !c.IsReadOnly && c.DefaultTarget) <= 1) return;
                        cal.DefaultTarget = !cal.DefaultTarget;
                        SettingsManager.Save(_settings);
                        RebuildSettingsCalendarList();
                    };
                    Grid.SetColumn(starBtn, 4);
                    row.Children.Add(starBtn);
                }

                var delLbl = new TextBlock { Text = "×", FontSize = 13 };
                BindRes(delLbl, TextBlock.ForegroundProperty, "BrushTextSecondary");
                var delBtn = CreateRoundedButton(delLbl, 5, new Thickness(4, 1, 4, 1));
                delBtn.Background = Brushes.Transparent; delBtn.BorderBrush = Brushes.Transparent;
                delBtn.ToolTip = "Disconnect calendar";
                AutomationProperties.SetName(delBtn, $"Disconnect {cal.Alias}");
                delBtn.Click += (_, _) =>
                {
                    if (string.Equals(_settingsModal, $"color:{cid}", StringComparison.OrdinalIgnoreCase))
                        CloseSettingsModal();
                    _sync.DisconnectCalendar(cid);
                    RebuildSettingsCalendarList();
                    RebuildMonthGrid();
                    RebuildDrawerContent();
                    ShowToast("Calendar removed");
                };
                Grid.SetColumn(delBtn, 5);
                row.Children.Add(delBtn);

                _settingsCalendarsPanel.Children.Add(row);
            }
        }

        private void RebuildSettingsOverlay()
        {
            if (_settingsOverlayScrim == null || _settingsOverlayHost == null) return;
            _settingsOverlayHost.Children.Clear();
            // PopDeck shows the settings view itself, so _settingsOpen stays false there
            if ((!_settingsOpen && !_isEmbeddedHost) || string.IsNullOrEmpty(_settingsModal))
            {
                _settingsOverlayScrim.Visibility = Visibility.Collapsed;
                return;
            }

            var card = new Border
            {
                CornerRadius = new CornerRadius(12),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(11),
                Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 22, ShadowDepth = 6, Opacity = 0.52 },
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Center
            };
            BindRes(card, Border.BackgroundProperty, "BrushPopoverBg");
            BindRes(card, Border.BorderBrushProperty, "BrushCardBorder");

            UIElement? modalBody = null;
            if (_settingsModal == "holidays")
            {
                modalBody = BuildHolidaysIcsPopoverContent();
            }
            else if (_settingsModal == "outlook" || _settingsModal == "google")
            {
                modalBody = BuildOAuthConnectPopoverContent(_settingsModal == "outlook" ? CalendarProvider.Outlook : CalendarProvider.Google);
            }
            else if (_settingsModal.StartsWith("color:", StringComparison.OrdinalIgnoreCase))
            {
                string cid = _settingsModal.Substring(6);
                var cal = _settings.Calendars.FirstOrDefault(c => string.Equals(c.Id, cid, StringComparison.OrdinalIgnoreCase));
                if (cal != null)
                {
                    card.MaxWidth = 276;
                    card.HorizontalAlignment = HorizontalAlignment.Center;
                    modalBody = BuildColorPickerPopoverContent(cal);
                }
            }

            if (modalBody == null)
            {
                CloseSettingsModal();
                return;
            }

            card.Child = modalBody;
            _settingsOverlayHost.Children.Add(card);
            _settingsOverlayScrim.Visibility = Visibility.Visible;
            if (_isEmbeddedHost) PlaceSettingsOverlayInView(card);
        }

        /// <summary>
        /// In PopDeck the overlay covers the whole settings page inside a scroll viewer, so its centre can be
        /// off screen. Puts the card in the middle of the visible part instead.
        /// </summary>
        private void PlaceSettingsOverlayInView(FrameworkElement card)
        {
            DependencyObject? node = _embeddedSettingsHost;
            while (node != null && node is not ScrollViewer) node = VisualTreeHelper.GetParent(node);
            if (node is not ScrollViewer viewer) return;

            _settingsOverlayHost.VerticalAlignment = VerticalAlignment.Top;
            _settingsOverlayHost.Margin = new Thickness(0);
            viewer.UpdateLayout();
            double pad = _settingsOverlayScrim.Padding.Top;
            double free = viewer.ViewportHeight - card.ActualHeight - pad * 2;
            double top = viewer.VerticalOffset + Math.Max(0, free / 2);
            double lowest = Math.Max(0, _embeddedSettingsHost!.ActualHeight - card.ActualHeight - pad * 2);
            _settingsOverlayHost.Margin = new Thickness(0, Math.Min(top, lowest), 0, 0);
        }

        /// <summary>Opens each settings pop-up the way PopDeck hosts them; returns the ones that did not appear.</summary>
        internal static List<string> RunEmbeddedSettingsSelfTest()
        {
            var missing = new List<string>();
            var window = new MainWindow(isEmbeddedHost: true);
            try
            {
                static bool HasText(DependencyObject root, string text) =>
                    root is TextBlock t && t.Text == text || LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>().Any(c => HasText(c, text));
                if (!HasText(window.DetachEmbeddedSettingsView(), VersionText)) missing.Add("version line");
                foreach (string modal in new[] { "outlook", "google", "holidays" })
                {
                    window.OpenSettingsModal(modal);
                    if (window._settingsOverlayScrim.Visibility != Visibility.Visible || window._settingsOverlayHost.Children.Count != 1)
                        missing.Add(modal);
                    window.CloseSettingsModal();
                    if (window._settingsOverlayScrim.Visibility == Visibility.Visible) missing.Add(modal + " (close)");
                }
            }
            finally { window.DisposeEmbeddedHost(); }
            return missing;
        }

        /// <summary>Checks the two sign-in buttons against Google's and Microsoft's button rules, in both themes.</summary>
        internal static List<string> RunSignInButtonSelfTest()
        {
            var wrong = new List<string>();
            var window = new MainWindow(isEmbeddedHost: true);
            NamedButton? Find(DependencyObject root)
            {
                if (root is NamedButton b && b.SpokenName().StartsWith("Sign in with", StringComparison.Ordinal)) return b;
                return LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>().Select(Find).FirstOrDefault(f => f != null);
            }
            static string Hex(Brush? b) => b is SolidColorBrush s ? s.Color.ToString() : "none";
            try
            {
                window.DetachEmbeddedSettingsView();
                foreach (var (modal, light, name, colors) in new[]
                {
                    ("google", false, "Sign in with Google", "#FF131314 #FF8E918F #FFE3E3E3"),
                    ("google", true, "Sign in with Google", "#FFFFFFFF #FF747775 #FF1F1F1F"),
                    ("outlook", false, "Sign in with Microsoft", "#FF2F2F2F #FF8C8C8C #FFFFFFFF"),
                    ("outlook", true, "Sign in with Microsoft", "#FFFFFFFF #FF8C8C8C #FF5E5E5E")
                })
                {
                    string where = $"{modal} {(light ? "light" : "dark")}";
                    window.ApplyEmbeddedTheme(light);
                    window.OpenSettingsModal(modal);
                    var btn = Find(window._settingsOverlayHost);
                    if (btn == null) { wrong.Add(where + " missing"); continue; }
                    var parts = ((Panel)btn.Content).Children;
                    if (btn.SpokenName() != name) wrong.Add($"{where} says \"{btn.SpokenName()}\"");
                    if (parts[0] is not Image { Source: not null }) wrong.Add(where + " has no logo");
                    string got = $"{Hex(btn.Background)} {Hex(btn.BorderBrush)} {Hex(parts[1] is Path words ? words.Fill : ((TextBlock)parts[1]).Foreground)}";
                    if (got != colors) wrong.Add($"{where} colors {got}");
                    window.CloseSettingsModal();
                }
            }
            finally { window.DisposeEmbeddedHost(); }
            return wrong;
        }

        /// <summary>Uses the month and year pickers the way a person does; returns what went wrong.</summary>
        internal static List<string> RunMonthPickerSelfTest(bool compact)
        {
            var wrong = new List<string>();
            var window = new MainWindow(isEmbeddedHost: true);
            void Expect(bool ok, string what) { if (!ok) wrong.Add(what); }
            void Click(Button btn) => btn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            NamedButton Pick(string spoken) => window._pickerGrid.Children.OfType<NamedButton>().First(b => b.SpokenName().StartsWith(spoken, StringComparison.Ordinal));
            try
            {
                var view = window.DetachEmbeddedMainView();
                window.SetEmbeddedCompactMode(compact);
                (double Height, double NextX) Layout()
                {
                    view.Measure(new Size(380, double.PositiveInfinity));
                    view.Arrange(new Rect(view.DesiredSize));
                    view.UpdateLayout();
                    return (window._monthGridContainer.ActualHeight, window._nextBtn.TranslatePoint(new Point(), view).X);
                }
                bool Same((double Height, double NextX) a, (double Height, double NextX) b) =>
                    Math.Abs(a.Height - b.Height) < 0.5 && Math.Abs(a.NextX - b.NextX) < 0.5;

                window._selectedDate = new DateTime(2027, 1, 31);
                window._displayYear = 2027;
                window._displayMonth = 1;
                window.RebuildMonthGrid();
                var days = Layout();
                Expect(days.Height > 40, "no layout");

                Click(window._monthTitleBtn);
                Expect(window._pickerGrid.Visibility == Visibility.Visible && window._daysGrid.Visibility == Visibility.Hidden, "months do not open");
                Expect(window._pickerGrid.Children.Count == 12 && window._monthTitleText.Text == "2027", "months of the shown year");
                Expect(Pick("January 2027").SpokenName().EndsWith(", selected", StringComparison.Ordinal), "shown month is not marked");
                Expect(Same(days, Layout()), "months change the size or move the arrows");
                Expect(window._pickerGrid.Children.OfType<NamedButton>().All(b => b.ActualHeight >= 17 && b.DesiredSize.Height <= b.ActualHeight + 2.5), "month buttons are cut off");

                Click(window._nextBtn);
                Expect(window._monthTitleText.Text == "2028" && window._displayYear == 2027, "arrows move by year");
                Click(window._monthTitleBtn);
                Expect(window._monthTitleText.Text == "2020–2031", "years do not open");
                Expect(Same(days, Layout()), "years change the size or move the arrows");
                Click(window._nextBtn);
                Expect(window._monthTitleText.Text == "2032–2043", "arrows move by 12 years");
                Click(window._prevBtn);
                Click(Pick("2028"));
                Expect(window._monthTitleText.Text == "2028" && window._picker == HeaderPicker.Months, "picking a year shows its months");
                Click(Pick("February 2028"));
                Expect(window._picker == HeaderPicker.None && window._daysGrid.Visibility == Visibility.Visible && window._pickerGrid.Visibility == Visibility.Collapsed, "picking a month shows its days");
                Expect(window._displayYear == 2028 && window._displayMonth == 2 && window._selectedDate == new DateTime(2028, 2, 29), "31 becomes the last day of a shorter month");
                Expect(window._monthTitleText.Text == "February", "title after picking");
                Expect(Math.Abs(days.NextX - Layout().NextX) < 0.5, "another month name moves the arrows");

                Click(window._monthTitleBtn);
                window.ClosePicker();
                Expect(window._daysGrid.Visibility == Visibility.Visible && window._displayMonth == 2, "closing changes the month");
                Click(window._monthTitleBtn);
                window._pickerYear = LastPickYear;
                Click(window._nextBtn);
                Expect(window._pickerYear == LastPickYear, "years stop at the last one");
                window.JumpToTodayAndOpenDrawer();
                Expect(window._picker == HeaderPicker.None && window._selectedDate == DateTime.Today && window._displayYear == DateTime.Today.Year, "Today closes the picker");

                var notes = new List<string>();
                window.EmbeddedToastRequested += (text, _, _, _) => notes.Add(text);
                window._settings.Calendars.Add(new ConnectedCalendar { Id = "far-hol", Provider = CalendarProvider.Holidays, Alias = "Far", IsReadOnly = true });
                window.SetShownMonth(DateTime.Today.Year + 3, 5);
                window.RebuildMonthGrid();
                window.RebuildMonthGrid();
                window.SetShownMonth(DateTime.Today.Year + 3, 6);
                window.RebuildMonthGrid();
                Expect(notes.Count == 1 && notes[0].Contains("Holidays", StringComparison.Ordinal), "far month note is shown once");
            }
            finally { window.DisposeEmbeddedHost(); }
            return wrong;
        }

        /// <summary>A second click on the shown day, or on the today tile, closes the agenda.</summary>
        internal static List<string> RunDayClickSelfTest(bool compact)
        {
            var wrong = new List<string>();
            var window = new MainWindow(isEmbeddedHost: true);
            var main = window.DetachEmbeddedMainView();
            var agenda = window.DetachEmbeddedSideDrawerView();
            agenda.Visibility = Visibility.Collapsed;
            // Stands in for PopDeck: shows both views off screen and answers the toggle request
            var host = new Window
            {
                Width = 700, Height = 500, Left = -20000, Top = -20000, WindowStartupLocation = WindowStartupLocation.Manual,
                ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None,
                Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { main, agenda } }
            };
            window.EmbeddedSideDrawerToggleRequested += () =>
                agenda.Visibility = agenda.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            void Press(Button btn, bool quick = false)
            {
                if (!quick) window._lastDayClick = (DateTime.MinValue, 0);
                btn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            }
            Button Day(DateTime day) => window._daysGrid.Children.OfType<Button>().First(b =>
                AutomationProperties.GetName(b).StartsWith(day.ToString("dddd, MMMM d, yyyy", CultureInfo.InvariantCulture), StringComparison.Ordinal));
            void Expect(bool open, DateTime day, string what)
            {
                if (agenda.IsVisible != open || window._selectedDate.Date != day) wrong.Add(what);
            }
            try
            {
                window.SetEmbeddedCompactMode(compact);
                host.Show();
                DateTime a = new(2027, 3, 16), b = new(2027, 3, 18), today = DateTime.Today;
                window._selectedDate = a;
                window._displayYear = 2027;
                window._displayMonth = 3;
                window.RebuildMonthGrid();

                Press(Day(a));
                Expect(true, a, "a click opens the agenda, also on the day already selected");
                Press(Day(b));
                Expect(true, b, "another day keeps it open");
                Press(Day(b));
                Expect(false, b, "the same day again closes it and stays selected");
                Press(Day(b));
                Expect(true, b, "a third click opens it");
                Press(Day(a));
                Press(Day(a), quick: true);
                Expect(true, a, "a double-click counts as one click");

                Press(window._todayTileBtn);
                Expect(true, today, "the today tile goes to today and keeps it open");
                Press(window._todayTileBtn);
                Expect(false, today, "the today tile again closes it");
                Press(window._todayTileBtn);
                Press(window._todayTileBtn, quick: true);
                Expect(true, today, "a double-click on the today tile counts as one click");
                Press(window._monthTitleBtn);
                Press(window._todayTileBtn);
                Expect(true, today, "the today tile first closes the month picker");
                Press(Day(today));
                Expect(false, today, "today in the month closes it as well");
                window.JumpToTodayAndOpenDrawer();
                window.JumpToTodayAndOpenDrawer();
                Expect(true, today, "the alert pill never closes it");
                window._displayYear = today.Year + 1;
                window.RebuildMonthGrid();
                Press(window._todayTileBtn);
                Expect(true, today, "from another month the today tile only goes back");
                if (window._displayYear != today.Year) wrong.Add("the today tile shows this month");
            }
            finally
            {
                host.Close();
                window.DisposeEmbeddedHost();
            }
            return wrong;
        }

        /// <summary>Scrolls the days week by week: alone, in a card that is too small, and on a board like PopDeck's.</summary>
        internal static List<string> RunWeekScrollSelfTest()
        {
            var wrong = new List<string>();
            var window = new MainWindow(isEmbeddedHost: true);
            var main = window.DetachEmbeddedMainView();
            var agenda = window.DetachEmbeddedSideDrawerView();
            agenda.Visibility = Visibility.Collapsed;
            var place = new Border { Width = 380, Child = main, VerticalAlignment = VerticalAlignment.Top };
            var tall = new StackPanel { Children = { new Border { Height = 900 } } };
            var board = new ScrollViewer { Height = 480, Content = tall, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var host = new Window
            {
                Width = 900, Height = 520, Left = -20000, Top = -20000, WindowStartupLocation = WindowStartupLocation.Manual,
                ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None,
                Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { place, agenda, board } }
            };
            window.EmbeddedSideDrawerToggleRequested += () =>
                agenda.Visibility = agenda.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            void Expect(bool ok, string what) { if (!ok) wrong.Add(what); }
            List<Button> Days() => window._daysGrid.Children.OfType<Button>().ToList();
            Button Day(DateTime day) => Days().First(b =>
                AutomationProperties.GetName(b).StartsWith(day.ToString("dddd, MMMM d, yyyy", CultureInfo.InvariantCulture), StringComparison.Ordinal));
            void Wheel(int delta)
            {
                var day = Days()[8];
                var e = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta) { RoutedEvent = PreviewMouseWheelEvent };
                day.RaiseEvent(e);
                if (!e.Handled) day.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta) { RoutedEvent = MouseWheelEvent });
                host.UpdateLayout();
            }
            void Press(Button btn)
            {
                window._lastDayClick = (DateTime.MinValue, 0);
                btn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                host.UpdateLayout();
            }
            void Show(DateTime day)
            {
                window._selectedDate = day;
                window.ShowWholeMonth(day);
                window.RebuildMonthGrid();
                host.UpdateLayout();
            }
            try
            {
                window._settings.StartWeekOnMonday = true;
                host.Show();
                DateTime dec31 = new(2026, 12, 31), first = new(2026, 11, 30);
                Show(dec31);
                double height = window._monthGridContainer.ActualHeight;
                bool Looks(DateTime top, string month, int year) =>
                    window.FirstShownDay == top && Days().Count == 35 && window._monthTitleText.Text == month && window._displayYear == year
                    && window._selectedDate == dec31 && Math.Abs(window._monthGridContainer.ActualHeight - height) < 0.5;
                Expect(Looks(first, "December", 2026) && height > 100, "a whole month to start with");
                Expect(Days().All(b => b.IsEnabled) && Day(first).Opacity is > 0.7 and < 0.9 && Day(dec31).Opacity == 1, "days of the next month are dimmer but can be clicked");

                Wheel(-120);
                Expect(Looks(first.AddDays(7), "December", 2026), "one notch down is one week");
                Wheel(-240);
                Expect(Looks(first.AddDays(21), "January", 2027), "the month with the most days gives the name");
                Expect(!agenda.IsVisible, "scrolling does not open the agenda");
                Wheel(120);
                Expect(Looks(first.AddDays(14), "December", 2026), "one notch up is one week back"); // 18 days of December, 17 of January
                Wheel(-30); Wheel(-30); Wheel(-30);
                Expect(window.FirstShownDay == first.AddDays(14), "a small touchpad step waits");
                Wheel(-30);
                Expect(window.FirstShownDay == first.AddDays(21), "small touchpad steps add up");

                Press(Day(new DateTime(2026, 12, 30)));
                Expect(agenda.IsVisible && window._selectedDate == new DateTime(2026, 12, 30) && window.FirstShownDay == first.AddDays(21), "clicking a dimmer day opens it and moves nothing");
                Press(Day(new DateTime(2026, 12, 30)));
                Expect(!agenda.IsVisible, "the same day again closes the agenda");
                Press(window._nextBtn);
                Expect(window._scrollTop == null && window._displayMonth == 2 && window._displayYear == 2027, "the arrows show a whole month");
                Wheel(-120);
                Press(window._monthTitleBtn);
                Press(window._pickerGrid.Children.OfType<NamedButton>().First());
                Expect(window._scrollTop == null && window._displayMonth == 1, "the month picker shows a whole month");

                window.JumpToTodayAndOpenDrawer();
                host.UpdateLayout();
                Wheel(-120);
                Press(window._todayTileBtn);
                Expect(window._scrollTop == null && agenda.IsVisible && window._displayMonth == DateTime.Today.Month, "the today tile goes back first and keeps the agenda open");
                Press(window._todayTileBtn);
                Expect(!agenda.IsVisible, "then it closes the agenda");

                Show(dec31);
                double row = window._daysGrid.ActualHeight / 6;
                window._dragRest = window._dragTotal = 0;
                window.DragWeeks(-6);
                Expect(window.FirstShownDay == first && window._dragTotal < TapSlopDip, "a trembling finger is a tap");
                window.DragWeeks(-row);
                Expect(Looks(first.AddDays(7), "December", 2026), "a finger moves one week per row");
                window.DragWeeks(-row * 2);
                window.DragWeeks(row * 4 + 8); // 6 of them undo the start
                Expect(Looks(first.AddDays(-7), "December", 2026), "dragging back");

                Show(new DateTime(LastPickYear, 12, 1));
                Wheel(-120 * 9);
                Expect(window.FirstShownDay.Year == LastPickYear, "scrolling stops at the last year");

                Show(dec31);
                place.Height = main.ActualHeight - 60;
                host.UpdateLayout();
                Wheel(-120);
                Expect(CanMove(window.OwnScroll, down: false), "the wheel moves a small card");
                Wheel(-120);
                Expect(window.FirstShownDay == first && !CanMove(window.OwnScroll, down: true), "a small card first scrolls to its end");
                Wheel(-120);
                Expect(window.FirstShownDay == first.AddDays(7), "and then by weeks");
                Show(dec31);
                window.OwnScroll.ScrollToTop();
                host.UpdateLayout();
                window._dragRest = window._dragTotal = 0;
                window.DragWeeks(-60 - row - 2);
                Expect(window.FirstShownDay == first.AddDays(7) && !CanMove(window.OwnScroll, down: true), "the same with a finger");
                place.Height = double.NaN;

                place.Child = null;
                tall.Children.Insert(0, main);
                foreach (bool compact in new[] { false, true })
                {
                    window.SetEmbeddedCompactMode(compact);
                    Show(dec31);
                    board.ScrollToTop();
                    host.UpdateLayout();
                    string where = compact ? " (compact board)" : " (board)";
                    DateTime top = window.FirstShownDay;
                    window._boardMovedAt = 0;
                    var day = Days()[compact ? 0 : 8];
                    void Turn(UIElement on)
                    {
                        var e = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120) { RoutedEvent = PreviewMouseWheelEvent };
                        on.RaiseEvent(e);
                        if (!e.Handled) on.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120) { RoutedEvent = MouseWheelEvent });
                        host.UpdateLayout();
                    }
                    Turn(day);
                    Expect(window.FirstShownDay == top.AddDays(7) && window._selectedDate == dec31 && board.VerticalOffset < 1, "the wheel over the days moves the weeks" + where);
                    Expect(Days().Count == (compact ? 7 : 35), "the number of weeks stays the same" + where);
                    window._dragRest = window._dragTotal = 0;
                    window.DragWeeks(-window._daysGrid.ActualHeight / (window._shownRows + 1) - 1);
                    Expect(window.FirstShownDay == top.AddDays(14), "a finger moves one week per row" + where);
                    Turn(window._quickAddRow);
                    Expect(board.VerticalOffset > 1 && window.FirstShownDay == top.AddDays(14), "beside the days the wheel moves the board" + where);
                    double offset = board.VerticalOffset;
                    window._boardMovedAt = Environment.TickCount64;
                    Turn(Days()[0]);
                    Expect(board.VerticalOffset > offset && window.FirstShownDay == top.AddDays(14), "a moving board does not stop at the days" + where);
                    Press(window._nextBtn);
                    Expect(window._scrollTop == null && (compact ? window._selectedDate == dec31.AddDays(21) : window._displayMonth == 1 && window._displayYear == 2027),
                        "the arrows go on from what is shown" + where);
                }
                Expect(Days().Count == 7, "compact shows one week");
            }
            finally
            {
                host.Close();
                window.DisposeEmbeddedHost();
            }
            return wrong;
        }

        /// <summary>Opens every part of the app and lists buttons and text boxes a screen reader could not name.</summary>
        internal static List<string> RunSpokenNamesSelfTest()
        {
            var unnamed = new List<string>();
            var window = new MainWindow(isEmbeddedHost: true);
            int seen = 0;
            void Check(string place, DependencyObject? root)
            {
                if (root == null) return;
                if (root is UIElement { Visibility: not Visibility.Visible } hidden && hidden == window._alertPillBtn) return; // gets its text when shown
                if (root is Button or TextBox or PasswordBox)
                {
                    seen++;
                    string name = UIElementAutomationPeer.CreatePeerForElement((UIElement)root).GetName() ?? string.Empty;
                    if (!name.Any(char.IsLetterOrDigit)) unnamed.Add($"{place}: {root.GetType().Name} \"{name}\"");
                    if (root is TextBox or PasswordBox) return;
                }
                foreach (object child in LogicalTreeHelper.GetChildren(root))
                    if (child is DependencyObject d) Check(place, d);
            }
            try
            {
                window._settings.Calendars.Add(new ConnectedCalendar { Id = "names-ics", Provider = CalendarProvider.IcsUrl, IsReadOnly = true, Alias = "Club", AccountEmail = "Club calendar" });
                Check("header", window.BuildHeaderBar());
                window._quickInputBox.Text = "Dentist 15 Jan 14:30";
                window._timePickerOpen = true;
                window.RebuildParsedStrip();
                window.RebuildMonthGrid();
                window.RebuildSettingsCalendarList();
                Check("preview", window._parsedCardBorder);
                Check("calendar", window._mainViewGrid);
                window.OnMonthTitleClicked();
                Check("months", window._pickerGrid);
                window.OnMonthTitleClicked();
                Check("years", window._pickerGrid);
                window.ClosePicker();
                Check("settings", window._settingsView);
                Check("message", window._toastBorder);
                foreach (string modal in new[] { "outlook", "google", "holidays", $"color:{window._settings.Calendars[0].Id}" })
                {
                    window.OpenSettingsModal(modal);
                    Check(modal, window._settingsOverlayHost);
                    window.CloseSettingsModal();
                }
                Check("agenda", window.DetachEmbeddedSideDrawerView());

                string spokenToday = DateTime.Today.ToString("dddd, MMMM d, yyyy", CultureInfo.InvariantCulture) + ", today, selected";
                if (!window._daysGrid.Children.OfType<NamedButton>().Any(b => b.SpokenName().StartsWith(spokenToday, StringComparison.Ordinal)))
                    unnamed.Add("today's day button");
                if (UIElementAutomationPeer.CreatePeerForElement(window._swAlert).GetPattern(PatternInterface.Toggle) == null)
                    unnamed.Add("switches do not say on or off");
                if (seen < 80) unnamed.Add($"only {seen} controls checked");
            }
            finally { window.DisposeEmbeddedHost(); }
            return unnamed;
        }

        private StackPanel BuildPopoverHeader(string titleText, string titleBrushKey = "BrushTextPrimary")
        {
            var outer = new StackPanel();
            var hdr = new Grid { Margin = new Thickness(0, 0, 0, 7) };
            hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var title = new TextBlock
            {
                Text = titleText,
                FontFamily = UiFont,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            BindRes(title, TextBlock.ForegroundProperty, titleBrushKey);
            Grid.SetColumn(title, 0);
            hdr.Children.Add(title);

            var closeLbl = new TextBlock { Text = "✕", FontFamily = UiFont, FontSize = 11 };
            BindRes(closeLbl, TextBlock.ForegroundProperty, "BrushTextSecondary");
            var closeBtn = CreateRoundedButton(closeLbl, 5, new Thickness(5, 2, 5, 2));
            closeBtn.Background = Brushes.Transparent;
            closeBtn.BorderBrush = Brushes.Transparent;
            closeBtn.ToolTip = "Close (Esc)";
            closeBtn.Click += (_, _) => CloseSettingsModal();
            Grid.SetColumn(closeBtn, 1);
            hdr.Children.Add(closeBtn);

            outer.Children.Add(hdr);
            var line = CreateHairline();
            line.Margin = new Thickness(0, 0, 0, 8);
            outer.Children.Add(line);
            return outer;
        }

        private UIElement BuildHolidaysIcsPopoverContent()
        {
            var stack = new StackPanel();
            stack.Children.Add(BuildPopoverHeader("Add holidays or another calendar"));

            // 1. Public holidays
            var hTitle = new TextBlock
            {
                Text = "Public holidays (no sign-in needed)",
                FontFamily = UiFont,
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 5)
            };
            BindRes(hTitle, TextBlock.ForegroundProperty, "BrushTextSecondary");
            stack.Children.Add(hTitle);

            var presetsWrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
            foreach (var preset in IcsCalendarClient.HolidayPresets)
            {
                var captured = preset;
                bool added = _settings.Calendars.Any(c => string.Equals(c.Id, $"holidays-{preset.Code}", StringComparison.OrdinalIgnoreCase));
                var pBrush = ThemePalette.BrushFromHex(preset.ColorHex);

                var pillStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                pillStack.Children.Add(new Ellipse { Width = 6, Height = 6, Fill = pBrush, Margin = new Thickness(0, 0, 4, 0) });
                var lbl = new TextBlock
                {
                    Text = added ? $"{preset.Label} ✓" : preset.Label,
                    FontFamily = UiFont,
                    FontSize = 10.5,
                    FontWeight = added ? FontWeights.SemiBold : FontWeights.Normal
                };
                if (added) lbl.Foreground = pBrush;
                else BindRes(lbl, TextBlock.ForegroundProperty, "BrushTextPrimary");
                pillStack.Children.Add(lbl);

                var btn = CreateRoundedButton(pillStack, 6, new Thickness(7, 3.5, 7, 3.5));
                btn.Margin = new Thickness(0, 0, 5, 5);
                BindRes(btn, Control.BackgroundProperty, added ? "BrushControlBg" : "BrushSectionBg");
                if (added) btn.BorderBrush = pBrush;
                else BindRes(btn, Control.BorderBrushProperty, "BrushControlBorder");
                btn.ToolTip = added ? $"{preset.DisplayName} already added" : $"Add {preset.DisplayName} (read-only)";
                btn.Click += (_, _) => _ = AddHolidayPresetFromUiAsync(captured);
                presetsWrap.Children.Add(btn);
            }
            stack.Children.Add(presetsWrap);

            // 2. External .ics / webcal:// URL
            var div1 = CreateHairline();
            div1.Margin = new Thickness(0, 2, 0, 7);
            stack.Children.Add(div1);

            var uTitle = new TextBlock
            {
                Text = "Calendar link (.ics or webcal://)",
                FontFamily = UiFont,
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 4)
            };
            BindRes(uTitle, TextBlock.ForegroundProperty, "BrushTextSecondary");
            stack.Children.Add(uTitle);

            var urlRow = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            urlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            urlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var urlBox = new TextBox
            {
                Text = _icsUrlDraft,
                FontFamily = UiFont,
                FontSize = 11,
                Padding = new Thickness(6, 4, 6, 4),
                BorderThickness = new Thickness(1),
                ToolTip = "https://…/basic.ics or webcal://…"
            };
            AutomationProperties.SetName(urlBox, "Calendar link");
            BindRes(urlBox, Control.BackgroundProperty, "BrushControlBg");
            BindRes(urlBox, Control.BorderBrushProperty, "BrushControlBorder");
            BindRes(urlBox, Control.ForegroundProperty, "BrushTextPrimary");
            BindRes(urlBox, TextBoxBase.CaretBrushProperty, "BrushTextPrimary");
            urlBox.TextChanged += (_, _) => _icsUrlDraft = urlBox.Text;
            urlBox.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    e.Handled = true;
                    _ = SubscribeIcsUrlFromUiAsync(urlBox.Text);
                }
            };
            Grid.SetColumn(urlBox, 0);
            urlRow.Children.Add(urlBox);

            var addUrlLbl = new TextBlock { Text = "Add link", FontFamily = UiFont, FontSize = 10.5, FontWeight = FontWeights.SemiBold };
            BindRes(addUrlLbl, TextBlock.ForegroundProperty, "BrushAccentFg");
            var addUrlBtn = CreateRoundedButton(addUrlLbl, 6, new Thickness(9, 4, 9, 4));
            addUrlBtn.Margin = new Thickness(6, 0, 0, 0);
            BindRes(addUrlBtn, Control.BackgroundProperty, "BrushAccent");
            BindRes(addUrlBtn, Control.BorderBrushProperty, "BrushAccent");
            addUrlBtn.Click += (_, _) => _ = SubscribeIcsUrlFromUiAsync(urlBox.Text);
            Grid.SetColumn(addUrlBtn, 1);
            urlRow.Children.Add(addUrlBtn);
            stack.Children.Add(urlRow);

            // 3. Offline local .ics file import
            var div2 = CreateHairline();
            div2.Margin = new Thickness(0, 0, 0, 7);
            stack.Children.Add(div2);

            var fileRow = new Grid();
            fileRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            fileRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var fileLbl = new TextBlock
            {
                Text = "Calendar file on this PC:",
                FontFamily = UiFont,
                FontSize = 10.5,
                VerticalAlignment = VerticalAlignment.Center
            };
            BindRes(fileLbl, TextBlock.ForegroundProperty, "BrushTextSecondary");
            Grid.SetColumn(fileLbl, 0);
            fileRow.Children.Add(fileLbl);

            var impLbl = new TextBlock { Text = "Import .ics File…", FontFamily = UiFont, FontSize = 10.5, FontWeight = FontWeights.Medium };
            BindRes(impLbl, TextBlock.ForegroundProperty, "BrushTextPrimary");
            var impBtn = CreateRoundedButton(impLbl, 6, new Thickness(9, 4, 9, 4));
            BindRes(impBtn, Control.BackgroundProperty, "BrushControlBg");
            BindRes(impBtn, Control.BorderBrushProperty, "BrushControlBorder");
            impBtn.Click += (_, _) => ImportLocalIcsFromUi();
            Grid.SetColumn(impBtn, 1);
            fileRow.Children.Add(impBtn);
            stack.Children.Add(fileRow);

            return stack;
        }

        private const string PrivacyPolicyUrl = "https://calquick.snap365.co/privacy/";

        private Button BuildPrivacyPolicyLink()
        {
            var lbl = new TextBlock
            {
                Text = "Privacy policy",
                FontFamily = UiFont,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                TextDecorations = TextDecorations.Underline
            };
            BindRes(lbl, TextBlock.ForegroundProperty, "BrushAccent");
            var btn = CreateRoundedButton(lbl, 4, new Thickness(2, 1, 2, 1));
            btn.Background = Brushes.Transparent;
            btn.BorderBrush = Brushes.Transparent;
            btn.HorizontalAlignment = HorizontalAlignment.Left;
            btn.Margin = new Thickness(-3, 0, 0, 6);
            btn.ToolTip = PrivacyPolicyUrl;
            btn.Click += (_, _) =>
            {
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(PrivacyPolicyUrl) { UseShellExecute = true }); }
                catch (Exception ex) { ShowToast(ex.Message); }
            };
            return btn;
        }

        /// <summary>
        /// The button that starts the sign-in, drawn by the rules of Google
        /// (developers.google.com/identity/branding-guidelines, needed for Google's app review) and Microsoft
        /// (learn.microsoft.com/entra/identity-platform/howto-add-branding-in-apps), at 80% of their size.
        /// </summary>
        private static NamedButton CreateSignInButton(bool isOutlook)
        {
            string brand = isOutlook ? "Microsoft" : "Google";
            var btn = CreateRoundedButton(isOutlook ? CreateMicrosoftButtonContent() : CreateGoogleButtonContent(), 4,
                isOutlook ? new Thickness(9, 0, 9, 0) : new Thickness(0));
            btn.Height = 32;
            AutomationProperties.SetName(btn, "Sign in with " + brand);
            BindRes(btn, Control.BackgroundProperty, $"Brush{brand}BtnBg");
            BindRes(btn, Control.BorderBrushProperty, $"Brush{brand}BtnBorder");
            return btn;
        }

        /// <summary>Logo and words in the exact places of Google's ready-made 180 x 40 button, scaled to 144 x 32.</summary>
        private static Canvas CreateGoogleButtonContent()
        {
            const double scale = 0.8, border = 1;
            var logo = new Image { Source = LoadEmbeddedPngImage("CalQuick.assets.google-g.png"), Height = 20 * scale };
            RenderOptions.SetBitmapScalingMode(logo, BitmapScalingMode.HighQuality);
            Canvas.SetLeft(logo, 12 * scale - border);
            Canvas.SetTop(logo, 10 * scale - border);

            var words = new Path
            {
                Data = Geometry.Parse(GoogleButtonText.PathData),
                RenderTransform = new MatrixTransform(scale, 0, 0, scale, -border, -border)
            };
            BindRes(words, Shape.FillProperty, "BrushGoogleBtnText");

            var face = new Canvas { Width = 180 * scale - 2 * border, Height = 40 * scale - 2 * border };
            face.Children.Add(logo);
            face.Children.Add(words);
            return face;
        }

        private static StackPanel CreateMicrosoftButtonContent()
        {
            var logo = new Image { Source = CreateMicrosoftLogo(), Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            var words = new TextBlock
            {
                Text = "Sign in with Microsoft",
                FontFamily = UiFont,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            BindRes(words, TextBlock.ForegroundProperty, "BrushMicrosoftBtnText");

            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(logo);
            row.Children.Add(words);
            return row;
        }

        private static ImageSource CreateMicrosoftLogo()
        {
            var group = new DrawingGroup();
            void Square(double x, double y, byte r, byte g, byte b) =>
                group.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromRgb(r, g, b)), null, new RectangleGeometry(new Rect(x, y, 9, 9))));
            Square(0, 0, 0xF2, 0x50, 0x22);
            Square(10, 0, 0x7F, 0xBA, 0x00);
            Square(0, 10, 0x00, 0xA4, 0xEF);
            Square(10, 10, 0xFF, 0xB9, 0x00);
            var img = new DrawingImage(group);
            img.Freeze();
            return img;
        }

        private UIElement BuildOAuthConnectPopoverContent(CalendarProvider provider)
        {
            bool isOutlook = provider == CalendarProvider.Outlook;
            string accentKey = isOutlook ? "BrushAccent" : "BrushSuccess";
            bool hasBuiltIn = isOutlook ? OAuthDefaults.HasBuiltInOutlookClientId : OAuthDefaults.HasBuiltInGoogleClientId;
            string savedCustomId = (isOutlook ? _settings.OutlookClientId : _settings.GoogleClientId) ?? string.Empty;
            bool hasCustomOverride = !string.IsNullOrWhiteSpace(savedCustomId);

            var stack = new StackPanel();
            stack.Children.Add(BuildPopoverHeader(
                isOutlook ? "Connect Outlook.com" : "Connect Google Calendar",
                accentKey));

            // Friendly 1-click overview or local-build setup note
            var introText = new TextBlock
            {
                Text = hasBuiltIn
                    ? $"Sign in to {(isOutlook ? "Outlook.com" : "Google")} in your browser. Your calendar goes only between {(isOutlook ? "Microsoft" : "Google")} and this PC, and your sign-in is stored encrypted here."
                    : $"This local source build has no built-in {(isOutlook ? "Microsoft" : "Google")} OAuth key. Paste your own Desktop Client ID below once, or use an official release.",
                FontFamily = UiFont,
                FontSize = 10.5,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8)
            };
            BindRes(introText, TextBlock.ForegroundProperty, "BrushTextSecondary");
            stack.Children.Add(introText);
            stack.Children.Add(BuildPrivacyPolicyLink());

            // Advanced: Custom Client ID collapsible panel (collapsed on official builds unless overridden; auto-expanded on unconfigured local builds)
            bool advancedExpanded = !hasBuiltIn || hasCustomOverride;

            var advPanel = new StackPanel
            {
                Visibility = advancedExpanded ? Visibility.Visible : Visibility.Collapsed,
                Margin = new Thickness(0, 2, 0, 6)
            };

            var clientIdBox = CreateCompactSettingInput(
                hasBuiltIn
                    ? "Leave blank to use built-in release Client ID"
                    : (isOutlook ? "Outlook.com App Client ID (one-time)" : "Google Desktop Client ID (one-time)"),
                savedCustomId,
                v =>
                {
                    if (isOutlook) _settings.OutlookClientId = v;
                    else _settings.GoogleClientId = v;
                    SettingsManager.Save(_settings);
                });
            advPanel.Children.Add(WrapLabeledInput(
                isOutlook
                    ? (hasBuiltIn ? "Custom Outlook Client ID (optional override)" : "Outlook.com App Client ID (one-time)")
                    : (hasBuiltIn ? "Custom Google Client ID (optional override)" : "Google Desktop Client ID (one-time)"),
                clientIdBox));

            PasswordBox? secretBox = null;
            if (!isOutlook)
            {
                secretBox = CreateCompactPasswordInput(
                    "Google Client Secret (optional, stored encrypted)",
                    _sync.GetGoogleClientSecret(),
                    v => _sync.SetGoogleClientSecret(v));
                advPanel.Children.Add(WrapLabeledInput("Google Client Secret (optional, stored encrypted)", secretBox));
            }

            // Collapsed/Expanded "Advanced: Custom Client ID…" toggle
            var advToggleLbl = new TextBlock
            {
                Text = advancedExpanded ? "▾ Advanced: Custom Client ID…" : "▸ Advanced: Custom Client ID…",
                FontFamily = UiFont,
                FontSize = 10,
                FontWeight = FontWeights.Medium
            };

            // Primary action row
            var btnRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 2, 0, 6)
            };

            var cancelLbl = new TextBlock { Text = "Cancel", FontFamily = UiFont, FontSize = 11 };
            BindRes(cancelLbl, TextBlock.ForegroundProperty, "BrushTextSecondary");
            var cancelBtn = CreateRoundedButton(cancelLbl, 6, new Thickness(10, 4.5, 10, 4.5));
            cancelBtn.Margin = new Thickness(0, 0, 6, 0);
            BindRes(cancelBtn, Control.BackgroundProperty, "BrushControlBg");
            BindRes(cancelBtn, Control.BorderBrushProperty, "BrushControlBorder");
            cancelBtn.Click += (_, _) => CloseSettingsModal();
            btnRow.Children.Add(cancelBtn);

            var signBtn = CreateSignInButton(isOutlook);
            signBtn.Click += (_, _) =>
            {
                string cidVal = clientIdBox.Text.Trim();
                if (isOutlook) _settings.OutlookClientId = cidVal;
                else _settings.GoogleClientId = cidVal;
                SettingsManager.Save(_settings);

                if (secretBox != null)
                    _sync.SetGoogleClientSecret(secretBox.Password.Trim());

                string effectiveCid = isOutlook
                    ? OAuthDefaults.ResolveOutlookCredentials(_settings.OutlookClientId).ClientId
                    : OAuthDefaults.ResolveGoogleCredentials(_settings.GoogleClientId, _sync.GetGoogleClientSecret()).ClientId;

                if (string.IsNullOrWhiteSpace(effectiveCid))
                {
                    advPanel.Visibility = Visibility.Visible;
                    advToggleLbl.Text = "▾ Advanced: Custom Client ID…";
                    ShowToast($"Enter your {(isOutlook ? "Outlook.com" : "Google")} Client ID first");
                    clientIdBox.Focus();
                    return;
                }

                CloseSettingsModal();
                _ = ConnectProviderAsync(provider);
            };
            btnRow.Children.Add(signBtn);
            stack.Children.Add(btnRow);

            BindRes(advToggleLbl, TextBlock.ForegroundProperty, "BrushTextSecondary");
            var advToggleBtn = CreateRoundedButton(advToggleLbl, 5, new Thickness(4, 2, 6, 2));
            advToggleBtn.Background = Brushes.Transparent;
            advToggleBtn.BorderBrush = Brushes.Transparent;
            advToggleBtn.HorizontalAlignment = HorizontalAlignment.Left;
            advToggleBtn.Margin = new Thickness(-4, 0, 0, 2);
            advToggleBtn.Click += (_, _) =>
            {
                bool open = advPanel.Visibility != Visibility.Visible;
                advPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                advToggleLbl.Text = open ? "▾ Advanced: Custom Client ID…" : "▸ Advanced: Custom Client ID…";
                if (open) clientIdBox.Focus();
            };
            stack.Children.Add(advToggleBtn);
            stack.Children.Add(advPanel);

            // Read-only / Corporate-IT escape hatch footer
            var footerLine = CreateHairline();
            footerLine.Margin = new Thickness(0, 4, 0, 6);
            stack.Children.Add(footerLine);

            var escapeWrap = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            var escapePrefix = new TextBlock
            {
                Text = "Work or school account, or read-only? ",
                FontFamily = UiFont,
                FontSize = 10
            };
            BindRes(escapePrefix, TextBlock.ForegroundProperty, "BrushTextSecondary");
            escapeWrap.Children.Add(escapePrefix);

            var icsLinkLbl = new TextBlock
            {
                Text = "Paste a calendar link in + Holidays / ICS →",
                FontFamily = UiFont,
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                TextDecorations = TextDecorations.Underline
            };
            BindRes(icsLinkLbl, TextBlock.ForegroundProperty, "BrushAccent");
            var icsLinkBtn = CreateRoundedButton(icsLinkLbl, 4, new Thickness(2, 1, 2, 1));
            icsLinkBtn.Background = Brushes.Transparent;
            icsLinkBtn.BorderBrush = Brushes.Transparent;
            icsLinkBtn.Click += (_, _) => OpenSettingsModal("holidays");
            escapeWrap.Children.Add(icsLinkBtn);
            stack.Children.Add(escapeWrap);

            return stack;
        }

        private UIElement BuildColorPickerPopoverContent(ConnectedCalendar cal)
        {
            var stack = new StackPanel();
            stack.Children.Add(BuildPopoverHeader($"Dot Color · {cal.Alias}"));

            var grid = new UniformGrid { Columns = 4 };
            foreach (var (hex, name) in ThemePalette.CalendarColorSwatches)
            {
                string capturedHex = hex;
                bool isCur = string.Equals(cal.ColorHex, hex, StringComparison.OrdinalIgnoreCase);
                var swBrush = ThemePalette.BrushFromHex(hex);

                var item = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
                item.Children.Add(new Ellipse
                {
                    Width = 14,
                    Height = 14,
                    Fill = swBrush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 0, 0, 3)
                });
                var lbl = new TextBlock
                {
                    Text = name,
                    FontFamily = UiFont,
                    FontSize = 9.5,
                    HorizontalAlignment = HorizontalAlignment.Center
                };
                BindRes(lbl, TextBlock.ForegroundProperty, "BrushTextPrimary");
                item.Children.Add(lbl);

                var btn = CreateRoundedButton(item, 8, new Thickness(2, 6, 2, 5));
                btn.Margin = new Thickness(3);
                btn.BorderThickness = new Thickness(1.5);
                BindRes(btn, Control.BackgroundProperty, isCur ? "BrushAccentBg" : "BrushSectionBg");
                if (isCur) btn.BorderBrush = swBrush;
                else BindRes(btn, Control.BorderBrushProperty, "BrushSectionBorder");
                btn.ToolTip = name;
                btn.Click += (_, _) =>
                {
                    cal.ColorHex = capturedHex;
                    SettingsManager.Save(_settings);
                    CloseSettingsModal();
                    RebuildSettingsCalendarList();
                    RebuildMonthGrid();
                    RebuildDrawerContent();
                    RebuildParsedStrip();
                };
                grid.Children.Add(btn);
            }

            stack.Children.Add(grid);
            return stack;
        }

        private async Task AddHolidayPresetFromUiAsync(HolidayPreset preset)
        {
            if (_isAddingRemoteFeed) return;
            _isAddingRemoteFeed = true;
            try
            {
                ShowToast($"Fetching {preset.Label} Holidays…");
                var cal = await _sync.AddHolidayPresetAsync(preset.Code);
                RebuildSettingsCalendarList();
                RebuildSettingsOverlay();
                RebuildMonthGrid();
                RebuildDrawerContent();
                ShowToast($"Added {preset.Label} Holidays ({cal.Alias})");
            }
            catch (Exception ex)
            {
                ShowToast(ex.Message);
            }
            finally
            {
                _isAddingRemoteFeed = false;
            }
        }

        private async Task SubscribeIcsUrlFromUiAsync(string rawUrl)
        {
            if (_isAddingRemoteFeed) return;
            if (string.IsNullOrWhiteSpace(rawUrl))
            {
                ShowToast("Paste an .ics or webcal:// URL first");
                return;
            }
            _isAddingRemoteFeed = true;
            try
            {
                ShowToast("Subscribing to .ics feed…");
                var cal = await _sync.SubscribeIcsUrlAsync(rawUrl);
                _icsUrlDraft = string.Empty;
                CloseSettingsModal();
                RebuildSettingsCalendarList();
                RebuildMonthGrid();
                RebuildDrawerContent();
                ShowToast($"Subscribed to {cal.Alias} (read-only)");
            }
            catch (Exception ex)
            {
                ShowToast(ex.Message);
            }
            finally
            {
                _isAddingRemoteFeed = false;
            }
        }

        private void ImportLocalIcsFromUi()
        {
            var dlg = new OpenFileDialog
            {
                Title = "Import Local iCalendar (.ics) File",
                Filter = "iCalendar files (*.ics)|*.ics|All files (*.*)|*.*",
                CheckFileExists = true,
                Multiselect = false
            };

            if (dlg.ShowDialog(this) != true) return;
            try
            {
                var cal = _sync.ImportLocalIcsFile(dlg.FileName);
                CloseSettingsModal();
                RebuildSettingsCalendarList();
                RebuildMonthGrid();
                RebuildDrawerContent();
                ShowToast($"Imported {cal.AccountEmail} (offline read-only)");
            }
            catch (Exception ex)
            {
                ShowToast(ex.Message);
            }
        }

        private async Task ConnectProviderAsync(CalendarProvider provider)
        {
            try
            {
                ShowToast($"Opening browser for {provider} sign-in…");
                var cal = provider == CalendarProvider.Outlook
                    ? await _sync.ConnectOutlookPersonalAsync()
                    : await _sync.ConnectGoogleAsync();
                RebuildSettingsCalendarList();
                RebuildMonthGrid();
                RebuildDrawerContent();
                ShowToast($"Connected {cal.Alias} ({cal.AccountEmail})");
            }
            catch (Exception ex)
            {
                // Longer than usual: the user is just coming back from the browser
                ShowToast(ex.Message, plainToastMs: 8000);
            }
        }

        #endregion

        #region Resizing, Multi-Monitor & Scaling

        private void OnResizeDragStarted(ResizeEdge edges)
        {
            if (_hwnd == IntPtr.Zero) return;
            if (!GetCursorPos(out POINT cursorPx)) return;
            if (!GetWindowRect(_hwnd, out RECT startRect)) return;

            RECT workRect;
            if (TryGetActiveMonitorInfo(out MONITORINFOEX mi))
            {
                workRect = mi.rcWork;
            }
            else
            {
                var dpiFallback = VisualTreeHelper.GetDpi(this);
                Rect wa = SystemParameters.WorkArea;
                workRect = new RECT
                {
                    Left = (int)Math.Round(wa.Left * dpiFallback.DpiScaleX),
                    Top = (int)Math.Round(wa.Top * dpiFallback.DpiScaleY),
                    Right = (int)Math.Round(wa.Right * dpiFallback.DpiScaleX),
                    Bottom = (int)Math.Round(wa.Bottom * dpiFallback.DpiScaleY)
                };
            }

            var dpi = VisualTreeHelper.GetDpi(this);
            double dpiX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
            double dpiY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;
            double uiScale = Math.Max(0.85, _currentScalePercent / 100.0);

            double startW = _monthCard.ActualWidth > 0 ? _monthCard.ActualWidth : _settings.WidthDip;
            double startH = _monthCard.ActualHeight > 0 ? _monthCard.ActualHeight : (_settings.CustomHeightDip ?? 310.0);
            double startDW = _agendaDrawer.ActualWidth > 0 ? _agendaDrawer.ActualWidth : _settings.DrawerWidthDip;

            _activeResize = new ResizeDragSession
            {
                Edges = edges,
                StartCursorPx = cursorPx,
                StartRectPx = startRect,
                WorkAreaPx = workRect,
                StartWidthDip = startW,
                StartHeightDip = startH,
                StartDrawerWidthDip = startDW,
                DpiScaleX = dpiX,
                DpiScaleY = dpiY,
                UiScale = uiScale
            };

            _isResizing = true;
            if (edges == ResizeEdge.DrawerOuter)
            {
                BindRes(_agendaDrawer, Border.BorderBrushProperty, "BrushAccent");
            }
            else
            {
                BindRes(_monthCard, Border.BorderBrushProperty, "BrushAccent");
                if (_resizeGripVisual != null)
                {
                    _resizeGripVisual.Opacity = 1.0;
                    BindRes(_resizeGripVisual, Shape.StrokeProperty, "BrushAccent");
                }
            }
        }

        private void OnResizeDragDelta()
        {
            var s = _activeResize;
            if (s == null || _hwnd == IntPtr.Zero) return;
            if (!GetCursorPos(out POINT curPx)) return;

            double dxLogical = (curPx.X - s.StartCursorPx.X) / (s.DpiScaleX * s.UiScale);
            double dyLogical = (curPx.Y - s.StartCursorPx.Y) / (s.DpiScaleY * s.UiScale);

            if (s.Edges == ResizeEdge.DrawerOuter)
            {
                double availPx = _drawerOnLeft
                    ? (s.StartRectPx.Right - s.WorkAreaPx.Left)
                    : (s.WorkAreaPx.Right - s.StartRectPx.Left);
                double maxTotalLogical = ((availPx / s.DpiScaleX) - (2.0 * ShadowMarginDip)) / s.UiScale;
                double maxDrawerFromWork = Math.Max(240.0, maxTotalLogical - _settings.WidthDip - DrawerGapDip);
                double maxDW = Math.Min(420.0, maxDrawerFromWork);

                double rawDW = _drawerOnLeft ? (s.StartDrawerWidthDip - dxLogical) : (s.StartDrawerWidthDip + dxLogical);
                double nextDW = Math.Round(Math.Clamp(rawDW, 240.0, maxDW));

                _agendaDrawer.Width = nextDW;
                _settings.DrawerWidthDip = nextDW;

                if (_drawerOnLeft)
                {
                    UpdateLayout();
                    if (GetWindowRect(_hwnd, out RECT curRect))
                    {
                        int curW = curRect.Right - curRect.Left;
                        int targetLeft = Math.Max(s.WorkAreaPx.Left, s.StartRectPx.Right - curW);
                        if (targetLeft != curRect.Left)
                        {
                            SetWindowPos(_hwnd, IntPtr.Zero, targetLeft, curRect.Top, 0, 0,
                                SwpNoSize | SwpNoZOrder | SwpNoActivate);
                        }
                    }
                }
                return;
            }

            double workWidthDips = (s.WorkAreaPx.Right - s.WorkAreaPx.Left) / s.DpiScaleX;
            double workHeightDips = (s.WorkAreaPx.Bottom - s.WorkAreaPx.Top) / s.DpiScaleY;
            double drawerReserve = _drawerOpen ? (_settings.DrawerWidthDip + DrawerGapDip) : 0.0;
            double maxWorkW = Math.Clamp(((workWidthDips - 24.0) / s.UiScale) - drawerReserve, 340.0, 760.0);
            double maxWorkH = Math.Clamp((workHeightDips - 24.0) / s.UiScale, 260.0, 900.0);

            bool adjustW = (s.Edges & (ResizeEdge.Left | ResizeEdge.Right)) != 0;
            bool adjustH = (s.Edges & (ResizeEdge.Top | ResizeEdge.Bottom)) != 0;

            if (adjustW)
            {
                bool isLeft = (s.Edges & ResizeEdge.Left) != 0;
                double availPx = isLeft
                    ? (s.StartRectPx.Right - s.WorkAreaPx.Left)
                    : (s.WorkAreaPx.Right - s.StartRectPx.Left);
                double maxFromAnchor = Math.Max(340.0, (((availPx / s.DpiScaleX) - 20.0) / s.UiScale) - drawerReserve);
                double maxW = Math.Min(maxWorkW, maxFromAnchor);

                double rawW = isLeft ? (s.StartWidthDip - dxLogical) : (s.StartWidthDip + dxLogical);
                double nextW = Math.Round(Math.Clamp(rawW, 340.0, maxW));

                _monthCard.Width = nextW;
                _settings.WidthDip = nextW;
            }

            if (adjustH)
            {
                bool isTop = (s.Edges & ResizeEdge.Top) != 0;
                double availPx = isTop
                    ? (s.StartRectPx.Bottom - s.WorkAreaPx.Top)
                    : (s.WorkAreaPx.Bottom - s.StartRectPx.Top);
                double maxFromAnchor = Math.Max(260.0, ((availPx / s.DpiScaleY) - 20.0) / s.UiScale);
                double maxH = Math.Min(maxWorkH, maxFromAnchor);

                double rawH = isTop ? (s.StartHeightDip - dyLogical) : (s.StartHeightDip + dyLogical);
                double nextH = Math.Round(Math.Clamp(rawH, 260.0, maxH));

                _monthCard.Height = nextH;
                _settings.CustomHeightDip = nextH;
                if (_settingsOpen) _mainScroll.Height = double.NaN;
            }

            if ((s.Edges & (ResizeEdge.Left | ResizeEdge.Top)) != 0)
            {
                UpdateLayout();
                if (GetWindowRect(_hwnd, out RECT curRect))
                {
                    int curW = curRect.Right - curRect.Left;
                    int curH = curRect.Bottom - curRect.Top;
                    int targetLeft = (s.Edges & ResizeEdge.Left) != 0
                        ? Math.Max(s.WorkAreaPx.Left, s.StartRectPx.Right - curW)
                        : curRect.Left;
                    int targetTop = (s.Edges & ResizeEdge.Top) != 0
                        ? Math.Max(s.WorkAreaPx.Top, s.StartRectPx.Bottom - curH)
                        : curRect.Top;

                    if (targetLeft != curRect.Left || targetTop != curRect.Top)
                    {
                        SetWindowPos(_hwnd, IntPtr.Zero, targetLeft, targetTop, 0, 0,
                            SwpNoSize | SwpNoZOrder | SwpNoActivate);
                    }
                }
            }
        }

        private void OnResizeDragCompleted()
        {
            if (!_isResizing && _activeResize == null) return;
            _activeResize = null;
            _isResizing = false;

            BindRes(_monthCard, Border.BorderBrushProperty, "BrushCardBorder");
            BindRes(_agendaDrawer, Border.BorderBrushProperty, "BrushCardBorder");
            if (_resizeGripVisual != null)
            {
                _resizeGripVisual.Opacity = 0.45;
                BindRes(_resizeGripVisual, Shape.StrokeProperty, "BrushTextSecondary");
            }

            SettingsManager.Save(_settings);
            RebuildMonthGrid();
            ClampToActiveMonitorWorkArea();
            SavePhysicalPosition();
        }

        private void ResetHeightToAutoFit()
        {
            if (!_settings.CustomHeightDip.HasValue) return;
            _settings.CustomHeightDip = null;
            _monthCard.Height = double.NaN;
            SettingsManager.Save(_settings);
            RebuildMonthGrid();
            UpdateLayout();
            ClampToActiveMonitorWorkArea();
            SavePhysicalPosition();
            ShowToast("Height reset to Auto-fit");
        }

        private void ResetPositionAndSize()
        {
            _settings.WidthDip = 380.0;
            _settings.CustomHeightDip = null;
            _settings.DrawerWidthDip = 276.0;
            _monthCard.Width = 380.0;
            _monthCard.Height = double.NaN;
            _agendaDrawer.Width = 276.0;
            UpdateLayout();

            if (_hwnd != IntPtr.Zero && TryGetActiveMonitorInfo(out MONITORINFOEX mi) && GetWindowRect(_hwnd, out RECT wr))
            {
                int w = Math.Max(1, wr.Right - wr.Left);
                int x = Math.Max(mi.rcWork.Left + 12, mi.rcWork.Right - w - 16);
                int y = mi.rcWork.Top + 48;
                SetWindowPos(_hwnd, IntPtr.Zero, x, y, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);
            }
            else
            {
                var work = SystemParameters.WorkArea;
                double scale = _currentScalePercent / 100.0;
                double totalW = (_settings.WidthDip + (_drawerOpen ? _settings.DrawerWidthDip + DrawerGapDip : 0) + ShadowMarginDip * 2) * scale;
                Left = Math.Max(work.Left + 12, work.Right - totalW - 14);
                Top = work.Top + 48;
            }

            SettingsManager.Save(_settings);
            SavePhysicalPosition();
            RebuildMonthGrid();
            ShowToast("Position & Size reset");
        }

        private void RestorePositionAndMonitorScale()
        {
            if (_hwnd == IntPtr.Zero) return;

            _isRestoringPosition = true;
            try
            {
                if (_settings.HasPixelPosition)
                {
                    int anchorX = _settings.LeftPx;
                    int anchorY = _settings.TopPx;
                    // First move to saved anchor so MonitorFromWindow resolves the target monitor + DPI
                    SetWindowPos(_hwnd, IntPtr.Zero, anchorX, anchorY, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);
                    SyncScaleForCurrentMonitor();

                    int targetX = anchorX;
                    if (_drawerOpen && TryGetActiveMonitorInfo(out MONITORINFOEX mi))
                    {
                        var dpi = VisualTreeHelper.GetDpi(this);
                        double dpiX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
                        double uiScale = Math.Max(0.85, _currentScalePercent / 100.0);
                        int drawerShiftPx = (int)Math.Round((_settings.DrawerWidthDip + DrawerGapDip) * uiScale * dpiX);
                        int monthCardPx = (int)Math.Round(_settings.WidthDip * uiScale * dpiX);
                        int spaceLeft = anchorX - mi.rcWork.Left;
                        int spaceRight = mi.rcWork.Right - (anchorX + monthCardPx);
                        _drawerOnLeft = spaceLeft >= drawerShiftPx || spaceLeft >= spaceRight;
                        ApplyDrawerPlacement(animateShift: false);
                        if (_drawerOnLeft) targetX = anchorX - drawerShiftPx;
                    }

                    UpdateLayout();
                    SetWindowPos(_hwnd, IntPtr.Zero, targetX, anchorY, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);
                    ClampToActiveMonitorWorkArea();
                }
                else if (_settings.HasPosition && _settings.Left.HasValue && _settings.Top.HasValue)
                {
                    Left = _settings.Left.Value;
                    Top = _settings.Top.Value;
                    SyncScaleForCurrentMonitor();
                    UpdateLayout();
                    ClampToActiveMonitorWorkArea();
                }
                else
                {
                    SyncScaleForCurrentMonitor();
                    var work = SystemParameters.WorkArea;
                    Left = Math.Max(work.Left + 12, work.Right - 410);
                    Top = work.Top + 48;
                    UpdateLayout();
                    ClampToActiveMonitorWorkArea();
                }
            }
            finally
            {
                _isRestoringPosition = false;
            }
        }

        private void SavePhysicalPosition()
        {
            if (_isRestoringPosition || _isResizing || !IsVisible || WindowState == WindowState.Minimized) return;
            if (_hwnd != IntPtr.Zero && GetWindowRect(_hwnd, out RECT r) &&
                r.Left > -30000 && r.Top > -30000 && (r.Right - r.Left) > 50 && (r.Bottom - r.Top) > 50)
            {
                // Persist the month-card anchor pixel coordinate (independent of an open left-side drawer)
                int anchorLeftPx = r.Left;
                if (_drawerOpen && _drawerOnLeft)
                {
                    var dpi = VisualTreeHelper.GetDpi(this);
                    double dpiX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
                    double uiScale = Math.Max(0.85, _currentScalePercent / 100.0);
                    anchorLeftPx = r.Left + (int)Math.Round((_settings.DrawerWidthDip + DrawerGapDip) * uiScale * dpiX);
                }

                _settings.LeftPx = anchorLeftPx;
                _settings.TopPx = r.Top;
                _settings.HasPixelPosition = true;
            }
            if (!double.IsNaN(Left) && !double.IsNaN(Top))
            {
                _settings.Left = Left;
                _settings.Top = Top;
                _settings.HasPosition = true;
            }
            SettingsManager.Save(_settings);
        }

        private void SyncScaleForCurrentMonitor()
        {
            _activeMonitorKey = GetActiveMonitorDeviceName();
            int pct = _settings.MonitorScalePercent.TryGetValue(_activeMonitorKey, out int saved) ? saved : 100;
            SetCurrentMonitorScale(pct, save: false);
        }

        private void AdjustScale(int delta) => SetCurrentMonitorScale(_currentScalePercent + delta, save: true);

        private void SetCurrentMonitorScale(int percent, bool save)
        {
            _currentScalePercent = Math.Clamp(percent, 85, 160);
            double f = _currentScalePercent / 100.0;
            _uiScale.ScaleX = f;
            _uiScale.ScaleY = f;
            if (save)
            {
                _settings.MonitorScalePercent[_activeMonitorKey] = _currentScalePercent;
                SettingsManager.Save(_settings);
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(ClampToActiveMonitorWorkArea));
                ShowToast($"UI Size: {_currentScalePercent}%");
            }
            UpdateScaleUi();
        }

        private void UpdateScaleUi()
        {
            if (_settingsScalePctText != null) _settingsScalePctText.Text = $"{_currentScalePercent}%";
            if (_settingsMonitorLabel != null)
            {
                string shortMon = _activeMonitorKey.Replace(@"\\.\", "", StringComparison.OrdinalIgnoreCase);
                _settingsMonitorLabel.Text = string.IsNullOrWhiteSpace(shortMon) ? "Display 1" : shortMon;
            }
            foreach (var (pct, btn, lbl) in _scalePresetButtons)
            {
                bool act = pct == _currentScalePercent;
                BindRes(btn, Control.BackgroundProperty, act ? "BrushAccentBg" : "BrushSectionBg");
                BindRes(btn, Control.BorderBrushProperty, act ? "BrushAccent" : "BrushSectionBorder");
                BindRes(lbl, TextBlock.ForegroundProperty, act ? "BrushAccent" : "BrushTextSecondary");
                lbl.FontWeight = act ? FontWeights.SemiBold : FontWeights.Normal;
            }
        }

        private bool TryGetActiveMonitorInfo(out MONITORINFOEX info)
        {
            info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (_hwnd == IntPtr.Zero) return false;
            IntPtr hMon = MonitorFromWindow(_hwnd, MonitorDefaultToNearest);
            if (hMon == IntPtr.Zero) return false;
            return GetMonitorInfo(hMon, ref info);
        }

        private string GetActiveMonitorDeviceName()
        {
            return TryGetActiveMonitorInfo(out MONITORINFOEX mi) && !string.IsNullOrWhiteSpace(mi.szDevice)
                ? mi.szDevice
                : @"\\.\DISPLAY1";
        }

        private void ClampToActiveMonitorWorkArea()
        {
            if (_hwnd == IntPtr.Zero) return;
            if (!GetWindowRect(_hwnd, out RECT wr)) return;
            if (!TryGetActiveMonitorInfo(out MONITORINFOEX mi)) return;

            int w = wr.Right - wr.Left;
            int h = wr.Bottom - wr.Top;
            int newX = wr.Left;
            int newY = wr.Top;

            if (newX < mi.rcWork.Left) newX = mi.rcWork.Left;
            if (newY < mi.rcWork.Top) newY = mi.rcWork.Top;
            if (newX + w > mi.rcWork.Right) newX = Math.Max(mi.rcWork.Left, mi.rcWork.Right - w);
            if (newY + h > mi.rcWork.Bottom) newY = Math.Max(mi.rcWork.Top, mi.rcWork.Bottom - h);

            if (newX != wr.Left || newY != wr.Top)
            {
                SetWindowPos(_hwnd, IntPtr.Zero, newX, newY, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);
            }
        }

        #endregion

        #region Visual Helpers & Templates

        private void SetTopmost(bool value)
        {
            Topmost = value;
            _settings.AlwaysOnTop = value;
            SettingsManager.Save(_settings);
            UpdateHeaderButtonStates();
            ShowToast(value ? "Pinned Always on Top" : "Unpinned");
        }

        private void UpdateHeaderButtonStates()
        {
            ApplyHeaderBtnVisual(_drawerBtn, _drawerBtnIcon, _drawerOpen);
            ApplyHeaderBtnVisual(_pinBtn, _pinBtnIcon, Topmost);
            ApplyHeaderBtnVisual(_settingsBtn, _settingsBtnIcon, _settingsOpen);
        }

        private static void ApplyHeaderBtnVisual(Button? btn, Path? icon, bool active)
        {
            if (btn == null || icon == null) return;
            if (active)
            {
                BindRes(btn, Control.BackgroundProperty, "BrushAccentBg");
                BindRes(btn, Control.BorderBrushProperty, "BrushAccent");
                BindRes(icon, Shape.StrokeProperty, "BrushAccent");
            }
            else
            {
                btn.Background = Brushes.Transparent;
                btn.BorderBrush = Brushes.Transparent;
                BindRes(icon, Shape.StrokeProperty, "BrushTextSecondary");
            }
        }

        private void UpdateThemeButtonsUi()
        {
            string pref = SettingsManager.NormalizeThemePreference(_settings.ThemePreference);
            if (_themeStatusTag != null)
            {
                _themeStatusTag.Text = pref == "Auto"
                    ? $"Windows {(_isLightTheme ? "Light" : "Dark")}"
                    : pref;
            }
            foreach (var (mode, btn, lbl) in _themeButtons)
            {
                bool act = string.Equals(mode, pref, StringComparison.OrdinalIgnoreCase);
                BindRes(btn, Control.BackgroundProperty, act ? "BrushAccentBg" : "BrushSectionBg");
                BindRes(btn, Control.BorderBrushProperty, act ? "BrushAccent" : "BrushSectionBorder");
                BindRes(lbl, TextBlock.ForegroundProperty, act ? "BrushAccent" : "BrushTextSecondary");
                lbl.FontWeight = act ? FontWeights.SemiBold : FontWeights.Normal;
            }
        }

        private void UpdateAlertLeadButtons()
        {
            foreach (var (mins, btn, lbl) in _alertLeadButtons)
            {
                bool act = mins == _settings.UpcomingAlertMinutes;
                BindRes(btn, Control.BackgroundProperty, act ? "BrushWarningBg" : "BrushSectionBg");
                BindRes(btn, Control.BorderBrushProperty, act ? "BrushWarning" : "BrushSectionBorder");
                BindRes(lbl, TextBlock.ForegroundProperty, act ? "BrushWarning" : "BrushTextSecondary");
                lbl.FontWeight = act ? FontWeights.SemiBold : FontWeights.Normal;
            }
        }

        private void ShowToast(string message, (bool IsAdd, CalendarEvent Event)? undoPayload = null, int plainToastMs = 2300)
        {
            if (_isEmbeddedHost && EmbeddedToastRequested != null)
            {
                _pendingUndo = undoPayload;
                bool undo = undoPayload.HasValue;
                Action? undoCb = undo ? () => { _ = UndoLastActionAsync(); } : null;
                EmbeddedToastRequested.Invoke(
                    message,
                    undo ? "Undo" : null,
                    undoCb,
                    undo ? 4500 : plainToastMs);
                return;
            }
            _toastText.Text = message;
            _pendingUndo = undoPayload;
            bool hasUndo = undoPayload.HasValue;
            _toastUndoBtn.Visibility = hasUndo ? Visibility.Visible : Visibility.Collapsed;
            _toastBorder.IsHitTestVisible = hasUndo;
            _toastBorder.Visibility = Visibility.Visible;
            _toastTimer.Stop();
            _toastTimer.Interval = TimeSpan.FromMilliseconds(hasUndo ? 4500 : plainToastMs);
            _toastTimer.Start();
        }

        private static Border CreateSettingsGroupCard()
        {
            var b = new Border
            {
                CornerRadius = new CornerRadius(9),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(9, 8, 9, 8),
                Margin = new Thickness(0, 0, 0, 8)
            };
            BindRes(b, Border.BackgroundProperty, "BrushControlBg");
            BindRes(b, Border.BorderBrushProperty, "BrushSectionBorder");
            return b;
        }

        private static Border CreateHairline()
        {
            var b = new Border { Height = 1, Margin = new Thickness(0, 2, 0, 2) };
            BindRes(b, Border.BackgroundProperty, "BrushSectionBorder");
            return b;
        }

        private static NamedButton BuildFluentSwitchRow(string label, string? sublabel, bool initial, Action<bool> onChanged)
        {
            bool state = initial;
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var textCol = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            var mainTb = new TextBlock { Text = label, FontFamily = UiFont, FontSize = 11.5, FontWeight = FontWeights.Medium };
            BindRes(mainTb, TextBlock.ForegroundProperty, "BrushTextPrimary");
            textCol.Children.Add(mainTb);
            if (!string.IsNullOrEmpty(sublabel))
            {
                var subTb = new TextBlock { Text = sublabel, FontFamily = UiFont, FontSize = 10 };
                BindRes(subTb, TextBlock.ForegroundProperty, "BrushTextSecondary");
                textCol.Children.Add(subTb);
            }
            Grid.SetColumn(textCol, 0);
            grid.Children.Add(textCol);

            var track = new Border { Width = 38, Height = 20, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center };
            var knob = new Ellipse { Width = 14, Height = 14, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(2, 0, 2, 0) };
            track.Child = knob;
            Grid.SetColumn(track, 1);
            grid.Children.Add(track);

            var btn = CreateRoundedButton(grid, 6, new Thickness(2, 5, 2, 5));
            btn.Background = Brushes.Transparent;
            btn.BorderBrush = Brushes.Transparent;
            btn.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            btn.Tag = (track, knob, state);
            AutomationProperties.SetName(btn, label);
            UpdateFluentSwitchVisual(btn, state);

            btn.Click += (_, _) =>
            {
                var tuple = ((Border Track, Ellipse Knob, bool Checked))btn.Tag;
                bool next = !tuple.Checked;
                UpdateFluentSwitchVisual(btn, next);
                onChanged(next);
            };
            return btn;
        }

        private static void UpdateFluentSwitchVisual(Button btn, bool isOn)
        {
            var (track, knob, _) = ((Border, Ellipse, bool))btn.Tag;
            btn.Tag = (track, knob, isOn);
            if (btn is NamedButton named) named.IsOn = isOn;
            BindRes(track, Border.BackgroundProperty, isOn ? "BrushAccent" : "BrushSwitchTrackOff");
            BindRes(track, Border.BorderBrushProperty, isOn ? "BrushAccent" : "BrushSwitchBorderOff");
            BindRes(knob, Shape.FillProperty, isOn ? "BrushAccentFg" : "BrushSwitchKnobOff");
            knob.HorizontalAlignment = isOn ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        }

        private static TextBox CreateCompactSettingInput(string tooltip, string value, Action<string> onSave)
        {
            var tb = new TextBox
            {
                Text = value,
                FontFamily = UiFont,
                FontSize = 11,
                Padding = new Thickness(6, 3, 6, 3),
                BorderThickness = new Thickness(1),
                ToolTip = tooltip
            };
            BindRes(tb, Control.BackgroundProperty, "BrushSectionBg");
            BindRes(tb, Control.BorderBrushProperty, "BrushControlBorder");
            BindRes(tb, Control.ForegroundProperty, "BrushTextPrimary");
            BindRes(tb, TextBoxBase.CaretBrushProperty, "BrushTextPrimary");
            tb.LostFocus += (_, _) => onSave(tb.Text.Trim());
            return tb;
        }

        private static PasswordBox CreateCompactPasswordInput(string tooltip, string value, Action<string> onSave)
        {
            var pb = new PasswordBox
            {
                Password = value,
                FontFamily = UiFont,
                FontSize = 11,
                Padding = new Thickness(6, 3, 6, 3),
                BorderThickness = new Thickness(1),
                ToolTip = tooltip
            };
            BindRes(pb, Control.BackgroundProperty, "BrushSectionBg");
            BindRes(pb, Control.BorderBrushProperty, "BrushControlBorder");
            BindRes(pb, Control.ForegroundProperty, "BrushTextPrimary");
            pb.LostFocus += (_, _) => onSave(pb.Password.Trim());
            return pb;
        }

        private static StackPanel WrapLabeledInput(string label, Control box)
        {
            var sp = new StackPanel { Margin = new Thickness(0, 0, 0, 5) };
            var l = new TextBlock { Text = label, FontFamily = UiFont, FontSize = 10, Margin = new Thickness(0, 0, 0, 2) };
            BindRes(l, TextBlock.ForegroundProperty, "BrushTextSecondary");
            AutomationProperties.SetName(box, label);
            sp.Children.Add(l);
            sp.Children.Add(box);
            return sp;
        }

        private static bool IsInsideButton(DependencyObject? source)
        {
            DependencyObject? cur = source;
            while (cur != null)
            {
                if (cur is ButtonBase) return true;
                cur = cur is Visual || cur is System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(cur)
                    : LogicalTreeHelper.GetParent(cur);
            }
            return false;
        }

        private static void DisableTouchGestures(DependencyObject el)
        {
            Stylus.SetIsPressAndHoldEnabled(el, false);
            Stylus.SetIsFlicksEnabled(el, false);
            Stylus.SetIsTapFeedbackEnabled(el, false);
        }

        private static Thumb CreateResizeThumb(Cursor cursor, double width, double height)
        {
            const string thumbXaml =
                "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='Thumb'>" +
                "  <Border Background='Transparent'/>" +
                "</ControlTemplate>";

            var t = new Thumb
            {
                Cursor = cursor,
                Focusable = false,
                Template = (ControlTemplate)XamlReader.Parse(thumbXaml)
            };
            if (!double.IsNaN(width)) t.Width = width;
            if (!double.IsNaN(height)) t.Height = height;
            DisableTouchGestures(t);
            return t;
        }

        private static void BindRes(FrameworkElement el, DependencyProperty prop, string resKey) =>
            el.SetResourceReference(prop, resKey);

        private static Path CreateVectorIcon(string geometry, double size, string strokeResKey, double strokeWidth = 1.7)
        {
            var p = new Path
            {
                Data = Geometry.Parse(geometry),
                Width = size,
                Height = size,
                Stretch = Stretch.Uniform,
                StrokeThickness = strokeWidth,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            BindRes(p, Shape.StrokeProperty, strokeResKey);
            return p;
        }

        private static (Button Btn, Path Icon) CreateHeaderIconButton(string geo, string tooltip, double size = 32)
        {
            double iconBox = size >= 30 ? 14.5 : size * 0.55;
            var icon = new Path
            {
                Data = Geometry.Parse(geo),
                StrokeThickness = 2.0,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round
            };
            BindRes(icon, Shape.StrokeProperty, "BrushTextSecondary");

            var canvas = new Canvas { Width = 24, Height = 24 };
            canvas.Children.Add(icon);
            var viewbox = new Viewbox
            {
                Width = iconBox,
                Height = iconBox,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = canvas
            };

            var btn = CreateRoundedButton(viewbox, cornerRadius: 8, padding: new Thickness(0));
            btn.Width = size;
            btn.Height = size;
            btn.ToolTip = tooltip;
            btn.Background = Brushes.Transparent;
            btn.BorderBrush = Brushes.Transparent;
            return (btn, icon);
        }

        private static NamedButton CreateRoundedButton(object content, double cornerRadius, Thickness padding)
        {
            string cr = cornerRadius.ToString(CultureInfo.InvariantCulture);
            string xaml =
                "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
                "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='Button'>" +
                "<Border x:Name='bd' CornerRadius='" + cr + "' Background='{TemplateBinding Background}' " +
                "BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}' SnapsToDevicePixels='True'>" +
                "  <Grid>" +
                "    <Border x:Name='ov' CornerRadius='" + cr + "' Background='Transparent' IsHitTestVisible='False'/>" +
                "    <ContentPresenter Margin='{TemplateBinding Padding}' HorizontalAlignment='{TemplateBinding HorizontalContentAlignment}' VerticalAlignment='{TemplateBinding VerticalContentAlignment}'/>" +
                "  </Grid>" +
                "</Border>" +
                "<ControlTemplate.Triggers>" +
                "  <Trigger Property='IsMouseOver' Value='True'>" +
                "    <Setter TargetName='ov' Property='Background' Value='{DynamicResource BrushHoverOverlay}'/>" +
                "  </Trigger>" +
                "  <Trigger Property='IsPressed' Value='True'>" +
                "    <Setter TargetName='ov' Property='Background' Value='{DynamicResource BrushPressOverlay}'/>" +
                "  </Trigger>" +
                "</ControlTemplate.Triggers>" +
                "</ControlTemplate>";

            return new NamedButton
            {
                Content = content,
                Padding = padding,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                FocusVisualStyle = KeyboardFocusStyle,
                Template = (ControlTemplate)XamlReader.Parse(xaml)
            };
        }

        private static Style CreateKeyboardFocusStyle()
        {
            const string xaml =
                "<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='Control'>" +
                "  <Setter Property='Template'>" +
                "    <Setter.Value>" +
                "      <ControlTemplate>" +
                "        <Rectangle Margin='-2' RadiusX='8' RadiusY='8' StrokeThickness='1.5' Stroke='{DynamicResource BrushFocusRing}' SnapsToDevicePixels='True'/>" +
                "      </ControlTemplate>" +
                "    </Setter.Value>" +
                "  </Setter>" +
                "</Style>";
            return (Style)XamlReader.Parse(xaml);
        }

        private void ApplyScrollBarResources()
        {
            const string xaml =
                "<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
                "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ScrollBar'>" +
                "  <Setter Property='Width' Value='6'/>" +
                "  <Setter Property='MinWidth' Value='6'/>" +
                "  <Setter Property='Background' Value='Transparent'/>" +
                "  <Setter Property='Template'>" +
                "    <Setter.Value>" +
                "      <ControlTemplate TargetType='ScrollBar'>" +
                "        <Track x:Name='PART_Track' IsDirectionReversed='True'>" +
                "          <Track.Thumb>" +
                "            <Thumb>" +
                "              <Thumb.Template>" +
                "                <ControlTemplate TargetType='Thumb'>" +
                "                  <Border x:Name='t' CornerRadius='3' Background='{DynamicResource BrushScrollThumb}'/>" +
                "                  <ControlTemplate.Triggers>" +
                "                    <Trigger Property='IsMouseOver' Value='True'>" +
                "                      <Setter TargetName='t' Property='Background' Value='{DynamicResource BrushScrollThumbHover}'/>" +
                "                    </Trigger>" +
                "                  </ControlTemplate.Triggers>" +
                "                </ControlTemplate>" +
                "              </Thumb.Template>" +
                "            </Thumb>" +
                "          </Track.Thumb>" +
                "        </Track>" +
                "      </ControlTemplate>" +
                "    </Setter.Value>" +
                "  </Setter>" +
                "</Style>";
            Resources[typeof(ScrollBar)] = (Style)XamlReader.Parse(xaml);
        }

        #endregion
    }
}
