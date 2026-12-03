using System;
using System.Collections.Generic;
using System.Diagnostics;
using AgentBridge.Core.Json;
using AgentBridge.Core.Wire;

namespace AgentBridge.Core.Plans
{
    /// <summary>Evaluation failures (PLANS.md §3, §5.2). An error is never "false": the plan cancels with this code.</summary>
    public static class EvalCodes
    {
        public const string AdapterError = "ADAPTER_ERROR";
        public const string LevelMissing = "LEVEL_MISSING";
        public const string StopUnresolved = "STOP_UNRESOLVED";
        public const string StopMissing = "STOP_MISSING";
        public const string StopAmbiguous = "STOP_AMBIGUOUS";
    }

    public struct EvalResult<T>
    {
        public bool Ok;
        public T Value;
        public string Code;
        public string Detail;

        public static EvalResult<T> Of(T value) { return new EvalResult<T> { Ok = true, Value = value }; }
        public static EvalResult<T> Error(string code, string detail) { return new EvalResult<T> { Ok = false, Code = code, Detail = detail }; }
        public EvalResult<TOther> As<TOther>() { return EvalResult<TOther>.Error(Code, Detail); }
    }

    /// <summary>
    /// D-047: indicator plots on the host chart for an <c>{ indicator, plot, params? }</c> level, by type name, params and
    /// plot (never by position). Null with <paramref name="missing"/> set when the line cannot be read at that bar.
    /// </summary>
    public interface IIndicatorLevels
    {
        double? Value(string indicator, string plot, IDictionary<string, JsonValue> indicatorParams, int barsAgo, out string missing);
    }

    /// <summary>Drawings by tag at evaluation time (agent or hand drawings). Null: no such drawing, or it has no such edge.</summary>
    public interface IDrawingLookup
    {
        double? Price(string tag, string edge);
    }

    /// <summary>A working protective stop of the current position (API.md §5.3 rule), for same_as_position_stop.</summary>
    public sealed class WorkingStop
    {
        public string OrderId;
        public double StopPrice;
        public int Qty;
    }

    /// <summary>One evaluated node of the condition, for CheckResult.condition.detail (PLANS.md §5.3). Paths are relative to the condition.</summary>
    public sealed class ConditionTrace
    {
        public string Path;
        public bool Value;
        public string Note;

        public JsonValue ToJson()
        {
            var o = J.Obj().Add("path", J.S(Path)).Add("value", J.B(Value));
            if (Note != null) o.Add("note", J.S(Note));
            return o;
        }
    }

    public interface IStopwatch
    {
        void Restart();
        TimeSpan Elapsed { get; }
    }

    public sealed class SystemStopwatch : IStopwatch
    {
        private readonly Stopwatch _w = new Stopwatch();
        public void Restart() { _w.Restart(); }
        public TimeSpan Elapsed { get { return _w.Elapsed; } }
    }

    /// <summary>One bar row (API.md §5.2 order): close time, open, high, low, close, volume.</summary>
    public struct EvalBar
    {
        public DateTimeOffset Time;
        public double O, H, L, C, V;
    }

    /// <summary>D-047: <paramref name="inner"/> seen from <c>k</c> bars ago (barsAgo 0 = the inner view's bar k).</summary>
    public sealed class ShiftedBarView : IBarView
    {
        private readonly IBarView _inner;
        private readonly int _k;
        public ShiftedBarView(IBarView inner, int k) { _inner = inner; _k = k; }
        public int Count { get { return Math.Max(0, _inner.Count - _k); } }
        public double Open(int barsAgo) { return _inner.Open(barsAgo + _k); }
        public double High(int barsAgo) { return _inner.High(barsAgo + _k); }
        public double Low(int barsAgo) { return _inner.Low(barsAgo + _k); }
        public double Close(int barsAgo) { return _inner.Close(barsAgo + _k); }
        public double Volume(int barsAgo) { return _inner.Volume(barsAgo + _k); }
        public DateTimeOffset Time(int barsAgo) { return _inner.Time(barsAgo + _k); }
    }

