using System.IO;
using System.Net.Sockets;
using System.Text;

namespace AgentBridge.Core.Tests.Http
{
    /// <summary>Sends exact bytes to the server and reads the whole response (tests need full control of headers).</summary>
    public static class RawHttp
    {
        public static (int status, string body) Send(int port, string rawHead, byte[] body = null)
        {
            using (var c = new TcpClient("127.0.0.1", port))
            using (var s = c.GetStream())
            {
                c.ReceiveTimeout = 15000;
                var h = Encoding.ASCII.GetBytes(rawHead);
                try
                {
                    s.Write(h, 0, h.Length);
                    if (body != null) s.Write(body, 0, body.Length);
                }
                catch (IOException) { /* server may answer early (413) and close */ }
                var ms = new MemoryStream();
                var buf = new byte[8192];
                try
                {
                    int n;
                    while ((n = s.Read(buf, 0, buf.Length)) > 0) ms.Write(buf, 0, n);
                }
                catch (IOException) { }
                var text = Encoding.UTF8.GetString(ms.ToArray());
                int status = int.Parse(text.Substring(9, 3));
                int sep = text.IndexOf("\r\n\r\n");
                return (status, text.Substring(sep + 4));
            }
        }

        public static (int status, string body) Get(int port, string path, string token, string host = null, string extra = "")
        {
            var head = "GET " + path + " HTTP/1.1\r\nHost: " + (host ?? "127.0.0.1:" + port) + "\r\n"
                       + (token != null ? "Authorization: Bearer " + token + "\r\n" : "") + extra + "\r\n";
            return Send(port, head);
        }
    }
}
