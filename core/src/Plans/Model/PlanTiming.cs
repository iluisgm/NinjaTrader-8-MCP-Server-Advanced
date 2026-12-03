using System;
using System.Collections.Generic;
using System.Globalization;
using AgentBridge.Core.Json;
using AgentBridge.Core.Wire;

namespace AgentBridge.Core.Plans
{
    /// <summary>The four latency stamps a plan stores (T-140). draftedAt and armedAt are the plan's own createdAt and armedAt.</summary>
    public enum PlanStage { TriggerBarClose, Fired, EntryFilled, StopAccepted }

    /// <summary>
    /// T-140: which clock a plan's plan-clock stamps (armedAt, the trigger bar's close, firedAt) were read on (D-057). Recorded
    /// once, when the plan is armed, from the very clock reading the arm used (<see cref="PlanTiming.KindOf"/>), so it does not
    /// depend on the account still being there when the text is drawn. <see cref="Unknown"/> for a plan stored before it was
    /// recorded.
    /// </summary>
    public enum PlanClockKind { Unknown, Real, Replay }

    /// <summary>
    /// T-140, CONCLUSION-PLAN §3.2: where the time goes between a draft and its protective stop. The wire object
    /// <c>timing</c> has six fields, each null until it happens: <c>draftedAt</c> (the plan's createdAt), <c>armedAt</c> (its
    /// armedAt), <c>triggerBarClose</c> (the close time of the bar that triggered it), <c>firedAt</c> (the engine decided to
    /// enter), <c>entryFilledAt</c> (the first fill of the plan's own market order) and <c>stopAcceptedAt</c> (its protective
    /// stop confirmed working). This class stores the last four; the first two are read from the plan, so they cannot drift.
    /// <para>
    /// Each stamp is set once: the first value stays, a later call changes nothing (a stamp never moves, forward or back).
    /// Clocks (D-057): armedAt, the bar close and firedAt are on the plan's own clock (replay time on a Playback account);
    /// draftedAt and the two fill stamps are on the real clock. That is one clock for every account but a Playback one.
    /// <see cref="Clock"/> says which it was, so <see cref="PlanTimingText"/> leaves out the two intervals that would cross
    /// clocks on a Playback plan, and also when the kind is not known (a plan stored before it was recorded).
    /// </para>
    /// </summary>
    public sealed class PlanTiming
    {
        public DateTimeOffset? TriggerBarClose, FiredAt, EntryFilledAt, StopAcceptedAt;

        /// <summary>
        /// Which clock armedAt, the bar close and firedAt are on. Recorded once, right after the arm (<see cref="NoteClock"/>).
        /// In plans.json only, never on the wire (the wire keeps its six fields).
        /// </summary>
        public PlanClockKind Clock;

        /// <summary>True when there is anything to store: a stamp or the clock kind (plans.json writes <c>timing</c> only then).</summary>
        public bool Any
        {
            get { return Clock != PlanClockKind.Unknown || TriggerBarClose.HasValue || FiredAt.HasValue || EntryFilledAt.HasValue || StopAcceptedAt.HasValue; }
        }

        /// <summary>Records the clock kind the first time a known one is given. True when this call set it; the first kind stays.</summary>
        public bool NoteClock(PlanClockKind kind)
        {
            if (Clock != PlanClockKind.Unknown || kind == PlanClockKind.Unknown) return false;
            Clock = kind;
            return true;
        }

        /// <summary>
        /// The kind of clock a <see cref="ClockChoice"/> source names (D-057): replay time for a Playback account whose clock came
        /// from the replay feed, the real clock for <see cref="ClockChoice.Wall"/> and for a Playback account with no tick yet
        /// (<see cref="ClockChoice.PlaybackNoTick"/>, which falls back to the real clock). Anything else is
        /// <see cref="PlanClockKind.Unknown"/>.
        /// </summary>
        public static PlanClockKind KindOf(string clockSource)
        {
            if (clockSource == ClockChoice.Wall || clockSource == ClockChoice.PlaybackNoTick) return PlanClockKind.Real;
            if (clockSource == ClockChoice.PlaybackConnection || clockSource == ClockChoice.PlaybackGlobals || clockSource == ClockChoice.PlaybackTick)
                return PlanClockKind.Replay;
            return PlanClockKind.Unknown;
        }

