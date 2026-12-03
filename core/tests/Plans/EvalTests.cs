using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using AgentBridge.Core.Json;
using AgentBridge.Core.Plans;
using AgentBridge.Core.Tests.Wire;
using AgentBridge.Core.Wire;
using Xunit;

namespace AgentBridge.Core.Tests.Plans
{
    /// <summary>Shared helpers: synthetic bars from shared/vectors/bars, and drafts parsed from small JSON pieces.</summary>
    public static class EvalFixture
    {
        public static JsonValue Vector(string name) { return BridgeJson.Parse(File.ReadAllText(Path.Combine(RepoPaths.Vectors("bars"), name + ".json"))); }

        public static IBarView Bars(JsonValue v)
        {
            return new ArrayBarView(v.Get("bars").Items.Select(b => new EvalBar
            {
                Time = WireTime.Parse(b.Items[0].StringValue), O = b.Items[1].NumberValue, H = b.Items[2].NumberValue,
                L = b.Items[3].NumberValue, C = b.Items[4].NumberValue, V = b.Items[5].NumberValue,
            }).ToList());
        }

        public static EvalContext Ctx(IBarView bars, string side, params IPlanAdapter[] adapters)
        {
            return new EvalContext
            {
                Instrument = "MNQ 12-26", TickSize = 0.25, PointValue = 2, Side = side, Bars = bars, Now = bars.Time(0),
                DisplayTimeZone = FakeData.Tz, Adapters = new AdapterRegistry(new IPlanAdapter[] { new SampleAdapter() }.Concat(adapters)),
            };
        }

        /// <summary>An entry draft around a condition and a stop (JSON with ' for "), parsed by PlanParser.</summary>
        public static PlanDraft Draft(string condition, string stop = "{'type':'bar_extreme','bar':{'trigger_bar':true},'extreme':'auto'}", string side = "long")
        {
            var json = ("{'name':'t','account':'Sim101','instrument':'MNQ 12-26','hostChartId':'c3','intent':'entry','side':'" + side + "',"
                + "'expectedPosition':{'side':'flat'},'trigger':{'condition':" + condition + "},'entry':{'type':'market'},'stop':" + stop + ","
                + "'sizing':{'mode':'risk','riskUsd':70},'maxRiskUsd':75,'maxQty':3}").Replace('\'', '"');
            var r = PlanParser.Parse(BridgeJson.Parse(json));
            Assert.True(r.Ok, string.Join("; ", r.Issues));
            return r.Draft;
        }
    }

    /// <summary>A fake stopwatch the test adapters move forward, so "slow" needs no real sleep.</summary>
    public sealed class FakeStopwatch : IStopwatch
    {
        public TimeSpan Now;
        private TimeSpan _start;
        public void Restart() { _start = Now; }
        public TimeSpan Elapsed { get { return Now - _start; } }
    }

    /// <summary>A test adapter built from lambdas (no parameterless constructor, so discovery skips it).</summary>
    public sealed class LambdaAdapter : IPlanAdapter
    {
        private readonly string _name;
        public Func<IPlanContext, AdapterResult<bool>> Cond = c => AdapterResult<bool>.Success(true);
        public Func<IPlanContext, AdapterResult<int?>> Bar = c => AdapterResult<int?>.Success(0);
        public Func<IPlanContext, AdapterResult<double?>> Price = c => AdapterResult<double?>.Success(20000);
        public LambdaAdapter(string name) { _name = name; }
        public string Name { get { return _name; } }
        public string Version { get { return "t"; } }
        public IList<AdapterItem> Items
        {
            get
            {
                return new List<AdapterItem>
                {
                    new AdapterItem { Id = "cond", Kind = AdapterItemKind.Condition, Params = { new AdapterParam { Name = "n", Type = "int", Default = 1, Min = 1, Max = 9 } } },
                    new AdapterItem { Id = "bar", Kind = AdapterItemKind.BarSelector },
                    new AdapterItem { Id = "price", Kind = AdapterItemKind.Price },
                };
            }
        }
        public AdapterResult<bool> EvaluateCondition(string itemId, IDictionary<string, object> args, IPlanContext ctx) { return Cond(ctx); }
        public AdapterResult<int?> SelectBar(string itemId, IDictionary<string, object> args, IPlanContext ctx) { return Bar(ctx); }
        public AdapterResult<double?> ComputePrice(string itemId, IDictionary<string, object> args, IPlanContext ctx) { return Price(ctx); }
        public AdapterResult<int?> ComputeQty(string itemId, IDictionary<string, object> args, IPlanContext ctx, double e, double s, double r) { return AdapterResult<int?>.Fail("no"); }
    }

