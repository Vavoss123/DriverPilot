using System;
using System.Globalization;
using Microsoft.Win32;

namespace DriverPilot.Core
{
    public enum Hive { HKCU, HKLM }

    /// <summary>
    /// Registry access that behaves the same on every PC:
    /// always the 64-bit view (so a 32-bit build on 64-bit Windows isn't silently redirected),
    /// and HKCU means the account in <see cref="UserContext"/>.
    /// </summary>
    public static class Reg
    {
        private static RegistryKey Base(Hive hive, out string prefix)
        {
            prefix = "";
            if (hive == Hive.HKLM) return RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            if (UserContext.TargetSid is string sid)
            {
                prefix = sid + "\\";
                return RegistryKey.OpenBaseKey(RegistryHive.Users, RegistryView.Registry64);
            }
            return RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
        }

        public static RegistryKey? Open(Hive hive, string path, bool writable = false)
        {
            using var root = Base(hive, out var prefix);
            return root.OpenSubKey(prefix + path, writable);
        }

        public static RegistryKey Create(Hive hive, string path)
        {
            using var root = Base(hive, out var prefix);
            return root.CreateSubKey(prefix + path, true);
        }

        public static bool KeyExists(Hive hive, string path)
        {
            using var key = Open(hive, path);
            return key != null;
        }

        public static (bool Exists, object? Value, RegistryValueKind Kind) Read(Hive hive, string path, string name)
        {
            try
            {
                using var key = Open(hive, path);
                var value = key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                return value == null ? (false, null, RegistryValueKind.Unknown) : (true, value, key!.GetValueKind(name));
            }
            catch { return (false, null, RegistryValueKind.Unknown); }
        }

        public static void Write(Hive hive, string path, string name, object value, RegistryValueKind kind)
        {
            using var key = Create(hive, path);
            key.SetValue(name, value, kind);
        }

        public static void Delete(Hive hive, string path, string name)
        {
            using var key = Open(hive, path, writable: true);
            key?.DeleteValue(name, false);
        }

        public static void DeleteTree(Hive hive, string path)
        {
            using var root = Base(hive, out var prefix);
            root.DeleteSubKeyTree(prefix + path, false);
        }

        /// <summary>Turns a registry value into text that round-trips (used for comparing and for backups).</summary>
        public static string? ToText(object? value) => value switch
        {
            null => null,
            byte[] b => Convert.ToBase64String(b),
            string[] s => string.Join("\n", s),
            _ => Convert.ToString(value, CultureInfo.InvariantCulture),
        };

        public static object FromText(string? text, RegistryValueKind kind) => kind switch
        {
            RegistryValueKind.DWord => int.Parse(text ?? "0", CultureInfo.InvariantCulture),
            RegistryValueKind.QWord => long.Parse(text ?? "0", CultureInfo.InvariantCulture),
            RegistryValueKind.Binary => Convert.FromBase64String(text ?? ""),
            RegistryValueKind.MultiString => (text ?? "").Split('\n'),
            _ => text ?? "",
        };
    }
}
