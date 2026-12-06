using System;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows;
using DriverPilot.Core;
using DriverPilot.Services;
using ControlAppearance = Wpf.Ui.Controls.ControlAppearance;

namespace DriverPilot
{
    /// <summary>Updating DriverPilot itself from GitHub releases.</summary>
    public partial class MainWindow
    {
        private AppRelease? _newRelease;
        private bool _appUpdateBusy, _justUpdated;

        private bool IsAppUpdateCheckDue() =>
            _settings.CheckAppUpdates &&
            (_settings.LastAppUpdateCheck == null || DateTime.Now - _settings.LastAppUpdateCheck.Value >= TimeSpan.FromHours(24));

        private void ShowAppUpdateState(string? message = null)
        {
            if (_newRelease != null)
            {
                AppUpdateTitle.Text = $"Version {_newRelease.Version} is available";
                AppUpdateSub.Text = message ?? $"You have {UpdateService.Current}. Updating takes about a minute and keeps all your settings.";
                AppUpdateButton.Content = "Update now";
                AppUpdateButton.Appearance = ControlAppearance.Primary;
                UpdateCardText.Text = $"Version {_newRelease.Version} is out";
                UpdateCard.Visibility = Visibility.Visible;
            }
            else
            {
                AppUpdateTitle.Text = $"You're on version {UpdateService.Current}";
                AppUpdateSub.Text = message ?? (_settings.LastAppUpdateCheck is DateTime t
                    ? $"That's the latest one. Last checked {t:g}."
                    : "Not checked yet.");
                AppUpdateButton.Content = "Check now";
                AppUpdateButton.Appearance = ControlAppearance.Secondary;
                UpdateCard.Visibility = Visibility.Collapsed;
            }
        }

        private async Task CheckAppUpdateAsync(bool userInitiated)
        {
            if (_appUpdateBusy) return;
            _appUpdateBusy = true;
            AppUpdateButton.IsEnabled = false;
            if (userInitiated) AppUpdateSub.Text = "Checking GitHub for a newer version…";
            try
            {
                var latest = await UpdateService.GetLatestAsync();
                _settings.LastAppUpdateCheck = DateTime.Now;
                _newRelease = latest != null && UpdateService.IsNewer(latest) ? latest : null;
                ShowAppUpdateState();

                // Background checks mention each new version once; after that it's the sidebar card.
                if (_newRelease != null && !userInitiated && _settings.NotifiedAppVersion != _newRelease.Tag)
                {
                    _settings.NotifiedAppVersion = _newRelease.Tag;
                    Notify($"DriverPilot {_newRelease.Version} is out", "Click to see what's new and update.", "settings");
                }
                _settings.Save();
            }
            catch (Exception ex)
            {
                Log.Error("Checking for DriverPilot updates", ex);
                ShowAppUpdateState(userInitiated ? "Couldn't check: " + Friendly(ex) : null);
            }
            finally
            {
                _appUpdateBusy = false;
                AppUpdateButton.IsEnabled = true;
            }
        }

        private async void AppUpdate_Click(object sender, RoutedEventArgs e)
        {
            if (_newRelease == null) await CheckAppUpdateAsync(userInitiated: true);
            else await UpdateAppAsync(_newRelease);
        }

        private async Task UpdateAppAsync(AppRelease release)
        {
            if (_appUpdateBusy) return;
            ShowPage("settings");
            if (_installing)
            {
                await InfoAsync("Please wait", "Drivers are being installed. Update DriverPilot once that's finished.");
                return;
            }
            if (!UpdateService.CanUpdateInPlace)
            {
                if (await ConfirmAsync("Update by hand", "This copy of DriverPilot can't update itself (it isn't the downloaded exe). Open the download page instead?", "Open page"))
                    OpenUrl(release.PageUrl);
                return;
            }

            var notes = UpdateService.SummarizeNotes(release.Notes);
            if (!await ConfirmAsync($"Update to version {release.Version}?",
                    (notes.Length > 0 ? "What's new:\n" + notes + "\n\n" : "") +
                    "DriverPilot will close and open again on the new version. Your settings and tweaks stay as they are.",
                    "Update")) return;

            _appUpdateBusy = true;
            AppUpdateButton.IsEnabled = false;
            AppUpdateProgress.Value = 0;
            AppUpdateProgress.Visibility = Visibility.Visible;
            SetBusy(true, $"Downloading DriverPilot {release.Version}…");
            try
            {
                var progress = new Progress<double>(p =>
                {
                    AppUpdateProgress.Value = p;
                    AppUpdateSub.Text = $"Downloading… {p:0}%";
                });
                var file = await UpdateService.DownloadAsync(release, progress);
                AppUpdateSub.Text = "Restarting on the new version…";
                UpdateService.InstallAndRestart(file);
                ExitApp();
                return;
            }
            catch (UnauthorizedAccessException ex)
            {
                Log.Error("Updating DriverPilot", ex);
                ShowAppUpdateState("DriverPilot is in a protected folder, so it needs administrator rights to update itself.");
                if (!Elevation.IsAdmin)
                    _ = EnsureAdminAsync("DriverPilot is in a protected folder, so updating it", "settings");
            }
            catch (Exception ex)
            {
                Log.Error("Updating DriverPilot", ex);
                ShowAppUpdateState("The update didn't work: " + Friendly(ex));
                if (await ConfirmAsync("The update didn't work", Friendly(ex) + "\n\nYou can download the new version from GitHub instead.", "Open download page"))
                    OpenUrl(release.PageUrl);
            }
            finally
            {
                _appUpdateBusy = false;
                AppUpdateButton.IsEnabled = true;
                AppUpdateProgress.Visibility = Visibility.Collapsed;
                SetBusy(false);
            }
        }

        private static string Friendly(Exception ex) => ex switch
        {
            TaskCanceledException => "GitHub took too long to answer. Check your internet connection and try again.",
            HttpRequestException => "Couldn't connect to GitHub. Check your internet connection and try again.",
            _ => ex.Message,
        };
    }
}
