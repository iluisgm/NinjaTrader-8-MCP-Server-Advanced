using System;
using System.IO;
using AgentBridge.Core.Config;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;

namespace AgentBridge.Core.Control
{
    /// <summary>
    /// The two switches of the Controls tab (DESIGN.md §9.1, D-039). Agent is the master: off → every agent route but
    /// status and the two "off" routes answers 423 AGENT_PAUSED, and Plans go off too. Plans off → every armed and held
    /// plan is disarmed and Arm / Continue are refused. The agent may only switch things off; only the window switches
    /// them on (<see cref="ResumeAgent"/>, <see cref="TurnPlansOn"/> are never reached by a route). Plans cannot be on
    /// while the Agent is off. State lives in switches.json in the bridge folder, not in bridge.config.json. First start
    /// (no file): both on. A file that cannot be read: both off, with a warning (fail-safe).
    /// </summary>
    public sealed class Switches
    {
        public const string FileName = "switches.json";

        private readonly object _lock = new object();
        private readonly string _path;
        private bool _agentOn;
        private bool _plansOn;
        private bool _ordersSim;
        private bool _manageSim;

        /// <summary>Called (outside the lock) each time Plans go off, with who did it: "window" or "agent". Returns how many plans it disarmed.</summary>
        public Func<string, int> OnPlansOff;

        /// <summary>Receives a line when the file cannot be written; the switch still changes in memory.</summary>
        public Action<string> LogError;

        private Switches(string path, bool agentOn, bool plansOn, bool ordersSim = false, bool manageSim = false)
        {
            _path = path;
            _agentOn = agentOn;
            _plansOn = plansOn && agentOn;
            _ordersSim = ordersSim;
            _manageSim = manageSim;
        }

        /// <summary>In memory only (tests, fake).</summary>
        public static Switches InMemory(bool agentOn = true, bool plansOn = true) { return new Switches(null, agentOn, plansOn); }

        /// <summary>Loads dir\switches.json. <paramref name="warning"/> is null when all is well.</summary>
        public static Switches Load(string dir, out string warning)
        {
            warning = null;
            var path = Path.Combine(dir, FileName);
            if (!File.Exists(path)) return new Switches(path, true, true);
            try
            {
                var o = BridgeJson.Parse(File.ReadAllText(path));
                bool orders = o.Has("ordersSim") && o.GetBool("ordersSim"), manage = o.Has("manageSim") && o.GetBool("manageSim");
                return new Switches(path, o.GetBool("agentOn"), o.GetBool("plansOn"), orders, manage);
            }
            catch (Exception ex)
            {
                warning = FileName + " could not be read (" + ex.GetType().Name + "): Agent and Plans are both OFF until you switch them on.";
                return new Switches(path, false, false);
            }
        }

        public bool AgentOn { get { lock (_lock) return _agentOn; } }

        public bool PlansOn { get { lock (_lock) return _plansOn; } }

        /// <summary>
        /// Plan orders (D-050, T-079): false = dry run (a plan that would enter is logged and ends DRY_RUN_WOULD_ENTER);
        /// true = a triggered plan sends real orders, and the agent's direct order tools work, on any account (D-063; the wire value stays "sim").
        /// Window only: no route changes it. Missing in the file or unreadable → dry run.
        /// </summary>
        public bool OrdersSim { get { lock (_lock) return _ordersSim; } }

        /// <summary>Management plans (T-088): false = dry ("WOULD MOVE STOP"), true = stop moves and exits on Sim. Window only.</summary>
        public bool ManageSim { get { lock (_lock) return _manageSim; } }

        /// <summary>Window only (the trader's click).</summary>
        public void SetOrdersSim(bool on)
        {
            lock (_lock)
            {
                _ordersSim = on;
                Save();
            }
        }

        /// <summary>Window only (the trader's click).</summary>
        public void SetManageSim(bool on)
        {
            lock (_lock)
            {
                _manageSim = on;
                Save();
            }
        }

        /// <summary>Agent off, and Plans off with it. Allowed from the window and from the agent. Returns the plans disarmed.</summary>
        public int PauseAgent(string by)
        {
            bool plansWereOn;
            lock (_lock)
            {
                plansWereOn = _plansOn;
                _agentOn = false;
                _plansOn = false;
                Save();
            }
            return plansWereOn ? PlansOffHook(by) : 0;
        }

        /// <summary>Plans off. Allowed from the window and from the agent. Returns the plans disarmed.</summary>
        public int TurnPlansOff(string by)
        {
            bool wasOn;
            lock (_lock)
            {
                wasOn = _plansOn;
                _plansOn = false;
                Save();
            }
            return wasOn ? PlansOffHook(by) : 0;
        }

        /// <summary>Window only. Plans stay as they are (off after a pause) until the trader switches them on too.</summary>
        public void ResumeAgent()
        {
            lock (_lock)
            {
                _agentOn = true;
                Save();
            }
        }

        /// <summary>Window only. Refused while the Agent is off: the master switch comes first.</summary>
        public void TurnPlansOn()
        {
            lock (_lock)
            {
                if (!_agentOn) throw new InvalidOperationException("Switch the Agent on first: Plans cannot run while the Agent is off.");
                _plansOn = true;
                Save();
            }
        }

        /// <summary>POST /v1/agent/pause (D-039): body {} or empty → { switches, disarmed }. Idempotent.</summary>
        public JsonValue HandlePause(HttpRequest req)
        {
            EmptyBody(req);
            int n = PauseAgent("agent");
            return JsonValue.NewObject().Add("switches", ToJson()).Add("disarmed", JsonValue.Number(n));
        }

        /// <summary>POST /v1/plans/disarm-all (D-039): body {} or empty → { switches, disarmed }. Idempotent.</summary>
        public JsonValue HandleDisarmAll(HttpRequest req)
        {
            EmptyBody(req);
            int n = TurnPlansOff("agent");
            return JsonValue.NewObject().Add("switches", ToJson()).Add("disarmed", JsonValue.Number(n));
        }

        private static void EmptyBody(HttpRequest req)
        {
            if (string.IsNullOrWhiteSpace(req.Body)) return;
            var o = BridgeJson.Parse(req.Body);
            if (o.Kind != JsonKind.Object) throw BridgeException.InvalidField("body", "The body must be {}.");
            o.EnsureOnly();
        }

        /// <summary>The "switches" object of GET /v1/status and of the two switch routes.</summary>
        public JsonValue ToJson()
        {
            lock (_lock)
                return JsonValue.NewObject().Add("agent", JsonValue.Bool(_agentOn)).Add("plans", JsonValue.Bool(_plansOn))
                    .Add("orders", JsonValue.String(_ordersSim ? "sim" : "dry")).Add("manage", JsonValue.String(_manageSim ? "sim" : "dry"));
        }

        private int PlansOffHook(string by)
        {
            var hook = OnPlansOff;
            return hook != null ? hook(by) : 0;
        }

        /// <summary>Call under the lock.</summary>
        private void Save()
        {
            if (_path == null) return;
            try
            {
                var v = JsonValue.NewObject().Add("agentOn", JsonValue.Bool(_agentOn)).Add("plansOn", JsonValue.Bool(_plansOn))
                    .Add("ordersSim", JsonValue.Bool(_ordersSim)).Add("manageSim", JsonValue.Bool(_manageSim));
                AtomicFile.WriteAllText(_path, JsonWriter.Serialize(v, true));
            }
            catch (Exception ex)
            {
                var log = LogError;
                if (log != null) log(FileName + " not saved: " + ex.GetType().Name + ": " + ex.Message);
            }
        }
    }
}
