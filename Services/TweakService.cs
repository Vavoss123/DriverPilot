using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace DriverPilot.Services
{
    public class Tweak : INotifyPropertyChanged
    {
        public string Id { get; init; } = "";
        public string Category { get; init; } = "";
        public string Title { get; init; } = "";
        public string Description { get; init; } = "";
        public bool NeedsAdmin { get; init; }
        public bool Advanced { get; init; }
        public string? Note { get; init; }

        private bool _applied;
        public bool IsApplied
        {
            get => _applied;
            set { _applied = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsApplied))); }
        }

        internal Func<bool> Check { get; init; } = () => false;
        internal Action Apply { get; init; } = () => { };
        internal Action Undo { get; init; } = () => { };

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    /// <summary>
    /// Windows tweaks. Before a tweak changes anything, the original values are saved to
    /// %AppData%\DriverPilot\tweak-backup.json so turning it off puts things back exactly as they were.
    /// </summary>
    public static class TweakService
    {
        private record RegSet(string Hive, string Path, string Name, object Value, RegistryValueKind Kind, object? Default);

        private class BackupEntry
        {
            public string Hive { get; set; } = "";
            public string Path { get; set; } = "";
            public string Name { get; set; } = "";
            public bool Existed { get; set; }
            public string? Value { get; set; }
            public RegistryValueKind Kind { get; set; }
        }

        private class BackupFile
        {
            public Dictionary<string, List<BackupEntry>> Registry { get; set; } = new();
            public Dictionary<string, string> Extra { get; set; } = new();

            private static readonly string FilePath = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DriverPilot", "tweak-backup.json");

            public static BackupFile Load()
            {
                try { if (File.Exists(FilePath)) return JsonSerializer.Deserialize<BackupFile>(File.ReadAllText(FilePath)) ?? new(); }
                catch { }
                return new();
            }

            public void Save()
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(FilePath)!);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            }
        }

        // ---------- the tweak list ----------

        public static List<Tweak> All()
        {
            const string HKLM = "HKLM", HKCU = "HKCU";
            const string Cdm = @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";
            var list = new List<Tweak>
            {
                // Privacy
                Reg("telemetry", "Privacy", "Turn off telemetry",
                    "Stops the Connected User Experiences service that sends usage data to Microsoft.", true,
                    new[]
                    {
                        Dw(HKLM, @"SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry", 0, null),
                        Dw(HKLM, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\DataCollection", "AllowTelemetry", 0, null),
                        Svc("DiagTrack", 4, 2), Svc("dmwappushservice", 4, 3),
                    },
                    after: () => StopServices("DiagTrack", "dmwappushservice"),
                    afterUndo: () => StartServices("DiagTrack")),

                Reg("activity", "Privacy", "Turn off activity history",
                    "Windows stops recording which apps and files you use.", true,
                    new[]
                    {
                        Dw(HKLM, @"SOFTWARE\Policies\Microsoft\Windows\System", "EnableActivityFeed", 0, null),
                        Dw(HKLM, @"SOFTWARE\Policies\Microsoft\Windows\System", "PublishUserActivities", 0, null),
                        Dw(HKLM, @"SOFTWARE\Policies\Microsoft\Windows\System", "UploadUserActivities", 0, null),
                    }),

                Reg("adid", "Privacy", "Turn off advertising ID",
                    "Apps can't use your ad ID to show personalised ads.", false,
                    new[] { Dw(HKCU, @"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled", 0, 1) }),

                Reg("suggestions", "Privacy", "Turn off tips, ads and suggested apps",
                    "No more \"suggestions\" in Start, Settings and the lock screen, and no apps silently installed.", false,
                    new[]
                    {
                        Dw(HKCU, Cdm, "SubscribedContent-338388Enabled", 0, 1),
                        Dw(HKCU, Cdm, "SubscribedContent-338389Enabled", 0, 1),
                        Dw(HKCU, Cdm, "SubscribedContent-353694Enabled", 0, 1),
                        Dw(HKCU, Cdm, "SubscribedContent-353696Enabled", 0, 1),
                        Dw(HKCU, Cdm, "SystemPaneSuggestionsEnabled", 0, 1),
                        Dw(HKCU, Cdm, "SilentInstalledAppsEnabled", 0, 1),
                        Dw(HKCU, Cdm, "SoftLandingEnabled", 0, 1),
                        Dw(HKCU, @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "Start_IrisRecommendations", 0, null),
                    }),

                Reg("bing", "Privacy", "Turn off web results in Start search",
                    "Searching from Start only looks at your PC, not Bing.", true,
                    new[]
                    {
                        Dw(HKCU, @"Software\Policies\Microsoft\Windows\Explorer", "DisableSearchBoxSuggestions", 1, null),
                        Dw(HKCU, @"Software\Microsoft\Windows\CurrentVersion\Search", "BingSearchEnabled", 0, null),
                    }, note: "Restart Explorer to see this."),

                // Performance
                Reg("bgapps", "Performance", "Stop Store apps running in the background",
                    "Store apps only run when you open them. Some may stop sending notifications.", false,
                    new[]
                    {
                        Dw(HKCU, @"Software\Microsoft\Windows\CurrentVersion\BackgroundAccessApplications", "GlobalUserDisabled", 1, null),
                        Dw(HKCU, @"Software\Microsoft\Windows\CurrentVersion\Search", "BackgroundAppGlobalToggle", 0, null),
                    }),

                Reg("gamedvr", "Performance", "Turn off Game DVR background recording",
                    "Stops Xbox Game Bar from constantly recording gameplay in the background. Can improve FPS.", false,
                    new[]
                    {
                        Dw(HKCU, @"System\GameConfigStore", "GameDVR_Enabled", 0, 1),
                        Dw(HKCU, @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", 0, null),
                    }),

                PowerPlan(),

                Reg("services", "Performance", "Set unneeded services to start manually",
                    "Maps downloads, link tracking, compatibility assistant and Edge updates only start when something needs them.", true,
                    new[] { Svc("MapsBroker", 3, 2), Svc("TrkWks", 3, 2), Svc("PcaSvc", 3, 2), Svc("edgeupdate", 3, 2) }),

                Hibernation(),

                // Windows
                Reg("extensions", "Windows", "Show file extensions",
                    "See .exe, .pdf, .jpg etc. in File Explorer. Helps spot fake files.", false,
                    new[] { Dw(HKCU, @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "HideFileExt", 0, 1) },
                    note: "Restart Explorer to see this."),

                Reg("endtask", "Windows", "Add \"End task\" to the taskbar right-click menu",
                    "Close frozen apps straight from the taskbar.", false,
                    new[] { Dw(HKCU, @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\TaskbarDeveloperSettings", "TaskbarEndTask", 1, null) }),

                ClassicMenu(),

                Reg("mouseaccel", "Windows", "Turn off mouse acceleration",
                    "Mouse movement becomes 1:1 with your hand. Most gamers prefer this.", false,
                    new[]
                    {
                        new RegSet(HKCU, @"Control Panel\Mouse", "MouseSpeed", "0", RegistryValueKind.String, "1"),
                        new RegSet(HKCU, @"Control Panel\Mouse", "MouseThreshold1", "0", RegistryValueKind.String, "6"),
                        new RegSet(HKCU, @"Control Panel\Mouse", "MouseThreshold2", "0", RegistryValueKind.String, "10"),
                    },
                    after: ApplyMouseFromRegistry, afterUndo: ApplyMouseFromRegistry),

                Reg("widgets", "Windows", "Turn off Widgets",
                    "Removes the news and weather Widgets board and stops it running in the background.", true,
                    new[] { Dw(HKLM, @"SOFTWARE\Policies\Microsoft\Dsh", "AllowNewsAndInterests", 0, null) }),
            };
            return list;
        }

        // ---------- builders ----------

        private static RegSet Dw(string hive, string path, string name, int value, int? def) =>
            new(hive, path, name, value, RegistryValueKind.DWord, def);

        private static RegSet? Svc(string service, int start, int def)
        {
            var path = $@"SYSTEM\CurrentControlSet\Services\{service}";
            using var key = Registry.LocalMachine.OpenSubKey(path);
            return key == null ? null : new RegSet("HKLM", path, "Start", start, RegistryValueKind.DWord, def);
        }

        private static Tweak Reg(string id, string category, string title, string description, bool admin,
            RegSet?[] values, Action? after = null, Action? afterUndo = null, bool advanced = false, string? note = null)
        {
            var sets = values.Where(v => v != null).Cast<RegSet>().ToArray();
            return new Tweak
            {
                Id = id, Category = category, Title = title, Description = description,
                NeedsAdmin = admin, Advanced = advanced, Note = note,
                Check = () => sets.Length > 0 && sets.All(s => Read(s.Hive, s.Path, s.Name).Value?.ToString() == s.Value.ToString()),
                Apply = () =>
                {
                    var backup = BackupFile.Load();
                    if (!backup.Registry.ContainsKey(id))
                    {
                        backup.Registry[id] = sets.Select(s =>
                        {
                            var (exists, value, kind) = Read(s.Hive, s.Path, s.Name);
                            return new BackupEntry { Hive = s.Hive, Path = s.Path, Name = s.Name, Existed = exists, Value = value?.ToString(), Kind = kind };
                        }).ToList();
                        backup.Save();
                    }
                    foreach (var s in sets) Write(s.Hive, s.Path, s.Name, s.Value, s.Kind);
                    after?.Invoke();
                },
                Undo = () =>
                {
                    var backup = BackupFile.Load();
                    if (backup.Registry.TryGetValue(id, out var entries))
                    {
                        foreach (var e in entries)
                        {
                            if (!e.Existed) Delete(e.Hive, e.Path, e.Name);
                            else Write(e.Hive, e.Path, e.Name, e.Kind == RegistryValueKind.DWord ? int.Parse(e.Value ?? "0") : e.Value ?? "", e.Kind);
                        }
                        backup.Registry.Remove(id);
                        backup.Save();
                    }
                    else
                    {
                        // No backup (changed outside the app): fall back to Windows defaults.
                        foreach (var s in sets)
                        {
                            if (s.Default == null) Delete(s.Hive, s.Path, s.Name);
                            else Write(s.Hive, s.Path, s.Name, s.Default, s.Kind);
                        }
                    }
                    afterUndo?.Invoke();
                },
            };
        }

        private static Tweak PowerPlan()
        {
            const string ultimate = "e9a42b02-d5df-448d-aa00-03f14749eb61";
            const string high = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";
            const string balanced = "381b4222-f694-41f0-9685-ff5bb260df2e";
            return new Tweak
            {
                Id = "power", Category = "Performance", NeedsAdmin = true,
                Title = "Use the Ultimate Performance power plan",
                Description = "Keeps your CPU ready at full speed. Great for desktops; uses more power on laptops.",
                Check = () =>
                {
                    var active = ActiveScheme();
                    var saved = BackupFile.Load().Extra.GetValueOrDefault("power_scheme");
                    return active != null && (active == saved || active == high || active == ultimate);
                },
                Apply = () =>
                {
                    var backup = BackupFile.Load();
                    if (!backup.Extra.ContainsKey("power_prev")) backup.Extra["power_prev"] = ActiveScheme() ?? balanced;

                    var existing = Regex.Match(Run("powercfg", "/list"), @"([0-9a-fA-F\-]{36})\s+\(Ultimate Performance\)");
                    string guid = existing.Success ? existing.Groups[1].Value
                        : Regex.Match(Run("powercfg", $"-duplicatescheme {ultimate}"), @"[0-9a-fA-F]{8}-[0-9a-fA-F\-]{27}").Value;
                    guid = string.IsNullOrEmpty(guid) ? high : guid.ToLowerInvariant();

                    Run("powercfg", $"/setactive {guid}");
                    if (ActiveScheme() != guid)
                    {
                        Run("powercfg", $"/setactive {high}");
                        guid = high;
                    }
                    if (ActiveScheme() != guid) throw new InvalidOperationException("Windows didn't allow changing the power plan on this PC.");
                    backup.Extra["power_scheme"] = guid;
                    backup.Save();
                },
                Undo = () =>
                {
                    var backup = BackupFile.Load();
                    Run("powercfg", $"/setactive {backup.Extra.GetValueOrDefault("power_prev") ?? balanced}");
                    backup.Extra.Remove("power_prev");
                    backup.Extra.Remove("power_scheme");
                    backup.Save();
                },
            };
        }

        private static Tweak Hibernation() => new()
        {
            Id = "hibernate", Category = "Performance", NeedsAdmin = true, Advanced = true,
            Title = "Turn off hibernation",
            Description = "Frees several GB on your C: drive (the hiberfil.sys file). Also turns off Fast Startup.",
            Check = () => Read("HKLM", @"SYSTEM\CurrentControlSet\Control\Power", "HibernateEnabled").Value?.ToString() == "0",
            Apply = () => Run("powercfg", "/h off"),
            Undo = () => Run("powercfg", "/h on"),
        };

        private static Tweak ClassicMenu()
        {
            const string clsid = @"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}";
            return new Tweak
            {
                Id = "classicmenu", Category = "Windows", Note = "Restart Explorer to see this.",
                Title = "Use the classic right-click menu",
                Description = "Skip \"Show more options\". Right-click shows the full menu straight away.",
                Check = () => { using var k = Registry.CurrentUser.OpenSubKey(clsid + @"\InprocServer32"); return k != null; },
                Apply = () => { using var k = Registry.CurrentUser.CreateSubKey(clsid + @"\InprocServer32", true); k.SetValue("", ""); },
                Undo = () => Registry.CurrentUser.DeleteSubKeyTree(clsid, false),
            };
        }

        // ---------- helpers ----------

        private static RegistryKey Root(string hive) => hive == "HKLM" ? Registry.LocalMachine : Registry.CurrentUser;

        private static (bool Exists, object? Value, RegistryValueKind Kind) Read(string hive, string path, string name)
        {
            try
            {
                using var key = Root(hive).OpenSubKey(path);
                var value = key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                return value == null ? (false, null, RegistryValueKind.DWord) : (true, value, key!.GetValueKind(name));
            }
            catch { return (false, null, RegistryValueKind.DWord); }
        }

        private static void Write(string hive, string path, string name, object value, RegistryValueKind kind)
        {
            using var key = Root(hive).CreateSubKey(path, true);
            key.SetValue(name, value, kind);
        }

        private static void Delete(string hive, string path, string name)
        {
            using var key = Root(hive).OpenSubKey(path, true);
            key?.DeleteValue(name, false);
        }

        private static string Run(string exe, string args)
        {
            using var p = Process.Start(new ProcessStartInfo(exe, args)
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            })!;
            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(30000);
            return output;
        }

        private static string? ActiveScheme()
        {
            var m = Regex.Match(Run("powercfg", "/getactivescheme"), @"[0-9a-fA-F]{8}-[0-9a-fA-F\-]{27}");
            return m.Success ? m.Value.ToLowerInvariant() : null;
        }

        private static void StopServices(params string[] names)
        {
            foreach (var n in names)
            {
                try
                {
                    using var sc = new ServiceController(n);
                    if (sc.Status != ServiceControllerStatus.Stopped) { sc.Stop(); sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(10)); }
                }
                catch { }
            }
        }

        private static void StartServices(params string[] names)
        {
            foreach (var n in names)
            {
                try
                {
                    using var sc = new ServiceController(n);
                    if (sc.StartType != ServiceStartMode.Disabled && sc.Status == ServiceControllerStatus.Stopped) sc.Start();
                }
                catch { }
            }
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SystemParametersInfo(uint action, uint param, int[] values, uint winIni);

        private static void ApplyMouseFromRegistry()
        {
            int Get(string name, int fallback) =>
                int.TryParse(Read("HKCU", @"Control Panel\Mouse", name).Value?.ToString(), out var v) ? v : fallback;
            // SPI_SETMOUSE takes { threshold1, threshold2, acceleration }; apply now instead of after sign-out.
            SystemParametersInfo(0x0004, 0, new[] { Get("MouseThreshold1", 6), Get("MouseThreshold2", 10), Get("MouseSpeed", 1) }, 0x3);
        }
    }
}