    public sealed class DupAdapterOne : IPlanAdapter
    {
        public string Name { get { return "dup"; } }
        public string Version { get { return "1"; } }
        public IList<AdapterItem> Items { get { return new List<AdapterItem>(); } }
        public AdapterResult<bool> EvaluateCondition(string i, IDictionary<string, object> a, IPlanContext c) { return AdapterResult<bool>.Success(true); }
        public AdapterResult<int?> SelectBar(string i, IDictionary<string, object> a, IPlanContext c) { return AdapterResult<int?>.Success(0); }
        public AdapterResult<double?> ComputePrice(string i, IDictionary<string, object> a, IPlanContext c) { return AdapterResult<double?>.Success(1); }
        public AdapterResult<int?> ComputeQty(string i, IDictionary<string, object> a, IPlanContext c, double e, double s, double r) { return AdapterResult<int?>.Success(1); }
    }

    public sealed class DupAdapterTwo : IPlanAdapter
    {
        public string Name { get { return "dup"; } }
        public string Version { get { return "2"; } }
        public IList<AdapterItem> Items { get { return new List<AdapterItem>(); } }
        public AdapterResult<bool> EvaluateCondition(string i, IDictionary<string, object> a, IPlanContext c) { return AdapterResult<bool>.Success(true); }
        public AdapterResult<int?> SelectBar(string i, IDictionary<string, object> a, IPlanContext c) { return AdapterResult<int?>.Success(0); }
        public AdapterResult<double?> ComputePrice(string i, IDictionary<string, object> a, IPlanContext c) { return AdapterResult<double?>.Success(1); }
        public AdapterResult<int?> ComputeQty(string i, IDictionary<string, object> a, IPlanContext c, double e, double s, double r) { return AdapterResult<int?>.Success(1); }
    }

    /// <summary>The sample adapter and the stop rules on the use-case-7 series (T-073 acceptance), against a Python oracle.</summary>
    public class EvalSampleTests
    {
        [Theory]
        [InlineData("uc7-long-failed-attack", "long")]
        [InlineData("uc7-short-failed-attack", "short")]
        public void Uc7StopFromTheCandleThatFoughtHardest(string vector, string side)
        {
            var v = EvalFixture.Vector(vector);
            var e = v.Get("expect");
            var ctx = EvalFixture.Ctx(EvalFixture.Bars(v), side);
            // PLANS §7 B with the sample adapter in place of lf.hardest_fight_bar: the selected bar, then its low − 1 tick (long) / high + 1 tick (short).
            var d = EvalFixture.Draft("{'adapter':'sample.close_vs_sma','params':{'period':5,'side':'" + (side == "long" ? "above" : "below") + "'}}",
                "{'type':'bar_extreme','bar':{'adapter':'sample.cross_extreme_bar','params':{'period':5}},'extreme':'auto','offsetTicks':1}", side);
            var bar = Evaluator.Bar(d.Stop.Bar, ctx);
            Assert.True(bar.Ok, bar.Detail);
            Assert.Equal(e.GetInt("crossExtremeBarsAgo"), bar.Value);
            var stop = Evaluator.Stop(d.Stop, ctx);
            Assert.True(stop.Ok, stop.Detail);
            Assert.Equal(e.GetDouble("crossExtremeStop"), stop.Value);
            // The trigger: the bar closes back on the trend's side of the SMA.
            var cond = Evaluator.Condition(d.Trigger, ctx);
            Assert.True(cond.Ok, cond.Detail);
            Assert.Equal(side == "long" ? e.GetBool("closeAboveSma5") : !e.GetBool("closeAboveSma5"), cond.Value);
        }

