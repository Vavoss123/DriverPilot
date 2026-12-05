using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;

namespace DriverPilot.Services
{
    public record HardwareItem(string Category, string Name, string Details);

    public class InstalledDriver
    {
        public string Device { get; init; } = "";
        public string Class { get; init; } = "";
        public string Provider { get; init; } = "";
        public string Version { get; init; } = "";
        public DateTime? Date { get; init; }
        public string DateText => Date?.ToString("yyyy-MM-dd") ?? "Unknown";
        public bool IsOld => Date.HasValue && Date.Value < DateTime.Now.AddYears(-3)
                             // Microsoft's generic inbox drivers carry a fake 2006 date; don't flag those.
                             && !Provider.Equals("Microsoft", StringComparison.OrdinalIgnoreCase);
        public string Age => Date.HasValue ? $"{(DateTime.Now - Date.Value).TotalDays / 365.25:0.0} yrs" : "";
    }

    /// <summary>Reads hardware and driver information from WMI.</summary>
    public static class HardwareService
    {
        private static IEnumerable<ManagementObject> Query(string wql)
        {
            using var searcher = new ManagementObjectSearcher(wql);
            ManagementObjectCollection results;
            try { results = searcher.Get(); }
            catch { yield break; }
            foreach (ManagementObject o in results) yield return o;
        }

        private static string S(ManagementObject o, string prop)
        {
            try { return o[prop]?.ToString()?.Trim() ?? ""; } catch { return ""; }
        }

        private static string Bytes(double bytes)
        {
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            int i = 0;
            while (bytes >= 1024 && i < units.Length - 1) { bytes /= 1024; i++; }
            return $"{bytes:0.#} {units[i]}";
        }

        private static DateTime? CimDate(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            try { return ManagementDateTimeConverter.ToDateTime(s); } catch { return null; }
        }

        public static List<HardwareItem> GetHardware()
        {
            var items = new List<HardwareItem>();

            foreach (var o in Query("SELECT Caption, Version, OSArchitecture FROM Win32_OperatingSystem"))
                items.Add(new("System", S(o, "Caption"), $"Version {S(o, "Version")} · {S(o, "OSArchitecture")}"));

            foreach (var o in Query("SELECT Name, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed FROM Win32_Processor"))
                items.Add(new("Processor", S(o, "Name"),
                    $"{S(o, "NumberOfCores")} cores / {S(o, "NumberOfLogicalProcessors")} threads · {S(o, "MaxClockSpeed")} MHz"));

            foreach (var o in Query("SELECT Name, DriverVersion, DriverDate FROM Win32_VideoController"))
                items.Add(new("Graphics", S(o, "Name"),
                    $"Driver {S(o, "DriverVersion")} · {CimDate(S(o, "DriverDate"))?.ToString("yyyy-MM-dd") ?? "unknown date"}"));

            double totalRam = 0;
            foreach (var o in Query("SELECT TotalPhysicalMemory FROM Win32_ComputerSystem"))
                double.TryParse(S(o, "TotalPhysicalMemory"), out totalRam);
            var sticks = Query("SELECT Capacity, Speed, Manufacturer FROM Win32_PhysicalMemory").ToList();
            var speed = sticks.Select(s => S(s, "Speed")).FirstOrDefault(s => s != "" && s != "0");
            items.Add(new("Memory", Bytes(totalRam),
                $"{sticks.Count} module(s){(speed != null ? $" · {speed} MT/s" : "")}"));

            foreach (var o in Query("SELECT Manufacturer, Product FROM Win32_BaseBoard"))
                items.Add(new("Motherboard", $"{S(o, "Manufacturer")} {S(o, "Product")}".Trim(), ""));

            foreach (var o in Query("SELECT SMBIOSBIOSVersion, Manufacturer, ReleaseDate FROM Win32_BIOS"))
                items.Add(new("BIOS", $"{S(o, "Manufacturer")} {S(o, "SMBIOSBIOSVersion")}".Trim(),
                    CimDate(S(o, "ReleaseDate"))?.ToString("'Released 'yyyy-MM-dd") ?? ""));

            foreach (var o in Query("SELECT Model, Size, InterfaceType FROM Win32_DiskDrive"))
            {
                double.TryParse(S(o, "Size"), out var size);
                items.Add(new("Storage", S(o, "Model"), $"{Bytes(size)} · {S(o, "InterfaceType")}"));
            }

            foreach (var o in Query("SELECT Name FROM Win32_NetworkAdapter WHERE PhysicalAdapter = TRUE"))
                items.Add(new("Network", S(o, "Name"), ""));

            foreach (var o in Query("SELECT Name FROM Win32_SoundDevice"))
                items.Add(new("Audio", S(o, "Name"), ""));

            // Merge identical entries (e.g. several "USB Audio Device"s) into one card with a count.
            return items.GroupBy(i => (i.Category, i.Name, i.Details))
                        .Select(g => g.Count() == 1 ? g.First()
                            : g.First() with { Details = string.IsNullOrEmpty(g.Key.Details) ? $"×{g.Count()}" : $"{g.Key.Details} · ×{g.Count()}" })
                        .ToList();
        }

        public static List<InstalledDriver> GetInstalledDrivers()
        {
            var list = new List<InstalledDriver>();
            foreach (var o in Query("SELECT DeviceName, DeviceClass, DriverProviderName, DriverVersion, DriverDate FROM Win32_PnPSignedDriver"))
            {
                var name = S(o, "DeviceName");
                if (name == "") continue;
                list.Add(new InstalledDriver
                {
                    Device = name,
                    Class = S(o, "DeviceClass"),
                    Provider = S(o, "DriverProviderName"),
                    Version = S(o, "DriverVersion"),
                    Date = CimDate(S(o, "DriverDate")),
                });
            }
            return list.OrderBy(d => d.Class).ThenBy(d => d.Device).ToList();
        }

        /// <summary>Vendor driver pages for GPUs, which often ship newer drivers than Windows Update.</summary>
        public static List<(string Label, string Url)> GetVendorLinks(IEnumerable<HardwareItem> hw)
        {
            var links = new List<(string, string)>();
            foreach (var gpu in hw.Where(h => h.Category == "Graphics"))
            {
                var n = gpu.Name.ToLowerInvariant();
                if (n.Contains("nvidia")) links.Add(("NVIDIA drivers", "https://www.nvidia.com/en-us/drivers/"));
                else if (n.Contains("amd") || n.Contains("radeon")) links.Add(("AMD drivers", "https://www.amd.com/en/support/download/drivers.html"));
                else if (n.Contains("intel")) links.Add(("Intel Driver & Support Assistant", "https://www.intel.com/content/www/us/en/support/detect.html"));
            }
            return links.Distinct().ToList();
        }
    }
}
