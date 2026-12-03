using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using AgentBridge.Core.Plans;
using AgentBridge.Core.Redaction;
using AgentBridge.Core.Tests.Wire;
using Xunit;

namespace AgentBridge.Core.Tests.Plans
{
    /// <summary>
    /// T-140, plan latency stamps: set once and never moving, kept in plans.json, older files still load, the wire object, and
    /// the plain words (CONCLUSION-PLAN §3.2). The chain is the task's example: drafted 09:40:00, armed 42 s later, the trigger
    /// bar closes 09:41:00, the engine fires 300 ms later, the entry fills 280 ms after that, the stop is accepted 150 ms
    /// after the fill. Friday 2026-09-25, New York time (EDT).
    /// </summary>
    public class TimingTests
    {
        private DateTimeOffset clock = Ny(9, 40);   // the store's clock: the real clock (PlansHandler passes PlanClock.Now)

        private static DateTimeOffset Ny(int h, int m, int s = 0, int ms = 0, int day = 25)
        {
            return new DateTimeOffset(2026, 9, day, h, m, s, ms, TimeSpan.FromHours(-4));
        }

        private PlanStore NewStore() { return new PlanStore(null, () => clock); }

        private static PlanDraft Draft(string file = "a-uc6-short-trend-break.json")
        {
            var v = BridgeJson.Parse(File.ReadAllText(Path.Combine(RepoPaths.Vectors("plans"), "valid", file))).Get("draft");
            var o = JsonValue.NewObject();
            foreach (var kv in v.Properties) if (kv.Key != "expiresAt") o.Add(kv.Key, kv.Value);   // default expiry: the next 16:00
            var r = PlanParser.Parse(o);
            Assert.True(r.Ok, string.Join("; ", r.Issues));
            return r.Draft;
        }

        private const string ManageBody = "{ 'name': 'trail the short', 'intent': 'manage', 'position': { 'account': 'Sim101', 'instrument': 'MNQ 12-26' }, "
            + "'hostChartId': 'c2', 'expectedPosition': { 'side': 'short', 'qty': 2 }, "
            + "'rules': [ { 'breakeven': { 'offsetTicks': 1 }, 'after': { 'touch': 'at_or_below', 'level': { 'r': 2 } } } ] }";

        private static readonly Func<Plan, string> LiveOk = p => null;

        /// <summary>What the AddOn does for the trader's Arm: the store's arm, then the kind of clock that arm's reading came from.</summary>
        private static Plan Arm(PlanStore s, Plan d, DateTimeOffset at, PlanClockKind kind = PlanClockKind.Real)
        {
            var r = s.Arm(d.PlanId, d.Revision, d.Hash, at, LiveOk);
            Assert.True(r.Ok, r.Code + ": " + r.Message);
            s.NoteClock(d.PlanId, kind);
            return s.Find(d.PlanId);
        }

        /// <summary>The full chain, ending filled. Returns the plan id.</summary>
        private string FilledChain(PlanStore s, PlanClockKind kind = PlanClockKind.Real)
        {
            var d = s.CreateDraft(Draft());                                   // drafted 09:40:00.000
            Arm(s, d, Ny(9, 40, 42), kind);                                   // armed on the plan clock, 42 s later
            clock = Ny(9, 41, 0, 300);
            s.MarkTriggered(d.PlanId, Ny(9, 41), Ny(9, 41, 0, 300));          // bar closed 09:41:00.000, fired 300 ms later
            s.Stamp(d.PlanId, PlanStage.EntryFilled, Ny(9, 41, 0, 580));      // first fill 280 ms after the fire
            s.Stamp(d.PlanId, PlanStage.StopAccepted, Ny(9, 41, 0, 730));     // stop working 150 ms after the fill
            clock = Ny(9, 41, 0, 800);
            s.MarkFilled(d.PlanId, new PlanResult { EntryOrderId = "e", StopOrderId = "s", FilledQty = 1, AvgFillPrice = 20100, StopPrice = 20131.25, RiskUsd = 62.5, TriggerBarTime = Ny(9, 41) });
            return d.PlanId;
        }

