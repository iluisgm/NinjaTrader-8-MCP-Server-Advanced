using System;
using System.Globalization;
using AgentBridge.Core.Json;
using AgentBridge.Core.Plans;
using AgentBridge.Core.Wire;

namespace AgentBridge.Core.Alerts
{
    /// <summary>One price alert (API.md §5.9, DESIGN.md §8). Never linked to an order or a plan (D-001, D-035).</summary>
    public sealed class Alert
    {
        public const string Active = "active";
        public const string Triggered = "triggered";
        public const string Removed = "removed";
        public const string Expired = "expired";

        public const string ReasonTriggered = "TRIGGERED";
        public const string ReasonRemovedByAgent = "REMOVED_BY_AGENT";
        public const string ReasonRemovedInWindow = "REMOVED_IN_WINDOW";
        public const string ReasonExpired = "EXPIRED";

        /// <summary>D-047: a price alert (a level, D-035/D-046) or a condition alert (a plan-style condition, bar close).</summary>
        public const string KindPrice = "price";
        public const string KindCondition = "condition";

        // Why an active alert is not watching (wire: notWatchingReason). The level ones are D-046 (levelFrom alerts).
        public const string NoPriceSource = "NO_PRICE_SOURCE";
        public const string ChartNotFound = "CHART_NOT_FOUND";
        public const string HelperMissing = "HELPER_MISSING";
        public const string IndicatorNotFound = "INDICATOR_NOT_FOUND";
        public const string IndicatorAmbiguous = "INDICATOR_AMBIGUOUS";
        public const string PlotNotFound = "PLOT_NOT_FOUND";
        public const string DrawingNotFound = "DRAWING_NOT_FOUND";
        public const string FibLevelNotFound = "FIB_LEVEL_NOT_FOUND";
        public const string NoValue = "NO_VALUE";
        public static readonly string[] LevelMissingReasons = { ChartNotFound, HelperMissing, IndicatorNotFound, IndicatorAmbiguous, PlotNotFound, DrawingNotFound, FibLevelNotFound, NoValue };

        public string AlertId;
        public string Kind = KindPrice;
        public string Instrument;
        public string Condition;
        /// <summary>The price it compares with. With <see cref="LevelFrom"/>: the line's latest value (not tick-rounded).</summary>
        public double Level;
        /// <summary>D-046: the line the level follows; null for a fixed level.</summary>
        public LevelSource LevelFrom;
        /// <summary>D-046: when <see cref="Level"/> was last read from the line; null for a fixed level.</summary>
        public DateTimeOffset? LevelAt;
        /// <summary>
        /// D-046: the line's value at creation, the one stored in alerts.json. The live level changes every read (4× a second)
        /// and is read again after a load anyway, so storing it would rewrite the file every second for nothing.
        /// </summary>
        internal double StoredLevel;
        public string On;
        /// <summary>barClose only; null for tick.</summary>
        public Period Period;
        public string Message;
        public bool Sound = true;
        public bool Popup;   // D-045
        public string State = Active;
        /// <summary>
        /// It can fire right now: a price feed exists and, for a levelFrom alert, the line was found. Runtime only (false
        /// after a load). Computed from the two states below by <see cref="Recompute"/>, never set on its own.
        /// </summary>
        public bool Watching;
        /// <summary>A price feed exists (the AddOn's SetWatching).</summary>
        internal bool FeedOk;
        /// <summary>levelFrom: why the line cannot be read now (one of <see cref="LevelMissingReasons"/>), or null.</summary>
        internal string LevelMissing;
        /// <summary>levelFrom: the next level read only re-bases (sets Ref) and never fires. After create, load or a missing line.</summary>
        internal bool NeedsRebase;
        /// <summary>The last trade price compared (runtime only), so a level that moves through it can fire.</summary>
        internal double? LastPrice;

