using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using AgentBridge.Core.Config;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using AgentBridge.Core.Session;
using AgentBridge.Core.Wire;

namespace AgentBridge.Core.Plans
{
    /// <summary>The outcome of Arm or Continue: ok, or the code of the first check that failed (shown on the card).</summary>
    public sealed class ArmResult
    {
        public bool Ok;
        public string Code;
        public string Message;
        public Plan Plan;

        public static ArmResult Fail(string code, string message) { return new ArmResult { Ok = false, Code = code, Message = message }; }
    }


    /// <summary>
    /// The plan store and state machine (PLANS.md §4, §8; API.md §5.8; D-021, D-023, D-025, D-040). Drafts are edited by
    /// revision; armed and later plans are immutable. <b>Arm and Continue are called only by the window's click or, on the trader's
    /// explicit words, by arm_plan</b> (D-062: the same checks, <c>armedBy</c> "agent"). The engine moves armed plans with the Mark* methods. An illegal transition throws
    /// <see cref="InvalidOperationException"/>; calls the agent can make answer with BridgeException codes. Thread-safe.
    /// Live checks that need the platform (A4–A6: account connected, sim or allowLive, helper ready with live data) come
    /// from the caller as <c>live</c>, which returns null when they pass or a failure code.
    /// </summary>
    public sealed class PlanStore
    {
        public const string FileName = "plans.json";
        public const int MaxOpen = 50;
        public const int MaxArmedPerAccount = 10;
        public static readonly TimeSpan KeepEnded = TimeSpan.FromDays(30);
        public static readonly TimeSpan MinExpiryAhead = TimeSpan.FromMinutes(1);
        public const string NotHeld = "PLAN_NOT_HELD";

        private readonly object _lock = new object();
        private readonly BridgeConfig _config;
        private readonly Func<DateTimeOffset> _clock;
        private readonly List<Plan> _plans = new List<Plan>();
        private int _next = 1;


        /// <summary>The Plans switch (D-039). False → Arm and Continue are refused with PLANS_OFF. Default: always on.</summary>
        public Func<bool> PlansOn = () => true;

        public PlanStore(BridgeConfig config = null, Func<DateTimeOffset> clock = null)
        {
            _config = config ?? BridgeConfig.Defaults();
            _clock = clock ?? (() => DateTimeOffset.UtcNow);
        }

        public Plan Find(string planId)
        {
            lock (_lock)
            {
                var p = _plans.FirstOrDefault(x => x.PlanId == planId);
                return p != null ? p.Clone() : null;
            }
        }

        /// <summary><paramref name="states"/> null: every open plan and those that ended in the last 24 h (API.md §5.8).</summary>
        public IList<Plan> List(IList<string> states = null)
        {
            lock (_lock)
            {
                var now = _clock();
                return _plans.Where(p => states != null ? states.Contains(p.State) : PlanState.IsOpen(p.State) || now - p.UpdatedAt <= TimeSpan.FromHours(24))
                    .Select(p => p.Clone()).ToList();
            }
        }

        // ---- drafts (agent) ----

        /// <summary>
        /// A new draft. <paramref name="hostChart"/> (T-139): the chart the plan is written for. For a draft the agent sent, always
        /// a fresh read: the host chart's instrument and period as the bridge read them from its chart registry now
        /// (<see cref="HostChartCheck.Record"/>), with or without a <c>parentPlanId</c>, so a redraft always records the chart as it
        /// is. Null when it could not be read: A13 then refuses the plan until it is redrafted. The one exception is made by the
        /// bridge itself: the management plan it creates when a trade's entry fills (D-056) is given the entry's stored chart.
        /// </summary>
        public Plan CreateDraft(PlanDraft draft, HostChartRef hostChart = null)
        {
            if (draft == null) throw new ArgumentNullException("draft");
            lock (_lock)
            {
                if (_plans.Count(x => PlanState.IsOpen(x.State)) >= MaxOpen)
                    throw new BridgeException(ErrorCode.LimitExceeded, "At most " + MaxOpen + " plans that are not finished. Discard some drafts first.",
                        JsonValue.NewObject().Add("max", JsonValue.Number((long)MaxOpen)));
                var now = _clock();
                var p = new Plan
                {
                    PlanId = "p_" + (_next++).ToString("D4", CultureInfo.InvariantCulture), Revision = 1, Hash = draft.Hash(),
                    Draft = draft, CreatedAt = now, UpdatedAt = now, ExpiresAt = DefaultExpiry(draft, now),
                };
                p.HostChart = hostChart;
                p.History.Add(new PlanHistoryEntry { Time = now, State = PlanState.Draft });
                _plans.Add(p);
                return p.Clone();
            }
        }

