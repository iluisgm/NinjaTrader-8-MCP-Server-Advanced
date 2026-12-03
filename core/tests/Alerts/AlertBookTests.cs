using System;
using System.IO;
using System.Linq;
using AgentBridge.Core.Alerts;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using AgentBridge.Core.Tests.Wire;
using AgentBridge.Core.Wire;
using Xunit;

namespace AgentBridge.Core.Tests.Alerts
{
    /// <summary>AlertBook rules of API.md §5.9 / DESIGN.md §8 / BUILD-PLAN T-091.</summary>
    public class AlertBookTests
    {
        private const string Mnq = "MNQ 12-26";
        private static readonly Period M1 = new Period("Minute", 1);
        /// <summary>Friday 2026-09-25 09:40 New York (EDT).</summary>
        private DateTimeOffset now = new DateTimeOffset(2026, 9, 25, 13, 40, 0, TimeSpan.Zero);

        private AlertBook NewBook() { return new AlertBook(null, () => now); }

        private static AlertSpec Spec(string json) { return AlertSpec.Parse(BridgeJson.Parse(json.Replace('\'', '"'))); }

        private static AlertSpec Above(double level = 20150, string extra = "")
        {
            return Spec("{'instrument':'MNQ 12-26','condition':'crossAbove','level':" + level + extra + "}");
        }

        private static BridgeException Fails(Action a, string code, string field = null)
        {
            var ex = Assert.Throws<BridgeException>(a);
            Assert.Equal(code, ex.Error.Code);
            if (field != null) Assert.Equal(field, ex.Details.GetString("field"));
            return ex;
        }

        // ---- create ----

        [Fact]
        public void IdsCountUpAndTheLevelIsRounded()
        {
            var b = NewBook();
            var a1 = b.Create(Above(20150.1), 0.25, 20140, null, true).Alert;
            var a2 = b.Create(Above(), 0.25, 20140, null, true).Alert;
            Assert.Equal("a_0001", a1.AlertId);
            Assert.Equal("a_0002", a2.AlertId);
            Assert.Equal(20150.0, a1.Level);
            Assert.Equal(Alert.Active, a1.State);
            Assert.Equal(now, a1.CreatedAt);
        }

        [Fact]
        public void DefaultExpiryIsTheNext1600NewYork()
        {
            var b = NewBook();
            Assert.Equal(new DateTimeOffset(2026, 9, 25, 20, 0, 0, TimeSpan.Zero), b.Create(Above(), 0.25, null, null, true).Alert.ExpiresAt);
            now = new DateTimeOffset(2026, 9, 25, 21, 30, 0, TimeSpan.Zero);   // 17:30 New York: inside the no-trade window
            Assert.Equal(new DateTimeOffset(2026, 9, 26, 20, 0, 0, TimeSpan.Zero), b.Create(Above(), 0.25, null, null, true).Alert.ExpiresAt);
        }

        [Fact]
        public void ExpiresAtMustBeFutureAndAtMostSevenDays()
        {
            var b = NewBook();
            Fails(() => b.Create(Above(20150, ",'expiresAt':'2026-09-25T09:39:00.000-04:00'"), 0.25, null, null, true), "INVALID_ARGUMENT", "expiresAt");
            Fails(() => b.Create(Above(20150, ",'expiresAt':'2026-10-02T09:41:00.000-04:00'"), 0.25, null, null, true), "INVALID_ARGUMENT", "expiresAt");
            var ok = b.Create(Above(20150, ",'expiresAt':'2026-10-02T09:40:00.000-04:00'"), 0.25, null, null, true).Alert;
            Assert.Equal(now.AddDays(7), ok.ExpiresAt);
        }

        [Fact]
        public void AHundredActiveAlertsAtMost()
        {
            var b = NewBook();
            for (int i = 0; i < AlertBook.MaxActive; i++) b.Create(Above(), 0.25, null, null, true);
            Fails(() => b.Create(Above(), 0.25, null, null, true), "LIMIT_EXCEEDED");
            b.Remove("a_0001", Alert.ReasonRemovedByAgent);
            b.Create(Above(), 0.25, null, null, true);
            Assert.Equal(AlertBook.MaxActive, b.ActiveCount);
        }

