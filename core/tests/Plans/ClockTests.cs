using System;
using System.Collections.Generic;
using System.Linq;
using AgentBridge.Core.Config;
using AgentBridge.Core.Json;
using AgentBridge.Core.Plans;
using Xunit;

namespace AgentBridge.Core.Tests.Plans
{
    /// <summary>D-057: the per-account plan clock, the visible T0 reason for a skipped bar, and T14's lower bound.</summary>
    public class ClockTests
    {
        private static readonly DateTimeOffset Wall = new DateTimeOffset(2026, 9, 30, 23, 40, 0, TimeSpan.FromHours(-4));
        private static readonly DateTimeOffset Replay = new DateTimeOffset(2026, 9, 22, 9, 35, 0, TimeSpan.FromHours(-4));

        // ---- ClockChoice ----

        [Fact]
        public void ANonPlaybackAccountAlwaysGetsTheRealClock()
        {
            // even with every replay candidate sitting right on the tick: Sim with live data and live accounts never read replay time
            var c = ClockChoice.Choose(false, Wall, Replay, Replay, Replay);
            Assert.Equal((Wall, ClockChoice.Wall), (c.Now, c.Source));
        }

        [Fact]
        public void APlaybackAccountUsesTheConnectionClockWhenItMatchesTheTick()
        {
            var c = ClockChoice.Choose(true, Wall, Replay.AddSeconds(2), Wall, Replay);
            Assert.Equal((Replay.AddSeconds(2), ClockChoice.PlaybackConnection), (c.Now, c.Source));
        }

        [Fact]
        public void ACandidateThatIsTheRealClockIsRejectedAgainstTheTick()
        {
            // Globals.Now returning the wall clock (what happened on 2026-09-30): rejected, the other candidate is used
            var c = ClockChoice.Choose(true, Wall, Wall, Replay.AddSeconds(1), Replay);
            Assert.Equal((Replay.AddSeconds(1), ClockChoice.PlaybackGlobals), (c.Now, c.Source));
        }

        [Fact]
        public void WhenNoCandidateMatchesTheTickTheTickIsTheClock()
        {
            var c = ClockChoice.Choose(true, Wall, Wall, null, Replay);
            Assert.Equal((Replay, ClockChoice.PlaybackTick), (c.Now, c.Source));
        }

        [Fact]
        public void WithoutATickAPlaybackAccountFallsBackToTheRealClockAndSaysSo()
        {
            var c = ClockChoice.Choose(true, Wall, Replay, Replay, null);
            Assert.Equal((Wall, ClockChoice.PlaybackNoTick), (c.Now, c.Source));
        }

        // ---- the engine on the replay clock, and the visible reason ----

        private static DateTimeOffset Ny(int day, int h, int m, int s = 0) { return new DateTimeOffset(2026, 9, day, h, m, s, TimeSpan.FromHours(-4)); }

        private static Plan Armed(DateTimeOffset armedAt, string expires = "2026-09-22T16:00:00.000-04:00")
        {
            var json = ("{'name':'t','account':'Playback101','instrument':'MNQ 12-26','hostChartId':'c5','intent':'entry','side':'long',"
                + "'expectedPosition':{'side':'flat'},'trigger':{'condition':{'close':'above','level':30863}},'entry':{'type':'market'},"
                + "'stop':{'type':'price','price':30842},'sizing':{'mode':'risk','riskUsd':300},'maxRiskUsd':300,'maxQty':1,"
                + "'expiresAt':'" + expires + "'}").Replace('\'', '"');
            var parsed = PlanParser.Parse(BridgeJson.Parse(json));
            Assert.True(parsed.Ok, string.Join("; ", parsed.Issues));
            var store = new PlanStore(BridgeConfig.Parse("{\"maxQtyCeiling\":1}"), () => armedAt);
            var p = store.CreateDraft(parsed.Draft);
            var r = store.Arm(p.PlanId, p.Revision, p.Hash, armedAt, x => null);
            Assert.True(r.Ok, r.Code + " " + r.Message);
            return r.Plan;
        }

        private static TriggerInput Input(DateTimeOffset bar)
        {
            return new TriggerInput
            {
                TriggerBarTime = bar, BarPeriod = TimeSpan.FromSeconds(30),
                Condition = EvalResult<bool>.Of(true), Stop = EvalResult<double>.Of(30842),
                Trace = new List<ConditionTrace> { new ConditionTrace { Path = "", Value = true, Note = "close 30865.50 above 30863.00" } },
            };
        }

        private static MarketSnapshot Snap(DateTimeOffset now, string source)
        {
            return new MarketSnapshot
            {
                Now = now, ClockSource = source, AccountKind = "sim", AccountConnected = true, DataConnected = true, PositionSide = "flat",
                LastPrice = 30865.5, LastPriceTime = now.AddSeconds(-1), TickSize = 0.25, PointValue = 2, Config = BridgeConfig.Parse("{\"maxQtyCeiling\":1}"),
            };
        }

        [Fact]
        public void TheWallClockAgainstReplayBarsSkipsEveryBarAndNowSaysWhy()
        {
            // 2026-09-30 behaviour: plan armed on the wall clock, replay bars dated 09-22 are all "before the arm"
            var plan = Armed(Wall, "2026-10-01T16:00:00.000-04:00");
            var o = TriggerChecks.Evaluate(plan, Snap(Wall, ClockChoice.Wall), Input(Replay));
            Assert.Equal((DecisionKind.Wait, "BAR_BEFORE_ARM"), (o.Decision.Kind, o.Decision.Code));
            var t0 = Assert.Single(o.Result.Checks, c => c.Id == "T0");
            Assert.False(t0.Passed);
            Assert.Contains("not after the arm", t0.Detail);
        }