        private static string Wire(JsonValue timing, string key)
        {
            return timing.Get(key).Kind == JsonKind.Null ? null : timing.Get(key).StringValue;
        }

        // ---- set once, never moves ----

        [Fact]
        public void AStampIsSetOnceAndTheFirstValueStays()
        {
            var t = new PlanTiming();
            Assert.False(t.Any);
            Assert.True(t.Stamp(PlanStage.Fired, Ny(9, 41, 0, 300)));
            Assert.True(t.Any);
            Assert.False(t.Stamp(PlanStage.Fired, Ny(9, 41, 5)));            // later: ignored
            Assert.False(t.Stamp(PlanStage.Fired, Ny(9, 40, 59)));           // earlier: ignored too, it never moves backwards
            Assert.Equal(Ny(9, 41, 0, 300), t.FiredAt);
            Assert.Null(t.TriggerBarClose);                                  // the stages are independent
            foreach (var stage in new[] { PlanStage.TriggerBarClose, PlanStage.EntryFilled, PlanStage.StopAccepted })
            {
                Assert.True(t.Stamp(stage, Ny(9, 50)));
                Assert.False(t.Stamp(stage, Ny(9, 51)));
                Assert.False(t.Stamp(stage, Ny(9, 49)));
                Assert.Equal(Ny(9, 50), t.Get(stage));
            }
        }

        [Fact]
        public void TheStoreStampsOnceInAnyStateAndItIsNotAStateMove()
        {
            var s = NewStore();
            var d = s.CreateDraft(Draft());
            Assert.True(s.Stamp(d.PlanId, PlanStage.Fired, Ny(9, 41)));                // a draft: allowed, no state check
            Assert.False(s.Stamp(d.PlanId, PlanStage.Fired, Ny(9, 42)));
            var p = s.Find(d.PlanId);
            Assert.Equal(Ny(9, 41), p.Timing.FiredAt);
            Assert.Equal((PlanState.Draft, 1, d.UpdatedAt), (p.State, p.History.Count, p.UpdatedAt));   // no state, history or UpdatedAt change
            var ended = s.Reject(d.PlanId);
            Assert.True(s.Stamp(ended.PlanId, PlanStage.StopAccepted, Ny(9, 43)));     // an ended plan: still allowed
            Assert.Equal(Ny(9, 43), s.Find(d.PlanId).Timing.StopAcceptedAt);
            var ex = Assert.Throws<BridgeException>(() => s.Stamp("p_9999", PlanStage.Fired, Ny(9, 41)));
            Assert.Equal("PLAN_NOT_FOUND", ex.Error.Code);
        }

        [Fact]
        public void TheArmStampIsTheFirstArmAndAContinueDoesNotMoveIt()
        {
            var s = NewStore();
            var d = s.CreateDraft(Draft());
            var armed = s.Arm(d.PlanId, d.Revision, d.Hash, Ny(9, 40, 42), LiveOk).Plan;
            Assert.Equal(Ny(9, 40, 42), armed.ArmedAt);
            s.Hold(d.PlanId, PlanState.DataDropped);
            var again = s.Continue(d.PlanId, Ny(9, 45), LiveOk).Plan;
            Assert.Equal(Ny(9, 40, 42), again.ArmedAt);                                 // armedAt stays the first arm
            Assert.Equal(Ny(9, 45), again.ResumedAt);
            Assert.Equal("2026-09-25T09:40:42.000-04:00", Wire(again.ToJson(FakeData.Tz).Get("timing"), "armedAt"));
        }

