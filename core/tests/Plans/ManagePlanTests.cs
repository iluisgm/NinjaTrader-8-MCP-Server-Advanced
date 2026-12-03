using System;
using System.IO;
using System.Linq;
using AgentBridge.Core.Json;
using AgentBridge.Core.Plans;
using Xunit;

namespace AgentBridge.Core.Tests.Plans
{
    /// <summary>
    /// T-086: management plans as plans — parsed by PlanParser.Parse, stored and armed by PlanStore, the A11 lock, no
    /// session cutoff, completed, the actions log, the action-in-progress marker and the restart rule (PLANS.md §9).
    /// Clock: Friday 2026-09-25 09:40 New York.
    /// </summary>
    public class ManagePlanTests
    {
        private DateTimeOffset now = new DateTimeOffset(2026, 9, 25, 9, 40, 0, TimeSpan.FromHours(-4));

        private PlanStore NewStore() { return new PlanStore(null, () => now); }

        private const string Body = "{ 'name': 'trail the short', 'intent': 'manage', 'position': { 'account': 'Sim101', 'instrument': 'MNQ 12-26' }, "
            + "'hostChartId': 'c2', 'expectedPosition': { 'side': 'short', 'qty': 2 }, "
            + "'rules': [ { 'scale_out': { 'fraction': 0.5 }, 'after': { 'touch': 'at_or_below', 'level': { 'r': 2 } } }, "
            + "{ 'trail_stop': { 'bar': { 'extreme_of_last': 3 }, 'extreme': 'auto', 'offsetTicks': 1, 'every': 3 }, 'after': { 'touch': 'at_or_below', 'level': { 'r': 3 } } } ] }";

        private static PlanDraft Parse(string body)
        {
            var r = PlanParser.Parse(BridgeJson.Parse(body.Replace('\'', '"')));
            Assert.True(r.Ok, string.Join("; ", r.Issues));
            return r.Draft;
        }

        private static PlanDraft Entry()
        {
            var v = BridgeJson.Parse(File.ReadAllText(Path.Combine(RepoPaths.Vectors("plans"), "valid", "a-uc6-short-trend-break.json"))).Get("draft");
            var o = JsonValue.NewObject();
            foreach (var kv in v.Properties) if (kv.Key != "expiresAt") o.Add(kv.Key, kv.Value);
            return PlanParser.Parse(o).Draft;
        }

        private static readonly Func<Plan, string> LiveOk = p => null;

        [Fact]
        public void ParseCarriesTheSharedFields()
        {
            var d = Parse(Body);
            Assert.True(d.IsManage);
            Assert.Equal(PlanDraft.IntentManage, d.Intent);
            Assert.Equal(("Sim101", "MNQ 12-26", "c2", "short"), (d.Account, d.Instrument, d.HostChartId, d.Side));
            Assert.Equal(2, d.ExpectedPosition.Qty);
            Assert.Equal(2, d.Manage.Rules.Count);
            Assert.Empty(StaticChecks.Run(d, now, null));
        }

        [Fact]
        public void TheJsonRoundTripsToTheSameHash()
        {
            var d = Parse(Body);
            var again = PlanParser.Parse(d.ToJson());
            Assert.True(again.Ok, string.Join("; ", again.Issues));
            Assert.Equal(d.Hash(), again.Draft.Hash());
            Assert.Equal("manage", d.ToJson().GetString("intent"));
        }

        [Fact]
        public void AParentOnlyDraftTakesTheParentsAccount()
        {
            var s = NewStore();
            var entry = s.CreateDraft(Entry());
            var d = Parse("{ 'name': 'm', 'intent': 'manage', 'parentPlanId': '" + entry.PlanId + "', 'hostChartId': 'c2', "
                + "'expectedPosition': { 'side': 'short', 'qty': 1 }, 'rules': [ { 'breakeven': {} } ] }");
            Assert.Null(d.Account);
            LiveChecks.ResolveParent(d, s.Find);
            Assert.Equal(("Sim101", "MNQ 12-26"), (d.Account, d.Instrument));
            Assert.Equal("Sim101", d.ToJson().Get("position").GetString("account"));   // stored with the position
            Assert.Equal(d.Hash(), PlanParser.Parse(d.ToJson()).Draft.Hash());
        }

        [Fact]
        public void ExpiryDefaultsToSevenDaysAndIsCappedThere()
        {
            var p = NewStore().CreateDraft(Parse(Body));
            Assert.Equal(now + TimeSpan.FromDays(7), p.ExpiresAt);
            var far = Parse(Body.Replace("'rules'", "'expiresAt': '2026-10-09T09:00:00Z', 'rules'"));
            Assert.Contains(StaticChecks.Run(far, now, null), i => i.Path == "expiresAt");
        }

