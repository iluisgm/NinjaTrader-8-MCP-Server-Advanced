using System;
using System.Collections.Generic;
using System.Linq;
using AgentBridge.Core.Json;
using AgentBridge.Core.Plans;
using Xunit;

namespace AgentBridge.Core.Tests.Plans
{
    /// <summary>D-052 (T-135): bar_extreme with extreme_of_run, the stop that holds the pullback low.</summary>
    public class RunStopTests
    {
        private static JsonValue J(string s) { return BridgeJson.Parse(s.Replace('\'', '"')); }

        private const string RunBelowEma = "{'extreme_of_run':{'close':'below','level':{'indicator':'EMA','plot':'EMA'}},'within':WITHIN}";

        private static string Plan(string bar, string side = "long")
        {
            return "{'name':'n','account':'Sim101','instrument':'MNQ 12-26','hostChartId':'c1','intent':'entry','side':'" + side + "'," +
                   "'expectedPosition':{'side':'flat'},'trigger':{'condition':{'close':'above','level':1}},'entry':{'type':'market'}," +
                   "'stop':{'type':'bar_extreme','bar':" + bar + ",'extreme':'auto'},'sizing':{'mode':'risk','riskUsd':100},'maxQty':1}";
        }

        private static PlanParseResult Parse(string bar, string side = "long") { return PlanParser.Parse(J(Plan(bar, side))); }

        private static StopRule Stop(int within, string side = "long", string run = null)
        {
            var bar = run != null ? "{'extreme_of_run':" + run + ",'within':" + within + "}" : RunBelowEma.Replace("WITHIN", within.ToString());
            var r = Parse(bar, side);
            Assert.True(r.Ok, string.Join("; ", r.Issues.Select(i => i.Code + " " + i.Path + " " + i.Message)));
            return r.Draft.Stop;
        }

        private static readonly DateTimeOffset T0 = new DateTimeOffset(2026, 9, 25, 13, 30, 0, TimeSpan.Zero);

        /// <summary>Rows oldest first: (open, high, low, close), 30 s apart; the last row is the trigger bar. The EMA is 100 on every bar.</summary>
        private static EvalContext Ctx(string side, params double[][] ohlc)
        {
            var rows = ohlc.Select((b, i) => new EvalBar { Time = T0.AddSeconds(30 * i), O = b[0], H = b[1], L = b[2], C = b[3] }).ToList();
            return new EvalContext
            {
                Instrument = "MNQ 12-26", TickSize = 0.25, Side = side, Bars = new ArrayBarView(rows), Now = T0.AddSeconds(30 * rows.Count),
                IndicatorLevels = new Flat(100, rows.Count),
            };
        }

        private sealed class Flat : IIndicatorLevels
        {
            private readonly double _v;
            private readonly int _bars;
            public Flat(double v, int bars) { _v = v; _bars = bars; }
            public double? Value(string indicator, string plot, IDictionary<string, JsonValue> ps, int barsAgo, out string missing)
            {
                missing = barsAgo < _bars ? null : "no value on that bar";
                return barsAgo < _bars ? _v : (double?)null;
            }
        }

        /// <summary>Two bars above the EMA, a pullback of three closes below it (low 97 in the middle), two bars back above.</summary>
        private static EvalContext Pullback(string side = "long", double afterRunLow = 99.5)
        {
            return Ctx(side,
                new[] { 102.0, 102.5, 101, 102 },    // 6 ago: above
                new[] { 102.0, 102, 100.5, 101 },    // 5 ago: above
                new[] { 101.0, 101, 98, 99 },        // 4 ago: close below: run start
                new[] { 99.0, 99.5, 97, 98.5 },      // 3 ago: the pullback low
                new[] { 98.5, 100, 99, 99.5 },       // 2 ago: close below: run end
                new[] { 99.5, 101, afterRunLow, 100.5 }, // 1 ago: back above
                new[] { 100.5, 102, 100, 101.5 });   // trigger bar
        }

