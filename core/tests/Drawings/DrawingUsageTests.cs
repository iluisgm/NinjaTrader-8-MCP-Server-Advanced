using System;
using System.Collections.Generic;
using System.Linq;
using AgentBridge.Core.Alerts;
using AgentBridge.Core.Drawings;
using AgentBridge.Core.Json;
using AgentBridge.Core.Plans;
using AgentBridge.Core.Tests.Plans;
using AgentBridge.Core.Wire;
using Xunit;

namespace AgentBridge.Core.Tests.Drawings
{
    /// <summary>D-070 item 5 (DC-4): a hidden drawing still drives plans and alerts, and every read says so.</summary>
    public class DrawingUsageTests
    {
        private const string Mnq = "MNQ 12-26";
        private static readonly ChartKey M1 = new ChartKey(Mnq, "1 Minute");
        private static readonly ChartKey M5 = new ChartKey(Mnq, "5 Minute");
        private static readonly Period P1 = new Period("Minute", 1);
        private static readonly Period P5 = new Period("Minute", 5);
        private DateTimeOffset now = new DateTimeOffset(2026, 10, 15, 13, 40, 0, TimeSpan.Zero);

        private static JsonValue J(string json) { return BridgeJson.Parse(json.Replace('\'', '"')); }

        private DrawingStore Store(out string tag)
        {
            var s = new DrawingStore(() => now);
            tag = s.Create(DrawingSpec.Parse(J("{'chartId':'c1','kind':'zone','scope':'instrument','top':20150,'bottom':20140}")), M1, 0.25).Tag;
            return s;
        }

        private static void Hide(DrawingStore s, string tag, string onChart = null)
        {
            s.SetDisplay(J("{'tags':['" + tag + "'],'visible':false" + (onChart != null ? ",'onChart':'" + onChart + "'" : "") + "}"), null,
                id => id == "c1" ? M1 : id == "c5" ? M5 : null);
        }

        private static Func<string, Drawing> Find(DrawingStore s) { return tag => s.Find(tag); }

        private static Plan PlanOn(string id, string state, Period period, string tag, string edge = "top")
        {
            var draft = EvalFixture.Draft("{'close':'above','level':{'drawing':'" + tag + "','edge':'" + edge + "'}}");
            return new Plan { PlanId = id, State = state, Draft = draft, HostChart = period != null ? new HostChartRef(Mnq, period) : null };
        }

        private static Alert PriceAlert(string levelFrom, Period period)
        {
            var spec = AlertSpec.Parse(J("{'instrument':'" + Mnq + "','condition':'cross','levelFrom':" + levelFrom + "}"));
            spec.LevelFrom.ChartInstrument = Mnq;
            spec.LevelFrom.ChartPeriod = period;
            return new AlertBook(null, () => DateTimeOffset.UtcNow).Create(spec, 0.25, 20100, null, true, 20090).Alert;
        }

        private static Alert ConditionAlert(string tag, Period period)
        {
            var spec = ConditionAlertSpec.Parse(J("{'instrument':'" + Mnq + "','chartId':'c5','when':{'close':'above','level':{'drawing':'" + tag + "','edge':'bottom'}}}"));
            spec.ChartInstrument = Mnq;
            spec.ChartPeriod = period;
            return new AlertBook(null, () => DateTimeOffset.UtcNow).CreateCondition(spec, true);
        }

        // ---- finding the uses ----

        [Fact]
        public void APlansDrawingLevelIsFoundWithItsPath()
        {
            var json = PlanOn("p_0001", PlanState.Armed, P1, "AB_Z_0001").ToJson(TimeZoneInfo.Utc);
            var refs = DrawingUsage.RefsIn(json);
            Assert.Single(refs);
            Assert.Equal("AB_Z_0001", refs[0].Tag);
            Assert.Equal("trigger.condition.level.drawing", refs[0].Path);
        }

        [Fact]
        public void BridgeOutputInsideAPlanIsNotMistakenForALevel()
        {
            var plan = PlanOn("p_0001", PlanState.Armed, P1, "AB_Z_0001");
            plan.LastCheck = J("{'condition':{'level':{'drawing':'AB_Z_0099','edge':'top'}}}");
            var refs = DrawingUsage.RefsIn(plan.ToJson(TimeZoneInfo.Utc));
            Assert.Equal(new[] { "AB_Z_0001" }, refs.Select(r => r.Tag).ToArray());
        }

