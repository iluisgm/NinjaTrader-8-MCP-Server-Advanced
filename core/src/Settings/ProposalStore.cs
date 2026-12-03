using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using AgentBridge.Core.Config;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using AgentBridge.Core.Wire;

namespace AgentBridge.Core.Settings
{
    /// <summary>One settings proposal (API.md §5.7).</summary>
    public sealed class SettingProposal
    {
        public const string Proposed = "proposed", Approved = "approved", Rejected = "rejected", Superseded = "superseded", Applied = "applied", Failed = "failed";

        public string ProposalId, Kind, Key, From, To, Reason, Status = Proposed, Error;
        public DateTimeOffset CreatedAt;
        public DateTimeOffset? DecidedAt, AppliedAt;

        public SettingProposal Clone() { return (SettingProposal)MemberwiseClone(); }

        public JsonValue ToJson(TimeZoneInfo tz)
        {
            return J.Obj()
                .Add("proposalId", J.S(ProposalId)).Add("kind", J.S(Kind)).Add("key", J.S(Key))
                .Add("from", J.S(From)).Add("to", J.S(To)).Add("reason", J.S(Reason)).Add("status", J.S(Status))
                .Add("createdAt", J.S(WireTime.Format(CreatedAt, tz)))
                .Add("decidedAt", J.S(DecidedAt.HasValue ? WireTime.Format(DecidedAt.Value, tz) : null))
                .Add("appliedAt", J.S(AppliedAt.HasValue ? WireTime.Format(AppliedAt.Value, tz) : null))
                .Add("error", J.S(Error));
        }

        internal JsonValue ToStore() { return ToJson(TimeZoneInfo.Utc); }

        internal static SettingProposal FromStore(JsonValue o)
        {
            o.EnsureOnly("proposalId", "kind", "key", "from", "to", "reason", "status", "createdAt", "decidedAt", "appliedAt", "error");
            Func<string, string> opt = k => o.Get(k).Kind == JsonKind.Null ? null : o.GetString(k);
            Func<string, DateTimeOffset?> time = k => o.Get(k).Kind == JsonKind.Null ? (DateTimeOffset?)null : DateTimeOffset.Parse(o.GetString(k), CultureInfo.InvariantCulture);
            var p = new SettingProposal
            {
                ProposalId = o.GetString("proposalId"), Kind = o.GetString("kind"), Key = o.GetString("key"), From = opt("from"), To = o.GetString("to"),
                Reason = opt("reason"), Status = o.GetString("status"), CreatedAt = time("createdAt").Value, DecidedAt = time("decidedAt"),
                AppliedAt = time("appliedAt"), Error = opt("error"),
            };
            if (Array.IndexOf(new[] { Proposed, Approved, Rejected, Superseded, Applied, Failed }, p.Status) < 0) throw new ArgumentException("bad status " + p.Status);
            return p;
        }
    }

    /// <summary>
    /// API.md §5.7 (T-056): the proposal store (<c>settings-proposals.json</c>). The agent only **proposes**; Approve and Reject
    /// are the trader's clicks in the window; <c>nt8bridge-apply</c> sets applied/failed offline with NinjaTrader closed.
    /// A newer proposal for the same key supersedes an older one that is still undecided.
    /// </summary>
    public sealed class ProposalStore
    {
        public const string FileName = "settings-proposals.json";
        public const int MaxReason = 500;
        public const int MaxOpen = 50;

        private readonly object _lock = new object();
        private readonly Func<DateTimeOffset> _clock;
        private readonly List<SettingProposal> _items = new List<SettingProposal>();
        private int _next = 1;

        public ProposalStore(Func<DateTimeOffset> clock = null) { _clock = clock ?? (() => DateTimeOffset.UtcNow); }

