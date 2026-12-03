using System;

namespace AgentBridge.Core.Plans
{
    /// <summary>
    /// D-057: which clock a plan reads. Only a Playback account may leave the real clock (the replayed bars and prices carry
    /// replay dates, so against the real clock every bar looks "before the arm" and every price looks days old). Any other
    /// account (Sim with live data, every live account) always gets the real clock, whatever the Playback state is. For a
    /// Playback account a replay candidate is accepted only when it sits within <see cref="MaxSkew"/> of the instrument's last
    /// tick time (the feed's own clock); otherwise the tick time itself is used; with no tick at all the real clock is used and
    /// the plan fails closed, visibly (T0).
    /// </summary>
    public sealed class ClockChoice
    {
        public const string Wall = "wall";
        public const string PlaybackConnection = "playback-connection";
        public const string PlaybackGlobals = "playback-globals";
        public const string PlaybackTick = "playback-tick";
        public const string PlaybackNoTick = "playback-no-tick";

        public static readonly TimeSpan MaxSkew = TimeSpan.FromSeconds(60);

        public DateTimeOffset Now;
        public string Source;

        public static ClockChoice Choose(bool playbackAccount, DateTimeOffset wall, DateTimeOffset? connection, DateTimeOffset? globals, DateTimeOffset? lastTick)
        {
            if (!playbackAccount) return new ClockChoice { Now = wall, Source = Wall };
            if (!lastTick.HasValue) return new ClockChoice { Now = wall, Source = PlaybackNoTick };
            if (Near(connection, lastTick.Value)) return new ClockChoice { Now = connection.Value, Source = PlaybackConnection };
            if (Near(globals, lastTick.Value)) return new ClockChoice { Now = globals.Value, Source = PlaybackGlobals };
            return new ClockChoice { Now = lastTick.Value, Source = PlaybackTick };
        }

        private static bool Near(DateTimeOffset? candidate, DateTimeOffset tick)
        {
            return candidate.HasValue && (candidate.Value - tick).Duration() <= MaxSkew;
        }
    }
}