        [Fact]
        public void OnTheReplayClockTheSameBarEnters()
        {
            var arm = Ny(22, 9, 33);
            var plan = Armed(arm);
            var o = TriggerChecks.Evaluate(plan, Snap(Replay.AddSeconds(1), ClockChoice.PlaybackTick), Input(Replay));
            Assert.Equal(DecisionKind.Enter, o.Decision.Kind);
            Assert.DoesNotContain(o.Result.Checks, c => c.Id == "T0");   // the happy path adds no T0 line
            Assert.All(o.Result.Checks, c => Assert.True(c.Passed, c.Id + ": " + c.Detail));
        }

        [Fact]
        public void AStaleBarWaitsWithAT0Reason()
        {
            var plan = Armed(Ny(22, 9, 33));
            var o = TriggerChecks.Evaluate(plan, Snap(Replay.AddSeconds(20), ClockChoice.PlaybackTick), Input(Replay));
            Assert.Equal("STALE_BAR", o.Decision.Code);
            Assert.False(Assert.Single(o.Result.Checks, c => c.Id == "T0").Passed);
        }

        [Fact]
        public void CheckPlanReportsAClockFaultAndWouldNotEnter()
        {
            var plan = Armed(Ny(22, 9, 33));
            var r = TriggerChecks.Check(plan, Snap(Wall, ClockChoice.Wall), Input(Replay));
            var t0 = Assert.Single(r.Checks, c => c.Id == "T0");
            Assert.False(t0.Passed);
            Assert.Contains("apart", t0.Detail);
            Assert.False(r.WouldEnter);
            Assert.True(TriggerChecks.ClockFault(Replay, TimeSpan.FromSeconds(30), Wall));
            Assert.False(TriggerChecks.ClockFault(Replay, TimeSpan.FromSeconds(30), Replay.AddMinutes(30)));   // an ordinary check_plan moment
        }

        [Fact]
        public void CheckPlanOnAMatchingClockPassesT0()
        {
            var plan = Armed(Ny(22, 9, 33));
            var r = TriggerChecks.Check(plan, Snap(Replay.AddSeconds(10), ClockChoice.PlaybackTick), Input(Replay));
            Assert.True(Assert.Single(r.Checks, c => c.Id == "T0").Passed);
            Assert.True(r.WouldEnter);
        }

        // ---- T14 ----

        [Fact]
        public void T14_AStaleOrAFuturePriceBothFail()
        {
            var plan = Armed(Ny(22, 9, 33));
            var stale = Snap(Replay.AddSeconds(1), ClockChoice.Wall);
            stale.LastPriceTime = stale.Now.AddSeconds(-6);
            Assert.Equal("STALE_PRICE", TriggerChecks.Evaluate(plan, stale, Input(Replay)).Decision.Code);
            var future = Snap(Replay.AddSeconds(1), ClockChoice.Wall);
            future.LastPriceTime = future.Now.AddSeconds(6);
            var o = TriggerChecks.Evaluate(plan, future, Input(Replay));
            Assert.Equal("STALE_PRICE", o.Decision.Code);
            Assert.Contains("ahead of the clock", o.Result.Checks.Single(c => c.Id == "T14").Detail);
            var slightlyAhead = Snap(Replay.AddSeconds(1), ClockChoice.Wall);
            slightlyAhead.LastPriceTime = slightlyAhead.Now.AddSeconds(2);   // -2 s was seen in real time (ACCEPTANCE): still fresh
            Assert.Equal(DecisionKind.Enter, TriggerChecks.Evaluate(plan, slightlyAhead, Input(Replay)).Decision.Kind);
        }

        // ---- expiry with each plan's own clock ----

        [Fact]
        public void ExpiryWithAMapLeavesPlansOutsideTheMapAlone()
        {
            var json = ("{'name':'t','account':'Playback101','instrument':'MNQ 12-26','hostChartId':'c5','intent':'entry','side':'long',"
                + "'expectedPosition':{'side':'flat'},'trigger':{'condition':{'close':'above','level':30863}},'entry':{'type':'market'},"
                + "'stop':{'type':'price','price':30842},'sizing':{'mode':'risk','riskUsd':300},'maxRiskUsd':300,'maxQty':1,"
                + "'expiresAt':'2026-09-22T16:00:00.000-04:00'}").Replace('\'', '"');
            var parsed = PlanParser.Parse(BridgeJson.Parse(json));
            Assert.True(parsed.Ok, string.Join("; ", parsed.Issues));
            var store = new PlanStore(BridgeConfig.Parse("{\"maxQtyCeiling\":1}"), () => Ny(22, 9, 0));
            var p = store.CreateDraft(parsed.Draft);
            Assert.True(store.Arm(p.PlanId, p.Revision, p.Hash, Ny(22, 9, 0), x => null).Ok);
            Assert.Empty(store.ExpireForSession(new Dictionary<string, DateTimeOffset>()));                                       // not in the map
            Assert.Empty(store.ExpireForSession(new Dictionary<string, DateTimeOffset> { { p.PlanId, Ny(22, 10, 0) } }));        // replay time: not due
            var ended = store.ExpireForSession(new Dictionary<string, DateTimeOffset> { { p.PlanId, Ny(22, 16, 0) } }).Single();
            Assert.Equal(PlanState.Expired, ended.State);
        }
    }
}
