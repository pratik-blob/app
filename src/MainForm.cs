using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace WorklogDesktop
{
    public sealed class MainForm : Form
    {
        private readonly TrackerEngine _engine;
        private readonly LocalWebServer _server;
        private readonly NotifyIcon _tray;
        private readonly System.Windows.Forms.Timer _uiTimer;

        private readonly Label _statusLbl;
        private readonly Label _activeVal;
        private readonly Label _extraVal;
        private readonly Label _streakVal;
        private readonly Label _clicksVal;
        private readonly Label _currentAppLbl;
        private readonly Button _pauseBtn;

        private bool _allowClose;

        public MainForm(TrackerEngine engine, LocalWebServer server, bool startMinimized)
        {
            _engine = engine;
            _server = server;

            Text = "Worklog Desktop — Activity & Streak Tracker";
            Size = new Size(520, 360);
            MinimumSize = new Size(480, 330);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(13, 17, 23);
            ForeColor = Color.FromArgb(240, 246, 252);
            Font = new Font("Segoe UI", 9.5f);
            Icon = CreateAppIcon();

            Label titleLbl = new Label
            {
                Text = "Worklog Desktop",
                Font = new Font("Segoe UI", 16f, FontStyle.Bold),
                ForeColor = Color.FromArgb(240, 246, 252),
                Location = new Point(22, 18),
                AutoSize = true
            };
            _statusLbl = new Label
            {
                Text = "Tracking Active · Local Web UI ready",
                ForeColor = Color.FromArgb(57, 211, 83),
                Location = new Point(24, 50),
                AutoSize = true
            };

            Panel cardsPanel = new Panel { Location = new Point(22, 84), Size = new Size(460, 110) };
            _activeVal = CreateKpiBox(cardsPanel, "TODAY ACTIVE", 0, 0, Color.FromArgb(57, 211, 83));
            _extraVal = CreateKpiBox(cardsPanel, "EXTRA TIME", 116, 0, Color.FromArgb(245, 158, 11));
            _streakVal = CreateKpiBox(cardsPanel, "STREAK", 232, 0, Color.FromArgb(88, 166, 255));
            _clicksVal = CreateKpiBox(cardsPanel, "CLICKS / KEYS", 348, 0, Color.FromArgb(240, 246, 252));

            _currentAppLbl = new Label
            {
                Text = "Current: -",
                ForeColor = Color.FromArgb(139, 148, 158),
                Location = new Point(22, 206),
                Size = new Size(460, 22),
                AutoEllipsis = true
            };

            Button openBtn = new Button
            {
                Text = "Open Visual Dashboard (Heatmaps, Graphs & Settings)",
                Location = new Point(22, 238),
                Size = new Size(460, 38),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(35, 134, 54),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 10f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            openBtn.FlatAppearance.BorderSize = 0;
            openBtn.Click += delegate { OpenDashboardWindow(); };

            _pauseBtn = CreateSecondaryBtn("Pause Tracking", 22, 286, 148);
            _pauseBtn.Click += delegate { OnTogglePause(); };

            Button exportBtn = CreateSecondaryBtn("Export CSV", 178, 286, 148);
            exportBtn.Click += delegate { OnExportCsv(); };

            Button exitBtn = CreateSecondaryBtn("Quit App", 334, 286, 148);
            exitBtn.Click += delegate { QuitApp(); };

            Controls.AddRange(new Control[] { titleLbl, _statusLbl, cardsPanel, _currentAppLbl, openBtn, _pauseBtn, exportBtn, exitBtn });

            ContextMenuStrip trayMenu = new ContextMenuStrip();
            trayMenu.Items.Add("Open Visual Dashboard", null, delegate { OpenDashboardWindow(); });
            trayMenu.Items.Add("Show Control Window", null, delegate { RestoreFromTray(); });
            trayMenu.Items.Add("Pause / Resume", null, delegate { OnTogglePause(); });
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add("Quit Worklog Desktop", null, delegate { QuitApp(); });

            _tray = new NotifyIcon
            {
                Icon = CreateAppIcon(),
                Text = "Worklog Desktop (Active)",
                ContextMenuStrip = trayMenu,
                Visible = true
            };
            _tray.DoubleClick += delegate { OpenDashboardWindow(); };

            _uiTimer = new System.Windows.Forms.Timer { Interval = 1000 };
            _uiTimer.Tick += delegate { RefreshLabels(); };
            _uiTimer.Start();

            FormClosing += OnMainFormClosing;
            RefreshLabels();

            if (startMinimized)
            {
                WindowState = FormWindowState.Minimized;
                ShowInTaskbar = false;
                Hide();
            }
        }

        private Label CreateKpiBox(Control parent, string label, int x, int y, Color valColor)
        {
            Panel box = new Panel
            {
                Location = new Point(x, y),
                Size = new Size(108, 96),
                BackColor = Color.FromArgb(22, 27, 34),
                BorderStyle = BorderStyle.FixedSingle
            };
            Label l = new Label
            {
                Text = label,
                Font = new Font("Segoe UI", 7.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(139, 148, 158),
                Location = new Point(8, 10),
                Size = new Size(92, 16)
            };
            Label v = new Label
            {
                Text = "0s",
                Font = new Font("Segoe UI", 12.5f, FontStyle.Bold),
                ForeColor = valColor,
                Location = new Point(8, 36),
                Size = new Size(92, 46)
            };
            box.Controls.Add(l);
            box.Controls.Add(v);
            parent.Controls.Add(box);
            return v;
        }

        private Button CreateSecondaryBtn(string text, int x, int y, int w)
        {
            Button b = new Button
            {
                Text = text,
                Location = new Point(x, y),
                Size = new Size(w, 30),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(22, 27, 34),
                ForeColor = Color.FromArgb(240, 246, 252),
                Cursor = Cursors.Hand
            };
            b.FlatAppearance.BorderColor = Color.FromArgb(48, 54, 61);
            return b;
        }

        private void RefreshLabels()
        {
            int act, ext, clicks, keys, streak;
            _engine.GetLiveSnapshotStats(out act, out ext, out clicks, out keys, out streak);
            _activeVal.Text = FmtDur(act);
            _extraVal.Text = ext > 0 ? "+" + FmtDur(ext) : "0m";
            _streakVal.Text = streak + (streak == 1 ? " day" : " days");
            _clicksVal.Text = string.Format("{0}\n({1}k)", clicks, keys);
            _currentAppLbl.Text = string.Format("Active: {0} — {1}", _engine.CurrentApp, _engine.CurrentTitle);
        }

        private void OnTogglePause()
        {
            bool paused = _engine.TogglePause();
            _pauseBtn.Text = paused ? "Resume Tracking" : "Pause Tracking";
            _statusLbl.Text = paused ? "Paused · Tracking suspended" : "Tracking Active · Local Web UI ready";
            _statusLbl.ForeColor = paused ? Color.FromArgb(248, 81, 73) : Color.FromArgb(57, 211, 83);
            _tray.Text = paused ? "Worklog Desktop (Paused)" : "Worklog Desktop (Active)";
        }

        private void OpenDashboardWindow()
        {
            try
            {
                string url = _server.BaseUrl;
                string[] edgePaths = new[]
                {
                    @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
                    @"C:\Program Files\Microsoft\Edge\Application\msedge.exe"
                };
                foreach (string edge in edgePaths)
                {
                    if (File.Exists(edge))
                    {
                        Process.Start(new ProcessStartInfo(edge, "--app=" + url) { UseShellExecute = false });
                        return;
                    }
                }
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch
            {
            }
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
                    MessageBox.Show("Exported CSV to " + sfd.FileName, "Worklog Desktop", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
        }

        private void RestoreFromTray()
        {
            Show();
            ShowInTaskbar = true;
            WindowState = FormWindowState.Normal;
            Activate();
        }

        private void OnMainFormClosing(object sender, FormClosingEventArgs e)
        {
            if (!_allowClose && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                ShowInTaskbar = false;
                Hide();
                return;
            }
            CleanupAndExit();
        }

        private void QuitApp()
        {
            _allowClose = true;
            CleanupAndExit();
            Application.Exit();
        }

        private void CleanupAndExit()
        {
            try
            {
                if (_uiTimer != null) _uiTimer.Stop();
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

        private static string FmtDur(int sec)
        {
            int h = sec / 3600, m = (sec % 3600) / 60, s = sec % 60;
            if (h > 0) return string.Format("{0}h {1}m", h, m);
            if (m > 0) return string.Format("{0}m {1}s", m, s);
            return string.Format("{0}s", s);
        }

        private static Icon CreateAppIcon()
        {
            Bitmap bmp = new Bitmap(16, 16);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.FromArgb(13, 17, 23));
                using (Brush b1 = new SolidBrush(Color.FromArgb(14, 68, 41)))
                using (Brush b2 = new SolidBrush(Color.FromArgb(38, 166, 65)))
                using (Brush b3 = new SolidBrush(Color.FromArgb(57, 211, 83)))
                {
                    g.FillRectangle(b1, 2, 2, 5, 5);
                    g.FillRectangle(b2, 9, 2, 5, 5);
                    g.FillRectangle(b3, 2, 9, 5, 5);
                    g.FillRectangle(b2, 9, 9, 5, 5);
                }
            }
            return Icon.FromHandle(bmp.GetHicon());
        }
    }
}
