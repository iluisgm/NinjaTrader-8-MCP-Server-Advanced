using System;
using System.Collections.Generic;
using System.Linq;
using AgentBridge.Core.Config;
using AgentBridge.Core.Json;
using AgentBridge.Core.Plans;
using Xunit;

namespace AgentBridge.Core.Tests.Plans
{
    /// <summary>
    /// D-060 "enter now": the { "now": true } trigger (judged as soon as the plan is armed, on the last closed bar) and the
    /// distance stop (ticks from the last price at the trigger). Friday 2026-09-25, New York; armed 09:40:05, the last bar
    /// closed 09:40:00 (before the arm, which a bar-close plan would skip), now 09:40:06.
    /// </summary>
    public class EnterNowTests
    {
        private static DateTimeOffset Ny(int h, int m, int s = 0) { return new DateTimeOffset(2026, 9, 25, h, m, s, TimeSpan.FromHours(-4)); }

        private static PlanParseResult ParseBody(string trigger, string stop, string side = "long", string sizing = "{'mode':'risk','riskUsd':150}")
        {
            var json = ("{'name':'t','account':'Sim101','instrument':'MNQ 12-26','hostChartId':'c3','intent':'entry','side':'" + side + "',"
                + "'expectedPosition':{'side':'flat'},'trigger':{'condition':" + trigger + "},'entry':{'type':'market'},'stop':" + stop
                + ",'sizing':" + sizing + ",'maxRiskUsd':150,'maxQty':1}").Replace('\'', '"');
            return PlanParser.Parse(BridgeJson.Parse(json));
        }

        private static Plan Armed(string trigger, string stop, string side = "long")
        {
            var parsed = ParseBody(trigger, stop, side);
            Assert.True(parsed.Ok, string.Join("; ", parsed.Issues));
            var store = new PlanStore(BridgeConfig.Parse("{}"), () => Ny(9, 40, 5));
            var p = store.CreateDraft(parsed.Draft);
            var r = store.Arm(p.PlanId, p.Revision, p.Hash, Ny(9, 40, 5), x => null);
            Assert.True(r.Ok, r.Code + " " + r.Message);
            return r.Plan;
        }

        private static MarketSnapshot Snap(double last = 20100)
        {
            return new MarketSnapshot
            {
                Now = Ny(9, 40, 6), AccountKind = "sim", AccountConnected = true, DataConnected = true, PositionSide = "flat", PositionQty = 0,
                LastPrice = last, LastPriceTime = Ny(9, 40, 6), TickSize = 0.25, PointValue = 2, Config = BridgeConfig.Parse("{}"),
            };
        }

        private static TriggerInput LastClosedBar(EvalResult<double> stop)
        {
            return new TriggerInput
            {
                TriggerBarTime = Ny(9, 40), BarPeriod = TimeSpan.FromSeconds(30), Condition = EvalResult<bool>.Of(true), Stop = stop,
                Trace = new List<ConditionTrace> { new ConditionTrace { Path = "", Value = true, Note = "now" } },
            };
        }

        [Fact]
        public void NowParsesOnlyAsTheWholeTrigger()
        {
            Assert.True(ParseBody("{'now':true}", "{'type':'distance','ticks':300}").Ok);
            Assert.False(ParseBody("{'now':false}", "{'type':'distance','ticks':300}").Ok);
            Assert.False(ParseBody("{'all':[{'now':true}]}", "{'type':'distance','ticks':300}").Ok);
            Assert.False(ParseBody("{'not':{'now':true}}", "{'type':'distance','ticks':300}").Ok);
        }

        [Fact]
        public void NowIsRefusedInAnAlert()
        {
            var issues = new List<Issue>();
            PlanParser.ParseAlertCondition(BridgeJson.Parse("{\"now\":true}"), "when", issues);
            Assert.NotEmpty(issues);
        }

        [Fact]
        public void TheDistanceStopNeedsTicks()
        {
            Assert.False(ParseBody("{'now':true}", "{'type':'distance'}").Ok);
            Assert.False(ParseBody("{'now':true}", "{'type':'distance','ticks':0}").Ok);
            var ok = ParseBody("{'now':true}", "{'type':'distance','ticks':300}");
            Assert.Equal("{\"type\":\"distance\",\"ticks\":300}", JsonWriter.Serialize(ok.Draft.Stop.ToJson(), false));
        }

        [Fact]
        public void EnterNowFiresOnABarThatClosedBeforeTheArmWithTheStopFromTheLastPrice()
        {
            // 300 ticks = 75 points: $150 on 1 MNQ (the default stop, D-061).
            var plan = Armed("{'now':true}", "{'type':'distance','ticks':300}");
            var stop = Evaluator.Stop(plan.Draft.Stop, null);
            Assert.False(stop.Ok);   // a bar context cannot set it: TriggerChecks does, from the last price
            var o = TriggerChecks.Evaluate(plan, Snap(20100), LastClosedBar(stop));
            Assert.Equal(DecisionKind.Enter, o.Decision.Kind);
            Assert.Equal(20025, o.Decision.StopPrice);   // long: 75 points below the last price
            Assert.Equal(1, o.Decision.Qty);
            Assert.Equal(150, o.Decision.RiskUsd);
        }

        [Fact]
        public void AShortDistanceStopSitsAbovePrice()
        {
            var plan = Armed("{'now':true}", "{'type':'distance','ticks':300}", "short");
            var o = TriggerChecks.Evaluate(plan, Snap(20100), LastClosedBar(Evaluator.Stop(plan.Draft.Stop, null)));
            Assert.Equal(DecisionKind.Enter, o.Decision.Kind);
            Assert.Equal(20175, o.Decision.StopPrice);
        }

        [Fact]
        public void ABarClosePlanStillSkipsABarFromBeforeTheArm()
        {
            var plan = Armed("{'close':'above','level':20000}", "{'type':'distance','ticks':300}");
            var o = TriggerChecks.Evaluate(plan, Snap(20100), LastClosedBar(Evaluator.Stop(plan.Draft.Stop, null)));
            Assert.Equal(DecisionKind.Wait, o.Decision.Kind);
            Assert.Equal("BAR_BEFORE_ARM", o.Decision.Code);
        }

        [Fact]
        public void EnterNowWithAStalePriceStillRefuses()
        {
            var plan = Armed("{'now':true}", "{'type':'distance','ticks':300}");
            var s = Snap(20100);
            s.LastPriceTime = Ny(9, 39, 0);   // a minute old: T14
            var o = TriggerChecks.Evaluate(plan, s, LastClosedBar(Evaluator.Stop(plan.Draft.Stop, null)));
            Assert.Equal(DecisionKind.Cancel, o.Decision.Kind);
            Assert.Equal("STALE_PRICE", o.Decision.Code);
        }

        [Fact]
        public void NoLastPriceLeavesTheDistanceStopUnresolved()
        {
            var plan = Armed("{'now':true}", "{'type':'distance','ticks':300}");
            var s = Snap(20100);
            s.LastPrice = null;
            var o = TriggerChecks.Evaluate(plan, s, LastClosedBar(Evaluator.Stop(plan.Draft.Stop, null)));
            Assert.Equal(DecisionKind.Cancel, o.Decision.Kind);
            Assert.Equal("STOP_UNRESOLVED", o.Decision.Code);
        }
    }
}
