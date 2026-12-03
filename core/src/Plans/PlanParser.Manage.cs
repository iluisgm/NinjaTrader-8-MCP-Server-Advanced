using System.Collections.Generic;
using System.Linq;
using AgentBridge.Core.Json;
using AgentBridge.Core.Plans.Manage;

namespace AgentBridge.Core.Plans
{
    public static partial class PlanParser
    {
        public const int MaxManageRules = 6;

        /// <summary>
        /// PLANS.md §9.1–§9.2 (T-085, S15–S16): a management draft. Same strictness and issue format as <see cref="Parse"/>.
        /// Reached through <see cref="Parse"/> when <c>intent</c> is "manage" (T-086). The D-047 pieces stay refused, as in
        /// every plan, until the owner opens them.
        /// </summary>
        public static ManageParseResult ParseManage(JsonValue body)
        {
            var r = new ManageParseResult();
            var cx = new Cx(r.Issues);
            if (body == null || body.Kind != JsonKind.Object) { cx.Add(Issue.WrongType, "", "The plan must be a JSON object."); return r; }
            cx.Unknown(body, "", "name", "notes", "intent", "parentPlanId", "position", "hostChartId", "expectedPosition", "rules",
                "basis", "protectiveStop", "minStopDistance", "expiresAt", "maxQty", "maxRiskUsd");
            var d = new ManageDraft
            {
                Name = cx.Str(body, "name", "", true, MaxName),
                Notes = cx.Str(body, "notes", "", false, MaxNotes),
                HostChartId = cx.Str(body, "hostChartId", "", true, 20, ChartIdRx, "a chartId from list_charts, like c1"),
            };
            cx.Enum(body, "intent", "", true, "manage");

            // S15: parentPlanId (a filled plan) or position (account + instrument). Both may be given (the stored form of a
            // parentPlanId plan carries the parent's account and instrument); S13 then checks that they match the parent.
            bool hasParent = body.Has("parentPlanId") && body.Get("parentPlanId").Kind != JsonKind.Null;
            bool hasPosition = body.Has("position") && body.Get("position").Kind != JsonKind.Null;
            if (!hasParent && !hasPosition) cx.Add(Issue.IntentFields, "", "A management plan needs parentPlanId (a filled plan) or position (account + instrument).");
            if (hasParent) d.ParentPlanId = cx.Str(body, "parentPlanId", "", true, 20, PlanIdRx, "a planId like p_0004");
            JsonValue v;
            if (hasPosition && cx.Obj(body, "position", "", true, out v))
            {
                cx.Unknown(v, "position", "account", "instrument");
                d.Account = cx.Str(v, "account", "position", true, 200);
                d.Instrument = cx.Str(v, "instrument", "position", true, 200);
            }

            if (cx.Obj(body, "expectedPosition", "", true, out v))
            {
                cx.Unknown(v, "expectedPosition", "side", "qty");
                d.Side = cx.Enum(v, "side", "expectedPosition", true, "long", "short");
                d.ExpectedQty = cx.Int(v, "qty", "expectedPosition", true, 1, int.MaxValue) ?? 0;
            }

            JsonValue rules;
            if (!body.TryGet("rules", out rules) || rules.Kind == JsonKind.Null) cx.Add(Issue.MissingField, "rules", "A management plan needs rules (1 to " + MaxManageRules + ").");
            else if (rules.Kind != JsonKind.Array) cx.Add(Issue.WrongType, "rules", "rules must be an array.");
            else
            {
                if (rules.Count < 1 || rules.Count > MaxManageRules) cx.Add(Issue.BadValue, "rules", "rules takes 1 to " + MaxManageRules + " rules.");
                for (int i = 0; i < rules.Count; i++)
                {
                    var rule = ParseManageRule(cx, rules.Items[i], "rules[" + i + "]");
                    if (rule != null) d.Rules.Add(rule);
                }
            }

            if (cx.Obj(body, "basis", "", false, out v))
            {
                cx.Unknown(v, "basis", "entryPrice", "stopPrice");
                d.BasisEntry = cx.PosNum(v, "entryPrice", "basis", true);
                d.BasisStop = cx.PosNum(v, "stopPrice", "basis", true);
                if (d.BasisEntry.HasValue && d.BasisStop.HasValue && d.BasisEntry.Value == d.BasisStop.Value)
                    cx.Add(Issue.BadValue, "basis", "basis.entryPrice and basis.stopPrice must differ: the distance between them is 1R.");
            }
            if (cx.Obj(body, "protectiveStop", "", false, out v)) d.ProtectiveStop = ParseStop(cx, v, "protectiveStop");
            if (cx.Obj(body, "minStopDistance", "", false, out v))
            {
                cx.Unknown(v, "minStopDistance", "points", "ticks");
                bool pts = v.Has("points"), tks = v.Has("ticks");
                if (pts == tks) cx.Add(Issue.BadValue, "minStopDistance", "minStopDistance needs exactly one of points or ticks.");
                else if (pts) d.MinDistancePoints = cx.PosNum(v, "points", "minStopDistance", true);
                else d.MinDistanceTicks = cx.Int(v, "ticks", "minStopDistance", true, 1, 10000);
            }
            d.ExpiresAt = cx.Time(body, "expiresAt", "");
            d.MaxQty = cx.Int(body, "maxQty", "", false, 1, int.MaxValue);
            d.MaxRiskUsd = cx.PosNum(body, "maxRiskUsd", "", false);
            if (d.Rules.Any(x => x.Kind == ManageRuleKind.ScaleIn))
            {
                if (!d.MaxQty.HasValue) cx.Add(Issue.MissingField, "maxQty", "A scale_in rule needs maxQty: the most contracts the position may reach (D-056).");
                // maxRiskUsd is optional (Luis, 2026-10-18): without it an add is not risk-capped; with it, it caps one add (D-056).
            }
            if (d.MaxQty.HasValue && d.ExpectedQty > d.MaxQty.Value) cx.Add(Issue.BadValue, "maxQty", "maxQty is below the expected position.");

            // S16: cross-field rules. With a scale_in the position can grow after Arm, so the scale-out size is judged at the
            // bar instead (the engine skips a scale-out that would not leave part of the position).
            if (d.ExpectedQty > 0 && !d.Rules.Any(x => x.Kind == ManageRuleKind.ScaleIn))
                for (int i = 0; i < d.Rules.Count; i++)
                {
                    var rule = d.Rules[i];
                    if (rule.Kind != ManageRuleKind.ScaleOut) continue;
                    if (rule.Qty.HasValue && rule.Qty.Value >= d.ExpectedQty)
                        cx.Add(Issue.BadValue, "rules[" + i + "].scale_out.qty", "A scale-out must leave part of the position (use exit_all to close it all).");
                    if (rule.Fraction.HasValue && d.ExpectedQty < 2)
                        cx.Add(Issue.BadValue, "rules[" + i + "].scale_out.fraction", "A 1-contract position cannot be scaled out by a fraction.");
                }
            if (d.Rules.Count(x => x.Kind == ManageRuleKind.ExitAll) > 1) cx.Add(Issue.BadValue, "rules", "At most one exit_all rule.");

            if (!r.Issues.Any(i => i.Severity == Issue.Error)) r.Draft = d;
            return r;
        }

