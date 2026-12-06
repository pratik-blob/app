using System;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace WorklogDesktop
{
    internal static class Program
    {
        public const string OpenSignalName = @"Local\WorklogDesktop_OpenUI";

        [STAThread]
        private static void Main(string[] args)
        {
            bool runOnce = false;
            bool minimized = false;
            bool noMutex = false;
            string customDataDir = null;
            int customPort = 0;

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (string.Equals(a, "--once", StringComparison.OrdinalIgnoreCase)) runOnce = true;
                else if (string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase)) minimized = true;
                else if (string.Equals(a, "--no-mutex", StringComparison.OrdinalIgnoreCase)) noMutex = true;
                else if (string.Equals(a, "--data-dir", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    customDataDir = args[++i];
                else if (string.Equals(a, "--port", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    int.TryParse(args[++i], out customPort);
            }

            string dataDir = !string.IsNullOrEmpty(customDataDir)
                ? customDataDir
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WorklogDesktop", "data");
            string configPath = Path.Combine(dataDir, "settings.json");

            StorageService storage = new StorageService(dataDir, configPath);
            AppConfig cfg = storage.LoadConfig();
            if (customPort > 0) cfg.preferredPort = customPort;

            if (runOnce)
            {
                using (TrackerEngine engine = new TrackerEngine(storage))
                {
                    engine.Start(false);
                    engine.SaveNow();
                    string json = engine.GetDashboardPayloadJson();
                    if (string.IsNullOrEmpty(json)) throw new InvalidOperationException("Empty payload");
                }
                return;
            }

            bool createdNew;
            string mutexName = noMutex ? (@"Local\WorklogDesktop_Test_" + Guid.NewGuid().ToString("N")) : @"Local\WorklogDesktop_SingleInstance";
            using (Mutex mutex = new Mutex(true, mutexName, out createdNew))
            {
                if (!createdNew)
                {
                    // App already running in background: signal it to pop open the full Dashboard UI
                    try
                    {
                        using (EventWaitHandle evt = EventWaitHandle.OpenExisting(OpenSignalName))
                        {
                            evt.Set();
                        }
                    }
                    catch { }
                    return;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                TrackerEngine engine = new TrackerEngine(storage);
                engine.Start(true);

                LocalWebServer server = new LocalWebServer(engine, cfg.preferredPort);
                server.Start();

                Application.Run(new MainForm(engine, server, minimized));
            }
        }
    }
}
