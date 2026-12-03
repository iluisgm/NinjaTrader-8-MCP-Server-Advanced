using System;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using AgentBridge.Core.Trade;
using Xunit;

namespace AgentBridge.Core.Tests.Trade
{
    /// <summary>The strict bodies of the trade routes (spec §2.3): the same rules as the TypeScript schemas.</summary>
    public class TradeRequestsTests
    {
        private static JsonValue J(string s) { return BridgeJson.Parse(s.Replace('\'', '"')); }

        private static string Field(Action a)
        {
            var ex = Assert.Throws<BridgeException>(a);
            Assert.Equal("INVALID_ARGUMENT", ex.Error.Code);
            Assert.Contains("Nothing was sent", ex.Message);
            return ex.Details.GetString("field");
        }

        private const string Enter = "'requestId':'enter-0001','account':'Sim101','instrument':'MNQ 12-26','hostChartId':'c1','side':'long'";

        [Fact]
        public void AnEnterWithAQtyAndAStopParses()
        {
            var r = TradeRequests.ParseEnter(J("{" + Enter + ",'qty':2,'stop':{'type':'ticks','ticks':40}}"));
            Assert.Equal("enter-0001", r.RequestId);
            Assert.Equal(2, r.Qty);
            Assert.False(r.RiskUsd.HasValue);
            Assert.Equal(StopSpec.Ticks, r.Stop.Type);
            Assert.Equal(40, r.Stop.TicksValue);
        }

        [Theory]
        [InlineData("'stop':{'type':'price','price':19990}", "price", 19990.0)]
        [InlineData("'stop':{'type':'usd','usd':100}", "usd", 100.0)]
        public void TheOtherStopKinds(string stop, string type, double value)
        {
            var r = TradeRequests.ParseEnter(J("{" + Enter + ",'qty':1," + stop + "}"));
            Assert.Equal(type, r.Stop.Type);
            Assert.Equal(value, type == "price" ? r.Stop.PriceValue : r.Stop.UsdValue);
        }

        [Fact]
        public void AUsdStopWithRiskUsdIsAllowedNow_A17()
        {
            var r = TradeRequests.ParseEnter(J("{" + Enter + ",'riskUsd':200,'stop':{'type':'usd','usd':100}}"));
            Assert.Equal(200, r.RiskUsd);
            Assert.False(r.Qty.HasValue);
            Assert.Equal(StopSpec.Usd, r.Stop.Type);
        }

        [Theory]
        [InlineData("{E,'qty':1}", "stop")]
        [InlineData("{E,'stop':{'type':'ticks','ticks':40}}", "qty")]
        [InlineData("{E,'qty':1,'riskUsd':50,'stop':{'type':'ticks','ticks':40}}", "riskUsd")]
        [InlineData("{E,'qty':0,'stop':{'type':'ticks','ticks':40}}", "qty")]
        [InlineData("{E,'qty':1.5,'stop':{'type':'ticks','ticks':40}}", "qty")]
        [InlineData("{E,'qty':1001,'stop':{'type':'ticks','ticks':40}}", "qty")]
        [InlineData("{E,'qty':1,'stop':{'type':'none'}}", "stop.type")]
        [InlineData("{E,'qty':1,'stop':{'type':'ticks','ticks':0}}", "stop.ticks")]
        [InlineData("{E,'qty':1,'stop':{'type':'price','price':-1}}", "stop.price")]
        [InlineData("{E,'qty':1,'stop':{'type':'usd','usd':100001}}", "stop.usd")]
        [InlineData("{E,'qty':1,'stop':{'type':'ticks','ticks':4,'price':1}}", "stop.price")]
        [InlineData("{E,'qty':1,'stop':{'type':'rule'}}", "stop.rule")]
        [InlineData("{E,'qty':1,'ultra':true,'stop':{'type':'ticks','ticks':40}}", "ultra")]
        public void ABadEnterIsInvalidArgumentNamingTheField(string template, string field)
        {
            var body = J(template.Replace("E,", Enter + ","));
            Assert.Equal(field, Field(() => TradeRequests.ParseEnter(body)));
        }

        [Theory]
        [InlineData("short")]
        [InlineData("")]
        [InlineData("abc def")]
        [InlineData("waytoolongwaytoolongwaytoolongwaytoolongwaytoolongwaytoolongwaytoolong")]
        public void ARequestIdOfTheWrongShapeIsRefused(string id)
        {
            var body = J("{'requestId':'" + id + "','account':'Sim101','instrument':'MNQ 12-26','qty':1,'expectedPosition':{'side':'long','qty':1}}");
            Assert.Equal("requestId", Field(() => TradeRequests.ParseClose(body)));
            Assert.Null(TradeRequests.RequestIdOf(body));
        }

        [Fact]
        public void RequestIdOfFindsAGoodOne()
        {
            Assert.Equal("a.b_c:d-12", TradeRequests.RequestIdOf(J("{'requestId':'a.b_c:d-12'}")));
            Assert.Null(TradeRequests.RequestIdOf(J("{}")));
            Assert.Null(TradeRequests.RequestIdOf(J("[]")));
        }

