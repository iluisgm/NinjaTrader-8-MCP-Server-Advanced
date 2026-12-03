using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AgentBridge.Core.Http;
using Xunit;

namespace AgentBridge.Core.Tests.Http
{
    public class LoopbackHttpServerTests : IDisposable
    {
        private const string Token = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        private readonly LoopbackHttpServer _server;
        private int _delayMs;

        public LoopbackHttpServerTests()
        {
            _server = new LoopbackHttpServer(0, Token, req =>
            {
                if (_delayMs > 0) Thread.Sleep(_delayMs);
                return new HttpResponse(200, "{\"ok\":true,\"path\":\"" + req.Path + "\",\"len\":" + req.Body.Length + "}");
            });
            _server.Start();
        }

        public void Dispose() { _server.Stop(); }

        private int Port { get { return _server.BoundPort; } }

        [Fact]
        public void RightTokenGives200()
        {
            var r = RawHttp.Get(Port, "/v1/status?x=1", Token);
            Assert.Equal(200, r.status);
            Assert.Contains("\"path\":\"/v1/status\"", r.body);
        }

        [Fact]
        public void HttpClientWorksToo()
        {
            using (var http = new HttpClient())
            {
                var req = new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1:" + Port + "/v1/status");
                req.Headers.Add("Authorization", "Bearer " + Token);
                var resp = http.SendAsync(req).Result;
                Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
                Assert.Equal("application/json; charset=utf-8", resp.Content.Headers.ContentType.ToString());
            }
        }

        [Fact]
        public void MissingTokenGives401()
        {
            var r = RawHttp.Get(Port, "/v1/status", null);
            Assert.Equal(401, r.status);
            Assert.Contains("\"code\":\"UNAUTHORIZED\"", r.body);
        }

        [Fact]
        public void WrongTokenGives401()
        {
            Assert.Equal(401, RawHttp.Get(Port, "/v1/status", "nope").status);
            Assert.Equal(401, RawHttp.Get(Port, "/v1/status", Token.Substring(1) + "0").status);
        }

        [Fact]
        public void OriginGives403EvenWithToken()
        {
            var r = RawHttp.Get(Port, "/v1/status", Token, extra: "Origin: http://example.com\r\n");
            Assert.Equal(403, r.status);
            Assert.Contains("FORBIDDEN_ORIGIN", r.body);
        }

        [Fact]
        public void ForeignHostGives403()
        {
            var r = RawHttp.Get(Port, "/v1/status", Token, host: "evil.com");
            Assert.Equal(403, r.status);
            Assert.Contains("FORBIDDEN_HOST", r.body);
        }

        [Fact]
        public void LocalhostHostIsAccepted()
        {
            Assert.Equal(200, RawHttp.Get(Port, "/v1/status", Token, host: "localhost:" + Port).status);
        }

        [Fact]
        public void BodyOver256KbGives413()
        {
            var body = new byte[300 * 1024];
            var head = "POST /v1/plans HTTP/1.1\r\nHost: 127.0.0.1:" + Port + "\r\nAuthorization: Bearer " + Token + "\r\nContent-Length: " + body.Length + "\r\n\r\n";
            var r = RawHttp.Send(Port, head, body);
            Assert.Equal(413, r.status);
            Assert.Contains("PAYLOAD_TOO_LARGE", r.body);
        }

        [Fact]
        public void ChunkedGives400()
        {
            var head = "POST /v1/plans HTTP/1.1\r\nHost: 127.0.0.1:" + Port + "\r\nAuthorization: Bearer " + Token + "\r\nTransfer-Encoding: chunked\r\n\r\n0\r\n\r\n";
            Assert.Equal(400, RawHttp.Send(Port, head).status);
        }

        [Fact]
        public void BodyIsReadByContentLength()
        {
            var body = Encoding.UTF8.GetBytes("{\"a\":\"é\"}");
            var head = "POST /v1/plans HTTP/1.1\r\nHost: 127.0.0.1:" + Port + "\r\nAuthorization: Bearer " + Token + "\r\nContent-Length: " + body.Length + "\r\n\r\n";
            var r = RawHttp.Send(Port, head, body);
            Assert.Equal(200, r.status);
            Assert.Contains("\"len\":9", r.body);
        }

        [Fact]
        public void BoundToLoopbackOnly()
        {
            Assert.Equal(IPAddress.Loopback, _server.LocalEndpoint.Address);
        }

        [Fact]
        public void NewTokenIs64HexAndRandom()
        {
            var a = TokenAuth.NewToken();
            var b = TokenAuth.NewToken();
            Assert.Equal(64, a.Length);
            Assert.True(a.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')));
            Assert.NotEqual(a, b);
        }

        [Fact]
        public void TokenCompare()
        {
            Assert.True(TokenAuth.Equal("abc", "abc"));
            Assert.False(TokenAuth.Equal("abc", "abd"));
            Assert.False(TokenAuth.Equal("abc", "abcd"));
            Assert.False(TokenAuth.Equal(null, "a"));
        }

        [Fact]
        public void NineSlowParallelRequestsAllComplete()
        {
            _delayMs = 300;
            var tasks = Enumerable.Range(0, 9).Select(i => Task.Run(() => RawHttp.Get(Port, "/v1/status", Token).status)).ToArray();
            Assert.True(Task.WaitAll(tasks, 15000));
            Assert.All(tasks, t => Assert.Equal(200, t.Result));
        }

        [Fact]
        public void PortInUseThrowsClearly()
        {
            var second = new LoopbackHttpServer(Port, Token, r => null);
            var ex = Assert.Throws<InvalidOperationException>(() => second.Start());
            Assert.Contains("127.0.0.1:" + Port, ex.Message);
        }

        [Fact]
        public void HandlerExceptionGives500Generic()
        {
            using (var s = new LoopbackHttpServer(0, Token, r => { throw new Exception("secret detail"); }))
            {
                s.Start();
                var r = RawHttp.Get(s.BoundPort, "/v1/status", Token);
                Assert.Equal(500, r.status);
                Assert.DoesNotContain("secret detail", r.body);
            }
        }
    }
}
