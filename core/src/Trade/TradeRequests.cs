using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;

namespace AgentBridge.Core.Trade
{
    /// <summary>The stop an entry must carry (R5): there is no default and no fallback in the bridge. One of the four kinds.</summary>
    public sealed class StopSpec
    {
        public const string Price = "price", Ticks = "ticks", Usd = "usd", Rule = "rule";

        public string Type;
        public double PriceValue;
        public int TicksValue;
        public double UsdValue;
        /// <summary>A plan stop rule (PLANS.md §3.4), checked with the plan parser when the plan is built.</summary>
        public JsonValue RuleValue;
    }

    public sealed class ArmRequest
    {
        public string RequestId, Account, PlanId, Hash;
        public int Revision;
    }

    public sealed class EnterRequest
    {
        public string RequestId, Account, Instrument, HostChartId, Side;
        /// <summary>Exactly one of <see cref="Qty"/> / <see cref="RiskUsd"/>.</summary>
        public int? Qty;
        public double? RiskUsd;
        public StopSpec Stop;
        public double? MaxRiskUsd;
    }

    public sealed class ScaleInRequest
    {
        public string RequestId, Account, Instrument;
        public int Qty;
        public PositionNow ExpectedPosition;
        public double ExpectedStopPrice;
    }

    public sealed class ScaleOutRequest
    {
        public string RequestId, Account, Instrument;
        public int Qty;
        public PositionNow ExpectedPosition;
    }

    public sealed class CloseRequest
    {
        public string RequestId, Account, Instrument;
        /// <summary>Null = the whole position.</summary>
        public int? Qty;
        public PositionNow ExpectedPosition;
    }

    public sealed class CloseOutRequest
    {
        public string RequestId, Account;
        /// <summary>Null = every instrument with a position or a working order.</summary>
        public List<string> Instruments;
    }

    public sealed class CancelRequest
    {
        public string RequestId, Account, OrderId, ExpectName;
    }

    public sealed class MoveStopRequest
    {
        public string RequestId, Account, Instrument, OrderId;
        public PositionNow ExpectedPosition;
        /// <summary>The new price, or null for breakeven.</summary>
        public double? ToPrice;
        public bool Breakeven;
        public int OffsetTicks;
        public double? ExpectedStopPrice;
        public bool AllowLoosen, CreateIfMissing;
    }

    /// <summary>
    /// The strict body parsers of the trade routes (spec §2.3): the same rules as the TypeScript schemas the MCP tools and the fake bridge use
    /// (<c>mcp-server/src/schemas/trade.ts</c>). A bad body is 400 INVALID_ARGUMENT naming the field, and nothing was sent. An unknown field is
    /// refused (a misspelled field must not be silently dropped).
    /// </summary>
    public static class TradeRequests
    {
        private static readonly Regex RequestIdRx = new Regex(@"^[A-Za-z0-9._:-]{8,64}$", RegexOptions.CultureInvariant);
        private static readonly Regex PlanIdRx = new Regex(@"^p_\d+$", RegexOptions.CultureInvariant);
        private static readonly Regex HashRx = new Regex(@"^[0-9a-f]{12}$", RegexOptions.CultureInvariant);
        private static readonly Regex ChartIdRx = new Regex(@"^c\d+$", RegexOptions.CultureInvariant);

        public const string NothingSent = " Nothing was sent.";

        /// <summary>The requestId of a body, or null when it is missing or malformed (the ledger cannot hold the call; the parse then says why).</summary>
        public static string RequestIdOf(JsonValue body)
        {
            JsonValue v;
            if (body == null || body.Kind != JsonKind.Object || !body.TryGet("requestId", out v) || v.Kind != JsonKind.String) return null;
            return RequestIdRx.IsMatch(v.StringValue) ? v.StringValue : null;
        }

        public static ArmRequest ParseArm(JsonValue body, string planIdFromPath)
        {
            Object(body, "requestId", "account", "revision", "hash");
            if (!PlanIdRx.IsMatch(planIdFromPath ?? "")) throw Bad("planId", "a planId like p_0001");
            return new ArmRequest
            {
                RequestId = ReqRequestId(body), Account = ReqText(body, "account", 200), PlanId = planIdFromPath,
                Revision = ReqInt(body, "revision", 1, int.MaxValue),
                Hash = ReqMatch(body, "hash", HashRx, "the 12-character hash from draft_plan"),
            };
        }