        [Fact]
        public void APriceAlertAndAConditionAlertAreFound()
        {
            var price = PriceAlert("{'chartId':'c5','drawing':'AB_Z_0001','edge':'top'}", P5);
            var cond = ConditionAlert("AB_Z_0001", P5);
            Assert.Equal("levelFrom.drawing", DrawingUsage.RefsIn(price.ToJson(TimeZoneInfo.Utc)).Single().Path);
            Assert.Equal("when.level.drawing", DrawingUsage.RefsIn(cond.ToJson(TimeZoneInfo.Utc)).Single().Path);
            var fib = PriceAlert("{'chartId':'c5','drawing':'AB_D_0016','fibLevel':61.8}", P5);
            Assert.Equal("AB_D_0016", DrawingUsage.RefsIn(fib.ToJson(TimeZoneInfo.Utc)).Single().Tag);
        }

        // ---- hidden where it is read ----

        [Fact]
        public void AHiddenDrawingIsFlaggedOnTheChartThePlanReadsFrom()
        {
            string tag;
            var s = Store(out tag);
            var plan = PlanOn("p_0001", PlanState.Armed, P1, tag);
            Assert.False(DrawingUsage.AnnotatePlan(plan.ToJson(TimeZoneInfo.Utc), plan, Find(s)).Has("levelHidden"));

            Hide(s, tag);   // hidden everywhere
            var json = DrawingUsage.AnnotatePlan(plan.ToJson(TimeZoneInfo.Utc), plan, Find(s));
            Assert.True(json.Get("levelHidden").BoolValue);
            var hidden = json.Get("hiddenLevels").Items.Single();
            Assert.Equal(tag, hidden.GetString("drawing"));
            Assert.Equal("trigger.condition.level.drawing", hidden.GetString("path"));
        }

        [Fact]
        public void AChartOverrideOnAnotherChartDoesNotFlagAPlanThatReadsElsewhere()
        {
            string tag;
            var s = Store(out tag);
            Hide(s, tag, "c5");   // hidden on the 5-minute chart only
            var on5 = PlanOn("p_0001", PlanState.Armed, P5, tag);
            var on1 = PlanOn("p_0002", PlanState.Armed, P1, tag);
            Assert.True(DrawingUsage.AnnotatePlan(on5.ToJson(TimeZoneInfo.Utc), on5, Find(s)).Has("levelHidden"));
            Assert.False(DrawingUsage.AnnotatePlan(on1.ToJson(TimeZoneInfo.Utc), on1, Find(s)).Has("levelHidden"));
        }

        [Fact]
        public void APlanWithNoRecordedChartUsesTheDrawingsOwnValue()
        {
            string tag;
            var s = Store(out tag);
            var old = PlanOn("p_0001", PlanState.Armed, null, tag);
            Assert.False(DrawingUsage.AnnotatePlan(old.ToJson(TimeZoneInfo.Utc), old, Find(s)).Has("levelHidden"));
            Hide(s, tag);
            Assert.True(DrawingUsage.AnnotatePlan(old.ToJson(TimeZoneInfo.Utc), old, Find(s)).Has("levelHidden"));
        }

        [Fact]
        public void AHandDrawingOrAnUnknownTagIsNeverFlagged()
        {
            string tag;
            var s = Store(out tag);
            var plan = PlanOn("p_0001", PlanState.Armed, P1, "Horizontal Line 12");
            Hide(s, tag);
            Assert.False(DrawingUsage.AnnotatePlan(plan.ToJson(TimeZoneInfo.Utc), plan, Find(s)).Has("levelHidden"));
        }

