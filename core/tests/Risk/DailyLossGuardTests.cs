using System;
using System.Collections.Generic;
using AgentBridge.Core.Risk;
using Xunit;

namespace AgentBridge.Core.Tests.Risk
{
    /// <summary>D-041 / DESIGN §9.2 (T-120 core): the daily loss guard.</summary>
    public class DailyLossGuardTests
    {
        private const string Sim = "Sim101";
        private readonly Dictionary<string, decimal?> limits = new Dictionary<string, decimal?> { { Sim, 500m } };
        /// <summary>Tuesday 2026-09-29 10:00 New York (EDT, UTC−4).</summary>
        private DateTimeOffset now = new DateTimeOffset(2026, 9, 29, 14, 0, 0, TimeSpan.Zero);

        private DailyLossGuard NewGuard()
        {
            return new DailyLossGuard(a => { decimal? l; return limits.TryGetValue(a, out l) ? l : null; }, null, () => now);
        }

        [Theory]
        [InlineData("2026-09-29T14:00:00Z", "2026-09-28T22:00:00Z")]   // 10:00 EDT → yesterday 18:00 EDT
        [InlineData("2026-09-29T21:30:00Z", "2026-09-28T22:00:00Z")]   // 17:30 EDT (no-trade window): still that session
        [InlineData("2026-09-29T22:00:00Z", "2026-09-29T22:00:00Z")]   // 18:00 EDT exactly: the new session
        [InlineData("2026-12-01T15:00:00Z", "2026-11-30T23:00:00Z")]   // winter (EST, UTC−5)
        [InlineData("2026-11-02T15:00:00Z", "2026-11-01T23:00:00Z")]   // the Monday after the November change
        public void TheSessionStartsAt18NewYork(string at, string expected)
        {
            now = DateTimeOffset.Parse(at);
            Assert.Equal(DateTimeOffset.Parse(expected), NewGuard().SessionStart(now));
        }

        [Fact]
        public void TheDesignExample()
        {
            // Limit 500: −250 realized, then a trade whose unrealized reaches −250 → the loss is 500: blocked there.
            var g = NewGuard();
            Assert.Equal(DailyLossDecision.None, g.Update(Sim, -250, 0));
            string why;
            Assert.True(g.CanRisk(Sim, 250m, out why));        // room exactly equal to the risk: allowed
            Assert.False(g.CanRisk(Sim, 300m, out why));
            Assert.Contains("250 USD of the daily loss limit is left", why);
            Assert.Equal(DailyLossDecision.None, g.Update(Sim, -250, -249.99));
            Assert.Equal(DailyLossDecision.BlockNow, g.Update(Sim, -250, -250));
            Assert.Equal(DailyLossDecision.Blocked, g.Update(Sim, -250, -260));   // once: later readings say Blocked
            var st = g.Status(Sim);
            Assert.True(st.Blocked);
            Assert.Equal(0m, st.RoomUsd);
            Assert.False(g.CanRisk(Sim, 1m, out why));
        }

        [Fact]
        public void ProfitsGiveRoomBackUpToTheLimit()
        {
            var g = NewGuard();
            g.Update(Sim, -250, 250);
            Assert.Equal(500m, g.Status(Sim).RoomUsd);
            g.Update(Sim, 400, 0);                               // in profit: room is the limit, not more
            Assert.Equal(0m, g.Status(Sim).LossUsd);
            Assert.Equal(500m, g.Status(Sim).RoomUsd);
        }

        [Fact]
        public void TheBlockHoldsUntilTheNextSessionWhateverHappens()
        {
            var g = NewGuard();
            g.Update(Sim, -600, 0);
            Assert.Equal(DailyLossDecision.Blocked, g.Update(Sim, 100, 0));   // the loss recovered: still blocked
            limits[Sim] = 5000m;                                             // the limit raised: still blocked
            Assert.True(g.IsBlocked(Sim));
            limits[Sim] = null;                                              // the limit removed: still blocked
            Assert.True(g.IsBlocked(Sim));
            now = new DateTimeOffset(2026, 9, 29, 22, 0, 0, TimeSpan.Zero);  // 18:00 New York: a new session
            Assert.False(g.IsBlocked(Sim));
        }

        [Fact]
        public void UnknownPnlRefusesEntriesClosesNothingAndAlertsOnce()
        {
            var g = NewGuard();
            Assert.Equal(DailyLossDecision.UnknownNow, g.Update(Sim, null, 0));
            Assert.Equal(DailyLossDecision.Unknown, g.Update(Sim, 0, double.NaN));
            string why;
            Assert.False(g.CanRisk(Sim, 1m, out why));
            Assert.Contains("cannot be read", why);
            Assert.False(g.IsBlocked(Sim));
            Assert.True(g.Status(Sim).Unknown);
            Assert.Equal(DailyLossDecision.None, g.Update(Sim, -10, 0));      // readable again
            Assert.True(g.CanRisk(Sim, 1m, out why));
            Assert.Equal(DailyLossDecision.UnknownNow, g.Update(Sim, null, null));   // a new outage alerts again
        }

        [Fact]
        public void NoLimitMeansNoLimit()
        {
            var g = NewGuard();
            Assert.Equal(DailyLossDecision.None, g.Update("Other", -100000, 0));
            string why;
            Assert.True(g.CanRisk("Other", 1000000m, out why));
            Assert.Null(g.Status("Other").RoomUsd);
        }

        [Fact]
        public void NoLimitRaisesNoUnknownAlert()
        {
            var g = NewGuard();
            Assert.Equal(DailyLossDecision.None, g.Update("Other", null, null));
            Assert.False(g.Status("Other").Unknown);
        }

        [Fact]
        public void AnInvalidLimitNeverBlocksButRefusesEntries()
        {
            limits[Sim] = 0m;                                  // Settings → Risk refuses 0; a hand-edited file might not
            var g = NewGuard();
            Assert.Equal(DailyLossDecision.None, g.Update(Sim, -1000, 0));
            Assert.False(g.IsBlocked(Sim));
            string why;
            Assert.False(g.CanRisk(Sim, 1m, out why));
            Assert.Contains("not a valid amount", why);
        }

        [Fact]
        public void ABlockSurvivesARestartInTheSameSessionOnly()
        {
            var g = NewGuard();
            g.Update(Sim, -500, 0);
            var json = g.ToJson();
            var again = NewGuard();
            again.LoadJson(json);
            Assert.True(again.IsBlocked(Sim));
            Assert.Equal(DailyLossDecision.Blocked, again.Update(Sim, 0, 0));
            now = now.AddDays(1);                                            // the next session
            var tomorrow = NewGuard();
            tomorrow.LoadJson(json);
            Assert.False(tomorrow.IsBlocked(Sim));
        }
    }
}
