using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using DriverPilot.Core;

namespace DriverPilot.Services
{
    public class DriverUpdate
    {
        public bool Selected { get; set; } = true;
        public string Id { get; init; } = "";
        public string Title { get; init; } = "";
        public string Manufacturer { get; init; } = "";
        public string Class { get; init; } = "";
        public string DateText { get; init; } = "";
        public string SizeText { get; init; } = "";
        public bool IsNew { get; set; }
        internal object? ComUpdate { get; init; }
    }

    public record InstallResult(int Installed, int Failed, bool RebootRequired, string Message);

    /// <summary>
    /// Finds and installs driver updates through the Windows Update Agent API:
    /// the same signed, Microsoft-validated drivers Windows Update offers.
    /// </summary>
    public static class DriverUpdateService
    {
        private const int ServerDefault = 0, ServerWindowsUpdate = 2;

        private static dynamic NewCom(string progId) =>
            Activator.CreateInstance(Type.GetTypeFromProgID(progId, true)!)!;

        public static List<DriverUpdate> Search()
        {
            try
            {
                return Search(ServerWindowsUpdate);
            }
            catch (COMException ex)
            {
                // PCs managed by work/school (WSUS) can block going straight to Windows Update.
                Log.Error("Driver search against Windows Update failed, retrying with the PC's default update server", ex);
                return Search(ServerDefault);
            }
        }

        private static List<DriverUpdate> Search(int server)
        {
            dynamic session = NewCom("Microsoft.Update.Session");
            session.ClientApplicationID = "DriverPilot";
            dynamic searcher = session.CreateUpdateSearcher();
            searcher.Online = true;
            searcher.ServerSelection = server;
            dynamic result = searcher.Search("IsInstalled=0 and Type='Driver' and IsHidden=0");

            var list = new List<DriverUpdate>();
            dynamic updates = result.Updates;
            int count = updates.Count;
            for (int i = 0; i < count; i++)
            {
                dynamic u = updates.Item(i);
                string date = "";
                try { date = ((DateTime)u.DriverVerDate).ToString("yyyy-MM-dd"); } catch { }
                string size = "";
                try { size = SystemStats.FormatBytes((double)(decimal)u.MaxDownloadSize); } catch { }
                list.Add(new DriverUpdate
                {
                    Id = (string)u.Identity.UpdateID,
                    Title = (string)u.Title,
                    Manufacturer = SafeStr(() => u.DriverManufacturer),
                    Class = SafeStr(() => u.DriverClass),
                    DateText = date,
                    SizeText = size,
                    ComUpdate = u,
                });
            }
            return list;
        }

        private static string SafeStr(Func<object?> f)
        {
            try { return f()?.ToString() ?? ""; } catch { return ""; }
        }

        public static InstallResult Install(IReadOnlyList<DriverUpdate> toInstall, IProgress<string> progress)
        {
            if (!Elevation.IsAdmin) throw new UnauthorizedAccessException("Administrator rights are needed to install drivers.");
            if (toInstall.Count == 0) return new(0, 0, false, "Nothing selected.");

            dynamic session = NewCom("Microsoft.Update.Session");
            session.ClientApplicationID = "DriverPilot";
            dynamic coll = NewCom("Microsoft.Update.UpdateColl");
            foreach (var d in toInstall)
            {
                dynamic u = d.ComUpdate!;
                if (!(bool)u.EulaAccepted) u.AcceptEula();
                coll.Add(u);
            }

            progress.Report($"Downloading {toInstall.Count} driver(s)…");
            dynamic downloader = session.CreateUpdateDownloader();
            downloader.Updates = coll;
            downloader.Download();

            progress.Report("Installing… (this can take a few minutes, your screen may flicker)");
            dynamic installer = session.CreateUpdateInstaller();
            installer.Updates = coll;
            dynamic result = installer.Install();

            int ok = 0, failed = 0;
            for (int i = 0; i < toInstall.Count; i++)
            {
                int code = (int)result.GetUpdateResult(i).ResultCode; // 2 = succeeded, 3 = succeeded with errors
                if (code == 2 || code == 3) ok++; else failed++;
            }
            bool reboot = (bool)result.RebootRequired;
            string msg = $"{ok} installed, {failed} failed." + (reboot ? " Restart your PC to finish." : "");
            return new(ok, failed, reboot, msg);
        }
    }
}
