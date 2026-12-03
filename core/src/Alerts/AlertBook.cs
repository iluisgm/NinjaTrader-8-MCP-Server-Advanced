using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using AgentBridge.Core.Config;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using AgentBridge.Core.Session;
using AgentBridge.Core.Wire;

namespace AgentBridge.Core.Alerts
{
    public sealed class AlertCreated
    {
        public Alert Alert;
        public IList<string> Notes = new List<string>();

        public JsonValue ToJson(TimeZoneInfo tz) { return J.Obj().Add("alert", Alert.ToJson(tz)).Add("notes", J.Strs(Notes)); }
    }

    /// <summary>
    /// The price alert book (API.md §5.9, DESIGN.md §8, D-035): create, list, remove, evaluate prices and closed bars with
    /// the cross rule, expire, persist. It returns fired alerts as data; raising them is the AddOn's job.
    /// Nothing here can reach an order or a plan. Thread-safe. The clock is injected for tests.
    /// </summary>
    public sealed class AlertBook
    {
        public const string FileName = "alerts.json";
        public const int MaxActive = 100;
        public static readonly TimeSpan MaxAhead = TimeSpan.FromDays(7);
        public static readonly TimeSpan ListWindow = TimeSpan.FromHours(24);
        public static readonly TimeSpan KeepEnded = TimeSpan.FromDays(7);

        public const string NotePriceAlreadyAbove = "PRICE_ALREADY_ABOVE";
        public const string NotePriceAlreadyBelow = "PRICE_ALREADY_BELOW";
        public const string NoteNoPriceSource = "NO_PRICE_SOURCE";

        private readonly object _lock = new object();
        private readonly Func<DateTimeOffset> _clock;
        private readonly BridgeConfig _config;
        private readonly List<Alert> _alerts = new List<Alert>();
        private readonly List<Alert> _expiredUnreported = new List<Alert>();
        private int _next = 1;

        public AlertBook(BridgeConfig config = null, Func<DateTimeOffset> clock = null)
        {
            _config = config ?? BridgeConfig.Defaults();
            _clock = clock ?? (() => DateTimeOffset.UtcNow);
        }

        public int ActiveCount { get { lock (_lock) return _alerts.Count(a => a.IsActive); } }

        public Alert Find(string alertId)
        {
            lock (_lock)
            {
                var a = _alerts.FirstOrDefault(x => x.AlertId == alertId);
                return a != null ? a.Clone() : null;
            }
        }

