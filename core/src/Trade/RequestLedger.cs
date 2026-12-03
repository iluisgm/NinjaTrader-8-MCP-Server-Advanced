using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using AgentBridge.Core.Config;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using AgentBridge.Core.Wire;

namespace AgentBridge.Core.Trade
{
    /// <summary>One request in the ledger (spec §2.1, API.md §8 <c>actions.json</c>).</summary>
    public sealed class LedgerRow
    {
        public string RequestId, ActionId, Tool, BodyHash;
        public string State = ActionState.Requested;
        public string Sent = SentState.No;
        /// <summary>Pinned once something reached the platform (sent yes or maybe): from then on the stored answer is the answer.</summary>
        public bool Pinned;
        public ActionResult Result;
        public DateTimeOffset CreatedAt, UpdatedAt;
        /// <summary>A call with this id is being worked on right now (memory only).</summary>
        internal bool Active;

        public LedgerRow Clone()
        {
            var c = (LedgerRow)MemberwiseClone();
            c.Result = Result != null ? Result.Clone() : null;
            return c;
        }
    }

    public enum LedgerKind
    {
        /// <summary>A new call: go through the gate and, when allowed, send.</summary>
        New,
        /// <summary>The same id and the same body: answer with <see cref="LedgerBegin.Row"/>'s stored result, <c>replayed: true</c>, do nothing.</summary>
        Replay,
    }

    public sealed class LedgerBegin
    {
        public LedgerKind Kind;
        public LedgerRow Row;
    }

    /// <summary>
    /// The request ledger (spec §2.1, D-064): what makes a retry safe. The caller supplies the requestId (never generated here).
    /// <list type="bullet">
    /// <item>Same id and same canonical body: the stored result with <c>replayed: true</c>, no new action, also while the first call is
    /// still working (it answers what the row says so far).</item>
    /// <item>Same id and another body or tool: <c>409 REQUEST_ID_REUSED</c>, nothing done, unless the row was never pinned.</item>
    /// <item>A refusal before anything was sent is not pinned: the same id is judged afresh next time (A-15, so a corrected entry can be resent).</item>
    /// <item>After a restart every row still requested, accepted or pending becomes unknown BRIDGE_RESTARTED: a replay then returns that, never a second execution.</item>
    /// </list>
    /// Kept 48 hours or 5000 rows, in <c>actions.json</c>. Thread-safe. After <see cref="Stop"/> nothing is written (an F5 recompile hands the file to the new bridge).
    /// </summary>
    public sealed class RequestLedger
    {
        public const string FileName = "actions.json";
        public static readonly TimeSpan Retention = TimeSpan.FromHours(48);
        public const int MaxRows = 5000;
        public const string RestartedCode = "BRIDGE_RESTARTED";

        private readonly object _lock = new object();
        private readonly string _path;
        private readonly Func<DateTimeOffset> _clock;
        private readonly Dictionary<string, LedgerRow> _rows = new Dictionary<string, LedgerRow>(StringComparer.Ordinal);
        private readonly LinkedList<string> _order = new LinkedList<string>();
        private int _seq;
        private volatile bool _stopped;

        /// <summary>Receives a line when the file cannot be written; the ledger still works in memory.</summary>
        public Action<string> LogError;

        public RequestLedger(string path = null, Func<DateTimeOffset> clock = null)
        {
            _path = path;
            _clock = clock ?? (() => DateTimeOffset.UtcNow);
        }

        public static RequestLedger InMemory(Func<DateTimeOffset> clock = null) { return new RequestLedger(null, clock); }

        /// <summary>Loads dir\actions.json (missing → empty). An unreadable file is renamed aside and the ledger starts empty (warning set).</summary>
        public static RequestLedger Load(string dir, out string warning, Func<DateTimeOffset> clock = null)
        {
            warning = null;
            var path = Path.Combine(dir, FileName);
            var l = new RequestLedger(path, clock);
            if (!File.Exists(path)) return l;
            try { l.ReadFrom(BridgeJson.Parse(File.ReadAllText(path))); }
            catch (Exception ex)
            {
                var stamp = DateTime.Now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
                var corrupt = Path.Combine(dir, "actions.corrupt-" + stamp + ".json");
                try { File.Move(path, corrupt); } catch (Exception) { }
                warning = FileName + " could not be read (" + ex.GetType().Name + "): it was set aside as " + Path.GetFileName(corrupt)
                          + " and the request ledger starts empty, so an old requestId is not remembered.";
                l = new RequestLedger(path, clock);
            }
            return l;
        }

        /// <summary>After this, nothing is written (a stopped bridge; the new one owns the file).</summary>
        public void Stop() { _stopped = true; }

        public int Count { get { lock (_lock) return _rows.Count; } }

        public LedgerRow Find(string requestId)
        {
            if (requestId == null) return null;
            lock (_lock)
            {
                LedgerRow r;
                return _rows.TryGetValue(requestId, out r) ? r.Clone() : null;
            }
        }