        public DateTimeOffset? Get(PlanStage stage)
        {
            switch (stage)
            {
                case PlanStage.TriggerBarClose: return TriggerBarClose;
                case PlanStage.Fired: return FiredAt;
                case PlanStage.EntryFilled: return EntryFilledAt;
                case PlanStage.StopAccepted: return StopAcceptedAt;
                default: throw new ArgumentOutOfRangeException("stage");
            }
        }

        /// <summary>Sets the stamp if it is not set yet. True when this call set it; false when the first value was kept.</summary>
        public bool Stamp(PlanStage stage, DateTimeOffset at)
        {
            if (Get(stage).HasValue) return false;
            switch (stage)
            {
                case PlanStage.TriggerBarClose: TriggerBarClose = at; break;
                case PlanStage.Fired: FiredAt = at; break;
                case PlanStage.EntryFilled: EntryFilledAt = at; break;
                default: StopAcceptedAt = at; break;
            }
            return true;
        }

        /// <summary>Only value-type fields: a member-wise copy is a deep copy.</summary>
        public PlanTiming Clone() { return (PlanTiming)MemberwiseClone(); }

        /// <summary>The wire object (API.md plan, key order fixed): all six fields, null when unset.</summary>
        internal JsonValue ToJson(TimeZoneInfo tz, DateTimeOffset draftedAt, DateTimeOffset? armedAt)
        {
            return J.Obj()
                .Add("draftedAt", J.S(Plan.Time(draftedAt, tz))).Add("armedAt", J.S(Plan.Time(armedAt, tz)))
                .Add("triggerBarClose", J.S(Plan.Time(TriggerBarClose, tz))).Add("firedAt", J.S(Plan.Time(FiredAt, tz)))
                .Add("entryFilledAt", J.S(Plan.Time(EntryFilledAt, tz))).Add("stopAcceptedAt", J.S(Plan.Time(StopAcceptedAt, tz)));
        }

        /// <summary>The plans.json form: UTC times, only the stamps that are set, and the clock kind once it is known.</summary>
        internal JsonValue ToStore()
        {
            var o = J.Obj();
            if (Clock != PlanClockKind.Unknown) o.Add("clock", J.S(Clock == PlanClockKind.Replay ? "replay" : "real"));
            if (TriggerBarClose.HasValue) o.Add("triggerBarClose", J.S(Plan.Time(TriggerBarClose, null)));
            if (FiredAt.HasValue) o.Add("firedAt", J.S(Plan.Time(FiredAt, null)));
            if (EntryFilledAt.HasValue) o.Add("entryFilledAt", J.S(Plan.Time(EntryFilledAt, null)));
            if (StopAcceptedAt.HasValue) o.Add("stopAcceptedAt", J.S(Plan.Time(StopAcceptedAt, null)));
            return o;
        }

        internal static PlanTiming FromStore(JsonValue o)
        {
            o.EnsureOnly("clock", "triggerBarClose", "firedAt", "entryFilledAt", "stopAcceptedAt");
            return new PlanTiming
            {
                Clock = ParseClock(o),   // an older file has none: unknown
                TriggerBarClose = o.Has("triggerBarClose") ? Plan.ParseTime(o, "triggerBarClose") : null,
                FiredAt = o.Has("firedAt") ? Plan.ParseTime(o, "firedAt") : null,
                EntryFilledAt = o.Has("entryFilledAt") ? Plan.ParseTime(o, "entryFilledAt") : null,
                StopAcceptedAt = o.Has("stopAcceptedAt") ? Plan.ParseTime(o, "stopAcceptedAt") : null,
            };
        }

        private static PlanClockKind ParseClock(JsonValue o)
        {
            if (!o.Has("clock") || o.Get("clock").Kind == JsonKind.Null) return PlanClockKind.Unknown;
            var v = o.GetString("clock");
            if (v == "real") return PlanClockKind.Real;
            if (v == "replay") return PlanClockKind.Replay;
            throw new ArgumentException("bad timing clock " + v);
        }
    }

    /// <summary>
    /// The plain words for a plan's stamps (T-140): the card's Timing row and the Activity line. Pure, so core tests cover it.
    /// "armed 42 s after the draft · fired 300 ms after the bar's close · filled in 280 ms · stop accepted in 150 ms".
    /// What did not happen is left out. A segment is also left out when its two ends are not known to be on one clock, and a
    /// negative time is never shown.
    /// </summary>
    public static class PlanTimingText
    {
        private const string Separator = " · ";