        [Fact]
        public void MarkTriggeredStampsTheBarCloseAndTheFireTimeOnlyWhenGiven()
        {
            var s = NewStore();
            var a = s.CreateDraft(Draft());
            s.Arm(a.PlanId, a.Revision, a.Hash, Ny(9, 40, 42), LiveOk);
            var t = s.MarkTriggered(a.PlanId, Ny(9, 41), Ny(9, 41, 0, 300));
            Assert.Equal((Ny(9, 41), Ny(9, 41, 0, 300)), (t.Timing.TriggerBarClose.Value, t.Timing.FiredAt.Value));
            Assert.Equal(Ny(9, 41), t.Result.TriggerBarTime);                           // the plan's result keeps its own copy, as before

            var b = s.CreateDraft(Draft());
            s.Arm(b.PlanId, b.Revision, b.Hash, Ny(9, 40, 42), LiveOk);
            var u = s.MarkTriggered(b.PlanId);                                           // the old call: nothing is stamped
            Assert.False(u.Timing.Any);
        }

        [Fact]
        public void ACloneDoesNotShareItsStampsWithTheStore()
        {
            var s = NewStore();
            var d = s.CreateDraft(Draft());
            var copy = s.Find(d.PlanId);
            copy.Timing.Stamp(PlanStage.Fired, Ny(9, 41));
            Assert.Null(s.Find(d.PlanId).Timing.FiredAt);
            s.Stamp(d.PlanId, PlanStage.EntryFilled, Ny(9, 42));
            Assert.Null(copy.Timing.EntryFilledAt);
        }

        // ---- plans.json ----

        [Fact]
        public void StampsSurviveTheStoreRoundTrip()
        {
            var s = NewStore();
            var id = FilledChain(s);
            var json = s.ToJson();
            var l = PlanStore.Parse(json, null, () => clock);
            Assert.Equal(json, l.ToJson());                                              // a faithful round trip
            var t = l.Find(id).Timing;
            Assert.Equal(new[] { Ny(9, 41), Ny(9, 41, 0, 300), Ny(9, 41, 0, 580), Ny(9, 41, 0, 730) },
                new[] { t.TriggerBarClose.Value, t.FiredAt.Value, t.EntryFilledAt.Value, t.StopAcceptedAt.Value });
            Assert.Equal(PlanClockKind.Real, l.Find(id).Timing.Clock);                  // the kind of clock is stored with the stamps
            Assert.Equal(PlanTimingText.Describe(s.Find(id)), PlanTimingText.Describe(l.Find(id)));
            Assert.False(l.Stamp(id, PlanStage.Fired, Ny(10, 0)));                       // set once survives a reload too
            Assert.Equal(Ny(9, 41, 0, 300), l.Find(id).Timing.FiredAt);
        }

        [Fact]
        public void TheFileHasNoTimingKeyUntilAStampOrTheClockIsRecordedSoOlderBridgesStillReadIt()
        {
            var s = NewStore();
            var a = s.CreateDraft(Draft());
            s.Arm(a.PlanId, a.Revision, a.Hash, Ny(9, 40, 42), LiveOk);                  // an arm that did not record its clock
            s.MarkTriggered(a.PlanId);
            Assert.DoesNotContain("\"timing\"", s.ToJson());
            s.Stamp(a.PlanId, PlanStage.Fired, Ny(9, 41));
            Assert.Contains("\"timing\"", s.ToJson());
            Assert.Contains("\"firedAt\":\"2026-09-25T13:41:00.000Z\"", s.ToJson().Replace(" ", ""));   // UTC, millisecond text

            var b = s.CreateDraft(Draft());                                              // the AddOn records the clock right after the arm
            Arm(s, b, Ny(9, 40, 42), PlanClockKind.Real);
            Assert.Contains("\"clock\":\"real\"", s.ToJson().Replace(" ", ""));
        }

