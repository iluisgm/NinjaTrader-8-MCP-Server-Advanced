using System;
using System.Collections.Generic;
using System.Linq;
using AgentBridge.Core.Http;
using AgentBridge.Core.Trade;
using Xunit;

namespace AgentBridge.Core.Tests.Trade
{
    /// <summary>The state rules of the direct operations (spec §2.4). A stop is a stop whoever placed it: no test here names an owner (D-069).</summary>
    public class DirectChecksTests
    {
        private const string Mnq = "MNQ 12-26";
        private static readonly PositionRow Long2 = new PositionRow { Account = "Sim101", Instrument = Mnq, Side = "long", Qty = 2, AvgPrice = 20000 };
        private static readonly PositionRow Short2 = new PositionRow { Account = "Sim101", Instrument = Mnq, Side = "short", Qty = 2, AvgPrice = 20000 };

        private static OrderRow Stop(string id, double price, string name = "ForeignStop", string action = "Sell", bool working = true, string type = "StopMarket")
        {
            return new OrderRow { OrderId = id, Account = "Sim101", Instrument = Mnq, Name = name, Action = action, Type = type, State = working ? "Working" : "Cancelled", Working = working, Qty = 2, StopPrice = price };
        }

        private static string Code(Action a)
        {
            var ex = Assert.Throws<BridgeException>(a);
            return ex.Error.Code;
        }

        [Fact]
        public void ProtectiveStopsAreWorkingStopsOnTheClosingSide_WhateverTheirName()
        {
            var orders = new List<OrderRow>
            {
                Stop("a", 19950, "SyncStop"), Stop("b", 19900, "Stop1"), Stop("c", 20100, "x", "BuyToCover"), Stop("d", 19800, working: false),
                new OrderRow { OrderId = "e", Instrument = Mnq, Action = "Sell", Type = "Limit", Working = true, Qty = 1 },
                new OrderRow { OrderId = "f", Instrument = "MES 12-26", Action = "Sell", Type = "StopMarket", Working = true, Qty = 1, StopPrice = 5000 },
            };
            Assert.Equal(new[] { "a", "b" }, DirectChecks.ProtectiveStops(orders, Mnq, "long").Select(o => o.OrderId).ToArray());
            Assert.Equal(new[] { "c" }, DirectChecks.ProtectiveStops(orders, Mnq, "short").Select(o => o.OrderId).ToArray());
            Assert.Equal(new[] { "a", "b", "c", "e" }, DirectChecks.WorkingOn(orders, Mnq).Select(o => o.OrderId).ToArray());
        }

        private static ScaleInRequest In(double expected = 19950) { return new ScaleInRequest { Account = "Sim101", Instrument = Mnq, Qty = 1, ExpectedPosition = new PositionNow("long", 2), ExpectedStopPrice = expected }; }

        [Fact]
        public void ScaleInNeedsExactlyOneStopAtThePriceTheCallerRead()
        {
            var one = new List<OrderRow> { Stop("a", 19950) };
            Assert.Equal("a", DirectChecks.ScaleIn(In(), Long2, one, 0.25).OrderId);
            Assert.Equal("STOP_MISSING", Code(() => DirectChecks.ScaleIn(In(), Long2, new List<OrderRow>(), 0.25)));
            Assert.Equal("STOP_AMBIGUOUS", Code(() => DirectChecks.ScaleIn(In(), Long2, new List<OrderRow> { Stop("a", 19950), Stop("b", 19900) }, 0.25)));
            Assert.Equal("STOP_CHANGED", Code(() => DirectChecks.ScaleIn(In(19940), Long2, one, 0.25)));
        }

        [Fact]
        public void ScaleOutIsBelowThePositionAndAmbiguousStopsAreRefused()
        {
            var r = new ScaleOutRequest { Account = "Sim101", Instrument = Mnq, Qty = 1, ExpectedPosition = new PositionNow("long", 2) };
            Assert.Equal("a", DirectChecks.ScaleOut(r, Long2, new List<OrderRow> { Stop("a", 19950) }).OrderId);
            Assert.Null(DirectChecks.ScaleOut(r, Long2, new List<OrderRow>()));   // no stop at all: nothing to resize, the exit still goes
            r.Qty = 2;
            Assert.Equal("INVALID_ARGUMENT", Code(() => DirectChecks.ScaleOut(r, Long2, new List<OrderRow>())));
            r.Qty = 1;
            Assert.Equal("STOP_AMBIGUOUS", Code(() => DirectChecks.ScaleOut(r, Long2, new List<OrderRow> { Stop("a", 19950), Stop("b", 19900) })));
        }

