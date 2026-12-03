using System;
using System.Globalization;
using System.Text.RegularExpressions;
using AgentBridge.Core.Http;

namespace AgentBridge.Core.Wire
{
    /// <summary>
    /// The wire "Time" (API.md §3): ISO-8601 with milliseconds and the UTC offset of NinjaTrader's display time zone,
    /// e.g. 2026-09-26T09:31:00.000-04:00. Inputs must carry an offset.
    /// </summary>
    public static class WireTime
    {
        private static readonly Regex HasOffset = new Regex(@"(Z|[+-]\d{2}:\d{2})$", RegexOptions.CultureInvariant);

        public static string Format(DateTime utc, TimeZoneInfo displayTz)
        {
            if (utc.Kind == DateTimeKind.Local) utc = utc.ToUniversalTime();
            utc = DateTime.SpecifyKind(utc, DateTimeKind.Utc);
            var offset = displayTz.GetUtcOffset(utc);
            var local = new DateTimeOffset(utc).ToOffset(offset);
            return local.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture);
        }

        public static string Format(DateTimeOffset t, TimeZoneInfo displayTz)
        {
            return Format(t.UtcDateTime, displayTz);
        }

        /// <summary>Parses a wire time. No offset, or not ISO-8601 → BridgeException INVALID_ARGUMENT naming <paramref name="field"/>.</summary>
        public static DateTimeOffset Parse(string text, string field = "time")
        {
            DateTimeOffset t;
            if (text == null || !HasOffset.IsMatch(text)
                || !DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out t)
                || text.IndexOf('T') < 0)
                throw BridgeException.InvalidField(field, "'" + field + "' must be an ISO-8601 time with an offset, e.g. 2026-09-26T09:31:00.000-04:00.");
            return t;
        }
    }
}
