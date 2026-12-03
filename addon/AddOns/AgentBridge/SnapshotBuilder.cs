using System;
using System.Collections.Generic;
using System.Linq;
using AgentBridge.Core.Config;
using AgentBridge.Core.Plans;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    /// <summary>
    /// The MarketSnapshot the trigger checks read (PLANS.md §5.2, T-076): the plan's account, its position and working orders
    /// on the plan's instrument (compared by FullName, DESIGN §6), the last price, the last execution and whether another
    /// plan of the same account and instrument is triggered. Every price is read live from NinjaTrader now, never cached.
    /// Read only: nothing here touches an order.
    /// </summary>
    internal static class SnapshotBuilder
    {
        public static MarketSnapshot Build(PlanDraft d, string planId, BridgeConfig config, ExecutionTracker tracker, PlanStore store)
        {
            string clockSource;
            var snap = new MarketSnapshot { Now = PlanClock.For(d.Account, d.Instrument, out clockSource), ClockSource = clockSource, Config = config ?? BridgeConfig.Defaults() };   // D-057: the account's plan clock
            var inst = PlanContextAdapter.FindInstrument(d.Instrument);
            if (inst != null)
            {
                var master = inst.MasterInstrument;
                snap.TickSize = master.TickSize;
                snap.PointValue = master.PointValue;
                try
                {
                    var md = inst.MarketData;
                    var last = md != null ? md.Last : null;
                    if (last != null && last.Time != default(DateTime))   // no tick yet: inferred default time (as InstrumentHandler)
                    {
                        snap.LastPrice = master.RoundToTickSize(last.Price);
                        snap.LastPriceTime = PlanContextAdapter.ToOffset(last.Time);
                    }
                }
                catch (Exception ex) { BridgeLog.Info("snapshot last price: " + ex.GetType().Name); }
            }

            var account = PlanContextAdapter.FindAccount(d.Account);
            if (account != null)
            {
                snap.AccountKind = AccountsHandler.Kind(account);
                snap.AccountConnected = account.ConnectionStatus == global::NinjaTrader.Cbi.ConnectionStatus.Connected;
                foreach (var p in AccountsHandler.CopyPositions(account))
                {
                    if (p.Instrument == null || p.Instrument.FullName != d.Instrument || p.Quantity == 0) continue;
                    var side = AccountsHandler.Side(p.MarketPosition);
                    if (side == null) continue;
                    snap.PositionSide = side;
                    snap.PositionQty = p.Quantity;
                    snap.PositionAvgPrice = p.AveragePrice;
                }
                foreach (var o in AccountsHandler.CopyOrders(account))
                {
                    if (o.Instrument == null || o.Instrument.FullName != d.Instrument) continue;
                    if (global::NinjaTrader.Cbi.Order.IsTerminalState(o.OrderState)) continue;
                    var s = AccountsHandler.Snapshot(o, account.Name);
                    snap.WorkingOrders.Add(new OrderInfo { OrderId = s.OrderId, Name = o.Name, Type = s.Type, Action = s.Action, Qty = s.Qty - s.Filled, StopPrice = s.StopPrice });
                }
                var fill = tracker != null ? tracker.LastFill(account.Name, d.Instrument) : null;
                // The tracker stamps in real time; T5 compares with the plan clock, so express the fill as "that long ago" on it.
                if (fill.HasValue) snap.LastExecutionTime = snap.Now - (DateTime.UtcNow - DateTime.SpecifyKind(fill.Value, DateTimeKind.Utc));
            }

            // Data connection: any connection that is Connected (inferred: the bridge cannot tell which one feeds this instrument).
            var connections = global::NinjaTrader.Cbi.Connection.Connections;
            lock (connections) snap.DataConnected = connections.Any(c => c != null && c.Status == global::NinjaTrader.Cbi.ConnectionStatus.Connected);

            snap.Busy = store != null && store.List(new List<string> { PlanState.Triggered })
                .Any(p => p.PlanId != planId && p.Draft.Account == d.Account && p.Draft.Instrument == d.Instrument);
            return snap;
        }
    }
}
