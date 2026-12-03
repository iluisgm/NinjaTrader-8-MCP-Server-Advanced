using System;
using System.IO;
using System.Linq;
using AgentBridge.Core.Drawings;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using AgentBridge.Core.Tests.Wire;
using Xunit;

namespace AgentBridge.Core.Tests.Drawings
{
    /// <summary>D-034: the generic built-in drawing tools (line, rectangle, fib…) in the store.</summary>
    public class ToolKindsTests
    {
        private static readonly ChartKey M1 = new ChartKey("MNQ 12-26", "1 Minute");
        private DateTimeOffset now = new DateTimeOffset(2026, 9, 25, 13, 40, 0, TimeSpan.Zero);
        private const string T1 = "2026-09-25T09:30:00.000-04:00", T2 = "2026-09-25T09:45:00.000-04:00";

        private DrawingStore NewStore() { return new DrawingStore(() => now); }

        private static JsonValue J(string json) { return BridgeJson.Parse(json.Replace('\'', '"')); }

        private static Drawing Make(DrawingStore s, string json) { return s.Create(DrawingSpec.Parse(J(json)), M1, 0.25); }

        private static void Fails(Action a, string field)
        {
            var ex = Assert.Throws<BridgeException>(a);
            Assert.Equal("INVALID_ARGUMENT", ex.Error.Code);
            Assert.Equal(field, ex.Details.GetString("field"));
        }

        private Drawing Line(DrawingStore s)
        {
            return Make(s, "{'chartId':'c1','kind':'line','anchors':[{'time':'" + T1 + "','price':20100.1},{'time':'" + T2 + "','price':20140}]}");
        }

        [Fact]
        public void ToolsGetTheirOwnTagCounterAndRoundedAnchors()
        {
            var s = NewStore();
            var d = Line(s);
            Assert.Equal("AB_D_0001", d.Tag);
            Assert.Equal(20100.0, d.Anchors[0].Price);   // 20100.1 → tick
            Assert.Equal("AB_D_0002", Line(s).Tag);
            Assert.Equal("AB_Z_0001", s.Create(DrawingSpec.Parse(J("{'chartId':'c1','kind':'zone','top':2,'bottom':1}")), M1, 0.25).Tag);
        }

        [Fact]
        public void WireShapeHasAnchorsAndNoTopBottom()
        {
            var o = Line(NewStore()).ToJson("c1", FakeData.Tz);
            Assert.Equal(2, o.Get("anchors").Count);
            Assert.Equal("2026-09-25T09:30:00.000-04:00", o.Get("anchors").Items[0].GetString("time"));
            Assert.False(o.Has("top"));
            Assert.False(o.Has("price"));
        }

        [Fact]
        public void TimeOnlyKindsHaveNoPriceOnTheWire()
        {
            var d = Make(NewStore(), "{'chartId':'c1','kind':'vline','anchors':[{'time':'" + T1 + "'}]}");
            Assert.False(d.ToJson("c1", FakeData.Tz).Get("anchors").Items[0].Has("price"));
        }

        [Fact]
        public void MoveTicksShiftsEveryAnchor()
        {
            var s = NewStore();
            var d = Line(s);
            var m = s.Patch(d.Tag, J("{'moveTicks':-4}"), 0.25, null).Updated;
            Assert.Equal(new[] { 20099.0, 20139.0 }, m.Anchors.Select(a => a.Price));
        }

        [Fact]
        public void PatchOneAnchor()
        {
            var s = NewStore();
            var d = Line(s);
            var m = s.Patch(d.Tag, J("{'anchors':[{'index':1,'price':20150}]}"), 0.25, null).Updated;
            Assert.Equal(20100.0, m.Anchors[0].Price);
            Assert.Equal(20150.0, m.Anchors[1].Price);
            Fails(() => s.Patch(d.Tag, J("{'anchors':[{'index':2,'price':1}]}"), 0.25, null), "anchors.index");
        }

        [Fact]
        public void ToolsRejectZoneFields()
        {
            var s = NewStore();
            var d = Line(s);
            Fails(() => s.Patch(d.Tag, J("{'top':20200}"), 0.25, null), "top");
        }

        [Fact]
        public void TimeOnlyToolCannotMoveByTicks()
        {
            var s = NewStore();
            var d = Make(s, "{'chartId':'c1','kind':'regionX','anchors':[{'time':'" + T1 + "'},{'time':'" + T2 + "'}]}");
            Fails(() => s.Patch(d.Tag, J("{'moveTicks':1}"), 0.25, null), "moveTicks");
        }

        [Fact]
        public void TextMarkerAndRatioAreKindSpecific()
        {
            var s = NewStore();
            var text = Make(s, "{'chartId':'c1','kind':'text','anchors':[{'time':'" + T1 + "','price':20100}],'text':'OR high'}");
            Assert.Equal("new label", s.Patch(text.Tag, J("{'text':'new label'}"), 0.25, null).Updated.Text);
            var rr = Make(s, "{'chartId':'c1','kind':'riskReward','anchors':[{'time':'" + T1 + "','price':20100},{'time':'" + T1 + "','price':20110}],'ratio':2}");
            Assert.Equal(3.0, s.Patch(rr.Tag, J("{'ratio':3}"), 0.25, null).Updated.Ratio);
            Fails(() => s.Patch(rr.Tag, J("{'text':'x'}"), 0.25, null), "text");
            var mk = Make(s, "{'chartId':'c1','kind':'marker','anchors':[{'time':'" + T1 + "','price':20100}],'marker':'dot'}");
            Assert.Equal("diamond", s.Patch(mk.Tag, J("{'marker':'diamond'}"), 0.25, null).Updated.Marker);
            Fails(() => s.Patch(mk.Tag, J("{'marker':'star'}"), 0.25, null), "marker");
        }

        [Fact]
        public void DeleteByKindFilterWorksForTools()
        {
            var s = NewStore();
            Line(s);
            Make(s, "{'chartId':'c1','kind':'vline','anchors':[{'time':'" + T1 + "'}]}");
            var r = s.Delete(J("{'filter':{'kind':'line'}}"), null, null);
            Assert.Equal(new[] { "AB_D_0001" }, r.Deleted);
        }

        [Fact]
        public void ToolsSurviveSaveAndLoad()
        {
            var dir = Path.Combine(Path.GetTempPath(), "ab-tools-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var s = NewStore();
                Line(s);
                Make(s, "{'chartId':'c1','kind':'riskReward','anchors':[{'time':'" + T1 + "','price':20100},{'time':'" + T1 + "','price':20110}],'ratio':2}");
                s.Save(dir);
                string warning;
                var back = DrawingStore.Load(dir, out warning, () => now);
                Assert.Null(warning);
                Assert.Equal(s.ToJson(), back.ToJson());
                Assert.Equal(2.0, back.Find("AB_D_0002").Ratio);
                Assert.Equal("AB_D_0003", Line(back).Tag);   // the counter was saved
            }
            finally { Directory.Delete(dir, true); }
        }

        [Fact]
        public void FilesFromBeforeD034StillLoad()
        {
            var old = "{\"version\":1,\"next\":{\"zone\":3,\"line\":2},\"drawings\":[]}";
            var s = DrawingStore.Parse(old, () => now);
            Assert.Equal("AB_D_0001", Line(s).Tag);
            Assert.Equal("AB_Z_0003", s.Create(DrawingSpec.Parse(J("{'chartId':'c1','kind':'zone','top':2,'bottom':1}")), M1, 0.25).Tag);
        }
    }
}
