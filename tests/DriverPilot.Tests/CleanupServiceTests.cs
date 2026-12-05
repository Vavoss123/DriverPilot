using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using DriverPilot.Core;
using DriverPilot.Services;
using Xunit;

namespace DriverPilot.Tests
{
    public class CleanupServiceTests
    {
        private static string Special(Environment.SpecialFolder f) => Environment.GetFolderPath(f);

        [Fact]
        public void Refuses_DriveRootsAndRelativePaths()
        {
            Assert.False(CleanupService.IsSafeToClean(@"C:\"));
            Assert.False(CleanupService.IsSafeToClean(@"C:"));
            Assert.False(CleanupService.IsSafeToClean(@"D:\"));
            Assert.False(CleanupService.IsSafeToClean(@"temp"));
            Assert.False(CleanupService.IsSafeToClean(@"..\temp"));
            Assert.False(CleanupService.IsSafeToClean(""));
            Assert.False(CleanupService.IsSafeToClean("   "));
        }

        [Fact]
        public void Refuses_ImportantFolders()
        {
            foreach (var f in new[]
            {
                Special(Environment.SpecialFolder.Windows),
                Environment.SystemDirectory,
                Special(Environment.SpecialFolder.ProgramFiles),
                Special(Environment.SpecialFolder.UserProfile),
                Special(Environment.SpecialFolder.MyDocuments),
                Special(Environment.SpecialFolder.Desktop),
                Special(Environment.SpecialFolder.LocalApplicationData),
                Special(Environment.SpecialFolder.ApplicationData),
                Path.GetDirectoryName(Special(Environment.SpecialFolder.UserProfile))!, // C:\Users
            })
            {
                Assert.False(CleanupService.IsSafeToClean(f), f);
                Assert.False(CleanupService.IsSafeToClean(f + "\\"), f + "\\");
            }
        }

        [Fact]
        public void Refuses_FoldersThatContainImportantOnes()
        {
            // e.g. TEMP accidentally set to C:\Users\name\AppData
            var appData = Path.GetDirectoryName(Special(Environment.SpecialFolder.LocalApplicationData))!;
            Assert.False(CleanupService.IsSafeToClean(appData));
        }

        [Fact]
        public void Allows_RealTempFolders()
        {
            Assert.True(CleanupService.IsSafeToClean(Path.GetTempPath(), mustLookLikeTemp: true));
            Assert.True(CleanupService.IsSafeToClean(UserContext.TempDir, mustLookLikeTemp: true));
            Assert.True(CleanupService.IsSafeToClean(Path.Combine(Special(Environment.SpecialFolder.Windows), "Temp"), mustLookLikeTemp: true));
        }

        [Fact]
        public void TempCategoriesNeedATempLookingPath()
        {
            using var dir = new TestDir();
            var notTemp = Path.Combine(Special(Environment.SpecialFolder.LocalApplicationData), "SomeApp", "Data");
            Assert.False(CleanupService.IsSafeToClean(notTemp, mustLookLikeTemp: true));
            Assert.True(CleanupService.IsSafeToClean(notTemp, mustLookLikeTemp: false));
        }

        [Fact]
        public void CleanDir_DeletesOnlyOldFiles_AndKeepsTheFolder()
        {
            using var dir = new TestDir();
            var old1 = dir.File("old.tmp", "aaaa", DateTime.Now.AddDays(-3));
            var old2 = dir.File(@"sub\deeper\old.log", "bbbbbb", DateTime.Now.AddDays(-3));
            var fresh = dir.File("fresh.tmp", "cc");

            long freed = CleanupService.CleanDir(dir.Path, TimeSpan.FromDays(1));

            Assert.Equal(10, freed);
            Assert.False(File.Exists(old1));
            Assert.False(File.Exists(old2));
            Assert.True(File.Exists(fresh));
            Assert.False(Directory.Exists(Path.Combine(dir.Path, "sub")), "empty subfolders should be removed");
            Assert.True(Directory.Exists(dir.Path));
        }

        [Fact]
        public void CleanDir_SkipsFilesInUse()
        {
            using var dir = new TestDir();
            var locked = dir.File("locked.tmp", "data", DateTime.Now.AddDays(-3));
            using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Assert.Equal(0, CleanupService.CleanDir(dir.Path, TimeSpan.Zero));
            }
            Assert.True(File.Exists(locked));
        }

        [Fact]
        public void CleanDir_DoesNotFollowJunctions()
        {
            using var dir = new TestDir();
            using var outside = new TestDir();
            var precious = outside.File("precious.txt", "keep me", DateTime.Now.AddDays(-30));

            var link = Path.Combine(dir.Path, "link");
            var mk = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{outside.Path}\"")
            {
                CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true,
            })!;
            mk.WaitForExit();
            Assert.True(Directory.Exists(link), "couldn't create a junction for the test");

            CleanupService.CleanDir(dir.Path, TimeSpan.Zero);

            Assert.True(File.Exists(precious));
            Directory.Delete(link); // removes the junction only
        }

        [Fact]
        public void RecycleBinSize_Works()
        {
            Assert.True(CleanupService.RecycleBinSize() >= 0);
        }

        [Fact]
        public void Categories_ScanWithoutThrowing()
        {
            var cats = CleanupService.Categories();
            Assert.NotEmpty(cats);
            Assert.Equal(cats.Count, cats.Select(c => c.Name).Distinct().Count());
            foreach (var c in cats) Assert.True(c.Scan() >= 0, c.Name);
            Assert.False(cats.Single(c => c.Name == "Recycle Bin").Selected); // never ticked by default
        }
    }
}
