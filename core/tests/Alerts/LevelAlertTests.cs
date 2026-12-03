using System;
using System.Linq;
using AgentBridge.Core.Alerts;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using AgentBridge.Core.Redaction;
using AgentBridge.Core.Tests.Wire;
using AgentBridge.Core.Wire;
using Xunit;

namespace AgentBridge.Core.Tests.Alerts
{
    /// <summary>D-046 (T-125): alerts whose level follows a line on a chart.</summary>
    public class LevelAlertTests
    {
        private const string Mnq = "MNQ 12-26";
        private const string Vwap = "{'chartId':'c2','indicator':'VWAP','plot':'PlotVWAP'}";
        private DateTimeOffset now = new DateTimeOffset(2026, 9, 25, 13, 40, 0, TimeSpan.Zero);

        private AlertBook NewBook() { return new AlertBook(null, () => now); }

        private static AlertSpec Spec(string json) { return AlertSpec.Parse(BridgeJson.Parse(json.Replace('\'', '"'))); }

        private static readonly Period M5 = new Period("Minute", 5);

        /// <summary>A levelFrom spec as the AddOn hands it to Create: the chart resolved to its instrument and period.</summary>
        private static AlertSpec Line(string condition = "cross", string from = Vwap, string extra = "", string chartInstrument = Mnq)
        {
            var s = Spec("{'instrument':'MNQ 12-26','condition':'" + condition + "','levelFrom':" + from + extra + "}");
            s.LevelFrom.ChartInstrument = chartInstrument;
            s.LevelFrom.ChartPeriod = M5;
            return s;
        }

        private static LevelSource Source(string from, Period period = null)
        {
            var l = LevelSource.Parse(BridgeJson.Parse(from.Replace('\'', '"')));
            l.ChartInstrument = Mnq;
            l.ChartPeriod = period ?? M5;
            return l;
        }

        private static string KeyOf(string from) { return Source(from).Key; }

        [Fact]
        public void TheChartMustShowTheAlertsInstrument()
        {
            var ex = Assert.Throws<BridgeException>(() => NewBook().Create(Line(chartInstrument: "ES 12-26"), 0.25, 20100, null, true, 20090));
            Assert.Equal("levelFrom.chartId", ex.Details.GetString("field"));
            var unresolved = Spec("{'instrument':'MNQ 12-26','condition':'cross','levelFrom':" + Vwap + "}");
            Assert.Throws<ArgumentException>(() => NewBook().Create(unresolved, 0.25, 20100, null, true, 20090));
        }

        [Fact]
        public void TheKeyFollowsTheChartPeriodNotTheChartId()
        {
            Assert.Equal(KeyOf(Vwap), KeyOf(Vwap.Replace("c2", "c7")));
            Assert.NotEqual(KeyOf(Vwap), Source(Vwap, new Period("Minute", 1)).Key);
        }

        [Fact]
        public void AMovedDrawingRebasesWithoutFiring()
        {
            const string fib = "{'chartId':'c2','drawing':'AB_D_0016','fibLevel':61.8}";
            var b = NewBook();
            b.Create(Line("cross", fib), 0.25, 20100, null, true, 20090);
            Assert.Empty(b.OnLevel(KeyOf(fib), 20110));                          // dragged over the price: not a touch
            Assert.Equal(Side.Below, b.Find("a_0001").Ref);
            Assert.Single(b.OnPrice(Mnq, 20110));
        }

        [Fact]
        public void WithoutAPriceFeedALineMoveRebases()
        {
            var b = NewBook();
            b.Create(Line("cross"), 0.25, 20100, null, true, 20090);
            b.SetWatching(Mnq, null, false);
            Assert.Empty(b.OnLevel(KeyOf(Vwap), 20105));                          // the last price may be stale
            Assert.Equal(Side.Below, b.Find("a_0001").Ref);
        }

