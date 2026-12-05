using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace DriverPilot.Services
{
    public class StartupApp
    {
        public string Name { get; init; } = "";
        public string Command { get; init; } = "";
        public string Publisher { get; init; } = "";
        public string Scope { get; init; } = "";
        public bool Enabled { get; set; }
        public bool NeedsAdmin { get; init; }
        internal RegistryKey Root { get; init; } = Registry.CurrentUser;
        internal string ApprovedPath { get; init; } = "";
        internal string ValueName { get; init; } = "";
    }

    /// <summary>
    /// Lists startup apps and turns them on/off the same way Task Manager does
    /// (the StartupApproved registry keys), so nothing is deleted.
    /// </summary>
    public static class StartupService
    {
        private const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

        public static List<StartupApp> List()
        {
            var apps = new List<StartupApp>();
            AddRunKey(apps, Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Run", Approved + "Run", "Just you", false);
            AddRunKey(apps, Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", Approved + "Run", "All users", true);
            AddRunKey(apps, Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", Approved + "Run32", "All users", true);
            AddFolder(apps, Environment.GetFolderPath(Environment.SpecialFolder.Startup), Registry.CurrentUser, "Just you", false);
            AddFolder(apps, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), Registry.LocalMachine, "All users", true);
            return apps.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static void AddRunKey(List<StartupApp> apps, RegistryKey root, string path, string approvedPath, string scope, bool admin)
        {
            using var key = root.OpenSubKey(path);
            if (key == null) return;
            foreach (var name in key.GetValueNames())
            {
                if (string.IsNullOrEmpty(name)) continue;
                var cmd = key.GetValue(name)?.ToString() ?? "";
                var exe = ExePath(cmd);
                apps.Add(new StartupApp
                {
                    Name = Describe(exe) ?? name,
                    Command = cmd,
                    Publisher = Company(exe),
                    Scope = scope,
                    NeedsAdmin = admin,
                    Root = root,
                    ApprovedPath = approvedPath,
                    ValueName = name,
                    Enabled = IsEnabled(root, approvedPath, name),
                });
            }
        }

        private static void AddFolder(List<StartupApp> apps, string folder, RegistryKey root, string scope, bool admin)
        {
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return;
            foreach (var file in Directory.GetFiles(folder))
            {
                var fileName = Path.GetFileName(file);
                if (fileName.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                var target = file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? ShortcutTarget(file) : file;
                apps.Add(new StartupApp
                {
                    Name = Path.GetFileNameWithoutExtension(file),
                    Command = target ?? file,
                    Publisher = Company(target),
                    Scope = scope,
                    NeedsAdmin = admin,
                    Root = root,
                    ApprovedPath = Approved + "StartupFolder",
                    ValueName = fileName,
                    Enabled = IsEnabled(root, Approved + "StartupFolder", fileName),
                });
            }
        }

        private static bool IsEnabled(RegistryKey root, string approvedPath, string name)
        {
            using var key = root.OpenSubKey(approvedPath);
            if (key?.GetValue(name) is byte[] data && data.Length > 0) return (data[0] & 1) == 0;
            return true;
        }

        public static void SetEnabled(StartupApp app, bool enabled)
        {
            var data = new byte[12];
            data[0] = enabled ? (byte)2 : (byte)3;
            if (!enabled) BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(data, 4);
            using var key = app.Root.CreateSubKey(app.ApprovedPath, true);
            key.SetValue(app.ValueName, data, RegistryValueKind.Binary);
            app.Enabled = enabled;
        }

        private static string? ExePath(string command)
        {
            command = Environment.ExpandEnvironmentVariables(command.Trim());
            string path;
            if (command.StartsWith("\""))
            {
                int end = command.IndexOf('"', 1);
                path = end > 0 ? command[1..end] : command.Trim('"');
            }
            else
            {
                int exe = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                path = exe > 0 ? command[..(exe + 4)] : command.Split(' ')[0];
            }
            return File.Exists(path) ? path : null;
        }

        private static string? ShortcutTarget(string lnk)
        {
            try
            {
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
                dynamic link = shell.CreateShortcut(lnk);
                string target = link.TargetPath;
                return string.IsNullOrEmpty(target) ? null : target;
            }
            catch { return null; }
        }

        private static string? Describe(string? exe)
        {
            if (exe == null) return null;
            try
            {
                var d = FileVersionInfo.GetVersionInfo(exe).FileDescription;
                return string.IsNullOrWhiteSpace(d) ? null : d.Trim();
            }
            catch { return null; }
        }

        private static string Company(string? exe)
        {
            if (exe == null || !File.Exists(exe)) return "";
            try { return FileVersionInfo.GetVersionInfo(exe).CompanyName?.Trim() ?? ""; } catch { return ""; }
        }
    }
}
