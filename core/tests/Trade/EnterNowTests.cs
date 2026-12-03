using System;
using System.Collections.Generic;
using System.Linq;
using AgentBridge.Core.Config;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using AgentBridge.Core.Plans;
using AgentBridge.Core.Trade;
using Xunit;

namespace AgentBridge.Core.Tests.Trade
{
    /// <summary>
    /// The enter-now plan the bridge builds for enter_position (D-065) and the A-15 pre-flight: a failing trigger-time check refuses the call
    /// before anything is armed. Friday 2026-09-25 09:40 New York (EDT). MNQ: tick 0.25, $2 a point.
    /// </summary>
    public class EnterNowTests
    {
        private static readonly InstrumentFacts Mnq = new InstrumentFacts { FullName = "MNQ 12-26", TickSize = 0.25, PointValue = 2 };
        private static readonly DateTimeOffset Now = new DateTimeOffset(2026, 9, 25, 9, 40, 1, TimeSpan.FromHours(-4));

        private static EnterRequest Req(string stop = "{\"type\":\"ticks\",\"ticks\":40}", string who = "\"qty\":1")
        {
            var body = BridgeJson.Parse("{\"requestId\":\"enter-0001\",\"account\":\"Sim101\",\"instrument\":\"MNQ 12-26\",\"hostChartId\":\"c1\",\"side\":\"long\"," + who + ",\"stop\":" + stop + "}");
            return TradeRequests.ParseEnter(body);
        }

        private static MarketSnapshot Snap(Action<MarketSnapshot> tweak = null)
        {
            var s = new MarketSnapshot
            {
                Now = Now, AccountKind = "live", AccountConnected = true, DataConnected = true, PositionSide = "flat", PositionQty = 0,
                LastPrice = 20000, LastPriceTime = Now.AddSeconds(-1), TickSize = 0.25, PointValue = 2, Config = BridgeConfig.Parse("{\"maxQtyCeiling\":3}"),
            };
            if (tweak != null) tweak(s);
            return s;
        }

        private static TriggerInput Input(double stop = 19990)
        {
            return new TriggerInput { TriggerBarTime = Now.AddSeconds(-1), BarPeriod = TimeSpan.FromSeconds(30), Condition = EvalResult<bool>.Of(true), Stop = EvalResult<double>.Of(stop) };
        }

        // ---- the draft ----

        [Fact]
        public void AFixedSizeEntryNowPlanWithATickStop()
        {
            var d = EnterNow.Build(Req(), Mnq);
            Assert.Equal("Entry now (agent)", d.Name);
            Assert.Equal("entry", d.Intent);
            Assert.Equal(ConditionKind.Now, d.Trigger.Kind);
            Assert.Equal("flat", d.ExpectedPosition.Side);
            Assert.Equal("market", d.EntryType);
            Assert.Equal(Sizing.Fixed, d.Sizing.Mode);
            Assert.Equal(1, d.Sizing.Qty);
            Assert.Equal(1, d.MaxQty);
            Assert.Equal(StopRule.Distance, d.Stop.Type);
            Assert.Equal(40, d.Stop.Ticks);
            Assert.False(d.MaxRiskUsd.HasValue);
            Assert.True(d.BridgeBuilt);
        }

        [Fact]
        public void APriceStopAndAPlanRuleAreCarriedAsGiven()
        {
            Assert.Equal(StopRule.Price, EnterNow.Build(Req("{\"type\":\"price\",\"price\":19990}"), Mnq).Stop.Type);
            var rule = EnterNow.Build(Req("{\"type\":\"rule\",\"rule\":{\"type\":\"bar_extreme\",\"bar\":{\"extreme_of_last\":5},\"extreme\":\"auto\",\"offsetTicks\":10}}"), Mnq);
            Assert.Equal(StopRule.BarExtreme, rule.Stop.Type);
            Assert.Equal(10, rule.Stop.OffsetTicks);
        }

        [Fact]
        public void ABadPlanRuleComesBackAsInvalidArgumentInThePlanCheckersWords()
        {
            var ex = Assert.Throws<BridgeException>(() => EnterNow.Build(Req("{\"type\":\"rule\",\"rule\":{\"type\":\"price\"}}"), Mnq));
            Assert.Equal("INVALID_ARGUMENT", ex.Error.Code);
            Assert.StartsWith("stop.rule", ex.Details.GetString("field"));
            Assert.Contains("Nothing was sent", ex.Message);
        }

