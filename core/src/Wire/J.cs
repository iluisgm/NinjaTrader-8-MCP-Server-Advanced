using System.Collections.Generic;
using System.Linq;
using AgentBridge.Core.Json;

namespace AgentBridge.Core.Wire
{
    /// <summary>Short helpers for building wire JSON.</summary>
    internal static class J
    {
        public static JsonValue S(string s) { return JsonValue.String(s); }
        public static JsonValue N(double d) { return JsonValue.Number(d); }
        public static JsonValue N(double? d) { return d.HasValue ? JsonValue.Number(d.Value) : JsonValue.Null(); }
        public static JsonValue I(long l) { return JsonValue.Number(l); }
        public static JsonValue B(bool b) { return JsonValue.Bool(b); }
        public static JsonValue Obj() { return JsonValue.NewObject(); }
        public static JsonValue Arr(IEnumerable<JsonValue> items)
        {
            var a = JsonValue.NewArray();
            foreach (var i in items ?? Enumerable.Empty<JsonValue>()) a.Add(i);
            return a;
        }
        public static JsonValue Strs(IEnumerable<string> items) { return Arr((items ?? Enumerable.Empty<string>()).Select(S)); }
    }
}