        public static EnterRequest ParseEnter(JsonValue body)
        {
            Object(body, "requestId", "account", "instrument", "hostChartId", "side", "qty", "riskUsd", "stop", "maxRiskUsd");
            var r = new EnterRequest
            {
                RequestId = ReqRequestId(body), Account = ReqText(body, "account", 200), Instrument = ReqText(body, "instrument", 200),
                HostChartId = ReqMatch(body, "hostChartId", ChartIdRx, "a chartId from list_charts, e.g. c1"),
                Side = ReqEnum(body, "side", "long", "short"),
            };
            if (Has(body, "qty")) r.Qty = ReqInt(body, "qty", 1, 1000);
            if (Has(body, "riskUsd")) r.RiskUsd = ReqNumber(body, "riskUsd", 0, double.MaxValue, true);
            if (Has(body, "maxRiskUsd")) r.MaxRiskUsd = ReqNumber(body, "maxRiskUsd", 0, double.MaxValue, true);
            if (!Has(body, "stop")) throw Bad("stop", "A stop is required: a price he named, ticks, a dollar amount or a plan stop rule. The bridge never invents one.");
            r.Stop = ParseStop(body.Get("stop"));
            if (!r.Qty.HasValue && !r.RiskUsd.HasValue)
                throw BridgeException.InvalidField("qty", "Send exactly one of qty or riskUsd. The bridge has no default size: use the quantity the trader said (his default is yours to apply), or riskUsd only when he asked for risk sizing." + NothingSent);
            if (r.Qty.HasValue && r.RiskUsd.HasValue) throw BridgeException.InvalidField("riskUsd", "Send exactly one of qty or riskUsd, not both." + NothingSent);
            return r;   // A-17: a usd stop works with either: with qty it is the loss of the whole position; with riskUsd it is the distance of one contract
        }

        public static ScaleInRequest ParseScaleIn(JsonValue body)
        {
            Object(body, "requestId", "account", "instrument", "qty", "expectedPosition", "expectedStopPrice");
            return new ScaleInRequest
            {
                RequestId = ReqRequestId(body), Account = ReqText(body, "account", 200), Instrument = ReqText(body, "instrument", 200),
                Qty = ReqInt(body, "qty", 1, 1000), ExpectedPosition = ReqExpected(body, "expectedPosition"),
                ExpectedStopPrice = ReqNumber(body, "expectedStopPrice", 0, double.MaxValue, true),
            };
        }

        public static ScaleOutRequest ParseScaleOut(JsonValue body)
        {
            Object(body, "requestId", "account", "instrument", "qty", "expectedPosition");
            return new ScaleOutRequest
            {
                RequestId = ReqRequestId(body), Account = ReqText(body, "account", 200), Instrument = ReqText(body, "instrument", 200),
                Qty = ReqInt(body, "qty", 1, 1000), ExpectedPosition = ReqExpected(body, "expectedPosition"),
            };
        }

        public static CloseRequest ParseClose(JsonValue body)
        {
            Object(body, "requestId", "account", "instrument", "qty", "expectedPosition");
            var r = new CloseRequest
            {
                RequestId = ReqRequestId(body), Account = ReqText(body, "account", 200), Instrument = ReqText(body, "instrument", 200),
                ExpectedPosition = ReqExpected(body, "expectedPosition"),
            };
            if (Has(body, "qty")) r.Qty = ReqInt(body, "qty", 1, 1000);
            return r;
        }

        public static CloseOutRequest ParseCloseOut(JsonValue body)
        {
            Object(body, "requestId", "account", "instruments");
            var r = new CloseOutRequest { RequestId = ReqRequestId(body), Account = ReqText(body, "account", 200) };
            if (Has(body, "instruments"))
            {
                var a = body.Get("instruments");
                if (a.Kind != JsonKind.Array || a.Items.Count < 1) throw Bad("instruments", "a list of at least one instrument, or leave it out for every instrument");
                r.Instruments = new List<string>();
                for (int i = 0; i < a.Items.Count; i++)
                {
                    var s = a.Items[i];
                    if (s.Kind != JsonKind.String || s.StringValue.Length < 1 || s.StringValue.Length > 200) throw Bad("instruments." + i, "an instrument name");
                    r.Instruments.Add(s.StringValue);
                }
            }
            return r;
        }

