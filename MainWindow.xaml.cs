using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Management;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Navigation;
using System.Windows.Threading;
using DriverPilot.Services;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;
using WinForms = System.Windows.Forms;
using Button = System.Windows.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;
using MessageBox = Wpf.Ui.Controls.MessageBox;
using MessageBoxResult = Wpf.Ui.Controls.MessageBoxResult;

namespace DriverPilot
{
    public partial class MainWindow : FluentWindow
    {
        private readonly AppSettings _settings = AppSettings.Load();
        private readonly WinForms.NotifyIcon _tray;
        private readonly DispatcherTimer _updateTimer, _statsTimer;

        private List<HardwareItem> _hardware = new();
        private List<InstalledDriver> _drivers = new();
        private List<DriverUpdate> _updates = new();
        private List<ProcessGroup> _procs = new();
        private List<StartupApp> _startup = new();
        private List<Tweak> _tweaks = new();
        private List<JunkCategory> _junk = CleanupService.Categories();

        private bool _checking, _installing, _exiting, _loadingSettings, _trayHintShown, _updatesChecked, _busyProcs;

        public MainWindow(bool startMinimized, bool scanOnStart, string? startPage)
        {
            ApplyTheme(_settings.Theme);
            InitializeComponent();
            _tray = CreateTrayIcon();
            LoadSettingsIntoUi();

            bool admin = DriverUpdateService.IsAdmin;
            AdminText.Text = admin ? "Running as administrator" : "Limited mode";
            AdminIcon.Symbol = admin ? SymbolRegular.ShieldCheckmark24 : SymbolRegular.Shield24;
            AdminButton.Visibility = admin ? Visibility.Collapsed : Visibility.Visible;
            AboutText.Text = $"DriverPilot {Assembly.GetExecutingAssembly().GetName().Version?.ToString(3)}";

            int hour = DateTime.Now.Hour;
            Greeting.Text = hour < 12 ? "Good morning" : hour < 18 ? "Good afternoon" : "Good evening";

            Nav.SelectedIndex = startPage switch { "pc" => 1, "drivers" => 2, "optimize" => 3, "settings" => 4, _ => 0 };

            // Driver checks: re-evaluated every 15 minutes, actually run once the chosen interval has passed.
            _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(15) };
            _updateTimer.Tick += async (_, _) => { if (IsCheckDue()) await CheckForUpdatesAsync(userInitiated: false); };
            _updateTimer.Start();

            _statsTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _statsTimer.Tick += (_, _) => { if (IsVisible) UpdateStats(); };
            _statsTimer.Start();
            UpdateStats();

            Dispatcher.InvokeAsync(async () => await InitAsync(startMinimized || scanOnStart));
        }

        // =====================================================================
        // Startup
        // =====================================================================

        private async Task InitAsync(bool checkNow)
        {
            SetBusy(true, "Reading your hardware…");
            try
            {
                _hardware = await Task.Run(HardwareService.GetHardware);
                HardwareList.ItemsSource = _hardware.Select(h => new { h.Category, h.Name, h.Details, Icon = IconFor(h.Category) }).ToList();
                foreach (var (label, url) in HardwareService.GetVendorLinks(_hardware))
                {
                    var b = new Wpf.Ui.Controls.Button { Content = label, Icon = new SymbolIcon(SymbolRegular.Open24), Margin = new Thickness(0, 0, 8, 0) };
                    b.Click += (_, _) => OpenUrl(url);
                    VendorLinks.Children.Add(b);
                }
                var cpu = _hardware.FirstOrDefault(h => h.Category == "Processor")?.Name;
                var gpu = _hardware.FirstOrDefault(h => h.Category == "Graphics")?.Name;
                var ram = _hardware.FirstOrDefault(h => h.Category == "Memory")?.Name;
                PcSummary.Text = string.Join("  ·  ", new[] { cpu, gpu, ram != null ? ram + " RAM" : null }.Where(s => !string.IsNullOrEmpty(s)));
                CpuSub.Text = cpu ?? "";

                StatusText.Text = "Reading installed drivers…";
                _drivers = await Task.Run(HardwareService.GetInstalledDrivers);
                ApplyDriverFilter();

                LoadTweaks();
                await RefreshStartupAsync();
                await RefreshProcessesAsync();
                await ScanJunkAsync();
                StatusText.Text = "Ready";
            }
            catch (Exception ex)
            {
                StatusText.Text = "Something went wrong while reading your PC: " + ex.Message;
            }
            finally { SetBusy(false); }

            if (checkNow || IsCheckDue()) await CheckForUpdatesAsync(userInitiated: false);
        }

