using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using AgentBridge.Core.Wire;
using Xunit;

namespace AgentBridge.Core.Tests.Wire
{
    /// <summary>
    /// Pins the phase-1 wire shapes to shared/vectors/wire/*.json. Set UPDATE_GOLDEN=1 to rewrite the files
    /// (then review the diff against design/API.md before committing).
    /// </summary>
    public class GoldenTests
    {
        public static IEnumerable<object[]> Names() { return FakeData.All().Keys.Select(k => new object[] { k }); }

        [Theory]
        [MemberData(nameof(Names))]
        public void MatchesGolden(string name)
        {
            var actual = JsonWriter.Serialize(FakeData.All()[name](), true) + "\n";
            var path = Path.Combine(RepoPaths.Vectors("wire"), name + ".json");
            if (Environment.GetEnvironmentVariable("UPDATE_GOLDEN") == "1")
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, actual);
            }
            Assert.True(File.Exists(path), "missing golden " + path + " (run with UPDATE_GOLDEN=1)");
            var expected = JsonWriter.Serialize(BridgeJson.Parse(File.ReadAllText(path)), true) + "\n";
            Assert.Equal(expected, actual);
        }

        [Fact]
        public void TwelveOrMoreGoldens()
        {
            Assert.True(Directory.GetFiles(RepoPaths.Vectors("wire"), "*.json").Length >= 12);
        }

        [Theory]
        [InlineData(2026, 3, 7, 15, 0, "2026-03-07T10:00:00.000-05:00")]   // before US DST starts (Mar 8)
        [InlineData(2026, 3, 9, 14, 0, "2026-03-09T10:00:00.000-04:00")]   // after
        [InlineData(2026, 10, 31, 14, 0, "2026-10-31T10:00:00.000-04:00")] // before US DST ends (Nov 1)
        [InlineData(2026, 11, 2, 15, 0, "2026-11-02T10:00:00.000-05:00")]  // after
        public void WireTimeFollowsEasternDst(int y, int mo, int d, int hUtc, int mUtc, string expected)
        {
            Assert.Equal(expected, WireTime.Format(new DateTime(y, mo, d, hUtc, mUtc, 0, DateTimeKind.Utc), FakeData.Tz));
        }

        [Fact]
        public void WireTimeParseNeedsOffset()
        {
            Assert.Equal(new DateTimeOffset(2026, 9, 25, 13, 31, 0, TimeSpan.Zero), WireTime.Parse("2026-09-25T09:31:00.000-04:00").ToUniversalTime());
            WireTime.Parse("2026-09-25T13:31:00Z");
            var ex = Assert.Throws<BridgeException>(() => WireTime.Parse("2026-09-25T09:31:00", "before"));
            Assert.Equal("INVALID_ARGUMENT", ex.Error.Code);
            Assert.Throws<BridgeException>(() => WireTime.Parse("yesterday"));
        }

        [Theory]
        [InlineData("30 Second", "Second", 30)]
        [InlineData("1 Minute", "Minute", 1)]
        [InlineData("2 minute", "Minute", 2)]
        [InlineData("1 Day", "Day", 1)]
        public void PeriodParses(string text, string type, int value)
        {
            var p = Period.Parse(text);
            Assert.Equal(type, p.Type);
            Assert.Equal(value, p.Value);
            Assert.Equal(value + " " + type, p.ToText());
        }

        [Theory]
        [InlineData("2m")]
        [InlineData("Minute")]
        [InlineData("0 Minute")]
        [InlineData("1 Hour")]
        [InlineData("")]
        public void BadPeriodIsInvalidArgument(string text)
        {
            var ex = Assert.Throws<BridgeException>(() => Period.Parse(text));
            Assert.Equal("INVALID_ARGUMENT", ex.Error.Code);
        }
    }
}