        public IList<LedgerRow> All()
        {
            lock (_lock) return _order.Select(id => _rows[id].Clone()).ToList();
        }

        /// <summary>The next bridge counter, like p_0001 (t_ keeps it apart from the alert ids a_).</summary>
        private string NextActionId() { return "t_" + (++_seq).ToString("0000", CultureInfo.InvariantCulture); }

        /// <summary>
        /// Starts a call with this id. A pinned row with the same tool and body → <see cref="LedgerKind.Replay"/>; with another tool or
        /// body → REQUEST_ID_REUSED. A row that was never pinned is replaced (its refusal is not remembered), unless a call with that id is
        /// still being worked on: then it is a replay of that call (same body) or a reuse (another body).
        /// </summary>
        public LedgerBegin Begin(string requestId, string tool, string bodyHash)
        {
            if (string.IsNullOrEmpty(requestId)) throw new ArgumentException("requestId");
            lock (_lock)
            {
                Prune();
                LedgerRow old;
                if (_rows.TryGetValue(requestId, out old) && (old.Pinned || old.Active))
                {
                    if (old.Tool != tool || old.BodyHash != bodyHash)
                        throw new BridgeException(ErrorCode.RequestIdReused,
                            "requestId " + requestId + " was already used for another request (" + old.Tool + "). Nothing was done. Use a new requestId for a new instruction.",
                            J.Obj().Add("requestId", J.S(requestId)).Add("actionId", J.S(old.ActionId)).Add("tool", J.S(old.Tool)));
                    var copy = old.Clone();
                    if (copy.Result == null)   // the first call has not written anything yet: it is "requested"
                        copy.Result = new ActionResult { RequestId = requestId, ActionId = old.ActionId, Action = tool, State = ActionState.Requested, Sent = SentState.No, ObservedAt = _clock() };
                    return new LedgerBegin { Kind = LedgerKind.Replay, Row = copy };
                }
                var now = _clock();
                var row = new LedgerRow { RequestId = requestId, ActionId = NextActionId(), Tool = tool, BodyHash = bodyHash, CreatedAt = now, UpdatedAt = now, Active = true };
                Put(row);
                return new LedgerBegin { Kind = LedgerKind.New, Row = row.Clone() };
            }
        }

        /// <summary>
        /// Writes the row's state from a result (the final answer of a call, or a later transition of work that went on after its wait
        /// budget). Pins the row once something was sent. Returns the stored result, or null when the row is gone.
        /// </summary>
        public ActionResult Record(ActionResult result)
        {
            if (result == null) throw new ArgumentNullException("result");
            lock (_lock)
            {
                LedgerRow row;
                if (!_rows.TryGetValue(result.RequestId, out row)) return null;
                // A restart already made this row unknown: a later settle of the old work must not undo that.
                if (row.State == ActionState.Unknown && row.Result != null && row.Result.Reason != null && row.Result.Reason.Code == RestartedCode && result.State != ActionState.Unknown)
                    return row.Result.Clone();
                row.State = result.State;
                row.Sent = result.Sent;
                row.Result = result.Clone();
                row.UpdatedAt = _clock();
                row.Active = false;
                if (result.Sent != SentState.No) row.Pinned = true;
                Save();
                return row.Result.Clone();
            }
        }

        /// <summary>A call ended without a result (it threw before it could record one): the row is released so the id is judged afresh.</summary>
        public void Release(string requestId)
        {
            lock (_lock)
            {
                LedgerRow row;
                if (_rows.TryGetValue(requestId, out row)) row.Active = false;
            }
        }

        /// <summary>
        /// At start: every row still requested, accepted or pending that reached the platform becomes unknown BRIDGE_RESTARTED (sent
        /// maybe), pinned; a row that never sent anything is dropped. Returns how many became unknown.
        /// </summary>
        public int MarkRestart()
        {
            lock (_lock)
            {
                int n = 0;
                foreach (var row in _rows.Values.ToList())
                {
                    if (!ActionState.InFlight(row.State)) continue;
                    if (row.Result == null || row.Sent == SentState.No) { Remove(row.RequestId); continue; }
                    n++;
                    row.State = ActionState.Unknown;
                    row.Sent = SentState.Maybe;
                    row.Pinned = true;
                    row.UpdatedAt = _clock();
                    row.Result.State = ActionState.Unknown;
                    row.Result.Sent = SentState.Maybe;
                    row.Result.Reason = new ActionReason(RestartedCode, "The bridge restarted while this was in flight. Read positions and orders, then say what you found. Do not send it again with a new id.");
                    row.Result.ObservedAt = row.UpdatedAt;
                }
                if (n > 0 || _rows.Count > 0) Save();
                return n;
            }
        }

        // ---- the body hash ----