        [Fact]
        public void CloseNeverReversesAndAPartIsATrim()
        {
            var all = new CloseRequest { Account = "Sim101", Instrument = Mnq, ExpectedPosition = new PositionNow("long", 2) };
            Assert.Null(DirectChecks.Close(all, Long2, new List<OrderRow> { Stop("a", 19950), Stop("b", 19900) }));   // all: a close out, however many stops
            all.Qty = 3;
            Assert.Equal("INVALID_ARGUMENT", Code(() => DirectChecks.Close(all, Long2, new List<OrderRow>())));
            all.Qty = 1;
            Assert.Equal("a", DirectChecks.Close(all, Long2, new List<OrderRow> { Stop("a", 19950) }).OrderId);
            Assert.Equal("STOP_AMBIGUOUS", Code(() => DirectChecks.Close(all, Long2, new List<OrderRow> { Stop("a", 19950), Stop("b", 19900) })));
        }

        [Fact]
        public void CancelNeedsAWorkingOrderOfTheNamedAccountWithTheExpectedName()
        {
            var req = new CancelRequest { Account = "Sim101", OrderId = "a" };
            DirectChecks.CheckOrderRemoval(req, Stop("a", 19950));
            Assert.Equal("ORDER_NOT_FOUND", Code(() => DirectChecks.CheckOrderRemoval(req, null)));
            req.ExpectName = "Other";
            Assert.Equal("ORDER_NOT_FOUND", Code(() => DirectChecks.CheckOrderRemoval(req, Stop("a", 19950, "ForeignStop"))));
            req.ExpectName = null;
            var done = Assert.Throws<BridgeException>(() => DirectChecks.CheckOrderRemoval(req, Stop("a", 19950, working: false)));
            Assert.Equal("ORDER_NOT_WORKING", done.Error.Code);
            Assert.Equal("Cancelled", done.Details.GetString("state"));
        }

        [Fact]
        public void CloseOutActsOnTheNamedInstrumentsOrOnEveryInstrumentWithAPositionOrAWorkingOrder()
        {
            var positions = new[] { Long2, new PositionRow { Account = "Sim101", Instrument = "MES 12-26", Side = "short", Qty = 1 } };
            var orders = new[] { Stop("a", 19950), new OrderRow { OrderId = "z", Instrument = "MGC 12-26", Working = true } };
            var every = DirectChecks.CloseOutInstruments(new CloseOutRequest { Account = "Sim101" }, positions, orders);
            Assert.Equal(new[] { Mnq, "MES 12-26", "MGC 12-26" }, every.ToArray());
            var named = DirectChecks.CloseOutInstruments(new CloseOutRequest { Account = "Sim101", Instruments = new List<string> { "MES 12-26" } }, positions, orders);
            Assert.Equal(new[] { "MES 12-26" }, named.ToArray());
        }

        // ---- move_stop ----

        private static MoveStopRequest Move(double? to = 19960, double? expected = 19950, bool allowLoosen = false, bool create = false, string orderId = null, bool breakeven = false, int offset = 0)
        {
            return new MoveStopRequest { Account = "Sim101", Instrument = Mnq, ExpectedPosition = new PositionNow("long", 2), ToPrice = to, Breakeven = breakeven, OffsetTicks = offset, ExpectedStopPrice = expected, AllowLoosen = allowLoosen, CreateIfMissing = create, OrderId = orderId };
        }

        private static DirectChecks.MoveStopAnalysis Analyse(MoveStopRequest r, PositionRow p, IList<OrderRow> stops, OrderRow named = null, double last = 20000)
        {
            return DirectChecks.AnalyseMoveStop(r, p, stops, named, 0.25, last, 4);
        }

