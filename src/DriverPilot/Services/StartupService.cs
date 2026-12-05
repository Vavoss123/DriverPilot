using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using DriverPilot.Core;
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
        internal Hive Hive { get; init; }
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

        // File descriptions too vague to be useful as a name ("Update" for Discord, etc.)
        private static readonly HashSet<string> GenericNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "update", "updater", "launcher", "setup", "helper", "service", "agent", "tray", "app", "application", "bootstrapper",
        };

        public static List<StartupApp> List()
        {
            var apps = new List<StartupApp>();
            AddRunKey(apps, Hive.HKCU, @"Software\Microsoft\Windows\CurrentVersion\Run", Approved + "Run", "Just you", false);
            AddRunKey(apps, Hive.HKLM, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", Approved + "Run", "All users", true);
            if (Environment.Is64BitOperatingSystem)
                AddRunKey(apps, Hive.HKLM, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", Approved + "Run32", "All users", true);
            AddFolder(apps, UserContext.StartupFolder, Hive.HKCU, "Just you", false);
            AddFolder(apps, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), Hive.HKLM, "All users", true);
            return apps.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static void AddRunKey(List<StartupApp> apps, Hive hive, string path, string approvedPath, string scope, bool admin)
        {
            try
            {
                using var key = Reg.Open(hive, path);
                if (key == null) return;
                foreach (var name in key.GetValueNames())
                {
                    if (string.IsNullOrEmpty(name)) continue;
                    var cmd = key.GetValue(name)?.ToString() ?? "";
                    var exe = ExePath(cmd);
                    apps.Add(new StartupApp
                    {
                        Name = PickName(Describe(exe), name),
                        Command = cmd,
                        Publisher = Company(exe),
                        Scope = scope,
                        NeedsAdmin = admin,
                        Hive = hive,
                        ApprovedPath = approvedPath,
                        ValueName = name,
                        Enabled = IsEnabled(ReadApproved(hive, approvedPath, name)),
                    });
                }
            }
            catch (Exception ex) { Log.Error($"Reading startup entries from {path}", ex); }
        }

        private static void AddFolder(List<StartupApp> apps, string folder, Hive hive, string scope, bool admin)
        {
            try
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
                        Hive = hive,
                        ApprovedPath = Approved + "StartupFolder",
                        ValueName = fileName,
                        Enabled = IsEnabled(ReadApproved(hive, Approved + "StartupFolder", fileName)),
                    });
                }
            }
            catch (Exception ex) { Log.Error($"Reading startup folder {folder}", ex); }
        }

        private static byte[]? ReadApproved(Hive hive, string path, string name) =>
            Reg.Read(hive, path, name).Value as byte[];

        /// <summary>Task Manager's format: first byte even = enabled, odd = disabled. Missing = enabled.</summary>
        internal static bool IsEnabled(byte[]? data) => data == null || data.Length == 0 || (data[0] & 1) == 0;

        internal static byte[] ApprovedBytes(bool enabled, DateTime nowUtc)
        {
            var data = new byte[12];
            data[0] = enabled ? (byte)2 : (byte)3;
            if (!enabled) BitConverter.GetBytes(nowUtc.ToFileTimeUtc()).CopyTo(data, 4);
            return data;
        }

        public static void SetEnabled(StartupApp app, bool enabled)
        {
            Reg.Write(app.Hive, app.ApprovedPath, app.ValueName, ApprovedBytes(enabled, DateTime.UtcNow), RegistryValueKind.Binary);
            app.Enabled = enabled;
        }

        /// <summary>Pulls the program path out of a startup command line, or null if it can't be found on disk.</summary>
        internal static string? ExePath(string command)
        {
            command = Environment.ExpandEnvironmentVariables(command.Trim());
            if (command.Length == 0) return null;
            string path;
            if (command.StartsWith('"'))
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

        internal static string PickName(string? description, string valueName) =>
            string.IsNullOrWhiteSpace(description) || GenericNames.Contains(description.Trim()) ? valueName : description.Trim();

        private static string? ShortcutTarget(string lnk)
        {
            object? shell = null;
            try
            {
                shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!);
                dynamic link = ((dynamic)shell!).CreateShortcut(lnk);
                string target = link.TargetPath;
                Marshal.FinalReleaseComObject(link);
                return string.IsNullOrEmpty(target) ? null : target;
            }
            catch { return null; }
            finally
            {
                if (shell != null) Marshal.FinalReleaseComObject(shell);
            }
        }

        private static string? Describe(string? exe)
        {
            if (exe == null) return null;
            try { return FileVersionInfo.GetVersionInfo(exe).FileDescription; } catch { return null; }
        }

        private static string Company(string? exe)
        {
            if (exe == null || !File.Exists(exe)) return "";
            try { return FileVersionInfo.GetVersionInfo(exe).CompanyName?.Trim() ?? ""; } catch { return ""; }
        }
    }
}
