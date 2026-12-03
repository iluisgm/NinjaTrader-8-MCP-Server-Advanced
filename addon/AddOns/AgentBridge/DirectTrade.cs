using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using AgentBridge.Core.Json;
using AgentBridge.Core.Trade;
using AgentBridge.Core.Wire;
using Cbi = global::NinjaTrader.Cbi;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    /// <summary>
    /// One execution call while it is worked on (D-064): who it is for, the answer so far, and how to publish a new state (the ledger row and
    /// the action.changed event) while the call is still running, so a repeat of the request or <c>get_action_result</c> sees it.
    /// </summary>
    internal sealed class ActionRun
    {
        private readonly Action<ActionResult> publish;
        private readonly object gate = new object();
        private ActionResult latest;

        public readonly string RequestId, ActionId, Action, Account;
        public string Instrument;

        public ActionRun(string requestId, string actionId, string action, string account, string instrument, Action<ActionResult> publish)
        {
            RequestId = requestId; ActionId = actionId; Action = action; Account = account; Instrument = instrument; this.publish = publish;
        }

        /// <summary>A fresh result for this call: its ids, the account and instrument, state requested, nothing sent yet.</summary>
        public ActionResult New()
        {
            return new ActionResult { RequestId = RequestId, ActionId = ActionId, Action = Action, Account = Account, Instrument = Instrument, ObservedAt = DateTimeOffset.UtcNow };
        }

        /// <summary>Publishes a state that is not the end (accepted, pending): the ledger and the event stream follow it.</summary>
        public void Progress(ActionResult r)
        {
            r.ObservedAt = DateTimeOffset.UtcNow;
            lock (gate) latest = r;
            publish(r);
        }

        public ActionResult Latest { get { lock (gate) return latest != null ? latest.Clone() : null; } }
    }

    /// <summary>
    /// The direct operations of the trader's explicit words (D-062, spec §2.4): add, trim, close, close out the account, cancel one order,
    /// move or place a stop. The sequencing with its rollback; every NinjaTrader order call is in <see cref="OrderGateway"/>, this file
    /// only calls it, so the order grep stays clean. Each method returns the ActionResult of what was observed: a submitted order is not a
    /// fill (accepted and pending are not completed), a rejection says so with nothing hidden, and a step that could leave the position
    /// unprotected says UNPROTECTED. Runs off the HTTP thread, one action at a time; **unchecked until NinjaTrader compiles and drills it**.
    /// Nothing here depends on the account's kind, or on who or what placed a stop (D-063, D-069).
    /// </summary>
    internal static class DirectTrade
    {
        private static JsonValue PosJson(PositionRow p)
        {
            return p == null ? JsonValue.Null() : J.Obj().Add("side", J.S(p.Side)).Add("qty", J.I(p.Qty)).Add("avgPrice", J.N(p.AvgPrice));
        }

        private static ActionStop StopOf(Cbi.Account a, string orderId)
        {
            var o = orderId != null ? OrderGateway.FindOrder(a, orderId) : null;
            if (o == null) return null;
            return new ActionStop { OrderId = o.OrderId, Price = o.StopPrice, Qty = o.Quantity, State = o.OrderState.ToString() };
        }

        private static List<string> IdsNamed(Cbi.Account a, string name)
        {
            return AccountsHandler.CopyOrders(a).Where(o => o.Name == name).Select(o => o.OrderId).ToList();
        }

        private static ActionReason Reason(string code, string message) { return new ActionReason(code, message); }

        // ================================================================== scale_in_position

        /// <summary>
        /// Add at market, then (after the fill, partial counts: D-056 rule 2) grow the one working stop to the whole position at its own price.
        /// If the stop cannot grow, the added contracts are closed at market and the call is rejected (ADD_CLOSED_STOP_NOT_GROWN).
        /// </summary>
        public static ActionResult ScaleIn(ActionRun run, Cbi.Account acct, Cbi.Instrument inst, ScaleInRequest r, PositionRow pos, OrderRow stop)
        {
            bool isLong = pos.Side == "long";
            var res = run.New();
            res.Sent = SentState.Yes;
            res.Before = J.Obj().Add("position", PosJson(pos)).Add("stopPrice", J.N(stop.StopPrice));
            string name = "AB:" + run.ActionId + ":E";
            int filled; double avg; string why;
            OrderGateway.ManageAdd(acct, inst, isLong, r.Qty, name, out filled, out avg, out why);
            res.OrderIds.AddRange(IdsNamed(acct, name));
            res.Fill = new ActionFill { RequestedQty = r.Qty, FilledQty = filled, AvgPrice = filled > 0 ? avg : (double?)null };
            if (filled == 0)
            {
                res.State = ActionState.Rejected;
                res.Reason = Reason("ENTRY_REJECTED", "The add was not filled (" + why + "). Nothing changed.");
                res.After = J.Obj().Add("position", PosJson(TradeView.PositionOf(acct, inst.FullName)));
                return res;
            }
            int whole = pos.Qty + filled;
            string whyStop;
            if (!OrderGateway.ManageResizeStop(acct, stop.OrderId, whole, out whyStop))
            {
                int ef; double ea; string ew;
                string xname = "AB:" + run.ActionId + ":X";
                bool closed = OrderGateway.ManageExit(acct, inst, isLong, filled, xname, out ef, out ea, out ew);
                res.OrderIds.AddRange(IdsNamed(acct, xname));
                res.State = ActionState.Rejected;
                if (closed)
                {
                    res.Reason = Reason("STOP_NOT_GROWN", "The stop could not grow to the whole position (" + whyStop + "), so the added contracts were closed.");
                    res.Warnings.Add(TradeWarning.AddClosedStopNotGrown);
                }
                else
                {
                    res.Reason = Reason("STOP_NOT_GROWN", "The stop could not grow to the whole position (" + whyStop + ") and closing the added contracts did not complete (" + ew + "). CHECK THE POSITION NOW.");
                    res.Warnings.Add(TradeWarning.Unprotected);
                }
                res.After = J.Obj().Add("position", PosJson(TradeView.PositionOf(acct, inst.FullName)));
                return res;
            }
            res.State = ActionState.Completed;
            res.OrderIds.Add(stop.OrderId);
            res.Stop = StopOf(acct, stop.OrderId);
            res.After = J.Obj().Add("position", PosJson(TradeView.PositionOf(acct, inst.FullName)));
            return res;
        }

        // ================================================================== scale_out_position and close_position (part)

        /// <summary>
        /// PLANS.md §9.4 order: resize the stop to what remains first (an oversized stop could reverse the position), then exit at market, and put
        /// the stop back if the exit fails. A partial exit fill counts: completed with the fill marked partial, the stop covering what is still open.
        /// </summary>
        public static ActionResult PartialExit(ActionRun run, Cbi.Account acct, Cbi.Instrument inst, PositionRow pos, OrderRow stop, int qty)
        {
            bool isLong = pos.Side == "long";
            var res = run.New();
            res.Sent = SentState.Yes;
            var before = J.Obj().Add("position", PosJson(pos));
            if (stop != null) before.Add("stopPrice", J.N(stop.StopPrice)).Add("stopQty", J.I(stop.Qty - stop.Filled));
            res.Before = before;
            int remaining = pos.Qty - qty;
            string why;
            if (stop != null && !OrderGateway.ManageResizeStop(acct, stop.OrderId, remaining, out why))
            {
                res.State = ActionState.Rejected;
                res.Reason = Reason("CHANGE_REJECTED", "The stop change was not confirmed (" + why + "), so nothing was exited.");
                res.OrderIds.Add(stop.OrderId);
                res.After = J.Obj().Add("position", PosJson(TradeView.PositionOf(acct, inst.FullName)));
                return res;
            }
            string xname = "AB:" + run.ActionId + ":X";
            int filled; double avg;
            bool ok = OrderGateway.ManageExit(acct, inst, isLong, qty, xname, out filled, out avg, out why);
            res.OrderIds.AddRange(IdsNamed(acct, xname));
            if (stop != null) res.OrderIds.Add(stop.OrderId);
            res.Fill = new ActionFill { RequestedQty = qty, FilledQty = filled, AvgPrice = filled > 0 ? avg : (double?)null };
            if (!ok)
            {
                int open = pos.Qty - filled;
                bool restored = true;
                string whyRestore = null;
                if (stop != null && open >= 1) restored = OrderGateway.ManageResizeStop(acct, stop.OrderId, open, out whyRestore);
                if (filled == 0)
                {
                    res.State = ActionState.Rejected;
                    res.Reason = Reason("EXIT_REJECTED", "The exit did not fill (" + why + ")." + (stop != null ? (restored ? " The stop was put back to the whole position." : " The stop could NOT be put back (" + whyRestore + "): CHECK THE STOP NOW.") : ""));
                }
                else
                {
                    res.State = ActionState.Completed;   // part of it exited; the rest of the order was cancelled
                    res.Warnings.Add("PARTIAL_FILL");
                    if (!restored) res.Warnings.Add(TradeWarning.Unprotected);
                }
                if (!restored && filled == 0) res.Warnings.Add(TradeWarning.Unprotected);
            }
            else res.State = ActionState.Completed;
            res.Stop = stop != null ? StopOf(acct, stop.OrderId) : null;
            res.After = J.Obj().Add("position", PosJson(TradeView.PositionOf(acct, inst.FullName)));
            return res;
        }

        // ================================================================== close_position (all) and flatten_account

        private static void ClosedBy(ActionResult res, IList<OrderGateway.CloseOutReport> reports, IList<string> instruments)
        {
            var rejected = reports.Where(x => x.Rejected).ToList();
            var open = reports.Where(x => x.StillOpen).ToList();
            if (rejected.Count > 0)
            {
                res.State = ActionState.Rejected;
                bool unprotected = rejected.Any(x => x.HadProtectiveStop && x.RestoredStopIds.Count == 0);
                bool restored = rejected.Any(x => x.RestoredStopIds.Count > 0);
                res.Reason = Reason("EXIT_REJECTED", "NinjaTrader rejected the close (" + rejected[0].Why + "). The working orders had already been cancelled."
                    + (restored ? " The protective stop was put back." : "")
                    + (unprotected ? " The position may have no stop now: CHECK IT AND PLACE ONE." : ""));
                if (restored) res.Warnings.Add(TradeWarning.StopRestored);
                if (unprotected) res.Warnings.Add(TradeWarning.Unprotected);
            }
            else if (open.Count > 0)
            {
                res.State = ActionState.Pending;   // the close may still fill: nothing was put back
            }
            else res.State = ActionState.Completed;
        }

        /// <summary>
        /// close_position with no quantity (A-18): cancel every working order of the instrument, whoever placed it, close the position at market
        /// (NinjaTrader's own close); if the close is rejected after the stop was cancelled, put the stop back. Never reverses.
        /// </summary>
        public static ActionResult CloseAll(ActionRun run, Cbi.Account acct, Cbi.Instrument inst, PositionRow pos)
        {
            var res = run.New();
            res.Sent = SentState.Yes;
            res.Before = J.Obj().Add("position", PosJson(pos));
            var rep = OrderGateway.CloseOut(acct, inst, "AB:" + run.ActionId + ":S", 5000);
            ClosedBy(res, new[] { rep }, new[] { inst.FullName });
            res.Fill = new ActionFill { RequestedQty = pos.Qty, FilledQty = pos.Qty - rep.PositionAfter, AvgPrice = null };
            res.OrderIds.AddRange(rep.RestoredStopIds);
            res.After = J.Obj().Add("position", PosJson(TradeView.PositionOf(acct, inst.FullName))).Add("cancelledOrders", J.Strs(rep.CancelledOrderIds));
            if (res.State == ActionState.Pending)
            {
                run.Progress(res.Clone());
                // keep watching a little longer: the close may still fill
                if (WaitFlat(acct, inst, 8000))
                {
                    res.State = ActionState.Completed;
                    res.Fill.FilledQty = pos.Qty;
                    res.After = J.Obj().Add("position", JsonValue.Null()).Add("cancelledOrders", J.Strs(rep.CancelledOrderIds));
                }
            }
            return res;
        }

        private static bool WaitFlat(Cbi.Account acct, Cbi.Instrument inst, int ms)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ms)
            {
                bool l;
                if (OrderGateway.PositionQty(acct, inst, out l) == 0) return true;
                Thread.Sleep(100);
            }
            return false;
        }

        /// <summary>
        /// flatten_account (A-18): armed and held plans of the account are disarmed first (DISARMED_BY_FLATTEN), then every named instrument (or
        /// every instrument with a position or a working order) is closed out as above. Allowed on an account whose daily loss is blocked.
        /// </summary>
        public static ActionResult CloseOutAccount(ActionRun run, Cbi.Account acct, IList<string> instruments, PlansHandler plans)
        {
            var res = run.New();
            res.Sent = SentState.Yes;
            var positions = TradeView.Positions(acct);
            res.Before = J.Obj().Add("positions", J.Arr(instruments.Select(i =>
            {
                var p = positions.FirstOrDefault(x => x.Instrument == i);
                return J.Obj().Add("instrument", J.S(i)).Add("side", J.S(p != null ? p.Side : null)).Add("qty", J.I(p != null ? p.Qty : 0));
            })));
            IList<string> disarmed = plans != null ? plans.DisarmAccountForCloseOut(acct.Name) : new List<string>();
            var reports = new List<OrderGateway.CloseOutReport>();
            var sw = Stopwatch.StartNew();
            foreach (var name in instruments)
            {
                var inst = PlanContextAdapter.FindInstrument(name);
                if (inst == null) continue;
                reports.Add(OrderGateway.CloseOut(acct, inst, "AB:" + run.ActionId + ":S", (int)Math.Max(2000, 7000 - sw.ElapsedMilliseconds)));
            }
            ClosedBy(res, reports, instruments);
            var cancelled = reports.SelectMany(x => x.CancelledOrderIds).ToList();
            int before = reports.Sum(x => x.PositionBefore), after = reports.Sum(x => x.PositionAfter);
            res.Fill = before > 0 ? new ActionFill { RequestedQty = before, FilledQty = before - after } : null;
            Func<JsonValue> now = () => J.Obj().Add("positions", J.Arr(instruments.Select(i =>
            {
                var p = TradeView.PositionOf(acct, i);
                return J.Obj().Add("instrument", J.S(i)).Add("qty", J.I(p != null ? p.Qty : 0));
            }))).Add("cancelledOrders", J.Strs(cancelled)).Add("plansDisarmed", J.Strs(disarmed));
            res.After = now();
            res.OrderIds.AddRange(reports.SelectMany(x => x.RestoredStopIds));
            if (res.State == ActionState.Pending)
            {
                run.Progress(res.Clone());
                bool flat = true;
                foreach (var name in instruments)
                {
                    var inst = PlanContextAdapter.FindInstrument(name);
                    if (inst != null && !WaitFlat(acct, inst, 8000)) { flat = false; break; }
                }
                if (flat) { res.State = ActionState.Completed; if (res.Fill != null) res.Fill.FilledQty = res.Fill.RequestedQty; res.After = now(); }
            }
            return res;
        }

        // ================================================================== cancel_order

        /// <summary>Cancel one working order and wait up to 3 s for NinjaTrader to confirm. <paramref name="unprotected"/>: it was the last protective stop of an open position.</summary>
        public static ActionResult CancelOrder(ActionRun run, Cbi.Account acct, OrderRow row, bool unprotected)
        {
            var res = run.New();
            res.Sent = SentState.Yes;
            res.OrderIds.Add(row.OrderId);
            res.Before = J.Obj().Add("order", J.Obj().Add("orderId", J.S(row.OrderId)).Add("name", J.S(row.Name)).Add("state", J.S(row.State)));
            Cbi.Order live;
            string why;
            var outcome = OrderGateway.CancelOne(acct, row.OrderId, out live, out why);
            Func<JsonValue> after = () => J.Obj().Add("order", J.Obj().Add("orderId", J.S(row.OrderId)).Add("state", J.S(live != null ? live.OrderState.ToString() : null)));
            res.After = after();
            if (outcome == "cancelled")
            {
                res.State = ActionState.Completed;
                if (unprotected) res.Warnings.Add(TradeWarning.Unprotected);
            }
            else if (outcome == "pending")
            {
                res.State = ActionState.Pending;
                if (unprotected) res.Warnings.Add(TradeWarning.Unprotected);
            }
            else
            {
                res.State = ActionState.Rejected;
                res.Reason = Reason("CANCEL_REJECTED", "The cancel did not go through (" + why + "). The order is still there.");
            }
            return res;
        }

        // ================================================================== move_stop

        /// <summary>
        /// Move the one working protective stop (or the one named by orderId) to the analysed price keeping its quantity, or, with no stop and
        /// createIfMissing, place one StopMarket for the whole position. The loosen refusal, the side and the distance were checked before.
        /// </summary>
        public static ActionResult MoveStop(ActionRun run, Cbi.Account acct, Cbi.Instrument inst, PositionRow pos, DirectChecks.MoveStopAnalysis a)
        {
            bool isLong = pos.Side == "long";
            var res = run.New();
            string why;
            if (a.Direction == "created")
            {
                res.Sent = SentState.Yes;
                res.Before = J.Obj().Add("stopPrice", JsonValue.Null());
                string id = OrderGateway.ManagePlaceStop(acct, inst, isLong, pos.Qty, a.NewPrice, "AB:" + run.ActionId + ":S", out why);
                if (id == null)
                {
                    res.State = ActionState.Rejected;
                    res.Reason = Reason("STOP_REJECTED", "NinjaTrader rejected the stop (" + why + "). The position still has none.");
                    res.After = J.Obj().Add("stopPrice", JsonValue.Null());
                    return res;
                }
                res.State = ActionState.Completed;
                res.OrderIds.Add(id);
                res.Stop = StopOf(acct, id);
                res.After = J.Obj().Add("stopPrice", J.N(a.NewPrice)).Add("direction", J.S("created"));
                return res;
            }
            var old = a.Stop.StopPrice.Value;
            res.Before = J.Obj().Add("stopPrice", J.N(old));
            res.OrderIds.Add(a.Stop.OrderId);
            if (a.Direction == "same")
            {
                res.State = ActionState.Completed;   // it is where he asked: nothing to send
                res.Stop = StopOf(acct, a.Stop.OrderId);
                res.After = J.Obj().Add("stopPrice", J.N(old)).Add("direction", J.S("same"));
                return res;
            }
            res.Sent = SentState.Yes;
            if (!OrderGateway.ManageMoveStops(acct, new[] { a.Stop.OrderId }, a.NewPrice, a.Tick, out why))
            {
                res.State = ActionState.Rejected;
                res.Reason = Reason("CHANGE_REJECTED", "The change was not confirmed (" + why + "). Read get_orders: the stop may be where it was.");
                res.Stop = StopOf(acct, a.Stop.OrderId);
                res.After = J.Obj().Add("stopPrice", J.N(res.Stop != null ? res.Stop.Price : old));
                return res;
            }
            res.State = ActionState.Completed;
            if (a.Direction == "loosen") res.Warnings.Add(TradeWarning.StopLoosened);
            res.Stop = StopOf(acct, a.Stop.OrderId);
            res.After = J.Obj().Add("stopPrice", J.N(res.Stop != null ? res.Stop.Price : a.NewPrice)).Add("direction", J.S(a.Direction));
            return res;
        }
    }
}
