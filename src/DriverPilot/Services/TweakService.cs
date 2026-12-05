using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using DriverPilot.Core;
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
        internal int MinBuild { get; init; }
        internal int MaxBuild { get; init; } = int.MaxValue;

        private bool _applied;
        public bool IsApplied
        {
            get => _applied;
            set { _applied = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsApplied))); }
        }

        internal Func<bool> Check { get; init; } = () => false;
        internal Action Apply { get; init; } = () => { };
        internal Action Undo { get; init; } = () => { };

        /// <summary>Re-reads whether the tweak is applied. Never throws.</summary>
        public bool Refresh()
        {
            try { IsApplied = Check(); } catch { IsApplied = false; }
            return IsApplied;
        }

        public void Set(bool on)
        {
            if (on) Apply(); else Undo();
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    /// <summary>
    /// Windows tweaks. Before a tweak changes anything, the original values are saved to
    /// tweak-backup.json in the app's data folder so turning it off puts things back exactly as they were.
    /// </summary>
    public static class TweakService
    {
        internal record RegSet(Hive Hive, string Path, string Name, object Value, RegistryValueKind Kind, object? Default);

        internal class BackupEntry
        {
            public Hive Hive { get; set; }
            public string Path { get; set; } = "";
            public string Name { get; set; } = "";
            public bool Existed { get; set; }
            public string? Value { get; set; }
            public RegistryValueKind Kind { get; set; }
        }

        internal class BackupFile
        {
            public Dictionary<string, List<BackupEntry>> Registry { get; set; } = new();
            public Dictionary<string, string> Extra { get; set; } = new();

            private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
            private static string FilePath => System.IO.Path.Combine(UserContext.DataDir, "tweak-backup.json");

            public static BackupFile Load()
            {
                try { if (File.Exists(FilePath)) return JsonSerializer.Deserialize<BackupFile>(File.ReadAllText(FilePath), Json) ?? new(); }
                catch (Exception ex) { Log.Error("Reading tweak backups", ex); }
                return new();
            }

            public void Save()
            {
                Directory.CreateDirectory(UserContext.DataDir);
                var tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
                File.Move(tmp, FilePath, overwrite: true);
            }
        }

        // ---------- the tweak list ----------

        /// <summary>All tweaks that apply to this version of Windows.</summary>
        public static List<Tweak> All() => Catalog().Where(t => t != null).Cast<Tweak>()
            .Where(t => WindowsVersion.Build >= t.MinBuild && WindowsVersion.Build <= t.MaxBuild)
            .ToList();

        private static IEnumerable<Tweak?> Catalog()
        {
            const Hive LM = Hive.HKLM, CU = Hive.HKCU;
            const string Cdm = @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";
            const string Adv = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";

            // Privacy
            yield return Reg("telemetry", "Privacy", "Turn off telemetry",
                "Stops the Connected User Experiences service that sends usage data to Microsoft.", true,
                new[]
                {
                    Dw(LM, @"SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry", 0, null),
                    Dw(LM, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\DataCollection", "AllowTelemetry", 0, null),
                    Svc("DiagTrack", 4, 2), Svc("dmwappushservice", 4, 3),
                },
                after: () => StopServices("DiagTrack", "dmwappushservice"),
                afterUndo: () => StartServices("DiagTrack"));

            yield return Reg("activity", "Privacy", "Turn off activity history",
                "Windows stops recording which apps and files you use.", true,
                new[]
                {
                    Dw(LM, @"SOFTWARE\Policies\Microsoft\Windows\System", "EnableActivityFeed", 0, null),
                    Dw(LM, @"SOFTWARE\Policies\Microsoft\Windows\System", "PublishUserActivities", 0, null),
                    Dw(LM, @"SOFTWARE\Policies\Microsoft\Windows\System", "UploadUserActivities", 0, null),
                });

            yield return Reg("adid", "Privacy", "Turn off advertising ID",
                "Apps can't use your ad ID to show personalised ads.", false,
                new[] { Dw(CU, @"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled", 0, 1) });

            yield return Reg("suggestions", "Privacy", "Turn off tips, ads and suggested apps",
                "No more \"suggestions\" in Start, Settings and the lock screen, and no apps silently installed.", false,
                new[]
                {
                    Dw(CU, Cdm, "SubscribedContent-338388Enabled", 0, 1),
                    Dw(CU, Cdm, "SubscribedContent-338389Enabled", 0, 1),
                    Dw(CU, Cdm, "SubscribedContent-353694Enabled", 0, 1),
                    Dw(CU, Cdm, "SubscribedContent-353696Enabled", 0, 1),
                    Dw(CU, Cdm, "SystemPaneSuggestionsEnabled", 0, 1),
                    Dw(CU, Cdm, "SilentInstalledAppsEnabled", 0, 1),
                    Dw(CU, Cdm, "SoftLandingEnabled", 0, 1),
                    WindowsVersion.IsWindows11 ? Dw(CU, Adv, "Start_IrisRecommendations", 0, null) : null,
                });

            yield return Reg("bing", "Privacy", "Turn off web results in Start search",
                "Searching from Start only looks at your PC, not Bing.", true,
                new[]
                {
                    Dw(CU, @"Software\Policies\Microsoft\Windows\Explorer", "DisableSearchBoxSuggestions", 1, null),
                    Dw(CU, @"Software\Microsoft\Windows\CurrentVersion\Search", "BingSearchEnabled", 0, null),
                }, note: "Restart Explorer to see this.");

            // Performance
            yield return Reg("bgapps", "Performance", "Stop Store apps running in the background",
                "Store apps only run when you open them. Some may stop sending notifications.", false,
                new[]
                {
                    Dw(CU, @"Software\Microsoft\Windows\CurrentVersion\BackgroundAccessApplications", "GlobalUserDisabled", 1, null),
                    Dw(CU, @"Software\Microsoft\Windows\CurrentVersion\Search", "BackgroundAppGlobalToggle", 0, null),
                });

            yield return Reg("gamedvr", "Performance", "Turn off Game DVR background recording",
                "Stops Xbox Game Bar from constantly recording gameplay in the background. Can improve FPS.", false,
                new[]
                {
                    Dw(CU, @"System\GameConfigStore", "GameDVR_Enabled", 0, 1),
                    Dw(CU, @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", 0, null),
                });

            yield return PowerPlan();

            yield return Reg("services", "Performance", "Set unneeded services to start manually",
                "Maps downloads, link tracking, compatibility assistant and Edge updates only start when something needs them.", true,
                new[] { Svc("MapsBroker", 3, 2), Svc("TrkWks", 3, 2), Svc("PcaSvc", 3, 2), Svc("edgeupdate", 3, 2) });

            yield return Hibernation();

            // Windows
            yield return Reg("extensions", "Windows", "Show file extensions",
                "See .exe, .pdf, .jpg etc. in File Explorer. Helps spot fake files.", false,
                new[] { Dw(CU, Adv, "HideFileExt", 0, 1) },
                note: "Restart Explorer to see this.");

            yield return Reg("endtask", "Windows", "Add \"End task\" to the taskbar right-click menu",
                "Close frozen apps straight from the taskbar.", false,
                new[] { Dw(CU, Adv + @"\TaskbarDeveloperSettings", "TaskbarEndTask", 1, null) },
                minBuild: 22631);

            yield return ClassicMenu();

            yield return Reg("mouseaccel", "Windows", "Turn off mouse acceleration",
                "Mouse movement becomes 1:1 with your hand. Most gamers prefer this.", false,
                new[]
                {
                    new RegSet(CU, @"Control Panel\Mouse", "MouseSpeed", "0", RegistryValueKind.String, "1"),
                    new RegSet(CU, @"Control Panel\Mouse", "MouseThreshold1", "0", RegistryValueKind.String, "6"),
                    new RegSet(CU, @"Control Panel\Mouse", "MouseThreshold2", "0", RegistryValueKind.String, "10"),
                },
                after: ApplyMouseFromRegistry, afterUndo: ApplyMouseFromRegistry);

            yield return Reg("widgets", "Windows", "Turn off Widgets",
                "Removes the news and weather Widgets board and stops it running in the background.", true,
                new[] { Dw(LM, @"SOFTWARE\Policies\Microsoft\Dsh", "AllowNewsAndInterests", 0, null) },
                minBuild: 22000);

            yield return Reg("newsfeed", "Windows", "Turn off News and interests",
                "Removes the weather and news button from the taskbar.", true,
                new[] { Dw(LM, @"SOFTWARE\Policies\Microsoft\Windows\Windows Feeds", "EnableFeeds", 0, null) },
                maxBuild: 21999);
        }

        // ---------- builders ----------

        private static RegSet Dw(Hive hive, string path, string name, int value, int? def) =>
            new(hive, path, name, value, RegistryValueKind.DWord, def);

        /// <summary>A service start-type change, or null if the service doesn't exist on this PC.</summary>
        private static RegSet? Svc(string service, int start, int def)
        {
            var path = $@"SYSTEM\CurrentControlSet\Services\{service}";
            return Core.Reg.KeyExists(Hive.HKLM, path) ? new RegSet(Hive.HKLM, path, "Start", start, RegistryValueKind.DWord, def) : null;
        }

        /// <summary>A tweak made of registry values. Returns null if none of its values apply to this PC.</summary>
        internal static Tweak? Reg(string id, string category, string title, string description, bool admin,
            RegSet?[] values, Action? after = null, Action? afterUndo = null, bool advanced = false, string? note = null,
            int minBuild = 0, int maxBuild = int.MaxValue)
        {
            var sets = values.Where(v => v != null).Cast<RegSet>().ToArray();
            if (sets.Length == 0) return null;
            return new Tweak
            {
                Id = id, Category = category, Title = title, Description = description,
                NeedsAdmin = admin, Advanced = advanced, Note = note, MinBuild = minBuild, MaxBuild = maxBuild,
                Check = () => sets.All(s => Core.Reg.ToText(Core.Reg.Read(s.Hive, s.Path, s.Name).Value) == Core.Reg.ToText(s.Value)),
                Apply = () =>
                {
                    var backup = BackupFile.Load();
                    if (!backup.Registry.ContainsKey(id))
                    {
                        backup.Registry[id] = sets.Select(s =>
                        {
                            var (exists, value, kind) = Core.Reg.Read(s.Hive, s.Path, s.Name);
                            return new BackupEntry { Hive = s.Hive, Path = s.Path, Name = s.Name, Existed = exists, Value = Core.Reg.ToText(value), Kind = kind };
                        }).ToList();
                        backup.Save(); // saved before touching anything
                    }
                    foreach (var s in sets) Core.Reg.Write(s.Hive, s.Path, s.Name, s.Value, s.Kind);
                    after?.Invoke();
                },
                Undo = () =>
                {
                    var backup = BackupFile.Load();
                    if (backup.Registry.TryGetValue(id, out var entries))
                    {
                        foreach (var e in entries)
                        {
                            if (!e.Existed) Core.Reg.Delete(e.Hive, e.Path, e.Name);
                            else Core.Reg.Write(e.Hive, e.Path, e.Name, Core.Reg.FromText(e.Value, e.Kind), e.Kind);
                        }
                        backup.Registry.Remove(id);
                        backup.Save();
                    }
                    else
                    {
                        // No backup (changed outside the app): fall back to Windows defaults.
                        foreach (var s in sets)
                        {
                            if (s.Default == null) Core.Reg.Delete(s.Hive, s.Path, s.Name);
                            else Core.Reg.Write(s.Hive, s.Path, s.Name, s.Default, s.Kind);
                        }
                    }
                    afterUndo?.Invoke();
                },
            };
        }

        // Fixed ID for our copy of the hidden Ultimate Performance plan, so we can find it again on any
        // language of Windows (plan names are translated, IDs aren't) and never create duplicates.
        internal const string OurPlan = "3f1e0c7a-6d5b-4e2a-9c8d-5b7cfa2026a1";
        private const string UltimatePlan = "e9a42b02-d5df-448d-aa00-03f14749eb61";
        private const string HighPlan = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";
        private const string BalancedPlan = "381b4222-f694-41f0-9685-ff5bb260df2e";
        private static readonly Regex Guid = new(@"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");

        private static string PowerCfg(string args) => ProcessRunner.RunChecked(ProcessRunner.SystemTool("powercfg.exe"), args);

        internal static string? ActivePlan()
        {
            var m = Guid.Match(PowerCfg("/getactivescheme"));
            return m.Success ? m.Value.ToLowerInvariant() : null;
        }

        private static Tweak PowerPlan() => new()
        {
            Id = "power", Category = "Performance", NeedsAdmin = true,
            Title = "Use the Ultimate Performance power plan",
            Description = "Keeps your CPU ready at full speed. Great for desktops; uses more power on laptops.",
            Check = () => ActivePlan() is string a && (a == OurPlan || a == UltimatePlan || a == HighPlan),
            Apply = () =>
            {
                var backup = BackupFile.Load();
                if (!backup.Extra.ContainsKey("power_prev"))
                {
                    backup.Extra["power_prev"] = ActivePlan() ?? BalancedPlan;
                    backup.Save();
                }

                bool exists = PowerCfg("/list").Contains(OurPlan, StringComparison.OrdinalIgnoreCase);
                if (!exists)
                {
                    try { PowerCfg($"/duplicatescheme {UltimatePlan} {OurPlan}"); exists = true; }
                    catch (Exception ex) { Log.Error("Creating Ultimate Performance plan", ex); }
                }
                try { PowerCfg($"/setactive {(exists ? OurPlan : HighPlan)}"); }
                catch when (exists) { PowerCfg($"/setactive {HighPlan}"); } // e.g. Modern Standby laptops
            },
            Undo = () =>
            {
                var backup = BackupFile.Load();
                var prev = backup.Extra.GetValueOrDefault("power_prev") ?? BalancedPlan;
                try { PowerCfg($"/setactive {prev}"); }
                catch { PowerCfg($"/setactive {BalancedPlan}"); }
                try { PowerCfg($"/delete {OurPlan}"); } catch { /* wasn't created */ }
                backup.Extra.Remove("power_prev");
                backup.Save();
            },
        };

        private static Tweak Hibernation() => new()
        {
            Id = "hibernate", Category = "Performance", NeedsAdmin = true, Advanced = true,
            Title = "Turn off hibernation",
            Description = "Frees several GB on your C: drive (the hiberfil.sys file). Also turns off Fast Startup.",
            Check = () => Core.Reg.ToText(Core.Reg.Read(Hive.HKLM, @"SYSTEM\CurrentControlSet\Control\Power", "HibernateEnabled").Value) == "0",
            Apply = () => PowerCfg("/hibernate off"),
            Undo = () => PowerCfg("/hibernate on"),
        };

        private static Tweak ClassicMenu()
        {
            const string clsid = @"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}";
            return new Tweak
            {
                Id = "classicmenu", Category = "Windows", Note = "Restart Explorer to see this.", MinBuild = 22000,
                Title = "Use the classic right-click menu",
                Description = "Skip \"Show more options\". Right-click shows the full menu straight away.",
                Check = () => Core.Reg.KeyExists(Hive.HKCU, clsid + @"\InprocServer32"),
                Apply = () => { using var k = Core.Reg.Create(Hive.HKCU, clsid + @"\InprocServer32"); k.SetValue("", ""); },
                Undo = () => Core.Reg.DeleteTree(Hive.HKCU, clsid),
            };
        }

        // ---------- helpers ----------

        private static void StopServices(params string[] names)
        {
            foreach (var n in names)
            {
                try
                {
                    using var sc = new ServiceController(n);
                    if (sc.Status != ServiceControllerStatus.Stopped)
                    {
                        sc.Stop();
                        sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(10));
                    }
                }
                catch (Exception ex) { Log.Error($"Stopping service {n}", ex); }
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
                catch (Exception ex) { Log.Error($"Starting service {n}", ex); }
            }
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SystemParametersInfo(uint action, uint param, int[] values, uint winIni);

        private static void ApplyMouseFromRegistry()
        {
            int Get(string name, int fallback) =>
                int.TryParse(Core.Reg.ToText(Core.Reg.Read(Hive.HKCU, @"Control Panel\Mouse", name).Value), out var v) ? v : fallback;
            // SPI_SETMOUSE takes { threshold1, threshold2, acceleration }; applies now instead of after sign-out.
            SystemParametersInfo(0x0004, 0, new[] { Get("MouseThreshold1", 6), Get("MouseThreshold2", 10), Get("MouseSpeed", 1) }, 0x3);
        }
    }
}
