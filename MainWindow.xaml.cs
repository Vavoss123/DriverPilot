using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Management;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using DriverPilot.Services;
using WinForms = System.Windows.Forms;

namespace DriverPilot
{
    public partial class MainWindow : Window
    {
        private readonly AppSettings _settings = AppSettings.Load();
        private readonly WinForms.NotifyIcon _tray;
        private readonly DispatcherTimer _timer;
        private List<InstalledDriver> _drivers = new();
        private List<DriverUpdate> _updates = new();
        private bool _checking, _installing, _exiting, _loadingSettings, _trayHintShown;

        public MainWindow(bool startMinimized, bool scanOnStart)
        {
            InitializeComponent();
            _tray = CreateTrayIcon();
            LoadSettingsIntoUi();

            // Re-evaluate every 15 minutes; actually checks once the chosen interval has passed
            // (this copes with sleep/hibernate better than a single long timer).
            _timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(15) };
            _timer.Tick += async (_, _) => { if (IsCheckDue()) await CheckForUpdatesAsync(userInitiated: false); };
            _timer.Start();

            Dispatcher.InvokeAsync(async () => await InitAsync(startMinimized || scanOnStart));
        }

        // ---------- startup ----------

        private async Task InitAsync(bool checkNow)
        {
            SetBusy(true, "Reading your hardware…");
            try
            {
                var hw = await Task.Run(HardwareService.GetHardware);
                HardwareList.ItemsSource = hw;
                foreach (var (label, url) in HardwareService.GetVendorLinks(hw))
                {
                    var b = new Button { Content = $"{label} ↗", Style = (Style)FindResource("SecondaryButton"), Margin = new Thickness(0, 0, 8, 0) };
                    b.Click += (_, _) => OpenUrl(url);
                    VendorLinks.Children.Add(b);
                }
                var cpu = hw.FirstOrDefault(h => h.Category == "Processor")?.Name;
                var gpu = hw.FirstOrDefault(h => h.Category == "Graphics")?.Name;
                HeaderStatus.Text = string.Join("  ·  ", new[] { cpu, gpu }.Where(s => !string.IsNullOrEmpty(s)));

                StatusText.Text = "Reading installed drivers…";
                _drivers = await Task.Run(HardwareService.GetInstalledDrivers);
                ApplyDriverFilter();
                StatusText.Text = $"{_drivers.Count} drivers installed · {_drivers.Count(d => d.IsOld)} older than 3 years";
            }
            catch (Exception ex)
            {
                StatusText.Text = "Could not read hardware info: " + ex.Message;
            }
            finally { SetBusy(false); }

            if (checkNow || IsCheckDue()) await CheckForUpdatesAsync(userInitiated: false);
        }

        private bool IsCheckDue() =>
            _settings.LastCheck == null || DateTime.Now - _settings.LastCheck.Value >= TimeSpan.FromHours(_settings.CheckIntervalHours);

        // ---------- update check ----------

        private async void CheckButton_Click(object sender, RoutedEventArgs e) => await CheckForUpdatesAsync(userInitiated: true);

