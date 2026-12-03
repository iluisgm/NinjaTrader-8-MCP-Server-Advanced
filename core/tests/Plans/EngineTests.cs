using System;
using System.Collections.Generic;
using System.Linq;
using AgentBridge.Core.Config;
using AgentBridge.Core.Json;
using AgentBridge.Core.Plans;
using AgentBridge.Core.Tests.Wire;
using AgentBridge.Core.Wire;
using Xunit;

namespace AgentBridge.Core.Tests.Plans
{
    /// <summary>
    /// Trigger checks T0–T15 (PLANS.md §5.2, BUILD-PLAN T-074), at least one test per code. Friday 2026-09-25, New York
    /// (EDT). The plan is armed at 09:30; the trigger bar closes at 09:40:00 on a 30-second chart; now is 09:40:01.
    /// </summary>
    public class EngineTriggerTests
    {
        private static DateTimeOffset Ny(int h, int m, int s = 0) { return new DateTimeOffset(2026, 9, 25, h, m, s, TimeSpan.FromHours(-4)); }
        private static readonly DateTimeOffset BarClose = Ny(9, 40);
        private static readonly DateTimeOffset Now = Ny(9, 40, 1);

        private static BridgeConfig Config(string json = "{\"maxQtyCeiling\":3}") { return BridgeConfig.Parse(json); }

        /// <summary>An armed plan. Default: short entry, riskUsd 250, maxRiskUsd 250, maxQty 3.</summary>
        private static Plan ArmedPlan(string intent = "entry", string side = "short", string sizing = "{'mode':'risk','riskUsd':250}", double maxRisk = 250,
            string expected = "{'side':'flat'}", string stop = "{'type':'bar_extreme','bar':{'trigger_bar':true},'extreme':'auto'}", int maxQty = 3, string extra = "")
        {
            string body = intent == "scale_out"
                ? "'exit':{'qty':1},'parentPlanId':'p_0001'"
                : "'entry':{'type':'market'},'stop':" + stop + ",'sizing':" + sizing + ",'maxRiskUsd':" + maxRisk;
            var json = ("{'name':'t','account':'Sim101','instrument':'MNQ 12-26','hostChartId':'c3','intent':'" + intent + "','side':'" + side + "',"
                + "'expectedPosition':" + expected + ",'trigger':{'condition':{'close':'below','level':20100}}," + body + ",'maxQty':" + maxQty + extra + "}").Replace('\'', '"');
            var parsed = PlanParser.Parse(BridgeJson.Parse(json));
            Assert.True(parsed.Ok, string.Join("; ", parsed.Issues));
            var store = new PlanStore(Config(), () => Ny(9, 30));
            var p = store.CreateDraft(parsed.Draft);
            var r = store.Arm(p.PlanId, p.Revision, p.Hash, Ny(9, 30), x => null);
            Assert.True(r.Ok, r.Code + " " + r.Message);
            return r.Plan;
        }

        private static MarketSnapshot Snap(BridgeConfig config = null)
        {
            return new MarketSnapshot
            {
                Now = Now, AccountKind = "sim", AccountConnected = true, DataConnected = true, PositionSide = "flat", PositionQty = 0,
                LastPrice = 20100, LastPriceTime = Now.AddSeconds(-1), TickSize = 0.25, PointValue = 2, Config = config ?? Config(),
            };
        }

        /// <summary>Condition true; stop 20125 for a short (25 points = $50 a contract) unless given.</summary>
        private static TriggerInput Input(double stop = 20125, bool condition = true)
        {
            return new TriggerInput
            {
                TriggerBarTime = BarClose, BarPeriod = TimeSpan.FromSeconds(30),
                Condition = EvalResult<bool>.Of(condition), Stop = EvalResult<double>.Of(stop),
                Trace = new List<ConditionTrace> { new ConditionTrace { Path = "", Value = condition, Note = "close 20099.75 below 20100.00" } },
            };
        }

        private static Decision Run(Plan p, MarketSnapshot s, TriggerInput i) { return TriggerChecks.Evaluate(p, s, i).Decision; }

        private static void Cancels(string code, Decision d)
        {
            Assert.Equal(DecisionKind.Cancel, d.Kind);
            Assert.Equal(code, d.Code);
        }