        [Theory]
        [InlineData(40, 1, 80)]    // $40 for 1 contract at $2 a point = 20 points = 80 ticks
        [InlineData(40, 2, 40)]    // the same $40 for the whole of 2 contracts = 10 points
        [InlineData(100, 2, 100)]  // $100 over 2 contracts = 25 points
        [InlineData(0.5, 1, 1)]    // never below one tick
        public void AUsdStopWithAQuantityIsTheLossOfTheWholePosition(double usd, int qty, int ticks)
        {
            Assert.Equal(ticks, EnterNow.UsdStopTicks(usd, qty, Mnq));
            var d = EnterNow.Build(Req("{\"type\":\"usd\",\"usd\":" + usd.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}", "\"qty\":" + qty), Mnq);
            Assert.Equal(ticks, d.Stop.Ticks);
        }

        [Fact]
        public void A17_WithRiskUsdAndADollarStopRiskSizesTheQuantityAndTheStopIsOnlyTheDistanceOfOneContract()
        {
            // $100 at $2 a point = 50 points = 200 ticks for one contract; riskUsd 200 then sizes 2 contracts at that distance.
            var d = EnterNow.Build(Req("{\"type\":\"usd\",\"usd\":100}", "\"riskUsd\":200"), Mnq);
            Assert.Equal(Sizing.Risk, d.Sizing.Mode);
            Assert.Equal(200, d.Sizing.RiskUsd);
            Assert.Equal(200, d.Stop.Ticks);
            Assert.Equal(EnterNow.RiskSizedMaxQty, d.MaxQty);   // the ceiling, not this, cuts it
            var o = EntryPreflight.Run(d, Snap(), Input());
            Assert.True(o.Ok, o.Code + " " + o.Detail);
            Assert.Equal(2, o.Decision.Qty);
            Assert.Equal(19950, o.Decision.StopPrice);
            Assert.Equal(200, o.Decision.RiskUsd);
        }

        [Fact]
        public void ABuiltPlanArmsEvenThoughAnAgentDraftedEntryWithFixedSizingIsRefused()
        {
            var store = new PlanStore(BridgeConfig.Parse("{\"maxQtyCeiling\":3}"), () => Now);
            var built = store.CreateDraft(EnterNow.Build(Req(), Mnq));
            var armed = store.Arm(built.PlanId, built.Revision, built.Hash, Now, p => null);
            Assert.True(armed.Ok, armed.Code + " " + armed.Message);
            // the same plan as the agent's own draft: D-003 (an entry sizes from risk) and "needs maxRiskUsd" still apply to it
            var agentDraft = PlanParser.Parse(BridgeJson.Parse(EnterNow.Build(Req(), Mnq).ToJson().ToString())).Draft;
            Assert.False(agentDraft.BridgeBuilt);
            var mine = store.CreateDraft(agentDraft);
            var refused = store.Arm(mine.PlanId, mine.Revision, mine.Hash, Now, p => null);
            Assert.False(refused.Ok);
            Assert.Equal("STATIC_ISSUES", refused.Code);
        }

        [Fact]
        public void TheCeilingRowOfArmPlanReadsOnlyAnExplicitMaxQtyOfTheAgentsOwnPlan()
        {
            Assert.Null(EnterNow.ExplicitMaxQty(EnterNow.Build(Req(), Mnq)));   // the bridge-built plan never goes through that row
            var agent = PlanParser.Parse(BridgeJson.Parse(EnterNow.Build(Req(), Mnq).ToJson().ToString())).Draft;
            Assert.Equal(1, EnterNow.ExplicitMaxQty(agent));
            Assert.Null(EnterNow.ExplicitMaxQty(null));
        }

        // ---- the pre-flight (A-15) ----

        [Fact]
        public void AGoodEntryPassesAndSaysWhatItWouldSend()
        {
            var o = EntryPreflight.Run(EnterNow.Build(Req(), Mnq), Snap(), Input());
            Assert.True(o.Ok);
            Assert.Equal(1, o.Decision.Qty);
            Assert.Equal(19990, o.Decision.StopPrice);   // 40 ticks below the last price of 20000
        }

        private static BridgeException Refused(EnterRequest r, MarketSnapshot s, TriggerInput i = null)
        {
            var o = EntryPreflight.Run(EnterNow.Build(r, Mnq), s, i ?? Input());
            Assert.False(o.Ok);
            return EntryPreflight.Refusal(o);
        }

