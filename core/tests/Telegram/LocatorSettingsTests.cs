using System;
using System.Collections.Generic;
using System.IO;
using AgentBridge.Core.Json;
using AgentBridge.Core.Telegram;
using Xunit;

namespace AgentBridge.Core.Tests.Telegram
{
    public class LocatorSettingsTests
    {
        private static readonly string Root = Path.Combine(Path.GetTempPath(), "nt8-locator-fixture");
        private static string P(params string[] parts) { var path = Root; foreach (var part in parts) path = Path.Combine(path, part); return path; }
        [Fact]
        public void SettingsAreOffOnMissingOrCorruptAndSaveOnlyWindowFields()
        {
            var dir = Path.Combine(Path.GetTempPath(), "nt8-window-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
            try
            {
                string warning; Assert.False(WindowSettings.Load(dir, out warning).Enabled); Assert.Null(warning);
                File.WriteAllText(Path.Combine(dir, WindowSettings.FileName), "{"); Assert.False(WindowSettings.Load(dir, out warning).Enabled); Assert.NotNull(warning);
                var s = new WindowSettings { Enabled = true, NodePath = P("node.exe"), NotifierPath = P("main.js") }; s.Save(dir);
                var loaded = WindowSettings.Load(dir, out warning); Assert.True(loaded.Enabled); Assert.Null(warning); Assert.Equal(s.NodePath, loaded.NodePath);
                var json = BridgeJson.Parse(File.ReadAllText(Path.Combine(dir, WindowSettings.FileName))); Assert.Equal(4, json.Properties.Count);
                json.Add("future", JsonValue.String("ignored")); Assert.True(WindowSettings.Parse(json.ToString()).Enabled);
                json.Set("nodePath", JsonValue.String("relative.exe")); Assert.False(WindowSettings.Parse(json.ToString()).Enabled);
                s.Enabled = false; s.Save(dir); Assert.False(WindowSettings.Load(dir, out warning).Enabled);
                Assert.False(WindowSettings.SafePath(P("node.exe") + "\n"));
            }
            finally { Assert.StartsWith(Path.GetTempPath(), Path.GetFullPath(dir)); Directory.Delete(dir, true); }
        }
        private static NotifierLocation Locate(WindowSettings settings, HashSet<string> files, string nodeVersion = "v22.0.0", string handshake = "{\"protocol\":1,\"bridgeVersion\":\"0.3.0\",\"telegram\":true}")
        {
            return NotifierLocator.Locate(P("data"), settings, P("bin"), P("programs"), P("local"), files.Contains,
                path => JsonValue.NewObject().Add("main", JsonValue.String(P("source", "main.js"))).ToString(),
                (exe, args) => args.Length == 1 ? nodeVersion : handshake, "0.3.0");
        }
        [Fact]
        public void ExplicitBrowsePathsWinOverInstallerAndRelease()
        {
            var settings = new WindowSettings { NodePath = P("picked", "node.exe"), NotifierPath = P("picked", "main.js") };
            var files = new HashSet<string> { settings.NodePath, settings.NotifierPath, P("bin", "node.exe"), P("data", "telegram-launch.json"), P("source", "main.js") };
            var r = Locate(settings, files); Assert.True(r.Ready); Assert.Equal("Browse", r.NodeSource); Assert.Equal("Browse", r.MainSource); Assert.Equal(settings.NodePath, r.NodePath);
        }
        [Fact]
        public void InstallerHintThenReleaseAreUsedAndLegacyReleaseWithoutTelegramIsRejected()
        {
            var files = new HashSet<string> { P("bin", "node.exe"), P("data", "telegram-launch.json"), P("source", "main.js"), P("data", "app", "mcp-server", "dist", "telegram", "main.js") };
            Assert.Equal("Installer", Locate(new WindowSettings(), files).MainSource);
            files.Remove(P("data", "telegram-launch.json")); Assert.Equal("Release", Locate(new WindowSettings(), files).MainSource);
            files.Remove(P("data", "app", "mcp-server", "dist", "telegram", "main.js")); files.Add(P("data", "app", "mcp-server", "dist", "index.js"));
            Assert.Equal("NOTIFIER_MISSING", Locate(new WindowSettings(), files).Reason);
        }
        [Theory]
        [InlineData("v19.9.0", "{\"protocol\":1,\"bridgeVersion\":\"0.3.0\",\"telegram\":true}", "NODE_20_REQUIRED")]
        [InlineData("v22.0.0", "{\"protocol\":2,\"bridgeVersion\":\"0.3.0\",\"telegram\":true}", "UPDATE_NEEDED")]
        [InlineData("v22.0.0", "{\"protocol\":1,\"bridgeVersion\":\"0.3.0\",\"telegram\":false}", "UPDATE_NEEDED")]
        [InlineData("v22.0.0", "{\"protocol\":1,\"bridgeVersion\":\"old\",\"telegram\":true}", "UPDATE_NEEDED")]
        public void VersionHandshakeMustSucceedBeforeLaunch(string node, string handshake, string reason)
        {
            var files = new HashSet<string> { P("bin", "node.exe"), P("data", "app", "mcp-server", "dist", "telegram", "main.js") };
            var r = Locate(new WindowSettings(), files, node, handshake); Assert.False(r.Ready); Assert.Equal(reason, r.Reason); Assert.Equal(reason != "NODE_20_REQUIRED", r.NodeReady);
        }
        [Fact]
        public void ProgramFilesAndLocalFallbacksAreProbedWithoutShellCommands()
        {
            var files = new HashSet<string> { P("programs", "nodejs", "node.exe"), P("local", "Programs", "nodejs", "node.exe"), P("data", "app", "mcp-server", "dist", "telegram", "main.js") };
            Assert.Equal("Program Files", Locate(new WindowSettings(), files).NodeSource);
            files.Remove(P("programs", "nodejs", "node.exe")); Assert.Equal("Local AppData", Locate(new WindowSettings(), files).NodeSource);
            files.Remove(P("local", "Programs", "nodejs", "node.exe")); Assert.Equal("NODE_MISSING", Locate(new WindowSettings(), files).Reason);
        }
    }
}
