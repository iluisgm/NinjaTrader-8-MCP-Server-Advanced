using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Media;
using AgentBridge.Core.Config;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using AgentBridge.Core.Wire;
using AlertBook = AgentBridge.Core.Alerts.AlertBook;
using AlertSpec = AgentBridge.Core.Alerts.AlertSpec;
using CoreAlert = AgentBridge.Core.Alerts.Alert;
using CrossRule = AgentBridge.Core.Alerts.CrossRule;
using LineValue = AgentBridge.Core.Alerts.LineValue;
using ConditionAlertSpec = AgentBridge.Core.Alerts.ConditionAlertSpec;
using LevelSource = AgentBridge.Core.Alerts.LevelSource;
using LevelKind = AgentBridge.Core.Alerts.LevelKind;
using ChartControl = NinjaTrader.Gui.Chart.ChartControl;
using Helper = NinjaTrader.NinjaScript.Indicators.AgentBridgeHelper;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    /// <summary>
    /// Price alerts (DESIGN §8, API.md §5.9, D-035, T-093): the routes, the alert book's lifetime (alerts.json), the feeds
    /// and the raise. Tick alerts get prices from <see cref="AlertFeed"/> (PROBES §P11 feed B); bar-close alerts from the
    /// helpers' bar-close path (<see cref="EventSources.BarClosed"/>). A fired alert is raised with NinjaTrader's
    /// <c>Alert.AlertCallback</c> (Alerts log + sound, verified in P11), an <c>alert.triggered</c> event and an ALERT line
    /// in the window. An alert never touches an order or a plan (D-001).
    /// Threading: the book is called outside any NinjaTrader lock and returns clones; the raise runs on the thread pool, so
    /// the market-data thread and the chart thread never wait on it. A stopped handler (after F5) never raises or saves.
    /// </summary>
    internal sealed class AlertsHandler : IDisposable
    {
        private const int TickMs = 1000;
        private const int LevelMs = 250;   // D-046: how often the lines of levelFrom alerts are read (PROBES §P12)
        private const int WatchEvery = 5;   // ticks between two checks of which charts feed bar-close alerts
        private static readonly Brush Back = Frozen(Color.FromRgb(0x3a, 0x2a, 0x10));
        private static readonly Brush Fore = Frozen(Colors.White);

        /// <summary>The running handler, or null (the chart helpers' bar-close path reads it).</summary>
        private static volatile AlertsHandler current;

        private readonly object saveGate = new object();
        private readonly AlertBook book;
        private readonly string dir;
        private readonly AlertFeed feed;
        private readonly Timer timer;
        private readonly Timer levelTimer;
        private readonly object pollGate = new object();
        private bool polling;   // a line read runs (a slow chart must not stack reads)
        /// <summary>The bar each line's last value belonged to, to see a new session start (re-base, not a touch).</summary>
        private readonly Dictionary<string, int> lineBar = new Dictionary<string, int>(StringComparer.Ordinal);
        private volatile bool stopped;
        private string savedJson;
        private int ticks;

        public AlertsHandler(string dir, BridgeConfig config)
        {
            this.dir = dir;
            string warning;
            book = AlertBook.Load(dir, out warning, config);
            if (warning != null) { BridgeLog.Error(warning); ActivityLog.Add("WARN", warning); }
            book.Prune();
            savedJson = book.ToJson();
            feed = new AlertFeed(OnTrade);
            current = this;
            timer = new Timer(_ => Tick(), null, 0, TickMs);
            levelTimer = new Timer(_ => PollLevels(), null, LevelMs, LevelMs);
            BridgeLog.Info("alerts loaded: " + book.ActiveCount + " active");
        }

        public int ActiveCount { get { return book.ActiveCount; } }

        // ---- routes ----

        /// <summary>D-070 item 5: the active alerts, for set_drawing_display's affectedAlerts (read only).</summary>
        internal IList<CoreAlert> ActiveAlerts() { return book.List("active"); }

        /// <summary>GET /v1/alerts?state=active|all</summary>
        public JsonValue List(HttpRequest req)
        {
            var arr = JsonValue.NewArray();
            foreach (var a in book.List(req.QueryValue("state"))) arr.Add(DrawingsHandler.AnnotateAlert(a.ToJson(BridgeHost.DisplayTimeZone), a));
            return J.Obj().Add("alerts", arr);
        }

        /// <summary>POST /v1/alerts</summary>
        public JsonValue Create(HttpRequest req)
        {
            var spec = AlertSpec.Parse(Body(req));
            var inst = FindInstrument(spec.Instrument);
            spec.Instrument = inst.FullName;   // the book compares names exactly (OnPrice, OnBarClose)

            double? last = null;
            DateTimeOffset? lastBarTime = null;
            bool watching;
            if (spec.On == AlertSpec.OnTick)
            {
                feed.Ensure(inst);   // feed B needs no chart, so a tick alert always has a feed
                watching = true;
                last = feed.LastPrice(inst.FullName) ?? MarketDataLast(inst);
            }
            else
            {
                double close;
                DateTimeOffset time;
                watching = LastClosedBar(inst.FullName, spec.Period, out close, out time);
                if (watching && time != default(DateTimeOffset)) { last = close; lastBarTime = time; }
            }
            double? levelNow = spec.LevelFrom != null ? ResolveLine(spec) : null;
            var created = book.Create(spec, inst.MasterInstrument.TickSize, last, lastBarTime, watching, levelNow);
            SaveIfChanged();
            return created.ToJson(BridgeHost.DisplayTimeZone);
        }

        /// <summary>
        /// POST /v1/alerts/conditions (D-047): a condition alert on a chart's series. The chart must be ready; every
        /// indicator and drawing the condition names must be on it now (the error says what is there).
        /// </summary>
        public JsonValue CreateCondition(HttpRequest req)
        {
            var spec = ConditionAlertSpec.Parse(Body(req));
            var inst = FindInstrument(spec.Instrument);
            spec.Instrument = inst.FullName;
            var helper = BarsHandler.ResolveHelper(spec.ChartId);
            var chart = ChartRegistry.FindChartOf(helper);
            var bars0 = helper.GetBars();
            if (chart == null || bars0 == null || bars0.Instrument == null)
                throw new BridgeException(ErrorCode.ChartNotFound, "Chart " + spec.ChartId + " is closing or reloading. Call list_charts.", J.Obj().Add("chartId", J.S(spec.ChartId)));
            spec.ChartInstrument = bars0.Instrument.FullName;
            spec.ChartPeriod = ChartsHandler.ToPeriod(bars0.BarsPeriod);
            if (spec.ChartPeriod == null) throw BridgeException.InvalidField("chartId", "Chart " + spec.ChartId + " has a bar type the bridge cannot name.");
            helper.RunOnChart(() => { CheckLines(spec.When, spec.ChartId, chart, helper, "when"); return 0; }, 5000);
            var a = book.CreateCondition(spec, true);
            SaveIfChanged();
            BridgeLog.Info("condition alert " + a.AlertId + " created on " + spec.ChartInstrument + " " + spec.ChartPeriod.ToText());
            return J.Obj().Add("alert", DrawingsHandler.AnnotateAlert(a.ToJson(BridgeHost.DisplayTimeZone), a));
        }

        /// <summary>At create, on the chart's thread: every indicator and drawing level in the condition exists on the chart.</summary>
        private static void CheckLines(global::AgentBridge.Core.Plans.Condition c, string chartId, ChartControl chart, Helper helper, string path)
        {
            if (c == null) return;
            for (int i = 0; i < c.Children.Count; i++) CheckLines(c.Children[i], chartId, chart, helper, path);
            CheckLines(c.Child, chartId, chart, helper, path);
            var p = c.Level;
            if (p == null) return;
            if (p.Kind == global::AgentBridge.Core.Plans.PriceKind.Indicator)
            {
                var s = new LevelSource { Kind = LevelKind.Indicator, ChartId = chartId, Indicator = p.Indicator, Plot = p.Plot };
                if (p.IndicatorParams != null) s.Params = new SortedDictionary<string, JsonValue>(p.IndicatorParams, StringComparer.Ordinal);
                LevelLines.Value(chart, helper, s, -1, true);   // throws INDICATOR_NOT_FOUND / INVALID_ARGUMENT with what is there
            }
            else if (p.Kind == global::AgentBridge.Core.Plans.PriceKind.Drawing)
                LevelLines.Value(chart, helper, new LevelSource { Kind = LevelKind.Drawing, ChartId = chartId, Drawing = p.Tag, Edge = p.Edge }, -1, true);
        }

        /// <summary>
        /// D-047: condition alerts of this series, judged after the chart finished this bar update (an OnBarClose indicator
        /// may compute the closed bar after the helper did), from a pool thread through RunOnChart.
        /// </summary>
        private void ConditionBarClose(Helper helper, ChartControl chart, string instrument, Period period, DateTimeOffset time, int index)
        {
            try
            {
                var host = AgentBridgeAddOn.CurrentHost;
                var adapters = host != null && host.Plans != null ? host.Plans.Registry : null;
                var fired = helper.RunOnChart(() => book.OnConditionBar(instrument, period, time,
                    a => PlanContextAdapter.EvaluateAlert(a, adapters, helper, chart, helper.GetBars(), index)), 3000);
                if (fired.Count > 0) Fire(fired);
                SaveIfChanged();
            }
            catch (Exception ex)
            {
                BridgeLog.Info("condition alerts bar close: " + ex.GetType().Name + "; the next chart of this series may judge it");
            }
        }

        /// <summary>DELETE /v1/alerts/{alertId}</summary>
        public JsonValue Remove(HttpRequest req)
        {
            var a = book.Remove(req.PathParams["alertId"], CoreAlert.ReasonRemovedByAgent);
            SaveIfChanged();
            return J.Obj().Add("alert", a.ToJson(BridgeHost.DisplayTimeZone));
        }

        // ---- D-046: lines (levelFrom) ----

        /// <summary>
        /// At create: the chart must exist with a ready helper; its instrument and period are kept (a chartId changes after a
        /// restart). Returns the line's value now (tick) or on the last closed bar (barClose, the bar the ref is taken from).
        /// </summary>
        private static double? ResolveLine(AlertSpec spec)
        {
            var lf = spec.LevelFrom;
            var helper = BarsHandler.ResolveHelper(lf.ChartId);   // CHART_NOT_FOUND, HELPER_MISSING, CHART_LOADING
            var chart = ChartRegistry.FindChartOf(helper);
            var bars0 = helper.GetBars();
            if (chart == null || bars0 == null || bars0.Instrument == null)
                throw new BridgeException(ErrorCode.ChartNotFound, "Chart " + lf.ChartId + " is closing or reloading. Call list_charts.", J.Obj().Add("chartId", J.S(lf.ChartId)));
            lf.ChartInstrument = bars0.Instrument.FullName;
            lf.ChartPeriod = ChartsHandler.ToPeriod(bars0.BarsPeriod);
            if (lf.ChartPeriod == null) throw BridgeException.InvalidField("levelFrom.chartId", "Chart " + lf.ChartId + " has a bar type the bridge cannot name.");
            var read = helper.RunOnChart(() =>
            {
                int at = spec.On == AlertSpec.OnBarClose ? helper.GetBars().Count - 2 : -1;   // the newest bar of a ready chart is forming
                return LevelLines.Value(chart, helper, lf, at, true);
            }, 5000);
            return read.Value;
        }

        /// <summary>Every 250 ms: reads each distinct line once, on a ready chart of its instrument and period.</summary>
        private void PollLevels()
        {
            if (stopped) return;
            lock (pollGate) { if (polling) return; polling = true; }
            try
            {
                var sources = book.LevelSources();
                if (sources.Count == 0) return;
                var fired = new List<CoreAlert>();
                // Ready charts with their series, read once per round.
                var charts = new List<KeyValuePair<Helper, ChartControl>>();
                foreach (var h in ChartRegistry.ReadyHelpers())
                {
                    var c = ChartRegistry.FindChartOf(h);
                    if (c != null && h.GetBars() != null && h.GetBars().Instrument != null) charts.Add(new KeyValuePair<Helper, ChartControl>(h, c));
                }
                // Each line is read on the chart its alert named, else on any chart of the same instrument and period
                // (after a restart chartIds change; the series is what the alert keeps).
                var byChart = new Dictionary<Helper, List<LevelSource>>();
                foreach (var s in sources)
                {
                    KeyValuePair<Helper, ChartControl>? pick = null;
                    foreach (var kv in charts)
                    {
                        var b = kv.Key.GetBars();
                        if (b.Instrument.FullName != s.ChartInstrument || !s.ChartPeriod.Equals(ChartsHandler.ToPeriod(b.BarsPeriod))) continue;
                        if (pick == null || ChartRegistry.IdFor(kv.Value) == s.ChartId) pick = kv;
                        if (ChartRegistry.IdFor(kv.Value) == s.ChartId) break;
                    }
                    if (pick == null)
                    {
                        fired.AddRange(book.OnLevel(s.Key, null, CoreAlert.HelperMissing));
                        continue;
                    }
                    List<LevelSource> list0;
                    if (!byChart.TryGetValue(pick.Value.Key, out list0)) byChart[pick.Value.Key] = list0 = new List<LevelSource>();
                    list0.Add(s);
                }
                foreach (var group in byChart)
                {
                    var h0 = group.Key;
                    var c0 = charts.First(kv => kv.Key == h0).Value;
                    var list = group.Value;
                    List<LevelLines.Read> reads;
                    try { reads = h0.RunOnChart(() => list.Select(s => LevelLines.Value(c0, h0, s, -1, false)).ToList(), 1000); }
                    catch (Exception ex)
                    {
                        BridgeLog.Info("alert lines: " + ex.GetType().Name + " on " + ChartRegistry.IdFor(c0) + "; next round");
                        continue;
                    }
                    for (int k = 0; k < list.Count; k++)
                    {
                        var s = list[k];
                        var r = reads[k];
                        bool rebase = false;
                        if (r.BarIndex >= 0)
                        {
                            int prev;
                            // A value from a new bar that opens a session: the line was redefined (pivots, VWAP), not reached.
                            rebase = r.FirstBarOfSession && (!lineBar.TryGetValue(s.Key, out prev) || prev != r.BarIndex);
                            lineBar[s.Key] = r.BarIndex;
                        }
                        fired.AddRange(book.OnLevel(s.Key, r.Value, r.Missing, rebase));
                    }
                }
                if (fired.Count > 0) Fire(fired);
            }
            catch (Exception ex)
            {
                BridgeLog.Error("alert lines: " + ex.GetType().Name + ": " + ex.Message);
            }
            finally { lock (pollGate) polling = false; }
        }

        /// <summary>
        /// D-046 (T-125b): bar-close alerts on a line, judged after the chart finished this bar update (an indicator may
        /// compute the closed bar after the helper did), from a pool thread through RunOnChart.
        /// </summary>
        private void LineBarClose(Helper helper, ChartControl chart, string instrument, Period period, DateTimeOffset time, double close, int index)
        {
            try
            {
                var fired = helper.RunOnChart(() =>
                {
                    var bars = helper.GetBars();
                    bool first = false;
                    try { first = bars.IsFirstBarOfSessionByIndex(index); } catch (Exception) { }
                    return book.OnBarClose(instrument, period, time, close, s =>
                    {
                        var r = LevelLines.Value(chart, helper, s, index, false);
                        return new LineValue(r.Value, first);
                    });
                }, 2000);
                if (fired.Count > 0) Fire(fired);
            }
            catch (Exception ex)
            {
                BridgeLog.Info("alert line bar close: " + ex.GetType().Name + "; the next chart of this series may judge it");
            }
        }

        // ---- window (the Alerts tab) ----

        /// <summary>The active alerts, oldest first, for the window's Alerts tab.</summary>
        public IList<CoreAlert> ActiveForWindow()
        {
            return book.List(CoreAlert.Active).OrderBy(a => a.CreatedAt).ToList();
        }

        /// <summary>The trader's ✕ in the Alerts tab: removed with REMOVED_IN_WINDOW. Never touches an order.</summary>
        public void RemoveFromWindow(string alertId)
        {
            var a = book.Remove(alertId, CoreAlert.ReasonRemovedInWindow);
            SaveIfChanged();
            if (a.EndedReason != CoreAlert.ReasonRemovedInWindow) return;   // it fired or expired a moment before the click
            BridgeLog.Info("alert " + alertId + " removed in window");
            ActivityLog.Add("ALERT", "You removed " + Describe(a) + ".");
        }

        // ---- feeds ----

        private void OnTrade(string instrument, double price)
        {
            if (stopped) return;
            IList<CoreAlert> fired;
            try { fired = book.OnPrice(instrument, price); }
            catch (Exception ex) { BridgeLog.Error("alerts on price: " + ex.GetType().Name + ": " + ex.Message); return; }
            if (fired.Count > 0) Fire(fired);
        }

        /// <summary>From <see cref="EventSources.BarClosed"/> on the chart's thread: the bar at <paramref name="index"/> closed.</summary>
        public static void BarClosed(ChartControl chart, global::NinjaTrader.Data.Bars bars, int index)
        {
            var h = current;
            if (h == null || h.stopped || bars == null || bars.Instrument == null) return;
            try
            {
                var period = ChartsHandler.ToPeriod(bars.BarsPeriod);
                if (period == null) return;
                var time = ToOffset(bars.GetTime(index));
                if (time == null) return;
                double close = bars.Instrument.MasterInstrument.RoundToTickSize(bars.GetClose(index));
                var fired = h.book.OnBarClose(bars.Instrument.FullName, period, time.Value, close);   // fixed levels now
                if (fired.Count > 0) h.Fire(fired);
                var helper = chart != null ? ChartRegistry.HelperOn(chart) : null;
                if (helper != null && h.book.LevelSources().Count > 0)
                {
                    string inst = bars.Instrument.FullName;
                    var t = time.Value;
                    ThreadPool.QueueUserWorkItem(_ => h.LineBarClose(helper, chart, inst, period, t, close, index));
                }
                if (helper != null && h.book.HasConditionAlerts(bars.Instrument.FullName, period))   // D-047
                {
                    string inst = bars.Instrument.FullName;
                    var t = time.Value;
                    ThreadPool.QueueUserWorkItem(_ => h.ConditionBarClose(helper, chart, inst, period, t, index));
                }
            }
            catch (Exception ex)
            {
                BridgeLog.Error("alerts on bar close: " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        private void Fire(IList<CoreAlert> fired)
        {
            foreach (var a in fired)
            {
                var alert = a;
                string late = alert.Late ? " (late: it crossed while NinjaTrader was not watching)" : "";
                BridgeLog.Info("alert " + alert.AlertId + " triggered" + late);
                ActivityLog.Add("ALERT", Describe(alert) + " fired" + late + ".");
                EventSources.AlertTriggered(alert.TriggeredEventData());
                ThreadPool.QueueUserWorkItem(_ => Raise(alert));
            }
            SaveIfChanged();
        }

        /// <summary>NinjaTrader's Alerts log line and sound (PROBES §P11). A unique id per raise, rearm 0: never suppressed.</summary>
        private void Raise(CoreAlert a)
        {
            if (stopped) return;
            try
            {
                var inst = global::NinjaTrader.Cbi.Instrument.GetInstrument(a.Instrument, false);
                // sound: false → an empty sound path (inferred to play nothing).
                string sound = a.Sound ? Path.Combine(global::NinjaTrader.Core.Globals.InstallDir, "sounds", "Alert1.wav") : "";
                string text = string.IsNullOrEmpty(a.Message) ? Describe(a) : a.Message + " · " + Describe(a);
                string id = "AB_" + a.AlertId + "_" + DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture);
                global::NinjaTrader.NinjaScript.Alert.AlertCallback(inst, "Agent Bridge", id, DateTime.Now, Priority.High, text, sound, Back, Fore, 0);
                if (a.Popup) AlertPopup.ShowFor(a);   // D-045: a window that stays until the trader clicks OK
            }
            catch (Exception ex)
            {
                BridgeLog.Error("alert raise " + a.AlertId + ": " + ex.GetType().Name + ": " + ex.Message);
                ActivityLog.Add("ERROR", "Alert " + a.AlertId + " fired but NinjaTrader's Alerts log refused it. See the bridge log.");
            }
        }

        private void Tick()
        {
            if (stopped) return;
            try
            {
                foreach (var a in book.Expire())
                {
                    BridgeLog.Info("alert " + a.AlertId + " expired");
                    ActivityLog.Add("ALERT", Describe(a) + " expired without firing.");
                }
                var active = book.List(CoreAlert.Active);
                feed.Reconcile(active.Where(a => a.On == AlertSpec.OnTick).Select(a => a.Instrument).Distinct());
                if (ticks++ % WatchEvery == 0) UpdateWatching(active);
                SaveIfChanged();   // also saves each alert's last side (ref), so a cross while NinjaTrader is closed is seen
            }
            catch (Exception ex)
            {
                BridgeLog.Error("alerts tick: " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        /// <summary>Tick alerts: a feed exists. Bar-close alerts: a ready chart of that instrument and period exists.</summary>
        private void UpdateWatching(IList<CoreAlert> active)
        {
            foreach (var name in active.Where(a => a.On == AlertSpec.OnTick).Select(a => a.Instrument).Distinct())
                book.SetWatching(name, null, feed.Has(name));
            var bar = active.Where(a => a.On == AlertSpec.OnBarClose).ToList();
            if (bar.Count == 0) return;
            var fed = new HashSet<string>(StringComparer.Ordinal);
            foreach (var h in ChartRegistry.ReadyHelpers())
            {
                try
                {
                    // Reads two references off the chart's thread (inferred safe); no RunOnChart every few seconds.
                    var b = h.GetBars();
                    if (b == null || b.Instrument == null) continue;
                    var p = ChartsHandler.ToPeriod(b.BarsPeriod);
                    if (p != null) fed.Add(Key(b.Instrument.FullName, p));
                }
                catch (Exception) { }
            }
            foreach (var a in bar) book.SetWatching(a.Instrument, a.Period, fed.Contains(Key(a.Instrument, a.Period)));
        }

        private sealed class Closed
        {
            public double Close;
            public DateTimeOffset Time;
        }

        /// <summary>
        /// The newest closed bar of a ready chart with this instrument and period (on the HTTP thread, like BarsHandler).
        /// True when such a chart exists; the time stays default when it has no closed bar yet.
        /// </summary>
        private static bool LastClosedBar(string instrument, Period period, out double close, out DateTimeOffset time)
        {
            close = 0;
            time = default(DateTimeOffset);
            foreach (var h in ChartRegistry.ReadyHelpers())
            {
                try
                {
                    var b0 = h.GetBars();
                    if (b0 == null || b0.Instrument == null || b0.Instrument.FullName != instrument || !period.Equals(ChartsHandler.ToPeriod(b0.BarsPeriod))) continue;
                    var r = h.RunOnChart(() =>
                    {
                        var b = h.GetBars();
                        int i = b.Count - 2;   // the newest bar of a ready (realtime) chart is still forming (BarsHandler)
                        if (i < 0) return new Closed();
                        var t = ToOffset(b.GetTime(i));
                        return new Closed { Close = b.Instrument.MasterInstrument.RoundToTickSize(b.GetClose(i)), Time = t ?? default(DateTimeOffset) };
                    }, 5000);
                    close = r.Close;
                    time = r.Time;
                    return true;
                }
                catch (Exception ex)
                {
                    BridgeLog.Info("alert last bar: " + ex.GetType().Name + "; next chart");
                }
            }
            return false;
        }

        // ---- persistence and lifetime ----

        private void SaveIfChanged()
        {
            if (stopped) return;
            lock (saveGate)
            {
                if (stopped) return;
                var json = book.ToJson();
                if (json == savedJson) return;
                try
                {
                    book.Save(dir);
                    savedJson = json;
                }
                catch (Exception ex)
                {
                    BridgeLog.Error("alerts save: " + ex.GetType().Name + ": " + ex.Message);
                }
            }
        }

        /// <summary>Stops the timer and the feed. It does not save: after an F5 the new bridge already owns alerts.json.</summary>
        public void Dispose()
        {
            stopped = true;
            if (current == this) current = null;
            try { timer.Dispose(); } catch (Exception) { }
            try { levelTimer.Dispose(); } catch (Exception) { }
            try { feed.Dispose(); } catch (Exception ex) { BridgeLog.Error("alert feed dispose: " + ex.GetType().Name); }
        }

        // ---- helpers ----

        private static JsonValue Body(HttpRequest req)
        {
            if (string.IsNullOrEmpty(req.Body)) throw BridgeException.InvalidField("body", "A JSON body is required.");
            try { return BridgeJson.Parse(req.Body); }
            catch (JsonParseException) { throw BridgeException.InvalidField("body", "The body is not valid JSON."); }
        }

        /// <summary>create: false, so a mistyped name never creates an instrument in NinjaTrader's database (as InstrumentHandler).</summary>
        private static global::NinjaTrader.Cbi.Instrument FindInstrument(string name)
        {
            global::NinjaTrader.Cbi.Instrument inst = null;
            try { inst = global::NinjaTrader.Cbi.Instrument.GetInstrument(name, false); }
            catch (Exception ex) { BridgeLog.Info("GetInstrument threw " + ex.GetType().Name + "; treated as not found"); }
            if (inst == null)
                throw new BridgeException(ErrorCode.InstrumentNotFound, "No instrument named '" + name + "'.",
                    JsonValue.NewObject().Add("instrument", JsonValue.String(name)));
            return inst;
        }

        /// <summary>NinjaTrader's last trade for the instrument, or null (same reading as InstrumentHandler).</summary>
        private static double? MarketDataLast(global::NinjaTrader.Cbi.Instrument inst)
        {
            try
            {
                var md = inst.MarketData;
                var last = md != null ? md.Last : null;
                if (last != null && last.Time != default(DateTime)) return inst.MasterInstrument.RoundToTickSize(last.Price);
            }
            catch (Exception) { }
            return null;
        }

        /// <summary>A bar time (display time zone, Kind Unspecified; inferred, as ChartsHandler.BarTime) → an instant.</summary>
        private static DateTimeOffset? ToOffset(DateTime displayTime)
        {
            try
            {
                var utc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(displayTime, DateTimeKind.Unspecified), BridgeHost.DisplayTimeZone);
                return new DateTimeOffset(utc, TimeSpan.Zero);
            }
            catch (ArgumentException) { return null; }
        }

        private static string Key(string instrument, Period p) { return instrument + "|" + p.ToText(); }

        /// <summary>"MNQ 12-26 crosses above 20150 (every trade)" — for the window, the log and the Alerts log line.</summary>
        internal static string Describe(CoreAlert a)
        {
            if (a.Kind == CoreAlert.KindCondition)   // D-047
                return "Alert " + a.AlertId + ": " + a.Instrument + " " + (a.Period != null ? a.Period.ToText() : "") + ": " + PlanCards.TriggerText(a.When);
            string cond = a.Condition == CrossRule.CrossAbove ? "crosses above" : a.Condition == CrossRule.CrossBelow ? "crosses below" : "crosses";
            string on = a.On == AlertSpec.OnBarClose && a.Period != null ? a.Period.ToText() + " close" : "every trade";
            string level = a.Level.ToString(a.LevelFrom != null ? "0.00" : "0.#####", CultureInfo.InvariantCulture);
            if (a.LevelFrom != null) level = a.LevelFrom.Describe() + " (now " + level + ")";   // D-046
            return "Alert " + a.AlertId + ": " + a.Instrument + " " + cond + " " + level + " (" + on + ")";
        }

        private static Brush Frozen(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();   // DESIGN §6
            return b;
        }
    }
}