        [Theory]
        [InlineData("uc7-long-failed-attack", "long")]
        [InlineData("uc7-short-failed-attack", "short")]
        public void SmaPriceExtremeOfLastAndBarsAgo(string vector, string side)
        {
            var v = EvalFixture.Vector(vector);
            var e = v.Get("expect");
            var ctx = EvalFixture.Ctx(EvalFixture.Bars(v), side);
            var d = EvalFixture.Draft("{'close':'above','level':{'adapter':'sample.sma','params':{'period':5}}}", "{'type':'bar_extreme','bar':{'extreme_of_last':5},'extreme':'auto'}", side);
            var level = Evaluator.Price(d.Trigger.Level, ctx);
            Assert.Equal(e.GetDouble("sma5Rounded"), level.Value);
            Assert.Equal(e.GetInt("extremeOfLast5BarsAgo"), Evaluator.Bar(d.Stop.Bar, ctx).Value);
            Assert.Equal(e.GetDouble("extremeOfLast5Stop"), Evaluator.Stop(d.Stop, ctx).Value);
            var b3 = EvalFixture.Draft("{'close':'above','level':1}", "{'type':'bar_extreme','bar':{'bars_ago':3},'extreme':'high','offsetTicks':0}", side);
            Assert.Equal(e.Get("barsAgo3").GetDouble("high"), Evaluator.Stop(b3.Stop, ctx).Value);
        }

        [Fact]
        public void SampleNeedsEnoughBars()
        {
            var v = EvalFixture.Vector("uc7-long-failed-attack");
            var ctx = EvalFixture.Ctx(EvalFixture.Bars(v), "long");
            var r = Evaluator.Condition(EvalFixture.Draft("{'adapter':'sample.close_vs_sma','params':{'period':500,'side':'above'}}").Trigger, ctx);
            Assert.False(r.Ok);
            Assert.Equal(EvalCodes.AdapterError, r.Code);
        }
    }

    /// <summary>Conditions, levels and stops (PLANS.md §3), and the adapter budget (§6).</summary>
    public class EvalRuleTests
    {
        private readonly EvalContext ctx;
        private readonly IBarView bars;

        public EvalRuleTests()
        {
            bars = EvalFixture.Bars(EvalFixture.Vector("uc7-long-failed-attack"));   // trigger bar: close 20029, high 20030, low 20025, closes 09:44:00
            ctx = EvalFixture.Ctx(bars, "long");
        }

        private EvalResult<bool> Eval(string condition, IList<ConditionTrace> trace = null) { return Evaluator.Condition(EvalFixture.Draft(condition).Trigger, ctx, trace); }

        private sealed class Drawings : IDrawingLookup
        {
            public double? Price(string tag, string edge) { return tag == "AB_Z_0001" && edge == "top" ? 20028.1 : (double?)null; }
        }

        [Fact]
        public void CloseAndTouchAreStrictAndInclusive()
        {
            Assert.Equal(20029.0, bars.Close(0));
            Assert.True(Eval("{'close':'above','level':20028.75}").Value);
            Assert.False(Eval("{'close':'above','level':20029}").Value);          // strictly above
            Assert.True(Eval("{'close':'below','level':20029.25}").Value);
            Assert.True(Eval("{'touch':'at_or_above','level':" + bars.High(0).ToString(System.Globalization.CultureInfo.InvariantCulture) + "}").Value);   // high ≥ level
            Assert.True(Eval("{'touch':'at_or_below','level':" + bars.Low(0).ToString(System.Globalization.CultureInfo.InvariantCulture) + "}").Value);
            Assert.False(Eval("{'touch':'at_or_below','level':20000}").Value);
        }

        [Fact]
        public void TimeWindowInTheDisplayZoneAndWrapping()
        {
            Assert.Equal("09:44", TimeZoneInfo.ConvertTime(bars.Time(0), FakeData.Tz).ToString("HH:mm"));
            Assert.True(Eval("{'time':{'from':'09:30','to':'10:00'}}").Value);
            Assert.True(Eval("{'time':{'from':'09:44','to':'09:45'}}").Value);    // from is inclusive
            Assert.False(Eval("{'time':{'from':'09:40','to':'09:44'}}").Value);   // to is exclusive
            Assert.False(Eval("{'time':{'from':'18:00','to':'09:30'}}").Value);   // overnight window, wraps midnight
            Assert.True(Eval("{'time':{'from':'18:00','to':'09:45'}}").Value);
        }

