using System;
using System.IO;
using System.Linq;
using AgentBridge.Core.Config;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using AgentBridge.Core.Plans;
using AgentBridge.Core.Tests.Wire;
using Xunit;

namespace AgentBridge.Core.Tests.Plans
{
    /// <summary>
    /// PlanStore (BUILD-PLAN T-072): one test per row of the PLANS.md §4.1 table (R1–R21), then the listed extras. Clock:
    /// Friday 2026-09-25, New York time (EDT, UTC−4).
    /// </summary>
    public class PlanStoreTests
    {
        private DateTimeOffset now = Ny(9, 40);
        private static DateTimeOffset Ny(int h, int m, int day = 25) { return new DateTimeOffset(2026, 9, day, h, m, 0, TimeSpan.FromHours(-4)); }

        private PlanStore NewStore(BridgeConfig c = null) { return new PlanStore(c, () => now); }

        /// <summary>A valid vector's draft, with expiresAt replaced (null = default: the next 16:00).</summary>
        private static PlanDraft Draft(string file = "a-uc6-short-trend-break.json", string expiresAt = null, string account = null)
        {
            var v = BridgeJson.Parse(File.ReadAllText(Path.Combine(RepoPaths.Vectors("plans"), "valid", file))).Get("draft");
            var o = JsonValue.NewObject();
            foreach (var kv in v.Properties)
            {
                if (kv.Key == "expiresAt") continue;
                o.Add(kv.Key, kv.Key == "account" && account != null ? JsonValue.String(account) : kv.Value);
            }
            if (expiresAt != null) o.Add("expiresAt", JsonValue.String(expiresAt));
            var r = PlanParser.Parse(o);
            Assert.True(r.Ok, string.Join("; ", r.Issues));
            return r.Draft;
        }

        private static readonly Func<Plan, string> LiveOk = p => null;

        private Plan Armed(PlanStore s, PlanDraft d = null)
        {
            var p = s.CreateDraft(d ?? Draft());
            var r = s.Arm(p.PlanId, p.Revision, p.Hash, now, LiveOk);
            Assert.True(r.Ok, r.Code + ": " + r.Message);
            return r.Plan;
        }

        private Plan Triggered(PlanStore s) { return s.MarkTriggered(Armed(s).PlanId, now); }

        private static void Fails(Action a, string code)
        {
            var ex = Assert.Throws<BridgeException>(a);
            Assert.Equal(code, ex.Error.Code);
        }

        // ---- the §4.1 table, one row each ----

        [Fact]
        public void R01_CreateMakesARevision1Draft()
        {
            var p = NewStore().CreateDraft(Draft());
            Assert.Equal(("p_0001", PlanState.Draft, 1), (p.PlanId, p.State, p.Revision));
            Assert.Equal(p.Draft.Hash(), p.Hash);
            Assert.Equal(Ny(16, 0), p.ExpiresAt);   // default: the next 16:00 New York
            Assert.Equal(PlanState.Draft, p.History.Single().State);
            Assert.False(PlanState.NeedsAlert(PlanState.Draft, null));
        }

        [Fact]
        public void R02_ReplaceBumpsTheRevisionAndHash()
        {
            var s = NewStore();
            var p = s.CreateDraft(Draft());
            var q = s.ReplaceDraft(p.PlanId, 1, Draft("b-uc7-failed-attack-long.json"));
            Assert.Equal((PlanState.Draft, 2), (q.State, q.Revision));
            Assert.NotEqual(p.Hash, q.Hash);
        }

        [Fact]
        public void R03_DeleteRemovesADraft()
        {
            var s = NewStore();
            var p = s.CreateDraft(Draft());
            s.DeleteDraft(p.PlanId);
            Assert.Null(s.Find(p.PlanId));
            Fails(() => s.DeleteDraft(p.PlanId), "PLAN_NOT_FOUND");
        }

        [Fact]
        public void R04_ArmByTheWindow()
        {
            var p = Armed(NewStore());
            Assert.Equal(PlanState.Armed, p.State);
            Assert.Equal(now, p.ArmedAt);
            Assert.Equal(1, p.ArmedRevision);
            Assert.Equal("window", p.ArmedBy);
            Assert.Equal(now, p.EvaluateAfter);
        }

