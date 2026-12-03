using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using AgentBridge.Core.Wire;

namespace AgentBridge.Core.Trade
{
    /// <summary>An order as the direct operations read it (copied by the AddOn from NinjaTrader, never a live object).</summary>
    public sealed class OrderRow
    {
        public string OrderId, Account, Instrument, Name;
        /// <summary>"Buy" | "Sell" | "SellShort" | "BuyToCover"</summary>
        public string Action;
        /// <summary>"Market" | "Limit" | "StopMarket" | "StopLimit" | …</summary>
        public string Type;
        /// <summary>NinjaTrader's order state text (Working, Accepted, Filled, Cancelled, …).</summary>
        public string State;
        /// <summary>Not in a final state: it can still fill or be cancelled.</summary>
        public bool Working;
        public int Qty, Filled;
        public double? StopPrice;
    }

    public sealed class PositionRow
    {
        public string Account, Instrument, Side;
        public int Qty;
        public double AvgPrice;
    }

    /// <summary>
    /// The state rules of the direct operations (spec §2.4): which stop an add, a trim, a close or a stop move acts on, and the refusals when it
    /// cannot be told. Pure: the AddOn copies the account's positions and orders into rows and asks. A refusal is a <see cref="BridgeException"/>
    /// with the code and a plain sentence; "Nothing was sent." is always true when one is thrown. **There is no check on who or what placed a stop
    /// or runs a strategy** (D-069): a stop is a stop, whatever its name.
    /// </summary>
    public static class DirectChecks
    {
        public const string NothingSent = " Nothing was sent.";

        /// <summary>Working stops that protect the position (the API.md §5.3 rule): StopMarket or StopLimit on the closing side.</summary>
        public static IList<OrderRow> ProtectiveStops(IEnumerable<OrderRow> orders, string instrument, string positionSide)
        {
            return orders.Where(o => o.Working && o.Instrument == instrument && (o.Type == "StopMarket" || o.Type == "StopLimit") && o.StopPrice.HasValue
                && (positionSide == "long" ? o.Action == "Sell" : o.Action == "BuyToCover" || o.Action == "Buy")).ToList();
        }

        /// <summary>Every order of the instrument that can still fill or be cancelled, whoever placed it.</summary>
        public static IList<OrderRow> WorkingOn(IEnumerable<OrderRow> orders, string instrument)
        {
            return orders.Where(o => o.Working && (instrument == null || o.Instrument == instrument)).ToList();
        }

        private static BridgeException Err(ErrorCode code, string message, JsonValue details = null)
        {
            return new BridgeException(code, message + NothingSent, details);
        }

        private static string P(double v) { return v.ToString("0.00######", CultureInfo.InvariantCulture); }

        // ---- scale_in_position ----

        /// <summary>
        /// Exactly one working protective stop whose price is the one the caller read (grown, not moved). 0 → STOP_MISSING (place one first with
        /// move_stop + createIfMissing), 2 or more → STOP_AMBIGUOUS, another price → STOP_CHANGED.
        /// </summary>
        public static OrderRow ScaleIn(ScaleInRequest r, PositionRow pos, IList<OrderRow> stops, double tick)
        {
            if (stops.Count == 0)
                throw Err(ErrorCode.StopMissing, "The position has no working protective stop to grow. Place one first (move_stop with createIfMissing).", Where(r.Account, r.Instrument));
            if (stops.Count > 1)
                throw Err(ErrorCode.StopAmbiguous, "Two or more protective stops are working; say which one is the position's stop first.", Ids(stops));
            var s = stops[0];
            if (Math.Abs(s.StopPrice.Value - r.ExpectedStopPrice) > tick / 2)
                throw Err(ErrorCode.StopChanged, "The stop is at " + P(s.StopPrice.Value) + ", not " + P(r.ExpectedStopPrice) + ". Read get_orders again.",
                    J.Obj().Add("expected", J.N(r.ExpectedStopPrice)).Add("actual", J.N(s.StopPrice.Value)));
            return s;
        }

        // ---- scale_out_position and close_position (part) ----

