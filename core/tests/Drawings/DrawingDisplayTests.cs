using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AgentBridge.Core.Drawings;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using Xunit;

namespace AgentBridge.Core.Tests.Drawings
{
    /// <summary>D-070 (design/ideas/drawing-controls.md, DC-1): display, per-chart overrides, outlineOpacity, file compatibility.</summary>
    public class DrawingDisplayTests
    {
        private const string T1 = "2026-09-25T09:30:00.000-04:00", T2 = "2026-09-25T09:45:00.000-04:00";
        private static readonly ChartKey M1 = new ChartKey("MNQ 12-26", "1 Minute");
        private static readonly ChartKey S30 = new ChartKey("MNQ 12-26", "30 Second");
        private static readonly ChartKey Other = new ChartKey("MES 12-26", "1 Minute");
        private DateTimeOffset now = new DateTimeOffset(2026, 10, 15, 13, 40, 0, TimeSpan.Zero);

        private DrawingStore NewStore() { return new DrawingStore(() => now); }

        private static JsonValue J(string json) { return BridgeJson.Parse(json.Replace('\'', '"')); }

        private static Func<string, ChartKey> Charts()
        {
            return id => id == "c1" ? M1 : id == "c2" ? S30 : id == "c3" ? Other : null;
        }

        private static BridgeException Fails(Action a, string code, string field = null)
        {
            var ex = Assert.Throws<BridgeException>(a);
            Assert.Equal(code, ex.Error.Code);
            if (field != null) Assert.Equal(field, ex.Details.GetString("field"));
            return ex;
        }

        private static Drawing Make(DrawingStore s, string json, ChartKey chart = null)
        {
            return s.Create(DrawingSpec.Parse(J(json)), chart ?? M1, 0.25);
        }

        private static Drawing Zone(DrawingStore s, string scope = "instrument")
        {
            return Make(s, "{'chartId':'c1','kind':'zone','scope':'" + scope + "','top':20150,'bottom':20140}");
        }

        private static Drawing HLine(DrawingStore s)
        {
            return Make(s, "{'chartId':'c1','kind':'hline','scope':'instrument','price':20080}");
        }

        private DisplayResult Set(DrawingStore s, string body, IList<ForeignDrawing> foreign = null)
        {
            return s.SetDisplay(J(body), foreign, Charts());
        }

        // ---- defaults and the wire ----

        [Fact]
        public void ANewDrawingIsShownWithDefaultDisplayAndFullBorder()
        {
            var d = Zone(NewStore());
            Assert.True(d.Display.IsDefault);
            Assert.True(d.IsShownOn(M1));
            var j = d.ToJson("c1", TimeZoneInfo.Utc);
            Assert.True(j.Get("display").Get("visible").BoolValue);
            // Owner, 2026-10-18: new drawings go behind the candles and are locked.
            Assert.Equal("behindBars", j.Get("display").GetString("layer"));
            Assert.True(j.Get("display").Get("locked").BoolValue);
            Assert.Equal(0, j.Get("display").Get("overrides").Properties.Count);
            Assert.Equal(100, j.Get("style").GetInt("outlineOpacity"));
        }

        // ---- lock (owner 2026-10-18) ----

        [Fact]
        public void LockedIsTheDefaultAndCanBeUnlockedAndLockedAgainByTagOrFilter()
        {
            var s = NewStore();
            var z = Zone(s);
            var h = HLine(s);
            Assert.True(z.Display.Locked);
            var r = Set(s, "{'tags':['" + z.Tag + "'],'locked':false}");
            Assert.Equal(1, r.Changed);
            Assert.False(s.Find(z.Tag).Display.Locked);
            Assert.True(s.Find(h.Tag).Display.Locked);
            Assert.False(s.Find(z.Tag).Display.IsDefault);
            Assert.Equal(0, Set(s, "{'tags':['" + z.Tag + "'],'locked':false}").Changed);   // idempotent
            Set(s, "{'filter':{'kind':'zone'},'locked':true}");
            Assert.True(s.Find(z.Tag).Display.Locked);
            Assert.True(s.Find(z.Tag).Display.IsDefault);
            Fails(() => Set(s, "{'tags':['" + z.Tag + "'],'locked':'inherit','onChart':'c1'}"), "INVALID_ARGUMENT", "locked");
            Fails(() => Set(s, "{'tags':['" + z.Tag + "'],'locked':'yes'}"), "INVALID_ARGUMENT", "locked");
        }

