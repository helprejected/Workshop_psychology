using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Threading;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace MurmurBuddy
{
    public sealed partial class BuddyController : IDisposable
    {
        private const int PortDefault = 4173;
        private const int BuddyPad = 12;
        private const int BuddySize = 104;
        private const int SpriteSize = BuddySize + 2 * BuddyPad;
        private const int TrailHeight = 64;
        private const int AnchorGap = 2;
        private const int EdgeGap = 24;

        private const string ManualPinHelp =
            "Murmur buddy is now shown in the taskbar so you can pin it manually.\n\n" +
            "1. Press Win+Tab to open Task View.\n" +
            "2. Right-click Murmur buddy and choose \"Pin to desktop\" (or \"Show on all desktops\").\n" +
            "3. When you are done, right-click the Murmur buddy tray icon and choose \"Restore hidden taskbar\" to hide the taskbar button again.";

        private readonly Random _random = new Random();
        private readonly string _dashboardUrl;
        private readonly Window _window;
        private readonly Button _buddyButton;
        private readonly Popup _bubblePopup;
        private readonly Grid _bubbleRoot;
        private readonly Border _bubbleCard;
        private readonly TextBlock _reminderText;
        private readonly Button _remindButton;
        private readonly Button _dashboardButton;
        private readonly Button _exitButton;
        private readonly DispatcherTimer _reminderTimer, _calendarTimer;

        private HwndSource _hwndSource;
        private HwndSourceHook _hitTestHook;
        private Point _dragStart;
        private bool _initialized;
        private bool _bubbleOpen;
        private bool _focusOnOpen;
        private bool _dragArmed;
        private bool _suppressClick;
        private bool _reminderActive;
        private bool _closing;
        private bool _manualTaskbarMode;

        private Drawing.Icon _trayIconImage;
        private Forms.NotifyIcon _notifyIcon;
        private Forms.ContextMenuStrip _trayMenu;
        private Forms.ToolStripMenuItem _showTrayItem;
        private Forms.ToolStripMenuItem _hideTrayItem;
        private Forms.ToolStripMenuItem _restoreTaskbarItem;

        public Window Window
        {
            get { return _window; }
        }

        public BuddyController()
        {
            _dashboardUrl = BuildDashboardUrl(ReadPort());
            _window = LoadWindow();
            _buddyButton = Find<Button>("BuddyButton");
            _bubblePopup = Find<Popup>("BubblePopup");
            _bubbleRoot = Find<Grid>("BubbleRoot");
            _bubbleCard = Find<Border>("BubbleCard");
            _reminderText = Find<TextBlock>("ReminderText");
            _remindButton = Find<Button>("RemindButton");
            _dashboardButton = Find<Button>("DashboardButton");
            _exitButton = Find<Button>("ExitButton");
            InitializeVoice();
            InitializeCalendar();
            InitializeCards();

            _bubblePopup.PlacementTarget = _window;
            _bubblePopup.Placement = PlacementMode.Relative;

            _reminderTimer = new DispatcherTimer();
            _reminderTimer.Interval = TimeSpan.FromMinutes(1);
            _reminderTimer.Tick += OnReminderTick;

            _window.SourceInitialized += OnSourceInitialized;
            _window.Loaded += OnLoaded;
            _window.Closed += OnClosed;
            _window.LocationChanged += OnLocationChanged;
            _window.Deactivated += OnDeactivated;
            _window.PreviewKeyDown += OnWindowPreviewKeyDown;

            _buddyButton.Click += OnBuddyClick;
            _buddyButton.PreviewMouseLeftButtonDown += OnBuddyMouseDown;
            _buddyButton.PreviewMouseMove += OnBuddyMouseMove;
            _buddyButton.PreviewMouseLeftButtonUp += OnBuddyMouseUp;
            _buddyButton.LostMouseCapture += OnBuddyLostMouseCapture;

            _bubbleRoot.PreviewKeyDown += OnBubblePreviewKeyDown;
            InitializePopupLayout();
            _bubblePopup.Opened += OnPopupOpened;
            _remindButton.Click += OnRemindClick;
            _dashboardButton.Click += OnDashboardClick;
            _exitButton.Click += OnExitClick;

            SetInitialBuddyPosition();
            RefreshReminder();
            _calendarTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _calendarTimer.Tick += delegate { RefreshCalendar(false); };
        }

        public void Dispose()
        {
            CloseCards(false);
            _calendarTimer.Stop();
            StopWatchingCalendar();
            StopMotion();
            ShutdownVoice();
            if (_notifyIcon != null)
            {
                try { _notifyIcon.Visible = false; }
                catch { }
                _notifyIcon.Dispose();
                _notifyIcon = null;
            }
            if (_trayMenu != null)
            {
                _trayMenu.Dispose();
                _trayMenu = null;
            }
            if (_trayIconImage != null)
            {
                _trayIconImage.Dispose();
                _trayIconImage = null;
            }
        }

        private static int ReadPort()
        {
            string raw = Environment.GetEnvironmentVariable("PORT");
            int port;
            if (!string.IsNullOrEmpty(raw) &&
                int.TryParse(raw.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out port) &&
                port >= 1 && port <= 65535)
            {
                return port;
            }
            return PortDefault;
        }

        private static string BuildDashboardUrl(int port)
        {
            return "http://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture) + "/";
        }

        private static Window LoadWindow()
        {
            Assembly assembly = Assembly.GetExecutingAssembly();
            using (Stream stream = assembly.GetManifestResourceStream("Buddy.xaml"))
            {
                if (stream == null)
                {
                    throw new InvalidOperationException("Embedded resource Buddy.xaml was not found.");
                }
                Window window = XamlReader.Load(stream) as Window;
                if (window == null)
                {
                    throw new InvalidOperationException("Buddy.xaml did not load a Window.");
                }
                return window;
            }
        }

        private T Find<T>(string name) where T : class
        {
            T value = _window.FindName(name) as T;
            if (value == null)
            {
                throw new InvalidOperationException("Buddy.xaml is missing " + name + ".");
            }
            return value;
        }

        private static double LimitValue(double value, double min, double max)
        {
            if (max < min) return (min + max) / 2.0;
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }

        private void SetInitialBuddyPosition()
        {
            Rect work = SystemParameters.WorkArea;
            _window.Left = work.Right - EdgeGap - BuddyPad - BuddySize;
            _window.Top = work.Bottom - EdgeGap - BuddyPad - BuddySize - TrailHeight;
        }

        private void LimitBuddyToWorkArea()
        {
            Rect work = SystemParameters.WorkArea;
            _window.Left = LimitValue(_window.Left, work.Left, work.Right - SpriteSize);
            _window.Top = LimitValue(_window.Top, work.Top, work.Bottom - SpriteSize - TrailHeight);
        }

        private void FocusCalendar()
        {
            _window.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(delegate
            {
                if (_bubbleOpen && _window.IsActive && !_closing)
                {
                    _bubbleRoot.Focus();
                }
            }));
        }

        private void ShowBubble(bool focusContent)
        {
            if (_bubbleOpen)
            {
                UpdateBubblePosition();
                if (focusContent) FocusCalendar();
                return;
            }
            _focusOnOpen = focusContent;
            _expanded = false;
            _weekOffset = 0;
            RefreshCalendar(true);
            RefreshVoice();
            Find<ScrollViewer>("CheckInScroll").ScrollToTop();
            _bubbleOpen = true;
            UpdateBubblePosition();
            _bubblePopup.IsOpen = true;
            UpdateBubblePosition();
        }

        private void HideBubble(bool returnFocus)
        {
            if (!_bubbleOpen) return;
            ResetMorph();
            _bubbleOpen = false;
            _focusOnOpen = false;
            _bubblePopup.IsOpen = false;
            CloseCards(false);
            SetDatePage(null);
            if (_capture == null && !_busy) _result = null;
            _reminderText.Visibility = Visibility.Collapsed;
            if (returnFocus && !_closing)
            {
                _buddyButton.Focus();
            }
        }

        private void ToggleBubble()
        {
            if (_bubbleOpen)
            {
                HideBubble(false);
            }
            else
            {
                ShowBubble(true);
            }
        }

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            IntPtr handle = new WindowInteropHelper(_window).Handle;
            _hwndSource = HwndSource.FromHwnd(handle);
            if (_hwndSource == null) return;
            _hitTestHook = new HwndSourceHook(HitTest);
            _hwndSource.AddHook(_hitTestHook);
        }

        // Follow the animated silhouette, never the shadow, stars or focus ring.
        private IntPtr HitTest(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg != 0x0084) return IntPtr.Zero;
            try
            {
                long value = lParam.ToInt64();
                long x = value & 0xFFFF;
                if (x >= 0x8000) x -= 0x10000;
                long y = (value >> 16) & 0xFFFF;
                if (y >= 0x8000) y -= 0x10000;
                Point local = _window.PointFromScreen(new Point(x, y));
                if (_sprite == null) return IntPtr.Zero;
                Point p = _window.TranslatePoint(local, _sprite);
                handled = true;
                if (InsideBerry(p)) return new IntPtr(1);
                return new IntPtr(-1);
            }
            catch
            {
                return IntPtr.Zero;
            }
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (_initialized) return;
            _initialized = true;
            _buddyButton.ApplyTemplate();
            // The star trail uses the feed even with the calendar closed.
            RefreshCalendar(false);
            _calendarTimer.Start();
            StartMotion();
            SetupTrayIcon();
            TryPinNow();
        }

        private void OnClosed(object sender, EventArgs e)
        {
            _closing = true;
            ShutdownVoice();
            StopMotion();
            if (_reminderTimer != null) _reminderTimer.Stop();
            ResetMorph();
            _calendarTimer.Stop();
            StopWatchingCalendar();
            _bubbleOpen = false;
            if (_bubblePopup != null) _bubblePopup.IsOpen = false;
            if (_hwndSource != null && _hitTestHook != null)
            {
                _hwndSource.RemoveHook(_hitTestHook);
                _hitTestHook = null;
            }
        }

        private void OnLocationChanged(object sender, EventArgs e)
        {
            if (_bubbleOpen) UpdateBubblePosition();
        }

        private void OnDeactivated(object sender, EventArgs e)
        {
            if (_bubbleOpen) HideBubble(false);
        }

        private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (!_bubbleOpen) return;
            if (e.Key == Key.Escape)
            {
                if (_cardsOpen) CloseCards(true);
                else if (_detailDay.HasValue) BackToWeek();
                else HideBubble(true);
                e.Handled = true;
            }
            else if (e.Key == Key.Tab && !_bubbleRoot.IsKeyboardFocusWithin)
            {
                Find<Button>(_cardsOpen ? "BackFromCards" : _detailDay.HasValue ? "BackToWeek" : "WeekTitle").Focus();
                e.Handled = true;
            }
        }

        // Buddy: keyboard/mouse click toggles; movement past the Windows drag threshold drags.
        private void OnBuddyMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left)
            {
                _dragArmed = true;
                _dragStart = e.GetPosition(_buddyButton);
                _suppressClick = false;
            }
        }

        private void OnBuddyMouseMove(object sender, MouseEventArgs e)
        {
            if (!_dragArmed) return;
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                _dragArmed = false;
                return;
            }
            Point point = e.GetPosition(_buddyButton);
            double dx = Math.Abs(point.X - _dragStart.X);
            double dy = Math.Abs(point.Y - _dragStart.Y);
            if (dx >= SystemParameters.MinimumHorizontalDragDistance ||
                dy >= SystemParameters.MinimumVerticalDragDistance)
            {
                _dragArmed = false;
                _suppressClick = true;
                try
                {
                    _buddyButton.ReleaseMouseCapture();
                    BeginTug(point.X - _dragStart.X);
                    _window.DragMove();
                }
                catch
                {
                    // The button can be released between the move event and DragMove.
                }
                EndTug();
                LimitBuddyToWorkArea();
                if (_bubbleOpen) UpdateBubblePosition();
                _window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(delegate
                {
                    _suppressClick = false;
                }));
            }
        }

        private void OnBuddyMouseUp(object sender, MouseButtonEventArgs e)
        {
            _dragArmed = false;
        }

        private void OnBuddyLostMouseCapture(object sender, MouseEventArgs e)
        {
            _dragArmed = false;
        }

        private void OnBuddyClick(object sender, RoutedEventArgs e)
        {
            if (_suppressClick)
            {
                _suppressClick = false;
                return;
            }
            if (!_bubbleOpen) Greet();
            ToggleBubble();
        }

        private void OnBubblePreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (_cardsOpen && _cardTitleScroll != null && (e.Key == Key.PageDown || e.Key == Key.PageUp))
            {
                if (e.Key == Key.PageDown) _cardTitleScroll.PageDown();
                else _cardTitleScroll.PageUp();
                e.Handled = true;
                return;
            }
            if (_detailDay.HasValue && (e.Key == Key.PageDown || e.Key == Key.PageUp))
            {
                var scroll = Find<ScrollViewer>("CheckInScroll");
                if (e.Key == Key.PageDown) scroll.PageDown();
                else scroll.PageUp();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Escape)
            {
                if (_cardsOpen) CloseCards(true);
                else if (_detailDay.HasValue) BackToWeek();
                else HideBubble(true);
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Tab)
            {
                Button[] buttons = _cardsOpen ? GameButtons() : CalendarButtons();
                IInputElement focused = Keyboard.FocusedElement;
                int index = -1;
                for (int i = 0; i < buttons.Length; i++)
                {
                    if (object.ReferenceEquals(buttons[i], focused))
                    {
                        index = i;
                        break;
                    }
                }
                bool backward = e.KeyboardDevice.Modifiers.HasFlag(ModifierKeys.Shift);
                if (backward && index < 0) index = 0;
                for (int i = 0; i < buttons.Length; i++)
                {
                    index = (index + (backward ? -1 : 1) + buttons.Length) % buttons.Length;
                    if (buttons[index].IsVisible && buttons[index].IsEnabled) break;
                }
                buttons[index].Focus();
                e.Handled = true;
            }
        }

        private void OnPopupOpened(object sender, EventArgs e)
        {
            if (_focusOnOpen)
            {
                _focusOnOpen = false;
                FocusCalendar();
            }
        }

        private void RefreshReminder()
        {
            string label = _reminderActive ? "Reminder set - Cancel" : "Remind me in 1 minute";
            _remindButton.Content = _reminderActive ? "\uE73E" : "\uE823";
            _remindButton.ToolTip = label;
            _remindButton.Background = _reminderActive ? TileFill : System.Windows.Media.Brushes.Transparent;
            System.Windows.Automation.AutomationProperties.SetName(_remindButton, label);
        }

        private void OnRemindClick(object sender, RoutedEventArgs e)
        {
            if (_reminderActive)
            {
                _reminderTimer.Stop();
                _reminderActive = false;
                RefreshReminder();
            }
            else
            {
                _reminderTimer.Stop();
                _reminderActive = true;
                _reminderText.Visibility = Visibility.Collapsed;
                RefreshReminder();
                _reminderTimer.Start();
            }
            if (_bubbleOpen) UpdateBubblePosition();
        }

        private void OnReminderTick(object sender, EventArgs e)
        {
            _reminderTimer.Stop();
            _reminderActive = false;
            RefreshReminder();
            _reminderText.Visibility = Visibility.Visible;
            if (_bubbleOpen)
            {
                UpdateBubblePosition();
            }
            else
            {
                // Quietly surface the reminder; focus moves only if this window is already active.
                if (!_window.IsVisible) ShowBuddy(false);
                ShowBubble(_window.IsActive);
            }
        }

        private void OnDashboardClick(object sender, RoutedEventArgs e)
        {
            HideBubble(false);
            try
            {
                ProcessStartInfo start = new ProcessStartInfo(_dashboardUrl);
                start.UseShellExecute = true;
                Process.Start(start);
            }
            catch (Exception ex)
            {
                try
                {
                    Console.Error.WriteLine("Murmur buddy: could not open the dashboard at " + _dashboardUrl + ": " + ex.Message);
                }
                catch
                {
                }
            }
        }

        private void OnExitClick(object sender, RoutedEventArgs e)
        {
            _window.Close();
        }

        // WinForms tray icon: visibility, input selection, pinning and quit.
        private void SetupTrayIcon()
        {
            if (_notifyIcon != null) return;
            _trayIconImage = LoadExecutableIcon();
            _trayMenu = new Forms.ContextMenuStrip();
            _showTrayItem = new Forms.ToolStripMenuItem("Show buddy");
            _hideTrayItem = new Forms.ToolStripMenuItem("Hide buddy");
            Forms.ToolStripMenuItem retryPinItem = new Forms.ToolStripMenuItem("Retry pin");
            Forms.ToolStripMenuItem manualPinItem = new Forms.ToolStripMenuItem("Pin manually (show taskbar button)...");
            _restoreTaskbarItem = new Forms.ToolStripMenuItem("Restore hidden taskbar");
            Forms.ToolStripMenuItem quitItem = new Forms.ToolStripMenuItem("Quit Murmur buddy");
            manualPinItem.ToolTipText = "Temporarily shows Murmur buddy in the taskbar so you can pin it from Task View (Win+Tab).";
            _restoreTaskbarItem.ToolTipText = "Hides the Murmur buddy taskbar button again.";

            _showTrayItem.Click += OnTrayShowClick;
            _hideTrayItem.Click += OnTrayHideClick;
            retryPinItem.Click += OnTrayRetryPinClick;
            manualPinItem.Click += OnTrayManualPinClick;
            _restoreTaskbarItem.Click += OnTrayRestoreTaskbarClick;
            quitItem.Click += OnTrayQuitClick;
            _trayMenu.Opening += OnTrayMenuOpening;

            _trayMenu.Items.AddRange(new Forms.ToolStripItem[]
            {
                _showTrayItem,
                _hideTrayItem,
                new Forms.ToolStripSeparator(),
                InputMenu.Create(delegate(string message)
                {
                    ShowTrayBalloon("Input device", message, Forms.ToolTipIcon.Warning);
                }),
                new Forms.ToolStripMenuItem("OpenRouter settings...", null, OnVoiceSettings),
                new Forms.ToolStripSeparator(),
                retryPinItem,
                manualPinItem,
                _restoreTaskbarItem,
                new Forms.ToolStripSeparator(),
                quitItem
            });
            _trayMenu.ShowItemToolTips = true;

            _notifyIcon = new Forms.NotifyIcon();
            _notifyIcon.Icon = _trayIconImage;
            _notifyIcon.Text = "Murmur buddy";
            _notifyIcon.ContextMenuStrip = _trayMenu;
            _notifyIcon.DoubleClick += OnTrayDoubleClick;
            _notifyIcon.Visible = true;
            UpdateTrayMenuState();
        }

        private static Drawing.Icon LoadExecutableIcon()
        {
            try
            {
                Drawing.Icon icon = Drawing.Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location);
                if (icon != null) return icon;
            }
            catch
            {
            }
            return (Drawing.Icon)Drawing.SystemIcons.Application.Clone();
        }

        private void OnTrayShowClick(object sender, EventArgs e)
        {
            ShowBuddy(true);
        }

        private void OnTrayHideClick(object sender, EventArgs e)
        {
            HideBuddy();
        }

        private void OnTrayRetryPinClick(object sender, EventArgs e)
        {
            ShowBuddy(false, false);
            bool pinned = TryPinNow();
            if (pinned)
            {
                ShowTrayBalloon("Murmur buddy", "Pinned to the desktop.", Forms.ToolTipIcon.Info);
            }
            else
            {
                ShowTrayBalloon("Murmur buddy", "Automatic pinning is unavailable. Use \"Pin manually (show taskbar button)...\" in this menu, then pin from Task View (Win+Tab).", Forms.ToolTipIcon.Info);
            }
        }

        private void OnTrayManualPinClick(object sender, EventArgs e)
        {
            ShowBuddy(false);
            _manualTaskbarMode = true;
            _window.ShowInTaskbar = true;
            UpdateTrayMenuState();
            try
            {
                MessageBox.Show(_window, ManualPinHelp, "Pin Murmur buddy manually", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            finally
            {
                UpdateTrayMenuState();
            }
            ShowTrayBalloon("Murmur buddy", "Taskbar button shown. Choose \"Restore hidden taskbar\" from this tray menu when you are done.", Forms.ToolTipIcon.Info);
        }

        private void OnTrayRestoreTaskbarClick(object sender, EventArgs e)
        {
            _manualTaskbarMode = false;
            _window.ShowInTaskbar = false;
            UpdateTrayMenuState();
        }

        private void OnTrayQuitClick(object sender, EventArgs e)
        {
            _window.Close();
        }

        private void OnTrayDoubleClick(object sender, EventArgs e)
        {
            ShowBuddy(true);
        }

        private void OnTrayMenuOpening(object sender, CancelEventArgs e)
        {
            UpdateTrayMenuState();
        }

        private void UpdateTrayMenuState()
        {
            if (_showTrayItem == null) return;
            bool visible = _window.IsVisible;
            _showTrayItem.Enabled = !visible;
            _hideTrayItem.Enabled = visible && _capture == null;
            if (_restoreTaskbarItem != null) _restoreTaskbarItem.Enabled = _manualTaskbarMode;
        }

        private void ShowBuddy(bool activate)
        {
            ShowBuddy(activate, true);
        }

        private void ShowBuddy(bool activate, bool pinOnShow)
        {
            bool wasVisible = _window.IsVisible;
            _window.ShowActivated = activate;
            if (!wasVisible) _window.Show();
            if (activate) _window.Activate();
            if (!wasVisible && pinOnShow) TryPinNow();
            UpdateTrayMenuState();
        }

        private void HideBuddy()
        {
            HideBubble(false);
            _window.Hide();
            UpdateTrayMenuState();
        }

        private bool TryPinNow()
        {
            IntPtr hwnd = new WindowInteropHelper(_window).Handle;
            if (hwnd == IntPtr.Zero) return false;
            try
            {
                return global::DesktopPin.TryPin(hwnd);
            }
            catch
            {
                return false;
            }
        }

        private void ShowTrayBalloon(string title, string text, Forms.ToolTipIcon icon)
        {
            if (_notifyIcon == null || !_notifyIcon.Visible) return;
            try
            {
                _notifyIcon.ShowBalloonTip(5000, title, text, icon);
            }
            catch
            {
            }
        }
    }

    internal static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            bool createdNew;
            using (Mutex mutex = new Mutex(true, "Local\\MurmurBuddy.SingleInstance", out createdNew))
            {
                if (!createdNew) return 0;
                Application app = null;
                BuddyController controller = null;
                try
                {
                    app = new Application();
                    app.ShutdownMode = ShutdownMode.OnLastWindowClose;
                    controller = new BuddyController();
                    app.Run(controller.Window);
                    return 0;
                }
                catch (Exception ex)
                {
                    try
                    {
                        MessageBox.Show("Murmur buddy could not start.\n\n" + ex.Message, "Murmur buddy", MessageBoxButton.OK, MessageBoxImage.Error);
                    }
                    catch
                    {
                    }
                    return 1;
                }
                finally
                {
                    if (controller != null) controller.Dispose();
                }
            }
        }
    }
}