        [Fact]
        public void ArmIgnoresTheSessionCutoffAndSoDoesExpiry()
        {
            var s = NewStore();
            var p = s.CreateDraft(Parse(Body));
            var r = s.Arm(p.PlanId, p.Revision, p.Hash, now, LiveOk);
            Assert.True(r.Ok, r.Code + ": " + r.Message);
            now = new DateTimeOffset(2026, 9, 25, 16, 30, 0, TimeSpan.FromHours(-4));   // inside the no-trade window
            Assert.Empty(s.ExpireForSession(now));
            Assert.Equal(PlanState.Armed, s.Find(p.PlanId).State);
        }

        [Fact]
        public void A11_OneManagerAndNoEntryUnderIt()
        {
            var s = NewStore();
            var entry = s.CreateDraft(Entry());
            Assert.True(s.Arm(entry.PlanId, entry.Revision, entry.Hash, now, LiveOk).Ok);
            var m = s.CreateDraft(Parse(Body));
            var r = s.Arm(m.PlanId, m.Revision, m.Hash, now, LiveOk);
            Assert.Equal(PlanState.ManagerBusy, r.Code);   // an entry plan is armed there

            s.Disarm(entry.PlanId);
            Assert.True(s.Arm(m.PlanId, m.Revision, m.Hash, now, LiveOk).Ok);
            var second = s.CreateDraft(Parse(Body));
            Assert.Equal(PlanState.ManagerBusy, s.Arm(second.PlanId, second.Revision, second.Hash, now, LiveOk).Code);   // one manager
            var entry2 = s.CreateDraft(Entry());
            Assert.Equal(PlanState.ManagerBusy, s.Arm(entry2.PlanId, entry2.Revision, entry2.Hash, now, LiveOk).Code);   // the reverse
        }

        [Fact]
        public void CompletedActionsAndHolds()
        {
            var s = NewStore();
            var p = s.CreateDraft(Parse(Body));
            s.Arm(p.PlanId, p.Revision, p.Hash, now, LiveOk);
            s.RecordAction(p.PlanId, new PlanAction { Time = now, BarTime = now, Rule = 1, Kind = "move_stop", Text = "stop 100 → 99", Dry = true });
            var held = s.Hold(p.PlanId, PlanState.OrdersChanged);
            Assert.Equal((PlanState.Held, PlanState.OrdersChanged), (held.State, held.StateReason));
            Assert.True(PlanState.NeedsAlert(PlanState.Held, PlanState.OrdersChanged));
            var done = s.MarkCompleted(p.PlanId, PlanState.PositionFlat);
            Assert.Equal(PlanState.Completed, done.State);
            Assert.True(PlanState.IsEnded(PlanState.Completed));
            Assert.False(PlanState.NeedsAlert(PlanState.Completed, PlanState.PositionFlat));
            var json = done.ToJson(null);
            Assert.Equal("move_stop", json.Get("actions").Items.Single().GetString("kind"));
        }

        [Fact]
        public void ActionsAndTheMarkerSurviveTheFileAndARestartFailsTheInterruptedPlan()
        {
            var s = NewStore();
            var p = s.CreateDraft(Parse(Body));
            s.Arm(p.PlanId, p.Revision, p.Hash, now, LiveOk);
            s.RecordAction(p.PlanId, new PlanAction { Time = now, Kind = "scale_out", Text = "resize 2 → 1, then exit 1" });
            s.SetActionInProgress(p.PlanId, "scale-out: stop 111 qty 2 → 1 @ 20150");
            var loaded = PlanStore.Parse(s.ToJson(), null, () => now);
            var q = loaded.Find(p.PlanId);
            Assert.Single(q.Actions);
            Assert.Equal("scale-out: stop 111 qty 2 → 1 @ 20150", q.ActionInProgress);
            var hit = loaded.OnStartup().Single();
            Assert.Equal((PlanState.Failed, PlanState.Interrupted), (hit.State, hit.StateReason));
            Assert.Equal("scale-out: stop 111 qty 2 → 1 @ 20150", hit.ActionInProgress);   // for the alert

            var t = NewStore();
            var m = t.CreateDraft(Parse(Body));
            t.Arm(m.PlanId, m.Revision, m.Hash, now, LiveOk);
            var plain = PlanStore.Parse(t.ToJson(), null, () => now).OnStartup().Single();
            Assert.Equal((PlanState.Disarmed, PlanState.BridgeRestarted), (plain.State, plain.StateReason));   // stops stay: safe
        }

        [Fact]
        public void FailedFromArmedForAManagerOnly()
        {
            var s = NewStore();
            var p = s.CreateDraft(Parse(Body));
            s.Arm(p.PlanId, p.Revision, p.Hash, now, LiveOk);
            s.SetActionInProgress(p.PlanId, "x");
            var f = s.MarkFailed(p.PlanId, "STOP_TOO_CLOSE");
            Assert.Equal(PlanState.Failed, f.State);
            Assert.Null(f.ActionInProgress);
            var e = s.CreateDraft(Entry());
            s.Arm(e.PlanId, e.Revision, e.Hash, now, LiveOk);
            Assert.Throws<InvalidOperationException>(() => s.MarkFailed(e.PlanId, "X"));   // an entry plan fails only from triggered
        }
    }
}
