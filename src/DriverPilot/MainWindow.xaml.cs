using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using DriverPilot.Core;
using DriverPilot.Services;
using FluentWindow = Wpf.Ui.Controls.FluentWindow;
using WindowBackdropType = Wpf.Ui.Controls.WindowBackdropType;
using WinForms = System.Windows.Forms;

namespace DriverPilot
{
    /// <summary>
    /// The main window. Split by page into partial files:
    /// Dashboard, Drivers, Optimize, Settings, Tray and AppUpdate.
    /// </summary>
    public partial class MainWindow : FluentWindow
    {
        private readonly AppSettings _settings = AppSettings.Load();
        private readonly DispatcherTimer _updateTimer = new() { Interval = TimeSpan.FromMinutes(15) };
        private readonly DispatcherTimer _statsTimer = new() { Interval = TimeSpan.FromSeconds(2) };
        private readonly WinForms.NotifyIcon _tray;

        public MainWindow(StartupOptions options)
        {
            ApplyTheme(_settings.Theme);
            InitializeComponent();
            FitToScreen();
            UseSolidBackgroundOnWindows10();

            _tray = CreateTrayIcon();
            LoadSettingsIntoUi();
            ShowAdminState();
            AboutText.Text = $"DriverPilot {Assembly.GetExecutingAssembly().GetName().Version?.ToString(3)}";
            Nav.SelectedIndex = PageIndex(options.Page);
            _justUpdated = options.Updated;
            ShowAppUpdateState();
            AppSettings.RepairStartupEntry();

            // Driver checks: looked at every 15 minutes, actually run once the chosen interval has passed
            // (copes with sleep/hibernate better than one long timer).
            _updateTimer.Tick += async (_, _) =>
            {
                if (IsAppUpdateCheckDue()) await CheckAppUpdateAsync(userInitiated: false);
                if (IsCheckDue()) await CheckForUpdatesAsync(userInitiated: false);
            };
            _updateTimer.Start();
            _statsTimer.Tick += (_, _) => { if (IsVisible) UpdateStats(); };
            _statsTimer.Start();
            UpdateStats();

            bool checkNow = options.Minimized || (options.Elevated && options.Page == "drivers");
            Dispatcher.InvokeAsync(() => InitAsync(checkNow));
        }

        private async Task InitAsync(bool checkNow)
        {
            SetBusy(true, "Reading your hardware…");
            await Safe("Reading hardware", LoadHardwareAsync);
            StatusText.Text = "Reading installed drivers…";
            await Safe("Reading installed drivers", LoadDriversAsync);
            await Safe("Loading tweaks", LoadTweaksAsync);
            await Safe("Reading startup apps", RefreshStartupAsync);
            await Safe("Looking at running apps", RefreshProcessesAsync);
            await Safe("Scanning for junk files", ScanJunkAsync);
            SetBusy(false, _justUpdated ? $"Updated to DriverPilot {UpdateService.Current}."
                         : UserContext.TargetSid != null ? "Running as administrator on behalf of your account." : "Ready");
            UpdateHealth();

            if (_justUpdated)
            {
                _settings.LastAppUpdateCheck = DateTime.Now;
                ShowAppUpdateState("Updated! You're on the latest version.");
            }
            else if (IsAppUpdateCheckDue()) await CheckAppUpdateAsync(userInitiated: false);

            if (checkNow || IsCheckDue()) await CheckForUpdatesAsync(userInitiated: false);
        }

        /// <summary>Runs one loading step; a failure is logged and shown without stopping the others.</summary>
        private async Task Safe(string what, Func<Task> step)
        {
            try { await step(); }
            catch (Exception ex)
            {
                Log.Error(what, ex);
                StatusText.Text = $"{what} failed: {ex.Message}";
            }
        }

        // ---------- window ----------

        /// <summary>Keeps the window on screen on small or heavily scaled displays (e.g. 1366×768 at 125%).</summary>
        private void FitToScreen()
        {
            var area = SystemParameters.WorkArea;
            Width = Math.Min(Width, area.Width - 32);
            Height = Math.Min(Height, area.Height - 32);
            MinWidth = Math.Min(MinWidth, Width);
            MinHeight = Math.Min(MinHeight, Height);
        }

        /// <summary>Windows 10 has no Mica, so use the theme's solid background instead of a see-through window.</summary>
        private void UseSolidBackgroundOnWindows10()
        {
            if (WindowsVersion.IsWindows11) return;
            WindowBackdropType = WindowBackdropType.None;
            SetResourceReference(BackgroundProperty, "ApplicationBackgroundBrush");
        }

        // ---------- navigation ----------

        private static readonly string[] PageTags = { "home", "pc", "drivers", "optimize", "settings" };

        private static int PageIndex(string? page) => Math.Max(0, Array.IndexOf(PageTags, page ?? "home"));

        private string CurrentPage => (Nav.SelectedItem as ListBoxItem)?.Tag as string ?? "home";

        private void Nav_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (Nav.SelectedItem is not ListBoxItem item || Pages == null) return;
            var tag = (string)item.Tag;
            foreach (FrameworkElement page in Pages.Children)
                page.Visibility = (string)page.Tag == tag ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ShowPage(string tag, TabItem? tab = null)
        {
            Nav.SelectedIndex = PageIndex(tag);
            if (tab?.Parent is TabControl tc) tc.SelectedItem = tab;
        }

        // ---------- helpers ----------

        private void SetBusy(bool busy, string? message = null)
        {
            Busy.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            if (message != null) StatusText.Text = message;
        }

        private Task<bool> ConfirmAsync(string title, string text, string yes)
        {
            if (!IsVisible) ShowFromTray(null);
            return Dialogs.ConfirmAsync(title, text, yes);
        }

        private Task InfoAsync(string title, string text)
        {
            if (!IsVisible) ShowFromTray(null);
            return Dialogs.InfoAsync(title, text);
        }

        private static void OpenUrl(string url)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception ex) { Log.Error($"Opening {url}", ex); }
        }
    }
}
