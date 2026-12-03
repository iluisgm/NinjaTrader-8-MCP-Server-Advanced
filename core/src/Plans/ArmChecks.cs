using System;
using System.Globalization;
using System.Linq;
using AgentBridge.Core.Config;

namespace AgentBridge.Core.Plans
{
    /// <summary>
    /// What the arm-time checks read from the platform, on top of the S-check world (PLANS.md §5.2 A4–A6), and the host chart
    /// as it is now (A13, T-139: <see cref="IHostChartWorld"/>, so no world can forget it).
    /// </summary>
    public interface IArmWorld : IPlanWorld, IHostChartWorld
    {
        /// <summary>A4: the account's connection is Connected.</summary>
        bool AccountConnected(string account);
        /// <summary>A6: the host chart's helper is ready and the chart receives live data now.</summary>
        bool HostChartLive(string chartId);
    }

    /// <summary>
    /// The platform half of the trader's Arm and Continue clicks (PLANS.md §5.2): the S-checks that need state re-run now
    /// (A1, with <see cref="LiveChecks"/>), then A4 account connected, A6 host chart live (A5, the live gate, is gone: D-063),
    /// then A13 (T-139: the host chart is still the one the plan was written for, <see cref="HostChartCheck"/>).
    /// <see cref="PlanStore.Arm"/> runs A1–A3 and A7 and calls this as its <c>live</c> hook; so do Continue and the trade's
    /// management plan. Returns the first failing code, or null: a code alone, or "CODE: reason" when there is a sentence for
    /// the trader (A13 names both charts).
    /// </summary>
    public static class ArmChecks
    {
        public const string NotConnected = "NOT_CONNECTED";
        public const string HostChartNotLive = "HOST_CHART_NOT_LIVE";

        /// <summary>
        /// A1 (live part), A4, A6, then A13. A13 runs last and only when everything before it passed, so this can return
        /// null only where <see cref="LiveWithoutHostChart"/> does: A13 can add a refusal and never remove one.
        /// </summary>
        public static string Live(Plan p, IArmWorld world, BridgeConfig config, AdapterRegistry adapters, Func<string, Plan> findPlan)
        {
            var failure = LiveWithoutHostChart(p, world, config, adapters, findPlan);
            if (failure != null) return failure;
            var chart = HostChartCheck.Run(p, world);   // A13 (T-139)
            return chart.Passed ? null : Failure(chart.Code, chart.Reason);
        }

        /// <summary>
        /// What <see cref="Live"/> was before A13: A1 (live part), A4, A6. It exists so a test can show that A13 changes no
        /// other result. The AddOn must call <see cref="Live"/> (a test guards that).
        /// </summary>
        public static string LiveWithoutHostChart(Plan p, IArmWorld world, BridgeConfig config, AdapterRegistry adapters, Func<string, Plan> findPlan)
        {
            if (p == null) throw new ArgumentNullException("p");
            if (world == null) throw new ArgumentNullException("world");
            config = config ?? BridgeConfig.Defaults();
            var d = p.Draft;
            var issue = LiveChecks.Run(d, world, config, adapters, findPlan).FirstOrDefault(i => i.Severity == Issue.Error);
            if (issue != null) return issue.Code;
            if (!world.AccountConnected(d.Account)) return NotConnected;                                  // A4
            if (!world.HostChartLive(d.HostChartId)) return HostChartNotLive;                              // A6
            return null;
        }

        /// <summary>A live failure as the hook returns it: the code, or <c>CODE: reason</c> when the trader should read a sentence.</summary>
        public static string Failure(string code, string reason)
        {
            return string.IsNullOrEmpty(reason) ? code : code + ": " + reason;
        }

        /// <summary>
        /// Splits a hook's failure into the code and the message of the refusal. Only an upper-case code (A–Z, 0–9, _) followed
        /// by ": " counts as "CODE: reason", so a plain code keeps exactly its old message and a reason that itself contains
        /// ": " stays whole. Whatever the text, the caller refuses: this only chooses the wording.
        /// </summary>
        public static void SplitFailure(string failure, out string code, out string message)
        {
            int i = failure.IndexOf(": ", StringComparison.Ordinal);
            bool codeShaped = i > 0;
            for (int k = 0; codeShaped && k < i; k++)
            {
                char c = failure[k];
                if (!((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_')) codeShaped = false;
            }
            if (codeShaped)
            {
                code = failure.Substring(0, i);
                message = failure.Substring(i + 2);
            }
            else
            {
                code = failure;
                message = "Check failed: " + failure + ".";
            }
        }
    }

    /// <summary>The dry engine's one-line outcome (T-077): what it would have sent. It sends nothing.</summary>
    public static class DryRun
    {
        public static string WouldEnter(Plan p, CheckResult r)
        {
            var d = p.Draft;
            string qty = r.Qty.HasValue ? r.Qty.Value.ToString(CultureInfo.InvariantCulture) : "?";
            string capped = r.CappedFrom.HasValue ? " (capped from " + r.CappedFrom.Value.ToString(CultureInfo.InvariantCulture) + ")" : "";
            string text = "WOULD ENTER " + d.Side + " " + qty + capped + " @ " + F(r.EntryRef);
            if (d.Intent != PlanDraft.IntentScaleOut) text += " stop " + F(r.StopPrice);
            if (r.RiskUsd.HasValue) text += " risk " + r.RiskUsd.Value.ToString("0.00", CultureInfo.InvariantCulture) + " USD";
            return text + " · nothing was sent (dry run)";
        }

        private static string F(double? v) { return v.HasValue ? v.Value.ToString("0.00######", CultureInfo.InvariantCulture) : "?"; }
    }
}
