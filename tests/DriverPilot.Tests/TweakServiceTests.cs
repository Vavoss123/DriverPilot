using System;
using System.IO;
using System.Linq;
using DriverPilot.Core;
using DriverPilot.Services;
using Microsoft.Win32;
using Xunit;
using RegSet = DriverPilot.Services.TweakService.RegSet;

namespace DriverPilot.Tests
{
    /// <summary>
    /// Runs the real tweak engine against a scratch key under HKCU\Software\DriverPilotTests,
    /// with backups going to a temp folder, so nothing on the PC is changed.
    /// </summary>
    [Collection("DataDir")]
    public class TweakServiceTests : IDisposable
    {
        private readonly IsolatedDataDir _data = new();
        private readonly string _key = @"Software\DriverPilotTests\" + Guid.NewGuid().ToString("N");

        public void Dispose()
        {
            Reg.DeleteTree(Hive.HKCU, _key);
            using (var parent = Reg.Open(Hive.HKCU, @"Software\DriverPilotTests"))
                if (parent != null && parent.SubKeyCount == 0 && parent.ValueCount == 0) Reg.DeleteTree(Hive.HKCU, @"Software\DriverPilotTests");
            _data.Dispose();
        }

        private Tweak Make(params RegSet[] sets) =>
            TweakService.Reg("test", "Test", "Test tweak", "", false, sets.Cast<RegSet?>().ToArray())!;

        private RegSet Dword(string name, int value, object? def) => new(Hive.HKCU, _key, name, value, RegistryValueKind.DWord, def);

        private object? Value(string name) => Reg.Read(Hive.HKCU, _key, name).Value;

        [Fact]
        public void ValueThatDidNotExist_IsRemovedAgainOnUndo()
        {
            var t = Make(Dword("A", 0, 1));
            Assert.False(t.Refresh());

            t.Set(true);
            Assert.True(t.Refresh());
            Assert.Equal(0, Value("A"));
            Assert.Contains("\"test\"", File.ReadAllText(Path.Combine(_data.Path, "tweak-backup.json")));

            t.Set(false);
            Assert.False(Reg.Read(Hive.HKCU, _key, "A").Exists);
            Assert.False(t.Refresh());
            Assert.DoesNotContain("\"test\"", File.ReadAllText(Path.Combine(_data.Path, "tweak-backup.json")));
        }

        [Fact]
        public void ExistingValue_IsPutBackExactly()
        {
            Reg.Write(Hive.HKCU, _key, "A", 5, RegistryValueKind.DWord);
            var t = Make(Dword("A", 0, 1));

            t.Set(true);
            Assert.Equal(0, Value("A"));
            t.Set(false);

            var (exists, value, kind) = Reg.Read(Hive.HKCU, _key, "A");
            Assert.True(exists);
            Assert.Equal(5, value);
            Assert.Equal(RegistryValueKind.DWord, kind);
        }

        [Fact]
        public void EveryValueKind_SurvivesTheBackup()
        {
            var bin = new byte[] { 1, 2, 3, 0, 255 };
            var multi = new[] { "one", "two" };
            Reg.Write(Hive.HKCU, _key, "S", "hello", RegistryValueKind.String);
            Reg.Write(Hive.HKCU, _key, "X", "%windir%\\x", RegistryValueKind.ExpandString);
            Reg.Write(Hive.HKCU, _key, "B", bin, RegistryValueKind.Binary);
            Reg.Write(Hive.HKCU, _key, "M", multi, RegistryValueKind.MultiString);
            Reg.Write(Hive.HKCU, _key, "Q", 1L << 40, RegistryValueKind.QWord);

            var t = Make(
                new RegSet(Hive.HKCU, _key, "S", "changed", RegistryValueKind.String, null),
                new RegSet(Hive.HKCU, _key, "X", "changed", RegistryValueKind.ExpandString, null),
                new RegSet(Hive.HKCU, _key, "B", new byte[] { 9 }, RegistryValueKind.Binary, null),
                new RegSet(Hive.HKCU, _key, "M", new[] { "x" }, RegistryValueKind.MultiString, null),
                new RegSet(Hive.HKCU, _key, "Q", 7L, RegistryValueKind.QWord, null));

            t.Set(true);
            Assert.True(t.Refresh());
            t.Set(false);

            Assert.Equal("hello", Value("S"));
            Assert.Equal("%windir%\\x", Value("X")); // not expanded
            Assert.Equal(bin, (byte[])Value("B")!);
            Assert.Equal(multi, (string[])Value("M")!);
            Assert.Equal(1L << 40, Value("Q"));
            Assert.Equal(RegistryValueKind.ExpandString, Reg.Read(Hive.HKCU, _key, "X").Kind);
        }

        [Fact]
        public void ApplyingTwice_KeepsTheOriginalBackup()
        {
            Reg.Write(Hive.HKCU, _key, "A", 5, RegistryValueKind.DWord);
            var t = Make(Dword("A", 0, 1));
            t.Set(true);
            t.Set(true);
            t.Set(false);
            Assert.Equal(5, Value("A"));
        }

        [Fact]
        public void UndoWithoutBackup_UsesWindowsDefaults()
        {
            Reg.Write(Hive.HKCU, _key, "A", 0, RegistryValueKind.DWord);
            Reg.Write(Hive.HKCU, _key, "B", 0, RegistryValueKind.DWord);
            var t = Make(Dword("A", 0, 1), Dword("B", 0, null));
            Assert.True(t.Refresh()); // already "applied", e.g. by another tool

            t.Set(false);
            Assert.Equal(1, Value("A"));
            Assert.False(Reg.Read(Hive.HKCU, _key, "B").Exists);
        }

        [Fact]
        public void CorruptBackupFile_DoesNotBreakAnything()
        {
            File.WriteAllText(Path.Combine(_data.Path, "tweak-backup.json"), "{ this is not json");
            var t = Make(Dword("A", 0, 1));
            t.Set(true);
            t.Set(false);
            Assert.False(Reg.Read(Hive.HKCU, _key, "A").Exists);
        }

        [Fact]
        public void TweakWithNoApplicableValues_IsDropped()
        {
            Assert.Null(TweakService.Reg("none", "Test", "x", "", false, new RegSet?[] { null, null }));
        }

        [Fact]
        public void Catalog_IsValidOnThisPc()
        {
            var all = TweakService.All();
            Assert.NotEmpty(all);
            Assert.Equal(all.Count, all.Select(t => t.Id).Distinct().Count());
            Assert.All(all, t =>
            {
                Assert.False(string.IsNullOrWhiteSpace(t.Title));
                Assert.False(string.IsNullOrWhiteSpace(t.Category));
                Assert.InRange(WindowsVersion.Build, t.MinBuild, t.MaxBuild);
                t.Refresh(); // reading state must never throw
            });
        }

        [Fact]
        public void Catalog_OnlyHasWindows11TweaksOnWindows11()
        {
            var ids = TweakService.All().Select(t => t.Id).ToHashSet();
            if (WindowsVersion.IsWindows11)
            {
                Assert.Contains("classicmenu", ids);
                Assert.DoesNotContain("newsfeed", ids);
            }
            else
            {
                Assert.DoesNotContain("classicmenu", ids);
                Assert.DoesNotContain("widgets", ids);
                Assert.DoesNotContain("endtask", ids);
            }
        }

        [Fact]
        public void PowerPlan_CanBeRead()
        {
            var plan = TweakService.ActivePlan();
            Assert.NotNull(plan);
            Assert.Matches("^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$", plan);
        }
    }
}
