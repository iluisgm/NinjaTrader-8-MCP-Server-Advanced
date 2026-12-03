using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AgentBridge.Core.Json;
using AgentBridge.Core.Wire;

namespace AgentBridge.Core.Trade
{
    /// <summary>The eight actions that carry a requestId (spec §2.1, D-064). reject_draft has none: it is state-based.</summary>
    public static class TradeAction
    {
        public const string ArmPlan = "arm_plan";
        public const string Enter = "enter_position";
        public const string ScaleIn = "scale_in_position";
        public const string ScaleOut = "scale_out_position";
        public const string Close = "close_position";
        public const string AccountCloseOut = "flatten_account";
        public const string CancelOrder = "cancel_order";
        public const string MoveStop = "move_stop";

        public static readonly string[] All = { ArmPlan, Enter, ScaleIn, ScaleOut, Close, AccountCloseOut, CancelOrder, MoveStop };

        public static bool IsKnown(string a) { return Array.IndexOf(All, a) >= 0; }
    }

    /// <summary>Outcome states (spec §2.1, D-064). A submitted order is not a fill: an entry is accepted or pending until an execution shows it.</summary>
    public static class ActionState
    {
        public const string Requested = "requested";
        public const string Accepted = "accepted";
        public const string Pending = "pending";
        public const string Completed = "completed";
        public const string Rejected = "rejected";
        public const string Unknown = "unknown";

        public static readonly string[] All = { Requested, Accepted, Pending, Completed, Rejected, Unknown };

        /// <summary>requested, accepted and pending are in flight; the other three are final.</summary>
        public static bool IsFinal(string s) { return s == Completed || s == Rejected || s == Unknown; }

        public static bool InFlight(string s) { return !IsFinal(s); }
    }

    /// <summary>Did anything reach NinjaTrader (or was a plan armed)? maybe = the bridge cannot say.</summary>
    public static class SentState
    {
        public const string No = "no";
        public const string Yes = "yes";
        public const string Maybe = "maybe";
    }

    /// <summary>Warning strings an ActionResult may carry (the agent reads them).</summary>
    public static class TradeWarning
    {
        public const string Unprotected = "UNPROTECTED";
        public const string StopLoosened = "STOP_LOOSENED";
        public const string QtyCappedToCeiling = "QTY_CAPPED_TO_CEILING";
        public const string ClosedByStopRule = "FLATTENED_BY_STOP_RULE";
        public const string AddClosedStopNotGrown = "ADD_CLOSED_STOP_NOT_GROWN";
        public const string DryRunWouldEnter = "DRY_RUN_WOULD_ENTER";
        /// <summary>A-18: a close was rejected after the protective stop was cancelled, and the bridge placed the stop again.</summary>
        public const string StopRestored = "STOP_RESTORED";
    }

    public sealed class ActionFill
    {
        public int RequestedQty, FilledQty;
        public double? AvgPrice;
        public bool Partial { get { return FilledQty < RequestedQty; } }

        public JsonValue ToJson()
        {
            return J.Obj().Add("requestedQty", J.I(RequestedQty)).Add("filledQty", J.I(FilledQty)).Add("avgPrice", J.N(AvgPrice)).Add("partial", J.B(Partial));
        }

        public static ActionFill FromStore(JsonValue o)
        {
            o.EnsureOnly("requestedQty", "filledQty", "avgPrice", "partial");
            return new ActionFill { RequestedQty = o.GetInt("requestedQty"), FilledQty = o.GetInt("filledQty"), AvgPrice = o.Get("avgPrice").Kind == JsonKind.Null ? (double?)null : o.GetDouble("avgPrice") };
        }
    }

    public sealed class ActionStop
    {
        public string OrderId, State;
        public double Price;
        public int Qty;

        public JsonValue ToJson()
        {
            return J.Obj().Add("orderId", J.S(OrderId)).Add("price", J.N(Price)).Add("qty", J.I(Qty)).Add("state", J.S(State));
        }

        public static ActionStop FromStore(JsonValue o)
        {
            o.EnsureOnly("orderId", "price", "qty", "state");
            return new ActionStop { OrderId = o.GetString("orderId"), Price = o.GetDouble("price"), Qty = o.GetInt("qty"), State = o.GetString("state") };
        }
    }

    public sealed class ActionReason
    {
        public string Code, Message;

        public ActionReason(string code, string message) { Code = code; Message = message; }

        public JsonValue ToJson() { return J.Obj().Add("code", J.S(Code)).Add("message", J.S(Message)); }
    }