        private static SymbolRegular IconFor(string category)
        {
            string name = category switch
            {
                "System" => "Window24",
                "Processor" => "DeveloperBoard24",
                "Graphics" => "Games24",
                "Memory" => "Memory16",
                "Motherboard" => "Board24",
                "BIOS" => "Settings24",
                "Storage" => "HardDrive20",
                "Network" => "Wifi124",
                "Audio" => "Speaker224",
                _ => "Info24",
            };
            return Enum.TryParse<SymbolRegular>(name, out var s) ? s : SymbolRegular.Info24;
        }

        // =====================================================================
        // Navigation
        // =====================================================================

        private void Nav_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (Nav.SelectedItem is not ListBoxItem item || Pages == null) return;
            var tag = (string)item.Tag;
            foreach (FrameworkElement page in Pages.Children)
                page.Visibility = (string)page.Tag == tag ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ShowPage(string tag, TabItem? tab = null)
        {
            Nav.SelectedItem = Nav.Items.Cast<ListBoxItem>().First(i => (string)i.Tag == tag);
            if (tab?.Parent is TabControl tc) tc.SelectedItem = tab;
        }

        private void GoDrivers_Click(object sender, RoutedEventArgs e) => ShowPage("drivers", UpdatesTab);
        private void GoStartup_Click(object sender, RoutedEventArgs e) => ShowPage("optimize", StartupTab);
        private void GoCleanup_Click(object sender, RoutedEventArgs e) => ShowPage("optimize", CleanTab);
        private void GoTweaks_Click(object sender, RoutedEventArgs e) => ShowPage("optimize", TweaksTab);

        // =====================================================================
        // Dashboard
        // =====================================================================

        private void UpdateStats()
        {
            var cpu = SystemStats.CpuPercent();
            CpuValue.Text = $"{cpu:0}%";
            CpuBar.Value = cpu;

            var (used, total, pct) = SystemStats.Memory();
            RamValue.Text = $"{pct}%";
            RamBar.Value = pct;
            RamSub.Text = $"{used:0.0} of {total:0.0} GB in use";

            var (free, size) = SystemStats.SystemDrive();
            DiskValue.Text = $"{free:0} GB";
            DiskBar.Value = size > 0 ? (size - free) / size * 100 : 0;
            DiskSub.Text = $"free of {size:0} GB";

            var up = SystemStats.Uptime;
            UptimeValue.Text = up.TotalDays >= 1 ? $"{(int)up.TotalDays}d {up.Hours}h" : $"{up.Hours}h {up.Minutes}m";
            UptimeSub.Text = up.TotalDays >= 7 ? "A restart would freshen things up" : "Since last restart";
        }

