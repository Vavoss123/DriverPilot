using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using DriverPilot.Core;
using DriverPilot.Services;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;

namespace DriverPilot
{
    public partial class MainWindow
    {
        private List<InstalledDriver> _drivers = new();
        private List<DriverUpdate> _updates = new();
        private bool _checking, _installing, _updatesChecked;

        private async Task LoadDriversAsync()
        {
            _drivers = await Task.Run(HardwareService.GetInstalledDrivers);
            ApplyDriverFilter();
        }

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
                // Only remember updates that are still offered, so the list can't grow forever.
                _settings.KnownUpdateIds = found.Select(u => u.Id).ToList();
                _settings.Save();

                string summary = found.Count == 0 ? "Drivers are up to date" : $"{found.Count} driver update{Plural(found.Count)} available";
                StatusText.Text = $"{summary} · checked {DateTime.Now:t}";
                _tray.Text = Truncate("DriverPilot: " + summary, 63);

                if (newCount > 0 && _settings.Notify)
                {
                    var names = string.Join("\n", found.Where(u => u.IsNew).Take(3).Select(u => "• " + u.Title));
                    Notify($"{newCount} new driver update{Plural(newCount)} available", names + "\nClick to review.", "drivers");
                }
                if (userInitiated && found.Count > 0) ShowPage("drivers", UpdatesTab);
            }
            catch (Exception ex)
            {
                Log.Error("Checking for driver updates", ex);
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
            var selected = _updates.Where(u => u.Selected).ToList();
            if (selected.Count == 0) { await InfoAsync("Nothing selected", "Tick at least one driver to install."); return; }
            if (!await EnsureAdminAsync("Installing drivers", "drivers")) return;
            if (!await ConfirmAsync("Install drivers?",
                    $"Install {selected.Count} driver update{Plural(selected.Count)}?\n\nA System Restore point is created first so you can roll back if anything goes wrong. Your screen may flicker while graphics drivers install.",
                    "Install")) return;

            bool installed = false;
            _installing = true;
            CheckButton.IsEnabled = InstallButton.IsEnabled = false;
            try
            {
                SetBusy(true, "Creating a restore point…");
                var (ok, message) = await Task.Run(() => SystemRestoreService.Create("DriverPilot driver update", SystemRestoreService.DriverInstall));
                if (!ok && !await ConfirmAsync("No restore point", message + "\n\nInstall the drivers anyway?", "Install anyway")) return;

                var progress = new Progress<string>(s => StatusText.Text = s);
                var result = await Task.Run(() => DriverUpdateService.Install(selected, progress));
                installed = result.Installed > 0;
                StatusText.Text = result.Message;
                await InfoAsync(result.Failed > 0 ? "Some drivers didn't install" : "Drivers installed", result.Message);
            }
            catch (Exception ex)
            {
                Log.Error("Installing drivers", ex);
                StatusText.Text = "Install failed: " + ex.Message;
                await InfoAsync("Install failed", ex.Message);
            }
            finally
            {
                _installing = false;
                SetBusy(false);
                CheckButton.IsEnabled = true;
                InstallButton.IsEnabled = _updates.Count > 0;
            }

            if (installed)
            {
                await Safe("Reading installed drivers", LoadDriversAsync);
                await CheckForUpdatesAsync(userInitiated: false);
            }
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

        // Tray tooltips over 63 characters throw on Windows.
        private static string Truncate(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";
    }
}