        [Fact]
        public void AFileWrittenBeforeT140Loads()
        {
            // Nothing was ever recorded, so the file is byte-for-byte what the bridge wrote before T-140 (no timing key).
            var s = NewStore();
            var d = s.CreateDraft(Draft());
            var armed = s.CreateDraft(Draft());
            s.Arm(armed.PlanId, armed.Revision, armed.Hash, Ny(9, 40, 42), LiveOk);
            var old = s.ToJson();
            Assert.DoesNotContain("\"timing\"", old);
            var l = PlanStore.Parse(old, null, () => clock);
            var wire = l.Find(armed.PlanId).ToJson(FakeData.Tz).Get("timing");
            Assert.Equal("2026-09-25T09:40:00.000-04:00", Wire(wire, "draftedAt"));
            Assert.Equal("2026-09-25T09:40:42.000-04:00", Wire(wire, "armedAt"));
            foreach (var k in new[] { "triggerBarClose", "firedAt", "entryFilledAt", "stopAcceptedAt" }) Assert.Null(Wire(wire, k));
            Assert.False(l.Find(d.PlanId).Timing.Any);
            Assert.Equal(PlanClockKind.Unknown, l.Find(armed.PlanId).Timing.Clock);      // the kind of clock is not known for an older plan
            Assert.Null(PlanTimingText.Describe(l.Find(armed.PlanId)));                   // so "armed … after the draft" (it crosses clocks) is left out
        }

        // ---- the kind of clock (D-057): recorded at the arm, never asked of the account when the text is drawn ----

        [Fact]
        public void TheClockKindIsRecordedOnceAndTheFirstKnownKindStays()
        {
            var t = new PlanTiming();
            Assert.Equal(PlanClockKind.Unknown, t.Clock);
            Assert.False(t.NoteClock(PlanClockKind.Unknown));                            // "unknown" is not a kind: nothing recorded
            Assert.False(t.Any);
            Assert.True(t.NoteClock(PlanClockKind.Replay));
            Assert.True(t.Any);                                                          // plans.json now has something to write
            Assert.False(t.NoteClock(PlanClockKind.Real));                               // the first one stays
            Assert.False(t.NoteClock(PlanClockKind.Unknown));
            Assert.Equal(PlanClockKind.Replay, t.Clock);

            var s = NewStore();
            var d = s.CreateDraft(Draft());
            Assert.True(s.NoteClock(d.PlanId, PlanClockKind.Replay));
            Assert.False(s.NoteClock(d.PlanId, PlanClockKind.Real));
            var p = s.Find(d.PlanId);
            Assert.Equal(PlanClockKind.Replay, p.Timing.Clock);
            Assert.Equal((PlanState.Draft, 1, d.UpdatedAt), (p.State, p.History.Count, p.UpdatedAt));   // not a state move
            Assert.Equal("PLAN_NOT_FOUND", Assert.Throws<BridgeException>(() => s.NoteClock("p_9999", PlanClockKind.Real)).Error.Code);
            var copy = s.Find(d.PlanId);
            copy.Timing.Clock = PlanClockKind.Real;                                      // a clone does not share it with the store
            Assert.Equal(PlanClockKind.Replay, s.Find(d.PlanId).Timing.Clock);
        }

        [Fact]
        public void TheClockKindIsStoredButNeverOnTheWire()
        {
            var s = NewStore();
            var id = FilledChain(s, PlanClockKind.Replay);
            var json = s.ToJson();
            Assert.Contains("\"clock\":\"replay\"", json.Replace(" ", ""));
            var l = PlanStore.Parse(json, null, () => clock);
            Assert.Equal(json, l.ToJson());
            Assert.Equal(PlanClockKind.Replay, l.Find(id).Timing.Clock);
            var timing = l.Find(id).ToJson(FakeData.Tz).Get("timing");
            Assert.Equal(new[] { "draftedAt", "armedAt", "triggerBarClose", "firedAt", "entryFilledAt", "stopAcceptedAt" }, timing.Properties.Select(p => p.Key).ToArray());   // the wire keeps its six fields
        }

        [Fact]
        public void ABadClockValueInTheFileIsRefusedLikeAnyOtherBadStoredValue()
        {
            var s = NewStore();
            FilledChain(s);
            var bad = s.ToJson().Replace("\"real\"", "\"sundial\"");
            Assert.Throws<ArgumentException>(() => PlanStore.Parse(bad, null, () => clock));
        }