        /// <summary>
        /// Stores a new active alert. <paramref name="lastPrice"/> is what the bridge knows now (tick: the instrument's last
        /// price; barClose: the last closed bar's close, with <paramref name="lastBarTime"/>); null when unknown.
        /// <paramref name="watching"/>: a feed exists for it right now. <paramref name="levelNow"/>: for a levelFrom spec
        /// (D-046), the line's value the AddOn just read (required; not tick-rounded).
        /// </summary>
        public AlertCreated Create(AlertSpec spec, double tickSize, double? lastPrice, DateTimeOffset? lastBarTime, bool watching, double? levelNow = null)
        {
            if (spec == null) throw new ArgumentNullException("spec");
            if (spec.LevelFrom != null)
            {
                if (spec.LevelFrom.ChartInstrument == null || spec.LevelFrom.ChartPeriod == null)
                    throw new ArgumentException("The AddOn must resolve levelFrom's chart (instrument and period) before Create.");
                if (spec.LevelFrom.ChartInstrument != spec.Instrument)
                    throw BridgeException.InvalidField("levelFrom.chartId", "Chart " + spec.LevelFrom.ChartId + " shows " + spec.LevelFrom.ChartInstrument + ", not " + spec.Instrument + ".");
                if (!IsLevel(levelNow))
                    throw BridgeException.InvalidField("levelFrom", "The line has no value yet (" + spec.LevelFrom.Describe() + "). Try again after the next bar.");
            }
            lock (_lock)
            {
                var now = _clock();
                ExpireLocked(now);
                if (_alerts.Count(x => x.IsActive) >= MaxActive)
                    throw new BridgeException(ErrorCode.LimitExceeded, "At most " + MaxActive + " active alerts. Remove some first.",
                        JsonValue.NewObject().Add("max", JsonValue.Number((long)MaxActive)));
                double level = spec.LevelFrom != null ? levelNow.Value : RoundToTick(spec.Level, tickSize);
                if (!(level > 0)) throw BridgeException.InvalidField("level", "level must be above 0 after rounding to the tick.");
                var expires = spec.ExpiresAt ?? SessionClock.NextCutoff(now, _config);
                if (expires <= now) throw BridgeException.InvalidField("expiresAt", "expiresAt must be in the future.");
                if (expires > now + MaxAhead) throw BridgeException.InvalidField("expiresAt", "expiresAt must be at most 7 days ahead.");

                var a = new Alert
                {
                    AlertId = "a_" + (_next++).ToString("D4", CultureInfo.InvariantCulture),
                    Instrument = spec.Instrument, Condition = spec.Condition, Level = level, On = spec.On, Period = spec.Period,
                    Message = spec.Message, Sound = spec.Sound, Popup = spec.Popup, State = Alert.Active, FeedOk = watching,
                    CreatedAt = now, ExpiresAt = expires,
                    LastBarTime = spec.On == AlertSpec.OnBarClose ? lastBarTime : null,
                    LevelFrom = spec.LevelFrom, LevelAt = spec.LevelFrom != null ? now : (DateTimeOffset?)null, StoredLevel = level,
                    LastPrice = spec.On == AlertSpec.OnTick ? lastPrice : null,
                };
                a.Recompute();
                var r = new AlertCreated();
                if (lastPrice.HasValue)
                {
                    var side = CrossRule.SideOf(lastPrice.Value, level);
                    a.Ref = CrossRule.NextRef(null, side);
                    if (a.Condition == CrossRule.CrossAbove && side != Side.Below) r.Notes.Add(NotePriceAlreadyAbove);
                    if (a.Condition == CrossRule.CrossBelow && side != Side.Above) r.Notes.Add(NotePriceAlreadyBelow);
                }
                if (!watching) r.Notes.Add(NoteNoPriceSource);
                _alerts.Add(a);
                r.Alert = a.Clone();
                return r;
            }
        }

        /// <summary>
        /// D-047: stores a condition alert. The AddOn resolved the chart (<see cref="ConditionAlertSpec.ChartInstrument"/>,
        /// <see cref="ConditionAlertSpec.ChartPeriod"/>); <paramref name="watching"/>: a ready chart of that series exists.
        /// </summary>
        public Alert CreateCondition(ConditionAlertSpec spec, bool watching)
        {
            if (spec == null) throw new ArgumentNullException("spec");
            if (spec.ChartInstrument == null || spec.ChartPeriod == null) throw new ArgumentException("The AddOn must resolve the chart before CreateCondition.");
            if (spec.ChartInstrument != spec.Instrument)
                throw BridgeException.InvalidField("chartId", "Chart " + spec.ChartId + " shows " + spec.ChartInstrument + ", not " + spec.Instrument + ".");
            lock (_lock)
            {
                var now = _clock();
                ExpireLocked(now);
                if (_alerts.Count(x => x.IsActive) >= MaxActive)
                    throw new BridgeException(ErrorCode.LimitExceeded, "At most " + MaxActive + " active alerts. Remove some first.",
                        JsonValue.NewObject().Add("max", JsonValue.Number((long)MaxActive)));
                var expires = spec.ExpiresAt ?? SessionClock.NextCutoff(now, _config);
                if (expires <= now) throw BridgeException.InvalidField("expiresAt", "expiresAt must be in the future.");
                if (expires > now + MaxAhead) throw BridgeException.InvalidField("expiresAt", "expiresAt must be at most 7 days ahead.");
                var a = new Alert
                {
                    AlertId = "a_" + (_next++).ToString("D4", CultureInfo.InvariantCulture),
                    Kind = Alert.KindCondition, Instrument = spec.Instrument, When = spec.When, ChartId = spec.ChartId,
                    On = AlertSpec.OnBarClose, Period = spec.ChartPeriod,
                    Message = spec.Message, Sound = spec.Sound, Popup = spec.Popup, State = Alert.Active, FeedOk = watching,
                    CreatedAt = now, ExpiresAt = expires,
                };
                a.Recompute();
                _alerts.Add(a);
                return a.Clone();
            }
        }

