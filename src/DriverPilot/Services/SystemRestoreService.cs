using System;
using System.Management;
using DriverPilot.Core;

namespace DriverPilot.Services
{
    public static class SystemRestoreService
    {
        public const int DriverInstall = 10, SettingsChange = 12;

        /// <summary>
        /// Creates a restore point. Windows quietly skips it if one was made in the last 24 hours,
        /// so this checks whether a new one actually appeared and says which happened.
        /// </summary>
        public static (bool Ok, string Message) Create(string description, int type)
        {
            if (!Elevation.IsAdmin) return (false, "Administrator rights are needed to create a restore point.");
            try
            {
                var scope = new ManagementScope(@"\\.\root\default");
                uint? before = LatestSequence(scope);

                using var sr = new ManagementClass(scope, new ManagementPath("SystemRestore"), null);
                using var args = sr.GetMethodParameters("CreateRestorePoint");
                args["Description"] = description;
                args["RestorePointType"] = type;
                args["EventType"] = 100; // BEGIN_SYSTEM_CHANGE
                using var result = sr.InvokeMethod("CreateRestorePoint", args, null);
                uint code = Convert.ToUInt32(result?["ReturnValue"] ?? 1u);

                if (code != 0)
                    return (false, "System Restore looks to be turned off on your C: drive. You can turn it on from Start > \"Create a restore point\" > Configure.");

                uint? after = LatestSequence(scope);
                if (after != null && after != before)
                    return (true, "Restore point created. To roll back later: Start > \"Create a restore point\" > System Restore.");
                return (true, "Windows already made a restore point in the last 24 hours, so it didn't make another. You can roll back to that one if needed.");
            }
            catch (Exception ex)
            {
                Log.Error("Creating restore point", ex);
                return (false, "Couldn't create a restore point: " + ex.Message);
            }
        }

        private static uint? LatestSequence(ManagementScope scope)
        {
            try
            {
                using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT SequenceNumber FROM SystemRestore"));
                uint? max = null;
                foreach (ManagementObject o in searcher.Get())
                {
                    using (o)
                    {
                        var n = Convert.ToUInt32(o["SequenceNumber"]);
                        if (max == null || n > max) max = n;
                    }
                }
                return max;
            }
            catch { return null; }
        }
    }
}
