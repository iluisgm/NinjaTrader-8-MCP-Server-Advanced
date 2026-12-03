using System;
using System.Collections.Generic;
using System.Linq;
using AgentBridge.Core.Json;
using AgentBridge.Core.Plans;
using Xunit;

namespace AgentBridge.Core.Tests.Plans
{
    /// <summary>D-055 (T-136): the line condition, one line compared with another on the same closed bar.</summary>
    public class LineConditionTests
    {
        private static JsonValue J(string s) { return BridgeJson.Parse(s.Replace('\'', '"')); }

        private const string Upper = "{'indicator':'Band','plot':'Upper'}";
        private const string Lower = "{'indicator':'Band','plot':'Lower'}";
        private const string BandBearish = "{'line':" + Upper + ",'below':" + Lower + "}";
        // The owner's short: a close below both plots AND the band turned bearish (upper plot under the lower one).
        private const string ShortTrigger = "{'all':[{'close':'below','level':" + Upper + "},{'close':'below','level':" + Lower + "}," + BandBearish + "]}";

        private static string Plan(string condition, string side = "short", string stop = "{'type':'price','price':200}")
        {
            return "{'name':'n','account':'Sim101','instrument':'MNQ 12-26','hostChartId':'c1','intent':'entry','side':'" + side + "'," +
                   "'expectedPosition':{'side':'flat'},'trigger':{'condition':" + condition + "},'entry':{'type':'market'}," +
                   "'stop':" + stop + ",'sizing':{'mode':'risk','riskUsd':100},'maxQty':1}";
        }

        private static PlanParseResult Parse(string condition, string side = "short", string stop = "{'type':'price','price':200}")
        {
            return PlanParser.Parse(J(Plan(condition, side, stop)));
        }

        private static Condition Trigger(string condition)
        {
            var r = Parse(condition);
            Assert.True(r.Ok, string.Join("; ", r.Issues.Select(i => i.Code + " " + i.Path + " " + i.Message)));
            return r.Draft.Trigger;
        }

        private static void AssertIssue(PlanParseResult r, string code, string path)
        {
            Assert.False(r.Ok);
            Assert.Contains(r.Issues, i => i.Code == code && i.Path == path);
        }

        // ---- parser ----

        [Fact]
        public void ItParsesBelowAndAboveAndWritesThemBack()
        {
            var below = Trigger(BandBearish);
            Assert.Equal(ConditionKind.Line, below.Kind);
            Assert.Equal("below", below.Direction);
            Assert.Equal("line Band.Upper below Band.Lower", below.Describe());
            Assert.Equal("{\"line\":{\"indicator\":\"Band\",\"plot\":\"Upper\"},\"below\":{\"indicator\":\"Band\",\"plot\":\"Lower\"}}", below.ToJson().ToString());

            var above = Trigger("{'line':{'indicator':'EMA','plot':'EMA','params':{'Period':8}},'above':105.5}");
            Assert.Equal("above", above.Direction);
            Assert.Equal("line EMA(Period=8).EMA above 105.5", above.Describe());
        }

        [Fact]
        public void ItNeedsExactlyOneOfBelowOrAbove()
        {
            AssertIssue(Parse("{'line':" + Upper + ",'below':" + Lower + ",'above':" + Lower + "}"), Issue.BadValue, "trigger.condition");
            AssertIssue(Parse("{'line':" + Upper + "}"), Issue.BadValue, "trigger.condition");
        }

        [Fact]
        public void ItRefusesTwoFixedPricesAndALineComparedWithItself()
        {
            AssertIssue(Parse("{'line':100,'below':101}"), Issue.BadValue, "trigger.condition");
            AssertIssue(Parse("{'line':" + Upper + ",'below':" + Upper + "}"), Issue.BadValue, "trigger.condition");
        }

        [Fact]
        public void ItReportsABadSideAtItsPath()
        {
            AssertIssue(Parse("{'line':{'indicator':'Band'},'below':" + Lower + "}"), Issue.MissingField, "trigger.condition.line.plot");
        }

