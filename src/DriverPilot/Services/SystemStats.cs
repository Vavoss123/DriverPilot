using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;

namespace DriverPilot.Services
{
    /// <summary>Live CPU / memory / disk numbers for the dashboard.</summary>
    public static class SystemStats
    {
        [DllImport("kernel32.dll")]
        private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

        [StructLayout(LayoutKind.Sequential)]
        private class MemoryStatusEx
        {
            public uint Length = (uint)Marshal.SizeOf<MemoryStatusEx>();
            public uint MemoryLoad;
            public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GlobalMemoryStatusEx([In, Out] MemoryStatusEx status);

        private static long _idle, _kernel, _user;

        /// <summary>CPU usage since the previous call, 0-100. The first call returns 0.</summary>
        public static double CpuPercent()
        {
            if (!GetSystemTimes(out var idle, out var kernel, out var user)) return 0;
            long dIdle = idle - _idle, dKernel = kernel - _kernel, dUser = user - _user;
            bool first = _kernel == 0;
            _idle = idle; _kernel = kernel; _user = user;
            long total = dKernel + dUser; // kernel time includes idle time
            if (first || total <= 0) return 0;
            return Math.Clamp((total - dIdle) * 100.0 / total, 0, 100);
        }

        public static (double UsedGb, double TotalGb, int Percent) Memory()
        {
            var m = new MemoryStatusEx();
            if (!GlobalMemoryStatusEx(m)) return (0, 0, 0);
            double total = m.TotalPhys / 1073741824.0, avail = m.AvailPhys / 1073741824.0;
            return (total - avail, total, (int)m.MemoryLoad);
        }

        public static (double FreeGb, double TotalGb) SystemDrive()
        {
            try
            {
                var d = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!);
                return (d.AvailableFreeSpace / 1073741824.0, d.TotalSize / 1073741824.0);
            }
            catch { return (0, 0); }
        }

        public static TimeSpan Uptime => TimeSpan.FromMilliseconds(Environment.TickCount64);

        public static string FormatBytes(double bytes)
        {
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            int i = 0;
            while (bytes >= 1024 && i < units.Length - 1) { bytes /= 1024; i++; }
            return bytes.ToString("0.#", CultureInfo.CurrentCulture) + " " + units[i];
        }
    }
}
