using System;
using System.ComponentModel;
using DrawingIcon = System.Drawing.Icon;
using SystemIcons = System.Drawing.SystemIcons;
using System.Windows;
using DriverPilot.Core;
using WinForms = System.Windows.Forms;

namespace DriverPilot
{
    public partial class MainWindow
    {
        private bool _exiting, _trayHintShown;
        private string? _balloonPage; // where clicking the current notification should go

        private WinForms.NotifyIcon CreateTrayIcon()
        {
            DrawingIcon? icon = null;
            try { icon = DrawingIcon.ExtractAssociatedIcon(Environment.ProcessPath!); }
            catch (Exception ex) { Log.Error("Loading tray icon", ex); }

            var tray = new WinForms.NotifyIcon
            {
                Icon = icon ?? SystemIcons.Application,
                Text = "DriverPilot",
                Visible = true,
                ContextMenuStrip = new WinForms.ContextMenuStrip(),
            };
            tray.ContextMenuStrip.Items.Add("Open DriverPilot", null, (_, _) => ShowFromTray(null));
            tray.ContextMenuStrip.Items.Add("Boost now", null, (_, _) => { ShowFromTray("home"); Boost_Click(this, new RoutedEventArgs()); });
            tray.ContextMenuStrip.Items.Add("Check for driver updates", null, async (_, _) =>
            {
                ShowFromTray("drivers");
                await CheckForUpdatesAsync(userInitiated: true);
            });
            tray.ContextMenuStrip.Items.Add(new WinForms.ToolStripSeparator());
            tray.ContextMenuStrip.Items.Add("Exit", null, (_, _) => ExitApp());
            tray.DoubleClick += (_, _) => ShowFromTray(null);
            tray.BalloonTipClicked += (_, _) => ShowFromTray(_balloonPage);
            return tray;
        }

        private void Notify(string title, string text, string? page, WinForms.ToolTipIcon kind = WinForms.ToolTipIcon.Info)
        {
            _balloonPage = page;
            _tray.ShowBalloonTip(10000, title, text, kind);
        }

        internal void ShowFromTray(string? page)
        {
            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            if (page == "drivers") ShowPage("drivers", UpdatesTab);
            else if (page != null) ShowPage(page);
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            if (!_exiting && _settings.MinimizeToTray)
            {
                e.Cancel = true;
                Hide();
                if (!_trayHintShown)
                {
                    _trayHintShown = true;
                    Notify("DriverPilot is still running", "It keeps checking for driver updates in the background. Right-click the tray icon to exit.", null, WinForms.ToolTipIcon.None);
                }
                return;
            }
            if (!_exiting && _installing)
            {
                e.Cancel = true;
                StatusText.Text = "Drivers are still installing. Close DriverPilot once that's finished.";
                return;
            }
            base.OnClosing(e);
        }

        protected override void OnClosed(EventArgs e)
        {
            base.OnClosed(e);
            ExitApp();
        }

        private void ExitApp()
        {
            if (_exiting) return;
            if (_installing)
            {
                Notify("Drivers are still installing", "DriverPilot will stay open until the install finishes.", "drivers");
                return;
            }
            _exiting = true;
            _updateTimer.Stop();
            _statsTimer.Stop();
            _tray.Visible = false;
            _tray.Dispose();
            Application.Current.Shutdown();
        }
    }
}
