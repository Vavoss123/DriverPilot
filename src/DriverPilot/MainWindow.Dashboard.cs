using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using DriverPilot.Services;
using SymbolIcon = Wpf.Ui.Controls.SymbolIcon;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;
using UiButton = Wpf.Ui.Controls.Button;

namespace DriverPilot
{
    public record HardwareCard(string Category, string Name, string Details, SymbolRegular Icon);

    public partial class MainWindow
    {
        private List<HardwareItem> _hardware = new();

        private async Task LoadHardwareAsync()
        {
            _hardware = await Task.Run(HardwareService.GetHardware);
            HardwareList.ItemsSource = _hardware.Select(h => new HardwareCard(h.Category, h.Name, h.Details, IconFor(h.Category))).ToList();

            VendorLinks.Children.Clear();
            foreach (var (label, url) in HardwareService.GetVendorLinks(_hardware))
            {
                var b = new UiButton { Content = label, Icon = new SymbolIcon(SymbolRegular.Open24), Margin = new Thickness(0, 0, 8, 0) };
                b.Click += (_, _) => OpenUrl(url);
                VendorLinks.Children.Add(b);
            }

            var cpu = _hardware.FirstOrDefault(h => h.Category == "Processor")?.Name;
            var gpu = _hardware.FirstOrDefault(h => h.Category == "Graphics")?.Name;
            var ram = _hardware.FirstOrDefault(h => h.Category == "Memory")?.Name;
            PcSummary.Text = string.Join("  ·  ", new[] { cpu, gpu, ram != null ? ram + " RAM" : null }.Where(s => !string.IsNullOrEmpty(s)));
            CpuSub.Text = cpu ?? "";
        }

        private static SymbolRegular IconFor(string category) => category switch
        {
            "System" => SymbolRegular.Window24,
            "Processor" => SymbolRegular.DeveloperBoard24,
            "Graphics" => SymbolRegular.Games24,
            "Memory" => SymbolRegular.Memory16,
            "Motherboard" => SymbolRegular.Board24,
            "BIOS" => SymbolRegular.Settings24,
            "Storage" => SymbolRegular.HardDrive20,
            "Network" => SymbolRegular.Wifi124,
            "Audio" => SymbolRegular.Speaker224,
            _ => SymbolRegular.Info24,
        };

        private void UpdateStats()
        {
            int hour = DateTime.Now.Hour;
            Greeting.Text = hour < 5 ? "Working late?" : hour < 12 ? "Good morning" : hour < 18 ? "Good afternoon" : "Good evening";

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
                HealthDriversTitle.Text = $"{_updates.Count} driver update{Plural(_updates.Count)} available";
                HealthDriversSub.Text = string.Join(", ", _updates.Take(2).Select(u => u.Manufacturer != "" ? u.Manufacturer : u.Title)) + (_updates.Count > 2 ? "…" : "");
            }
            HealthDriversIcon.Symbol = _updatesChecked && _updates.Count == 0 ? SymbolRegular.Checkmark24 : SymbolRegular.ArrowSync24;

            var suggested = _procs.Where(p => p.Suggested).ToList();
            HealthBgTitle.Text = suggested.Count == 0 ? "Nothing unnecessary running" : $"{suggested.Count} background app{Plural(suggested.Count)} you probably don't need";
            HealthBgSub.Text = suggested.Count == 0 ? "Your background is clean."
                : $"Using {suggested.Sum(p => p.MemoryMb) / 1024:0.0} GB of memory: {string.Join(", ", suggested.Take(3).Select(p => p.Name))}{(suggested.Count > 3 ? "…" : "")}";
            BoostButton.IsEnabled = suggested.Count > 0;

            int on = _startup.Count(s => s.Enabled);
            HealthStartupTitle.Text = $"{on} app{Plural(on)} start with Windows";
            HealthStartupSub.Text = on > 8 ? "That's quite a few. Turning some off speeds up boot." : "Fewer startup apps means a faster boot.";

            long junk = _junk.Where(j => j.Bytes > 0).Sum(j => j.Bytes);
            HealthJunkTitle.Text = junk > 0 ? $"{SystemStats.FormatBytes(junk)} of junk files" : "Junk files";
            HealthJunkSub.Text = junk > 0 ? "Temp files, caches and crash reports that can go." : "Nothing much to clean.";

            int applied = _tweaks.Count(t => t.IsApplied);
            HealthTweaksTitle.Text = $"{applied} of {_tweaks.Count} tweaks applied";
            HealthTweaksSub.Text = "Privacy, performance and quality-of-life settings.";
        }

        private static string Plural(int n) => n == 1 ? "" : "s";

        private async void Boost_Click(object sender, RoutedEventArgs e)
        {
            await RefreshProcessesAsync();
            var targets = _procs.Where(p => p.Suggested).ToList();
            if (targets.Count == 0) { await InfoAsync("Nothing to boost", "No unnecessary background apps are running right now."); return; }

            var list = string.Join("\n", targets.Select(p => $"•  {p.Name}  ({p.MemoryText})"));
            if (!await ConfirmAsync("Boost now?", $"These will be closed:\n\n{list}\n\nThey'll start again next time you open them or sign in.", "Close them")) return;
            await EndProcessesAsync(targets);
        }

        private void GoDrivers_Click(object sender, RoutedEventArgs e) => ShowPage("drivers", UpdatesTab);
        private void GoStartup_Click(object sender, RoutedEventArgs e) => ShowPage("optimize", StartupTab);
        private void GoCleanup_Click(object sender, RoutedEventArgs e) => ShowPage("optimize", CleanTab);
        private void GoTweaks_Click(object sender, RoutedEventArgs e) => ShowPage("optimize", TweaksTab);
    }
}