        // ---- the happy path and D-017 sizing ----

        [Fact]
        public void EntersWithRiskSizedQtyCappedAtTheCeiling()
        {
            var o = TriggerChecks.Evaluate(ArmedPlan(), Snap(), Input());
            Assert.Equal(DecisionKind.Enter, o.Decision.Kind);
            Assert.Equal(3, o.Decision.Qty);            // $250 / $50 = 5 contracts, ceiling 3 (D-017: reduced, not cancelled)
            Assert.Equal(5, o.Decision.CappedFrom);
            Assert.Equal(20125, o.Decision.StopPrice);
            Assert.Equal(20100, o.Decision.EntryRef);
            Assert.Equal(150, o.Decision.RiskUsd);
            Assert.Equal(new[] { "T2", "T4", "T5", "T6", "T7", "T8", "T9", "T11", "T13", "T14" }, o.Result.Checks.Select(c => c.Id).ToArray());   // T3 (the live gate) is gone: D-063
            Assert.All(o.Result.Checks, c => Assert.True(c.Passed, c.Id + ": " + c.Detail));
            Assert.True(o.Result.WouldEnter);   // the engine's stored last check says what it decided (T-077)
            Assert.False(TriggerChecks.Evaluate(ArmedPlan(), Snap(), Input(condition: false)).Result.WouldEnter);
        }

        [Fact]
        public void T12_TheEffectiveCeilingIsTheLowerOfPlanAndConfig()
        {
            var o = TriggerChecks.Evaluate(ArmedPlan(maxQty: 2), Snap(), Input());
            Assert.Equal(2, o.Decision.Qty);
            Assert.Equal(5, o.Decision.CappedFrom);
            var one = TriggerChecks.Evaluate(ArmedPlan(maxQty: 3), Snap(Config("{\"maxQtyCeiling\":1}")), Input());
            Assert.Equal(1, one.Decision.Qty);
        }

        [Fact]
        public void D056_SizingMaxQtyCapsTheEntryOrderBelowThePositionCap()
        {
            // maxQty 3 caps the trade's position; sizing.maxQty 1 caps this entry order (the rest may come from scale_in).
            var o = TriggerChecks.Evaluate(ArmedPlan(sizing: "{'mode':'risk','riskUsd':250,'maxQty':1}"), Snap(), Input());
            Assert.Equal(DecisionKind.Enter, o.Decision.Kind);
            Assert.Equal(1, o.Decision.Qty);
            Assert.Equal(5, o.Decision.CappedFrom);
            Assert.Equal(50, o.Decision.RiskUsd);
        }

        [Fact]
        public void T11_OneContractOverTheRiskIsOversized()
        {
            // stop 130 points away: one contract risks $260 > $250.
            Cancels("SETUP_OVERSIZED", Run(ArmedPlan(), Snap(), Input(20230)));
        }

        [Fact]
        public void T11_SizerFailureAndSizerQty()
        {
            var plan = ArmedPlan(sizing: "{'mode':'risk','riskUsd':250,'sizer':'lf.risk_calculator'}");
            var input = Input();
            Cancels("SIZER_FAILED", Run(plan, Snap(), input));   // no sizer available
            input.Sizer = (e, s, r) => EvalResult<int?>.Error(EvalCodes.AdapterError, "boom");
            Cancels("SIZER_FAILED", Run(plan, Snap(), input));
            input.Sizer = (e, s, r) => EvalResult<int?>.Of(2);
            var d = Run(plan, Snap(), input);
            Assert.Equal((DecisionKind.Enter, 2), (d.Kind, d.Qty));
        }

        [Fact]
        public void T13_RiskAboveTheCapIsRefused()
        {
            var plan = ArmedPlan(sizing: "{'mode':'risk','riskUsd':250,'sizer':'lf.risk_calculator'}", maxQty: 10);
            var input = Input();
            input.Sizer = (e, s, r) => EvalResult<int?>.Of(6);   // 6 × $50 = $300 > $250
            Cancels("RISK_EXCEEDED", Run(plan, Snap(Config("{\"maxQtyCeiling\":10}")), input));
            var fixedPlan = ArmedPlan(intent: "scale_in", sizing: "{'mode':'fixed','qty':2}", maxRisk: 60, expected: "{'side':'short','qty':1}", maxQty: 2);
            var s2 = Snap();
            s2.PositionSide = "short";
            s2.PositionQty = 1;
            Cancels("RISK_EXCEEDED", Run(fixedPlan, s2, Input()));   // 2 × $50 = $100 > $60
        }

