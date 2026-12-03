using System;
using System.Collections.Generic;

namespace AgentBridge.Core.Http
{
    /// <summary>One parsed HTTP/1.1 request (API.md §1).</summary>
    public sealed class HttpRequest
    {
        public string Method { get; set; }
        /// <summary>Raw path without the query string, still percent-encoded (the router decodes segments).</summary>
        public string Path { get; set; }
        public IDictionary<string, string> Query { get; private set; }
        public IDictionary<string, string> Headers { get; private set; }
        public string Body { get; set; }
        /// <summary>Filled by the router from template segments like {chartId}; values are decoded.</summary>
        public IDictionary<string, string> PathParams { get; private set; }

        public HttpRequest()
        {
            Query = new Dictionary<string, string>(StringComparer.Ordinal);
            Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            PathParams = new Dictionary<string, string>(StringComparer.Ordinal);
            Body = "";
        }

        public string Header(string name)
        {
            string v;
            return Headers.TryGetValue(name, out v) ? v : null;
        }

        public string QueryValue(string name)
        {
            string v;
            return Query.TryGetValue(name, out v) ? v : null;
        }

        /// <summary>Splits "/a/b?x=1&amp;y=2" into Path and Query (query values decoded, '+' = space).</summary>
        public void SetTarget(string target)
        {
            int q = target.IndexOf('?');
            Path = q < 0 ? target : target.Substring(0, q);
            Query.Clear();
            if (q < 0) return;
            foreach (var pair in target.Substring(q + 1).Split('&'))
            {
                if (pair.Length == 0) continue;
                int eq = pair.IndexOf('=');
                string k = Decode(eq < 0 ? pair : pair.Substring(0, eq));
                string v = eq < 0 ? "" : Decode(pair.Substring(eq + 1));
                Query[k] = v;
            }
        }

        private static string Decode(string s) { return Uri.UnescapeDataString(s.Replace('+', ' ')); }
    }
}
