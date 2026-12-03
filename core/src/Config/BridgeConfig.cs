using System;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using AgentBridge.Core.Json;

namespace AgentBridge.Core.Config
{
    /// <summary>
    /// bridge.config.json (API.md §8). Edited by the owner by hand, never through the API. Missing keys take defaults;
    /// an unparseable file, an unknown key or an out-of-range value makes the whole file "corrupt": it is renamed and
    /// the defaults are used, with a warning for the window.
    /// </summary>
    public sealed class BridgeConfig
    {
        public const string FileName = "bridge.config.json";

        public int Port = 47651;
        /// <summary>D-061: <c>"maxQtyCeiling": null</c> means no contract ceiling (only each plan's own maxQty caps it).</summary>
        public const int NoCeiling = 1000000;

        /// <summary>
        /// D-066: the contract ceiling. In the file it is only the first-run seed; after that the Settings tab owns it (trade-settings.json)
        /// and the AddOn writes the trader's value into this field at start and on every change, so every reader sees the live value at once.
        /// </summary>
        public int MaxQtyCeiling = 1;

        public bool HasCeiling { get { return MaxQtyCeiling < NoCeiling; } }
        /// <summary>
        /// D-063: the key <c>allowLive</c> is no longer used (there is no live gate). It is still read, so an older file does not turn
        /// "corrupt", and ignored; this flag only lets the AddOn write one startup line about it.
        /// </summary>
        public bool LegacyAllowLiveKey;
        public int MinStopDistanceTicks = 4;
        public int EventBuffer = 5000;
        /// <summary>No-trade window, New York wall-clock time (D-021, D-025).</summary>
        public string NoTradeFrom = "16:00";
        public string NoTradeTo = "18:00";
        public string SessionTimeZone = "Eastern Standard Time";
        /// <summary>T-080 drills: honoured on every account (one behavior everywhere, D-063; the AddOn warns in Activity while one is set). Absent in the file = all off.</summary>
        public FaultInjection Faults = new FaultInjection();

        public static BridgeConfig Defaults() { return new BridgeConfig(); }

        /// <summary>Loads (creating the file with defaults if missing). <paramref name="warning"/> is null when all is well.</summary>
        public static BridgeConfig Load(string dir, out string warning)
        {
            warning = null;
            var path = Path.Combine(dir, FileName);
            if (!File.Exists(path))
            {
                var d = Defaults();
                AtomicFile.WriteAllText(path, d.ToJson());
                return d;
            }
            try
            {
                return Parse(File.ReadAllText(path));
            }
            catch (Exception ex) when (ex is JsonParseException || ex is JsonFieldException || ex is ArgumentException)
            {
                var stamp = DateTime.Now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
                var corrupt = Path.Combine(dir, "bridge.config.corrupt-" + stamp + ".json");
                File.Move(path, corrupt);
                var d = Defaults();
                AtomicFile.WriteAllText(path, d.ToJson());
                warning = "bridge.config.json was invalid (" + ex.Message + "). It was renamed to " + Path.GetFileName(corrupt)
                          + " and the defaults are in use.";
                return d;
            }
        }