        [Fact]
        public void TheLockSurvivesTheFileAndAnOldFileGetsTheNewDefaults()
        {
            var s = NewStore();
            var z = Zone(s);
            Set(s, "{'tags':['" + z.Tag + "'],'locked':false,'layer':'default'}");
            var back = DrawingStore.Parse(s.ToJson(), () => now).Find(z.Tag);
            Assert.False(back.Display.Locked);
            Assert.Equal("default", back.Display.Layer);   // an explicit choice is kept
            var old = DrawingDisplay.FromStore(J("{'visible':true}"));   // a file written before this build: no layer, no lock
            Assert.Equal("behindBars", old.Layer);
            Assert.True(old.Locked);
        }

        [Fact]
        public void ADrawingTheTraderMovedKeepsItsNewPlace()
        {
            var s = NewStore();
            var z = Zone(s);   // 20150 / 20140
            var h = HLine(s);  // 20080
            var rect = Make(s, "{'chartId':'c1','kind':'zone','scope':'chart','top':20150,'bottom':20140,'from':'" + T1 + "','to':'" + T2 + "'}");
            var open = Make(s, "{'chartId':'c1','kind':'zone','scope':'chart','top':20150,'bottom':20140,'from':'" + T1 + "'}");
            // Full-width zone dragged up by 10 points.
            Assert.True(s.AdoptAnchors(z.Tag, new List<Anchor> { new Anchor { Price = 20160 }, new Anchor { Price = 20150 } }, 0.25));
            Assert.Equal(20160, s.Find(z.Tag).Top);
            Assert.Equal(20150, s.Find(z.Tag).Bottom);
            // Nothing moved: no change, no new UpdatedAt.
            Assert.False(s.AdoptAnchors(z.Tag, new List<Anchor> { new Anchor { Price = 20160.1 }, new Anchor { Price = 20150 } }, 0.25));
            // A line.
            Assert.True(s.AdoptAnchors(h.Tag, new List<Anchor> { new Anchor { Price = 20091.3 } }, 0.25));
            Assert.Equal(20091.25, s.Find(h.Tag).Price);
            // A dated rectangle: both times and prices follow; an open-ended one keeps To null.
            var t1 = DateTimeOffset.Parse(T1).AddMinutes(20); var t2 = DateTimeOffset.Parse(T2).AddMinutes(20);
            Assert.True(s.AdoptAnchors(rect.Tag, new List<Anchor> { new Anchor { Time = t1, Price = 20155 }, new Anchor { Time = t2, Price = 20145 } }, 0.25));
            var moved = s.Find(rect.Tag);
            Assert.Equal((t1, t2, 20155.0, 20145.0), (moved.From.Value, moved.To.Value, moved.Top.Value, moved.Bottom.Value));
            Assert.True(s.AdoptAnchors(open.Tag, new List<Anchor> { new Anchor { Time = t1, Price = 20155 }, new Anchor { Time = t2, Price = 20145 } }, 0.25));
            Assert.Null(s.Find(open.Tag).To);
            Assert.Equal(t1, s.Find(open.Tag).From);
            Assert.False(s.AdoptAnchors("AB_Z_9999", new List<Anchor> { new Anchor { Price = 1 } }, 0.25));
        }

        // ---- hide / show ----