        public static CancelRequest ParseCancelOrder(JsonValue body)
        {
            Object(body, "requestId", "account", "orderId", "expectName");
            var r = new CancelRequest { RequestId = ReqRequestId(body), Account = ReqText(body, "account", 200), OrderId = ReqText(body, "orderId", int.MaxValue) };
            if (Has(body, "expectName")) r.ExpectName = ReqText(body, "expectName", int.MaxValue);
            return r;
        }

        public static MoveStopRequest ParseMoveStop(JsonValue body)
        {
            Object(body, "requestId", "account", "instrument", "expectedPosition", "to", "expectedStopPrice", "orderId", "allowLoosen", "createIfMissing");
            var r = new MoveStopRequest
            {
                RequestId = ReqRequestId(body), Account = ReqText(body, "account", 200), Instrument = ReqText(body, "instrument", 200),
                ExpectedPosition = ReqExpected(body, "expectedPosition"),
            };
            if (!Has(body, "to") || body.Get("to").Kind != JsonKind.Object) throw Bad("to", "{ \"price\": n } or { \"breakeven\": true, \"offsetTicks\"?: n }");
            var to = body.Get("to");
            if (to.Has("price"))
            {
                try { to.EnsureOnly("price"); } catch (UnknownFieldException ex) { throw Bad("to." + ex.Field, "only price when a price is given"); }
                r.ToPrice = ReqNumber(to, "price", 0, double.MaxValue, true, "to.");
            }
            else if (to.Has("breakeven"))
            {
                try { to.EnsureOnly("breakeven", "offsetTicks"); } catch (UnknownFieldException ex) { throw Bad("to." + ex.Field, "only breakeven and offsetTicks"); }
                var b = to.Get("breakeven");
                if (b.Kind != JsonKind.Bool || !b.BoolValue) throw Bad("to.breakeven", "true");
                r.Breakeven = true;
                if (to.Has("offsetTicks")) r.OffsetTicks = ReqInt(to, "offsetTicks", 0, 100, "to.");
            }
            else throw Bad("to", "{ \"price\": n } or { \"breakeven\": true, \"offsetTicks\"?: n }");
            if (Has(body, "expectedStopPrice")) r.ExpectedStopPrice = ReqNumber(body, "expectedStopPrice", 0, double.MaxValue, true);
            if (Has(body, "orderId")) r.OrderId = ReqText(body, "orderId", int.MaxValue);
            if (Has(body, "allowLoosen")) r.AllowLoosen = ReqBool(body, "allowLoosen");
            if (Has(body, "createIfMissing")) r.CreateIfMissing = ReqBool(body, "createIfMissing");
            return r;
        }

        // ---- pieces ----

        private static StopSpec ParseStop(JsonValue v)
        {
            if (v.Kind != JsonKind.Object) throw Bad("stop", "an object with a type: price, ticks, usd or rule");
            JsonValue t;
            if (!v.TryGet("type", out t) || t.Kind != JsonKind.String) throw Bad("stop.type", "one of price, ticks, usd, rule");
            var s = new StopSpec { Type = t.StringValue };
            try
            {
                switch (s.Type)
                {
                    case StopSpec.Price:
                        v.EnsureOnly("type", "price");
                        s.PriceValue = ReqNumber(v, "price", 0, double.MaxValue, true, "stop.");
                        break;
                    case StopSpec.Ticks:
                        v.EnsureOnly("type", "ticks");
                        s.TicksValue = ReqInt(v, "ticks", 1, 10000, "stop.");
                        break;
                    case StopSpec.Usd:
                        v.EnsureOnly("type", "usd");
                        s.UsdValue = ReqNumber(v, "usd", 0, 100000, true, "stop.");
                        break;
                    case StopSpec.Rule:
                        v.EnsureOnly("type", "rule");
                        if (!v.Has("rule") || v.Get("rule").Kind != JsonKind.Object) throw Bad("stop.rule", "a plan stop rule (PLANS.md section 3.4)");
                        s.RuleValue = v.Get("rule");
                        break;
                    default:
                        throw Bad("stop.type", "one of price, ticks, usd, rule");
                }
            }
            catch (UnknownFieldException ex) { throw Bad("stop." + ex.Field, "not a field of a " + s.Type + " stop"); }
            return s;
        }

