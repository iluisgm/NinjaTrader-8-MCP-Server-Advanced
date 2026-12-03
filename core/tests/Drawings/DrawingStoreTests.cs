using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AgentBridge.Core.Drawings;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using AgentBridge.Core.Tests.Wire;
using Xunit;

namespace AgentBridge.Core.Tests.Drawings
{
    /// <summary>One test (at least) per rule of API.md §5.5 / BUILD-PLAN T-040.</summary>
    public class DrawingStoreTests
    {
        private static readonly ChartKey M1 = new ChartKey("MNQ 12-26", "1 Minute");
        private static readonly ChartKey M5 = new ChartKey("MNQ 12-26", "5 Minute");
        private DateTimeOffset now = new DateTimeOffset(2026, 9, 25, 13, 40, 0, TimeSpan.Zero);

        private DrawingStore NewStore() { return new DrawingStore(() => now); }

        private static JsonValue J(string json) { return BridgeJson.Parse(json.Replace('\'', '"')); }

        private static DrawingSpec Spec(string json) { return DrawingSpec.Parse(J(json)); }

        private static BridgeException Fails(Action a, string code, string field = null)
        {
            var ex = Assert.Throws<BridgeException>(a);
            Assert.Equal(code, ex.Error.Code);
            if (field != null) Assert.Equal(field, ex.Details.GetString("field"));
            return ex;
        }

        private Drawing Zone(DrawingStore s, ChartKey chart = null, string scope = "chart")
        {
            return s.Create(Spec("{'chartId':'c1','kind':'zone','scope':'" + scope + "','top':20150,'bottom':20140}"), chart ?? M1, 0.25);
        }

        // ---- create: validation vectors shared with the fake bridge ----

        public static IEnumerable<object[]> CreateCases()
        {
            var doc = BridgeJson.Parse(File.ReadAllText(Path.Combine(RepoPaths.Vectors("drawings"), "create.json")));
            return doc.Get("cases").Items.Select(c => new object[] { c.GetString("name") });
        }

        [Theory]
        [MemberData(nameof(CreateCases))]
        public void CreateValidationVector(string name)
        {
            var doc = BridgeJson.Parse(File.ReadAllText(Path.Combine(RepoPaths.Vectors("drawings"), "create.json")));
            var c = doc.Get("cases").Items.Single(x => x.GetString("name") == name);
            var body = c.Get("body");
            if (c.Has("ok")) { Assert.NotNull(DrawingSpec.Parse(body)); return; }
            Fails(() => DrawingSpec.Parse(body), c.GetString("code"), c.GetString("field"));
        }

        [Fact]
        public void TagsCountUpPerKind()
        {
            var s = NewStore();
            Assert.Equal("AB_Z_0001", Zone(s).Tag);
            Assert.Equal("AB_L_0001", s.Create(Spec("{'chartId':'c1','kind':'hline','price':20080}"), M1, 0.25).Tag);
            Assert.Equal("AB_Z_0002", Zone(s).Tag);
        }

        [Fact]
        public void CreateRoundsToTickAndStampsTimes()
        {
            var s = NewStore();
            var d = s.Create(Spec("{'chartId':'c1','kind':'zone','top':20150.13,'bottom':20139.9}"), M1, 0.25);
            Assert.Equal(20150.25, d.Top);   // 20150.13 → nearest 0.25
            Assert.Equal(20140.0, d.Bottom);
            Assert.Equal(now, d.CreatedAt);
            Assert.Equal(now, d.UpdatedAt);
            Assert.Equal("#808080", d.Style.Color);
            Assert.Equal(20, d.Style.Opacity);
        }

        [Fact]
        public void LimitPerInstrument()
        {
            var s = NewStore();
            for (int i = 0; i < DrawingStore.MaxPerInstrument; i++) s.Create(Spec("{'chartId':'c1','kind':'hline','price':20080}"), M1, 0.25);
            Fails(() => s.Create(Spec("{'chartId':'c1','kind':'hline','price':20080}"), M5, 0.25), "LIMIT_EXCEEDED");
            s.Create(Spec("{'chartId':'c9','kind':'hline','price':5000}"), new ChartKey("MES 12-26", "1 Minute"), 0.25);   // other instrument: fine
        }

        [Fact]
        public void ScopeChartShowsOnlyOnItsPeriodScopeInstrumentEverywhere()
        {
            var s = NewStore();
            Zone(s, M1, "chart");
            Zone(s, M1, "instrument");
            Assert.Equal(2, s.ForChart(M1).Count);
            Assert.Equal(new[] { "AB_Z_0002" }, s.ForChart(M5).Select(d => d.Tag));
            Assert.Empty(s.ForChart(new ChartKey("MES 12-26", "1 Minute")));
        }