        private void UpdateHealth()
        {
            if (!_updatesChecked)
            {
                HealthDriversTitle.Text = "Drivers not checked yet";
                HealthDriversSub.Text = "Checks Windows Update for newer drivers for your hardware.";
            }
            else if (_updates.Count == 0)
            {
                HealthDriversTitle.Text = "Drivers are up to date";
                HealthDriversSub.Text = $"Last checked {_settings.LastCheck:g}.";
            }
            else
            {
                HealthDriversTitle.Text = $"{_updates.Count} driver update{(_updates.Count == 1 ? "" : "s")} available";
                HealthDriversSub.Text = string.Join(", ", _updates.Take(2).Select(u => u.Manufacturer != "" ? u.Manufacturer : u.Title)) + (_updates.Count > 2 ? "…" : "");
            }
            HealthDriversIcon.Symbol = _updatesChecked && _updates.Count == 0 ? SymbolRegular.Checkmark24 : SymbolRegular.ArrowSync24;

            var suggested = _procs.Where(p => p.Suggested).ToList();
            HealthBgTitle.Text = suggested.Count == 0 ? "Nothing unnecessary running" : $"{suggested.Count} background app{(suggested.Count == 1 ? "" : "s")} you probably don't need";
            HealthBgSub.Text = suggested.Count == 0 ? "Your background is clean." : $"Using {suggested.Sum(p => p.MemoryMb) / 1024:0.0} GB of memory: {string.Join(", ", suggested.Take(3).Select(p => p.Name))}{(suggested.Count > 3 ? "…" : "")}";
            BoostButton.IsEnabled = suggested.Count > 0;

            int on = _startup.Count(s => s.Enabled);
            HealthStartupTitle.Text = $"{on} app{(on == 1 ? "" : "s")} start with Windows";
            HealthStartupSub.Text = on > 8 ? "That's quite a few. Turning some off speeds up boot." : "Fewer startup apps means a faster boot.";

            long junk = _junk.Where(j => j.Bytes > 0).Sum(j => j.Bytes);
            HealthJunkTitle.Text = junk > 0 ? $"{SystemStats.FormatBytes(junk)} of junk files" : "Junk files";
            HealthJunkSub.Text = junk > 0 ? "Temp files, caches and crash reports that can go." : "Nothing much to clean.";

            int applied = _tweaks.Count(t => t.IsApplied);
            HealthTweaksTitle.Text = $"{applied} of {_tweaks.Count} tweaks applied";
            HealthTweaksSub.Text = "Privacy, performance and quality-of-life settings.";
        }

        private async void Boost_Click(object sender, RoutedEventArgs e)
        {
            await RefreshProcessesAsync();
            var targets = _procs.Where(p => p.Suggested).ToList();
            if (targets.Count == 0) { await InfoAsync("Nothing to boost", "No unnecessary background apps are running right now."); return; }

            var list = string.Join("\n", targets.Select(p => $"•  {p.Name}  ({p.MemoryText})"));
            if (!await ConfirmAsync("Boost now?", $"These will be closed:\n\n{list}\n\nThey'll start again next time you open them or sign in.", "Close them")) return;
            await EndProcessesAsync(targets);
        }

        // =====================================================================
        // Driver updates
        // =====================================================================

        private bool IsCheckDue() =>
            _settings.LastCheck == null || DateTime.Now - _settings.LastCheck.Value >= TimeSpan.FromHours(_settings.CheckIntervalHours);

        private async void CheckButton_Click(object sender, RoutedEventArgs e) => await CheckForUpdatesAsync(userInitiated: true);