        // ---- D-047 condition alerts (Kind = condition; On = barClose, Period = the chart's period) ----
        public Condition When;
        /// <summary>The chart the agent named; the series is kept by instrument + <see cref="Period"/>.</summary>
        public string ChartId;
        /// <summary>The bar that fired it (its close time).</summary>
        public DateTimeOffset? BarTime;
        /// <summary>The last evaluation: bar time, value or error. Runtime only.</summary>
        public DateTimeOffset? CheckAt;
        public bool? CheckValue;
        public string CheckNote;
        /// <summary>The last evaluation failed (LEVEL_MISSING, ADAPTER_ERROR, …): not watching until one succeeds.</summary>
        internal string EvalError;
        public DateTimeOffset CreatedAt, ExpiresAt;
        public DateTimeOffset? EndedAt;
        public string EndedReason;
        public double? Price;
        public bool Late;
        /// <summary>The last side seen that was not "at" (DESIGN.md §8). Kept in alerts.json, not on the wire.</summary>
        public Side? Ref;
        /// <summary>barClose: the newest bar already evaluated, so a bar from a second chart is not evaluated twice.</summary>
        public DateTimeOffset? LastBarTime;
        /// <summary>Loaded from alerts.json and no price seen since: if the first price fires it, it is late.</summary>
        internal bool AfterLoad;

        public bool IsActive { get { return State == Active; } }

        /// <summary>Why an active alert is not watching, or null.</summary>
        public string NotWatchingReason
        {
            get
            {
                if (!IsActive || Watching) return null;
                if (LevelFrom != null && LevelMissing != null) return LevelMissing;
                if (Kind == KindCondition && EvalError != null && FeedOk) return EvalError;
                return NoPriceSource;
            }
        }

        internal void Recompute() { Watching = IsActive && FeedOk && (LevelFrom == null || LevelMissing == null) && (Kind != KindCondition || EvalError == null); }

        public Alert Clone() { return (Alert)MemberwiseClone(); }

        public JsonValue ToJson(TimeZoneInfo tz)
        {
            if (Kind == KindCondition) return ConditionJson(tz);
            return J.Obj()
                .Add("alertId", J.S(AlertId))
                .Add("kind", J.S(Kind))
                .Add("instrument", J.S(Instrument))
                .Add("condition", J.S(Condition))
                .Add("level", J.N(Level))
                .Add("levelFrom", LevelFrom != null ? LevelFrom.ToJson() : JsonValue.Null())
                .Add("levelAt", J.S(LevelAt.HasValue ? WireTime.Format(LevelAt.Value, tz) : null))
                .Add("on", J.S(On))
                .Add("period", Period != null ? Period.ToJson() : JsonValue.Null())
                .Add("message", J.S(Message))
                .Add("sound", J.B(Sound))
                .Add("popup", J.B(Popup))
                .Add("state", J.S(State))
                .Add("watching", J.B(Watching))
                .Add("notWatchingReason", J.S(NotWatchingReason))
                .Add("createdAt", J.S(WireTime.Format(CreatedAt, tz)))
                .Add("expiresAt", J.S(WireTime.Format(ExpiresAt, tz)))
                .Add("endedAt", J.S(EndedAt.HasValue ? WireTime.Format(EndedAt.Value, tz) : null))
                .Add("endedReason", J.S(EndedReason))
                .Add("price", J.N(Price))
                .Add("late", J.B(Late));
        }

