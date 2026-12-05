using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;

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

        private static readonly string Dir =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DriverPilot");
        private static readonly string FilePath = Path.Combine(Dir, "settings.json");

        public static AppSettings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                    return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new();
            }
            catch { }
            return new();
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch { }
        }

        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        public static bool StartWithWindows
        {
            get
            {
                using var k = Registry.CurrentUser.OpenSubKey(RunKey);
                return k?.GetValue("DriverPilot") != null;
            }
            set
            {
                using var k = Registry.CurrentUser.CreateSubKey(RunKey);
                if (value) k.SetValue("DriverPilot", $"\"{Environment.ProcessPath}\" --minimized");
                else k.DeleteValue("DriverPilot", false);
            }
        }
    }
}
