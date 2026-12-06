using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using DriverPilot.Services;
using Xunit;

namespace DriverPilot.Tests
{
    public class UpdateServiceTests
    {
        private const string Hash = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

        private static string ReleaseJson(string tag = "v2.3.0", bool draft = false, bool prerelease = false, bool digest = true) => $$"""
            {
              "tag_name": "{{tag}}",
              "html_url": "https://github.com/Vavoss123/DriverPilot/releases/tag/{{tag}}",
              "draft": {{(draft ? "true" : "false")}},
              "prerelease": {{(prerelease ? "true" : "false")}},
              "body": "## What's new\r\n- **Faster** scans\r\n- Fixes",
              "assets": [
                { "name": "DriverPilot.exe", "size": 1000, "browser_download_url": "https://example.test/x64.exe" {{(digest ? ", \"digest\": \"sha256:" + Hash.ToUpperInvariant() + "\"" : "")}} },
                { "name": "DriverPilot-arm64.exe", "size": 900, "browser_download_url": "https://example.test/arm64.exe" },
                { "name": "DriverPilot-x86.exe", "size": 800, "browser_download_url": "https://example.test/x86.exe" },
                { "name": "checksums.txt", "size": 300, "browser_download_url": "https://example.test/checksums.txt" }
              ]
            }
            """;

        [Theory]
        [InlineData("v2.3.0", "2.3.0")]
        [InlineData("2.3", "2.3.0")]
        [InlineData("V10.0.1", "10.0.1")]
        [InlineData("v2.3.0-beta.1", "2.3.0")]
        [InlineData("v2.3.0.7", "2.3.0")]
        public void ParseVersion(string tag, string expected)
        {
            Assert.Equal(Version.Parse(expected), UpdateService.ParseVersion(tag));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("latest")]
        public void ParseVersion_Rejects(string? tag)
        {
            Assert.Null(UpdateService.ParseVersion(tag));
        }

        [Theory]
        [InlineData(Architecture.X64, "DriverPilot.exe")]
        [InlineData(Architecture.Arm64, "DriverPilot-arm64.exe")]
        [InlineData(Architecture.X86, "DriverPilot-x86.exe")]
        public void PicksTheRightDownload(Architecture arch, string expected)
        {
            var r = UpdateService.ParseRelease(ReleaseJson(), arch)!;
            Assert.Equal(expected, r.AssetName);
            Assert.Contains(arch switch { Architecture.Arm64 => "arm64", Architecture.X86 => "x86", _ => "x64" }, r.AssetUrl);
            Assert.Equal("https://example.test/checksums.txt", r.ChecksumsUrl);
        }

        [Fact]
        public void ReadsTheRelease()
        {
            var r = UpdateService.ParseRelease(ReleaseJson(), Architecture.X64)!;
            Assert.Equal(new Version(2, 3, 0), r.Version);
            Assert.Equal("v2.3.0", r.Tag);
            Assert.Equal(1000, r.AssetSize);
            Assert.Equal(Hash, r.AssetDigest);
            Assert.EndsWith("/v2.3.0", r.PageUrl);
            Assert.Null(UpdateService.ParseRelease(ReleaseJson(digest: false), Architecture.X64)!.AssetDigest);
        }

        [Fact]
        public void IgnoresDraftsAndPreReleases()
        {
            Assert.Null(UpdateService.ParseRelease(ReleaseJson(draft: true), Architecture.X64));
            Assert.Null(UpdateService.ParseRelease(ReleaseJson(prerelease: true), Architecture.X64));
            Assert.Null(UpdateService.ParseRelease(ReleaseJson(tag: "nightly"), Architecture.X64));
        }