        /// <summary>D-047: the wire shape of a condition alert (API.md §5.9b).</summary>
        private JsonValue ConditionJson(TimeZoneInfo tz)
        {
            return J.Obj()
                .Add("alertId", J.S(AlertId))
                .Add("kind", J.S(Kind))
                .Add("instrument", J.S(Instrument))
                .Add("when", When.ToJson())
                .Add("chart", J.Obj().Add("chartId", J.S(ChartId)).Add("period", Period.ToJson()))
                .Add("message", J.S(Message))
                .Add("sound", J.B(Sound))
                .Add("popup", J.B(Popup))
                .Add("state", J.S(State))
                .Add("watching", J.B(Watching))
                .Add("notWatchingReason", J.S(NotWatchingReason))
                .Add("lastCheck", CheckAt.HasValue
                    ? J.Obj().Add("barTime", J.S(WireTime.Format(CheckAt.Value, tz))).Add("value", CheckValue.HasValue ? J.B(CheckValue.Value) : JsonValue.Null()).Add("note", J.S(CheckNote))
                    : JsonValue.Null())
                .Add("createdAt", J.S(WireTime.Format(CreatedAt, tz)))
                .Add("expiresAt", J.S(WireTime.Format(ExpiresAt, tz)))
                .Add("endedAt", J.S(EndedAt.HasValue ? WireTime.Format(EndedAt.Value, tz) : null))
                .Add("endedReason", J.S(EndedReason))
                .Add("barTime", J.S(BarTime.HasValue ? WireTime.Format(BarTime.Value, tz) : null))
                .Add("late", J.B(Late));
        }

        /// <summary>The data of an <c>alert.triggered</c> event (API.md §5.4). The event itself carries the time.</summary>
        public JsonValue TriggeredEventData()
        {
            if (Kind == KindCondition)
                return J.Obj()
                    .Add("alertId", J.S(AlertId))
                    .Add("kind", J.S(Kind))
                    .Add("instrument", J.S(Instrument))
                    .Add("when", When.ToJson())
                    .Add("period", Period.ToJson())
                    .Add("barTime", J.S(BarTime.HasValue ? WireTime.Format(BarTime.Value, TimeZoneInfo.Utc) : null))
                    .Add("late", J.B(Late))
                    .Add("message", J.S(Message));
            return J.Obj()
                .Add("alertId", J.S(AlertId))
                .Add("kind", J.S(Kind))
                .Add("instrument", J.S(Instrument))
                .Add("condition", J.S(Condition))
                .Add("level", J.N(Level))
                .Add("levelFrom", LevelFrom != null ? LevelFrom.ToJson() : JsonValue.Null())
                .Add("on", J.S(On))
                .Add("period", Period != null ? Period.ToJson() : JsonValue.Null())
                .Add("price", J.N(Price))
                .Add("late", J.B(Late))
                .Add("message", J.S(Message));
        }

        // ---- persistence (alerts.json): UTC round-trip times, every field explicit ----

        internal JsonValue ToStore()
        {
            return J.Obj()
                .Add("alertId", J.S(AlertId)).Add("instrument", J.S(Instrument)).Add("condition", J.S(Condition))
                .Add("level", J.N(LevelFrom != null ? StoredLevel : Level)).Add("on", J.S(On)).Add("period", Period != null ? Period.ToJson() : JsonValue.Null())
                .Add("message", J.S(Message)).Add("sound", J.B(Sound)).Add("popup", J.B(Popup)).Add("state", J.S(State))
                .Add("createdAt", J.S(Utc(CreatedAt))).Add("expiresAt", J.S(Utc(ExpiresAt)))
                .Add("endedAt", J.S(Utc(EndedAt))).Add("endedReason", J.S(EndedReason))
                .Add("price", J.N(Price)).Add("late", J.B(Late))
                .Add("ref", J.S(CrossRule.RefText(Ref))).Add("lastBarTime", J.S(Utc(LastBarTime)))
                .Add("levelFrom", LevelFrom != null ? LevelFrom.ToJson() : JsonValue.Null()).Add("levelAt", JsonValue.Null())
                .Add("kind", J.S(Kind)).Add("when", When != null ? When.ToJson() : JsonValue.Null()).Add("chartId", J.S(ChartId)).Add("barTime", J.S(Utc(BarTime)));
        }

