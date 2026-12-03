using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using AgentBridge.Core.Json;

namespace AgentBridge.Core.Telegram
{
    /// <summary>Strict required fields, tolerant extra fields. Invalid/stale is never a running guarantee.</summary>
    public sealed class TelegramStatus
    {
        public bool Valid { get; private set; }
        public int Pid { get; private set; }
        public DateTimeOffset StartedAt { get; private set; }
        public DateTimeOffset UpdatedAt { get; private set; }
        public DateTimeOffset? LastSendOkAt { get; private set; }
        public string Phase { get; private set; }
        public string Bridge { get; private set; }
        public string Delivery { get; private set; }
        public string DisabledReason { get; private set; }
        public string Mode { get; private set; }
        public string BotUsername { get; private set; }
        public int QueuedText { get; private set; }
        public int QueuedPictures { get; private set; }
        public bool CommandsEnabled { get; private set; }
        public bool AiEnabled { get; private set; }
        public double DailyTokens { get; private set; }
        public double DailyCap { get; private set; }
        public double MonthlyUsd { get; private set; }
        public double MonthlyCap { get; private set; }

        public bool Stale(DateTimeOffset now) { return !Valid || now - UpdatedAt > TimeSpan.FromSeconds(15) || UpdatedAt - now > TimeSpan.FromSeconds(30); }
        private static string Choice(JsonValue value, string key, params string[] choices)
        {
            var text = value.GetString(key); if (!choices.Contains(text)) throw new FormatException("Invalid status enum."); return text;
        }
        private static double Count(JsonValue value, string key, bool integer = true)
        {
            var n = value.GetDouble(key);
            if (n < 0 || n > 9007199254740991d || (integer && Math.Floor(n) != n)) throw new FormatException("Invalid status count.");
            return n;
        }
        private static DateTimeOffset Time(string text)
        {
            DateTimeOffset time;
            if (!Regex.IsMatch(text, @"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d{1,7})?(?:Z|[+-]\d{2}:\d{2})$") || !DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out time)) throw new FormatException("Invalid status timestamp.");
            return time;
        }
        public static TelegramStatus Parse(string text)
        {
            try
            {
                var v = BridgeJson.Parse(text);
                if (v.GetInt("protocol") != 1) return new TelegramStatus();
                var s = new TelegramStatus { Pid = v.GetInt("pid"), StartedAt = Time(v.GetString("startedAt")), UpdatedAt = Time(v.GetString("updatedAt")),
                    Phase = Choice(v, "phase", "starting", "running", "degraded", "stopping"), Bridge = Choice(v, "bridge", "connected", "unreachable", "agent-off", "restarted"),
                    Delivery = Choice(v, "delivery", "ok", "retrying", "disabled"), Mode = Choice(v, "mode", "private", "group", "topic"), CommandsEnabled = v.GetBool("commandsEnabled") };
                if (s.Pid <= 0 || s.UpdatedAt < s.StartedAt) return new TelegramStatus();
                var reason = v.Get("disabledReason");
                s.DisabledReason = reason.Kind == JsonKind.Null ? null : Choice(v, "disabledReason", "TOKEN_REJECTED", "DESTINATION_UNAVAILABLE", "CHAT_MIGRATED");
                if ((s.Delivery == "disabled") != (s.DisabledReason != null)) return new TelegramStatus();
                var username = v.Get("botUsername");
                s.BotUsername = username.Kind == JsonKind.Null ? null : v.GetString("botUsername");
                if (s.BotUsername != null && !Regex.IsMatch(s.BotUsername, @"^[A-Za-z0-9_]{5,32}$")) return new TelegramStatus();
                var last = v.Get("lastSendOkAt"); s.LastSendOkAt = last.Kind == JsonKind.Null ? (DateTimeOffset?)null : Time(v.GetString("lastSendOkAt"));
                var q = v.Get("queue"); s.QueuedText = q.GetInt("text"); s.QueuedPictures = q.GetInt("pictures");
                if (s.QueuedText < 0 || s.QueuedPictures < 0) return new TelegramStatus();
                var ai = v.Get("ai"); s.AiEnabled = ai.GetBool("enabled"); s.DailyTokens = Count(ai, "dailyTokens"); s.DailyCap = Count(ai, "dailyCap");
                s.MonthlyUsd = Count(ai, "monthlyUsd", false); s.MonthlyCap = Count(ai, "monthlyCap", false);
                if (s.DailyCap <= 0 || s.MonthlyCap <= 0) return new TelegramStatus();
                s.Valid = true; return s;
            }
            catch { return new TelegramStatus(); }
        }
    }
}
