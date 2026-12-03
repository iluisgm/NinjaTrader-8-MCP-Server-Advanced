using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using AgentBridge.Core.Config;
using AgentBridge.Core.Json;
using AgentBridge.Core.Plans;
using AgentBridge.Core.Plans.Manage;
using AgentBridge.Core.Tests.Wire;
using AgentBridge.Core.Wire;
using Xunit;

namespace AgentBridge.Core.Tests.Plans
{
    /// <summary>
    /// T-139, PLANS.md §5.2 A13 and D-016: a plan keeps the chart it was written for. The draft stores the chart the bridge
    /// read (a fresh read for every draft the agent sends; the entry's chart only for the management plan the bridge itself
    /// creates at a fill); a record from another load of the bridge is refused; A13 runs last at Arm, Continue and the trade's
    /// management plan; the same comparison ends an armed plan whose chart is lost (cancelled HOST_CHART_LOST) before a bar is
    /// judged and before an order; older plans.json files load. Clock: Friday 2026-09-25 09:40 New York.
    /// </summary>
    public class HostChartTests
    {
        private DateTimeOffset now = Ny(9, 40);
        private static DateTimeOffset Ny(int h, int m) { return new DateTimeOffset(2026, 9, 25, h, m, 0, TimeSpan.FromHours(-4)); }

        private PlanStore NewStore() { return new PlanStore(null, () => now); }

        /// <summary>The chart ids the world knows, as the AddOn's chart registry would show them now.</summary>
        private sealed class World : IArmWorld
        {
            public readonly Dictionary<string, HostChartReading> Charts = new Dictionary<string, HostChartReading>();
            public bool InstrumentExists(string n) { return n == "MNQ 12-26"; }
            public string AccountKind(string a) { return a == "Sim101" ? "sim" : null; }
            public string HostChartProblem(string id, string inst) { return null; }
            public bool DrawingExists(string tag) { return true; }
            public bool AccountConnected(string a) { return true; }
            public bool HostChartLive(string id) { return true; }
            public HostChartReading ReadHostChart(string id) { HostChartReading r; return Charts.TryGetValue(id, out r) ? r : HostChartReading.Of(HostChartStatus.NotOpen); }
        }

        private static HostChartReading Minute(int n, string instrument = "MNQ 12-26") { return HostChartReading.Ready(instrument, new Period("Minute", n)); }

        private static World OneChart(HostChartReading c5) { var w = new World(); w.Charts["c5"] = c5; return w; }

        /// <summary>The live hook the AddOn gives the store: the real ArmChecks.Live over this world.</summary>
        private static Func<Plan, string> Hook(PlanStore s, World w) { return p => ArmChecks.Live(p, w, BridgeConfig.Defaults(), null, s.Find); }

        private static PlanDraft Parse(string body)
        {
            var r = PlanParser.Parse(BridgeJson.Parse(body.Replace('\'', '"')));
            Assert.True(r.Ok, string.Join("; ", r.Issues));
            return r.Draft;
        }

        private const string TradeBody = "{ 'name': 'Long 1, +2, out', 'account': 'Sim101', 'instrument': 'MNQ 12-26', 'hostChartId': 'c5', 'intent': 'entry', "
            + "'side': 'long', 'expectedPosition': { 'side': 'flat' }, 'trigger': { 'condition': { 'time': { 'from': '09:30', 'to': '11:00' } } }, "
            + "'entry': { 'type': 'market' }, 'stop': { 'type': 'bar_extreme', 'bar': { 'extreme_of_last': 5 }, 'extreme': 'auto', 'offsetTicks': 2, 'minTicks': 8 }, "
            + "'sizing': { 'mode': 'risk', 'riskUsd': 120, 'maxQty': 1 }, 'maxRiskUsd': 120, 'maxQty': 3, "
            + "'manage': { 'rules': [ { 'scale_in': { 'qty': 2 }, 'after': { 'bars_since_entry': 1 } }, { 'exit_all': {}, 'after': { 'bars_since_entry': 3 } } ] } }";

        /// <summary>An entry plan with no management of its own, on chart <paramref name="chart"/>.</summary>
        private static string EntryBody(string chart = "c5")
        {
            return "{ 'name': 'Long above 20000', 'account': 'Sim101', 'instrument': 'MNQ 12-26', 'hostChartId': '" + chart + "', 'intent': 'entry', 'side': 'long', "
                + "'expectedPosition': { 'side': 'flat' }, 'trigger': { 'condition': { 'time': { 'from': '09:30', 'to': '11:00' } } }, 'entry': { 'type': 'market' }, "
                + "'stop': { 'type': 'bar_extreme', 'bar': { 'extreme_of_last': 5 }, 'extreme': 'auto', 'offsetTicks': 2, 'minTicks': 8 }, "
                + "'sizing': { 'mode': 'risk', 'riskUsd': 120 }, 'maxRiskUsd': 120, 'maxQty': 3 }";
        }

        private static string ScaleOutBody(string parent, string chart)
        {
            return "{ 'name': 'Trim 1', 'account': 'Sim101', 'instrument': 'MNQ 12-26', 'hostChartId': '" + chart + "', 'intent': 'scale_out', 'side': 'long', "
                + "'parentPlanId': '" + parent + "', 'expectedPosition': { 'side': 'long', 'qty': 2 }, "
                + "'trigger': { 'condition': { 'touch': 'at_or_above', 'level': { 'r': 1 } } }, 'exit': { 'qty': 1 }, 'maxQty': 1 }";
        }

        private static string ManageBody(string parent, string chart)
        {
            return "{ 'name': 'Manage the long', 'intent': 'manage', 'parentPlanId': '" + parent + "', 'hostChartId': '" + chart + "', "
                + "'expectedPosition': { 'side': 'long', 'qty': 2 }, 'rules': [ { 'breakeven': {} } ] }";
        }