        [Theory]
        [InlineData("wall", PlanClockKind.Real)]
        [InlineData("playback-no-tick", PlanClockKind.Real)]                              // a Playback account with no tick yet falls back to the real clock
        [InlineData("playback-connection", PlanClockKind.Replay)]
        [InlineData("playback-globals", PlanClockKind.Replay)]
        [InlineData("playback-tick", PlanClockKind.Replay)]
        [InlineData("something-new", PlanClockKind.Unknown)]
        [InlineData("", PlanClockKind.Unknown)]
        [InlineData(null, PlanClockKind.Unknown)]
        public void TheKindOfClockComesFromTheSourceOfTheArmsOwnReading(string source, PlanClockKind expected)
        {
            Assert.Equal(expected, PlanTiming.KindOf(source));
        }

        [Fact]
        public void TheClockKindNamesEveryClockChoiceSource()
        {
            // The five sources of ClockChoice (D-057) are all known: a new one must be given a kind on purpose.
            foreach (var source in new[] { ClockChoice.Wall, ClockChoice.PlaybackConnection, ClockChoice.PlaybackGlobals, ClockChoice.PlaybackTick, ClockChoice.PlaybackNoTick })
                Assert.NotEqual(PlanClockKind.Unknown, PlanTiming.KindOf(source));
            Assert.Equal(PlanClockKind.Real, PlanTiming.KindOf(ClockChoice.Choose(false, Ny(9, 40), null, null, null).Source));
            Assert.Equal(PlanClockKind.Replay, PlanTiming.KindOf(ClockChoice.Choose(true, Ny(9, 40), Ny(9, 41), null, Ny(9, 41)).Source));
            Assert.Equal(PlanClockKind.Real, PlanTiming.KindOf(ClockChoice.Choose(true, Ny(9, 40), Ny(9, 41), null, null).Source));
        }

        [Fact]
        public void AnUnknownKeyInsideTimingIsRefusedLikeAnyOtherStoredField()
        {
            var s = NewStore();
            FilledChain(s);
            var bad = s.ToJson().Replace("\"firedAt\"", "\"bogus\"");
            Assert.Throws<UnknownFieldException>(() => PlanStore.Parse(bad, null, () => clock));
        }

        // ---- the wire ----

        [Fact]
        public void TheWireTimingIsTheLastKeyWithSixFieldsNullUntilTheyHappen()
        {
            var s = NewStore();
            var d = s.CreateDraft(Draft());
            var j = d.ToJson(FakeData.Tz);
            Assert.Equal("timing", j.Properties.Last().Key);
            var timing = j.Get("timing");
            Assert.Equal(new[] { "draftedAt", "armedAt", "triggerBarClose", "firedAt", "entryFilledAt", "stopAcceptedAt" }, timing.Properties.Select(p => p.Key).ToArray());
            Assert.Equal(j.GetString("createdAt"), Wire(timing, "draftedAt"));           // draftedAt is the plan's createdAt
            foreach (var k in new[] { "armedAt", "triggerBarClose", "firedAt", "entryFilledAt", "stopAcceptedAt" }) Assert.Equal(JsonKind.Null, timing.Get(k).Kind);

            var filled = s.Find(FilledChain(s)).ToJson(FakeData.Tz).Get("timing");
            Assert.Equal("2026-09-25T09:40:42.000-04:00", Wire(filled, "armedAt"));
            Assert.Equal("2026-09-25T09:41:00.000-04:00", Wire(filled, "triggerBarClose"));
            Assert.Equal("2026-09-25T09:41:00.300-04:00", Wire(filled, "firedAt"));
            Assert.Equal("2026-09-25T09:41:00.580-04:00", Wire(filled, "entryFilledAt"));
            Assert.Equal("2026-09-25T09:41:00.730-04:00", Wire(filled, "stopAcceptedAt"));
        }