        [Fact]
        public void HidingEverywhereKeepsTheRecordAndShowingRestoresIt()
        {
            var s = NewStore();
            var z = Zone(s);
            var hidden = Set(s, "{'tags':['" + z.Tag + "'],'visible':false}");
            Assert.Equal(1, hidden.Changed);
            Assert.Equal("drawing", hidden.ToJson().GetString("scope"));
            var d = s.Find(z.Tag);
            Assert.False(d.IsShownOn(M1));
            Assert.False(d.IsShownOn(S30));
            Assert.True(d.ShowsOn(M1));   // still belongs there: the plan and alert levels keep reading it
            Assert.Single(s.ForChart(M1));

            Set(s, "{'tags':['" + z.Tag + "'],'visible':true}");
            var back = s.Find(z.Tag);
            Assert.True(back.IsShownOn(M1));
            Assert.Equal(z.Tag, back.Tag);
            Assert.Equal(z.Top, back.Top);
            Assert.Equal(z.Bottom, back.Bottom);
            Assert.Equal(z.Scope, back.Scope);
            Assert.Equal(JsonWriter.Serialize(z.Style.ToJson(), true), JsonWriter.Serialize(back.Style.ToJson(), true));
            Assert.True(back.Display.IsDefault);
        }

        [Fact]
        public void AChartOverrideHidesOnThatChartOnlyAndInheritRestores()
        {
            var s = NewStore();
            var z = Zone(s);
            var r = Set(s, "{'tags':['" + z.Tag + "'],'visible':false,'onChart':'c2'}");
            Assert.Equal("chart", r.ToJson().GetString("scope"));
            Assert.Equal("MNQ 12-26|30 Second", r.ToJson().Get("appliedTo").GetString("chartKey"));
            var d = s.Find(z.Tag);
            Assert.False(d.IsShownOn(S30));
            Assert.True(d.IsShownOn(M1));
            Assert.True(d.Display.Visible);   // the drawing's own value is untouched
            Assert.Single(d.Display.Overrides);

            Set(s, "{'tags':['" + z.Tag + "'],'visible':'inherit','onChart':'c2'}");
            d = s.Find(z.Tag);
            Assert.True(d.IsShownOn(S30));
            Assert.Empty(d.Display.Overrides);
        }

        [Fact]
        public void AnOverrideCanShowADrawingThatIsHiddenEverywhereElse()
        {
            var s = NewStore();
            var z = Zone(s);
            Set(s, "{'tags':['" + z.Tag + "'],'visible':false}");
            Set(s, "{'tags':['" + z.Tag + "'],'visible':true,'onChart':'c1'}");
            var d = s.Find(z.Tag);
            Assert.True(d.IsShownOn(M1));
            Assert.False(d.IsShownOn(S30));
        }

        [Fact]
        public void SettingTheDrawingValueClearsThatPropertysOverridesAndSaysSo()
        {
            var s = NewStore();
            var z = Zone(s);
            Set(s, "{'tags':['" + z.Tag + "'],'visible':false,'onChart':'c1'}");
            Set(s, "{'tags':['" + z.Tag + "'],'visible':false,'onChart':'c2'}");
            var r = Set(s, "{'tags':['" + z.Tag + "'],'visible':true}");
            Assert.Equal(2, r.ClearedOverrides);
            var d = s.Find(z.Tag);
            Assert.True(d.IsShownOn(M1));
            Assert.True(d.IsShownOn(S30));
            Assert.Empty(d.Display.Overrides);
        }

        [Fact]
        public void RepeatingACallChangesNothingAndKeepsUpdatedAt()
        {
            var s = NewStore();
            var z = Zone(s);
            now = now.AddMinutes(5);
            var first = Set(s, "{'tags':['" + z.Tag + "'],'visible':false,'onChart':'c2'}");
            Assert.Equal(1, first.Changed);
            var stamp = s.Find(z.Tag).UpdatedAt;
            now = now.AddMinutes(5);
            var again = Set(s, "{'tags':['" + z.Tag + "'],'visible':false,'onChart':'c2'}");
            Assert.Equal(0, again.Changed);
            Assert.Single(again.Updated);
            Assert.Equal(stamp, s.Find(z.Tag).UpdatedAt);
        }

        [Fact]
        public void ADryRunChangesNothing()
        {
            var s = NewStore();
            var z = Zone(s);
            var r = Set(s, "{'tags':['" + z.Tag + "'],'visible':false,'dryRun':true}");
            Assert.True(r.DryRun);
            Assert.False(r.Updated.Single().Display.Visible);
            Assert.True(s.Find(z.Tag).Display.Visible);
        }