        // ---- patch: agent drawings ----

        [Fact]
        public void PatchMoveTicksShiftsEveryPrice()
        {
            var s = NewStore();
            Zone(s);
            now = now.AddMinutes(1);
            var d = s.Patch("AB_Z_0001", J("{'moveTicks':2}"), 0.25, null).Updated;
            Assert.Equal(20150.5, d.Top);
            Assert.Equal(20140.5, d.Bottom);
            Assert.Equal(now, d.UpdatedAt);
            Assert.NotEqual(d.CreatedAt, d.UpdatedAt);
        }

        [Fact]
        public void PatchMoveTicksExclusiveWithPrices()
        {
            var s = NewStore();
            Zone(s);
            Fails(() => s.Patch("AB_Z_0001", J("{'moveTicks':2,'top':20160}"), 0.25, null), "INVALID_ARGUMENT", "moveTicks");
        }

        [Fact]
        public void PatchRevalidatesTheDrawing()
        {
            var s = NewStore();
            Zone(s);
            Fails(() => s.Patch("AB_Z_0001", J("{'top':20130}"), 0.25, null), "INVALID_ARGUMENT", "top");
            Fails(() => s.Patch("AB_Z_0001", J("{'price':20130}"), 0.25, null), "INVALID_ARGUMENT", "price");
            Assert.Equal(20150.0, s.Find("AB_Z_0001").Top);   // unchanged after a failed patch
        }

        [Fact]
        public void PatchLabelAndStyle()
        {
            var s = NewStore();
            Zone(s);
            var d = s.Patch("AB_Z_0001", J("{'label':'5m demand','style':{'color':'#a0a0a0','width':3}}"), 0.25, null).Updated;
            Assert.Equal("5m demand", d.Label);
            Assert.Equal("#A0A0A0", d.Style.Color);
            Assert.Equal(3, d.Style.Width);
            Assert.Equal(20, d.Style.Opacity);   // untouched fields keep their value
        }

        [Fact]
        public void PatchAgentRejectsAnchors()
        {
            var s = NewStore();
            Zone(s);
            Fails(() => s.Patch("AB_Z_0001", J("{'anchors':[{'index':0,'price':1}]}"), 0.25, null), "INVALID_ARGUMENT", "anchors");
        }

        [Fact]
        public void PatchUnknownTagIsNotFound()
        {
            Fails(() => NewStore().Patch("AB_Z_9999", J("{'moveTicks':1}"), 0.25, FakeData.ForeignC1()), "DRAWING_NOT_FOUND");
        }

        // ---- patch: hand and indicator drawings (D-014, D-024) ----

        [Fact]
        public void PatchIndicatorDrawingIsRefused()
        {
            Fails(() => NewStore().Patch("PivotLevel R1", J("{'moveTicks':1}"), 0.25, FakeData.ForeignC1()), "INDICATOR_DRAWING");
        }

        [Fact]
        public void PatchUserDrawingReturnsTheChange()
        {
            var c = NewStore().Patch("Horizontal Line 12", J("{'moveTicks':-4,'style':{'width':3,'color':'#ff0000'}}"), 0.25, FakeData.ForeignC1()).User;
            Assert.Equal(-4, c.MoveTicks);
            Assert.Equal(3, c.Width);
            Assert.Equal("#FF0000", c.Color);
            Assert.Equal("Horizontal Line 12", c.Before.Tag);
        }

        [Fact]
        public void PatchUserDrawingAnchors()
        {
            var c = NewStore().Patch("Horizontal Line 12", J("{'anchors':[{'index':0,'price':20070.1}]}"), 0.25, FakeData.ForeignC1()).User;
            Assert.Equal(20070.0, c.Anchors.Single().Price);
            Fails(() => NewStore().Patch("Horizontal Line 12", J("{'anchors':[{'index':1,'price':1}]}"), 0.25, FakeData.ForeignC1()), "INVALID_ARGUMENT", "anchors.index");
            Fails(() => NewStore().Patch("Horizontal Line 12", J("{'moveTicks':1,'anchors':[{'index':0,'price':20070}]}"), 0.25, FakeData.ForeignC1()), "INVALID_ARGUMENT", "moveTicks");
        }