        private static readonly string[] ManageRuleForms = { "move_stop", "breakeven", "trail_stop", "scale_out", "exit_all", "scale_in" };

        /// <summary>
        /// D-056: an entry plan's <c>manage</c> block: { rules: [1–6 rules, scale_in allowed], minStopDistance? }. The
        /// position's qty is only known at the fill, so the scale-out qty check waits for the bar (the engine skips a
        /// scale-out that would not leave part of the position).
        /// </summary>
        private static TradeManage ParseTrade(Cx cx, JsonValue v, string path)
        {
            var t = new TradeManage();
            cx.Unknown(v, path, "rules", "minStopDistance");
            JsonValue rules;
            var rp = Cx.P(path, "rules");
            if (!v.TryGet("rules", out rules) || rules.Kind == JsonKind.Null) cx.Add(Issue.MissingField, rp, "manage needs rules (1 to " + MaxManageRules + ").");
            else if (rules.Kind != JsonKind.Array) cx.Add(Issue.WrongType, rp, "rules must be an array.");
            else
            {
                if (rules.Count < 1 || rules.Count > MaxManageRules) cx.Add(Issue.BadValue, rp, "rules takes 1 to " + MaxManageRules + " rules.");
                for (int i = 0; i < rules.Count; i++)
                {
                    var rule = ParseManageRule(cx, rules.Items[i], rp + "[" + i + "]");
                    if (rule != null) t.Rules.Add(rule);
                }
                if (t.Rules.Count(x => x.Kind == ManageRuleKind.ExitAll) > 1) cx.Add(Issue.BadValue, rp, "At most one exit_all rule.");
            }
            JsonValue m;
            if (cx.Obj(v, "minStopDistance", path, false, out m))
            {
                var mp = Cx.P(path, "minStopDistance");
                cx.Unknown(m, mp, "points", "ticks");
                bool pts = m.Has("points"), tks = m.Has("ticks");
                if (pts == tks) cx.Add(Issue.BadValue, mp, "minStopDistance needs exactly one of points or ticks.");
                else if (pts) t.MinDistancePoints = cx.PosNum(m, "points", mp, true);
                else t.MinDistanceTicks = cx.Int(m, "ticks", mp, true, 1, 10000);
            }
            return t;
        }

