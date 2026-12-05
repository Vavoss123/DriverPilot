using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using DriverPilot.Core;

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
        private static readonly EnumerationOptions Recursive = new()
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint, // never follow junctions/symlinks out of the folder
        };

        public static List<JunkCategory> Categories()
        {
            string local = UserContext.LocalAppData;
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            string thumbs = Path.Combine(local, "Microsoft", "Windows", "Explorer");

            return new List<JunkCategory>
            {
                Folders("Your temporary files", "Leftovers from installers and apps. Files used in the last hour are skipped.",
                    new[] { UserContext.TempDir }, selected: true, admin: false, TimeSpan.FromHours(1), mustLookLikeTemp: true),
                Folders("Windows temporary files", "System temp folder.",
                    new[] { Path.Combine(windows, "Temp") }, selected: true, admin: true, TimeSpan.FromHours(1), mustLookLikeTemp: true),
                Folders("Crash reports", "Error reports and crash dumps that were already sent or aren't needed.",
                    new[]
                    {
                        Path.Combine(programData, "Microsoft", "Windows", "WER", "ReportArchive"),
                        Path.Combine(programData, "Microsoft", "Windows", "WER", "ReportQueue"),
                        Path.Combine(local, "CrashDumps"),
                    }, selected: true, admin: false, TimeSpan.Zero),
                new JunkCategory
                {
                    Name = "Thumbnail cache", Description = "Picture previews in File Explorer. Rebuilt as you browse.", Selected = true,
                    Scan = () => Files(thumbs, "thumbcache_*.db", recurse: false).Sum(f => f.Length),
                    Clean = () => Files(thumbs, "thumbcache_*.db", recurse: false).Sum(TryDelete),
                },
                Folders("DirectX shader cache", "Rebuilt automatically. Games may stutter briefly the first time you play.",
                    new[] { Path.Combine(local, "D3DSCache") }, selected: false, admin: false, TimeSpan.Zero),
                Folders("GPU driver shader cache", "AMD/NVIDIA/Intel shader caches. Clean these after a driver update or if games stutter.",
                    new[]
                    {
                        Path.Combine(local, "AMD", "DxCache"), Path.Combine(local, "AMD", "DxcCache"), Path.Combine(local, "AMD", "VkCache"),
                        Path.Combine(local, "NVIDIA", "DXCache"), Path.Combine(local, "NVIDIA", "GLCache"), Path.Combine(local, "Intel", "ShaderCache"),
                    }, selected: false, admin: false, TimeSpan.Zero),
                new JunkCategory
                {
                    Name = "Recycle Bin", Description = "Permanently deletes everything in the Recycle Bin.", Selected = false,
                    Scan = RecycleBinSize,
                    Clean = () => { long size = RecycleBinSize(); SHEmptyRecycleBin(IntPtr.Zero, null, 0x7); return size; },
                },
            };
        }

        private static JunkCategory Folders(string name, string desc, string[] dirs, bool selected, bool admin, TimeSpan minAge, bool mustLookLikeTemp = false)
        {
            var safe = dirs.Where(d => IsSafeToClean(d, mustLookLikeTemp)).ToArray();
            return new JunkCategory
            {
                Name = name, Description = desc, Selected = selected, NeedsAdmin = admin,
                Scan = () => safe.Sum(d => Files(d, "*", recurse: true).Where(f => IsOldEnough(f, minAge)).Sum(f => f.Length)),
                Clean = () => safe.Sum(d => CleanDir(d, minAge)),
            };
        }

        /// <summary>
        /// Guard against a misconfigured PC (e.g. TEMP pointing at C:\ or the user folder):
        /// refuse drive roots and anything that is, or contains, an important folder.
        /// </summary>
        internal static bool IsSafeToClean(string dir, bool mustLookLikeTemp = false)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Path.IsPathFullyQualified(dir)) return false;
            string full;
            try { full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir)); } catch { return false; }

            var root = Path.GetPathRoot(full);
            if (root == null || full.Length <= Path.TrimEndingDirectorySeparator(root).Length) return false;

            var important = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                Environment.SystemDirectory,
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                UserContext.ProfileDir, UserContext.RoamingAppData, UserContext.LocalAppData,
                Path.GetDirectoryName(UserContext.ProfileDir) ?? "", // C:\Users
            };
            foreach (var f in important.Where(f => !string.IsNullOrEmpty(f)))
            {
                var imp = Path.TrimEndingDirectorySeparator(f);
                if (full.Equals(imp, StringComparison.OrdinalIgnoreCase)) return false;
                if ((imp + "\\").StartsWith(full + "\\", StringComparison.OrdinalIgnoreCase)) return false; // full contains it
            }

            if (mustLookLikeTemp)
            {
                var segments = full.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
                if (!segments.Any(s => s.Contains("temp", StringComparison.OrdinalIgnoreCase) || s.Contains("tmp", StringComparison.OrdinalIgnoreCase)))
                    return false;
            }
            return true;
        }

        private static bool IsOldEnough(FileInfo f, TimeSpan minAge)
        {
            if (minAge <= TimeSpan.Zero) return true;
            try { return DateTime.Now - f.LastWriteTime >= minAge; } catch { return false; }
        }

        private static List<FileInfo> Files(string dir, string pattern, bool recurse)
        {
            if (!Directory.Exists(dir)) return new();
            try
            {
                return new DirectoryInfo(dir).EnumerateFiles(pattern, recurse ? Recursive : new EnumerationOptions { IgnoreInaccessible = true }).ToList();
            }
            catch { return new(); }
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

        /// <summary>Deletes files older than <paramref name="minAge"/> and then any empty subfolders. The folder itself stays.</summary>
        internal static long CleanDir(string dir, TimeSpan minAge)
        {
            if (!IsSafeToClean(dir)) return 0;
            long freed = Files(dir, "*", recurse: true).Where(f => IsOldEnough(f, minAge)).Sum(TryDelete);
            try
            {
                foreach (var sub in Directory.EnumerateDirectories(dir, "*", Recursive).OrderByDescending(s => s.Length))
                {
                    try { if (!Directory.EnumerateFileSystemEntries(sub).Any()) Directory.Delete(sub); } catch { }
                }
            }
            catch { }
            return freed;
        }

        // SHQUERYRBINFO is packed differently on 32-bit and 64-bit Windows.
        [StructLayout(LayoutKind.Sequential)]
        private struct RbInfo64 { public int Size; public long Bytes; public long Items; }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct RbInfo32 { public int Size; public long Bytes; public long Items; }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHQueryRecycleBinW")]
        private static extern int QueryRecycleBin64(string? rootPath, ref RbInfo64 info);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHQueryRecycleBinW")]
        private static extern int QueryRecycleBin32(string? rootPath, ref RbInfo32 info);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHEmptyRecycleBinW")]
        private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? rootPath, uint flags);

        internal static long RecycleBinSize()
        {
            if (Environment.Is64BitProcess)
            {
                var info = new RbInfo64 { Size = Marshal.SizeOf<RbInfo64>() };
                return QueryRecycleBin64(null, ref info) == 0 ? info.Bytes : 0;
            }
            var info32 = new RbInfo32 { Size = Marshal.SizeOf<RbInfo32>() };
            return QueryRecycleBin32(null, ref info32) == 0 ? info32.Bytes : 0;
        }
    }
}
