using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace WorklogDesktop
{
    public sealed class LocalWebServer : IDisposable
    {
        private readonly TrackerEngine _engine;
        private readonly JavaScriptSerializer _json;
        private TcpListener _listener;
        private Thread _thread;
        private volatile bool _running;
        private int _port;

        public int Port { get { return _port; } }
        public string BaseUrl { get { return string.Format("http://127.0.0.1:{0}/", _port); } }

        public LocalWebServer(TrackerEngine engine, int preferredPort)
        {
            _engine = engine;
            _port = preferredPort;
            _json = new JavaScriptSerializer();
        }

        public void Start()
        {
            try
            {
                _listener = new TcpListener(IPAddress.Loopback, _port);
                _listener.Start();
            }
            catch
            {
                _listener = new TcpListener(IPAddress.Loopback, 0);
                _listener.Start();
            }
            _port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _running = true;
            _thread = new Thread(AcceptLoop);
            _thread.IsBackground = true;
            _thread.Start();
        }

        private void AcceptLoop()
        {
            while (_running)
            {
                try
                {
                    TcpClient client = _listener.AcceptTcpClient();
                    ThreadPool.QueueUserWorkItem(delegate(object state) { HandleClient((TcpClient)state); }, client);
                }
                catch { if (!_running) break; }
            }
        }

        private void HandleClient(TcpClient client)
        {
            using (client)
            {
                try
                {
                    client.ReceiveTimeout = 4000;
                    client.SendTimeout = 8000;
                    NetworkStream stream = client.GetStream();
                    byte[] buf = new byte[16384];
                    int read = stream.Read(buf, 0, buf.Length);
                    if (read <= 0) return;

                    string raw = Encoding.UTF8.GetString(buf, 0, read);
                    int headerEnd = raw.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                    string headerBlock = headerEnd >= 0 ? raw.Substring(0, headerEnd) : raw;
                    string body = headerEnd >= 0 ? raw.Substring(headerEnd + 4) : "";

                    string[] lines = headerBlock.Split(new[] { "\r\n" }, StringSplitOptions.None);
                    if (lines.Length == 0) return;
                    string[] reqParts = lines[0].Split(' ');
                    if (reqParts.Length < 2) return;

                    string method = reqParts[0].ToUpperInvariant();
                    string path = reqParts[1];
                    int qIdx = path.IndexOf('?');
                    if (qIdx >= 0) path = path.Substring(0, qIdx);

                    int contentLength = 0;
                    foreach (string line in lines)
                    {
                        if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                            int.TryParse(line.Substring(15).Trim(), out contentLength);
                    }
                    if (contentLength > 0 && Encoding.UTF8.GetByteCount(body) < contentLength)
                    {
                        MemoryStream ms = new MemoryStream();
                        byte[] initialBody = Encoding.UTF8.GetBytes(body);
                        ms.Write(initialBody, 0, initialBody.Length);
                        while (ms.Length < contentLength)
                        {
                            int more = stream.Read(buf, 0, buf.Length);
                            if (more <= 0) break;
                            ms.Write(buf, 0, more);
                        }
                        body = Encoding.UTF8.GetString(ms.ToArray());
                    }

                    RouteRequest(stream, method, path, body);
                }
                catch { }
            }
        }

        private Dictionary<string, object> ParseBody(string body)
        {
            if (string.IsNullOrWhiteSpace(body)) return new Dictionary<string, object>();
            return _json.Deserialize<Dictionary<string, object>>(body) ?? new Dictionary<string, object>();
        }

        private static string GetStr(Dictionary<string, object> d, string key, string def)
        {
            object v;
            return d.TryGetValue(key, out v) && v != null ? Convert.ToString(v) : def;
        }

        private static int GetInt(Dictionary<string, object> d, string key, int def)
        {
            object v;
            if (d.TryGetValue(key, out v) && v != null) { try { return Convert.ToInt32(v); } catch { } }
            return def;
        }

        private static bool GetBool(Dictionary<string, object> d, string key, bool def)
        {
            object v;
            if (d.TryGetValue(key, out v) && v != null) { try { return Convert.ToBoolean(v); } catch { } }
            return def;
        }

        private void RouteRequest(NetworkStream stream, string method, string path, string body)
        {
            if (method == "GET" && (path == "/" || path == "/index.html"))
            {
                SendResponse(stream, "200 OK", "text/html; charset=utf-8", DashboardAsset.GetHtml());
                return;
            }
            if (method == "GET" && path == "/assets/anime-kaito.jpg")
            {
                SendBytesResponse(stream, "200 OK", "image/jpeg", DashboardAsset.GetBinaryResource("WorklogDesktop.anime-kaito.jpg"));
                return;
            }
            if (method == "GET" && path == "/assets/anime-hana.jpg")
            {
                SendBytesResponse(stream, "200 OK", "image/jpeg", DashboardAsset.GetBinaryResource("WorklogDesktop.anime-hana.jpg"));
                return;
            }
            if (method == "GET" && path == "/assets/anime-raijin.jpg")
            {
                SendBytesResponse(stream, "200 OK", "image/jpeg", DashboardAsset.GetBinaryResource("WorklogDesktop.anime-raijin.jpg"));
                return;
            }
            if (method == "GET" && path == "/assets/anime-homura.jpg")
            {
                SendBytesResponse(stream, "200 OK", "image/jpeg", DashboardAsset.GetBinaryResource("WorklogDesktop.anime-homura.jpg"));
                return;
            }
            if (method == "GET" && path == "/api/data")
            {
                SendResponse(stream, "200 OK", "application/json; charset=utf-8", _engine.GetDashboardPayloadJson());
                return;
            }
            if (method == "GET" && path == "/api/config")
            {
                SendResponse(stream, "200 OK", "application/json; charset=utf-8", _engine.GetConfigJson());
                return;
            }
            if (method == "POST" && path == "/api/config")
            {
                _engine.UpdateConfigFromJson(body);
                SendResponse(stream, "200 OK", "application/json; charset=utf-8", "{\"ok\":true}");
                return;
            }
            if (method == "POST" && path == "/api/pause")
            {
                bool paused = _engine.TogglePause();
                SendResponse(stream, "200 OK", "application/json; charset=utf-8", string.Format("{{\"paused\":{0}}}", paused ? "true" : "false"));
                return;
            }
            if (method == "POST" && path == "/api/notes/save")
            {
                var d = ParseBody(body);
                NoteItem item = _engine.SaveNoteItem(GetStr(d, "id", ""), GetStr(d, "title", ""), GetStr(d, "content", ""), GetStr(d, "tag", "General"), GetBool(d, "pinned", false));
                SendResponse(stream, "200 OK", "application/json; charset=utf-8", _json.Serialize(item));
                return;
            }
            if (method == "POST" && path == "/api/notes/delete")
            {
                var d = ParseBody(body);
                _engine.DeleteNoteItem(GetStr(d, "id", ""));
                SendResponse(stream, "200 OK", "application/json; charset=utf-8", "{\"ok\":true}");
                return;
            }
            if (method == "POST" && path == "/api/meetings")
            {
                var d = ParseBody(body);
                _engine.AddMeeting(
                    GetStr(d, "date", DateTime.Now.ToString("yyyy-MM-dd")),
                    GetStr(d, "time", "16:30"),
                    GetStr(d, "title", "Teams Meeting"),
                    GetStr(d, "app", "Microsoft Teams"),
                    GetStr(d, "recurrence", "once"),
                    GetInt(d, "dayOfWeek", -1),
                    GetInt(d, "dayOfMonth", -1));
                SendResponse(stream, "200 OK", "application/json; charset=utf-8", "{\"ok\":true}");
                return;
            }
            if (method == "POST" && path == "/api/meetings/delete")
            {
                var d = ParseBody(body);
                _engine.DeleteMeeting(GetStr(d, "id", ""));
                SendResponse(stream, "200 OK", "application/json; charset=utf-8", "{\"ok\":true}");
                return;
            }
            if (method == "POST" && path == "/api/meetings/sync")
            {
                int count = _engine.SyncCalendars();
                SendResponse(stream, "200 OK", "application/json; charset=utf-8", string.Format("{{\"synced\":{0}}}", count));
                return;
            }
            if (method == "POST" && path == "/api/update/check")
            {
                SendResponse(stream, "200 OK", "application/json; charset=utf-8", _engine.CheckUpdatesJson());
                return;
            }
            if (method == "POST" && path == "/api/update/install")
            {
                string err;
                bool ok = _engine.StartUpdateInstall(out err);
                string resp = ok
                    ? "{\"ok\":true,\"status\":\"installing\"}"
                    : _json.Serialize(new Dictionary<string, object> { { "ok", false }, { "error", err } });
                SendResponse(stream, "200 OK", "application/json; charset=utf-8", resp);
                return;
            }
            if (method == "GET" && path == "/api/export.csv")
            {
                string csv = _engine.BuildCsv();
                byte[] bytes = Encoding.UTF8.GetBytes(csv);
                string hdr = "HTTP/1.1 200 OK\r\nContent-Type: text/csv; charset=utf-8\r\nContent-Disposition: attachment; filename=\"worklog-export.csv\"\r\nCache-Control: no-store\r\nContent-Length: " + bytes.Length + "\r\nConnection: close\r\n\r\n";
                byte[] hdrBytes = Encoding.ASCII.GetBytes(hdr);
                stream.Write(hdrBytes, 0, hdrBytes.Length);
                stream.Write(bytes, 0, bytes.Length);
                return;
            }
            SendResponse(stream, "404 Not Found", "text/plain; charset=utf-8", "Not found");
        }

        private static void SendResponse(NetworkStream stream, string status, string contentType, string content)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(content ?? "");
            string hdr = "HTTP/1.1 " + status + "\r\nContent-Type: " + contentType + "\r\nCache-Control: no-store\r\nContent-Length: " + bytes.Length + "\r\nConnection: close\r\n\r\n";
            byte[] hdrBytes = Encoding.ASCII.GetBytes(hdr);
            stream.Write(hdrBytes, 0, hdrBytes.Length);
            stream.Write(bytes, 0, bytes.Length);
        }

        private static void SendBytesResponse(NetworkStream stream, string status, string contentType, byte[] bytes)
        {
            if (bytes == null)
            {
                SendResponse(stream, "404 Not Found", "text/plain; charset=utf-8", "Asset not found");
                return;
            }
            string hdr = "HTTP/1.1 " + status + "\r\nContent-Type: " + contentType + "\r\nCache-Control: public, max-age=3600\r\nContent-Length: " + bytes.Length + "\r\nConnection: close\r\n\r\n";
            byte[] hdrBytes = Encoding.ASCII.GetBytes(hdr);
            stream.Write(hdrBytes, 0, hdrBytes.Length);
            stream.Write(bytes, 0, bytes.Length);
        }

        public void Dispose()
        {
            _running = false;
            try { if (_listener != null) _listener.Stop(); } catch { }
        }
    }
}
