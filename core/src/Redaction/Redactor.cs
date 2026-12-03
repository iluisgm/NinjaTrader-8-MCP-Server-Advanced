using System.Text.RegularExpressions;
using AgentBridge.Core.Json;

namespace AgentBridge.Core.Redaction
{
    /// <summary>
    /// Layer 2 of credential redaction (API.md §7.2, D-007). Replaces the value of any key whose whole name matches
    /// <see cref="KeyPattern"/> with "[REDACTED]", at any depth. A hit means layer 1 (DTO allow-list) leaked.
    /// </summary>
    public static class Redactor
    {
        public const string Placeholder = "[REDACTED]";

        public const string KeyPattern =
            "^(pass(word)?|pwd|secret|token|api[-_]?key|access[-_]?key|user(name)?|login|credential|auth(orization)?)$";

        private static readonly Regex KeyRegex = new Regex(KeyPattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static bool IsSensitiveKey(string key) { return key != null && KeyRegex.IsMatch(key); }

        /// <summary>Returns a scrubbed copy of <paramref name="root"/>; <paramref name="count"/> is the number of values replaced.</summary>
        public static JsonValue Scrub(JsonValue root, out int count)
        {
            int n = 0;
            var result = Copy(root, ref n);
            count = n;
            return result;
        }

        private static JsonValue Copy(JsonValue v, ref int n)
        {
            if (v == null) return JsonValue.Null();
            switch (v.Kind)
            {
                case JsonKind.Array:
                    var arr = JsonValue.NewArray();
                    foreach (var item in v.Items) arr.Add(Copy(item, ref n));
                    return arr;
                case JsonKind.Object:
                    var obj = JsonValue.NewObject();
                    foreach (var p in v.Properties)
                    {
                        if (IsSensitiveKey(p.Key)) { n++; obj.Add(p.Key, JsonValue.String(Placeholder)); }
                        else obj.Add(p.Key, Copy(p.Value, ref n));
                    }
                    return obj;
                default:
                    return v;
            }
        }
    }
}