        // ---- T0 and T1 ----

        [Fact]
        public void T0_ExpiredOrInsideTheNoTradeWindowNeverEnters()
        {
            var p = ArmedPlan(extra: ",'expiresAt':'2026-09-25T09:40:00.000-04:00'");
            Assert.Equal(DecisionKind.Expire, Run(p, Snap(), Input()).Kind);
            Assert.Equal(PlanState.ExpiredAtTime, Run(p, Snap(), Input()).Code);
            // Inside the no-trade window (here moved to start at 09:35): expired, never entered.
            var w = Run(ArmedPlan(), Snap(Config("{\"maxQtyCeiling\":3,\"session\":{\"noTradeFrom\":\"09:35\",\"noTradeTo\":\"18:00\"}}")), Input());
            Assert.Equal((DecisionKind.Expire, PlanState.SessionCutoff), (w.Kind, w.Code));
        }

        [Fact]
        public void T0_StaleBarsAndBarsBeforeTheArmWait()
        {
            var p = ArmedPlan();
            var stale = Input();
            stale.TriggerBarTime = Ny(9, 39, 56);   // 5 s before now on a 30 s chart (tolerance 3 s)
            Assert.Equal((DecisionKind.Wait, "STALE_BAR"), (Run(p, Snap(), stale).Kind, Run(p, Snap(), stale).Code));
            var before = Input();
            before.TriggerBarTime = Ny(9, 30);
            var s = Snap();
            s.Now = Ny(9, 30, 1);
            Assert.Equal("BAR_BEFORE_ARM", Run(p, s, before).Code);
            Assert.True(TriggerChecks.IsLiveBar(Ny(10, 0), TimeSpan.FromMinutes(5), Ny(10, 0, 29)));   // 10 % of 5 min = 30 s
            Assert.False(TriggerChecks.IsLiveBar(Ny(10, 0), TimeSpan.FromMinutes(5), Ny(10, 0, 31)));
            p.State = PlanState.Held;
            Assert.Equal("NOT_ARMED", Run(p, Snap(), Input()).Code);
        }

        [Fact]
        public void T1_FalseWaitsAndAnErrorCancels()
        {
            Assert.Equal((DecisionKind.Wait, "T1"), (Run(ArmedPlan(), Snap(), Input(condition: false)).Kind, Run(ArmedPlan(), Snap(), Input(condition: false)).Code));
            var i = Input();
            i.Condition = EvalResult<bool>.Error(EvalCodes.AdapterError, "boom");
            Cancels(EvalCodes.AdapterError, Run(ArmedPlan(), Snap(), i));
            i.Condition = EvalResult<bool>.Error(EvalCodes.LevelMissing, "AB_Z_0001 gone");
            Cancels(EvalCodes.LevelMissing, Run(ArmedPlan(), Snap(), i));
        }

        // ---- T2 – T10, T14 ----

        [Fact]
        public void T2_Connections()
        {
            var s = Snap();
            s.DataConnected = false;
            Cancels("NOT_CONNECTED", Run(ArmedPlan(), s, Input()));
        }

        [Fact]
        public void ALiveKindAccountIsJudgedLikeSim_T3IsGone()
        {
            // D-063: one behavior on every account. The kind in the snapshot is information; no check reads it.
            var s = Snap();
            s.AccountKind = "live";
            var live = Run(ArmedPlan(), s, Input());
            Assert.Equal(DecisionKind.Enter, live.Kind);
            var sim = Run(ArmedPlan(), Snap(), Input());
            Assert.Equal(sim.Qty, live.Qty);
            Assert.Equal(sim.StopPrice, live.StopPrice);
        }