        /// <summary>A replaced draft (revision + 1). <paramref name="hostChart"/> is a fresh read again, as for <see cref="CreateDraft"/> (T-139): a redraft records the chart as it is now.</summary>
        public Plan ReplaceDraft(string planId, int baseRevision, PlanDraft draft, HostChartRef hostChart = null)
        {
            lock (_lock)
            {
                var p = Get(planId);
                if (p.State != PlanState.Draft) throw NotEditable(p);
                if (baseRevision != p.Revision)
                    throw new BridgeException(ErrorCode.RevisionMismatch, "The plan is at revision " + p.Revision + ", not " + baseRevision + ". Read it again.",
                        JsonValue.NewObject().Add("revision", JsonValue.Number((long)p.Revision)));
                var now = _clock();
                p.Draft = draft;
                p.HostChart = hostChart;
                p.Revision++;
                p.Hash = draft.Hash();
                p.UpdatedAt = now;
                p.ExpiresAt = DefaultExpiry(draft, now);
                p.History.Add(new PlanHistoryEntry { Time = now, State = PlanState.Draft, Reason = "REVISION_" + p.Revision });
                return p.Clone();
            }
        }

        public void DeleteDraft(string planId)
        {
            lock (_lock)
            {
                var p = Get(planId);
                if (p.State != PlanState.Draft) throw NotEditable(p);
                _plans.Remove(p);
            }
        }

        // ---- arm and continue (window only) ----

        /// <summary>The trader's Arm click: A1–A3 and A7 here, A4–A6 through <paramref name="live"/>. The card's revision and hash must match.</summary>
        public ArmResult Arm(string planId, int revision, string hash, DateTimeOffset now, Func<Plan, string> live)
        {
            lock (_lock)
            {
                var p = Get(planId);
                if (!PlansOn()) return PlansOffResult();
                if (p.State != PlanState.Draft) return ArmResult.Fail(PlanState.NotDraft, "Only a draft can be armed; this plan is " + p.State + ".");
                var issue = StaticChecks.Run(p.Draft, now, _config).FirstOrDefault(i => i.Severity == Issue.Error);
                if (issue != null) return ArmResult.Fail(PlanState.StaticIssues, issue.Message);
                if (revision != p.Revision || hash != p.Hash)
                    return ArmResult.Fail(PlanState.RevisionMismatch, "The plan changed after this card was drawn. Review it again.");
                var expiry = DefaultExpiry(p.Draft, now);
                var fail = SessionChecks(p, now, expiry, live);
                if (fail != null) return fail;
                Move(p, PlanState.Armed, null, now, PlanState.Draft);
                p.ArmedAt = now;
                p.ArmedRevision = p.Revision;
                p.ArmedBy = "window";
                p.ExpiresAt = expiry;
                return new ArmResult { Ok = true, Plan = p.Clone() };
            }
        }

