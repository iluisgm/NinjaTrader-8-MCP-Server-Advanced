using AgentBridge.Core.Json;

namespace AgentBridge.Core.Http
{
    /// <summary>A JSON response. Body is already-serialized JSON text.</summary>
    public sealed class HttpResponse
    {
        public int Status { get; set; }
        public string Body { get; set; }

        public HttpResponse(int status, string body) { Status = status; Body = body ?? ""; }

        /// <summary>Error envelope (API.md §3): {"ok":false,"error":{code,message,retryable[,details]}}.</summary>
        public static HttpResponse Error(int status, string code, string message, bool retryable, JsonValue details = null)
        {
            var w = new JsonWriter();
            w.BeginObject().Name("ok").Value(false).Name("error").BeginObject()
             .Name("code").Value(code).Name("message").Value(message).Name("retryable").Value(retryable);
            if (details != null) w.Name("details").Value(details);
            w.EndObject().EndObject();
            return new HttpResponse(status, w.ToString());
        }

        public static string ReasonPhrase(int status)
        {
            switch (status)
            {
                case 200: return "OK";
                case 400: return "Bad Request";
                case 401: return "Unauthorized";
                case 403: return "Forbidden";
                case 404: return "Not Found";
                case 409: return "Conflict";
                case 413: return "Payload Too Large";
                case 422: return "Unprocessable Entity";
                case 500: return "Internal Server Error";
                case 501: return "Not Implemented";
                case 503: return "Service Unavailable";
                case 504: return "Gateway Timeout";
                default: return "Status";
            }
        }
    }
}