        [Fact]
        public void NoFeedGivesTheNoteAndWatchingFalse()
        {
            var b = NewBook();
            var r = b.Create(Above(), 0.25, null, null, false);
            Assert.Equal(new[] { AlertBook.NoteNoPriceSource }, r.Notes.ToArray());
            Assert.False(r.Alert.Watching);
            b.SetWatching(Mnq, null, true);
            Assert.True(b.Find("a_0001").Watching);
            b.SetWatching(Mnq, M1, false);   // bar-close feeds do not touch tick alerts
            Assert.True(b.Find("a_0001").Watching);
        }

        [Fact]
        public void BarCloseWatchingFollowsItsPeriod()
        {
            var b = NewBook();
            b.Create(Spec("{'instrument':'MNQ 12-26','condition':'cross','level':20150,'on':'barClose','period':{'type':'Minute','value':1}}"), 0.25, null, null, false);
            b.SetWatching(Mnq, new Period("Minute", 5), true);
            Assert.False(b.Find("a_0001").Watching);
            b.SetWatching(Mnq, M1, true);
            Assert.True(b.Find("a_0001").Watching);
        }

        // ---- evaluate ----

        [Fact]
        public void OtherInstrumentsAndOtherPeriodsDoNotCount()
        {
            var b = NewBook();
            b.Create(Above(), 0.25, 20140, null, true);
            b.Create(Spec("{'instrument':'MNQ 12-26','condition':'crossAbove','level':20150,'on':'barClose','period':{'type':'Minute','value':1}}"), 0.25, 20140, now, true);
            Assert.Empty(b.OnPrice("MES 12-26", 20160));
            Assert.Empty(b.OnBarClose(Mnq, new Period("Minute", 5), now.AddMinutes(5), 20160));
            Assert.Equal(new[] { "a_0001" }, b.OnPrice(Mnq, 20160).Select(a => a.AlertId).ToArray());
            Assert.Equal(new[] { "a_0002" }, b.OnBarClose(Mnq, M1, now.AddMinutes(1), 20160).Select(a => a.AlertId).ToArray());
        }

        [Fact]
        public void ABarIsEvaluatedOnceAndOlderBarsAreSkipped()
        {
            var b = NewBook();
            b.Create(Spec("{'instrument':'MNQ 12-26','condition':'crossAbove','level':20150,'on':'barClose','period':{'type':'Minute','value':1}}"), 0.25, 20140, now, true);
            Assert.Empty(b.OnBarClose(Mnq, M1, now, 20160));                 // the bar known at creation (second chart)
            Assert.Empty(b.OnBarClose(Mnq, M1, now.AddMinutes(-1), 20160));  // an older bar
            Assert.Single(b.OnBarClose(Mnq, M1, now.AddMinutes(1), 20160));
            Assert.Empty(b.OnBarClose(Mnq, M1, now.AddMinutes(1), 20160));   // same bar from a second chart
        }

        [Fact]
        public void TriggeredAlertHasPriceTimeAndEventData()
        {
            var b = NewBook();
            b.Create(Above(20150, ",'message':'Back above the open'"), 0.25, 20140, null, true);
            now = now.AddSeconds(30);
            var a = b.OnPrice(Mnq, 20150.25).Single();
            Assert.Equal(Alert.Triggered, a.State);
            Assert.Equal(now, a.EndedAt);
            Assert.Equal(20150.25, a.Price);
            Assert.False(a.Watching);
            var e = a.TriggeredEventData();
            Assert.Equal(new[] { "alertId", "kind", "instrument", "condition", "level", "levelFrom", "on", "period", "price", "late", "message" }, e.Properties.Select(p => p.Key).ToArray());
            Assert.Equal("Back above the open", e.GetString("message"));
        }