        [Fact]
        public void AllAnyNotShortCircuitAndTrace()
        {
            var calls = 0;
            var boom = new LambdaAdapter("boom") { Cond = c => { calls++; throw new InvalidOperationException("x"); } };
            ctx.Adapters = new AdapterRegistry(new IPlanAdapter[] { boom });
            var trace = new List<ConditionTrace>();
            var r = Eval("{'all':[{'time':{'from':'10:00','to':'11:00'}},{'adapter':'boom.cond'}]}", trace);
            Assert.True(r.Ok);
            Assert.False(r.Value);
            Assert.Equal(0, calls);   // the adapter behind a false time window is not called
            Assert.Equal("all[0]", trace.Single().Path);
            Assert.Contains("outside", trace.Single().Note);
            Assert.True(Eval("{'any':[{'close':'below','level':1},{'not':{'close':'below','level':1}}]}").Value);
            var t2 = new List<ConditionTrace>();
            Eval("{'any':[{'close':'below','level':1},{'not':{'close':'below','level':1}}]}", t2);
            Assert.Equal(new[] { "any[0]", "any[1].not", "any[1]" }, t2.Select(t => t.Path).ToArray());
            Assert.Equal("close 20029.00 not below 1.00", t2[0].Note);
        }

        [Fact]
        public void DrawingLevelsOffsetsAndLevelMissing()
        {
            ctx.Drawings = new Drawings();
            var d = EvalFixture.Draft("{'close':'above','level':{'drawing':'AB_Z_0001','edge':'top','offsetTicks':2}}");
            Assert.Equal(20028.5, Evaluator.Price(d.Trigger.Level, ctx).Value);   // 20028.1 + 2 ticks = 20028.6 → tick 20028.5
            var missing = Eval("{'close':'above','level':{'drawing':'AB_Z_0099','edge':'top'}}");
            Assert.False(missing.Ok);
            Assert.Equal(EvalCodes.LevelMissing, missing.Code);   // an error, not false
            var noEdge = Eval("{'close':'above','level':{'drawing':'AB_Z_0001','edge':'bottom'}}");
            Assert.Equal(EvalCodes.LevelMissing, noEdge.Code);
        }

        [Fact]
        public void RLevelsUseTheParentEntryAndRisk()
        {
            var p = new PriceExpr { Kind = PriceKind.R, R = 1 };
            Assert.Equal(EvalCodes.LevelMissing, Evaluator.Price(p, ctx).Code);
            ctx.ParentEntryPrice = 20000;
            ctx.ParentRiskDistance = 12.5;
            ctx.Side = "short";
            Assert.Equal(19987.5, Evaluator.Price(p, ctx).Value);
            ctx.Side = "long";
            Assert.Equal(20012.5, Evaluator.Price(p, ctx).Value);
        }

        [Fact]
        public void AnAdapterErrorIsAnErrorNotFalse()
        {
            var throws = new LambdaAdapter("boom") { Cond = c => { throw new InvalidOperationException("kaput"); } };
            var fails = new LambdaAdapter("nope") { Cond = c => AdapterResult<bool>.Fail("no data") };
            ctx.Adapters = new AdapterRegistry(new IPlanAdapter[] { throws, fails });
            var a = Eval("{'adapter':'boom.cond'}");
            Assert.False(a.Ok);
            Assert.Equal(EvalCodes.AdapterError, a.Code);
            Assert.Contains("kaput", a.Detail);
            Assert.Equal(EvalCodes.AdapterError, Eval("{'adapter':'nope.cond'}").Code);
            Assert.Equal(EvalCodes.AdapterError, Eval("{'not':{'adapter':'boom.cond'}}").Code);   // not(error) is still an error
            Assert.Equal(EvalCodes.AdapterError, Eval("{'adapter':'missing.cond'}").Code);          // not installed
            Assert.Equal(EvalCodes.AdapterError, Eval("{'adapter':'boom.price'}").Code);            // wrong kind
            Assert.Equal(EvalCodes.AdapterError, Eval("{'adapter':'boom.cond','params':{'n':10}}").Code);   // param out of range
        }