        [Fact]
        public void AlertsDoNotTakeItYet()
        {
            var issues = new List<Issue>();
            var c = PlanParser.ParseAlertCondition(J(BandBearish), "when", issues);
            Assert.Null(c);
            Assert.Contains(issues, i => i.Code == Issue.BadValue && i.Path == "when");
        }

        [Fact]
        public void ItCountsAsALeaf()
        {
            var leaves = string.Join(",", Enumerable.Repeat(BandBearish, 8));
            var two = "{'all':[{'all':[" + leaves + "]},{'all':[" + leaves + ",{'close':'below','level':1}]}]}";
            AssertIssue(Parse(two), Issue.ConditionTooLarge, "trigger.condition");
        }

        // ---- evaluator ----

        private static readonly DateTimeOffset T0 = new DateTimeOffset(2026, 9, 25, 13, 30, 0, TimeSpan.Zero);

        /// <summary>Per-plot values by barsAgo (index 0 = the trigger bar).</summary>
        private sealed class Plots : IIndicatorLevels
        {
            private readonly Dictionary<string, double[]> _byPlot;
            public Plots(Dictionary<string, double[]> byPlot) { _byPlot = byPlot; }
            public double? Value(string indicator, string plot, IDictionary<string, JsonValue> ps, int barsAgo, out string missing)
            {
                double[] v;
                if (indicator != "Band" || !_byPlot.TryGetValue(plot, out v)) { missing = "no plot '" + plot + "'"; return null; }
                missing = barsAgo < v.Length ? null : "no value on that bar";
                return barsAgo < v.Length ? v[barsAgo] : (double?)null;
            }
        }

        /// <summary>Bars oldest first (open, high, low, close); plots newest first (barsAgo order).</summary>
        private static EvalContext Ctx(string side, double[] upper, double[] lower, params double[][] ohlc)
        {
            var rows = ohlc.Select((b, i) => new EvalBar { Time = T0.AddSeconds(30 * i), O = b[0], H = b[1], L = b[2], C = b[3] }).ToList();
            return new EvalContext
            {
                Instrument = "MNQ 12-26", TickSize = 0.25, Side = side, Bars = new ArrayBarView(rows), Now = T0.AddSeconds(30 * rows.Count),
                IndicatorLevels = new Plots(new Dictionary<string, double[]> { { "Upper", upper }, { "Lower", lower } }),
            };
        }

        [Fact]
        public void TheOwnersCase_ACloseBelowTheBandWhileItIsStillBullishDoesNotFire_TheNextBearishBarDoes()
        {
            var cond = Trigger(ShortTrigger);

            // Bar A (2026-09-30 on Sim, p_0033): closes below both plots, but the upper plot is still above the lower one.
            var stillBullish = Ctx("short", new[] { 100.30 }, new[] { 100.10 }, new[] { 100.5, 100.5, 99.0, 99.25 });
            var trace = new List<ConditionTrace>();
            var r = Evaluator.Condition(cond, stillBullish, trace);
            Assert.True(r.Ok, r.Detail);
            Assert.False(r.Value);
            Assert.Contains(trace, t => t.Path == "all[2]" && !t.Value && t.Note == "Band.Upper 100.30 not below Band.Lower 100.10");

            // Bar B: the plots have crossed; still below both.
            var bearish = Ctx("short", new[] { 99.90 }, new[] { 100.00 }, new[] { 99.25, 99.5, 98.5, 98.75 });
            trace.Clear();
            r = Evaluator.Condition(cond, bearish, trace);
            Assert.True(r.Ok, r.Detail);
            Assert.True(r.Value);
            Assert.Contains(trace, t => t.Path == "all[2]" && t.Value && t.Note == "Band.Upper 99.90 below Band.Lower 100.00");
        }

