using System;
using System.Collections.Generic;
using System.Linq;
using AgentBridge.Core.Config;
using AgentBridge.Core.Plans;
using CoreAlert = AgentBridge.Core.Alerts.Alert;
using ConditionOutcome = AgentBridge.Core.Alerts.ConditionOutcome;
using LevelSource = AgentBridge.Core.Alerts.LevelSource;
using LevelKind = AgentBridge.Core.Alerts.LevelKind;
using NinjaTrader.Gui.Chart;
using Helper = NinjaTrader.NinjaScript.Indicators.AgentBridgeHelper;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    /// <summary>
    /// The plan engine's view of NinjaTrader (T-076): the world for the live static checks (<see cref="IPlanWorld"/>, S2–S5,
    /// S8, S10, S13) and the host chart's closed bars, indicators and drawings for an evaluation (<see cref="Evaluate"/>).
    /// Read only: nothing here touches an order. What the helper exposes is read on the chart's own thread (RunOnChart).
    /// </summary>
    internal static class PlanContextAdapter
    {
        private const int TimeoutMs = 5000;

        // ---- S-check world (HTTP thread) ----

        internal sealed class World : IPlanWorld
        {
            private readonly string hostChartId;
            private HashSet<string> handTags;

            public World(string hostChartId) { this.hostChartId = hostChartId; }

            public bool InstrumentExists(string fullName) { return FindInstrument(fullName) != null; }

            public string AccountKind(string account)
            {
                var a = FindAccount(account);
                return a != null ? AccountsHandler.Kind(a) : null;
            }

            public string HostChartProblem(string chartId, string instrument)
            {
                var cc = ChartRegistry.Find(chartId);
                if (cc == null) return "Chart " + chartId + " is not open. Call list_charts.";
                var helper = ChartRegistry.HelperOn(cc);
                if (helper == null || !helper.IsReady) return "Chart " + chartId + " has no ready Agent Bridge Helper.";
                var bars = helper.GetBars();
                var shown = bars != null && bars.Instrument != null ? bars.Instrument.FullName : null;
                if (shown != instrument) return "Chart " + chartId + " shows " + (shown ?? "no instrument") + ", not " + instrument + ".";
                return null;
            }

            public bool DrawingExists(string tag)
            {
                if (DrawingsHandler.AgentDrawingExists(tag)) return true;
                if (handTags == null) handTags = ReadHandTags(hostChartId);
                return handTags.Contains(tag);
            }
        }

        /// <summary>The Arm and Continue clicks (PLANS.md §5.2 A4–A6), on top of the S-check world. Read only.</summary>
        internal sealed class ArmWorld : IArmWorld
        {
            private readonly World inner;

            public ArmWorld(string hostChartId) { inner = new World(hostChartId); }

            public bool InstrumentExists(string fullName) { return inner.InstrumentExists(fullName); }
            public string AccountKind(string account) { return inner.AccountKind(account); }
            public string HostChartProblem(string chartId, string instrument) { return inner.HostChartProblem(chartId, instrument); }
            public bool DrawingExists(string tag) { return inner.DrawingExists(tag); }

            public bool AccountConnected(string account)
            {
                var a = FindAccount(account);
                return a != null && a.ConnectionStatus == global::NinjaTrader.Cbi.ConnectionStatus.Connected;
            }

            /// <summary>A13 and the draft's record (T-139): the chart as it is now.</summary>
            public HostChartReading ReadHostChart(string chartId) { return PlanContextAdapter.ReadHostChart(chartId); }

            /// <summary>A6: the helper is ready (realtime) and a data connection is Connected (inferred: the bridge cannot tell which one feeds the chart).</summary>
            public bool HostChartLive(string chartId)
            {
                var cc = ChartRegistry.Find(chartId);
                var helper = cc != null ? ChartRegistry.HelperOn(cc) : null;
                if (helper == null || !helper.IsReady) return false;
                var connections = global::NinjaTrader.Cbi.Connection.Connections;
                lock (connections) return connections.Any(c => c != null && c.Status == global::NinjaTrader.Cbi.ConnectionStatus.Connected);
            }
        }

        /// <summary>
        /// T-139 (A13): the chart a chartId names, as it is now, from the chart registry like S4 (<c>HostChartProblem</c>): open,
        /// its helper ready, the instrument's FullName and the period of its primary bars. The helper's Bars are read here
        /// without RunOnChart, as S4 already reads the instrument (the period read is inferred to be as safe: it is a plain
        /// property). Read only; never throws: whatever it cannot read comes back as a status that A13 refuses.
        /// </summary>
        internal static HostChartReading ReadHostChart(string chartId)
        {
            try
            {
                var cc = ChartRegistry.Find(chartId);
                if (cc == null) return HostChartReading.Of(HostChartStatus.NotOpen);
                var helper = ChartRegistry.HelperOn(cc);
                if (helper == null || !helper.IsReady) return HostChartReading.Of(HostChartStatus.HelperNotReady);
                var bars = helper.GetBars();
                if (bars == null || bars.Instrument == null) return HostChartReading.Of(HostChartStatus.Unreadable);
                // A null period is a bar type the API has no name for (Renko and similar): A13 never matches it.
                return HostChartReading.Ready(bars.Instrument.FullName, ChartsHandler.ToPeriod(bars.BarsPeriod));
            }
            catch (Exception ex)
            {
                BridgeLog.Info("host chart " + chartId + " not readable: " + ex.GetType().Name);
                return HostChartReading.Of(HostChartStatus.Unreadable);
            }
        }

        private static HashSet<string> ReadHandTags(string chartId)
        {
            try
            {
                var cc = ChartRegistry.Find(chartId);
                var helper = cc != null ? ChartRegistry.HelperOn(cc) : null;
                if (helper == null || !helper.IsReady) return new HashSet<string>(StringComparer.Ordinal);
                return helper.RunOnChart(() => DrawingsHandler.HandTagsOnChart(helper, chartId, cc), TimeoutMs);
            }
            catch (Exception ex)
            {
                BridgeLog.Info("plan S8 hand drawings of " + chartId + ": " + ex.GetType().Name);
                return new HashSet<string>(StringComparer.Ordinal);
            }
        }

        internal static global::NinjaTrader.Cbi.Instrument FindInstrument(string fullName)
        {
            if (string.IsNullOrWhiteSpace(fullName)) return null;
            try { return global::NinjaTrader.Cbi.Instrument.GetInstrument(fullName, false); }   // create: false (as InstrumentHandler)
            catch (Exception) { return null; }
        }

        internal static global::NinjaTrader.Cbi.Account FindAccount(string name)
        {
            var all = global::NinjaTrader.Cbi.Account.All;
            lock (all) return all.FirstOrDefault(a => a != null && string.Equals(a.Name, name, StringComparison.Ordinal));   // locking is inferred
        }

        // ---- evaluation on the host chart ----

        /// <summary>
        /// Evaluates the plan on the host chart's newest closed bar, on the chart's thread: condition, stop and sizer
        /// (<see cref="PlanInputs"/>). A missing or not-ready chart gives a condition error, never an exception.
        /// </summary>
        internal static TriggerInput Evaluate(Plan plan, AdapterRegistry adapters, IList<WorkingStop> positionStops)
        {
            var d = plan.Draft;
            var cc = ChartRegistry.Find(d.HostChartId);
            var helper = cc != null ? ChartRegistry.HelperOn(cc) : null;
            if (helper == null || !helper.IsReady)
                return Failed("HOST_CHART", "Chart " + d.HostChartId + " is not open or has no ready Agent Bridge Helper.");
            try
            {
                return helper.RunOnChart(() =>
                {
                    var bars = helper.GetBars();
                    int last = bars != null ? bars.Count - 2 : -1;   // the newest bar of a ready (realtime) chart is still forming
                    return OnChartThread(plan, adapters, positionStops, helper, cc, bars, last);
                }, TimeoutMs);
            }
            catch (TimeoutException)
            {
                return Failed("TIMEOUT", "Chart " + d.HostChartId + " did not answer within 5 s.");
            }
            catch (InvalidOperationException ex) when (BarsHandler.HelperGone(ex))
            {
                return Failed("CHART_LOADING", "Chart " + d.HostChartId + " is reloading. Try again in a moment.");
            }
        }

        /// <summary>
        /// Evaluates the plan with bar <paramref name="last"/> of the host chart as the trigger bar. Must run on the chart's
        /// thread: check_plan gets there through RunOnChart, the engine is already there (the helper's bar close).
        /// </summary>
        internal static TriggerInput OnChartThread(Plan plan, AdapterRegistry adapters, IList<WorkingStop> positionStops, Helper helper,
            ChartControl cc, global::NinjaTrader.Data.Bars bars, int last)
        {
            var d = plan.Draft;
            if (bars == null || bars.Instrument == null || last < 0) return Failed("NO_BARS", "Chart " + d.HostChartId + " has no closed bar yet.");
            var master = bars.Instrument.MasterInstrument;
            var ctx = new EvalContext
            {
                Instrument = bars.Instrument.FullName,
                TickSize = master.TickSize,
                PointValue = master.PointValue,
                Side = d.Side,
                Bars = new NtBarView(bars, last),
                Indicators = new NtIndicatorView(cc, last, bars.Count),
                IndicatorLevels = new NtIndicatorLevels(cc, helper, d.HostChartId, last),   // D-051
                Now = PlanClock.For(d.Account, d.Instrument),   // D-057: the account's plan clock
                DisplayTimeZone = BridgeHost.DisplayTimeZone,
                Drawings = DrawingsHandler.LevelsOnChart(helper, d.HostChartId, cc),
                Adapters = adapters,
                PositionStops = positionStops ?? new List<WorkingStop>(),
                Warn = w => BridgeLog.Info("adapter: " + w),
            };
            var time = ToOffset(bars.GetTime(last)) ?? PlanClock.For(d.Account, d.Instrument);
            return PlanInputs.Build(plan, ctx, time, BarPeriod(bars.BarsPeriod));
        }

        /// <summary>
        /// T-087: the context a management plan's rules read (bars, indicators, drawings, adapters) at bar
        /// <paramref name="last"/> of its host chart. The engine sets the side and the R basis. Chart's thread only; null
        /// when the chart has no closed bar.
        /// </summary>
        internal static EvalContext ManageContext(AdapterRegistry adapters, Helper helper, ChartControl cc, string chartId,
            global::NinjaTrader.Data.Bars bars, int last, DateTimeOffset now)
        {
            if (bars == null || bars.Instrument == null || last < 0) return null;
            var master = bars.Instrument.MasterInstrument;
            return new EvalContext
            {
                Instrument = bars.Instrument.FullName,
                TickSize = master.TickSize,
                PointValue = master.PointValue,
                Bars = new NtBarView(bars, last),
                Indicators = new NtIndicatorView(cc, last, bars.Count),
                IndicatorLevels = new NtIndicatorLevels(cc, helper, chartId, last),   // D-051
                Now = now,   // D-057: the plan clock of the plan's account, from the caller
                DisplayTimeZone = BridgeHost.DisplayTimeZone,
                Drawings = DrawingsHandler.LevelsOnChart(helper, chartId, cc),
                Adapters = adapters,
                PositionStops = new List<WorkingStop>(),
                Warn = w => BridgeLog.Info("adapter: " + w),
            };
        }

        /// <summary>
        /// D-047 (T-132): a condition alert's <c>when</c> on bar <paramref name="last"/> of this chart (its series), on the
        /// chart's thread. Indicator levels by type name/params/plot (LevelLines), drawings, adapters; NotBefore = the
        /// alert's creation. Read-only: nothing here reaches an order.
        /// </summary>
        internal static ConditionOutcome EvaluateAlert(CoreAlert alert, AdapterRegistry adapters, Helper helper, ChartControl cc,
            global::NinjaTrader.Data.Bars bars, int last)
        {
            if (bars == null || bars.Instrument == null || last < 0) return ConditionOutcome.Error("NO_BARS", "The chart has no closed bar yet.");
            var master = bars.Instrument.MasterInstrument;
            var ctx = new EvalContext
            {
                Instrument = bars.Instrument.FullName,
                TickSize = master.TickSize,
                PointValue = master.PointValue,
                Bars = new NtBarView(bars, last),
                Indicators = new NtIndicatorView(cc, last, bars.Count),
                IndicatorLevels = new NtIndicatorLevels(cc, helper, alert.ChartId, last),
                Now = PlanClock.Now(),
                NotBefore = alert.CreatedAt,
                DisplayTimeZone = BridgeHost.DisplayTimeZone,
                Drawings = DrawingsHandler.LevelsOnChart(helper, ChartRegistry.IdFor(cc), cc),
                Adapters = adapters,
                Warn = w => BridgeLog.Info("adapter: " + w),
            };
            var trace = new List<ConditionTrace>();
            var r = Evaluator.Condition(alert.When, ctx, trace);
            if (!r.Ok) return ConditionOutcome.Error(r.Code, r.Detail);
            var notes = trace.Where(t => t.Note != null && t.Path.IndexOf('.') < 0 && t.Path.IndexOf('@') < 0).Select(t => t.Note).Take(3).ToList();
            return ConditionOutcome.Of(r.Value, notes.Count == 0 ? null : string.Join("; ", notes));
        }

        /// <summary>D-047/D-051: indicator levels for condition alerts and plans, found like levelFrom lines (LevelLines), at a bar before the trigger bar.</summary>
        private sealed class NtIndicatorLevels : IIndicatorLevels
        {
            private readonly ChartControl chart;
            private readonly Helper helper;
            private readonly string chartId;
            private readonly int last;

            public NtIndicatorLevels(ChartControl chart, Helper helper, string chartId, int last) { this.chart = chart; this.helper = helper; this.chartId = chartId; this.last = last; }

            public double? Value(string indicator, string plot, IDictionary<string, global::AgentBridge.Core.Json.JsonValue> indicatorParams, int barsAgo, out string missing)
            {
                var s = new LevelSource { Kind = LevelKind.Indicator, ChartId = chartId, Indicator = indicator, Plot = plot };
                if (indicatorParams != null) s.Params = new SortedDictionary<string, global::AgentBridge.Core.Json.JsonValue>(indicatorParams, StringComparer.Ordinal);
                var r = LevelLines.Value(chart, helper, s, last - barsAgo, false);
                missing = r.Missing == null ? null : r.Missing + " (" + indicator + " " + plot + ")";
                return r.Value;
            }
        }

        private static TriggerInput Failed(string code, string detail)
        {
            return new TriggerInput { TriggerBarTime = PlanClock.Now(), Condition = EvalResult<bool>.Error(code, detail) };
        }

        /// <summary>Time-based bars → their length; tick, volume and range bars → zero (the live-bar gate then uses 3 s).</summary>
        private static TimeSpan BarPeriod(global::NinjaTrader.Data.BarsPeriod p)
        {
            if (p == null) return TimeSpan.Zero;
            switch (p.BarsPeriodType)
            {
                case global::NinjaTrader.Data.BarsPeriodType.Second: return TimeSpan.FromSeconds(p.Value);
                case global::NinjaTrader.Data.BarsPeriodType.Minute: return TimeSpan.FromMinutes(p.Value);
                case global::NinjaTrader.Data.BarsPeriodType.Day: return TimeSpan.FromDays(p.Value);
                case global::NinjaTrader.Data.BarsPeriodType.Week: return TimeSpan.FromDays(7 * p.Value);
                default: return TimeSpan.Zero;
            }
        }

        /// <summary>A bar time (display time zone, Kind Unspecified; inferred, as ChartsHandler.BarTime) → an instant.</summary>
        internal static DateTimeOffset? ToOffset(DateTime displayTime)
        {
            try
            {
                var utc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(displayTime, DateTimeKind.Unspecified), BridgeHost.DisplayTimeZone);
                return new DateTimeOffset(utc, TimeSpan.Zero);
            }
            catch (ArgumentException) { return null; }
        }

        /// <summary>The chart's closed bars; barsAgo 0 = the newest closed bar. Only valid on the chart's thread.</summary>
        private sealed class NtBarView : IBarView
        {
            private readonly global::NinjaTrader.Data.Bars bars;
            private readonly int last;

            public NtBarView(global::NinjaTrader.Data.Bars bars, int last) { this.bars = bars; this.last = last; }

            private int At(int barsAgo)
            {
                if (barsAgo < 0 || barsAgo > last) throw new ArgumentOutOfRangeException("barsAgo", barsAgo + " is outside 0.." + last);
                return last - barsAgo;
            }

            public int Count { get { return last + 1; } }
            public double Open(int barsAgo) { return bars.GetOpen(At(barsAgo)); }
            public double High(int barsAgo) { return bars.GetHigh(At(barsAgo)); }
            public double Low(int barsAgo) { return bars.GetLow(At(barsAgo)); }
            public double Close(int barsAgo) { return bars.GetClose(At(barsAgo)); }
            public double Volume(int barsAgo) { return bars.GetVolume(At(barsAgo)); }
            public DateTimeOffset Time(int barsAgo) { return ToOffset(bars.GetTime(At(barsAgo))) ?? DateTimeOffset.MinValue; }
        }

        /// <summary>
        /// Indicator plots on the host chart by name (NinjaScript Name, display name or type name) and plot name: the number on
        /// the screen at the closed bar. Only valid on the chart's thread.
        /// </summary>
        private sealed class NtIndicatorView : IIndicatorView
        {
            private readonly ChartControl chart;
            private readonly int last, total;

            public NtIndicatorView(ChartControl chart, int last, int total) { this.chart = chart; this.last = last; this.total = total; }

            public AdapterResult<double?> Value(string indicatorName, string plotName, int barsAgo)
            {
                var matches = IndicatorReader.List(chart).Where(i => i != null
                    && (i.Name == indicatorName || i.DisplayName == indicatorName || i.GetType().Name == indicatorName)).ToList();
                if (matches.Count == 0) return AdapterResult<double?>.Fail("No indicator named '" + indicatorName + "' on the host chart.");
                if (matches.Count > 1) return AdapterResult<double?>.Fail(matches.Count + " indicators are named '" + indicatorName + "' on the host chart.");
                var ind = matches[0];
                int k = -1;
                for (int j = 0; ind.Plots != null && j < ind.Plots.Length; j++)
                    if (ind.Plots[j] != null && ind.Plots[j].Name == plotName) { k = j; break; }
                if (k < 0) return AdapterResult<double?>.Fail("'" + indicatorName + "' has no plot named '" + plotName + "'.");
                var series = ind.Values != null && k < ind.Values.Length ? ind.Values[k] : null;
                if (series == null || series.Count != total) return AdapterResult<double?>.Fail("'" + indicatorName + "' is not on the chart's own bars.");
                int idx = last - barsAgo;
                if (barsAgo < 0 || idx < 0) return AdapterResult<double?>.Fail("barsAgo " + barsAgo + " is outside 0.." + last + ".");
                if (!series.IsValidDataPointAt(idx)) return AdapterResult<double?>.Success(null);
                var v = series.GetValueAt(idx);
                return AdapterResult<double?>.Success(double.IsNaN(v) || double.IsInfinity(v) ? (double?)null : v);
            }
        }
    }
}
