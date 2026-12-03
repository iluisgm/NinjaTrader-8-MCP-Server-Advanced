using System;
using System.IO;

namespace AgentBridge.Core.Config
{
    /// <summary>The bridge's own folder (API.md §8): NT8BRIDGE_DIR, else %LOCALAPPDATA%\NT8AgentBridge. Never inside NinjaTrader's folder.</summary>
    public static class DataDir
    {
        public const string EnvVar = "NT8BRIDGE_DIR";

        public static string Resolve()
        {
            var env = Environment.GetEnvironmentVariable(EnvVar);
            string dir = !string.IsNullOrWhiteSpace(env)
                ? env
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NT8AgentBridge");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }
}
