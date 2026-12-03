using System;
using System.Collections.Generic;
using AgentBridge.Core.Config;
using AgentBridge.Core.Json;

namespace AgentBridge.Core.Plans
{
    /// <summary>
    /// What the static checks that need platform state read (PLANS.md §5.1: S2–S5, S8, S11, S13). The AddOn implements
    /// it over NinjaTrader (T-076); tests use a stub. Read only.
    /// </summary>
    public interface IPlanWorld
    {
        /// <summary>S2: an instrument with this FullName exists.</summary>
        bool InstrumentExists(string fullName);
        /// <summary>S3: "sim" or "live" (information only: no check depends on it, D-063), or null when there is no such account.</summary>
        string AccountKind(string account);
        /// <summary>S4: null when the chart exists, its helper is ready and it shows <paramref name="instrument"/>; else why not.</summary>
        string HostChartProblem(string chartId, string instrument);
        /// <summary>S8: a drawing (agent or hand) with this tag exists.</summary>
        bool DrawingExists(string tag);
    }

    /// <summary>
    /// S2–S5, S8, S11, S13 (PLANS.md §5.1; S10, the live gate, is gone: one behavior on every account, D-063). <see cref="StaticChecks"/> runs the checks that need no state; the two
    /// together are what a saved draft reports and what Arm re-runs (A1).
    /// </summary>
    public static class LiveChecks
    {
        public const string InstrumentUnknown = "INSTRUMENT_UNKNOWN";   // S2
        public const string AccountUnknown = "ACCOUNT_UNKNOWN";         // S3
        public const string HostChart = "HOST_CHART";                   // S4
        public const string AdapterItemCode = "ADAPTER_ITEM";           // S5
        public const string DrawingUnknown = "DRAWING_UNKNOWN";         // S8
        public const string QtyAboveCeiling = "QTY_ABOVE_CEILING";      // S11 (warning)
        public const string ParentPlan = "PARENT_PLAN";                 // S13

        public static List<Issue> Run(PlanDraft d, IPlanWorld world, BridgeConfig config, AdapterRegistry adapters, Func<string, Plan> findPlan)
        {
            if (d == null) throw new ArgumentNullException("d");
            if (world == null) throw new ArgumentNullException("world");
            config = config ?? BridgeConfig.Defaults();
            var issues = new List<Issue>();

            if (!world.InstrumentExists(d.Instrument)) issues.Add(Issue.Err(InstrumentUnknown, "instrument", "No instrument named '" + d.Instrument + "'."));

            var kind = world.AccountKind(d.Account);
            if (kind == null) issues.Add(Issue.Err(AccountUnknown, "account", "No account named '" + d.Account + "'."));

            var chart = world.HostChartProblem(d.HostChartId, d.Instrument);
            if (chart != null) issues.Add(Issue.Err(HostChart, "hostChartId", chart));

            Action<string, AdapterItemKind, JsonValue, string> adapter = (reference, k, parameters, path) =>
            {
                string error = "No adapters are loaded.";
                if (adapters != null)
                {
                    AdapterItem item;
                    var a = adapters.Resolve(reference, k, out item, out error);
                    if (a != null && AdapterRegistry.BuildArgs(item, parameters, out error) != null) return;
                }
                issues.Add(Issue.Err(AdapterItemCode, path, error));
            };
            Action<string, string> drawing = (tag, path) =>
            {
                if (!world.DrawingExists(tag)) issues.Add(Issue.Err(DrawingUnknown, path, "No drawing with tag '" + tag + "'. Call list_drawings."));
            };
            WalkCondition(d.Trigger, "trigger.condition", adapter, drawing);
            if (d.Trade != null)
            {
                // D-056: the trade's own rules, checked like a management plan's.
                for (int i = 0; i < d.Trade.Rules.Count; i++)
                {
                    var rule = d.Trade.Rules[i];
                    string rp = "manage.rules[" + i + "]";
                    WalkCondition(rule.After, rp + ".after", adapter, drawing);
                    WalkPrice(rule.To, rp + ".move_stop.to", adapter, drawing);
                    WalkPrice(rule.At, rp + ".scale_out.at", adapter, drawing);
                    if (rule.Bar != null && rule.Bar.Kind == BarKind.Adapter)
                        adapter(rule.Bar.AdapterRef, AdapterItemKind.BarSelector, rule.Bar.Params, rp + ".trail_stop.bar.adapter");
                }
            }
            if (d.IsManage)
            {
                // T-086: every level and adapter in the rules, and the protective stop.
                var m = d.Manage;
                for (int i = 0; i < m.Rules.Count; i++)
                {
                    var rule = m.Rules[i];
                    string rp = "rules[" + i + "]";
                    WalkCondition(rule.After, rp + ".after", adapter, drawing);
                    WalkPrice(rule.To, rp + ".move_stop.to", adapter, drawing);
                    WalkPrice(rule.At, rp + ".scale_out.at", adapter, drawing);
                    if (rule.Bar != null && rule.Bar.Kind == BarKind.Adapter)
                        adapter(rule.Bar.AdapterRef, AdapterItemKind.BarSelector, rule.Bar.Params, rp + ".trail_stop.bar.adapter");
                }
                if (m.ProtectiveStop != null)
                {
                    if (m.ProtectiveStop.PriceExpr != null) WalkPrice(m.ProtectiveStop.PriceExpr, "protectiveStop.price", adapter, drawing);
                    if (m.ProtectiveStop.Bar != null && m.ProtectiveStop.Bar.Kind == BarKind.Adapter)
                        adapter(m.ProtectiveStop.Bar.AdapterRef, AdapterItemKind.BarSelector, m.ProtectiveStop.Bar.Params, "protectiveStop.bar.adapter");
                }
                if (m.ParentPlanId != null)
                {
                    var parent = findPlan != null ? findPlan(m.ParentPlanId) : null;
                    if (parent == null) issues.Add(Issue.Err(ParentPlan, "parentPlanId", "No plan '" + m.ParentPlanId + "'."));
                    else if (parent.State != PlanState.Filled)
                        issues.Add(Issue.Err(ParentPlan, "parentPlanId", m.ParentPlanId + " is " + parent.State + "; a management plan needs a filled parent."));
                    else if (parent.Draft.Account != d.Account || parent.Draft.Instrument != d.Instrument)
                        issues.Add(Issue.Err(ParentPlan, "position", "position does not match " + m.ParentPlanId + "'s account and instrument."));
                }
                return issues;
            }
            if (d.Stop != null)
            {
                if (d.Stop.PriceExpr != null) WalkPrice(d.Stop.PriceExpr, "stop.price", adapter, drawing);
                if (d.Stop.Bar != null && d.Stop.Bar.Kind == BarKind.Adapter)
                    adapter(d.Stop.Bar.AdapterRef, AdapterItemKind.BarSelector, d.Stop.Bar.Params, "stop.bar.adapter");
            }
            if (d.Sizing != null && d.Sizing.Sizer != null) adapter(d.Sizing.Sizer, AdapterItemKind.Sizer, null, "sizing.sizer");

            if (d.MaxQty > config.MaxQtyCeiling)
                issues.Add(new Issue(Issue.Warning, QtyAboveCeiling, "maxQty",
                    "maxQty " + d.MaxQty + " is above the ceiling of " + config.MaxQtyCeiling + ": at most " + config.MaxQtyCeiling + " will be used."));

            if (d.Intent == PlanDraft.IntentScaleOut && d.ParentPlanId != null)
            {
                var parent = findPlan != null ? findPlan(d.ParentPlanId) : null;
                if (parent == null) issues.Add(Issue.Err(ParentPlan, "parentPlanId", "No plan '" + d.ParentPlanId + "'."));
                else if (parent.State != PlanState.Filled)
                    issues.Add(Issue.Err(ParentPlan, "parentPlanId", d.ParentPlanId + " is " + parent.State + "; a scale-out needs a filled parent."));
                else if (parent.Draft.Account != d.Account || parent.Draft.Instrument != d.Instrument)
                    issues.Add(Issue.Err(ParentPlan, "parentPlanId", d.ParentPlanId + " is on another account or instrument."));
            }
            return issues;
        }