        [Fact]
        public void T4_Busy()
        {
            var s = Snap();
            s.Busy = true;
            Cancels("BUSY", Run(ArmedPlan(), s, Input()));
        }

        [Fact]
        public void T5_WaitForQuietThenGiveUp()
        {
            var s = Snap();
            s.LastExecutionTime = Now.AddMilliseconds(-400);
            var i = Input();
            i.TriggeredAt = Now;
            var d = Run(ArmedPlan(), s, i);
            Assert.Equal((DecisionKind.Wait, "T5"), (d.Kind, d.Code));
            Assert.Equal(Now.AddMilliseconds(600), d.WaitUntil);
            s.Now = Now.AddMilliseconds(2100);
            s.LastPriceTime = s.Now;
            s.LastExecutionTime = s.Now.AddMilliseconds(-300);   // still executing 2 s later
            i.BarPeriod = TimeSpan.FromMinutes(1);                 // keep the bar live (3.1 s after its close)
            Cancels("POSITION_UNSETTLED", Run(ArmedPlan(), s, i));
        }

        [Fact]
        public void T6_PositionMustMatch()
        {
            var s = Snap();
            s.PositionSide = "short";
            s.PositionQty = 1;
            Cancels("POSITION_MISMATCH", Run(ArmedPlan(), s, Input()));
        }

        [Fact]
        public void T7_AStrayStopBlocksAnEntryButNotAScaleIn()
        {
            var stray = new OrderInfo { OrderId = "o1", Name = "Stop1", Type = "StopMarket", Action = "BuyToCover", Qty = 1, StopPrice = 20150 };
            var s = Snap();
            s.WorkingOrders.Add(stray);
            Cancels("WORKING_ORDERS_PRESENT", Run(ArmedPlan(), s, Input()));
            var add = ArmedPlan(intent: "scale_in", sizing: "{'mode':'fixed','qty':1}", maxRisk: 120, expected: "{'side':'short','qty':1}", maxQty: 1);
            s.PositionSide = "short";
            s.PositionQty = 1;
            Assert.Equal(DecisionKind.Enter, Run(add, s, Input()).Kind);   // only the position's protective stop is working
            s.WorkingOrders.Add(new OrderInfo { OrderId = "o2", Name = "Target1", Type = "Limit", Action = "BuyToCover", Qty = 1 });
            Cancels("WORKING_ORDERS_PRESENT", Run(add, s, Input()));
        }

        [Fact]
        public void T8_AnUnresolvedStopCancelsWithItsCode()
        {
            var i = Input();
            i.Stop = EvalResult<double>.Error(EvalCodes.StopAmbiguous, "two prices");
            Cancels(EvalCodes.StopAmbiguous, Run(ArmedPlan(), Snap(), i));
            Cancels("STOP_UNRESOLVED", Run(ArmedPlan(), Snap(), new TriggerInput { TriggerBarTime = BarClose, BarPeriod = TimeSpan.FromSeconds(30), Condition = EvalResult<bool>.Of(true) }));
        }

        [Fact]
        public void T9_StopSideWrongSideAndTooClose()
        {
            Cancels("STOP_WRONG_SIDE", Run(ArmedPlan(), Snap(), Input(20100)));      // short: stop on the price
            Cancels("STOP_WRONG_SIDE", Run(ArmedPlan(), Snap(), Input(20090)));      // short: stop below the price
            Cancels("STOP_TOO_CLOSE", Run(ArmedPlan(), Snap(), Input(20100.75)));    // 3 ticks, minimum 4 (config)
            Assert.Equal(DecisionKind.Enter, Run(ArmedPlan(), Snap(), Input(20101)).Kind);   // exactly 4 ticks
            var lp = ArmedPlan(side: "long");
            Cancels("STOP_WRONG_SIDE", Run(lp, Snap(), Input(20100.25)));            // long: stop above the price
            Cancels("STOP_TOO_CLOSE", Run(lp, Snap(), Input(20099.5)));
            var noLast = Snap();
            noLast.LastPrice = null;
            Cancels("STALE_PRICE", Run(ArmedPlan(), noLast, Input()));
            var own = ArmedPlan(stop: "{'type':'bar_extreme','bar':{'trigger_bar':true},'extreme':'auto','minTicks':8}");
            Cancels("STOP_TOO_CLOSE", Run(own, Snap(), Input(20101.5)));              // the plan's own minTicks
        }

