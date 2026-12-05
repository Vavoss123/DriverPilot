using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;
using DriverPilot.Core;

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

    /// <summary>Reads hardware and driver information from WMI. Every query fails soft: a broken WMI class just means a missing card.</summary>
    public static class HardwareService
    {
        private static List<ManagementObject> Query(string wql, string scope = @"root\cimv2")
        {
            var list = new List<ManagementObject>();
            try
            {
                using var searcher = new ManagementObjectSearcher(new ManagementScope(scope), new ObjectQuery(wql));
                foreach (ManagementObject o in searcher.Get()) list.Add(o);
            }
            catch (Exception ex) { Log.Error($"WMI query failed: {wql}", ex); }
            return list;
        }

        private static string S(ManagementObject o, string prop)
        {
            try { return o[prop]?.ToString()?.Trim() ?? ""; } catch { return ""; }
        }

        private static double D(ManagementObject o, string prop) =>
            double.TryParse(S(o, prop), out var v) ? v : 0;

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
            {
                var mhz = D(o, "MaxClockSpeed");
                items.Add(new("Processor", S(o, "Name"),
                    $"{S(o, "NumberOfCores")} cores / {S(o, "NumberOfLogicalProcessors")} threads" + (mhz > 0 ? $" · {mhz / 1000:0.0} GHz" : "")));
            }

            foreach (var o in Query("SELECT Name, DriverVersion, DriverDate FROM Win32_VideoController"))
            {
                var name = S(o, "Name");
                var details = name.Contains("Basic Display", StringComparison.OrdinalIgnoreCase)
                    ? "No graphics driver installed. Check the Drivers page or your GPU maker's site."
                    : $"Driver {S(o, "DriverVersion")} · {CimDate(S(o, "DriverDate"))?.ToString("yyyy-MM-dd") ?? "unknown date"}";
                items.Add(new("Graphics", name, details));
            }

            items.Add(Memory());

            foreach (var o in Query("SELECT Manufacturer, Product FROM Win32_BaseBoard"))
                items.Add(new("Motherboard", $"{S(o, "Manufacturer")} {S(o, "Product")}".Trim(), ""));

            foreach (var o in Query("SELECT SMBIOSBIOSVersion, Manufacturer, ReleaseDate FROM Win32_BIOS"))
                items.Add(new("BIOS", $"{S(o, "Manufacturer")} {S(o, "SMBIOSBIOSVersion")}".Trim(),
                    CimDate(S(o, "ReleaseDate"))?.ToString("'Released 'yyyy-MM-dd") ?? ""));

            items.AddRange(Disks());

            foreach (var o in Query("SELECT Name FROM Win32_NetworkAdapter WHERE PhysicalAdapter = TRUE"))
                items.Add(new("Network", S(o, "Name"), ""));

            foreach (var o in Query("SELECT Name FROM Win32_SoundDevice"))
                items.Add(new("Audio", S(o, "Name"), ""));

            return Merge(items.Where(i => i.Name.Length > 0));
        }

        private static HardwareItem Memory()
        {
            double usable = Query("SELECT TotalPhysicalMemory FROM Win32_ComputerSystem").Select(o => D(o, "TotalPhysicalMemory")).FirstOrDefault();
            var sticks = Query("SELECT Capacity, Speed, ConfiguredClockSpeed FROM Win32_PhysicalMemory");
            double installed = sticks.Sum(s => D(s, "Capacity"));
            var speed = sticks.Select(s => D(s, "ConfiguredClockSpeed") > 0 ? D(s, "ConfiguredClockSpeed") : D(s, "Speed")).FirstOrDefault(v => v > 0);

            var parts = new List<string>();
            if (sticks.Count > 0) parts.Add($"{sticks.Count} module{(sticks.Count == 1 ? "" : "s")}");
            if (speed > 0) parts.Add($"{speed:0} MT/s");
            if (installed > 0 && usable > 0 && installed - usable > 268_435_456) parts.Add($"{SystemStats.FormatBytes(usable)} usable");
            return new("Memory", SystemStats.FormatBytes(installed > 0 ? installed : usable), string.Join(" · ", parts));
        }

        private static IEnumerable<HardwareItem> Disks()
        {
            // The Storage namespace knows NVMe vs SATA and SSD vs HDD; Win32_DiskDrive is the fallback.
            var disks = Query("SELECT FriendlyName, Size, BusType, MediaType FROM MSFT_PhysicalDisk", @"root\Microsoft\Windows\Storage");
            if (disks.Count > 0)
                return disks.Select(d => new HardwareItem("Storage", S(d, "FriendlyName"),
                    $"{SystemStats.FormatBytes(D(d, "Size"))} · {DiskKind(S(d, "BusType"), S(d, "MediaType"))}"));

            return Query("SELECT Model, Size, InterfaceType FROM Win32_DiskDrive")
                .Select(d => new HardwareItem("Storage", S(d, "Model"), $"{SystemStats.FormatBytes(D(d, "Size"))} · {S(d, "InterfaceType")}"));
        }

        internal static string DiskKind(string busType, string mediaType)
        {
            string bus = busType switch
            {
                "17" => "NVMe", "11" => "SATA", "7" => "USB", "8" => "RAID", "10" => "SAS",
                "12" => "SD card", "1" => "SCSI", "3" => "ATA", "15" => "Virtual", _ => "",
            };
            string media = mediaType switch { "4" => "SSD", "3" => "HDD", "5" => "SCM", _ => "" };
            if (bus == "NVMe" && media == "") media = "SSD";
            var text = string.Join(" ", new[] { bus, media }.Where(s => s.Length > 0));
            return text.Length > 0 ? text : "Disk";
        }

        /// <summary>Merge identical entries (e.g. several "USB Audio Device"s) into one card with a count.</summary>
        internal static List<HardwareItem> Merge(IEnumerable<HardwareItem> items) =>
            items.GroupBy(i => (i.Category, i.Name, i.Details))
                 .Select(g => g.Count() == 1 ? g.First()
                     : g.First() with { Details = string.IsNullOrEmpty(g.Key.Details) ? $"×{g.Count()}" : $"{g.Key.Details} · ×{g.Count()}" })
                 .ToList();

        public static List<InstalledDriver> GetInstalledDrivers() =>
            Query("SELECT DeviceName, DeviceClass, DriverProviderName, DriverVersion, DriverDate FROM Win32_PnPSignedDriver")
                .Where(o => S(o, "DeviceName") != "")
                .Select(o => new InstalledDriver
                {
                    Device = S(o, "DeviceName"),
                    Class = S(o, "DeviceClass"),
                    Provider = S(o, "DriverProviderName"),
                    Version = S(o, "DriverVersion"),
                    Date = CimDate(S(o, "DriverDate")),
                })
                .OrderBy(d => d.Class).ThenBy(d => d.Device)
                .ToList();

        /// <summary>Vendor driver pages for GPUs, which often ship newer drivers than Windows Update.</summary>
        public static List<(string Label, string Url)> GetVendorLinks(IEnumerable<HardwareItem> hw)
        {
            var links = new List<(string, string)>();
            foreach (var gpu in hw.Where(h => h.Category == "Graphics"))
            {
                var n = gpu.Name.ToLowerInvariant();
                if (n.Contains("nvidia")) links.Add(("NVIDIA drivers", "https://www.nvidia.com/en-us/drivers/"));
                else if (n.Contains("amd") || n.Contains("radeon")) links.Add(("AMD drivers", "https://www.amd.com/en/support/download/drivers.html"));
                else if (n.Contains("intel")) links.Add(("Intel drivers", "https://www.intel.com/content/www/us/en/support/detect.html"));
            }
            return links.Distinct().ToList();
        }
    }
}
