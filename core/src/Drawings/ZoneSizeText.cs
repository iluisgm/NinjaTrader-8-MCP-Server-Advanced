using System;
using System.Globalization;

namespace AgentBridge.Core.Drawings
{
    /// <summary>
    /// The size text painted at the right edge of every open-ended agent zone (design/ideas/zone-size-labels.md, owner
    /// 2026-11-24): "{label} · ${height × pointValue} · {height} puntos", e.g. "ON low · $80.00 · 40 puntos" on MNQ. The money is
    /// for one contract. Computed from the zone itself, so a moved or resized zone repaints with its own numbers.
    /// </summary>
    public static class ZoneSizeText
    {
        private const string Sep = " · ";

        /// <summary>The text for a zone between <paramref name="top"/> and <paramref name="bottom"/> (order does not matter).
        /// <paramref name="pointValue"/> &lt;= 0 (unknown instrument) leaves the money out.</summary>
        public static string Format(double top, double bottom, string label, double pointValue)
        {
            double pts = Math.Round(Math.Abs(top - bottom), 6);
            string size = pts.ToString("0.##", CultureInfo.InvariantCulture) + " puntos";   // owner 2026-11-25: Spanish, no abbreviations
            string text = pointValue > 0
                ? "$" + (pts * pointValue).ToString("N2", CultureInfo.InvariantCulture) + Sep + size
                : size;
            return string.IsNullOrWhiteSpace(label) ? text : label.Trim() + Sep + text;
        }

        /// <summary>Pixels kept free at the top of the price panel: the row where chart buttons sit (LF Chart Move's MOVE/VIEW).</summary>
        public const float TopReserve = 28f;

        /// <summary>
        /// The y (screen pixels, down = larger) of a size text of height <paramref name="h"/> for a zone drawn from
        /// <paramref name="yTop"/> to <paramref name="yBottom"/> in a panel from <paramref name="panelTop"/> to
        /// <paramref name="panelBottom"/>. Default: inside the zone's top edge, or just above it when the zone is thinner
        /// than the text. When that would land in the top <see cref="TopReserve"/> pixels (the zone runs off the top of
        /// the screen), the text goes to the bottom of the zone's visible part instead, or just under the zone. Always kept
        /// inside the panel. Returns null when the zone is entirely off screen.
        /// </summary>
        public static float? LabelY(float yTop, float yBottom, float h, float panelTop, float panelBottom)
        {
            if (yBottom < panelTop || yTop > panelBottom) return null;
            float minY = panelTop + TopReserve;
            float y = (yBottom - yTop) >= h + 2 ? yTop + 1 : yTop - h - 1;
            if (y < minY)
            {
                float visBottom = Math.Min(yBottom, panelBottom);
                y = visBottom - h - 1 >= minY ? visBottom - h - 1 : visBottom + 1;
            }
            return Math.Max(panelTop, Math.Min(y, panelBottom - h));
        }

        /// <summary>
        /// The text colour for a zone colour "#RRGGBB": mixed 40% toward white so a dark fill colour (pure blue #0000FF on a
        /// black chart) stays readable. Returns r, g, b in 0..1. A missing or malformed colour gives light grey.
        /// </summary>
        public static void TextColor(string hex, out float r, out float g, out float b)
        {
            int rgb;
            if (hex == null || hex.Length != 7 || hex[0] != '#'
                || !int.TryParse(hex.Substring(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out rgb))
            {
                r = g = b = 0.82f;
                return;
            }
            r = Lift((rgb >> 16) & 0xFF);
            g = Lift((rgb >> 8) & 0xFF);
            b = Lift(rgb & 0xFF);
        }

        private static float Lift(int channel) { return (float)((channel / 255.0) * 0.6 + 0.4); }
    }
}
