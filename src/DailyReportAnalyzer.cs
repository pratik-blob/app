using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace WorklogDesktop
{
    public static class DailyReportAnalyzer
    {
        private static readonly string[] WasteKeywords =
        {
            "youtube", "shorts", "reels", "netflix", "prime video", "hotstar", "disney+", "jiocinema",
            "instagram", "facebook", "twitter", "x.com", "reddit", "tiktok", "twitch", "9gag",
            "cricbuzz", "espn", "spotify", "steam", "epic games", "valorant", "bgmi", "chess.com"
        };

        private static readonly string[] ProductiveCategories =
        {
            "Coding", "Design", "Notes & Docs"
        };

        private static bool IsDistraction(string app, string title, string category)
        {
            if (string.Equals(category, "Entertainment", StringComparison.OrdinalIgnoreCase)) return true;
            string hay = ((app ?? "") + " " + (title ?? "")).ToLowerInvariant();
            foreach (string kw in WasteKeywords)
            {
                if (hay.Contains(kw)) return true;
            }
            return false;
        }

        private static bool IsCoreProductive(string app, string title, string category)
        {
            foreach (string c in ProductiveCategories)
            {
                if (string.Equals(category, c, StringComparison.OrdinalIgnoreCase)) return true;
            }
            if (IsDistraction(app, title, category)) return false;
            if (string.Equals(category, "Chat", StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }

        private static string ResolveCat(AppConfig cfg, string app)
        {
            if (cfg != null && cfg.appCategories != null && !string.IsNullOrEmpty(app) && cfg.appCategories.ContainsKey(app))
                return cfg.appCategories[app];
            return "Other";
        }

        private static string ShortTime(string iso)
        {
            if (string.IsNullOrEmpty(iso)) return "--:--";
            int t = iso.IndexOf('T');
            return t >= 0 && iso.Length >= t + 6 ? iso.Substring(t + 1, 5) : "--:--";
        }

        private static string FmtDur(int sec)
        {
            sec = Math.Max(0, sec);
            int h = sec / 3600;
            int m = (sec % 3600) / 60;
            int s = sec % 60;
            if (h > 0) return h + "h " + m + "m";
            if (m > 0) return m + "m";
            return s + "s";
        }

        private static string HtmlEsc(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
        }

        public static Dictionary<string, object> Analyze(DailySummary d, AppConfig cfg)
        {
            var result = new Dictionary<string, object>();
            if (d == null) return result;

            int officeActive = 0, officeProductive = 0, officeWaste = 0, officeIdle = 0, officeLongIdle = 0;
            int preOfficeActive = 0, preOfficeWaste = 0, preOfficeIdle = 0;
            int postOfficeActive = 0, postOfficeWaste = 0, postOfficeIdle = 0;
            int coreOfficeActive = 0, coreOfficeWaste = 0, coreOfficeIdle = 0;

            var wasteItems = new List<Dictionary<string, object>>();
            var wasteByApp = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            int timelineTotalSec = 0;
            DateTime baseDate;
            if (!DateTime.TryParseExact(d.date ?? "", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out baseDate))
                baseDate = DateTime.Today;

            DateTime win9Start = baseDate.AddHours(9);
            DateTime win10Start = baseDate.AddHours(10);
            DateTime win7End = baseDate.AddHours(19);
            DateTime win8End = baseDate.AddHours(20);

            if (d.timeline != null)
            {
                foreach (TimelineEntry e in d.timeline)
                {
                    if (e.type == "event" || e.seconds <= 0) continue;
                    timelineTotalSec += e.seconds;

                    DateTime st, en;
                    if (!DateTime.TryParse(e.start, out st) || !DateTime.TryParse(e.end, out en) || en <= st)
                    {
                        en = st.AddSeconds(e.seconds);
                    }
                    double spanSec = Math.Max(1.0, (en - st).TotalSeconds);

                    int secPre = OverlapSeconds(st, en, baseDate, win9Start, e.seconds, spanSec);
                    int secOff = OverlapSeconds(st, en, win9Start, win8End, e.seconds, spanSec);
                    int secCore = OverlapSeconds(st, en, win10Start, win7End, e.seconds, spanSec);
                    int secPost = Math.Max(0, e.seconds - secPre - secOff);

                    if (e.type == "idle")
                    {
                        preOfficeIdle += secPre;
                        officeIdle += secOff;
                        coreOfficeIdle += secCore;
                        postOfficeIdle += secPost;
                        if (secOff >= 300)
                        {
                            officeLongIdle += secOff;
                            wasteItems.Add(new Dictionary<string, object>
                            {
                                { "window", secCore > 0 ? "Core Office (10-7)" : "Office (9-8)" },
                                { "range", ShortTime(e.start) + " → " + ShortTime(e.end) },
                                { "app", "Idle Break" },
                                { "detail", "Unplanned away / idle gap >= 5m" },
                                { "seconds", secOff },
                                { "reason", "Long Idle Break" }
                            });
                        }
                        continue;
                    }

                    string cat = ResolveCat(cfg, e.app);
                    bool waste = IsDistraction(e.app, e.title, cat);
                    bool microSwitchWaste = !waste && e.seconds < 45 && !string.Equals(cat, "Coding", StringComparison.OrdinalIgnoreCase);

                    preOfficeActive += secPre;
                    officeActive += secOff;
                    coreOfficeActive += secCore;
                    postOfficeActive += secPost;

                    if (waste)
                    {
                        preOfficeWaste += secPre;
                        officeWaste += secOff;
                        coreOfficeWaste += secCore;
                        postOfficeWaste += secPost;

                        string appKey = string.IsNullOrEmpty(e.app) ? "Distraction" : e.app;
                        wasteByApp[appKey] = (wasteByApp.ContainsKey(appKey) ? wasteByApp[appKey] : 0) + e.seconds;

                        if (e.seconds >= 60)
                        {
                            wasteItems.Add(new Dictionary<string, object>
                            {
                                { "window", secOff > 0 ? (secCore > 0 ? "Core Office (10-7)" : "Office (9-8)") : "Outside 9-8" },
                                { "range", ShortTime(e.start) + " → " + ShortTime(e.end) },
                                { "app", appKey },
                                { "detail", string.IsNullOrEmpty(e.title) ? cat : e.title },
                                { "seconds", e.seconds },
                                { "reason", "Distraction / Non-Work" }
                            });
                        }
                    }
                    else
                    {
                        if (secOff > 0)
                        {
                            if (IsCoreProductive(e.app, e.title, cat) && !microSwitchWaste) officeProductive += secOff;
                            else if (microSwitchWaste) officeWaste += secOff;
                            else officeProductive += secOff;
                        }
                    }
                }
            }

            // Graceful fallback for days whose hourly buckets exceed timeline span
            if (timelineTotalSec < (d.activeSeconds + d.idleSeconds) / 2 && d.hourly != null)
            {
                officeActive = 0; officeIdle = 0; officeProductive = 0; officeWaste = 0;
                preOfficeActive = 0; preOfficeIdle = 0;
                postOfficeActive = 0; postOfficeIdle = 0;
                coreOfficeActive = 0; coreOfficeIdle = 0;

                foreach (HourBucket hb in d.hourly)
                {
                    if (hb.hour < 9)
                    {
                        preOfficeActive += hb.activeSeconds;
                        preOfficeIdle += hb.idleSeconds;
                    }
                    else if (hb.hour < 20)
                    {
                        officeActive += hb.activeSeconds;
                        officeIdle += hb.idleSeconds;
                        officeProductive += hb.activeSeconds;
                        if (hb.hour >= 10 && hb.hour < 19)
                        {
                            coreOfficeActive += hb.activeSeconds;
                            coreOfficeIdle += hb.idleSeconds;
                        }
                    }
                    else
                    {
                        postOfficeActive += hb.activeSeconds;
                        postOfficeIdle += hb.idleSeconds;
                    }
                }
                if (d.apps != null)
                {
                    foreach (AppStats a in d.apps.Values)
                    {
                        string cat = string.IsNullOrEmpty(a.category) ? ResolveCat(cfg, a.appName) : a.category;
                        if (IsDistraction(a.appName, "", cat))
                        {
                            int w = a.activeSeconds;
                            wasteByApp[a.appName] = w;
                            officeWaste += Math.Min(officeProductive, w);
                            officeProductive = Math.Max(0, officeProductive - w);
                        }
                    }
                }
            }

            int outsideActive = preOfficeActive + postOfficeActive;
            int outsideWaste = preOfficeWaste + postOfficeWaste;
            int outsideIdle = preOfficeIdle + postOfficeIdle;
            int officeSwitches = 0, outsideSwitches = 0;

            var hourlyBreakdown = new List<Dictionary<string, object>>();
            if (d.hourly != null)
            {
                foreach (HourBucket hb in d.hourly)
                {
                    if (hb.hour >= 9 && hb.hour < 20) officeSwitches += hb.switches;
                    else outsideSwitches += hb.switches;

                    if (hb.activeSeconds > 0 || hb.idleSeconds > 0 || (hb.hour >= 9 && hb.hour < 20))
                    {
                        string slotTag = hb.hour < 9 ? "Before 9 AM" : (hb.hour < 10 ? "Office Prep (9-10)" : (hb.hour < 19 ? "Core Office (10-7)" : (hb.hour < 20 ? "Office Wrap (7-8)" : "After 8 PM")));
                        hourlyBreakdown.Add(new Dictionary<string, object>
                        {
                            { "hour", hb.hour },
                            { "label", hb.hour.ToString("00") + ":00" },
                            { "slot", slotTag },
                            { "inOffice", hb.hour >= 9 && hb.hour < 20 },
                            { "activeSeconds", hb.activeSeconds },
                            { "idleSeconds", hb.idleSeconds },
                            { "switches", hb.switches },
                            { "clicks", hb.clicks },
                            { "keystrokes", hb.keystrokes }
                        });
                    }
                }
            }

            // Sort waste log descending by duration & cap to top 20 items
            wasteItems.Sort(delegate(Dictionary<string, object> a, Dictionary<string, object> b)
            {
                return ((int)b["seconds"]).CompareTo((int)a["seconds"]);
            });
            if (wasteItems.Count > 20) wasteItems = wasteItems.GetRange(0, 20);

            int officeTrackedTotal = officeActive + officeIdle;
            int excessIdleWaste = Math.Max(0, officeLongIdle - 1800); // >30m long breaks inside office
            int totalOfficeWasted = officeWaste + excessIdleWaste;
            int officeDenom = Math.Max(1, officeActive + excessIdleWaste);
            int focusScore = (int)Math.Round(Math.Max(0.0, Math.Min(100.0, (officeProductive * 100.0) / officeDenom)));
            if (officeActive == 0 && d.activeSeconds == 0) focusScore = 0;

            // Find top distraction app name
            string topWaster = "";
            int topWasterSec = 0;
            foreach (KeyValuePair<string, int> kv in wasteByApp)
            {
                if (kv.Value > topWasterSec) { topWasterSec = kv.Value; topWaster = kv.Key; }
            }

            var improvements = BuildImprovementSteps(d, officeActive, officeProductive, officeWaste, officeLongIdle, officeSwitches, preOfficeActive, postOfficeActive, topWaster, topWasterSec);

            result["date"] = d.date;
            result["bootLabel"] = ShortTime(d.bootTime);
            result["firstSeenLabel"] = ShortTime(d.firstSeen);
            result["endLabel"] = ShortTime(!string.IsNullOrEmpty(d.shutdownTime) ? d.shutdownTime : d.lastSeen);
            result["focusScore"] = focusScore;
            result["officeActiveSec"] = officeActive;
            result["officeProductiveSec"] = officeProductive;
            result["officeWasteSec"] = officeWaste;
            result["officeIdleSec"] = officeIdle;
            result["officeLongIdleSec"] = officeLongIdle;
            result["officeTotalWastedSec"] = totalOfficeWasted;
            result["officeSwitches"] = officeSwitches;
            result["coreOfficeActiveSec"] = coreOfficeActive;
            result["outsideActiveSec"] = outsideActive;
            result["outsideWasteSec"] = outsideWaste;
            result["outsideIdleSec"] = outsideIdle;
            result["outsideSwitches"] = outsideSwitches;
            result["preOfficeActiveSec"] = preOfficeActive;
            result["postOfficeActiveSec"] = postOfficeActive;
            result["officeTrackedSec"] = officeTrackedTotal;
            result["wasteItems"] = wasteItems;
            result["hourlyBreakdown"] = hourlyBreakdown;
            result["improvements"] = improvements;
            return result;
        }

        private static List<Dictionary<string, object>> BuildImprovementSteps(
            DailySummary d,
            int officeActive, int officeProductive, int officeWaste, int officeLongIdle,
            int officeSwitches, int preOfficeActive, int postOfficeActive,
            string topWaster, int topWasterSec)
        {
            var steps = new List<Dictionary<string, object>>();

            if (!string.IsNullOrEmpty(topWaster) && topWasterSec >= 120)
            {
                steps.Add(new Dictionary<string, object>
                {
                    { "tag", "CUT DISTRACTION" },
                    { "title", "Trim " + topWaster + " during Office 10–7" },
                    { "impact", "Saves " + FmtDur(topWasterSec) },
                    { "detail", topWaster + " took " + FmtDur(topWasterSec) + " today. Block or mute it between 10:00 and 19:00 and move leisure browsing after 20:00." }
                });
            }
            else if (officeWaste >= 120)
            {
                steps.Add(new Dictionary<string, object>
                {
                    { "tag", "FOCUS HYGIENE" },
                    { "title", "Reclaim fragmented micro-breaks" },
                    { "impact", "Saves " + FmtDur(officeWaste) },
                    { "detail", FmtDur(officeWaste) + " went into short context switches & non-work tabs in the 9–8 window. Group quick checks at 13:00 and 17:00." }
                });
            }

            if (officeLongIdle > 1800)
            {
                int excess = officeLongIdle - 1800;
                steps.Add(new Dictionary<string, object>
                {
                    { "tag", "OFFICE IDLE GAP" },
                    { "title", "Tighten long breaks inside 09:00–20:00" },
                    { "impact", "Saves " + FmtDur(excess) },
                    { "detail", "Logged " + FmtDur(officeLongIdle) + " in idle gaps >= 5m during office hours (30m allowance exceeded by " + FmtDur(excess) + "). Use 50m focus / 10m scheduled breaks." }
                });
            }

            double officeHrs = Math.Max(0.5, officeActive / 3600.0);
            double swPerHr = officeSwitches / officeHrs;
            if (swPerHr >= 25.0 && officeSwitches >= 20)
            {
                steps.Add(new Dictionary<string, object>
                {
                    { "tag", "DEEP WORK" },
                    { "title", "Lower context-switching pace (" + Math.Round(swPerHr) + "/hr)" },
                    { "impact", "+15–20% Focus" },
                    { "detail", "You switched apps " + officeSwitches + " times in office hours. Keep only 1 editor + 1 browser workspace open during 10:00–13:00 deep work." }
                });
            }

            if (postOfficeActive > 3600)
            {
                steps.Add(new Dictionary<string, object>
                {
                    { "tag", "AFTER 8 PM BOUNDARY" },
                    { "title", "Shift late screen time into 09:00–19:00" },
                    { "impact", FmtDur(postOfficeActive) + " late" },
                    { "detail", "Spent " + FmtDur(postOfficeActive) + " on laptop after 20:00. Finish priority tasks inside your 10–7 window so evenings stay rested." }
                });
            }

            if (officeActive > 0 && officeActive < 21600) // < 6h inside 9-8 window
            {
                steps.Add(new Dictionary<string, object>
                {
                    { "tag", "OFFICE UTILIZATION" },
                    { "title", "Build steady 6h+ deep time in 09:00–20:00" },
                    { "impact", FmtDur(Math.Max(0, 21600 - officeActive)) + " upside" },
                    { "detail", "Currently " + FmtDur(officeActive) + " active inside the 09:00–20:00 office window. Lock a 2-hour no-distraction morning block starting by 10:00." }
                });
            }

            if (steps.Count == 0)
            {
                steps.Add(new Dictionary<string, object>
                {
                    { "tag", "STRONG EXECUTION" },
                    { "title", "Maintain today's 9–8 focus rhythm" },
                    { "impact", "On Track" },
                    { "detail", "Clean ratio of productive time (" + FmtDur(officeProductive) + ") vs low waste inside office hours. Keep pre-9am (" + FmtDur(preOfficeActive) + ") and post-8pm light." }
                });
            }

            return steps;
        }

        private static int OverlapSeconds(DateTime st, DateTime en, DateTime winSt, DateTime winEn, int entryTotalSec, double spanSec)
        {
            DateTime a = st > winSt ? st : winSt;
            DateTime b = en < winEn ? en : winEn;
            if (b <= a) return 0;
            double overlap = (b - a).TotalSeconds;
            if (overlap >= spanSec - 0.5) return entryTotalSec;
            return Math.Max(0, (int)Math.Round(entryTotalSec * (overlap / spanSec)));
        }

        public static string BuildStandaloneHtml(DailySummary d, AppConfig cfg)
        {
            if (d == null) return "<html><body style='background:#0b0916;color:#f4f4f5;font-family:sans-serif;padding:32px;'><h2>No data found for selected date.</h2></body></html>";
            var rep = Analyze(d, cfg);
            int focusScore = (int)rep["focusScore"];
            int offProd = (int)rep["officeProductiveSec"];
            int offWaste = (int)rep["officeTotalWastedSec"];
            int offIdle = (int)rep["officeIdleSec"];
            int outAct = (int)rep["outsideActiveSec"];
            int outWaste = (int)rep["outsideWasteSec"];
            var wasteItems = (List<Dictionary<string, object>>)rep["wasteItems"];
            var improvements = (List<Dictionary<string, object>>)rep["improvements"];
            var hours = (List<Dictionary<string, object>>)rep["hourlyBreakdown"];

            StringBuilder sb = new StringBuilder();
            sb.Append("<!doctype html><html><head><meta charset='utf-8'/><title>Worklog Daily Report - ").Append(HtmlEsc(d.date)).Append("</title>");
            sb.Append("<style>body{margin:0;padding:28px;background:#07060d;color:#f5f3ff;font-family:-apple-system,BlinkMacSystemFont,'Segoe UI',sans-serif;}");
            sb.Append(".wrap{max-width:1040px;margin:0 auto;}.card{background:#120f1e;border:1px solid rgba(168,85,247,0.3);border-radius:16px;padding:18px 20px;margin-bottom:16px;}");
            sb.Append(".grid{display:grid;grid-template-columns:repeat(4,minmax(0,1fr));gap:12px;margin-bottom:16px;}");
            sb.Append(".val{font-size:24px;font-weight:700;margin-top:4px;color:#c084fc;}.muted{color:#9b95b3;font-size:12px;}");
            sb.Append("table{width:100%;border-collapse:collapse;font-size:13px;}th,td{padding:8px;border-bottom:1px solid rgba(255,255,255,0.08);text-align:left;}");
            sb.Append(".pill{display:inline-block;padding:2px 8px;border-radius:999px;background:rgba(168,85,247,0.18);color:#d8b4fe;font-size:11px;font-weight:600;}</style></head><body><div class='wrap'>");
            sb.Append("<h1>Worklog Full-Day Report · ").Append(HtmlEsc(d.date)).Append("</h1>");
            sb.Append("<p class='muted'>Office Window: 09:00–20:00 (Core 10:00–19:00) · Boot ").Append(HtmlEsc((string)rep["bootLabel"])).Append(" → End ").Append(HtmlEsc((string)rep["endLabel"])).Append("</p>");
            sb.Append("<div class='grid'>");
            sb.Append("<div class='card'><div class='muted'>OFFICE FOCUS SCORE</div><div class='val'>").Append(focusScore).Append("%</div></div>");
            sb.Append("<div class='card'><div class='muted'>OFFICE PRODUCTIVE (9–8)</div><div class='val'>").Append(FmtDur(offProd)).Append("</div></div>");
            sb.Append("<div class='card'><div class='muted'>OFFICE TIME WASTED</div><div class='val' style='color:#fb7185'>").Append(FmtDur(offWaste)).Append("</div><div class='muted'>Idle ").Append(FmtDur(offIdle)).Append("</div></div>");
            sb.Append("<div class='card'><div class='muted'>OUTSIDE 9–8 (BOOT/NIGHT)</div><div class='val' style='color:#fbbf24'>").Append(FmtDur(outAct)).Append("</div><div class='muted'>Waste ").Append(FmtDur(outWaste)).Append("</div></div>");
            sb.Append("</div>");

            sb.Append("<div class='card'><h2>How to Do Better Today</h2>");
            int idx = 1;
            foreach (var st in improvements)
            {
                sb.Append("<p><b>").Append(idx++).Append(". ").Append(HtmlEsc((string)st["title"])).Append("</b> <span class='pill'>").Append(HtmlEsc((string)st["impact"])).Append("</span><br/><span class='muted'>").Append(HtmlEsc((string)st["detail"])).Append("</span></p>");
            }
            sb.Append("</div>");

            sb.Append("<div class='card'><h2>Time Waste &amp; Long Idle Log</h2><table><thead><tr><th>Window</th><th>Time</th><th>App</th><th>Reason</th><th>Duration</th></tr></thead><tbody>");
            if (wasteItems.Count == 0) sb.Append("<tr><td colspan='5' class='muted'>Zero major time-waste blocks detected for this day.</td></tr>");
            foreach (var w in wasteItems)
            {
                sb.Append("<tr><td>").Append(HtmlEsc((string)w["window"])).Append("</td><td>").Append(HtmlEsc((string)w["range"])).Append("</td><td>").Append(HtmlEsc((string)w["app"])).Append("</td><td>").Append(HtmlEsc((string)w["reason"])).Append("</td><td>").Append(FmtDur((int)w["seconds"])).Append("</td></tr>");
            }
            sb.Append("</tbody></table></div>");

            sb.Append("<div class='card'><h2>Hour-by-Hour Timeline</h2><table><thead><tr><th>Hour</th><th>Slot</th><th>Active</th><th>Idle</th><th>App Switches</th></tr></thead><tbody>");
            foreach (var h in hours)
            {
                sb.Append("<tr><td>").Append(HtmlEsc((string)h["label"])).Append("</td><td>").Append(HtmlEsc((string)h["slot"])).Append("</td><td>").Append(FmtDur((int)h["activeSeconds"])).Append("</td><td>").Append(FmtDur((int)h["idleSeconds"])).Append("</td><td>").Append((int)h["switches"]).Append("</td></tr>");
            }
            sb.Append("</tbody></table></div></div></body></html>");
            return sb.ToString();
        }
    }
}
