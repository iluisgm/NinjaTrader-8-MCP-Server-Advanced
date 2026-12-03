using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using Xunit;

namespace AgentBridge.Core.Tests.Http
{
    /// <summary>Locks the route list to API.md §10 and the D-001 forbidden-segment rule.</summary>
    public class RouteGuardTests
    {
        private static List<string> RoutesFromApiDoc()
        {
            var path = Path.Combine(RepoPaths.Root, "design", "API.md");
            Assert.True(File.Exists(path), "design/API.md not found at " + path);
            var lines = File.ReadAllLines(path);
            int start = Array.FindIndex(lines, l => l.StartsWith("## 10. Route list", StringComparison.Ordinal));
            Assert.True(start >= 0, "API.md has no '## 10. Route list' section");
            int open = Array.FindIndex(lines, start, l => l.Trim() == "```");
            int close = Array.FindIndex(lines, open + 1, l => l.Trim() == "```");
            return lines.Skip(open + 1).Take(close - open - 1)
                .Where(l => l.Trim().Length > 0)
                .Select(l => Regex.Replace(l.Trim(), @"\s+", " "))
                .ToList();
        }

        [Fact]
        public void RoutesAllEqualsApiDoc()
        {
            Assert.Equal(RoutesFromApiDoc(), Routes.All.ToList());
            // 38 + POST /v1/alerts/conditions (D-047) + POST /v1/ultra/off (D-060) = 40; + POST /v1/drawings/display (D-070) = 41;
            // + the eleven routes of D-062 to D-069 (API.md §5.11) = 52
            Assert.Equal(52, Routes.All.Count);
        }

        /// <summary>The eleven routes the owner approved on 2026-10-03, by an explicit list (spec §7.1, R8): nothing was renamed to get past the guard.</summary>
        private static readonly string[] Approved2026_10_03 =
        {
            "POST /v1/plans/{planId}/arm", "POST /v1/plans/{planId}/reject", "POST /v1/trade/enter", "POST /v1/trade/scale-in", "POST /v1/trade/scale-out",
            "POST /v1/trade/close", "POST /v1/trade/flatten", "POST /v1/trade/cancel-order", "POST /v1/trade/move-stop", "GET /v1/trade/results/{requestId}", "POST /v1/notices",
        };

        [Fact]
        public void TheElevenOrderRoutesAreOnTheApprovedList()
        {
            foreach (var r in Approved2026_10_03) Assert.Contains(r, Routes.All);
            Assert.Equal(Approved2026_10_03, Routes.All.Skip(41).ToArray());
        }

        [Fact]
        public void MoneyRouteExceptionsAreExactlyTheFourRoutesThatStartWithAForbiddenWord()
        {
            Assert.Equal(new[] { "POST /v1/plans/{planId}/arm", "POST /v1/trade/close", "POST /v1/trade/flatten", "POST /v1/trade/cancel-order" }, Routes.MoneyRouteExceptions.ToArray());
            foreach (var r in Routes.MoneyRouteExceptions) Assert.Contains(r, Routes.All);
            // Each one is on the list because it needs to be: some segment of it starts with a word the guard forbids.
            var forbidden = new[] { "arm", "submit", "flatten", "close", "cancel", "execute", "trigger", "apply", "order", "position", "resume", "enable", "unpause" };
            foreach (var r in Routes.MoneyRouteExceptions)
                Assert.Contains(r.Substring(r.IndexOf(' ') + 1).Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries),
                    seg => forbidden.Any(w => seg.StartsWith(w, StringComparison.OrdinalIgnoreCase)));
        }