        [Theory]
        [InlineData("{\"type\":\"price\",\"price\":20010}", "STOP_WRONG_SIDE")]
        [InlineData("{\"type\":\"price\",\"price\":19999.5}", "STOP_TOO_CLOSE")]
        [InlineData("{\"type\":\"ticks\",\"ticks\":2}", "STOP_TOO_CLOSE")]
        public void AWrongSideOrTooCloseStopIsRefusedWith409AndTheIdIsNotUsedUp(string stop, string code)
        {
            var i = Input(stop.Contains("20010") ? 20010 : stop.Contains("19999.5") ? 19999.5 : 19999.5);
            var ex = Refused(Req(stop), Snap(), i);
            Assert.Equal(code, ex.Error.Code);
            Assert.Equal(409, ex.Error.Status);
            Assert.Contains("Nothing was armed or sent", ex.Message);
            Assert.Contains("not used up", ex.Message);
        }

        [Fact]
        public void StrayWorkingOrdersOversizedAndRiskExceededAreRefused()
        {
            var stray = Refused(Req(), Snap(s => s.WorkingOrders.Add(new OrderInfo { OrderId = "o1", Name = "Stop1", Type = "StopMarket", Action = "Sell", Qty = 1, StopPrice = 19950 })));
            Assert.Equal("WORKING_ORDERS_PRESENT", stray.Error.Code);
            // $10 of risk, one contract risks $20
            var oversized = Refused(Req("{\"type\":\"price\",\"price\":19990}", "\"riskUsd\":10"), Snap());
            Assert.Equal("SETUP_OVERSIZED", oversized.Error.Code);
            // 2 contracts at $20 = $40, more than the $30 allowed
            var body = BridgeJson.Parse("{\"requestId\":\"enter-0001\",\"account\":\"Sim101\",\"instrument\":\"MNQ 12-26\",\"hostChartId\":\"c1\",\"side\":\"long\",\"qty\":2,\"stop\":{\"type\":\"price\",\"price\":19990},\"maxRiskUsd\":30}");
            var exceeded = Refused(TradeRequests.ParseEnter(body), Snap());
            Assert.Equal("RISK_EXCEEDED", exceeded.Error.Code);
        }

        [Fact]
        public void ARiskSizedEntryAboveTheCeilingIsCutAndTheCutIsReported_NotRefused()
        {
            var o = EntryPreflight.Run(EnterNow.Build(Req("{\"type\":\"price\",\"price\":19990}", "\"riskUsd\":100"), Mnq), Snap(), Input());
            Assert.True(o.Ok);
            Assert.Equal(3, o.Decision.Qty);          // $100 / $20 = 5 contracts, the ceiling is 3
            Assert.Equal(5, o.Decision.CappedFrom);
        }

        [Fact]
        public void ADisconnectedAccountAStalePriceAndAnUnsettledPositionHaveTheirOwnAnswers()
        {
            Assert.Equal("ACCOUNT_NOT_CONNECTED", Refused(Req(), Snap(s => s.AccountConnected = false)).Error.Code);
            Assert.Equal("STALE_PRICE", Refused(Req(), Snap(s => s.LastPriceTime = Now.AddSeconds(-30))).Error.Code);
            var unsettled = Refused(Req(), Snap(s => s.LastExecutionTime = Now.AddMilliseconds(-300)));
            Assert.Equal("POSITION_UNSETTLED", unsettled.Error.Code);
            Assert.Equal(409, unsettled.Error.Status);
        }

        [Fact]
        public void ACheckWithNoCodeOfItsOwnIsEntryRefusedWithTheCheckInDetails()
        {
            var o = new PreflightResult { Code = "SIZER_FAILED", Detail = "the sizer is not available" };
            var ex = EntryPreflight.Refusal(o);
            Assert.Equal("ENTRY_REFUSED", ex.Error.Code);
            Assert.Equal("SIZER_FAILED", ex.Details.GetString("code"));
        }

        [Fact]
        public void TheNoTradeWindowRefusesBeforeAnythingIsArmed()
        {
            var late = new DateTimeOffset(2026, 9, 25, 17, 0, 0, TimeSpan.FromHours(-4));
            var o = EntryPreflight.Run(EnterNow.Build(Req(), Mnq), Snap(s => { s.Now = late; s.LastPriceTime = late.AddSeconds(-1); }), Input());
            Assert.False(o.Ok);
            Assert.Equal("NO_TRADE_WINDOW", o.Code);
            Assert.Equal("ENTRY_REFUSED", EntryPreflight.Refusal(o).Error.Code);
        }

        [Fact]
        public void TheKindOfTheAccountChangesNothing()
        {
            var a = EntryPreflight.Run(EnterNow.Build(Req(), Mnq), Snap(s => s.AccountKind = "sim"), Input());
            var b = EntryPreflight.Run(EnterNow.Build(Req(), Mnq), Snap(s => s.AccountKind = "live"), Input());
            Assert.Equal(a.Decision.Qty, b.Decision.Qty);
            Assert.Equal(a.Decision.StopPrice, b.Decision.StopPrice);
        }
    }
}
