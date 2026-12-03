using System;
using System.Collections.Generic;
using System.Linq;
using AgentBridge.Core.Alerts;
using AgentBridge.Core.Json;
using AgentBridge.Core.Plans;
using AgentBridge.Core.Wire;

namespace AgentBridge.Core.Drawings
{
    /// <summary>
    /// Which plans and alerts use an agent drawing as a level, and whether that level is hidden where they read it (D-070,
    /// item 5). Hiding a drawing removes its picture, never the record the plan or alert reads, so a hidden level still
    /// drives them; this class is how the bridge says so on every read instead of leaving it invisible. Pure: it reads the
    /// wire JSON of a plan or alert (the same shape the agent sees) and the display of the drawings.
    /// </summary>
    public static class DrawingUsage
    {
        /// <summary>One use of a drawing: its tag and where in the plan or alert JSON it sits (<c>trigger.condition.level.drawing</c>).</summary>
        public sealed class Ref
        {
            public string Tag;
            public string Path;
        }

        /// <summary>
        /// Parts of a plan or alert that are bridge output, not the agent's levels. They are never walked, so a drawing tag
        /// that appears in a last check or a result is not mistaken for a level.
        /// </summary>
        private static readonly HashSet<string> Skip = new HashSet<string>(StringComparer.Ordinal)
        {
            "lastCheck", "result", "hostChart", "timing", "actions", "history", "chart", "checks", "issues",
        };

        /// <summary>Every drawing level in a plan's or alert's wire JSON: an object with a string "drawing" and an "edge" or "fibLevel".</summary>
        public static List<Ref> RefsIn(JsonValue json)
        {
            var refs = new List<Ref>();
            Walk(json, "", refs);
            return refs;
        }

        private static void Walk(JsonValue v, string path, List<Ref> refs)
        {
            if (v == null) return;
            if (v.Kind == JsonKind.Array)
            {
                for (int i = 0; i < v.Items.Count; i++) Walk(v.Items[i], path + "[" + i + "]", refs);
                return;
            }
            if (v.Kind != JsonKind.Object) return;
            JsonValue d;
            if (v.TryGet("drawing", out d) && d.Kind == JsonKind.String && d.StringValue.Length > 0 && (v.Has("edge") || v.Has("fibLevel")))
                refs.Add(new Ref { Tag = d.StringValue, Path = (path.Length == 0 ? "" : path + ".") + "drawing" });
            foreach (var kv in v.Properties)
            {
                if (Skip.Contains(kv.Key)) continue;
                Walk(kv.Value, path.Length == 0 ? kv.Key : path + "." + kv.Key, refs);
            }
        }

        /// <summary>The chart a plan reads its levels from (its recorded host chart), or null for a plan drafted before that was recorded.</summary>
        public static ChartKey ReadsFrom(Plan p)
        {
            return p != null && p.HostChart != null ? new ChartKey(p.HostChart.Instrument, p.HostChart.Period.ToText()) : null;
        }

        /// <summary>The chart an alert reads its levels from: the period it was created on, on its instrument.</summary>
        public static ChartKey ReadsFrom(Alert a)
        {
            if (a == null) return null;
            if (a.LevelFrom != null && a.LevelFrom.ChartPeriod != null && !string.IsNullOrEmpty(a.LevelFrom.ChartInstrument))
                return new ChartKey(a.LevelFrom.ChartInstrument, a.LevelFrom.ChartPeriod.ToText());
            return a.Period != null && !string.IsNullOrEmpty(a.Instrument) ? new ChartKey(a.Instrument, a.Period.ToText()) : null;
        }

        /// <summary>
        /// The uses whose drawing is an agent drawing hidden on <paramref name="chart"/> (null chart: the drawing's own value).
        /// A tag that is not an agent drawing (a hand drawing, an unknown tag) is never reported.
        /// </summary>
        public static List<Ref> HiddenOn(IEnumerable<Ref> refs, ChartKey chart, Func<string, Drawing> find)
        {
            var hidden = new List<Ref>();
            foreach (var r in refs ?? Enumerable.Empty<Ref>())
            {
                var d = find != null ? find(r.Tag) : null;
                if (d != null && !d.Display.Effective(chart).Visible) hidden.Add(r);
            }
            return hidden;
        }