        /// <summary>D-047: whether any active condition alert watches this series (so the AddOn only builds a context when needed).</summary>
        public bool HasConditionAlerts(string instrument, Period period)
        {
            lock (_lock) return _alerts.Any(a => a.IsActive && a.Kind == Alert.KindCondition && a.Instrument == instrument && period.Equals(a.Period));
        }

        /// <summary>
        /// D-047: a closed bar of the series. <paramref name="evaluate"/> runs each active condition alert's <c>when</c> on
        /// that bar (the AddOn sets NotBefore = the alert's creation, so a pattern finished before it existed does not fire).
        /// A bar not newer than the last one evaluated is skipped. True fires it (once); an error means not watching, with
        /// the code as the reason; it never fires on an error and never ends. Returns the alerts that fired.
        /// </summary>
        public IList<Alert> OnConditionBar(string instrument, Period period, DateTimeOffset barTime, Func<Alert, ConditionOutcome> evaluate)
        {
            // 1. Under the lock: which alerts to judge (copies). 2. Without it: the evaluation (adapters may take up to
            // 500 ms; price alerts must not wait for them). 3. Under the lock again: apply, unless the alert ended or another
            // chart of the series judged this bar meanwhile.
            List<Alert> todo;
            lock (_lock)
            {
                ExpireLocked(_clock());
                todo = _alerts.Where(a => a.IsActive && a.Kind == Alert.KindCondition && a.Instrument == instrument && period.Equals(a.Period)
                    && (!a.LastBarTime.HasValue || barTime > a.LastBarTime.Value)).Select(a => a.Clone()).ToList();
            }
            var outcomes = new List<KeyValuePair<string, ConditionOutcome>>();
            foreach (var copy in todo)
            {
                ConditionOutcome r;
                try { r = evaluate(copy); }
                catch (Exception ex) { r = ConditionOutcome.Error("EVAL_ERROR", ex.GetType().Name + ": " + ex.Message); }
                outcomes.Add(new KeyValuePair<string, ConditionOutcome>(copy.AlertId, r));
            }
            lock (_lock)
            {
                var now = _clock();
                ExpireLocked(now);
                var fired = new List<Alert>();
                foreach (var kv in outcomes)
                {
                    var a = _alerts.FirstOrDefault(x => x.AlertId == kv.Key);
                    if (a == null || !a.IsActive || (a.LastBarTime.HasValue && barTime <= a.LastBarTime.Value)) continue;
                    var r = kv.Value;
                    a.LastBarTime = barTime;
                    a.CheckAt = barTime;
                    a.CheckValue = r.Ok ? r.Value : (bool?)null;
                    a.CheckNote = r.Ok ? r.Note : r.Detail;
                    a.EvalError = r.Ok ? null : (r.Code ?? "EVAL_ERROR");
                    a.Recompute();
                    if (r.Ok && r.Value)
                    {
                        End(a, Alert.Triggered, Alert.ReasonTriggered, now);
                        a.BarTime = barTime;
                        a.Late = a.AfterLoad;
                        fired.Add(a.Clone());
                    }
                    a.AfterLoad = false;
                }
                return fired;
            }
        }

        /// <summary><paramref name="state"/>: "active" (default) or "all" (active plus those ended in the last 24 h).</summary>
        public IList<Alert> List(string state)
        {
            state = state ?? Alert.Active;
            if (state != Alert.Active && state != "all") throw BridgeException.InvalidField("state", "state must be active or all.");
            lock (_lock)
            {
                var now = _clock();
                ExpireLocked(now);
                return _alerts
                    .Where(a => a.IsActive || (state == "all" && a.EndedAt.HasValue && now - a.EndedAt.Value <= ListWindow))
                    .Select(a => a.Clone()).ToList();
            }
        }

