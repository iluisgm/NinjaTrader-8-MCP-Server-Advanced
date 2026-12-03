using System;
using AgentBridge.Core.Config;
using Xunit;

namespace AgentBridge.Core.Tests.Config
{
    public class LogRetentionTests
    {
        [Fact]
        public void OnlyDatedBridgeLogsOlderThan30DaysAreExpired()
        {
            var today = new DateTime(2026, 9, 28);
            var files = new[]
            {
                "bridge-20260828.log",   // exactly 31 days: expired
                "bridge-20260829.log",   // 30 days: kept
                "bridge-20260928.log",   // today: kept
                "bridge-20250101.log",   // old: expired
                "bridge-2026082.log",    // not a date: kept
                "notes-20200101.log",    // not a bridge log: kept
                "bridge-20261399.log",   // invalid date: kept
                "BRIDGE-20200101.LOG",   // case-insensitive name: expired
                null,
            };
            Assert.Equal(new[] { "bridge-20260828.log", "bridge-20250101.log", "BRIDGE-20200101.LOG" }, LogRetention.Expired(files, today));
            Assert.Empty(LogRetention.Expired(null, today));
        }
    }
}
