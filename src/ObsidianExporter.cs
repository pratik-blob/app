using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace WorklogDesktop
{
    public static class ObsidianExporter
    {
        private static readonly string[] MonthShort = { "Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec" };

        private static string[] GetPalette(string theme)
        {
            if (string.Equals(theme, "github-green", StringComparison.OrdinalIgnoreCase))
                return new[] { "#18181b", "#0e4429", "#006d32", "#26a641", "#39d353" };
            if (string.Equals(theme, "ocean-blue", StringComparison.OrdinalIgnoreCase))
                return new[] { "#18181b", "#0c4a6e", "#0369a1", "#0284c7", "#38bdf8" };
            return new[] { "#18181b", "#3b1d6e", "#5b21b6", "#7c3aed", "#a855f7" };
        }

        public static int ExportVault(string vaultPath, List<DailySummary> days, AppConfig cfg)
        {
            if (string.IsNullOrWhiteSpace(vaultPath)) return 0;
            Directory.CreateDirectory(vaultPath);
            string dailyDir = Path.Combine(vaultPath, "Daily");
            string monthlyDir = Path.Combine(vaultPath, "Monthly");
            Directory.CreateDirectory(dailyDir);
            Directory.CreateDirectory(monthlyDir);

            string[] palette = GetPalette(cfg.heatmapTheme);
            string todayStr = DateTime.Now.ToString("yyyy-MM-dd");
            var dayMap = new Dictionary<string, DailySummary>(StringComparer.Ordinal);
            foreach (DailySummary d in days) dayMap[d.date] = d;

            foreach (DailySummary d in days)
            {
                WriteIfChanged(Path.Combine(dailyDir, d.date + ".md"), BuildDailyMd(d, cfg, palette));
            }

            var months = new SortedDictionary<string, List<DailySummary>>(StringComparer.Ordinal);
            string curMonth = todayStr.Substring(0, 7);
            months[curMonth] = new List<DailySummary>();
            foreach (DailySummary d in days)
            {
                string mk = d.date.Substring(0, 7);
                if (!months.ContainsKey(mk)) months[mk] = new List<DailySummary>();
                months[mk].Add(d);
            }

            foreach (KeyValuePair<string, List<DailySummary>> kv in months)
            {
                WriteIfChanged(Path.Combine(monthlyDir, kv.Key + ".md"), BuildMonthlyMd(kv.Key, kv.Value, dayMap, cfg, palette));
            }

            WriteIfChanged(Path.Combine(vaultPath, "Dashboard.md"), BuildDashboardMd(days, dayMap, months, cfg, palette, todayStr));
            return days.Count;
        }

        private static string BuildDashboardMd(
            List<DailySummary> days,
            Dictionary<string, DailySummary> dayMap,
            SortedDictionary<string, List<DailySummary>> months,
            AppConfig cfg,
            string[] palette,
            string todayStr)
        {
            StreakSummary streaks = StorageService.ComputeStreaks(days, cfg.dailyGoalHours, todayStr);
            int goalSec = (int)Math.Round(cfg.dailyGoalHours * 3600.0);
            int totalAct = 0, totalExt = 0, totalClicks = 0;
            foreach (DailySummary d in days)
            {
                totalAct += d.activeSeconds;
                totalExt += Math.Max(0, d.activeSeconds - goalSec);
                totalClicks += d.totalLeftClicks + d.totalRightClicks + d.totalMiddleClicks;
            }
            DailySummary today = dayMap.ContainsKey(todayStr) ? dayMap[todayStr] : null;
            int todaySec = today != null ? today.activeSeconds : 0;
            int todayExt = Math.Max(0, todaySec - goalSec);

            StringBuilder sb = new StringBuilder();
            sb.AppendLine("---");
            sb.AppendLine("cssclasses: [worklog-wide]");
            sb.AppendLine(string.Format("updated: \"{0}\"", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")));
            sb.AppendLine(string.Format("current_streak: {0}", streaks.activity.current));
            sb.AppendLine(string.Format("longest_streak: {0}", streaks.activity.longest));
            sb.AppendLine("tags: [worklog, dashboard]");
            sb.AppendLine("---");
            sb.AppendLine();
            sb.AppendLine("# Worklog & Activity Dashboard");
            sb.AppendLine();
            sb.AppendLine(string.Format(
                "- **Current Streak:** {0} day(s) (Best: {1} · Goal Streak: {2}d 🔥)  \n- **Today Active:** {3} (Extra: +{4})  \n- **All-Time:** {5} across {6} active days ({7:N0} clicks)",
                streaks.activity.current, streaks.activity.longest, streaks.goal.current,
                FmtDur(todaySec), FmtDur(todayExt), FmtDur(totalAct), streaks.activeDaysCount, totalClicks));
            sb.AppendLine();
            sb.AppendLine("## Contribution Heatmap (Last 52 Weeks)");
            sb.AppendLine();
            sb.AppendLine(BuildHeatmapSvg(dayMap, todayStr, cfg.dailyGoalHours, palette));
            sb.AppendLine();
            sb.AppendLine("## Monthly Reports");
            sb.AppendLine();
            sb.AppendLine("| Month | Active Days | Active Time | Extra Time | Clicks |");
            sb.AppendLine("| --- | ---: | ---: | ---: | ---: |");
            List<string> mKeys = new List<string>(months.Keys);
            mKeys.Reverse();
            foreach (string mk in mKeys)
            {
                int ms = 0, me = 0, mc = 0, md = 0;
                foreach (DailySummary d in months[mk])
                {
                    ms += d.activeSeconds;
                    me += Math.Max(0, d.activeSeconds - goalSec);
                    mc += d.totalLeftClicks + d.totalRightClicks + d.totalMiddleClicks;
                    if (d.activeSeconds >= 60) md++;
                }
                sb.AppendLine(string.Format("| [{0}](Monthly/{0}.md) | {1} | **{2}** | {3} | {4:N0} |",
                    mk, md, FmtDur(ms), me > 0 ? "+" + FmtDur(me) : "—", mc));
            }
            sb.AppendLine();
            sb.AppendLine("## Recent Daily Reports");
            sb.AppendLine();
            sb.AppendLine("| Date | Boot | Last / Off | Active | Extra | Idle | Clicks | Keystrokes | Top App |");
            sb.AppendLine("| --- | --- | --- | ---: | ---: | ---: | ---: | ---: | --- |");
            for (int i = days.Count - 1; i >= Math.Max(0, days.Count - 14); i--)
            {
                DailySummary d = days[i];
                int ext = Math.Max(0, d.activeSeconds - goalSec);
                int clicks = d.totalLeftClicks + d.totalRightClicks + d.totalMiddleClicks;
                sb.AppendLine(string.Format("| [{0}](Daily/{0}.md) | {1} | {2} | **{3}** | {4} | {5} | {6:N0} | {7:N0} | {8} |",
                    d.date, FmtTime(d.bootTime), !string.IsNullOrEmpty(d.shutdownTime) ? FmtTime(d.shutdownTime) + " (off)" : FmtTime(d.lastSeen),
                    FmtDur(d.activeSeconds), ext > 0 ? "+" + FmtDur(ext) : "—", FmtDur(d.idleSeconds),
                    clicks, d.totalKeystrokes, EscapeCell(StorageService.GetTopAppName(d))));
            }
            return sb.ToString();
        }

        private static string BuildMonthlyMd(string monthStr, List<DailySummary> monthDays, Dictionary<string, DailySummary> dayMap, AppConfig cfg, string[] palette)
        {
            string[] parts = monthStr.Split('-');
            int year = int.Parse(parts[0]);
            int month = int.Parse(parts[1]);
            int daysInMonth = DateTime.DaysInMonth(year, month);
            int goalSec = (int)Math.Round(cfg.dailyGoalHours * 3600.0);

            StringBuilder sb = new StringBuilder();
            sb.AppendLine("---");
            sb.AppendLine("cssclasses: [worklog-wide]");
            sb.AppendLine(string.Format("month: {0}", monthStr));
            sb.AppendLine("tags: [worklog, monthly]");
            sb.AppendLine("---");
            sb.AppendLine();
            sb.AppendLine(string.Format("# Monthly Report — {0}", monthStr));
            sb.AppendLine();
            sb.AppendLine("[← Back to Dashboard](../Dashboard.md)");
            sb.AppendLine();
            sb.AppendLine("## Streak Strip");
            sb.AppendLine();
            sb.Append("<div style=\"display:flex;flex-wrap:wrap;gap:5px;padding:12px;border-radius:10px;background:#0d1117;border:1px solid #30363d;\">");
            for (int d = 1; d <= daysInMonth; d++)
            {
                string ymd = string.Format("{0}-{1:D2}", monthStr, d);
                DailySummary ds = dayMap.ContainsKey(ymd) ? dayMap[ymd] : null;
                int lvl = GetLevel(ds != null ? ds.activeSeconds : 0, cfg.dailyGoalHours);
                string bg = palette[lvl];
                sb.AppendFormat("<span title=\"{0}: {1}\" style=\"display:inline-flex;align-items:center;justify-content:center;width:25px;height:25px;border-radius:5px;background:{2};color:#fff;font-size:11px;font-weight:600;\">{3:D2}</span>",
                    ymd, ds != null ? FmtDur(ds.activeSeconds) : "No activity", bg, d);
            }
            sb.AppendLine("</div>");
            sb.AppendLine();
            sb.AppendLine("## Daily Breakdown");
            sb.AppendLine();
            sb.AppendLine("| Date | Boot | Last / Off | Active | Extra | Idle | Clicks | Top App |");
            sb.AppendLine("| --- | --- | --- | ---: | ---: | ---: | ---: | --- |");
            for (int i = monthDays.Count - 1; i >= 0; i--)
            {
                DailySummary d = monthDays[i];
                int ext = Math.Max(0, d.activeSeconds - goalSec);
                int clicks = d.totalLeftClicks + d.totalRightClicks + d.totalMiddleClicks;
                sb.AppendLine(string.Format("| [{0}](../Daily/{0}.md) | {1} | {2} | **{3}** | {4} | {5} | {6:N0} | {7} |",
                    d.date, FmtTime(d.bootTime), !string.IsNullOrEmpty(d.shutdownTime) ? FmtTime(d.shutdownTime) : FmtTime(d.lastSeen),
                    FmtDur(d.activeSeconds), ext > 0 ? "+" + FmtDur(ext) : "—", FmtDur(d.idleSeconds),
                    clicks, EscapeCell(StorageService.GetTopAppName(d))));
            }
            return sb.ToString();
        }

        private static string BuildDailyMd(DailySummary d, AppConfig cfg, string[] palette)
        {
            int goalSec = (int)Math.Round(cfg.dailyGoalHours * 3600.0);
            int ext = Math.Max(0, d.activeSeconds - goalSec);
            int clicks = d.totalLeftClicks + d.totalRightClicks + d.totalMiddleClicks;

            StringBuilder sb = new StringBuilder();
            sb.AppendLine("---");
            sb.AppendLine("cssclasses: [worklog-wide]");
            sb.AppendLine(string.Format("date: {0}", d.date));
            sb.AppendLine(string.Format("active_minutes: {0}", d.activeSeconds / 60));
            sb.AppendLine(string.Format("extra_minutes: {0}", ext / 60));
            sb.AppendLine("tags: [worklog, daily]");
            sb.AppendLine("---");
            sb.AppendLine();
            sb.AppendLine(string.Format("# Daily Worklog — {0}", d.date));
            sb.AppendLine();
            sb.AppendLine(string.Format("[Dashboard](../Dashboard.md) · [Monthly ({0})](../Monthly/{0}.md)", d.date.Substring(0, 7)));
            sb.AppendLine();
            sb.AppendLine(string.Format("- **Boot:** `{0}` · **Last Seen:** `{1}` · **Shutdown:** `{2}`",
                d.bootTime ?? "-", d.lastSeen ?? "-", !string.IsNullOrEmpty(d.shutdownTime) ? d.shutdownTime : "Running"));
            sb.AppendLine(string.Format("- **Active:** **{0}** · **Extra:** {1} · **Idle:** {2} · **Clicks:** {3:N0} · **Keys:** {4:N0}",
                FmtDur(d.activeSeconds), ext > 0 ? "+" + FmtDur(ext) : "0m", FmtDur(d.idleSeconds), clicks, d.totalKeystrokes));
            sb.AppendLine();
            sb.AppendLine("## Applications");
            sb.AppendLine();
            sb.AppendLine("| App | Opens | Switches | Active Time | Clicks | Keystrokes |");
            sb.AppendLine("| --- | ---: | ---: | ---: | ---: | ---: |");
            List<AppStats> apps = new List<AppStats>(d.apps.Values);
            apps.Sort(delegate(AppStats a, AppStats b) { return b.activeSeconds.CompareTo(a.activeSeconds); });
            foreach (AppStats a in apps)
            {
                int ac = a.leftClicks + a.rightClicks + a.middleClicks;
                sb.AppendLine(string.Format("| {0} | {1} | {2} | {3} | {4:N0} | {5:N0} |",
                    EscapeCell(a.appName), a.launchCount, a.focusCount, FmtDur(a.activeSeconds), ac, a.keystrokes));
            }
            sb.AppendLine();
            sb.AppendLine("## Top Screens & Browser Tabs");
            sb.AppendLine();
            sb.AppendLine("| Title | App | Focuses | Active Time | Clicks |");
            sb.AppendLine("| --- | --- | ---: | ---: | ---: |");
            List<WindowStats> wins = new List<WindowStats>(d.windows.Values);
            wins.Sort(delegate(WindowStats a, WindowStats b) { return b.activeSeconds.CompareTo(a.activeSeconds); });
            for (int i = 0; i < Math.Min(30, wins.Count); i++)
            {
                WindowStats w = wins[i];
                sb.AppendLine(string.Format("| {0} | {1} | {2} | {3} | {4:N0} |",
                    EscapeCell(w.title), EscapeCell(w.appName), w.focusCount, FmtDur(w.activeSeconds), w.clicks));
            }
            return sb.ToString();
        }

        private static string BuildHeatmapSvg(Dictionary<string, DailySummary> dayMap, string todayStr, double goalHours, string[] palette)
        {
            DateTime endDate;
            if (!DateTime.TryParseExact(todayStr, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out endDate))
                endDate = DateTime.Today;
            DateTime endSat = endDate.AddDays(6 - (int)endDate.DayOfWeek);
            DateTime startSun = endSat.AddDays(-(53 * 7 - 1));

            int cell = 13, gap = 3, step = cell + gap, leftPad = 32, topPad = 20;
            int W = leftPad + 53 * step + 6, H = topPad + 7 * step + 6;
            StringBuilder svg = new StringBuilder();
            svg.Append("<div style=\"padding:14px 16px;border:1px solid #30363d;border-radius:12px;background:#0d1117;\">");
            svg.AppendFormat("<svg viewBox=\"0 0 {0} {1}\" style=\"width:100%;height:auto;display:block;\">", W, H);
            string[] dayLbls = { "", "Mon", "", "Wed", "", "Fri", "" };
            for (int r = 0; r < 7; r++)
            {
                if (!string.IsNullOrEmpty(dayLbls[r]))
                    svg.AppendFormat("<text x=\"26\" y=\"{0}\" text-anchor=\"end\" font-size=\"10\" fill=\"#8b949e\">{1}</text>", topPad + r * step + 10, dayLbls[r]);
            }
            DateTime cur = startSun;
            int lastM = -1, lastLblW = -4;
            for (int w = 0; w < 53; w++)
            {
                int m = cur.Month;
                if (m != lastM && w - lastLblW >= 3)
                {
                    svg.AppendFormat("<text x=\"{0}\" y=\"12\" font-size=\"10\" fill=\"#8b949e\">{1}</text>", leftPad + w * step, MonthShort[m - 1]);
                    lastLblW = w;
                }
                lastM = m;
                for (int d = 0; d < 7; d++)
                {
                    string ymd = cur.ToString("yyyy-MM-dd");
                    if (cur <= endDate)
                    {
                        DailySummary s = dayMap.ContainsKey(ymd) ? dayMap[ymd] : null;
                        int sec = s != null ? s.activeSeconds : 0;
                        string fill = palette[GetLevel(sec, goalHours)];
                        string tip = s != null ? string.Format("{0} · {1}", ymd, FmtDur(sec)) : ymd + " · No activity";
                        svg.AppendFormat("<rect x=\"{0}\" y=\"{1}\" width=\"{2}\" height=\"{2}\" rx=\"2.5\" fill=\"{3}\"><title>{4}</title></rect>",
                            leftPad + w * step, topPad + d * step, cell, fill, tip);
                    }
                    cur = cur.AddDays(1);
                }
            }
            svg.Append("</svg></div>");
            return svg.ToString();
        }

        private static int GetLevel(int activeSeconds, double goalHours)
        {
            double hrs = activeSeconds / 3600.0;
            if (hrs <= 0.003) return 0;
            double ratio = hrs / Math.Max(0.5, goalHours);
            if (ratio < 0.25) return 1;
            if (ratio < 0.60) return 2;
            if (ratio < 1.00) return 3;
            return 4;
        }

        private static string FmtDur(int sec)
        {
            sec = Math.Max(0, sec);
            int h = sec / 3600, m = (sec % 3600) / 60, s = sec % 60;
            if (h > 0) return string.Format("{0}h {1}m", h, m);
            if (m > 0) return string.Format("{0}m {1}s", m, s);
            return string.Format("{0}s", s);
        }

        private static string FmtTime(string iso)
        {
            if (string.IsNullOrEmpty(iso)) return "-";
            int idx = iso.IndexOf('T');
            return idx >= 0 && iso.Length >= idx + 6 ? iso.Substring(idx + 1, 5) : iso;
        }

        private static string EscapeCell(string s)
        {
            return (s ?? "").Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ").Trim();
        }

        private static void WriteIfChanged(string path, string content)
        {
            if (File.Exists(path))
            {
                try
                {
                    if (File.ReadAllText(path, Encoding.UTF8) == content) return;
                }
                catch { }
            }
            File.WriteAllText(path, content, StorageService.Utf8NoBom);
        }
    }
}