        [Fact]
        public void AFilterMatchesAgentDrawingsOnTheTargetChartOnly()
        {
            var s = NewStore();
            var scopeChart = Make(s, "{'chartId':'c1','kind':'zone','scope':'chart','top':20150,'bottom':20140}");   // 1 Minute only
            var shared = Zone(s);
            var otherInstrument = Make(s, "{'chartId':'c3','kind':'zone','scope':'instrument','top':5000,'bottom':4990}", Other);
            var r = Set(s, "{'filter':{'kind':'zone'},'visible':false,'onChart':'c2'}");
            Assert.Equal(new[] { shared.Tag }, r.Updated.Select(d => d.Tag).ToArray());   // the 1-minute zone does not show on 30 Second
            Assert.True(s.Find(scopeChart.Tag).Display.IsDefault);
            Assert.True(s.Find(otherInstrument.Tag).Display.IsDefault);
        }

        [Fact]
        public void AFilterThatMatchesNothingIsAnEmptyResult()
        {
            var s = NewStore();
            Zone(s);
            var r = Set(s, "{'filter':{'kind':'hline'},'visible':false}");
            Assert.Empty(r.Updated);
            Assert.Equal(0, r.Changed);
        }

        // ---- price marker and layer ----

        [Fact]
        public void PriceMarkerAndLayerAreStoredPerDrawingAndPerChart()
        {
            var s = NewStore();
            var l = HLine(s);
            var z = Zone(s);
            Set(s, "{'tags':['" + l.Tag + "'],'priceMarker':false,'onChart':'c2'}");
            Set(s, "{'tags':['" + z.Tag + "'],'layer':'behindBars'}");
            var line = s.Find(l.Tag);
            Assert.False(line.Display.Effective(S30).PriceMarker);
            Assert.True(line.Display.Effective(M1).PriceMarker);
            Assert.Equal("behindBars", s.Find(z.Tag).Display.Effective(M1).Layer);

            Set(s, "{'tags':['" + z.Tag + "'],'layer':'default','onChart':'c2'}");
            var zone = s.Find(z.Tag);
            Assert.Equal("default", zone.Display.Effective(S30).Layer);
            Assert.Equal("behindBars", zone.Display.Effective(M1).Layer);
            Set(s, "{'tags':['" + z.Tag + "'],'layer':'inherit','onChart':'c2'}");
            Assert.Equal("behindBars", s.Find(z.Tag).Display.Effective(S30).Layer);
        }

        [Fact]
        public void OnlyAnHlineHasAPriceMarker()
        {
            var s = NewStore();
            var z = Zone(s);
            var ray = Make(s, "{'chartId':'c1','kind':'hray','price':20090,'from':'" + T1 + "'}");
            Fails(() => Set(s, "{'tags':['" + z.Tag + "'],'priceMarker':false}"), "UNSUPPORTED");
            Fails(() => Set(s, "{'tags':['" + ray.Tag + "'],'priceMarker':false}"), "UNSUPPORTED");
            Assert.True(s.Find(z.Tag).Display.IsDefault);
        }

        [Fact]
        public void ARiskRewardDrawingIsRefusedAndNothingInTheCallChanges()
        {
            var s = NewStore();
            var z = Zone(s);
            var rr = Make(s, "{'chartId':'c1','kind':'riskReward','anchors':[{'time':'" + T1 + "','price':20100},{'time':'" + T1 + "','price':20110}],'ratio':2}");
            Fails(() => Set(s, "{'tags':['" + z.Tag + "','" + rr.Tag + "'],'visible':false}"), "UNSUPPORTED");
            Assert.True(s.Find(z.Tag).Display.IsDefault);
            Assert.True(s.Find(rr.Tag).Display.IsDefault);
        }

        // ---- who may be changed, and bad input ----

