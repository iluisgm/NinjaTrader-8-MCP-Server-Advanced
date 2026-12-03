using System;
using System.Globalization;
using System.Threading;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using AgentBridge.Core.Wire;
using NinjaTrader.Gui.Chart;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    /// <summary>
    /// GET /v1/charts/{chartId}/bars (the chart's own bars, read inside the helper) and GET /v1/bars (BarsRequest,
    /// no chart needed). API.md §5.2, limits §9. Oldest first; t = the bar's time stamp in the display time zone.
    /// </summary>
    internal sealed class BarsHandler
    {
        public const int MaxCount = 2000;
        public const int DefaultCount = 200;
        private const int TimeoutMs = 5000;
        private const int LoadingRetryMs = 1000;

        public JsonValue ChartBars(HttpRequest req)
        {
            var chartId = req.PathParams["chartId"];
            int count = ParseCount(req.QueryValue("count"));
            var beforeText = req.QueryValue("before");
            DateTime? beforeUtc = beforeText != null ? WireTime.Parse(beforeText, "before").UtcDateTime : (DateTime?)null;
            bool includeForming = ParseBool(req.QueryValue("includeForming"), "includeForming");

            var helper = ResolveHelper(chartId);
            try
            {
                return helper.RunOnChart(() => Read(helper.GetBars(), chartId, count, beforeUtc, includeForming, helper.IsReady), TimeoutMs).ToJson();
            }
            catch (TimeoutException)
            {
                throw new BridgeException(ErrorCode.Timeout, "The chart did not answer within 5 s.", Details("chartId", chartId));
            }
            catch (InvalidOperationException ex) when (HelperGone(ex))
            {
                throw Reloading(chartId);
            }
        }

        /// <summary>
        /// The helper's own "I am going away" errors (AgentBridgeHelper.RunOnChart): after a reload or a period change the
        /// old helper stays registered for a moment while NinjaTrader terminates it (T-053). Not a bridge error.
        /// </summary>
        internal static bool HelperGone(InvalidOperationException ex)
        {
            return ex.Message.StartsWith("TriggerCustomEvent did not run", StringComparison.Ordinal)
                || ex.Message.StartsWith("The helper is not attached", StringComparison.Ordinal);
        }

        internal static BridgeException Reloading(string chartId)
        {
            return new BridgeException(ErrorCode.ChartLoading, "The chart is reloading. Try again in a moment.",
                Details("chartId", chartId).Add("retryAfterMs", JsonValue.Number((long)LoadingRetryMs)));
        }

        public JsonValue RequestBars(HttpRequest req)
        {
            var name = req.QueryValue("instrument");
            if (string.IsNullOrWhiteSpace(name)) throw BridgeException.InvalidField("instrument", "instrument is required, e.g. 'MNQ 12-26'.");
            var periodText = req.QueryValue("period");
            if (periodText == null) throw BridgeException.InvalidField("period", "period is required, e.g. '5 Minute'.");
            var period = Period.Parse(periodText);
            int count = ParseCount(req.QueryValue("count"));

            // create: false, so a mistyped name never creates an instrument in NinjaTrader's database.
            var instrument = global::NinjaTrader.Cbi.Instrument.GetInstrument(name, false);
            if (instrument == null)
                throw new BridgeException(ErrorCode.InstrumentNotFound, "No instrument named '" + name + "'.", Details("instrument", name));

            var request = new global::NinjaTrader.Data.BarsRequest(instrument, count)
            {
                BarsPeriod = new global::NinjaTrader.Data.BarsPeriod { BarsPeriodType = ToBarsPeriodType(period), Value = period.Value },
            };
            try
            {
                var done = new ManualResetEventSlim(false);
                string failure = null;
                request.Request((r, code, message) =>
                {
                    if (code != global::NinjaTrader.Cbi.ErrorCode.NoError) failure = code + ": " + message;
                    done.Set();
                });
                if (!done.Wait(TimeoutMs))
                    throw new BridgeException(ErrorCode.Timeout, "BarsRequest did not complete within 5 s.", Details("instrument", name));
                if (failure != null)
                {
                    BridgeLog.Error("BarsRequest failed: " + failure);
                    throw new BridgeException(ErrorCode.NtNotReady, "NinjaTrader could not load those bars. See the bridge log.", Details("instrument", name));
                }
                var result = Read(request.Bars, null, count, null, true, false);
                result.FromRequest = true;
                result.Instrument = instrument.FullName;
                result.Period = period;
                return result.ToJson();
            }
            finally
            {
                request.Dispose();
            }
        }

        /// <summary>
        /// Copies up to <paramref name="count"/> bars ending at the newest one. With Calculate.OnBarClose, the newest bar
        /// of a realtime chart is the one still forming (inferred); it is left out unless <paramref name="includeForming"/>.
        /// </summary>
        private static BarsResponse Read(global::NinjaTrader.Data.Bars bars, string chartId, int count, DateTime? beforeUtc, bool includeForming, bool realtime)
        {
            if (bars == null) throw new BridgeException(ErrorCode.ChartLoading, "The chart has no bars yet.", Details("retryAfterMs", LoadingRetryMs));
            var tz = BridgeHost.DisplayTimeZone;
            var master = bars.Instrument.MasterInstrument;
            int total = bars.Count;
            int last = total - 1;
            bool newestForming = realtime && total > 0;
            if (newestForming && !includeForming) last--;
            if (beforeUtc.HasValue) last = LastBefore(bars, last, beforeUtc.Value, tz);
            int first = Math.Max(0, last - count + 1);

            var resp = new BarsResponse
            {
                ChartId = chartId,
                Instrument = bars.Instrument.FullName,
                Period = ChartsHandler.ToPeriod(bars.BarsPeriod),
            };
            if (resp.Period == null)
                throw new BridgeException(ErrorCode.Unsupported, "This chart's bar type has no API period type.", Details("probe", "T-031"));
            for (int i = first; i <= last; i++)
            {
                resp.Bars.Add(new BarRow
                {
                    Time = ChartsHandler.BarTime(bars.GetTime(i), tz),
                    Open = master.RoundToTickSize(bars.GetOpen(i)),
                    High = master.RoundToTickSize(bars.GetHigh(i)),
                    Low = master.RoundToTickSize(bars.GetLow(i)),
                    Close = master.RoundToTickSize(bars.GetClose(i)),
                    Volume = bars.GetVolume(i),
                });
            }
            resp.LastIsForming = newestForming && last == total - 1 && resp.Bars.Count > 0;
            return resp;
        }

        /// <summary>Index of the newest bar at or below <paramref name="last"/> whose time is before <paramref name="beforeUtc"/>; -1 if none.</summary>
        private static int LastBefore(global::NinjaTrader.Data.Bars bars, int last, DateTime beforeUtc, TimeZoneInfo tz)
        {
            int lo = 0, hi = last, found = -1;
            while (lo <= hi)
            {
                int mid = lo + (hi - lo) / 2;
                if (ToUtc(bars.GetTime(mid), tz) < beforeUtc) { found = mid; lo = mid + 1; }
                else hi = mid - 1;
            }
            return found;
        }

        private static DateTime ToUtc(DateTime displayTime, TimeZoneInfo tz)
        {
            try { return TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(displayTime, DateTimeKind.Unspecified), tz); }
            catch (ArgumentException) { return DateTime.SpecifyKind(displayTime - tz.BaseUtcOffset, DateTimeKind.Utc); }
        }

        internal static global::NinjaTrader.NinjaScript.Indicators.AgentBridgeHelper ResolveHelper(string chartId)
        {
            ChartControl chart = ChartRegistry.Find(chartId);
            if (chart == null)
                throw new BridgeException(ErrorCode.ChartNotFound, "No open chart with id '" + chartId + "'. Call list_charts.", Details("chartId", chartId));
            var helper = ChartRegistry.HelperOn(chart);
            if (helper == null)
            {
                // A closed chart can linger in the registry until it is collected: tell the agent it is gone, not "no helper".
                if (ChartsHandler.FindInfo(chartId) == null)
                    throw new BridgeException(ErrorCode.ChartNotFound, "Chart '" + chartId + "' is no longer open. Call list_charts.", Details("chartId", chartId));
                throw new BridgeException(ErrorCode.HelperMissing, "The chart has no Agent Bridge Helper indicator.", Details("chartId", chartId));
            }
            if (!helper.IsReady)
                throw new BridgeException(ErrorCode.ChartLoading, "The chart is still loading.", Details("chartId", chartId).Add("retryAfterMs", JsonValue.Number((long)LoadingRetryMs)));
            return helper;
        }

        private static int ParseCount(string text)
        {
            if (text == null) return DefaultCount;
            int n;
            if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out n) || n < 1)
                throw BridgeException.InvalidField("count", "count must be a whole number from 1 to " + MaxCount + ".");
            if (n > MaxCount)
                throw new BridgeException(ErrorCode.LimitExceeded, "count must be at most " + MaxCount + ".",
                    Details("field", "count").Add("max", JsonValue.Number((long)MaxCount)));
            return n;
        }

        private static bool ParseBool(string text, string field)
        {
            if (text == null) return false;
            if (text == "true") return true;
            if (text == "false") return false;
            throw BridgeException.InvalidField(field, field + " must be true or false.");
        }

        private static global::NinjaTrader.Data.BarsPeriodType ToBarsPeriodType(Period p)
        {
            switch (p.Type)
            {
                case "Tick": return global::NinjaTrader.Data.BarsPeriodType.Tick;
                case "Volume": return global::NinjaTrader.Data.BarsPeriodType.Volume;
                case "Range": return global::NinjaTrader.Data.BarsPeriodType.Range;
                case "Second": return global::NinjaTrader.Data.BarsPeriodType.Second;
                case "Minute": return global::NinjaTrader.Data.BarsPeriodType.Minute;
                case "Day": return global::NinjaTrader.Data.BarsPeriodType.Day;
                default: return global::NinjaTrader.Data.BarsPeriodType.Week;
            }
        }

        private static JsonValue Details(string key, string value) { return JsonValue.NewObject().Add(key, JsonValue.String(value)); }

        private static JsonValue Details(string key, int value) { return JsonValue.NewObject().Add(key, JsonValue.Number((long)value)); }
    }
}