        /// <summary>
        /// D-056: the management plan of a trade, armed when its entry filled, as part of the trader's Arm click on the entry
        /// (<paramref name="entryPlanId"/>). The same checks as Arm except the card's revision and hash (there is no card
        /// click for it); armedBy "trade:&lt;entry&gt;". Only a management plan whose parent is that filled entry.
        /// </summary>
        public ArmResult ArmWithTrade(string planId, string entryPlanId, DateTimeOffset now, Func<Plan, string> live)
        {
            lock (_lock)
            {
                var p = Get(planId);
                var entry = Get(entryPlanId);
                if (!p.Draft.IsManage || p.Draft.Manage.ParentPlanId != entryPlanId || entry.State != PlanState.Filled || entry.Draft.Trade == null)
                    return ArmResult.Fail(PlanState.StaticIssues, "Not the management plan of a filled trade.");
                if (!PlansOn()) return PlansOffResult();
                if (p.State != PlanState.Draft) return ArmResult.Fail(PlanState.NotDraft, "Only a draft can be armed; this plan is " + p.State + ".");
                var issue = StaticChecks.Run(p.Draft, now, _config).FirstOrDefault(i => i.Severity == Issue.Error);
                if (issue != null) return ArmResult.Fail(PlanState.StaticIssues, issue.Message);
                var expiry = DefaultExpiry(p.Draft, now);
                var fail = SessionChecks(p, now, expiry, live);
                if (fail != null) return fail;
                Move(p, PlanState.Armed, null, now, PlanState.Draft);
                p.ArmedAt = now;
                p.ArmedRevision = p.Revision;
                p.ArmedBy = "trade:" + entryPlanId;
                p.ExpiresAt = expiry;
                return new ArmResult { Ok = true, Plan = p.Clone() };
            }
        }

        /// <summary>A draft the bridge made that cannot start (D-056: a trade's management): cancelled with the reason (alerts).</summary>
        public Plan CancelDraft(string planId, string reason)
        {
            lock (_lock)
            {
                var p = Get(planId);
                Move(p, PlanState.Cancelled, reason, _clock(), PlanState.Draft);
                return p.Clone();
            }
        }

        /// <summary>The trader's Continue click on a held plan (D-023): the same checks as Arm, then armed again.</summary>
        public ArmResult Continue(string planId, DateTimeOffset now, Func<Plan, string> live)
        {
            lock (_lock)
            {
                var p = Get(planId);
                if (!PlansOn()) return PlansOffResult();
                if (p.State != PlanState.Held) return ArmResult.Fail(NotHeld, "Only a held plan can continue; this plan is " + p.State + ".");
                var issue = StaticChecks.Run(p.Draft, now, _config).FirstOrDefault(i => i.Severity == Issue.Error && i.Code != Issue.ExpiryPast);
                if (issue != null) return ArmResult.Fail(PlanState.StaticIssues, issue.Message);
                var fail = SessionChecks(p, now, p.ExpiresAt, live);
                if (fail != null) return fail;
                Move(p, PlanState.Armed, null, now, PlanState.Held);
                p.ResumedAt = now;
                return new ArmResult { Ok = true, Plan = p.Clone() };
            }
        }

        /// <summary>A3 (not in the no-trade window, expiry more than 1 min ahead and not after the next cutoff), A7, then A4–A6.</summary>
        private ArmResult SessionChecks(Plan p, DateTimeOffset now, DateTimeOffset expiry, Func<Plan, string> live)
        {
            var a11 = OneManagerRule(p);
            if (a11 != null) return a11;
            if (p.Draft.IsManage)
            {
                // PLANS.md §9.1/§9.6: no session cutoff for a management plan (it works until the position is flat, ≤ 7 days).
                if (expiry <= now + MinExpiryAhead) return ArmResult.Fail(PlanState.ExpiryTooSoon, "The plan expires in less than a minute.");
                var armedHere = _plans.Count(x => x != p && x.Draft.Account == p.Draft.Account && (x.State == PlanState.Armed || x.State == PlanState.Held));
                if (armedHere >= MaxArmedPerAccount) return ArmResult.Fail(PlanState.TooManyArmed, "At most " + MaxArmedPerAccount + " armed plans per account.");
                var liveFailure = live != null ? live(p.Clone()) : null;
                return liveFailure != null ? LiveRefusal(liveFailure) : null;
            }
            if (SessionClock.InNoTradeWindow(now, _config))
                return ArmResult.Fail(PlanState.NoTradeWindow, "Nothing can be armed between " + _config.NoTradeFrom + " and " + _config.NoTradeTo + " New York (D-021).");
            if (expiry <= now + MinExpiryAhead) return ArmResult.Fail(PlanState.ExpiryTooSoon, "The plan expires in less than a minute.");
            if (expiry > SessionClock.NextCutoff(now, _config))
                return ArmResult.Fail(PlanState.ExpiryOutOfSession, "The plan would outlive the next " + _config.NoTradeFrom + " cutoff (D-021).");
            int armed = _plans.Count(x => x != p && x.Draft.Account == p.Draft.Account && (x.State == PlanState.Armed || x.State == PlanState.Held));
            if (armed >= MaxArmedPerAccount) return ArmResult.Fail(PlanState.TooManyArmed, "At most " + MaxArmedPerAccount + " armed plans per account.");
            var liveFail = live != null ? live(p.Clone()) : null;
            if (liveFail != null) return LiveRefusal(liveFail);
            return null;
        }

