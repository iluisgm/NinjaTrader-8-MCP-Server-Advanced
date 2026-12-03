using System;
using AgentBridge.Core.Json;

namespace AgentBridge.Core.Http
{
    /// <summary>An expected error that becomes an error envelope (API.md §3–4).</summary>
    public sealed class BridgeException : Exception
    {
        public ErrorCode Error { get; private set; }
        public JsonValue Details { get; private set; }

        public BridgeException(ErrorCode error, string message, JsonValue details = null) : base(message)
        {
            Error = error;
            Details = details;
        }

        public static BridgeException InvalidField(string field, string message)
        {
            return new BridgeException(ErrorCode.InvalidArgument, message, JsonValue.NewObject().Add("field", JsonValue.String(field)));
        }
    }
}