        private async Task CheckForUpdatesAsync(bool userInitiated)
        {
            if (_checking || _installing) return;
            _checking = true;
            CheckButton.IsEnabled = InstallButton.IsEnabled = false;
            UpdatesEmptyText.Text = "Checking Windows Update…";
            SetBusy(true, "Checking Windows Update for newer drivers (this can take a minute)…");
            try
            {
                var found = await Task.Run(DriverUpdateService.Search);
                var known = new HashSet<string>(_settings.KnownUpdateIds);
                foreach (var u in found) u.IsNew = !known.Contains(u.Id);
                int newCount = found.Count(u => u.IsNew);

                _updates = found;
                _updatesChecked = true;
                UpdatesGrid.ItemsSource = _updates;
                UpdatesEmpty.Visibility = found.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                UpdatesEmptyIcon.Symbol = SymbolRegular.Checkmark24;
                UpdatesEmptyText.Text = "Your drivers are up to date.";

                _settings.LastCheck = DateTime.Now;
                _settings.KnownUpdateIds = known.Union(found.Select(u => u.Id)).ToList();
                _settings.Save();

                string summary = found.Count == 0 ? "Drivers are up to date" : $"{found.Count} driver update{(found.Count == 1 ? "" : "s")} available";
                StatusText.Text = $"{summary} · checked {DateTime.Now:t}";
                _tray.Text = "DriverPilot: " + summary;

                if (newCount > 0 && _settings.Notify)
                {
                    var names = string.Join("\n", found.Where(u => u.IsNew).Take(3).Select(u => "• " + u.Title));
                    _tray.ShowBalloonTip(10000, $"{newCount} new driver update{(newCount == 1 ? "" : "s")} available", names + "\nClick to review.", WinForms.ToolTipIcon.Info);
                }
                if (userInitiated && found.Count > 0) ShowPage("drivers", UpdatesTab);
            }
            catch (Exception ex)
            {
                StatusText.Text = "Couldn't reach Windows Update: " + ex.Message;
                UpdatesEmptyText.Text = "Couldn't reach Windows Update. Check your internet connection and try again.";
                if (userInitiated) await InfoAsync("Couldn't check for updates", ex.Message);
            }
            finally
            {
                _checking = false;
                CheckButton.IsEnabled = true;
                InstallButton.IsEnabled = _updates.Count > 0;
                SetBusy(false);
                UpdateHealth();
            }
        }