        /// <summary>The refusal for a failing live hook (A4–A6, A13): its code, and the sentence it gave or the plain "Check failed".</summary>
        private static ArmResult LiveRefusal(string failure)
        {
            string code, message;
            ArmChecks.SplitFailure(failure, out code, out message);
            return ArmResult.Fail(code, message);
        }

        /// <summary>
        /// A11 (PLANS.md §9.7): one armed management plan per account + instrument, and no management plan while an entry or
        /// scale-in plan is armed or triggered there (and the reverse): the other plan would change the position under it.
        /// </summary>
        private ArmResult OneManagerRule(Plan p)
        {
            var d = p.Draft;
            Func<Plan, bool> live = x => x != p && x.Draft.Account == d.Account && x.Draft.Instrument == d.Instrument
                && (x.State == PlanState.Armed || x.State == PlanState.Held || x.State == PlanState.Triggered);
            if (d.IsManage)
            {
                if (_plans.Any(x => live(x) && x.Draft.IsManage))
                    return ArmResult.Fail(PlanState.ManagerBusy, "Another management plan is armed on this account and instrument.");
                if (_plans.Any(x => live(x) && (x.Draft.Intent == PlanDraft.IntentEntry || x.Draft.Intent == PlanDraft.IntentScaleIn)))
                    return ArmResult.Fail(PlanState.ManagerBusy, "An entry or scale-in plan is armed on this account and instrument: it would change the position under the management plan.");
            }
            else if ((d.Intent == PlanDraft.IntentEntry || d.Intent == PlanDraft.IntentScaleIn) && _plans.Any(x => live(x) && x.Draft.IsManage))
                return ArmResult.Fail(PlanState.ManagerBusy, "A management plan is armed on this account and instrument: disarm it first.");
            return null;
        }

        /// <summary>The draft's expiry, or the default: the next 16:00 cutoff for trade plans, 7 days for a management plan.</summary>
        private DateTimeOffset DefaultExpiry(PlanDraft d, DateTimeOffset now)
        {
            if (d.ExpiresAt.HasValue) return d.ExpiresAt.Value;
            return d.IsManage ? now + StaticChecks.ManageMaxLife : SessionClock.NextCutoff(now, _config);
        }

        // ---- reject (window only, D-056) ----

        /// <summary>
        /// The trader's Reject click on a draft: it ends cancelled REJECTED_IN_WINDOW and can never be armed. With
        /// <paramref name="reason"/> = <see cref="PlanState.RejectedByAgent"/> it is reject_draft, on the trader's words (D-062).
        /// </summary>
        public Plan Reject(string planId, string reason = PlanState.RejectedInWindow)
        {
            lock (_lock)
            {
                var p = Get(planId);
                if (p.State != PlanState.Draft) throw NotEditable(p);
                Move(p, PlanState.Cancelled, reason, _clock(), PlanState.Draft);
                return p.Clone();
            }
        }

        // ---- disarm ----

        /// <summary>The trader's Disarm click (armed or held).</summary>
        public Plan Disarm(string planId)
        {
            lock (_lock)
            {
                var p = Get(planId);
                Move(p, PlanState.Disarmed, PlanState.DisarmedInWindow, _clock(), PlanState.Armed, PlanState.Held);
                return p.Clone();
            }
        }

        /// <summary>
        /// The Plans switch went off (D-039): every armed and held plan on every account → disarmed DISARMED_ALL.
        /// Triggered plans are left alone so the engine still places their stop. Returns the plans moved.
        /// </summary>
        public IList<Plan> DisarmAll(DateTimeOffset now)
        {
            lock (_lock)
            {
                var moved = new List<Plan>();
                foreach (var p in _plans)
                {
                    if (p.State != PlanState.Armed && p.State != PlanState.Held) continue;
                    Move(p, PlanState.Disarmed, PlanState.DisarmedAll, now, PlanState.Armed, PlanState.Held);
                    moved.Add(p.Clone());
                }
                return moved;
            }
        }