        /// <summary>
        /// The canonical hash of a request body: keys sorted at every depth, no whitespace, the requestId itself left out. The same
        /// request spelled with its keys in another order, or with the id changed, hashes the same.
        /// </summary>
        public static string BodyHash(JsonValue body)
        {
            var text = body != null && body.Kind == JsonKind.Object ? Canonical(Without(body, "requestId")) : Canonical(body);
            using (var sha = SHA256.Create())
            {
                var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(text));
                var sb = new StringBuilder();
                for (int i = 0; i < 8; i++) sb.Append(bytes[i].ToString("x2", CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }

        private static JsonValue Without(JsonValue o, string key)
        {
            var c = JsonValue.NewObject();
            foreach (var kv in o.Properties) if (kv.Key != key) c.Add(kv.Key, kv.Value);
            return c;
        }

        private static string Canonical(JsonValue v)
        {
            if (v == null) return "null";
            switch (v.Kind)
            {
                case JsonKind.Object:
                    return "{" + string.Join(",", v.Properties.OrderBy(p => p.Key, StringComparer.Ordinal)
                        .Select(p => JsonWriter.Serialize(JsonValue.String(p.Key), false) + ":" + Canonical(p.Value))) + "}";
                case JsonKind.Array:
                    return "[" + string.Join(",", v.Items.Select(Canonical)) + "]";
                default:
                    return JsonWriter.Serialize(v, false);
            }
        }

        // ---- storage ----

        private void Put(LedgerRow row)
        {
            if (_rows.ContainsKey(row.RequestId)) Remove(row.RequestId);
            _rows[row.RequestId] = row;
            _order.AddLast(row.RequestId);
        }

        private void Remove(string requestId)
        {
            _rows.Remove(requestId);
            _order.Remove(requestId);
        }

        /// <summary>Call under the lock: rows older than 48 h go, then the oldest while the ledger is full.</summary>
        private void Prune()
        {
            var cutoff = _clock() - Retention;
            foreach (var id in _order.ToList())
            {
                var r = _rows[id];
                if (!r.Active && r.UpdatedAt < cutoff) Remove(id);
            }
            while (_rows.Count >= MaxRows && _order.First != null) Remove(_order.First.Value);
        }

        private void ReadFrom(JsonValue o)
        {
            if (o.Kind != JsonKind.Object) throw new ArgumentException("actions.json must be a JSON object");
            o.EnsureOnly("version", "rows");
            if (o.GetInt("version") != 1) throw new ArgumentException("unknown actions.json version");
            foreach (var j in o.Get("rows").Items)
            {
                j.EnsureOnly("requestId", "actionId", "tool", "canonicalBodyHash", "state", "sent", "pinned", "result", "createdAt", "updatedAt");
                var row = new LedgerRow
                {
                    RequestId = j.GetString("requestId"), ActionId = j.GetString("actionId"), Tool = j.GetString("tool"), BodyHash = j.GetString("canonicalBodyHash"),
                    State = j.GetString("state"), Sent = j.GetString("sent"), Pinned = j.GetBool("pinned"),
                    Result = j.Get("result").Kind == JsonKind.Null ? null : ActionResult.FromStore(j.Get("result")),
                    CreatedAt = Parse(j.GetString("createdAt")), UpdatedAt = Parse(j.GetString("updatedAt")),
                };
                if (!ActionState.All.Contains(row.State)) throw new ArgumentException("bad state " + row.State);
                Put(row);
                int n;
                if (row.ActionId.StartsWith("t_", StringComparison.Ordinal) && int.TryParse(row.ActionId.Substring(2), NumberStyles.None, CultureInfo.InvariantCulture, out n) && n > _seq) _seq = n;
            }
        }

        private static DateTimeOffset Parse(string s) { return DateTimeOffset.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal); }

        private static string Utc(DateTimeOffset t) { return t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture); }

        public string ToJson()
        {
            lock (_lock) return Serialize();
        }

        private string Serialize()
        {
            var rows = JsonValue.NewArray();
            foreach (var id in _order)
            {
                var r = _rows[id];
                if (r.Result == null && !r.Pinned) continue;   // a call that wrote nothing yet leaves no trace
                rows.Add(J.Obj().Add("requestId", J.S(r.RequestId)).Add("actionId", J.S(r.ActionId)).Add("tool", J.S(r.Tool))
                    .Add("canonicalBodyHash", J.S(r.BodyHash)).Add("state", J.S(r.State)).Add("sent", J.S(r.Sent)).Add("pinned", J.B(r.Pinned))
                    .Add("result", r.Result != null ? r.Result.ToStore() : JsonValue.Null())
                    .Add("createdAt", J.S(Utc(r.CreatedAt))).Add("updatedAt", J.S(Utc(r.UpdatedAt))));
            }
            return JsonWriter.Serialize(J.Obj().Add("version", J.I(1)).Add("rows", rows), true);
        }

        /// <summary>Call under the lock. A write error is logged, not thrown: the ledger keeps working in memory.</summary>
        private void Save()
        {
            if (_path == null || _stopped) return;
            try { AtomicFile.WriteAllText(_path, Serialize()); }
            catch (Exception ex)
            {
                var log = LogError;
                if (log != null) log(FileName + " not saved: " + ex.GetType().Name + ": " + ex.Message);
            }
        }
    }
}