        [Fact]
        public void ItPicksTheLowOfTheLastPullbackNotOfTheLastNBars()
        {
            var ctx = Pullback();
            var bar = Evaluator.Bar(Stop(20).Bar, ctx);
            Assert.True(bar.Ok, bar.Detail);
            Assert.Equal(3, bar.Value);
            Assert.Equal("run 13:31:00–13:32:00 (3 bars, close below EMA.EMA); lowest low at 13:31:30", bar.Detail);

            var stop = Evaluator.Stop(Stop(20), ctx);
            Assert.Equal(96.75, stop.Value);                                   // 97 − 1 tick (default offset)
            Assert.Equal(bar.Detail, stop.Detail);                             // the check line can show which run

            // The old way: "last 3 bars" has already slid past the pullback and gives a tighter stop.
            var last3 = EvalFixture.Draft("{'close':'above','level':1}", "{'type':'bar_extreme','bar':{'extreme_of_last':3},'extreme':'auto'}").Stop;
            Assert.Equal(98.75, Evaluator.Stop(last3, ctx).Value);
        }

        [Fact]
        public void BarsAfterTheRunCountToo()
        {
            var bar = Evaluator.Bar(Stop(20).Bar, Pullback(afterRunLow: 96));
            Assert.Equal(1, bar.Value);                                       // the bar that came back up wicked lower
        }

        [Fact]
        public void NoRunInTheWindowFailsClosed()
        {
            var bar = Evaluator.Bar(Stop(1).Bar, Pullback());                 // only 1 bar back: it closed above
            Assert.False(bar.Ok);
            Assert.Equal(EvalCodes.StopUnresolved, bar.Code);
            Assert.Contains("was not true in the last 1 bar", bar.Detail);
            Assert.Equal(EvalCodes.StopUnresolved, Evaluator.Stop(Stop(1), Pullback()).Code);
        }

        [Fact]
        public void ARunWhoseStartIsOutsideTheWindowFailsClosed()
        {
            var bar = Evaluator.Bar(Stop(3).Bar, Pullback());                 // run end 2 ago, run still true 3 ago, window ends
            Assert.False(bar.Ok);
            Assert.Equal(EvalCodes.StopUnresolved, bar.Code);
            Assert.Contains("start is not inside the window", bar.Detail);
            Assert.True(Evaluator.Bar(Stop(5).Bar, Pullback()).Ok);          // the bar before the run start is inside: found
        }

        [Fact]
        public void TooFewBarsLoadedFailsClosed()
        {
            // Every loaded bar before the trigger closed below: the run's start cannot be seen.
            var ctx = Ctx("long", new[] { 99.0, 99.5, 98, 99 }, new[] { 99.0, 99.5, 97, 98.5 }, new[] { 98.5, 101, 99, 100.5 });
            var bar = Evaluator.Bar(Stop(500).Bar, ctx);
            Assert.False(bar.Ok);
            Assert.Equal(EvalCodes.StopUnresolved, bar.Code);
        }

        [Fact]
        public void ALineThatCannotBeReadOnAnOlderBarIsLevelMissing()
        {
            var ctx = Pullback();
            ctx.IndicatorLevels = new Flat(100, 4);                          // readable 0..3 bars ago only; the walk needs 5
            var bar = Evaluator.Bar(Stop(20).Bar, ctx);
            Assert.False(bar.Ok);
            Assert.Equal(EvalCodes.LevelMissing, bar.Code);
        }

        [Fact]
        public void AShortTakesTheHighestHighOfTheRally()
        {
            var ctx = Ctx("short",
                new[] { 98.0, 99, 97.5, 98 },        // 4 ago: below
                new[] { 98.0, 101.5, 98, 101 },      // 3 ago: close above: run start
                new[] { 101.0, 103, 100.5, 102 },    // 2 ago: the rally high, run end
                new[] { 102.0, 102.5, 99, 99.5 },    // 1 ago: back below
                new[] { 99.5, 100, 98, 98.5 });      // trigger bar
            var s = Stop(20, "short", "{'close':'above','level':{'indicator':'EMA','plot':'EMA'}}");
            var bar = Evaluator.Bar(s.Bar, ctx);
            Assert.Equal(2, bar.Value);
            Assert.Contains("highest high", bar.Detail);
            Assert.Equal(103.25, Evaluator.Stop(s, ctx).Value);
        }