        [Fact]
        public void ACallOver500MsIsAnErrorAndOver50MsAWarning()
        {
            var watch = new FakeStopwatch();
            var warnings = new List<string>();
            ctx.NewStopwatch = () => watch;
            ctx.Warn = warnings.Add;
            var slow = new LambdaAdapter("slow") { Cond = c => { watch.Now += TimeSpan.FromMilliseconds(600); return AdapterResult<bool>.Success(true); } };
            var meh = new LambdaAdapter("meh") { Cond = c => { watch.Now += TimeSpan.FromMilliseconds(60); return AdapterResult<bool>.Success(true); } };
            ctx.Adapters = new AdapterRegistry(new IPlanAdapter[] { slow, meh });
            var r = Eval("{'adapter':'slow.cond'}");
            Assert.False(r.Ok);
            Assert.Equal(EvalCodes.AdapterError, r.Code);
            Assert.Contains("600 ms", r.Detail);
            Assert.True(Eval("{'adapter':'meh.cond'}").Value);
            Assert.Contains("60 ms", warnings.Single());
        }

        [Fact]
        public void AdapterStateIsKeptPerAdapter()
        {
            var counter = new LambdaAdapter("count") { Cond = c => { c.State["n"] = (c.State.ContainsKey("n") ? (int)c.State["n"] : 0) + 1; return AdapterResult<bool>.Success((int)c.State["n"] >= 3); } };
            ctx.Adapters = new AdapterRegistry(new IPlanAdapter[] { counter });
            var d = EvalFixture.Draft("{'adapter':'count.cond'}");
            Assert.False(Evaluator.Condition(d.Trigger, ctx).Value);
            Assert.False(Evaluator.Condition(d.Trigger, ctx).Value);
            Assert.True(Evaluator.Condition(d.Trigger, ctx).Value);
            Assert.Equal(3, (int)ctx.AdapterState["count"]["n"]);
        }

        [Fact]
        public void StopRulesSideOffsetsAndErrors()
        {
            // bar_extreme on the trigger bar: long → low − 1 tick; short → high + 1 tick; explicit extreme and offset.
            Assert.Equal(bars.Low(0) - 0.25, Evaluator.Stop(EvalFixture.Draft("{'close':'above','level':1}").Stop, ctx).Value);
            ctx.Side = "short";
            Assert.Equal(bars.High(0) + 0.25, Evaluator.Stop(EvalFixture.Draft("{'close':'above','level':1}", side: "short").Stop, ctx).Value);
            Assert.Equal(bars.Low(0) + 0.75, Evaluator.Stop(EvalFixture.Draft("{'close':'above','level':1}", "{'type':'bar_extreme','bar':{'trigger_bar':true},'extreme':'low','offsetTicks':3}", "short").Stop, ctx).Value);
            ctx.Side = "long";
            // Out of the loaded bars, or no bar from an adapter → STOP_UNRESOLVED.
            Assert.Equal(EvalCodes.StopUnresolved, Evaluator.Stop(EvalFixture.Draft("{'close':'above','level':1}", "{'type':'bar_extreme','bar':{'bars_ago':500},'extreme':'auto'}").Stop, ctx).Code);
            var none = new LambdaAdapter("none") { Bar = c => AdapterResult<int?>.Success(null) };
            ctx.Adapters = new AdapterRegistry(new IPlanAdapter[] { none });
            Assert.Equal(EvalCodes.StopUnresolved, Evaluator.Stop(EvalFixture.Draft("{'close':'above','level':1}", "{'type':'bar_extreme','bar':{'adapter':'none.bar'},'extreme':'auto'}").Stop, ctx).Code);
            // A price stop is rounded to the tick.
            Assert.Equal(20000.25, Evaluator.Stop(EvalFixture.Draft("{'close':'above','level':1}", "{'type':'price','price':20000.3}").Stop, ctx).Value);
        }

