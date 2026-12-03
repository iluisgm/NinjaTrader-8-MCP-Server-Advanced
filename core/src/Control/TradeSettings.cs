using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using AgentBridge.Core.Config;
using AgentBridge.Core.Json;

namespace AgentBridge.Core.Control
{
    /// <summary>
    /// The trader's settings for trades sent through the agent (the Settings tab, D-060/D-061). Window only: no route
    /// changes them, and the agent can read them through status. State lives in trade-settings.json in the bridge folder.
    /// <list type="bullet">
    /// <item><b>Ultra</b>: while on, a clear request marked for Ultra is armed by the bridge with no pop-up (D-060). It keeps
    /// its state across restarts (D-061). Only the trader's click turns it on.</item>
    /// <item><b>Default stop (USD)</b>: for the whole position, used only when a trade has no stop (D-061, default 150).</item>
    /// <item><b>Default size</b>: contracts when the request names none (default 1).</item>
    /// <item><b>Default account</b>: used when the request names none and Chart Trader's account cannot be read.</item>
    /// <item><b>Contract ceiling</b> (D-066): the most contracts one order or the net position of an account and instrument may reach.
    /// Empty = none. Set here, applied at once, never by the agent. <c>bridge.config.json</c>'s value is only the first-run seed.</item>
    /// <item><b>Protected drawing types</b>: hand-made drawing types the agent never deletes (e.g. the trader's risk
    /// tool, whose lines drive orders). Names come from the trader's own chart; none is written in this repo.</item>
    /// </list>
    /// No file: the defaults. A file that cannot be read: the defaults with Ultra OFF and a warning (fail-safe).
    /// </summary>
    public sealed class TradeSettings
    {
        public const string FileName = "trade-settings.json";
        public const double DefaultStopUsdInitial = 150;
        public const int DefaultQtyInitial = 1;
        public const int MinCeiling = 1, MaxCeiling = 50;

        private readonly object _lock = new object();
        private readonly string _path;
        private bool _ultra;
        private double _defaultStopUsd = DefaultStopUsdInitial;
        private int _defaultQty = DefaultQtyInitial;
        private string _defaultAccount;
        private bool _accountFromChartTrader = true;
        private List<string> _protected = new List<string>();
        private bool _hasCeilingRecord;
        private int? _ceiling;
        private BridgeConfig _bound;

        /// <summary>Receives a line when the file cannot be written; the value still changes in memory.</summary>
        public Action<string> LogError;

        private TradeSettings(string path) { _path = path; }

        /// <summary>In memory only (tests, fake).</summary>
        public static TradeSettings InMemory() { return new TradeSettings(null); }

        /// <summary>Loads dir\trade-settings.json. <paramref name="warning"/> is null when all is well.</summary>
        public static TradeSettings Load(string dir, out string warning)
        {
            warning = null;
            var path = Path.Combine(dir, FileName);
            var s = new TradeSettings(path);
            if (!File.Exists(path)) return s;
            try
            {
                s.ReadFrom(BridgeJson.Parse(File.ReadAllText(path)));
            }
            catch (Exception ex)
            {
                warning = FileName + " could not be read (" + ex.GetType().Name + "): defaults used, Ultra is OFF until you switch it on.";
                s = new TradeSettings(path);
            }
            return s;
        }

        /// <summary>Parses the stored form (strict: unknown keys and bad values throw). Exposed for tests.</summary>
        public static TradeSettings Parse(string text)
        {
            var s = new TradeSettings(null);
            s.ReadFrom(BridgeJson.Parse(text));
            return s;
        }

        private void ReadFrom(JsonValue o)
        {
            o.EnsureOnly("ultra", "defaultStopUsd", "defaultQty", "defaultAccount", "accountFromChartTrader", "protectedDrawingTypes", "maxQtyCeiling");
            if (o.Has("maxQtyCeiling"))
            {
                _hasCeilingRecord = true;
                _ceiling = o.Get("maxQtyCeiling").Kind == JsonKind.Null ? (int?)null : ValidCeiling(o.GetInt("maxQtyCeiling"));
            }
            if (o.Has("ultra")) _ultra = o.GetBool("ultra");
            if (o.Has("defaultStopUsd")) _defaultStopUsd = ValidStop(o.GetDouble("defaultStopUsd"));
            if (o.Has("defaultQty")) _defaultQty = ValidQty(o.GetInt("defaultQty"));
            if (o.Has("defaultAccount") && o.Get("defaultAccount").Kind != JsonKind.Null) _defaultAccount = CleanAccount(o.GetString("defaultAccount"));
            if (o.Has("accountFromChartTrader")) _accountFromChartTrader = o.GetBool("accountFromChartTrader");
            if (o.Has("protectedDrawingTypes"))
                _protected = CleanTypes(o.Get("protectedDrawingTypes").Items.Select(i => i.Kind == JsonKind.String ? i.StringValue : null));
        }