        /// <summary>Active → removed with <paramref name="reason"/>. An ended alert is returned unchanged. Unknown → ALERT_NOT_FOUND.</summary>
        public Alert Remove(string alertId, string reason)
        {
            if (reason != Alert.ReasonRemovedByAgent && reason != Alert.ReasonRemovedInWindow) throw new ArgumentException("reason");
            lock (_lock)
            {
                var now = _clock();
                ExpireLocked(now);
                var a = _alerts.FirstOrDefault(x => x.AlertId == alertId);
                if (a == null)
                    throw new BridgeException(ErrorCode.AlertNotFound, "No alert '" + alertId + "'. Call list_alerts.",
                        JsonValue.NewObject().Add("alertId", JsonValue.String(alertId)));
                if (a.IsActive) End(a, Alert.Removed, reason, now);
                return a.Clone();
            }
        }

        /// <summary>A trade (last price) of <paramref name="instrument"/> (FullName). Returns the alerts it fired; each fires once.</summary>
        public IList<Alert> OnPrice(string instrument, double price)
        {
            lock (_lock)
            {
                var now = _clock();
                ExpireLocked(now);
                var fired = new List<Alert>();
                foreach (var a in _alerts)
                {
                    if (!a.IsActive || a.On != AlertSpec.OnTick || a.Instrument != instrument) continue;
                    // A levelFrom alert whose line is not read yet (after a load) or missing only remembers the price.
                    if (a.LevelFrom != null && (a.NeedsRebase || a.LevelMissing != null)) { a.LastPrice = price; continue; }
                    if (Evaluate(a, price, now)) fired.Add(a.Clone());
                }
                return fired;
            }
        }

        /// <summary>
        /// A closed bar of <paramref name="instrument"/> and <paramref name="period"/>. A bar not newer than the last one an
        /// alert evaluated is skipped, so two charts with the same series do not evaluate it twice.
        /// D-046 (T-125b): a levelFrom alert compares the close with <paramref name="lineAt"/>(its line) on that same bar;
        /// no value → not evaluated (the bar stays unevaluated). A redefined line (Rebase, a moved drawing, the first bar
        /// after create, load or a missing line) only re-bases.
        /// </summary>
        public IList<Alert> OnBarClose(string instrument, Period period, DateTimeOffset barTime, double close, Func<LevelSource, LineValue> lineAt = null)
        {
            lock (_lock)
            {
                var now = _clock();
                ExpireLocked(now);
                var fired = new List<Alert>();
                foreach (var a in _alerts)
                {
                    if (!a.IsActive || a.Kind != Alert.KindPrice || a.On != AlertSpec.OnBarClose || a.Instrument != instrument || !period.Equals(a.Period)) continue;
                    if (a.LastBarTime.HasValue && barTime <= a.LastBarTime.Value) continue;
                    if (a.LevelFrom != null)
                    {
                        var line = lineAt != null ? lineAt(a.LevelFrom) : new LineValue(null);
                        if (!IsLevel(line.Value)) continue;
                        a.LastBarTime = barTime;
                        bool redefined = a.LevelFrom.Kind != LevelKind.Indicator && a.Level != line.Value.Value;
                        a.Level = line.Value.Value;
                        a.LevelAt = now;
                        a.LevelMissing = null;
                        a.Recompute();
                        if (line.Rebase || a.NeedsRebase || redefined)
                        {
                            a.NeedsRebase = false;
                            a.AfterLoad = false;
                            a.Ref = CrossRule.NextRef(null, CrossRule.SideOf(close, a.Level));
                            continue;
                        }
                    }
                    else a.LastBarTime = barTime;
                    if (Evaluate(a, close, now)) fired.Add(a.Clone());
                }
                return fired;
            }
        }

        /// <summary>D-046: the distinct lines that active alerts follow, for the AddOn to read (one read per line).</summary>
        public IList<LevelSource> LevelSources()
        {
            lock (_lock)
            {
                ExpireLocked(_clock());
                return _alerts.Where(a => a.IsActive && a.LevelFrom != null).GroupBy(a => a.LevelFrom.Key).Select(g => g.First().LevelFrom).ToList();
            }
        }

