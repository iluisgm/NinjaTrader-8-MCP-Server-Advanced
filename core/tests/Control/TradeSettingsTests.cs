using System;
using System.IO;
using System.Linq;
using AgentBridge.Core.Control;
using AgentBridge.Core.Drawings;
using AgentBridge.Core.Json;

namespace AgentBridge.Core.Tests.Control
{
    public class TradeSettingsTests
    {
        private static string TempDir()
        {
            var d = Path.Combine(Path.GetTempPath(), "nt8bridge-ts-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(d);
            return d;
        }

        [Fact]
        public void NoFileGivesTheOwnersDefaults()
        {
            string w;
            var s = TradeSettings.Load(TempDir(), out w);
            Assert.Null(w);
            Assert.False(s.Ultra);
            Assert.Equal(150, s.DefaultStopUsd);
            Assert.Equal(1, s.DefaultQty);
            Assert.Null(s.DefaultAccount);
            Assert.True(s.AccountFromChartTrader);
            Assert.Empty(s.ProtectedDrawingTypes);
        }

        [Fact]
        public void UltraAndEveryValueSurviveARestart()
        {
            var dir = TempDir();
            string w;
            var s = TradeSettings.Load(dir, out w);
            s.SetUltra(true);
            s.SetDefaultStopUsd(200);
            s.SetDefaultQty(2);
            s.SetDefaultAccount("  Sim101 ");
            s.SetAccountFromChartTrader(false);
            s.SetProtectedDrawingTypes(new[] { "RiskTool", " ", "risktool", "OtherTool" });
            var again = TradeSettings.Load(dir, out w);
            Assert.Null(w);
            Assert.True(again.Ultra);   // D-061: the switch keeps its state across a restart
            Assert.Equal(200, again.DefaultStopUsd);
            Assert.Equal(2, again.DefaultQty);
            Assert.Equal("Sim101", again.DefaultAccount);
            Assert.False(again.AccountFromChartTrader);
            Assert.Equal(new[] { "RiskTool", "OtherTool" }, again.ProtectedDrawingTypes);
        }

        [Fact]
        public void AFileThatCannotBeReadKeepsUltraOff()
        {
            var dir = TempDir();
            File.WriteAllText(Path.Combine(dir, TradeSettings.FileName), "{ \"ultra\": true, \"surprise\": 1 }");
            string w;
            var s = TradeSettings.Load(dir, out w);
            Assert.NotNull(w);
            Assert.False(s.Ultra);
            Assert.Equal(150, s.DefaultStopUsd);
        }

        [Fact]
        public void BadValuesAreRefused()
        {
            var s = TradeSettings.InMemory();
            Assert.Throws<ArgumentOutOfRangeException>(() => s.SetDefaultStopUsd(0));
            Assert.Throws<ArgumentOutOfRangeException>(() => s.SetDefaultStopUsd(-5));
            Assert.Throws<ArgumentOutOfRangeException>(() => s.SetDefaultQty(0));
            Assert.Equal(150, s.DefaultStopUsd);
            Assert.Equal(1, s.DefaultQty);
        }

        [Fact]
        public void UltraOffReportsWhetherItWasOn()
        {
            var s = TradeSettings.InMemory();
            Assert.False(s.UltraOff());
            s.SetUltra(true);
            Assert.True(s.UltraOff());
            Assert.False(s.Ultra);
        }

        [Fact]
        public void ProtectedTypesMatchTheBridgesKindTextWithoutCase()
        {
            var s = TradeSettings.InMemory();
            s.SetProtectedDrawingTypes(new[] { "RiskTool" });
            Assert.True(s.IsProtected("user:RiskTool"));
            Assert.True(s.IsProtected("risktool"));
            Assert.False(s.IsProtected("user:HorizontalLine"));
            Assert.False(s.IsProtected(null));
        }

        [Theory]
        [InlineData(150, 1, 2.0, 0.25, 75.0)]    // 1 MNQ: $150 = 75 points
        [InlineData(150, 2, 2.0, 0.25, 37.5)]
        [InlineData(150, 3, 2.0, 0.25, 25.0)]
        [InlineData(100, 3, 2.0, 0.25, 16.5)]    // 16.66… rounded down to the tick: never more than the stop's dollars
        [InlineData(1, 10, 2.0, 0.25, 0.25)]     // never below one tick
        public void TheDefaultStopDistanceKeepsThePositionWithinTheDollars(double usd, int qty, double pv, double tick, double expected)
        {
            Assert.Equal(expected, TradeSettings.DefaultStopDistancePoints(usd, qty, pv, tick), 6);
        }

        [Fact]
        public void TheStoredFormIsStrictAndComplete()
        {
            var s = TradeSettings.InMemory();
            var json = JsonWriter.Serialize(s.ToJson(), false);
            var back = TradeSettings.Parse(json);
            Assert.Equal(s.ToString(), back.ToString());
            Assert.ThrowsAny<Exception>(() => TradeSettings.Parse("{ \"ultra\": true, \"x\": 1 }"));
        }

        [Fact]
        public void DeleteAllAgentForgetsEveryAgentDrawing()
        {
            var store = new DrawingStore();
            Assert.Empty(store.DeleteAllAgent());
            var empty = store.All;
            Assert.Empty(empty);
        }
            [Fact]
        public void ANullCeilingMeansNoContractCeiling()
        {
            var none = AgentBridge.Core.Config.BridgeConfig.Parse("{\"maxQtyCeiling\":null}");
            Assert.False(none.HasCeiling);
            Assert.Contains("\"maxQtyCeiling\": null", none.ToJson());
            Assert.True(AgentBridge.Core.Config.BridgeConfig.Parse("{\"maxQtyCeiling\":3}").HasCeiling);
            Assert.Equal(1, AgentBridge.Core.Config.BridgeConfig.Parse("{}").MaxQtyCeiling);   // absent: the old default, until the owner clears it
        }
    }
}