        // ---- remove, expire, list ----

        [Fact]
        public void RemoveEndsAnActiveAlertAndLeavesAnEndedOne()
        {
            var b = NewBook();
            b.Create(Above(), 0.25, 20140, null, true);
            var r = b.Remove("a_0001", Alert.ReasonRemovedByAgent);
            Assert.Equal(Alert.Removed, r.State);
            Assert.Equal("REMOVED_BY_AGENT", r.EndedReason);
            Assert.Equal(now, r.EndedAt);
            Assert.Empty(b.OnPrice(Mnq, 20160));   // a removed alert never fires
            now = now.AddMinutes(1);
            var again = b.Remove("a_0001", Alert.ReasonRemovedInWindow);
            Assert.Equal("REMOVED_BY_AGENT", again.EndedReason);
            Assert.Equal(now.AddMinutes(-1), again.EndedAt);
            var ex = Fails(() => b.Remove("a_0099", Alert.ReasonRemovedByAgent), "ALERT_NOT_FOUND");
            Assert.Equal(404, ex.Error.Status);
        }

        [Fact]
        public void AnExpiredAlertNeverFiresAndIsReportedOnce()
        {
            var b = NewBook();
            var a = b.Create(Above(20150, ",'expiresAt':'2026-09-25T09:45:00.000-04:00'"), 0.25, 20140, null, true).Alert;
            now = now.AddMinutes(5);
            Assert.Empty(b.OnPrice(Mnq, 20160));
            var ended = b.Find(a.AlertId);
            Assert.Equal(Alert.Expired, ended.State);
            Assert.Equal("EXPIRED", ended.EndedReason);
            Assert.Equal(a.ExpiresAt, ended.EndedAt);
            Assert.Single(b.Expire());
            Assert.Empty(b.Expire());
        }

        [Fact]
        public void ListActiveOrAllOfTheLast24Hours()
        {
            var b = NewBook();
            b.Create(Above(), 0.25, 20140, null, true);
            b.Create(Above(20200), 0.25, 20140, null, true);
            b.Remove("a_0001", Alert.ReasonRemovedByAgent);
            Assert.Equal(new[] { "a_0002" }, b.List(null).Select(a => a.AlertId).ToArray());
            Assert.Equal(new[] { "a_0001", "a_0002" }, b.List("all").Select(a => a.AlertId).ToArray());
            now = now.AddHours(25);   // a_0002 expired at 16:00 the same day, a_0001 ended 25 h ago
            Assert.Empty(b.List("active"));
            Assert.Equal(new[] { "a_0002" }, b.List("all").Select(a => a.AlertId).ToArray());
            Fails(() => b.List("ended"), "INVALID_ARGUMENT", "state");
        }

        // ---- persistence and restart (late) ----

        [Fact]
        public void SaveLoadKeepsEverythingAndResumes()
        {
            var dir = Path.Combine(Path.GetTempPath(), "ab-alerts-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var b = NewBook();
                b.Create(Above(20150, ",'message':'m','sound':false"), 0.25, 20140, null, true);                          // a_0001: below, waits for up
                b.Create(Spec("{'instrument':'MNQ 12-26','condition':'crossBelow','level':20100,'on':'barClose','period':{'type':'Minute','value':1}}"), 0.25, 20120, now, true);
                b.Create(Above(20300), 0.25, 20140, null, true);                                                        // a_0003
                b.Remove("a_0003", Alert.ReasonRemovedByAgent);
                b.Save(dir);

                string warning;
                var l = AlertBook.Load(dir, out warning, null, () => now);
                Assert.Null(warning);
                Assert.Equal(b.ToJson(), l.ToJson());
                Assert.All(l.List("active"), a => Assert.False(a.Watching));
                Assert.Equal("a_0004", l.Create(Above(), 0.25, null, null, true).Alert.AlertId);

                // a_0001 crossed while NinjaTrader was closed: the first price fires it, late.
                var fired = l.OnPrice(Mnq, 20155).Single(a => a.AlertId == "a_0001");
                Assert.True(fired.Late);
                // a_0002: first bar after the restart does not cross, a later one does: not late.
                Assert.Empty(l.OnBarClose(Mnq, M1, now.AddMinutes(1), 20110));
                var later = l.OnBarClose(Mnq, M1, now.AddMinutes(2), 20099.5).Single();
                Assert.False(later.Late);
                Assert.Equal(20099.5, later.Price);
            }
            finally { Directory.Delete(dir, true); }
        }

