using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AgentBridge.Core.Alerts;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using AgentBridge.Core.Wire;
using Xunit;

namespace AgentBridge.Core.Tests.Alerts
{
    /// <summary>shared/vectors/alerts: the cross rule (as trades and as bar closes) and body validation (API.md §5.9).</summary>
    public class AlertVectorTests
    {
        private static readonly DateTimeOffset Now = new DateTimeOffset(2026, 9, 25, 13, 40, 0, TimeSpan.Zero);

        private static JsonValue Doc(string file) { return BridgeJson.Parse(File.ReadAllText(Path.Combine(RepoPaths.Vectors("alerts"), file))); }

        public static IEnumerable<object[]> CrossCases() { return Doc("cross.json").Get("cases").Items.Select(c => new object[] { c.GetString("name") }); }
        public static IEnumerable<object[]> InvalidCases() { return Doc("spec.json").Get("invalid").Items.Select(c => new object[] { c.GetString("name") }); }
        public static IEnumerable<object[]> ValidCases() { return Doc("spec.json").Get("valid").Items.Select(c => new object[] { c.GetString("name") }); }

        private static JsonValue Case(string file, string list, string name) { return Doc(file).Get(list).Items.Single(c => c.GetString("name") == name); }

        private static AlertSpec Spec(JsonValue c, string on)
        {
            var body = JsonValue.NewObject()
                .Add("instrument", JsonValue.String("MNQ 12-26")).Add("condition", c.Get("condition")).Add("level", c.Get("level"))
                .Add("on", JsonValue.String(on));
            if (on == AlertSpec.OnBarClose) body.Add("period", new Period("Minute", 1).ToJson());
            return AlertSpec.Parse(body);
        }

        private static double? Start(JsonValue c) { return c.Get("start").Kind == JsonKind.Null ? (double?)null : c.GetDouble("start"); }
        private static int? Fires(JsonValue c) { return c.Get("fires").Kind == JsonKind.Null ? (int?)null : c.GetInt("fires"); }

        private static void Check(JsonValue c, AlertCreated created, Func<int, double, IList<Alert>> feed, AlertBook book)
        {
            Assert.Equal(c.Get("notes").Items.Select(n => n.StringValue).ToList(), created.Notes.ToList());
            if (c.Has("expectLevel")) Assert.Equal(c.GetDouble("expectLevel"), created.Alert.Level);
            var prices = c.Get("prices").Items.Select(p => p.NumberValue).ToList();
            int? firedAt = null;
            int count = 0;
            for (int i = 0; i < prices.Count; i++)
            {
                var fired = feed(i, prices[i]);
                count += fired.Count;
                if (fired.Count > 0 && firedAt == null)
                {
                    firedAt = i;
                    Assert.Equal(prices[i], fired[0].Price);
                    Assert.Equal(Alert.Triggered, fired[0].State);
                    Assert.Equal(Alert.ReasonTriggered, fired[0].EndedReason);
                    Assert.False(fired[0].Late);
                }
            }
            Assert.Equal(Fires(c), firedAt);
            Assert.True(count <= 1, "an alert fires at most once");
            Assert.Equal(firedAt.HasValue ? Alert.Triggered : Alert.Active, book.Find(created.Alert.AlertId).State);
        }

        [Theory]
        [MemberData(nameof(CrossCases))]
        public void CrossRuleOnTrades(string name)
        {
            var c = Case("cross.json", "cases", name);
            var book = new AlertBook(null, () => Now);
            var created = book.Create(Spec(c, AlertSpec.OnTick), c.GetDouble("tick"), Start(c), null, true);
            Check(c, created, (i, p) => book.OnPrice("MNQ 12-26", p), book);
        }

        [Theory]
        [MemberData(nameof(CrossCases))]
        public void CrossRuleOnBarCloses(string name)
        {
            var c = Case("cross.json", "cases", name);
            var book = new AlertBook(null, () => Now);
            var t0 = Now.AddMinutes(-1);
            var created = book.Create(Spec(c, AlertSpec.OnBarClose), c.GetDouble("tick"), Start(c), t0, true);
            var m1 = new Period("Minute", 1);
            Check(c, created, (i, p) => book.OnBarClose("MNQ 12-26", m1, t0.AddMinutes(i + 1), p), book);
        }

        [Theory]
        [MemberData(nameof(InvalidCases))]
        public void InvalidBodyNamesTheField(string name)
        {
            var c = Case("spec.json", "invalid", name);
            var ex = Assert.Throws<BridgeException>(() => AlertSpec.Parse(c.Get("body")));
            Assert.Equal("INVALID_ARGUMENT", ex.Error.Code);
            Assert.Equal(c.GetString("field"), ex.Details.GetString("field"));
        }

        [Theory]
        [MemberData(nameof(ValidCases))]
        public void ValidBodyParses(string name)
        {
            var c = Case("spec.json", "valid", name);
            var s = AlertSpec.Parse(c.Get("body"));
            var e = c.Get("expect");
            Assert.Equal(e.GetString("on"), s.On);
            Assert.Equal(e.Get("period").Kind == JsonKind.Null ? null : Period.FromJson(e.Get("period")), s.Period);
            Assert.Equal(e.GetBool("sound"), s.Sound);
            Assert.Equal(e.GetBool("popup"), s.Popup);
            // D-046: both parsers must produce the same canonical levelFrom (params sorted), not just accept it.
            if (e.Has("levelFrom")) Assert.Equal(JsonWriter.Serialize(e.Get("levelFrom"), false), JsonWriter.Serialize(s.LevelFrom.ToJson(), false));
            else Assert.Null(s.LevelFrom);
            Assert.Equal(e.Get("message").Kind == JsonKind.Null ? null : e.GetString("message"), s.Message);
        }

        [Fact]
        public void VectorCounts()
        {
            Assert.True(Doc("cross.json").Get("cases").Count >= 15);
            Assert.True(Doc("spec.json").Get("invalid").Count >= 15);
        }
    }
}