        private Plan Filled(PlanStore s, Plan entry)
        {
            Assert.True(s.Arm(entry.PlanId, entry.Revision, entry.Hash, now, p => null).Ok);
            s.MarkTriggered(entry.PlanId);
            return s.MarkFilled(entry.PlanId, new PlanResult { FilledQty = 1, AvgFillPrice = 20000, StopPrice = 19990 });
        }

        // ---- HostChartRef ----

        [Fact]
        public void TheChartComparesByTextAndByPeriodNotByReference()
        {
            var a = new HostChartRef(new string("MNQ 12-26".ToCharArray()), new Period("Minute", 1));
            var b = new HostChartRef("MNQ " + "12-26", new Period("Minute", 1));
            Assert.False(ReferenceEquals(a.Instrument, b.Instrument));
            Assert.Equal(a, b);
            Assert.Equal(a.GetHashCode(), b.GetHashCode());
            Assert.NotEqual(a, new HostChartRef("MNQ 12-26", new Period("Minute", 2)));
            Assert.NotEqual(a, new HostChartRef("MNQ 12-26", new Period("Second", 1)));
            Assert.NotEqual(a, new HostChartRef("mnq 12-26", new Period("Minute", 1)));
            Assert.Equal("MNQ 12-26 · 1 Minute", a.Describe());
            Assert.Throws<ArgumentException>(() => new HostChartRef("", new Period("Minute", 1)));
            Assert.Throws<ArgumentNullException>(() => new HostChartRef("MNQ 12-26", null));
        }

        [Fact]
        public void TheChartIsInstrumentAndPeriodOnTheWire()
        {
            Assert.Equal("{\"instrument\":\"MNQ 12-26\",\"period\":{\"type\":\"Minute\",\"value\":1}}",
                JsonWriter.Serialize(new HostChartRef("MNQ 12-26", new Period("Minute", 1)).ToJson(), false));
            // The load it was taken in is in memory only: an earlier load's record writes the same JSON.
            Assert.Equal(JsonWriter.Serialize(new HostChartRef("MNQ 12-26", new Period("Minute", 1)).ToJson(), false),
                JsonWriter.Serialize(HostChartRef.FromEarlierLoad("MNQ 12-26", new Period("Minute", 1)).ToJson(), false));
        }

        // ---- A13 itself: the shared cases (also run by the TypeScript fake bridge) ----

        private static JsonValue Vector() { return BridgeJson.Parse(File.ReadAllText(Path.Combine(RepoPaths.Vectors("host-chart"), "a13.json"))); }

        public static IEnumerable<object[]> CaseNames() { return Vector().Get("cases").Items.Select(c => new object[] { c.GetString("name") }); }

        /// <summary>The recorded chart of a case: null, a record of this load, or (writtenInThisLoad false) one from before a restart.</summary>
        private static HostChartRef WrittenOf(JsonValue c)
        {
            var v = c.Get("written");
            if (v.Kind == JsonKind.Null) return null;
            var period = Period.FromJson(v.Get("period"));
            bool thisLoad = !c.Has("writtenInThisLoad") || c.GetBool("writtenInThisLoad");
            return thisLoad ? new HostChartRef(v.GetString("instrument"), period) : HostChartRef.FromEarlierLoad(v.GetString("instrument"), period);
        }

        private static HostChartReading ReadingOf(JsonValue v)
        {
            switch (v.GetString("status"))
            {
                case "ready":
                    var period = v.Get("period");
                    return HostChartReading.Ready(v.Get("instrument").Kind == JsonKind.Null ? null : v.GetString("instrument"), period.Kind == JsonKind.Null ? null : Period.FromJson(period));
                case "notOpen": return HostChartReading.Of(HostChartStatus.NotOpen);
                case "helperNotReady": return HostChartReading.Of(HostChartStatus.HelperNotReady);
                case "unreadable": return HostChartReading.Of(HostChartStatus.Unreadable);
                default: throw new InvalidOperationException(v.GetString("status"));
            }
        }

        [Theory]
        [MemberData(nameof(CaseNames))]
        public void A13GivesTheSharedAnswerAndTheRunTimeCheckTheSharedReason(string name)
        {
            var c = Vector().Get("cases").Items.Single(x => x.GetString("name") == name);
            var plan = new Plan { PlanId = "p_0001", State = PlanState.Draft, Draft = Parse(EntryBody(c.GetString("chartId"))), HostChart = WrittenOf(c) };
            var world = new World();
            world.Charts[c.GetString("chartId")] = ReadingOf(c.Get("now"));
            var v = HostChartCheck.Run(plan, world);
            var e = c.Get("expected");
            Assert.Equal(e.GetBool("passed"), v.Passed);
            Assert.Equal(e.Get("code").Kind == JsonKind.Null ? null : e.GetString("code"), v.Code);
            Assert.Equal(e.Get("reason").Kind == JsonKind.Null ? null : e.GetString("reason"), v.Reason);
            Assert.Equal(e.GetString("detail"), v.Detail);
            // D-016 at run time: the same comparison; null while the plan still watches its chart, else the sentence for the alert.
            Assert.Equal(c.Get("lost").Kind == JsonKind.Null ? null : c.GetString("lost"), HostChartCheck.LostReason(plan, world));
            Assert.Equal(v.Passed, HostChartCheck.LostReason(plan, world) == null);   // lost exactly when A13 refuses
        }

        [Fact]
        public void TheSharedCasesCoverEveryRefusalA13Has()
        {
            var names = Vector().Get("cases").Items.Select(c => c.GetString("name")).ToList();
            Assert.True(names.Count >= 14, string.Join(", ", names));
            Assert.Equal(names.Count, names.Distinct().Count());
            Assert.Contains(Vector().Get("cases").Items, c => c.Has("writtenInThisLoad") && !c.GetBool("writtenInThisLoad"));   // the restart case is there
        }

        [Fact]
        public void A13RefusesTheOlderPlanWithoutAChartAndTheCodesAreStable()
        {
            Assert.Equal("HOST_CHART_CHANGED", HostChartCheck.Changed);
            Assert.Equal("HOST_CHART_UNKNOWN", HostChartCheck.Unknown);
            var older = new Plan { PlanId = "p_0001", State = PlanState.Draft, Draft = Parse(EntryBody()) };
            var v = HostChartCheck.Run(older, OneChart(Minute(1)));
            Assert.Equal((false, "HOST_CHART_UNKNOWN"), (v.Passed, v.Code));
        }