        [Fact]
        public void TheDirectBodiesParse()
        {
            var pos = "'expectedPosition':{'side':'long','qty':2}";
            var a = TradeRequests.ParseScaleIn(J("{'requestId':'add-00001','account':'Sim101','instrument':'MNQ 12-26','qty':1," + pos + ",'expectedStopPrice':19950}"));
            Assert.Equal(1, a.Qty);
            Assert.Equal("long", a.ExpectedPosition.Side);
            Assert.Equal(19950, a.ExpectedStopPrice);
            var o = TradeRequests.ParseScaleOut(J("{'requestId':'trim-0001','account':'Sim101','instrument':'MNQ 12-26','qty':1," + pos + "}"));
            Assert.Equal(2, o.ExpectedPosition.Qty);
            var c = TradeRequests.ParseClose(J("{'requestId':'close-001','account':'Sim101','instrument':'MNQ 12-26'," + pos + "}"));
            Assert.False(c.Qty.HasValue);
            Assert.Equal(1, TradeRequests.ParseClose(J("{'requestId':'close-001','account':'Sim101','instrument':'MNQ 12-26','qty':1," + pos + "}")).Qty);
            var f = TradeRequests.ParseCloseOut(J("{'requestId':'flat-0001','account':'Sim101','instruments':['MNQ 12-26','MES 12-26']}"));
            Assert.Equal(2, f.Instruments.Count);
            Assert.Null(TradeRequests.ParseCloseOut(J("{'requestId':'flat-0001','account':'Sim101'}")).Instruments);
            var x = TradeRequests.ParseCancelOrder(J("{'requestId':'canc-0001','account':'Sim101','orderId':'ord-1','expectName':'Stop1'}"));
            Assert.Equal("Stop1", x.ExpectName);
        }

        [Fact]
        public void MoveStopTakesAPriceOrBreakevenAndTheFlags()
        {
            var b = "'requestId':'move-0001','account':'Sim101','instrument':'MNQ 12-26','expectedPosition':{'side':'short','qty':1}";
            var p = TradeRequests.ParseMoveStop(J("{" + b + ",'to':{'price':20100},'expectedStopPrice':20150,'allowLoosen':true,'orderId':'o9'}"));
            Assert.Equal(20100, p.ToPrice);
            Assert.True(p.AllowLoosen);
            Assert.False(p.CreateIfMissing);
            Assert.Equal("o9", p.OrderId);
            var be = TradeRequests.ParseMoveStop(J("{" + b + ",'to':{'breakeven':true,'offsetTicks':2},'createIfMissing':true}"));
            Assert.True(be.Breakeven);
            Assert.False(be.ToPrice.HasValue);
            Assert.Equal(2, be.OffsetTicks);
            Assert.True(be.CreateIfMissing);
            Assert.False(be.ExpectedStopPrice.HasValue);
            Assert.Equal("to", Field(() => TradeRequests.ParseMoveStop(J("{" + b + ",'to':{}}"))));
            Assert.Equal("to.offsetTicks", Field(() => TradeRequests.ParseMoveStop(J("{" + b + ",'to':{'breakeven':true,'offsetTicks':101}}"))));
            Assert.Equal("to.breakeven", Field(() => TradeRequests.ParseMoveStop(J("{" + b + ",'to':{'breakeven':false}}"))));
            Assert.Equal("to.offsetTicks", Field(() => TradeRequests.ParseMoveStop(J("{" + b + ",'to':{'price':1,'offsetTicks':1}}"))));
        }

        [Fact]
        public void ArmTakesThePlanIdFromThePathAndTheHashFromDraftPlan()
        {
            var a = TradeRequests.ParseArm(J("{'requestId':'arm-00001','account':'Sim101','revision':1,'hash':'0123456789ab'}"), "p_0052");
            Assert.Equal("p_0052", a.PlanId);
            Assert.Equal(1, a.Revision);
            Assert.Equal("hash", Field(() => TradeRequests.ParseArm(J("{'requestId':'arm-00001','account':'Sim101','revision':1,'hash':'XYZ'}"), "p_0052")));
            Assert.Equal("revision", Field(() => TradeRequests.ParseArm(J("{'requestId':'arm-00001','account':'Sim101','revision':0,'hash':'0123456789ab'}"), "p_0052")));
            Assert.Equal("planId", Field(() => TradeRequests.ParseArm(J("{'requestId':'arm-00001','account':'Sim101','revision':1,'hash':'0123456789ab'}"), "plan")));
        }

        [Fact]
        public void ABodyThatIsNotAnObjectIsRefused()
        {
            Assert.Equal("(body)", Field(() => TradeRequests.ParseEnter(J("[]"))));
            Assert.Equal("instruments", Field(() => TradeRequests.ParseCloseOut(J("{'requestId':'flat-0001','account':'Sim101','instruments':[]}"))));
        }
    }
}
