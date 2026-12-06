using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using DriverPilot.Core;

namespace DriverPilot
{
    public partial class App : Application
    {
        private const string MutexName = @"Local\DriverPilot.SingleInstance";
        private const string ShowEventName = @"Local\DriverPilot.Show";

        private Mutex? _mutex;
        private bool _ownsMutex;
        private EventWaitHandle? _showSignal;
        private DateTime _lastErrorShown = DateTime.MinValue;

        private void OnStartup(object sender, StartupEventArgs e)
        {
            DispatcherUnhandledException += OnUiError;
            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
                Log.Error("Unhandled error", args.ExceptionObject as Exception ?? new Exception(args.ExceptionObject?.ToString()));
            TaskScheduler.UnobservedTaskException += (_, args) =>
            {
                Log.Error("Background task error", args.Exception);
                args.SetObserved();
            };

            var options = StartupOptions.Parse(e.Args);
            UserContext.ActAs(options.AsUser);

            // After a restart-as-admin or an update, the previous copy is still closing: wait for it.
            if (!AcquireSingleInstance(waitForPrevious: options.Elevated || options.Updated))
            {
                Shutdown();
                return;
            }

            Task.Run(async () =>
            {
                // The previous version's exe stays locked for a moment after it exits.
                for (int i = 0; i < 5; i++) { Services.UpdateService.CleanUpOldVersions(); await Task.Delay(3000); }
            });

            var window = new MainWindow(options);
            ListenForShowRequests(window);
            if (!options.Minimized) window.Show();
        }

        /// <summary>Keeps the app open after an unexpected error instead of crashing, and logs the details.</summary>
        private void OnUiError(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            Log.Error("Unhandled UI error", e.Exception);
            e.Handled = true;
            if (DateTime.Now - _lastErrorShown < TimeSpan.FromSeconds(10)) return;
            _lastErrorShown = DateTime.Now;
            MessageBox.Show($"Something went wrong:\n\n{e.Exception.Message}\n\nDriverPilot will keep running. Details were saved to:\n{Log.FilePath}",
                "DriverPilot", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        private bool AcquireSingleInstance(bool waitForPrevious)
        {
            try
            {
                _mutex = new Mutex(false, MutexName);
                try { _ownsMutex = _mutex.WaitOne(waitForPrevious ? 10_000 : 0); }
                catch (AbandonedMutexException) { _ownsMutex = true; }
                if (_ownsMutex) return true;
            }
            catch (UnauthorizedAccessException)
            {
                // The running copy is elevated, so a normal copy isn't allowed to open its lock.
            }

            // Already running: ask that copy to bring its window up.
            try
            {
                using var signal = EventWaitHandle.OpenExisting(ShowEventName);
                signal.Set();
            }
            catch
            {
                MessageBox.Show("DriverPilot is already running. Look for its icon in the system tray.", "DriverPilot");
            }
            return false;
        }

        private void ListenForShowRequests(MainWindow window)
        {
            try
            {
                _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
                var signal = _showSignal;
                new Thread(() =>
                {
                    try
                    {
                        while (signal.WaitOne())
                            Dispatcher.BeginInvoke(() => window.ShowFromTray(null));
                    }
                    catch (ObjectDisposedException) { }
                })
                { IsBackground = true, Name = "DriverPilot show signal" }.Start();
            }
            catch (Exception ex) { Log.Error("Setting up single-instance signal", ex); }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            if (_ownsMutex) { try { _mutex?.ReleaseMutex(); } catch { } }
            _mutex?.Dispose();
            _showSignal?.Dispose();
            base.OnExit(e);
        }
    }
}
