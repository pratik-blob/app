using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

namespace WorklogDesktop
{
    public sealed class TrackerEngine : IDisposable
    {
        private static readonly Regex BadgeRegex = new Regex(@"(?:^\((\d+)\)|\[(\d+)\]|(\d+)\s+unread)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly string[] CommProcesses = { "ms-teams", "Teams", "slack", "Discord", "OUTLOOK", "WhatsApp", "olk" };

        private readonly StorageService _storage;
        private readonly JavaScriptSerializer _json;
        private readonly object _lock = new object();
        private readonly HashSet<string> _seenProcessKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, UnreadAlert> _unreadAlerts = new Dictionary<string, UnreadAlert>(StringComparer.OrdinalIgnoreCase);

        private AppConfig _config;
        private DailySummary _today;
        private List<MeetingItem> _meetings;
        private string _currentDate;
        private string _lastAppName;
        private string _lastWindowTitle;
        private bool _isIdle;
        private bool _isLocked;
        private bool _isSuspended;
        private bool _isPaused;
        private bool _disposed;

        private string _timerTask = "";
        private string _timerProject = "Deep Work";
        private DateTime _timerStartedAt = DateTime.MinValue;

        private System.Windows.Forms.Timer _pollTimer;
        private DateTime _lastSaveUtc = DateTime.UtcNow;
        private DateTime _lastCheckUtc = DateTime.MinValue;
        private DateTime _lastUpdateCheckUtc = DateTime.MinValue;
        private UpdateInfo _updateInfo = new UpdateInfo();
        private bool _updateNotified;

        private IntPtr _mouseHook = IntPtr.Zero;
        private IntPtr _keyboardHook = IntPtr.Zero;
        private NativeWin32.LowLevelHookProc _mouseProc;
        private NativeWin32.LowLevelHookProc _keyboardProc;

        private int _pendingLeftClicks;
        private int _pendingRightClicks;
        private int _pendingMiddleClicks;
        private int _pendingScrolls;
        private int _pendingKeystrokes;

        public event Action<string, string> ReminderTriggered;
        public event Action UpdateInstallRequested;

        public TrackerEngine(StorageService storage)
        {
            _storage = storage;
            _json = new JavaScriptSerializer();
            _json.MaxJsonLength = 64 * 1024 * 1024;
            _config = _storage.LoadConfig();
            _meetings = _storage.LoadMeetings();

            LoadOrCreateToday();
            string nowIso = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss");
            _storage.AppendRawEvent(_currentDate, "session_start", "Worklog Started", "", "", nowIso);
            AddMilestone("Session Started", nowIso);
            _storage.AppendLog("WorklogDesktop started.");
        }

        public void Start(bool installHooks)
        {
            if (installHooks)
            {
                InstallInputHooks();
                SystemEvents.SessionSwitch += OnSessionSwitch;
                SystemEvents.PowerModeChanged += OnPowerModeChanged;
                SystemEvents.SessionEnding += OnSessionEnding;
                if (_config.autoCheckUpdates)
                {
                    ThreadPool.QueueUserWorkItem(delegate
                    {
                        Thread.Sleep(5000);
                        CheckUpdatesNow();
                    });
                }
            }

            SampleOnce();
            SaveNow();

            _pollTimer = new System.Windows.Forms.Timer();
            _pollTimer.Interval = Math.Max(500, _config.pollIntervalMs);
            _pollTimer.Tick += OnPollTick;
            _pollTimer.Start();
        }

        public void SampleOnce()
        {
            int left = Interlocked.Exchange(ref _pendingLeftClicks, 0);
            int right = Interlocked.Exchange(ref _pendingRightClicks, 0);
            int middle = Interlocked.Exchange(ref _pendingMiddleClicks, 0);
            int scrolls = Interlocked.Exchange(ref _pendingScrolls, 0);
            int keys = Interlocked.Exchange(ref _pendingKeystrokes, 0);

            DateTime now = DateTime.Now;
            string nowIso = now.ToString("yyyy-MM-ddTHH:mm:ss");
            int hour = Math.Max(0, Math.Min(23, now.Hour));
            int stepSec = Math.Max(1, _config.pollIntervalMs / 1000);
            uint idleSec = NativeWin32.GetIdleSeconds();
            bool nowIdle = _isLocked || _isSuspended || (idleSec >= (uint)Math.Max(30, _config.idleThresholdSeconds));

            lock (_lock)
            {
                _today.lastSeen = nowIso;
                HourBucket bucket = _today.hourly[hour];

                if (nowIdle)
                {
                    if (!_isIdle)
                    {
                        _isIdle = true;
                        _storage.AppendRawEvent(_currentDate, "idle_start", "Idle", "", "", nowIso);
                    }
                    _today.idleSeconds += stepSec;
                    bucket.idleSeconds += stepSec;
                    UpdateTimeline("idle", "Idle / Away", "Idle", "", nowIso, stepSec, 0, 0);
                    return;
                }

                bool resumed = false;
                if (_isIdle)
                {
                    _isIdle = false;
                    resumed = true;
                    _storage.AppendRawEvent(_currentDate, "idle_end", "Active", "", "", nowIso);
                }

                string procName, appName, title, procKey;
                GetActiveWindowInfo(out procName, out appName, out title, out procKey);
                if (string.IsNullOrEmpty(appName)) return;
                if (_config.ignoredApps != null && _config.ignoredApps.Contains(procName)) return;
                if (IsSensitiveTitle(title)) title = "(Private / Masked Window)";

                // Clear unread alert if user opened that app
                if (_unreadAlerts.ContainsKey(appName))
                {
                    _unreadAlerts.Remove(appName);
                }

                bool isNewLaunch = !string.IsNullOrEmpty(procKey) && _seenProcessKeys.Add(procKey);
                bool appChanged = resumed || !string.Equals(_lastAppName, appName, StringComparison.OrdinalIgnoreCase);
                bool winChanged = appChanged || !string.Equals(_lastWindowTitle, title, StringComparison.Ordinal);

                AppStats appStats;
                if (!_today.apps.TryGetValue(appName, out appStats))
                {
                    appStats = new AppStats
                    {
                        appName = appName,
                        processName = procName,
                        category = ResolveCategory(appName)
                    };
                    _today.apps[appName] = appStats;
                }
                if (string.IsNullOrEmpty(appStats.category)) appStats.category = ResolveCategory(appName);

                if (isNewLaunch)
                {
                    appStats.launchCount += 1;
                    _storage.AppendRawEvent(_currentDate, "app_open", appName, procName, title, nowIso);
                }

                if (appChanged)
                {
                    appStats.focusCount += 1;
                    _today.totalAppSwitches += 1;
                    bucket.switches += 1;
                    _storage.AppendRawEvent(_currentDate, "app_focus", appName, procName, title, nowIso);
                }
                else if (winChanged)
                {
                    _storage.AppendRawEvent(_currentDate, "tab_change", appName, procName, title, nowIso);
                }

                int totalClicks = left + right + middle;
                appStats.activeSeconds += stepSec;
                appStats.leftClicks += left;
                appStats.rightClicks += right;
                appStats.middleClicks += middle;
                appStats.scrolls += scrolls;
                appStats.keystrokes += keys;

                _today.activeSeconds += stepSec;
                _today.totalLeftClicks += left;
                _today.totalRightClicks += right;
                _today.totalMiddleClicks += middle;
                _today.totalScrolls += scrolls;
                _today.totalKeystrokes += keys;

                bucket.activeSeconds += stepSec;
                bucket.clicks += totalClicks;
                bucket.keystrokes += keys;

                UpdateWindowStats(appName, title, winChanged, stepSec, totalClicks, keys, nowIso);
                UpdateTimeline("app", appName, appName, title, nowIso, stepSec, totalClicks, keys);

                _lastAppName = appName;
                _lastWindowTitle = title;
            }
        }

        private string ResolveCategory(string appName)
        {
            if (_config.appCategories != null && _config.appCategories.ContainsKey(appName))
                return _config.appCategories[appName];
            return "Other";
        }

        private void CheckMeetingsAndBadges()
        {
            List<KeyValuePair<string, string>> notifications = new List<KeyValuePair<string, string>>();
            DateTime now = DateTime.Now;
            string todayStr = now.ToString("yyyy-MM-dd");

            bool checkAlerts;
            bool checkMeetings;
            int leadDefault;
            int unreadWaitMins;
            lock (_lock)
            {
                checkAlerts = _config.enableUnreadAlerts;
                checkMeetings = _config.enableMeetingReminders;
                leadDefault = Math.Max(1, _config.meetingLeadMinutes);
                unreadWaitMins = Math.Max(1, _config.unreadAlertMinutes);
            }

            if (checkMeetings)
            {
                bool meetingsChanged = false;
                lock (_lock)
                {
                    foreach (MeetingItem m in _meetings)
                    {
                        if (m.done || !string.Equals(m.date, todayStr, StringComparison.Ordinal)) continue;
                        DateTime mt;
                        if (!DateTime.TryParseExact(m.date + " " + m.time, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out mt))
                            continue;
                        double minsLeft = (mt - now).TotalMinutes;
                        int lead = m.leadMinutes > 0 ? m.leadMinutes : leadDefault;
                        if (!m.remindedLead && minsLeft <= lead && minsLeft > 0)
                        {
                            m.remindedLead = true;
                            meetingsChanged = true;
                            notifications.Add(new KeyValuePair<string, string>(
                                "Upcoming Meeting (" + Math.Ceiling(minsLeft) + "m)",
                                m.title + (!string.IsNullOrEmpty(m.app) ? " · " + m.app : "")));
                        }
                        if (!m.remindedStart && minsLeft <= 0 && minsLeft >= -5)
                        {
                            m.remindedStart = true;
                            meetingsChanged = true;
                            notifications.Add(new KeyValuePair<string, string>(
                                "Meeting Starting Now",
                                m.title + (!string.IsNullOrEmpty(m.app) ? " · Open " + m.app : "")));
                        }
                    }
                    if (meetingsChanged) _storage.SaveMeetings(_meetings);
                }
            }

            if (checkAlerts)
            {
                try
                {
                    foreach (string procName in CommProcesses)
                    {
                        Process[] procs = Process.GetProcessesByName(procName);
                        foreach (Process p in procs)
                        {
                            using (p)
                            {
                                if (p.MainWindowHandle == IntPtr.Zero) continue;
                                string wTitle = (p.MainWindowTitle ?? "").Trim();
                                if (string.IsNullOrEmpty(wTitle)) continue;

                                string friendly = (_config.appAliases != null && _config.appAliases.ContainsKey(procName)) ? _config.appAliases[procName] : procName;
                                Match m = BadgeRegex.Match(wTitle);
                                bool hasReminderWord = wTitle.IndexOf("Reminder", StringComparison.OrdinalIgnoreCase) >= 0;
                                if (!m.Success && !hasReminderWord) continue;

                                int count = 1;
                                if (m.Success)
                                {
                                    for (int gi = 1; gi < m.Groups.Count; gi++)
                                    {
                                        if (m.Groups[gi].Success) { int.TryParse(m.Groups[gi].Value, out count); break; }
                                    }
                                }

                                lock (_lock)
                                {
                                    if (string.Equals(_lastAppName, friendly, StringComparison.OrdinalIgnoreCase)) continue;
                                    UnreadAlert existing;
                                    if (!_unreadAlerts.TryGetValue(friendly, out existing))
                                    {
                                        existing = new UnreadAlert
                                        {
                                            app = friendly,
                                            count = count,
                                            title = wTitle,
                                            firstDetected = now.ToString("yyyy-MM-ddTHH:mm:ss"),
                                            reminded = false
                                        };
                                        _unreadAlerts[friendly] = existing;

                                        AppStats st;
                                        if (_today.apps.TryGetValue(friendly, out st)) st.notificationCount += 1;
                                    }
                                    else
                                    {
                                        existing.count = count;
                                        existing.title = wTitle;
                                    }

                                    DateTime firstDt;
                                    if (!existing.reminded && DateTime.TryParse(existing.firstDetected, out firstDt) && (now - firstDt).TotalMinutes >= unreadWaitMins)
                                    {
                                        existing.reminded = true;
                                        notifications.Add(new KeyValuePair<string, string>(
                                            "Unchecked " + friendly + " (" + existing.count + ")",
                                            "You have unread messages/notifications waiting in " + friendly + "."));
                                    }
                                }
                            }
                        }
                    }
                }
                catch { }
            }

            foreach (KeyValuePair<string, string> n in notifications)
            {
                if (ReminderTriggered != null) ReminderTriggered(n.Key, n.Value);
            }
        }

        public void SaveNotes(string dateStr, string notes)
        {
            lock (_lock)
            {
                if (string.Equals(dateStr, _currentDate, StringComparison.Ordinal))
                {
                    _today.notes = notes ?? "";
                    _storage.SaveDaily(_today);
                    return;
                }
                DailySummary d = _storage.LoadDaily(dateStr);
                if (d != null)
                {
                    d.notes = notes ?? "";
                    _storage.SaveDaily(d);
                }
            }
        }

        public void AddOfflineEntry(string dateStr, string title, string category, int minutes, string note)
        {
            if (minutes <= 0) return;
            lock (_lock)
            {
                DailySummary target = string.Equals(dateStr, _currentDate, StringComparison.Ordinal) ? _today : _storage.LoadDaily(dateStr);
                if (target == null)
                {
                    target = new DailySummary { date = dateStr, firstSeen = dateStr + "T09:00:00", lastSeen = dateStr + "T09:00:00" };
                    for (int h = 0; h < 24; h++) target.hourly.Add(new HourBucket { hour = h });
                }
                OfflineEntry entry = new OfflineEntry
                {
                    id = Guid.NewGuid().ToString("N").Substring(0, 10),
                    title = string.IsNullOrWhiteSpace(title) ? "Offline Work" : title.Trim(),
                    category = string.IsNullOrWhiteSpace(category) ? "Offline" : category.Trim(),
                    minutes = minutes,
                    note = note ?? "",
                    createdAt = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss")
                };
                target.offlineEntries.Add(entry);
                target.offlineSeconds += minutes * 60;
                target.timeline.Add(new TimelineEntry
                {
                    type = "offline",
                    label = entry.title + " (" + entry.category + ")",
                    app = "Offline",
                    title = entry.note,
                    start = entry.createdAt,
                    end = entry.createdAt,
                    seconds = minutes * 60
                });
                _storage.SaveDaily(target);
            }
        }

        public void DeleteOfflineEntry(string dateStr, string id)
        {
            lock (_lock)
            {
                DailySummary target = string.Equals(dateStr, _currentDate, StringComparison.Ordinal) ? _today : _storage.LoadDaily(dateStr);
                if (target == null || target.offlineEntries == null) return;
                for (int i = target.offlineEntries.Count - 1; i >= 0; i--)
                {
                    if (string.Equals(target.offlineEntries[i].id, id, StringComparison.Ordinal))
                    {
                        int sec = target.offlineEntries[i].minutes * 60;
                        target.offlineSeconds = Math.Max(0, target.offlineSeconds - sec);
                        target.offlineEntries.RemoveAt(i);
                        break;
                    }
                }
                _storage.SaveDaily(target);
            }
        }

        public void AddMeeting(string dateStr, string timeStr, string title, string app, int leadMinutes)
        {
            lock (_lock)
            {
                _meetings.Add(new MeetingItem
                {
                    id = Guid.NewGuid().ToString("N").Substring(0, 10),
                    date = string.IsNullOrWhiteSpace(dateStr) ? _currentDate : dateStr.Trim(),
                    time = string.IsNullOrWhiteSpace(timeStr) ? DateTime.Now.AddMinutes(30).ToString("HH:mm") : timeStr.Trim(),
                    title = string.IsNullOrWhiteSpace(title) ? "Team Meeting" : title.Trim(),
                    app = app ?? "Microsoft Teams",
                    leadMinutes = leadMinutes > 0 ? leadMinutes : _config.meetingLeadMinutes
                });
                _storage.SaveMeetings(_meetings);
            }
        }

        public void DeleteMeeting(string id)
        {
            lock (_lock)
            {
                _meetings.RemoveAll(delegate(MeetingItem m) { return string.Equals(m.id, id, StringComparison.Ordinal); });
                _storage.SaveMeetings(_meetings);
            }
        }

        public void ToggleMeetingDone(string id)
        {
            lock (_lock)
            {
                foreach (MeetingItem m in _meetings)
                {
                    if (string.Equals(m.id, id, StringComparison.Ordinal)) { m.done = !m.done; break; }
                }
                _storage.SaveMeetings(_meetings);
            }
        }

        public void StartTimer(string task, string project)
        {
            lock (_lock)
            {
                if (_timerStartedAt != DateTime.MinValue) StopTimerInternal();
                _timerTask = string.IsNullOrWhiteSpace(task) ? "Focus Session" : task.Trim();
                _timerProject = string.IsNullOrWhiteSpace(project) ? "General" : project.Trim();
                _timerStartedAt = DateTime.Now;
            }
        }

        public void StopTimer()
        {
            lock (_lock)
            {
                StopTimerInternal();
                _storage.SaveDaily(_today);
            }
        }

        private void StopTimerInternal()
        {
            if (_timerStartedAt == DateTime.MinValue) return;
            DateTime end = DateTime.Now;
            int sec = Math.Max(1, (int)Math.Round((end - _timerStartedAt).TotalSeconds));
            _today.clockifyEntries.Add(new ClockifyEntry
            {
                id = Guid.NewGuid().ToString("N").Substring(0, 10),
                task = _timerTask,
                project = _timerProject,
                start = _timerStartedAt.ToString("yyyy-MM-ddTHH:mm:ss"),
                end = end.ToString("yyyy-MM-ddTHH:mm:ss"),
                seconds = sec
            });
            _timerTask = "";
            _timerStartedAt = DateTime.MinValue;
        }

        public void SaveNow()
        {
            lock (_lock) { _storage.SaveDaily(_today); }
        }

        public AppConfig GetConfigCopy()
        {
            lock (_lock) { return _json.Deserialize<AppConfig>(_json.Serialize(_config)); }
        }

        public string GetConfigJson()
        {
            lock (_lock) { return _json.Serialize(_config); }
        }

        public void UpdateConfigFromJson(string body)
        {
            Dictionary<string, object> incoming = _json.Deserialize<Dictionary<string, object>>(body);
            if (incoming == null) return;

            bool autostartChanged = false, autostartVal = false;
            lock (_lock)
            {
                if (incoming.ContainsKey("dailyGoalHours"))
                {
                    double g = Convert.ToDouble(incoming["dailyGoalHours"]);
                    if (g >= 0.5 && g <= 24.0) _config.dailyGoalHours = g;
                }
                if (incoming.ContainsKey("idleThresholdSeconds"))
                {
                    int idle = Convert.ToInt32(incoming["idleThresholdSeconds"]);
                    if (idle >= 30 && idle <= 3600) _config.idleThresholdSeconds = idle;
                }
                if (incoming.ContainsKey("meetingLeadMinutes"))
                {
                    int ml = Convert.ToInt32(incoming["meetingLeadMinutes"]);
                    if (ml >= 1 && ml <= 120) _config.meetingLeadMinutes = ml;
                }
                if (incoming.ContainsKey("unreadAlertMinutes"))
                {
                    int ul = Convert.ToInt32(incoming["unreadAlertMinutes"]);
                    if (ul >= 1 && ul <= 120) _config.unreadAlertMinutes = ul;
                }
                if (incoming.ContainsKey("enableMeetingReminders")) _config.enableMeetingReminders = Convert.ToBoolean(incoming["enableMeetingReminders"]);
                if (incoming.ContainsKey("enableUnreadAlerts")) _config.enableUnreadAlerts = Convert.ToBoolean(incoming["enableUnreadAlerts"]);
                if (incoming.ContainsKey("autoCheckUpdates")) _config.autoCheckUpdates = Convert.ToBoolean(incoming["autoCheckUpdates"]);
                if (incoming.ContainsKey("heatmapTheme"))
                {
                    string t = Convert.ToString(incoming["heatmapTheme"]);
                    if (!string.IsNullOrEmpty(t)) _config.heatmapTheme = t;
                }
                if (incoming.ContainsKey("trackClicks")) _config.trackClicks = Convert.ToBoolean(incoming["trackClicks"]);
                if (incoming.ContainsKey("trackKeyCount")) _config.trackKeyCount = Convert.ToBoolean(incoming["trackKeyCount"]);
                if (incoming.ContainsKey("startWithWindows"))
                {
                    autostartVal = Convert.ToBoolean(incoming["startWithWindows"]);
                    autostartChanged = (_config.startWithWindows != autostartVal);
                    _config.startWithWindows = autostartVal;
                }
                _storage.SaveConfig(_config);
            }
            if (autostartChanged) ApplyWindowsAutostart(autostartVal);
        }

        public static void ApplyWindowsAutostart(bool enable)
        {
            try
            {
                string startupDir = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
                if (string.IsNullOrEmpty(startupDir)) return;
                string lnkPath = Path.Combine(startupDir, "WorklogDesktop.lnk");
                if (!enable) { if (File.Exists(lnkPath)) File.Delete(lnkPath); return; }

                string exePath = Process.GetCurrentProcess().MainModule.FileName;
                Type shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null) return;
                object shell = Activator.CreateInstance(shellType);
                object shortcut = shellType.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { lnkPath });
                Type scType = shortcut.GetType();
                scType.InvokeMember("TargetPath", System.Reflection.BindingFlags.SetProperty, null, shortcut, new object[] { exePath });
                scType.InvokeMember("Arguments", System.Reflection.BindingFlags.SetProperty, null, shortcut, new object[] { "--minimized" });
                scType.InvokeMember("WorkingDirectory", System.Reflection.BindingFlags.SetProperty, null, shortcut, new object[] { Path.GetDirectoryName(exePath) });
                scType.InvokeMember("Description", System.Reflection.BindingFlags.SetProperty, null, shortcut, new object[] { "Worklog Activity Tracker" });
                scType.InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, shortcut, null);
            }
            catch { }
        }

        public bool TogglePause() { _isPaused = !_isPaused; return _isPaused; }

        public UpdateInfo CheckUpdatesNow()
        {
            UpdateInfo info = AutoUpdater.CheckForUpdate();
            lock (_lock)
            {
                _updateInfo = info;
                _lastUpdateCheckUtc = DateTime.UtcNow;
            }
            if (info.updateAvailable && !_updateNotified)
            {
                _updateNotified = true;
                if (ReminderTriggered != null)
                {
                    ReminderTriggered("Update Available: v" + info.latestVersion, "Open Worklog Settings or click the banner to install.");
                }
            }
            return info;
        }

        public string CheckUpdatesJson()
        {
            return _json.Serialize(CheckUpdatesNow());
        }

        public bool StartUpdateInstall(out string errorMsg)
        {
            UpdateInfo info;
            lock (_lock) { info = _updateInfo; }
            if (info == null || !info.updateAvailable || string.IsNullOrEmpty(info.downloadUrl))
            {
                info = CheckUpdatesNow();
            }
            if (!info.updateAvailable)
            {
                errorMsg = "You are already on the latest version (v" + AppInfo.Version + ").";
                return false;
            }
            bool ok = AutoUpdater.DownloadAndLaunchInstaller(info, out errorMsg);
            if (ok && UpdateInstallRequested != null)
            {
                ThreadPool.QueueUserWorkItem(delegate
                {
                    Thread.Sleep(500);
                    if (UpdateInstallRequested != null) UpdateInstallRequested();
                });
            }
            return ok;
        }

        public string BuildCsv()
        {
            List<DailySummary> days;
            double goal;
            lock (_lock) { days = _storage.LoadAllDaily(_today); goal = _config.dailyGoalHours; }
            return StorageService.BuildCsvExport(days, goal);
        }

        public string GetDashboardPayloadJson()
        {
            List<DailySummary> days;
            AppConfig cfg;
            List<MeetingItem> meetings;
            List<UnreadAlert> alerts;
            string todayStr;
            bool paused = _isPaused;
            Dictionary<string, object> timerState;

            lock (_lock)
            {
                todayStr = _currentDate;
                cfg = GetConfigCopy();
                days = _storage.LoadAllDaily(_today);
                meetings = new List<MeetingItem>(_meetings);
                alerts = new List<UnreadAlert>(_unreadAlerts.Values);
                int elapsed = _timerStartedAt != DateTime.MinValue ? Math.Max(0, (int)(DateTime.Now - _timerStartedAt).TotalSeconds) : 0;
                timerState = new Dictionary<string, object>
                {
                    { "running", _timerStartedAt != DateTime.MinValue },
                    { "task", _timerTask },
                    { "project", _timerProject },
                    { "elapsedSeconds", elapsed }
                };
            }

            StreakSummary streaks = StorageService.ComputeStreaks(days, cfg.dailyGoalHours, todayStr);
            int goalSec = (int)Math.Round(cfg.dailyGoalHours * 3600.0);

            var serializedDays = new List<Dictionary<string, object>>();
            foreach (DailySummary d in days)
            {
                int totalSec = d.activeSeconds + d.offlineSeconds;
                var apps = new List<Dictionary<string, object>>();
                foreach (AppStats a in d.apps.Values)
                {
                    apps.Add(new Dictionary<string, object>
                    {
                        { "appName", a.appName },
                        { "category", string.IsNullOrEmpty(a.category) ? ResolveCategory(a.appName) : a.category },
                        { "launchCount", a.launchCount },
                        { "focusCount", a.focusCount },
                        { "activeSeconds", a.activeSeconds },
                        { "clicks", a.leftClicks + a.rightClicks + a.middleClicks },
                        { "keystrokes", a.keystrokes },
                        { "notificationCount", a.notificationCount }
                    });
                }
                apps.Sort(delegate(Dictionary<string, object> x, Dictionary<string, object> y) { return ((int)y["activeSeconds"]).CompareTo((int)x["activeSeconds"]); });

                var wins = new List<WindowStats>(d.windows.Values);
                wins.Sort(delegate(WindowStats x, WindowStats y) { return y.activeSeconds.CompareTo(x.activeSeconds); });
                if (wins.Count > 150) wins = wins.GetRange(0, 150);

                serializedDays.Add(new Dictionary<string, object>
                {
                    { "date", d.date },
                    { "bootTime", d.bootTime ?? "" },
                    { "firstSeen", d.firstSeen ?? "" },
                    { "lastSeen", d.lastSeen ?? "" },
                    { "shutdownTime", d.shutdownTime ?? "" },
                    { "activeSeconds", totalSec },
                    { "screenSeconds", d.activeSeconds },
                    { "offlineSeconds", d.offlineSeconds },
                    { "extraSeconds", Math.Max(0, totalSec - goalSec) },
                    { "idleSeconds", d.idleSeconds },
                    { "totalClicks", d.totalLeftClicks + d.totalRightClicks + d.totalMiddleClicks },
                    { "leftClicks", d.totalLeftClicks },
                    { "rightClicks", d.totalRightClicks },
                    { "middleClicks", d.totalMiddleClicks },
                    { "scrolls", d.totalScrolls },
                    { "totalKeystrokes", d.totalKeystrokes },
                    { "totalAppSwitches", d.totalAppSwitches },
                    { "topApp", StorageService.GetTopAppName(d) },
                    { "notes", d.notes ?? "" },
                    { "offlineEntries", d.offlineEntries ?? new List<OfflineEntry>() },
                    { "clockifyEntries", d.clockifyEntries ?? new List<ClockifyEntry>() },
                    { "apps", apps },
                    { "windows", wins },
                    { "hourly", d.hourly },
                    { "timeline", d.timeline }
                });
            }

            var payload = new Dictionary<string, object>
            {
                { "appVersion", AppInfo.Version },
                { "generatedAt", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") },
                { "todayStr", todayStr },
                { "paused", paused },
                { "goalHours", cfg.dailyGoalHours },
                { "heatmapTheme", cfg.heatmapTheme },
                { "streaks", streaks },
                { "config", cfg },
                { "updateInfo", _updateInfo },
                { "timer", timerState },
                { "meetings", meetings },
                { "unreadAlerts", alerts },
                { "days", serializedDays }
            };
            return _json.Serialize(payload);
        }

        private void OnPollTick(object sender, EventArgs e)
        {
            if (_disposed) return;

            DateTime utcNow = DateTime.UtcNow;
            if ((utcNow - _lastCheckUtc).TotalSeconds >= 15)
            {
                _lastCheckUtc = utcNow;
                CheckMeetingsAndBadges();
            }

            if (_isPaused) return;

            string today = DateTime.Now.ToString("yyyy-MM-dd");
            if (!string.Equals(today, _currentDate, StringComparison.Ordinal))
            {
                lock (_lock)
                {
                    _storage.SaveDaily(_today);
                    _seenProcessKeys.Clear();
                    _lastAppName = null;
                    _lastWindowTitle = null;
                    LoadOrCreateToday();
                    AddMilestone("Day Rollover", DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss"));
                }
            }

            SampleOnce();

            if ((utcNow - _lastSaveUtc).TotalSeconds >= Math.Max(5, _config.saveIntervalSeconds))
            {
                SaveNow();
                _lastSaveUtc = utcNow;
            }
            if (_config.autoCheckUpdates && _lastUpdateCheckUtc != DateTime.MinValue && (utcNow - _lastUpdateCheckUtc).TotalHours >= 6)
            {
                _lastUpdateCheckUtc = utcNow;
                ThreadPool.QueueUserWorkItem(delegate { CheckUpdatesNow(); });
            }
        }

        private void LoadOrCreateToday()
        {
            _currentDate = DateTime.Now.ToString("yyyy-MM-dd");
            DailySummary loaded = _storage.LoadDaily(_currentDate);
            DateTime bootTime = NativeWin32.GetSystemBootTime();
            string nowIso = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss");

            if (loaded == null)
            {
                loaded = new DailySummary { date = _currentDate, bootTime = bootTime.ToString("yyyy-MM-ddTHH:mm:ss"), firstSeen = nowIso, lastSeen = nowIso };
                for (int h = 0; h < 24; h++) loaded.hourly.Add(new HourBucket { hour = h });
                if (bootTime.Date == DateTime.Now.Date)
                    loaded.timeline.Add(new TimelineEntry { type = "event", label = "Laptop Booted", app = "", title = "", start = loaded.bootTime, end = loaded.bootTime });
            }
            else
            {
                if (loaded.apps == null) loaded.apps = new Dictionary<string, AppStats>(StringComparer.OrdinalIgnoreCase);
                if (loaded.windows == null) loaded.windows = new Dictionary<string, WindowStats>();
                if (loaded.offlineEntries == null) loaded.offlineEntries = new List<OfflineEntry>();
                if (loaded.clockifyEntries == null) loaded.clockifyEntries = new List<ClockifyEntry>();
                if (loaded.notes == null) loaded.notes = "";
                if (loaded.hourly == null || loaded.hourly.Count != 24)
                {
                    loaded.hourly = new List<HourBucket>();
                    for (int h = 0; h < 24; h++) loaded.hourly.Add(new HourBucket { hour = h });
                }
                if (loaded.timeline == null) loaded.timeline = new List<TimelineEntry>();
                loaded.shutdownTime = null;
            }
            _today = loaded;
        }

        private void InstallInputHooks()
        {
            using (Process curProcess = Process.GetCurrentProcess())
            using (ProcessModule curModule = curProcess.MainModule)
            {
                IntPtr hMod = NativeWin32.GetModuleHandle(curModule != null ? curModule.ModuleName : null);
                _mouseProc = MouseHookCallback;
                _mouseHook = NativeWin32.SetWindowsHookEx(NativeWin32.WH_MOUSE_LL, _mouseProc, hMod, 0);
                _keyboardProc = KeyboardHookCallback;
                _keyboardHook = NativeWin32.SetWindowsHookEx(NativeWin32.WH_KEYBOARD_LL, _keyboardProc, hMod, 0);
            }
        }

        private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && !_isPaused && _config.trackClicks)
            {
                int msg = wParam.ToInt32();
                if (msg == NativeWin32.WM_LBUTTONDOWN) Interlocked.Increment(ref _pendingLeftClicks);
                else if (msg == NativeWin32.WM_RBUTTONDOWN) Interlocked.Increment(ref _pendingRightClicks);
                else if (msg == NativeWin32.WM_MBUTTONDOWN) Interlocked.Increment(ref _pendingMiddleClicks);
                else if (msg == NativeWin32.WM_MOUSEWHEEL || msg == NativeWin32.WM_MOUSEHWHEEL) Interlocked.Increment(ref _pendingScrolls);
            }
            return NativeWin32.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
        }

        private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && !_isPaused && _config.trackKeyCount)
            {
                int msg = wParam.ToInt32();
                if (msg == NativeWin32.WM_KEYDOWN || msg == NativeWin32.WM_SYSKEYDOWN) Interlocked.Increment(ref _pendingKeystrokes);
            }
            return NativeWin32.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
        }

        private void GetActiveWindowInfo(out string procName, out string appName, out string title, out string procKey)
        {
            procName = ""; appName = ""; title = ""; procKey = "";
            IntPtr hwnd = NativeWin32.GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return;

            StringBuilder sb = new StringBuilder(512);
            NativeWin32.GetWindowText(hwnd, sb, sb.Capacity);
            title = sb.ToString().Trim();

            uint pid;
            NativeWin32.GetWindowThreadProcessId(hwnd, out pid);
            if (pid == 0) return;

            uint realPid = pid;
            try
            {
                using (Process p = Process.GetProcessById((int)pid))
                {
                    procName = p.ProcessName;
                    if (string.Equals(procName, "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
                    {
                        uint child = NativeWin32.FindRealChildPid(hwnd, pid);
                        if (child != 0) realPid = child;
                    }
                }
                using (Process rp = Process.GetProcessById((int)realPid))
                {
                    procName = rp.ProcessName;
                    string startStamp;
                    try { startStamp = rp.StartTime.ToString("yyyyMMddHHmmss"); }
                    catch { startStamp = realPid.ToString(); }
                    procKey = procName + ":" + realPid + ":" + startStamp;
                }
            }
            catch { return; }

            appName = (_config.appAliases != null && _config.appAliases.ContainsKey(procName)) ? _config.appAliases[procName] : procName;
        }

        private bool IsSensitiveTitle(string title)
        {
            if (string.IsNullOrEmpty(title) || _config.ignoredTitleKeywords == null) return false;
            foreach (string kw in _config.ignoredTitleKeywords)
            {
                if (!string.IsNullOrEmpty(kw) && title.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }

        private void UpdateWindowStats(string appName, string title, bool changed, int stepSec, int clicks, int keys, string nowIso)
        {
            string cleanTitle = string.IsNullOrEmpty(title) ? "(Untitled)" : title;
            if (cleanTitle.Length > 160) cleanTitle = cleanTitle.Substring(0, 157) + "...";
            string key = appName + "\t" + cleanTitle;

            WindowStats ws;
            if (!_today.windows.TryGetValue(key, out ws))
            {
                if (_today.windows.Count >= 800) key = appName + "\t(Other windows)";
                if (!_today.windows.TryGetValue(key, out ws))
                {
                    ws = new WindowStats { appName = appName, title = cleanTitle, firstSeen = nowIso, lastSeen = nowIso };
                    _today.windows[key] = ws;
                }
            }
            if (changed) ws.focusCount += 1;
            ws.activeSeconds += stepSec;
            ws.clicks += clicks;
            ws.keystrokes += keys;
            ws.lastSeen = nowIso;
        }

        private void UpdateTimeline(string type, string label, string app, string title, string nowIso, int stepSec, int clicks, int keys)
        {
            if (_today.timeline.Count > 0)
            {
                TimelineEntry last = _today.timeline[_today.timeline.Count - 1];
                if (string.Equals(last.type, type, StringComparison.Ordinal) && string.Equals(last.app, app, StringComparison.OrdinalIgnoreCase))
                {
                    last.end = nowIso;
                    last.seconds += stepSec;
                    last.clicks += clicks;
                    last.keystrokes += keys;
                    if (!string.IsNullOrEmpty(title)) last.title = title;
                    return;
                }
            }
            _today.timeline.Add(new TimelineEntry { type = type, label = label, app = app, title = title, start = nowIso, end = nowIso, seconds = stepSec, clicks = clicks, keystrokes = keys });
        }

        private void AddMilestone(string label, string nowIso)
        {
            _today.timeline.Add(new TimelineEntry { type = "event", label = label, app = "", title = "", start = nowIso, end = nowIso, seconds = 0 });
        }

        private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            string nowIso = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss");
            lock (_lock)
            {
                if (e.Reason == SessionSwitchReason.SessionLock) { _isLocked = true; AddMilestone("Screen Locked", nowIso); SaveNow(); }
                else if (e.Reason == SessionSwitchReason.SessionUnlock) { _isLocked = false; AddMilestone("Screen Unlocked", nowIso); }
            }
        }

        private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            string nowIso = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss");
            lock (_lock)
            {
                if (e.Mode == PowerModes.Suspend) { _isSuspended = true; AddMilestone("Laptop Sleep", nowIso); SaveNow(); }
                else if (e.Mode == PowerModes.Resume) { _isSuspended = false; AddMilestone("Laptop Woke Up", nowIso); }
            }
        }

        private void OnSessionEnding(object sender, SessionEndingEventArgs e) { FinalizeShutdown("Laptop Shutdown / Logoff"); }

        public void FinalizeShutdown(string label)
        {
            if (_disposed) return;
            string nowIso = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss");
            lock (_lock)
            {
                StopTimerInternal();
                _today.lastSeen = nowIso;
                _today.shutdownTime = nowIso;
                AddMilestone(label, nowIso);
                _storage.SaveDaily(_today);
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                if (_pollTimer != null) _pollTimer.Stop();
                if (_mouseHook != IntPtr.Zero) NativeWin32.UnhookWindowsHookEx(_mouseHook);
                if (_keyboardHook != IntPtr.Zero) NativeWin32.UnhookWindowsHookEx(_keyboardHook);
                SystemEvents.SessionSwitch -= OnSessionSwitch;
                SystemEvents.PowerModeChanged -= OnPowerModeChanged;
                SystemEvents.SessionEnding -= OnSessionEnding;
            }
            catch { }
        }
    }
}
