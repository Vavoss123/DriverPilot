using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using DriverPilot.Core;

namespace DriverPilot.Services
{
    public class AppSettings
    {
        public bool MinimizeToTray { get; set; } = true;
        public bool Notify { get; set; } = true;
        public int CheckIntervalHours { get; set; } = 6;
        public string Theme { get; set; } = "Dark";
        public DateTime? LastCheck { get; set; }
        public List<string> KnownUpdateIds { get; set; } = new();

        // DriverPilot's own updates
        public bool CheckAppUpdates { get; set; } = true;
        public DateTime? LastAppUpdateCheck { get; set; }
        public string? NotifiedAppVersion { get; set; }

        private static string FilePath => Path.Combine(UserContext.DataDir, "settings.json");

        public static AppSettings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new();
                    if (s.CheckIntervalHours is < 1 or > 168) s.CheckIntervalHours = 6;
                    return s;
                }
            }
            catch (Exception ex) { Log.Error("Loading settings (using defaults)", ex); }
            return new();
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(UserContext.DataDir);
                // Write to a temp file first so a crash mid-save can't leave a half-written settings file.
                var tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
                File.Move(tmp, FilePath, overwrite: true);
            }
            catch (Exception ex) { Log.Error("Saving settings", ex); }
        }

        // ----- start with Windows (HKCU Run key) -----

        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValue = "DriverPilot";
        private static string RunCommand => $"\"{Environment.ProcessPath}\" --minimized";

        public static bool StartWithWindows
        {
            get => Reg.Read(Hive.HKCU, RunKey, RunValue).Exists;
            set
            {
                if (value) Reg.Write(Hive.HKCU, RunKey, RunValue, RunCommand, Microsoft.Win32.RegistryValueKind.String);
                else Reg.Delete(Hive.HKCU, RunKey, RunValue);
            }
        }

        /// <summary>
        /// If the exe was moved or deleted since "start with Windows" was turned on, point the entry at this copy.
        /// A second copy elsewhere (say on a USB stick) leaves a working entry alone.
        /// </summary>
        public static void RepairStartupEntry()
        {
            try
            {
                var (exists, value, _) = Reg.Read(Hive.HKCU, RunKey, RunValue);
                if (exists && NeedsRepair(value as string, RunCommand)) StartWithWindows = true;
            }
            catch (Exception ex) { Log.Error("Repairing startup entry", ex); }
        }

        internal static bool NeedsRepair(string? current, string wanted) =>
            !string.Equals(current, wanted, StringComparison.OrdinalIgnoreCase) && StartupService.ExePath(current ?? "") == null;
    }
}