        public bool Ultra { get { lock (_lock) return _ultra; } }
        public double DefaultStopUsd { get { lock (_lock) return _defaultStopUsd; } }
        public int DefaultQty { get { lock (_lock) return _defaultQty; } }
        public string DefaultAccount { get { lock (_lock) return _defaultAccount; } }
        public bool AccountFromChartTrader { get { lock (_lock) return _accountFromChartTrader; } }
        public IList<string> ProtectedDrawingTypes { get { lock (_lock) return _protected.ToList(); } }

        /// <summary>The contract ceiling the trader set (1–50), or null for none. Meaningful once <see cref="BindCeiling"/> ran.</summary>
        public int? MaxQtyCeiling { get { lock (_lock) return _ceiling; } }

        /// <summary>True once the Settings tab (or the first-run seed) wrote the ceiling to trade-settings.json.</summary>
        public bool HasCeilingRecord { get { lock (_lock) return _hasCeilingRecord; } }

        /// <summary>
        /// D-066, at start: ties the ceiling to <paramref name="config"/>, whose <see cref="BridgeConfig.MaxQtyCeiling"/> every reader
        /// (S11, T11, a management plan's add, the status, the window) already uses. With a stored ceiling the stored value wins; with
        /// none, bridge.config.json's value seeds it once (and is written to trade-settings.json). From then on <see cref="SetCeiling"/>
        /// changes both at once: no reload, no disarmed plans.
        /// </summary>
        public void BindCeiling(BridgeConfig config)
        {
            if (config == null) throw new ArgumentNullException("config");
            lock (_lock)
            {
                _bound = config;
                if (_hasCeilingRecord) config.MaxQtyCeiling = _ceiling ?? BridgeConfig.NoCeiling;
                else
                {
                    _ceiling = config.HasCeiling ? config.MaxQtyCeiling : (int?)null;
                    _hasCeilingRecord = true;
                    Save();
                }
            }
        }

        /// <summary>Window only (D-066). null = no ceiling; otherwise 1–50. Applied at once to the bound config.</summary>
        public void SetCeiling(int? ceiling)
        {
            lock (_lock)
            {
                _ceiling = ceiling.HasValue ? ValidCeiling(ceiling.Value) : (int?)null;
                _hasCeilingRecord = true;
                if (_bound != null) _bound.MaxQtyCeiling = _ceiling ?? BridgeConfig.NoCeiling;
                Save();
            }
        }

        /// <summary>Parses the window's box: empty = none; a whole number 1–50. Throws ArgumentException with a sentence for the trader.</summary>
        public static int? ParseCeilingText(string text)
        {
            var t = (text ?? "").Trim();
            if (t.Length == 0) return null;
            int v;
            if (!int.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out v))
                throw new ArgumentException("Enter a whole number of contracts, " + MinCeiling + " to " + MaxCeiling + ", or leave it empty for no ceiling.");
            return ValidCeiling(v);
        }

        /// <summary>The trader's switch (window only). The agent may only switch Ultra off (<see cref="UltraOff"/>).</summary>
        public void SetUltra(bool on) { lock (_lock) { _ultra = on; Save(); } }

        /// <summary>Switches Ultra off (the agent's ultra_off, Agent off, Plans off). Returns true when it was on.</summary>
        public bool UltraOff() { lock (_lock) { bool was = _ultra; _ultra = false; if (was) Save(); return was; } }

        public void SetDefaultStopUsd(double usd) { lock (_lock) { _defaultStopUsd = ValidStop(usd); Save(); } }
        public void SetDefaultQty(int qty) { lock (_lock) { _defaultQty = ValidQty(qty); Save(); } }
        public void SetDefaultAccount(string account) { lock (_lock) { _defaultAccount = CleanAccount(account); Save(); } }
        public void SetAccountFromChartTrader(bool on) { lock (_lock) { _accountFromChartTrader = on; Save(); } }
        public void SetProtectedDrawingTypes(IEnumerable<string> types) { lock (_lock) { _protected = CleanTypes(types); Save(); } }

