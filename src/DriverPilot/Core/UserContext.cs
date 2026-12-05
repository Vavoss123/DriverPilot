using System;
using System.IO;
using System.Security.Principal;
using Microsoft.Win32;

namespace DriverPilot.Core
{
    /// <summary>
    /// The Windows account the app is acting for.
    /// Normally that's whoever is running it. But when a standard user clicks "Run as administrator"
    /// and types in a *different* admin account's password, the elevated copy would otherwise change
    /// that admin's settings instead of the user's. The original user's SID is passed along on
    /// relaunch so per-user changes (tweaks, startup apps, temp files) still land in the right account.
    /// </summary>
    public static class UserContext
    {
        public static string CurrentSid { get; } = WindowsIdentity.GetCurrent().User?.Value ?? "";

        /// <summary>The account being acted for, or null when it's the account running the app.</summary>
        public static string? TargetSid { get; private set; }

        public static string ProfileDir { get; private set; } = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        public static string RoamingAppData { get; private set; } = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        public static string LocalAppData { get; private set; } = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        public static string StartupFolder { get; private set; } = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
        public static string TempDir { get; private set; } = Path.GetTempPath();

        /// <summary>Lets tests keep their files away from the real settings.</summary>
        internal static string? DataDirOverride { get; set; }

        public static string DataDir => DataDirOverride ?? Path.Combine(RoamingAppData, "DriverPilot");

        /// <summary>Switch to acting for another signed-in account. Ignored if it's us or the account can't be found.</summary>
        public static void ActAs(string? sid)
        {
            if (string.IsNullOrWhiteSpace(sid) || sid.Equals(CurrentSid, StringComparison.OrdinalIgnoreCase)) return;
            try
            {
                using var lm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                using var profileKey = lm.OpenSubKey($@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\{sid}");
                var profile = profileKey?.GetValue("ProfileImagePath") as string;
                if (string.IsNullOrEmpty(profile)) return;
                profile = Environment.ExpandEnvironmentVariables(profile);
                using var hive = RegistryKey.OpenBaseKey(RegistryHive.Users, RegistryView.Registry64).OpenSubKey(sid);
                if (hive == null || !Directory.Exists(profile)) return; // not signed in

                TargetSid = sid;
                ProfileDir = profile;
                RoamingAppData = ShellFolder(sid, profile, "AppData") ?? Path.Combine(profile, "AppData", "Roaming");
                LocalAppData = ShellFolder(sid, profile, "Local AppData") ?? Path.Combine(profile, "AppData", "Local");
                StartupFolder = ShellFolder(sid, profile, "Startup")
                                ?? Path.Combine(RoamingAppData, "Microsoft", "Windows", "Start Menu", "Programs", "Startup");
                TempDir = Path.Combine(LocalAppData, "Temp");
            }
            catch (Exception ex)
            {
                Log.Error("Switching user context", ex);
            }
        }

        private static string? ShellFolder(string sid, string profile, string name)
        {
            using var key = RegistryKey.OpenBaseKey(RegistryHive.Users, RegistryView.Registry64)
                .OpenSubKey($@"{sid}\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders");
            if (key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string raw) return null;
            var path = raw.Replace("%USERPROFILE%", profile, StringComparison.OrdinalIgnoreCase);
            return Environment.ExpandEnvironmentVariables(path);
        }
    }
}