        [Fact]
        public void NothingOutsideTheTwoExceptionListsStartsWithAForbiddenWord()
        {
            foreach (var route in Routes.All)
            {
                if (route == "GET /v1/orders" || route == "GET /v1/positions" || Routes.MoneyRouteExceptions.Contains(route)) continue;
                foreach (var seg in route.Substring(route.IndexOf(' ') + 1).Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries))
                    foreach (var w in new[] { "arm", "submit", "flatten", "close", "cancel", "execute", "trigger", "apply", "order", "position", "resume", "enable", "unpause" })
                        Assert.False(seg.StartsWith(w, StringComparison.OrdinalIgnoreCase), route + " starts a segment with " + w);
            }
        }

        [Fact]
        public void NoOrderRouteAnswersWhileTheAgentIsOff()
        {
            // D-039: only status and the three "off" routes answer while the Agent is off; none of the eleven new routes does.
            foreach (var r in Approved2026_10_03) Assert.DoesNotContain(r, Routes.AnswerWhilePaused);
            Assert.Equal(new[] { "GET /v1/status", "POST /v1/agent/pause", "POST /v1/plans/disarm-all", "POST /v1/ultra/off" }, Routes.AnswerWhilePaused.ToArray());
        }

        [Fact]
        public void TheNewRoutesAnswer423WhileTheAgentIsOffBeforeTheirHandlerRuns()
        {
            bool ran = false;
            var handlers = new Dictionary<string, Func<HttpRequest, JsonValue>>();
            foreach (var r in Approved2026_10_03) handlers[r] = req => { ran = true; return JsonValue.NewObject(); };
            var router = Routes.Build(handlers, () => "t", null, () => false);
            foreach (var r in Approved2026_10_03)
            {
                int sp = r.IndexOf(' ');
                var req = new HttpRequest { Method = r.Substring(0, sp), Body = "{}" };
                req.SetTarget(r.Substring(sp + 1).Replace("{planId}", "p_0001").Replace("{requestId}", "abcdefgh"));
                var resp = router.Handle(req);
                Assert.Equal(423, resp.Status);
                Assert.Contains("\"code\":\"AGENT_PAUSED\"", resp.Body);
            }
            Assert.False(ran);
        }

        [Fact]
        public void NoForbiddenSegments()
        {
            Assert.Empty(Routes.ForbiddenViolations(Routes.All));
        }

        [Fact]
        public void GuardCatchesAnArmRoute()
        {
            // Amended openly (D-062, spec §7.1): "/plans/{planId}/arm" is now an approved route, so the samples are routes nobody approved.
            var copy = Routes.All.ToList();
            copy.Add("POST /v1/plans/{id}/trigger");
            copy.Add("POST /v1/orders");
            copy.Add("POST /v1/positions/close");
            Assert.Equal(new[] { "POST /v1/plans/{id}/trigger", "POST /v1/orders", "POST /v1/positions/close" }, Routes.ForbiddenViolations(copy));
        }

        [Fact]
        public void BuildRegistersExactlyTheApprovedRoutes()
        {
            var router = Routes.Build(new Dictionary<string, Func<HttpRequest, JsonValue>>
            {
                { "GET /v1/status", r => JsonValue.NewObject() }
            }, () => "t", null);
            Assert.Equal(Routes.All.ToList(), router.RegisteredRoutes);
        }

        [Fact]
        public void BuildRejectsAnUnapprovedHandler()
        {
            Assert.Throws<InvalidOperationException>(() => Routes.Build(new Dictionary<string, Func<HttpRequest, JsonValue>>
            {
                { "POST /v1/plans/{planId}/trigger", r => null }
            }, null, null));
        }

        [Fact]
        public void UnimplementedRouteIs501()
        {
            var router = Routes.Build(null, () => "t", null);
            var req = new HttpRequest { Method = "GET" };
            req.SetTarget("/v1/charts");
            var resp = router.Handle(req);
            Assert.Equal(501, resp.Status);
            Assert.Contains("\"code\":\"UNSUPPORTED\"", resp.Body);
        }

        [Fact]
        public void ErrorCodesMatchApiDoc()
        {
            var text = File.ReadAllText(Path.Combine(RepoPaths.Root, "design", "API.md"));
            var section = text.Substring(text.IndexOf("## 4. Error codes", StringComparison.Ordinal));
            section = section.Substring(0, section.IndexOf("## 5.", StringComparison.Ordinal));
            var docCodes = new HashSet<string>();
            foreach (var line in section.Split('\n').Where(l => l.StartsWith("| 4") || l.StartsWith("| 5")))
            {
                var cells = line.Split('|');
                int status = int.Parse(cells[1].Trim());
                bool retry = cells[3].Trim() == "yes";
                foreach (Match m in Regex.Matches(cells[2], "`([A-Z_]+)`"))
                {
                    docCodes.Add(m.Groups[1].Value);
                    var ec = ErrorCode.All.SingleOrDefault(e => e.Code == m.Groups[1].Value);
                    Assert.True(ec != null, "ErrorCode missing " + m.Groups[1].Value);
                    Assert.Equal(status, ec.Status);
                    Assert.Equal(retry, ec.Retryable);
                }
            }
            Assert.Equal(docCodes.OrderBy(c => c), ErrorCode.All.Select(e => e.Code).OrderBy(c => c));
        }
    }
}