        [Fact]
        public void SameAsPositionStopNeedsExactlyOnePrice()
        {
            var s = new StopRule { Type = StopRule.SameAsPositionStop };
            Assert.Equal(EvalCodes.StopMissing, Evaluator.Stop(s, ctx).Code);
            ctx.PositionStops = new List<WorkingStop> { new WorkingStop { OrderId = "a", StopPrice = 20131.25, Qty = 1 }, new WorkingStop { OrderId = "b", StopPrice = 20131.25, Qty = 1 } };
            Assert.Equal(20131.25, Evaluator.Stop(s, ctx).Value);
            ctx.PositionStops.Add(new WorkingStop { OrderId = "c", StopPrice = 20140, Qty = 1 });
            Assert.Equal(EvalCodes.StopAmbiguous, Evaluator.Stop(s, ctx).Code);
        }
    }

    /// <summary>The adapter registry (PLANS.md §6): discovery, duplicate names, params, GET /v1/adapters.</summary>
    public class EvalAdapterRegistryTests
    {
        [Fact]
        public void TwoAdaptersWithTheSameNameAreBothDisabled()
        {
            var r = AdapterRegistry.Discover(new[] { typeof(SampleAdapter).Assembly, typeof(DupAdapterOne).Assembly });
            Assert.Contains(r.Adapters, a => a.Name == "sample");
            Assert.DoesNotContain(r.Adapters, a => a.Name == "dup");
            Assert.Contains(r.Warnings, w => w.Contains("'dup'") && w.Contains("both disabled"));
            string error;
            AdapterItem item;
            Assert.Null(r.Resolve("dup.x", AdapterItemKind.Condition, out item, out error));
            Assert.Contains("not installed", error);
        }

        [Fact]
        public void BadNamesAreDisabled()
        {
            var r = new AdapterRegistry(new IPlanAdapter[] { new LambdaAdapter("Bad-Name"), new LambdaAdapter("ok") });
            Assert.Equal(new[] { "ok" }, r.Adapters.Select(a => a.Name).ToArray());
            Assert.Single(r.Warnings);
        }

        [Fact]
        public void ParamsGetDefaultsAndAreChecked()
        {
            var item = new SampleAdapter().Items.Single(i => i.Id == "close_vs_sma");
            string error;
            var args = AdapterRegistry.BuildArgs(item, BridgeJson.Parse("{\"side\":\"above\"}"), out error);
            Assert.Equal(20, args["period"]);
            Assert.Equal("above", args["side"]);
            Assert.Null(AdapterRegistry.BuildArgs(item, BridgeJson.Parse("{}"), out error));                              // side is required
            Assert.Null(AdapterRegistry.BuildArgs(item, BridgeJson.Parse("{\"side\":\"up\"}"), out error));                // not an option
            Assert.Null(AdapterRegistry.BuildArgs(item, BridgeJson.Parse("{\"side\":\"above\",\"period\":0}"), out error)); // below min
            Assert.Null(AdapterRegistry.BuildArgs(item, BridgeJson.Parse("{\"side\":\"above\",\"period\":2.5}"), out error));
            Assert.Null(AdapterRegistry.BuildArgs(item, BridgeJson.Parse("{\"side\":\"above\",\"x\":1}"), out error));
            Assert.Contains("'x'", error);
        }

        [Fact]
        public void AdaptersJsonShape()
        {
            var j = new AdapterRegistry(new IPlanAdapter[] { new SampleAdapter() }).ToJson();
            var a = j.Get("adapters").Items.Single();
            Assert.Equal("sample", a.GetString("name"));
            Assert.Equal(new[] { "sample.close_vs_sma", "sample.cross_extreme_bar", "sample.sma" }, a.Get("items").Items.Select(i => i.GetString("id")).ToArray());
            Assert.Equal(new[] { "condition", "bar_selector", "price" }, a.Get("items").Items.Select(i => i.GetString("kind")).ToArray());
            var p = a.Get("items").Items[0].Get("params").Items[1];
            Assert.Equal(new[] { "name", "type", "required", "default", "min", "max", "options" }, p.Properties.Select(x => x.Key).ToArray());
            Assert.Equal(new[] { "above", "below" }, p.Get("options").Items.Select(o => o.StringValue).ToArray());
        }
    }
}
