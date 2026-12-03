using System;
using System.Collections.Generic;
using System.Linq;
using AgentBridge.Core.Drawings;

namespace AgentBridge.Core.Plans
{
    /// <summary>
    /// A drawing's price by tag and edge (PLANS.md §3, `{ drawing, edge }`), over the agent's drawings and the hand drawings
    /// read from the host chart at that moment (T-076). Rules:
    /// zone → top / bottom (price: none); a line or ray → its one price for any edge; a hand drawing or an agent tool with
    /// anchors → top = highest anchor, bottom = lowest, price = the anchors' price when they all share one. Null = no such
    /// drawing or edge (the evaluator then answers LEVEL_MISSING).
    /// </summary>
    public sealed class DrawingLevels : IDrawingLookup
    {
        private readonly Dictionary<string, Func<string, double?>> _byTag = new Dictionary<string, Func<string, double?>>(StringComparer.Ordinal);

        public DrawingLevels(IEnumerable<Drawing> agent, IEnumerable<ForeignDrawing> hand)
        {
            foreach (var d in hand ?? Enumerable.Empty<ForeignDrawing>())
                if (d != null && d.Owner == "user" && d.Tag != null) _byTag[d.Tag] = Anchors(d.Anchors);
            foreach (var d in agent ?? Enumerable.Empty<Drawing>())
            {
                if (d == null || d.Tag == null) continue;
                var copy = d;
                if (copy.IsZone) _byTag[copy.Tag] = edge => edge == "top" ? copy.Top : edge == "bottom" ? copy.Bottom : null;
                else if (copy.Price.HasValue) _byTag[copy.Tag] = edge => copy.Price;
                else _byTag[copy.Tag] = Anchors(copy.Anchors);
            }
        }

        public bool Has(string tag) { return tag != null && _byTag.ContainsKey(tag); }

        public double? Price(string tag, string edge)
        {
            Func<string, double?> f;
            return tag != null && _byTag.TryGetValue(tag, out f) ? f(edge) : null;
        }

        private static Func<string, double?> Anchors(IList<Anchor> anchors)
        {
            var prices = (anchors ?? new List<Anchor>()).Select(a => a.Price).ToList();
            if (prices.Count == 0) return edge => null;
            double hi = prices.Max(), lo = prices.Min();
            return edge => edge == "top" ? hi : edge == "bottom" ? lo : hi == lo ? hi : (double?)null;
        }
    }
}
