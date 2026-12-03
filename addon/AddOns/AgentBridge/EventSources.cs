using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using AgentBridge.Core.Events;
using AgentBridge.Core.Json;
using AgentBridge.Core.Wire;
using NinjaTrader.Gui.Chart;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    /// <summary>
    /// Feeds NinjaTrader's events into the bridge's EventBuffer (API.md §5.4): execution, position.changed and
    /// order.changed from every account (re-scanned every 2 s, like ExecutionTracker), connection.changed from
    /// Connection.ConnectionStatusUpdate, and bar.closed / helper.changed from the chart helpers through the static
    /// entry points. Every handler only builds a small JSON object and appends it: it never blocks NinjaTrader's
    /// thread and never throws into it. Read only: it never touches an order.
    /// </summary>
    internal sealed class EventSources : IDisposable
    {
        private const int RescanMs = 2000;

        /// <summary>The running bridge's buffer, or null when no bridge runs (helpers then emit nothing).</summary>
        private static volatile EventBuffer current;
        private static readonly object CurrentGate = new object();

        private readonly object gate = new object();
        private readonly EventBuffer buffer;
        private readonly HashSet<global::NinjaTrader.Cbi.Account> subscribed = new HashSet<global::NinjaTrader.Cbi.Account>();
        private readonly Timer timer;
        private bool disposed;

        public EventSources(int capacity)
        {
            buffer = new EventBuffer(capacity);
            lock (CurrentGate) current = buffer;
            global::NinjaTrader.Cbi.Connection.ConnectionStatusUpdate += OnConnection;
            EnsureSubscribed();
            timer = new Timer(_ => EnsureSubscribed(), null, RescanMs, RescanMs);
        }

        public EventBuffer Buffer { get { return buffer; } }

        // ---- entry points for the chart helper (same assembly) ----

        /// <summary>bar.closed for the bar at <paramref name="index"/>. Call from the helper's OnBarUpdate in Realtime.</summary>
        public static void BarClosed(ChartControl chart, global::NinjaTrader.Data.Bars bars, int index)
        {
            if (current == null || chart == null || bars == null || bars.Instrument == null) return;
            chart = ChartRegistry.Canonical(chart);   // a helper on an unselected tab may report the selected one
            try
            {
                var period = ChartsHandler.ToPeriod(bars.BarsPeriod);
                if (period == null) return;   // bar types without an API period are not reported (same as /v1/charts)
                var master = bars.Instrument.MasterInstrument;
                var row = new BarRow
                {
                    Time = ChartsHandler.BarTime(bars.GetTime(index), BridgeHost.DisplayTimeZone),
                    Open = master.RoundToTickSize(bars.GetOpen(index)),
                    High = master.RoundToTickSize(bars.GetHigh(index)),
                    Low = master.RoundToTickSize(bars.GetLow(index)),
                    Close = master.RoundToTickSize(bars.GetClose(index)),
                    Volume = bars.GetVolume(index),
                };
                DrawingsHandler.OnBarClosed(chart);   // keep open-ended rectangles past the last bar
                AlertsHandler.BarClosed(chart, bars, index);   // bar-close price alerts (T-093)
                PlanEngine.BarClosed(chart, bars, index);   // armed plans, dry run (T-077)
                Append("bar.closed", J.Obj()
                    .Add("chartId", J.S(ChartRegistry.IdFor(chart)))
                    .Add("instrument", J.S(bars.Instrument.FullName))
                    .Add("period", period.ToJson())
                    .Add("bar", row.ToJson()));
            }
            catch (Exception ex)
            {
                BridgeLog.Error("bar.closed: " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        /// <summary>plan.changed (API.md §5.4): { planId, state, revision, reason? }; called by PlansHandler.</summary>
        public static void PlanChanged(JsonValue data)
        {
            if (current == null || data == null) return;
            try { Append("plan.changed", data); }
            catch (Exception ex) { BridgeLog.Error("plan.changed: " + ex.GetType().Name + ": " + ex.Message); }
        }

        /// <summary>
        /// action.changed (API.md §5.4, D-064): <c>{ requestId, actionId, action, state, final, account, instrument, planId, orderIds, filledQty }</c>,
        /// each time an execution call's row changes (also after its wait budget). Called by TradeHandler.
        /// </summary>
        public static void ActionChanged(global::AgentBridge.Core.Trade.ActionResult r)
        {
            if (current == null || r == null) return;
            try
            {
                Append("action.changed", J.Obj().Add("requestId", J.S(r.RequestId)).Add("actionId", J.S(r.ActionId)).Add("action", J.S(r.Action))
                    .Add("state", J.S(r.State)).Add("final", J.B(r.Final)).Add("account", J.S(r.Account)).Add("instrument", J.S(r.Instrument))
                    .Add("planId", J.S(r.PlanId)).Add("orderIds", J.Strs(r.OrderIds)).Add("filledQty", J.I(r.Fill != null ? r.Fill.FilledQty : 0)));
            }
            catch (Exception ex) { BridgeLog.Error("action.changed: " + ex.GetType().Name + ": " + ex.Message); }
        }

        /// <summary>alert.triggered (API.md §5.9) with the alert's event data; called by AlertsHandler.</summary>
        public static void AlertTriggered(JsonValue data)
        {
            if (current == null || data == null) return;
            try { Append("alert.triggered", data); }
            catch (Exception ex) { BridgeLog.Error("alert.triggered: " + ex.GetType().Name + ": " + ex.Message); }
        }

        /// <summary>helper.changed with the chart's helper state as the registry now sees it.</summary>
        public static void HelperChanged(ChartControl chart)
        {
            if (current == null || chart == null) return;
            chart = ChartRegistry.Canonical(chart);
            try
            {
                Append("helper.changed", J.Obj()
                    .Add("chartId", J.S(ChartRegistry.IdFor(chart)))
                    .Add("helper", J.S(ChartRegistry.HelperState(chart))));
            }
            catch (Exception ex)
            {
                BridgeLog.Error("helper.changed: " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        /// <summary>drawing.changed (API.md §5.4): change = created | updated | deleted.</summary>
        public static void DrawingChanged(string chartId, string tag, string change)
        {
            if (current == null) return;
            try { Append("drawing.changed", J.Obj().Add("chartId", J.S(chartId)).Add("tag", J.S(tag)).Add("change", J.S(change))); }
            catch (Exception ex) { BridgeLog.Error("drawing.changed: " + ex.GetType().Name + ": " + ex.Message); }
        }

        private static void Append(string type, JsonValue data)
        {
            var b = current;
            if (b != null) b.Append(type, data, DateTimeOffset.UtcNow);
        }

        // ---- NinjaTrader events ----

        /// <summary>Subscribes to accounts not yet followed. Safe to call from any thread.</summary>
        private void EnsureSubscribed()
        {
            try
            {
                List<global::NinjaTrader.Cbi.Account> accounts;
                var all = global::NinjaTrader.Cbi.Account.All;
                lock (all) accounts = all.ToList();   // locking the collection is inferred
                lock (gate)
                {
                    if (disposed) return;
                    foreach (var a in accounts)
                    {
                        if (a == null || subscribed.Contains(a)) continue;
                        a.ExecutionUpdate += OnExecution;
                        a.PositionUpdate += OnPosition;
                        a.OrderUpdate += OnOrder;
                        subscribed.Add(a);
                    }
                }
            }
            catch (Exception ex)
            {
                BridgeLog.Error("event sources scan: " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        private void OnExecution(object sender, global::NinjaTrader.Cbi.ExecutionEventArgs e)
        {
            try
            {
                var ex = e.Execution;
                if (ex == null || ex.Instrument == null) return;
                OrderGateway.OnExecution(ex);   // a triggered plan's own fills (D-050, Sim only)
                var order = ex.Order;
                string action = order != null ? order.OrderAction.ToString()
                    : ex.MarketPosition == global::NinjaTrader.Cbi.MarketPosition.Long ? "Buy" : "Sell";
                Append("execution", J.Obj()
                    .Add("account", J.S(AccountName(sender, ex.Account)))
                    .Add("instrument", J.S(ex.Instrument.FullName))
                    .Add("action", J.S(action))
                    .Add("qty", J.I(ex.Quantity))
                    .Add("price", J.N(ex.Instrument.MasterInstrument.RoundToTickSize(ex.Price)))
                    .Add("orderId", J.S(ex.OrderId))
                    .Add("origin", J.S(order != null ? AccountsHandler.Origin(order) : "unknown")));
                var acct = sender as global::NinjaTrader.Cbi.Account ?? ex.Account;
                if (acct != null && AccountsHandler.Kind(acct) == "sim") AvatarFeed.Fill();   // the avatar's slash (T-101): Sim fills only (owner, D-049); only records
            }
            catch (Exception) { }
        }

        private void OnPosition(object sender, global::NinjaTrader.Cbi.PositionEventArgs e)
        {
            try
            {
                var p = e.Position;
                if (p == null || p.Instrument == null) return;
                Append("position.changed", J.Obj()
                    .Add("account", J.S(AccountName(sender, p.Account)))
                    .Add("instrument", J.S(p.Instrument.FullName))
                    .Add("side", J.S(AccountsHandler.Side(e.MarketPosition) ?? "flat"))
                    .Add("qty", J.I(e.Quantity))
                    .Add("avgPrice", J.N(e.AveragePrice)));   // exact average, like /v1/positions (§P6)
            }
            catch (Exception) { }
        }

        /// <summary>The order's state as NinjaTrader reported it in this update; prices tick-rounded like /v1/orders.</summary>
        private void OnOrder(object sender, global::NinjaTrader.Cbi.OrderEventArgs e)
        {
            try
            {
                var o = e.Order;
                if (o == null) return;
                OrderGateway.OnOrder(o);   // a triggered plan's own orders (D-050, Sim only)
                var snap = AccountsHandler.Snapshot(o, AccountName(sender, o.Account));
                Append("order.changed", J.Obj()
                    .Add("orderId", J.S(e.OrderId ?? snap.OrderId))
                    .Add("account", J.S(snap.Account))
                    .Add("instrument", J.S(snap.Instrument))
                    .Add("state", J.S(e.OrderState.ToString()))
                    .Add("qty", J.I(e.Quantity))
                    .Add("filled", J.I(e.Filled))
                    .Add("stopPrice", J.N(snap.StopPrice.HasValue ? Tick(o, e.StopPrice) : (double?)null))
                    .Add("limitPrice", J.N(snap.LimitPrice.HasValue ? Tick(o, e.LimitPrice) : (double?)null))
                    .Add("origin", J.S(AccountsHandler.Origin(o))));
            }
            catch (Exception) { }
        }

        /// <summary>D-007: only the connection's display name (Options.Name) is read; nothing else from Options.</summary>
        private static void OnConnection(object sender, global::NinjaTrader.Cbi.ConnectionStatusEventArgs e)
        {
            try
            {
                var c = e.Connection;
                Append("connection.changed", J.Obj()
                    .Add("name", J.S(c != null && c.Options != null ? c.Options.Name : ""))
                    .Add("status", J.S(e.Status.ToString())));
            }
            catch (Exception) { }
        }

        private static double Tick(global::NinjaTrader.Cbi.Order o, double v)
        {
            return o.Instrument != null ? o.Instrument.MasterInstrument.RoundToTickSize(v) : v;
        }

        private static string AccountName(object sender, global::NinjaTrader.Cbi.Account fallback)
        {
            var a = sender as global::NinjaTrader.Cbi.Account ?? fallback;
            return a != null ? a.Name : null;
        }

        /// <summary>Detaches every handler, so an unloaded assembly (after a recompile) leaves nothing behind.</summary>
        public void Dispose()
        {
            timer.Dispose();
            global::NinjaTrader.Cbi.Connection.ConnectionStatusUpdate -= OnConnection;
            lock (gate)
            {
                disposed = true;
                foreach (var a in subscribed)
                {
                    try
                    {
                        a.ExecutionUpdate -= OnExecution;
                        a.PositionUpdate -= OnPosition;
                        a.OrderUpdate -= OnOrder;
                    }
                    catch (Exception) { }
                }
                subscribed.Clear();
            }
            lock (CurrentGate) if (current == buffer) current = null;
        }
    }
}