        [Fact]
        public void PopupSurvivesSaveAndOldFilesLoadWithoutIt()
        {
            var b = NewBook();
            b.Create(Above(20150, ",'popup':true"), 0.25, 20140, null, true);   // a_0001
            b.Create(Above(20300), 0.25, 20140, null, true);                   // a_0002
            var text = b.ToJson();
            var l = AlertBook.Parse(text, null, () => now);
            Assert.True(l.Find("a_0001").Popup);
            Assert.False(l.Find("a_0002").Popup);

            // alerts.json written before D-045 has no "popup": it loads as false.
            var old = AlertBook.Parse(text.Replace("\"popup\": true,", "").Replace("\"popup\": false,", ""), null, () => now);
            Assert.False(old.Find("a_0001").Popup);
            Assert.DoesNotContain("popup", text.Replace("\"popup\": true,", "").Replace("\"popup\": false,", ""));
        }

        [Fact]
        public void AlertsEndedMoreThanSevenDaysAgoArePrunedOnSave()
        {
            var dir = Path.Combine(Path.GetTempPath(), "ab-alerts-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var b = NewBook();
                b.Create(Above(), 0.25, null, null, true);
                b.Remove("a_0001", Alert.ReasonRemovedByAgent);
                now = now.AddDays(7).AddMinutes(1);
                b.Create(Above(), 0.25, null, null, true);
                b.Save(dir);
                string warning;
                Assert.Equal(new[] { "a_0002" }, AlertBook.Load(dir, out warning, null, () => now).List("all").Select(a => a.AlertId).ToArray());
            }
            finally { Directory.Delete(dir, true); }
        }

        [Fact]
        public void ACorruptFileIsRenamedAndTheBookStartsEmpty()
        {
            var dir = Path.Combine(Path.GetTempPath(), "ab-alerts-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                File.WriteAllText(Path.Combine(dir, AlertBook.FileName), "{ \"version\": 1, \"next\": 1, \"alerts\": [ { \"alertId\": 5 } ] }");
                string warning;
                var b = AlertBook.Load(dir, out warning, null, () => now);
                Assert.Equal(0, b.ActiveCount);
                Assert.Contains("alerts.corrupt-", warning);
                Assert.False(File.Exists(Path.Combine(dir, AlertBook.FileName)));
                Assert.Single(Directory.GetFiles(dir, "alerts.corrupt-*.json"));
            }
            finally { Directory.Delete(dir, true); }
        }

        [Fact]
        public void WireShapeMatchesApiDoc()
        {
            var b = NewBook();
            var r = b.Create(Above(20150, ",'message':'Back above the open'"), 0.25, 20151, null, true);
            var j = r.ToJson(FakeData.Tz);
            Assert.Equal(new[] { "alert", "notes" }, j.Properties.Select(p => p.Key).ToArray());
            Assert.Equal(new[] { "alertId", "kind", "instrument", "condition", "level", "levelFrom", "levelAt", "on", "period", "message", "sound", "popup", "state", "watching",
                "notWatchingReason", "createdAt", "expiresAt", "endedAt", "endedReason", "price", "late" }, j.Get("alert").Properties.Select(p => p.Key).ToArray());
            Assert.Equal("2026-09-25T16:00:00.000-04:00", j.Get("alert").GetString("expiresAt"));
            Assert.Equal(new[] { "PRICE_ALREADY_ABOVE" }, j.Get("notes").Items.Select(n => n.StringValue).ToArray());
        }
    }
}