        /// <summary>
        /// T-120, DESIGN §9.2 step 2: the account reached its daily loss limit → every armed and held plan on that account
        /// → disarmed DAILY_LOSS_LIMIT. Triggered plans are not touched (their stop must still be placed). Returns them.
        /// </summary>
        public IList<Plan> DisarmAccount(string account, DateTimeOffset now, string reason = PlanState.DailyLossLimit)
        {
            lock (_lock)
            {
                var moved = new List<Plan>();
                foreach (var p in _plans)
                {
                    if (p.Draft.Account != account || (p.State != PlanState.Armed && p.State != PlanState.Held)) continue;
                    Move(p, PlanState.Disarmed, reason, now, PlanState.Armed, PlanState.Held);
                    moved.Add(p.Clone());
                }
                return moved;
            }
        }

        private static ArmResult PlansOffResult()
        {
            return ArmResult.Fail(PlanState.PlansOff, "Plans are switched off (Agent Bridge > Controls). Switch them on first.");
        }

        /// <summary>
        /// D-040: the agent disarms one plan in one call, when the trader asks in chat: armed or held → disarmed
        /// DISARMED_BY_AGENT. Any other state → PLAN_NOT_EDITABLE, nothing changed. Disarming can miss a trade but cannot open one.
        /// </summary>
        public Plan DisarmByAgent(string planId, DateTimeOffset now)
        {
            lock (_lock)
            {
                var p = Get(planId);
                if (p.State != PlanState.Armed && p.State != PlanState.Held)
                    throw new BridgeException(ErrorCode.PlanNotEditable, "Only an armed or held plan can be disarmed; " + planId + " is " + p.State + ". Nothing was changed.",
                        JsonValue.NewObject().Add("state", JsonValue.String(p.State)));
                Move(p, PlanState.Disarmed, PlanState.DisarmedByAgent, now, PlanState.Armed, PlanState.Held);
                return p.Clone();
            }
        }

        // ---- archive (window only, D-044) ----

        /// <summary>The trader's Archive: ended plans only (a draft, armed, held or triggered plan is left alone). Returns those archived.</summary>
        public IList<Plan> Archive(IEnumerable<string> planIds, DateTimeOffset now)
        {
            lock (_lock)
            {
                var ids = new HashSet<string>(planIds ?? Enumerable.Empty<string>(), StringComparer.Ordinal);
                var done = new List<Plan>();
                foreach (var p in _plans)
                {
                    if (!ids.Contains(p.PlanId) || !PlanState.IsEnded(p.State) || p.ArchivedAt.HasValue) continue;
                    p.ArchivedAt = now;
                    done.Add(p.Clone());
                }
                return done;
            }
        }

        /// <summary>"Archive all ended": every ended plan not archived yet.</summary>
        public IList<Plan> ArchiveAllEnded(DateTimeOffset now)
        {
            List<string> ids;
            lock (_lock) ids = _plans.Where(p => PlanState.IsEnded(p.State) && !p.ArchivedAt.HasValue).Select(p => p.PlanId).ToList();
            return Archive(ids, now);
        }

        /// <summary>"Clear archive": the archived plans are deleted for good. Returns how many.</summary>
        public int ClearArchive()
        {
            lock (_lock) return _plans.RemoveAll(p => p.ArchivedAt.HasValue);
        }

        // ---- engine transitions ----

        /// <summary>Every armed or held plan whose expiry passed, or all of them once the no-trade window starts (D-021).</summary>
        public IList<Plan> ExpireForSession(DateTimeOffset now)
        {
            lock (_lock)
            {
                var ended = new List<Plan>();
                bool cutoff = SessionClock.InNoTradeWindow(now, _config);
                foreach (var p in _plans.Where(x => x.State == PlanState.Armed || x.State == PlanState.Held).ToList())
                {
                    if (now >= p.ExpiresAt) Move(p, PlanState.Expired, PlanState.ExpiredAtTime, now, PlanState.Armed, PlanState.Held);
                    else if (cutoff && !p.Draft.IsManage) Move(p, PlanState.Expired, PlanState.SessionCutoff, now, PlanState.Armed, PlanState.Held);
                    else continue;
                    ended.Add(p.Clone());
                }
                return ended;
            }
        }

