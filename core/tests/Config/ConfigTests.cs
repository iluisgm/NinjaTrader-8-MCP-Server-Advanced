using System;
using System.IO;
using System.Linq;
using AgentBridge.Core.Config;
using AgentBridge.Core.Json;
using Xunit;

namespace AgentBridge.Core.Tests.Config
{
    [Collection("env")]
    public class ConfigTests : IDisposable
    {
        private readonly string _dir;
        private readonly string _oldEnv;

        public ConfigTests()
        {
            _dir = Path.Combine(Path.GetTempPath(), "nt8bridge-test-" + Guid.NewGuid().ToString("N"));
            _oldEnv = Environment.GetEnvironmentVariable(DataDir.EnvVar);
            Environment.SetEnvironmentVariable(DataDir.EnvVar, _dir);
        }

        public void Dispose()
        {
            Environment.SetEnvironmentVariable(DataDir.EnvVar, _oldEnv);
            if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
        }

        [Fact]
        public void DataDirUsesEnvAndCreatesIt()
        {
            Assert.Equal(_dir, DataDir.Resolve());
            Assert.True(Directory.Exists(_dir));
        }

        [Fact]
        public void DefaultsAreWrittenWhenMissing()
        {
            string warning;
            var c = BridgeConfig.Load(DataDir.Resolve(), out warning);
            Assert.Null(warning);
            Assert.Equal(47651, c.Port);
            Assert.Equal(1, c.MaxQtyCeiling);
            Assert.False(c.LegacyAllowLiveKey);
            Assert.Equal(4, c.MinStopDistanceTicks);
            Assert.Equal(5000, c.EventBuffer);
            Assert.Equal("16:00", c.NoTradeFrom);
            Assert.Equal("18:00", c.NoTradeTo);
            Assert.Equal("Eastern Standard Time", c.SessionTimeZone);
            var onDisk = BridgeJson.Parse(File.ReadAllText(Path.Combine(_dir, BridgeConfig.FileName)));
            Assert.Equal(47651, onDisk.GetInt("port"));
        }

        [Fact]
        public void PartialFileKeepsDefaults()
        {
            Directory.CreateDirectory(_dir);
            File.WriteAllText(Path.Combine(_dir, BridgeConfig.FileName), "{\"maxQtyCeiling\":3}");
            string warning;
            var c = BridgeConfig.Load(_dir, out warning);
            Assert.Null(warning);
            Assert.Equal(3, c.MaxQtyCeiling);
            Assert.Equal(47651, c.Port);
        }

        [Theory]
        [InlineData("{\"port\":80}")]
        [InlineData("{\"port\":\"x\"}")]
        [InlineData("{\"maxQtyCeiling\":0}")]
        [InlineData("{\"unknownKey\":1}")]
        [InlineData("{\"session\":{\"noTradeFrom\":\"4pm\"}}")]
        [InlineData("not json")]
        public void InvalidFileIsRenamedAndDefaultsUsed(string content)
        {
            Directory.CreateDirectory(_dir);
            File.WriteAllText(Path.Combine(_dir, BridgeConfig.FileName), content);
            string warning;
            var c = BridgeConfig.Load(_dir, out warning);
            Assert.NotNull(warning);
            Assert.Equal(47651, c.Port);
            Assert.Single(Directory.GetFiles(_dir, "bridge.config.corrupt-*.json"));
            Assert.True(File.Exists(Path.Combine(_dir, BridgeConfig.FileName)));
        }

        [Fact]
        public void SessionFileWriteAndDelete()
        {
            var dir = DataDir.Resolve();
            SessionFile.Write(dir, 47651, "abc", 1234, "2026-09-26T09:14:02.000-04:00");
            var v = BridgeJson.Parse(File.ReadAllText(SessionFile.PathIn(dir)));
            Assert.Equal(47651, v.GetInt("port"));
            Assert.Equal("abc", v.GetString("token"));
            Assert.Equal(1234, v.GetInt("pid"));
            Assert.Equal("1.0", v.GetString("apiVersion"));
            SessionFile.Delete(dir);
            Assert.False(File.Exists(SessionFile.PathIn(dir)));
            SessionFile.Delete(dir); // idempotent
        }

        [Fact]
        public void AtomicWriteLeavesNoTmpAndReplaces()
        {
            Directory.CreateDirectory(_dir);
            var p = Path.Combine(_dir, "x.json");
            AtomicFile.WriteAllText(p, "1");
            AtomicFile.WriteAllText(p, "2");
            Assert.Equal("2", File.ReadAllText(p));
            Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
        }

        // ---- T-080: fault injection for the Sim drills ----

        [Fact]
        public void FaultInjectionIsOffByDefaultAndNotWritten()
        {
            var c = BridgeConfig.Defaults();
            Assert.False(c.Faults.Any);
            Assert.DoesNotContain("faultInjection", c.ToJson());
        }

        [Fact]
        public void FaultInjectionParsesAndRoundTrips()
        {
            var c = BridgeConfig.Parse("{ \"faultInjection\": { \"rejectStop\": true, \"delayStopAckMs\": 4000 } }");
            Assert.True(c.Faults.RejectStop);
            Assert.Equal(4000, c.Faults.DelayStopAckMs);
            Assert.False(c.Faults.RejectEntry);
            var again = BridgeConfig.Parse(c.ToJson());
            Assert.True(again.Faults.RejectStop);
            Assert.Equal(4000, again.Faults.DelayStopAckMs);
        }

        [Fact]
        public void FaultInjectionRejectsUnknownKeysAndRanges()
        {
            Assert.ThrowsAny<Exception>(() => BridgeConfig.Parse("{ \"faultInjection\": { \"rejectEverything\": true } }"));
            Assert.ThrowsAny<Exception>(() => BridgeConfig.Parse("{ \"faultInjection\": { \"delayStopAckMs\": 99999 } }"));
            Assert.ThrowsAny<Exception>(() => BridgeConfig.Parse("{ \"faultInjection\": true }"));
        }

        // ---- D-063: there is no live gate; the key allowLive is read and ignored ----

        [Fact]
        public void TheKeyAllowLiveStillParsesIsIgnoredAndIsNotWrittenBack()
        {
            var c = BridgeConfig.Parse("{ \"allowLive\": true, \"maxQtyCeiling\": 3 }");
            Assert.True(c.LegacyAllowLiveKey);
            Assert.Equal(3, c.MaxQtyCeiling);
            Assert.DoesNotContain("allowLive", c.ToJson());
            Assert.True(BridgeConfig.Parse("{ \"allowLive\": false }").LegacyAllowLiveKey);
            Assert.ThrowsAny<Exception>(() => BridgeConfig.Parse("{ \"allowLive\": \"yes\" }"));   // still a bool, or the file is corrupt as before
        }

        [Fact]
        public void AnOlderFileWithAllowLiveLoadsWithoutAWarning()
        {
            Directory.CreateDirectory(_dir);
            File.WriteAllText(Path.Combine(_dir, BridgeConfig.FileName), "{\"allowLive\":false,\"maxQtyCeiling\":2}");
            string warning;
            var c = BridgeConfig.Load(_dir, out warning);
            Assert.Null(warning);
            Assert.Equal(2, c.MaxQtyCeiling);
            Assert.True(c.LegacyAllowLiveKey);
        }
    }
}