        [Fact]
        public void T10_StopTooFar()
        {
            var p = ArmedPlan(stop: "{'type':'bar_extreme','bar':{'trigger_bar':true},'extreme':'auto','maxTicks':40}");
            Cancels("STOP_TOO_FAR", Run(p, Snap(), Input(20125)));   // 100 ticks
            Assert.Equal(DecisionKind.Enter, Run(p, Snap(), Input(20110)).Kind);
        }

        [Fact]
        public void T14_StalePrice()
        {
            var s = Snap();
            s.LastPriceTime = Now.AddSeconds(-6);
            Cancels("STALE_PRICE", Run(ArmedPlan(), s, Input()));
        }

        [Fact]
        public void T15_ScaleOutOnlyTrimsThePositionTheParentProtects()
        {
            var p = ArmedPlan(intent: "scale_out", expected: "{'side':'short','qty':2}", maxQty: 1);
            var s = Snap();
            s.PositionSide = "short";
            s.PositionQty = 2;
            s.WorkingOrders.Add(new OrderInfo { OrderId = "s1", Name = "AB:p_0001:S", Type = "StopMarket", Action = "BuyToCover", Qty = 2, StopPrice = 20150 });
            var d = Run(p, s, Input());
            Assert.Equal((DecisionKind.Exit, 1), (d.Kind, d.Qty));
            s.WorkingOrders[0].Name = "Stop1";   // an ATM stop, not the parent's
            Cancels("STOP_NOT_OWNED", Run(p, s, Input()));
        }

        // ---- check_plan and the wire ----

        [Fact]
        public void CheckRunsEveryCheckAndReportsWouldEnter()
        {
            var s = Snap();
            s.WorkingOrders.Add(new OrderInfo { OrderId = "o1", Name = "Stop1", Type = "StopMarket", Action = "BuyToCover", Qty = 1, StopPrice = 20150 });
            var r = TriggerChecks.Check(ArmedPlan(), s, Input());
            Assert.False(r.WouldEnter);
            Assert.Equal(new[] { "T7" }, r.Checks.Where(c => !c.Passed).Select(c => c.Id).ToArray());
            Assert.Equal(3, r.Qty);
            var ok = TriggerChecks.Check(ArmedPlan(), Snap(), Input());
            Assert.True(ok.WouldEnter);
            var no = TriggerChecks.Check(ArmedPlan(), Snap(), Input(condition: false));
            Assert.False(no.WouldEnter);
            Assert.All(no.Checks, c => Assert.True(c.Passed));   // the checks still ran
        }

        [Fact]
        public void CheckResultWireUsesPassedAndCappedFrom()
        {
            var r = TriggerChecks.Evaluate(ArmedPlan(), Snap(), Input()).Result;
            var j = CheckResultWire.ToJson(r, FakeData.Tz);
            Assert.Equal(new[] { "at", "planId", "revision", "triggerBarTime", "condition", "checks", "entryRef", "stopPrice", "qty", "riskUsd", "cappedFrom", "wouldEnter", "issues" },
                j.Properties.Select(p => p.Key).ToArray());
            Assert.Equal(new[] { "id", "passed", "detail" }, j.Get("checks").Items[0].Properties.Select(p => p.Key).ToArray());   // D-029
            Assert.Equal(5, j.GetInt("cappedFrom"));
            Assert.Equal("2026-09-25T09:40:00.000-04:00", j.GetString("triggerBarTime"));
            Assert.Equal("stop 20125.00 ≥ last 20100.00 + 4 ticks", r.Checks.Single(c => c.Id == "T9").Detail);
        }
    }