        /// <summary>
        /// D-057: expiry with each plan's own clock. A plan that is not in the map is left alone here (the 1-second timer
        /// expires every plan on the real clock, which can only be early for a Playback plan, never late).
        /// </summary>
        public IList<Plan> ExpireForSession(IDictionary<string, DateTimeOffset> nowByPlan)
        {
            lock (_lock)
            {
                var ended = new List<Plan>();
                foreach (var p in _plans.Where(x => (x.State == PlanState.Armed || x.State == PlanState.Held) && nowByPlan.ContainsKey(x.PlanId)).ToList())
                {
                    var now = nowByPlan[p.PlanId];
                    if (now >= p.ExpiresAt) Move(p, PlanState.Expired, PlanState.ExpiredAtTime, now, PlanState.Armed, PlanState.Held);
                    else if (SessionClock.InNoTradeWindow(now, _config) && !p.Draft.IsManage) Move(p, PlanState.Expired, PlanState.SessionCutoff, now, PlanState.Armed, PlanState.Held);
                    else continue;
                    ended.Add(p.Clone());
                }
                return ended;
            }
        }

        /// <summary>Armed → held on a data drop or a reconnect reload (D-023). Already held: unchanged.</summary>
        public Plan Hold(string planId, string reason)
        {
            if (reason != PlanState.DataDropped && reason != PlanState.ChartReloaded && reason != PlanState.PositionChanged && reason != PlanState.OrdersChanged)
                throw new ArgumentException("reason");
            lock (_lock)
            {
                var p = Get(planId);
                if (p.State != PlanState.Held) Move(p, PlanState.Held, reason, _clock(), PlanState.Armed);
                return p.Clone();
            }
        }

        /// <summary>
        /// Armed → triggered. T-140: <paramref name="triggerBarTime"/> is also the plan's triggerBarClose stamp and
        /// <paramref name="firedAt"/> (the plan clock, read when the engine decided) its firedAt stamp.
        /// </summary>
        public Plan MarkTriggered(string planId, DateTimeOffset? triggerBarTime = null, DateTimeOffset? firedAt = null)
        {
            lock (_lock)
            {
                var p = Get(planId);
                Move(p, PlanState.Triggered, null, _clock(), PlanState.Armed);
                if (triggerBarTime.HasValue)
                {
                    p.Result = new PlanResult { TriggerBarTime = triggerBarTime };
                    p.Timing.Stamp(PlanStage.TriggerBarClose, triggerBarTime.Value);
                }
                if (firedAt.HasValue) p.Timing.Stamp(PlanStage.Fired, firedAt.Value);
                return p.Clone();
            }
        }

        /// <summary>
        /// T-140: one latency stamp on a plan in any state (the dry-run stamp lands just before its cancel, the fill stamps
        /// just before its end). Set once: the first value stays, so a stamp never moves, forward or back. It is not a state
        /// move: no state, no UpdatedAt, no history entry, and it sends nothing. True when this call set it.
        /// </summary>
        public bool Stamp(string planId, PlanStage stage, DateTimeOffset at)
        {
            lock (_lock) return Get(planId).Timing.Stamp(stage, at);
        }

        /// <summary>
        /// T-140: which clock this plan's plan-clock stamps are on (armedAt, the bar close, firedAt), noted right after the arm
        /// from the clock reading the arm used. Set once: the first known kind stays. In plans.json only, not on the wire. Not a
        /// state move. True when this call set it.
        /// </summary>
        /// <summary>D-060: an armed plan's armedBy, e.g. "ultra" when the bridge armed it under the trader's Ultra switch.</summary>
        public void SetArmedBy(string planId, string by)
        {
            lock (_lock) { var p = Get(planId); if (p.State == PlanState.Armed) p.ArmedBy = by; }
        }

        public bool NoteClock(string planId, PlanClockKind kind)
        {
            lock (_lock) return Get(planId).Timing.NoteClock(kind);
        }