        /// <summary>
        /// True when a hand-made drawing of this kind must never be deleted by the agent. <paramref name="kind"/> is the
        /// bridge's kind text ("user:TypeName") or a bare type name; compared without case.
        /// </summary>
        public bool IsProtected(string kind)
        {
            if (string.IsNullOrEmpty(kind)) return false;
            var type = kind.Contains(":") ? kind.Substring(kind.IndexOf(':') + 1) : kind;
            lock (_lock) return _protected.Any(p => string.Equals(p, type, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// The size of an Ultra trade from a dollar stop: floor(stopUsd / (distance × pointValue)) contracts would mean the
        /// trade risks at most <paramref name="stopUsd"/>. Here the size is given and the stop is not: the stop distance in
        /// points that makes <paramref name="qty"/> contracts risk the default stop. Never below one tick.
        /// </summary>
        public static double DefaultStopDistancePoints(double stopUsd, int qty, double pointValue, double tickSize)
        {
            if (qty < 1) throw new ArgumentOutOfRangeException("qty");
            if (pointValue <= 0) throw new ArgumentOutOfRangeException("pointValue");
            if (tickSize <= 0) throw new ArgumentOutOfRangeException("tickSize");
            double points = stopUsd / (qty * pointValue);
            double ticks = Math.Floor(points / tickSize + 1e-9);
            return Math.Max(1, ticks) * tickSize;
        }

        public JsonValue ToJson()
        {
            lock (_lock) return Serialize(false);
        }

        /// <param name="forStore">True for trade-settings.json: it also holds the ceiling. The status wire shows the ceiling under config instead.</param>
        private JsonValue Serialize(bool forStore)
        {
            var types = JsonValue.NewArray();
            foreach (var t in _protected) types.Add(JsonValue.String(t));
            var o = JsonValue.NewObject()
                .Add("ultra", JsonValue.Bool(_ultra))
                .Add("defaultStopUsd", JsonValue.Number(_defaultStopUsd))
                .Add("defaultQty", JsonValue.Number((long)_defaultQty))
                .Add("defaultAccount", _defaultAccount != null ? JsonValue.String(_defaultAccount) : JsonValue.Null())
                .Add("accountFromChartTrader", JsonValue.Bool(_accountFromChartTrader))
                .Add("protectedDrawingTypes", types);
            if (forStore && _hasCeilingRecord) o.Add("maxQtyCeiling", _ceiling.HasValue ? JsonValue.Number((long)_ceiling.Value) : JsonValue.Null());
            return o;
        }

        private static double ValidStop(double usd)
        {
            if (double.IsNaN(usd) || double.IsInfinity(usd) || usd <= 0 || usd > 100000)
                throw new ArgumentOutOfRangeException("defaultStopUsd", "The default stop must be more than 0 and at most 100000 USD.");
            return Math.Round(usd, 2);
        }

        private static int ValidCeiling(int c)
        {
            if (c < MinCeiling || c > MaxCeiling) throw new ArgumentOutOfRangeException("maxQtyCeiling", "The contract ceiling must be " + MinCeiling + " to " + MaxCeiling + " contracts, or empty for none.");
            return c;
        }

        private static int ValidQty(int qty)
        {
            if (qty < 1 || qty > 1000) throw new ArgumentOutOfRangeException("defaultQty", "The default size must be 1 to 1000 contracts.");
            return qty;
        }

        private static string CleanAccount(string a)
        {
            if (a == null) return null;
            a = a.Trim();
            return a.Length == 0 ? null : a;
        }

        private static List<string> CleanTypes(IEnumerable<string> types)
        {
            return (types ?? Enumerable.Empty<string>())
                .Where(t => t != null).Select(t => t.Trim()).Where(t => t.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(50).ToList();
        }

        /// <summary>Call under the lock.</summary>
        private void Save()
        {
            if (_path == null) return;
            try { AtomicFile.WriteAllText(_path, JsonWriter.Serialize(Serialize(true), true)); }
            catch (Exception ex)
            {
                var log = LogError;
                if (log != null) log(FileName + " not saved: " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        public override string ToString()
        {
            lock (_lock)
                return string.Format(CultureInfo.InvariantCulture, "ultra {0}, default stop ${1}, default size {2}", _ultra ? "on" : "off", _defaultStopUsd, _defaultQty);
        }
    }
}