        [Fact]
        public void ItComparesUnroundedValues()
        {
            // 100.05 and 100.10 both round to 100.00 at a 0.25 tick; the lines are still in order.
            var ctx = Ctx("short", new[] { 100.05 }, new[] { 100.10 }, new[] { 100.0, 100.0, 100.0, 100.0 });
            var r = Evaluator.Condition(Trigger(BandBearish), ctx);
            Assert.True(r.Ok, r.Detail);
            Assert.True(r.Value);
        }

        [Fact]
        public void EqualLinesAreNeitherBelowNorAbove()
        {
            var ctx = Ctx("short", new[] { 100.0 }, new[] { 100.0 }, new[] { 100.0, 100.0, 100.0, 100.0 });
            Assert.False(Evaluator.Condition(Trigger(BandBearish), ctx).Value);
            Assert.False(Evaluator.Condition(Trigger("{'line':" + Upper + ",'above':" + Lower + "}"), ctx).Value);
        }

        [Fact]
        public void OffsetTicksApplyToEachSide()
        {
            // Upper 100.00 − 2 ticks = 99.50 is below Lower 99.75.
            var ctx = Ctx("short", new[] { 100.0 }, new[] { 99.75 }, new[] { 100.0, 100.0, 100.0, 100.0 });
            var withOffset = "{'line':{'indicator':'Band','plot':'Upper','offsetTicks':-2},'below':" + Lower + "}";
            Assert.True(Evaluator.Condition(Trigger(withOffset), ctx).Value);
            Assert.False(Evaluator.Condition(Trigger(BandBearish), ctx).Value);
        }

        [Fact]
        public void AMissingLineIsLevelMissingNeverFalse()
        {
            var ctx = Ctx("short", new[] { 100.0 }, new[] { 100.0 }, new[] { 100.0, 100.0, 100.0, 100.0 });
            var r = Evaluator.Condition(Trigger("{'line':" + Upper + ",'below':{'indicator':'Band','plot':'Middle'}}"), ctx);
            Assert.False(r.Ok);
            Assert.Equal(EvalCodes.LevelMissing, r.Code);
        }

        [Fact]
        public void InsideExtremeOfRunEachBarReadsItsOwnValues()
        {
            // A short's stop at the top of the newest run while the band was bullish (upper above lower): 5..3 bars ago.
            // Highs: 110 six bars ago (before the run), 107 three bars ago (the run's top), lower after it.
            var upper = new[] { 99.0, 99.5, 100.0, 101.0, 101.5, 101.0, 99.0 };   // barsAgo 0..6
            var lower = new[] { 100.0, 100.5, 100.5, 100.5, 100.5, 100.5, 100.0 };
            var ctx = Ctx("short", upper, lower,
                new[] { 104.0, 110.0, 103.0, 104.0 },   // 6 ago: bearish, the highest high (outside the run)
                new[] { 104.0, 105.0, 103.0, 104.5 },   // 5 ago: bullish: run start
                new[] { 104.5, 106.0, 104.0, 105.5 },   // 4 ago: bullish
                new[] { 105.5, 107.0, 104.5, 105.0 },   // 3 ago: bullish: the run's top, run end
                new[] { 105.0, 105.5, 103.0, 103.5 },   // 2 ago: bearish
                new[] { 103.5, 104.0, 101.5, 102.0 },   // 1 ago: bearish
                new[] { 102.0, 103.0, 99.5, 99.75 });   // trigger bar
            var stop = "{'type':'bar_extreme','bar':{'extreme_of_run':{'line':" + Upper + ",'above':" + Lower + "},'within':20},'extreme':'auto','offsetTicks':1}";
            var r = Parse(ShortTrigger, "short", stop);
            Assert.True(r.Ok, string.Join("; ", r.Issues.Select(i => i.Code + " " + i.Path + " " + i.Message)));
            var bar = Evaluator.Bar(r.Draft.Stop.Bar, ctx);
            Assert.True(bar.Ok, bar.Detail);
            Assert.Equal(3, bar.Value);
            Assert.Contains("line Band.Upper above Band.Lower", bar.Detail);
        }
    }
}