        public Plan MarkFilled(string planId, PlanResult result)
        {
            lock (_lock)
            {
                var p = Get(planId);
                Move(p, PlanState.Filled, null, _clock(), PlanState.Triggered);
                p.Result = result;
                return p.Clone();
            }
        }

        /// <summary>Armed → cancelled with a check code; held → cancelled only when its chart is lost (D-016).</summary>
        public Plan MarkCancelled(string planId, string reason)
        {
            if (string.IsNullOrEmpty(reason)) throw new ArgumentException("reason");
            lock (_lock)
            {
                var p = Get(planId);
                if (reason == PlanState.HostChartLost) Move(p, PlanState.Cancelled, reason, _clock(), PlanState.Armed, PlanState.Held);
                else Move(p, PlanState.Cancelled, reason, _clock(), PlanState.Armed);
                return p.Clone();
            }
        }

        public Plan MarkExpired(string planId)
        {
            lock (_lock)
            {
                var p = Get(planId);
                Move(p, PlanState.Expired, PlanState.ExpiredAtTime, _clock(), PlanState.Armed, PlanState.Held);
                return p.Clone();
            }
        }

        public Plan MarkFailed(string planId, string reason)
        {
            if (string.IsNullOrEmpty(reason)) throw new ArgumentException("reason");
            lock (_lock)
            {
                var p = Get(planId);
                if (p.Draft.IsManage) Move(p, PlanState.Failed, reason, _clock(), PlanState.Armed, PlanState.Held);
                else Move(p, PlanState.Failed, reason, _clock(), PlanState.Triggered);
                p.ActionInProgress = null;
                return p.Clone();
            }
        }

        /// <summary>A management plan ended normally (PLANS.md §9.6): the position is flat, or exit_all closed it.</summary>
        public Plan MarkCompleted(string planId, string reason)
        {
            lock (_lock)
            {
                var p = Get(planId);
                Move(p, PlanState.Completed, reason, _clock(), PlanState.Armed, PlanState.Held);
                p.ActionInProgress = null;
                return p.Clone();
            }
        }

        /// <summary>One management action, logged on the plan (<c>actions[]</c> in get_plan, at most the last 50).</summary>
        public Plan RecordAction(string planId, PlanAction action)
        {
            lock (_lock)
            {
                var p = Get(planId);
                p.Actions.Add(action);
                while (p.Actions.Count > Plan.MaxActions) p.Actions.RemoveAt(0);
                p.UpdatedAt = _clock();
                return p.Clone();
            }
        }

        /// <summary>
        /// §9.4 step 0 / §9.6: an order action of a management plan is in progress (text = what it is changing, with the
        /// orders' original qty and price), or null when it finished. Saved with plans.json: a restart that finds it fails the
        /// plan INTERRUPTED with that text in the alert.
        /// </summary>
        public void SetActionInProgress(string planId, string text)
        {
            lock (_lock) Get(planId).ActionInProgress = text;
        }

        public void SetLastCheck(string planId, JsonValue check)
        {
            lock (_lock) Get(planId).LastCheck = check;
        }

        /// <summary>
        /// At AddOn start (PLANS.md §8): armed and held → disarmed BRIDGE_RESTARTED, triggered → failed INTERRUPTED. A restart
        /// never re-arms anything. Returns those plans for the one alert, and prunes plans that ended over 30 days ago.
        /// </summary>
        public IList<Plan> OnStartup()
        {
            lock (_lock)
            {
                var now = _clock();
                var hit = new List<Plan>();
                foreach (var p in _plans)
                {
                    if (p.ActionInProgress != null && (p.State == PlanState.Armed || p.State == PlanState.Held))
                        Move(p, PlanState.Failed, PlanState.Interrupted, now, p.State);   // §9.6: a restart in the middle of an action
                    else if (p.State == PlanState.Armed || p.State == PlanState.Held) Move(p, PlanState.Disarmed, PlanState.BridgeRestarted, now, p.State);
                    else if (p.State == PlanState.Triggered) Move(p, PlanState.Failed, PlanState.Interrupted, now, PlanState.Triggered);
                    else continue;
                    hit.Add(p.Clone());
                }
                PruneLocked(now);
                return hit;
            }
        }