        [Fact]
        public void TowardPriceIsATightenAwayIsALoosenAndTheGateSeesIt()
        {
            var stops = new List<OrderRow> { Stop("a", 19950) };
            var tighten = Analyse(Move(19960), Long2, stops);
            Assert.Equal("tighten", tighten.Direction);
            Assert.False(tighten.Loosens);
            DirectChecks.VerifyMoveStop(tighten);
            var loosen = Analyse(Move(19940), Long2, stops);
            Assert.Equal("loosen", loosen.Direction);
            Assert.True(loosen.Loosens);
            Assert.Equal("WOULD_LOOSEN_STOP", Code(() => DirectChecks.VerifyMoveStop(loosen)));
            var allowed = Analyse(Move(19940, allowLoosen: true), Long2, stops);
            DirectChecks.VerifyMoveStop(allowed);   // refused only without allowLoosen
            Assert.Equal("same", Analyse(Move(19950), Long2, stops).Direction);
            // a short: the stop is above the market, toward price is down
            var shortStops = new List<OrderRow> { Stop("s", 20050, action: "BuyToCover") };
            Assert.Equal("tighten", Analyse(Move(20040, 20050), Short2, shortStops).Direction);
            Assert.Equal("loosen", Analyse(Move(20060, 20050), Short2, shortStops).Direction);
        }

        [Fact]
        public void BreakevenIsTheAveragePriceOffsetInTheProfitDirectionAndRoundedToTheTick()
        {
            var stops = new List<OrderRow> { Stop("a", 19950) };
            var be = Analyse(Move(to: null, breakeven: true, offset: 2), Long2, stops, last: 20100);
            Assert.Equal(20000.5, be.NewPrice);
            var shortBe = Analyse(Move(to: null, breakeven: true, offset: 2), Short2, new List<OrderRow> { Stop("s", 20050, action: "BuyToCover") }, last: 19900);
            Assert.Equal(19999.5, shortBe.NewPrice);
        }

        [Fact]
        public void TheStateRefusalsComeFromVerifyAfterTheGate()
        {
            var stops = new List<OrderRow> { Stop("a", 19950) };
            Assert.Equal("STOP_CHANGED", Code(() => DirectChecks.VerifyMoveStop(Analyse(Move(expected: 19940), Long2, stops))));
            Assert.Equal("INVALID_ARGUMENT", Code(() => DirectChecks.VerifyMoveStop(Analyse(Move(expected: null), Long2, stops))));
            Assert.Equal("STOP_MISSING", Code(() => DirectChecks.VerifyMoveStop(Analyse(Move(), Long2, new List<OrderRow>()))));
            Assert.Equal("STOP_AMBIGUOUS", Code(() => DirectChecks.VerifyMoveStop(Analyse(Move(), Long2, new List<OrderRow> { Stop("a", 19950), Stop("b", 19900) }))));
            var two = new List<OrderRow> { Stop("a", 19950), Stop("b", 19900) };
            var byId = Analyse(Move(19910, 19900, orderId: "b"), Long2, two, two[1]);
            DirectChecks.VerifyMoveStop(byId);
            Assert.Equal("b", byId.Stop.OrderId);
            Assert.Equal("ORDER_NOT_FOUND", Code(() => DirectChecks.VerifyMoveStop(Analyse(Move(orderId: "zzz"), Long2, two, null))));
            Assert.Equal("STOP_WRONG_SIDE", Code(() => DirectChecks.VerifyMoveStop(Analyse(Move(20001), Long2, stops))));
            Assert.Equal("STOP_TOO_CLOSE", Code(() => DirectChecks.VerifyMoveStop(Analyse(Move(19999.5), Long2, stops))));
        }

        [Fact]
        public void CreateIfMissingPlacesOneForTheWholePosition_AndNeedsNoExpectedStop()
        {
            var a = Analyse(Move(19950, expected: null, create: true), Long2, new List<OrderRow>());
            Assert.Equal("created", a.Direction);
            Assert.Null(a.Stop);
            DirectChecks.VerifyMoveStop(a);
            Assert.False(a.Loosens);
        }

        [Fact]
        public void ALoosenIsRiskIncreasingToTheGateButThereIsNoDailyLossRoomMathHere_A19()
        {
            var a = Analyse(Move(19940, allowLoosen: true), Long2, new List<OrderRow> { Stop("a", 19950) });
            var g = new GateInput { Op = TradeAction.MoveStop, Loosens = a.Loosens, DailyLossGuard = true, DailyLossBlocked = true, Position = new PositionNow("long", 2), ExpectedPosition = new PositionNow("long", 2) };
            Assert.Equal("DAILY_LOSS_LIMIT", TradeGate.Decide(g));   // blocked and guard on: refused
            g.DailyLossBlocked = false;
            Assert.Equal("allow", TradeGate.Decide(g));              // not blocked: nothing more is computed
        }
    }
}