        /// <summary>POST /v1/settings/proposals: the value is checked against the allow-listed entry's type.</summary>
        public SettingProposal Propose(SettingsAllowList list, string key, string value, string reason, string currentValue)
        {
            if (list == null) throw new BridgeException(ErrorCode.Unsupported, "No settings allow-list yet: the trader picks which settings the agent may propose (T-055).", null);
            var e = list.Find(key);
            if (e == null) throw new BridgeException(ErrorCode.SettingNotAllowed, "'" + key + "' is not on the trader's settings allow-list. Call list_platform_settings.",
                JsonValue.NewObject().Add("key", JsonValue.String(key ?? "")));
            var to = e.Check(value);
            if (reason != null && reason.Length > MaxReason) throw BridgeException.InvalidField("reason", "reason must be at most " + MaxReason + " characters.");
            lock (_lock)
            {
                if (_items.Count(p => p.Status == SettingProposal.Proposed) >= MaxOpen)
                    throw new BridgeException(ErrorCode.LimitExceeded, "At most " + MaxOpen + " undecided proposals.", JsonValue.NewObject().Add("max", JsonValue.Number((long)MaxOpen)));
                var now = _clock();
                foreach (var old in _items.Where(p => p.Key == key && p.Status == SettingProposal.Proposed))
                {
                    old.Status = SettingProposal.Superseded;
                    old.DecidedAt = now;
                }
                var p2 = new SettingProposal
                {
                    ProposalId = "s_" + (_next++).ToString("D4", CultureInfo.InvariantCulture), Kind = e.Kind, Key = key,
                    From = currentValue, To = to, Reason = reason, CreatedAt = now,
                };
                _items.Add(p2);
                return p2.Clone();
            }
        }

        /// <summary>The trader's click in the window: proposed → approved | rejected. Anything else is refused.</summary>
        public SettingProposal Decide(string proposalId, bool approve)
        {
            lock (_lock)
            {
                var p = _items.FirstOrDefault(x => x.ProposalId == proposalId);
                if (p == null) throw new ArgumentException("no proposal " + proposalId);
                if (p.Status != SettingProposal.Proposed) throw new InvalidOperationException("Proposal " + proposalId + " is " + p.Status + ", not proposed.");
                p.Status = approve ? SettingProposal.Approved : SettingProposal.Rejected;
                p.DecidedAt = _clock();
                return p.Clone();
            }
        }

        /// <summary>GET /v1/settings/proposals?status=…; null or "all" lists every one.</summary>
        public IList<SettingProposal> List(string status)
        {
            if (status != null && status != "all" && Array.IndexOf(new[] { SettingProposal.Proposed, SettingProposal.Approved, SettingProposal.Rejected, SettingProposal.Superseded, SettingProposal.Applied, SettingProposal.Failed }, status) < 0)
                throw BridgeException.InvalidField("status", "status must be proposed, approved, rejected, superseded, applied, failed or all.");
            lock (_lock) return _items.Where(p => status == null || status == "all" || p.Status == status).Select(p => p.Clone()).ToList();
        }

        public string ToJson()
        {
            lock (_lock)
                return JsonWriter.Serialize(J.Obj().Add("version", J.I(1)).Add("next", J.I(_next)).Add("proposals", J.Arr(_items.Select(p => p.ToStore()))), true);
        }

        public static ProposalStore Parse(string text, Func<DateTimeOffset> clock = null)
        {
            var o = BridgeJson.Parse(text);
            if (o.Kind != JsonKind.Object) throw new ArgumentException("settings-proposals.json must be a JSON object");
            o.EnsureOnly("version", "next", "proposals");
            if (o.GetInt("version") != 1) throw new ArgumentException("unknown settings-proposals.json version");
            var s = new ProposalStore(clock) { _next = o.GetInt("next") };
            foreach (var item in o.Get("proposals").Items) s._items.Add(SettingProposal.FromStore(item));
            return s;
        }

        public void Save(string dir) { AtomicFile.WriteAllText(Path.Combine(dir, FileName), ToJson()); }
    }
}