        [Fact]
        public void NoTimingKeyIsOneTheRedactorScrubs()
        {
            // D-028, D-029: a wire key that matches the credential pattern would come back as "[REDACTED]".
            foreach (var k in new[] { "timing", "draftedAt", "armedAt", "triggerBarClose", "firedAt", "entryFilledAt", "stopAcceptedAt" })
                Assert.False(Redactor.IsSensitiveKey(k), k);
            int scrubbed;
            Redactor.Scrub(Chain().ToJson(FakeData.Tz), out scrubbed);
            Assert.Equal(0, scrubbed);
        }

        [Fact]
        public void AManagementPlanCarriesTimingAfterItsActions()
        {
            var parsed = PlanParser.Parse(BridgeJson.Parse(ManageBody.Replace('\'', '"')));
            Assert.True(parsed.Ok, string.Join("; ", parsed.Issues));
            var s = NewStore();
            var p = s.CreateDraft(parsed.Draft);
            var j = p.ToJson(FakeData.Tz);
            var keys = j.Properties.Select(k => k.Key).ToList();
            Assert.Equal(new[] { "actions", "timing" }, keys.Skip(keys.Count - 2).ToArray());
            Assert.False(p.Timing.Any);                                                  // nothing to fire or fill: only draftedAt and armedAt apply
            Assert.Equal(j.GetString("createdAt"), Wire(j.Get("timing"), "draftedAt"));
            Assert.Null(Wire(j.Get("timing"), "armedAt"));
        }

        [Fact]
        public void ADraftThatCarriesTimingIsRefusedAsAnUnknownField()
        {
            var good = Draft().ToJson();
            Assert.True(PlanParser.Parse(good).Ok);
            var forged = BridgeJson.Parse(good.ToString());
            forged.Add("timing", JsonValue.NewObject().Add("firedAt", JsonValue.String("2026-09-25T09:41:00.300-04:00")));
            var r = PlanParser.Parse(forged);
            Assert.False(r.Ok);
            var issue = r.Issues.Single();
            Assert.Equal(("UNKNOWN_FIELD", "timing"), (issue.Code, issue.Path));
        }

        // ---- plain words ----

        private Plan Chain(PlanClockKind kind = PlanClockKind.Real)
        {
            var s = NewStore();
            return s.Find(FilledChain(s, kind));
        }

        [Fact]
        public void TheFullChainReadsLikeTheTasksExample()
        {
            Assert.Equal("armed 42 s after the draft · fired 300 ms after the bar's close · filled in 280 ms · stop accepted in 150 ms",
                PlanTimingText.Describe(Chain()));
        }

        [Fact]
        public void WhatDidNotHappenIsLeftOut()
        {
            var s = NewStore();
            var d = s.CreateDraft(Draft());
            Assert.Null(PlanTimingText.Describe(s.Find(d.PlanId)));                       // a draft: nothing yet
            Arm(s, d, Ny(9, 40, 42));
            Assert.Equal("armed 42 s after the draft", PlanTimingText.Describe(s.Find(d.PlanId)));
            s.MarkTriggered(d.PlanId, Ny(9, 41), Ny(9, 41, 0, 300));
            Assert.Equal("armed 42 s after the draft · fired 300 ms after the bar's close", PlanTimingText.Describe(s.Find(d.PlanId)));
            s.Stamp(d.PlanId, PlanStage.EntryFilled, Ny(9, 41, 0, 580));                 // filled, the stop never confirmed
            Assert.Equal("armed 42 s after the draft · fired 300 ms after the bar's close · filled in 280 ms", PlanTimingText.Describe(s.Find(d.PlanId)));
            Assert.Null(PlanTimingText.Describe(null));
            Assert.Null(PlanTimingText.Describe(new Plan()));
        }

        [Fact]
        public void ADryRunPlanWouldHaveFired()
        {
            var s = NewStore();
            var d = s.CreateDraft(Draft());
            Arm(s, d, Ny(9, 40, 42));
            s.Stamp(d.PlanId, PlanStage.TriggerBarClose, Ny(9, 41));
            s.Stamp(d.PlanId, PlanStage.Fired, Ny(9, 41, 0, 120));
            var p = s.MarkCancelled(d.PlanId, PlanState.DryRunWouldEnter);
            Assert.Equal("armed 42 s after the draft · would have fired 120 ms after the bar's close", PlanTimingText.Describe(p));
        }