        [Fact]
        public void CreateNeedsTheLineValueAndDoesNotRoundIt()
        {
            var b = NewBook();
            var ex = Assert.Throws<BridgeException>(() => b.Create(Line(), 0.25, 20100, null, true));
            Assert.Equal("levelFrom", ex.Details.GetString("field"));
            Assert.Throws<BridgeException>(() => b.Create(Line(), 0.25, 20100, null, true, double.NaN));

            var r = b.Create(Line("crossAbove"), 0.25, 20110, null, true, 20105.123);
            Assert.Equal(20105.123, r.Alert.Level);
            Assert.Equal(now, r.Alert.LevelAt);
            Assert.True(r.Alert.Watching);
            Assert.Equal(new[] { AlertBook.NotePriceAlreadyAbove }, r.Notes.ToArray());   // judged against the line's value
            var j = r.Alert.ToJson(FakeData.Tz);
            Assert.Equal("VWAP", j.Get("levelFrom").GetString("indicator"));
            Assert.Equal(new[] { "chartId", "period", "indicator", "plot" }, j.Get("levelFrom").Properties.Select(p => p.Key).ToArray());
            Assert.Equal(JsonKind.Null, j.Get("notWatchingReason").Kind);
        }

        [Fact]
        public void TheLineMovingThroughTheLastPriceFires()
        {
            var b = NewBook();
            b.Create(Line("crossBelow"), 0.25, 20100, null, true, 20090);   // price above the line
            Assert.Empty(b.OnPrice(Mnq, 20101));
            Assert.Empty(b.OnLevel(KeyOf(Vwap), 20095));                    // moved, still below the price
            var fired = b.OnLevel(KeyOf(Vwap), 20102).Single();             // the line rose through the price
            Assert.Equal(Alert.Triggered, fired.State);
            Assert.Equal(20101, fired.Price);
            Assert.Equal(20102, fired.Level);
            Assert.False(fired.Late);
        }

        [Fact]
        public void APriceReachingTheLineFires()
        {
            var b = NewBook();
            b.Create(Line("crossAbove"), 0.25, 20080, null, true, 20090);
            b.OnLevel(KeyOf(Vwap), 20092);
            Assert.Empty(b.OnPrice(Mnq, 20091.75));
            Assert.Equal(20092.5, b.OnPrice(Mnq, 20092.5).Single().Price);
        }

        [Fact]
        public void ARedefinedLineRebasesWithoutFiring()
        {
            // A new session recomputes R1 below the price: price never reached it, so no alert.
            var b = NewBook();
            const string r1 = "{'chartId':'c2','indicator':'Pivots','plot':'R1'}";
            b.Create(Line("crossAbove", r1), 0.25, 20100, null, true, 20150);
            Assert.Empty(b.OnLevel(KeyOf(r1), 20050, null, true));
            var a = b.Find("a_0001");
            Assert.Equal(20050, a.Level);
            Assert.Equal(Side.Above, a.Ref);
            // Then price falls under the new R1 and comes back up through it: that fires.
            Assert.Empty(b.OnPrice(Mnq, 20040));
            Assert.Single(b.OnPrice(Mnq, 20050));
        }

        [Fact]
        public void AMissingLineStopsWatchingAndItsReturnRebases()
        {
            var b = NewBook();
            b.Create(Line("cross"), 0.25, 20100, null, true, 20090);
            Assert.Empty(b.OnLevel(KeyOf(Vwap), null, Alert.IndicatorNotFound));
            var a = b.Find("a_0001");
            Assert.False(a.Watching);
            Assert.Equal(Alert.IndicatorNotFound, a.NotWatchingReason);

            b.SetWatching(Mnq, null, true);                                      // the feed is fine: the line is still missing
            Assert.Equal(Alert.IndicatorNotFound, b.Find("a_0001").NotWatchingReason);
            Assert.Empty(b.OnPrice(Mnq, 20085));                                 // not compared while missing

            Assert.Empty(b.OnLevel(KeyOf(Vwap), 20110));                         // back, on the other side: re-base only
            a = b.Find("a_0001");
            Assert.True(a.Watching);
            Assert.Equal(Side.Below, a.Ref);
            Assert.Single(b.OnPrice(Mnq, 20110.25));
        }