        [Fact]
        public void HandAndIndicatorDrawingsAreRefusedAndUnknownTagsAreNotFound()
        {
            var s = NewStore();
            var foreign = new List<ForeignDrawing>
            {
                new ForeignDrawing { Tag = "Horizontal Line 12", Kind = "user:HorizontalLine", Owner = "user", ChartId = "c1", Instrument = "MNQ 12-26" },
                new ForeignDrawing { Tag = "PivotLevel R1", Kind = "indicator:Text", Owner = "indicator", ChartId = "c1", Instrument = "MNQ 12-26" },
            };
            Fails(() => Set(s, "{'tags':['Horizontal Line 12'],'visible':false}", foreign), "UNSUPPORTED");
            Fails(() => Set(s, "{'tags':['PivotLevel R1'],'visible':false}", foreign), "INDICATOR_DRAWING");
            Fails(() => Set(s, "{'tags':['AB_Z_9999'],'visible':false}", foreign), "DRAWING_NOT_FOUND");
        }

        [Fact]
        public void InvalidRequestsNameTheField()
        {
            var s = NewStore();
            var z = Zone(s);
            var t = "'tags':['" + z.Tag + "']";
            Fails(() => Set(s, "{" + t + "}"), "INVALID_ARGUMENT", "body");
            Fails(() => Set(s, "{" + t + ",'visible':'inherit'}"), "INVALID_ARGUMENT", "onChart");
            Fails(() => Set(s, "{" + t + ",'visible':'no'}"), "INVALID_ARGUMENT", "visible");
            Fails(() => Set(s, "{" + t + ",'layer':'front'}"), "INVALID_ARGUMENT", "layer");
            Fails(() => Set(s, "{" + t + ",'visible':false,'onChart':'c99'}"), "CHART_NOT_FOUND");
            Fails(() => Set(s, "{'visible':false}"), "INVALID_ARGUMENT", "tags");
            Fails(() => Set(s, "{" + t + ",'filter':{'kind':'zone'},'visible':false}"), "INVALID_ARGUMENT", "tags");
            Fails(() => Set(s, "{'filter':{'kind':'zone','owner':'user'},'visible':false}"), "INVALID_ARGUMENT", "filter.owner");
            Fails(() => Set(s, "{" + t + ",'visible':false,'colour':1}"), "INVALID_ARGUMENT");
        }

        [Fact]
        public void ATaggedDrawingThatDoesNotShowOnTheChartCannotBeOverriddenThere()
        {
            var s = NewStore();
            var z = Zone(s, "chart");   // 1 Minute only
            Fails(() => Set(s, "{'tags':['" + z.Tag + "'],'visible':false,'onChart':'c2'}"), "INVALID_ARGUMENT", "onChart");
            Assert.True(s.Find(z.Tag).Display.IsDefault);
        }

        [Fact]
        public void UpdateDrawingStillCannotCarryDisplayFields()
        {
            var s = NewStore();
            var z = Zone(s);
            Fails(() => s.Patch(z.Tag, J("{'visible':false}"), 0.25, null), "INVALID_ARGUMENT");
            Fails(() => s.Patch(z.Tag, J("{'display':{'visible':false}}"), 0.25, null), "INVALID_ARGUMENT");
        }

        // ---- border opacity ----

        [Fact]
        public void OutlineOpacityIsIndependentOfFillAndOutline()
        {
            var s = NewStore();
            var z = Make(s, "{'chartId':'c1','kind':'zone','top':20150,'bottom':20140,'style':{'color':'#FFFF99','opacity':8,'outline':'#808080','width':2}}");
            Assert.Equal(100, z.Style.OutlineOpacity);
            var r = s.Patch(z.Tag, J("{'style':{'outlineOpacity':25}}"), 0.25, null).Updated;
            Assert.Equal(25, r.Style.OutlineOpacity);
            Assert.Equal(8, r.Style.Opacity);
            Assert.Equal("#808080", r.Style.Outline);
            Assert.Equal(2, r.Style.Width);
            var r2 = s.Patch(z.Tag, J("{'style':{'opacity':30}}"), 0.25, null).Updated;
            Assert.Equal(25, r2.Style.OutlineOpacity);   // changing the fill does not touch the border
            Assert.Equal(30, r2.Style.Opacity);
            var r3 = s.Patch(z.Tag, J("{'style':{'outlineOpacity':0}}"), 0.25, null).Updated;
            Assert.Equal(0, r3.Style.OutlineOpacity);
        }