    /// <summary>F1–F5 (PLANS.md §5.2): instructions as data, never a call.</summary>
    public class EngineFillTests
    {
        [Fact]
        public void F1_TheStopFollowsTheFilledQtyAndResendsItsCurrentPrice()
        {
            var f = new FillRules("p_0007", "short", 3, 20125);
            Assert.Equal("SubmitStop(1 @ 20125)", f.EntryFill(1, 20100).Single().ToString());
            Assert.Empty(f.StopState("Working", 20125.25));   // the live price differs from the one sent
            var change = f.EntryFill(2).ToList();
            Assert.Equal("ChangeStopQty(3 @ 20125.25)", change[0].ToString());   // re-sends the stop's own current price
            Assert.Equal("AB:p_0007:S", change[0].OrderName);
            Assert.Equal("Done(filled)", change[1].ToString());
        }

        [Fact]
        public void AbortClosesWhatFilledAndLaterFills()
        {
            var f = new FillRules("p_0007", "long", 3, 20075);
            f.EntryFill(2, 20100);   // the stop was asked for; say the AddOn then hit an error
            var a = f.Abort("INTERRUPTED").Select(x => x.ToString()).ToArray();
            Assert.Equal(new[] { "CancelEntryRemainder", "Flatten(2)", "Done(failed, INTERRUPTED)" }, a);
            Assert.Equal("Flatten(1)", f.EntryFill(1).Single().ToString());   // a late fill is closed at once
            Assert.Empty(f.Abort("AGAIN"));                                   // once only
            var g = new FillRules("p_0008", "long", 1, 20075);
            Assert.Equal(new[] { "CancelEntryRemainder", "Done(failed, INTERRUPTED)" }, g.Abort(null).Select(x => x.ToString()).ToArray());
        }

        [Fact]
        public void F2_AStopAlreadyPastThePriceFlattens()
        {
            var f = new FillRules("p_0007", "short", 2, 20125);
            f.LastPrice(20126);   // short: the stop is below the price now
            var a = f.EntryFill(1).Select(x => x.ToString()).ToArray();
            Assert.Equal(new[] { "CancelEntryRemainder", "Flatten(1)", "Done(failed, STOP_UNPLACEABLE)" }, a);
            Assert.Equal("Flatten(1)", f.EntryFill(1).Single().ToString());   // a late fill is flattened at once
        }

        [Fact]
        public void F3_StopRejectedOrNotAcknowledgedFlattens()
        {
            var f = new FillRules("p_0007", "long", 1, 20075);
            f.EntryFill(1, 20100);
            Assert.Equal(new[] { "Flatten(1)", "Done(failed, STOP_REJECTED)" }, f.StopState("Rejected").Select(x => x.ToString()).ToArray());
            var g = new FillRules("p_0008", "long", 1, 20075);
            g.Timer(100);
            g.EntryFill(1, 20100);
            Assert.Empty(g.Timer(3099));
            Assert.Equal(new[] { "Flatten(1)", "Done(failed, STOP_REJECTED)" }, g.Timer(3100).Select(x => x.ToString()).ToArray());
            Assert.Equal("AB:p_0008:X", new FillRules("p_0008", "long", 1, 20075).EntryFill(1, 20070).First(x => x.Kind == FillActionKind.Flatten).OrderName);
        }

        [Fact]
        public void F4_APartialFillAfter5SecondsKeepsWhatFilled()
        {
            var f = new FillRules("p_0007", "short", 3, 20125);
            f.EntryFill(1, 20100);
            f.StopState("Accepted");
            Assert.Empty(f.Timer(4999));
            Assert.Equal(new[] { "CancelEntryRemainder", "Done(filled, PARTIAL)" }, f.Timer(5000).Select(x => x.ToString()).ToArray());
            var none = new FillRules("p_0009", "short", 1, 20125);
            Assert.Equal(new[] { "CancelEntryRemainder", "Done(failed, ENTRY_TIMEOUT)" }, none.Timer(5000).Select(x => x.ToString()).ToArray());
        }

        [Fact]
        public void F5_EntryRejected()
        {
            var f = new FillRules("p_0007", "short", 1, 20125);
            Assert.Equal("Done(failed, ENTRY_REJECTED)", f.EntryRejected().Single().ToString());
            Assert.True(f.IsDone);
            var part = new FillRules("p_0010", "short", 2, 20125);
            part.EntryFill(1, 20100);
            part.StopState("Working");
            Assert.Equal("Done(filled, PARTIAL)", part.EntryRejected().Single().ToString());
        }
    }
}
