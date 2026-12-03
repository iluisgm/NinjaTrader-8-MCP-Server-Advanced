using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AgentBridge.Core.Config;
using AgentBridge.Core.Json;
using AgentBridge.Core.Session;
using AgentBridge.Core.Wire;

namespace AgentBridge.Core.Risk
{
    /// <summary>What <see cref="DailyLossGuard.Update"/> tells the AddOn to do.</summary>
    public enum DailyLossDecision
    {
        /// <summary>Nothing to do (the guard is off, there is no limit, or room is left).</summary>
        None,
        /// <summary>D-068: the trader turned the guard off for an account that was blocked, so the block is lifted at once. Save the block file.</summary>
        Lifted,
        /// <summary>The loss just reached the limit: block, disarm, cancel and close (the AddOn's part, after G5), one alert.</summary>
        BlockNow,
        /// <summary>Already blocked this session: a position that appears is closed too (DESIGN §9.2 step 5).</summary>
        Blocked,
        /// <summary>The P&amp;L cannot be read: entries are refused and one alert is raised; nothing is closed.</summary>
        UnknownNow,
        /// <summary>Still unknown (the alert was raised already).</summary>
        Unknown,
    }

    /// <summary>Per account, as <c>dailyLoss</c> in /v1/status and get_open_risk (DESIGN §9.2).</summary>
    public sealed class DailyLossStatus
    {
        /// <summary>D-068: the trader's toggle for this account (on needs a limit). Off: no tracking, no block, no close.</summary>
        public bool Guard;
        public decimal? LimitUsd;
        public decimal? LossUsd;     // the session loss (0 when in profit); null when unknown
        public decimal? RoomUsd;     // limit − loss, at most the limit; null without a limit or when unknown
        public bool Blocked;
        public bool Unknown;
        public DateTimeOffset SessionStart;
        public DateTimeOffset? BlockedAt;

        /// <summary>One entry of <c>dailyLoss[]</c> in GET /v1/status (D-068): <c>{ account, guard: "on"|"off", status }</c>.</summary>
        public JsonValue EntryJson(string account, TimeZoneInfo tz)
        {
            return J.Obj().Add("account", J.S(account)).Add("guard", J.S(Guard ? "on" : "off")).Add("status", ToJson(tz));
        }

        public JsonValue ToJson(TimeZoneInfo tz)
        {
            return J.Obj()
                .Add("limitUsd", LimitUsd.HasValue ? J.N((double)LimitUsd.Value) : JsonValue.Null())
                .Add("lossUsd", LossUsd.HasValue ? J.N((double)LossUsd.Value) : JsonValue.Null())
                .Add("roomUsd", RoomUsd.HasValue ? J.N((double)RoomUsd.Value) : JsonValue.Null())
                .Add("blocked", J.B(Blocked))
                .Add("unknown", J.B(Unknown))
                .Add("sessionStart", J.S(WireTime.Format(SessionStart, tz)))
                .Add("blockedAt", J.S(BlockedAt.HasValue ? WireTime.Format(BlockedAt.Value, tz) : null));
        }
    }

    /// <summary>
    /// D-041, DESIGN §9.2 (T-120 core): the daily loss limit per account, when the trader has the guard on for it (D-068: off = the
    /// guard does nothing: no tracking, no block, no refusal, and an existing block is lifted). Pure logic: the AddOn feeds the account's session
    /// realized and unrealized P&amp;L and does the closing (an order feature: after G5, Sim first). The loss is
    /// −(realized + unrealized) for the session (18:00–16:00 New York, <see cref="BridgeConfig"/>); profits give room back
    /// up to the full limit. Reaching the limit **latches a block until the next session**; raising or removing the limit
    /// does not lift it. Unknown P&amp;L refuses entries and closes nothing. The block survives a restart (<see cref="ToJson"/>).
    /// The agent can read the status; nothing here can be changed through the API.
    /// </summary>
    public sealed class DailyLossGuard
    {
        public const string FileName = "dailyloss.json";

        private sealed class AccountState
        {
            public DateTimeOffset SessionStart;
            public decimal? Loss;
            public bool Unknown;
            public bool UnknownAlerted;
            public DateTimeOffset? BlockedAt;
        }

