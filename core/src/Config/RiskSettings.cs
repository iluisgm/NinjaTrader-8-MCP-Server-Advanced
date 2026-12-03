using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using AgentBridge.Core.Json;

namespace AgentBridge.Core.Config
{
    /// <summary>
    /// Settings → Daily loss in the window (DESIGN.md §9.2, D-041, D-068): a daily loss limit in USD per account and a guard
    /// on/off toggle per account, set by the trader in the window only; no route writes them. risk.json in the bridge folder.
    /// The guard is **on** for an account that has a limit unless the trader turned it off (the limit is kept while it is off, so
    /// flipping back needs no retyping); an account with no limit has no guard. This is also the migration: an older file has
    /// limits and no <c>dailyLossGuard</c> key, so every limit in it is on. <b>Downgrade:</b> an older build refuses the new key
    /// (strict parse) and loads no limits, so the file must not be shared with an older build.
    /// </summary>
    public sealed class RiskSettings
    {
        public const string FileName = "risk.json";
        public const decimal MaxLimitUsd = 1000000m;

        private readonly object _lock = new object();
        private readonly string _path;
        private readonly Dictionary<string, decimal> _limits = new Dictionary<string, decimal>(StringComparer.Ordinal);
        /// <summary>Accounts whose guard the trader turned off. Everything else with a limit is on.</summary>
        private readonly HashSet<string> _off = new HashSet<string>(StringComparer.Ordinal);

        private RiskSettings(string path) { _path = path; }

        public static RiskSettings InMemory() { return new RiskSettings(null); }

        /// <summary>Loads dir\risk.json (missing → no limits). <paramref name="warning"/> is null when all is well.</summary>
        public static RiskSettings Load(string dir, out string warning)
        {
            warning = null;
            var r = new RiskSettings(Path.Combine(dir, FileName));
            if (!File.Exists(r._path)) return r;
            try
            {
                var o = BridgeJson.Parse(File.ReadAllText(r._path));
                o.EnsureOnly("dailyLossLimitUsd", "dailyLossGuard");
                if (o.Has("dailyLossLimitUsd"))
                    foreach (var kv in o.Get("dailyLossLimitUsd").Properties)
                    {
                        if (kv.Value.Kind != JsonKind.Number) throw new FieldTypeException(kv.Key, "number");
                        r._limits[kv.Key] = Check((decimal)kv.Value.NumberValue);
                    }
                if (o.Has("dailyLossGuard"))
                    foreach (var kv in o.Get("dailyLossGuard").Properties)
                    {
                        if (kv.Value.Kind != JsonKind.Bool) throw new FieldTypeException(kv.Key, "true or false");
                        if (!kv.Value.BoolValue) r._off.Add(kv.Key);   // an account with a limit and no record is on: the migration of an older file
                    }
            }
            catch (Exception ex)
            {
                r._limits.Clear();
                r._off.Clear();
                warning = FileName + " could not be read (" + ex.GetType().Name + "): no daily loss limits are loaded. Set them again in Agent Bridge > Settings.";
            }
            return r;
        }

        /// <summary>The account's limit, or null when it has none.</summary>
        public decimal? LimitFor(string account)
        {
            lock (_lock)
            {
                decimal v;
                return _limits.TryGetValue(account, out v) ? v : (decimal?)null;
            }
        }

        public IDictionary<string, decimal> All { get { lock (_lock) return new Dictionary<string, decimal>(_limits, StringComparer.Ordinal); } }

        /// <summary>D-068: is the guard on for this account? It needs a limit; with a limit it is on unless the trader turned it off.</summary>
        public bool GuardOn(string account)
        {
            if (account == null) return false;
            lock (_lock) return _limits.ContainsKey(account) && !_off.Contains(account);
        }

        /// <summary>Window only. Turning it on needs a limit ("enter a limit first"); turning it off keeps the limit. Throws ArgumentException.</summary>
        public void SetGuard(string account, bool on)
        {
            if (string.IsNullOrEmpty(account)) throw new ArgumentException("account");
            lock (_lock)
            {
                if (on)
                {
                    if (!_limits.ContainsKey(account)) throw new ArgumentException("Enter a limit first: the guard needs an amount to guard.");
                    _off.Remove(account);
                }
                else _off.Add(account);
                Save();
            }
        }

        /// <summary>
        /// Window only. null removes the limit (and the toggle with it). A limit saved for an account with no record turns its guard on;
        /// editing the limit of an account whose guard is off keeps it off. Throws ArgumentException for a value ≤ 0 or above the maximum.
        /// </summary>
        public void Set(string account, decimal? limitUsd)
        {
            if (string.IsNullOrEmpty(account)) throw new ArgumentException("account");
            lock (_lock)
            {
                if (limitUsd == null) { _limits.Remove(account); _off.Remove(account); }
                else _limits[account] = Check(limitUsd.Value);
                Save();
            }
        }

        /// <summary>Parses the text of the window's box: empty = no limit; "500", "1,000.50" (invariant culture).</summary>
        public static decimal? ParseText(string text)
        {
            var t = (text ?? "").Trim().Replace("$", "").Replace(",", "");
            if (t.Length == 0) return null;
            decimal v;
            if (!decimal.TryParse(t, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out v))
                throw new ArgumentException("Enter a number of dollars, e.g. 500, or leave it empty for no limit.");
            return Check(v);
        }

        private static decimal Check(decimal v)
        {
            if (v <= 0) throw new ArgumentException("The limit must be more than 0 (leave it empty for no limit).");
            if (v > MaxLimitUsd) throw new ArgumentException("The limit must be at most " + MaxLimitUsd.ToString("N0", CultureInfo.InvariantCulture) + " USD.");
            return decimal.Round(v, 2);
        }

        /// <summary>Call under the lock. Throws on an IO error, so the window can tell the trader it was not saved.</summary>
        private void Save()
        {
            if (_path == null) return;
            var limits = JsonValue.NewObject();
            foreach (var kv in _limits.OrderBy(k => k.Key, StringComparer.Ordinal)) limits.Add(kv.Key, JsonValue.Number((double)kv.Value));
            var guards = JsonValue.NewObject();
            foreach (var kv in _limits.OrderBy(k => k.Key, StringComparer.Ordinal)) guards.Add(kv.Key, JsonValue.Bool(!_off.Contains(kv.Key)));
            AtomicFile.WriteAllText(_path, JsonWriter.Serialize(JsonValue.NewObject().Add("dailyLossLimitUsd", limits).Add("dailyLossGuard", guards), true));
        }
    }
}
