using System.IO;
using AgentBridge.Core.Json;

namespace AgentBridge.Core.Config
{
    /// <summary>session.json: how the MCP server finds and authenticates to the bridge (API.md §2.1, §8).</summary>
    public static class SessionFile
    {
        public const string FileName = "session.json";

        public static string PathIn(string dir) { return Path.Combine(dir, FileName); }

        public static void Write(string dir, int port, string token, int pid, string startedAt)
        {
            var v = JsonValue.NewObject()
                .Add("port", JsonValue.Number((long)port))
                .Add("token", JsonValue.String(token))
                .Add("pid", JsonValue.Number((long)pid))
                .Add("startedAt", JsonValue.String(startedAt))
                .Add("apiVersion", JsonValue.String(BridgeInfo.ApiVersion));
            AtomicFile.WriteAllText(PathIn(dir), JsonWriter.Serialize(v, true));
        }

        public static void Delete(string dir)
        {
            var p = PathIn(dir);
            if (File.Exists(p)) File.Delete(p);
        }
    }
}