        private static PositionNow ReqExpected(JsonValue body, string key)
        {
            if (!Has(body, key) || body.Get(key).Kind != JsonKind.Object) throw Bad(key, "{ \"side\": \"long\" | \"short\", \"qty\": n }, the position you just read from get_positions");
            var o = body.Get(key);
            try { o.EnsureOnly("side", "qty"); } catch (UnknownFieldException ex) { throw Bad(key + "." + ex.Field, "only side and qty"); }
            return new PositionNow(ReqEnum(o, "side", "long", "short", key + "."), ReqInt(o, "qty", 1, 1000, key + "."));
        }

        private static void Object(JsonValue body, params string[] allowed)
        {
            if (body == null || body.Kind != JsonKind.Object) throw Bad("(body)", "a JSON object");
            try { body.EnsureOnly(allowed); }
            catch (UnknownFieldException ex) { throw Bad(ex.Field, "not a field of this request"); }
        }

        private static bool Has(JsonValue o, string key) { return o.Has(key) && o.Get(key).Kind != JsonKind.Null; }

        private static string ReqRequestId(JsonValue o) { return ReqMatch(o, "requestId", RequestIdRx, "a requestId of 8 to 64 characters: letters, digits and . _ : -"); }

        private static string ReqText(JsonValue o, string key, int max, string prefix = "")
        {
            JsonValue v;
            if (!o.TryGet(key, out v) || v.Kind != JsonKind.String || v.StringValue.Length < 1 || v.StringValue.Length > max)
                throw Bad(prefix + key, "a non-empty text" + (max < int.MaxValue ? " of at most " + max + " characters" : ""));
            return v.StringValue;
        }

        private static string ReqMatch(JsonValue o, string key, Regex rx, string what)
        {
            JsonValue v;
            if (!o.TryGet(key, out v) || v.Kind != JsonKind.String || !rx.IsMatch(v.StringValue)) throw Bad(key, what);
            return v.StringValue;
        }

        private static string ReqEnum(JsonValue o, string key, string a, string b, string prefix = "")
        {
            JsonValue v;
            if (!o.TryGet(key, out v) || v.Kind != JsonKind.String || (v.StringValue != a && v.StringValue != b)) throw Bad(prefix + key, a + " or " + b);
            return v.StringValue;
        }

        private static int ReqInt(JsonValue o, string key, int min, int max, string prefix = "")
        {
            JsonValue v;
            if (!o.TryGet(key, out v) || v.Kind != JsonKind.Number || v.NumberValue != Math.Floor(v.NumberValue) || v.NumberValue < min || v.NumberValue > max)
                throw Bad(prefix + key, "a whole number from " + min + (max < int.MaxValue ? " to " + max : " up"));
            return (int)v.NumberValue;
        }

        private static double ReqNumber(JsonValue o, string key, double min, double max, bool above, string prefix = "")
        {
            JsonValue v;
            if (!o.TryGet(key, out v) || v.Kind != JsonKind.Number || double.IsNaN(v.NumberValue) || (above ? v.NumberValue <= min : v.NumberValue < min) || v.NumberValue > max)
                throw Bad(prefix + key, "a number above " + min.ToString(System.Globalization.CultureInfo.InvariantCulture) + (max < double.MaxValue ? " and at most " + max.ToString(System.Globalization.CultureInfo.InvariantCulture) : ""));
            return v.NumberValue;
        }

        private static bool ReqBool(JsonValue o, string key)
        {
            var v = o.Get(key);
            if (v.Kind != JsonKind.Bool) throw Bad(key, "true or false");
            return v.BoolValue;
        }

        private static BridgeException Bad(string field, string what)
        {
            return BridgeException.InvalidField(field, field + " must be " + what + "." + NothingSent);
        }
    }
}
