using System;
using System.Collections.Generic;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using Xunit;

namespace AgentBridge.Core.Tests.Http
{
    public class RouterTests
    {
        private readonly List<string> _log = new List<string>();

        private Router NewRouter()
        {
            var r = new Router(() => "2026-09-26T09:31:00.000-04:00", s => _log.Add(s));
            r.Add("GET", "/v1/charts/{chartId}", req => JsonValue.NewObject().Add("id", JsonValue.String(req.PathParams["chartId"])));
            r.Add("POST", "/v1/plans/check", req => JsonValue.String("check"));
            r.Add("POST", "/v1/plans/{planId}", req => JsonValue.String("plan " + req.PathParams["planId"]));
            r.Add("GET", "/v1/instruments/{fullName}", req => JsonValue.String(req.PathParams["fullName"]));
            r.Add("GET", "/v1/boom", req => { throw new Exception("secret"); });
            r.Add("GET", "/v1/bad", req => { throw new BridgeException(ErrorCode.ChartLoading, "loading", JsonValue.NewObject().Add("retryAfterMs", JsonValue.Number(500L))); });
            r.Add("POST", "/v1/strict", req => { BridgeJson.Parse(req.Body).EnsureOnly("a"); return JsonValue.Null(); });
            r.Add("GET", "/v1/leak", req => JsonValue.NewObject().Add("password", JsonValue.String("x")));
            return r;
        }

        private static HttpRequest Req(string method, string target, string body = "")
        {
            var q = new HttpRequest { Method = method, Body = body };
            q.SetTarget(target);
            return q;
        }

        [Fact]
        public void SuccessEnvelopeHasDataAndMeta()
        {
            var resp = NewRouter().Handle(Req("GET", "/v1/charts/c1"));
            Assert.Equal(200, resp.Status);
            Assert.Equal("{\"ok\":true,\"data\":{\"id\":\"c1\"},\"meta\":{\"bridgeTime\":\"2026-09-26T09:31:00.000-04:00\",\"apiVersion\":\"1.0\"}}", resp.Body);
        }

        [Fact]
        public void PathParamIsDecoded()
        {
            var resp = NewRouter().Handle(Req("GET", "/v1/instruments/MNQ%2012-26"));
            Assert.Contains("\"data\":\"MNQ 12-26\"", resp.Body);
        }

        [Fact]
        public void LiteralBeatsParam()
        {
            Assert.Contains("\"data\":\"check\"", NewRouter().Handle(Req("POST", "/v1/plans/check")).Body);
            Assert.Contains("\"data\":\"plan p_0001\"", NewRouter().Handle(Req("POST", "/v1/plans/p_0001")).Body);
        }

        [Fact]
        public void UnknownRouteAndWrongMethodAre404()
        {
            var r = NewRouter();
            Assert.Equal(404, r.Handle(Req("GET", "/v1/nope")).Status);
            var resp = r.Handle(Req("DELETE", "/v1/charts/c1"));
            Assert.Equal(404, resp.Status);
            Assert.Contains("\"code\":\"NOT_FOUND\"", resp.Body);
        }

        [Fact]
        public void BridgeExceptionKeepsCodeRetryableAndDetails()
        {
            var resp = NewRouter().Handle(Req("GET", "/v1/bad"));
            Assert.Equal(409, resp.Status);
            Assert.Equal("{\"ok\":false,\"error\":{\"code\":\"CHART_LOADING\",\"message\":\"loading\",\"retryable\":true,\"details\":{\"retryAfterMs\":500}}}", resp.Body);
        }

        [Fact]
        public void UnknownFieldIsInvalidArgumentWithField()
        {
            var resp = NewRouter().Handle(Req("POST", "/v1/strict", "{\"a\":1,\"b\":2}"));
            Assert.Equal(400, resp.Status);
            Assert.Contains("\"details\":{\"field\":\"b\"}", resp.Body);
        }

        [Fact]
        public void BadJsonIsInvalidArgument()
        {
            var resp = NewRouter().Handle(Req("POST", "/v1/strict", "{\"a\":1,}"));
            Assert.Equal(400, resp.Status);
            Assert.Contains("INVALID_ARGUMENT", resp.Body);
        }

        [Fact]
        public void UnexpectedExceptionIsGenericInternalAndLogged()
        {
            var resp = NewRouter().Handle(Req("GET", "/v1/boom"));
            Assert.Equal(500, resp.Status);
            Assert.DoesNotContain("secret", resp.Body);
            Assert.Contains(_log, l => l.Contains("secret"));
        }

        [Fact]
        public void RedactionHitIsScrubbedCountedAndLogged()
        {
            var resp = NewRouter().Handle(Req("GET", "/v1/leak"));
            Assert.Contains("\"password\":\"[REDACTED]\"", resp.Body);
            Assert.Contains("\"redacted\":1", resp.Body);
            Assert.Contains(_log, l => l.StartsWith("REDACTION HIT on /v1/leak"));
        }

        [Fact]
        public void DuplicateRouteThrows()
        {
            var r = new Router(null, null).Add("GET", "/a", q => null);
            Assert.Throws<InvalidOperationException>(() => r.Add("GET", "/a", q => null));
        }
    }
}
