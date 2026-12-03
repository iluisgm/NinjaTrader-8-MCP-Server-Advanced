using System;
using System.IO;
using System.Linq;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    /// <summary>
    /// GET /v1/templates/chart (API.md §5.6): the file names in NinjaTrader's chart-template folder, extension removed.
    /// Only names are read, never a file's contents (RULE 1, PROBES §P9).
    /// </summary>
    internal sealed class TemplatesHandler
    {
        public JsonValue Chart(HttpRequest req)
        {
            var names = JsonValue.NewArray();
            try
            {
                var dir = Path.Combine(global::NinjaTrader.Core.Globals.UserDataDir, "templates", "Chart");
                if (Directory.Exists(dir))
                    foreach (var n in Directory.GetFiles(dir, "*.xml").Select(Path.GetFileNameWithoutExtension)
                                 .OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                        names.Add(JsonValue.String(n));
            }
            catch (Exception ex)
            {
                BridgeLog.Error("chart templates: " + ex.GetType().Name);
            }
            return JsonValue.NewObject().Add("templates", names);
        }
    }
}