    /// <summary>A bar view over rows given oldest first; barsAgo 0 is the last row (the trigger bar).</summary>
    public sealed class ArrayBarView : IBarView
    {
        private readonly IList<EvalBar> _rows;
        public ArrayBarView(IList<EvalBar> rowsOldestFirst) { _rows = rowsOldestFirst; }
        private EvalBar At(int barsAgo)
        {
            if (barsAgo < 0 || barsAgo >= _rows.Count) throw new ArgumentOutOfRangeException("barsAgo", barsAgo + " is outside 0.." + (_rows.Count - 1));
            return _rows[_rows.Count - 1 - barsAgo];
        }
        public int Count { get { return _rows.Count; } }
        public double Open(int barsAgo) { return At(barsAgo).O; }
        public double High(int barsAgo) { return At(barsAgo).H; }
        public double Low(int barsAgo) { return At(barsAgo).L; }
        public double Close(int barsAgo) { return At(barsAgo).C; }
        public double Volume(int barsAgo) { return At(barsAgo).V; }
        public DateTimeOffset Time(int barsAgo) { return At(barsAgo).Time; }
    }

    /// <summary>
    /// What the evaluator needs at one bar close of the host chart. Built by the engine (AddOn) from the helper, or by tests
    /// from synthetic bars. <see cref="AdapterState"/> is kept per plan by the engine: one dictionary per adapter name.
    /// </summary>
    public sealed class EvalContext : IPlanContext
    {
        /// <summary>D-047 indicator levels (condition alerts; plans since D-051). Null: an indicator level is LEVEL_MISSING.</summary>
        public IIndicatorLevels IndicatorLevels;
        /// <summary>D-047 sequence: bars ago of the bar where step 1 was true, for stepBar levels in step 2; null outside step 2.</summary>
        public int? StepBarsAgo;
        /// <summary>D-047 sequence: step 1 must be on a bar that closed after this (the alert's creation), so a pattern that
        /// finished before the alert existed does not fire it. Null: no limit.</summary>
        public DateTimeOffset? NotBefore;
        /// <summary>How many bars this context is shifted into the past (sequence look-back); indicator reads add it.</summary>
        public int Shift;

        /// <summary>A copy that sees the bar <paramref name="k"/> bars ago as its trigger bar (sequence step 1).</summary>
        public EvalContext ShiftedBy(int k)
        {
            var c = (EvalContext)MemberwiseClone();
            c.Bars = new ShiftedBarView(Bars, k);
            c.Shift = Shift + k;
            c.StepBarsAgo = null;
            return c;
        }

        public string Instrument { get; set; }
        public double TickSize { get; set; }
        public double PointValue { get; set; }
        public string Side { get; set; }
        public IBarView Bars { get; set; }
        public IIndicatorView Indicators { get; set; }
        public DateTimeOffset Now { get; set; }
        /// <summary>The adapter state of the adapter being called (set by the evaluator before each call).</summary>
        public IDictionary<string, object> State { get; set; }

        /// <summary>The chart's display time zone: a time condition reads the bar's close time there (PLANS.md §3.1).</summary>
        public TimeZoneInfo DisplayTimeZone;
        public IDrawingLookup Drawings;
        public AdapterRegistry Adapters;
        public Dictionary<string, IDictionary<string, object>> AdapterState = new Dictionary<string, IDictionary<string, object>>(StringComparer.Ordinal);
        /// <summary>D-056 bars_since_entry: the host bar being judged is this many bars after the entry (1 = the first bar after it). Null outside management.</summary>
        public int? BarsSinceEntry;
        /// <summary>scale_out { r }: the parent's entry price and initial risk distance in points.</summary>
        public double? ParentEntryPrice, ParentRiskDistance;
        /// <summary>same_as_position_stop: the working protective stops of the current position.</summary>
        public IList<WorkingStop> PositionStops = new List<WorkingStop>();
        public Func<IStopwatch> NewStopwatch = () => new SystemStopwatch();
        /// <summary>Slow-adapter warnings (over 50 ms) go here; null = dropped.</summary>
        public Action<string> Warn;
    }
}
