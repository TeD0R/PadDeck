// A very small HTTP server for the web UI, and the JSON helpers it needs.
// Hand-rolled on purpose: HttpListener can need admin rights on Windows, and .NET Framework has
// no System.Text.Json. It listens on the loopback address only. Shared by both builds, so C# 5.
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace PadDeck
{
    class HttpRequest
    {
        public string Method = "", Path = "/", Query = "", Body = "";
        public readonly Dictionary<string, string> Headers = new Dictionary<string, string>();   // names in lower case

        public string Header(string name) { string v; return Headers.TryGetValue(name, out v) ? v : null; }

        public string Param(string name)
        {
            foreach (var pair in Query.Split('&'))
            {
                int eq = pair.IndexOf('=');
                if (eq > 0 && pair.Substring(0, eq) == name) return Uri.UnescapeDataString(pair.Substring(eq + 1));
            }
            return null;
        }
    }

    class HttpReply
    {
        public int Status = 200;
        public string Type = "application/json; charset=utf-8";
        public byte[] Body = new byte[0];

        public static HttpReply Text(int status, string type, string text)
        {
            return new HttpReply { Status = status, Type = type, Body = new UTF8Encoding(false).GetBytes(text) };
        }
        public static HttpReply Json(string json) { return Text(200, "application/json; charset=utf-8", json); }
        public static HttpReply Error(int status, string message)
        {
            return Text(status, "application/json; charset=utf-8", "{\"ok\":false,\"error\":" + PadJson.Quote(message) + "}");
        }
    }

    class HttpServer
    {
        const int MaxHead = 16 * 1024, MaxBody = 64 * 1024;

        TcpListener listener;
        Func<HttpRequest, HttpReply> handler;
        volatile bool stopped;
        public int Port { get; private set; }

        // Tries `first`, then the next few ports. Returns false if none was free.
        public bool Start(int first, Func<HttpRequest, HttpReply> onRequest)
        {
            handler = onRequest;
            for (int port = first; port < first + 10; port++)
            {
                try
                {
                    var l = new TcpListener(IPAddress.Loopback, port);
                    l.Start();
                    listener = l;
                    Port = port;
                    var t = new Thread(Accept) { IsBackground = true, Name = "PadDeck web" };
                    t.Start();
                    return true;
                }
                catch (SocketException) { }
            }
            return false;
        }

        public void Stop()
        {
            stopped = true;
            try { if (listener != null) listener.Stop(); } catch (SocketException) { }
        }

        void Accept()
        {
            while (!stopped)
            {
                TcpClient client;
                try { client = listener.AcceptTcpClient(); }
                catch (SocketException) { return; }
                catch (ObjectDisposedException) { return; }
                ThreadPool.QueueUserWorkItem(delegate { Serve(client); });
            }
        }

        void Serve(TcpClient client)
        {
            try
            {
                using (client)
                {
                    client.ReceiveTimeout = 3000;
                    client.SendTimeout = 3000;
                    var stream = client.GetStream();
                    HttpReply reply;
                    HttpRequest req = Read(stream);
                    if (req == null) reply = HttpReply.Error(400, "Bad request");
                    else
                    {
                        try { reply = handler(req); }
                        catch (Exception e) { reply = HttpReply.Error(500, e.Message); }
                    }
                    Write(stream, reply);
                }
            }
            catch (IOException) { }
            catch (SocketException) { }
            catch (ObjectDisposedException) { }
        }

        static HttpRequest Read(Stream stream)
        {
            var data = new List<byte>();
            var buf = new byte[4096];
            int end = -1;
            while (end < 0)
            {
                int n = stream.Read(buf, 0, buf.Length);
                if (n <= 0) return null;
                for (int i = 0; i < n; i++) data.Add(buf[i]);
                end = IndexOfHeadEnd(data);
                if (end < 0 && data.Count > MaxHead) return null;
            }
            string head = Encoding.ASCII.GetString(data.GetRange(0, end).ToArray());
            var lines = head.Split(new[] { "\r\n" }, StringSplitOptions.None);
            var first = lines[0].Split(' ');
            if (first.Length < 3) return null;
            var req = new HttpRequest { Method = first[0] };
            string target = first[1];
            int q = target.IndexOf('?');
            req.Path = q < 0 ? target : target.Substring(0, q);
            req.Query = q < 0 ? "" : target.Substring(q + 1);
            for (int i = 1; i < lines.Length; i++)
            {
                int colon = lines[i].IndexOf(':');
                if (colon > 0) req.Headers[lines[i].Substring(0, colon).Trim().ToLowerInvariant()] = lines[i].Substring(colon + 1).Trim();
            }
            int length = 0;
            string cl = req.Header("content-length");
            if (cl != null && (!int.TryParse(cl, out length) || length < 0 || length > MaxBody)) return null;
            int have = data.Count - (end + 4);
            var body = new List<byte>();
            if (have > 0) body.AddRange(data.GetRange(end + 4, Math.Min(have, length)));
            while (body.Count < length)
            {
                int n = stream.Read(buf, 0, Math.Min(buf.Length, length - body.Count));
                if (n <= 0) return null;
                for (int i = 0; i < n; i++) body.Add(buf[i]);
            }
            req.Body = Encoding.UTF8.GetString(body.ToArray());
            return req;
        }

        static int IndexOfHeadEnd(List<byte> d)
        {
            for (int i = 0; i + 3 < d.Count; i++)
                if (d[i] == 13 && d[i + 1] == 10 && d[i + 2] == 13 && d[i + 3] == 10) return i;
            return -1;
        }

        static void Write(Stream stream, HttpReply r)
        {
            string reason = r.Status == 200 ? "OK" : r.Status == 400 ? "Bad Request" : r.Status == 403 ? "Forbidden"
                          : r.Status == 404 ? "Not Found" : r.Status == 405 ? "Method Not Allowed" : "Error";
            string head = "HTTP/1.1 " + r.Status + " " + reason + "\r\n"
                + "Content-Type: " + r.Type + "\r\n"
                + "Content-Length: " + r.Body.Length + "\r\n"
                + "Cache-Control: no-store\r\n"
                + "X-Content-Type-Options: nosniff\r\n"
                + "X-Frame-Options: DENY\r\n"
                + "Referrer-Policy: no-referrer\r\n"
                + "Content-Security-Policy: default-src 'self'; style-src 'self' 'unsafe-inline'; script-src 'self' 'unsafe-inline'; connect-src 'self'; img-src 'self' data:\r\n"
                + "Connection: close\r\n\r\n";
            var h = Encoding.ASCII.GetBytes(head);
            stream.Write(h, 0, h.Length);
            stream.Write(r.Body, 0, r.Body.Length);
            stream.Flush();
        }
    }

    // JSON, as little as the UI needs: writing strings, and reading a flat object of strings and numbers.
    static class PadJson
    {
        public static string Quote(string s)
        {
            if (s == null) return "null";
            var b = new StringBuilder("\"");
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': b.Append("\\\""); break;
                    case '\\': b.Append("\\\\"); break;
                    case '\n': b.Append("\\n"); break;
                    case '\r': b.Append("\\r"); break;
                    case '\t': b.Append("\\t"); break;
                    default:
                        if (c < 32 || c == '\u2028' || c == '\u2029') b.Append("\\u").Append(((int)c).ToString("x4"));
                        else b.Append(c);
                        break;
                }
            }
            return b.Append('"').ToString();
        }

        // {"a":"text","b":12,"c":true} -> a=text, b=12, c=true. Null for anything else (nested values included).
        public static Dictionary<string, string> ParseFlat(string text)
        {
            int i = 0;
            var result = new Dictionary<string, string>();
            Skip(text, ref i);
            if (i >= text.Length || text[i++] != '{') return null;
            Skip(text, ref i);
            if (i < text.Length && text[i] == '}') return result;
            while (true)
            {
                Skip(text, ref i);
                string key = ReadString(text, ref i);
                if (key == null) return null;
                Skip(text, ref i);
                if (i >= text.Length || text[i++] != ':') return null;
                Skip(text, ref i);
                string value;
                if (i < text.Length && text[i] == '"') value = ReadString(text, ref i);
                else
                {
                    int start = i;
                    while (i < text.Length && ",} \t\r\n".IndexOf(text[i]) < 0) i++;
                    value = text.Substring(start, i - start);
                    if (value.Length == 0 || value[0] == '{' || value[0] == '[') return null;
                }
                if (value == null) return null;
                result[key] = value;
                Skip(text, ref i);
                if (i >= text.Length) return null;
                if (text[i] == ',') { i++; continue; }
                return text[i] == '}' ? result : null;
            }
        }

        static void Skip(string s, ref int i) { while (i < s.Length && " \t\r\n".IndexOf(s[i]) >= 0) i++; }

        static string ReadString(string s, ref int i)
        {
            if (i >= s.Length || s[i] != '"') return null;
            i++;
            var b = new StringBuilder();
            while (i < s.Length)
            {
                char c = s[i++];
                if (c == '"') return b.ToString();
                if (c != '\\') { b.Append(c); continue; }
                if (i >= s.Length) return null;
                char e = s[i++];
                switch (e)
                {
                    case 'n': b.Append('\n'); break;
                    case 'r': b.Append('\r'); break;
                    case 't': b.Append('\t'); break;
                    case 'b': b.Append('\b'); break;
                    case 'f': b.Append('\f'); break;
                    case 'u':
                        int code;
                        if (i + 4 > s.Length || !int.TryParse(s.Substring(i, 4), System.Globalization.NumberStyles.HexNumber, null, out code)) return null;
                        b.Append((char)code);
                        i += 4;
                        break;
                    default: b.Append(e); break;
                }
            }
            return null;
        }
    }
}
