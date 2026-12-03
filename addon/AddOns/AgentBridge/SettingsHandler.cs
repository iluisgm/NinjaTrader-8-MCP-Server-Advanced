using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AgentBridge.Core.Config;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using AgentBridge.Core.Settings;
using AgentBridge.Core.Wire;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    /// <summary>
    /// API.md §5.7 (T-059): platform settings, **queued, never applied live**. Reads only the allow-listed elements of
    /// Config.xml / UI.xml from disk and records proposals. Approve and Reject are the trader's clicks in the window
    /// (<see cref="Decide"/>); no route approves, and no route or code here writes NinjaTrader's files (RULE 4):
    /// nt8bridge-apply does that offline with NinjaTrader closed (T-058). Without an allow-list (T-055) → 501.
    /// </summary>
    internal sealed class SettingsHandler
    {
        private readonly string dir;
        private readonly object gate = new object();
        private SettingsAllowList list;
        private string listProblem;
        private DateTime listStamp = DateTime.MinValue;
        private readonly ProposalStore store;

        public SettingsHandler(string dir)
        {
            this.dir = dir;
            var file = Path.Combine(dir, ProposalStore.FileName);
            ProposalStore loaded = null;
            if (File.Exists(file))
            {
                try { loaded = ProposalStore.Parse(File.ReadAllText(file)); }
                catch (Exception ex)
                {
                    // API.md §8: a file that fails to parse is renamed *.corrupt-<ts> and replaced by an empty store.
                    var aside = file + ".corrupt-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
                    try { File.Move(file, aside); } catch (Exception) { }
                    var w = "settings-proposals.json could not be read (" + ex.GetType().Name + "); kept as " + Path.GetFileName(aside) + ", starting empty.";
                    BridgeLog.Error(w);
                    ActivityLog.Add("WARN", w);
                }
            }
            store = loaded ?? new ProposalStore();
        }

        /// <summary>The allow-list, re-read when the file changed (the owner edits it offline). Null when missing or invalid.</summary>
        private SettingsAllowList List()
        {
            lock (gate)
            {
                var file = Path.Combine(dir, SettingsAllowList.FileName);
                if (!File.Exists(file)) { list = null; listProblem = null; listStamp = DateTime.MinValue; return null; }
                var stamp = File.GetLastWriteTimeUtc(file);
                if (stamp == listStamp) return list;
                listStamp = stamp;
                try { list = SettingsAllowList.Parse(File.ReadAllText(file)); listProblem = null; }
                catch (Exception ex)
                {
                    list = null;
                    listProblem = ex.Message;
                    BridgeLog.Error("settings allow-list invalid: " + ex.Message);
                    ActivityLog.Add("WARN", "The settings allow-list is not valid (" + ex.Message + "): no settings are served.");
                }
                return list;
            }
        }

        private SettingsAllowList Required()
        {
            var l = List();
            if (l != null) return l;
            string msg;
            lock (gate) msg = listProblem != null ? "The settings allow-list is not valid: " + listProblem : "The owner has not enabled any platform settings yet.";
            throw new BridgeException(ErrorCode.Unsupported, msg, J.Obj().Add("task", J.S("T-055")));
        }

        private static string NtFile(string name)
        {
            return Path.Combine(global::NinjaTrader.Core.Globals.UserDataDir, name);
        }

        /// <summary>GET /v1/settings?kind=option|hotkey</summary>
        public JsonValue Settings(HttpRequest req)
        {
            var l = Required();
            var kind = req.QueryValue("kind");
            if (kind != null && kind != "option" && kind != "hotkey") throw BridgeException.InvalidField("kind", "kind must be option or hotkey.");
            var values = SettingsReader.Read(l, NtFile);
            var arr = JsonValue.NewArray();
            foreach (var e in l.Entries.Where(x => kind == null || x.Kind == kind)) arr.Add(e.Describe(values[e.Key]));
            return J.Obj().Add("settings", arr);
        }

        /// <summary>GET /v1/settings/proposals?status=…</summary>
        public JsonValue Proposals(HttpRequest req)
        {
            Required();
            var arr = JsonValue.NewArray();
            foreach (var p in store.List(req.QueryValue("status"))) arr.Add(p.ToJson(BridgeHost.DisplayTimeZone));
            return J.Obj().Add("proposals", arr);
        }

        /// <summary>POST /v1/settings/proposals: records a proposal. Nothing changes in NinjaTrader.</summary>
        public JsonValue Propose(HttpRequest req)
        {
            var l = Required();
            JsonValue body;
            try { body = BridgeJson.Parse(req.Body ?? ""); }
            catch (JsonParseException) { throw BridgeException.InvalidField("body", "The body is not valid JSON."); }
            if (body.Kind != JsonKind.Object) throw BridgeException.InvalidField("body", "The body must be a JSON object.");
            foreach (var kv in body.Properties)
                if (kv.Key != "kind" && kv.Key != "key" && kv.Key != "value" && kv.Key != "reason") throw BridgeException.InvalidField(kv.Key, "Unknown field '" + kv.Key + "'.");
            string key = body.Has("key") && body.Get("key").Kind == JsonKind.String ? body.GetString("key") : null;
            if (key == null) throw BridgeException.InvalidField("key", "'key' is required.");
            var entry = l.Find(key);
            if (entry != null && body.Has("kind") && body.Get("kind").Kind == JsonKind.String && body.GetString("kind") != entry.Kind)
                throw BridgeException.InvalidField("kind", key + " is a" + (entry.Kind == "option" ? "n option" : " hotkey") + ".");
            string value = body.Has("value") && body.Get("value").Kind == JsonKind.String ? body.GetString("value") : null;
            string reason = body.Has("reason") && body.Get("reason").Kind == JsonKind.String ? body.GetString("reason") : null;
            string current = null;
            if (entry != null)
            {
                string v;
                if (SettingsReader.Read(l, NtFile).TryGetValue(key, out v)) current = v;
            }
            var p = store.Propose(l, key, value, reason, current);
            Save();
            ActivityLog.Add("AGENT", "proposed a setting change: " + key + " → " + p.To + " (waits for your Approve in Settings queue)");
            return J.Obj().Add("proposal", p.ToJson(BridgeHost.DisplayTimeZone));
        }

        // ---- the window (the only way to approve) ----

        public IList<SettingProposal> ForWindow() { return store.List("all").OrderByDescending(p => p.CreatedAt).Take(30).ToList(); }

        public SettingProposal Decide(string proposalId, bool approve)
        {
            var p = store.Decide(proposalId, approve);
            Save();
            ActivityLog.Add("BRIDGE", "You " + (approve ? "approved" : "rejected") + " the setting change " + p.Key + " → " + p.To + (approve ? " (applied the next time you run nt8bridge-apply with NinjaTrader closed)." : "."));
            return p;
        }

        public bool HasAllowList { get { return List() != null; } }

        private void Save()
        {
            try { store.Save(dir); }
            catch (Exception ex) { BridgeLog.Error("settings proposals save: " + ex.GetType().Name + ": " + ex.Message); }
        }
    }
}
