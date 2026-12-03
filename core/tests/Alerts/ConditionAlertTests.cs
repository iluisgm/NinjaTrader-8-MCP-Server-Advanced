using System;
using System.Linq;
using AgentBridge.Core.Alerts;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using AgentBridge.Core.Tests.Wire;
using AgentBridge.Core.Wire;
using Xunit;

namespace AgentBridge.Core.Tests.Alerts
{
    /// <summary>D-047 (T-130): condition alerts in the book: once, errors mean not watching, stored, own wire shape.</summary>
    public class ConditionAlertTests
    {
        private const string Mnq = "MNQ 12-26";
        private static readonly Period M5 = new Period("Minute", 5);
        private DateTimeOffset now = new DateTimeOffset(2026, 9, 25, 13, 40, 0, TimeSpan.Zero);
        private static readonly DateTimeOffset Bar1 = new DateTimeOffset(2026, 9, 25, 13, 45, 0, TimeSpan.Zero);
        private const string CloseAboveVwap = "{'close':'above','level':{'indicator':'VWAP','plot':'PlotVWAP'}}";

        private AlertBook NewBook() { return new AlertBook(null, () => now); }

        private static ConditionAlertSpec Spec(string when = CloseAboveVwap, string extra = "", string chartInstrument = Mnq)
        {
            var s = ConditionAlertSpec.Parse(BridgeJson.Parse(("{'instrument':'MNQ 12-26','chartId':'c2','when':" + when + extra + "}").Replace('\'', '"')));
            s.ChartInstrument = chartInstrument;
            s.ChartPeriod = M5;
            return s;
        }

        [Theory]
        [InlineData("{'instrument':'MNQ 12-26','chartId':'c2'}", "when")]
        [InlineData("{'instrument':'MNQ 12-26','chartId':'chart2','when':{'close':'above','level':1}}", "chartId")]
        [InlineData("{'instrument':'MNQ 12-26','chartId':'c2','when':{'close':'above','level':1},'repeat':true}", "repeat")]
        [InlineData("{'instrument':'MNQ 12-26','chartId':'c2','when':{'close':'above','level':{'stepBar':'high'}}}", "when.level")]
        [InlineData("{'instrument':'MNQ 12-26','chartId':'c2','when':{'close':'sideways','level':1}}", "when.close")]
        public void ABadBodyNamesTheField(string body, string field)
        {
            var ex = Assert.Throws<BridgeException>(() => ConditionAlertSpec.Parse(BridgeJson.Parse(body.Replace('\'', '"'))));
            Assert.Equal("INVALID_ARGUMENT", ex.Error.Code);
            Assert.Equal(field, ex.Details.GetString("field"));
        }

        [Fact]
        public void CreatedWithItsOwnWireShape()
        {
            var b = NewBook();
            Assert.Throws<BridgeException>(() => b.CreateCondition(Spec(chartInstrument: "ES 12-26"), true));
            var a = b.CreateCondition(Spec(extra: ",'message':'5m close above VWAP','popup':true"), true);
            Assert.Equal("a_0001", a.AlertId);
            Assert.True(a.Watching);
            var j = a.ToJson(FakeData.Tz);
            Assert.Equal(new[] { "alertId", "kind", "instrument", "when", "chart", "message", "sound", "popup", "state", "watching", "notWatchingReason",
                "lastCheck", "createdAt", "expiresAt", "endedAt", "endedReason", "barTime", "late" }, j.Properties.Select(p => p.Key).ToArray());
            Assert.Equal("condition", j.GetString("kind"));
            Assert.Equal("5 Minute", Period.FromJson(j.Get("chart").Get("period")).ToText());
            Assert.True(b.HasConditionAlerts(Mnq, M5));
            Assert.False(b.HasConditionAlerts(Mnq, new Period("Minute", 1)));
        }

