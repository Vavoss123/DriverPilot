using Xunit;

namespace DriverPilot.Tests
{
    public class StartupOptionsTests
    {
        [Fact]
        public void NoArguments()
        {
            var o = StartupOptions.Parse(new string[0]);
            Assert.False(o.Minimized);
            Assert.False(o.Elevated);
            Assert.Null(o.Page);
            Assert.Null(o.AsUser);
        }

        [Fact]
        public void StartWithWindows()
        {
            var o = StartupOptions.Parse(new[] { "--minimized" });
            Assert.True(o.Minimized);
            Assert.False(o.Elevated);
        }

        [Fact]
        public void ElevatedRestart()
        {
            var o = StartupOptions.Parse(new[] { "--elevated", "--page", "optimize", "--as-user", "S-1-5-21-1-2-3-1001" });
            Assert.True(o.Elevated);
            Assert.Equal("optimize", o.Page);
            Assert.Equal("S-1-5-21-1-2-3-1001", o.AsUser);
        }

        [Fact]
        public void MissingValueIsIgnored()
        {
            var o = StartupOptions.Parse(new[] { "--page", "--elevated" });
            Assert.Null(o.Page);
            Assert.True(o.Elevated);
        }

        [Fact]
        public void CaseInsensitive()
        {
            Assert.True(StartupOptions.Parse(new[] { "--MINIMIZED" }).Minimized);
        }
    }
}