        public static BridgeConfig Parse(string text)
        {
            var o = BridgeJson.Parse(text);
            if (o.Kind != JsonKind.Object) throw new ArgumentException("config must be a JSON object");
            o.EnsureOnly("port", "maxQtyCeiling", "allowLive", "minStopDistanceTicks", "eventBuffer", "session", "faultInjection");
            var c = Defaults();
            if (o.Has("port")) c.Port = Range(o.GetInt("port"), 1024, 65535, "port");
            if (o.Has("maxQtyCeiling"))
                c.MaxQtyCeiling = o.Get("maxQtyCeiling").Kind == JsonKind.Null ? NoCeiling : Range(o.GetInt("maxQtyCeiling"), 1, 50, "maxQtyCeiling");
            if (o.Has("allowLive")) { o.GetBool("allowLive"); c.LegacyAllowLiveKey = true; }   // parsed and ignored (D-063)
            if (o.Has("minStopDistanceTicks")) c.MinStopDistanceTicks = Range(o.GetInt("minStopDistanceTicks"), 1, 100, "minStopDistanceTicks");
            if (o.Has("eventBuffer")) c.EventBuffer = Range(o.GetInt("eventBuffer"), 100, 50000, "eventBuffer");
            if (o.Has("session"))
            {
                var s = o.Get("session");
                if (s.Kind != JsonKind.Object) throw new ArgumentException("session must be an object");
                s.EnsureOnly("noTradeFrom", "noTradeTo", "timeZone");
                if (s.Has("noTradeFrom")) c.NoTradeFrom = HhMm(s.GetString("noTradeFrom"), "session.noTradeFrom");
                if (s.Has("noTradeTo")) c.NoTradeTo = HhMm(s.GetString("noTradeTo"), "session.noTradeTo");
                if (s.Has("timeZone"))
                {
                    c.SessionTimeZone = s.GetString("timeZone");
                    if (c.SessionTimeZone.Trim().Length == 0) throw new ArgumentException("session.timeZone is empty");
                }
            }
            if (o.Has("faultInjection"))
            {
                var fi = o.Get("faultInjection");
                if (fi.Kind != JsonKind.Object) throw new ArgumentException("faultInjection must be an object");
                fi.EnsureOnly("rejectEntry", "rejectStop", "delayStopAckMs", "rejectChange", "rejectExit");
                if (fi.Has("rejectEntry")) c.Faults.RejectEntry = fi.GetBool("rejectEntry");
                if (fi.Has("rejectStop")) c.Faults.RejectStop = fi.GetBool("rejectStop");
                if (fi.Has("delayStopAckMs")) c.Faults.DelayStopAckMs = Range(fi.GetInt("delayStopAckMs"), 0, 10000, "faultInjection.delayStopAckMs");
                if (fi.Has("rejectChange")) c.Faults.RejectChange = fi.GetBool("rejectChange");
                if (fi.Has("rejectExit")) c.Faults.RejectExit = fi.GetBool("rejectExit");
            }
            return c;
        }

        public string ToJson()
        {
            var v = JsonValue.NewObject()
                .Add("port", JsonValue.Number((long)Port))
                .Add("maxQtyCeiling", HasCeiling ? JsonValue.Number((long)MaxQtyCeiling) : JsonValue.Null())
                .Add("minStopDistanceTicks", JsonValue.Number((long)MinStopDistanceTicks))
                .Add("eventBuffer", JsonValue.Number((long)EventBuffer))
                .Add("session", JsonValue.NewObject()
                    .Add("noTradeFrom", JsonValue.String(NoTradeFrom))
                    .Add("noTradeTo", JsonValue.String(NoTradeTo))
                    .Add("timeZone", JsonValue.String(SessionTimeZone)));
            if (Faults.Any)
                v.Add("faultInjection", JsonValue.NewObject()
                    .Add("rejectEntry", JsonValue.Bool(Faults.RejectEntry))
                    .Add("rejectStop", JsonValue.Bool(Faults.RejectStop))
                    .Add("delayStopAckMs", JsonValue.Number((long)Faults.DelayStopAckMs))
                    .Add("rejectChange", JsonValue.Bool(Faults.RejectChange))
                    .Add("rejectExit", JsonValue.Bool(Faults.RejectExit)));
            return JsonWriter.Serialize(v, true);
        }

        private static int Range(int v, int min, int max, string name)
        {
            if (v < min || v > max) throw new ArgumentException(name + " must be between " + min + " and " + max);
            return v;
        }

        private static string HhMm(string v, string name)
        {
            if (!Regex.IsMatch(v, "^([01][0-9]|2[0-3]):[0-5][0-9]$")) throw new ArgumentException(name + " must be HH:mm");
            return v;
        }
    }

    /// <summary>
    /// Fault injection for the drills (T-080, PLANS.md §5.2 F-rules, §9.4). Set by the owner by hand in bridge.config.json. The AddOn
    /// honours it on every account (D-063), so a drill behaves the same wherever it is run.
    /// </summary>
    public sealed class FaultInjection
    {
        /// <summary>The entry is treated as rejected (F5) instead of being sent.</summary>
        public bool RejectEntry;
        /// <summary>The stop is treated as rejected (F3) instead of being sent: the filled qty is flattened.</summary>
        public bool RejectStop;
        /// <summary>The stop's Accepted/Working reaches the fill rules this much later (> 3000 ms = the F3 timeout).</summary>
        public int DelayStopAckMs;
        /// <summary>A stop change (qty resize or a management move) is treated as rejected.</summary>
        public bool RejectChange;
        /// <summary>A scale-out exit is treated as rejected (the stops are resized back).</summary>
        public bool RejectExit;

        public bool Any { get { return RejectEntry || RejectStop || DelayStopAckMs > 0 || RejectChange || RejectExit; } }
    }
}