        /// <summary>
        /// T-086: a management draft that names only parentPlanId takes the parent's account and instrument (in the draft
        /// and its management part), so the checks and the stored form know them. No parent → left as is (S13 reports it).
        /// </summary>
        public static void ResolveParent(PlanDraft d, Func<string, Plan> findPlan)
        {
            if (d == null || !d.IsManage || d.Account != null || d.Manage.ParentPlanId == null || findPlan == null) return;
            var parent = findPlan(d.Manage.ParentPlanId);
            if (parent == null) return;
            d.Account = d.Manage.Account = parent.Draft.Account;
            d.Instrument = d.Manage.Instrument = parent.Draft.Instrument;
        }

        private static void WalkCondition(Condition c, string path, Action<string, AdapterItemKind, JsonValue, string> adapter, Action<string, string> drawing)
        {
            if (c == null) return;
            switch (c.Kind)
            {
                case ConditionKind.All:
                case ConditionKind.Any:
                    var key = c.Kind == ConditionKind.All ? "all" : "any";
                    for (int i = 0; i < c.Children.Count; i++) WalkCondition(c.Children[i], path + "." + key + "[" + i + "]", adapter, drawing);
                    break;
                case ConditionKind.Not:
                    WalkCondition(c.Child, path + ".not", adapter, drawing);
                    break;
                case ConditionKind.Close:
                case ConditionKind.Touch:
                case ConditionKind.Reject:
                    WalkPrice(c.Level, path + ".level", adapter, drawing);
                    break;
                case ConditionKind.Line:
                    WalkPrice(c.Level, path + ".line", adapter, drawing);
                    WalkPrice(c.Other, path + "." + c.Direction, adapter, drawing);
                    break;
                case ConditionKind.BarsSinceEntry:
                case ConditionKind.Now:
                    break;
                case ConditionKind.Adapter:
                    adapter(c.AdapterRef, AdapterItemKind.Condition, c.Params, path + ".adapter");
                    break;
                case ConditionKind.Sequence:
                    for (int i = 0; i < c.Children.Count; i++) WalkCondition(c.Children[i], path + ".sequence[" + i + "]", adapter, drawing);
                    break;
                case ConditionKind.Time:
                    break;
                default:
                    throw new InvalidOperationException("Unknown condition kind " + c.Kind);
            }
        }

        private static void WalkPrice(PriceExpr p, string path, Action<string, AdapterItemKind, JsonValue, string> adapter, Action<string, string> drawing)
        {
            if (p == null) return;
            if (p.Kind == PriceKind.Drawing) drawing(p.Tag, path + ".drawing");
            else if (p.Kind == PriceKind.Adapter) adapter(p.AdapterRef, AdapterItemKind.Price, p.Params, path + ".adapter");
        }
    }
}
