using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using AgentBridge.Core.Json;

namespace AgentBridge.Core.Telegram
{
    public sealed class NotifierLocation
    {
        public bool Ready { get; internal set; }
        public bool NodeReady { get; internal set; }
        public string NodePath { get; internal set; }
        public string MainPath { get; internal set; }
        public string NodeSource { get; internal set; }
        public string MainSource { get; internal set; }
        public string Reason { get; internal set; }
    }
    /// <summary>Injected filesystem/probes; no process execution or environment access in core.</summary>
    public static class NotifierLocator
    {
        public static NotifierLocation Locate(string directory, WindowSettings settings, string searchPath, string programFiles, string localData,
            Func<string, bool> exists, Func<string, string> readText, Func<string, string[], string> probe, string version)
        {
            var result = new NotifierLocation();
            try
            {
                var nodes = new List<KeyValuePair<string, string>>();
                if (settings.NodePath != null) nodes.Add(new KeyValuePair<string, string>(settings.NodePath, "Browse"));
                foreach (var folder in (searchPath ?? "").Split(Path.PathSeparator)) if (!string.IsNullOrWhiteSpace(folder)) nodes.Add(new KeyValuePair<string, string>(Path.Combine(folder.Trim('"'), "node.exe"), "PATH"));
                if (!string.IsNullOrEmpty(programFiles)) nodes.Add(new KeyValuePair<string, string>(Path.Combine(programFiles, "nodejs", "node.exe"), "Program Files"));
                if (!string.IsNullOrEmpty(localData)) nodes.Add(new KeyValuePair<string, string>(Path.Combine(localData, "Programs", "nodejs", "node.exe"), "Local AppData"));
                foreach (var item in nodes) if (WindowSettings.SafePath(item.Key) && exists(item.Key)) { result.NodePath = Path.GetFullPath(item.Key); result.NodeSource = item.Value; break; }
                if (result.NodePath == null) { result.Reason = "NODE_MISSING"; return result; }
                var nodeVersion = Regex.Match(probe(result.NodePath, new[] { "--version" }).Trim(), @"^v(\d+)\.\d+\.\d+(?:[-+][A-Za-z0-9.-]+)?$");
                int major;
                if (!nodeVersion.Success || !int.TryParse(nodeVersion.Groups[1].Value, out major) || major < 20) { result.Reason = "NODE_20_REQUIRED"; return result; }
                result.NodeReady = true; // Allow choosing Node before repairing a stale notifier.
                var mains = new List<KeyValuePair<string, string>>();
                if (settings.NotifierPath != null) mains.Add(new KeyValuePair<string, string>(settings.NotifierPath, "Browse"));
                var launch = Path.Combine(directory, "telegram-launch.json");
                if (exists(launch))
                {
                    try { mains.Add(new KeyValuePair<string, string>(BridgeJson.Parse(readText(launch)).GetString("main"), "Installer")); }
                    catch { /* A damaged hint cannot execute a relative or unvalidated path. Try the installed app. */ }
                }
                mains.Add(new KeyValuePair<string, string>(Path.Combine(directory, "app", "mcp-server", "dist", "telegram", "main.js"), "Release"));
                foreach (var item in mains) if (WindowSettings.SafePath(item.Key) && exists(item.Key)) { result.MainPath = Path.GetFullPath(item.Key); result.MainSource = item.Value; break; }
                if (result.MainPath == null) { result.Reason = "NOTIFIER_MISSING"; return result; }
                var handshake = BridgeJson.Parse(probe(result.NodePath, new[] { result.MainPath, "--version", "--json" }));
                if (handshake.GetInt("protocol") != 1 || !handshake.GetBool("telegram") || handshake.GetString("bridgeVersion") != version) { result.Reason = "UPDATE_NEEDED"; return result; }
                result.Ready = true; return result;
            }
            catch { result.Reason = "PROBE_FAILED"; return result; }
        }
    }
}