        [Fact]
        public void ANullReadingIsTreatedAsUnreadable()
        {
            var plan = new Plan { PlanId = "p_0001", State = PlanState.Draft, Draft = Parse(EntryBody()), HostChart = new HostChartRef("MNQ 12-26", new Period("Minute", 1)) };
            var v = HostChartCheck.Run(plan, new NullWorld());
            Assert.Equal((false, "HOST_CHART_CHANGED"), (v.Passed, v.Code));
            Assert.EndsWith("c5 cannot be read now: redraft", v.Reason);
            Assert.EndsWith("c5 cannot be read now", HostChartCheck.LostReason(plan, new NullWorld()));
        }

        [Fact]
        public void AnythingButAReadyChartThatMatchesIsRefusedEvenAnUnknownStatus()
        {
            var plan = new Plan { PlanId = "p_0001", State = PlanState.Draft, Draft = Parse(EntryBody()), HostChart = new HostChartRef("MNQ 12-26", new Period("Minute", 1)) };
            var odd = new HostChartReading { Status = (HostChartStatus)99, Instrument = "MNQ 12-26", Period = new Period("Minute", 1) };   // matches, but is not Ready
            var v = HostChartCheck.Run(plan, OneChart(odd));
            Assert.Equal((false, "HOST_CHART_CHANGED"), (v.Passed, v.Code));
            Assert.EndsWith("c5 cannot be read now: redraft", v.Reason);
            Assert.NotNull(HostChartCheck.LostReason(plan, OneChart(odd)));
        }

        private sealed class NullWorld : IHostChartWorld { public HostChartReading ReadHostChart(string id) { return null; } }

        // ---- a record from another load of the bridge: chart ids restart with every load ----

        [Fact]
        public void ARecordKnowsTheLoadItWasTakenInAndOnlyAnEarlierOneIsNotThisLoad()
        {
            Assert.True(new HostChartRef("MNQ 12-26", new Period("Minute", 1)).FromThisLoad);
            Assert.True(HostChartCheck.Record(OneChart(Minute(1)), "c5").FromThisLoad);
            var earlier = HostChartRef.FromEarlierLoad("MNQ 12-26", new Period("Minute", 1));
            Assert.False(earlier.FromThisLoad);
            Assert.Equal(new HostChartRef("MNQ 12-26", new Period("Minute", 1)), earlier);                  // the same chart by value: only the load differs
        }

        [Fact]
        public void ARecordFromBeforeARestartIsRefusedWhateverTheChartShowsNow()
        {
            // Two charts with the same instrument and period can swap ids after an install: c5 now shows exactly what the record says,
            // and that proves nothing, because the record's "c5" was numbered by another load.
            var plan = new Plan { PlanId = "p_0001", State = PlanState.Draft, Draft = Parse(EntryBody()), HostChart = HostChartRef.FromEarlierLoad("MNQ 12-26", new Period("Minute", 1)) };
            var v = HostChartCheck.Run(plan, OneChart(Minute(1)));
            Assert.Equal((false, "HOST_CHART_UNKNOWN"), (v.Passed, v.Code));
            Assert.Equal("the bridge restarted since this plan was written: redraft", v.Reason);
            Assert.Equal(HostChartCheck.RestartedReason, v.Reason);
            Assert.Equal("the bridge restarted since this plan was written", HostChartCheck.LostReason(plan, OneChart(Minute(1))));
        }

        [Fact]
        public void EveryDraftLoadedFromPlansJsonMustBeRedraftedAndARedraftArmsAgain()
        {
            var s = NewStore();
            var w = OneChart(Minute(1));
            var p = s.CreateDraft(Parse(EntryBody()), HostChartCheck.Record(w, "c5"));
            Assert.True(s.Find(p.PlanId).HostChart.FromThisLoad);
            // The bridge restarts: plans.json is read again. The plan and its chart are there, but the chart's load is not this one.
            var loaded = PlanStore.Parse(s.ToJson(), null, () => now);
            Assert.False(loaded.Find(p.PlanId).HostChart.FromThisLoad);
            Assert.Equal(p.HostChart, loaded.Find(p.PlanId).HostChart);                                    // the same chart by value
            var refused = loaded.Arm(p.PlanId, p.Revision, p.Hash, now, Hook(loaded, w));
            Assert.Equal((false, "HOST_CHART_UNKNOWN"), (refused.Ok, refused.Code));
            Assert.Equal("the bridge restarted since this plan was written: redraft", refused.Message);
            Assert.Equal(PlanState.Draft, loaded.Find(p.PlanId).State);
            // Redrafting records the chart again, in this load, and the same plan arms.
            var redrafted = loaded.ReplaceDraft(p.PlanId, p.Revision, Parse(EntryBody()), HostChartCheck.Record(w, "c5"));
            Assert.True(redrafted.HostChart.FromThisLoad);
            var ok = loaded.Arm(redrafted.PlanId, redrafted.Revision, redrafted.Hash, now, Hook(loaded, w));
            Assert.True(ok.Ok, ok.Code + ": " + ok.Message);
        }

        [Fact]
        public void APlanCreatedInThisLoadPassesAsBefore()
        {
            var s = NewStore();
            var w = OneChart(Minute(1));
            var p = s.CreateDraft(Parse(EntryBody()), HostChartCheck.Record(w, "c5"));
            Assert.True(HostChartCheck.Run(p, w).Passed);
            Assert.Null(HostChartCheck.LostReason(p, w));
            Assert.True(s.Arm(p.PlanId, p.Revision, p.Hash, now, Hook(s, w)).Ok);
        }

        // ---- the draft stores the chart the bridge read ----

