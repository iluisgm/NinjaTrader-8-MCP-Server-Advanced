using System;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using AgentBridge.Core.Wire;

namespace AgentBridge.Core.Alerts
{
    /// <summary>
    /// A validated POST /v1/alerts body (API.md §5.9). Strict: unknown fields → INVALID_ARGUMENT. instrument and condition
    /// are required, plus exactly one of level (&gt; 0) or levelFrom (D-046: a line on a chart); on is tick (default) or barClose; period is required with barClose and refused with
    /// tick; message ≤ 120 characters; sound defaults to true; popup (D-045) defaults to false; expiresAt needs an offset (its range is checked by the book,
    /// which knows the time).
    /// </summary>
    public sealed class AlertSpec
    {
        public const int MaxMessage = 120;
        public const string OnTick = "tick";
        public const string OnBarClose = "barClose";

        public string Instrument;
        public string Condition;
        public double Level;
        /// <summary>D-046: the line the level follows; null for a fixed level.</summary>
        public LevelSource LevelFrom;
        public string On = OnTick;
        public Period Period;
        public string Message;
        public bool Sound = true;
        public bool Popup;   // D-045: a window in NinjaTrader that stays until the trader clicks OK
        public DateTimeOffset? ExpiresAt;

        public static AlertSpec Parse(JsonValue body)
        {
            if (body == null || body.Kind != JsonKind.Object) throw BridgeException.InvalidField("body", "The body must be a JSON object.");
            Guard(() => { body.EnsureOnly("instrument", "condition", "level", "levelFrom", "on", "period", "message", "sound", "popup", "expiresAt"); return 0; });
            var s = new AlertSpec();

            s.Instrument = RequiredString(body, "instrument");
            s.Condition = RequiredString(body, "condition");
            if (!CrossRule.IsCondition(s.Condition)) throw BridgeException.InvalidField("condition", "condition must be crossAbove, crossBelow or cross.");

            JsonValue v;
            bool hasLevel = body.TryGet("level", out v) && v.Kind != JsonKind.Null;
            JsonValue from;
            bool hasFrom = body.TryGet("levelFrom", out from) && from.Kind != JsonKind.Null;
            if (hasLevel == hasFrom) throw BridgeException.InvalidField("level", "Give exactly one of level (a price) or levelFrom (a line on a chart).");
            if (hasLevel)
            {
                if (v.Kind != JsonKind.Number) throw BridgeException.InvalidField("level", "level must be a number.");
                if (!(v.NumberValue > 0)) throw BridgeException.InvalidField("level", "level must be above 0.");
                s.Level = v.NumberValue;
            }
            else s.LevelFrom = LevelSource.Parse(from);

            if (body.TryGet("on", out v) && v.Kind != JsonKind.Null)
            {
                if (v.Kind != JsonKind.String || (v.StringValue != OnTick && v.StringValue != OnBarClose))
                    throw BridgeException.InvalidField("on", "on must be tick or barClose.");
                s.On = v.StringValue;
            }

            bool hasPeriod = body.TryGet("period", out v) && v.Kind != JsonKind.Null;
            if (s.On == OnBarClose)
            {
                if (!hasPeriod) throw BridgeException.InvalidField("period", "on=barClose needs a period, e.g. { \"type\": \"Minute\", \"value\": 1 }.");
                if (v.Kind != JsonKind.Object) throw BridgeException.InvalidField("period", "period must be an object { \"type\", \"value\" }.");
                var p = v;
                s.Period = Guard(() => Period.FromJson(p));
            }
            else if (hasPeriod)
                throw BridgeException.InvalidField("period", "period is only for on=barClose; a tick alert watches every trade.");

            if (body.TryGet("message", out v) && v.Kind != JsonKind.Null)
            {
                if (v.Kind != JsonKind.String) throw BridgeException.InvalidField("message", "message must be a string.");
                if (v.StringValue.Length > MaxMessage) throw BridgeException.InvalidField("message", "message must be at most " + MaxMessage + " characters.");
                s.Message = v.StringValue.Length == 0 ? null : v.StringValue;
            }

            if (body.TryGet("sound", out v) && v.Kind != JsonKind.Null)
            {
                if (v.Kind != JsonKind.Bool) throw BridgeException.InvalidField("sound", "sound must be true or false.");
                s.Sound = v.BoolValue;
            }

            if (body.TryGet("popup", out v) && v.Kind != JsonKind.Null)
            {
                if (v.Kind != JsonKind.Bool) throw BridgeException.InvalidField("popup", "popup must be true or false.");
                s.Popup = v.BoolValue;
            }

            if (body.TryGet("expiresAt", out v) && v.Kind != JsonKind.Null)
            {
                if (v.Kind != JsonKind.String) throw BridgeException.InvalidField("expiresAt", "expiresAt must be a time string.");
                s.ExpiresAt = WireTime.Parse(v.StringValue, "expiresAt");
            }
            return s;
        }

        private static string RequiredString(JsonValue o, string key)
        {
            JsonValue v;
            if (!o.TryGet(key, out v) || v.Kind != JsonKind.String || v.StringValue.Length == 0)
                throw BridgeException.InvalidField(key, "'" + key + "' is required and must be a non-empty string.");
            return v.StringValue;
        }

        private static T Guard<T>(Func<T> f)
        {
            try { return f(); }
            catch (JsonFieldException ex) { throw BridgeException.InvalidField(ex.Field, ex.Message); }
        }
    }
}
