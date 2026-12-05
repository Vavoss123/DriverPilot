using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace DriverPilot.Services
{
    public class ProcessGroup
    {
        public bool Selected { get; set; }
        public string Name { get; init; } = "";
        public string ProcessName { get; init; } = "";
        public int Count { get; init; }
        public double MemoryMb { get; init; }
        public double Cpu { get; init; }
        public bool HasWindow { get; init; }
        public bool Suggested { get; init; }
        public string Note { get; init; } = "";
        public string MemoryText => MemoryMb >= 1024 ? $"{MemoryMb / 1024:0.0} GB" : $"{MemoryMb:0} MB";
        public string CpuText => $"{Cpu:0.0}%";
    }

    /// <summary>Finds apps running in your session and closes the ones you pick.</summary>
    public static class ProcessService
    {
        // Windows itself, security software and the desktop shell. Never listed and never closed.
        private static readonly HashSet<string> Protected = new(StringComparer.OrdinalIgnoreCase)
        {
            "system", "idle", "registry", "secure system", "memory compression", "smss", "csrss", "wininit", "winlogon",
            "services", "lsass", "lsaiso", "svchost", "dwm", "explorer", "fontdrvhost", "sihost", "ctfmon", "runtimebroker",
            "taskhostw", "dllhost", "conhost", "logonui", "userinit", "startmenuexperiencehost", "shellexperiencehost",
            "shellhost", "textinputhost", "searchhost", "searchapp", "searchindexer", "searchprotocolhost", "lockapp",
            "applicationframehost", "securityhealthsystray", "securityhealthservice", "msmpeng", "nissrv", "mpdefendercoreservice",
            "smartscreen", "sgrmbroker", "audiodg", "wudfhost", "useroobebroker", "systemsettingsbroker", "dataexchangehost",
            "backgroundtaskhost", "crossdeviceresume", "widgetboard", "msedgewebview2", "credentialuibroker", "consent",
            "driverpilot",
        };

        // Apps that commonly sit in the background and are safe to close. They come back next time you open them.
        private static readonly Dictionary<string, string> Catalog = new(StringComparer.OrdinalIgnoreCase)
        {
            ["onedrive"] = "Cloud sync. Files stop syncing until you open it again.",
            ["ms-teams"] = "Microsoft Teams running in the background.",
            ["msteams"] = "Microsoft Teams running in the background.",
            ["teams"] = "Microsoft Teams running in the background.",
            ["spotify"] = "Music player.",
            ["discord"] = "Chat app. You'll go offline until you reopen it.",
            ["steam"] = "Game launcher. Close it if you're not gaming.",
            ["steamwebhelper"] = "Part of Steam.",
            ["epicgameslauncher"] = "Game launcher.",
            ["epicwebhelper"] = "Part of the Epic Games Launcher.",
            ["battle.net"] = "Game launcher.",
            ["eadesktop"] = "EA app game launcher.",
            ["eabackgroundservice"] = "Part of the EA app.",
            ["upc"] = "Ubisoft Connect launcher.",
            ["ubisoftconnect"] = "Ubisoft Connect launcher.",
            ["goggalaxy"] = "GOG Galaxy launcher.",
            ["phoneexperiencehost"] = "Phone Link.",
            ["yourphone"] = "Phone Link.",
            ["widgets"] = "Windows Widgets panel.",
            ["widgetservice"] = "Windows Widgets panel.",
            ["gamebar"] = "Xbox Game Bar overlay.",
            ["gamebarftserver"] = "Xbox Game Bar overlay.",
            ["copilot"] = "Copilot app.",
            ["cortana"] = "Cortana.",
            ["skype"] = "Skype.",
            ["adobearm"] = "Adobe updater.",
            ["ccxprocess"] = "Adobe Creative Cloud helper.",
            ["adobe desktop service"] = "Adobe Creative Cloud helper.",
            ["coresync"] = "Adobe file sync.",
            ["adobeipcbroker"] = "Adobe helper.",
            ["creative cloud"] = "Adobe Creative Cloud.",
            ["googledrivefs"] = "Google Drive sync.",
            ["dropbox"] = "Dropbox sync.",
            ["radeonsoftware"] = "AMD Software window/overlay. Your GPU driver keeps working.",
            ["nvidia app"] = "NVIDIA App window/overlay. Your GPU driver keeps working.",
            ["nvidia share"] = "NVIDIA overlay.",
            ["msedge"] = "Edge running in the background with no windows open.",
            ["chrome"] = "Chrome running in the background with no windows open.",
        };

        // Browsers are only suggested when they have no open windows.
        private static readonly HashSet<string> OnlyWhenHidden = new(StringComparer.OrdinalIgnoreCase) { "msedge", "chrome" };

        internal static bool IsProtected(string processName) => Protected.Contains(processName);

        internal static bool IsSuggested(string processName, bool hasWindow) =>
            Catalog.ContainsKey(processName) && !(OnlyWhenHidden.Contains(processName) && hasWindow);

        private static int SessionOf(Process p) { try { return p.SessionId; } catch { return -1; } }
        private static TimeSpan CpuOf(Process p) { try { return p.TotalProcessorTime; } catch { return TimeSpan.Zero; } }
        private static long MemOf(Process p) { try { return p.WorkingSet64; } catch { return 0; } }
        private static bool HasWindowOf(Process p) { try { return p.MainWindowHandle != IntPtr.Zero; } catch { return false; } }

        private static string FriendlyName(IEnumerable<Process> procs, string fallback)
        {
            foreach (var p in procs)
            {
                try
                {
                    var desc = p.MainModule?.FileVersionInfo.FileDescription?.Trim();
                    if (!string.IsNullOrEmpty(desc))
                        return desc.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? desc[..^4] : desc;
                }
                catch { /* access denied for elevated processes; fall back to the process name */ }
            }
            return fallback;
        }

        public static List<ProcessGroup> Snapshot()
        {
            int session = Process.GetCurrentProcess().SessionId;
            var procs = Process.GetProcesses()
                .Where(p => SessionOf(p) == session && !IsProtected(p.ProcessName))
                .ToList();
            try
            {
                // Sample CPU time twice to get a usage figure.
                var before = procs.ToDictionary(p => p.Id, CpuOf);
                var sw = Stopwatch.StartNew();
                Thread.Sleep(800);
                double wall = Math.Max(1, sw.Elapsed.TotalMilliseconds * Environment.ProcessorCount);

                var groups = new List<ProcessGroup>();
                foreach (var g in procs.GroupBy(p => p.ProcessName, StringComparer.OrdinalIgnoreCase))
                {
                    var list = g.ToList();
                    foreach (var p in list) { try { p.Refresh(); } catch { } }
                    double cpu = list.Sum(p => Math.Max(0, (CpuOf(p) - before[p.Id]).TotalMilliseconds)) / wall * 100;
                    bool hasWindow = list.Any(HasWindowOf);
                    bool suggested = IsSuggested(g.Key, hasWindow);
                    groups.Add(new ProcessGroup
                    {
                        ProcessName = g.Key,
                        Name = FriendlyName(list, g.Key),
                        Count = list.Count,
                        MemoryMb = list.Sum(MemOf) / 1048576.0,
                        Cpu = Math.Min(100, cpu),
                        HasWindow = hasWindow,
                        Suggested = suggested,
                        Selected = suggested,
                        Note = suggested ? Catalog[g.Key] : hasWindow ? "Open app. Save your work before closing." : "",
                    });
                }
                return groups.OrderByDescending(g => g.Suggested).ThenByDescending(g => g.MemoryMb).ToList();
            }
            finally
            {
                foreach (var p in procs) p.Dispose();
            }
        }

        /// <summary>
        /// Closes every instance of the given process names in the current session.
        /// Apps with a window are asked to close first; anything still running after a moment is ended.
        /// </summary>
        public static (int Ended, int Failed) End(IEnumerable<string> processNames)
        {
            int session = Process.GetCurrentProcess().SessionId, ended = 0, failed = 0;
            foreach (var name in processNames.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (IsProtected(name)) continue;
                var procs = Process.GetProcessesByName(name).Where(p => SessionOf(p) == session).ToList();
                try
                {
                    foreach (var p in procs.Where(HasWindowOf))
                    {
                        try { if (p.CloseMainWindow()) p.WaitForExit(1500); } catch { }
                    }
                    foreach (var p in procs)
                    {
                        try
                        {
                            if (!p.HasExited)
                            {
                                p.Kill();
                                p.WaitForExit(3000);
                            }
                            ended++;
                        }
                        catch (InvalidOperationException) { ended++; } // already gone (e.g. closed with its parent)
                        catch { failed++; }                            // access denied, usually an elevated process
                    }
                }
                finally
                {
                    foreach (var p in procs) p.Dispose();
                }
            }
            return (ended, failed);
        }
    }
}