        [Fact]
        public void RecordTakesTheChartTheWorldShowsAndOnlyWhenItIsReady()
        {
            var w = new World();
            w.Charts["c5"] = Minute(1);
            Assert.Equal(new HostChartRef("MNQ 12-26", new Period("Minute", 1)), HostChartCheck.Record(w, "c5"));
            Assert.Null(HostChartCheck.Record(w, "c9"));                                                  // not open
            w.Charts["c6"] = HostChartReading.Of(HostChartStatus.HelperNotReady);
            w.Charts["c7"] = HostChartReading.Of(HostChartStatus.Unreadable);
            w.Charts["c8"] = HostChartReading.Ready("MNQ 12-26", null);                                    // a bar type the API cannot name
            Assert.Null(HostChartCheck.Record(w, "c6"));
            Assert.Null(HostChartCheck.Record(w, "c7"));
            Assert.Null(HostChartCheck.Record(w, "c8"));
            Assert.Null(HostChartCheck.Record(new NullWorld(), "c5"));
        }

        [Fact]
        public void TheDraftStoresTheChartFromTheRegistryAndAReplaceReadsItAgain()
        {
            var s = NewStore();
            var w = OneChart(Minute(1));
            var p = s.CreateDraft(Parse(EntryBody()), HostChartCheck.Record(w, "c5"));
            Assert.Equal("MNQ 12-26 · 1 Minute", p.HostChart.Describe());
            Assert.Equal("MNQ 12-26 · 1 Minute", s.Find(p.PlanId).HostChart.Describe());

            w.Charts["c5"] = Minute(2);                                                                    // the chart changed before the redraft
            var q = s.ReplaceDraft(p.PlanId, 1, Parse(EntryBody()), HostChartCheck.Record(w, "c5"));
            Assert.Equal("MNQ 12-26 · 2 Minute", q.HostChart.Describe());

            w.Charts["c5"] = HostChartReading.Of(HostChartStatus.HelperNotReady);                          // saved while the chart reloads: nothing recorded
            var r = s.ReplaceDraft(p.PlanId, 2, Parse(EntryBody()), HostChartCheck.Record(w, "c5"));
            Assert.Null(r.HostChart);
            Assert.Equal("HOST_CHART_UNKNOWN", s.Arm(r.PlanId, r.Revision, r.Hash, now, Hook(s, w)).Code);
        }

        [Fact]
        public void TheChartIsTheBridgesFieldOutsideTheDraftAndItsHash()
        {
            var d = Parse(EntryBody());
            var s = NewStore();
            var a = s.CreateDraft(d, new HostChartRef("MNQ 12-26", new Period("Minute", 1)));
            var b = s.CreateDraft(d, new HostChartRef("MNQ 12-26", new Period("Minute", 5)));
            Assert.Equal(a.Hash, b.Hash);                                                                  // the hash is of the draft only
            Assert.False(d.ToJson().Has("hostChart"));
            Assert.Equal(d.Hash(), a.Hash);
        }

        [Theory]
        [InlineData("s1-host-chart-in-draft.json")]
        [InlineData("m8-manage-host-chart-in-draft.json")]
        public void AnAgentCannotSetItTheDraftRefusesTheFieldAsUnknown(string file)
        {
            var v = BridgeJson.Parse(File.ReadAllText(Path.Combine(RepoPaths.Vectors("plans"), "invalid", file)));
            var r = PlanParser.Parse(v.Get("draft"));
            Assert.False(r.Ok);
            Assert.Equal(new[] { "UNKNOWN_FIELD @ hostChart" }, r.Issues.Select(i => i.Code + " @ " + i.Path).ToArray());
        }

        // ---- the wire and plans.json ----

        [Fact]
        public void TheWirePlanCarriesHostChartAndNullForAnOlderPlan()
        {
            var s = NewStore();
            var recorded = s.CreateDraft(Parse(EntryBody()), new HostChartRef("MNQ 12-26", new Period("Minute", 1)));
            var older = s.CreateDraft(Parse(EntryBody()));
            var tz = FakeData.Tz;
            var j = recorded.ToJson(tz);
            Assert.Equal("MNQ 12-26", j.Get("hostChart").GetString("instrument"));
            Assert.Equal(1, j.Get("hostChart").Get("period").GetInt("value"));
            Assert.Equal(JsonKind.Null, older.ToJson(tz).Get("hostChart").Kind);
            // just before planId, after the draft's fields and expiresAt: the trailing keys of the plan stay as they were.
            var keys = j.Properties.Select(k => k.Key).ToList();
            Assert.Equal(keys.IndexOf("planId") - 1, keys.IndexOf("hostChart"));
            Assert.Equal("expiresAt", keys[keys.IndexOf("hostChart") - 1]);
        }

        [Fact]
        public void TheChartSurvivesASaveAndLoadButTheLoadItWasTakenInDoesNot()
        {
            var s = NewStore();
            var p = s.CreateDraft(Parse(EntryBody()), new HostChartRef("MNQ 12-26", new Period("Second", 30)));
            Assert.True(p.HostChart.FromThisLoad);
            var loaded = PlanStore.Parse(s.ToJson(), null, () => now);
            Assert.Equal(p.HostChart, loaded.Find(p.PlanId).HostChart);
            Assert.False(loaded.Find(p.PlanId).HostChart.FromThisLoad);
            Assert.Equal(s.ToJson(), loaded.ToJson());
        }

        [Fact]
        public void AnOlderPlansJsonWithNoHostChartStillLoadsAndIsRefusedAsUnknown()
        {
            var s = NewStore();
            var p = s.CreateDraft(Parse(EntryBody()));                                                     // nothing recorded: the stored plan has no hostChart key
            var text = s.ToJson();
            Assert.False(BridgeJson.Parse(text).Get("plans").Items[0].Has("hostChart"));                   // the file really is in the old shape
            var loaded = PlanStore.Parse(text, null, () => now);
            Assert.Null(loaded.Find(p.PlanId).HostChart);
            Assert.Equal(text, loaded.ToJson());                                                           // and a save does not add the key
            var r = loaded.Arm(p.PlanId, p.Revision, p.Hash, now, Hook(loaded, OneChart(Minute(1))));
            Assert.Equal((false, "HOST_CHART_UNKNOWN"), (r.Ok, r.Code));
            Assert.Equal(PlanState.Draft, loaded.Find(p.PlanId).State);
        }

