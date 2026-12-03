using System;
using AgentBridge.Core.Config;
using AgentBridge.Core.Session;
using Xunit;

namespace AgentBridge.Core.Tests.Session
{
    /// <summary>The next 16:00 New York cutoff (D-021, D-025), across US daylight-saving changes.</summary>
    public class SessionClockTests
    {
        [Theory]
        [InlineData("2026-03-07T12:00:00-05:00", "2026-03-07T21:00:00Z")]   // Saturday before DST starts (EST)
        [InlineData("2026-03-08T01:00:00-05:00", "2026-03-08T20:00:00Z")]   // the change day, before 02:00: cutoff in EDT
        [InlineData("2026-03-09T10:00:00-04:00", "2026-03-09T20:00:00Z")]   // after (EDT)
        [InlineData("2026-10-31T10:00:00-04:00", "2026-10-31T20:00:00Z")]   // before DST ends (EDT)
        [InlineData("2026-11-01T01:30:00-04:00", "2026-11-01T21:00:00Z")]   // the change day: cutoff in EST
        [InlineData("2026-11-02T10:00:00-05:00", "2026-11-02T21:00:00Z")]   // after (EST)
        [InlineData("2026-09-25T15:59:59-04:00", "2026-09-25T20:00:00Z")]
        [InlineData("2026-09-25T16:00:00-04:00", "2026-09-26T20:00:00Z")]   // strictly after: at 16:00 the next one is tomorrow
        [InlineData("2026-09-25T17:30:00-04:00", "2026-09-26T20:00:00Z")]   // inside the no-trade window
        [InlineData("2026-09-25T23:00:00-04:00", "2026-09-26T20:00:00Z")]   // overnight session
        public void NextCutoffIs1600NewYork(string now, string expected)
        {
            var got = SessionClock.NextCutoff(DateTimeOffset.Parse(now), BridgeConfig.Defaults());
            Assert.Equal(DateTimeOffset.Parse(expected), got);
        }

        [Fact]
        public void TheDisplayTimeZoneDoesNotMatter()
        {
            var a = SessionClock.NextCutoff(DateTimeOffset.Parse("2026-09-25T09:40:00-04:00"), "16:00", "Eastern Standard Time");
            var b = SessionClock.NextCutoff(DateTimeOffset.Parse("2026-09-25T13:40:00Z"), "16:00", "Eastern Standard Time");
            var c = SessionClock.NextCutoff(DateTimeOffset.Parse("2026-09-25T15:40:00+02:00"), "16:00", "Eastern Standard Time");
            Assert.Equal(a, b);
            Assert.Equal(a, c);
        }

        [Fact]
        public void ConfiguredCutoffIsUsed()
        {
            var got = SessionClock.NextCutoff(DateTimeOffset.Parse("2026-09-25T09:40:00-04:00"), "15:30", "Eastern Standard Time");
            Assert.Equal(DateTimeOffset.Parse("2026-09-25T19:30:00Z"), got);
        }
    }
}
