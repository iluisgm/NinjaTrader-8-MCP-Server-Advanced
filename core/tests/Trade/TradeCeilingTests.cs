using System;
using System.IO;
using AgentBridge.Core.Config;
using AgentBridge.Core.Control;
using AgentBridge.Core.Json;
using AgentBridge.Core.Trade;
using Xunit;

namespace AgentBridge.Core.Tests.Trade
{
    /// <summary>D-066: the contract ceiling is the trader's, set in the Settings tab, persisted, applied at once, refused never cut.</summary>
    public class TradeCeilingTests : IDisposable
    {
        private readonly string dir = Path.Combine(Path.GetTempPath(), "ab-ceiling-" + Guid.NewGuid().ToString("N"));

        public TradeCeilingTests() { Directory.CreateDirectory(dir); }

        public void Dispose() { try { Directory.Delete(dir, true); } catch (IOException) { } }

        private TradeSettings Load()
        {
            string warning;
            var s = TradeSettings.Load(dir, out warning);
            Assert.Null(warning);
            return s;
        }

        [Fact]
        public void TheFirstRunSeedsTheCeilingFromBridgeConfigOnceAndWritesItToTradeSettings()
        {
            var cfg = BridgeConfig.Parse("{\"maxQtyCeiling\":4}");
            var s = Load();
            Assert.False(s.HasCeilingRecord);
            s.BindCeiling(cfg);
            Assert.Equal(4, s.MaxQtyCeiling);
            Assert.True(s.HasCeilingRecord);
            Assert.Equal(4, BridgeJson.Parse(File.ReadAllText(Path.Combine(dir, TradeSettings.FileName))).GetInt("maxQtyCeiling"));
            // from now on the file wins, whatever bridge.config.json says
            var later = BridgeConfig.Parse("{\"maxQtyCeiling\":9}");
            var again = Load();
            again.BindCeiling(later);
            Assert.Equal(4, later.MaxQtyCeiling);
            Assert.Equal(4, again.MaxQtyCeiling);
        }

        [Fact]
        public void ANullInBridgeConfigSeedsNoCeiling()
        {
            var cfg = BridgeConfig.Parse("{\"maxQtyCeiling\":null}");
            var s = Load();
            s.BindCeiling(cfg);
            Assert.Null(s.MaxQtyCeiling);
            Assert.False(cfg.HasCeiling);
            Assert.Equal(JsonKind.Null, BridgeJson.Parse(File.ReadAllText(Path.Combine(dir, TradeSettings.FileName))).Get("maxQtyCeiling").Kind);
        }

        [Fact]
        public void SetCeilingIsAppliedAtOnceToTheConfigEveryReaderUsesAndSurvivesARestart()
        {
            var cfg = BridgeConfig.Defaults();
            var s = Load();
            s.BindCeiling(cfg);
            Assert.Equal(1, cfg.MaxQtyCeiling);
            s.SetCeiling(10);
            Assert.Equal(10, cfg.MaxQtyCeiling);   // no reload, no disarmed plans
            var cfg2 = BridgeConfig.Defaults();
            Load().BindCeiling(cfg2);
            Assert.Equal(10, cfg2.MaxQtyCeiling);
            s.SetCeiling(null);
            Assert.False(cfg.HasCeiling);
            var cfg3 = BridgeConfig.Defaults();
            Load().BindCeiling(cfg3);
            Assert.False(cfg3.HasCeiling);   // "none" is remembered too
        }

        [Theory]
        [InlineData("", null)]
        [InlineData("  ", null)]
        [InlineData("10", 10)]
        [InlineData("50", 50)]
        public void TheWindowsBoxParses(string text, int? expected)
        {
            Assert.Equal(expected, TradeSettings.ParseCeilingText(text));
        }

        [Theory]
        [InlineData("0")]
        [InlineData("51")]
        [InlineData("-3")]
        [InlineData("ten")]
        [InlineData("2.5")]
        public void ABadCeilingIsRefusedWithASentence(string text)
        {
            var ex = Assert.ThrowsAny<ArgumentException>(() => TradeSettings.ParseCeilingText(text));
            Assert.Contains("contracts", ex.Message);
            Assert.ThrowsAny<ArgumentException>(() => TradeSettings.InMemory().SetCeiling(0));
            Assert.ThrowsAny<ArgumentException>(() => TradeSettings.InMemory().SetCeiling(51));
        }

        [Fact]
        public void TheStatusWireOfTheSettingsDoesNotCarryTheCeilingItIsUnderConfig()
        {
            var s = TradeSettings.InMemory();
            s.BindCeiling(BridgeConfig.Defaults());
            Assert.False(s.ToJson().Has("maxQtyCeiling"));
            Assert.ThrowsAny<Exception>(() => TradeSettings.Parse("{ \"maxQtyCeiling\": 99 }"));
            Assert.Equal(5, TradeSettings.Parse("{ \"maxQtyCeiling\": 5 }").MaxQtyCeiling);
        }

        [Fact]
        public void AtTheCeilingIsFineOverIsRefusedAndNoneMeansNone_TheGateRows()
        {
            Func<int, int?, string> enter = (qty, ceiling) => TradeGate.Decide(new GateInput { Op = TradeAction.Enter, Qty = qty, Ceiling = ceiling });
            Assert.Equal("allow", enter(10, 10));
            Assert.Equal("QTY_ABOVE_CEILING", enter(11, 10));
            Assert.Equal("allow", enter(500, null));
            // the position counts for an add
            Assert.Equal("QTY_ABOVE_CEILING", TradeGate.Decide(new GateInput { Op = TradeAction.ScaleIn, Qty = 2, Ceiling = 3, Position = new PositionNow("long", 2), ExpectedPosition = new PositionNow("long", 2) }));
            // a hot change: the same request is allowed once the trader raises the ceiling
            Assert.Equal("allow", TradeGate.Decide(new GateInput { Op = TradeAction.ScaleIn, Qty = 2, Ceiling = 4, Position = new PositionNow("long", 2), ExpectedPosition = new PositionNow("long", 2) }));
        }
    }
}