        [Fact]
        public void ABadStoredChartMakesTheFileCorruptLikeAnyOtherBadField()
        {
            var s = NewStore();
            s.CreateDraft(Parse(EntryBody()), new HostChartRef("MNQ 12-26", new Period("Minute", 1)));
            // Each edit touches only the stored hostChart, never the draft.
            Func<Action<JsonValue>, string> edited = edit =>
            {
                var o = BridgeJson.Parse(s.ToJson());
                edit(o.Get("plans").Items[0].Get("hostChart"));
                return o.ToString();
            };
            Assert.ThrowsAny<Exception>(() => PlanStore.Parse(edited(h => h.Get("period").Set("type", JsonValue.String("Hour"))), null, () => now));
            Assert.ThrowsAny<Exception>(() => PlanStore.Parse(edited(h => h.Add("foo", JsonValue.Number(1L))), null, () => now));
            Assert.ThrowsAny<Exception>(() => PlanStore.Parse(edited(h => h.Set("instrument", JsonValue.String(""))), null, () => now));
            Assert.NotNull(PlanStore.Parse(edited(h => { }), null, () => now));                            // and the untouched file loads
        }

        // ---- Arm, Continue and the trade's management plan ----

        [Fact]
        public void AMatchingChartArms()
        {
            var s = NewStore();
            var w = OneChart(Minute(1));
            var p = s.CreateDraft(Parse(EntryBody()), HostChartCheck.Record(w, "c5"));
            var r = s.Arm(p.PlanId, p.Revision, p.Hash, now, Hook(s, w));
            Assert.True(r.Ok, r.Code + ": " + r.Message);
            Assert.Equal(PlanState.Armed, r.Plan.State);
        }

        [Fact]
        public void ArmRefusesAChangedPeriodNamingBothChartsAndTheDraftStaysADraft()
        {
            var s = NewStore();
            var w = OneChart(Minute(1));
            var p = s.CreateDraft(Parse(EntryBody()), HostChartCheck.Record(w, "c5"));
            w.Charts["c5"] = Minute(2);
            var r = s.Arm(p.PlanId, p.Revision, p.Hash, now, Hook(s, w));
            Assert.Equal((false, "HOST_CHART_CHANGED"), (r.Ok, r.Code));
            Assert.Equal("written for MNQ 12-26 · 1 Minute; c5 is now MNQ 12-26 · 2 Minute: redraft", r.Message);
            Assert.Equal(PlanState.Draft, s.Find(p.PlanId).State);
            w.Charts["c5"] = Minute(1);                                                                    // put back: the same draft arms
            Assert.True(s.Arm(p.PlanId, p.Revision, p.Hash, now, Hook(s, w)).Ok);
        }

        [Fact]
        public void ArmRefusesAChangedInstrumentAMissingChartAndAMissingHelper()
        {
            // The real AddOn's S4 (inside A1) speaks first for the instrument and A6 for a missing chart or helper; these worlds
            // let S4 and A6 pass so A13 itself is seen through the store.
            foreach (var now5 in new[] { Minute(1, "MES 12-26"), HostChartReading.Of(HostChartStatus.NotOpen), HostChartReading.Of(HostChartStatus.HelperNotReady) })
            {
                var s = NewStore();
                var w = OneChart(Minute(1));
                var p = s.CreateDraft(Parse(EntryBody()), HostChartCheck.Record(w, "c5"));
                w.Charts["c5"] = now5;
                var r = s.Arm(p.PlanId, p.Revision, p.Hash, now, Hook(s, w));
                Assert.Equal((false, "HOST_CHART_CHANGED"), (r.Ok, r.Code));
                Assert.StartsWith("written for MNQ 12-26 · 1 Minute; c5 ", r.Message);
                Assert.EndsWith("redraft", r.Message);
            }
        }

        [Fact]
        public void ContinueChecksTheChartAgain()
        {
            var s = NewStore();
            var w = OneChart(Minute(1));
            var p = s.CreateDraft(Parse(EntryBody()), HostChartCheck.Record(w, "c5"));
            Assert.True(s.Arm(p.PlanId, p.Revision, p.Hash, now, Hook(s, w)).Ok);
            s.Hold(p.PlanId, PlanState.ChartReloaded);                                                     // the reconnect reloaded the chart (D-023)
            now = now.AddMinutes(2);
            w.Charts["c5"] = Minute(2);                                                                    // and it came back as another period
            var r = s.Continue(p.PlanId, now, Hook(s, w));
            Assert.Equal((false, "HOST_CHART_CHANGED"), (r.Ok, r.Code));
            Assert.Equal(PlanState.Held, s.Find(p.PlanId).State);
            w.Charts["c5"] = Minute(1);
            var again = s.Continue(p.PlanId, now, Hook(s, w));
            Assert.True(again.Ok, again.Code + ": " + again.Message);
            Assert.Equal(PlanState.Armed, again.Plan.State);
        }

        // ---- the parent rule is gone: only the bridge's own child inherits ----