        [Fact]
        public void R05_WindowDisarm()
        {
            var s = NewStore();
            var p = s.Disarm(Armed(s).PlanId);
            Assert.Equal((PlanState.Disarmed, PlanState.DisarmedInWindow), (p.State, p.StateReason));
            Assert.False(PlanState.NeedsAlert(p.State, p.StateReason));
        }

        [Fact]
        public void D062_RejectByAgentEndsADraftCancelledRejectedByAgentWithoutAnAlert()
        {
            var s = NewStore();
            var d = s.CreateDraft(Draft());
            var p = s.Reject(d.PlanId, PlanState.RejectedByAgent);
            Assert.Equal((PlanState.Cancelled, PlanState.RejectedByAgent), (p.State, p.StateReason));
            Assert.Equal("REJECTED_BY_AGENT", p.History.Last().Reason);
            Assert.False(PlanState.NeedsAlert(PlanState.Cancelled, PlanState.RejectedByAgent));
            Assert.True(PlanState.NeedsAlert(PlanState.Cancelled, PlanState.HostChartLost));   // other cancels still alert
            Fails(() => s.Reject(d.PlanId, PlanState.RejectedByAgent), "PLAN_NOT_EDITABLE");   // only drafts
            Fails(() => s.Reject(Armed(s).PlanId, PlanState.RejectedByAgent), "PLAN_NOT_EDITABLE");
        }

        [Fact]
        public void D062_FlattenDisarmsTheAccountsArmedPlansWithItsOwnReason()
        {
            var s = NewStore();
            var a = Armed(s);
            var other = Armed(s, Draft("a-uc6-short-trend-break.json", null, "Sim102"));
            var moved = s.DisarmAccount(a.Draft.Account, now, PlanState.DisarmedByCloseOut);
            Assert.Equal(new[] { a.PlanId }, moved.Select(x => x.PlanId).ToArray());
            Assert.Equal("DISARMED_BY_FLATTEN", s.Find(a.PlanId).StateReason);
            Assert.Equal(PlanState.Armed, s.Find(other.PlanId).State);
            // the daily-loss caller keeps its own default reason
            var loss = s.DisarmAccount("Sim102", now);
            Assert.Equal("DAILY_LOSS_LIMIT", s.Find(other.PlanId).StateReason);
            Assert.Single(loss);
        }

        [Fact]
        public void D056_WindowRejectEndsADraftCancelledWithoutAnAlert()
        {
            var s = NewStore();
            var d = s.CreateDraft(Draft());
            var p = s.Reject(d.PlanId);
            Assert.Equal((PlanState.Cancelled, PlanState.RejectedInWindow), (p.State, p.StateReason));
            Assert.False(PlanState.NeedsAlert(p.State, p.StateReason));
            Assert.Equal(PlanState.RejectedInWindow, p.History.Last().Reason);
            Assert.Throws<BridgeException>(() => s.Reject(d.PlanId));                    // only drafts
            Assert.Throws<BridgeException>(() => s.Reject(Armed(s).PlanId));
            Assert.False(s.Arm(d.PlanId, d.Revision, d.Hash, now, LiveOk).Ok);           // never armable again
        }

        [Fact]
        public void D056_ATradesManagementIsArmedWithItsFilledEntryOnly()
        {
            now = Ny(9, 31);
            var s = NewStore();
            var e = s.CreateDraft(Draft("l-trade-one-approval.json"));
            var m = s.CreateDraft(AgentBridge.Core.Plans.Manage.ManageDraft.FromTrade(e.Draft, e.PlanId, 1).ToPlanDraft());
            // Not yet: the entry is a draft (no click happened, no fill).
            Assert.False(s.ArmWithTrade(m.PlanId, e.PlanId, now, LiveOk).Ok);
            Assert.True(s.Arm(e.PlanId, e.Revision, e.Hash, now, LiveOk).Ok);
            s.MarkTriggered(e.PlanId);
            s.MarkFilled(e.PlanId, new PlanResult { FilledQty = 1, AvgFillPrice = 20000, StopPrice = 19990 });
            // Another plan's id cannot be used to arm it.
            var other = s.CreateDraft(Draft());
            Assert.False(s.ArmWithTrade(m.PlanId, other.PlanId, now, LiveOk).Ok);
            var r = s.ArmWithTrade(m.PlanId, e.PlanId, now, LiveOk);
            Assert.True(r.Ok, r.Code + " " + r.Message);
            Assert.Equal("trade:" + e.PlanId, r.Plan.ArmedBy);
            // A draft the bridge made that could not start ends cancelled, with an alert.
            var m2 = s.CreateDraft(AgentBridge.Core.Plans.Manage.ManageDraft.FromTrade(e.Draft, e.PlanId, 1).ToPlanDraft());
            var c = s.CancelDraft(m2.PlanId, PlanState.TradeNotStarted);
            Assert.Equal((PlanState.Cancelled, PlanState.TradeNotStarted), (c.State, c.StateReason));
            Assert.True(PlanState.NeedsAlert(c.State, c.StateReason));
        }