        private async void InstallButton_Click(object sender, RoutedEventArgs e)
        {
            UpdatesGrid.CommitEdit(DataGridEditingUnit.Row, true);
            var selected = _updates.Where(u => u.Selected).ToList();
            if (selected.Count == 0) { await InfoAsync("Nothing selected", "Tick at least one driver to install."); return; }
            if (!await EnsureAdminAsync("Installing drivers", "drivers")) return;

            if (!await ConfirmAsync("Install drivers?", $"Install {selected.Count} driver update(s)?\n\nA System Restore point is created first so you can roll back if anything goes wrong. Your screen may flicker while graphics drivers install.", "Install")) return;

            _installing = true;
            CheckButton.IsEnabled = InstallButton.IsEnabled = false;
            SetBusy(true, "Creating a restore point…");
            try
            {
                await Task.Run(() => TryCreateRestorePoint("DriverPilot driver update"));
                var progress = new Progress<string>(s => StatusText.Text = s);
                var result = await Task.Run(() => DriverUpdateService.Install(selected, progress));
                StatusText.Text = result.Message;
                await InfoAsync(result.Failed > 0 ? "Some drivers didn't install" : "Drivers installed", result.Message);
            }
            catch (Exception ex)
            {
                StatusText.Text = "Install failed: " + ex.Message;
                await InfoAsync("Install failed", ex.Message);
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

        private void Filter_Changed(object sender, RoutedEventArgs e) => ApplyDriverFilter();

        private void ApplyDriverFilter()
        {
            if (DriversGrid == null || SearchBox == null) return;
            var q = SearchBox.Text.Trim();
            IEnumerable<InstalledDriver> list = _drivers;
            if (q.Length > 0)
                list = list.Where(d => d.Device.Contains(q, StringComparison.OrdinalIgnoreCase)
                                    || d.Provider.Contains(q, StringComparison.OrdinalIgnoreCase)
                                    || d.Class.Contains(q, StringComparison.OrdinalIgnoreCase));
            if (OldOnly.IsChecked == true) list = list.Where(d => d.IsOld);
            DriversGrid.ItemsSource = list.ToList();
        }

        // =====================================================================
        // Optimize: background apps
        // =====================================================================

        private async Task RefreshProcessesAsync()
        {
            if (_busyProcs) return;
            _busyProcs = true;
            try
            {
                _procs = await Task.Run(ProcessService.Snapshot);
                ApplyBgFilter();
                UpdateHealth();
            }
            finally { _busyProcs = false; }
        }

        private void ApplyBgFilter()
        {
            if (BgGrid == null) return;
            var list = SuggestedOnly.IsChecked == true ? _procs.Where(p => p.Suggested).ToList() : _procs;
            BgGrid.ItemsSource = list;
            BgEmpty.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            var s = _procs.Where(p => p.Suggested).ToList();
            BgSummary.Text = $"{_procs.Count} apps running in your session · {s.Count} suggested to close ({s.Sum(p => p.MemoryMb) / 1024:0.0} GB)";
        }

        private void BgFilter_Changed(object sender, RoutedEventArgs e) => ApplyBgFilter();

        private async void BgRefresh_Click(object sender, RoutedEventArgs e)
        {
            SetBusy(true, "Looking at running apps…");
            await RefreshProcessesAsync();
            SetBusy(false, "Ready");
        }

        private async void EndSelected_Click(object sender, RoutedEventArgs e)
        {
            BgGrid.CommitEdit(DataGridEditingUnit.Row, true);
            var selected = _procs.Where(p => p.Selected).ToList();
            if (selected.Count == 0) { await InfoAsync("Nothing selected", "Tick the apps you want to close."); return; }

            var list = string.Join("\n", selected.Select(p => $"•  {p.Name}"));
            string warn = selected.Any(p => p.HasWindow) ? "\n\nSome of these have open windows. Unsaved work in them will be lost." : "";
            if (!await ConfirmAsync("Close these apps?", list + warn, "Close them")) return;
            await EndProcessesAsync(selected);
        }

        private async Task EndProcessesAsync(List<ProcessGroup> targets)
        {
            SetBusy(true, "Closing apps…");
            double before = SystemStats.Memory().UsedGb;
            var (ended, failed) = await Task.Run(() => ProcessService.End(targets.Select(t => t.ProcessName)));
            await Task.Delay(1500);
            double freed = Math.Max(0, before - SystemStats.Memory().UsedGb);
            await RefreshProcessesAsync();
            SetBusy(false, $"Closed {targets.Count} app(s), freed about {freed:0.0} GB of memory" + (failed > 0 ? $" · {failed} process(es) couldn't be closed (try running as administrator)" : ""));
        }

        // =====================================================================
        // Optimize: startup apps
        // =====================================================================

        private async Task RefreshStartupAsync()
        {
            _startup = await Task.Run(StartupService.List);
            StartupGrid.ItemsSource = _startup;
            UpdateHealth();
        }

        private async void StartupToggle_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not ToggleButton toggle || toggle.DataContext is not StartupApp app) return;
            bool want = toggle.IsChecked == true;
            try
            {
                StartupService.SetEnabled(app, want);
                StatusText.Text = $"{app.Name} will {(want ? "now" : "no longer")} start with Windows.";
            }
            catch (UnauthorizedAccessException)
            {
                toggle.IsChecked = !want;
                await EnsureAdminAsync($"Changing \"{app.Name}\" (it starts for all users)", "optimize");
            }
            catch (Exception ex)
            {
                toggle.IsChecked = !want;
                StatusText.Text = "Couldn't change that: " + ex.Message;
            }
            UpdateHealth();
        }

        // =====================================================================
        // Optimize: tweaks
        // =====================================================================

        private void LoadTweaks()
        {
            _tweaks = TweakService.All();
            foreach (var t in _tweaks)
            {
                try { t.IsApplied = t.Check(); } catch { t.IsApplied = false; }
            }
            TweaksList.ItemsSource = _tweaks.GroupBy(t => t.Category).Select(g => new { Category = g.Key, Items = g.ToList() }).ToList();
        }

