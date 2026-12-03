using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AgentBridge.Core.Http
{
    /// <summary>
    /// Minimal HTTP/1.1 server bound to 127.0.0.1 only (API.md §1–2). One request per connection, Content-Length bodies
    /// only, at most 8 connections handled at once. Guards run before the handler: Origin → Host → bearer token.
    /// </summary>
    public sealed class LoopbackHttpServer : IDisposable
    {
        public const int MaxBodyBytes = 256 * 1024;
        public const int MaxHeaders = 64;
        public const int MaxHeaderLineBytes = 8 * 1024;
        public const int MaxConcurrent = 8;
        public const int ReadTimeoutMs = 10000;

        private readonly int _port;
        private readonly string _token;
        private readonly Func<HttpRequest, HttpResponse> _handler;
        private readonly Action<string> _log;
        private readonly SemaphoreSlim _slots = new SemaphoreSlim(MaxConcurrent, MaxConcurrent);
        private readonly ConcurrentDictionary<TcpClient, byte> _open = new ConcurrentDictionary<TcpClient, byte>();
        private TcpListener _listener;
        private CancellationTokenSource _cts;
        private Task _acceptLoop;

        public LoopbackHttpServer(int port, string token, Func<HttpRequest, HttpResponse> handler, Action<string> log = null)
        {
            if (string.IsNullOrEmpty(token)) throw new ArgumentException("token required", "token");
            if (handler == null) throw new ArgumentNullException("handler");
            _port = port;
            _token = token;
            _handler = handler;
            _log = log ?? (s => { });
        }

        /// <summary>The port actually bound (differs from the requested one when 0 was requested).</summary>
        public int BoundPort { get; private set; }

        public IPEndPoint LocalEndpoint { get { return _listener == null ? null : (IPEndPoint)_listener.LocalEndpoint; } }

        public void Start()
        {
            if (_listener != null) throw new InvalidOperationException("Already started");
            var listener = new TcpListener(IPAddress.Loopback, _port);
            SocketHandleInheritance.Clear(listener.Server);
            try
            {
                listener.Start();
            }
            catch (SocketException ex)
            {
                throw new InvalidOperationException("Cannot listen on 127.0.0.1:" + _port + " (" + ex.SocketErrorCode + "). Is the port in use?", ex);
            }
            _listener = listener;
            BoundPort = ((IPEndPoint)listener.LocalEndpoint).Port;
            _cts = new CancellationTokenSource();
            _acceptLoop = Task.Run(() => AcceptLoop(_cts.Token));
        }

        public void Stop()
        {
            if (_listener == null) return;
            _cts.Cancel();
            try { _listener.Stop(); } catch (SocketException) { }
            foreach (var c in _open.Keys) { try { c.Close(); } catch (Exception) { } }
            try { _acceptLoop.Wait(2000); } catch (AggregateException) { }
            _listener = null;
        }

        public void Dispose() { Stop(); }

        private async Task AcceptLoop(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync().ConfigureAwait(false);
                    SocketHandleInheritance.Clear(client.Client);
                }
                catch (ObjectDisposedException) { return; }
                catch (SocketException) { if (ct.IsCancellationRequested) return; continue; }
                catch (InvalidOperationException) { return; }

                await _slots.WaitAsync().ConfigureAwait(false);
                _open[client] = 0;
                var ignored = Task.Run(() =>
                {
                    try { Handle(client); }
                    catch (Exception ex) { _log("connection error: " + ex.GetType().Name); }
                    finally
                    {
                        byte b;
                        _open.TryRemove(client, out b);
                        try { client.Close(); } catch (Exception) { }
                        _slots.Release();
                    }
                });
            }
        }

        private void Handle(TcpClient client)
        {
            using (var stream = client.GetStream())
            {
                stream.ReadTimeout = ReadTimeoutMs;
                stream.WriteTimeout = ReadTimeoutMs;
                HttpResponse response;
                bool early;
                try
                {
                    var req = ReadRequest(stream);
                    early = req.Item2 != null;
                    response = req.Item2 ?? Guard(req.Item1) ?? Invoke(req.Item1);
                }
                catch (IOException)
                {
                    return; // timeout or client went away: nothing to answer
                }
                Write(stream, response);
                if (early) DrainAndClose(client, stream);
            }
        }

        /// <summary>
        /// After an answer sent before the whole request was read (413, bad headers): stop sending, then read and drop what
        /// the client is still sending (≤ 2 MB, ≤ 2 s). Closing with unread data makes Windows reset the connection, and the
        /// client would lose the answer.
        /// </summary>
        private static void DrainAndClose(TcpClient client, Stream stream)
        {
            try
            {
                client.Client.Shutdown(SocketShutdown.Send);
                stream.ReadTimeout = 2000;
                var buf = new byte[16384];
                long total = 0;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                int n;
                while (total < 2 * 1024 * 1024 && sw.ElapsedMilliseconds < 2000 && (n = stream.Read(buf, 0, buf.Length)) > 0) total += n;
            }
            catch (Exception) { }
        }

        private HttpResponse Invoke(HttpRequest req)
        {
            try
            {
                return _handler(req) ?? HttpResponse.Error(500, "INTERNAL", "Internal error. See the bridge log.", false);
            }
            catch (Exception ex)
            {
                _log("handler error on " + req.Path + ": " + ex.GetType().Name + ": " + ex.Message);
                return HttpResponse.Error(500, "INTERNAL", "Internal error. See the bridge log.", false);
            }
        }

        /// <summary>Returns an error response if a guard fails, else null.</summary>
        private HttpResponse Guard(HttpRequest req)
        {
            if (req.Header("Origin") != null)
                return HttpResponse.Error(403, "FORBIDDEN_ORIGIN", "Requests from a browser are not allowed.", false);
            var host = req.Header("Host");
            string p = BoundPort.ToString(CultureInfo.InvariantCulture);
            if (host == null || !(string.Equals(host, "127.0.0.1:" + p, StringComparison.Ordinal)
                                  || string.Equals(host, "localhost:" + p, StringComparison.OrdinalIgnoreCase)))
                return HttpResponse.Error(403, "FORBIDDEN_HOST", "Host must be 127.0.0.1:" + p + " or localhost:" + p + ".", false);
            if (!TokenAuth.CheckBearer(req.Header("Authorization"), _token))
                return HttpResponse.Error(401, "UNAUTHORIZED", "Missing or wrong access key.", false);
            return null;
        }

        /// <summary>Reads one request. Item2 is an early error response (the request was not fully read).</summary>
        private static Tuple<HttpRequest, HttpResponse> ReadRequest(Stream stream)
        {
            var req = new HttpRequest();
            string requestLine = ReadLine(stream);
            if (requestLine == null) throw new IOException("closed");
            var parts = requestLine.Split(' ');
            if (parts.Length != 3 || !parts[2].StartsWith("HTTP/1.", StringComparison.Ordinal) || parts[1].Length == 0 || parts[1][0] != '/')
                return Early(req, HttpResponse.Error(400, "INVALID_ARGUMENT", "Malformed request line.", false));
            req.Method = parts[0];
            req.SetTarget(parts[1]);

            int count = 0;
            while (true)
            {
                string line = ReadLine(stream);
                if (line == null) throw new IOException("closed");
                if (line.Length == 0) break;
                if (++count > MaxHeaders) return Early(req, HttpResponse.Error(400, "INVALID_ARGUMENT", "Too many headers.", false));
                int colon = line.IndexOf(':');
                if (colon <= 0) return Early(req, HttpResponse.Error(400, "INVALID_ARGUMENT", "Malformed header.", false));
                req.Headers[line.Substring(0, colon).Trim()] = line.Substring(colon + 1).Trim();
            }

            if (req.Header("Transfer-Encoding") != null)
                return Early(req, HttpResponse.Error(400, "INVALID_ARGUMENT", "Transfer-Encoding is not supported; send Content-Length.", false));
            int length = 0;
            var cl = req.Header("Content-Length");
            if (cl != null && (!int.TryParse(cl, NumberStyles.None, CultureInfo.InvariantCulture, out length) || length < 0))
                return Early(req, HttpResponse.Error(400, "INVALID_ARGUMENT", "Bad Content-Length.", false));
            if (length > MaxBodyBytes)
                return Early(req, HttpResponse.Error(413, "PAYLOAD_TOO_LARGE", "Request body larger than 256 KB.", false));
            if (length > 0)
            {
                var body = new byte[length];
                int read = 0;
                while (read < length)
                {
                    int n = stream.Read(body, read, length - read);
                    if (n <= 0) throw new IOException("closed");
                    read += n;
                }
                try
                {
                    req.Body = new UTF8Encoding(false, true).GetString(body);
                }
                catch (DecoderFallbackException)
                {
                    return Early(req, HttpResponse.Error(400, "INVALID_ARGUMENT", "Body is not valid UTF-8.", false));
                }
            }
            return Tuple.Create(req, (HttpResponse)null);
        }

        private static Tuple<HttpRequest, HttpResponse> Early(HttpRequest req, HttpResponse r) { return Tuple.Create(req, r); }

        /// <summary>Reads one CRLF-terminated ASCII line (max 8 KB). Returns null at end of stream before any byte.</summary>
        private static string ReadLine(Stream stream)
        {
            var sb = new StringBuilder();
            while (true)
            {
                int b = stream.ReadByte();
                if (b < 0) return sb.Length == 0 ? null : sb.ToString();
                if (b == '\n')
                {
                    if (sb.Length > 0 && sb[sb.Length - 1] == '\r') sb.Length--;
                    return sb.ToString();
                }
                sb.Append((char)b);
                if (sb.Length > MaxHeaderLineBytes) throw new IOException("header line too long");
            }
        }

        private static void Write(Stream stream, HttpResponse r)
        {
            var body = Encoding.UTF8.GetBytes(r.Body);
            var head = "HTTP/1.1 " + r.Status.ToString(CultureInfo.InvariantCulture) + " " + HttpResponse.ReasonPhrase(r.Status) + "\r\n"
                       + "Content-Type: application/json; charset=utf-8\r\n"
                       + "Content-Length: " + body.Length.ToString(CultureInfo.InvariantCulture) + "\r\n"
                       + "Connection: close\r\n\r\n";
            var h = Encoding.ASCII.GetBytes(head);
            try
            {
                stream.Write(h, 0, h.Length);
                stream.Write(body, 0, body.Length);
                stream.Flush();
            }
            catch (IOException) { }
        }
    }

    internal static class SocketHandleInheritance
    {
        private const uint HandleFlagInherit = 1;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetHandleInformation(IntPtr handle, uint mask, uint flags);

        internal static void Clear(Socket socket)
        {
            // .NET Framework sockets are inheritable. A child with redirected stdio can
            // otherwise keep the bridge port alive after Stop(). Clear before listening/serving.
            try
            {
                if (Environment.OSVersion.Platform == PlatformID.Win32NT)
                    SetHandleInformation(socket.Handle, HandleFlagInherit, 0);
            }
            catch (Exception) { /* Best effort: a handle-flag failure must not stop the bridge. */ }
        }
    }
}