        [Fact]
        public void R06_AgentDisarmInOneStep()
        {
            var s = NewStore();
            var p = Armed(s);
            var d = s.DisarmByAgent(p.PlanId, now);   // D-040: no confirmation code
            Assert.Equal((PlanState.Disarmed, PlanState.DisarmedByAgent), (d.State, d.StateReason));
            Assert.Equal(PlanState.Disarmed, s.Find(p.PlanId).State);
        }

        [Fact]
        public void R07_ArmedExpiresAtItsTimeOrAtTheCutoff()
        {
            var s = NewStore();
            var p = Armed(s, Draft(expiresAt: "2026-09-25T15:00:00.000-04:00"));
            Assert.Empty(s.ExpireForSession(Ny(14, 59)));
            var e = s.ExpireForSession(Ny(15, 0)).Single();
            Assert.Equal((p.PlanId, PlanState.Expired, PlanState.ExpiredAtTime), (e.PlanId, e.State, e.StateReason));
            Assert.False(PlanState.NeedsAlert(e.State, e.StateReason));

            // The no-trade window starting also ends a plan (here: the cutoff was moved earlier in the config).
            var s2 = NewStore();
            var q = Armed(s2);
            var moved = PlanStore.Parse(s2.ToJson(), BridgeConfig.Parse("{\"session\":{\"noTradeFrom\":\"15:00\",\"noTradeTo\":\"18:00\"}}"), () => now);
            var c = moved.ExpireForSession(Ny(15, 10)).Single();
            Assert.Equal((q.PlanId, PlanState.SessionCutoff), (c.PlanId, c.StateReason));
        }

        [Fact]
        public void R08_ArmedToTriggered()
        {
            var p = Triggered(NewStore());
            Assert.Equal(PlanState.Triggered, p.State);
            Assert.Equal(now, p.Result.TriggerBarTime);
        }

        [Fact]
        public void R09_ArmedCancelledByACheck()
        {
            var s = NewStore();
            var p = s.MarkCancelled(Armed(s).PlanId, "POSITION_MISMATCH");
            Assert.Equal((PlanState.Cancelled, "POSITION_MISMATCH"), (p.State, p.StateReason));
            Assert.True(PlanState.NeedsAlert(p.State, p.StateReason));
        }

        [Fact]
        public void R10_ArmedCancelledByAnAdapterError()
        {
            var s = NewStore();
            var p = s.MarkCancelled(Armed(s).PlanId, "ADAPTER_ERROR");
            Assert.Equal("ADAPTER_ERROR", p.StateReason);
            Assert.True(PlanState.NeedsAlert(p.State, p.StateReason));
        }

        [Fact]
        public void R11_ArmedCancelledWhenTheHostChartIsLost()
        {
            var s = NewStore();
            Assert.Equal(PlanState.HostChartLost, s.MarkCancelled(Armed(s).PlanId, PlanState.HostChartLost).StateReason);
        }

        [Fact]
        public void R12_ArmedHeldOnDataDropOrReconnectReload()
        {
            var s = NewStore();
            var a = s.Hold(Armed(s).PlanId, PlanState.DataDropped);
            var b = s.Hold(Armed(s).PlanId, PlanState.ChartReloaded);
            Assert.Equal((PlanState.Held, PlanState.DataDropped), (a.State, a.StateReason));
            Assert.Equal((PlanState.Held, PlanState.ChartReloaded), (b.State, b.StateReason));
            Assert.True(PlanState.NeedsAlert(PlanState.Held, PlanState.DataDropped));
        }