        [Fact]
        public void TheManagementPlanAtTheFillIsGivenTheEntrysChartAndIsCheckedAgainstIt()
        {
            var s = NewStore();
            var w = OneChart(Minute(1));
            var e = s.CreateDraft(Parse(TradeBody), HostChartCheck.Record(w, "c5"));
            var filled = Filled(s, e);
            w.Charts["c5"] = Minute(2);                                                                    // the chart changed after the entry was written
            // What the AddOn does at the fill (PlansHandler.StartTrade): the one draft the bridge creates itself is given the entry's
            // stored chart explicitly, not whatever the registry shows now.
            var child = s.CreateDraft(ManageDraft.FromTrade(filled.Draft, e.PlanId, 1).ToPlanDraft(), filled.HostChart);
            Assert.Equal(e.HostChart, child.HostChart);
            Assert.Equal("MNQ 12-26 · 1 Minute", child.HostChart.Describe());
            Assert.True(child.HostChart.FromThisLoad);                                                     // the entry was armed in this load, so is its chart
            var refused = s.ArmWithTrade(child.PlanId, e.PlanId, now, Hook(s, w));
            Assert.Equal((false, "HOST_CHART_CHANGED"), (refused.Ok, refused.Code));
            Assert.Equal("written for MNQ 12-26 · 1 Minute; c5 is now MNQ 12-26 · 2 Minute: redraft", refused.Message);
            Assert.Equal(PlanState.Draft, s.Find(child.PlanId).State);
            w.Charts["c5"] = Minute(1);
            var ok = s.ArmWithTrade(child.PlanId, e.PlanId, now, Hook(s, w));
            Assert.True(ok.Ok, ok.Code + ": " + ok.Message);
            Assert.Equal("trade:" + e.PlanId, ok.Plan.ArmedBy);
        }

        [Fact]
        public void TheStoreAppliesNoParentRuleItRecordsWhatItIsGiven()
        {
            var s = NewStore();
            var w = OneChart(Minute(1));
            var e = s.CreateDraft(Parse(TradeBody), HostChartCheck.Record(w, "c5"));
            var filled = Filled(s, e);
            w.Charts["c5"] = Minute(2);
            var fresh = HostChartCheck.Record(w, "c5");
            // A child draft that names the entry as its parent and the same chart id is not special any more: a fresh read is a fresh read.
            var child = s.CreateDraft(ManageDraft.FromTrade(filled.Draft, e.PlanId, 1).ToPlanDraft(), fresh);
            Assert.Equal("MNQ 12-26 · 2 Minute", child.HostChart.Describe());
            Assert.Null(s.CreateDraft(ManageDraft.FromTrade(filled.Draft, e.PlanId, 1).ToPlanDraft()).HostChart);   // and no chart given means none recorded
        }

        [Fact]
        public void AnAgentDraftWithAParentTakesAFreshReadSoRedraftingFixesAChangedChart()
        {
            var s = NewStore();
            var w = OneChart(Minute(1));
            var e = s.CreateDraft(Parse(EntryBody()), HostChartCheck.Record(w, "c5"));
            Filled(s, e);
            // The agent drafts a scale-out and a management plan on the entry's chart while it still shows 1 Minute ...
            var trim = s.CreateDraft(Parse(ScaleOutBody(e.PlanId, "c5")), HostChartCheck.Record(w, "c5"));
            var manage = s.CreateDraft(Parse(ManageBody(e.PlanId, "c5")), HostChartCheck.Record(w, "c5"));
            Assert.Equal("MNQ 12-26 · 1 Minute", trim.HostChart.Describe());
            // ... then the chart's period changes. Arm refuses, as it must: the plan was written for another chart.
            w.Charts["c5"] = Minute(2);
            Assert.Equal("HOST_CHART_CHANGED", s.Arm(trim.PlanId, trim.Revision, trim.Hash, now, Hook(s, w)).Code);
            // A management plan with only parentPlanId is armed through ManageRunner (it resolves the parent first), so A13 is
            // checked directly here.
            Assert.Equal("HOST_CHART_CHANGED", HostChartCheck.Run(manage, w).Code);
            // A redraft reads the chart again, so it records what is there now and the same plan can be armed on it. It used to
            // inherit the entry's 1 Minute again and could never pass.
            var trim2 = s.ReplaceDraft(trim.PlanId, trim.Revision, Parse(ScaleOutBody(e.PlanId, "c5")), HostChartCheck.Record(w, "c5"));
            var manage2 = s.ReplaceDraft(manage.PlanId, manage.Revision, Parse(ManageBody(e.PlanId, "c5")), HostChartCheck.Record(w, "c5"));
            Assert.Equal("MNQ 12-26 · 2 Minute", trim2.HostChart.Describe());
            Assert.Equal("MNQ 12-26 · 2 Minute", manage2.HostChart.Describe());
            Assert.Null(HostChartCheck.LostReason(trim2, w));
            var armed = s.Arm(trim2.PlanId, trim2.Revision, trim2.Hash, now, Hook(s, w));
            Assert.True(armed.Ok, armed.Code + ": " + armed.Message);
            // The same holds for a chart id other than the parent's, and for a parent with no chart recorded.
            w.Charts["c6"] = HostChartReading.Ready("MNQ 12-26", new Period("Second", 30));
            Assert.Equal("MNQ 12-26 · 30 Second", s.CreateDraft(Parse(ManageBody(e.PlanId, "c6")), HostChartCheck.Record(w, "c6")).HostChart.Describe());
        }

        [Fact]
        public void AStandaloneManagePlanStoresItsOwnChart()
        {
            var s = NewStore();
            var w = OneChart(Minute(5));
            var body = "{ 'name': 'Trail the long', 'intent': 'manage', 'position': { 'account': 'Sim101', 'instrument': 'MNQ 12-26' }, 'hostChartId': 'c5', "
                + "'expectedPosition': { 'side': 'long', 'qty': 1 }, 'rules': [ { 'breakeven': {} } ] }";
            var p = s.CreateDraft(Parse(body), HostChartCheck.Record(w, "c5"));
            Assert.Equal("MNQ 12-26 · 5 Minute", p.HostChart.Describe());
            Assert.Equal(JsonKind.Object, p.ToJson(FakeData.Tz).Get("hostChart").Kind);
        }

        // ---- D-016 at run time: an armed plan whose chart is lost ----