        [Fact]
        public void PatchUserDrawingOnlyTheD024Subset()
        {
            Fails(() => NewStore().Patch("Horizontal Line 12", J("{'price':20070}"), 0.25, FakeData.ForeignC1()), "INVALID_ARGUMENT", "price");
            Fails(() => NewStore().Patch("Horizontal Line 12", J("{'style':{'outline':'#FFFFFF'}}"), 0.25, FakeData.ForeignC1()), "INVALID_ARGUMENT", "style.outline");
        }

        [Fact]
        public void PatchUserStyleFieldTheToolDoesNotHave()
        {
            var foreign = FakeData.ForeignC1();
            foreign[0].StyleFields.Remove("opacity");
            Fails(() => NewStore().Patch("Horizontal Line 12", J("{'style':{'opacity':50}}"), 0.25, foreign), "INVALID_ARGUMENT", "style.opacity");
        }

        // ---- delete ----

        [Fact]
        public void DeleteAgentTagsNeedsNoCode()
        {
            var s = NewStore();
            Zone(s);
            var r = s.Delete(J("{'tags':['AB_Z_0001']}"), FakeData.ForeignC1(), null);
            Assert.Equal(new[] { "AB_Z_0001" }, r.Deleted);
            Assert.Null(s.Find("AB_Z_0001"));
        }

        [Fact]
        public void DeleteNeedsExactlyOneOfTagsOrFilter()
        {
            var s = NewStore();
            Fails(() => s.Delete(J("{}"), null, null), "INVALID_ARGUMENT", "tags");
            Fails(() => s.Delete(J("{'tags':['a'],'filter':{'kind':'zone'}}"), null, null), "INVALID_ARGUMENT", "tags");
        }

        [Fact]
        public void DeleteIndicatorTagRefusesTheWholeCall()
        {
            var s = NewStore();
            Zone(s);
            Fails(() => s.Delete(J("{'tags':['AB_Z_0001','PivotLevel R1']}"), FakeData.ForeignC1(), null), "INDICATOR_DRAWING");
            Assert.NotNull(s.Find("AB_Z_0001"));   // nothing deleted
        }

        [Fact]
        public void DeleteUserDrawingNeedsAConfirmIdFromADryRun()
        {
            var s = NewStore();
            var body = "{'tags':['Horizontal Line 12']}";
            Fails(() => s.Delete(J(body), FakeData.ForeignC1(), null), "CONFIRMATION_REQUIRED");
            var dry = s.Delete(J("{'tags':['Horizontal Line 12'],'dryRun':true}"), FakeData.ForeignC1(), null);
            Assert.StartsWith("d_", dry.ConfirmId);
            Assert.Equal(now + DrawingStore.ConfirmTtl, dry.ConfirmExpiresAt);
            Assert.Equal("user", dry.WouldDelete.Single().Owner);
            var r = s.Delete(J("{'tags':['Horizontal Line 12'],'confirmId':'" + dry.ConfirmId + "'}"), FakeData.ForeignC1(), null);
            Assert.Equal("Horizontal Line 12", r.UserToDelete.Single().Tag);
            Fails(() => s.Delete(J("{'tags':['Horizontal Line 12'],'confirmId':'" + dry.ConfirmId + "'}"), FakeData.ForeignC1(), null), "CONFIRMATION_REQUIRED");   // one use
        }

        [Fact]
        public void ConfirmIdExpiresAfter120Seconds()
        {
            var s = NewStore();
            var dry = s.Delete(J("{'tags':['Horizontal Line 12'],'dryRun':true}"), FakeData.ForeignC1(), null);
            now = now.AddSeconds(121);
            Fails(() => s.Delete(J("{'tags':['Horizontal Line 12'],'confirmId':'" + dry.ConfirmId + "'}"), FakeData.ForeignC1(), null), "CONFIRMATION_REQUIRED");
        }

        [Fact]
        public void ConfirmIdOnlyForTheSameSet()
        {
            var s = NewStore();
            Zone(s);
            var dry = s.Delete(J("{'filter':{'chartId':'c1','owner':'agent_and_user'},'dryRun':true}"), FakeData.ForeignC1(), id => M1);
            Assert.Equal(2, dry.WouldDelete.Count);
            Zone(s);   // the set grows before the real call
            Fails(() => s.Delete(J("{'filter':{'chartId':'c1','owner':'agent_and_user'},'confirmId':'" + dry.ConfirmId + "'}"), FakeData.ForeignC1(), id => M1), "CONFIRMATION_REQUIRED");
        }

