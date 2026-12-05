using System;
using System.IO;
using DriverPilot.Core;

namespace DriverPilot.Tests
{
    /// <summary>A throwaway folder under %TEMP% that is deleted afterwards.</summary>
    internal sealed class TestDir : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "dp-tests", Guid.NewGuid().ToString("N"));

        public TestDir() => Directory.CreateDirectory(Path);

        public string File(string name, string content = "x", DateTime? modified = null)
        {
            var p = System.IO.Path.Combine(Path, name);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(p)!);
            System.IO.File.WriteAllText(p, content);
            if (modified != null) System.IO.File.SetLastWriteTime(p, modified.Value);
            return p;
        }

        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); } catch { }
        }
    }

    /// <summary>Points the app's data folder (settings, tweak backups, log) at a temp folder for the test.</summary>
    internal sealed class IsolatedDataDir : IDisposable
    {
        private readonly TestDir _dir = new();
        public string Path => _dir.Path;

        public IsolatedDataDir() => UserContext.DataDirOverride = _dir.Path;

        public void Dispose()
        {
            UserContext.DataDirOverride = null;
            _dir.Dispose();
        }
    }

    /// <summary>Tests that touch the shared data folder override can't run in parallel.</summary>
    [Xunit.CollectionDefinition("DataDir", DisableParallelization = true)]
    public class DataDirCollection { }
}
