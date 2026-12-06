using System;
using System.Linq;

namespace DriverPilot
{
    /// <summary>
    /// Command-line switches. --minimized is used by "start with Windows", --updated by the self-updater,
    /// the rest by the restart-as-admin flow.
    /// </summary>
    public record StartupOptions(bool Minimized, bool Elevated, string? Page, string? AsUser, bool Updated = false)
    {
        public static StartupOptions Parse(string[] args)
        {
            string? Value(string name)
            {
                int i = Array.FindIndex(args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
                return i >= 0 && i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[i + 1] : null;
            }
            bool Flag(string name) => args.Any(a => a.Equals(name, StringComparison.OrdinalIgnoreCase));

            return new StartupOptions(Flag("--minimized"), Flag("--elevated"), Value("--page"), Value("--as-user"), Flag("--updated"));
        }
    }
}