    /// <summary>
    /// The <c>data</c> of every trade route and of GET /v1/trade/results/{requestId} (API.md §5.11, spec §2.1). One shape for all
    /// eight actions. Persisted in the request ledger (UTC times) and sent on the wire (display time zone).
    /// </summary>
    public sealed class ActionResult
    {
        public string RequestId, ActionId, Action;
        public string State = ActionState.Requested;
        public string Sent = SentState.No;
        public bool Replayed;
        public string Account, Instrument;
        public string PlanId;
        public List<string> OrderIds = new List<string>();
        public ActionFill Fill;
        public ActionStop Stop;
        public JsonValue Before, After;
        public ActionReason Reason;
        public List<string> Warnings = new List<string>();
        public DateTimeOffset ObservedAt;

        public bool Final { get { return ActionState.IsFinal(State); } }

        public ActionResult Clone()
        {
            var c = (ActionResult)MemberwiseClone();
            c.OrderIds = OrderIds.ToList();
            c.Warnings = Warnings.ToList();
            return c;
        }

        public JsonValue ToJson(TimeZoneInfo tz)
        {
            return Serialize(Time(ObservedAt, tz));
        }

        /// <summary>The ledger's form: UTC round-trip times.</summary>
        public JsonValue ToStore() { return Serialize(Time(ObservedAt, null)); }

        private JsonValue Serialize(string observedAt)
        {
            return J.Obj()
                .Add("requestId", J.S(RequestId)).Add("actionId", J.S(ActionId)).Add("action", J.S(Action))
                .Add("state", J.S(State)).Add("final", J.B(Final)).Add("sent", J.S(Sent)).Add("replayed", J.B(Replayed))
                .Add("account", J.S(Account)).Add("instrument", J.S(Instrument))
                .Add("refs", J.Obj().Add("planId", J.S(PlanId)).Add("orderIds", J.Strs(OrderIds)))
                .Add("fill", Fill != null ? Fill.ToJson() : JsonValue.Null())
                .Add("stop", Stop != null ? Stop.ToJson() : JsonValue.Null())
                .Add("before", Before ?? JsonValue.Null()).Add("after", After ?? JsonValue.Null())
                .Add("reason", Reason != null ? Reason.ToJson() : JsonValue.Null())
                .Add("warnings", J.Strs(Warnings))
                .Add("observedAt", J.S(observedAt));
        }

        public static ActionResult FromStore(JsonValue o)
        {
            o.EnsureOnly("requestId", "actionId", "action", "state", "final", "sent", "replayed", "account", "instrument", "refs", "fill", "stop", "before", "after", "reason", "warnings", "observedAt");
            var refs = o.Get("refs");
            refs.EnsureOnly("planId", "orderIds");
            var r = new ActionResult
            {
                RequestId = o.GetString("requestId"), ActionId = o.GetString("actionId"), Action = o.GetString("action"), State = o.GetString("state"),
                Sent = o.GetString("sent"), Replayed = o.GetBool("replayed"), Account = o.GetString("account"),
                Instrument = o.Get("instrument").Kind == JsonKind.Null ? null : o.GetString("instrument"),
                PlanId = refs.Get("planId").Kind == JsonKind.Null ? null : refs.GetString("planId"),
                Fill = o.Get("fill").Kind == JsonKind.Null ? null : ActionFill.FromStore(o.Get("fill")),
                Stop = o.Get("stop").Kind == JsonKind.Null ? null : ActionStop.FromStore(o.Get("stop")),
                Before = o.Get("before").Kind == JsonKind.Null ? null : o.Get("before"),
                After = o.Get("after").Kind == JsonKind.Null ? null : o.Get("after"),
                ObservedAt = DateTimeOffset.Parse(o.GetString("observedAt"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal),
            };
            if (!ActionState.All.Contains(r.State)) throw new ArgumentException("bad action state " + r.State);
            foreach (var id in refs.Get("orderIds").Items) r.OrderIds.Add(id.StringValue);
            foreach (var w in o.Get("warnings").Items) r.Warnings.Add(w.StringValue);
            var reason = o.Get("reason");
            if (reason.Kind != JsonKind.Null) { reason.EnsureOnly("code", "message"); r.Reason = new ActionReason(reason.GetString("code"), reason.GetString("message")); }
            return r;
        }

        private static string Time(DateTimeOffset t, TimeZoneInfo tz)
        {
            return tz != null ? WireTime.Format(t, tz) : t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
        }
    }
}