        /// <summary>qty must be less than the position (the whole position is close_position's); with two or more stops the bridge cannot tell which to resize.</summary>
        public static OrderRow ScaleOut(ScaleOutRequest r, PositionRow pos, IList<OrderRow> stops)
        {
            if (r.Qty >= pos.Qty)
                throw BridgeException.InvalidField("qty", "qty " + r.Qty + " is not less than the position (" + pos.Qty + "). To close it all use close_position." + NothingSent);
            if (stops.Count > 1)
                throw Err(ErrorCode.StopAmbiguous, "Two or more protective stops are working; the bridge cannot tell which to resize.", Ids(stops));
            return stops.Count == 1 ? stops[0] : null;
        }

        /// <summary>A close never reverses (qty above the position is refused); a part close resizes the one stop like a trim; the whole position closes out.</summary>
        public static OrderRow Close(CloseRequest r, PositionRow pos, IList<OrderRow> stops)
        {
            if (r.Qty.HasValue && r.Qty.Value > pos.Qty)
                throw BridgeException.InvalidField("qty", "qty " + r.Qty.Value + " is more than the position (" + pos.Qty + "); a close never reverses." + NothingSent);
            if (r.Qty.HasValue && r.Qty.Value < pos.Qty && stops.Count > 1)
                throw Err(ErrorCode.StopAmbiguous, "Two or more protective stops are working; the bridge cannot tell which to resize.", Ids(stops));
            return r.Qty.HasValue && r.Qty.Value < pos.Qty && stops.Count == 1 ? stops[0] : null;
        }

        // ---- cancel_order ----

        /// <summary>The order must exist on this account (and carry the name the caller expects) and still be working; a final order is never "cancelled" by this call.</summary>
        public static void CheckOrderRemoval(CancelRequest r, OrderRow order)
        {
            if (order == null || (r.ExpectName != null && order.Name != r.ExpectName))
                throw new BridgeException(ErrorCode.OrderNotFound, "No order " + r.OrderId + (r.ExpectName != null ? " named " + r.ExpectName : "") + " on " + r.Account + ". Call get_orders." + NothingSent,
                    J.Obj().Add("orderId", J.S(r.OrderId)));
            if (!order.Working)
                throw Err(ErrorCode.OrderNotWorking, "Order " + r.OrderId + " is already " + order.State + ".", J.Obj().Add("state", J.S(order.State)));
        }

        // ---- flatten_account ----

        /// <summary>The instruments a flatten acts on: the named ones, or every instrument with a position or a working order.</summary>
        public static IList<string> CloseOutInstruments(CloseOutRequest r, IEnumerable<PositionRow> positions, IEnumerable<OrderRow> orders)
        {
            var set = new List<string>();
            Func<string, bool> touched = i => r.Instruments == null || r.Instruments.Contains(i);
            foreach (var p in positions) if (p.Qty > 0 && touched(p.Instrument) && !set.Contains(p.Instrument)) set.Add(p.Instrument);
            foreach (var o in orders) if (o.Working && o.Instrument != null && touched(o.Instrument) && !set.Contains(o.Instrument)) set.Add(o.Instrument);
            if (r.Instruments != null) foreach (var i in r.Instruments) if (!set.Contains(i)) set.Add(i);   // a named instrument with nothing on it is reported as such
            return set;
        }

        // ---- move_stop ----

        public sealed class MoveStopAnalysis
        {
            public OrderRow Stop;
            public double NewPrice;
            /// <summary>"tighten" | "loosen" | "same" | "created"</summary>
            public string Direction = "same";
            /// <summary>Moving the stop away from price: risk-increasing for the gate, and refused unless allowLoosen.</summary>
            public bool Loosens { get { return Direction == "loosen"; } }
            /// <summary>The state refusal that applies once the gate has allowed the call (the gate comes first, then these, §2.1 row 10).</summary>
            public BridgeException Deferred;
            public double Tick, MinDistanceTicks, Last;
            public bool IsLong;
            public bool AllowLoosen;
        }

