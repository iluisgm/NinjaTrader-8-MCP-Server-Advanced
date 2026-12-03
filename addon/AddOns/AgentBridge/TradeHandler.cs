using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using AgentBridge.Core.Plans;
using AgentBridge.Core.Trade;
using AgentBridge.Core.Wire;
using Cbi = global::NinjaTrader.Cbi;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    /// <summary>
    /// The trade routes (API.md §5.11, spec §2, D-062 to D-069): arm, reject, enter, scale in, scale out, close, close out the account, cancel
    /// one order, move a stop, and the ledger read. They place, change or cancel an order or arm a plan <b>only when the trader's explicit
    /// words name the action</b> (the MCP tool carries them; the rule is in CLAUDE.md Rule 3), on every account. This file calls no order
    /// method: entries and arms go through the plan engine, the direct operations through <see cref="DirectTrade"/> and
    /// <see cref="OrderGateway"/>, and every decision is core C# (<see cref="TradeGate"/>, <see cref="DirectChecks"/>, <see cref="EntryPreflight"/>).
    /// <para>One call, in this order: the Agent switch (the router, 423) · the ledger (<see cref="RequestLedger"/>: a repeat answers with the
    /// first result) · the arguments · the gate · the state checks and, for an entry, the pre-flight (all of these refuse before anything is
    /// stored or sent, with an error envelope; the ledger row stays unpinned, so the same requestId can be corrected and sent again, A-15) · the
    /// row is pinned (sent: maybe) · the work runs on its own thread and the call answers when it is done or when its wait budget is up, with
    /// the state reached (later transitions are in <c>get_action_result</c> and <c>action.changed</c>). Unchecked until NinjaTrader compiles it.</para>
    /// </summary>
    internal sealed class TradeHandler
    {
        private const int ArmMs = 2000, EnterMs = 8000, ScaleMs = 8000, CloseMs = 6000, CloseOutMs = 8000, CancelMs = 3000, MoveMs = 3000;
        private const int PlanWatchMs = 15000;
        private static readonly Regex PlanStopName = new Regex(@"^AB:(p_\d+):S$", RegexOptions.CultureInvariant);

        private readonly BridgeHost host;
        private readonly PlansHandler plans;
        private readonly RequestLedger ledger;
        private volatile bool stopped;

        /// <param name="plans">Null when the plan engine failed to start: arm, reject and enter then answer 501 with the reason; the direct operations still work.</param>
        public TradeHandler(BridgeHost host, PlansHandler plans, RequestLedger ledger)
        {
            this.host = host;
            this.plans = plans;
            this.ledger = ledger;
        }

        public void Stop() { stopped = true; }

        /// <summary>The plan handler, or 501 UNSUPPORTED with the reason when it failed to start (as the plan routes do).</summary>
        private PlansHandler NeedPlans()
        {
            if (plans == null)
                throw new BridgeException(ErrorCode.Unsupported, "Plans failed to start in this bridge (see the bridge log in NinjaTrader's Agent Bridge folder), so a plan cannot be armed or an entry sent. The direct order tools and everything else work.");
            return plans;
        }

        // ================================================================== the common path

        private sealed class Prep
        {
            public string Account, Instrument;
            public GateInput Gate;
            /// <summary>State refusals after the gate and, for an entry, the pre-flight and the arm: everything that can still say no without sending.</summary>
            public Action Check;
            /// <summary>The work. Runs once the row is pinned; returns the final answer (or the state reached).</summary>
            public Func<ActionRun, ActionResult> Go;
        }

        private JsonValue Execute(HttpRequest req, string action, int budgetMs, Func<HttpRequest, JsonValue, Prep> prepare)
        {
            var arrived = System.Diagnostics.Stopwatch.StartNew();   // the MCP client's timeout is the budget plus 4 s from the start of the call: the wait counts from here
            var body = Body(req);
            var rid = TradeRequests.RequestIdOf(body);
            LedgerRow row = null;
            if (rid != null)
            {
                var begun = ledger.Begin(rid, action, RequestLedger.BodyHash(body));   // REQUEST_ID_REUSED for another body or tool
                if (begun.Kind == LedgerKind.Replay)
                {
                    var stored = begun.Row.Result.Clone();
                    stored.Replayed = true;
                    return stored.ToJson(BridgeHost.DisplayTimeZone);
                }
                row = begun.Row;
            }
            Prep prep = null;
            try
            {
                prep = prepare(req, body);   // the arguments (INVALID_ARGUMENT) and what the gate and the checks read
                var code = TradeGate.Decide(prep.Gate);
                if (code != TradeGate.Allow) throw TradeGate.Refuse(code, prep.Gate, prep.Account, prep.Instrument);
                if (prep.Check != null) prep.Check();
                if (row == null) throw BridgeException.InvalidField("requestId", "requestId is required: send one new requestId per instruction (8 to 64 characters: letters, digits and . _ : -)." + TradeRequests.NothingSent);
            }
            catch (Exception ex) when (ex is BridgeException || ex is JsonFieldException)
            {
                if (row != null) RecordRefusal(row, action, body, prep, ex);
                throw;
            }
            catch (Exception)
            {
                if (rid != null) ledger.Release(rid);
                throw;
            }
            return Run(row, action, prep, Math.Max(250, budgetMs - (int)arrived.ElapsedMilliseconds));
        }

        /// <summary>A refusal before anything was sent: written to the ledger as rejected with sent no, which is not pinned (A-15).</summary>
        private void RecordRefusal(LedgerRow row, string action, JsonValue body, Prep prep, Exception ex)
        {
            string code = ex is BridgeException ? ((BridgeException)ex).Error.Code : "INVALID_ARGUMENT";
            var r = new ActionResult
            {
                RequestId = row.RequestId, ActionId = row.ActionId, Action = action, State = ActionState.Rejected, Sent = SentState.No,
                Account = prep != null ? prep.Account : Text(body, "account") ?? "", Instrument = prep != null ? prep.Instrument : Text(body, "instrument"),
                Reason = new ActionReason(code, ex.Message), ObservedAt = DateTimeOffset.UtcNow,
            };
            ledger.Record(r);
        }

        private JsonValue Run(LedgerRow row, string action, Prep prep, int budgetMs)
        {
            var run = new ActionRun(row.RequestId, row.ActionId, action, prep.Account, prep.Instrument, r => Publish(r));
            // From here something may reach NinjaTrader: pin the row (requested, sent maybe) before the work starts, so a restart in the middle
            // makes it unknown BRIDGE_RESTARTED and a repeat of the request never sends a second time.
            var pinned = run.New();
            pinned.State = ActionState.Requested;
            pinned.Sent = SentState.Maybe;
            Publish(pinned);
            var task = Task.Run(() => Work(run, prep));
            ActionResult answer;
            if (task.Wait(budgetMs)) answer = task.Result;
            else
            {
                answer = run.Latest ?? pinned;
                answer = answer.Clone();
                if (answer.State == ActionState.Requested || answer.State == ActionState.Accepted) answer.State = ActionState.Pending;   // sent, and still waiting past the call's budget
                answer.ObservedAt = DateTimeOffset.UtcNow;
            }
            return answer.ToJson(BridgeHost.DisplayTimeZone);
        }

        /// <summary>The work on its own thread; the final state goes to the ledger and the event stream, also after the caller's wait budget.</summary>
        private ActionResult Work(ActionRun run, Prep prep)
        {
            ActionResult final;
            try { final = prep.Go(run); }
            catch (Exception ex)
            {
                BridgeLog.Error("trade " + run.Action + " " + run.ActionId + ": " + ex.GetType().Name + ": " + ex.Message);
                ActivityLog.Add("ERROR", run.Action + " " + run.ActionId + " ended with an unexpected error (" + ex.GetType().Name + "). Check your position and orders.");
                final = run.New();
                final.State = ActionState.Unknown;
                final.Sent = SentState.Maybe;
                final.Reason = new ActionReason("INTERNAL", "The bridge hit an error while carrying this out. Read positions and orders, then say what you found. Do not send it again with a new id.");
            }
            final.ObservedAt = DateTimeOffset.UtcNow;
            var stored = Publish(final);
            ActivityLog.Add("AGENT", run.Action + " " + run.ActionId + " on " + run.Account + (run.Instrument != null ? " " + run.Instrument : "") + ": " + (stored ?? final).State
                + ((stored ?? final).Reason != null ? " (" + (stored ?? final).Reason.Code + ")" : "") + ".");
            return stored ?? final;
        }

        /// <summary>The ledger row and the action.changed event follow a result. After Stop (an F5) nothing is written.</summary>
        private ActionResult Publish(ActionResult r)
        {
            if (stopped) return r;
            var stored = ledger.Record(r);
            EventSources.ActionChanged(stored ?? r);
            return stored ?? r;
        }

        private static JsonValue Body(HttpRequest req)
        {
            if (string.IsNullOrEmpty(req.Body)) throw BridgeException.InvalidField("body", "A JSON body is required." + TradeRequests.NothingSent);
            try { return BridgeJson.Parse(req.Body); }
            catch (JsonParseException) { throw BridgeException.InvalidField("body", "The body is not valid JSON." + TradeRequests.NothingSent); }
        }

        private static string Text(JsonValue body, string key)
        {
            JsonValue v;
            return body != null && body.Kind == JsonKind.Object && body.TryGet(key, out v) && v.Kind == JsonKind.String ? v.StringValue : null;
        }

        // ================================================================== what the gate reads

        private GateInput BaseGate(string action, string account, Cbi.Account acct)
        {
            var sw = host.Switches;
            return new GateInput
            {
                Op = action, AgentOn = sw.AgentOn, AccountKnown = acct != null,
                AccountConnected = acct != null && acct.ConnectionStatus == Cbi.ConnectionStatus.Connected,
                OrdersSwitch = sw.OrdersSim ? "sim" : "dry", PlansSwitch = sw.PlansOn,
                DailyLossGuard = host.Risk != null && host.Risk.GuardOn(account), DailyLossBlocked = DailyLossWatch.IsBlocked(account),
                Ceiling = host.Config.HasCeiling ? host.Config.MaxQtyCeiling : (int?)null,
            };
        }

        private static Cbi.Instrument NeedInstrument(string name)
        {
            var i = PlanContextAdapter.FindInstrument(name);
            if (i == null)
                throw new BridgeException(ErrorCode.InstrumentNotFound, "No instrument " + name + "." + TradeRequests.NothingSent, J.Obj().Add("instrument", J.S(name)));
            return i;
        }

        private void ManagerOf(GateInput g, string account, string instrument)
        {
            var mp = plans != null ? plans.ArmedManagePlanOn(account, instrument) : null;
            g.ArmedManagePlan = mp != null;
            g.ManagerPlanId = mp != null ? mp.PlanId : null;
            // A plan of the bridge that is triggered here owns its entry and its stop until it ends: a direct operation that cancels or resizes them
            // would make the plan close what it filled a second time (a reversed position). Refused until it has ended.
            var tp = plans != null ? plans.TriggeredPlanOn(account, instrument) : null;
            g.PlanTriggered = tp != null;
            if (tp != null) g.ManagerPlanId = tp.PlanId;
        }

        /// <summary>The 409 for an arm check that failed: a code of its own where the table has one, else ARM_REFUSED with the check in details.code.</summary>
        private static BridgeException ArmRefusal(ArmResult r)
        {
            var known = new[] { "PLANS_OFF", "REVISION_MISMATCH", "PLAN_NOT_EDITABLE", "DAILY_LOSS_LIMIT", "MANAGER_BUSY" };
            var ec = Array.IndexOf(known, r.Code) >= 0 ? ErrorCode.ByCode(r.Code) : null;
            return new BridgeException(ec ?? ErrorCode.ArmRefused, r.Message + " Nothing was armed or sent.", J.Obj().Add("code", J.S(r.Code)));
        }

        // ================================================================== arm_plan, reject_draft

        public JsonValue Arm(HttpRequest req) { return Execute(req, TradeAction.ArmPlan, ArmMs, PrepareArm); }

        private Prep PrepareArm(HttpRequest req, JsonValue body)
        {
            var r = TradeRequests.ParseArm(body, req.PathParams["planId"]);
            var acct = PlanContextAdapter.FindAccount(r.Account);
            var hub = NeedPlans();
            var plan = hub.Lookup(r.PlanId);
            if (plan == null)
                throw new BridgeException(ErrorCode.PlanNotFound, "No plan '" + r.PlanId + "'. Call list_plans." + TradeRequests.NothingSent, J.Obj().Add("planId", J.S(r.PlanId)));
            var g = BaseGate(TradeAction.ArmPlan, r.Account, acct);
            g.Qty = EnterNow.ExplicitMaxQty(plan.Draft);          // A-16: above the ceiling the plan is refused, never cut
            g.AccountMismatch = plan.Draft.Account != r.Account;
            Action start = null;
            return new Prep
            {
                Account = r.Account, Instrument = plan.Draft.Instrument, Gate = g,
                Check = () =>
                {
                    // A-15: an enter-now draft that would fail a trigger-time check is refused here, with the draft left as a draft.
                    if (plan.State == PlanState.Draft && TriggerChecks.IsNow(plan) && host.Switches.OrdersSim)
                    {
                        var pre = hub.Preflight(plan.Draft);
                        if (!pre.Ok) throw EntryPreflight.Refusal(pre);
                    }
                    var armed = plan.State == PlanState.Held ? hub.ContinueByAgent(r.PlanId, r.Revision, r.Hash, out start) : hub.ArmByAgent(r.PlanId, r.Revision, r.Hash, out start);
                    if (!armed.Ok) throw ArmRefusal(armed);
                },
                Go = run =>
                {
                    if (start != null) start();
                    if (TriggerChecks.IsNow(plan) && plan.State == PlanState.Draft) return WatchPlan(run, r.PlanId, null, PlanWatchMs);
                    var res = run.New();
                    res.Sent = SentState.Yes;
                    res.PlanId = r.PlanId;
                    res.State = ActionState.Completed;
                    var now = hub.Lookup(r.PlanId);
                    res.After = J.Obj().Add("planState", J.S(now != null ? now.State : null)).Add("revision", J.I(now != null ? now.Revision : r.Revision));
                    return res;
                },
            };
        }

        /// <summary>POST /v1/plans/{planId}/reject: a draft ends cancelled REJECTED_BY_AGENT. No requestId (state-based), nothing sent.</summary>
        public JsonValue Reject(HttpRequest req)
        {
            if (!string.IsNullOrEmpty(req.Body))
            {
                var b = Body(req);
                if (b.Kind != JsonKind.Object) throw BridgeException.InvalidField("body", "The body must be an empty object.");
                try { b.EnsureOnly(); }
                catch (UnknownFieldException ex) { throw BridgeException.InvalidField(ex.Field, ex.Field + " is not a field of this request: reject_draft takes only the planId in the path."); }
            }
            var p = NeedPlans().RejectByAgent(req.PathParams["planId"]);
            return J.Obj().Add("plan", p.ToJson(BridgeHost.DisplayTimeZone));
        }

        // ================================================================== enter_position

        public JsonValue Enter(HttpRequest req) { return Execute(req, TradeAction.Enter, EnterMs, PrepareEnter); }

        private Prep PrepareEnter(HttpRequest req, JsonValue body)
        {
            var r = TradeRequests.ParseEnter(body);
            var hub = NeedPlans();
            var acct = PlanContextAdapter.FindAccount(r.Account);
            var g = BaseGate(TradeAction.Enter, r.Account, acct);
            g.Position = acct != null ? TradeView.Now(TradeView.PositionOf(acct, r.Instrument)) : null;
            g.Qty = r.Qty;
            g.RiskSized = r.RiskUsd.HasValue;
            Action start = null;
            string planId = null;
            int? expected = null;
            return new Prep
            {
                Account = r.Account, Instrument = r.Instrument, Gate = g,
                Check = () =>
                {
                    var inst = NeedInstrument(r.Instrument);
                    var problem = new PlanContextAdapter.World(r.HostChartId).HostChartProblem(r.HostChartId, r.Instrument);
                    if (problem != null) throw BridgeException.InvalidField("hostChartId", problem + TradeRequests.NothingSent);
                    var draft = EnterNow.Build(r, TradeView.Facts(inst));
                    var pre = hub.Preflight(draft);   // A-15: the engine's own checks on an unsaved copy; a failing one refuses here, before any plan exists
                    if (!pre.Ok) throw EntryPreflight.Refusal(pre);
                    expected = pre.Decision.Qty;
                    var plan = hub.CreateEnterNow(draft);
                    var armed = hub.ArmByAgent(plan.PlanId, plan.Revision, plan.Hash, out start);
                    if (!armed.Ok)
                    {
                        hub.DropDraft(plan.PlanId);   // a refusal leaves nothing behind
                        throw ArmRefusal(armed);
                    }
                    planId = plan.PlanId;
                },
                Go = run =>
                {
                    run.Instrument = r.Instrument;
                    if (start != null) start();   // the engine judges it now: this is when an order can go out
                    return WatchPlan(run, planId, expected, PlanWatchMs);
                },
            };
        }

        /// <summary>
        /// Follows the plan an enter or an arm of an enter-now plan started until it ends or the watch is over, publishing each new state:
        /// armed or triggered = accepted (nothing is filled yet); filled = completed (a partial fill after F4's 5 s is completed with the fill marked
        /// partial); failed, or a trigger-time cancel = rejected with the plan's own code (F3's flatten adds FLATTENED_BY_STOP_RULE); a dry run =
        /// completed with DRY_RUN_WOULD_ENTER. A watch that runs out ends pending: the plan goes on, <c>get_plan</c> has it.
        /// </summary>
        private ActionResult WatchPlan(ActionRun run, string planId, int? expectedQty, int maxMs)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            string shown = null;
            ActionResult last = null;
            while (true)
            {
                var p = plans.Lookup(planId);
                last = FromPlan(run, p, expectedQty);
                bool terminal = last.Final;
                string sig = last.State + "|" + (p != null ? p.State : "") + "|" + last.OrderIds.Count;
                if (terminal) return last;
                if (sig != shown) { shown = sig; run.Progress(last.Clone()); }
                if (sw.ElapsedMilliseconds >= maxMs)
                {
                    last.State = ActionState.Pending;
                    return last;
                }
                Thread.Sleep(100);
            }
        }

        private ActionResult FromPlan(ActionRun run, Plan p, int? expectedQty)
        {
            var res = run.New();
            PlanOutcome.Describe(res, p, expectedQty);   // core: the state, the fill, the reason, the warnings
            if (p == null) return res;
            var d = p.Draft;
            res.Instrument = d.Instrument;
            var acct = PlanContextAdapter.FindAccount(d.Account);
            if (acct != null)
            {
                foreach (var n in new[] { "AB:" + p.PlanId + ":E", "AB:" + p.PlanId + ":S", "AB:" + p.PlanId + ":X" })
                    foreach (var o in AccountsHandler.CopyOrders(acct).Where(o => o.Name == n)) res.OrderIds.Add(o.OrderId);
            }
            if (p.State == PlanState.Filled && p.Result != null && p.Result.StopOrderId != null) res.Stop = StopInfo(acct, p.Result.StopOrderId);
            if (res.Final && p.State != PlanState.Armed)
            {
                var pos = acct != null ? TradeView.PositionOf(acct, d.Instrument) : null;
                var after = J.Obj().Add("position", pos == null ? JsonValue.Null() : J.Obj().Add("side", J.S(pos.Side)).Add("qty", J.I(pos.Qty)).Add("avgPrice", J.N(pos.AvgPrice)));
                var capped = PlanOutcome.CappedFrom(p);
                if (capped.HasValue) after.Add("cappedFrom", J.I(capped.Value));
                res.After = after;
            }
            return res;
        }

        private static ActionStop StopInfo(Cbi.Account acct, string orderId)
        {
            var o = acct != null ? OrderGateway.FindOrder(acct, orderId) : null;
            return o == null ? null : new ActionStop { OrderId = o.OrderId, Price = o.StopPrice, Qty = o.Quantity, State = o.OrderState.ToString() };
        }

        // ================================================================== the direct operations

        public JsonValue ScaleIn(HttpRequest req) { return Execute(req, TradeAction.ScaleIn, ScaleMs, PrepareScaleIn); }

        private Prep PrepareScaleIn(HttpRequest req, JsonValue body)
        {
            var r = TradeRequests.ParseScaleIn(body);
            var acct = PlanContextAdapter.FindAccount(r.Account);
            var orders = acct != null ? TradeView.Orders(acct) : new List<OrderRow>();
            var pos = acct != null ? TradeView.PositionOf(acct, r.Instrument) : null;
            var g = BaseGate(TradeAction.ScaleIn, r.Account, acct);
            g.Position = TradeView.Now(pos);
            g.ExpectedPosition = r.ExpectedPosition;
            g.Qty = r.Qty;
            ManagerOf(g, r.Account, r.Instrument);
            Cbi.Instrument inst = null;
            OrderRow stop = null;
            return new Prep
            {
                Account = r.Account, Instrument = r.Instrument, Gate = g,
                Check = () =>
                {
                    inst = NeedInstrument(r.Instrument);
                    stop = DirectChecks.ScaleIn(r, pos, DirectChecks.ProtectiveStops(orders, r.Instrument, pos.Side), inst.MasterInstrument.TickSize);
                },
                Go = run => DirectTrade.ScaleIn(run, acct, inst, r, pos, stop),
            };
        }

        public JsonValue ScaleOut(HttpRequest req) { return Execute(req, TradeAction.ScaleOut, ScaleMs, PrepareScaleOut); }

        private Prep PrepareScaleOut(HttpRequest req, JsonValue body)
        {
            var r = TradeRequests.ParseScaleOut(body);
            var acct = PlanContextAdapter.FindAccount(r.Account);
            var orders = acct != null ? TradeView.Orders(acct) : new List<OrderRow>();
            var pos = acct != null ? TradeView.PositionOf(acct, r.Instrument) : null;
            var g = BaseGate(TradeAction.ScaleOut, r.Account, acct);
            g.Position = TradeView.Now(pos);
            g.ExpectedPosition = r.ExpectedPosition;
            ManagerOf(g, r.Account, r.Instrument);
            Cbi.Instrument inst = null;
            OrderRow stop = null;
            return new Prep
            {
                Account = r.Account, Instrument = r.Instrument, Gate = g,
                Check = () =>
                {
                    inst = NeedInstrument(r.Instrument);
                    stop = DirectChecks.ScaleOut(r, pos, DirectChecks.ProtectiveStops(orders, r.Instrument, pos.Side));
                },
                Go = run => DirectTrade.PartialExit(run, acct, inst, pos, stop, r.Qty),
            };
        }

        public JsonValue Close(HttpRequest req) { return Execute(req, TradeAction.Close, CloseMs, PrepareClose); }

        private Prep PrepareClose(HttpRequest req, JsonValue body)
        {
            var r = TradeRequests.ParseClose(body);
            var acct = PlanContextAdapter.FindAccount(r.Account);
            var orders = acct != null ? TradeView.Orders(acct) : new List<OrderRow>();
            var pos = acct != null ? TradeView.PositionOf(acct, r.Instrument) : null;
            var g = BaseGate(TradeAction.Close, r.Account, acct);
            g.Position = TradeView.Now(pos);
            g.ExpectedPosition = r.ExpectedPosition;
            Cbi.Instrument inst = null;
            OrderRow stop = null;
            return new Prep
            {
                Account = r.Account, Instrument = r.Instrument, Gate = g,
                Check = () =>
                {
                    inst = NeedInstrument(r.Instrument);
                    stop = DirectChecks.Close(r, pos, DirectChecks.ProtectiveStops(orders, r.Instrument, pos.Side));
                },
                Go = run =>
                {
                    if (r.Qty.HasValue && r.Qty.Value < pos.Qty) return DirectTrade.PartialExit(run, acct, inst, pos, stop, r.Qty.Value);
                    return DirectTrade.CloseAll(run, acct, inst, pos);
                },
            };
        }

        /// <summary>POST /v1/trade/flatten: everything on the account (or the named instruments): orders cancelled, positions closed, armed and held plans disarmed.</summary>
        public JsonValue AccountCloseOut(HttpRequest req) { return Execute(req, TradeAction.AccountCloseOut, CloseOutMs, PrepareAccountCloseOut); }

        private Prep PrepareAccountCloseOut(HttpRequest req, JsonValue body)
        {
            var r = TradeRequests.ParseCloseOut(body);
            var acct = PlanContextAdapter.FindAccount(r.Account);
            var g = BaseGate(TradeAction.AccountCloseOut, r.Account, acct);
            if (plans != null)
            {
                Plan triggered = null;
                if (r.Instruments == null) triggered = plans.TriggeredPlanOn(r.Account, null);
                else foreach (var i in r.Instruments) { triggered = plans.TriggeredPlanOn(r.Account, i); if (triggered != null) break; }
                g.PlanTriggered = triggered != null;
                g.ManagerPlanId = triggered != null ? triggered.PlanId : null;
            }
            IList<string> instruments = null;
            return new Prep
            {
                Account = r.Account, Instrument = null, Gate = g,
                Check = () =>
                {
                    if (r.Instruments != null) foreach (var i in r.Instruments) NeedInstrument(i);
                    instruments = DirectChecks.CloseOutInstruments(r, TradeView.Positions(acct), TradeView.Orders(acct));
                },
                Go = run => DirectTrade.CloseOutAccount(run, acct, instruments, plans),
            };
        }

        public JsonValue CancelOrder(HttpRequest req) { return Execute(req, TradeAction.CancelOrder, CancelMs, PrepareCancelOrder); }

        private Prep PrepareCancelOrder(HttpRequest req, JsonValue body)
        {
            var r = TradeRequests.ParseCancelOrder(body);
            var acct = PlanContextAdapter.FindAccount(r.Account);
            // the order may belong to another account than the one named: that is ACCOUNT_MISMATCH, not "not found"
            Cbi.Account owner = null;
            OrderRow row = null;
            var all = Cbi.Account.All;
            List<Cbi.Account> accounts;
            lock (all) accounts = all.Where(a => a != null).ToList();
            foreach (var a in accounts)
            {
                var hit = TradeView.Orders(a).FirstOrDefault(o => o.OrderId == r.OrderId);
                if (hit != null) { owner = a; row = hit; break; }
            }
            var g = BaseGate(TradeAction.CancelOrder, r.Account, acct);
            g.AccountMismatch = row != null && row.Account != r.Account;
            bool unprotected = false;
            if (row != null && owner != null && !g.AccountMismatch)
            {
                var pos = TradeView.PositionOf(owner, row.Instrument);
                var stops = pos != null ? DirectChecks.ProtectiveStops(TradeView.Orders(owner), row.Instrument, pos.Side) : new List<OrderRow>();
                bool isStop = stops.Any(s => s.OrderId == row.OrderId);
                unprotected = isStop && stops.Count == 1;
                g.LeavesUnprotected = unprotected;
                // the stop of a plan that is triggered, or any protective stop under an armed management plan, is the bridge's own plan's: MANAGER_BUSY
                var m = PlanStopName.Match(row.Name ?? "");
                var managing = plans != null && row.Instrument != null ? plans.ArmedManagePlanOn(r.Account, row.Instrument) : null;
                g.TargetsManagedStop = (m.Success && plans != null && plans.IsTriggered(m.Groups[1].Value)) || (isStop && managing != null);
                g.ManagerPlanId = m.Success ? m.Groups[1].Value : managing != null ? managing.PlanId : null;
            }
            return new Prep
            {
                Account = r.Account, Instrument = row != null ? row.Instrument : null, Gate = g,
                Check = () => DirectChecks.CheckOrderRemoval(r, row),
                Go = run => DirectTrade.CancelOrder(run, owner ?? acct, row, unprotected),
            };
        }

        public JsonValue MoveStop(HttpRequest req) { return Execute(req, TradeAction.MoveStop, MoveMs, PrepareMoveStop); }

        private Prep PrepareMoveStop(HttpRequest req, JsonValue body)
        {
            var r = TradeRequests.ParseMoveStop(body);
            var acct = PlanContextAdapter.FindAccount(r.Account);
            var orders = acct != null ? TradeView.Orders(acct) : new List<OrderRow>();
            var pos = acct != null ? TradeView.PositionOf(acct, r.Instrument) : null;
            var inst = PlanContextAdapter.FindInstrument(r.Instrument);
            double? last = inst != null ? TradeView.LastPrice(inst) : null;
            DirectChecks.MoveStopAnalysis a = null;
            if (pos != null && inst != null && last.HasValue)
            {
                var stops = DirectChecks.ProtectiveStops(orders, r.Instrument, pos.Side);
                var named = r.OrderId != null ? orders.FirstOrDefault(o => o.OrderId == r.OrderId) : null;
                a = DirectChecks.AnalyseMoveStop(r, pos, stops, named, inst.MasterInstrument.TickSize, last.Value, host.Config.MinStopDistanceTicks);
            }
            var g = BaseGate(TradeAction.MoveStop, r.Account, acct);
            g.Position = TradeView.Now(pos);
            g.ExpectedPosition = r.ExpectedPosition;
            g.Loosens = a != null && a.Loosens;   // moving away from price is risk-increasing (A-19: no daily-loss room maths, only "guard on and blocked")
            ManagerOf(g, r.Account, r.Instrument);
            return new Prep
            {
                Account = r.Account, Instrument = r.Instrument, Gate = g,
                Check = () =>
                {
                    NeedInstrument(r.Instrument);
                    if (a == null)
                        throw new BridgeException(ErrorCode.StalePrice, "There is no last price for " + r.Instrument + " yet, so a stop cannot be checked against the market." + TradeRequests.NothingSent);
                    DirectChecks.VerifyMoveStop(a);
                },
                Go = run => DirectTrade.MoveStop(run, acct, inst, pos, a),
            };
        }

        // ================================================================== the ledger read

        /// <summary>GET /v1/trade/results/{requestId}: the ledger row's result. 404 REQUEST_NOT_FOUND when it never arrived, or is older than 48 hours.</summary>
        public JsonValue Results(HttpRequest req)
        {
            var id = req.PathParams["requestId"];
            if (TradeRequests.RequestIdOf(J.Obj().Add("requestId", J.S(id))) == null)
                throw BridgeException.InvalidField("requestId", "requestId must be a requestId of 8 to 64 characters: letters, digits and . _ : -.");
            var row = ledger.Find(id);
            if (row == null || row.Result == null)
                throw new BridgeException(ErrorCode.RequestNotFound, "No request " + id + " in the ledger. It never reached the bridge, or it is older than 48 hours.", J.Obj().Add("requestId", J.S(id)));
            var r = row.Result.Clone();
            r.Replayed = false;
            return r.ToJson(BridgeHost.DisplayTimeZone);
        }
    }
}