        [Fact]
        public void OutlineOpacityIsRangeCheckedAndOnlyForKindsWithABorder()
        {
            var s = NewStore();
            Fails(() => Make(s, "{'chartId':'c1','kind':'zone','top':2,'bottom':1,'style':{'outlineOpacity':101}}"), "INVALID_ARGUMENT", "style.outlineOpacity");
            Fails(() => Make(s, "{'chartId':'c1','kind':'zone','top':2,'bottom':1,'style':{'outlineOpacity':50.5}}"), "INVALID_ARGUMENT", "style.outlineOpacity");
            Fails(() => Make(s, "{'chartId':'c1','kind':'hline','price':2,'style':{'outlineOpacity':50}}"), "INVALID_ARGUMENT", "style.outlineOpacity");
            var rect = Make(s, "{'chartId':'c1','kind':'rectangle','anchors':[{'time':'" + T1 + "','price':20100},{'time':'" + T2 + "','price':20140}],'style':{'outlineOpacity':40}}");
            Assert.Equal(40, rect.Style.OutlineOpacity);
            var line = Make(s, "{'chartId':'c1','kind':'line','anchors':[{'time':'" + T1 + "','price':20100},{'time':'" + T2 + "','price':20140}]}");
            Fails(() => s.Patch(line.Tag, J("{'style':{'outlineOpacity':50}}"), 0.25, null), "INVALID_ARGUMENT", "style.outlineOpacity");
        }

        [Fact]
        public void AnEightDigitColourIsStillRefusedAndTheMessagePointsToOutlineOpacity()
        {
            var ex = Fails(() => Make(NewStore(), "{'chartId':'c1','kind':'zone','top':2,'bottom':1,'style':{'outline':'#4032CD32'}}"), "INVALID_ARGUMENT", "style.outline");
            Assert.Contains("outlineOpacity", ex.Message);
        }

        [Fact]
        public void AHandDrawingStillTakesOnlyColorWidthDashOpacity()
        {
            var s = NewStore();
            var hand = new ForeignDrawing
            {
                Tag = "Rectangle 3", Kind = "user:Rectangle", Owner = "user", ChartId = "c1", Instrument = "MNQ 12-26",
                Anchors = { new Anchor { Time = now, Price = 20100 }, new Anchor { Time = now, Price = 20110 } },
                StyleFields = { "color", "width", "dash", "opacity" },
            };
            Fails(() => s.Patch("Rectangle 3", J("{'style':{'outlineOpacity':10}}"), 0.25, new List<ForeignDrawing> { hand }), "INVALID_ARGUMENT", "style.outlineOpacity");
        }

        // ---- the file ----

        [Fact]
        public void TheFileKeepsDisplayAndOverridesAcrossASaveAndLoad()
        {
            var s = NewStore();
            var z = Zone(s);
            var l = HLine(s);
            Set(s, "{'tags':['" + z.Tag + "'],'visible':false,'onChart':'c2'}");
            Set(s, "{'tags':['" + z.Tag + "'],'layer':'behindBars'}");
            Set(s, "{'tags':['" + l.Tag + "'],'priceMarker':false,'onChart':'c2'}");
            s.Patch(z.Tag, J("{'style':{'outlineOpacity':15}}"), 0.25, null);
            var back = DrawingStore.Parse(s.ToJson(), () => now);
            Assert.Equal(DrawingStore.CurrentVersion, back.SourceVersion);
            Assert.Equal(s.ToJson(), back.ToJson());
            var d = back.Find(z.Tag);
            Assert.False(d.IsShownOn(S30));
            Assert.Equal("behindBars", d.Display.Layer);
            Assert.Equal(15, d.Style.OutlineOpacity);
            Assert.False(back.Find(l.Tag).Display.Effective(S30).PriceMarker);
        }