        private readonly object _lock = new object();
        private readonly Func<string, decimal?> _limitFor;
        private readonly Func<string, bool> _enabledFor;
        private readonly BridgeConfig _config;
        private readonly Func<DateTimeOffset> _clock;
        private readonly Dictionary<string, AccountState> _accounts = new Dictionary<string, AccountState>(StringComparer.Ordinal);

        /// <param name="limitFor">The trader's limit for an account (Settings → Daily loss), or null for none.</param>
        /// <param name="config">Session window.</param>
        /// <param name="clock">For tests.</param>
        /// <param name="enabledFor">D-068: is the guard on for an account? Null = on wherever there is a limit (the behavior before the toggle).</param>
        public DailyLossGuard(Func<string, decimal?> limitFor, BridgeConfig config = null, Func<DateTimeOffset> clock = null, Func<string, bool> enabledFor = null)
        {
            if (limitFor == null) throw new ArgumentNullException("limitFor");
            _limitFor = limitFor;
            _enabledFor = enabledFor ?? (a => true);
            _config = config ?? BridgeConfig.Defaults();
            _clock = clock ?? (() => DateTimeOffset.UtcNow);
        }

        /// <summary>The start of the session that contains <paramref name="now"/>: the latest 18:00 New York at or before it.</summary>
        public DateTimeOffset SessionStart(DateTimeOffset now)
        {
            var s = SessionClock.NextCutoff(now.AddHours(-50), _config.NoTradeTo, _config.SessionTimeZone);
            for (int i = 0; i < 4; i++)
            {
                var n = SessionClock.NextCutoff(s, _config.NoTradeTo, _config.SessionTimeZone);
                if (n > now) break;
                s = n;
            }
            return s;
        }

        /// <summary>
        /// A new reading of the account's session P&amp;L (null = cannot be read). Returns what the AddOn must do.
        /// BlockNow is returned once per session; later readings while blocked return Blocked.
        /// </summary>
        public DailyLossDecision Update(string account, double? sessionRealized, double? unrealized)
        {
            if (account == null) throw new ArgumentNullException("account");
            lock (_lock)
            {
                var s = State(account);
                if (!_enabledFor(account))
                {
                    // D-068: the guard is off. Nothing is tracked, and a block the trader had is lifted (his own act).
                    bool wasBlocked = s.BlockedAt.HasValue;
                    s.BlockedAt = null; s.Unknown = false; s.UnknownAlerted = false; s.Loss = null;
                    return wasBlocked ? DailyLossDecision.Lifted : DailyLossDecision.None;
                }
                if (s.BlockedAt.HasValue) return DailyLossDecision.Blocked;
                var limit = _limitFor(account);
                // No limit: nothing to guard, nothing to alert. An invalid limit (≤ 0, e.g. a hand-edited file) never
                // blocks or closes anything; CanRisk refuses entries on it.
                if (!limit.HasValue || limit.Value <= 0m) { s.Unknown = false; s.Loss = null; return DailyLossDecision.None; }
                if (!Finite(sessionRealized) || !Finite(unrealized))
                {
                    s.Unknown = true;
                    s.Loss = null;
                    if (s.UnknownAlerted) return DailyLossDecision.Unknown;
                    s.UnknownAlerted = true;
                    return DailyLossDecision.UnknownNow;
                }
                s.Unknown = false;
                s.UnknownAlerted = false;
                var pnl = (decimal)sessionRealized.Value + (decimal)unrealized.Value;
                s.Loss = Math.Max(0m, -pnl);
                if (s.Loss.Value >= limit.Value)
                {
                    s.BlockedAt = _clock();
                    return DailyLossDecision.BlockNow;
                }
                return DailyLossDecision.None;
            }
        }