        /// <summary>
        /// Adds <c>levelHidden: true</c> and <c>hiddenLevels: [{ drawing, path }]</c> to a plan or alert JSON, only when a level
        /// is hidden (a read with nothing hidden keeps the shape it had). Returns the same object.
        /// </summary>
        public static JsonValue Annotate(JsonValue json, IList<Ref> hidden)
        {
            if (json == null || json.Kind != JsonKind.Object || hidden == null || hidden.Count == 0) return json;
            json.Add("levelHidden", J.B(true));
            json.Add("hiddenLevels", J.Arr(hidden.Select(h => J.Obj().Add("drawing", J.S(h.Tag)).Add("path", J.S(h.Path)))));
            return json;
        }

        public static JsonValue AnnotatePlan(JsonValue planJson, Plan p, Func<string, Drawing> find)
        {
            return Annotate(planJson, HiddenOn(RefsIn(planJson), ReadsFrom(p), find));
        }

        public static JsonValue AnnotateAlert(JsonValue alertJson, Alert a, Func<string, Drawing> find)
        {
            return Annotate(alertJson, HiddenOn(RefsIn(alertJson), ReadsFrom(a), find));
        }

        /// <summary>
        /// For <c>set_drawing_display</c>: the open plans that use any of <paramref name="tags"/>, each with the tags it uses and
        /// whether one of them is hidden on its chart after the change. <paramref name="find"/> gives the drawings in their
        /// state after the change (for a dry run: the would-be state). Ended plans are left out.
        /// </summary>
        public static JsonValue AffectedPlans(IEnumerable<Plan> plans, ISet<string> tags, Func<string, Drawing> find, TimeZoneInfo tz)
        {
            var items = new List<JsonValue>();
            foreach (var p in (plans ?? Enumerable.Empty<Plan>()).Where(x => x != null && PlanState.IsOpen(x.State)).OrderBy(x => x.PlanId, StringComparer.Ordinal))
            {
                var json = p.ToJson(tz);
                var used = RefsIn(json).Where(r => tags.Contains(r.Tag)).ToList();
                if (used.Count == 0) continue;
                var hidden = HiddenOn(used, ReadsFrom(p), find);
                items.Add(J.Obj().Add("planId", J.S(p.PlanId)).Add("state", J.S(p.State))
                    .Add("drawings", J.Strs(used.Select(u => u.Tag).Distinct(StringComparer.Ordinal)))
                    .Add("levelHidden", J.B(hidden.Count > 0)));
            }
            return J.Arr(items);
        }

        /// <summary>As <see cref="AffectedPlans"/>, for the active alerts.</summary>
        public static JsonValue AffectedAlerts(IEnumerable<Alert> alerts, ISet<string> tags, Func<string, Drawing> find, TimeZoneInfo tz)
        {
            var items = new List<JsonValue>();
            foreach (var a in (alerts ?? Enumerable.Empty<Alert>()).Where(x => x != null && x.IsActive).OrderBy(x => x.AlertId, StringComparer.Ordinal))
            {
                var json = a.ToJson(tz);
                var used = RefsIn(json).Where(r => tags.Contains(r.Tag)).ToList();
                if (used.Count == 0) continue;
                var hidden = HiddenOn(used, ReadsFrom(a), find);
                items.Add(J.Obj().Add("alertId", J.S(a.AlertId)).Add("state", J.S(a.State))
                    .Add("drawings", J.Strs(used.Select(u => u.Tag).Distinct(StringComparer.Ordinal)))
                    .Add("levelHidden", J.B(hidden.Count > 0)));
            }
            return J.Arr(items);
        }
    }
}
