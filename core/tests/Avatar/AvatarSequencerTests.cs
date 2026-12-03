using System;
using System.Collections.Generic;
using AgentBridge.Core.Avatar;
using Xunit;

namespace AgentBridge.Core.Tests.Avatar
{
    /// <summary>
    /// T-138: every move plays to its end and holds before the next one. The scenarios feed the sequencer the way the two
    /// 250 ms timers do (the inputs, then <see cref="AvatarMoments.Pick"/>, then the sequencer), at fixed times.
    /// </summary>
    public class AvatarSequencerTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 10, 2, 14, 0, 0, DateTimeKind.Utc);

        /// <summary>A feed: what the bridge knows, and a sequencer reading it at the times the test chooses (rising).</summary>
        private sealed class Feed
        {
            public readonly AvatarSequencer Seq = new AvatarSequencer();
            public readonly AvatarInputs In = new AvatarInputs();
            public string Tool;
            public long Fills;

            public static DateTime At(double seconds) { return T0.AddMilliseconds(Math.Round(seconds * 1000)); }

            public void Call(double seconds, AvatarCall kind, string tool)
            {
                In.LastCall = kind;
                In.LastCallUtc = At(seconds);
                Tool = tool;
            }

            public void Fill(double seconds)
            {
                In.LastFillUtc = At(seconds);
                Fills++;
            }

            public AvatarShown Step(double seconds)
            {
                In.NowUtc = At(seconds);
                return Seq.Step(In, Tool, Fills);
            }

            /// <summary>Reads at every 250 ms from..to (both included), like the timers, and returns the last answer.</summary>
            public AvatarShown Tick(double from, double to)
            {
                AvatarShown s = null;
                for (double t = from; t <= to + 1e-9; t += 0.25) s = Step(t);
                return s;
            }

            public void Expect(double seconds, AvatarMoment moment)
            {
                var s = Step(seconds);
                Assert.True(s.Moment == moment, "at " + seconds + " s Kaze shows " + s.Moment + ", expected " + moment);
            }
        }

        // ---- the numbers ----

        [Fact]
        public void MoveLengthsAreTheAnimationLengths()
        {
            Assert.Equal(1.5, AvatarSequencer.HoldSeconds);
            Assert.Equal(3.0, AvatarSequencer.MoveSeconds(AvatarMoment.Working));
            Assert.Equal(2.4, AvatarSequencer.MoveSeconds(AvatarMoment.Done));
            Assert.Equal(4.0, AvatarSequencer.MoveSeconds(AvatarMoment.Draft));
            Assert.Equal(3.2, AvatarSequencer.MoveSeconds(AvatarMoment.Fill));
            Assert.Equal(3.2, AvatarSequencer.MoveSeconds(AvatarMoment.Refused));
            Assert.Equal(2.4, AvatarSequencer.MoveSeconds(AvatarMoment.Reading));
            Assert.Equal(4.5, AvatarSequencer.WindowSeconds(AvatarMoment.Working), 9);
            Assert.Equal(3.9, AvatarSequencer.WindowSeconds(AvatarMoment.Done), 9);
            Assert.Equal(5.5, AvatarSequencer.WindowSeconds(AvatarMoment.Draft), 9);
        }

        [Fact]
        public void RestIsNotAMoveAndHasNoHold()
        {
            foreach (var m in new[] { AvatarMoment.Idle, AvatarMoment.Awake, AvatarMoment.OnGuard })
            {
                Assert.True(AvatarSequencer.IsRest(m));
                Assert.Equal(0, AvatarSequencer.MoveSeconds(m));
                Assert.Equal(0, AvatarSequencer.WindowSeconds(m));
                Assert.False(AvatarSequencer.CutsIn(m));
            }
            foreach (var m in new[] { AvatarMoment.Worried, AvatarMoment.Fill, AvatarMoment.Refused }) Assert.True(AvatarSequencer.CutsIn(m));
            foreach (var m in new[] { AvatarMoment.Reading, AvatarMoment.Working, AvatarMoment.Done, AvatarMoment.Draft })
            {
                Assert.False(AvatarSequencer.CutsIn(m));
                Assert.False(AvatarSequencer.IsRest(m));
                Assert.True(AvatarSequencer.WindowSeconds(m) > AvatarSequencer.HoldSeconds);
            }
        }

        // ---- the acceptance cases ----

        [Fact]
        public void AChangeCallShowsAllOfWorkingThenAllOfDoneThenAwake()
        {
            var f = new Feed();
            f.Call(0, AvatarCall.Change, "draw_zone");
            f.Expect(0, AvatarMoment.Working);
            f.Expect(0.25, AvatarMoment.Working);
            f.Expect(1.0, AvatarMoment.Working);
            f.Expect(1.25, AvatarMoment.Working);     // Pick says Done now: it waits its turn
            f.Expect(2.5, AvatarMoment.Working);
            f.Expect(3.5, AvatarMoment.Working);      // Pick says Awake now: Done must not be lost
            f.Expect(4.499, AvatarMoment.Working);    // Working: its 3.0 s move and the 1.5 s hold = 4.5 s
            f.Expect(4.5, AvatarMoment.Done);         // Done's own window (1.2 s to 3.6 s) passed, and it is still shown whole
            f.Expect(6.0, AvatarMoment.Done);
            f.Expect(8.399, AvatarMoment.Done);       // 2.4 s + 1.5 s hold = 3.9 s
            f.Expect(8.4, AvatarMoment.Awake);
            f.Expect(30, AvatarMoment.Awake);
            f.Expect(61, AvatarMoment.Idle);
        }

        [Fact]
        public void TheLinesOfThatChangeCallAreTheToolsOwn()
        {
            var f = new Feed();
            f.Call(0, AvatarCall.Change, "draw_zone");
            f.Tick(0, 4.25);
            var working = f.Step(4.4);
            Assert.Equal(AvatarMoment.Working, working.Moment);
            Assert.Equal("Drawing a zone on your chart.", AvatarSay.Text(working.Moment, working.Tool));
            var done = f.Step(4.5);
            Assert.Equal(AvatarMoment.Done, done.Moment);
            Assert.Equal("Zone drawn.", AvatarSay.Text(done.Moment, done.Tool));
        }

        [Fact]
        public void AReadDuringWorkingDoesNotCutIt()
        {
            var f = new Feed();
            f.Call(0, AvatarCall.Change, "draw_zone");
            f.Tick(0, 0.75);
            f.Call(1.0, AvatarCall.Read, "get_chart");
            for (double t = 1.0; t < 4.5; t += 0.25) f.Expect(t, AvatarMoment.Working);
            var reading = f.Step(4.5);
            Assert.Equal(AvatarMoment.Reading, reading.Moment);       // the read waited; it shows after, though its own 3 s window ended at 4.0 s
            Assert.Equal("Checking one of your charts.", AvatarSay.Text(reading.Moment, reading.Tool));
            f.Expect(8.3, AvatarMoment.Reading);                      // Reading's 2.4 s move and the hold: 3.9 s
            f.Expect(8.4, AvatarMoment.Awake);
        }

        [Fact]
        public void ADraftFollowedByReadsStillPlaysFourSecondsPlusTheHold()
        {
            var f = new Feed();
            f.Call(0, AvatarCall.Draft, "draft_plan");
            for (double t = 0; t < 1.0; t += 0.25) f.Expect(t, AvatarMoment.Draft);
            f.Call(1.0, AvatarCall.Read, "get_bars");      // from here Pick says Reading: it used to cut the Draft
            for (double t = 1.0; t < 3.0; t += 0.25) f.Expect(t, AvatarMoment.Draft);
            f.Call(3.0, AvatarCall.Read, "get_indicator_values");
            for (double t = 3.0; t < 5.5; t += 0.25) f.Expect(t, AvatarMoment.Draft);
            f.Expect(5.499, AvatarMoment.Draft);
            var next = f.Step(5.5);
            Assert.Equal(AvatarMoment.Reading, next.Moment);
            Assert.Equal("Reading your indicator values.", AvatarSay.Text(next.Moment, next.Tool));   // the newest read wins the slot
        }

        [Fact]
        public void ADraftAloneIsHeldOnWhileItIsStillWanted()
        {
            var f = new Feed();
            f.Call(0, AvatarCall.Draft, "draft_plan");
            var first = f.Step(0);
            f.Tick(0, 9.75);                          // Pick wants Draft for 10 s; the move is only 4 s, so it is not restarted
            Assert.Equal(first.Serial, f.Step(9.75).Serial);
            f.Expect(9.75, AvatarMoment.Draft);
            f.Expect(10.0, AvatarMoment.Awake);       // no longer wanted, and its window is long over: no further wait
        }

        [Fact]
        public void FillCutsInAtOnceAndDropsWhatWasWaiting()
        {
            var f = new Feed();
            f.Call(0, AvatarCall.Change, "draw_zone");
            f.Tick(0, 1.5);
            f.Expect(1.5, AvatarMoment.Working);
            f.Fill(1.75);
            var s = f.Step(1.75);
            Assert.Equal(AvatarMoment.Fill, s.Moment);
            f.Tick(2, 6.0);
            f.Expect(6.4, AvatarMoment.Fill);          // 3.2 s + 1.5 s hold = 4.7 s, from 1.75 s
            f.Expect(6.45, AvatarMoment.Awake);        // the waiting Done (wanted before the fill) is gone: it would be stale
        }

        [Fact]
        public void WorriedCutsInAndStaysWhileItIsWanted()
        {
            var f = new Feed();
            f.Call(0, AvatarCall.Read, "get_bars");
            f.Expect(0, AvatarMoment.Reading);
            f.In.DataLost = true;
            f.Expect(0.25, AvatarMoment.Worried);
            f.Tick(0.5, 30);
            f.Expect(30, AvatarMoment.Worried);
            f.In.DataLost = false;                     // all clear long after its window: back to rest at once
            f.Expect(30.25, AvatarMoment.Awake);
        }

        [Fact]
        public void WorriedIsHeldForItsWindowEvenIfTheCauseGoesAway()
        {
            var f = new Feed();
            f.In.DataLost = true;
            f.Expect(0, AvatarMoment.Worried);
            f.In.DataLost = false;
            f.Expect(1.0, AvatarMoment.Worried);       // 2.6 s + 1.5 s hold = 4.1 s
            f.Expect(4.099, AvatarMoment.Worried);
            f.Expect(4.1, AvatarMoment.Idle);
        }

        [Fact]
        public void ACutInThatIsWantedAgainDropsWhatWasWaiting()
        {
            // found by the random feeds: Worried shown, the cause goes away, a draft waits for Worried's window, the cause
            // comes back. Worried is still what is wanted, so it stays (the same answer at the same instant) and the
            // stale draft is dropped.
            var s = new AvatarSequencer();
            Assert.Equal(AvatarMoment.Worried, s.Step(Feed.At(0), AvatarMoment.Worried, null, 0).Moment);
            Assert.Equal(AvatarMoment.Worried, s.Step(Feed.At(1), AvatarMoment.Draft, "draft_plan", 0).Moment);
            Assert.Equal(AvatarMoment.Worried, s.Step(Feed.At(5), AvatarMoment.Worried, null, 0).Moment);
            Assert.Equal(AvatarMoment.Worried, s.Step(Feed.At(5), AvatarMoment.Worried, null, 0).Moment);
            Assert.Equal(AvatarMoment.Awake, s.Step(Feed.At(6), AvatarMoment.Awake, null, 0).Moment);
        }

        [Fact]
        public void RefusedCutsInOnAWorkingMove()
        {
            var f = new Feed();
            f.In.ChangeCallsInFlight = 1;              // a change call in flight: Working
            f.Expect(0, AvatarMoment.Working);
            f.Expect(1.0, AvatarMoment.Working);
            f.In.ChangeCallsInFlight = 0;
            f.Call(1.25, AvatarCall.Refused, "draw_zone");   // it was refused
            var s = f.Step(1.25);
            Assert.Equal(AvatarMoment.Refused, s.Moment);
            Assert.Equal("That didn't go through. The reason is in Activity.", AvatarSay.Text(s.Moment, s.Tool));
            f.Expect(4.0, AvatarMoment.Refused);       // Pick's own window (4 s) is over at 5.25 s; the move and hold run to 5.95 s
            f.Expect(5.9, AvatarMoment.Refused);
            f.Expect(5.95, AvatarMoment.Awake);
        }

        [Fact]
        public void TheSameTimestampGivesTheSameMoment()
        {
            var f = new Feed();
            f.Call(0, AvatarCall.Change, "draw_zone");
            foreach (double t in new[] { 0, 0.25, 1.2, 1.25, 3.6, 4.5, 4.5, 8.4, 8.4, 9.0, 9.0 })
            {
                var a = f.Step(t);
                var b = f.Step(t);
                Assert.Equal(a.Moment, b.Moment);
                Assert.Equal(a.Serial, b.Serial);
                Assert.Equal(a.StartedUtc, b.StartedUtc);
            }
            // two sequencers, one feed: two timers reading it at the same instants agree at every instant
            var g1 = new Feed();
            var g2 = new Feed();
            foreach (var g in new[] { g1, g2 }) g.Call(0, AvatarCall.Draft, "draft_plan");
            for (double t = 0; t <= 20; t += 0.25) Assert.Equal(g1.Step(t).Moment, g2.Step(t).Moment);
        }

        [Fact]
        public void AnOlderTimestampNeverRewindsIt()
        {
            var s = new AvatarSequencer();
            var late = s.Step(Feed.At(10), AvatarMoment.Reading, "get_bars", 0);
            var early = s.Step(Feed.At(9), AvatarMoment.Awake, null, 0);   // the other timer, a moment behind
            Assert.Equal(AvatarMoment.Reading, early.Moment);
            Assert.Equal(late.Serial, early.Serial);
            Assert.Equal(AvatarMoment.Reading, s.Step(Feed.At(10), AvatarMoment.Awake, null, 0).Moment);
        }

        // ---- the rules, one by one ----

        [Fact]
        public void RestNeverCutsAMoveAndNeverWaits()
        {
            foreach (var rest in new[] { AvatarMoment.Idle, AvatarMoment.Awake, AvatarMoment.OnGuard })
            {
                var s = new AvatarSequencer();
                Assert.Equal(AvatarMoment.Working, s.Step(Feed.At(0), AvatarMoment.Working, "draw_zone", 0).Moment);
                Assert.Equal(AvatarMoment.Working, s.Step(Feed.At(1), rest, null, 0).Moment);
                Assert.Equal(AvatarMoment.Working, s.Step(Feed.At(4.4), rest, null, 0).Moment);
                Assert.Equal(rest, s.Step(Feed.At(4.5), rest, null, 0).Moment);
            }
        }

        [Fact]
        public void RestWaitsForNothingAndShowsAtOnce()
        {
            var s = new AvatarSequencer();
            Assert.Equal(AvatarMoment.Awake, s.Step(Feed.At(0), AvatarMoment.Awake, null, 0).Moment);
            Assert.Equal(AvatarMoment.Reading, s.Step(Feed.At(1), AvatarMoment.Reading, "get_bars", 0).Moment);   // a move starts at once
            var t = new AvatarSequencer();
            Assert.Equal(AvatarMoment.Awake, t.Step(Feed.At(0), AvatarMoment.Awake, null, 0).Moment);
            Assert.Equal(AvatarMoment.Idle, t.Step(Feed.At(61), AvatarMoment.Idle, null, 0).Moment);              // rest to rest: no hold
            Assert.Equal(AvatarMoment.OnGuard, t.Step(Feed.At(62), AvatarMoment.OnGuard, null, 0).Moment);
        }

        [Fact]
        public void OnGuardWaitsForTheMoveToFinishAndTheDoneStillComesFirst()
        {
            var f = new Feed();
            f.Call(0, AvatarCall.Change, "draw_zone");
            f.Tick(0, 1.75);                           // Done is wanted from 1.2 s: queued
            f.In.PlansOnGuard = 1;                     // a plan is armed at 2 s: OnGuard outranks Done from here
            for (double t = 2.0; t < 4.5; t += 0.25) f.Expect(t, AvatarMoment.Working);
            f.Expect(4.5, AvatarMoment.Done);
            f.Expect(8.3, AvatarMoment.Done);
            f.Expect(8.4, AvatarMoment.OnGuard);
        }

        [Fact]
        public void TheNewestWantedMomentWinsTheSlot()
        {
            var s = new AvatarSequencer();
            Assert.Equal(AvatarMoment.Reading, s.Step(Feed.At(0), AvatarMoment.Reading, "get_bars", 0).Moment);
            s.Step(Feed.At(1), AvatarMoment.Working, "draw_zone", 0);
            s.Step(Feed.At(2), AvatarMoment.Draft, "draft_plan", 0);
            var next = s.Step(Feed.At(3.9), AvatarMoment.Awake, null, 0);
            Assert.Equal(AvatarMoment.Draft, next.Moment);
            Assert.Equal("draft_plan", next.Tool);
            Assert.Equal(AvatarMoment.Awake, s.Step(Feed.At(3.9 + 5.5), AvatarMoment.Awake, null, 0).Moment);   // the Working that lost was dropped
        }

        [Fact]
        public void ANewerWantOfTheMomentOnScreenDropsWhatWaited()
        {
            // Reading shown, a change call queues Working, then a newer read makes Reading wanted again. Reading is the
            // newest wanted moment, so the older Working must not start behind it ("newest wins").
            var s = new AvatarSequencer();
            var first = s.Step(Feed.At(0), AvatarMoment.Reading, "get_bars", 0);
            Assert.Equal(AvatarMoment.Reading, s.Step(Feed.At(1), AvatarMoment.Working, "draw_zone", 0).Moment);   // waits
            Assert.Equal(AvatarMoment.Reading, s.Step(Feed.At(2), AvatarMoment.Reading, "get_chart", 0).Moment);   // the newest want is Reading: Working is dropped
            var next = s.Step(Feed.At(3.9), AvatarMoment.Reading, "get_chart", 0);                                   // Reading's window is over: Working must not start
            Assert.Equal(AvatarMoment.Reading, next.Moment);
            Assert.Equal(first.Serial, next.Serial);                                                                  // and nothing restarted
            Assert.Equal(AvatarMoment.Awake, s.Step(Feed.At(6), AvatarMoment.Awake, null, 0).Moment);              // it does not come later either
        }

        [Fact]
        public void AReadAfterAChangeCallKeepsReadingGoingAndWorkingDoesNotComeLate()
        {
            var f = new Feed();
            f.Call(0, AvatarCall.Read, "get_bars");
            f.Expect(0, AvatarMoment.Reading);
            f.Call(1.0, AvatarCall.Change, "draw_zone");       // Pick says Working: it waits behind Reading
            f.Expect(1.0, AvatarMoment.Reading);
            f.Expect(1.5, AvatarMoment.Reading);
            f.Call(2.0, AvatarCall.Read, "get_chart");         // Pick says Reading again: the newest, and the one on screen
            for (double t = 2.0; t < 5.0; t += 0.25) f.Expect(t, AvatarMoment.Reading);   // Working does not start at 3.9 s
            f.Expect(5.0, AvatarMoment.Awake);                 // the reads were over at 5.0 s; no late Working
        }

        [Fact]
        public void AWaitingMomentNobodyCameBackForIsDroppedNotShownLate()
        {
            var s = new AvatarSequencer();
            s.Step(Feed.At(0), AvatarMoment.Reading, "get_bars", 0);
            s.Step(Feed.At(1), AvatarMoment.Working, "draw_zone", 0);      // waits behind Reading
            // nobody steps for ten minutes: the windows were closed, or the UI thread was stuck
            var next = s.Step(Feed.At(600), AvatarMoment.Awake, null, 0);
            Assert.Equal(AvatarMoment.Awake, next.Moment);                  // not Working for 4.5 s, ten minutes late
            Assert.Equal(AvatarMoment.Awake, s.Step(Feed.At(604), AvatarMoment.Awake, null, 0).Moment);
        }

        [Fact]
        public void TheAgeCapIsTheLongestWindow()
        {
            Assert.Equal(5.5, AvatarSequencer.LongestWindowSeconds, 9);        // the Draft: 4.0 s and the hold
            foreach (AvatarMoment m in Enum.GetValues(typeof(AvatarMoment)))
                Assert.True(AvatarSequencer.WindowSeconds(m) <= AvatarSequencer.LongestWindowSeconds, m.ToString());
        }

        [Fact]
        public void AWaitingMomentIsStaleOnlyPastTheLongestWindow()
        {
            // queued at 0 s behind a Draft: still shown when the Draft's window ends (5.5 s), dropped if asked 1 ms later
            foreach (int lateMs in new[] { 0, 1 })
            {
                var s = new AvatarSequencer();
                s.Step(Feed.At(0), AvatarMoment.Draft, "draft_plan", 0);
                s.Step(Feed.At(0), AvatarMoment.Working, "draw_zone", 0);
                var next = s.Step(Feed.At(5.5 + lateMs / 1000.0), AvatarMoment.Awake, null, 0);
                Assert.Equal(lateMs == 0 ? AvatarMoment.Working : AvatarMoment.Awake, next.Moment);
            }
        }

        [Fact]
        public void AWaitingMomentThatKeepsBeingWantedIsNeverStale()
        {
            // the age is the time since it was last wanted, so a moment that stays wanted behind a long move still shows
            var s = new AvatarSequencer();
            s.Step(Feed.At(0), AvatarMoment.Draft, "draft_plan", 0);
            for (double t = 0.25; t < 5.5; t += 0.25) s.Step(Feed.At(t), AvatarMoment.Working, "draw_zone", 0);
            Assert.Equal(AvatarMoment.Working, s.Step(Feed.At(5.5), AvatarMoment.Working, "draw_zone", 0).Moment);
        }

        [Fact]
        public void AMomentThatIsStillWantedIsNotRestarted()
        {
            var f = new Feed();
            f.In.ChangeCallsInFlight = 1;              // a slow change call, in flight for 20 s
            var first = f.Step(0);
            for (double t = 0; t <= 20; t += 0.25)
            {
                var s = f.Step(t);
                Assert.Equal(AvatarMoment.Working, s.Moment);
                Assert.Equal(first.Serial, s.Serial);
                Assert.Equal(first.StartedUtc, s.StartedUtc);
            }
            f.In.ChangeCallsInFlight = 0;
            f.Call(20, AvatarCall.Change, "apply_chart_template");
            f.Expect(20.5, AvatarMoment.Working);
            f.Expect(21.2, AvatarMoment.Done);         // Working long since played to its end and held: Done follows at once
            f.Expect(24.0, AvatarMoment.Done);
            f.Expect(24.9, AvatarMoment.Done);
            f.Expect(25.1, AvatarMoment.Awake);
        }

        [Fact]
        public void TheLineFollowsTheCallWithoutRestartingTheMove()
        {
            var f = new Feed();
            f.In.ChangeCallsInFlight = 1;              // in flight: the tool is not known yet
            var inFlight = f.Step(0);
            Assert.Equal(AvatarMoment.Working, inFlight.Moment);
            Assert.Null(inFlight.Tool);
            Assert.Equal("Working on it…", AvatarSay.Text(inFlight.Moment, inFlight.Tool));
            f.In.ChangeCallsInFlight = 0;
            f.Call(0.5, AvatarCall.Change, "set_chart_period");
            var answered = f.Step(0.5);
            Assert.Equal(AvatarMoment.Working, answered.Moment);
            Assert.Equal(inFlight.Serial, answered.Serial);
            Assert.Equal(inFlight.StartedUtc, answered.StartedUtc);
            Assert.Equal("Changing your chart's timeframe.", AvatarSay.Text(answered.Moment, answered.Tool));
        }

        [Fact]
        public void ANewFillWhileFillShowsPlaysItAgain()
        {
            var f = new Feed();
            f.Fill(0);
            var first = f.Step(0);
            Assert.Equal(AvatarMoment.Fill, first.Moment);
            Assert.Equal(first.Serial, f.Step(1).Serial);
            f.Fill(2.0);                               // a second fill during the slash
            var again = f.Step(2.0);
            Assert.Equal(AvatarMoment.Fill, again.Moment);
            Assert.NotEqual(first.Serial, again.Serial);
            Assert.Equal(Feed.At(2.0), again.StartedUtc);
            f.Expect(6.6, AvatarMoment.Fill);          // a full 3.2 s + 1.5 s hold from the second fill: 2.0 s + 4.7 s
            f.Expect(6.7, AvatarMoment.Idle);
        }

        [Fact]
        public void AFillAfterTheHoldStartsAFreshOne()
        {
            var f = new Feed();
            f.Fill(0);
            f.Expect(0, AvatarMoment.Fill);
            f.Expect(4.7, AvatarMoment.Idle);
            f.Fill(10);
            var s = f.Step(10);
            Assert.Equal(AvatarMoment.Fill, s.Moment);
            Assert.Equal(Feed.At(10), s.StartedUtc);
        }

        [Fact]
        public void ResetStartsAfresh()
        {
            var s = new AvatarSequencer();
            s.Step(Feed.At(0), AvatarMoment.Working, "draw_zone", 0);
            s.Step(Feed.At(1), AvatarMoment.Done, "draw_zone", 0);          // queued
            s.Reset();
            var next = s.Step(Feed.At(2), AvatarMoment.Awake, null, 0);     // nothing is waited for, nothing is queued
            Assert.Equal(AvatarMoment.Awake, next.Moment);
            Assert.Equal(AvatarMoment.Awake, s.Step(Feed.At(10), AvatarMoment.Awake, null, 0).Moment);
        }

        [Fact]
        public void NoInputsIsIdle()
        {
            var s = new AvatarSequencer();
            Assert.Equal(AvatarMoment.Idle, s.Step(null, null, 0).Moment);
        }

        // ---- invariants over many random feeds ----

        [Fact]
        public void RandomFeedsNeverCutAMoveShortExceptByWorriedFillOrRefused()
        {
            int changes = 0, cutIns = 0, queuedShown = 0;
            for (int seed = 0; seed < 400; seed++)
            {
                var rnd = new Random(seed);
                var f = new Feed();
                AvatarShown prev = null;
                for (int tick = 0; tick < 480; tick++)     // two minutes at 250 ms
                {
                    double t = tick * 0.25;
                    int roll = rnd.Next(100);
                    if (roll < 4) f.Call(t, AvatarCall.Read, "get_bars");
                    else if (roll < 6) f.Call(t, AvatarCall.Change, "draw_zone");
                    else if (roll < 7) f.Call(t, AvatarCall.Draft, "draft_plan");
                    else if (roll < 8) f.Call(t, AvatarCall.Refused, "draw_line");
                    else if (roll < 9) f.Fill(t);
                    if (rnd.Next(100) < 2) f.In.PlansOnGuard = 1 - f.In.PlansOnGuard;
                    if (rnd.Next(100) < 1) f.In.DataLost = !f.In.DataLost;
                    if (rnd.Next(100) < 1) f.In.PlansHeld = 1 - f.In.PlansHeld;
                    if (rnd.Next(100) < 4) f.In.ChangeCallsInFlight = 1 - f.In.ChangeCallsInFlight;

                    var shown = f.Step(t);
                    var wanted = AvatarMoments.Pick(f.In);

                    // the same timestamp, the same answer
                    var again = f.Step(t);
                    Assert.Equal(shown.Moment, again.Moment);
                    Assert.Equal(shown.Serial, again.Serial);

                    // Worried, Fill and Refused cut in at once
                    if (AvatarSequencer.CutsIn(wanted)) Assert.Equal(wanted, shown.Moment);

                    if (prev != null)
                    {
                        Assert.True(shown.Serial >= prev.Serial);
                        if (prev.Moment != shown.Moment)
                        {
                            changes++;
                            if (AvatarSequencer.CutsIn(shown.Moment)) cutIns++;
                            else if (!AvatarSequencer.IsRest(prev.Moment))
                            {
                                // a move was left without a cut-in: it had played its whole window
                                double played = (shown.StartedUtc - prev.StartedUtc).TotalSeconds;
                                Assert.True(played >= AvatarSequencer.WindowSeconds(prev.Moment) - 1e-6,
                                    "seed " + seed + " at " + t + " s: " + prev.Moment + " was left after " + played + " s of " + AvatarSequencer.WindowSeconds(prev.Moment));
                                if (wanted != shown.Moment) queuedShown++;
                            }
                        }
                    }
                    prev = again;
                }
            }
            // the run really exercised the rules
            Assert.True(changes > 2000, "changes " + changes);
            Assert.True(cutIns > 100, "cut-ins " + cutIns);
            Assert.True(queuedShown > 100, "queued moments shown " + queuedShown);
        }
    }
}
