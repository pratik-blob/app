using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Reflection;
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
        private List<NoteItem> _notes;
        private List<MeetingItem> _meetings;
        private string _currentDate;
        private string _lastAppName;
        private string _lastWindowTitle;
        private bool _isIdle;
        private bool _isLocked;
        private bool _isSuspended;
        private bool _isPaused;
        private bool _disposed;

        private System.Windows.Forms.Timer _pollTimer;
        private DateTime _lastSaveUtc = DateTime.UtcNow;
        private DateTime _lastCheckUtc = DateTime.MinValue;
        private DateTime _lastUpdateCheckUtc = DateTime.MinValue;
        private DateTime _lastCalSyncUtc = DateTime.MinValue;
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
            _notes = _storage.LoadNotes();
            _meetings = _storage.LoadMeetings();

            LoadOrCreateToday();
            string nowIso = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss");
            _storage.AppendRawEvent(_currentDate, "session_start", "Worklog Started", "", "", nowIso);
            AddMilestone("Session Started", nowIso);
            _storage.AppendLog("WorklogDesktop started (v" + AppInfo.Version + ").");
        }

        public void Start(bool installHooks)
        {
            if (installHooks)
            {
                InstallInputHooks();
                SystemEvents.SessionSwitch += OnSessionSwitch;
                SystemEvents.PowerModeChanged += OnPowerModeChanged;
                SystemEvents.SessionEnding += OnSessionEnding;
                ThreadPool.QueueUserWorkItem(delegate
                {
                    Thread.Sleep(4000);
                    SyncCalendars();
                    if (_config.autoCheckUpdates) CheckUpdatesNow();
                });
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

                if (_unreadAlerts.ContainsKey(appName)) _unreadAlerts.Remove(appName);

                bool isNewLaunch = !string.IsNullOrEmpty(procKey) && _seenProcessKeys.Add(procKey);
                bool appChanged = resumed || !string.Equals(_lastAppName, appName, StringComparison.OrdinalIgnoreCase);
                bool winChanged = appChanged || !string.Equals(_lastWindowTitle, title, StringComparison.Ordinal);

                AppStats appStats;
                if (!_today.apps.TryGetValue(appName, out appStats))
                {
                    appStats = new AppStats { appName = appName, processName = procName, category = ResolveCategory(appName) };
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

        private static bool MeetingAppliesOnDate(MeetingItem m, DateTime d)
        {
            string rec = (m.recurrence ?? "once").ToLowerInvariant();
            if (rec == "daily") return true;
            if (rec == "weekly") return (int)d.DayOfWeek == m.dayOfWeek;
            if (rec == "monthly") return d.Day == m.dayOfMonth;
            return string.Equals(m.date, d.ToString("yyyy-MM-dd"), StringComparison.Ordinal);
        }

        private void CheckMeetingsAndBadges()
        {
            List<KeyValuePair<string, string>> notifications = new List<KeyValuePair<string, string>>();
            DateTime now = DateTime.Now;
            string todayStr = now.ToString("yyyy-MM-dd");

            bool checkAlerts, checkMeetings;
            int unreadWaitMins;
            lock (_lock)
            {
                checkAlerts = _config.enableUnreadAlerts;
                checkMeetings = _config.enableMeetingReminders;
                unreadWaitMins = Math.Max(1, _config.unreadAlertMinutes);
            }

            if (checkMeetings)
            {
                bool meetingsChanged = false;
                lock (_lock)
                {
                    foreach (MeetingItem m in _meetings)
                    {
                        if (!MeetingAppliesOnDate(m, now)) continue;
                        DateTime mt;
                        if (!DateTime.TryParseExact(todayStr + " " + m.time, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out mt))
                            continue;
                        double minsLeft = (mt - now).TotalMinutes;

                        if (!string.Equals(m.reminded15Date, todayStr, StringComparison.Ordinal) && minsLeft <= 15.0 && minsLeft > 5.0)
                        {
                            m.reminded15Date = todayStr;
                            meetingsChanged = true;
                            notifications.Add(new KeyValuePair<string, string>(
                                "Meeting in " + Math.Ceiling(minsLeft) + " min",
                                m.title + (!string.IsNullOrEmpty(m.app) ? " · " + m.app : "")));
                        }
                        if (!string.Equals(m.reminded5Date, todayStr, StringComparison.Ordinal) && minsLeft <= 5.0 && minsLeft > 0.0)
                        {
                            m.reminded5Date = todayStr;
                            meetingsChanged = true;
                            notifications.Add(new KeyValuePair<string, string>(
                                "Meeting in " + Math.Ceiling(minsLeft) + " min!",
                                m.title + (!string.IsNullOrEmpty(m.app) ? " · Ready in " + m.app : "")));
                        }
                        if (!string.Equals(m.remindedStartDate, todayStr, StringComparison.Ordinal) && minsLeft <= 0.0 && minsLeft >= -3.0)
                        {
                            m.remindedStartDate = todayStr;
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
                                            "You have unread messages/meetings in " + friendly + "."));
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

        public int SyncCalendars()
        {
            int added = 0;
            List<MeetingItem> imported = new List<MeetingItem>();

            // 1. Optional Classic Outlook desktop late-bound COM calendar read
            try
            {
                Type olType = Type.GetTypeFromProgID("Outlook.Application");
                if (olType != null)
                {
                    object olApp = System.Runtime.InteropServices.Marshal.GetActiveObject("Outlook.Application");
                    if (olApp != null)
                    {
                        object ns = olApp.GetType().InvokeMember("GetNamespace", BindingFlags.InvokeMethod, null, olApp, new object[] { "MAPI" });
                        object folder = ns.GetType().InvokeMember("GetDefaultFolder", BindingFlags.InvokeMethod, null, ns, new object[] { 9 }); // olFolderCalendar
                        object items = folder.GetType().InvokeMember("Items", BindingFlags.GetProperty, null, folder, null);
                        items.GetType().InvokeMember("IncludeRecurrences", BindingFlags.SetProperty, null, items, new object[] { true });
                        items.GetType().InvokeMember("Sort", BindingFlags.InvokeMethod, null, items, new object[] { "[Start]" });
                        string filter = string.Format("[Start] >= '{0}' AND [Start] <= '{1}'",
                            DateTime.Today.ToString("g"), DateTime.Today.AddDays(31).ToString("g"));
                        object restricted = items.GetType().InvokeMember("Restrict", BindingFlags.InvokeMethod, null, items, new object[] { filter });
                        int count = Convert.ToInt32(restricted.GetType().InvokeMember("Count", BindingFlags.GetProperty, null, restricted, null));
                        for (int i = 1; i <= Math.Min(count, 80); i++)
                        {
                            object appt = restricted.GetType().InvokeMember("Item", BindingFlags.InvokeMethod, null, restricted, new object[] { i });
                            string subj = Convert.ToString(appt.GetType().InvokeMember("Subject", BindingFlags.GetProperty, null, appt, null)) ?? "Meeting";
                            DateTime start = Convert.ToDateTime(appt.GetType().InvokeMember("Start", BindingFlags.GetProperty, null, appt, null));
                            imported.Add(new MeetingItem
                            {
                                id = "ol_" + start.ToString("yyyyMMddHHmm") + "_" + Math.Abs(subj.GetHashCode()),
                                date = start.ToString("yyyy-MM-dd"),
                                time = start.ToString("HH:mm"),
                                title = subj,
                                app = "Microsoft Teams",
                                recurrence = "once",
                                dayOfWeek = (int)start.DayOfWeek,
                                dayOfMonth = start.Day,
                                source = "outlook"
                            });
                        }
                    }
                }
            }
            catch { }

            // 2. Optional ICS calendar URL (Teams / Outlook / Google Calendar)
            string icsUrl;
            lock (_lock) { icsUrl = _config.icsCalendarUrl; }
            if (!string.IsNullOrWhiteSpace(icsUrl))
            {
                try
                {
                    ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | SecurityProtocolType.Tls;
                    string url = icsUrl.Trim().Replace("webcal://", "https://");
                    using (WebClient wc = new WebClient())
                    {
                        wc.Encoding = Encoding.UTF8;
                        string ics = wc.DownloadString(url);
                        imported.AddRange(ParseIcsEvents(ics));
                    }
                }
                catch { }
            }

            if (imported.Count > 0)
            {
                lock (_lock)
                {
                    _meetings.RemoveAll(delegate(MeetingItem m) { return m.source == "outlook" || m.source == "ics"; });
                    _meetings.AddRange(imported);
                    added = imported.Count;
                    _storage.SaveMeetings(_meetings);
                }
            }
            return added;
        }

        private static List<MeetingItem> ParseIcsEvents(string ics)
        {
            List<MeetingItem> list = new List<MeetingItem>();
            if (string.IsNullOrEmpty(ics)) return list;
            string unfolded = Regex.Replace(ics, @"\r?\n[ \t]", "");
            string[] blocks = unfolded.Split(new[] { "BEGIN:VEVENT" }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string blk in blocks)
            {
                int end = blk.IndexOf("END:VEVENT", StringComparison.Ordinal);
                if (end < 0) continue;
                string ev = blk.Substring(0, end);
                string summary = ExtractIcsField(ev, "SUMMARY");
                string dtStart = ExtractIcsField(ev, "DTSTART");
                string rrule = ExtractIcsField(ev, "RRULE");
                if (string.IsNullOrEmpty(summary) || string.IsNullOrEmpty(dtStart)) continue;

                DateTime dt;
                if (!TryParseIcsDate(dtStart, out dt)) continue;
                string rec = "once";
                if (rrule.IndexOf("FREQ=WEEKLY", StringComparison.OrdinalIgnoreCase) >= 0) rec = "weekly";
                else if (rrule.IndexOf("FREQ=MONTHLY", StringComparison.OrdinalIgnoreCase) >= 0) rec = "monthly";
                else if (rrule.IndexOf("FREQ=DAILY", StringComparison.OrdinalIgnoreCase) >= 0) rec = "daily";

                if (rec == "once" && dt.Date < DateTime.Today.AddDays(-7)) continue;

                list.Add(new MeetingItem
                {
                    id = "ics_" + dt.ToString("yyyyMMddHHmm") + "_" + Math.Abs(summary.GetHashCode()),
                    date = dt.ToString("yyyy-MM-dd"),
                    time = dt.ToString("HH:mm"),
                    title = summary.Replace(@"\,", ",").Replace(@"\;", ";"),
                    app = "Microsoft Teams",
                    recurrence = rec,
                    dayOfWeek = (int)dt.DayOfWeek,
                    dayOfMonth = dt.Day,
                    source = "ics"
                });
            }
            return list;
        }

        private static string ExtractIcsField(string ev, string field)
        {
            Match m = Regex.Match(ev, @"^" + field + @"(?:;[^:]*)?:(.*)$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value.Trim() : "";
        }

        private static bool TryParseIcsDate(string val, out DateTime dt)
        {
            dt = DateTime.MinValue;
            string clean = val.Trim();
            bool utc = clean.EndsWith("Z", StringComparison.OrdinalIgnoreCase);
            clean = clean.TrimEnd('Z', 'z');
            if (DateTime.TryParseExact(clean, "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
            {
                if (utc) dt = DateTime.SpecifyKind(dt, DateTimeKind.Utc).ToLocalTime();
                return true;
            }
            return DateTime.TryParseExact(clean, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out dt);
        }

        public NoteItem SaveNoteItem(string id, string title, string content, string tag, bool pinned)
        {
            string nowIso = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            lock (_lock)
            {
                NoteItem item = null;
                if (!string.IsNullOrEmpty(id))
                {
                    foreach (NoteItem n in _notes)
                    {
                        if (string.Equals(n.id, id, StringComparison.Ordinal)) { item = n; break; }
                    }
                }
                if (item == null)
                {
                    item = new NoteItem
                    {
                        id = Guid.NewGuid().ToString("N").Substring(0, 10),
                        createdAt = nowIso
                    };
                    _notes.Insert(0, item);
                }
                item.title = string.IsNullOrWhiteSpace(title) ? "Untitled Note" : title.Trim();
                item.content = content ?? "";
                item.tag = string.IsNullOrWhiteSpace(tag) ? "General" : tag.Trim();
                item.pinned = pinned;
                item.updatedAt = nowIso;
                _storage.SaveNotesList(_notes);
                return item;
            }
        }

        public void DeleteNoteItem(string id)
        {
            lock (_lock)
            {
                _notes.RemoveAll(delegate(NoteItem n) { return string.Equals(n.id, id, StringComparison.Ordinal); });
                _storage.SaveNotesList(_notes);
            }
        }

        public void AddMeeting(string dateStr, string timeStr, string title, string app, string recurrence, int dayOfWeek, int dayOfMonth)
        {
            DateTime d;
            if (!DateTime.TryParseExact(dateStr ?? "", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d))
                d = DateTime.Today;

            lock (_lock)
            {
                _meetings.Add(new MeetingItem
                {
                    id = Guid.NewGuid().ToString("N").Substring(0, 10),
                    date = d.ToString("yyyy-MM-dd"),
                    time = string.IsNullOrWhiteSpace(timeStr) ? DateTime.Now.AddMinutes(20).ToString("HH:mm") : timeStr.Trim(),
                    title = string.IsNullOrWhiteSpace(title) ? "Teams Meeting" : title.Trim(),
                    app = string.IsNullOrWhiteSpace(app) ? "Microsoft Teams" : app.Trim(),
                    recurrence = string.IsNullOrWhiteSpace(recurrence) ? "once" : recurrence.Trim().ToLowerInvariant(),
                    dayOfWeek = dayOfWeek >= 0 && dayOfWeek <= 6 ? dayOfWeek : (int)d.DayOfWeek,
                    dayOfMonth = dayOfMonth >= 1 && dayOfMonth <= 31 ? dayOfMonth : d.Day,
                    source = "manual"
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

        public void SaveNow() { lock (_lock) { _storage.SaveDaily(_today); } }
        public AppConfig GetConfigCopy() { lock (_lock) { return _json.Deserialize<AppConfig>(_json.Serialize(_config)); } }
        public string GetConfigJson() { lock (_lock) { return _json.Serialize(_config); } }

        public void UpdateConfigFromJson(string body)
        {
            Dictionary<string, object> incoming = _json.Deserialize<Dictionary<string, object>>(body);
            if (incoming == null) return;

            bool autostartChanged = false, autostartVal = false;
            bool icsChanged = false;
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
                if (incoming.ContainsKey("unreadAlertMinutes"))
                {
                    int ul = Convert.ToInt32(incoming["unreadAlertMinutes"]);
                    if (ul >= 1 && ul <= 120) _config.unreadAlertMinutes = ul;
                }
                if (incoming.ContainsKey("enableMeetingReminders")) _config.enableMeetingReminders = Convert.ToBoolean(incoming["enableMeetingReminders"]);
                if (incoming.ContainsKey("enableUnreadAlerts")) _config.enableUnreadAlerts = Convert.ToBoolean(incoming["enableUnreadAlerts"]);
                if (incoming.ContainsKey("autoCheckUpdates")) _config.autoCheckUpdates = Convert.ToBoolean(incoming["autoCheckUpdates"]);
                if (incoming.ContainsKey("icsCalendarUrl"))
                {
                    string u = (Convert.ToString(incoming["icsCalendarUrl"]) ?? "").Trim();
                    icsChanged = !string.Equals(_config.icsCalendarUrl, u, StringComparison.Ordinal);
                    _config.icsCalendarUrl = u;
                }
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
            if (icsChanged) ThreadPool.QueueUserWorkItem(delegate { SyncCalendars(); });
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
                object shortcut = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnkPath });
                Type scType = shortcut.GetType();
                scType.InvokeMember("TargetPath", BindingFlags.SetProperty, null, shortcut, new object[] { exePath });
                scType.InvokeMember("Arguments", BindingFlags.SetProperty, null, shortcut, new object[] { "--minimized" });
                scType.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, shortcut, new object[] { Path.GetDirectoryName(exePath) });
                scType.InvokeMember("Description", BindingFlags.SetProperty, null, shortcut, new object[] { "Worklog Activity Tracker" });
                scType.InvokeMember("Save", BindingFlags.InvokeMethod, null, shortcut, null);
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
                    ReminderTriggered("Update Available: v" + info.latestVersion, "Open Worklog Settings or click the banner to install.");
            }
            return info;
        }

        public string CheckUpdatesJson() { return _json.Serialize(CheckUpdatesNow()); }

        public bool StartUpdateInstall(out string errorMsg)
        {
            UpdateInfo info;
            lock (_lock) { info = _updateInfo; }
            if (info == null || !info.updateAvailable || string.IsNullOrEmpty(info.downloadUrl)) info = CheckUpdatesNow();
            if (!info.updateAvailable) { errorMsg = "Already on latest version (v" + AppInfo.Version + ")."; return false; }
            bool ok = AutoUpdater.DownloadAndLaunchInstaller(info, out errorMsg);
            if (ok && UpdateInstallRequested != null)
            {
                ThreadPool.QueueUserWorkItem(delegate { Thread.Sleep(500); if (UpdateInstallRequested != null) UpdateInstallRequested(); });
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
            List<NoteItem> notes;
            List<MeetingItem> meetings;
            List<UnreadAlert> alerts;
            string todayStr;
            bool paused = _isPaused;

            lock (_lock)
            {
                todayStr = _currentDate;
                cfg = GetConfigCopy();
                days = _storage.LoadAllDaily(_today);
                notes = new List<NoteItem>(_notes);
                meetings = new List<MeetingItem>(_meetings);
                alerts = new List<UnreadAlert>(_unreadAlerts.Values);
            }

            StreakSummary streaks = StorageService.ComputeStreaks(days, cfg.dailyGoalHours, todayStr);
            int goalSec = (int)Math.Round(cfg.dailyGoalHours * 3600.0);

            var serializedDays = new List<Dictionary<string, object>>();
            foreach (DailySummary d in days)
            {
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
                    { "activeSeconds", d.activeSeconds },
                    { "extraSeconds", Math.Max(0, d.activeSeconds - goalSec) },
                    { "idleSeconds", d.idleSeconds },
                    { "totalClicks", d.totalLeftClicks + d.totalRightClicks + d.totalMiddleClicks },
                    { "leftClicks", d.totalLeftClicks },
                    { "rightClicks", d.totalRightClicks },
                    { "middleClicks", d.totalMiddleClicks },
                    { "scrolls", d.totalScrolls },
                    { "totalKeystrokes", d.totalKeystrokes },
                    { "totalAppSwitches", d.totalAppSwitches },
                    { "topApp", StorageService.GetTopAppName(d) },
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
                { "notesList", notes },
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
            if ((utcNow - _lastCalSyncUtc).TotalMinutes >= 15)
            {
                _lastCalSyncUtc = utcNow;
                ThreadPool.QueueUserWorkItem(delegate { SyncCalendars(); });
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
