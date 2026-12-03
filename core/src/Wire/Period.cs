using System;
using System.Globalization;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;

namespace AgentBridge.Core.Wire
{
    /// <summary>Bar period (API.md §3): { "type": "Minute", "value": 1 }, text form "1 Minute".</summary>
    public sealed class Period : IEquatable<Period>
    {
        public static readonly string[] Types = { "Tick", "Volume", "Range", "Second", "Minute", "Day", "Week" };

        public string Type { get; private set; }
        public int Value { get; private set; }

        public Period(string type, int value)
        {
            var canon = Canonical(type);
            if (canon == null) throw BridgeException.InvalidField("period.type", "period type must be one of " + string.Join(", ", Types) + ".");
            if (value < 1) throw BridgeException.InvalidField("period.value", "period value must be ≥ 1.");
            Type = canon;
            Value = value;
        }

        /// <summary>Parses "30 Second" (type is case-insensitive). Anything else → INVALID_ARGUMENT listing the accepted form.</summary>
        public static Period Parse(string text)
        {
            var parts = (text ?? "").Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            int v;
            if (parts.Length != 2 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out v) || Canonical(parts[1]) == null)
                throw BridgeException.InvalidField("period", "period must look like '30 Second', '1 Minute' or '5 Minute' (types: " + string.Join(", ", Types) + ").");
            return new Period(parts[1], v);
        }

        public static Period FromJson(JsonValue o)
        {
            o.EnsureOnly("type", "value");
            return new Period(o.GetString("type"), o.GetInt("value"));
        }

        public string ToText() { return Value.ToString(CultureInfo.InvariantCulture) + " " + Type; }

        public JsonValue ToJson()
        {
            return JsonValue.NewObject().Add("type", JsonValue.String(Type)).Add("value", JsonValue.Number((long)Value));
        }

        private static string Canonical(string t)
        {
            if (t == null) return null;
            foreach (var k in Types) if (string.Equals(k, t, StringComparison.OrdinalIgnoreCase)) return k;
            return null;
        }

        public bool Equals(Period other) { return other != null && other.Type == Type && other.Value == Value; }
        public override bool Equals(object obj) { return Equals(obj as Period); }
        public override int GetHashCode() { return (Type.GetHashCode() * 397) ^ Value; }
        public override string ToString() { return ToText(); }
    }
}
