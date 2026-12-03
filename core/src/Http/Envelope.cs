using System;
using AgentBridge.Core.Json;
using AgentBridge.Core.Redaction;

namespace AgentBridge.Core.Http
{
    /// <summary>Builds success and error envelopes. Every body goes through the Redactor (API.md §3, §7.2).</summary>
    public static class Envelope
    {
        /// <summary>{"ok":true,"data":…,"meta":{"bridgeTime","apiVersion"[,"redacted"]}}. <paramref name="onRedaction"/> gets the hit count.</summary>
        public static HttpResponse Success(JsonValue data, string bridgeTime, Action<int> onRedaction)
        {
            int count;
            var clean = Redactor.Scrub(data ?? JsonValue.Null(), out count);
            var meta = JsonValue.NewObject()
                .Add("bridgeTime", JsonValue.String(bridgeTime))
                .Add("apiVersion", JsonValue.String(BridgeInfo.ApiVersion));
            if (count > 0)
            {
                meta.Add("redacted", JsonValue.Number((long)count));
                if (onRedaction != null) onRedaction(count);
            }
            var env = JsonValue.NewObject().Add("ok", JsonValue.Bool(true)).Add("data", clean).Add("meta", meta);
            return new HttpResponse(200, env.ToString());
        }

        public static HttpResponse Error(ErrorCode code, string message, JsonValue details, Action<int> onRedaction)
        {
            JsonValue clean = null;
            if (details != null)
            {
                int count;
                clean = Redactor.Scrub(details, out count);
                if (count > 0 && onRedaction != null) onRedaction(count);
            }
            return HttpResponse.Error(code.Status, code.Code, message, code.Retryable, clean);
        }
    }
}
