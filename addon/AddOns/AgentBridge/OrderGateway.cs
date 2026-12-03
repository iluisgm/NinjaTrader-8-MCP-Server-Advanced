using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using AgentBridge.Core.Config;
using AgentBridge.Core.Plans;
using Cbi = global::NinjaTrader.Cbi;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    /// <summary>
    /// <b>The only file in the bridge that sends, changes or cancels orders</b> (BUILD-PLAN T-079, D-050, D-062; the order grep
    /// must match this file only). It acts on whatever account NinjaTrader gives it: Sim, Playback, a broker account, any kind
    /// (D-063: one behavior on every account; the old refusal of every non-Sim account is gone). The only refusal left is a null
    /// account or instrument. Every check lives elsewhere, in C# before a call gets here (core TradeGate, the plan checks).
    /// It carries out what the engine decided after the trigger checks: an entry or scale-in (PLANS.md §5.2 F1–F5, core
    /// <see cref="FillRules"/>) and a scale-out (§9.4: resize the stop first, then exit), and, on the trader's explicit words
    /// (D-062), the direct operations of DirectTrade: add, trim, close out, cancel one order, move or place a stop.
    /// Order names AB:&lt;planId or actionId&gt;:E|S|X (entry, stop, exit). Nothing here is reachable over HTTP except through
    /// those handlers. Fault injection (T-080, bridge.config.json "faultInjection") is honoured on every account.
    /// </summary>
    internal static class OrderGateway
    {
        private const int PollMs = 100;
        private const int KeepAfterDoneMs = 60000;   // late fills after the end are still caught (and flattened) this long

        private static readonly object RunsGate = new object();
        private static readonly Dictionary<string, Run> Runs = new Dictionary<string, Run>(StringComparer.Ordinal);

        // ================================================================== primitives

        private static Cbi.Order Send(Cbi.Account a, Cbi.Instrument inst, Cbi.OrderAction action, Cbi.OrderType type, int qty, double stopPrice, string name)
        {
            NeedAccount(a);
            var o = a.CreateOrder(inst, action, type, Cbi.OrderEntry.Automated, Cbi.TimeInForce.Day, qty, 0, stopPrice, "", name, global::NinjaTrader.Core.Globals.MaxDate, null);
            a.Submit(new[] { o });
            BridgeLog.Info("order sent: " + name + " " + action + " " + qty + " " + type + (stopPrice > 0 ? " @ " + stopPrice : ""));
            return o;
        }

        /// <summary>A quantity change re-sends the order's own live stop price (DESIGN §6: a quantity change also sets a price).</summary>
        private static void Resize(Cbi.Account a, Cbi.Order o, int qty)
        {
            NeedAccount(a);
            o.QuantityChanged = qty;
            o.StopPriceChanged = o.StopPrice;
            a.Change(new[] { o });
            BridgeLog.Info("order changed: " + o.Name + " qty " + qty + " @ " + o.StopPrice);
        }

        /// <summary>A stop move keeps the live quantity.</summary>
        internal static void MoveStop(Cbi.Account a, Cbi.Order o, double price)
        {
            NeedAccount(a);
            o.QuantityChanged = o.Quantity;
            o.StopPriceChanged = price;
            a.Change(new[] { o });
            BridgeLog.Info("order changed: " + o.Name + " stop " + price + " qty " + o.Quantity);
        }

        private static void Kill(Cbi.Account a, Cbi.Order o)
        {
            NeedAccount(a);
            a.Cancel(new[] { o });
            BridgeLog.Info("order cancelled: " + o.Name);
        }

        /// <summary>The one refusal left: there is no account to act on (the caller resolved it from a name that no longer exists).</summary>
        private static void NeedAccount(Cbi.Account a)
        {
            if (a == null) throw new ArgumentNullException("account", "There is no account to send the order to.");
        }

        private static bool Terminal(Cbi.Order o) { return o == null || Cbi.Order.IsTerminalState(o.OrderState); }

        private static Cbi.OrderAction Opening(bool isLong) { return isLong ? Cbi.OrderAction.Buy : Cbi.OrderAction.SellShort; }

        private static Cbi.OrderAction Closing(bool isLong) { return isLong ? Cbi.OrderAction.Sell : Cbi.OrderAction.BuyToCover; }

        private static string PlanIdOf(string orderName)
        {
            if (orderName == null || !orderName.StartsWith("AB:", StringComparison.Ordinal)) return null;
            int end = orderName.LastIndexOf(':');
            return end > 3 ? orderName.Substring(3, end - 3) : null;
        }

        private static char Leg(string orderName) { return string.IsNullOrEmpty(orderName) ? ' ' : orderName[orderName.Length - 1]; }

        // ================================================================== management plans (T-088, PLANS.md §9.3–§9.4) and direct operations (D-062)
        // Called off the chart thread by ManageRunner, one plan at a time, and off the HTTP thread by DirectTrade, one action at a time.
        // Each waits for NinjaTrader to confirm (the live order, polled), and answers false with the reason when it was refused or not
        // confirmed: the plan or the action then ends with its stops where they were. Every account; fault injection honoured (T-080).

        private const int ConfirmMs = 3000;
        private const int ExitFillMs = 5000;
        private const int PollStepMs = 50;

        internal static FaultInjection Faults()
        {
            var host = AgentBridgeAddOn.CurrentHost;
            return host != null && host.Config != null ? host.Config.Faults : new FaultInjection();
        }

        /// <summary>The live order with this id on the account, or null.</summary>
        internal static Cbi.Order FindOrder(Cbi.Account a, string orderId)
        {
            return AccountsHandler.CopyOrders(a).FirstOrDefault(o => o.OrderId == orderId);
        }

        /// <summary>Every managed stop to <paramref name="price"/> (qty kept). True once each works at that price.</summary>
        internal static bool ManageMoveStops(Cbi.Account a, IList<string> stopIds, double price, double tick, out string why)
        {
            why = null;
            if (Faults().RejectChange) { why = "fault injection: the change was treated as rejected"; return false; }
            var orders = stopIds.Select(id => FindOrder(a, id)).ToList();
            if (orders.Any(o => o == null || Terminal(o))) { why = "a managed stop is no longer working"; return false; }
            try { foreach (var o in orders) MoveStop(a, o, price); }
            catch (Exception ex) { why = ex.GetType().Name + ": " + ex.Message; return false; }
            return WaitFor(orders, o => Math.Abs(o.StopPrice - price) < tick / 2 && Works(o), out why);
        }

        /// <summary>§9.4 step 1: the single managed stop resized to <paramref name="qty"/> (its live price re-sent).</summary>
        internal static bool ManageResizeStop(Cbi.Account a, string stopId, int qty, out string why)
        {
            why = null;
            if (Faults().RejectChange) { why = "fault injection: the resize was treated as rejected"; return false; }
            var o = FindOrder(a, stopId);
            if (o == null || Terminal(o)) { why = "the managed stop is no longer working"; return false; }
            try { Resize(a, o, qty); }
            catch (Exception ex) { why = ex.GetType().Name + ": " + ex.Message; return false; }
            return WaitFor(new[] { o }, x => x.Quantity == qty && Works(x), out why);
        }

        /// <summary>§9.4 step 2 / exit_all: close <paramref name="qty"/> at market. True when it filled; <paramref name="filled"/> either way.</summary>
        internal static bool ManageExit(Cbi.Account a, Cbi.Instrument inst, bool isLong, int qty, string orderName, out int filled, out double avg, out string why)
        {
            filled = 0;
            avg = 0;
            why = null;
            if (Faults().RejectExit) { why = "fault injection: the exit was treated as rejected"; return false; }
            Cbi.Order o;
            try { o = Send(a, inst, Closing(isLong), Cbi.OrderType.Market, qty, 0, orderName); }
            catch (Exception ex) { why = ex.GetType().Name + ": " + ex.Message; return false; }
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ExitFillMs)
            {
                if (o.OrderState == Cbi.OrderState.Filled) break;
                if (o.OrderState == Cbi.OrderState.Rejected || o.OrderState == Cbi.OrderState.Cancelled) break;
                Thread.Sleep(PollStepMs);
            }
            filled = o.Filled;
            avg = o.AverageFillPrice;
            if (o.OrderState == Cbi.OrderState.Filled) return true;
            if (!Terminal(o)) { try { Kill(a, o); } catch (Exception) { } }
            why = o.OrderState == Cbi.OrderState.Rejected ? "the exit was rejected" : "the exit did not fill in 5 s (" + filled + " of " + qty + " filled)";
            return false;
        }

        /// <summary>
        /// D-056 scale_in: add <paramref name="qty"/> at market to the managed position. True when it all filled;
        /// <paramref name="filled"/> either way (a partial fill counts: the stop then grows by what filled).
        /// </summary>
        internal static bool ManageAdd(Cbi.Account a, Cbi.Instrument inst, bool isLong, int qty, string orderName, out int filled, out double avg, out string why)
        {
            filled = 0;
            avg = 0;
            why = null;
            if (Faults().RejectEntry) { why = "fault injection: the add was treated as rejected"; return false; }
            Cbi.Order o;
            try { o = Send(a, inst, Opening(isLong), Cbi.OrderType.Market, qty, 0, orderName); }
            catch (Exception ex) { why = ex.GetType().Name + ": " + ex.Message; return false; }
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ExitFillMs)
            {
                if (o.OrderState == Cbi.OrderState.Filled) break;
                if (o.OrderState == Cbi.OrderState.Rejected || o.OrderState == Cbi.OrderState.Cancelled) break;
                Thread.Sleep(PollStepMs);
            }
            if (!Terminal(o)) { try { Kill(a, o); } catch (Exception) { } Thread.Sleep(200); }
            filled = o.Filled;
            avg = o.AverageFillPrice;
            if (o.OrderState == Cbi.OrderState.Filled) return true;
            why = o.OrderState == Cbi.OrderState.Rejected ? "the add was rejected" : "the add did not fill in 5 s (" + filled + " of " + qty + " filled)";
            return false;
        }

        /// <summary>D-048: the protective stop placed at Arm when the position has none. Returns its order id, or null.</summary>
        internal static string ManagePlaceStop(Cbi.Account a, Cbi.Instrument inst, bool isLong, int qty, double price, string orderName, out string why)
        {
            why = null;
            if (Faults().RejectStop) { why = "fault injection: the stop was treated as rejected"; return null; }
            Cbi.Order o;
            try { o = Send(a, inst, Closing(isLong), Cbi.OrderType.StopMarket, qty, price, orderName); }
            catch (Exception ex) { why = ex.GetType().Name + ": " + ex.Message; return null; }
            return WaitFor(new[] { o }, Works, out why) ? o.OrderId : null;
        }

        /// <summary>exit_all, once the position is flat: the managed stops are cancelled (none left behind).</summary>
        internal static void ManageCancelStops(Cbi.Account a, IEnumerable<string> stopIds)
        {
            foreach (var id in stopIds)
            {
                var o = FindOrder(a, id);
                if (o != null && !Terminal(o)) { try { Kill(a, o); } catch (Exception ex) { BridgeLog.Error("stop " + id + " not cancelled: " + ex.Message); } }
            }
        }

        private static bool Works(Cbi.Order o) { return o.OrderState == Cbi.OrderState.Accepted || o.OrderState == Cbi.OrderState.Working; }

        private static bool WaitFor(IList<Cbi.Order> orders, Func<Cbi.Order, bool> done, out string why)
        {
            why = null;
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ConfirmMs)
            {
                if (orders.Any(o => o.OrderState == Cbi.OrderState.Rejected)) { why = "NinjaTrader rejected it"; return false; }
                if (orders.All(done)) return true;
                Thread.Sleep(PollStepMs);
            }
            why = "not confirmed within 3 s";
            return false;
        }

        // ================================================================== daily loss limit (T-120, DESIGN §9.2 step 3)

        /// <summary>Working orders or an open position on the account (any instrument).</summary>
        internal static bool HasExposure(Cbi.Account a)
        {
            if (a == null) return false;
            return AccountsHandler.CopyPositions(a).Any(p => p.Quantity != 0) || AccountsHandler.CopyOrders(a).Any(o => !Terminal(o));
        }

        /// <summary>
        /// Cancels every working order and closes every position of the account at market (NinjaTrader's own per-instrument
        /// close), on every account kind (D-063): the daily-loss guard when the trader has it on and the limit is reached.
        /// </summary>
        internal static void CloseAccount(Cbi.Account a)
        {
            NeedAccount(a);
            var instruments = new Dictionary<string, Cbi.Instrument>(StringComparer.Ordinal);
            foreach (var o in AccountsHandler.CopyOrders(a))
                if (!Terminal(o) && o.Instrument != null) instruments[o.Instrument.FullName] = o.Instrument;
            foreach (var p in AccountsHandler.CopyPositions(a))
                if (p.Quantity != 0 && p.Instrument != null) instruments[p.Instrument.FullName] = p.Instrument;
            if (instruments.Count == 0) return;
            foreach (var inst in instruments.Values) a.CancelAllOrders(inst);
            a.Flatten(instruments.Values.ToList());
            BridgeLog.Info("account closed (daily loss limit): " + a.Name + ", " + instruments.Count + " instrument(s)");
        }

        // ================================================================== direct operations: close out, cancel one order (D-062, A-18)

        /// <summary>A protective stop as it was before a close out cancelled it, so it can be put back if the close is rejected (A-18).</summary>
        private sealed class StopMemo
        {
            public Cbi.OrderAction Action;
            public int Qty;
            public double StopPrice;
        }

        /// <summary>What a close out of one instrument found and did. Plain facts for DirectTrade's answer.</summary>
        internal sealed class CloseOutReport
        {
            /// <summary>Every order of the instrument that was working when the close began, whoever placed it (NinjaTrader's own close cancels them all).</summary>
            public readonly List<string> CancelledOrderIds = new List<string>();
            public int PositionBefore, PositionAfter;
            /// <summary>The position is flat now (or there was none, and the working orders were cancelled).</summary>
            public bool Flat;
            /// <summary>NinjaTrader refused the close (the call threw, or a rejected order showed with the position still open). Only then are the stops put back.</summary>
            public bool Rejected;
            public string Why;
            /// <summary>A-18: the protective stop(s) that were put back after a rejected close.</summary>
            public readonly List<string> RestoredStopIds = new List<string>();
            public bool HadProtectiveStop, RestoreFailed;
            /// <summary>The position was still open at the end of the wait with nothing rejected: the close may still fill, so nothing was put back.</summary>
            public bool StillOpen { get { return !Flat && !Rejected; } }
        }

        /// <summary>The position of the instrument on the account: its size (0 = flat) and side.</summary>
        internal static int PositionQty(Cbi.Account a, Cbi.Instrument inst, out bool isLong)
        {
            isLong = false;
            foreach (var p in AccountsHandler.CopyPositions(a))
            {
                if (p.Instrument == null || p.Instrument.FullName != inst.FullName || p.Quantity == 0) continue;
                isLong = p.MarketPosition == Cbi.MarketPosition.Long;
                return p.Quantity;
            }
            return 0;
        }

        private static bool IsProtective(Cbi.Order o, bool isLong)
        {
            bool stopType = o.OrderType == Cbi.OrderType.StopMarket || o.OrderType == Cbi.OrderType.StopLimit;
            return stopType && o.StopPrice > 0 && (isLong ? o.OrderAction == Cbi.OrderAction.Sell : o.OrderAction == Cbi.OrderAction.BuyToCover);
        }

        /// <summary>
        /// Close out one instrument (D-062, A-18): cancel every working order on it, whoever placed it, then close the position at market
        /// (NinjaTrader's own per-instrument close, the same call <see cref="CloseAccount"/> makes). **If the close is rejected after the
        /// protective stop was cancelled, the stop is put back** (never leave the position unprotected): once the call threw, or a rejected
        /// order showed with the position still open. It is never put back while the close may still fill (a stop left behind a position that
        /// then closes would open a reversed one): that outcome is <see cref="CloseOutReport.StillOpen"/> and the caller says pending.
        /// <paramref name="restoreName"/> names a restored stop. Unverified in NinjaTrader: how Flatten reports a rejection, and whether the
        /// position lags the fill; both are on the Playback probe list (PENDING-TESTS.md).
        /// </summary>
        internal static CloseOutReport CloseOut(Cbi.Account a, Cbi.Instrument inst, string restoreName, int waitMs)
        {
            NeedAccount(a);
            if (inst == null) throw new ArgumentNullException("inst");
            var rep = new CloseOutReport();
            var started = DateTime.Now.AddSeconds(-1);
            bool isLong;
            rep.PositionBefore = PositionQty(a, inst, out isLong);
            var working = AccountsHandler.CopyOrders(a).Where(o => !Terminal(o) && o.Instrument != null && o.Instrument.FullName == inst.FullName).ToList();
            var memos = working.Where(o => IsProtective(o, isLong)).Select(o => new StopMemo { Action = o.OrderAction, Qty = o.Quantity - o.Filled, StopPrice = o.StopPrice }).ToList();
            rep.HadProtectiveStop = memos.Count > 0 && rep.PositionBefore > 0;
            foreach (var o in working) rep.CancelledOrderIds.Add(o.OrderId);
            var sw = Stopwatch.StartNew();
            if (working.Count > 0)
            {
                try { a.CancelAllOrders(inst); }
                catch (Exception ex) { BridgeLog.Error("close out " + inst.FullName + ": cancel all: " + ex.GetType().Name + ": " + ex.Message); }
                var until = sw.ElapsedMilliseconds + 1500;
                while (sw.ElapsedMilliseconds < until && working.Any(o => !Terminal(o))) Thread.Sleep(PollStepMs);
            }
            if (rep.PositionBefore == 0) { rep.Flat = true; rep.PositionAfter = 0; return rep; }   // only orders were there: cancelled
            if (Faults().RejectExit) { rep.Rejected = true; rep.Why = "fault injection: the close was treated as rejected"; }
            else
            {
                try { a.Flatten(new[] { inst }); BridgeLog.Info("close out sent: " + a.Name + " " + inst.FullName); }
                catch (Exception ex) { rep.Rejected = true; rep.Why = ex.GetType().Name + ": " + ex.Message; }
            }
            while (!rep.Rejected && sw.ElapsedMilliseconds < waitMs)
            {
                bool l;
                if (PositionQty(a, inst, out l) == 0) { rep.Flat = true; break; }
                bool rejectedClose = AccountsHandler.CopyOrders(a).Any(o => o.Instrument != null && o.Instrument.FullName == inst.FullName
                    && o.OrderState == Cbi.OrderState.Rejected && o.Time >= started && !IsProtective(o, isLong));
                if (rejectedClose) { rep.Rejected = true; rep.Why = "NinjaTrader rejected the close"; break; }
                Thread.Sleep(PollStepMs);
            }
            bool leftLong;
            rep.PositionAfter = PositionQty(a, inst, out leftLong);
            if (rep.PositionAfter == 0) { rep.Flat = true; rep.Rejected = false; }
            else if (rep.Rejected && memos.Count > 0) RestoreStops(a, inst, memos, restoreName, rep);
            return rep;
        }

        /// <summary>A-18: the close was rejected after the stops were cancelled. Puts back a protective stop for what is still open (at most the position, whatever the old stops added up to).</summary>
        private static void RestoreStops(Cbi.Account a, Cbi.Instrument inst, IList<StopMemo> memos, string name, CloseOutReport rep)
        {
            bool isLong;
            int remaining = PositionQty(a, inst, out isLong);
            if (remaining <= 0) return;
            if (AccountsHandler.CopyOrders(a).Any(o => !Terminal(o) && o.Instrument != null && o.Instrument.FullName == inst.FullName && IsProtective(o, isLong))) return;   // one is working already
            foreach (var m in memos)
            {
                if (remaining <= 0) break;
                int qty = Math.Min(m.Qty, remaining);
                if (qty < 1) continue;
                try
                {
                    var o = Send(a, inst, m.Action, Cbi.OrderType.StopMarket, qty, m.StopPrice, name);
                    string why;
                    if (WaitFor(new[] { o }, Works, out why)) { rep.RestoredStopIds.Add(o.OrderId); remaining -= qty; }
                    else { rep.RestoreFailed = true; BridgeLog.Error("close out " + inst.FullName + ": the stop was not confirmed again: " + why); }
                }
                catch (Exception ex)
                {
                    rep.RestoreFailed = true;
                    var text = "A close of " + inst.FullName + " on " + a.Name + " was rejected and its protective stop could NOT be put back (" + ex.GetType().Name + "). The position has no stop: place one now.";
                    BridgeLog.Error(text);
                    ActivityLog.Add("ERROR", text);
                }
            }
        }

        /// <summary>
        /// cancel_order: cancel one working order and wait up to 3 s for NinjaTrader to confirm. Returns "cancelled", "rejected" (NinjaTrader
        /// refused, or fault injection) or "pending" (not confirmed within 3 s: it may still happen). <paramref name="order"/> is the live order.
        /// </summary>
        internal static string CancelOne(Cbi.Account a, string orderId, out Cbi.Order order, out string why)
        {
            why = null;
            order = FindOrder(a, orderId);
            if (Faults().RejectChange) { why = "fault injection: the cancel was treated as rejected"; return "rejected"; }
            if (order == null || Terminal(order)) { why = "the order is no longer working"; return "rejected"; }
            try { Kill(a, order); }
            catch (Exception ex) { why = ex.GetType().Name + ": " + ex.Message; return "rejected"; }
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ConfirmMs)
            {
                if (order.OrderState == Cbi.OrderState.Cancelled) return "cancelled";
                if (Terminal(order)) { why = "the order ended as " + order.OrderState + ", not cancelled"; return "rejected"; }
                Thread.Sleep(PollStepMs);
            }
            why = "not confirmed within 3 s";
            return "pending";
        }

        // ================================================================== routing from EventSources (any thread)

        public static void OnOrder(Cbi.Order o)
        {
            var run = Find(o != null ? PlanIdOf(o.Name) : null);
            if (run != null) run.OnOrder(o);
        }

        public static void OnExecution(Cbi.Execution e)
        {
            var o = e != null ? e.Order : null;
            var run = Find(o != null ? PlanIdOf(o.Name) : null);
            if (run != null) run.OnExecution(e);
        }

        private static Run Find(string planId)
        {
            if (planId == null) return null;
            lock (RunsGate)
            {
                Run r;
                return Runs.TryGetValue(planId, out r) ? r : null;
            }
        }

        /// <summary>Plans whose orders are in flight (the window warns before a recompile; a restart fails them INTERRUPTED).</summary>
        public static int InFlight()
        {
            lock (RunsGate) return Runs.Values.Count(r => !r.Ended);
        }

        // ================================================================== starting a triggered plan

        /// <summary>
        /// The engine decided Enter (entry / scale_in) or Exit (scale_out) and every check passed. Moves the plan to triggered
        /// and sends. Returns false (the plan stays armed and nothing is sent) only when the account or the instrument is gone.
        /// T-140: <paramref name="firedAt"/> (the plan clock when the engine decided) is only stamped on the plan.
        /// </summary>
        public static bool Start(PlansHandler plans, Plan plan, Decision d, DateTimeOffset triggerBarTime, DateTimeOffset? firedAt = null)
        {
            var draft = plan.Draft;
            var acct = PlanContextAdapter.FindAccount(draft.Account);
            var inst = PlanContextAdapter.FindInstrument(draft.Instrument);
            if (acct == null || inst == null)
            {
                BridgeLog.Error("order path refused for " + plan.PlanId + ": the account or the instrument is no longer there");
                return false;
            }
            var faults = plans.Config != null ? plans.Config.Faults : new FaultInjection();
            var run = new Run(plans, plan, d, acct, inst, faults, triggerBarTime);
            lock (RunsGate) Runs[plan.PlanId] = run;
            plans.EngineTriggered(plan.PlanId, triggerBarTime,
                "Plan " + plan.PlanId + " (" + draft.Name + ") triggered on " + draft.Account + ": " + Describe(draft, d) + ".", firedAt);
            run.Begin();
            return true;
        }

        private static string Describe(PlanDraft draft, Decision d)
        {
            if (d.Kind == DecisionKind.Exit) return "scale out " + d.Qty + " at market";
            return (draft.Side == "long" ? "buy " : "sell ") + d.Qty + " at market, stop " + d.StopPrice;
        }

        private static void Forget(string planId, Run run)
        {
            lock (RunsGate)
            {
                Run r;
                if (Runs.TryGetValue(planId, out r) && r == run) Runs.Remove(planId);
            }
        }

        // ================================================================== one triggered plan

        private sealed class Run
        {
            private enum ExitStep { None, Resizing, Exiting, Restoring }

            private readonly object gate = new object();
            private readonly PlansHandler plans;
            private readonly string planId, name;
            private readonly Cbi.Account acct;
            private readonly Cbi.Instrument inst;
            private readonly bool isLong, isExit;
            private readonly Decision d;
            private readonly FaultInjection faults;
            private readonly DateTimeOffset? barTime;
            private readonly Stopwatch clock = new Stopwatch();
            private readonly Queue<FillAction> work = new Queue<FillAction>();
            private FillRules rules;
            private Timer timer;
            private readonly List<Timer> delayed = new List<Timer>();   // held so they are not collected before they fire
            private Cbi.Order entry, stop, exitOrder, parentStop;
            private double fillValue;
            private int fillQty;
            private long endedAt = -1;
            // T-140: latency stamps on the real clock, first value only. Kept here, in memory, while NinjaTrader's callbacks run, and
            // written to the plan together with the run's last transition (EngineFilled / EngineFailed, which saves once): a stamp
            // adds no store call or file write of its own to a callback.
            private DateTimeOffset? entryFilledAt, stopAcceptedAt;

            // scale-out (§9.4)
            private ExitStep step;
            private int posQty, keepQty;
            private long stepAt;

            public Run(PlansHandler plans, Plan plan, Decision d, Cbi.Account acct, Cbi.Instrument inst, FaultInjection faults, DateTimeOffset triggerBarTime)
            {
                this.plans = plans;
                planId = plan.PlanId;
                name = plan.Draft.Name;
                this.acct = acct;
                this.inst = inst;
                this.d = d;
                this.faults = faults ?? new FaultInjection();
                isLong = plan.Draft.Side == "long";
                isExit = d.Kind == DecisionKind.Exit;
                parentId = plan.Draft.ParentPlanId;
                barTime = triggerBarTime;
            }

            private readonly string parentId;

            public bool Ended { get { lock (gate) return endedAt >= 0; } }

            private string N(char leg) { return "AB:" + planId + ":" + leg; }

            public void Begin()
            {
                lock (gate)
                {
                    clock.Start();
                    timer = new Timer(_ => Tick(), null, PollMs, PollMs);
                    try
                    {
                        if (isExit) BeginExit();
                        else BeginEntry();
                    }
                    catch (Exception ex) { Crash("start", ex); }
                }
            }

            // ---- entry / scale-in: F1–F5 ----

            private void BeginEntry()
            {
                rules = new FillRules(planId, isLong ? "long" : "short", d.Qty, d.StopPrice);
                var last = LastPrice();
                if (last.HasValue) rules.LastPrice(last.Value);
                if (faults.RejectEntry)
                {
                    BridgeLog.Info("fault injection: entry of " + planId + " treated as rejected");
                    Apply(rules.EntryRejected());
                    return;
                }
                try { entry = Send(acct, inst, Opening(isLong), Cbi.OrderType.Market, d.Qty, 0, N('E')); }
                catch (Exception ex)
                {
                    BridgeLog.Error("entry " + planId + " not sent: " + ex.GetType().Name + ": " + ex.Message);
                    Apply(rules.EntryRejected());
                }
            }

            public void OnExecution(Cbi.Execution e)
            {
                lock (gate)
                {
                    try
                    {
                        var leg = Leg(e.Order.Name);
                        if (!isExit && leg == 'E' && rules != null)
                        {
                            if (!entryFilledAt.HasValue) entryFilledAt = DateTimeOffset.UtcNow;   // T-140: the first fill, as the bridge saw it
                            fillQty += e.Quantity;
                            fillValue += e.Quantity * e.Price;
                            Apply(rules.EntryFill(e.Quantity, e.Price));
                        }
                        else if (isExit && leg == 'X')
                        {
                            if (!entryFilledAt.HasValue) entryFilledAt = DateTimeOffset.UtcNow;   // T-140: a scale-out plan's own order is its exit
                            ExitFilled(e.Quantity, e.Price);
                        }
                    }
                    catch (Exception ex) { Crash("execution", ex); }
                }
            }

            public void OnOrder(Cbi.Order o)
            {
                lock (gate)
                {
                    try
                    {
                        var leg = Leg(o.Name);
                        if (!isExit && rules != null)
                        {
                            // Matched by name, not by the object we hold: NinjaTrader may report an order before Submit returns.
                            if (leg == 'E')
                            {
                                if (entry == null) entry = o;
                                if (o.OrderState == Cbi.OrderState.Rejected) Apply(rules.EntryRejected());
                            }
                            else if (leg == 'S')
                            {
                                if (stop == null) stop = o;
                                StopUpdate(o);
                            }
                        }
                        else if (isExit && leg == 'X' && o.OrderState == Cbi.OrderState.Rejected) ExitRejected("the exit was rejected");
                    }
                    catch (Exception ex) { Crash("order", ex); }
                }
            }

            private void StopUpdate(Cbi.Order o)
            {
                var s = o.OrderState;
                string state = s == Cbi.OrderState.Accepted ? "Accepted" : s == Cbi.OrderState.Working ? "Working"
                    : s == Cbi.OrderState.Rejected ? "Rejected" : s == Cbi.OrderState.Cancelled ? "Cancelled" : null;
                if (state == null) return;
                double live = o.StopPrice;
                if ((state == "Accepted" || state == "Working") && faults.DelayStopAckMs > 0)
                {
                    BridgeLog.Info("fault injection: stop ack of " + planId + " delayed " + faults.DelayStopAckMs + " ms");
                    var captured = state;
                    delayed.Add(new Timer(_ => { lock (gate) { try { StampStop(captured); Apply(rules.StopState(captured, live)); } catch (Exception ex) { Crash("delayed ack", ex); } } },
                        null, faults.DelayStopAckMs, Timeout.Infinite));
                    return;
                }
                StampStop(state);
                Apply(rules.StopState(state, live));
            }

            /// <summary>T-140: the first time the fill rules are told the stop is Accepted or Working (after any injected delay, so a drill shows it).</summary>
            private void StampStop(string state)
            {
                if (!stopAcceptedAt.HasValue && (state == "Accepted" || state == "Working")) stopAcceptedAt = DateTimeOffset.UtcNow;
            }

            /// <summary>Runs the fill rules' actions in order; actions they cause (a refused stop) queue behind.</summary>
            private void Apply(IList<FillAction> actions)
            {
                foreach (var a in actions) work.Enqueue(a);
                while (work.Count > 0)
                {
                    var a = work.Dequeue();
                    switch (a.Kind)
                    {
                        case FillActionKind.SubmitStop:
                            if (faults.RejectStop)
                            {
                                BridgeLog.Info("fault injection: stop of " + planId + " treated as rejected");
                                foreach (var x in rules.StopState("Rejected")) work.Enqueue(x);
                                break;
                            }
                            try { stop = Send(acct, inst, Closing(isLong), Cbi.OrderType.StopMarket, a.Qty, a.Price, a.OrderName); }
                            catch (Exception ex)
                            {
                                BridgeLog.Error("stop " + planId + " not sent: " + ex.GetType().Name + ": " + ex.Message);
                                foreach (var x in rules.StopState("Rejected")) work.Enqueue(x);
                            }
                            break;
                        case FillActionKind.ChangeStopQty:
                            if (faults.RejectChange || Terminal(stop))
                            {
                                foreach (var x in rules.StopState("Rejected")) work.Enqueue(x);
                                break;
                            }
                            try { Resize(acct, stop, a.Qty); }
                            catch (Exception ex)
                            {
                                BridgeLog.Error("stop " + planId + " not resized: " + ex.GetType().Name + ": " + ex.Message);
                                foreach (var x in rules.StopState("Rejected")) work.Enqueue(x);
                            }
                            break;
                        case FillActionKind.Flatten:
                            Close(a.Qty, a.OrderName);
                            break;
                        case FillActionKind.CancelEntryRemainder:
                            if (!Terminal(entry)) { try { Kill(acct, entry); } catch (Exception ex) { BridgeLog.Error("entry " + planId + " not cancelled: " + ex.Message); } }
                            break;
                        case FillActionKind.Done:
                            EndEntry(a.State, a.Reason);
                            break;
                    }
                }
            }

            /// <summary>Close <paramref name="qty"/> of the plan's own position at market (fail-closed paths).</summary>
            private void Close(int qty, string orderName)
            {
                if (qty <= 0) return;
                try { Send(acct, inst, Closing(isLong), Cbi.OrderType.Market, qty, 0, orderName); }
                catch (Exception ex)
                {
                    var text = "Plan " + planId + ": could NOT close " + qty + " at market (" + ex.GetType().Name + "). Check your position on " + acct.Name + " now.";
                    BridgeLog.Error(text);
                    ActivityLog.Add("ERROR", text);
                }
            }

            private void EndEntry(string state, string reason)
            {
                if (endedAt >= 0) return;
                endedAt = clock.ElapsedMilliseconds;
                if (state == PlanState.Filled)
                {
                    var result = new PlanResult
                    {
                        EntryOrderId = entry != null ? entry.OrderId : null, StopOrderId = stop != null ? stop.OrderId : null,
                        FilledQty = rules.Filled, AvgFillPrice = fillQty > 0 ? fillValue / fillQty : 0,
                        StopPrice = stop != null ? stop.StopPrice : d.StopPrice,
                        RiskUsd = d.Qty > 0 ? d.RiskUsd * rules.Filled / d.Qty : d.RiskUsd, TriggerBarTime = barTime,
                    };
                    plans.EngineFilled(planId, result, "Plan " + planId + " (" + name + ") filled: " + rules.Filled + " @ " + Round(result.AvgFillPrice)
                        + ", stop working at " + Round(result.StopPrice) + (reason != null ? " (" + reason + ")" : "") + ".", entryFilledAt, stopAcceptedAt);
                }
                else
                {
                    // Never leave the plan's own orders working after a failure: a stop that is accepted late on a
                    // position that was closed would open a new, reversed one.
                    if (!Terminal(stop)) { try { Kill(acct, stop); } catch (Exception ex) { OrderLeft("stop", ex); } }
                    if (!Terminal(entry)) { try { Kill(acct, entry); } catch (Exception ex) { OrderLeft("entry", ex); } }
                    plans.EngineFailed(planId, reason ?? "FAILED", "Plan " + planId + " (" + name + ") failed: " + reason
                        + (rules.Filled > 0 ? ". The " + rules.Filled + " filled contract(s) were closed at market." : ". Nothing was filled."), entryFilledAt, stopAcceptedAt);
                }
            }

            // ---- scale-out: §9.4 ----

            private void BeginExit()
            {
                parentStop = FindWorking("AB:" + parentId + ":S");
                posQty = PositionQty();
                keepQty = posQty - d.Qty;
                if (parentStop == null || posQty <= 0 || keepQty < 1)
                {
                    EndExit(false, parentStop == null ? "STOP_NOT_OWNED" : "POSITION_MISMATCH", "the parent's stop or the position changed", 0, 0);
                    return;
                }
                // 1. resize the stop first, to the qty that stays (an oversized stop could reverse the position).
                if (faults.RejectChange) { EndExit(false, "CHANGE_REJECTED", "fault injection: the stop resize was treated as rejected", 0, 0); return; }
                try { Resize(acct, parentStop, keepQty); }
                catch (Exception ex) { EndExit(false, "CHANGE_REJECTED", "the stop was not resized (" + ex.GetType().Name + ")", 0, 0); return; }
                step = ExitStep.Resizing;
                stepAt = clock.ElapsedMilliseconds;
            }

            private int exitFilled;
            private double exitValue;

            private void ExitFilled(int qty, double price)
            {
                exitFilled += qty;
                exitValue += qty * price;
                if (step == ExitStep.Exiting && exitFilled >= d.Qty) EndExit(true, null, null, exitFilled, exitValue / exitFilled);
                else if (endedAt >= 0 && exitFilled > d.Qty) BridgeLog.Error("plan " + planId + ": the exit over-filled; check the position");
            }

            private void ExitRejected(string why)
            {
                if (step != ExitStep.Exiting) return;
                // 3. the exit failed: put the stop back to the full position (what is still open).
                RestoreStop(posQty - exitFilled);
                if (exitFilled > 0) EndExit(true, "PARTIAL", null, exitFilled, exitValue / exitFilled);
                else EndExit(false, "EXIT_REJECTED", why + "; the stop was resized back", 0, 0);
            }

            private void RestoreStop(int qty)
            {
                if (qty < 1 || Terminal(parentStop)) return;
                try { Resize(acct, parentStop, qty); step = ExitStep.Restoring; }
                catch (Exception ex)
                {
                    var text = "Plan " + planId + ": the stop could NOT be resized back to " + qty + " (" + ex.GetType().Name + "). Check your stop on " + acct.Name + " now.";
                    BridgeLog.Error(text);
                    ActivityLog.Add("ERROR", text);
                }
            }

            private void ExitTick(long now)
            {
                if (step == ExitStep.Resizing)
                {
                    var s = parentStop.OrderState;
                    bool confirmed = (s == Cbi.OrderState.Accepted || s == Cbi.OrderState.Working) && parentStop.Quantity == keepQty;
                    if (s == Cbi.OrderState.Rejected || Terminal(parentStop))
                    {
                        EndExit(false, "CHANGE_REJECTED", "the stop resize was rejected; nothing was sent", 0, 0);
                        return;
                    }
                    if (confirmed)
                    {
                        // 2. then the market exit.
                        step = ExitStep.Exiting;
                        stepAt = now;
                        if (faults.RejectExit) { BridgeLog.Info("fault injection: exit of " + planId + " treated as rejected"); ExitRejected("fault injection"); return; }
                        try { exitOrder = Send(acct, inst, Closing(isLong), Cbi.OrderType.Market, d.Qty, 0, N('X')); }
                        catch (Exception ex) { ExitRejected("the exit was not sent (" + ex.GetType().Name + ")"); }
                        return;
                    }
                    if (now - stepAt >= FillRules.StopAckMs)
                    {
                        RestoreStop(posQty);
                        EndExit(false, "CHANGE_REJECTED", "the stop resize was not confirmed in 3 s; it was set back", 0, 0);
                    }
                    return;
                }
                if (step == ExitStep.Exiting && now - stepAt >= FillRules.EntryFillMs)
                {
                    if (!Terminal(exitOrder)) { try { Kill(acct, exitOrder); } catch (Exception) { } }
                    ExitRejected("the exit did not fill in 5 s");
                }
            }

            private void EndExit(bool filled, string reason, string why, int qty, double avg)
            {
                if (endedAt >= 0) return;
                endedAt = clock.ElapsedMilliseconds;
                if (step == ExitStep.Exiting) step = ExitStep.None;
                if (filled)
                {
                    var result = new PlanResult
                    {
                        EntryOrderId = exitOrder != null ? exitOrder.OrderId : null, StopOrderId = parentStop != null ? parentStop.OrderId : null,
                        FilledQty = qty, AvgFillPrice = avg, StopPrice = parentStop != null ? parentStop.StopPrice : 0, TriggerBarTime = barTime,
                    };
                    plans.EngineFilled(planId, result, "Plan " + planId + " (" + name + ") scaled out " + qty + " @ " + Round(avg) + "; the stop now covers "
                        + (parentStop != null ? parentStop.Quantity.ToString() : "?") + (reason != null ? " (" + reason + ")" : "") + ".", entryFilledAt);
                }
                else plans.EngineFailed(planId, reason, "Plan " + planId + " (" + name + ") failed: " + reason + (why != null ? " — " + why : "") + ".", entryFilledAt);
            }

            // ---- shared ----

            private void Tick()
            {
                lock (gate)
                {
                    try
                    {
                        long now = clock.ElapsedMilliseconds;
                        if (endedAt >= 0)
                        {
                            if (now - endedAt >= KeepAfterDoneMs) { timer.Dispose(); foreach (var t in delayed) t.Dispose(); Forget(planId, this); }
                            return;
                        }
                        if (isExit) ExitTick(now);
                        else if (rules != null)
                        {
                            var last = LastPrice();
                            if (last.HasValue) rules.LastPrice(last.Value);
                            Apply(rules.Timer(now));
                        }
                    }
                    catch (Exception ex) { Crash("tick", ex); }
                }
            }

            /// <summary>Something unexpected: fail closed (the fill rules flatten what filled) and say so loudly.</summary>
            private void Crash(string where, Exception ex)
            {
                var text = "Plan " + planId + ": order handling error in " + where + " (" + ex.GetType().Name + ": " + ex.Message + ").";
                BridgeLog.Error(text);
                ActivityLog.Add("ERROR", text + " Check your position.");
                if (endedAt >= 0) return;
                if (!isExit && rules != null)
                {
                    // Fail closed: cancel the entry remainder, close every filled contract, end failed (then the own stop
                    // is cancelled in EndEntry).
                    try { Apply(rules.Abort(PlanState.Interrupted)); }
                    catch (Exception again) { OrderLeft("position", again); }
                }
                else if (isExit)
                {
                    RestoreStop(posQty - exitFilled);
                    EndExit(false, "INTERRUPTED", "order handling error", 0, 0);
                }
            }

            private void OrderLeft(string what, Exception ex)
            {
                var text = "Plan " + planId + ": its " + what + " could NOT be cleaned up (" + ex.GetType().Name + "). Check " + acct.Name + " now.";
                BridgeLog.Error(text);
                ActivityLog.Add("ERROR", text);
            }

            private double? LastPrice()
            {
                try
                {
                    var md = inst.MarketData;
                    var last = md != null ? md.Last : null;
                    if (last != null && last.Time != default(DateTime)) return inst.MasterInstrument.RoundToTickSize(last.Price);
                }
                catch (Exception) { }
                return null;
            }

            private int PositionQty()
            {
                foreach (var p in AccountsHandler.CopyPositions(acct))
                    if (p.Instrument != null && p.Instrument.FullName == inst.FullName && p.Quantity != 0) return p.Quantity;
                return 0;
            }

            private Cbi.Order FindWorking(string orderName)
            {
                return AccountsHandler.CopyOrders(acct).FirstOrDefault(o => o.Name == orderName && o.Instrument != null
                    && o.Instrument.FullName == inst.FullName && !Terminal(o));
            }

            private static string Round(double v) { return v.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture); }
        }
    }
}
