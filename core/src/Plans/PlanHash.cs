using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using AgentBridge.Core.Json;

namespace AgentBridge.Core.Plans
{
    /// <summary>
    /// The plan hash (PLANS.md §2.2): the first 12 hex characters of SHA-256 over the canonical JSON of the draft: keys
    /// sorted recursively (ordinal), no whitespace, every number in "R" format (so 70 and 70.0 hash the same).
    /// </summary>
    public static class PlanHash
    {
        public static string Compute(JsonValue draft)
        {
            using (var sha = SHA256.Create())
            {
                var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(Canonical(draft)));
                return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant().Substring(0, 12);
            }
        }

        public static string Canonical(JsonValue v) { return JsonWriter.Serialize(Sorted(v), false); }

        private static JsonValue Sorted(JsonValue v)
        {
            switch (v.Kind)
            {
                case JsonKind.Object:
                    var o = JsonValue.NewObject();
                    foreach (var kv in v.Properties.OrderBy(p => p.Key, StringComparer.Ordinal)) o.Add(kv.Key, Sorted(kv.Value));
                    return o;
                case JsonKind.Array:
                    var a = JsonValue.NewArray();
                    foreach (var i in v.Items) a.Add(Sorted(i));
                    return a;
                case JsonKind.Number: return JsonValue.Number(v.NumberValue);
                default: return v;
            }
        }
    }
}
