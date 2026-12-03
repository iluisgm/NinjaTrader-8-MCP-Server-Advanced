using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace AgentBridge.Core.Tests.Trade
{
    /// <summary>
    /// D-066, D-068 (spec §2.6, §7.1): the contract ceiling, the daily-loss limit and the guard switch are the trader's, set in the bridge window
    /// only. A source scan: nothing that a route, a tool or the settings queue runs may write them.
    /// </summary>
    public class WindowOnlySettingsTests
    {
        private static IEnumerable<string> AddOnFiles()
        {
            return Directory.GetFiles(Path.Combine(RepoPaths.Root, "addon", "AddOns", "AgentBridge"), "*.cs");
        }

        private static readonly string[] Window = { "BridgeWindow.cs", "TradeSettingsPane.cs" };

        [Theory]
        [InlineData(@"\.SetCeiling\(")]
        [InlineData(@"\.SetGuard\(")]
        [InlineData(@"\bRisk\.Set\(")]
        [InlineData(@"\.SetUltra\(")]
        [InlineData(@"\.SetOrdersSim\(")]
        [InlineData(@"\.SetManageSim\(")]
        [InlineData(@"\.TurnPlansOn\(")]
        [InlineData(@"\.ResumeAgent\(")]
        public void OnlyTheWindowWritesTheTradersSettings(string call)
        {
            var rx = new Regex(call);
            var hits = AddOnFiles().Where(f => !Window.Contains(Path.GetFileName(f)) && rx.IsMatch(File.ReadAllText(f))).Select(Path.GetFileName).ToList();
            Assert.Empty(hits);
        }

        [Fact]
        public void TheTradeHandlerNeverTouchesASetting()
        {
            var text = File.ReadAllText(Path.Combine(RepoPaths.Root, "addon", "AddOns", "AgentBridge", "TradeHandler.cs"));
            foreach (var word in new[] { "SetCeiling", "SetGuard", "Risk.Set", "SetUltra", "SetOrdersSim", "SetManageSim", "TurnPlansOn", "ResumeAgent", "Trade.Set", "Switches.Set" })
                Assert.DoesNotContain(word, text);
        }

        [Fact]
        public void TheSettingsQueueCannotProposeTheCeilingOrTheGuard()
        {
            // propose_setting_change queues NinjaTrader's own options for an offline apply, from the owner's allow-list of Config.xml and UI.xml
            // elements. The bridge's settings are not among them, and a proposal is never applied by the bridge.
            var src = File.ReadAllText(Path.Combine(RepoPaths.Root, "core", "src", "Settings", "SettingsAllowList.cs"));
            foreach (var word in new[] { "maxQtyCeiling", "dailyLoss", "risk.json", "trade-settings" })
                Assert.DoesNotContain(word, src);
            var tools = File.ReadAllText(Path.Combine(RepoPaths.Root, "mcp-server", "src", "tools", "settings.ts"));
            foreach (var word in new[] { "maxQtyCeiling", "dailyLoss", "ceiling" })
                Assert.DoesNotContain(word, tools);
        }
    }
}
