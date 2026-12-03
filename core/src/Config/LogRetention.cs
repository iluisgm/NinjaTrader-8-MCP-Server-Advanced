using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace AgentBridge.Core.Config
{
    /// <summary>
    /// D-042 (T-123): bridge log files older than 30 days are deleted at start-up. Only files named
    /// <c>bridge-YYYYMMDD.log</c> are ever candidates; anything else in the logs folder is left alone.
    /// </summary>
    public static class LogRetention
    {
        public const int KeepDays = 30;
        private static readonly Regex Name = new Regex(@"^bridge-(\d{8})\.log$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        /// <summary>The file names (not paths) to delete: dated more than <paramref name="keepDays"/> days before <paramref name="today"/>.</summary>
        public static IList<string> Expired(IEnumerable<string> fileNames, DateTime today, int keepDays = KeepDays)
        {
            var cutoff = today.Date.AddDays(-keepDays);
            var r = new List<string>();
            foreach (var f in fileNames ?? Enumerable.Empty<string>())
            {
                var m = f != null ? Name.Match(f) : Match.Empty;
                DateTime day;
                if (m.Success && DateTime.TryParseExact(m.Groups[1].Value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day) && day < cutoff)
                    r.Add(f);
            }
            return r;
        }
    }
}
