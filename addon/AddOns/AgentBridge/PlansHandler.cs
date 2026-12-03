using System;
using System.Collections.Generic;
using System.Linq;
using AgentBridge.Core.Config;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using AgentBridge.Core.Plans;
using AgentBridge.Core.Session;
using AgentBridge.Core.Trade;
using AgentBridge.Core.Wire;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    /// <summary>
    /// Plans in the AddOn (API.md §5.8, PLANS.md, T-076): drafts, the adapter list, the static checks with live state
    /// (core <see cref="LiveChecks"/>), <c>check</c> as a dry run against the market now, the agent disarm (D-040), and, since
    /// D-062, the agent's arm, continue and reject on the trader's explicit words (<see cref="ArmByAgent"/> and its siblings, called
    /// only by TradeHandler: the same checks as his click, <c>armedBy</c> "agent"). <b>Nothing here places an order</b>: an armed plan
    /// is carried out by the engine and <see cref="OrderGateway"/>. The Plans switch (D-039) is wired here: off → every armed and
    /// held plan is disarmed; while off the store refuses Arm and Continue.
    /// </summary>
    internal sealed class PlansHandler
    {
        private readonly object saveGate = new object();
        private readonly string dir;
        private readonly BridgeConfig config;
        private readonly ExecutionTracker tracker;
        private readonly PlanStore store;
        private readonly AdapterRegistry adapters;
        private volatile bool stopped;

        public PlansHandler(string dir, BridgeConfig config, ExecutionTracker tracker, Func<bool> plansOn)
        {
            this.dir = dir;
            this.config = config;
            this.tracker = tracker;
            string warning;
            store = PlanStore.Load(dir, out warning, config, PlanClock.Now);   // the real clock: history, pruning, audit times (D-057; plan decisions use PlanClock.For)
            if (warning != null) { BridgeLog.Error(warning); ActivityLog.Add("WARN", warning); }
            store.PlansOn = plansOn;

            adapters = AdapterRegistry.Discover(new[] { typeof(SampleAdapter).Assembly });   // the trader's adapters compile into the same assembly
            foreach (var w in adapters.Warnings) { BridgeLog.Error("adapter: " + w); ActivityLog.Add("WARN", "Adapter: " + w); }

            // PLANS.md §8: a restart never resumes a plan. Armed and held → disarmed BRIDGE_RESTARTED; triggered → failed INTERRUPTED.
            foreach (var p in store.OnStartup())
                After(p, startup: true, text: "Plan " + p.PlanId + " (" + p.Draft.Name + ") was " + (p.State == PlanState.Failed ? "interrupted" : "disarmed")
                    + " by the restart (" + p.StateReason + ")."
                    + (p.ActionInProgress != null ? " It was in the middle of: " + p.ActionInProgress + ". CHECK YOUR POSITION AND STOPS." : " Arm it again if you still want it."));
            store.Prune();
            Save();
            BridgeLog.Info("plans loaded: " + store.List().Count + " open or recent; adapters: " + string.Join(", ", adapters.Adapters.Select(a => a.Name)));
        }

        public void Stop() { stopped = true; }

        public int CountIn(string state) { return store.List(new List<string> { state }).Count; }

        public AdapterRegistry Registry { get { return adapters; } }
        public BridgeConfig Config { get { return config; } }
        public ExecutionTracker Tracker { get { return tracker; } }
        public PlanStore Store { get { return store; } }

        /// <summary>The Active view: every open plan and those that ended in the last 24 h, not archived (D-044).</summary>
        public IList<Plan> ForCards() { return store.List().Where(p => !p.ArchivedAt.HasValue).ToList(); }

        /// <summary>The Archive view (D-044): every archived plan, newest first.</summary>
        public IList<Plan> Archived()
        {
            return store.List(PlanState.All).Where(p => p.ArchivedAt.HasValue).OrderByDescending(p => p.ArchivedAt).ToList();
        }

        /// <summary>Ended plans that are not archived yet (the "Archive all ended" count).</summary>
        public int EndedNotArchived() { return store.List(PlanState.All).Count(p => PlanState.IsEnded(p.State) && !p.ArchivedAt.HasValue); }

        // ---- archive: the trader's clicks in the window only (D-044) ----

        public int ArchiveFromWindow(string planId)
        {
            var n = store.Archive(new[] { planId }, DateTimeOffset.UtcNow).Count;
            if (n > 0) { Save(); ActivityLog.Add("PLAN", "You archived plan " + planId + "."); }
            return n;
        }

        public int ArchiveAllEndedFromWindow()
        {
            var n = store.ArchiveAllEnded(DateTimeOffset.UtcNow).Count;
            if (n > 0) { Save(); ActivityLog.Add("PLAN", "You archived " + n + " ended plan" + (n == 1 ? "" : "s") + "."); }
            return n;
        }

        public int ClearArchiveFromWindow()
        {
            var n = store.ClearArchive();
            if (n > 0) { Save(); ActivityLog.Add("PLAN", "You deleted " + n + " archived plan" + (n == 1 ? "" : "s") + " for good."); }
            return n;
        }

        public IList<Plan> ArmedOn(string chartId)
        {
            return store.List(new List<string> { PlanState.Armed }).Where(p => p.Draft.HostChartId == chartId).ToList();
        }

        // ---- the trader's clicks in the window (never reachable over HTTP, D-001) ----

        /// <summary>Arm (PLANS.md §5.2 A1–A7) with the card's revision and hash. Call off the UI thread: A6 may read the chart.</summary>
        public ArmResult ArmFromWindow(string planId, int revision, string hash)
        {
            ManageRunner.Prepared prep = null;
            var clock = PlanClockKind.Unknown;
            var r = DailyLossArm(planId) ?? ManagePrepare(planId, out prep) ?? store.Arm(planId, revision, hash, ClockOf(planId, out clock), LiveHook);
            if (r.Ok) NoteClock(planId, clock);   // T-140: before the first save below, so the kind of clock is stored with the arm
            if (r.Ok && prep != null) ManageRunner.Activate(this, r.Plan, prep);
            if (r.Ok) After(r.Plan, "You armed plan " + planId + " (" + r.Plan.Draft.Name + ") on " + r.Plan.Draft.Account + (PlanEngine.OrdersOn() ? ". Plan orders are on: if it triggers it sends orders." : ". Dry run: it sends nothing."));
            else ActivityLog.Add("WARN", "Arm refused for " + planId + ": " + r.Code + " — " + r.Message);
            if (r.Ok && TriggerChecks.IsNow(r.Plan)) PlanEngine.EvaluateNow(planId);   // D-060 enter now: judged at once, not at the next bar close
            return r;
        }

        /// <summary>
        /// D-060 Ultra: the agent asked (ultra=1 on POST/PUT /v1/plans) and the trader's Ultra switch is on, so the bridge arms
        /// the draft it just saved with the same checks as the trader's click (A1–A13, daily loss, Plans on). Returns the
        /// answer's ultra object: { armed, reason }.
        /// </summary>
        private JsonValue UltraArm(HttpRequest req, Plan p, IList<Issue> issues)
        {
            if (req.QueryValue("ultra") != "1") return null;
            var host = AgentBridgeAddOn.CurrentHost;
            var trade = host != null ? host.Trade : null;
            if (trade == null || !trade.Ultra)
                return J.Obj().Add("armed", J.B(false)).Add("reason", J.S("Ultra is off: the trader switches it on in the Settings tab. The plan is a draft for review."));
            var err = issues.FirstOrDefault(i => i.Severity == Issue.Error);
            if (err != null) return J.Obj().Add("armed", J.B(false)).Add("reason", J.S("The draft has an error (" + err.Code + "): " + err.Message));
            var r = ArmFromWindow(p.PlanId, p.Revision, p.Hash);
            if (!r.Ok) return J.Obj().Add("armed", J.B(false)).Add("reason", J.S(r.Code + ": " + r.Message));
            store.SetArmedBy(p.PlanId, "ultra");
            Save();
            ActivityLog.Add("BRIDGE", "Ultra armed plan " + p.PlanId + " (" + p.Draft.Name + ") on " + p.Draft.Account + " with no click (your Ultra switch is on).");
            return J.Obj().Add("armed", J.B(true)).Add("reason", JsonValue.Null());
        }

        // ---- the agent's calls, on the trader's explicit words (D-062): TradeHandler only ----

        /// <summary>
        /// arm_plan: the same A1–A13, daily-loss room and Plans-switch checks as the trader's click (<see cref="ArmFromWindow"/>), with
        /// <c>armedBy</c> "agent". Two steps so the request ledger can pin the row between them: this call arms and sends nothing;
        /// <paramref name="start"/> (null when the arm was refused) then starts what the arm calls for: a management plan's own stop
        /// (ManageRunner.Activate) and, for an enter-now plan, the engine's judgement (PlanEngine.EvaluateNow), which is when an order can go out.
        /// </summary>
        public ArmResult ArmByAgent(string planId, int revision, string hash, out Action start)
        {
            start = null;
            ManageRunner.Prepared prep = null;
            var clock = PlanClockKind.Unknown;
            var r = DailyLossArm(planId) ?? ManagePrepare(planId, out prep) ?? store.Arm(planId, revision, hash, ClockOf(planId, out clock), LiveHook);
            if (!r.Ok)
            {
                ActivityLog.Add("WARN", "Arm refused for " + planId + ": " + r.Code + " — " + r.Message);
                return r;
            }
            NoteClock(planId, clock);   // T-140: before the first save below
            store.SetArmedBy(planId, "agent");
            var plan = store.Find(planId);
            After(plan, "The agent armed plan " + planId + " (" + plan.Draft.Name + ") on " + plan.Draft.Account + " at your request"
                + (PlanEngine.OrdersOn() ? ". Plan orders are on: if it triggers it sends orders." : ". Dry run: it sends nothing."));
            start = () =>
            {
                if (prep != null) ManageRunner.Activate(this, plan, prep);
                if (TriggerChecks.IsNow(plan)) PlanEngine.EvaluateNow(planId);   // D-060 enter now: judged at once
            };
            r.Plan = plan;
            return r;
        }

        /// <summary>arm_plan on a held plan is the trader's Continue (D-023): the same checks, for the revision and hash he named.</summary>
        public ArmResult ContinueByAgent(string planId, int revision, string hash, out Action start)
        {
            start = null;
            var held = store.Find(planId);
            if (held != null && held.State == PlanState.Held && (held.Revision != revision || held.Hash != hash))
                return ArmResult.Fail(PlanState.RevisionMismatch, "The plan is r" + held.Revision + " (" + held.Hash + "), not r" + revision + " (" + hash + "). Read it again.");
            ManageRunner.Prepared prep = null;
            var r = DailyLossArm(planId) ?? ManagePrepare(planId, out prep) ?? store.Continue(planId, ClockOf(planId), LiveHook);
            if (!r.Ok)
            {
                ActivityLog.Add("WARN", "Continue refused for " + planId + ": " + r.Code + " — " + r.Message);
                return r;
            }
            After(r.Plan, "The agent continued plan " + planId + " at your request.");
            start = () => { if (prep != null) ManageRunner.Activate(this, r.Plan, prep); };
            return r;
        }

        /// <summary>reject_draft: a draft ends cancelled REJECTED_BY_AGENT (D-062). Drafts only (PLAN_NOT_EDITABLE otherwise). Nothing is sent.</summary>
        public Plan RejectByAgent(string planId)
        {
            Find(planId);   // PLAN_NOT_FOUND first
            var p = store.Reject(planId, PlanState.RejectedByAgent);
            After(p, "The agent rejected draft plan " + planId + " (" + p.Draft.Name + ") at your request.");
            return p;
        }

        /// <summary>
        /// enter_position (D-062, D-065): saves the plan the bridge built, as a draft the trader never sees: no pop-up and no Kaze bubble (it is
        /// not a draft for review), and arms it the next call. The chart it is written for is read now like any draft (T-139).
        /// </summary>
        public Plan CreateEnterNow(PlanDraft draft)
        {
            var p = store.CreateDraft(draft, WrittenFor(draft));
            Changed(p);
            Save();
            return p;
        }

        /// <summary>A bridge-built draft whose arm was refused: removed again, so a refusal leaves nothing behind (A-15). Never throws.</summary>
        public void DropDraft(string planId)
        {
            try { store.DeleteDraft(planId); Save(); }
            catch (Exception ex) { BridgeLog.Error("drop draft " + planId + ": " + ex.GetType().Name + ": " + ex.Message); }
        }

        /// <summary>
        /// A-15: the engine's own trigger-time checks on an unsaved copy of an enter-now draft, against the market now. Nothing is stored,
        /// no event is raised, nothing is sent. Needs the host chart (the stop and the condition are read on it): off the UI thread.
        /// </summary>
        public PreflightResult Preflight(PlanDraft draft)
        {
            var now = PlanClock.For(draft.Account, draft.Instrument);
            var plan = new Plan { State = PlanState.Armed, Draft = draft, CreatedAt = now, UpdatedAt = now, ArmedAt = now, ExpiresAt = DateTimeOffset.MaxValue, HostChart = WrittenFor(draft) };
            var snap = SnapshotBuilder.Build(draft, null, config, tracker, store);
            var input = PlanContextAdapter.Evaluate(plan, adapters, snap.PositionStops());
            return EntryPreflight.Run(draft, snap, input);
        }

        /// <summary>The management plan the bridge armed on this account and instrument, if any (MANAGER_BUSY: the one ownership rule left, D-069).</summary>
        public Plan ArmedManagePlanOn(string account, string instrument)
        {
            return store.List(new List<string> { PlanState.Armed }).FirstOrDefault(p => p.Draft.IsManage && p.Draft.Account == account && p.Draft.Instrument == instrument);
        }

        /// <summary>
        /// A plan that is triggered on this account (and instrument; null = any instrument of the account): its entry and its stop are in flight and
        /// its fill rules (F1 to F5) own them. The direct operations that cancel or resize orders there are refused until it has ended (MANAGER_BUSY):
        /// otherwise a close and the plan's own close would both go out, and the position could reverse.
        /// </summary>
        public Plan TriggeredPlanOn(string account, string instrument)
        {
            return store.List(new List<string> { PlanState.Triggered }).FirstOrDefault(p => p.Draft.Account == account && (instrument == null || p.Draft.Instrument == instrument));
        }

        /// <summary>The stop of a plan that is triggered right now is the plan's own: <c>AB:&lt;planId&gt;:S</c> (cancel_order answers MANAGER_BUSY for it).</summary>
        public bool IsTriggered(string planId)
        {
            var p = store.Find(planId);
            return p != null && p.State == PlanState.Triggered;
        }

        /// <summary>flatten_account (D-062): every armed and held plan of the account → disarmed DISARMED_BY_FLATTEN. Returns their ids.</summary>
        public IList<string> DisarmAccountForCloseOut(string account)
        {
            var moved = store.DisarmAccount(account, PlanClock.Now(), PlanState.DisarmedByCloseOut);
            foreach (var p in moved) { ManageRunner.Forget(p.PlanId); After(p, "Plan " + p.PlanId + " disarmed: the agent closed everything on " + account + " at your request."); }
            return moved.Select(p => p.PlanId).ToList();
        }

        /// <summary>Continue a held plan (D-023): the same checks as Arm.</summary>
        public ArmResult ContinueFromWindow(string planId)
        {
            ManageRunner.Prepared prep = null;
            var r = DailyLossArm(planId) ?? ManagePrepare(planId, out prep) ?? store.Continue(planId, ClockOf(planId), LiveHook);
            if (r.Ok && prep != null) ManageRunner.Activate(this, r.Plan, prep);
            if (r.Ok) After(r.Plan, "You continued plan " + planId + ".");
            else ActivityLog.Add("WARN", "Continue refused for " + planId + ": " + r.Code + " — " + r.Message);
            return r;
        }

        public Plan DisarmFromWindow(string planId)
        {
            var p = store.Disarm(planId);
            ManageRunner.Forget(planId);
            After(p, "You disarmed plan " + planId + ".");
            return p;
        }

        /// <summary>D-056: the trader's Reject click on a draft (cancelled REJECTED_IN_WINDOW, no alert).</summary>
        public Plan RejectFromWindow(string planId)
        {
            var p = store.Reject(planId);
            After(p, "You rejected plan " + planId + " (" + p.Draft.Name + ").");
            return p;
        }

        private string LiveHook(Plan p)
        {
            return ArmChecks.Live(p, new PlanContextAdapter.ArmWorld(p.Draft.HostChartId), config, adapters, store.Find);
        }

        // ---- the engine (PlanEngine) ----

        public Plan Lookup(string planId) { return store.Find(planId); }

        public void RecordCheck(string planId, CheckResult result)
        {
            store.SetLastCheck(planId, CheckResultWire.ToJson(result, BridgeHost.DisplayTimeZone));
            Save();
        }

        public void EngineEndPlan(string planId, string code, string text)
        {
            var p = store.MarkCancelled(planId, code);
            After(p, code == PlanState.DryRunWouldEnter ? text + TimingSuffix(p) : text);   // T-140: a dry run also says how fast it decided
        }

        /// <summary>
        /// D-016 at run time (T-139): an armed plan whose host chart is no longer the chart it was written for (closed, reloaded
        /// as another period or instrument, unreadable, or recorded before this load of the bridge) ends cancelled HOST_CHART_LOST,
        /// with the D-016 alert (PLANS.md §4.1). It is not judged on the bar and nothing is sent. A management plan moves nothing,
        /// so its stops stay where they are. Called by the engine before a bar is judged and before any order; harmless to call
        /// twice: a plan that already moved on (disarmed, expired, ended) is left as it is. Reads and writes the store only: no
        /// order call, and never RunOnChart.
        /// </summary>
        public void EngineChartLost(string planId, string reason)
        {
            ManageRunner.Forget(planId);   // a management plan's in-memory run, if it has one
            Plan p;
            try { p = store.MarkCancelled(planId, PlanState.HostChartLost); }
            catch (InvalidOperationException) { return; }   // it moved on since the engine looked
            catch (BridgeException) { return; }             // PLAN_NOT_FOUND
            After(p, "Plan " + planId + " (" + p.Draft.Name + ") cancelled: " + PlanState.HostChartLost + " — " + reason + ". "
                + (p.Draft.IsManage ? "It changed nothing: its stops stay where they are. " : "It was not judged on this bar and nothing was sent. ")
                + "Redraft it for the chart you want and arm it again.");
        }

        /// <summary>
        /// T-140: one latency stamp on a plan (set once; the first value stays). It never throws: a stamp is bookkeeping and must
        /// not disturb a plan, an order or a callback of NinjaTrader. Nothing here touches an order.
        /// </summary>
        public void Stamp(string planId, PlanStage stage, DateTimeOffset? at)
        {
            if (!at.HasValue) return;
            try { store.Stamp(planId, stage, at.Value); }
            catch (Exception ex) { BridgeLog.Error("plan stamp " + planId + " " + stage + ": " + ex.GetType().Name + ": " + ex.Message); }
        }

        /// <summary>T-140: a dry-run plan decided to enter: its bar close and fire time (plan clock) are stamped before it ends DRY_RUN_WOULD_ENTER.</summary>
        public void EngineWouldFire(string planId, DateTimeOffset triggerBarTime, DateTimeOffset firedAt)
        {
            Stamp(planId, PlanStage.TriggerBarClose, triggerBarTime);
            Stamp(planId, PlanStage.Fired, firedAt);
        }

        /// <summary>T-140: " Timing: armed 42 s after the draft · fired 300 ms after the bar's close · …." for an Activity line, or "" when there is nothing to say.</summary>
        private static string TimingSuffix(Plan p)
        {
            var s = PlanTimingText.Describe(p);
            return s == null ? "" : " Timing: " + s + ".";
        }

        /// <summary>T-120: the account reached its daily loss limit → its armed and held plans disarmed (one alert is the watcher's).</summary>
        public int EngineDisarmAccount(string account)
        {
            var moved = store.DisarmAccount(account, PlanClock.Now());
            foreach (var p in moved) After(p, "Plan " + p.PlanId + " disarmed: " + account + " reached its daily loss limit.");
            return moved.Count;
        }

        /// <summary>
        /// A management plan (T-087): A8/A9 and the basis on the host chart now, before the store's Arm (never inside its lock:
        /// the chart thread may be waiting for the store). Null = go on; <paramref name="prep"/> is set for a management plan.
        /// </summary>
        private ArmResult ManagePrepare(string planId, out ManageRunner.Prepared prep)
        {
            prep = null;
            var p = store.Find(planId);
            if (p == null || !p.Draft.IsManage) return null;
            string text;
            var code = ManageRunner.Prepare(this, p, out prep, out text);
            return code == null ? null : new ArmResult { Ok = false, Code = code, Message = text };
        }

        /// <summary>A8 (T-120): the plan's maximum risk must fit in the account's daily loss room; a blocked account refuses every plan.</summary>
        private ArmResult DailyLossArm(string planId)
        {
            var p = store.Find(planId);
            if (p == null) return null;
            var d = p.Draft;
            double risk = d.Intent == PlanDraft.IntentScaleOut ? 0 : d.MaxRiskUsd ?? (d.Sizing != null && d.Sizing.Mode == Sizing.Risk ? d.Sizing.RiskUsd : 0);
            string reason;
            if (DailyLossWatch.CanRisk(d.Account, risk, out reason)) return null;
            return new ArmResult { Ok = false, Code = PlanState.DailyLossLimit, Message = reason };
        }

        /// <summary>A management plan ended normally (position flat, or exit_all): completed.</summary>
        public void EngineCompleted(string planId, string reason, string text)
        {
            ManageRunner.Forget(planId);
            var p = store.MarkCompleted(planId, reason);
            After(p, text);
        }

        /// <summary>One management action (done, or in dry run logged): actions[] on the plan and an Activity line.</summary>
        public void EngineAction(string planId, PlanAction action)
        {
            var p = store.RecordAction(planId, action);
            Changed(p);
            Save();
            var late = PlanTimingText.AfterBarClose(action, p.Timing.Clock);   // T-140: how long after the bar's close
            ActivityLog.Add("PLAN", "Plan " + planId + " (" + p.Draft.Name + "): " + action.Text + (late != null ? ", " + late : "") + ".");
        }

        /// <summary>§9.4 step 0: the order action in progress (null = done), saved at once so a restart can report it.</summary>
        public void EngineActionInProgress(string planId, string text)
        {
            store.SetActionInProgress(planId, text);
            Save();
        }

        /// <summary>
        /// Armed → triggered: the order gateway is about to send (D-050, Sim only). T-140: <paramref name="firedAt"/> is the plan
        /// clock when the engine decided; it and the trigger bar's close are stamped on the plan.
        /// </summary>
        public void EngineTriggered(string planId, DateTimeOffset triggerBarTime, string text, DateTimeOffset? firedAt = null)
        {
            var p = store.MarkTriggered(planId, triggerBarTime, firedAt);
            After(p, text);
        }

        /// <summary>
        /// Triggered → filled (F1–F4 done, the stop is working; or a scale-out's exit filled). T-140: the fill stamps (real clock)
        /// were kept by the order run until now and are written here, in the same save; the Activity line then says where the time went.
        /// </summary>
        public void EngineFilled(string planId, PlanResult result, string text, DateTimeOffset? entryFilledAt = null, DateTimeOffset? stopAcceptedAt = null)
        {
            Stamp(planId, PlanStage.EntryFilled, entryFilledAt);
            Stamp(planId, PlanStage.StopAccepted, stopAcceptedAt);
            var p = store.MarkFilled(planId, result);
            After(p, text + TimingSuffix(p));
            if (p.Draft.Trade != null && p.Draft.Intent == PlanDraft.IntentEntry && result != null && result.FilledQty > 0)
                System.Threading.Tasks.Task.Run(() => StartTrade(p, result.FilledQty));
        }

        /// <summary>
        /// D-056: the entry of a one-approval trade filled. Its management plan is created from the entry's rules and armed
        /// as part of the trader's click on the entry (armedBy trade:&lt;entry&gt;). The position may lag the fill (DESIGN §6),
        /// so A8 is retried for a few seconds. If it cannot start, the draft ends cancelled TRADE_NOT_STARTED with an alert:
        /// the position keeps the stop the entry placed.
        /// </summary>
        private void StartTrade(Plan entry, int filledQty)
        {
            string childId = null;
            try
            {
                // T-139: no chart is read here. This is the one draft the bridge creates itself, so it is given the entry's stored
                // chart explicitly: a chart that changed since the entry was written is not "read again" into the management plan
                // (A13 then compares it with the entry's chart when the management is armed). Every draft the agent sends takes a
                // fresh read instead (WrittenFor), with or without a parentPlanId.
                var child = store.CreateDraft(global::AgentBridge.Core.Plans.Manage.ManageDraft.FromTrade(entry.Draft, entry.PlanId, filledQty).ToPlanDraft(), entry.HostChart);
                childId = child.PlanId;
                Changed(child);
                Save();
                string code = null, text = null;
                for (int attempt = 1; attempt <= 4; attempt++)
                {
                    System.Threading.Thread.Sleep(attempt == 1 ? 1000 : 1500);
                    ManageRunner.Prepared prep;
                    code = ManageRunner.Prepare(this, store.Find(childId), out prep, out text);
                    if (code == "POSITION_MISMATCH" && attempt < 4) continue;
                    if (code != null) break;
                    PlanClockKind clock;
                    var r = store.ArmWithTrade(childId, entry.PlanId, ClockOf(childId, out clock), LiveHook);
                    if (!r.Ok) { code = r.Code; text = r.Message; break; }
                    NoteClock(childId, clock);   // T-140
                    ManageRunner.Activate(this, r.Plan, prep);
                    After(r.Plan, "The management of " + entry.PlanId + " started as " + childId + " (armed with it: your click on " + entry.PlanId + "). "
                        + (ManageRunner.SimOn() ? "Trade management is on." : "Trade management is on DRY RUN: it only logs what it would do."));
                    return;
                }
                var c = store.CancelDraft(childId, PlanState.TradeNotStarted);
                After(c, "The management of " + entry.PlanId + " did NOT start (" + code + ": " + text + "). The position keeps its stop; manage it yourself.");
            }
            catch (Exception ex)
            {
                BridgeLog.Error("trade " + entry.PlanId + ": " + ex.GetType().Name + ": " + ex.Message);
                ActivityLog.Add("WARN", "The management of " + entry.PlanId + " did NOT start (" + ex.GetType().Name + "). The position keeps its stop; manage it yourself.");
                if (childId != null) { try { After(store.CancelDraft(childId, PlanState.TradeNotStarted), "Management " + childId + " cancelled."); } catch (Exception) { } }
            }
        }

        /// <summary>Triggered → failed with a reason (ENTRY_REJECTED, STOP_REJECTED, STOP_UNPLACEABLE, CHANGE_REJECTED, …): alert.</summary>
        public void EngineFailed(string planId, string reason, string text, DateTimeOffset? entryFilledAt = null, DateTimeOffset? stopAcceptedAt = null)
        {
            Stamp(planId, PlanStage.EntryFilled, entryFilledAt);
            Stamp(planId, PlanStage.StopAccepted, stopAcceptedAt);
            var p = store.MarkFailed(planId, reason);
            After(p, text);
            // T-140: where the time went before it failed, as its own line so the alert text stays what it was.
            if (p.Timing != null && p.Timing.FiredAt.HasValue)
            {
                var s = PlanTimingText.Describe(p);
                if (s != null) ActivityLog.Add("PLAN", "Plan " + planId + " timing: " + s + ".");
            }
        }

        /// <summary>D-057: each plan on its own clock; a plan missing from the map is left alone.</summary>
        public void EngineExpire(IDictionary<string, DateTimeOffset> nowByPlan)
        {
            foreach (var p in store.ExpireForSession(nowByPlan)) After(p, "Plan " + p.PlanId + " expired (" + p.StateReason + ").");
        }

        /// <summary>D-057: the plan clock of this plan's account and instrument (the real clock for anything but a Playback account).</summary>
        private DateTimeOffset ClockOf(string planId)
        {
            PlanClockKind kind;
            return ClockOf(planId, out kind);
        }

        /// <summary>T-140: the same reading, and which kind of clock it came from (the ClockChoice source of that very reading).</summary>
        private DateTimeOffset ClockOf(string planId, out PlanClockKind kind)
        {
            kind = PlanClockKind.Real;
            var p = store.Find(planId);
            if (p == null || p.Draft == null) return PlanClock.Now();
            string source;
            var now = PlanClock.For(p.Draft.Account, p.Draft.Instrument, out source);
            kind = PlanTiming.KindOf(source);
            return now;
        }

        /// <summary>
        /// T-140: records which kind of clock the plan's plan-clock stamps are on, right after its arm, so the text never has to
        /// ask the account later (it may be gone or disconnected by then). Never throws: it is bookkeeping.
        /// </summary>
        private void NoteClock(string planId, PlanClockKind kind)
        {
            try { store.NoteClock(planId, kind); }
            catch (Exception ex) { BridgeLog.Error("plan clock " + planId + ": " + ex.GetType().Name + ": " + ex.Message); }
        }

        public void EngineHold(string planId, string reason, string text)
        {
            var p = store.Hold(planId, reason);
            After(p, text);
        }

        /// <summary>
        /// Every transition: plan.changed, plans.json, an Activity line, and for the transitions PLANS.md §4.1 marks
        /// "Alert: yes" (D-006) a line in NinjaTrader's Alerts log, without sound.
        /// </summary>
        private void After(Plan p, string text, bool startup = false)
        {
            Changed(p);
            Save();
            bool alert = PlanState.NeedsAlert(p.State, p.StateReason);
            ActivityLog.Add(alert ? "WARN" : "PLAN", text);
            BridgeLog.Info("plan " + p.PlanId + " → " + p.State + (p.StateReason != null ? " " + p.StateReason : ""));
            if (alert) RaiseInNinjaTrader(p, text, startup ? 5000 : 0);
        }

        private static readonly System.Windows.Media.Brush AlertBack = Frozen(System.Windows.Media.Color.FromRgb(0x3a, 0x2a, 0x10));
        private static readonly System.Windows.Media.Brush AlertFore = Frozen(System.Windows.Media.Colors.White);

        private static System.Windows.Media.Brush Frozen(System.Windows.Media.Color c)
        {
            var b = new System.Windows.Media.SolidColorBrush(c);
            b.Freeze();   // DESIGN §6
            return b;
        }

        /// <summary>NinjaTrader's Alerts log (PROBES §P11), on the thread pool; no sound (D-006). A unique id: never suppressed.</summary>
        private static void RaiseInNinjaTrader(Plan p, string text, int delayMs)
        {
            System.Threading.ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    if (delayMs > 0) System.Threading.Thread.Sleep(delayMs);   // at start-up, let NinjaTrader settle after the compile
                    var inst = PlanContextAdapter.FindInstrument(p.Draft.Instrument);
                    var id = "AB_PLAN_" + p.PlanId + "_" + DateTime.UtcNow.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    global::NinjaTrader.NinjaScript.Alert.AlertCallback(inst, "Agent Bridge", id, DateTime.Now, Priority.High, "Agent Bridge: " + text, "", AlertBack, AlertFore, 0);
                    BridgeLog.Info("plan alert raised for " + p.PlanId + " (" + p.State + " " + p.StateReason + ")");
                }
                catch (Exception ex)
                {
                    BridgeLog.Error("plan alert " + p.PlanId + ": " + ex.GetType().Name + ": " + ex.Message);
                }
            });
        }

        /// <summary>The Plans switch went off (D-039): every armed and held plan → disarmed DISARMED_ALL. Returns how many.</summary>
        public int DisarmAll(string by)
        {
            var moved = store.DisarmAll(DateTimeOffset.UtcNow);
            foreach (var p in moved) After(p, "Plan " + p.PlanId + " disarmed: Plans switched off (" + by + ").");
            return moved.Count;
        }

        // ---- routes ----

        /// <summary>GET /v1/adapters</summary>
        public JsonValue Adapters(HttpRequest req) { return adapters.ToJson(); }

        /// <summary>D-070 item 5: the plans that can still act, for set_drawing_display's affectedPlans (read only).</summary>
        internal IList<Plan> OpenPlans() { return store.List(null); }

        /// <summary>GET /v1/plans?state=draft,armed</summary>
        public JsonValue List(HttpRequest req)
        {
            var text = req.QueryValue("state");
            List<string> states = null;
            if (text != null)
            {
                states = text.Split(',').Select(s => s.Trim()).ToList();
                foreach (var s in states)
                    if (!PlanState.All.Contains(s))
                        throw BridgeException.InvalidField("state", "Unknown plan state '" + s + "'. Use: " + string.Join(", ", PlanState.All) + ".");
            }
            var tz = BridgeHost.DisplayTimeZone;
            return J.Obj().Add("plans", J.Arr(store.List(states).Select(p => DrawingsHandler.AnnotatePlan(p.ToJson(tz), p))));
        }

        /// <summary>GET /v1/plans/{planId}</summary>
        public JsonValue Get(HttpRequest req)
        {
            var p = Find(req.PathParams["planId"]);
            var tz = BridgeHost.DisplayTimeZone;
            return J.Obj().Add("plan", DrawingsHandler.AnnotatePlan(p.ToJson(tz), p)).Add("history", p.HistoryJson(tz));
        }

        /// <summary>POST /v1/plans: a new draft. S1 failure → 400 with the issues, nothing saved; later issues come back with it.</summary>
        public JsonValue Create(HttpRequest req)
        {
            var d = ParseDraft(Body(req), "plan");
            var issues = IssuesFor(d, PlanClock.For(d.Account, d.Instrument));
            var p = store.CreateDraft(d, WrittenFor(d));
            Changed(p);
            Save();
            var ultra = UltraArm(req, p, issues);
            var now = store.Find(p.PlanId) ?? p;
            if (now.State == PlanState.Draft) PlanPopup.Announce(now);   // D-056: pop-up and/or Kaze's bubble; not for a plan Ultra armed (nor for the bridge's own enter-now plan: CreateEnterNow)
            var answer = J.Obj().Add("plan", DrawingsHandler.AnnotatePlan(now.ToJson(BridgeHost.DisplayTimeZone), now)).Add("issues", J.Arr(issues.Select(i => i.ToJson())));
            if (ultra != null) answer.Add("ultra", ultra);
            return answer;
        }

        /// <summary>PUT /v1/plans/{planId}: { baseRevision, plan } → the replaced draft (revision + 1).</summary>
        public JsonValue Replace(HttpRequest req)
        {
            var body = Body(req);
            if (body.Kind != JsonKind.Object) throw BridgeException.InvalidField("body", "The body must be { \"baseRevision\": <int>, \"plan\": PlanDraft }.");
            foreach (var kv in body.Properties)
                if (kv.Key != "baseRevision" && kv.Key != "plan") throw BridgeException.InvalidField(kv.Key, "Unknown field '" + kv.Key + "'.");
            JsonValue rev;
            if (!body.TryGet("baseRevision", out rev) || rev.Kind != JsonKind.Number || rev.NumberValue != Math.Floor(rev.NumberValue))
                throw BridgeException.InvalidField("baseRevision", "baseRevision is required: the revision you last read (get_plan or draft_plan).");
            JsonValue plan;
            if (!body.TryGet("plan", out plan)) throw BridgeException.InvalidField("plan", "plan is required.");
            var d = ParseDraft(plan, "plan");
            var issues = IssuesFor(d, PlanClock.For(d.Account, d.Instrument));
            var p = store.ReplaceDraft(req.PathParams["planId"], (int)rev.NumberValue, d, WrittenFor(d));
            Changed(p);
            Save();
            var ultra = UltraArm(req, p, issues);
            var now = store.Find(p.PlanId) ?? p;
            if (now.State == PlanState.Draft) PlanPopup.Announce(now);
            var answer = J.Obj().Add("plan", DrawingsHandler.AnnotatePlan(now.ToJson(BridgeHost.DisplayTimeZone), now)).Add("issues", J.Arr(issues.Select(i => i.ToJson())));
            if (ultra != null) answer.Add("ultra", ultra);
            return answer;
        }

        /// <summary>DELETE /v1/plans/{planId}: drafts only.</summary>
        public JsonValue Delete(HttpRequest req)
        {
            var id = req.PathParams["planId"];
            store.DeleteDraft(id);
            Save();
            return J.Obj().Add("deleted", J.S(id));
        }

        /// <summary>POST /v1/plans/{planId}/disarm (D-040): armed or held → disarmed DISARMED_BY_AGENT. Never closes or cancels anything.</summary>
        public JsonValue Disarm(HttpRequest req)
        {
            var p = store.DisarmByAgent(req.PathParams["planId"], PlanClock.Now());
            Changed(p);
            Save();
            ActivityLog.Add("AGENT", "The agent disarmed plan " + p.PlanId + " (" + p.Draft.Name + ") at your request in chat.");
            return J.Obj().Add("plan", DrawingsHandler.AnnotatePlan(p.ToJson(BridgeHost.DisplayTimeZone), p));
        }

        /// <summary>POST /v1/plans/check: { planId } or { plan } → CheckResult. A dry run: it changes no plan state and sends nothing.</summary>
        public JsonValue Check(HttpRequest req)
        {
            var body = Body(req);
            if (body.Kind != JsonKind.Object || body.Properties.Count != 1 || !(body.Has("planId") || body.Has("plan")))
                throw BridgeException.InvalidField("body", "Send exactly one of { \"planId\" } or { \"plan\": PlanDraft }.");
            DateTimeOffset now;
            Plan plan;
            List<Issue> issues;
            bool stored = body.Has("planId");
            if (stored)
            {
                var id = body.Get("planId");
                if (id.Kind != JsonKind.String) throw BridgeException.InvalidField("planId", "planId must be a string.");
                plan = Find(id.StringValue);
                now = PlanClock.For(plan.Draft.Account, plan.Draft.Instrument);   // D-057
                issues = plan.State == PlanState.Draft ? IssuesFor(plan.Draft, now) : new List<Issue>();
            }
            else
            {
                var d = ParseDraft(body.Get("plan"), "plan");
                now = PlanClock.For(d.Account, d.Instrument);   // D-057
                issues = IssuesFor(d, now);
                // A plan that is not saved yet has no stored chart: A13 is shown against what saving it now would record, a fresh read
                // of its chart (as POST /v1/plans does for every draft the agent sends).
                plan = new Plan { State = PlanState.Draft, Draft = d, CreatedAt = now, UpdatedAt = now, ExpiresAt = d.ExpiresAt ?? SessionClock.NextCutoff(now, config), HostChart = WrittenFor(d) };
            }
            if (plan.Draft.IsManage)
                return ManageRunner.Check(this, plan).Add("issues", J.Arr(issues.Select(i => i.ToJson())));   // T-087: read only
            var snap = SnapshotBuilder.Build(plan.Draft, plan.PlanId, config, tracker, store);
            var input = PlanContextAdapter.Evaluate(plan, adapters, snap.PositionStops());
            var result = TriggerChecks.Check(plan, snap, input);
            result.Issues = issues;
            HostChartLine(result, plan);   // A13 (T-139): after T14; it can only turn wouldEnter false
            var json = CheckResultWire.ToJson(result, BridgeHost.DisplayTimeZone);
            if (stored)
            {
                store.SetLastCheck(plan.PlanId, json);
                Save();
            }
            return json;
        }

        // ---- helpers ----

        /// <summary>
        /// T-139: the chart this draft is written for, read from the bridge's own chart registry now: the instrument's FullName
        /// and the period of the chart that hostChartId names. Never taken from the agent's input (the draft schema refuses a
        /// field of that name). Null when the chart cannot be read (not open, no ready helper, a bar type the API cannot name):
        /// A13 then refuses the plan until it is redrafted. Read only.
        /// </summary>
        private static HostChartRef WrittenFor(PlanDraft d)
        {
            return HostChartCheck.Record(new PlanContextAdapter.ArmWorld(d.HostChartId), d.HostChartId);
        }

        /// <summary>T-139, A13 in check_plan: one more line after T14 (the code and both charts when it fails). Read only.</summary>
        private static void HostChartLine(CheckResult result, Plan plan)
        {
            var v = HostChartCheck.Run(plan, new PlanContextAdapter.ArmWorld(plan.Draft.HostChartId));
            result.Checks.Add(new CheckLine { Id = "A13", Passed = v.Passed, Detail = v.Detail });
            if (!v.Passed) result.WouldEnter = false;
        }

        private List<Issue> IssuesFor(PlanDraft d, DateTimeOffset now)
        {
            LiveChecks.ResolveParent(d, store.Find);   // a management plan that names only its parent takes its account
            var issues = StaticChecks.Run(d, now, config);
            issues.AddRange(LiveChecks.Run(d, new PlanContextAdapter.World(d.HostChartId), config, adapters, store.Find));
            return issues;
        }

        private Plan Find(string planId)
        {
            var p = store.Find(planId);
            if (p == null)
                throw new BridgeException(ErrorCode.PlanNotFound, "No plan '" + planId + "'. Call list_plans.",
                    JsonValue.NewObject().Add("planId", JsonValue.String(planId)));
            return p;
        }

        private static PlanDraft ParseDraft(JsonValue v, string field)
        {
            var r = PlanParser.Parse(v);
            if (r.Ok) return r.Draft;
            int n = r.Issues.Count;
            throw new BridgeException(ErrorCode.InvalidArgument,
                "The " + field + " has " + n + " schema issue" + (n == 1 ? "" : "s") + "; nothing was saved. Fix them and send it again.",
                J.Obj().Add("issues", J.Arr(r.Issues.Select(i => i.ToJson()))));
        }

        private static JsonValue Body(HttpRequest req)
        {
            if (string.IsNullOrEmpty(req.Body)) throw BridgeException.InvalidField("body", "A JSON body is required.");
            try { return BridgeJson.Parse(req.Body); }
            catch (JsonParseException) { throw BridgeException.InvalidField("body", "The body is not valid JSON."); }
        }

        /// <summary>plan.changed (API.md §5.4) for one plan.</summary>
        private static void Changed(Plan p)
        {
            var data = J.Obj().Add("planId", J.S(p.PlanId)).Add("state", J.S(p.State)).Add("revision", J.I(p.Revision));
            if (p.StateReason != null) data.Add("reason", J.S(p.StateReason));
            EventSources.PlanChanged(data);
        }

        /// <summary>plans.json after every change. A stopped handler (after F5) never saves: the new bridge owns the file.</summary>
        private void Save()
        {
            if (stopped) return;
            lock (saveGate)
            {
                if (stopped) return;
                try { store.Save(dir); }
                catch (Exception ex) { BridgeLog.Error("plans save: " + ex.GetType().Name + ": " + ex.Message); }
            }
        }
    }
}