        [Fact]
        public void R13_HeldBackToArmedOnlyThroughContinue()
        {
            var s = NewStore();
            var p = s.Hold(Armed(s).PlanId, PlanState.DataDropped);
            Assert.Equal(PlanState.Held, s.Hold(p.PlanId, PlanState.ChartReloaded).State);   // a second hold changes nothing
            now = now.AddMinutes(2);
            var r = s.Continue(p.PlanId, now, LiveOk);
            Assert.True(r.Ok, r.Code);
            Assert.Equal(PlanState.Armed, r.Plan.State);
            Assert.Equal(now, r.Plan.EvaluateAfter);   // only bars after Continue may trigger
            Assert.Equal(PlanStore.NotHeld, s.Continue(p.PlanId, now, LiveOk).Code);
        }

        [Fact]
        public void R14_HeldDisarmedByTheWindowOrTheAgent()
        {
            var s = NewStore();
            var a = s.Hold(Armed(s).PlanId, PlanState.DataDropped);
            Assert.Equal(PlanState.DisarmedInWindow, s.Disarm(a.PlanId).StateReason);
            var b = s.Hold(Armed(s).PlanId, PlanState.DataDropped);
            Assert.Equal(PlanState.DisarmedByAgent, s.DisarmByAgent(b.PlanId, now).StateReason);
        }

        [Fact]
        public void R15_HeldExpires()
        {
            var s = NewStore();
            var p = s.Hold(Armed(s).PlanId, PlanState.DataDropped);
            Assert.Equal(PlanState.Expired, s.ExpireForSession(Ny(16, 0)).Single(x => x.PlanId == p.PlanId).State);
        }

        [Fact]
        public void R16_HeldCancelledOnlyWhenTheChartIsLost()
        {
            var s = NewStore();
            var p = s.Hold(Armed(s).PlanId, PlanState.DataDropped);
            Assert.Throws<InvalidOperationException>(() => s.MarkCancelled(p.PlanId, "POSITION_MISMATCH"));
            Assert.Equal(PlanState.Cancelled, s.MarkCancelled(p.PlanId, PlanState.HostChartLost).State);
        }

        [Fact]
        public void R17_RestartDisarmsArmedAndHeldPlans()
        {
            var s = NewStore();
            var a = Armed(s);
            var h = s.Hold(Armed(s).PlanId, PlanState.DataDropped);
            var hit = s.OnStartup();
            Assert.Equal(new[] { a.PlanId, h.PlanId }, hit.Select(p => p.PlanId).ToArray());
            Assert.All(hit, p => Assert.Equal((PlanState.Disarmed, PlanState.BridgeRestarted), (p.State, p.StateReason)));
            Assert.True(PlanState.NeedsAlert(PlanState.Disarmed, PlanState.BridgeRestarted));
        }

        [Fact]
        public void R18_TriggeredToFilled()
        {
            var s = NewStore();
            var p = Triggered(s);
            var f = s.MarkFilled(p.PlanId, new PlanResult { EntryOrderId = "e1", StopOrderId = "s1", FilledQty = 1, AvgFillPrice = 20100, StopPrice = 20131.25, RiskUsd = 62.5 });
            Assert.Equal(PlanState.Filled, f.State);
            Assert.Equal(1, f.Result.FilledQty);
            Assert.False(PlanState.NeedsAlert(f.State, null));
        }

        [Fact]
        public void R19_TriggeredEntryRejected()
        {
            var s = NewStore();
            var f = s.MarkFailed(Triggered(s).PlanId, PlanState.EntryRejected);
            Assert.Equal((PlanState.Failed, PlanState.EntryRejected), (f.State, f.StateReason));
            Assert.True(PlanState.NeedsAlert(f.State, f.StateReason));
        }

        [Fact]
        public void R20_TriggeredStopRejectedOrUnplaceable()
        {
            var s = NewStore();
            Assert.Equal(PlanState.StopRejected, s.MarkFailed(Triggered(s).PlanId, PlanState.StopRejected).StateReason);
            Assert.Equal(PlanState.StopUnplaceable, s.MarkFailed(Triggered(s).PlanId, PlanState.StopUnplaceable).StateReason);
        }

        [Fact]
        public void R21_RestartWhileTriggeredFailsInterrupted()
        {
            var s = NewStore();
            var p = Triggered(s);
            var hit = s.OnStartup().Single();
            Assert.Equal((p.PlanId, PlanState.Failed, PlanState.Interrupted), (hit.PlanId, hit.State, hit.StateReason));
        }

        [Fact]
        public void DryRunCancelIsSilent()
        {
            var s = NewStore();
            var p = s.MarkCancelled(Armed(s).PlanId, PlanState.DryRunWouldEnter);
            Assert.False(PlanState.NeedsAlert(p.State, p.StateReason));
        }

