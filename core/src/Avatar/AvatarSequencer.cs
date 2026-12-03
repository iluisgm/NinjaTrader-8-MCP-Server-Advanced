using System;

namespace AgentBridge.Core.Avatar
{
    /// <summary>
    /// What Kaze shows now, from <see cref="AvatarSequencer"/> (T-138). Immutable: any change makes a new one.
    /// </summary>
    public sealed class AvatarShown
    {
        public AvatarShown(AvatarMoment moment, string tool, DateTime startedUtc, int serial)
        {
            Moment = moment;
            Tool = tool;
            StartedUtc = startedUtc;
            Serial = serial;
        }

        public AvatarMoment Moment { get; }

        /// <summary>The tool whose call this is about (it gives the line), or null: no call to name, or not known yet.</summary>
        public string Tool { get; }

        /// <summary>When this showing began (UTC).</summary>
        public DateTime StartedUtc { get; }

        /// <summary>Counts the starts: a new moment, or a fill played again. The same serial is the same showing.</summary>
        public int Serial { get; }
    }

    /// <summary>
    /// Lets every move play to its end (T-138, owner 2026-10-02: "the moves look rushed"). <see cref="AvatarMoments.Pick"/>
    /// says what is wanted from the last call and its age; this decides what is shown. Rules:
    /// <list type="bullet">
    /// <item>A move that starts is shown for its length (<see cref="MoveSeconds"/>, the length of the animation) plus a hold
    /// of <see cref="HoldSeconds"/> (K1), so the last frame stays on screen before the next moment starts.</item>
    /// <item>A moment wanted meanwhile waits in one slot; the newest wins. It is shown when the move is over, even if its
    /// own window has passed, so a change call shows the whole Working move and then the whole Done move. If the moment on
    /// screen is wanted again after that, it is the newest and what waited is dropped; so is a waiting moment that nobody
    /// has asked for within <see cref="LongestWindowSeconds"/> (the timers stopped: it would come out stale).</item>
    /// <item>Worried, Fill and Refused cut in at once. Idle, Awake and OnGuard (rest) never cut a move and never wait.</item>
    /// <item>A moment that is still wanted stays: nothing restarts it. A new fill while Fill shows plays it again.</item>
    /// </list>
    /// Pure in the sense that matters for two timers reading it (the window header and the floating Kaze): no clock of its
    /// own, the time is an input, and the same timestamp always gives the same moment. An older timestamp never rewinds it.
    /// Not thread-safe: the caller (AvatarFeed) holds a lock around <see cref="Step(DateTime, AvatarMoment, string, long)"/>.
    /// </summary>
    public sealed class AvatarSequencer
    {
        /// <summary>The pause after each move before the next one (K1: 1.5 s).</summary>
        public const double HoldSeconds = 1.5;

        private AvatarShown shown;
        private DateTime last = DateTime.MinValue;
        private int serial;
        private long shownFills;
        private bool queued;
        private AvatarMoment queuedMoment;
        private string queuedTool;
        private DateTime queuedAtUtc;   // the last time the waiting moment was wanted

        /// <summary>
        /// The longest any moment is shown at least: the Draft, 4.0 s and the 1.5 s hold. A moment waits only while a move is
        /// on, so one that waited longer than this was queued by a move that ended long ago (nobody asked for the moment
        /// meanwhile: the windows were closed, or the UI thread was stuck). It is stale and dropped, not shown late.
        /// </summary>
        public static readonly double LongestWindowSeconds = Longest();

        private static readonly TimeSpan LongestSpan = TimeSpan.FromTicks((long)Math.Round(LongestWindowSeconds * TimeSpan.TicksPerSecond));

        private static double Longest()
        {
            double longest = 0;
            foreach (AvatarMoment m in Enum.GetValues(typeof(AvatarMoment))) longest = Math.Max(longest, WindowSeconds(m));
            return longest;
        }

        /// <summary>
        /// How long the move plays, in seconds: the length of its animation in KazeView, which uses these numbers too.
        /// Reading and Worried are loops, so their move is one cycle. 0 for rest (Idle, Awake, OnGuard): not a move.
        /// </summary>
        public static double MoveSeconds(AvatarMoment m)
        {
            switch (m)
            {
                case AvatarMoment.Reading: return 2.4;
                case AvatarMoment.Working: return 3.0;
                case AvatarMoment.Done: return 2.4;
                case AvatarMoment.Draft: return 4.0;
                case AvatarMoment.Fill: return 3.2;
                case AvatarMoment.Refused: return 3.2;
                case AvatarMoment.Worried: return 2.6;
                default: return 0;
            }
        }