        public int Prune() { lock (_lock) return PruneLocked(_clock()); }

        private int PruneLocked(DateTimeOffset now)
        {
            return _plans.RemoveAll(p => PlanState.IsEnded(p.State) && now - p.UpdatedAt > KeepEnded);
        }

        // ---- helpers ----

        private Plan Get(string planId)
        {
            var p = _plans.FirstOrDefault(x => x.PlanId == planId);
            if (p == null)
                throw new BridgeException(ErrorCode.PlanNotFound, "No plan '" + planId + "'. Call list_plans.",
                    JsonValue.NewObject().Add("planId", JsonValue.String(planId)));
            return p;
        }

        private static void Move(Plan p, string to, string reason, DateTimeOffset at, params string[] from)
        {
            if (Array.IndexOf(from, p.State) < 0)
                throw new InvalidOperationException("Plan " + p.PlanId + ": " + p.State + " → " + to + " is not allowed.");
            p.State = to;
            p.StateReason = reason;
            p.UpdatedAt = at;
            p.History.Add(new PlanHistoryEntry { Time = at, State = to, Reason = reason });
        }

        private static BridgeException NotEditable(Plan p)
        {
            return new BridgeException(ErrorCode.PlanNotEditable, "Plan " + p.PlanId + " is " + p.State + "; only drafts can be changed.",
                JsonValue.NewObject().Add("state", JsonValue.String(p.State)));
        }

        internal static string Summary(Plan p)
        {
            var d = p.Draft;
            if (d.IsManage) return d.Name + " · manage " + d.Side + " " + d.ExpectedPosition.Qty + " · " + d.Account + " · " + d.Instrument + " · " + d.Manage.Rules.Count + " rule(s)";
            return d.Name + " · " + d.Side + " · " + d.Account + " · " + d.Instrument + " · trigger: " + d.Trigger.Describe();
        }

        // ---- persistence (plans.json, API.md §8) ----

        public string ToJson()
        {
            lock (_lock)
                return JsonWriter.Serialize(J.Obj().Add("version", J.I(1)).Add("next", J.I(_next)).Add("plans", J.Arr(_plans.Select(p => p.ToStore()))), true);
        }

        public static PlanStore Parse(string text, BridgeConfig config = null, Func<DateTimeOffset> clock = null)
        {
            var o = BridgeJson.Parse(text);
            if (o.Kind != JsonKind.Object) throw new ArgumentException("plans.json must be a JSON object");
            o.EnsureOnly("version", "next", "plans");
            if (o.GetInt("version") != 1) throw new ArgumentException("unknown plans.json version");
            var s = new PlanStore(config, clock) { _next = o.GetInt("next") };
            foreach (var item in o.Get("plans").Items)
            {
                var p = Plan.FromStore(item);
                if (s._plans.Any(x => x.PlanId == p.PlanId)) throw new ArgumentException("duplicate planId " + p.PlanId);
                s._plans.Add(p);
            }
            return s;
        }

        public void Save(string dir) { AtomicFile.WriteAllText(Path.Combine(dir, FileName), ToJson()); }

        /// <summary>Loads plans.json (missing = empty). A bad file is renamed plans.corrupt-&lt;timestamp&gt;.json, with a warning.</summary>
        public static PlanStore Load(string dir, out string warning, BridgeConfig config = null, Func<DateTimeOffset> clock = null)
        {
            warning = null;
            var path = Path.Combine(dir, FileName);
            if (!File.Exists(path)) return new PlanStore(config, clock);
            try
            {
                return Parse(File.ReadAllText(path), config, clock);
            }
            catch (Exception ex) when (ex is JsonParseException || ex is JsonFieldException || ex is ArgumentException
                                       || ex is FormatException || ex is InvalidOperationException || ex is BridgeException)
            {
                var stamp = DateTime.Now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
                var corrupt = Path.Combine(dir, "plans.corrupt-" + stamp + ".json");
                File.Move(path, corrupt);
                warning = "plans.json was invalid (" + ex.Message + "). It was renamed to " + Path.GetFileName(corrupt) + " and the plans start empty.";
                return new PlanStore(config, clock);
            }
        }
    }
}
