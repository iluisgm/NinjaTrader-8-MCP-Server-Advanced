using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using AgentBridge.Core.Config;
using AgentBridge.Core.Json;
using AgentBridge.Core.Plans;
using AgentBridge.Core.Tests.Wire;
using Xunit;

namespace AgentBridge.Core.Tests.Plans
{
    /// <summary>LiveChecks (S2–S5, S8, S10, S11, S13, PLANS.md §5.1) and PlanInputs (T-076), over a stub world.</summary>
    public class LiveChecksTests
    {
        private sealed class World : IPlanWorld
        {
            public HashSet<string> Instruments = new HashSet<string> { "MNQ 12-26" };
            public Dictionary<string, string> Accounts = new Dictionary<string, string> { { "Sim101", "sim" }, { "LIVE1", "live" } };
            public string ChartProblem;
            public HashSet<string> Drawings = new HashSet<string> { "AB_Z_0003" };
            public bool InstrumentExists(string n) { return Instruments.Contains(n); }
            public string AccountKind(string a) { string k; return Accounts.TryGetValue(a, out k) ? k : null; }
            public string HostChartProblem(string id, string inst) { return ChartProblem; }
            public bool DrawingExists(string tag) { return Drawings.Contains(tag); }
        }

        private static readonly AdapterRegistry Adapters = new AdapterRegistry(new IPlanAdapter[] { new SampleAdapter() });

        private static List<Issue> Run(PlanDraft d, World w = null, BridgeConfig c = null, Func<string, Plan> find = null)
        {
            return LiveChecks.Run(d, w ?? new World(), c ?? BridgeConfig.Defaults(), Adapters, find);
        }

        private static string Errors(PlanDraft d) { return Codes(Run(d).Where(i => i.Severity == Issue.Error)); }

        private static string Codes(IEnumerable<Issue> issues) { return string.Join(" ", issues.Select(i => i.Code + "@" + i.Path)); }

        private static PlanDraft Zone(string side = "long", string account = "Sim101", int maxQty = 1)
        {
            var d = EvalFixture.Draft("{'all':[{'close':'above','level':{'drawing':'AB_Z_0003','edge':'top'}},{'not':{'adapter':'sample.close_vs_sma','params':{'period':20,'side':'below'}}}]}",
                "{'type':'price','price':{'drawing':'AB_Z_0003','edge':'bottom','offsetTicks':-2}}", side);
            d.Account = account;
            d.MaxQty = maxQty;
            return d;
        }

        [Fact]
        public void AGoodDraftHasNoIssues()
        {
            Assert.Equal("", Codes(Run(Zone())));
        }

        [Fact]
        public void S2S3S4_UnknownInstrumentAccountAndABadHostChart()
        {
            var w = new World { ChartProblem = "Chart c3 is not open." };
            w.Instruments.Clear();
            var d = Zone(account: "Nope");
            Assert.Equal("INSTRUMENT_UNKNOWN@instrument ACCOUNT_UNKNOWN@account HOST_CHART@hostChartId", Codes(Run(d, w)));
            Assert.All(Run(d, w), i => Assert.Equal(Issue.Error, i.Severity));
        }

        [Fact]
        public void S5_AnAdapterItemThatIsMissingOfTheWrongKindOrWithBadParams()
        {
            var missing = EvalFixture.Draft("{'adapter':'lf.trend_break_confirmed','params':{}}");
            Assert.Equal("ADAPTER_ITEM@trigger.condition.adapter", Errors(missing));
            var wrongKind = EvalFixture.Draft("{'adapter':'sample.sma','params':{'period':5}}");
            Assert.Equal("ADAPTER_ITEM@trigger.condition.adapter", Errors(wrongKind));
            var badParam = EvalFixture.Draft("{'adapter':'sample.close_vs_sma','params':{'period':5,'side':'below','bogus':1}}");
            Assert.Equal("ADAPTER_ITEM@trigger.condition.adapter", Errors(badParam));
            var level = EvalFixture.Draft("{'close':'above','level':{'adapter':'sample.nope','params':{}}}",
                "{'type':'bar_extreme','bar':{'adapter':'sample.cross_extreme_bar','params':{}},'extreme':'auto'}");
            var codes = Errors(level);
            Assert.Contains("ADAPTER_ITEM@trigger.condition.level.adapter", codes);
        }

        [Fact]
        public void S8_EveryDrawingTagMustExist()
        {
            var w = new World();
            w.Drawings.Clear();
            Assert.Equal("DRAWING_UNKNOWN@trigger.condition.all[0].level.drawing DRAWING_UNKNOWN@stop.price.drawing", Codes(Run(Zone(), w)));
        }

        [Fact]
        public void ALiveKindAccountPassesLikeSim_S10IsGone()
        {
            // D-063: the live gate (S10, LIVE_DISABLED) is deleted. An account of any kind passes S3; an unknown one does not.
            Assert.Equal("", Codes(Run(Zone(account: "LIVE1"))));
            Assert.Equal("", Codes(Run(Zone(account: "Sim101"))));
            Assert.Equal("ACCOUNT_UNKNOWN@account", Codes(Run(Zone(account: "Nope"))));
        }

