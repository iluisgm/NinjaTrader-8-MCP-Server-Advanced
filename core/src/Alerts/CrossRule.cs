using System;

namespace AgentBridge.Core.Alerts
{
    public enum Side { Below = -1, At = 0, Above = 1 }

    /// <summary>
    /// The cross rule of DESIGN.md §8. A price is above, below or at the level. An alert remembers <c>ref</c>, the last
    /// side seen that was not "at". crossAbove fires when the price is at or above the level and ref is below;
    /// crossBelow when at or below and ref is above; cross on either. No ref (nothing seen yet) never fires.
    /// </summary>
    public static class CrossRule
    {
        public const string CrossAbove = "crossAbove";
        public const string CrossBelow = "crossBelow";
        public const string Cross = "cross";
        public static readonly string[] Conditions = { CrossAbove, CrossBelow, Cross };

        public static bool IsCondition(string c) { return Array.IndexOf(Conditions, c) >= 0; }

        /// <summary>Equal within a billionth of the level (prices are tick-rounded doubles).</summary>
        public static Side SideOf(double price, double level)
        {
            double eps = 1e-9 * Math.Max(1.0, Math.Abs(level));
            if (price > level + eps) return Side.Above;
            if (price < level - eps) return Side.Below;
            return Side.At;
        }

        public static bool Fires(string condition, Side? reference, Side now)
        {
            bool up = reference == Side.Below && now != Side.Below;
            bool down = reference == Side.Above && now != Side.Above;
            switch (condition)
            {
                case CrossAbove: return up;
                case CrossBelow: return down;
                case Cross: return up || down;
                default: throw new ArgumentException("Unknown condition " + condition);
            }
        }

        public static Side? NextRef(Side? reference, Side now) { return now == Side.At ? reference : now; }

        internal static string RefText(Side? s) { return s == Side.Above ? "above" : s == Side.Below ? "below" : null; }

        internal static Side? ParseRef(string s)
        {
            if (s == null) return null;
            if (s == "above") return Side.Above;
            if (s == "below") return Side.Below;
            throw new ArgumentException("bad ref " + s);
        }
    }
}