        [Fact]
        public void AlertsAreFlaggedLikePlans()
        {
            string tag;
            var s = Store(out tag);
            Hide(s, tag, "c5");
            var price = PriceAlert("{'chartId':'c5','drawing':'" + tag + "','edge':'top'}", P5);
            var onOne = PriceAlert("{'chartId':'c1','drawing':'" + tag + "','edge':'top'}", P1);
            Assert.True(DrawingUsage.AnnotateAlert(price.ToJson(TimeZoneInfo.Utc), price, Find(s)).Get("levelHidden").BoolValue);
            Assert.False(DrawingUsage.AnnotateAlert(onOne.ToJson(TimeZoneInfo.Utc), onOne, Find(s)).Has("levelHidden"));
            var cond = ConditionAlert(tag, P5);
            var j = DrawingUsage.AnnotateAlert(cond.ToJson(TimeZoneInfo.Utc), cond, Find(s));
            Assert.Equal("when.level.drawing", j.Get("hiddenLevels").Items.Single().GetString("path"));
        }

        // ---- the set_drawing_display answer ----

        [Fact]
        public void TheDisplayAnswerListsOpenPlansAndActiveAlertsThatUseTheDrawings()
        {
            string tag;
            var s = Store(out tag);
            var other = s.Create(DrawingSpec.Parse(J("{'chartId':'c1','kind':'hline','price':20080}")), M1, 0.25).Tag;
            var plans = new[]
            {
                PlanOn("p_0002", PlanState.Armed, P5, tag),
                PlanOn("p_0001", PlanState.Draft, P1, tag),
                PlanOn("p_0003", PlanState.Cancelled, P1, tag),   // ended: left out
                PlanOn("p_0004", PlanState.Armed, P1, other),     // another drawing
            };
            var alerts = new[] { PriceAlert("{'chartId':'c5','drawing':'" + tag + "','edge':'top'}", P5), ConditionAlert(other, P5) };
            Hide(s, tag, "c5");   // hidden on the 5-minute chart only

            var set = new HashSet<string>(new[] { tag }, StringComparer.Ordinal);
            var ap = DrawingUsage.AffectedPlans(plans, set, Find(s), TimeZoneInfo.Utc).Items;
            Assert.Equal(new[] { "p_0001", "p_0002" }, ap.Select(x => x.GetString("planId")).ToArray());
            Assert.False(ap[0].Get("levelHidden").BoolValue);   // reads the 1-minute chart, where it is shown
            Assert.True(ap[1].Get("levelHidden").BoolValue);    // reads the 5-minute chart, where it is hidden
            Assert.Equal(new[] { tag }, ap[1].Get("drawings").Items.Select(x => x.StringValue).ToArray());

            var aa = DrawingUsage.AffectedAlerts(alerts, set, Find(s), TimeZoneInfo.Utc).Items;
            Assert.Single(aa);
            Assert.True(aa[0].Get("levelHidden").BoolValue);
        }

        [Fact]
        public void TheDisplayResultCarriesTheAffectedLists()
        {
            string tag;
            var s = Store(out tag);
            var r = s.SetDisplay(J("{'tags':['" + tag + "'],'visible':false}"), null, id => M1);
            var empty = r.ToJson();
            Assert.Empty(empty.Get("affectedPlans").Items);
            Assert.Empty(empty.Get("affectedAlerts").Items);
            var set = new HashSet<string>(new[] { tag }, StringComparer.Ordinal);
            var plans = DrawingUsage.AffectedPlans(new[] { PlanOn("p_0001", PlanState.Armed, P1, tag) }, set, Find(s), TimeZoneInfo.Utc);
            var json = r.ToJson(plans, null);
            Assert.Equal("p_0001", json.Get("affectedPlans").Items.Single().GetString("planId"));
            Assert.True(json.Get("affectedPlans").Items.Single().Get("levelHidden").BoolValue);
            Assert.Empty(json.Get("affectedAlerts").Items);
        }

        [Fact]
        public void NothingUsingTheDrawingsIsAnEmptyList()
        {
            string tag;
            var s = Store(out tag);
            var set = new HashSet<string>(new[] { tag }, StringComparer.Ordinal);
            Assert.Empty(DrawingUsage.AffectedPlans(new Plan[0], set, Find(s), TimeZoneInfo.Utc).Items);
            Assert.Empty(DrawingUsage.AffectedAlerts(null, set, Find(s), TimeZoneInfo.Utc).Items);
        }
    }
}