        [Fact]
        public void ComparesWithTheRunningVersion()
        {
            var c = UpdateService.Current;
            AppRelease At(Version v) => new(v, "v" + v, "", "", "DriverPilot.exe", null, 0, null, null);
            Assert.True(UpdateService.IsNewer(At(new Version(c.Major, c.Minor, c.Build + 1))));
            Assert.True(UpdateService.IsNewer(At(new Version(c.Major + 1, 0, 0))));
            Assert.False(UpdateService.IsNewer(At(c)));
            Assert.False(UpdateService.IsNewer(At(new Version(1, 0, 0))));
        }

        [Fact]
        public void ReadsChecksums()
        {
            var sums = UpdateService.ParseChecksums($"{Hash}  DriverPilot.exe\r\n{Hash.ToUpperInvariant()} *DriverPilot-x86.exe\n\nrubbish line\n");
            Assert.Equal(2, sums.Count);
            Assert.Equal(Hash, sums["DriverPilot.exe"]);
            Assert.Equal(Hash, sums["driverpilot-x86.exe"]);
        }

        [Fact]
        public async Task HashesFiles()
        {
            using var dir = new TestDir();
            var f = dir.File("abc.txt", "abc");
            Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", await UpdateService.Sha256Async(f));
        }

        [Fact]
        public void SummarizesNotes()
        {
            var text = UpdateService.SummarizeNotes("## What's new\r\n\r\n- **Faster** scans\n* `Fixes`\n");
            Assert.Equal("What's new\n•  Faster scans\n•  Fixes", text);

            var longText = UpdateService.SummarizeNotes(string.Join("\n", new string('a', 50), new string('b', 50), new string('c', 50)), maxLength: 120);
            Assert.EndsWith("\n…", longText);
            Assert.DoesNotContain("c", longText);
        }

        [Fact]
        public void Swap_PutsTheNewExeInPlace()
        {
            using var dir = new TestDir();
            var exe = dir.File("DriverPilot.exe", "old version");
            var download = dir.File("DriverPilot.exe.download", "new version");

            UpdateService.Swap(exe, download);

            Assert.Equal("new version", File.ReadAllText(exe));
            Assert.Equal("old version", File.ReadAllText(exe + ".old"));
            Assert.False(File.Exists(download));
        }

        [Fact]
        public void Swap_RollsBackIfTheDownloadIsMissing()
        {
            using var dir = new TestDir();
            var exe = dir.File("DriverPilot.exe", "old version");

            Assert.ThrowsAny<IOException>(() => UpdateService.Swap(exe, Path.Combine(dir.Path, "missing.download")));

            Assert.Equal("old version", File.ReadAllText(exe));
            Assert.False(File.Exists(exe + ".old"));
        }

        [Fact]
        public void Swap_WorksWhenAnOlderLeftoverIsStillLocked()
        {
            using var dir = new TestDir();
            var exe = dir.File("DriverPilot.exe", "v2");
            var stale = dir.File("DriverPilot.exe.old", "v1");
            var download = dir.File("DriverPilot.exe.download", "v3");

            using (new FileStream(stale, FileMode.Open, FileAccess.Read, FileShare.Read)) // like an exe that's still running
            {
                UpdateService.Swap(exe, download);
            }

            Assert.Equal("v3", File.ReadAllText(exe));
            Assert.Equal(2, Directory.GetFiles(dir.Path, "DriverPilot.exe*.old").Length);
        }

        [Fact]
        public void DeveloperBuildsDontUpdateThemselves()
        {
            // Tests run from a normal build folder with DriverPilot.dll next to the host.
            Assert.False(UpdateService.CanUpdateInPlace);
        }

        /// <summary>Asks the real GitHub API. Needs internet, so it's skipped in CI.</summary>
        [Fact, Trait("Category", "Online")]
        public async Task LatestRelease_CanBeRead()
        {
            var latest = await UpdateService.GetLatestAsync();
            if (latest == null) return; // nothing released yet
            Assert.NotNull(latest.AssetUrl);
            Assert.True(latest.AssetDigest != null || latest.ChecksumsUrl != null);
        }
    }
}