        private static ManageRule ParseManageRule(Cx cx, JsonValue v, string path)
        {
            if (v.Kind != JsonKind.Object) { cx.Add(Issue.WrongType, path, "A rule must be an object."); return null; }
            var form = ManageRuleForms.Where(v.Has).ToList();
            if (form.Count != 1) { cx.Add(Issue.BadValue, path, "A rule needs exactly one of " + string.Join(", ", ManageRuleForms) + "."); return null; }
            cx.Unknown(v, path, form[0], "after");
            var rule = new ManageRule();
            JsonValue after;
            if (v.TryGet("after", out after) && after.Kind != JsonKind.Null)
            {
                int leaves = 0;
                bool was = cx.InManageAfter;
                cx.InManageAfter = true;
                rule.After = ParseCondition(cx, after, Cx.P(path, "after"), 1, ref leaves);
                cx.InManageAfter = was;
                if (leaves > MaxLeaves) cx.Add(Issue.ConditionTooLarge, Cx.P(path, "after"), "A condition has at most " + MaxLeaves + " leaves.");
            }
            JsonValue b;
            var bp = Cx.P(path, form[0]);
            if (!cx.Obj(v, form[0], path, true, out b)) return null;
            switch (form[0])
            {
                case "move_stop":
                    rule.Kind = ManageRuleKind.MoveStop;
                    cx.Unknown(b, bp, "to");
                    JsonValue to;
                    if (!b.TryGet("to", out to) || to.Kind == JsonKind.Null) cx.Add(Issue.MissingField, Cx.P(bp, "to"), "move_stop needs to.");
                    else rule.To = ParsePrice(cx, to, Cx.P(bp, "to"));
                    break;
                case "breakeven":
                    rule.Kind = ManageRuleKind.Breakeven;
                    cx.Unknown(b, bp, "offsetTicks");
                    rule.OffsetTicks = cx.Int(b, "offsetTicks", bp, false, 0, 100) ?? 0;
                    break;
                case "trail_stop":
                    rule.Kind = ManageRuleKind.TrailStop;
                    cx.Unknown(b, bp, "bar", "extreme", "offsetTicks", "every");
                    JsonValue bar;
                    if (!b.TryGet("bar", out bar) || bar.Kind == JsonKind.Null) cx.Add(Issue.MissingField, Cx.P(bp, "bar"), "trail_stop needs bar.");
                    else rule.Bar = ParseBar(cx, bar, Cx.P(bp, "bar"));
                    rule.Extreme = cx.Enum(b, "extreme", bp, false, "auto", "high", "low") ?? "auto";
                    rule.OffsetTicks = cx.Int(b, "offsetTicks", bp, false, 0, 100) ?? 1;
                    rule.Every = cx.Int(b, "every", bp, false, 1, 50) ?? 1;
                    break;
                case "scale_out":
                    rule.Kind = ManageRuleKind.ScaleOut;
                    cx.Unknown(b, bp, "qty", "fraction", "at");
                    bool hasQty = b.Has("qty"), hasFraction = b.Has("fraction");
                    if (hasQty == hasFraction) cx.Add(Issue.BadValue, bp, "scale_out needs exactly one of qty or fraction.");
                    else if (hasQty) rule.Qty = cx.Int(b, "qty", bp, true, 1, int.MaxValue);
                    else
                    {
                        var f = b.Get("fraction");
                        if (f.Kind != JsonKind.Number || !(f.NumberValue > 0) || !(f.NumberValue < 1))
                            cx.Add(Issue.BadValue, Cx.P(bp, "fraction"), "fraction must be above 0 and below 1, e.g. 0.5 for half.");
                        else rule.Fraction = f.NumberValue;
                    }
                    JsonValue at;
                    if (b.TryGet("at", out at) && at.Kind != JsonKind.Null) rule.At = ParsePrice(cx, at, Cx.P(bp, "at"));
                    break;
                case "scale_in":
                    // D-056: add qty at market (once); the one stop then grows by what filled, at its price.
                    rule.Kind = ManageRuleKind.ScaleIn;
                    cx.Unknown(b, bp, "qty");
                    rule.Qty = cx.Int(b, "qty", bp, true, 1, int.MaxValue);
                    break;
                default:
                    rule.Kind = ManageRuleKind.ExitAll;
                    cx.Unknown(b, bp);
                    break;
            }
            return rule;
        }
    }
}
