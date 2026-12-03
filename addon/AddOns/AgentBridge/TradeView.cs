using System;
using System.Collections.Generic;
using System.Linq;
using AgentBridge.Core.Trade;
using Cbi = global::NinjaTrader.Cbi;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    /// <summary>
    /// What the trade routes read from NinjaTrader, copied into plain rows (core <see cref="PositionRow"/> and <see cref="OrderRow"/>) so the
    /// state rules of <see cref="DirectChecks"/> run on copies, never on live objects. Read only: nothing here sends, changes or cancels an order.
    /// Instruments are compared by FullName (DESIGN §6). Whoever placed an order, it is the same row (D-069).
    /// </summary>
    internal static class TradeView
    {
        public static OrderRow Row(Cbi.Order o, string account)
        {
            var s = AccountsHandler.Snapshot(o, account);
            return new OrderRow
            {
                OrderId = o.OrderId, Account = account, Instrument = o.Instrument != null ? o.Instrument.FullName : null, Name = o.Name,
                Action = s.Action, Type = s.Type, State = s.State, Working = !Cbi.Order.IsTerminalState(o.OrderState),
                Qty = s.Qty, Filled = s.Filled, StopPrice = s.StopPrice,
            };
        }

        public static List<OrderRow> Orders(Cbi.Account a)
        {
            return AccountsHandler.CopyOrders(a).Select(o => Row(o, a.Name)).ToList();
        }

        public static List<PositionRow> Positions(Cbi.Account a)
        {
            var rows = new List<PositionRow>();
            foreach (var p in AccountsHandler.CopyPositions(a))
            {
                var side = AccountsHandler.Side(p.MarketPosition);
                if (side == null || p.Quantity == 0 || p.Instrument == null) continue;
                rows.Add(new PositionRow { Account = a.Name, Instrument = p.Instrument.FullName, Side = side, Qty = p.Quantity, AvgPrice = p.AveragePrice });
            }
            return rows;
        }

        public static PositionRow PositionOf(Cbi.Account a, string instrument)
        {
            return Positions(a).FirstOrDefault(p => p.Instrument == instrument);
        }

        public static PositionNow Now(PositionRow p) { return p != null ? new PositionNow(p.Side, p.Qty) : null; }

        /// <summary>The last price, rounded to the tick, or null when the instrument has had no tick yet (as the snapshot reads it).</summary>
        public static double? LastPrice(Cbi.Instrument inst)
        {
            try
            {
                var md = inst.MarketData;
                var last = md != null ? md.Last : null;
                if (last != null && last.Time != default(DateTime)) return inst.MasterInstrument.RoundToTickSize(last.Price);
            }
            catch (Exception ex) { BridgeLog.Info("trade view last price: " + ex.GetType().Name); }
            return null;
        }

        public static InstrumentFacts Facts(Cbi.Instrument inst)
        {
            return new InstrumentFacts { FullName = inst.FullName, TickSize = inst.MasterInstrument.TickSize, PointValue = inst.MasterInstrument.PointValue };
        }
    }
}