        [Fact]
        public void AnArmedPlanWhosePeriodWasChangedIsLostAndEndsCancelledHostChartLostWithAnAlert()
        {
            // The scenario: armed on c5 at 1 Minute; the period is switched to 5 Minute and the chart keeps its id, so the engine
            // would still be handed the plan on every close of the new 5-minute bars.
            var s = NewStore();
            var w = OneChart(Minute(1));
            var p = s.CreateDraft(Parse(EntryBody()), HostChartCheck.Record(w, "c5"));
            var armed = s.Arm(p.PlanId, p.Revision, p.Hash, now, Hook(s, w)).Plan;
            Assert.Null(HostChartCheck.LostReason(armed, w));                                              // still the chart: judged as always
            w.Charts["c5"] = Minute(5);
            var lost = HostChartCheck.LostReason(armed, w);
            Assert.Equal("written for MNQ 12-26 · 1 Minute; c5 is now MNQ 12-26 · 5 Minute", lost);
            // What PlansHandler.EngineChartLost does with it: the store ends the plan with the D-016 reason, and the alert is due.
            var ended = s.MarkCancelled(p.PlanId, PlanState.HostChartLost);
            Assert.Equal((PlanState.Cancelled, PlanState.HostChartLost), (ended.State, ended.StateReason));
            Assert.True(PlanState.NeedsAlert(ended.State, ended.StateReason));
            Assert.Equal("HOST_CHART_LOST", ended.StateReason);
            Assert.Null(ended.Result);                                                                     // nothing was triggered or sent
            Assert.Throws<InvalidOperationException>(() => s.MarkCancelled(p.PlanId, PlanState.HostChartLost));   // twice is harmless: the handler ignores it
        }

        [Fact]
        public void EveryWayTheChartCanBeLostIsLostAndAChartThatMatchesIsNot()
        {
            var s = NewStore();
            var w = OneChart(Minute(1));
            var p = s.CreateDraft(Parse(EntryBody()), HostChartCheck.Record(w, "c5"));
            var armed = s.Arm(p.PlanId, p.Revision, p.Hash, now, Hook(s, w)).Plan;
            foreach (var shown in new[]
            {
                Minute(1, "MES 12-26"),                                                                    // another instrument
                Minute(2),                                                                                 // another period
                HostChartReading.Ready("MNQ 12-26", new Period("Second", 1)),                              // the same number, another type
                HostChartReading.Ready("MNQ 12-26", null),                                                 // a bar type the API cannot name
                HostChartReading.Of(HostChartStatus.NotOpen),
                HostChartReading.Of(HostChartStatus.HelperNotReady),
                HostChartReading.Of(HostChartStatus.Unreadable),
                null,
            })
                Assert.NotNull(HostChartCheck.LostReason(armed, shown == null ? (IHostChartWorld)new NullWorld() : OneChart(shown)));
            Assert.Null(HostChartCheck.LostReason(armed, OneChart(Minute(1))));
            Assert.Null(HostChartCheck.LostReason(armed, OneChart(HostChartReading.Ready(new string("MNQ 12-26".ToCharArray()), new Period("Minute", 1)))));   // by text, not reference
        }

        [Fact]
        public void APlanWithNoChartOfThisLoadIsLostToo()
        {
            var noRecord = new Plan { PlanId = "p_0001", State = PlanState.Armed, Draft = Parse(EntryBody()) };
            Assert.Equal("no chart is recorded for this plan", HostChartCheck.LostReason(noRecord, OneChart(Minute(1))));
        }

        [Fact]
        public void OnlyArmedAndHeldPlansCanBeEndedForALostChart()
        {
            // The engine looks at armed plans. A held plan is not cancelled by it (D-023: a reload may bring it back; Continue runs A13),
            // but the store would allow it (PLANS.md §4.1 lists it); a draft, a triggered or a filled plan can never be ended this way.
            var s = NewStore();
            var w = OneChart(Minute(1));
            var d = s.CreateDraft(Parse(EntryBody()), HostChartCheck.Record(w, "c5"));
            var armed = s.Arm(d.PlanId, d.Revision, d.Hash, now, p => null);
            Assert.True(armed.Ok, armed.Code + ": " + armed.Message);
            var held = s.Hold(d.PlanId, PlanState.DataDropped);
            Assert.Equal(PlanState.Held, held.State);
        }

        // ---- the words on the card and in the pop-up ----

        [Fact]
        public void TheCardNamesTheChartThePlanWasWrittenForInPlainWords()
        {
            var s = NewStore();
            var p = s.CreateDraft(Parse(EntryBody()), new HostChartRef("MNQ 12-26", new Period("Minute", 1)));
            Assert.Equal("Written for the MNQ 12-26 · 1 Minute chart (c5)", HostChartCheck.WrittenForText(p));
            var older = s.CreateDraft(Parse(EntryBody()));
            Assert.Equal("No chart is recorded for this plan (MNQ 12-26, c5): it cannot be armed. Ask the agent to redraft it.", HostChartCheck.WrittenForText(older));
            older.State = PlanState.Cancelled;
            Assert.Equal("No chart is recorded for this plan (MNQ 12-26, c5): it was drafted before host-chart safety.", HostChartCheck.WrittenForText(older));
        }

        [Fact]
        public void TheCardSaysSoWhenTheChartWasRecordedBeforeARestart()
        {
            var p = new Plan { PlanId = "p_0001", State = PlanState.Draft, Draft = Parse(EntryBody()), HostChart = HostChartRef.FromEarlierLoad("MNQ 12-26", new Period("Minute", 1)) };
            Assert.Equal("Written for the MNQ 12-26 · 1 Minute chart (c5) before the bridge restarted: it cannot be armed. Ask the agent to redraft it.", HostChartCheck.WrittenForText(p));
            p.State = PlanState.Armed;
            Assert.Equal("Written for the MNQ 12-26 · 1 Minute chart (c5) before the bridge restarted.", HostChartCheck.WrittenForText(p));
        }

        // ---- the guards: nothing in the AddOn arms, or sends, without A13 and the run-time look ----

        private static string AddOnDir() { return Path.Combine(RepoPaths.Root, "addon", "AddOns", "AgentBridge"); }

        private static string AddOn(string file) { return File.ReadAllText(Path.Combine(AddOnDir(), file)); }

