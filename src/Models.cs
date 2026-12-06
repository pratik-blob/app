using System;
using System.Collections.Generic;

namespace WorklogDesktop
{
    public class AppConfig
    {
        public string dataDir { get; set; }
        public string obsidianVaultPath { get; set; }
        public int pollIntervalMs { get; set; }
        public int idleThresholdSeconds { get; set; }
        public int saveIntervalSeconds { get; set; }
        public double dailyGoalHours { get; set; }
        public bool trackClicks { get; set; }
        public bool trackKeyCount { get; set; }
        public bool startWithWindows { get; set; }
        public string heatmapTheme { get; set; }
        public int preferredPort { get; set; }
        public List<string> ignoredApps { get; set; }
        public List<string> ignoredTitleKeywords { get; set; }
        public Dictionary<string, string> appAliases { get; set; }

        public AppConfig()
        {
            dataDir = "";
            obsidianVaultPath = "";
            pollIntervalMs = 1000;
            idleThresholdSeconds = 180;
            saveIntervalSeconds = 10;
            dailyGoalHours = 4.0;
            trackClicks = true;
            trackKeyCount = true;
            startWithWindows = false;
            heatmapTheme = "github-green";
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
                { "Spotify", "Spotify" },
                { "Notion", "Notion" }
            };
        }
    }

    public class AppStats
    {
        public string appName { get; set; }
        public string processName { get; set; }
        public int launchCount { get; set; }
        public int focusCount { get; set; }
        public int activeSeconds { get; set; }
        public int leftClicks { get; set; }
        public int rightClicks { get; set; }
        public int middleClicks { get; set; }
        public int scrolls { get; set; }
        public int keystrokes { get; set; }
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
