using System;
using System.Collections.Generic;
using System.Linq;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using AgentBridge.Core.Plans;
using AgentBridge.Core.Wire;

namespace AgentBridge.Core.Alerts
{
    /// <summary>
    /// D-047 (T-130): a validated POST /v1/alerts/conditions body. Strict. <c>when</c> is a plan condition plus the D-047
    /// pieces (reject, sequence, indicator and stepBar levels), evaluated at every closed bar of <c>chartId</c>'s series.
    /// It only notifies: never an order (D-001).
    /// </summary>
    public sealed class ConditionAlertSpec
    {
        public string Instrument;
        public string ChartId;
        public Condition When;
        public string Message;
        public bool Sound = true;
        public bool Popup;
        public DateTimeOffset? ExpiresAt;
        /// <summary>Set by the AddOn at create: the chart's instrument (must be the alert's) and period.</summary>
        public string ChartInstrument;
        public Period ChartPeriod;

        public static ConditionAlertSpec Parse(JsonValue body)
        {
            if (body == null || body.Kind != JsonKind.Object) throw BridgeException.InvalidField("body", "The body must be a JSON object.");
            foreach (var kv in body.Properties)
                if (Array.IndexOf(new[] { "instrument", "chartId", "when", "message", "sound", "popup", "expiresAt" }, kv.Key) < 0)
                    throw BridgeException.InvalidField(kv.Key, "Unknown field '" + kv.Key + "'.");
            var s = new ConditionAlertSpec
            {
                Instrument = Str(body, "instrument"),
                ChartId = Str(body, "chartId"),
            };
            if (s.ChartId.Length > 20 || s.ChartId[0] != 'c' || !s.ChartId.Skip(1).Any() || !s.ChartId.Skip(1).All(char.IsDigit))
                throw BridgeException.InvalidField("chartId", "chartId must look like c1, c2, … (list_charts).");

            JsonValue v;
            if (!body.TryGet("when", out v) || v.Kind == JsonKind.Null) throw BridgeException.InvalidField("when", "'when' is required: the condition to watch.");
            var issues = new List<Issue>();
            s.When = PlanParser.ParseAlertCondition(v, "when", issues);
            var first = issues.FirstOrDefault(i => i.Severity == Issue.Error);
            if (first != null) throw BridgeException.InvalidField(first.Path.Length == 0 ? "when" : first.Path, first.Message);

            if (body.TryGet("message", out v) && v.Kind != JsonKind.Null)
            {
                if (v.Kind != JsonKind.String) throw BridgeException.InvalidField("message", "message must be a string.");
                if (v.StringValue.Length > AlertSpec.MaxMessage) throw BridgeException.InvalidField("message", "message must be at most " + AlertSpec.MaxMessage + " characters.");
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

        private static string Str(JsonValue o, string key)
        {
            JsonValue v;
            if (!o.TryGet(key, out v) || v.Kind != JsonKind.String || v.StringValue.Length == 0)
                throw BridgeException.InvalidField(key, "'" + key + "' is required and must be a non-empty string.");
            return v.StringValue;
        }
    }

    /// <summary>D-047: one evaluation of a condition alert's <c>when</c> on a closed bar (from the AddOn's evaluator).</summary>
    public struct ConditionOutcome
    {
        public bool Ok;
        public bool Value;
        /// <summary>When not Ok: LEVEL_MISSING, ADAPTER_ERROR, HELPER_MISSING, … (the alert then does not watch).</summary>
        public string Code;
        public string Detail;
        public string Note;

        public static ConditionOutcome Of(bool value, string note = null) { return new ConditionOutcome { Ok = true, Value = value, Note = note }; }
        public static ConditionOutcome Error(string code, string detail) { return new ConditionOutcome { Ok = false, Code = code, Detail = detail }; }
    }
}