        [Fact]
        public void TrueFiresOnceOnThatBar()
        {
            var b = NewBook();
            b.CreateCondition(Spec(), true);
            Assert.Empty(b.OnConditionBar(Mnq, M5, Bar1, a => ConditionOutcome.Of(false, "close under VWAP")));
            Assert.Equal("close under VWAP", b.Find("a_0001").CheckNote);
            var fired = b.OnConditionBar(Mnq, M5, Bar1.AddMinutes(5), a => ConditionOutcome.Of(true)).Single();
            Assert.Equal(Alert.Triggered, fired.State);
            Assert.Equal(Bar1.AddMinutes(5), fired.BarTime);
            Assert.Empty(b.OnConditionBar(Mnq, M5, Bar1.AddMinutes(10), a => ConditionOutcome.Of(true)));   // once
            var e = fired.TriggeredEventData();
            Assert.Equal(new[] { "alertId", "kind", "instrument", "when", "period", "barTime", "late", "message" }, e.Properties.Select(p => p.Key).ToArray());
        }

        [Fact]
        public void AnErrorMeansNotWatchingNeverFiresNeverEnds()
        {
            var b = NewBook();
            b.CreateCondition(Spec(), true);
            b.OnConditionBar(Mnq, M5, Bar1, a => ConditionOutcome.Error("LEVEL_MISSING", "VWAP.PlotVWAP: no indicator VWAP."));
            var x = b.Find("a_0001");
            Assert.Equal(Alert.Active, x.State);
            Assert.False(x.Watching);
            Assert.Equal("LEVEL_MISSING", x.NotWatchingReason);
            b.SetWatching(Mnq, M5, true);                                          // the feed is fine; the error stays
            Assert.Equal("LEVEL_MISSING", b.Find("a_0001").NotWatchingReason);
            b.OnConditionBar(Mnq, M5, Bar1.AddMinutes(5), a => ConditionOutcome.Of(false));
            Assert.True(b.Find("a_0001").Watching);
            b.OnConditionBar(Mnq, M5, Bar1.AddMinutes(10), a => { throw new InvalidOperationException("boom"); });
            Assert.Equal("EVAL_ERROR", b.Find("a_0001").NotWatchingReason);
        }

        [Fact]
        public void SameBarTwiceAndPriceBarsAreSeparate()
        {
            var b = NewBook();
            b.CreateCondition(Spec(), true);
            int calls = 0;
            b.OnConditionBar(Mnq, M5, Bar1, a => { calls++; return ConditionOutcome.Of(false); });
            b.OnConditionBar(Mnq, M5, Bar1, a => { calls++; return ConditionOutcome.Of(true); });   // a second chart of the series
            Assert.Equal(1, calls);
            Assert.Empty(b.OnBarClose(Mnq, M5, Bar1.AddMinutes(5), 99999));                         // the price path ignores it
            Assert.Equal(Alert.Active, b.Find("a_0001").State);
        }

        [Fact]
        public void TheEvaluationRunsWithoutTheBookLock()
        {
            // A slow adapter must not hold up price alerts: another thread can use the book while a condition is judged.
            var b = NewBook();
            b.CreateCondition(Spec(), true);
            bool otherThreadGotIn = false;
            b.OnConditionBar(Mnq, M5, Bar1, a =>
            {
                var t = System.Threading.Tasks.Task.Run(() => b.List("active"));
                otherThreadGotIn = t.Wait(TimeSpan.FromSeconds(2));
                return ConditionOutcome.Of(false);
            });
            Assert.True(otherThreadGotIn);
        }

        [Fact]
        public void StoredAndLoaded()
        {
            var b = NewBook();
            b.CreateCondition(Spec("{'sequence':[{'reject':'from_above','level':{'indicator':'EMA','plot':'EMA'}},{'close':'above','level':{'stepBar':'high'}}],'within':3}"), true);
            b.Create(AlertSpec.Parse(BridgeJson.Parse("{\"instrument\":\"MNQ 12-26\",\"condition\":\"cross\",\"level\":20100}")), 0.25, 20090, null, true);
            var l = AlertBook.Parse(b.ToJson(), null, () => now);
            var a = l.Find("a_0001");
            Assert.Equal(Alert.KindCondition, a.Kind);
            Assert.Equal("c2", a.ChartId);
            Assert.Equal(JsonWriter.Serialize(b.Find("a_0001").When.ToJson(), false), JsonWriter.Serialize(a.When.ToJson(), false));
            Assert.Equal(Alert.KindPrice, l.Find("a_0002").Kind);
            // A file written before D-047 has no "kind": price alerts.
            var old = AlertBook.Parse(b.ToJson().Replace("\"kind\": \"price\",", ""), null, () => now);
            Assert.Equal(Alert.KindPrice, old.Find("a_0002").Kind);
        }
    }
}
