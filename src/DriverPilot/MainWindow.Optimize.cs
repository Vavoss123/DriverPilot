using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls.Primitives;
using DriverPilot.Core;
using DriverPilot.Services;

namespace DriverPilot
{
    public record TweakGroup(string Category, List<Tweak> Items);

    public partial class MainWindow
    {
        private List<ProcessGroup> _procs = new();
        private List<StartupApp> _startup = new();
        private List<Tweak> _tweaks = new();
        private readonly List<JunkCategory> _junk = CleanupService.Categories();
        private readonly SemaphoreSlim _tweakLock = new(1, 1); // one tweak at a time, they share a backup file
        private bool _busyProcs, _busyJunk;

        // ---------- background apps ----------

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
            if (BgGrid == null || SuggestedOnly == null) return;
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
            await Safe("Looking at running apps", RefreshProcessesAsync);
            SetBusy(false, "Ready");
        }

        private async void EndSelected_Click(object sender, RoutedEventArgs e)
        {
            var selected = _procs.Where(p => p.Selected).ToList();
            if (selected.Count == 0) { await InfoAsync("Nothing selected", "Tick the apps you want to close."); return; }

            var list = string.Join("\n", selected.Select(p => $"•  {p.Name}"));
            string warn = selected.Any(p => p.HasWindow) ? "\n\nSome of these have open windows. They'll be asked to close first, but unsaved work may be lost." : "";
            if (!await ConfirmAsync("Close these apps?", list + warn, "Close them")) return;
            await EndProcessesAsync(selected);
        }

        private async Task EndProcessesAsync(List<ProcessGroup> targets)
        {
            SetBusy(true, "Closing apps…");
            var (ended, failed) = await Task.Run(() => ProcessService.End(targets.Select(t => t.ProcessName)));
            await Safe("Looking at running apps", RefreshProcessesAsync);

            // Memory those apps were using, for the ones that are actually gone now.
            var stillRunning = new HashSet<string>(_procs.Select(p => p.ProcessName), StringComparer.OrdinalIgnoreCase);
            var gone = targets.Where(t => !stillRunning.Contains(t.ProcessName)).ToList();
            string msg = gone.Count > 0
                ? $"Closed {gone.Count} app{Plural(gone.Count)}, which were using about {SystemStats.FormatBytes((long)(gone.Sum(t => t.MemoryMb) * 1024 * 1024))} of memory."
                : "Nothing was closed.";
            if (failed > 0) msg += $" {failed} process{(failed == 1 ? "" : "es")} couldn't be closed" + (Elevation.IsAdmin ? "." : " (try running as administrator).");
            SetBusy(false, msg);
        }

        // ---------- startup apps ----------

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

            if (app.NeedsAdmin && !Elevation.IsAdmin)
            {
                toggle.SetCurrentValue(ToggleButton.IsCheckedProperty, app.Enabled);
                await EnsureAdminAsync($"Changing \"{app.Name}\" (it starts for every user on this PC)", "optimize");
                return;
            }

            try
            {
                StartupService.SetEnabled(app, want);
                StatusText.Text = $"{app.Name} will {(want ? "now" : "no longer")} start with Windows.";
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
            {
                toggle.SetCurrentValue(ToggleButton.IsCheckedProperty, app.Enabled);
                await EnsureAdminAsync($"Changing \"{app.Name}\"", "optimize");
            }
            catch (Exception ex)
            {
                Log.Error($"Changing startup app {app.Name}", ex);
                toggle.SetCurrentValue(ToggleButton.IsCheckedProperty, app.Enabled);
                StatusText.Text = "Couldn't change that: " + ex.Message;
            }
            UpdateHealth();
        }

        // ---------- tweaks ----------

        private async Task LoadTweaksAsync()
        {
            _tweaks = await Task.Run(() =>
            {
                var all = TweakService.All();
                foreach (var t in all) t.Refresh();
                return all;
            });
            TweaksList.ItemsSource = _tweaks.GroupBy(t => t.Category).Select(g => new TweakGroup(g.Key, g.ToList())).ToList();
        }