        /// <summary>How long a moment is shown at least once it starts: its move plus the hold. 0 for rest.</summary>
        public static double WindowSeconds(AvatarMoment m)
        {
            double move = MoveSeconds(m);
            return move > 0 ? move + HoldSeconds : 0;
        }

        /// <summary>Worried, Fill and Refused interrupt whatever is shown.</summary>
        public static bool CutsIn(AvatarMoment m)
        {
            return m == AvatarMoment.Worried || m == AvatarMoment.Fill || m == AvatarMoment.Refused;
        }

        /// <summary>Idle, Awake and OnGuard: where Kaze rests. Not moves, so there is nothing to finish and nothing to hold.</summary>
        public static bool IsRest(AvatarMoment m)
        {
            return m == AvatarMoment.Idle || m == AvatarMoment.Awake || m == AvatarMoment.OnGuard;
        }

        private static TimeSpan Window(AvatarMoment m)
        {
            // whole ticks, so the end of a window is exact on .NET Framework and .NET alike
            return TimeSpan.FromTicks((long)Math.Round(WindowSeconds(m) * TimeSpan.TicksPerSecond));
        }

        /// <summary>Forgets everything: the next call starts afresh (the agent was switched off).</summary>
        public void Reset()
        {
            shown = null;
            last = DateTime.MinValue;
            queued = false;
        }

        /// <summary>
        /// Picks the moment from the inputs (<see cref="AvatarMoments.Pick"/>) and runs it through <see cref="Step(DateTime, AvatarMoment, string, long)"/>
        /// at <see cref="AvatarInputs.NowUtc"/>. <paramref name="tool"/> is the tool of the last call (null if none, or
        /// if it is still in flight); <paramref name="fills"/> counts the fills so far.
        /// </summary>
        public AvatarShown Step(AvatarInputs inputs, string tool, long fills)
        {
            return Step(inputs == null ? last : inputs.NowUtc, AvatarMoments.Pick(inputs), tool, fills);
        }

        /// <summary>
        /// What to show at <paramref name="nowUtc"/> when <paramref name="wanted"/> is the moment the inputs ask for.
        /// <paramref name="tool"/> names the call behind the wanted moment (its line); <paramref name="fills"/> counts the
        /// fills so far (a change while Fill shows is a new fill: the slash plays again).
        /// </summary>
        public AvatarShown Step(DateTime nowUtc, AvatarMoment wanted, string tool, long fills)
        {
            if (shown != null && nowUtc < last) nowUtc = last;   // another timer, or the clock stepping back: never rewind
            last = nowUtc;
            if (shown == null) return Begin(nowUtc, wanted, tool, fills);
            if (queued && nowUtc - queuedAtUtc > LongestSpan) queued = false;   // it waited longer than any move lasts: stale

            bool same = wanted == shown.Moment;
            if (same && wanted == AvatarMoment.Fill && fills != shownFills) return Begin(nowUtc, wanted, tool, fills);   // a new fill: again
            if (!same && CutsIn(wanted)) return Begin(nowUtc, wanted, tool, fills);                                     // cuts in at once
            // The newest wanted moment is the one on screen: whatever waited was wanted earlier, so it loses (newest wins).
            if (same && !IsRest(wanted)) queued = false;
            if (same && CutsIn(wanted)) return WithTool(tool);

            // Over: nothing left to finish (rest, or a move that has played to its end and held).
            bool over = IsRest(shown.Moment) || nowUtc >= shown.StartedUtc + Window(shown.Moment);

            if (!same && !IsRest(wanted))
            {
                queued = true;   // newest wins; a resting moment never waits, it is just what comes when nothing else does
                queuedMoment = wanted;
                queuedTool = tool;
                queuedAtUtc = nowUtc;
            }
            if (!over) return same ? WithTool(tool) : shown;
            if (queued) return Begin(nowUtc, queuedMoment, queuedTool, fills);
            return same ? WithTool(tool) : Begin(nowUtc, wanted, tool, fills);
        }

        /// <summary>Starts a showing (any start drops what was waiting).</summary>
        private AvatarShown Begin(DateTime nowUtc, AvatarMoment moment, string tool, long fills)
        {
            queued = false;
            shownFills = fills;
            shown = new AvatarShown(moment, tool, nowUtc, ++serial);
            return shown;
        }

        /// <summary>The same showing, with the line following the latest call (in flight: no tool yet).</summary>
        private AvatarShown WithTool(string tool)
        {
            if (string.Equals(tool, shown.Tool, StringComparison.Ordinal)) return shown;
            shown = new AvatarShown(shown.Moment, tool, shown.StartedUtc, shown.Serial);
            return shown;
        }
    }
}
