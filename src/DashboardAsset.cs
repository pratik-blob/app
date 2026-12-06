using System.Collections.Concurrent;
using System.IO;
using System.Reflection;
using System.Text;

namespace WorklogDesktop
{
    public static class DashboardAsset
    {
        private static string _cached;
        private static readonly ConcurrentDictionary<string, byte[]> _binCache = new ConcurrentDictionary<string, byte[]>();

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

        public static byte[] GetBinaryResource(string resourceName)
        {
            byte[] hit;
            if (_binCache.TryGetValue(resourceName, out hit)) return hit;
            Assembly asm = Assembly.GetExecutingAssembly();
            using (Stream s = asm.GetManifestResourceStream(resourceName))
            {
                if (s == null) return null;
                using (MemoryStream ms = new MemoryStream())
                {
                    s.CopyTo(ms);
                    byte[] data = ms.ToArray();
                    _binCache[resourceName] = data;
                    return data;
                }
            }
        }
    }
}
