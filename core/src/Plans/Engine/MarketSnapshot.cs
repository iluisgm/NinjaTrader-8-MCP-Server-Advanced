using System;
using System.Collections.Generic;
using System.Linq;
using AgentBridge.Core.Config;

namespace AgentBridge.Core.Plans
{
    /// <summary>A working order on the plan's account and instrument (read live: prices never from a cache, DESIGN §6).</summary>
    public sealed class OrderInfo
    {
        public string OrderId;
        /// <summary>The order's name, e.g. "AB:p_0004:S" for the engine's own stops, "Stop1" for an ATM stop.</summary>
        public string Name;
        /// <summary>"Market" | "Limit" | "StopMarket" | "StopLimit" | …</summary>
        public string Type;
        /// <summary>"Buy" | "Sell" | "SellShort" | "BuyToCover"</summary>
        public string Action;
        public int Qty;
        public double? StopPrice;
    }

    /// <summary>
    /// What the trigger checks read at one moment (PLANS.md §5.2), built by the AddOn under the documented locks. The
    /// position and orders are already filtered to the plan's account and instrument, compared by FullName (DESIGN §6).
    /// </summary>
    public sealed class MarketSnapshot
    {
        public DateTimeOffset Now;
        /// <summary>Which clock <see cref="Now"/> is (ClockChoice, D-057); named in the T0 and T14 lines when it is not the real clock.</summary>
        public string ClockSource = ClockChoice.Wall;
        /// <summary>"sim" | "live" (API.md §5.3): information only, no check reads it (D-063).</summary>
        public string AccountKind = "live";
        public bool AccountConnected;
        public bool DataConnected;
        /// <summary>"flat" | "long" | "short"</summary>
        public string PositionSide = "flat";
        public int PositionQty;
        public double? PositionAvgPrice;
        public IList<OrderInfo> WorkingOrders = new List<OrderInfo>();
        public double? LastPrice;
        public DateTimeOffset? LastPriceTime;
        /// <summary>The last execution on this account and instrument (T5).</summary>
        public DateTimeOffset? LastExecutionTime;
        /// <summary>Another plan of this account and instrument is triggered (T4).</summary>
        public bool Busy;
        public double TickSize;
        public double PointValue;
        /// <summary>maxQtyCeiling, minStopDistanceTicks and the session window.</summary>
        public BridgeConfig Config = BridgeConfig.Defaults();

        /// <summary>
        /// Working stops that protect the position (API.md §5.3 rule): StopMarket or StopLimit on the closing side (sell for a
        /// long, buy for a short).
        /// </summary>
        public IList<OrderInfo> ProtectiveStops()
        {
            if (PositionSide == "flat") return new List<OrderInfo>();
            return WorkingOrders.Where(o => (o.Type == "StopMarket" || o.Type == "StopLimit") && o.StopPrice.HasValue
                && (PositionSide == "long" ? o.Action == "Sell" : o.Action == "BuyToCover" || o.Action == "Buy")).ToList();
        }

        /// <summary>The protective stops as the evaluator's same_as_position_stop input.</summary>
        public IList<WorkingStop> PositionStops()
        {
            return ProtectiveStops().Select(o => new WorkingStop { OrderId = o.OrderId, StopPrice = o.StopPrice.Value, Qty = o.Qty }).ToList();
        }
    }
}