        [Fact]
        public void BadValuesMeanMissing()
        {
            var b = NewBook();
            b.Create(Line(), 0.25, 20100, null, true, 20090);
            foreach (var v in new double?[] { null, double.NaN, double.PositiveInfinity, 0, -5 })
            {
                b.OnLevel(KeyOf(Vwap), v);
                Assert.Equal(Alert.NoValue, b.Find("a_0001").NotWatchingReason);
            }
            Assert.Throws<ArgumentException>(() => b.OnLevel(KeyOf(Vwap), null, "SOMETHING"));
        }

        [Fact]
        public void AlertsOnTheSameLineShareOneKey()
        {
            var b = NewBook();
            b.Create(Line("cross", "{'chartId':'c2','indicator':'EMA','plot':'EMA','params':{'Period':8,'BarsRequired':1}}"), 0.25, 20100, null, true, 20090);
            b.Create(Line("crossAbove", "{'chartId':'c2','indicator':'EMA','plot':'EMA','params':{'BarsRequired':1,'Period':8}}"), 0.25, 20100, null, true, 20090);
            b.Create(Line(), 0.25, 20100, null, true, 20090);
            var keys = b.LevelSources().Select(s => s.Key).ToList();
            Assert.Equal(2, keys.Count);
            Assert.Equal(2, b.List("active").Count(a => a.LevelFrom.Key == keys.First(k => k.Contains("EMA"))));
        }

        [Fact]
        public void ParamsThatTheRedactorWouldScrubAreRefused()
        {
            var ex = Assert.Throws<BridgeException>(() => Line("cross", "{'chartId':'c2','indicator':'Pivots','plot':'R1','params':{'token':1}}"));
            Assert.Equal("levelFrom.params", ex.Details.GetString("field"));

            var b = NewBook();
            var r = b.Create(Line("cross", "{'chartId':'c2','indicator':'EMA','plot':'EMA','params':{'Period':8}}"), 0.25, 20100, null, true, 20090);
            int scrubbed;
            Redactor.Scrub(r.ToJson(FakeData.Tz), out scrubbed);
            Assert.Equal(0, scrubbed);
        }

        [Fact]
        public void StoreKeepsTheLineAndALoadRebasesFirst()
        {
            var b = NewBook();
            b.Create(Line("crossAbove", "{'chartId':'c2','drawing':'AB_D_0016','fibLevel':61.8}"), 0.25, 20100, null, true, 20120);
            var l = AlertBook.Parse(b.ToJson(), null, () => now);
            var a = l.Find("a_0001");
            Assert.Equal(61.8, a.LevelFrom.FibLevel);
            Assert.Null(a.LevelAt);                                               // not stored: the line is read again after a load
            Assert.False(a.Watching);
            l.SetWatching(Mnq, null, true);
            Assert.Equal(Alert.NoValue, l.Find("a_0001").NotWatchingReason);   // not watching until the line is read again

            // A price before the first read is only remembered; the first read re-bases; nothing is "late".
            Assert.Empty(l.OnPrice(Mnq, 20130));
            Assert.Empty(l.OnLevel(l.LevelSources().Single().Key, 20125));
            Assert.Equal(Side.Above, l.Find("a_0001").Ref);
            Assert.Empty(l.OnPrice(Mnq, 20124));
            var fired = l.OnPrice(Mnq, 20126).Single();
            Assert.False(fired.Late);
        }

        [Fact]
        public void TheStoredFileDoesNotChangeWhenOnlyTheLineMoves()
        {
            var b = NewBook();
            b.Create(Line(), 0.25, 20100, null, true, 20090);
            var before = b.ToJson();
            b.OnLevel(KeyOf(Vwap), 20091.5);
            b.OnLevel(KeyOf(Vwap), 20092.75);
            Assert.Equal(before, b.ToJson());                                   // no rewrite 4× a second
            Assert.Equal(20092.75, b.Find("a_0001").Level);                     // the live level still moves
            Assert.Equal(20090, AlertBook.Parse(before, null, () => now).Find("a_0001").Level);
        }

