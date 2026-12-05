using System;
using System.IO;
using System.Linq;
using DriverPilot.Core;
using DriverPilot.Services;
using Microsoft.Win32;
using Xunit;

namespace DriverPilot.Tests
{
    public class HardwareServiceTests
    {
        [Fact]
        public void ReadsTheBasics()
        {
            var hw = HardwareService.GetHardware();
            Assert.Contains(hw, h => h.Category == "Processor" && h.Name.Length > 0);
            Assert.Contains(hw, h => h.Category == "Memory" && h.Name.Length > 0);
            Assert.Contains(hw, h => h.Category == "Storage");
            Assert.All(hw, h => Assert.False(string.IsNullOrWhiteSpace(h.Name), h.Category));
            HardwareService.GetVendorLinks(hw); // must not throw
        }

        [Fact]
        public void ReadsInstalledDrivers()
        {
            var drivers = HardwareService.GetInstalledDrivers();
            Assert.NotEmpty(drivers);
            Assert.All(drivers, d => Assert.False(string.IsNullOrWhiteSpace(d.Device)));
        }

        [Theory]
        [InlineData("17", "0", "NVMe SSD")]
        [InlineData("17", "4", "NVMe SSD")]
        [InlineData("11", "4", "SATA SSD")]
        [InlineData("11", "3", "SATA HDD")]
        [InlineData("7", "0", "USB")]
        [InlineData("", "", "Disk")]
        [InlineData("99", "99", "Disk")]
        public void DiskKind(string bus, string media, string expected)
        {
            Assert.Equal(expected, HardwareService.DiskKind(bus, media));
        }

        [Fact]
        public void Merge_CombinesDuplicates()
        {
            var merged = HardwareService.Merge(new[]
            {
                new HardwareItem("Audio", "USB Audio Device", ""),
                new HardwareItem("Audio", "USB Audio Device", ""),
                new HardwareItem("Audio", "Realtek Audio", "Realtek"),
            });
            Assert.Equal(2, merged.Count);
            Assert.Equal("×2", merged.Single(m => m.Name == "USB Audio Device").Details);
        }
    }

    public class SystemStatsTests
    {
        [Fact]
        public void Readings_AreSane()
        {
            SystemStats.CpuPercent();
            Assert.InRange(SystemStats.CpuPercent(), 0, 100);

            var (used, total, pct) = SystemStats.Memory();
            Assert.True(total > 0);
            Assert.InRange(used, 0, total);
            Assert.InRange(pct, 0, 100);

            var (free, size) = SystemStats.SystemDrive();
            Assert.True(size > 0);
            Assert.InRange(free, 0, size);

            Assert.True(SystemStats.Uptime > TimeSpan.Zero);
        }

        [Theory]
        [InlineData(0, "0 B")]
        [InlineData(1023, "1023 B")]
        [InlineData(1024, "1 KB")]
        [InlineData(1536, "1.5 KB")]
        [InlineData(5L * 1024 * 1024 * 1024, "5 GB")]
        public void FormatBytes(long bytes, string expected)
        {
            var old = System.Globalization.CultureInfo.CurrentCulture;
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
            try { Assert.Equal(expected, SystemStats.FormatBytes(bytes)); }
            finally { System.Globalization.CultureInfo.CurrentCulture = old; }
        }
    }

    public class RegTests
    {
        [Theory]
        [InlineData(RegistryValueKind.DWord, 42)]
        [InlineData(RegistryValueKind.QWord, 1L << 40)]
        [InlineData(RegistryValueKind.String, "hello world")]
        [InlineData(RegistryValueKind.ExpandString, "%windir%\\system32")]
        public void TextRoundTrip(RegistryValueKind kind, object value)
        {
            Assert.Equal(value, Reg.FromText(Reg.ToText(value), kind));
        }

