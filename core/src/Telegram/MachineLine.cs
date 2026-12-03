using System;
using System.Linq;
using System.Text.RegularExpressions;
using AgentBridge.Core.Json;

namespace AgentBridge.Core.Telegram
{
    /// <summary>Local stdio protocol. Data is for explicit window fields only, never diagnostic logs.</summary>
    public sealed class MachineLine
    {
        public bool Valid { get; private set; }
        public bool Final { get; private set; }
        public bool Ok { get; private set; }
        public string Error { get; private set; }
        public JsonValue Data { get; private set; }
        private static readonly string[] Errors = { "LOCK_HELD", "INVALID_REQUEST", "UNKNOWN_FIELD", "UNKNOWN_COMMAND", "REQUEST_TOO_LARGE", "CANCELLED", "TIMEOUT", "INVALID_CONFIG", "CONFIG_MISSING", "TOKEN_REJECTED", "CHAT_MIGRATED", "DESTINATION_UNAVAILABLE", "TELEGRAM_UNAVAILABLE", "ACKNOWLEDGEMENT_REQUIRED", "INVALID_BOT" };

        public static string Request(JsonValue fields)
        {
            if (fields == null || fields.Kind != JsonKind.Object) throw new FormatException("Machine request must be an object.");
            var value = JsonValue.NewObject().Add("protocol", JsonValue.Number(1));
            foreach (var p in fields.Properties)
            {
                if (p.Key == "protocol") { if (p.Value.Kind != JsonKind.Number || p.Value.NumberValue != 1) throw new FormatException("Unsupported machine protocol."); }
                else value.Add(p.Key, p.Value);
            }
            var line = value.ToString();
            if (System.Text.Encoding.UTF8.GetByteCount(line) > 32768) throw new FormatException("Machine request too large.");
            return line;
        }

        public static MachineLine Parse(string line)
        {
            try
            {
                if (line == null || line.Length > 65536) return new MachineLine();
                var data = BridgeJson.Parse(line);
                if (data.Kind != JsonKind.Object || data.GetInt("protocol") != 1 || ContainsSecret(data)) return new MachineLine();
                var result = new MachineLine { Valid = true, Data = data };
                JsonValue item;
                if (data.TryGet("final", out item)) { if (item.Kind != JsonKind.Bool) return new MachineLine(); result.Final = item.BoolValue; }
                if (result.Final)
                {
                    result.Ok = data.GetBool("ok");
                    if (!result.Ok)
                    {
                        result.Error = data.GetString("error");
                        if (!Errors.Contains(result.Error)) return new MachineLine();
                    }
                }
                return result;
            }
            catch { return new MachineLine(); }
        }

        private static bool ContainsSecret(JsonValue value)
        {
            if (value.Kind == JsonKind.String) return Regex.IsMatch(value.StringValue, @"\b\d{6,}:[A-Za-z0-9:_-]{10,}");
            if (value.Kind == JsonKind.Object) return value.Properties.Any(p => p.Key.Equals("token", StringComparison.OrdinalIgnoreCase) || p.Key.Equals("botToken", StringComparison.OrdinalIgnoreCase) || ContainsSecret(p.Value));
            return value.Kind == JsonKind.Array && value.Items.Any(ContainsSecret);
        }
    }
}
