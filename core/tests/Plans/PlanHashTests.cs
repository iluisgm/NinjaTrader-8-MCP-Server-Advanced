using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using AgentBridge.Core.Json;
using AgentBridge.Core.Plans;
using Xunit;

namespace AgentBridge.Core.Tests.Plans
{
    /// <summary>PlanHash (PLANS.md §2.2): stable under key order and number/offset spelling, different for any changed value.</summary>
    public class PlanHashTests
    {
        private static JsonValue Draft(string file)
        {
            return BridgeJson.Parse(File.ReadAllText(Path.Combine(RepoPaths.Vectors("plans"), "valid", file))).Get("draft");
        }

        private static string HashOf(JsonValue raw)
        {
            var r = PlanParser.Parse(raw);
            Assert.True(r.Ok, string.Join("; ", r.Issues));
            return r.Draft.Hash();
        }

        private static JsonValue Reversed(JsonValue v)
        {
            if (v.Kind == JsonKind.Object)
            {
                var o = JsonValue.NewObject();
                foreach (var kv in v.Properties.Reverse()) o.Add(kv.Key, Reversed(kv.Value));
                return o;
            }
            if (v.Kind == JsonKind.Array)
            {
                var a = JsonValue.NewArray();
                foreach (var i in v.Items) a.Add(Reversed(i));
                return a;
            }
            return v;
        }

        [Theory]
        [InlineData("a-uc6-short-trend-break.json")]
        [InlineData("c-uc8-scale-in.json")]
        [InlineData("e-morning-window-price-stop.json")]
        [InlineData("f-overnight-extreme-of-last.json")]
        public void StableUnderKeyReordering(string file)
        {
            var raw = Draft(file);
            Assert.Equal(HashOf(raw), HashOf(Reversed(raw)));
            Assert.Matches(new Regex("^[0-9a-f]{12}$"), HashOf(raw));
        }

        [Fact]
        public void StableUnderNumberAndOffsetSpelling()
        {
            var a = File.ReadAllText(Path.Combine(RepoPaths.Vectors("plans"), "valid", "a-uc6-short-trend-break.json"));
            var h = HashOf(BridgeJson.Parse(a).Get("draft"));
            Assert.Equal(h, HashOf(BridgeJson.Parse(a.Replace("\"riskUsd\": 70", "\"riskUsd\": 70.0")).Get("draft")));
            Assert.Equal(h, HashOf(BridgeJson.Parse(a.Replace("2026-09-26T12:00:00.000-04:00", "2026-09-26T16:00:00Z")).Get("draft")));
            // An omitted params object and an empty one are the same draft.
            Assert.Equal(h, HashOf(BridgeJson.Parse(a.Replace("\"lf.last_bar_inside_trend\",\n          \"params\": {}", "\"lf.last_bar_inside_trend\"")).Get("draft")));
        }

        /// <summary>Every leaf value of the draft, as a path of keys/indexes.</summary>
        private static IEnumerable<List<object>> Leaves(JsonValue v, List<object> path)
        {
            if (v.Kind == JsonKind.Object)
            {
                foreach (var kv in v.Properties)
                    foreach (var p in Leaves(kv.Value, path.Concat(new object[] { kv.Key }).ToList())) yield return p;
            }
            else if (v.Kind == JsonKind.Array)
            {
                for (int i = 0; i < v.Count; i++)
                    foreach (var p in Leaves(v.Items[i], path.Concat(new object[] { i }).ToList())) yield return p;
            }
            else yield return path;
        }

        private static JsonValue Changed(JsonValue v, List<object> path, int at)
        {
            if (at == path.Count)
            {
                switch (v.Kind)
                {
                    case JsonKind.Number: return JsonValue.Number(v.NumberValue + 1);
                    case JsonKind.String: return JsonValue.String(v.StringValue.Length > 0 && char.IsDigit(v.StringValue[v.StringValue.Length - 1]) && v.StringValue.Contains(":")
                        ? v.StringValue : v.StringValue + "x");
                    case JsonKind.Bool: return JsonValue.Bool(!v.BoolValue);
                    default: return v;
                }
            }
            if (v.Kind == JsonKind.Object)
            {
                var o = JsonValue.NewObject();
                foreach (var kv in v.Properties) o.Add(kv.Key, kv.Key == (string)path[at] ? Changed(kv.Value, path, at + 1) : kv.Value);
                return o;
            }
            var a = JsonValue.NewArray();
            for (int i = 0; i < v.Count; i++) a.Add(i == (int)path[at] ? Changed(v.Items[i], path, at + 1) : v.Items[i]);
            return a;
        }

        [Theory]
        [InlineData("a-uc6-short-trend-break.json")]
        [InlineData("d-uc8-scale-out.json")]
        [InlineData("e-morning-window-price-stop.json")]
        [InlineData("f-overnight-extreme-of-last.json")]
        public void AnyChangedValueChangesTheHash(string file)
        {
            var raw = Draft(file);
            var h = HashOf(raw);
            int tried = 0;
            foreach (var leaf in Leaves(raw, new List<object>()))
            {
                var r = PlanParser.Parse(Changed(raw, leaf, 0));
                if (!r.Ok) continue;   // the change broke the schema (e.g. an enum): nothing to hash
                if (PlanHash.Canonical(r.Draft.ToJson()) == PlanHash.Canonical(PlanParser.Parse(raw).Draft.ToJson())) continue;   // a time string left as is
                Assert.NotEqual(h, r.Draft.Hash());
                tried++;
            }
            Assert.True(tried >= 6, "only " + tried + " changes were tried");
        }

        [Fact]
        public void CanonicalFormSortsKeysAndDropsWhitespace()
        {
            Assert.Equal("{\"a\":[1,{\"x\":2.5,\"y\":\"s\"}],\"b\":true}", PlanHash.Canonical(BridgeJson.Parse("{ \"b\": true, \"a\": [ 1.0, { \"y\": \"s\", \"x\": 2.50 } ] }")));
        }
    }
}