        [Fact]
        public void ItRoundTripsAndDescribes()
        {
            var s = Stop(120);
            Assert.Equal(BarKind.ExtremeOfRun, s.Bar.Kind);
            Assert.Equal(120, s.Bar.N);
            var text = JsonWriter.Serialize(s.ToJson(), false);
            Assert.Contains("\"bar\":{\"extreme_of_run\":{\"close\":\"below\",\"level\":{\"indicator\":\"EMA\",\"plot\":\"EMA\"}},\"within\":120}", text);
            Assert.Equal(text, JsonWriter.Serialize(Parse(JsonWriter.Serialize(s.Bar.ToJson(), false).Replace('"', '\'')).Draft.Stop.ToJson(), false));
            Assert.Equal("close below EMA.EMA", s.Bar.Run.Describe());
        }

        [Theory]
        [InlineData("{'extreme_of_run':{'close':'below','level':100}}", "MISSING_FIELD stop.bar.within")]
        [InlineData("{'extreme_of_run':{'close':'below','level':100},'within':0}", "BAD_VALUE stop.bar.within")]
        [InlineData("{'extreme_of_run':{'close':'below','level':100},'within':501}", "BAD_VALUE stop.bar.within")]
        [InlineData("{'extreme_of_run':{'adapter':'sample.close_vs_sma'},'within':50}", "BAD_VALUE stop.bar.extreme_of_run")]
        [InlineData("{'extreme_of_run':{'reject':'from_above','level':100},'within':50}", "BAD_VALUE stop.bar.extreme_of_run")]
        [InlineData("{'extreme_of_run':null,'within':50}", "MISSING_FIELD stop.bar.extreme_of_run")]
        [InlineData("{'extreme_of_run':{'close':'below','level':100},'within':50,'n':3}", "UNKNOWN_FIELD stop.bar.n")]
        [InlineData("{'extreme_of_run':{'close':'below','level':100},'extreme_of_last':3,'within':5}", "BAD_VALUE stop.bar")]
        public void BadFormsNameThePlace(string bar, string issue)
        {
            var r = Parse(bar);
            Assert.False(r.Ok);
            Assert.Equal(new[] { issue }, r.Issues.Select(i => i.Code + " " + i.Path).ToArray());
        }

        [Fact]
        public void TheRunConditionHasItsOwnLeafLimit()
        {
            Func<int, string> group = g => "{'any':[" + string.Join(",", Enumerable.Range(0, 6).Select(i => "{'close':'below','level':" + (100 + 6 * g + i) + "}")) + "]}";
            var r = Parse("{'extreme_of_run':{'any':[" + group(0) + "," + group(1) + "," + group(2) + "]},'within':50}");   // 18 leaves
            Assert.Equal(new[] { "CONDITION_TOO_LARGE stop.bar.extreme_of_run" }, r.Issues.Select(i => i.Code + " " + i.Path).ToArray());
        }

        [Fact]
        public void AManagementTrailCanUseIt()
        {
            var json = "{'name':'m','intent':'manage','position':{'account':'Sim101','instrument':'MNQ 12-26'},'hostChartId':'c1'," +
                       "'expectedPosition':{'side':'long','qty':1},'rules':[{'trail_stop':{'bar':" + RunBelowEma.Replace("WITHIN", "60") + ",'offsetTicks':1}}]}";
            var r = PlanParser.Parse(J(json));
            Assert.True(r.Ok, string.Join("; ", r.Issues.Select(i => i.Code + " " + i.Path + " " + i.Message)));

            var bad = PlanParser.Parse(J(json.Replace("{'close':'below','level':{'indicator':'EMA','plot':'EMA'}}", "{'adapter':'sample.close_vs_sma'}")));
            Assert.Equal(new[] { "BAD_VALUE rules[0].trail_stop.bar.extreme_of_run" }, bad.Issues.Select(i => i.Code + " " + i.Path).ToArray());
        }
    }
}
