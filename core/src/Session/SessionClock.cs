using System;
using System.Globalization;
using AgentBridge.Core.Config;

namespace AgentBridge.Core.Session
{
    /// <summary>
    /// Session times in New York wall-clock time (D-021, D-025), independent of the PC's and the platform's display
    /// time zone. The time zone id is the config's (Windows id "Eastern Standard Time", which follows US daylight saving).
    /// </summary>
    public static class SessionClock
    {
        /// <summary>
        /// The first moment strictly after <paramref name="now"/> at which the wall clock in <paramref name="timeZoneId"/>
        /// reads <paramref name="hhmm"/> (e.g. the next 16:00 cutoff). Calendar days, weekends included.
        /// </summary>
        public static DateTimeOffset NextCutoff(DateTimeOffset now, string hhmm, string timeZoneId)
        {
            var tz = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
            var parts = hhmm.Split(':');
            int h = int.Parse(parts[0], CultureInfo.InvariantCulture);
            int m = int.Parse(parts[1], CultureInfo.InvariantCulture);
            var local = TimeZoneInfo.ConvertTime(now, tz);
            var day = new DateTime(local.Year, local.Month, local.Day, h, m, 0, DateTimeKind.Unspecified);
            for (int i = 0; i < 3; i++)
            {
                var wall = day.AddDays(i);
                if (tz.IsInvalidTime(wall)) wall = wall.AddHours(1);   // a time skipped by the spring change
                var utc = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(wall, tz), TimeSpan.Zero);
                if (utc > now) return utc;
            }
            throw new InvalidOperationException("No cutoff found after " + now.ToString("o", CultureInfo.InvariantCulture));
        }

        public static DateTimeOffset NextCutoff(DateTimeOffset now, BridgeConfig config)
        {
            return NextCutoff(now, config.NoTradeFrom, config.SessionTimeZone);
        }

        /// <summary>The wall-clock time of day of <paramref name="t"/> in the session zone.</summary>
        public static TimeSpan WallTime(DateTimeOffset t, string timeZoneId)
        {
            return TimeZoneInfo.ConvertTime(t, TimeZoneInfo.FindSystemTimeZoneById(timeZoneId)).TimeOfDay;
        }

        public static TimeSpan ParseHhMm(string hhmm)
        {
            var parts = hhmm.Split(':');
            return new TimeSpan(int.Parse(parts[0], CultureInfo.InvariantCulture), int.Parse(parts[1], CultureInfo.InvariantCulture), 0);
        }

        /// <summary>
        /// True inside the no-trade window. <paramref name="includeStart"/>: [from, to) (nothing arms or triggers from 16:00,
        /// A3/T0); otherwise (from, to), so an expiry exactly at the cutoff is allowed (S14). A window with from &gt; to wraps midnight.
        /// </summary>
        public static bool InNoTradeWindow(DateTimeOffset t, BridgeConfig config, bool includeStart = true)
        {
            var w = WallTime(t, config.SessionTimeZone);
            var from = ParseHhMm(config.NoTradeFrom);
            var to = ParseHhMm(config.NoTradeTo);
            bool afterFrom = includeStart ? w >= from : w > from;
            return from < to ? afterFrom && w < to : afterFrom || w < to;
        }
    }
}