        // ---- extras from the acceptance ----

        [Fact]
        public void AnEditAfterArmingIsNotEditable()
        {
            var s = NewStore();
            var p = Armed(s);
            Fails(() => s.ReplaceDraft(p.PlanId, 1, Draft()), "PLAN_NOT_EDITABLE");
            Fails(() => s.DeleteDraft(p.PlanId), "PLAN_NOT_EDITABLE");
        }

        [Fact]
        public void AStaleRevisionIsAMismatch()
        {
            var s = NewStore();
            var p = s.CreateDraft(Draft());
            s.ReplaceDraft(p.PlanId, 1, Draft("b-uc7-failed-attack-long.json"));
            Fails(() => s.ReplaceDraft(p.PlanId, 1, Draft()), "REVISION_MISMATCH");
        }

        [Fact]
        public void ArmingWithAStaleHashOrRevisionFails()
        {
            var s = NewStore();
            var p = s.CreateDraft(Draft());
            var q = s.ReplaceDraft(p.PlanId, 1, Draft("b-uc7-failed-attack-long.json"));
            Assert.Equal(PlanState.RevisionMismatch, s.Arm(p.PlanId, 2, p.Hash, now, LiveOk).Code);   // the card was drawn from revision 1
            Assert.Equal(PlanState.RevisionMismatch, s.Arm(p.PlanId, 1, q.Hash, now, LiveOk).Code);
            Assert.Equal(PlanState.Draft, s.Find(p.PlanId).State);
            Assert.True(s.Arm(p.PlanId, 2, q.Hash, now, LiveOk).Ok);
        }

        [Theory]
        [InlineData(16, 0)]
        [InlineData(16, 30)]
        [InlineData(17, 59)]
        public void ArmingInsideTheNoTradeWindowFails(int h, int m)
        {
            now = Ny(h, m);
            var s = NewStore();
            var p = s.CreateDraft(Draft());
            Assert.Equal(PlanState.NoTradeWindow, s.Arm(p.PlanId, p.Revision, p.Hash, now, LiveOk).Code);
        }

        [Fact]
        public void From1800PlansArmAgainUntilTheNext1600()
        {
            now = Ny(18, 0);
            var p = Armed(NewStore());
            Assert.Equal(Ny(16, 0, 26), p.ExpiresAt);
        }

        [Fact]
        public void TheDefaultExpiryIsFixedAtArm()
        {
            var s = NewStore();
            var p = s.CreateDraft(Draft());
            Assert.Equal(Ny(16, 0), p.ExpiresAt);
            now = Ny(10, 0, 28);   // armed on Monday
            var r = s.Arm(p.PlanId, p.Revision, p.Hash, now, LiveOk);
            Assert.True(r.Ok, r.Code);
            Assert.Equal(Ny(16, 0, 28), r.Plan.ExpiresAt);
        }

        [Fact]
        public void AgentDisarmOfAPlanNotArmedOrHeldFailsAndChangesNothing()
        {
            var s = NewStore();
            var p = Armed(s);
            s.MarkTriggered(p.PlanId);
            Fails(() => s.DisarmByAgent(p.PlanId, now), "PLAN_NOT_EDITABLE");   // triggered: its stop must still be placed
            Assert.Equal(PlanState.Triggered, s.Find(p.PlanId).State);
            var draft = s.CreateDraft(Draft());
            Fails(() => s.DisarmByAgent(draft.PlanId, now), "PLAN_NOT_EDITABLE");
            Assert.Equal(PlanState.Draft, s.Find(draft.PlanId).State);
            var done = s.DisarmByAgent(Armed(s).PlanId, now);
            Fails(() => s.DisarmByAgent(done.PlanId, now), "PLAN_NOT_EDITABLE");   // already disarmed
        }

        [Fact]
        public void AHeldPlanCannotTrigger()
        {
            var s = NewStore();
            var p = s.Hold(Armed(s).PlanId, PlanState.DataDropped);
            Assert.Throws<InvalidOperationException>(() => s.MarkTriggered(p.PlanId));
        }

        [Fact]
        public void AfterStartupNothingIsArmedOrHeld()
        {
            var s = NewStore();
            Armed(s);
            s.Hold(Armed(s).PlanId, PlanState.ChartReloaded);
            Triggered(s);
            s.CreateDraft(Draft());
            s.OnStartup();
            Assert.DoesNotContain(s.List(PlanState.All), p => p.State == PlanState.Armed || p.State == PlanState.Held || p.State == PlanState.Triggered);
            Assert.Single(s.List(new[] { PlanState.Draft }));
        }

