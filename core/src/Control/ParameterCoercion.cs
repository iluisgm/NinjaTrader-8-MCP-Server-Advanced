using System;
using System.Globalization;
using System.Linq;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using AgentBridge.Core.Wire;

namespace AgentBridge.Core.Control
{
    /// <summary>
    /// Validates and converts an agent's value for an indicator parameter described by <see cref="ParameterInfo"/>
    /// (API.md §5.2 types, §5.6). Returns a CLR value ready to set on the property: long for int (the caller narrows to
    /// the property's own integer type), double, bool, string, or the canonical enum option name. Every refusal is
    /// INVALID_ARGUMENT with details.field = "value" and a reason the agent can repeat to the trader.
    /// </summary>
    public static class ParameterCoercion
    {
        public const int MaxString = 200;

        public static object Coerce(ParameterInfo p, JsonValue v)
        {
            if (p == null) throw new ArgumentNullException("p");
            if (!p.Editable || p.Type == "other")
                throw Bad("'" + p.Name + "' cannot be changed through the bridge (" + (p.Type == "other" ? "its type is not supported" : "it is read-only") + ").");
            if (v == null || v.Kind == JsonKind.Null) throw Bad("'" + p.Name + "' needs a value.");
            switch (p.Type)
            {
                case "int": return IntValue(p, v);
                case "double": return DoubleValue(p, v);
                case "bool":
                    if (v.Kind != JsonKind.Bool) throw Bad("'" + p.Name + "' is true or false.");
                    return v.BoolValue;
                case "string":
                    if (v.Kind != JsonKind.String) throw Bad("'" + p.Name + "' is text.");
                    if (v.StringValue.Length > MaxString) throw Bad("'" + p.Name + "' must be at most " + MaxString + " characters.");
                    return v.StringValue;
                case "enum": return EnumOption(p, v);
                default: throw Bad("'" + p.Name + "' has an unknown type '" + p.Type + "'.");
            }
        }

        private static long IntValue(ParameterInfo p, JsonValue v)
        {
            if (v.Kind != JsonKind.Number || v.NumberValue != Math.Floor(v.NumberValue) || Math.Abs(v.NumberValue) > long.MaxValue / 2.0)
                throw Bad("'" + p.Name + "' is a whole number" + RangeText(p) + ".");
            CheckRange(p, v.NumberValue);
            return (long)v.NumberValue;
        }

        private static double DoubleValue(ParameterInfo p, JsonValue v)
        {
            if (v.Kind != JsonKind.Number || double.IsNaN(v.NumberValue) || double.IsInfinity(v.NumberValue))
                throw Bad("'" + p.Name + "' is a number" + RangeText(p) + ".");
            CheckRange(p, v.NumberValue);
            return v.NumberValue;
        }

        /// <summary>Case-insensitive match to one of the options; returns the option as NinjaTrader spells it.</summary>
        private static string EnumOption(ParameterInfo p, JsonValue v)
        {
            var options = p.Options ?? new string[0];
            if (v.Kind == JsonKind.String)
            {
                var hit = options.FirstOrDefault(o => string.Equals(o, v.StringValue.Trim(), StringComparison.OrdinalIgnoreCase));
                if (hit != null) return hit;
            }
            throw Bad("'" + p.Name + "' must be one of: " + string.Join(", ", options) + ".");
        }

        private static void CheckRange(ParameterInfo p, double x)
        {
            if ((p.Min.HasValue && x < p.Min.Value) || (p.Max.HasValue && x > p.Max.Value))
                throw Bad("'" + p.Name + "' must be" + RangeText(p) + "; " + x.ToString(CultureInfo.InvariantCulture) + " is outside.");
        }

        private static string RangeText(ParameterInfo p)
        {
            var inv = CultureInfo.InvariantCulture;
            if (p.Min.HasValue && p.Max.HasValue) return " from " + p.Min.Value.ToString(inv) + " to " + p.Max.Value.ToString(inv);
            if (p.Min.HasValue) return " of at least " + p.Min.Value.ToString(inv);
            if (p.Max.HasValue) return " of at most " + p.Max.Value.ToString(inv);
            return "";
        }

        private static BridgeException Bad(string message) { return BridgeException.InvalidField("value", message); }
    }
}
