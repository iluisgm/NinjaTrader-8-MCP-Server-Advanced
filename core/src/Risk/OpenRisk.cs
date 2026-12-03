using System;
using System.Collections.Generic;
using System.Linq;

namespace AgentBridge.Core.Risk
{
    /// <summary>Copy of a NinjaTrader position taken under lock (no NinjaTrader types here).</summary>
    public sealed class PositionSnapshot
    {
        public string Account;
        public string Instrument;   // Instrument.FullName
        public string Side;         // "long" | "short"
        public int Qty;
        public double AvgPrice;
        public double PointValue;
        public string Currency = "USD";
        public bool Settling;
    }

    /// <summary>Copy of a NinjaTrader order. Action/Type/State use NinjaTrader's enum names as text.</summary>
    public sealed class OrderSnapshot
    {
        public string OrderId;
        public string Account;
        public string Instrument;
        public string Action;       // Buy | Sell | BuyToCover | SellShort
        public string Type;         // Market | Limit | StopMarket | StopLimit | MIT
        public string State;        // NinjaTrader OrderState name
        public int Qty;
        public int Filled;
        public double? StopPrice;   // read live from the Order, never cached (DESIGN §6)
        public double? LimitPrice;
    }

    public sealed class StopRef
    {
        public string OrderId;
        public double StopPrice;
        public int Qty;
    }

    public sealed class RiskRow
    {
        public string Account;
        public string Instrument;
        public string Side;
        public int Qty;
        public double AvgPrice;
        public double PointValue;
        public string Currency;
        public IList<StopRef> Stops = new List<StopRef>();
        public int ProtectedQty;
        public int UnprotectedQty;
        public double RiskToStops;
        public bool Settling;
        public IList<string> Notes = new List<string>();
    }

    /// <summary>Open risk of one position against its working protective stops (API.md §5.3 /v1/risk).</summary>
    public static class OpenRisk
    {
        public const string NoteUnprotected = "UNPROTECTED";
        public const string NoteStopQtyExceedsPosition = "STOP_QTY_EXCEEDS_POSITION";

        /// <summary>Order states in which a stop still protects. Cancel-pending stops do not count (fail safe).</summary>
        private static readonly HashSet<string> ActiveStates = new HashSet<string>(StringComparer.Ordinal)
        {
            "Submitted", "Accepted", "TriggerPending", "Working", "ChangePending", "ChangeSubmitted", "PartFilled"
        };

        public static bool IsProtectiveStop(PositionSnapshot p, OrderSnapshot o)
        {
            if (o == null || p == null) return false;
            if (!string.Equals(o.Account, p.Account, StringComparison.Ordinal)) return false;
            if (!string.Equals(o.Instrument, p.Instrument, StringComparison.Ordinal)) return false;   // FullName, never reference
            if (o.Type != "StopMarket" && o.Type != "StopLimit") return false;
            if (!ActiveStates.Contains(o.State ?? "")) return false;
            if (!o.StopPrice.HasValue || o.Qty - o.Filled <= 0) return false;
            bool closesLong = o.Action == "Sell" || o.Action == "SellShort";
            bool closesShort = o.Action == "Buy" || o.Action == "BuyToCover";
            return p.Side == "long" ? closesLong : p.Side == "short" && closesShort;
        }

        public static RiskRow Compute(PositionSnapshot p, IEnumerable<OrderSnapshot> orders)
        {
            if (p == null) throw new ArgumentNullException("p");
            if (p.Side != "long" && p.Side != "short") throw new ArgumentException("side must be long or short");
            var row = new RiskRow
            {
                Account = p.Account, Instrument = p.Instrument, Side = p.Side, Qty = p.Qty, AvgPrice = p.AvgPrice,
                PointValue = p.PointValue, Currency = p.Currency, Settling = p.Settling
            };
            int dir = p.Side == "short" ? 1 : -1;
            double risk = 0;
            int stopQty = 0;
            foreach (var o in (orders ?? Enumerable.Empty<OrderSnapshot>()).Where(o => IsProtectiveStop(p, o)))
            {
                int q = o.Qty - o.Filled;
                row.Stops.Add(new StopRef { OrderId = o.OrderId, StopPrice = o.StopPrice.Value, Qty = q });
                stopQty += q;
                risk += (o.StopPrice.Value - p.AvgPrice) * dir * q * p.PointValue;
            }
            row.RiskToStops = Math.Round(risk, 2, MidpointRounding.AwayFromZero);
            row.ProtectedQty = Math.Min(stopQty, p.Qty);
            row.UnprotectedQty = Math.Max(0, p.Qty - stopQty);
            if (stopQty > p.Qty) row.Notes.Add(NoteStopQtyExceedsPosition);
            if (row.UnprotectedQty > 0) row.Notes.Add(NoteUnprotected);
            return row;
        }
    }
}