        /// <summary>
        /// D-046: a new read of the line with <paramref name="key"/> (<see cref="LevelSource.Key"/>). A value that is null,
        /// not finite or not above 0 means the line is missing (<paramref name="missingReason"/>, default NO_VALUE): the
        /// alert stays active and not watching. A valid value updates the level; if it moved through the last price the
        /// alert fires. <paramref name="rebase"/> (the line was redefined: a new session, a moved drawing) only re-bases:
        /// the side is taken again from the last price and nothing fires. The first read after create, load or a missing
        /// line always re-bases. Returns the alerts that fired.
        /// </summary>
        public IList<Alert> OnLevel(string key, double? value, string missingReason = null, bool rebase = false)
        {
            if (missingReason != null && Array.IndexOf(Alert.LevelMissingReasons, missingReason) < 0) throw new ArgumentException("missingReason");
            lock (_lock)
            {
                var now = _clock();
                ExpireLocked(now);
                var fired = new List<Alert>();
                foreach (var a in _alerts)
                {
                    if (!a.IsActive || a.LevelFrom == null || a.LevelFrom.Key != key) continue;
                    if (!IsLevel(value))
                    {
                        a.LevelMissing = missingReason ?? Alert.NoValue;
                        a.NeedsRebase = true;
                        a.Recompute();
                        continue;
                    }
                    if (a.On == AlertSpec.OnBarClose)
                    {
                        // T-125b: the poll only shows the forming bar's value; a bar-close alert is judged in OnBarClose.
                        a.Level = value.Value;
                        a.LevelAt = now;
                        a.LevelMissing = null;
                        a.Recompute();
                        continue;
                    }
                    bool moved = a.Level != value.Value;
                    a.Level = value.Value;
                    a.LevelAt = now;
                    a.LevelMissing = null;
                    a.Recompute();
                    // A drawing or fib level only moves when someone moves the drawing: a redefinition, never "price reached it".
                    // Without a price feed the last price may be stale: re-base too.
                    bool redefined = moved && a.LevelFrom.Kind != LevelKind.Indicator;
                    if (rebase || a.NeedsRebase || redefined || !a.FeedOk)
                    {
                        a.NeedsRebase = false;
                        a.AfterLoad = false;
                        a.Ref = a.LastPrice.HasValue ? CrossRule.NextRef(null, CrossRule.SideOf(a.LastPrice.Value, a.Level)) : (Side?)null;
                        continue;
                    }
                    if (moved && a.LastPrice.HasValue && Evaluate(a, a.LastPrice.Value, now)) fired.Add(a.Clone());
                }
                return fired;
            }
        }

        /// <summary>Alerts that expired since the last call (for the window and the log). Call it on a timer.</summary>
        public IList<Alert> Expire()
        {
            lock (_lock)
            {
                ExpireLocked(_clock());
                var r = _expiredUnreported.Select(a => a.Clone()).ToList();
                _expiredUnreported.Clear();
                return r;
            }
        }

        /// <summary>Marks whether a feed exists: <paramref name="period"/> null = the instrument's tick alerts, else its barClose alerts of that period.</summary>
        public void SetWatching(string instrument, Period period, bool watching)
        {
            lock (_lock)
                foreach (var a in _alerts)
                {
                    if (!a.IsActive || a.Instrument != instrument) continue;
                    if (period == null ? a.On == AlertSpec.OnTick : a.On == AlertSpec.OnBarClose && period.Equals(a.Period))
                    {
                        a.FeedOk = watching;
                        a.Recompute();   // a missing line stays "not watching" whatever the feed says
                    }
                }
        }

        /// <summary>Drops alerts that ended more than 7 days ago.</summary>
        public void Prune()
        {
            lock (_lock)
            {
                var now = _clock();
                _alerts.RemoveAll(a => a.EndedAt.HasValue && now - a.EndedAt.Value > KeepEnded);
            }
        }

        private static bool IsLevel(double? v) { return v.HasValue && !double.IsNaN(v.Value) && !double.IsInfinity(v.Value) && v.Value > 0; }

