using System;
using System.Collections.Generic;
using System.Linq;
using AgentBridge.Core.Json;
using AgentBridge.Core.Plans;
using Xunit;

namespace AgentBridge.Core.Tests.Plans
{
    /// <summary>D-047 (T-129): reject, sequence, indicator and stepBar levels for condition alerts; plans take indicator levels only (D-051).</summary>
    public class PatternLanguageTests
    {
        private static JsonValue J(string s) { return BridgeJson.Parse(s.Replace('\'', '"')); }

        private static Condition Alert(string json, out List<Issue> issues)
        {
            issues = new List<Issue>();
            return PlanParser.ParseAlertCondition(J(json), "when", issues);
        }

        private static Condition Alert(string json)
        {
            List<Issue> issues;
            var c = Alert(json, out issues);
            Assert.True(c != null, string.Join("; ", issues.Select(i => i.Code + " " + i.Path + " " + i.Message)));
            return c;
        }

        private static string[] Errors(string json)
        {
            List<Issue> issues;
            Assert.Null(Alert(json, out issues));
            return issues.Select(i => i.Code + " " + i.Path).ToArray();
        }

        // ---- plans refuse reject, sequence and stepBar; indicator levels are open to plans (D-051) ----

        private static string PlanWith(string condition)
        {
            return "{'name':'n','account':'Sim101','instrument':'MNQ 12-26','hostChartId':'c1','intent':'entry','side':'long'," +
                   "'expectedPosition':{'side':'flat'},'trigger':{'condition':" + condition + "},'entry':{'type':'market'}," +
                   "'stop':{'type':'bar_extreme','bar':{'trigger_bar':true},'extreme':'auto'},'sizing':{'mode':'risk','riskUsd':100},'maxQty':1}";
        }

        [Theory]
        [InlineData("{'reject':'from_above','level':20100}", "trigger.condition")]
        [InlineData("{'sequence':[{'close':'above','level':20100},{'close':'above','level':20101}],'within':3}", "trigger.condition")]
        public void APlanRefusesThemWithOneIssue(string condition, string path)
        {
            var r = PlanParser.Parse(J(PlanWith(condition)));
            Assert.False(r.Ok);
            Assert.Equal(new[] { "BAD_VALUE " + path }, r.Issues.Select(i => i.Code + " " + i.Path).ToArray());
            Assert.Contains("condition alerts only", r.Issues[0].Message);
        }

        [Fact]
        public void APlanTakesIndicatorLevelsAndReadsThemOnTheTriggerBar()
        {
            // D-051: close above both plots of a band (all[]), each read at the trigger bar through IndicatorLevels.
            var r = PlanParser.Parse(J(PlanWith("{'all':[{'close':'above','level':{'indicator':'EMA','plot':'EMA'}},"
                + "{'close':'above','level':{'indicator':'EMA','plot':'EMA','params':{'Period':21},'offsetTicks':2}}]}")));
            Assert.True(r.Ok, string.Join("; ", r.Issues.Select(i => i.Code + " " + i.Path + " " + i.Message)));
            var c = r.Draft.Trigger;
            var ctx = Ctx(new[] { 99.0, 101, 98, 100.75 });
            ctx.IndicatorLevels = new Line(100.25);
            Assert.False(Evaluator.Condition(c, ctx).Value);            // above the line, but on the second level (line + 2 ticks)
            ctx = Ctx(new[] { 99.0, 102, 98, 101 });
            ctx.IndicatorLevels = new Line(100.25);
            Assert.True(Evaluator.Condition(c, ctx).Value);             // above both
            ctx.IndicatorLevels = new Line(101);
            Assert.False(Evaluator.Condition(c, ctx).Value);            // closed on the line, not above

            ctx.IndicatorLevels = null;                                 // a plan whose line cannot be read: an error, never false
            var missing = Evaluator.Condition(c, ctx);
            Assert.False(missing.Ok);
            Assert.Equal(EvalCodes.LevelMissing, missing.Code);
        }

        // ---- parsing for alerts ----

        [Fact]
        public void TheFailedBreakPatternParsesAndRoundTrips()
        {
            const string json = "{'sequence':[{'reject':'from_above','level':{'indicator':'EMA','plot':'EMA','params':{'Period':8,'BarsRequired':1}}}," +
                                "{'close':'above','level':{'stepBar':'high'}}],'within':3}";
            var c = Alert(json);
            Assert.Equal(ConditionKind.Sequence, c.Kind);
            Assert.Equal(3, c.Within);
            var text = JsonWriter.Serialize(c.ToJson(), false);
            Assert.Contains("\"params\":{\"BarsRequired\":1,\"Period\":8}", text);   // sorted
            Assert.Equal(text, JsonWriter.Serialize(Alert(text).ToJson(), false));
            Assert.Equal("sequence(reject from_above EMA(BarsRequired=1,Period=8).EMA then within 3: close above step1.high)", c.Describe());
        }

