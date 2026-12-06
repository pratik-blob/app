using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace WorklogDesktop
{
    public sealed class StorageService
    {
        public static readonly Encoding Utf8NoBom = new UTF8Encoding(false);
        private readonly string _dataDir;
        private readonly string _configPath;
        private readonly string _meetingsPath;
        private readonly JavaScriptSerializer _json;

        public string DataDir { get { return _dataDir; } }
        public string ConfigPath { get { return _configPath; } }

        public StorageService(string dataDir, string configPath)
        {
            _dataDir = dataDir;
            _configPath = configPath;
            _meetingsPath = Path.Combine(_dataDir, "meetings.json");
            _json = new JavaScriptSerializer();
            _json.MaxJsonLength = 64 * 1024 * 1024;
            EnsureDirs();
        }

        public void EnsureDirs()
        {
            Directory.CreateDirectory(_dataDir);
            Directory.CreateDirectory(Path.Combine(_dataDir, "daily"));
            Directory.CreateDirectory(Path.Combine(_dataDir, "raw"));
        }

        public AppConfig LoadConfig()
        {
            AppConfig cfg = new AppConfig();
            cfg.dataDir = _dataDir;
            if (!File.Exists(_configPath))
            {
                SaveConfig(cfg);
                return cfg;
            }
            try
            {
                string raw = File.ReadAllText(_configPath, Encoding.UTF8).TrimStart('\uFEFF');
                AppConfig parsed = _json.Deserialize<AppConfig>(raw);
                if (parsed != null)
                {
                    AppConfig defaults = new AppConfig();
                    if (string.IsNullOrEmpty(parsed.dataDir)) parsed.dataDir = _dataDir;
                    if (parsed.pollIntervalMs < 500) parsed.pollIntervalMs = 1000;
                    if (parsed.idleThresholdSeconds < 30) parsed.idleThresholdSeconds = 180;
                    if (parsed.saveIntervalSeconds < 5) parsed.saveIntervalSeconds = 10;
                    if (parsed.dailyGoalHours <= 0) parsed.dailyGoalHours = 4.0;
                    if (parsed.meetingLeadMinutes <= 0) parsed.meetingLeadMinutes = 10;
                    if (parsed.unreadAlertMinutes <= 0) parsed.unreadAlertMinutes = 5;
                    if (string.IsNullOrEmpty(parsed.heatmapTheme)) parsed.heatmapTheme = "anime-gear5";
                    if (parsed.preferredPort <= 0) parsed.preferredPort = 48210;
                    if (parsed.ignoredApps == null) parsed.ignoredApps = defaults.ignoredApps;
                    if (parsed.ignoredTitleKeywords == null) parsed.ignoredTitleKeywords = defaults.ignoredTitleKeywords;
                    if (parsed.appAliases == null) parsed.appAliases = defaults.appAliases;
                    if (parsed.appCategories == null) parsed.appCategories = defaults.appCategories;
                    return parsed;
                }
            }
            catch { }
            return cfg;
        }

        public void SaveConfig(AppConfig cfg)
        {
            try
            {
                string dir = Path.GetDirectoryName(_configPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(_configPath, _json.Serialize(cfg), Utf8NoBom);
            }
            catch { }
        }

        public List<MeetingItem> LoadMeetings()
        {
            if (!File.Exists(_meetingsPath)) return new List<MeetingItem>();
            try
            {
                string raw = File.ReadAllText(_meetingsPath, Encoding.UTF8).TrimStart('\uFEFF');
                List<MeetingItem> list = _json.Deserialize<List<MeetingItem>>(raw);
                return list ?? new List<MeetingItem>();
            }
            catch
            {
                return new List<MeetingItem>();
            }
        }

        public void SaveMeetings(List<MeetingItem> list)
        {
            try
            {
                File.WriteAllText(_meetingsPath, _json.Serialize(list ?? new List<MeetingItem>()), Utf8NoBom);
            }
            catch { }
        }

        public string GetDailyPath(string dateStr)
        {
            return Path.Combine(_dataDir, "daily", dateStr + ".json");
        }

        public string GetRawPath(string dateStr)
        {
            return Path.Combine(_dataDir, "raw", dateStr + ".jsonl");
        }

        public void AppendRawEvent(string dateStr, string eventType, string app, string proc, string title, string tsIso)
        {
            try
            {
                var payload = new Dictionary<string, object>();
                payload["ts"] = tsIso;
                payload["event"] = eventType;
                payload["app"] = app ?? "";
                payload["proc"] = proc ?? "";
                payload["title"] = title ?? "";
                File.AppendAllText(GetRawPath(dateStr), _json.Serialize(payload) + Environment.NewLine, Utf8NoBom);
            }
            catch { }
        }

        public void SaveDaily(DailySummary summary)
        {
            if (summary == null || string.IsNullOrEmpty(summary.date)) return;
            try
            {
                string path = GetDailyPath(summary.date);
                string tmp = path + ".tmp";
                File.WriteAllText(tmp, _json.Serialize(summary), Utf8NoBom);
                if (File.Exists(path)) File.Delete(path);
                File.Move(tmp, path);
            }
            catch { }
        }

        public DailySummary LoadDaily(string dateStr)
        {
            string path = GetDailyPath(dateStr);
            if (!File.Exists(path)) return null;
            try
            {
                string raw = File.ReadAllText(path, Encoding.UTF8).TrimStart('\uFEFF');
                DailySummary ds = _json.Deserialize<DailySummary>(raw);
                if (ds != null)
                {
                    if (ds.offlineEntries == null) ds.offlineEntries = new List<OfflineEntry>();
                    if (ds.clockifyEntries == null) ds.clockifyEntries = new List<ClockifyEntry>();
                    if (ds.notes == null) ds.notes = "";
                }
                return ds;
            }
            catch
            {
                return null;
            }
        }

        public List<DailySummary> LoadAllDaily(DailySummary liveToday)
        {
            var map = new SortedDictionary<string, DailySummary>(StringComparer.Ordinal);
            string dailyDir = Path.Combine(_dataDir, "daily");
            if (Directory.Exists(dailyDir))
            {
                foreach (string file in Directory.GetFiles(dailyDir, "????-??-??.json"))
                {
                    try
                    {
                        string raw = File.ReadAllText(file, Encoding.UTF8).TrimStart('\uFEFF');
                        DailySummary ds = _json.Deserialize<DailySummary>(raw);
                        if (ds != null && !string.IsNullOrEmpty(ds.date))
                        {
                            if (ds.offlineEntries == null) ds.offlineEntries = new List<OfflineEntry>();
                            if (ds.clockifyEntries == null) ds.clockifyEntries = new List<ClockifyEntry>();
                            if (ds.notes == null) ds.notes = "";
                            map[ds.date] = ds;
                        }
                    }
                    catch { }
                }
            }
            if (liveToday != null && !string.IsNullOrEmpty(liveToday.date))
            {
                map[liveToday.date] = liveToday;
            }
            return new List<DailySummary>(map.Values);
        }

        public void AppendLog(string message)
        {
            try
            {
                string line = string.Format("[{0}] {1}{2}", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), message, Environment.NewLine);
                File.AppendAllText(Path.Combine(_dataDir, "desktop.log"), line, Utf8NoBom);
            }
            catch { }
        }

        public static StreakSummary ComputeStreaks(List<DailySummary> days, double goalHours, string todayStr)
        {
            StreakSummary result = new StreakSummary();
            HashSet<string> activeDates = new HashSet<string>(StringComparer.Ordinal);
            HashSet<string> goalDates = new HashSet<string>(StringComparer.Ordinal);
            int goalSec = (int)Math.Round(goalHours * 3600.0);

            foreach (DailySummary d in days)
            {
                int totalSec = d.activeSeconds + d.offlineSeconds;
                if (totalSec >= 60) activeDates.Add(d.date);
                if (totalSec >= goalSec) goalDates.Add(d.date);
            }

            result.activeDaysCount = activeDates.Count;
            result.activity = CalcStreakPair(activeDates, todayStr);
            result.goal = CalcStreakPair(goalDates, todayStr);
            return result;
        }

        private static StreakPair CalcStreakPair(HashSet<string> dateSet, string todayStr)
        {
            StreakPair pair = new StreakPair();
            if (dateSet.Count == 0) return pair;

            List<string> sorted = new List<string>(dateSet);
            sorted.Sort(StringComparer.Ordinal);

            int longest = 0, run = 0;
            DateTime prev = DateTime.MinValue;
            foreach (string s in sorted)
            {
                DateTime cur;
                if (!DateTime.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out cur)) continue;
                if (prev != DateTime.MinValue && (int)(cur - prev).TotalDays == 1) run++;
                else run = 1;
                if (run > longest) longest = run;
                prev = cur;
            }
            pair.longest = longest;

            DateTime refDate;
            if (!DateTime.TryParseExact(todayStr, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out refDate))
                refDate = DateTime.Today;

            DateTime cursor = DateTime.MinValue;
            if (dateSet.Contains(refDate.ToString("yyyy-MM-dd"))) cursor = refDate;
            else if (dateSet.Contains(refDate.AddDays(-1).ToString("yyyy-MM-dd"))) cursor = refDate.AddDays(-1);

            int current = 0;
            while (cursor != DateTime.MinValue && dateSet.Contains(cursor.ToString("yyyy-MM-dd")))
            {
                current++;
                cursor = cursor.AddDays(-1);
            }
            pair.current = current;
            return pair;
        }

        public static string BuildCsvExport(List<DailySummary> days, double goalHours)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("Date,BootTime,FirstSeen,LastSeen,ShutdownTime,ActiveSeconds,OfflineSeconds,TotalSeconds,ExtraSeconds,IdleSeconds,TotalClicks,Keystrokes,AppSwitches,TopApp,Notes");
            int goalSec = (int)Math.Round(goalHours * 3600.0);
            foreach (DailySummary d in days)
            {
                int clicks = d.totalLeftClicks + d.totalRightClicks + d.totalMiddleClicks;
                int total = d.activeSeconds + d.offlineSeconds;
                int extra = Math.Max(0, total - goalSec);
                string topApp = GetTopAppName(d);
                sb.AppendLine(string.Format(
                    "{0},{1},{2},{3},{4},{5},{6},{7},{8},{9},{10},{11},{12},\"{13}\",\"{14}\"",
                    d.date, d.bootTime ?? "", d.firstSeen ?? "", d.lastSeen ?? "", d.shutdownTime ?? "",
                    d.activeSeconds, d.offlineSeconds, total, extra, d.idleSeconds,
                    clicks, d.totalKeystrokes, d.totalAppSwitches,
                    topApp.Replace("\"", "\"\""), (d.notes ?? "").Replace("\r", " ").Replace("\n", " ").Replace("\"", "\"\"")
                ));
            }
            return sb.ToString();
        }

        public static string GetTopAppName(DailySummary d)
        {
            if (d == null || d.apps == null || d.apps.Count == 0) return "-";
            string best = "-";
            int bestSec = -1;
            foreach (AppStats a in d.apps.Values)
            {
                if (a.activeSeconds > bestSec) { bestSec = a.activeSeconds; best = a.appName; }
            }
            return best;
        }
    }
}