        internal static Alert FromStore(JsonValue o)
        {
            o.EnsureOnly("alertId", "instrument", "condition", "level", "on", "period", "message", "sound", "popup", "state", "createdAt",
                "expiresAt", "endedAt", "endedReason", "price", "late", "ref", "lastBarTime", "levelFrom", "levelAt", "kind", "when", "chartId", "barTime");
            var a = new Alert
            {
                AlertId = o.GetString("alertId"), Instrument = o.GetString("instrument"), Condition = OptString(o, "condition"),
                Level = o.GetDouble("level"), On = o.GetString("on"),
                Period = o.Get("period").Kind == JsonKind.Null ? null : Period.FromJson(o.Get("period")),
                Kind = o.Has("kind") ? o.GetString("kind") : KindPrice,
                Message = OptString(o, "message"), Sound = o.GetBool("sound"), Popup = o.Has("popup") && o.GetBool("popup"), State = o.GetString("state"),
                CreatedAt = Time(o, "createdAt").Value, ExpiresAt = Time(o, "expiresAt").Value,
                EndedAt = Time(o, "endedAt"), EndedReason = OptString(o, "endedReason"),
                Price = o.Get("price").Kind == JsonKind.Null ? (double?)null : o.GetDouble("price"),
                Late = o.GetBool("late"), Ref = CrossRule.ParseRef(OptString(o, "ref")), LastBarTime = Time(o, "lastBarTime"),
            };
            if (a.Kind != KindPrice && a.Kind != KindCondition) throw new ArgumentException("bad kind " + a.Kind);
            if (a.Kind == KindCondition)
            {
                var issues = new System.Collections.Generic.List<Issue>();
                a.When = o.Has("when") && o.Get("when").Kind != JsonKind.Null ? PlanParser.ParseAlertCondition(o.Get("when"), "when", issues) : null;
                if (a.When == null) throw new ArgumentException("condition alert " + a.AlertId + " without a valid when");
                a.ChartId = OptString(o, "chartId");
                if (o.Has("barTime")) a.BarTime = Time(o, "barTime");
                if (a.Period == null) throw new ArgumentException("condition alert " + a.AlertId + " without its period");
            }
            else if (!CrossRule.IsCondition(a.Condition)) throw new ArgumentException("bad condition " + a.Condition);
            if (a.On != AlertSpec.OnTick && a.On != AlertSpec.OnBarClose) throw new ArgumentException("bad on " + a.On);
            if ((a.On == AlertSpec.OnBarClose) != (a.Period != null)) throw new ArgumentException("period does not match on for " + a.AlertId);
            if (a.State != Active && a.State != Triggered && a.State != Removed && a.State != Expired) throw new ArgumentException("bad state " + a.State);
            if (a.IsActive != !a.EndedAt.HasValue) throw new ArgumentException("endedAt does not match state for " + a.AlertId);
            // D-046 keys are absent in files written before it.
            if (o.Has("levelFrom") && o.Get("levelFrom").Kind != JsonKind.Null)
            {
                a.LevelFrom = LevelSource.FromStore(o.Get("levelFrom"));
                a.LevelFrom.ChartInstrument = a.Instrument;
                if (a.LevelFrom.ChartPeriod == null) throw new ArgumentException("levelFrom without its chart period for " + a.AlertId);
            }
            if (o.Has("levelAt")) a.LevelAt = Time(o, "levelAt");
            a.StoredLevel = a.Level;
            a.AfterLoad = a.IsActive;
            if (a.LevelFrom != null)
            {
                a.NeedsRebase = true;           // the line may have moved while NinjaTrader was closed: re-base, do not fire
                a.LevelMissing = NoValue;       // not watching until the AddOn reads the line again
            }
            return a;
        }

        private static string Utc(DateTimeOffset? t)
        {
            return t.HasValue ? t.Value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture) : null;
        }

        private static DateTimeOffset? Time(JsonValue o, string k)
        {
            var v = o.Get(k);
            if (v.Kind == JsonKind.Null) return null;
            return DateTimeOffset.Parse(o.GetString(k), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
        }

        private static string OptString(JsonValue o, string k)
        {
            var v = o.Get(k);
            return v.Kind == JsonKind.Null ? null : o.GetString(k);
        }
    }
}