        private const string V1File = @"{
  ""version"": 1,
  ""next"": { ""zone"": 2, ""line"": 1, ""draw"": 1 },
  ""drawings"": [ {
    ""tag"": ""AB_Z_0001"", ""kind"": ""zone"", ""scope"": ""instrument"", ""instrument"": ""MNQ 12-26"", ""periodText"": ""1 Minute"",
    ""top"": 20150.0, ""bottom"": 20140.0, ""price"": null, ""from"": null, ""to"": null, ""label"": null,
    ""style"": { ""color"": ""#FFFF99"", ""opacity"": 8, ""outline"": ""#808080"", ""width"": 1, ""dash"": ""solid"" },
    ""createdAt"": ""2026-09-25T13:40:00.000Z"", ""updatedAt"": ""2026-09-25T13:40:00.000Z"",
    ""anchors"": [], ""text"": null, ""marker"": null, ""ratio"": null } ]
}";

        private static string TempDir()
        {
            var dir = Path.Combine(Path.GetTempPath(), "ab-display-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        [Fact]
        public void AFileFromBeforeD070LoadsWithDefaultsAndIsBackedUpOnce()
        {
            var dir = TempDir();
            try
            {
                var path = Path.Combine(dir, DrawingStore.FileName);
                File.WriteAllText(path, V1File);
                string warning;
                var s = DrawingStore.Load(dir, out warning);
                Assert.Null(warning);
                Assert.Equal(1, s.SourceVersion);
                var d = s.Find("AB_Z_0001");
                Assert.True(d.Display.IsDefault);
                Assert.Equal(100, d.Style.OutlineOpacity);
                Assert.Equal(8, d.Style.Opacity);
                var backup = Path.Combine(dir, DrawingStore.PreDisplayBackupName);
                Assert.Equal(V1File, File.ReadAllText(backup));

                s.Save(dir);   // now version 2
                Assert.Contains("\"version\": 2", File.ReadAllText(path));
                var s2 = DrawingStore.Load(dir, out warning);
                Assert.Equal(DrawingStore.CurrentVersion, s2.SourceVersion);
                Assert.Equal(V1File, File.ReadAllText(backup));   // the backup is never overwritten
                Assert.Empty(Directory.GetFiles(dir, "drawings.corrupt-*.json"));
            }
            finally { Directory.Delete(dir, true); }
        }

        [Fact]
        public void KeysThisBuildDoesNotKnowAreIgnoredNotQuarantined()
        {
            var dir = TempDir();
            try
            {
                var future = V1File.Replace("\"version\": 1,", "\"version\": 2, \"someFutureThing\": true,")
                    .Replace("\"ratio\": null }", "\"ratio\": null, \"zIndex\": 7, \"display\": { \"visible\": false, \"layer\": \"default\", \"overrides\": {}, \"flash\": 1 } }")
                    .Replace("\"dash\": \"solid\" }", "\"dash\": \"solid\", \"glow\": 3 }");
                File.WriteAllText(Path.Combine(dir, DrawingStore.FileName), future);
                string warning;
                var s = DrawingStore.Load(dir, out warning);
                Assert.Null(warning);
                Assert.Empty(Directory.GetFiles(dir, "drawings.corrupt-*.json"));
                Assert.False(s.Find("AB_Z_0001").Display.Visible);
                Assert.False(File.Exists(Path.Combine(dir, DrawingStore.PreDisplayBackupName)));
            }
            finally { Directory.Delete(dir, true); }
        }

        [Fact]
        public void AVersionFromTheFutureIsStillQuarantined()
        {
            var dir = TempDir();
            try
            {
                File.WriteAllText(Path.Combine(dir, DrawingStore.FileName), V1File.Replace("\"version\": 1", "\"version\": 9"));
                string warning;
                var s = DrawingStore.Load(dir, out warning);
                Assert.NotNull(warning);
                Assert.Empty(s.All);
                Assert.Single(Directory.GetFiles(dir, "drawings.corrupt-*.json"));
            }
            finally { Directory.Delete(dir, true); }
        }

        [Fact]
        public void AWrongTypeInTheDisplayBlockIsCorrupt()
        {
            var bad = V1File.Replace("\"ratio\": null }", "\"ratio\": null, \"display\": { \"visible\": \"yes\" } }");
            Assert.Throws<ArgumentException>(() => DrawingStore.Parse(bad));
        }
    }
}
