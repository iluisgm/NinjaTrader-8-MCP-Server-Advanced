using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AgentBridge.Core.Avatar;
using AgentBridge.Core.Json;
using Xunit;

namespace AgentBridge.Core.Tests.Avatar
{
    /// <summary>T-100: every case of shared/vectors/avatar/moments.json, plus the client name rules.</summary>
    public class AvatarMomentTests
    {
        private static readonly DateTime Now = new DateTime(2026, 9, 29, 14, 0, 0, DateTimeKind.Utc);

        private static JsonValue Doc() { return BridgeJson.Parse(File.ReadAllText(Path.Combine(RepoPaths.Vectors("avatar"), "moments.json"))); }

        public static IEnumerable<object[]> MomentCases() { return Doc().Get("moments").Items.Select(c => new object[] { c.GetString("name") }); }

        public static IEnumerable<object[]> CallCases() { return Doc().Get("calls").Items.Select(c => new object[] { c.GetString("method") + " " + c.GetString("path") + " " + c.GetDouble("status") }); }

        private static DateTime Ago(JsonValue c, string key)
        {
            if (!c.Has(key) || c.Get(key).Kind == JsonKind.Null) return DateTime.MinValue;
            return Now.AddSeconds(-c.GetDouble(key));
        }

        private static int Int(JsonValue c, string key) { return c.Has(key) ? (int)c.GetDouble(key) : 0; }

        [Theory]
        [MemberData(nameof(MomentCases))]
        public void MomentVector(string name)
        {
            var c = Doc().Get("moments").Items.Single(x => x.GetString("name") == name);
            var i = new AvatarInputs
            {
                NowUtc = Now,
                LastCall = (AvatarCall)Enum.Parse(typeof(AvatarCall), c.GetString("lastCall")),
                LastCallUtc = Ago(c, "callAgo"),
                ChangeCallsInFlight = Int(c, "inFlight"),
                PlansOnGuard = Int(c, "onGuard"),
                PlansHeld = Int(c, "held"),
                DataLost = c.Has("dataLost") && c.GetBool("dataLost"),
                LastFillUtc = Ago(c, "fillAgo"),
            };
            Assert.Equal(c.GetString("expect"), AvatarMoments.Pick(i).ToString());
        }

        [Theory]
        [MemberData(nameof(CallCases))]
        public void CallVector(string key)
        {
            var c = Doc().Get("calls").Items.Single(x => x.GetString("method") + " " + x.GetString("path") + " " + x.GetDouble("status") == key);
            Assert.Equal(c.GetString("expect"), AvatarCalls.Classify(c.GetString("method"), c.GetString("path"), (int)c.GetDouble("status")).ToString());
        }

        [Fact]
        public void EveryMomentHasAVector()
        {
            var seen = Doc().Get("moments").Items.Select(c => c.GetString("expect")).ToList();
            foreach (var m in Enum.GetNames(typeof(AvatarMoment))) Assert.Contains(m, seen);
        }

        [Fact]
        public void NullInputsAreIdle() { Assert.Equal(AvatarMoment.Idle, AvatarMoments.Pick(null)); }

        [Fact]
        public void PickIsPureOverTime()
        {
            var i = new AvatarInputs { NowUtc = Now, LastCall = AvatarCall.Change, LastCallUtc = Now.AddSeconds(-2) };
            Assert.Equal(AvatarMoments.Pick(i), AvatarMoments.Pick(i));
            i.NowUtc = Now.AddSeconds(10);
            Assert.Equal(AvatarMoment.Awake, AvatarMoments.Pick(i));
        }

        [Theory]
        [InlineData("claude-code", "claude-code")]
        [InlineData("  my client 1.2 ", "my client 1.2")]
        [InlineData("<script>alert(1)</script>", "scriptalert1script")]
        [InlineData("tok=abc;Bearer x", "tokabcBearer x")]
        [InlineData("\u0001\u0002", null)]
        [InlineData("", null)]
        [InlineData(null, null)]
        public void ClientNameIsCleaned(string raw, string want) { Assert.Equal(want, AvatarClient.Clean(raw)); }

        [Fact]
        public void ClientNameIsClipped() { Assert.Equal(AvatarClient.MaxLength, AvatarClient.Clean(new string('a', 100)).Length); }

        [Fact]
        public void ClientColours()
        {
            Assert.Equal("#ff7a1a", AvatarClient.ColourFor(null));
            Assert.Equal("#ff7a1a", AvatarClient.ColourFor("claude-code"));
            Assert.Equal("#ff7a1a", AvatarClient.ColourFor("Claude Desktop"));
            string other = AvatarClient.ColourFor("some-other-client");
            Assert.Contains(other, AvatarClient.Colours);
            Assert.NotEqual("#ff7a1a", other);
            Assert.Equal(other, AvatarClient.ColourFor("some-other-client"));
            foreach (var c in AvatarClient.Colours) Assert.DoesNotContain("c01f27", c);   // the ARMED red is never a client colour
        }

        [Fact]
        public void EveryMomentHasALine()
        {
            foreach (AvatarMoment m in Enum.GetValues(typeof(AvatarMoment)))
            {
                Assert.False(string.IsNullOrEmpty(AvatarSay.Text(m, null)));
                Assert.False(string.IsNullOrEmpty(AvatarSay.Text(m, "get_bars")));
            }
        }
    }
}
