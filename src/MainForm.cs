using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace WorklogDesktop
{
    public sealed class MainForm : Form
    {
        private readonly TrackerEngine _engine;
        private readonly LocalWebServer _server;
        private readonly NotifyIcon _tray;
        private readonly EventWaitHandle _openSignal;
        private readonly Thread _signalThread;
        private volatile bool _exiting;

        public MainForm(TrackerEngine engine, LocalWebServer server, bool startMinimized)
        {
            _engine = engine;
            _server = server;

            Text = "Worklog";
            ShowInTaskbar = false;
            WindowState = FormWindowState.Minimized;
            FormBorderStyle = FormBorderStyle.FixedToolWindow;
            Opacity = 0;
            Size = new Size(1, 1);

            Icon appIcon = LoadAppIcon();
            Icon = appIcon;

            ContextMenuStrip trayMenu = new ContextMenuStrip();
            trayMenu.Items.Add("Open Worklog Dashboard", null, delegate { OpenDashboardWindow(); });
            trayMenu.Items.Add("Pause / Resume Tracking", null, delegate { OnTogglePause(); });
            trayMenu.Items.Add("Check for Updates", null, delegate { OnCheckUpdates(); });
            trayMenu.Items.Add("Export CSV", null, delegate { OnExportCsv(); });
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add("Quit Worklog", null, delegate { QuitApp(); });

            _tray = new NotifyIcon
            {
                Icon = appIcon,
                Text = "Worklog (Active)",
                ContextMenuStrip = trayMenu,
                Visible = true
            };
            _tray.DoubleClick += delegate { OpenDashboardWindow(); };

            _engine.NotificationRequested += delegate(string title, string body)
            {
                try
                {
                    if (_tray != null) _tray.ShowBalloonTip(5000, title, body, ToolTipIcon.Info);
                }
                catch { }
            };
            _engine.UpdateInstallRequested += delegate
            {
                try { BeginInvoke(new MethodInvoker(QuitApp)); } catch { }
            };

            _openSignal = new EventWaitHandle(false, EventResetMode.AutoReset, Program.OpenSignalName);
            _signalThread = new Thread(ListenForOpenSignal) { IsBackground = true };
            _signalThread.Start();

            FormClosing += delegate { Cleanup(); };

            if (!startMinimized)
            {
                Shown += delegate
                {
                    Hide();
                    OpenDashboardWindow();
                };
            }
            else
            {
                Shown += delegate { Hide(); };
            }
        }

        private void ListenForOpenSignal()
        {
            while (!_exiting)
            {
                try
                {
                    if (_openSignal.WaitOne(1000) && !_exiting)
                    {
                        BeginInvoke(new MethodInvoker(OpenDashboardWindow));
                    }
                }
                catch
                {
                    if (_exiting) break;
                }
            }
        }

        private void OpenDashboardWindow()
        {
            try
            {
                string url = _server.BaseUrl;
                string[] edgePaths = new[]
                {
                    @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
                    @"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
                    @"C:\Program Files\Google\Chrome\Application\chrome.exe"
                };
                foreach (string browser in edgePaths)
                {
                    if (File.Exists(browser))
                    {
                        string args = string.Format("--app=\"{0}\" --window-size=1280,840", url);
                        Process.Start(new ProcessStartInfo(browser, args) { UseShellExecute = false });
                        return;
                    }
                }
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch
            {
            }
        }

        private void OnTogglePause()
        {
            bool paused = _engine.TogglePause();
            _tray.Text = paused ? "Worklog (Paused)" : "Worklog (Active)";
        }

        private void OnCheckUpdates()
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                UpdateInfo info = _engine.CheckUpdatesNow();
                if (_tray == null) return;
                if (info.updateAvailable)
                {
                    _tray.ShowBalloonTip(5000, "Worklog Update Available (v" + info.latestVersion + ")", "Open Dashboard -> Settings to install & restart.", ToolTipIcon.Info);
                }
                else
                {
                    _tray.ShowBalloonTip(3000, "Worklog Up to Date", "Running latest version v" + AppInfo.Version, ToolTipIcon.Info);
                }
            });
        }

        private void OnExportCsv()
        {
            using (SaveFileDialog sfd = new SaveFileDialog())
            {
                sfd.Filter = "CSV files (*.csv)|*.csv";
                sfd.FileName = "worklog-export-" + DateTime.Now.ToString("yyyy-MM-dd") + ".csv";
                if (sfd.ShowDialog() == DialogResult.OK)
                {
                    File.WriteAllText(sfd.FileName, _engine.BuildCsv(), StorageService.Utf8NoBom);
                }
            }
        }

        private void QuitApp()
        {
            Cleanup();
            Application.Exit();
        }

        private void Cleanup()
        {
            if (_exiting) return;
            _exiting = true;
            try
            {
                _openSignal.Set();
                _openSignal.Dispose();
                _engine.FinalizeShutdown("Desktop App Closed");
                _engine.Dispose();
                _server.Dispose();
                if (_tray != null)
                {
                    _tray.Visible = false;
                    _tray.Dispose();
                }
            }
            catch { }
        }

        private static Icon LoadAppIcon()
        {
            try
            {
                Icon associated = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (associated != null) return associated;
            }
            catch { }
            return SystemIcons.Application;
        }
    }
}
