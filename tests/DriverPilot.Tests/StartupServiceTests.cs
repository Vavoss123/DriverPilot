using System;
using System.IO;
using System.Linq;
using DriverPilot.Services;
using Xunit;

namespace DriverPilot.Tests
{
    public class StartupServiceTests
    {
        private static readonly string Notepad = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "notepad.exe");

        [Fact]
        public void ExePath_Quoted()
        {
            Assert.Equal(Notepad, StartupService.ExePath($"\"{Notepad}\" --background"), ignoreCase: true);
        }

        [Fact]
        public void ExePath_Unquoted()
        {
            Assert.Equal(Notepad, StartupService.ExePath($"{Notepad} /min"), ignoreCase: true);
        }

        [Fact]
        public void ExePath_EnvironmentVariables()
        {
            Assert.Equal(Notepad, StartupService.ExePath(@"%windir%\notepad.exe"), ignoreCase: true);
        }

        [Fact]
        public void ExePath_UnquotedWithSpaces()
        {
            using var dir = new TestDir();
            var exe = dir.File(@"My App\run me.exe");
            Assert.Equal(exe, StartupService.ExePath($"{exe} --tray"), ignoreCase: true);
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData(@"C:\does\not\exist.exe")]
        public void ExePath_MissingFile(string command)
        {
            Assert.Null(StartupService.ExePath(command));
        }

        [Fact]
        public void Enabled_WhenNoApprovalData()
        {
            Assert.True(StartupService.IsEnabled(null));
            Assert.True(StartupService.IsEnabled(Array.Empty<byte>()));
        }

        [Theory]
        [InlineData(2, true)]
        [InlineData(6, true)]
        [InlineData(3, false)]
        [InlineData(7, false)]
        public void Enabled_FollowsFirstByte(byte first, bool enabled)
        {
            var data = new byte[12];
            data[0] = first;
            Assert.Equal(enabled, StartupService.IsEnabled(data));
        }

        [Fact]
        public void ApprovedBytes_RoundTrip()
        {
            var now = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);

            var on = StartupService.ApprovedBytes(true, now);
            Assert.Equal(12, on.Length);
            Assert.True(StartupService.IsEnabled(on));
            Assert.True(on.Skip(4).All(b => b == 0));

            var off = StartupService.ApprovedBytes(false, now);
            Assert.Equal(12, off.Length);
            Assert.False(StartupService.IsEnabled(off));
            Assert.Equal(now.ToFileTimeUtc(), BitConverter.ToInt64(off, 4)); // Task Manager shows this as "disabled on"
        }

        [Theory]
        [InlineData("Spotify", "Spotify.exe", "Spotify")]
        [InlineData("Update", "Discord", "Discord")]
        [InlineData("  updater ", "Steam", "Steam")]
        [InlineData(null, "OneDrive", "OneDrive")]
        [InlineData("", "OneDrive", "OneDrive")]
        public void PickName_SkipsGenericDescriptions(string? description, string valueName, string expected)
        {
            Assert.Equal(expected, StartupService.PickName(description, valueName));
        }

        [Fact]
        public void List_DoesNotThrow()
        {
            var apps = StartupService.List();
            Assert.All(apps, a => Assert.False(string.IsNullOrWhiteSpace(a.Name)));
        }
    }
}
