using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Web.Script.Serialization;

namespace WorklogDesktop
{
    public class UpdateInfo
    {
        public string currentVersion { get; set; }
        public string latestVersion { get; set; }
        public bool updateAvailable { get; set; }
        public string releaseUrl { get; set; }
        public string downloadUrl { get; set; }
        public string assetName { get; set; }
        public string checkedAt { get; set; }
        public string error { get; set; }

        public UpdateInfo()
        {
            currentVersion = AppInfo.Version;
            latestVersion = AppInfo.Version;
            releaseUrl = "";
            downloadUrl = "";
            assetName = "";
            checkedAt = "";
            error = "";
        }
    }

    public static class AutoUpdater
    {
        public static UpdateInfo CheckForUpdate()
        {
            UpdateInfo info = new UpdateInfo();
            info.checkedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            try
            {
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | SecurityProtocolType.Tls;
                using (WebClient wc = new WebClient())
                {
                    wc.Encoding = Encoding.UTF8;
                    wc.Headers.Add("User-Agent", "WorklogDesktop/" + AppInfo.Version);
                    wc.Headers.Add("Accept", "application/vnd.github+json");
                    string url = "https://api.github.com/repos/" + AppInfo.RepoSlug + "/releases/latest";
                    string json = wc.DownloadString(url);

                    JavaScriptSerializer js = new JavaScriptSerializer();
                    Dictionary<string, object> root = js.Deserialize<Dictionary<string, object>>(json);
                    if (root == null) return info;

                    string tag = root.ContainsKey("tag_name") ? Convert.ToString(root["tag_name"]) : "";
                    string cleanLatest = (tag ?? "").Trim().TrimStart('v', 'V');
                    info.latestVersion = string.IsNullOrEmpty(cleanLatest) ? AppInfo.Version : cleanLatest;
                    info.releaseUrl = root.ContainsKey("html_url") ? Convert.ToString(root["html_url"]) : "";
                    info.updateAvailable = CompareVersions(info.latestVersion, AppInfo.Version) > 0;

                    if (root.ContainsKey("assets") && root["assets"] is object[])
                    {
                        string setupUrl = "";
                        string exeUrl = "";
                        foreach (object item in (object[])root["assets"])
                        {
                            Dictionary<string, object> asset = item as Dictionary<string, object>;
                            if (asset == null) continue;
                            string name = asset.ContainsKey("name") ? Convert.ToString(asset["name"]) : "";
                            string dl = asset.ContainsKey("browser_download_url") ? Convert.ToString(asset["browser_download_url"]) : "";
                            if (string.Equals(name, "WorklogDesktop-Setup.exe", StringComparison.OrdinalIgnoreCase)) setupUrl = dl;
                            else if (string.Equals(name, "WorklogDesktop.exe", StringComparison.OrdinalIgnoreCase)) exeUrl = dl;
                        }
                        if (!string.IsNullOrEmpty(setupUrl))
                        {
                            info.downloadUrl = setupUrl;
                            info.assetName = "WorklogDesktop-Setup.exe";
                        }
                        else if (!string.IsNullOrEmpty(exeUrl))
                        {
                            info.downloadUrl = exeUrl;
                            info.assetName = "WorklogDesktop.exe";
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                info.error = ex.Message;
            }
            return info;
        }

        public static bool DownloadAndLaunchInstaller(UpdateInfo info, out string errorMsg)
        {
            errorMsg = "";
            if (info == null || string.IsNullOrEmpty(info.downloadUrl))
            {
                errorMsg = "No downloadable release asset found.";
                return false;
            }
            try
            {
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | SecurityProtocolType.Tls;
                string tempDir = Path.Combine(Path.GetTempPath(), "WorklogDesktopUpdate");
                Directory.CreateDirectory(tempDir);
                string targetFile = Path.Combine(tempDir, string.IsNullOrEmpty(info.assetName) ? "WorklogDesktop-Setup.exe" : info.assetName);
                if (File.Exists(targetFile)) File.Delete(targetFile);

                using (WebClient wc = new WebClient())
                {
                    wc.Headers.Add("User-Agent", "WorklogDesktop/" + AppInfo.Version);
                    wc.DownloadFile(info.downloadUrl, targetFile);
                }

                FileInfo fi = new FileInfo(targetFile);
                if (!fi.Exists || fi.Length < 40000)
                {
                    errorMsg = "Downloaded update file is invalid.";
                    return false;
                }

                if (targetFile.EndsWith("Setup.exe", StringComparison.OrdinalIgnoreCase))
                {
                    Process.Start(new ProcessStartInfo(targetFile, "/SILENT /CLOSEAPPLICATIONS") { UseShellExecute = true });
                    return true;
                }

                // Fallback portable EXE replacement
                string curExe = Process.GetCurrentProcess().MainModule.FileName;
                string batPath = Path.Combine(tempDir, "apply-update.bat");
                string bat = string.Format(
                    "@echo off\r\ntimeout /t 2 /nobreak >nul\r\ncopy /Y \"{0}\" \"{1}\" >nul\r\nstart \"\" \"{1}\"\r\n",
                    targetFile, curExe);
                File.WriteAllText(batPath, bat, Encoding.ASCII);
                Process.Start(new ProcessStartInfo("cmd.exe", "/c \"" + batPath + "\"") { CreateNoWindow = true, UseShellExecute = false });
                return true;
            }
            catch (Exception ex)
            {
                errorMsg = ex.Message;
                return false;
            }
        }

        public static int CompareVersions(string a, string b)
        {
            Version va, vb;
            if (Version.TryParse(NormalizeVer(a), out va) && Version.TryParse(NormalizeVer(b), out vb))
            {
                return va.CompareTo(vb);
            }
            return string.Compare(a ?? "", b ?? "", StringComparison.OrdinalIgnoreCase);
        }

        private static string NormalizeVer(string v)
        {
            string s = (v ?? "0.0.0").Trim().TrimStart('v', 'V');
            int dash = s.IndexOf('-');
            if (dash >= 0) s = s.Substring(0, dash);
            return s;
        }
    }
}
