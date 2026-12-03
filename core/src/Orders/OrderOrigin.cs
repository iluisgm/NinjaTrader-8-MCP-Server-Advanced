using System.Text.RegularExpressions;

namespace AgentBridge.Core.Orders
{
    /// <summary>Labels existing order names for reads and events; never authorizes or changes an order.</summary>
    public static class OrderOrigin
    {
        // E = entry, S = stop, X = exit, A = a management plan's add. Direct action ids use t_, not p_.
        private static readonly Regex PlanOrderName = new Regex(@"\AAB:(p_[0-9]+):[AESX]\z", RegexOptions.CultureInvariant);
        private static readonly Regex AtmOrderName = new Regex(@"^(Stop|Target)\d+$", RegexOptions.CultureInvariant);

        public static string FromName(string name)
        {
            if (name == null) return "unknown";
            var plan = PlanOrderName.Match(name);
            if (plan.Success) return "plan:" + plan.Groups[1].Value;
            return AtmOrderName.IsMatch(name) ? "atm" : "unknown";
        }
    }
}
