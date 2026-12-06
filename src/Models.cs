using System;
using System.Collections.Generic;

namespace WorklogDesktop
{
    public static class AppInfo
    {
        public const string Version = "1.4.0";
        public const string RepoSlug = "pratik-blob/app";
    }

    public class AppConfig
    {
        public string dataDir { get; set; }
        public int pollIntervalMs { get; set; }
        public int idleThresholdSeconds { get; set; }
        public int saveIntervalSeconds { get; set; }
        public double dailyGoalHours { get; set; }
        public bool trackClicks { get; set; }
        public bool trackKeyCount { get; set; }
        public bool startWithWindows { get; set; }
        public bool enableMeetingReminders { get; set; }
        public bool enableUnreadAlerts { get; set; }
        public int unreadAlertMinutes { get; set; }
        public bool autoCheckUpdates { get; set; }
        public string icsCalendarUrl { get; set; }
        public string heatmapTheme { get; set; }
        public int preferredPort { get; set; }
        public List<string> ignoredApps { get; set; }
        public List<string> ignoredTitleKeywords { get; set; }
        public Dictionary<string, string> appAliases { get; set; }
        public Dictionary<string, string> appCategories { get; set; }

        public AppConfig()
        {
            dataDir = "";
            pollIntervalMs = 1000;
            idleThresholdSeconds = 180;
            saveIntervalSeconds = 10;
            dailyGoalHours = 4.0;
            trackClicks = true;
            trackKeyCount = true;
            startWithWindows = false;
            enableMeetingReminders = true;
            enableUnreadAlerts = true;
            unreadAlertMinutes = 5;
            autoCheckUpdates = true;
            icsCalendarUrl = "";
            heatmapTheme = "anime-gear5";
            preferredPort = 48210;
            ignoredApps = new List<string> { "LockApp", "ScreenClippingHost", "SearchHost", "ShellExperienceHost" };
            ignoredTitleKeywords = new List<string> { "InPrivate", "Incognito", "1Password", "Bitwarden", "KeePass" };
            appAliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "Code", "VS Code" },
                { "chrome", "Google Chrome" },
                { "msedge", "Microsoft Edge" },
                { "brave", "Brave Browser" },
                { "firefox", "Firefox" },
                { "Obsidian", "Obsidian" },
                { "WindowsTerminal", "Windows Terminal" },
                { "powershell", "PowerShell" },
                { "pwsh", "PowerShell 7" },
                { "explorer", "File Explorer" },
                { "slack", "Slack" },
                { "Discord", "Discord" },
                { "ms-teams", "Microsoft Teams" },
                { "Teams", "Microsoft Teams" },
                { "OUTLOOK", "Outlook" },
                { "olk", "Outlook" },
                { "WhatsApp", "WhatsApp" },
                { "Spotify", "Spotify" },
                { "Notion", "Notion" },
                { "Figma", "Figma" },
                { "Postman", "Postman" }
            };
            appCategories = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "VS Code", "Coding" },
                { "Windows Terminal", "Coding" },
                { "PowerShell", "Coding" },
                { "PowerShell 7", "Coding" },
                { "Postman", "Coding" },
                { "Google Chrome", "Browser" },
                { "Microsoft Edge", "Browser" },
                { "Brave Browser", "Browser" },
                { "Firefox", "Browser" },
                { "Microsoft Teams", "Meetings & Chat" },
                { "Slack", "Meetings & Chat" },
                { "Discord", "Meetings & Chat" },
                { "Outlook", "Meetings & Chat" },
                { "WhatsApp", "Meetings & Chat" },
                { "Notion", "Notes & Docs" },
                { "Figma", "Design" }
            };
        }
    }

    public class AppStats
    {
        public string appName { get; set; }
        public string processName { get; set; }
        public string category { get; set; }
        public int launchCount { get; set; }
        public int focusCount { get; set; }
        public int activeSeconds { get; set; }
        public int leftClicks { get; set; }
        public int rightClicks { get; set; }
        public int middleClicks { get; set; }
        public int scrolls { get; set; }
        public int keystrokes { get; set; }
        public int notificationCount { get; set; }
    }

    public class WindowStats
    {
        public string appName { get; set; }
        public string title { get; set; }
        public int focusCount { get; set; }
        public int activeSeconds { get; set; }
        public int clicks { get; set; }
        public int keystrokes { get; set; }
        public string firstSeen { get; set; }
        public string lastSeen { get; set; }
    }

    public class HourBucket
    {
        public int hour { get; set; }
        public int activeSeconds { get; set; }
        public int idleSeconds { get; set; }
        public int clicks { get; set; }
        public int keystrokes { get; set; }
        public int switches { get; set; }
    }

    public class TimelineEntry
    {
        public string type { get; set; }
        public string label { get; set; }
        public string app { get; set; }
        public string title { get; set; }
        public string start { get; set; }
        public string end { get; set; }
        public int seconds { get; set; }
        public int clicks { get; set; }
        public int keystrokes { get; set; }
    }

    public class NoteItem
    {
        public string id { get; set; }
        public string title { get; set; }
        public string content { get; set; }
        public string tag { get; set; }
        public bool pinned { get; set; }
        public string createdAt { get; set; }
        public string updatedAt { get; set; }
    }

    public class MeetingItem
    {
        public string id { get; set; }
        public string date { get; set; }
        public string time { get; set; }
        public string title { get; set; }
        public string app { get; set; }
        public string recurrence { get; set; } // once, daily, weekly, monthly
        public int dayOfWeek { get; set; }     // 0=Sun..6=Sat
        public int dayOfMonth { get; set; }    // 1..31
        public string source { get; set; }     // manual, outlook, ics
        public string reminded15Date { get; set; }
        public string reminded5Date { get; set; }
        public string remindedStartDate { get; set; }
    }

    public class UnreadAlert
    {
        public string app { get; set; }
        public int count { get; set; }
        public string title { get; set; }
        public string firstDetected { get; set; }
        public bool reminded { get; set; }
    }

    public class DailySummary
    {
        public string date { get; set; }
        public string bootTime { get; set; }
        public string firstSeen { get; set; }
        public string lastSeen { get; set; }
        public string shutdownTime { get; set; }
        public int activeSeconds { get; set; }
        public int idleSeconds { get; set; }
        public int totalLeftClicks { get; set; }
        public int totalRightClicks { get; set; }
        public int totalMiddleClicks { get; set; }
        public int totalScrolls { get; set; }
        public int totalKeystrokes { get; set; }
        public int totalAppSwitches { get; set; }
        public Dictionary<string, AppStats> apps { get; set; }
        public Dictionary<string, WindowStats> windows { get; set; }
        public List<HourBucket> hourly { get; set; }
        public List<TimelineEntry> timeline { get; set; }

        public DailySummary()
        {
            apps = new Dictionary<string, AppStats>(StringComparer.OrdinalIgnoreCase);
            windows = new Dictionary<string, WindowStats>();
            hourly = new List<HourBucket>();
            timeline = new List<TimelineEntry>();
        }
    }

    public class StreakPair
    {
        public int current { get; set; }
        public int longest { get; set; }
    }

    public class StreakSummary
    {
        public StreakPair activity { get; set; }
        public StreakPair goal { get; set; }
        public int activeDaysCount { get; set; }

        public StreakSummary()
        {
            activity = new StreakPair();
            goal = new StreakPair();
        }
    }
}
