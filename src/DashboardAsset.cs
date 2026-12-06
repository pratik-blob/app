using System.IO;
using System.Reflection;
using System.Text;

namespace WorklogDesktop
{
    public static class DashboardAsset
    {
        private static string _cached;

        public static string GetHtml()
        {
            if (_cached != null) return _cached;
            Assembly asm = Assembly.GetExecutingAssembly();
            using (Stream s = asm.GetManifestResourceStream("WorklogDesktop.dashboard.html"))
            {
                if (s == null) return "<html><body><h1>Dashboard resource missing</h1></body></html>";
                using (StreamReader r = new StreamReader(s, Encoding.UTF8))
                {
                    _cached = r.ReadToEnd();
                    return _cached;
                }
            }
        }
    }
}