        private static bool Evaluate(Alert a, double price, DateTimeOffset now)
        {
            if (a.On == AlertSpec.OnTick) a.LastPrice = price;
            var side = CrossRule.SideOf(price, a.Level);
            bool fires = CrossRule.Fires(a.Condition, a.Ref, side);
            if (fires)
            {
                End(a, Alert.Triggered, Alert.ReasonTriggered, now);
                a.Price = price;
                a.Late = a.AfterLoad;
            }
            a.Ref = CrossRule.NextRef(a.Ref, side);
            a.AfterLoad = false;
            return fires;
        }

        /// <summary>Call under _lock. An expired alert ends at its expiry time and never fires after it.</summary>
        private void ExpireLocked(DateTimeOffset now)
        {
            foreach (var a in _alerts)
                if (a.IsActive && a.ExpiresAt <= now)
                {
                    End(a, Alert.Expired, Alert.ReasonExpired, a.ExpiresAt);
                    _expiredUnreported.Add(a);
                }
        }

        private static void End(Alert a, string state, string reason, DateTimeOffset at)
        {
            a.State = state;
            a.EndedReason = reason;
            a.EndedAt = at;
            a.Watching = false;
        }

        // ---- persistence (alerts.json, API.md §8) ----

        public string ToJson()
        {
            lock (_lock)
            {
                var v = J.Obj()
                    .Add("version", J.I(1))
                    .Add("next", J.I(_next))
                    .Add("alerts", J.Arr(_alerts.Select(a => a.ToStore())));
                return JsonWriter.Serialize(v, true);
            }
        }

        /// <summary>Parses alerts.json. Active alerts resume with watching=false; the first price that fires one sets late=true.</summary>
        public static AlertBook Parse(string text, BridgeConfig config = null, Func<DateTimeOffset> clock = null)
        {
            var o = BridgeJson.Parse(text);
            if (o.Kind != JsonKind.Object) throw new ArgumentException("alerts.json must be a JSON object");
            o.EnsureOnly("version", "next", "alerts");
            if (o.GetInt("version") != 1) throw new ArgumentException("unknown alerts.json version");
            var b = new AlertBook(config, clock) { _next = o.GetInt("next") };
            var list = o.Get("alerts");
            if (list.Kind != JsonKind.Array) throw new ArgumentException("alerts must be an array");
            foreach (var item in list.Items)
            {
                var a = Alert.FromStore(item);
                if (b._alerts.Any(x => x.AlertId == a.AlertId)) throw new ArgumentException("duplicate alertId " + a.AlertId);
                b._alerts.Add(a);
            }
            return b;
        }

        public void Save(string dir)
        {
            Prune();
            AtomicFile.WriteAllText(Path.Combine(dir, FileName), ToJson());
        }

        /// <summary>
        /// Loads alerts.json (a missing file = empty book). A file that does not parse is renamed
        /// alerts.corrupt-&lt;timestamp&gt;.json and an empty book is returned with a warning for the window (API.md §8).
        /// </summary>
        public static AlertBook Load(string dir, out string warning, BridgeConfig config = null, Func<DateTimeOffset> clock = null)
        {
            warning = null;
            var path = Path.Combine(dir, FileName);
            if (!File.Exists(path)) return new AlertBook(config, clock);
            try
            {
                return Parse(File.ReadAllText(path), config, clock);
            }
            catch (Exception ex) when (ex is JsonParseException || ex is JsonFieldException || ex is ArgumentException
                                       || ex is FormatException || ex is InvalidOperationException || ex is BridgeException)
            {
                var stamp = DateTime.Now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
                var corrupt = Path.Combine(dir, "alerts.corrupt-" + stamp + ".json");
                File.Move(path, corrupt);
                warning = "alerts.json was invalid (" + ex.Message + "). It was renamed to " + Path.GetFileName(corrupt)
                          + " and the alerts start empty.";
                return new AlertBook(config, clock);
            }
        }

        public static double RoundToTick(double v, double tickSize)
        {
            if (tickSize <= 0) return v;
            return Math.Round(Math.Round(v / tickSize) * tickSize, 10);
        }
    }
}