        /// <summary>
        /// The analysis a stop move needs before the gate (a loosening move is risk-increasing) and the refusals it needs after it. The new price
        /// is the caller's (<c>to.price</c>) or the average price ± offsetTicks (breakeven), rounded to the tick. Direction: toward price is a
        /// tighten, away a loosen. A-19: there is no daily-loss room check here; the gate's row 8 is "the guard is on and blocked", nothing more.
        /// </summary>
        public static MoveStopAnalysis AnalyseMoveStop(MoveStopRequest r, PositionRow pos, IList<OrderRow> allStops, OrderRow namedOrder, double tick, double last, int minStopDistanceTicks)
        {
            var a = new MoveStopAnalysis { Tick = tick, Last = last, MinDistanceTicks = minStopDistanceTicks, IsLong = pos.Side == "long", AllowLoosen = r.AllowLoosen };
            double raw = r.ToPrice.HasValue ? r.ToPrice.Value : (a.IsLong ? pos.AvgPrice + r.OffsetTicks * tick : pos.AvgPrice - r.OffsetTicks * tick);
            a.NewPrice = Math.Round(Math.Round(raw / tick) * tick, 8);
            IList<OrderRow> stops = r.OrderId != null ? allStops.Where(s => s.OrderId == r.OrderId).ToList() : allStops;
            if (r.OrderId != null && namedOrder == null)
                a.Deferred = new BridgeException(ErrorCode.OrderNotFound, "No order " + r.OrderId + ". Call get_orders." + NothingSent, J.Obj().Add("orderId", J.S(r.OrderId)));
            else if (stops.Count == 0 && !r.CreateIfMissing)
                a.Deferred = Err(ErrorCode.StopMissing, "The position has no working protective stop. Send createIfMissing: true to place one for the whole position.", Where(r.Account, r.Instrument));
            else if (stops.Count > 1 && r.OrderId == null)
                a.Deferred = Err(ErrorCode.StopAmbiguous, "Two or more protective stops are working: send orderId to say which one to move.", Ids(stops));
            else if (stops.Count >= 1)
            {
                a.Stop = stops[0];
                if (!r.ExpectedStopPrice.HasValue)
                    a.Deferred = BridgeException.InvalidField("expectedStopPrice", "expectedStopPrice is required (the stop you just read from get_orders) unless createIfMissing places a new one." + NothingSent);
                else if (Math.Abs(a.Stop.StopPrice.Value - r.ExpectedStopPrice.Value) > tick / 2)
                    a.Deferred = Err(ErrorCode.StopChanged, "The stop is at " + P(a.Stop.StopPrice.Value) + ", not " + P(r.ExpectedStopPrice.Value) + ". Read get_orders again.",
                        J.Obj().Add("expected", J.N(r.ExpectedStopPrice.Value)).Add("actual", J.N(a.Stop.StopPrice.Value)));
                double old = a.Stop.StopPrice.Value;
                a.Direction = Math.Abs(a.NewPrice - old) < tick / 2 ? "same" : (a.IsLong ? a.NewPrice > old : a.NewPrice < old) ? "tighten" : "loosen";
            }
            else a.Direction = "created";
            return a;
        }

        /// <summary>The refusals after the gate: the deferred state error, WOULD_LOOSEN_STOP, a stop that would trigger at once, a stop inside the minimum distance.</summary>
        public static void VerifyMoveStop(MoveStopAnalysis a)
        {
            if (a.Deferred != null) throw a.Deferred;
            if (a.Direction == "loosen" && !a.AllowLoosen)
                throw new BridgeException(ErrorCode.WouldLoosenStop,
                    "Moving the stop to " + P(a.NewPrice) + " would loosen it (it is at " + P(a.Stop.StopPrice.Value) + "). Send allowLoosen: true only if the trader said loosen, widen or give it room." + NothingSent,
                    J.Obj().Add("from", J.N(a.Stop.StopPrice.Value)).Add("to", J.N(a.NewPrice)));
            bool wrong = a.IsLong ? a.NewPrice >= a.Last : a.NewPrice <= a.Last;
            if (wrong)
                throw Err(ErrorCode.StopWrongSide, "A stop at " + P(a.NewPrice) + " would trigger at once (last " + P(a.Last) + ").", J.Obj().Add("to", J.N(a.NewPrice)).Add("last", J.N(a.Last)));
            if (Math.Abs(a.Last - a.NewPrice) < a.MinDistanceTicks * a.Tick - 1e-9)
                throw Err(ErrorCode.StopTooClose, "A stop at " + P(a.NewPrice) + " is inside the " + (int)a.MinDistanceTicks + "-tick minimum distance from " + P(a.Last) + ".",
                    J.Obj().Add("to", J.N(a.NewPrice)).Add("last", J.N(a.Last)));
        }

        private static JsonValue Where(string account, string instrument) { return J.Obj().Add("account", J.S(account)).Add("instrument", J.S(instrument)); }

        private static JsonValue Ids(IEnumerable<OrderRow> orders) { return J.Obj().Add("orderIds", J.Strs(orders.Select(o => o.OrderId))); }
    }
}
