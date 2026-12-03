using System;
using System.Collections.Generic;
using System.Linq;
using AgentBridge.Core.Json;

namespace AgentBridge.Core.Http
{
    /// <summary>
    /// Maps "METHOD /template/{param}" to handlers that return the envelope's data. Handles errors (API.md §4):
    /// BridgeException → its code; JSON field/parse errors → INVALID_ARGUMENT; anything else → INTERNAL (logged).
    /// </summary>
    public sealed class Router
    {
        private sealed class Route
        {
            public string Method;
            public string Template;
            public string[] Segments;
            public int Literals;
            public Func<HttpRequest, JsonValue> Handler;
        }

        private readonly List<Route> _routes = new List<Route>();
        private readonly Func<string> _now;
        private readonly Action<string> _logError;

        /// <param name="now">Returns the current bridge time as wire text (API.md §3 Time).</param>
        /// <param name="logError">Receives error lines for the bridge log (never sent to the client).</param>
        public Router(Func<string> now, Action<string> logError)
        {
            _now = now ?? (() => DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz"));
            _logError = logError ?? (s => { });
        }

        public IList<string> RegisteredRoutes { get { return _routes.Select(r => r.Method + " " + r.Template).ToList(); } }

        public Router Add(string method, string template, Func<HttpRequest, JsonValue> handler)
        {
            if (handler == null) throw new ArgumentNullException("handler");
            if (_routes.Any(r => r.Method == method && r.Template == template)) throw new InvalidOperationException("Duplicate route " + method + " " + template);
            var segs = Split(template);
            _routes.Add(new Route
            {
                Method = method, Template = template, Segments = segs, Handler = handler,
                Literals = segs.Count(s => !IsParam(s))
            });
            return this;
        }

        public HttpResponse Handle(HttpRequest req)
        {
            Action<int> onRedaction = n => _logError("REDACTION HIT on " + req.Path + " (" + n + " values)");
            try
            {
                var path = Split(req.Path);
                Route best = null;
                Dictionary<string, string> bestParams = null;
                foreach (var r in _routes)
                {
                    if (r.Method != req.Method || r.Segments.Length != path.Length) continue;
                    var ps = new Dictionary<string, string>(StringComparer.Ordinal);
                    bool ok = true;
                    for (int i = 0; i < path.Length && ok; i++)
                    {
                        if (IsParam(r.Segments[i])) ps[r.Segments[i].Substring(1, r.Segments[i].Length - 2)] = Uri.UnescapeDataString(path[i]);
                        else ok = string.Equals(r.Segments[i], path[i], StringComparison.Ordinal);
                    }
                    if (ok && (best == null || r.Literals > best.Literals)) { best = r; bestParams = ps; }
                }
                if (best == null) return Envelope.Error(ErrorCode.NotFound, "No route " + req.Method + " " + req.Path + ".", null, onRedaction);
                req.PathParams.Clear();
                foreach (var kv in bestParams) req.PathParams[kv.Key] = kv.Value;
                var data = best.Handler(req);
                return Envelope.Success(data, _now(), onRedaction);
            }
            catch (BridgeException ex)
            {
                return Envelope.Error(ex.Error, ex.Message, ex.Details, onRedaction);
            }
            catch (JsonFieldException ex)
            {
                return Envelope.Error(ErrorCode.InvalidArgument, ex.Message, JsonValue.NewObject().Add("field", JsonValue.String(ex.Field)), onRedaction);
            }
            catch (JsonParseException ex)
            {
                return Envelope.Error(ErrorCode.InvalidArgument, "Body is not valid JSON: " + ex.Message, null, onRedaction);
            }
            catch (Exception ex)
            {
                _logError("INTERNAL on " + req.Method + " " + req.Path + ": " + ex);
                return Envelope.Error(ErrorCode.Internal, "Internal error. See the bridge log.", null, onRedaction);
            }
        }

        private static bool IsParam(string s) { return s.Length > 2 && s[0] == '{' && s[s.Length - 1] == '}'; }

        private static string[] Split(string path)
        {
            return (path ?? "").Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
        }
    }
}