        /// <summary>
        /// The sentence for <paramref name="p"/>, or null when there is nothing to say. It reads the clock kind recorded on the
        /// plan (<see cref="PlanTiming.Clock"/>), never the account as it is now. createdAt and the two fill stamps are real
        /// time; armedAt, the bar close and firedAt are on the plan clock. So "armed … after the draft" and "filled in …" cross
        /// clocks unless the kind is <see cref="PlanClockKind.Real"/>: on a replay plan, and on one whose kind is not known (a
        /// plan stored before it was recorded), they are left out. A replay plan's fired segment says "(replay time)". A
        /// dry-run plan "would have fired".
        /// </summary>
        public static string Describe(Plan p)
        {
            if (p == null || p.Timing == null) return null;
            var t = p.Timing;
            bool real = t.Clock == PlanClockKind.Real, replay = t.Clock == PlanClockKind.Replay;
            bool dry = p.StateReason == PlanState.DryRunWouldEnter;
            var parts = new List<string>();
            TimeSpan gap;
            if (real && p.ArmedAt.HasValue && Forward(p.CreatedAt, p.ArmedAt.Value, out gap))
                parts.Add("armed " + Duration(gap) + " after the draft");
            if (t.TriggerBarClose.HasValue && t.FiredAt.HasValue && Forward(t.TriggerBarClose.Value, t.FiredAt.Value, out gap))
                parts.Add((dry ? "would have fired " : "fired ") + Duration(gap) + " after the bar's close" + (replay ? " (replay time)" : ""));
            if (real && t.FiredAt.HasValue && t.EntryFilledAt.HasValue && Forward(t.FiredAt.Value, t.EntryFilledAt.Value, out gap))
                parts.Add("filled in " + Duration(gap));
            if (t.EntryFilledAt.HasValue && t.StopAcceptedAt.HasValue && Forward(t.EntryFilledAt.Value, t.StopAcceptedAt.Value, out gap))
                parts.Add("stop accepted in " + Duration(gap));
            return parts.Count == 0 ? null : string.Join(Separator, parts);
        }

        /// <summary>
        /// "1.4 s after the bar's close" for a management action (its Time is the real clock, its BarTime the bar's close on the
        /// plan clock), or null: no bar time, a negative gap, or a plan whose clock kind is not <see cref="PlanClockKind.Real"/>
        /// (replay time against the real clock, or not known).
        /// </summary>
        public static string AfterBarClose(PlanAction a, PlanClockKind clock)
        {
            TimeSpan gap;
            if (a == null || clock != PlanClockKind.Real || !a.BarTime.HasValue || !Forward(a.BarTime.Value, a.Time, out gap)) return null;
            return Duration(gap) + " after the bar's close";
        }

        /// <summary>
        /// A short length of time: whole milliseconds under 1 s ("280 ms"), then seconds with at most one decimal under 10 s
        /// ("1.4 s"), whole seconds under a minute ("42 s"), then "2 min 5 s" and "1 h 5 min". Integer arithmetic, so net48
        /// and net8.0 agree to the last digit.
        /// </summary>
        public static string Duration(TimeSpan t)
        {
            if (t < TimeSpan.Zero) t = TimeSpan.Zero;
            long ms = (t.Ticks + TimeSpan.TicksPerMillisecond / 2) / TimeSpan.TicksPerMillisecond;
            if (ms < 1000) return ms.ToString(CultureInfo.InvariantCulture) + " ms";
            if (ms < 10000)
            {
                long tenths = (ms + 50) / 100;
                return (tenths / 10).ToString(CultureInfo.InvariantCulture) + (tenths % 10 != 0 ? "." + (tenths % 10).ToString(CultureInfo.InvariantCulture) : "") + " s";
            }
            long secs = (ms + 500) / 1000;
            if (secs < 60) return secs.ToString(CultureInfo.InvariantCulture) + " s";
            long mins = secs / 60;
            secs %= 60;
            if (mins < 60) return mins.ToString(CultureInfo.InvariantCulture) + " min" + (secs > 0 ? " " + secs.ToString(CultureInfo.InvariantCulture) + " s" : "");
            long hours = mins / 60;
            mins %= 60;
            return hours.ToString(CultureInfo.InvariantCulture) + " h" + (mins > 0 ? " " + mins.ToString(CultureInfo.InvariantCulture) + " min" : "");
        }

        private static bool Forward(DateTimeOffset from, DateTimeOffset to, out TimeSpan gap)
        {
            gap = to - from;
            return gap >= TimeSpan.Zero;
        }
    }
}