        [Fact]
        public void BinaryAndMultiStringRoundTrip()
        {
            var bin = new byte[] { 0, 1, 2, 254, 255 };
            Assert.Equal(bin, (byte[])Reg.FromText(Reg.ToText(bin), RegistryValueKind.Binary));
            var multi = new[] { "a", "b c", "" };
            Assert.Equal(multi, (string[])Reg.FromText(Reg.ToText(multi), RegistryValueKind.MultiString));
        }

        [Fact]
        public void ReadsThe64BitRegistry()
        {
            // ProgramFilesDir under the 64-bit view is "Program Files", even from a 32-bit build.
            if (!Environment.Is64BitOperatingSystem) return;
            var (exists, value, _) = Reg.Read(Hive.HKLM, @"SOFTWARE\Microsoft\Windows\CurrentVersion", "ProgramFilesDir");
            Assert.True(exists);
            Assert.DoesNotContain("(x86)", (string)value!);
        }
    }

    [Collection("DataDir")]
    public class AppSettingsTests
    {
        [Fact]
        public void SaveAndLoad()
        {
            using var data = new IsolatedDataDir();
            var s = new AppSettings { Theme = "Light", CheckIntervalHours = 12, Notify = false, LastCheck = new DateTime(2026, 3, 4, 5, 6, 7) };
            s.KnownUpdateIds.Add("abc");
            s.Save();

            var loaded = AppSettings.Load();
            Assert.Equal("Light", loaded.Theme);
            Assert.Equal(12, loaded.CheckIntervalHours);
            Assert.False(loaded.Notify);
            Assert.Equal(s.LastCheck, loaded.LastCheck);
            Assert.Equal(new[] { "abc" }, loaded.KnownUpdateIds);
            Assert.False(File.Exists(Path.Combine(data.Path, "settings.json.tmp")));
        }

        [Fact]
        public void BadFile_FallsBackToDefaults()
        {
            using var data = new IsolatedDataDir();
            File.WriteAllText(Path.Combine(data.Path, "settings.json"), "not json at all");
            var s = AppSettings.Load();
            Assert.Equal(6, s.CheckIntervalHours);
            Assert.True(s.MinimizeToTray);
        }

        [Fact]
        public void StartupEntry_OnlyRepairedWhenTheOldExeIsGone()
        {
            var notepad = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "notepad.exe");
            const string wanted = "\"D:\\New\\DriverPilot.exe\" --minimized";
            Assert.False(AppSettings.NeedsRepair(wanted, wanted));
            Assert.False(AppSettings.NeedsRepair($"\"{notepad}\" --minimized", wanted)); // other copy still there: leave it
            Assert.True(AppSettings.NeedsRepair("\"C:\\Gone\\DriverPilot.exe\" --minimized", wanted));
            Assert.True(AppSettings.NeedsRepair("", wanted));
        }

        [Fact]
        public void SillyInterval_IsReset()
        {
            using var data = new IsolatedDataDir();
            File.WriteAllText(Path.Combine(data.Path, "settings.json"), "{\"CheckIntervalHours\": 0}");
            Assert.Equal(6, AppSettings.Load().CheckIntervalHours);
        }
    }

    public class UserContextTests
    {
        [Fact]
        public void NormalLaunch_ActsForTheCurrentUser()
        {
            UserContext.ActAs(null);
            Assert.Null(UserContext.TargetSid);
            Assert.True(Directory.Exists(UserContext.ProfileDir));
            Assert.True(Directory.Exists(UserContext.LocalAppData));
            Assert.StartsWith(UserContext.RoamingAppData, UserContext.DataDir);
        }

        [Fact]
        public void OwnSid_IsTreatedAsNormal()
        {
            UserContext.ActAs(UserContext.CurrentSid);
            Assert.Null(UserContext.TargetSid);
        }
    }

    public class DriverUpdateTests
    {
        /// <summary>Talks to Windows Update, so it's slow and needs internet. Skipped in CI.</summary>
        [Fact, Trait("Category", "Online")]
        public void Search_ReturnsWithoutError()
        {
            var updates = DriverUpdateService.Search();
            Assert.All(updates, u => Assert.False(string.IsNullOrWhiteSpace(u.Title)));
        }
    }
}
