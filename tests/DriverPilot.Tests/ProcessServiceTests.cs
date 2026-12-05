using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using DriverPilot.Services;
using Xunit;

namespace DriverPilot.Tests
{
    public class ProcessServiceTests
    {
        [Theory]
        [InlineData("csrss")]
        [InlineData("lsass")]
        [InlineData("explorer")]
        [InlineData("dwm")]
        [InlineData("svchost")]
        [InlineData("MsMpEng")]
        [InlineData("DriverPilot")]
        public void SystemProcesses_AreProtected(string name)
        {
            Assert.True(ProcessService.IsProtected(name));
        }

        [Fact]
        public void BrowsersAreOnlySuggestedWithoutWindows()
        {
            Assert.True(ProcessService.IsSuggested("msedge", hasWindow: false));
            Assert.False(ProcessService.IsSuggested("msedge", hasWindow: true));
            Assert.True(ProcessService.IsSuggested("Spotify", hasWindow: true));
            Assert.False(ProcessService.IsSuggested("notepad", hasWindow: false));
        }

        [Fact]
        public void Snapshot_ListsNothingProtected()
        {
            var list = ProcessService.Snapshot();
            Assert.NotEmpty(list);
            Assert.DoesNotContain(list, p => ProcessService.IsProtected(p.ProcessName));
            Assert.All(list, p => Assert.True(p.Count > 0 && p.MemoryMb >= 0 && p.Cpu >= 0));
        }

        [Fact]
        public void End_ClosesABackgroundProcess()
        {
            using var dir = new TestDir();
            var name = "dptest" + Guid.NewGuid().ToString("N")[..8];
            var exe = Path.Combine(dir.Path, name + ".exe");
            File.Copy(Path.Combine(Environment.SystemDirectory, "ping.exe"), exe);

            using var p = Process.Start(new ProcessStartInfo(exe, "-n 120 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false })!;
            Assert.False(p.HasExited);

            var (ended, failed) = ProcessService.End(new[] { name });

            Assert.Equal(1, ended);
            Assert.Equal(0, failed);
            Assert.True(p.WaitForExit(3000));
        }

        [Fact]
        public void End_ToleratesProcessesThatAreAlreadyGone()
        {
            Assert.Equal((0, 0), ProcessService.End(new[] { "no-such-process-" + Guid.NewGuid().ToString("N") }));
        }
    }
}
