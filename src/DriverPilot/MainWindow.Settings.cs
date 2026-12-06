using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Navigation;
using DriverPilot.Core;
using DriverPilot.Services;
using Wpf.Ui.Appearance;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;
using WindowBackdropType = Wpf.Ui.Controls.WindowBackdropType;

namespace DriverPilot
{
    public partial class MainWindow
    {
        // Brand colour (matches the app icon) instead of whatever the Windows accent happens to be.
        private static readonly Color Accent = Color.FromRgb(0x5B, 0x7C, 0xFA);

        private bool _loadingSettings;

        private void LoadSettingsIntoUi()
        {
            _loadingSettings = true;
            StartWithWindowsBox.IsChecked = AppSettings.StartWithWindows;
            TrayBox.IsChecked = _settings.MinimizeToTray;
            NotifyBox.IsChecked = _settings.Notify;
            AutoAppUpdateBox.IsChecked = _settings.CheckAppUpdates;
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
            _settings.CheckAppUpdates = AutoAppUpdateBox.IsChecked == true;
            if (IntervalBox.SelectedItem is ComboBoxItem item && int.TryParse((string)item.Tag, out int hours))
                _settings.CheckIntervalHours = hours;
            _settings.Save();

            if (ReferenceEquals(sender, StartWithWindowsBox))
            {
                try { AppSettings.StartWithWindows = StartWithWindowsBox.IsChecked == true; }
                catch (Exception ex)
                {
                    Log.Error("Changing start with Windows", ex);
                    StatusText.Text = "Couldn't change the startup setting: " + ex.Message;
                    _loadingSettings = true;
                    StartWithWindowsBox.IsChecked = AppSettings.StartWithWindows;
                    _loadingSettings = false;
                }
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
                var (_, value, _) = Reg.Read(Hive.HKCU, @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme");
                theme = value is int light && light == 1 ? "Light" : "Dark";
            }
            var appTheme = theme == "Light" ? ApplicationTheme.Light : ApplicationTheme.Dark;
            var backdrop = WindowsVersion.IsWindows11 ? WindowBackdropType.Mica : WindowBackdropType.None;
            ApplicationThemeManager.Apply(appTheme, backdrop, false);
            ApplicationAccentColorManager.Apply(Accent, appTheme, false);
        }

        private void Link_RequestNavigate(object sender, RequestNavigateEventArgs e)
        {
            OpenUrl(e.Uri.AbsoluteUri);
            e.Handled = true;
        }

        // ---------- administrator ----------

        private void ShowAdminState()
        {
            bool admin = Elevation.IsAdmin;
            AdminText.Text = admin ? "Running as administrator" : "Limited mode";
            AdminIcon.Symbol = admin ? SymbolRegular.ShieldCheckmark24 : SymbolRegular.Shield24;
            AdminButton.Visibility = admin ? Visibility.Collapsed : Visibility.Visible;
        }

        private async void AdminButton_Click(object sender, RoutedEventArgs e) => await EnsureAdminAsync(null, CurrentPage);

        /// <summary>Returns true if already admin. Otherwise offers to restart elevated (and returns false).</summary>
        private async Task<bool> EnsureAdminAsync(string? what, string page)
        {
            if (Elevation.IsAdmin) return true;
            if (_installing)
            {
                await InfoAsync("Please wait", "Drivers are being installed. Try again once that's finished.");
                return false;
            }

            string text = (what != null ? what + " needs administrator rights.\n\n" : "") +
                          "Restart DriverPilot as administrator? Windows will ask for permission.";
            if (!await ConfirmAsync("Administrator rights needed", text, "Restart as admin")) return false;

            if (Elevation.RestartElevated(page)) ExitApp();
            else StatusText.Text = "Administrator permission wasn't given, so nothing changed.";
            return false;
        }
    }
}
