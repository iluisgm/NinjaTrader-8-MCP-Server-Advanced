using System;
using System.IO;
using AgentBridge.Core.Config;
using AgentBridge.Core.Json;

namespace AgentBridge.Core.Telegram
{
    /// <summary>Window-only switches/paths. Never holds, parses or serializes a bot token.</summary>
    public sealed class WindowSettings
    {
        public const string FileName = "telegram-window.json";
        public bool Enabled { get; set; }
        public string NodePath { get; set; }
        public string NotifierPath { get; set; }

        public static bool SafePath(string path)
        {
            if (path == null || path.IndexOf('"') >= 0 || path.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0) return false;
            try
            {
                if (!Path.IsPathRooted(path)) return false;
                var root = Path.GetPathRoot(path);
                return Path.DirectorySeparatorChar != '\\' || root.Length >= 3 || root.StartsWith(@"\\", StringComparison.Ordinal);
            }
            catch { return false; }
        }
        private static string PathField(JsonValue value, string key)
        {
            var field = value.Get(key); if (field.Kind == JsonKind.Null) return null;
            if (field.Kind != JsonKind.String || !SafePath(field.StringValue)) throw new FormatException("Invalid program path.");
            return Path.GetFullPath(field.StringValue);
        }
        private static WindowSettings Read(string text)
        {
            var v = BridgeJson.Parse(text); if (v.GetInt("version") != 1) throw new FormatException("Unsupported window settings.");
            return new WindowSettings { Enabled = v.GetBool("enabled"), NodePath = PathField(v, "nodePath"), NotifierPath = PathField(v, "notifierPath") };
        }
        public static WindowSettings Parse(string text) { try { return Read(text); } catch { return new WindowSettings(); } }
        public static WindowSettings Load(string directory, out string warning)
        {
            warning = null; var path = Path.Combine(directory, FileName);
            if (!File.Exists(path)) return new WindowSettings();
            try { return Read(File.ReadAllText(path)); }
            catch (Exception ex) { warning = "Telegram settings unavailable (" + ex.GetType().Name + "). Telegram stays OFF."; return new WindowSettings(); }
        }
        public void Save(string directory)
        {
            var json = JsonValue.NewObject().Add("version", JsonValue.Number(1)).Add("enabled", JsonValue.Bool(Enabled))
                .Add("nodePath", JsonValue.String(NodePath)).Add("notifierPath", JsonValue.String(NotifierPath)).ToString();
            Read(json); // Validate the whole record before changing the file.
            Directory.CreateDirectory(directory); AtomicFile.WriteAllText(Path.Combine(directory, FileName), json);
        }
        public WindowSettings Copy() { return new WindowSettings { Enabled = Enabled, NodePath = NodePath, NotifierPath = NotifierPath }; }
    }
}