        [Fact]
        public void IllegalTransitionsThrow()
        {
            var s = NewStore();
            var d = s.CreateDraft(Draft());
            Assert.Throws<InvalidOperationException>(() => s.MarkTriggered(d.PlanId));
            Assert.Throws<InvalidOperationException>(() => s.MarkFilled(d.PlanId, new PlanResult()));
            Assert.Throws<InvalidOperationException>(() => s.Disarm(d.PlanId));
            var a = Armed(s);
            Assert.Throws<InvalidOperationException>(() => s.MarkFailed(a.PlanId, PlanState.EntryRejected));
            Assert.Throws<InvalidOperationException>(() => s.MarkFilled(a.PlanId, new PlanResult()));
        }

        [Fact]
        public void ArmChecksA1A3A7AndTheLiveChecks()
        {
            var s = NewStore();
            // A1: static checks again at arm time (the explicit expiry passed).
            var old = s.CreateDraft(Draft(expiresAt: "2026-09-25T09:45:00.000-04:00"));
            now = Ny(9, 50);
            Assert.Equal(PlanState.StaticIssues, s.Arm(old.PlanId, old.Revision, old.Hash, now, LiveOk).Code);
            // A3: less than a minute left.
            var soon = s.CreateDraft(Draft(expiresAt: "2026-09-25T09:50:30.000-04:00"));
            Assert.Equal(PlanState.ExpiryTooSoon, s.Arm(soon.PlanId, soon.Revision, soon.Hash, now, LiveOk).Code);
            // A4–A6 from the caller: the code is passed through and nothing changes.
            var p = s.CreateDraft(Draft());
            var r = s.Arm(p.PlanId, p.Revision, p.Hash, now, x => "NOT_CONNECTED");
            Assert.Equal("NOT_CONNECTED", r.Code);
            Assert.Equal(PlanState.Draft, s.Find(p.PlanId).State);
            // A7: 10 armed per account.
            var t = NewStore();
            for (int i = 0; i < PlanStore.MaxArmedPerAccount; i++) Armed(t);
            var eleventh = t.CreateDraft(Draft());
            Assert.Equal(PlanState.TooManyArmed, t.Arm(eleventh.PlanId, 1, eleventh.Hash, now, LiveOk).Code);
            Assert.True(t.Arm(t.CreateDraft(Draft(account: "Sim102")).PlanId, 1, Draft(account: "Sim102").Hash(), now, LiveOk).Ok);
        }

        [Fact]
        public void FiftyOpenPlansAtMost()
        {
            var s = NewStore();
            for (int i = 0; i < PlanStore.MaxOpen; i++) s.CreateDraft(Draft());
            Fails(() => s.CreateDraft(Draft()), "LIMIT_EXCEEDED");
        }

        [Fact]
        public void SaveLoadRoundTripAndPruneAt30Days()
        {
            var dir = Path.Combine(Path.GetTempPath(), "ab-plans-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var s = NewStore();
                var a = Armed(s);
                var d = s.CreateDraft(Draft("c-uc8-scale-in.json"));
                var f = Triggered(s);
                s.MarkFilled(f.PlanId, new PlanResult { EntryOrderId = "e", StopOrderId = "s", FilledQty = 1, AvgFillPrice = 20100, StopPrice = 20131.25, RiskUsd = 62.5, TriggerBarTime = now });
                s.SetLastCheck(a.PlanId, BridgeJson.Parse("{\"wouldEnter\":false}"));
                s.Save(dir);
                string warning;
                var l = PlanStore.Load(dir, out warning, null, () => now);
                Assert.Null(warning);
                Assert.Equal(s.ToJson(), l.ToJson());
                Assert.Equal(PlanState.Armed, l.Find(a.PlanId).State);   // load does not disarm: OnStartup does
                Assert.Equal("p_0004", l.CreateDraft(Draft()).PlanId);

                now = now.AddDays(31);
                l.OnStartup();
                Assert.Null(l.Find(f.PlanId));                            // filled 31 days ago: pruned
                Assert.Equal(PlanState.Disarmed, l.Find(a.PlanId).State);  // just ended by the restart: kept
                Assert.Equal(PlanState.Draft, l.Find(d.PlanId).State);

                File.WriteAllText(Path.Combine(dir, PlanStore.FileName), "{ \"version\": 1, \"next\": 1, \"plans\": [ { \"planId\": 1 } ] }");
                var bad = PlanStore.Load(dir, out warning, null, () => now);
                Assert.Empty(bad.List(PlanState.All));
                Assert.Contains("plans.corrupt-", warning);
            }
            finally { Directory.Delete(dir, true); }
        }