        [Fact]
        public void OnAReplayPlanTheIntervalsThatCrossClocksAreLeftOutAndTheRestSaysReplayTime()
        {
            // createdAt and the fill stamps are the real clock, armedAt, the bar close and firedAt replay time: only
            // "fired … after the bar's close" and "stop accepted in …" have both ends on one clock.
            Assert.Equal("fired 300 ms after the bar's close (replay time) · stop accepted in 150 ms", PlanTimingText.Describe(Chain(PlanClockKind.Replay)));
        }

        [Fact]
        public void WhenTheClockKindIsNotKnownTheIntervalsThatMightCrossClocksAreLeftOutToo()
        {
            // An older plan (no kind recorded): never guess. The two same-clock segments stay, with no "(replay time)" label.
            Assert.Equal("fired 300 ms after the bar's close · stop accepted in 150 ms", PlanTimingText.Describe(Chain(PlanClockKind.Unknown)));
        }

        [Fact]
        public void AReplayPlanNeverShowsAReplayToRealIntervalWhateverTheAccountDoesLater()
        {
            // The review case: a replay plan (dates in the replay, fills in real time days later). The text reads only what the
            // plan recorded at its arm, so a Playback account that is gone or disconnected cannot turn it into "filled in 206 h".
            var p = new Plan
            {
                CreatedAt = new DateTimeOffset(2026, 9, 30, 23, 30, 0, TimeSpan.FromHours(-4)),                       // real
                ArmedAt = new DateTimeOffset(2026, 9, 22, 9, 35, 0, TimeSpan.FromHours(-4)),                          // replay
                Timing =
                {
                    Clock = PlanClockKind.Replay,
                    TriggerBarClose = new DateTimeOffset(2026, 9, 22, 9, 36, 0, TimeSpan.FromHours(-4)),              // replay
                    FiredAt = new DateTimeOffset(2026, 9, 22, 9, 36, 0, 300, TimeSpan.FromHours(-4)),                 // replay
                    EntryFilledAt = new DateTimeOffset(2026, 9, 30, 23, 40, 0, 100, TimeSpan.FromHours(-4)),          // real
                    StopAcceptedAt = new DateTimeOffset(2026, 9, 30, 23, 40, 0, 250, TimeSpan.FromHours(-4)),         // real
                },
            };
            var text = PlanTimingText.Describe(p);
            Assert.Equal("fired 300 ms after the bar's close (replay time) · stop accepted in 150 ms", text);
            Assert.DoesNotContain("filled in", text);
            Assert.DoesNotContain(" h", text);
            p.Timing.Clock = PlanClockKind.Unknown;                                      // an older file: the same stamps, no kind
            Assert.Equal("fired 300 ms after the bar's close · stop accepted in 150 ms", PlanTimingText.Describe(p));
        }

        [Fact]
        public void AnIntervalThatWouldBeNegativeIsNeverShown()
        {
            var p = new Plan
            {
                CreatedAt = Ny(9, 40), ArmedAt = Ny(9, 39),                              // armed "before" the draft: two clocks
                Timing = { Clock = PlanClockKind.Real, TriggerBarClose = Ny(9, 41), FiredAt = Ny(9, 40, 59), EntryFilledAt = Ny(9, 40, 58), StopAcceptedAt = Ny(9, 40, 58, 150) },
            };
            Assert.Equal("stop accepted in 150 ms", PlanTimingText.Describe(p));
        }

