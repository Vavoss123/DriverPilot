using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace DriverPilot.Services
{
    public class JunkCategory
    {
        public bool Selected { get; set; }
        public string Name { get; init; } = "";
        public string Description { get; init; } = "";
        public bool NeedsAdmin { get; init; }
        public long Bytes { get; set; } = -1;
        public string SizeText => Bytes < 0 ? "–" : SystemStats.FormatBytes(Bytes);
        internal Func<long> Scan { get; init; } = () => 0;
        internal Func<long> Clean { get; init; } = () => 0;
    }

    /// <summary>Finds and removes temporary files and caches that Windows and apps rebuild on their own.</summary>
    public static class CleanupService
    {
        private static readonly string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        private static readonly string Windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        private static readonly string ProgramData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

        public static List<JunkCategory> Categories()
        {
            var userTemp = new[] { Path.GetTempPath() };
            var winTemp = new[] { Path.Combine(Windows, "Temp") };
            var dx = new[] { Path.Combine(Local, "D3DSCache") };
            var gpu = new[]
            {
                Path.Combine(Local, "AMD", "DxCache"), Path.Combine(Local, "AMD", "DxcCache"), Path.Combine(Local, "AMD", "VkCache"),
                Path.Combine(Local, "NVIDIA", "DXCache"), Path.Combine(Local, "NVIDIA", "GLCache"), Path.Combine(Local, "Intel", "ShaderCache"),
            };
            var wer = new[]
            {
                Path.Combine(ProgramData, "Microsoft", "Windows", "WER", "ReportArchive"),
                Path.Combine(ProgramData, "Microsoft", "Windows", "WER", "ReportQueue"),
                Path.Combine(Local, "CrashDumps"),
            };
            var thumbs = Path.Combine(Local, "Microsoft", "Windows", "Explorer");

            return new List<JunkCategory>
            {
                Folders("Your temporary files", "Leftovers from installers and apps. Files used in the last hour are skipped.", userTemp, true, false, TimeSpan.FromHours(1)),
                Folders("Windows temporary files", "System temp folder.", winTemp, true, true, TimeSpan.FromHours(1)),
                Folders("Crash reports", "Error reports and crash dumps that were already sent or aren't needed.", wer, true, false, TimeSpan.Zero),
                new JunkCategory
                {
                    Name = "Thumbnail cache", Description = "Picture previews in File Explorer. Rebuilt as you browse.", Selected = true,
                    Scan = () => SafeFiles(thumbs, "thumbcache_*.db").Sum(f => f.Length),
                    Clean = () => SafeFiles(thumbs, "thumbcache_*.db").Sum(TryDelete),
                },
                Folders("DirectX shader cache", "Rebuilt automatically. Games may stutter briefly the first time you play.", dx, false, false, TimeSpan.Zero),
                Folders("GPU driver shader cache", "AMD/NVIDIA/Intel shader caches. Clean these after a driver update or if games stutter.", gpu, false, false, TimeSpan.Zero),
                new JunkCategory
                {
                    Name = "Recycle Bin", Description = "Permanently deletes everything in the Recycle Bin.", Selected = false,
                    Scan = RecycleBinSize,
                    Clean = () => { long size = RecycleBinSize(); SHEmptyRecycleBin(IntPtr.Zero, null, 0x7); return size; },
                },
            };
        }

        private static JunkCategory Folders(string name, string desc, string[] dirs, bool selected, bool admin, TimeSpan minAge) => new()
        {
            Name = name, Description = desc, Selected = selected, NeedsAdmin = admin,
            Scan = () => dirs.Sum(d => SafeFiles(d, "*", true).Where(f => Old(f, minAge)).Sum(f => f.Length)),
            Clean = () => dirs.Sum(d => CleanDir(d, minAge)),
        };

        private static bool Old(FileInfo f, TimeSpan minAge)
        {
            try { return DateTime.Now - f.LastWriteTime >= minAge; } catch { return false; }
        }

        private static IEnumerable<FileInfo> SafeFiles(string dir, string pattern, bool recurse = false)
        {
            if (!Directory.Exists(dir)) return Enumerable.Empty<FileInfo>();
            try
            {
                return new DirectoryInfo(dir).EnumerateFiles(pattern, new EnumerationOptions
                {
                    RecurseSubdirectories = recurse,
                    IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.ReparsePoint,
                }).ToList();
            }
            catch { return Enumerable.Empty<FileInfo>(); }
        }

        private static long TryDelete(FileInfo f)
        {
            try
            {
                long len = f.Length;
                if (f.IsReadOnly) f.IsReadOnly = false;
                f.Delete();
                return len;
            }
            catch { return 0; } // in use, skip it
        }

        private static long CleanDir(string dir, TimeSpan minAge)
        {
            long freed = SafeFiles(dir, "*", true).Where(f => Old(f, minAge)).Sum(TryDelete);
            if (Directory.Exists(dir))
            {
                try
                {
                    // Remove now-empty subfolders, deepest first. The folder itself is kept.
                    foreach (var sub in Directory.EnumerateDirectories(dir, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint })
                                                 .OrderByDescending(s => s.Length))
                    {
                        try { if (!Directory.EnumerateFileSystemEntries(sub).Any()) Directory.Delete(sub); } catch { }
                    }
                }
                catch { }
            }
            return freed;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ShQueryRbInfo { public int Size; public long Bytes; public long Items; }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHQueryRecycleBin(string? rootPath, ref ShQueryRbInfo info);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? rootPath, uint flags);

        private static long RecycleBinSize()
        {
            var info = new ShQueryRbInfo { Size = Marshal.SizeOf<ShQueryRbInfo>() };
            return SHQueryRecycleBin(null, ref info) == 0 ? info.Bytes : 0;
        }
    }
}
