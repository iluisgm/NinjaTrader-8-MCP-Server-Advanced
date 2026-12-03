using System;
using System.Collections.Generic;
using System.Linq;
using AgentBridge.Core.Json;

namespace AgentBridge.Core.Http
{
    /// <summary>
    /// The complete, approved route list (API.md §10). A route arms a plan or touches an order only when the trader's explicit
    /// instruction names that action (D-062, approved 2026-10-03): the eleven routes of API.md §5.11, four of which start a segment with a
    /// word the forbidden-segment guard catches and are listed openly in <see cref="MoneyRouteExceptions"/>. Nothing switches the Agent,
    /// Plans or the order switches on (no route does); the agent disarm of D-040 and the two "off" switches of D-039 take risk off.
    /// Price alerts (D-035) and condition alerts (D-047) only raise an alert. Changing this list needs a design change.
    /// </summary>
    public static class Routes
    {
        public static readonly IList<string> All = new List<string>
        {
            "GET /v1/status",
            "GET /v1/charts",
            "GET /v1/charts/{chartId}",
            "GET /v1/charts/{chartId}/bars",
            "GET /v1/charts/{chartId}/indicators/values",
            "GET /v1/charts/{chartId}/screenshot",
            "GET /v1/charts/{chartId}/drawings",
            "POST /v1/charts/{chartId}/indicators/{indicatorId}/parameters",
            "POST /v1/charts/{chartId}/indicators/{indicatorId}/visibility",
            "POST /v1/charts/{chartId}/period",
            "POST /v1/charts/{chartId}/template",
            "GET /v1/bars",
            "GET /v1/instruments/{fullName}",
            "GET /v1/accounts",
            "GET /v1/positions",
            "GET /v1/orders",
            "GET /v1/risk",
            "GET /v1/events",
            "POST /v1/drawings",
            "PATCH /v1/drawings/{tag}",
            "POST /v1/drawings/delete",
            "POST /v1/drawings/display",   // D-070: hide/show, price marker, layer; never an order
            "GET /v1/templates/chart",
            "GET /v1/settings",
            "GET /v1/settings/proposals",
            "POST /v1/settings/proposals",
            "GET /v1/adapters",
            "GET /v1/plans",
            "GET /v1/plans/{planId}",
            "POST /v1/plans",
            "PUT /v1/plans/{planId}",
            "DELETE /v1/plans/{planId}",
            "POST /v1/plans/check",
            "POST /v1/plans/disarm-all",
            "POST /v1/plans/{planId}/disarm",
            "GET /v1/alerts",
            "POST /v1/alerts",
            "POST /v1/alerts/conditions",   // D-047: a condition alert only notifies, like a price alert
            "DELETE /v1/alerts/{alertId}",
            "POST /v1/agent/pause",
            "POST /v1/ultra/off",   // D-060: the agent may switch Ultra off (only the trader switches it on, in the window)
            // D-062 to D-069 (API.md §5.11): owner-directed orders on every account, the request ledger and the silent notice.
            "POST /v1/plans/{planId}/arm",
            "POST /v1/plans/{planId}/reject",
            "POST /v1/trade/enter",
            "POST /v1/trade/scale-in",
            "POST /v1/trade/scale-out",
            "POST /v1/trade/close",
            "POST /v1/trade/flatten",
            "POST /v1/trade/cancel-order",
            "POST /v1/trade/move-stop",
            "GET /v1/trade/results/{requestId}",
            "POST /v1/notices",
        }.AsReadOnly();

        /// <summary>Routes that still answer while the Agent switch is off (D-039): status, and the two "off" switches.</summary>
        public static readonly IList<string> AnswerWhilePaused = new List<string>
        {
            "GET /v1/status", "POST /v1/agent/pause", "POST /v1/plans/disarm-all", "POST /v1/ultra/off",
        }.AsReadOnly();

        private static readonly string[] ForbiddenStarts =
            { "arm", "submit", "flatten", "close", "cancel", "execute", "trigger", "apply", "order", "position", "resume", "enable", "unpause" };

        private static readonly HashSet<string> ReadExceptions = new HashSet<string> { "GET /v1/orders", "GET /v1/positions" };

        /// <summary>
        /// D-062 (spec §7.1, R8): exactly the routes whose segments start with a forbidden word and that the owner approved as the
        /// trader-directed order routes. Listed by hand; the forbidden words themselves do not change and nothing is renamed to get round them.
        /// </summary>
        public static readonly IList<string> MoneyRouteExceptions = new List<string>
        {
            "POST /v1/plans/{planId}/arm",
            "POST /v1/trade/close",
            "POST /v1/trade/flatten",
            "POST /v1/trade/cancel-order",
        }.AsReadOnly();

        private static readonly HashSet<string> MoneyExceptionSet = new HashSet<string>(MoneyRouteExceptions);

        /// <summary>Routes that break the API.md §10 forbidden-segment rule (empty = fine). The read and money exceptions are skipped.</summary>
        public static IList<string> ForbiddenViolations(IEnumerable<string> routes)
        {
            var bad = new List<string>();
            foreach (var route in routes)
            {
                if (ReadExceptions.Contains(route) || MoneyExceptionSet.Contains(route)) continue;
                var path = route.Substring(route.IndexOf(' ') + 1);
                foreach (var seg in path.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (ForbiddenStarts.Any(w => seg.StartsWith(w, StringComparison.OrdinalIgnoreCase))) { bad.Add(route); break; }
                }
            }
            return bad;
        }

        /// <summary>
        /// Builds a router with exactly <see cref="All"/>. Routes without a handler answer 501 UNSUPPORTED
        /// ("not yet implemented"). A handler for a route not in the list throws. With <paramref name="agentOn"/>, every
        /// route but <see cref="AnswerWhilePaused"/> answers 423 AGENT_PAUSED while it returns false (D-039), before
        /// its handler runs.
        /// </summary>
        public static Router Build(IDictionary<string, Func<HttpRequest, JsonValue>> handlers, Func<string> now, Action<string> logError, Func<bool> agentOn = null)
        {
            handlers = handlers ?? new Dictionary<string, Func<HttpRequest, JsonValue>>();
            foreach (var k in handlers.Keys)
                if (!All.Contains(k)) throw new InvalidOperationException("Route not in the approved list: " + k);
            var router = new Router(now, logError);
            foreach (var route in All)
            {
                int sp = route.IndexOf(' ');
                Func<HttpRequest, JsonValue> h;
                if (!handlers.TryGetValue(route, out h)) h = NotImplemented;
                if (agentOn != null && !AnswerWhilePaused.Contains(route)) h = Gated(h, agentOn);
                router.Add(route.Substring(0, sp), route.Substring(sp + 1), h);
            }
            return router;
        }

        private static Func<HttpRequest, JsonValue> Gated(Func<HttpRequest, JsonValue> h, Func<bool> agentOn)
        {
            return req =>
            {
                if (!agentOn())
                    throw new BridgeException(ErrorCode.AgentPaused,
                        "The agent is switched off (NinjaTrader: Agent Bridge > Controls). Nothing can be read or changed until the trader switches it on there.");
                return h(req);
            };
        }

        private static JsonValue NotImplemented(HttpRequest req)
        {
            throw new BridgeException(ErrorCode.Unsupported, "Not implemented yet.",
                JsonValue.NewObject().Add("probe", JsonValue.String("not yet implemented")));
        }
    }
}