        private async void Tweak_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not ToggleButton toggle || toggle.DataContext is not Tweak t) return;
            bool want = toggle.IsChecked == true;
            void ShowRealState() => toggle.SetCurrentValue(ToggleButton.IsCheckedProperty, t.IsApplied);

            if (t.NeedsAdmin && !Elevation.IsAdmin)
            {
                ShowRealState();
                await EnsureAdminAsync($"\"{t.Title}\"", "optimize");
                return;
            }

            toggle.IsEnabled = false;
            await _tweakLock.WaitAsync();
            SetBusy(true, (want ? "Applying: " : "Undoing: ") + t.Title);
            try
            {
                await Task.Run(() => t.Set(want));
                StatusText.Text = (want ? "Applied: " : "Undone: ") + t.Title + (t.Note != null ? ". " + t.Note : ".");
            }
            catch (Exception ex)
            {
                Log.Error($"{(want ? "Applying" : "Undoing")} tweak {t.Id}", ex);
                StatusText.Text = $"Couldn't change \"{t.Title}\": {ex.Message}";
            }
            finally
            {
                await Task.Run(t.Refresh);
                ShowRealState();
                toggle.IsEnabled = true;
                _tweakLock.Release();
                SetBusy(false);
                UpdateHealth();
            }
        }

        private async void UndoAll_Click(object sender, RoutedEventArgs e)
        {
            var applied = _tweaks.Where(t => t.IsApplied).ToList();
            if (applied.Count == 0) { await InfoAsync("Nothing to undo", "No tweaks are currently applied."); return; }
            if (!await ConfirmAsync("Undo all tweaks?", $"This puts {applied.Count} setting{Plural(applied.Count)} back the way they were.", "Undo all")) return;

            var skipped = applied.Where(t => t.NeedsAdmin && !Elevation.IsAdmin).ToList();
            int failed = 0;
            await _tweakLock.WaitAsync();
            SetBusy(true, "Undoing tweaks…");
            try
            {
                foreach (var t in applied.Except(skipped))
                {
                    try { await Task.Run(() => t.Set(false)); }
                    catch (Exception ex) { failed++; Log.Error($"Undoing tweak {t.Id}", ex); }
                }
                await Task.Run(() => { foreach (var t in _tweaks) t.Refresh(); });
            }
            finally { _tweakLock.Release(); }

            var notes = new List<string>();
            if (skipped.Count > 0) notes.Add($"{skipped.Count} need administrator rights to undo");
            if (failed > 0) notes.Add($"{failed} couldn't be undone");
            SetBusy(false, notes.Count > 0 ? "Done, but " + string.Join(" and ", notes) + "." : "All tweaks undone.");
            UpdateHealth();
        }

        private async void RestartExplorer_Click(object sender, RoutedEventArgs e)
        {
            if (!await ConfirmAsync("Restart Explorer?", "Your taskbar and desktop will disappear for a second and come back. Open File Explorer windows will close.", "Restart")) return;

            // Only this session's Explorer. When elevated we could otherwise reach other signed-in users' too.
            int session = Process.GetCurrentProcess().SessionId;
            foreach (var p in Process.GetProcessesByName("explorer"))
            {
                using (p)
                {
                    try { if (p.SessionId == session) p.Kill(); }
                    catch (Exception ex) { Log.Error("Stopping Explorer", ex); }
                }
            }

            // Windows normally restarts the shell by itself; only start it if that hasn't happened.
            for (int i = 0; i < 16 && !ExplorerRunning(session); i++) await Task.Delay(500);
            if (!ExplorerRunning(session))
            {
                try { Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")); }
                catch (Exception ex) { Log.Error("Starting Explorer", ex); }
            }
            StatusText.Text = "Explorer restarted.";
        }

        private static bool ExplorerRunning(int session)
        {
            var all = Process.GetProcessesByName("explorer");
            try { return all.Any(p => { try { return p.SessionId == session; } catch { return false; } }); }
            finally { foreach (var p in all) p.Dispose(); }
        }

        private async void RestorePoint_Click(object sender, RoutedEventArgs e)
        {
            if (!await EnsureAdminAsync("Creating a restore point", "optimize")) return;
            SetBusy(true, "Creating a restore point (this can take a minute)…");
            var (ok, message) = await Task.Run(() => SystemRestoreService.Create("DriverPilot manual restore point", SystemRestoreService.SettingsChange));
            SetBusy(false, message);
            await InfoAsync(ok ? "Restore point created" : "No new restore point", message);
        }

        // ---------- clean up ----------

        private async Task ScanJunkAsync()
        {
            if (_busyJunk) return;
            _busyJunk = true;
            try
            {
                JunkSummary.Text = "Scanning…";
                await Task.Run(() =>
                {
                    foreach (var j in _junk)
                    {
                        try { j.Bytes = j.Scan(); }
                        catch (Exception ex) { j.Bytes = 0; Log.Error($"Scanning {j.Name}", ex); }
                    }
                });
                JunkList.ItemsSource = null;
                JunkList.ItemsSource = _junk;
                long total = _junk.Sum(j => Math.Max(0, j.Bytes));
                JunkSummary.Text = $"{SystemStats.FormatBytes(total)} can be cleaned";
                UpdateHealth();
            }
            finally { _busyJunk = false; }
        }

        private async void ScanJunk_Click(object sender, RoutedEventArgs e) => await Safe("Scanning for junk files", ScanJunkAsync);

        private async void CleanJunk_Click(object sender, RoutedEventArgs e)
        {
            var selected = _junk.Where(j => j.Selected).ToList();
            if (selected.Count == 0) { await InfoAsync("Nothing selected", "Tick what you want to clean."); return; }
            if (selected.Any(j => j.Name == "Recycle Bin") &&
                !await ConfirmAsync("Empty the Recycle Bin?", "Everything in the Recycle Bin will be permanently deleted.", "Empty it")) return;

            var skipped = selected.Where(j => j.NeedsAdmin && !Elevation.IsAdmin).ToList();
            CleanButton.IsEnabled = false;
            SetBusy(true, "Cleaning…");
            try
            {
                long freed = await Task.Run(() => selected.Except(skipped).Sum(j =>
                {
                    try { return j.Clean(); }
                    catch (Exception ex) { Log.Error($"Cleaning {j.Name}", ex); return 0L; }
                }));
                await Safe("Scanning for junk files", ScanJunkAsync);
                SetBusy(false, $"Freed {SystemStats.FormatBytes(freed)}. Files that were in use were skipped." +
                               (skipped.Count > 0 ? $" {skipped.Count} item{Plural(skipped.Count)} need administrator rights." : ""));
            }
            finally
            {
                CleanButton.IsEnabled = true;
                SetBusy(false);
            }
        }
    }
}
