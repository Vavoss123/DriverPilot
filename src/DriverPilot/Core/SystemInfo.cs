using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Principal;

namespace DriverPilot.Core
{
    public static class WindowsVersion
    {
        public static int Build { get; } = Environment.OSVersion.Version.Build;
        public static bool IsWindows11 => Build >= 22000;
    }

    public static class Elevation
    {
        public static bool IsAdmin { get; } = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

        /// <summary>Starts an elevated copy that opens on <paramref name="page"/>. Returns false if the user said no.</summary>
        public static bool RestartElevated(string page)
        {
            try
            {
                var sid = UserContext.TargetSid ?? UserContext.CurrentSid;
                Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"--elevated --page {page} --as-user {sid}")
                {
                    UseShellExecute = true,
                    Verb = "runas",
                });
                return true;
            }
            catch (System.ComponentModel.Win32Exception) { return false; } // UAC prompt cancelled
        }
    }

    public static class ProcessRunner
    {
        public record Result(int ExitCode, string Output, string Error);

        /// <summary>Full path to a tool in System32, also from a 32-bit build on 64-bit Windows.</summary>
        public static string SystemTool(string exe)
        {
            var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var dir = Environment.Is64BitOperatingSystem && !Environment.Is64BitProcess
                ? Path.Combine(windows, "Sysnative")
                : Environment.SystemDirectory;
            return Path.Combine(dir, exe);
        }

        public static Result Run(string exe, string args, int timeoutMs = 60_000)
        {
            using var p = Process.Start(new ProcessStartInfo(exe, args)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            })!;
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs))
            {
                try { p.Kill(); } catch { }
                throw new TimeoutException($"{Path.GetFileName(exe)} didn't finish in time.");
            }
            return new Result(p.ExitCode, stdout.Result, stderr.Result);
        }

        /// <summary>Runs a tool and throws with its own error message if it fails.</summary>
        public static string RunChecked(string exe, string args)
        {
            var r = Run(exe, args);
            if (r.ExitCode != 0)
            {
                var message = FirstLine(r.Error) ?? FirstLine(r.Output) ?? $"{Path.GetFileName(exe)} failed (code {r.ExitCode}).";
                throw new InvalidOperationException(message);
            }
            return r.Output;
        }

        private static string? FirstLine(string text) =>
            text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);
    }

    public static class Log
    {
        private static readonly object Gate = new();

        public static string FilePath => Path.Combine(UserContext.DataDir, "error.log");

        public static void Error(string context, Exception ex)
        {
            try
            {
                lock (Gate)
                {
                    Directory.CreateDirectory(UserContext.DataDir);
                    var info = new FileInfo(FilePath);
                    if (info.Exists && info.Length > 512 * 1024) info.Delete();
                    File.AppendAllText(FilePath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {context}{Environment.NewLine}{ex}{Environment.NewLine}{Environment.NewLine}");
                }
            }
            catch { /* logging must never take the app down */ }
        }
    }
}
