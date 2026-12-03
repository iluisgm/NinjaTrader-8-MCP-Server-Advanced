using System;
using System.IO;
using AgentBridge.Core.Json;
using AgentBridge.Core.Telegram;
using Xunit;

namespace AgentBridge.Core.Tests.Telegram
{
    public class ProtocolTests
    {
        private static string Fixture(string name) { return File.ReadAllText(Path.Combine(RepoPaths.Root, "shared", "fixtures", "telegram", name)); }
        private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-10-19T12:05:05Z");
        [Theory]
        [InlineData("running", "running", "ok", null, false)]
        [InlineData("degraded", "degraded", "retrying", null, false)]
        [InlineData("disabled-token", "degraded", "disabled", "TOKEN_REJECTED", false)]
        [InlineData("disabled-destination", "degraded", "disabled", "DESTINATION_UNAVAILABLE", false)]
        [InlineData("stale", "running", "ok", null, true)]
        public void ReadsTheSameStatusFixturesAsNode(string file, string phase, string delivery, string reason, bool stale)
        {
            var s = TelegramStatus.Parse(Fixture("status-" + file + ".json"));
            Assert.True(s.Valid); Assert.Equal(4242, s.Pid); Assert.Equal(phase, s.Phase); Assert.Equal(delivery, s.Delivery);
            Assert.Equal(reason, s.DisabledReason); Assert.Equal(stale, s.Stale(Now)); Assert.Equal(10000, s.DailyCap); Assert.Equal(5, s.MonthlyCap);
        }
        [Theory]
        [InlineData("{}")]
        [InlineData("null")]
        [InlineData("{")]
        public void MissingMalformedFieldsAreInvalidNotExceptions(string text) { Assert.False(TelegramStatus.Parse(text).Valid); Assert.True(TelegramStatus.Parse(text).Stale(Now)); }
        [Fact]
        public void ExtraFieldsAreToleratedButInvalidRequiredTypesEnumsAndCountsAreNot()
        {
            var value = BridgeJson.Parse(Fixture("status-running.json")); value.Add("future", JsonValue.String("ignored"));
            Assert.True(TelegramStatus.Parse(value.ToString()).Valid);
            foreach (var key in new[] { "protocol", "pid", "updatedAt", "phase", "queue", "ai", "disabledReason" })
            {
                var bad = BridgeJson.Parse(value.ToString()); bad.Set(key, JsonValue.String("bad")); Assert.False(TelegramStatus.Parse(bad.ToString()).Valid);
            }
            value.Get("queue").Set("text", JsonValue.Number(-1)); Assert.False(TelegramStatus.Parse(value.ToString()).Valid);
            var good = TelegramStatus.Parse(Fixture("status-running.json")); Assert.True(good.Stale(good.UpdatedAt.AddSeconds(-31)));
        }
        [Fact]
        public void MachineFixturesRoundTripProtocolAndFinalErrorsWithoutLoggingData()
        {
            foreach (var line in BridgeJson.Parse(Fixture("machine-lines.json")).Items)
            {
                var parsed = MachineLine.Parse(line.ToString()); Assert.True(parsed.Valid);
                Assert.Equal(1, BridgeJson.Parse(MachineLine.Request(line)).GetInt("protocol"));
                if (parsed.Final && !parsed.Ok) Assert.Equal("LOCK_HELD", parsed.Error);
            }
            Assert.False(MachineLine.Parse("{\"protocol\":2}").Valid);
            Assert.False(MachineLine.Parse("{\"protocol\":1,\"final\":true,\"ok\":false,\"error\":\"untrusted\"}").Valid);
            Assert.False(MachineLine.Parse("{\"protocol\":1,\"token\":\"private\"}").Valid);
            var fakeToken = "123456789" + ":" + "FAKE_NOT_A_REAL_TOKEN";
            Assert.False(MachineLine.Parse(JsonValue.NewObject().Add("protocol", JsonValue.Number(1)).Add("instruction", JsonValue.String(fakeToken)).ToString()).Valid);
            Assert.Throws<FormatException>(() => MachineLine.Request(JsonValue.NewObject().Add("protocol", JsonValue.Number(2))));
        }
    }
}