        [Fact]
        public void S11_MaxQtyAboveTheCeilingIsAWarning()
        {
            var r = Run(Zone(maxQty: 3));
            Assert.Equal("QTY_ABOVE_CEILING@maxQty", Codes(r));
            Assert.Equal(Issue.Warning, r[0].Severity);
        }

        [Fact]
        public void S13_AScaleOutNeedsAFilledParentOnTheSameAccountAndInstrument()
        {
            var r = PlanParser.Parse(BridgeJson.Parse(File.ReadAllText(Path.Combine(RepoPaths.Vectors("plans"), "valid", "d-uc8-scale-out.json"))).Get("draft"));
            Assert.True(r.Ok);
            var d = r.Draft;
            var w = new World();
            w.Drawings.Add("AB_Z_0007");
            Func<string, Plan> none = id => null;
            Assert.Contains("PARENT_PLAN@parentPlanId", Codes(Run(d, w, null, none)));
            var parent = new Plan { PlanId = d.ParentPlanId, State = PlanState.Armed, Draft = d };
            Assert.Contains("PARENT_PLAN@parentPlanId", Codes(Run(d, w, null, id => parent)));
            parent.State = PlanState.Filled;
            Assert.DoesNotContain("PARENT_PLAN", Codes(Run(d, w, null, id => parent)));
        }

        [Fact]
        public void PlanInputs_EvaluatesTheConditionTheStopAndTheSizerOnTheBar()
        {
            var bars = EvalFixture.Bars(EvalFixture.Vector("uc7-long-failed-attack"));   // trigger bar: close 20029, high 20030, low 20025
            var d = EvalFixture.Draft("{'close':'above','level':20000}", "{'type':'bar_extreme','bar':{'trigger_bar':true},'extreme':'auto','offsetTicks':0}");
            var plan = new Plan { PlanId = "p_0001", State = PlanState.Armed, Draft = d };
            var ctx = EvalFixture.Ctx(bars, "long");
            var input = PlanInputs.Build(plan, ctx, bars.Time(0), TimeSpan.FromMinutes(1));
            Assert.True(input.Condition.Ok);
            Assert.True(input.Condition.Value);
            Assert.NotEmpty(input.Trace);
            Assert.True(input.Stop.Ok);
            Assert.Equal(20025, input.Stop.Value);
            Assert.Null(input.Sizer);
            Assert.Equal(bars.Time(0), input.TriggerBarTime);

            d.Sizing.Sizer = "sample.sma";   // a price item, not a sizer: the sizer call fails, never throws
            var sized = PlanInputs.Build(plan, ctx, bars.Time(0), TimeSpan.FromMinutes(1));
            var q = sized.Sizer(20029, 20025, 70);
            Assert.False(q.Ok);
        }

        [Fact]
        public void DrawingLevels_ZoneEdgesLinePriceAndHandAnchors()
        {
            var agent = new[]
            {
                new AgentBridge.Core.Drawings.Drawing { Tag = "AB_Z_0001", Kind = "zone", Top = 20110, Bottom = 20100 },
                new AgentBridge.Core.Drawings.Drawing { Tag = "AB_L_0001", Kind = "hline", Price = 20050 },
            };
            var hand = new[]
            {
                new AgentBridge.Core.Drawings.ForeignDrawing { Tag = "Rect 1", Owner = "user", Anchors = { new AgentBridge.Core.Drawings.Anchor { Price = 20200 }, new AgentBridge.Core.Drawings.Anchor { Price = 20180 } } },
                new AgentBridge.Core.Drawings.ForeignDrawing { Tag = "Line 1", Owner = "user", Anchors = { new AgentBridge.Core.Drawings.Anchor { Price = 20000 }, new AgentBridge.Core.Drawings.Anchor { Price = 20000 } } },
                new AgentBridge.Core.Drawings.ForeignDrawing { Tag = "Ind 1", Owner = "indicator", Anchors = { new AgentBridge.Core.Drawings.Anchor { Price = 1 } } },
            };
            var l = new DrawingLevels(agent, hand);
            Assert.Equal(20110, l.Price("AB_Z_0001", "top"));
            Assert.Equal(20100, l.Price("AB_Z_0001", "bottom"));
            Assert.Null(l.Price("AB_Z_0001", "price"));
            Assert.Equal(20050, l.Price("AB_L_0001", "price"));
            Assert.Equal(20050, l.Price("AB_L_0001", "top"));
            Assert.Equal(20200, l.Price("Rect 1", "top"));
            Assert.Equal(20180, l.Price("Rect 1", "bottom"));
            Assert.Null(l.Price("Rect 1", "price"));
            Assert.Equal(20000, l.Price("Line 1", "price"));
            Assert.False(l.Has("Ind 1"));   // indicator drawings are never levels
            Assert.Null(l.Price("nope", "top"));
        }
    }
}