        /// <summary>The text of one method: from its signature to the next signature (the guards read the AddOn's source, which core cannot run).</summary>
        private static string Between(string text, string from, string to)
        {
            int a = text.IndexOf(from, StringComparison.Ordinal);
            Assert.True(a >= 0, "not found: " + from);
            int b = text.IndexOf(to, a + from.Length, StringComparison.Ordinal);
            Assert.True(b > a, "not found after it: " + to);
            return text.Substring(a, b - a);
        }

        [Fact]
        public void TheAddOnNeverCallsTheArmCheckThatSkipsA13()
        {
            foreach (var f in Directory.GetFiles(AddOnDir(), "*.cs"))
                Assert.DoesNotContain("LiveWithoutHostChart", File.ReadAllText(f));
            Assert.Contains("ArmChecks.Live(", AddOn("PlansHandler.cs"));
        }

        [Fact]
        public void EveryArmContinueAndTradeStartInTheAddOnGoesThroughTheLiveHook()
        {
            // store.Arm / store.Continue / store.ArmWithTrade are the only ways a plan becomes armed; each must be handed LiveHook
            // (ArmChecks.Live, which ends in A13), never a hook that skips a check.
            int calls = 0;
            foreach (var f in Directory.GetFiles(AddOnDir(), "*.cs"))
                foreach (Match m in Regex.Matches(File.ReadAllText(f), @"\b(?i:store)\.(Arm|Continue|ArmWithTrade)\(([^;]*)\);"))
                {
                    calls++;
                    Assert.EndsWith("LiveHook);", m.Value);
                }
            Assert.True(calls >= 3, "expected the Arm, Continue and ArmWithTrade calls in PlansHandler, found " + calls);
        }

        [Fact]
        public void TheEngineLooksAtTheChartBeforeItJudgesABarAndBeforeItSendsAnOrder()
        {
            var engine = AddOn("PlanEngine.cs");
            // At the bar close: before the plan's bar is judged (the condition is evaluated) and before a management plan is handed its bar.
            var barClosed = Between(engine, "public static void BarClosed(", "private void Decide(");
            int look = barClosed.IndexOf("HostChartCheck.LostReason(", StringComparison.Ordinal);
            Assert.True(look >= 0, "BarClosed does not ask HostChartCheck.LostReason");
            Assert.True(look < barClosed.IndexOf("ManageRunner.BarClosed(", StringComparison.Ordinal), "the management plan is handed its bar before the look");
            Assert.True(look < barClosed.IndexOf("PlanContextAdapter.OnChartThread(", StringComparison.Ordinal), "the bar is judged before the look");
            Assert.True(look < barClosed.IndexOf("Task.Run(() => e.Decide(", StringComparison.Ordinal), "the decision is queued before the look");
            Assert.Contains("e.EndLost(", barClosed);
            // In the decision: the last look before OrderGateway.Start, which is the only entry to an entry or scale order.
            var decide = Between(engine, "private void Decide(", "private void EndLost(");
            int last = decide.IndexOf("HostChartCheck.LostReason(", StringComparison.Ordinal);
            Assert.True(last >= 0, "Decide does not ask HostChartCheck.LostReason");
            Assert.True(last < decide.IndexOf("OrderGateway.Start(", StringComparison.Ordinal), "the order is handed to the gateway before the look");
            Assert.Contains("EndLost(planId, lost)", decide);
            // Whatever it does it is not an order: the end goes through the handler, which only writes the store.
            Assert.DoesNotContain("OrderGateway", Between(engine, "private void EndLost(", "private void Tick("));
            Assert.Contains("MarkCancelled(planId, PlanState.HostChartLost)", Between(AddOn("PlansHandler.cs"), "public void EngineChartLost(", "/// <summary>\n        /// A management plan (T-087)".Replace("\n", Environment.NewLine)));
        }

        [Fact]
        public void AManagementPlanLooksAtTheChartBeforeItActsAndAgainBeforeItsOrders()
        {
            var manage = AddOn("ManageRunner.cs");
            var apply = Between(manage, "private static void Apply(", "private static bool ChartLost(");
            int first = apply.IndexOf("ChartLost(plans, planId)", StringComparison.Ordinal);
            Assert.True(first >= 0, "Apply never asks ChartLost");
            Assert.True(first < apply.IndexOf("plans.EngineAction(", apply.IndexOf("if (!SimOn())", StringComparison.Ordinal), StringComparison.Ordinal), "the dry-run line is written before the look");
            int sleep = apply.IndexOf("Thread.Sleep(1000)", StringComparison.Ordinal);
            int second = apply.IndexOf("ChartLost(plans, planId)", sleep, StringComparison.Ordinal);
            Assert.True(sleep > first && second > sleep, "no second look after the wait");
            Assert.True(second < apply.IndexOf("OrderGateway.", sleep, StringComparison.Ordinal), "an order is sent before the second look");
            Assert.Contains("HostChartCheck.LostReason(", Between(manage, "private static bool ChartLost(", "private static bool ScaleOut("));
        }

        [Fact]
        public void OnlyTheManagementPlanTheBridgeCreatesAtTheFillIsGivenTheEntrysChart()
        {
            var handler = AddOn("PlansHandler.cs");
            // StartTrade creates the D-056 management plan and passes the entry's stored chart.
            var startTrade = Between(handler, "private void StartTrade(", "/// <summary>Triggered → failed with a reason");
            Assert.Contains("ManageDraft.FromTrade(entry.Draft, entry.PlanId, filledQty).ToPlanDraft(), entry.HostChart)", startTrade);
            // Every other draft is a fresh read of the chart.
            Assert.Contains("store.CreateDraft(d, WrittenFor(d))", handler);
            Assert.Contains("store.ReplaceDraft(req.PathParams[\"planId\"], (int)rev.NumberValue, d, WrittenFor(d))", handler);
            Assert.Contains("HostChart = WrittenFor(d)", handler);                                          // check_plan on an unsaved plan
            Assert.DoesNotContain("WouldBeWrittenFor", handler);
            Assert.DoesNotContain("entry.HostChart", handler.Replace("ManageDraft.FromTrade(entry.Draft, entry.PlanId, filledQty).ToPlanDraft(), entry.HostChart)", ""));
        }
    }
}