        [Fact]
        public void DryRunWithAgentDrawingsOnlyHasNoCode()
        {
            var s = NewStore();
            Zone(s);
            var dry = s.Delete(J("{'filter':{'kind':'zone'},'dryRun':true}"), FakeData.ForeignC1(), null);
            Assert.Null(dry.ConfirmId);
            Assert.NotNull(s.Find("AB_Z_0001"));   // a dry run deletes nothing
        }

        [Fact]
        public void FilterNeedsAFieldBesidesOwner()
        {
            Fails(() => NewStore().Delete(J("{'filter':{'owner':'user'}}"), null, null), "INVALID_ARGUMENT", "filter");
        }

        [Fact]
        public void FilterOwnerCanNeverBeIndicator()
        {
            Fails(() => NewStore().Delete(J("{'filter':{'chartId':'c1','owner':'indicator'}}"), null, id => M1), "INVALID_ARGUMENT", "filter.owner");
            var dry = NewStore().Delete(J("{'filter':{'chartId':'c1','owner':'agent_and_user'},'dryRun':true}"), FakeData.ForeignC1(), id => M1);
            Assert.DoesNotContain(dry.WouldDelete, i => i.Tag == "PivotLevel R1");
        }

        [Fact]
        public void FilterCreatedTimesMatchAgentDrawingsOnly()
        {
            var s = NewStore();
            Zone(s);
            var dry = s.Delete(J("{'filter':{'owner':'agent_and_user','createdAfter':'2026-09-25T09:00:00.000-04:00'},'dryRun':true}"), FakeData.ForeignC1(), null);
            Assert.Equal(new[] { "AB_Z_0001" }, dry.WouldDelete.Select(i => i.Tag));
            var none = s.Delete(J("{'filter':{'createdBefore':'2026-09-25T09:00:00.000-04:00'},'dryRun':true}"), FakeData.ForeignC1(), null);
            Assert.Empty(none.WouldDelete);
        }

        [Fact]
        public void FilterUnknownChartIsChartNotFound()
        {
            Fails(() => NewStore().Delete(J("{'filter':{'chartId':'c99'}}"), null, id => null), "CHART_NOT_FOUND");
        }

        [Fact]
        public void DeleteLimit200()
        {
            var s = NewStore();
            for (int i = 0; i < 201; i++) s.Create(Spec("{'chartId':'c1','kind':'hline','price':20080}"), M1, 0.25);
            Fails(() => s.Delete(J("{'filter':{'kind':'hline'}}"), null, null), "LIMIT_EXCEEDED");
            var tags = string.Join(",", Enumerable.Range(1, 201).Select(i => "'AB_L_" + i.ToString("D4") + "'"));
            Fails(() => s.Delete(J("{'tags':[" + tags + "]}"), null, null), "LIMIT_EXCEEDED");
        }

        // ---- persistence ----

        [Fact]
        public void SaveAndLoadRoundTripKeepsTheCounters()
        {
            var dir = Path.Combine(Path.GetTempPath(), "ab-drawings-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var s = FakeData.DrawingStoreC1();
                s.Save(dir);
                string warning;
                var back = DrawingStore.Load(dir, out warning, () => now);
                Assert.Null(warning);
                Assert.Equal(s.ToJson(), back.ToJson());
                Assert.Equal("AB_Z_0002", back.Create(Spec("{'chartId':'c1','kind':'zone','top':2,'bottom':1}"), M1, 0.25).Tag);
            }
            finally { Directory.Delete(dir, true); }
        }

        [Fact]
        public void CorruptFileIsRenamedAndTheStoreStartsEmpty()
        {
            var dir = Path.Combine(Path.GetTempPath(), "ab-drawings-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                File.WriteAllText(Path.Combine(dir, DrawingStore.FileName), "{ not json");
                string warning;
                var s = DrawingStore.Load(dir, out warning);
                Assert.NotNull(warning);
                Assert.Empty(s.All);
                Assert.Single(Directory.GetFiles(dir, "drawings.corrupt-*.json"));
                Assert.False(File.Exists(Path.Combine(dir, DrawingStore.FileName)));
            }
            finally { Directory.Delete(dir, true); }
        }

        [Fact]
        public void MissingFileIsAnEmptyStore()
        {
            string warning;
            var s = DrawingStore.Load(Path.Combine(Path.GetTempPath(), "ab-none-" + Guid.NewGuid().ToString("N")), out warning);
            Assert.Null(warning);
            Assert.Empty(s.All);
        }
    }
}