        [Fact]
        public void WireShapes()
        {
            var s = NewStore();
            var p = Armed(s, Draft("c-uc8-scale-in.json"));
            var j = p.ToJson(FakeData.Tz);
            foreach (var k in new[] { "name", "trigger", "expiresAt", "hostChart", "planId", "revision", "hash", "state", "stateReason", "createdAt", "updatedAt", "armedAt",
                "armedRevision", "armedBy", "result", "lastCheck" })
                Assert.True(j.Has(k), k);
            Assert.Equal("2026-09-25T16:00:00.000-04:00", j.GetString("expiresAt"));
            Assert.Equal(new[] { "draft", "armed" }, p.HistoryJson(FakeData.Tz).Items.Select(h => h.GetString("state")).ToArray());
        }
        // ---- the Plans switch (D-039, DESIGN.md §9.1) ----

        [Fact]
        public void PlansOffRefusesArmAndContinue()
        {
            var s = NewStore();
            var held = s.Hold(Armed(s).PlanId, PlanState.DataDropped);
            var draft = s.CreateDraft(Draft());
            bool on = false;
            s.PlansOn = () => on;
            var arm = s.Arm(draft.PlanId, draft.Revision, draft.Hash, now, LiveOk);
            Assert.Equal((false, PlanState.PlansOff), (arm.Ok, arm.Code));
            var cont = s.Continue(held.PlanId, now, LiveOk);
            Assert.Equal((false, PlanState.PlansOff), (cont.Ok, cont.Code));
            Assert.Equal(PlanState.Draft, s.Find(draft.PlanId).State);
            Assert.Equal(PlanState.Held, s.Find(held.PlanId).State);
            on = true;
            Assert.True(s.Arm(draft.PlanId, draft.Revision, draft.Hash, now, LiveOk).Ok);
        }

        [Fact]
        public void DisarmAccountMovesThatAccountsArmedAndHeldOnly()
        {
            var s = NewStore();
            var a = Armed(s);
            var h = s.Hold(Armed(s).PlanId, PlanState.DataDropped);
            var t = Triggered(s);
            var other = Draft();
            other.Account = "Sim102";
            var o = s.CreateDraft(other);
            var moved = s.DisarmAccount(a.Draft.Account, now);
            Assert.Equal(new[] { a.PlanId, h.PlanId }, moved.Select(p => p.PlanId).ToArray());
            Assert.All(moved, p => Assert.Equal((PlanState.Disarmed, PlanState.DailyLossLimit), (p.State, p.StateReason)));
            Assert.Equal(PlanState.Triggered, s.Find(t.PlanId).State);   // its stop must still be placed
            Assert.Equal(PlanState.Draft, s.Find(o.PlanId).State);
            Assert.Empty(s.DisarmAccount("NoSuchAccount", now));
        }

        [Fact]
        public void DisarmAllMovesArmedAndHeldOnly()
        {
            var s = NewStore();
            var a = Armed(s);
            var h = s.Hold(Armed(s).PlanId, PlanState.DataDropped);
            var t = Triggered(s);
            var d = s.CreateDraft(Draft());
            var moved = s.DisarmAll(now);
            Assert.Equal(new[] { a.PlanId, h.PlanId }, moved.Select(p => p.PlanId).ToArray());
            Assert.All(moved, p => Assert.Equal((PlanState.Disarmed, PlanState.DisarmedAll), (p.State, p.StateReason)));
            Assert.Equal(PlanState.Triggered, s.Find(t.PlanId).State);   // its stop must still be placed
            Assert.Equal(PlanState.Draft, s.Find(d.PlanId).State);
            Assert.False(PlanState.NeedsAlert(PlanState.Disarmed, PlanState.DisarmedAll));
            Fails(() => s.DisarmByAgent(a.PlanId, now), ErrorCode.PlanNotEditable.Code);
            Assert.Empty(s.DisarmAll(now));
        }
    }
}