        [Theory]
        [InlineData("{'close':'above','level':{'stepBar':'high'}}", "BAD_VALUE when.level")]
        [InlineData("{'sequence':[{'close':'above','level':{'stepBar':'high'}},{'close':'above','level':1}],'within':2}", "BAD_VALUE when.sequence[0].level")]
        [InlineData("{'sequence':[{'adapter':'sample.close_vs_sma'},{'close':'above','level':1}],'within':2}", "BAD_VALUE when.sequence[0]")]
        [InlineData("{'sequence':[{'sequence':[{'close':'above','level':1},{'close':'above','level':1}],'within':1},{'close':'above','level':1}],'within':2}", "BAD_VALUE when.sequence[0]")]
        [InlineData("{'sequence':[{'close':'above','level':1}],'within':2}", "BAD_VALUE when.sequence")]
        [InlineData("{'sequence':[{'close':'above','level':1},{'close':'above','level':1}],'within':21}", "BAD_VALUE when.within")]
        [InlineData("{'reject':'sideways','level':1}", "BAD_VALUE when.reject")]
        [InlineData("{'close':'above','level':{'indicator':'EMA','plot':'EMA','params':{'token':1}}}", "BAD_VALUE when.level.params.token")]
        public void BadAlertConditionsNameThePlace(string json, string issue)
        {
            Assert.Equal(new[] { issue }, Errors(json));
        }

        // ---- evaluation ----

        private static readonly DateTimeOffset T0 = new DateTimeOffset(2026, 9, 25, 13, 30, 0, TimeSpan.Zero);

        /// <summary>Rows oldest first: (open, high, low, close), one minute apart; the last row is the trigger bar.</summary>
        private static EvalContext Ctx(params double[][] ohlc)
        {
            var rows = ohlc.Select((b, i) => new EvalBar { Time = T0.AddMinutes(i), O = b[0], H = b[1], L = b[2], C = b[3] }).ToList();
            return new EvalContext { Instrument = "MNQ 12-26", TickSize = 0.25, Bars = new ArrayBarView(rows), Now = T0.AddMinutes(rows.Count) };
        }

        private sealed class Line : IIndicatorLevels
        {
            private readonly double[] _newestFirst;   // index = barsAgo
            public Line(params double[] newestFirst) { _newestFirst = newestFirst; }
            public double? Value(string indicator, string plot, IDictionary<string, JsonValue> ps, int barsAgo, out string missing)
            {
                missing = null;
                if (indicator != "EMA") { missing = "no indicator " + indicator; return null; }
                return barsAgo < _newestFirst.Length ? _newestFirst[barsAgo] : (double?)null;
            }
        }

        [Fact]
        public void RejectMeansTouchedAndClosedBack()
        {
            var c = Alert("{'reject':'from_above','level':100}");
            Assert.True(Evaluator.Condition(c, Ctx(new[] { 102.0, 103, 99.75, 101 })).Value);    // dipped to 99.75, closed 101
            Assert.False(Evaluator.Condition(c, Ctx(new[] { 102.0, 103, 100.25, 101 })).Value);  // never reached 100
            Assert.False(Evaluator.Condition(c, Ctx(new[] { 102.0, 103, 99.0, 99.5 })).Value);   // broke it: closed under
            var up = Alert("{'reject':'from_below','level':100}");
            Assert.True(Evaluator.Condition(up, Ctx(new[] { 98.0, 100.5, 97, 99 })).Value);
        }

        [Fact]
        public void TheFailedBreakFiresOnTheContinuationBar()
        {
            var c = Alert("{'sequence':[{'reject':'from_above','level':{'indicator':'EMA','plot':'EMA'}},{'close':'above','level':{'stepBar':'high'}}],'within':3}");
            var ctx = Ctx(
                new[] { 105.0, 106, 104, 105 },
                new[] { 105.0, 105.5, 99.5, 101 },   // 2 bars ago: dips to the EMA (100) and closes back above: step 1
                new[] { 101.0, 102, 100.75, 101.5 }, // 1 bar ago: stays above the EMA (100.5): nothing
                new[] { 101.5, 106, 101, 105.75 });  // now: closes above the step-1 bar's high (105.5): step 2
            ctx.IndicatorLevels = new Line(101, 100.5, 100, 99);   // EMA now, 1, 2, 3 bars ago
            var trace = new List<ConditionTrace>();
            var r = Evaluator.Condition(c, ctx, trace);
            Assert.True(r.Ok, r.Detail);
            Assert.True(r.Value);
            Assert.Contains(trace, t => t.Note != null && t.Note.StartsWith("step 1 true 2 bars ago"));

            // The same bars, but the alert was created after the step-1 bar closed: that pattern happened before it existed.
            ctx.NotBefore = T0.AddMinutes(1);
            Assert.False(Evaluator.Condition(c, ctx).Value);
        }

        [Fact]
        public void AMissingIndicatorIsAnErrorNotFalse()
        {
            var c = Alert("{'close':'above','level':{'indicator':'VWAP','plot':'PlotVWAP'}}");
            var ctx = Ctx(new[] { 1.0, 2, 1, 2 });
            ctx.IndicatorLevels = new Line(1);
            var r = Evaluator.Condition(c, ctx);
            Assert.False(r.Ok);
            Assert.Equal(EvalCodes.LevelMissing, r.Code);
            Assert.Contains("no indicator VWAP", r.Detail);
        }

        [Fact]
        public void PlansAreUnchanged()
        {
            // An existing plan condition evaluates exactly as before (no D-047 piece involved).
            var d = PlanParser.Parse(J(PlanWith("{'all':[{'close':'above','level':100},{'touch':'at_or_below','level':99}]}")));
            Assert.True(d.Ok);
            Assert.True(Evaluator.Condition(d.Draft.Trigger, Ctx(new[] { 100.0, 101, 98.75, 100.5 })).Value);
        }
    }
}
