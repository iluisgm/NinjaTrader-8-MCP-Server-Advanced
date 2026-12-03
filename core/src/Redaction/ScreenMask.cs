using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace AgentBridge.Core.Redaction
{
    /// <summary>
    /// D-042 (T-123): what the bridge window's eye hides on screen. Account names and dollar amounts become asterisks.
    /// For screenshots and screen shares only: the agent still receives every value, so nothing on the wire uses this.
    /// </summary>
    public static class ScreenMask
    {
        public const string Stars = "*****";

        // "$500", "$ 1,250.50", "-$12", "$-12", "risk 123.00 USD", "500 usd". The sign goes with the amount.
        private static readonly Regex Dollars = new Regex(
            @"-?\$\s?-?\d[\d,]*(\.\d+)?|-?\d[\d,]*(\.\d+)?\s?USD\b",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        /// <summary>
        /// <paramref name="text"/> with every account name in <paramref name="accounts"/> and every dollar amount masked.
        /// A name is masked only as a whole token (not inside a longer word); longer names first, so one that contains
        /// another is masked whole.
        /// </summary>
        public static string Text(string text, IEnumerable<string> accounts)
        {
            if (string.IsNullOrEmpty(text)) return text;
            var names = (accounts ?? Enumerable.Empty<string>())
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Distinct(StringComparer.Ordinal)
                .OrderByDescending(n => n.Length);
            foreach (var n in names)
                text = Regex.Replace(text, @"(?<![\w-])" + Regex.Escape(n) + @"(?![\w-])", Stars, RegexOptions.CultureInvariant);
            return Dollars.Replace(text, m => m.Value.EndsWith("USD", StringComparison.OrdinalIgnoreCase)
                ? Stars + " " + m.Value.Substring(m.Value.Length - 3)
                : "$" + Stars);
        }
    }
}