        [Fact]
        public void AManagementActionSaysHowLongAfterTheBarClosedOnlyOnARealClockPlan()
        {
            var a = new PlanAction { Time = Ny(9, 41, 1, 400), BarTime = Ny(9, 41), Kind = "move_stop", Text = "moved the stop" };
            Assert.Equal("1.4 s after the bar's close", PlanTimingText.AfterBarClose(a, PlanClockKind.Real));
            Assert.Null(PlanTimingText.AfterBarClose(a, PlanClockKind.Replay));          // replay: the action's time is the real clock
            Assert.Null(PlanTimingText.AfterBarClose(a, PlanClockKind.Unknown));         // not known: never guess
            Assert.Null(PlanTimingText.AfterBarClose(new PlanAction { Time = Ny(9, 41, 1) }, PlanClockKind.Real));                       // no bar time
            Assert.Null(PlanTimingText.AfterBarClose(new PlanAction { Time = Ny(9, 40, 59), BarTime = Ny(9, 41) }, PlanClockKind.Real));  // negative
            Assert.Null(PlanTimingText.AfterBarClose(null, PlanClockKind.Real));
        }

        // ---- the AddOn is not built by these tests: source guards, as HostChartTests has for A13 ----

        [Fact]
        public void EveryArmInThePlansHandlerRecordsItsClockKindAndTheFireTimeIsTheSnapshotsClock()
        {
            var addOn = Path.Combine(RepoPaths.Root, "addon", "AddOns", "AgentBridge");
            var handler = File.ReadAllText(Path.Combine(addOn, "PlansHandler.cs"));
            // The trader's Arm, the agent's arm_plan on his words (D-062: amended openly, spec §7.1) and the trade's management start are
            // the three ways a plan becomes armed; each notes the kind of clock its arm read, right after the store armed it. A fourth
            // arm path must do the same (and update this count).
            Assert.Equal(3, Regex.Matches(handler, @"\bstore\.(Arm|ArmWithTrade)\(").Count);
            Assert.Equal(2, Regex.Matches(handler, @"NoteClock\(planId, clock\);").Count);   // ArmFromWindow and ArmByAgent
            Assert.Contains("NoteClock(planId, clock);", handler);
            Assert.Contains("NoteClock(childId, clock);", handler);
            Assert.DoesNotContain("IsReplay(", handler);                                 // never asked of the account when the text is drawn
            Assert.DoesNotContain("IsReplay(", File.ReadAllText(Path.Combine(addOn, "PlanCards.cs")));
            // Fix 2: nothing new runs before the entry is sent: the fire time is the clock the checks already used.
            Assert.Contains("var firedAt = snap.Now;", File.ReadAllText(Path.Combine(addOn, "PlanEngine.cs")));
        }

        [Theory]
        [InlineData(0, "0 ms")]
        [InlineData(1, "1 ms")]
        [InlineData(150, "150 ms")]
        [InlineData(280, "280 ms")]
        [InlineData(999, "999 ms")]
        [InlineData(1000, "1 s")]
        [InlineData(1400, "1.4 s")]
        [InlineData(1449, "1.4 s")]
        [InlineData(1450, "1.5 s")]
        [InlineData(2000, "2 s")]
        [InlineData(9949, "9.9 s")]
        [InlineData(9950, "10 s")]
        [InlineData(10000, "10 s")]
        [InlineData(42000, "42 s")]
        [InlineData(59499, "59 s")]
        [InlineData(59500, "1 min")]
        [InlineData(125000, "2 min 5 s")]
        [InlineData(3600000, "1 h")]
        [InlineData(3900000, "1 h 5 min")]
        [InlineData(90000000, "25 h")]
        public void DurationsUseOneUnitRule(long ms, string expected)
        {
            Assert.Equal(expected, PlanTimingText.Duration(TimeSpan.FromMilliseconds(ms)));
        }

        [Fact]
        public void DurationRoundsHalfAMillisecondUpAndNeverShowsANegative()
        {
            Assert.Equal("0 ms", PlanTimingText.Duration(TimeSpan.FromTicks(4999)));
            Assert.Equal("1 ms", PlanTimingText.Duration(TimeSpan.FromTicks(5000)));
            Assert.Equal("0 ms", PlanTimingText.Duration(TimeSpan.FromSeconds(-3)));
        }
    }
}
