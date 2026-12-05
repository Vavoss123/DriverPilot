using System;
using System.Linq;
using System.Threading;
using System.Windows;

namespace DriverPilot
{
    public partial class App : Application
    {
        private Mutex? _mutex;

        private void OnStartup(object sender, StartupEventArgs e)
        {
            bool elevatedRelaunch = e.Args.Contains("--elevated");
            _mutex = new Mutex(false, @"Local\DriverPilot.SingleInstance");
            bool acquired;
            try { acquired = _mutex.WaitOne(elevatedRelaunch ? 10000 : 0); }
            catch (AbandonedMutexException) { acquired = true; }

            if (!acquired)
            {
                MessageBox.Show("DriverPilot is already running. Look for it in the system tray.", "DriverPilot");
                Shutdown();
                return;
            }

            int pageArg = Array.IndexOf(e.Args, "--page");
            string? page = pageArg >= 0 && pageArg + 1 < e.Args.Length ? e.Args[pageArg + 1] : null;
            bool minimized = e.Args.Contains("--minimized");

            var window = new MainWindow(minimized, elevatedRelaunch, page);
            if (!minimized) window.Show();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try { _mutex?.ReleaseMutex(); } catch { }
            base.OnExit(e);
        }
    }
}