        /// <summary>
        /// A8 (Arm) / T16 (trigger): may a plan risking <paramref name="riskUsd"/> go on this account? Blocked or unknown → no;
        /// no limit → yes; otherwise the risk must fit in the room left (equal is allowed).
        /// </summary>
        public bool CanRisk(string account, decimal riskUsd, out string reason)
        {
            lock (_lock)
            {
                var s = State(account);
                reason = null;
                if (!_enabledFor(account)) return true;   // D-068: the guard is off: no room check, even with a block on file
                if (s.BlockedAt.HasValue) { reason = "The account reached its daily loss limit; it is blocked until the next session (18:00 New York)."; return false; }
                var limit = _limitFor(account);
                if (!limit.HasValue) return true;
                if (limit.Value <= 0m) { reason = "The account's daily loss limit is not a valid amount; fix it in Settings → Risk."; return false; }
                if (s.Unknown || !s.Loss.HasValue) { reason = "The account's session P&L cannot be read, so its daily loss limit cannot be checked."; return false; }
                var room = limit.Value - s.Loss.Value;
                if (riskUsd <= room) return true;
                reason = "The plan risks " + riskUsd.ToString("0.##", CultureInfo.InvariantCulture) + " USD; " + room.ToString("0.##", CultureInfo.InvariantCulture) + " USD of the daily loss limit is left.";
                return false;
            }
        }

        public DailyLossStatus Status(string account)
        {
            lock (_lock)
            {
                var s = State(account);
                var limit = _limitFor(account);
                if (!_enabledFor(account))
                    return new DailyLossStatus { Guard = false, LimitUsd = limit, SessionStart = s.SessionStart };   // D-068: off: nothing is tracked
                return new DailyLossStatus
                {
                    Guard = true,
                    LimitUsd = limit,
                    LossUsd = s.Loss,
                    RoomUsd = limit.HasValue && s.Loss.HasValue && !s.BlockedAt.HasValue ? Math.Max(0m, limit.Value - s.Loss.Value) : (limit.HasValue && s.BlockedAt.HasValue ? 0m : (decimal?)null),
                    Blocked = s.BlockedAt.HasValue,
                    Unknown = s.Unknown,
                    SessionStart = s.SessionStart,
                    BlockedAt = s.BlockedAt,
                };
            }
        }

        public bool IsBlocked(string account) { lock (_lock) return _enabledFor(account) && State(account).BlockedAt.HasValue; }

        /// <summary>Call under _lock. A new session clears the state (and the block) of an account.</summary>
        private AccountState State(string account)
        {
            var start = SessionStart(_clock());
            AccountState s;
            if (!_accounts.TryGetValue(account, out s) || s.SessionStart != start)
            {
                s = new AccountState { SessionStart = start };
                _accounts[account] = s;
            }
            return s;
        }

        private static bool Finite(double? v) { return v.HasValue && !double.IsNaN(v.Value) && !double.IsInfinity(v.Value); }

        // ---- persistence: only blocks (a restart inside the session keeps the account blocked) ----

        public string ToJson()
        {
            lock (_lock)
            {
                var blocks = JsonValue.NewArray();
                foreach (var kv in _accounts.Where(k => k.Value.BlockedAt.HasValue).OrderBy(k => k.Key, StringComparer.Ordinal))
                    blocks.Add(J.Obj().Add("account", J.S(kv.Key))
                        .Add("sessionStart", J.S(Utc(kv.Value.SessionStart)))
                        .Add("blockedAt", J.S(Utc(kv.Value.BlockedAt.Value))));
                return JsonWriter.Serialize(J.Obj().Add("version", J.I(1)).Add("blocks", blocks), true);
            }
        }

        /// <summary>Restores the blocks of the current session; older ones are dropped (a new session has begun).</summary>
        public void LoadJson(string text)
        {
            var o = BridgeJson.Parse(text);
            if (o.Kind != JsonKind.Object) throw new ArgumentException("dailyloss.json must be a JSON object");
            o.EnsureOnly("version", "blocks");
            if (o.GetInt("version") != 1) throw new ArgumentException("unknown dailyloss.json version");
            lock (_lock)
            {
                var now = SessionStart(_clock());
                foreach (var b in o.Get("blocks").Items)
                {
                    b.EnsureOnly("account", "sessionStart", "blockedAt");
                    var start = Parse(b.GetString("sessionStart"));
                    if (start != now) continue;
                    _accounts[b.GetString("account")] = new AccountState { SessionStart = start, BlockedAt = Parse(b.GetString("blockedAt")) };
                }
            }
        }

        private static string Utc(DateTimeOffset t) { return t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture); }
        private static DateTimeOffset Parse(string s) { return DateTimeOffset.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal); }
    }
}