        // ---- T-125b: candle-close alerts on a line ----

        private static AlertSpec CloseLine(string condition, string from = Vwap)
        {
            return Line(condition, from, ",'on':'barClose','period':{'type':'Minute','value':5}");
        }

        private static readonly DateTimeOffset Bar1 = new DateTimeOffset(2026, 9, 25, 13, 45, 0, TimeSpan.Zero);

        [Fact]
        public void ACloseAboveTheLineOnThatBarFires()
        {
            var b = NewBook();
            b.Create(CloseLine("crossAbove"), 0.25, 20090, Bar1.AddMinutes(-5), true, 20095);   // last close under the line
            b.OnLevel(KeyOf(Vwap), 20200);                                                   // a poll of the forming bar: shown, never judged
            Assert.Equal(20200, b.Find("a_0001").Level);
            Assert.Equal(Alert.Active, b.Find("a_0001").State);

            // The close is compared with the line of the same bar (20093), not the polled 20200.
            var fired = b.OnBarClose(Mnq, M5, Bar1, 20094, s => new LineValue(20093)).Single();
            Assert.Equal(20094, fired.Price);
            Assert.Equal(20093, fired.Level);
        }

        [Fact]
        public void AWickThroughTheLineDoesNotFireACloseAlert()
        {
            var b = NewBook();
            b.Create(CloseLine("crossAbove"), 0.25, 20090, Bar1.AddMinutes(-5), true, 20095);
            Assert.Empty(b.OnPrice(Mnq, 20100));                                              // a trade above the line: tick alerts only
            Assert.Empty(b.OnBarClose(Mnq, M5, Bar1, 20094, s => new LineValue(20095)));        // closed back under
        }

        [Fact]
        public void ALineThatJumpsAtTheSessionStartDoesNotFire()
        {
            const string r1 = "{'chartId':'c2','indicator':'Pivots','plot':'R1'}";
            var b = NewBook();
            b.Create(CloseLine("crossAbove", r1), 0.25, 20100, Bar1.AddMinutes(-5), true, 20150);
            Assert.Empty(b.OnBarClose(Mnq, M5, Bar1, 20100, s => new LineValue(20050, true)));  // new session: R1 now under the close
            Assert.Equal(Side.Above, b.Find("a_0001").Ref);
            Assert.Empty(b.OnBarClose(Mnq, M5, Bar1.AddMinutes(5), 20040, s => new LineValue(20050)));
            Assert.Single(b.OnBarClose(Mnq, M5, Bar1.AddMinutes(10), 20060, s => new LineValue(20050)));
        }

        [Fact]
        public void NoLineValueLeavesTheBarUnevaluated()
        {
            var b = NewBook();
            b.Create(CloseLine("crossAbove"), 0.25, 20090, Bar1.AddMinutes(-5), true, 20095);
            Assert.Empty(b.OnBarClose(Mnq, M5, Bar1, 20100, s => new LineValue(null)));
            Assert.Empty(b.OnBarClose(Mnq, M5, Bar1, 20100));                                 // no line reader at all
            Assert.Single(b.OnBarClose(Mnq, M5, Bar1, 20100, s => new LineValue(20095)));      // a second chart has it
        }

        [Fact]
        public void ACloseAlertOnALineSurvivesAStoreAndRebasesFirst()
        {
            var b = NewBook();
            b.Create(CloseLine("crossAbove"), 0.25, 20090, Bar1.AddMinutes(-5), true, 20095);
            var l = AlertBook.Parse(b.ToJson(), null, () => now);
            Assert.Equal(AlertSpec.OnBarClose, l.Find("a_0001").On);
            Assert.Empty(l.OnBarClose(Mnq, M5, Bar1, 20100, s => new LineValue(20095)));       // first bar after a load: re-base
            Assert.Empty(l.OnBarClose(Mnq, M5, Bar1.AddMinutes(5), 20090, s => new LineValue(20095)));
            Assert.False(l.OnBarClose(Mnq, M5, Bar1.AddMinutes(10), 20100, s => new LineValue(20095)).Single().Late);
        }
    }
}