        private async void Tweak_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not ToggleButton toggle || toggle.DataContext is not Tweak t) return;
            bool want = toggle.IsChecked == true;
            toggle.IsChecked = t.IsApplied; // show the real state until the change is done

            if (t.NeedsAdmin && !DriverUpdateService.IsAdmin)
            {
                await EnsureAdminAsync($"\"{t.Title}\"", "optimize");
                return;
            }

            toggle.IsEnabled = false;
            SetBusy(true, (want ? "Applying: " : "Undoing: ") + t.Title);
            try
            {
                await Task.Run(() => { if (want) t.Apply(); else t.Undo(); });
                StatusText.Text = (want ? "Applied: " : "Undone: ") + t.Title + (t.Note != null ? ". " + t.Note : ".");
            }
            catch (Exception ex)
            {
                StatusText.Text = $"Couldn't change \"{t.Title}\": {ex.Message}";
            }
            finally
            {
                try { t.IsApplied = await Task.Run(t.Check); } catch { }
                toggle.IsChecked = t.IsApplied;
                toggle.IsEnabled = true;
                SetBusy(false);
                UpdateHealth();
            }
        }

        private async void UndoAll_Click(object sender, RoutedEventArgs e)
        {
            var applied = _tweaks.Where(t => t.IsApplied).ToList();
            if (applied.Count == 0) { await InfoAsync("Nothing to undo", "No tweaks are currently applied."); return; }
            if (!await ConfirmAsync("Undo all tweaks?", $"This puts {applied.Count} setting(s) back the way they were.", "Undo all")) return;

            var skipped = applied.Where(t => t.NeedsAdmin && !DriverUpdateService.IsAdmin).ToList();
            SetBusy(true, "Undoing tweaks…");
            foreach (var t in applied.Except(skipped))
            {
                try { await Task.Run(t.Undo); } catch { }
            }
            LoadTweaks();
            SetBusy(false, skipped.Count > 0 ? $"Done. {skipped.Count} tweak(s) need administrator rights to undo." : "All tweaks undone.");
            UpdateHealth();
        }

        private async void RestartExplorer_Click(object sender, RoutedEventArgs e)
        {
            if (!await ConfirmAsync("Restart Explorer?", "Your taskbar and desktop will disappear for a second and come back. Open File Explorer windows will close.", "Restart")) return;
            foreach (var p in Process.GetProcessesByName("explorer"))
            {
                using (p) { try { p.Kill(); } catch { } }
            }
            await Task.Delay(2000);
            if (Process.GetProcessesByName("explorer").Length == 0) Process.Start("explorer.exe");
            StatusText.Text = "Explorer restarted.";
        }

        private async void RestorePoint_Click(object sender, RoutedEventArgs e)
        {
            if (!await EnsureAdminAsync("Creating a restore point", "optimize")) return;
            SetBusy(true, "Creating a restore point (this can take a minute)…");
            var (ok, message) = await Task.Run(() => TryCreateRestorePoint("DriverPilot manual restore point"));
            SetBusy(false, message);
            await InfoAsync(ok ? "Restore point created" : "Couldn't create a restore point", message);
        }

        private static (bool Ok, string Message) TryCreateRestorePoint(string description)
        {
            try
            {
                using var sr = new ManagementClass(new ManagementScope(@"\\.\root\default"), new ManagementPath("SystemRestore"), null);
                var args = sr.GetMethodParameters("CreateRestorePoint");
                args["Description"] = description;
                args["RestorePointType"] = 12; // MODIFY_SETTINGS
                args["EventType"] = 100;       // BEGIN_SYSTEM_CHANGE
                var result = sr.InvokeMethod("CreateRestorePoint", args, null);
                uint code = Convert.ToUInt32(result?["ReturnValue"] ?? 1u);
                return code == 0
                    ? (true, "Restore point created. If something goes wrong, search Start for \"Create a restore point\" > System Restore.")
                    : (false, "System Restore looks to be turned off for your C: drive. Turn it on in Start > \"Create a restore point\" > Configure.");
            }
            catch (Exception ex) { return (false, ex.Message); }
        }

        // =====================================================================
        // Optimize: clean up
        // =====================================================================

        private async Task ScanJunkAsync()
        {
            JunkSummary.Text = "Scanning…";
            await Task.Run(() => { foreach (var j in _junk) { try { j.Bytes = j.Scan(); } catch { j.Bytes = 0; } } });
            JunkList.ItemsSource = null;
            JunkList.ItemsSource = _junk;
            long total = _junk.Sum(j => Math.Max(0, j.Bytes));
            JunkSummary.Text = $"{SystemStats.FormatBytes(total)} can be cleaned";
            UpdateHealth();
        }

        private async void ScanJunk_Click(object sender, RoutedEventArgs e) => await ScanJunkAsync();

        private async void CleanJunk_Click(object sender, RoutedEventArgs e)
        {
            var selected = _junk.Where(j => j.Selected).ToList();
            if (selected.Count == 0) { await InfoAsync("Nothing selected", "Tick what you want to clean."); return; }
            if (selected.Any(j => j.Name == "Recycle Bin") &&
                !await ConfirmAsync("Empty the Recycle Bin?", "Everything in the Recycle Bin will be permanently deleted.", "Empty it")) return;

            var skipped = selected.Where(j => j.NeedsAdmin && !DriverUpdateService.IsAdmin).ToList();
            CleanButton.IsEnabled = false;
            SetBusy(true, "Cleaning…");
            long freed = await Task.Run(() => selected.Except(skipped).Sum(j => { try { return j.Clean(); } catch { return 0L; } }));
            await ScanJunkAsync();
            CleanButton.IsEnabled = true;
            SetBusy(false, $"Freed {SystemStats.FormatBytes(freed)}. Files that were in use were skipped." +
                           (skipped.Count > 0 ? $" {skipped.Count} item(s) need administrator rights." : ""));
        }

        // =====================================================================
        // Settings
        // =====================================================================

        private void LoadSettingsIntoUi()
        {
            _loadingSettings = true;
            StartWithWindowsBox.IsChecked = AppSettings.StartWithWindows;
            TrayBox.IsChecked = _settings.MinimizeToTray;
            NotifyBox.IsChecked = _settings.Notify;
            IntervalBox.SelectedItem = IntervalBox.Items.Cast<ComboBoxItem>()
                .FirstOrDefault(i => (string)i.Tag == _settings.CheckIntervalHours.ToString()) ?? IntervalBox.Items[1];
            ThemeBox.SelectedItem = ThemeBox.Items.Cast<ComboBoxItem>()
                .FirstOrDefault(i => (string)i.Tag == _settings.Theme) ?? ThemeBox.Items[0];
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
                catch (Exception ex) { StatusText.Text = "Couldn't change the startup setting: " + ex.Message; }
            }
        }

        private void Theme_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_loadingSettings || ThemeBox.SelectedItem is not ComboBoxItem item) return;
            _settings.Theme = (string)item.Tag;
            _settings.Save();
            ApplyTheme(_settings.Theme);
        }

        private static void ApplyTheme(string theme)
        {
            if (theme == "System")
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                theme = key?.GetValue("AppsUseLightTheme") is int light && light == 1 ? "Light" : "Dark";
            }
            var appTheme = theme == "Light" ? ApplicationTheme.Light : ApplicationTheme.Dark;
            ApplicationThemeManager.Apply(appTheme, WindowBackdropType.Mica, false);
            // Brand colour (matches the app icon) instead of whatever the Windows accent happens to be.
            ApplicationAccentColorManager.Apply(System.Windows.Media.Color.FromRgb(0x5B, 0x7C, 0xFA), appTheme, false);
        }

        private void Link_RequestNavigate(object sender, RequestNavigateEventArgs e) => OpenUrl(e.Uri.AbsoluteUri);

        // =====================================================================
        // Admin
        // =====================================================================

        private async void AdminButton_Click(object sender, RoutedEventArgs e) => await EnsureAdminAsync(null, CurrentPageTag());

        private string CurrentPageTag() => (Nav.SelectedItem as ListBoxItem)?.Tag as string ?? "home";

        /// <summary>Returns true if already admin. Otherwise offers to relaunch elevated (and returns false).</summary>
        private async Task<bool> EnsureAdminAsync(string? what, string page)
        {
            if (DriverUpdateService.IsAdmin) return true;
            string text = (what != null ? what + " needs administrator rights.\n\n" : "") +
                          "Restart DriverPilot as administrator? Windows will ask for permission.";
            if (!await ConfirmAsync("Administrator rights needed", text, "Restart as admin")) return false;
            try
            {
                Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"--elevated --page {page}") { UseShellExecute = true, Verb = "runas" });
                ExitApp();
            }
            catch (Win32Exception) { /* permission prompt was cancelled */ }
            return false;
        }

        // =====================================================================
        // Tray
        // =====================================================================

        private WinForms.NotifyIcon CreateTrayIcon()
        {
            var icon = new WinForms.NotifyIcon
            {
                Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? System.Drawing.SystemIcons.Application,
                Text = "DriverPilot",
                Visible = true,
                ContextMenuStrip = new WinForms.ContextMenuStrip(),
            };
            icon.ContextMenuStrip.Items.Add("Open DriverPilot", null, (_, _) => ShowFromTray(null));
            icon.ContextMenuStrip.Items.Add("Boost now", null, (_, _) => { ShowFromTray("home"); Boost_Click(this, new RoutedEventArgs()); });
            icon.ContextMenuStrip.Items.Add("Check for driver updates", null, async (_, _) => await CheckForUpdatesAsync(userInitiated: false));
            icon.ContextMenuStrip.Items.Add(new WinForms.ToolStripSeparator());
            icon.ContextMenuStrip.Items.Add("Exit", null, (_, _) => ExitApp());
            icon.DoubleClick += (_, _) => ShowFromTray(null);
            icon.BalloonTipClicked += (_, _) => ShowFromTray("drivers");
            return icon;
        }

        private void ShowFromTray(string? page)
        {
            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            if (page == "drivers") ShowPage("drivers", UpdatesTab);
            else if (page != null) ShowPage(page);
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
                    _tray.ShowBalloonTip(4000, "DriverPilot is still running", "It keeps checking for driver updates in the background. Right-click the tray icon to exit.", WinForms.ToolTipIcon.None);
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
            if (_exiting) return;
            _exiting = true;
            _updateTimer.Stop();
            _statsTimer.Stop();
            _tray.Visible = false;
            _tray.Dispose();
            Application.Current.Shutdown();
        }

        // =====================================================================
        // Helpers
        // =====================================================================

        private void SetBusy(bool busy, string? message = null)
        {
            Busy.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            if (message != null) StatusText.Text = message;
        }

        private async Task<bool> ConfirmAsync(string title, string text, string yes)
        {
            if (!IsVisible) ShowFromTray(null);
            var box = new MessageBox
            {
                Title = title,
                Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 480 },
                PrimaryButtonText = yes,
                PrimaryButtonAppearance = ControlAppearance.Primary,
                CloseButtonText = "Cancel",
            };
            return await box.ShowDialogAsync() == MessageBoxResult.Primary;
        }

        private async Task InfoAsync(string title, string text)
        {
            if (!IsVisible) ShowFromTray(null);
            var box = new MessageBox
            {
                Title = title,
                Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 480 },
                IsPrimaryButtonEnabled = false,
                CloseButtonText = "OK",
            };
            await box.ShowDialogAsync();
        }

        private static void OpenUrl(string url)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
        }
    }
}