        private async Task CheckForUpdatesAsync(bool userInitiated)
        {
            if (_checking || _installing) return;
            _checking = true;
            CheckButton.IsEnabled = InstallButton.IsEnabled = false;
            SetBusy(true, "Checking Windows Update for newer drivers… (can take a minute)");
            try
            {
                var found = await Task.Run(DriverUpdateService.Search);
                var known = new HashSet<string>(_settings.KnownUpdateIds);
                foreach (var u in found) u.IsNew = !known.Contains(u.Id);
                int newCount = found.Count(u => u.IsNew);

                _updates = found;
                UpdatesGrid.ItemsSource = _updates;
                UpdatesEmpty.Text = found.Count == 0 ? "✓ Your drivers are up to date." : "";
                InstallButton.IsEnabled = found.Count > 0;

                _settings.LastCheck = DateTime.Now;
                _settings.KnownUpdateIds = known.Union(found.Select(u => u.Id)).ToList();
                _settings.Save();

                string summary = found.Count == 0 ? "Drivers are up to date"
                    : $"{found.Count} driver update{(found.Count == 1 ? "" : "s")} available";
                StatusText.Text = $"{summary} · last checked {DateTime.Now:t}";
                _tray.Text = "DriverPilot — " + summary;

                if (newCount > 0 && _settings.Notify)
                {
                    var names = string.Join("\n", found.Where(u => u.IsNew).Take(3).Select(u => "• " + u.Title));
                    _tray.ShowBalloonTip(10000, $"{newCount} new driver update{(newCount == 1 ? "" : "s")} available", names + "\nClick to review.", WinForms.ToolTipIcon.Info);
                }
                if (userInitiated && found.Count > 0) Tabs.SelectedItem = UpdatesTab;
            }
            catch (Exception ex)
            {
                StatusText.Text = "Couldn't reach Windows Update: " + ex.Message;
                if (userInitiated) MessageBox.Show(this, "Couldn't check for updates:\n\n" + ex.Message, "DriverPilot", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                _checking = false;
                CheckButton.IsEnabled = true;
                InstallButton.IsEnabled = _updates.Count > 0;
                SetBusy(false);
            }
        }

        // ---------- install ----------

        private async void InstallButton_Click(object sender, RoutedEventArgs e)
        {
            UpdatesGrid.CommitEdit(DataGridEditingUnit.Row, true);
            var selected = _updates.Where(u => u.Selected).ToList();
            if (selected.Count == 0) { MessageBox.Show(this, "Tick at least one driver to install.", "DriverPilot"); return; }

            if (!DriverUpdateService.IsAdmin)
            {
                if (MessageBox.Show(this, "Installing drivers needs administrator rights.\n\nRestart DriverPilot as administrator now? It will re-scan automatically.",
                        "DriverPilot", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                try
                {
                    Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--elevated") { UseShellExecute = true, Verb = "runas" });
                    ExitApp();
                }
                catch (Win32Exception) { /* user cancelled the UAC prompt */ }
                return;
            }

            if (MessageBox.Show(this, $"Install {selected.Count} driver update(s)?\n\nDriverPilot will try to create a System Restore point first so you can roll back if anything goes wrong.",
                    "DriverPilot", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;

            _installing = true;
            CheckButton.IsEnabled = InstallButton.IsEnabled = false;
            SetBusy(true, "Creating a restore point…");
            try
            {
                await Task.Run(TryCreateRestorePoint);
                var progress = new Progress<string>(s => StatusText.Text = s);
                var result = await Task.Run(() => DriverUpdateService.Install(selected, progress));
                StatusText.Text = result.Message;
                MessageBox.Show(this, result.Message, "DriverPilot", MessageBoxButton.OK,
                    result.Failed > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                StatusText.Text = "Install failed: " + ex.Message;
                MessageBox.Show(this, "Install failed:\n\n" + ex.Message, "DriverPilot", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                _installing = false;
                SetBusy(false);
                CheckButton.IsEnabled = true;
            }
            _drivers = await Task.Run(HardwareService.GetInstalledDrivers);
            ApplyDriverFilter();
            await CheckForUpdatesAsync(userInitiated: false);
        }

        private static void TryCreateRestorePoint()
        {
            try
            {
                using var sr = new ManagementClass(new ManagementScope(@"\\.\root\default"), new ManagementPath("SystemRestore"), null);
                var args = sr.GetMethodParameters("CreateRestorePoint");
                args["Description"] = "DriverPilot driver update";
                args["RestorePointType"] = 10; // DEVICE_DRIVER_INSTALL
                args["EventType"] = 100;       // BEGIN_SYSTEM_CHANGE
                sr.InvokeMethod("CreateRestorePoint", args, null);
            }
            catch { /* System Restore may be disabled; continue anyway */ }
        }

        // ---------- installed drivers ----------

        private void Filter_Changed(object sender, RoutedEventArgs e) => ApplyDriverFilter();

        private void ApplyDriverFilter()
        {
            if (DriversGrid == null) return;
            var q = SearchBox.Text.Trim();
            IEnumerable<InstalledDriver> list = _drivers;
            if (q.Length > 0)
                list = list.Where(d => d.Device.Contains(q, StringComparison.OrdinalIgnoreCase)
                                    || d.Provider.Contains(q, StringComparison.OrdinalIgnoreCase)
                                    || d.Class.Contains(q, StringComparison.OrdinalIgnoreCase));
            if (OldOnly.IsChecked == true) list = list.Where(d => d.IsOld);
            DriversGrid.ItemsSource = list.ToList();
        }

        // ---------- settings ----------

        private void LoadSettingsIntoUi()
        {
            _loadingSettings = true;
            StartWithWindowsBox.IsChecked = AppSettings.StartWithWindows;
            TrayBox.IsChecked = _settings.MinimizeToTray;
            NotifyBox.IsChecked = _settings.Notify;
            IntervalBox.SelectedItem = IntervalBox.Items.Cast<ComboBoxItem>()
                .FirstOrDefault(i => (string)i.Tag == _settings.CheckIntervalHours.ToString()) ?? IntervalBox.Items[1];
            AdminNote.Text = DriverUpdateService.IsAdmin
                ? "Running as administrator — drivers can be installed directly."
                : "Running without administrator rights. Scanning works normally; DriverPilot will ask for permission when you install drivers.";
            _loadingSettings = false;
        }

        private void Settings_Changed(object sender, RoutedEventArgs e)
        {
            if (_loadingSettings || !IsInitialized) return;
            _settings.MinimizeToTray = TrayBox.IsChecked == true;
            _settings.Notify = NotifyBox.IsChecked == true;
            if (IntervalBox.SelectedItem is ComboBoxItem item) _settings.CheckIntervalHours = int.Parse((string)item.Tag);
            _settings.Save();
            if (ReferenceEquals(sender, StartWithWindowsBox))
            {
                try { AppSettings.StartWithWindows = StartWithWindowsBox.IsChecked == true; }
                catch (Exception ex) { MessageBox.Show(this, "Couldn't change startup setting: " + ex.Message, "DriverPilot"); }
            }
        }

        // ---------- tray ----------

        private WinForms.NotifyIcon CreateTrayIcon()
        {
            var icon = new WinForms.NotifyIcon
            {
                Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? System.Drawing.SystemIcons.Application,
                Text = "DriverPilot",
                Visible = true,
                ContextMenuStrip = new WinForms.ContextMenuStrip(),
            };
            icon.ContextMenuStrip.Items.Add("Open DriverPilot", null, (_, _) => ShowFromTray(false));
            icon.ContextMenuStrip.Items.Add("Check for updates now", null, async (_, _) => await CheckForUpdatesAsync(userInitiated: false));
            icon.ContextMenuStrip.Items.Add(new WinForms.ToolStripSeparator());
            icon.ContextMenuStrip.Items.Add("Exit", null, (_, _) => ExitApp());
            icon.DoubleClick += (_, _) => ShowFromTray(false);
            icon.BalloonTipClicked += (_, _) => ShowFromTray(true);
            return icon;
        }

        private void ShowFromTray(bool updatesTab)
        {
            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            if (updatesTab) Tabs.SelectedItem = UpdatesTab;
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            if (!_exiting && _settings.MinimizeToTray)
            {
                e.Cancel = true;
                Hide();
                if (!_trayHintShown)
                {
                    _trayHintShown = true;
                    _tray.ShowBalloonTip(4000, "DriverPilot is still running", "It will keep checking for driver updates in the background. Right-click the tray icon to exit.", WinForms.ToolTipIcon.None);
                }
                return;
            }
            base.OnClosing(e);
        }

        protected override void OnClosed(EventArgs e)
        {
            base.OnClosed(e);
            ExitApp();
        }

        private void ExitApp()
        {
            if (_installing && MessageBox.Show("A driver install is in progress. Exit anyway?", "DriverPilot", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            _exiting = true;
            _timer.Stop();
            _tray.Visible = false;
            _tray.Dispose();
            Application.Current.Shutdown();
        }

        // ---------- helpers ----------

        private void SetBusy(bool busy, string? message = null)
        {
            Busy.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            if (message != null) StatusText.Text = message;
        }

        private static void OpenUrl(string url)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
        }
    }
}
