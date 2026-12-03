using System;
using System.Collections.Generic;
using System.IO;
using AgentBridge.Core.Config;
using AgentBridge.Core.Json;
using AgentBridge.Core.Risk;
using Xunit;

namespace AgentBridge.Core.Tests.Risk
{
    /// <summary>
    /// D-068 (owner answers A-13, A-19): the daily-loss guard is a per-account toggle. Off: it does nothing (no tracking, no block, no refusal,
    /// even with an invalid limit), and turning it off lifts a block at once. On: today's D-041 behavior, identically on every account kind.
    /// The limit counts realized plus unrealized loss together.
    /// </summary>
    public class DailyLossToggleTests : IDisposable
    {
        private readonly string dir = Path.Combine(Path.GetTempPath(), "ab-toggle-" + Guid.NewGuid().ToString("N"));
        private DateTimeOffset now = new DateTimeOffset(2026, 9, 29, 14, 0, 0, TimeSpan.Zero);
        private readonly Dictionary<string, decimal?> limits = new Dictionary<string, decimal?> { { "Sim101", 500m }, { "LIVE-TEST", 500m } };
        private readonly HashSet<string> off = new HashSet<string>();

        public DailyLossToggleTests() { Directory.CreateDirectory(dir); }

        public void Dispose() { try { Directory.Delete(dir, true); } catch (IOException) { } }

        private DailyLossGuard Guard()
        {
            return new DailyLossGuard(a => { decimal? l; return limits.TryGetValue(a, out l) ? l : null; }, null, () => now, a => !off.Contains(a));
        }

        [Fact]
        public void WithTheGuardOffNothingIsTrackedBlockedOrRefused_EvenForAnInvalidLimit()
        {
            off.Add("Sim101");
            var g = Guard();
            Assert.Equal(DailyLossDecision.None, g.Update("Sim101", -9999, -9999));
            string why;
            Assert.True(g.CanRisk("Sim101", 100000m, out why));
            Assert.Null(why);
            Assert.False(g.IsBlocked("Sim101"));
            var st = g.Status("Sim101");
            Assert.False(st.Guard);
            Assert.False(st.Blocked);
            Assert.Null(st.LossUsd);
            Assert.Equal(500m, st.LimitUsd);   // the limit is kept for the window
            limits["Sim101"] = -1m;            // invalid, hand-edited: still nothing
            Assert.True(g.CanRisk("Sim101", 1m, out why));
            Assert.Equal(DailyLossDecision.None, g.Update("Sim101", -10, 0));
        }

        [Fact]
        public void WithTheGuardOnTheLimitBlocksAtRealizedPlusUnrealized_A19()
        {
            var g = Guard();
            // limit 500, realized loss 300, the unrealized loss reaches 200: total 500 → everything is cancelled and closed
            Assert.Equal(DailyLossDecision.None, g.Update("Sim101", -300, -199));
            Assert.Equal(DailyLossDecision.BlockNow, g.Update("Sim101", -300, -200));
            string why;
            Assert.False(g.CanRisk("Sim101", 1m, out why));
            Assert.True(g.Status("Sim101").Guard);
            Assert.True(g.IsBlocked("Sim101"));
        }

        [Fact]
        public void TurningTheGuardOffLiftsTheBlockAtOnceAndTurningItOnAgainStartsFresh()
        {
            var g = Guard();
            g.Update("Sim101", -500, 0);
            Assert.True(g.IsBlocked("Sim101"));
            off.Add("Sim101");                                  // the trader's own act
            Assert.Equal(DailyLossDecision.Lifted, g.Update("Sim101", -500, 0));
            Assert.False(g.IsBlocked("Sim101"));
            string why;
            Assert.True(g.CanRisk("Sim101", 100m, out why));
            Assert.Equal(DailyLossDecision.None, g.Update("Sim101", -500, 0));   // lifted once
            off.Remove("Sim101");
            // on again: tracked from the next reading; the loss is still the session's, so it blocks again at once if it is still at the limit
            Assert.Equal(DailyLossDecision.BlockNow, g.Update("Sim101", -500, 0));
        }

        [Fact]
        public void TheBlockFileNoLongerBlocksAnAccountWhoseGuardIsOff()
        {
            var g = Guard();
            g.Update("Sim101", -500, 0);
            var saved = g.ToJson();
            off.Add("Sim101");
            var again = Guard();
            again.LoadJson(saved);
            Assert.False(again.IsBlocked("Sim101"));
            Assert.Equal(DailyLossDecision.Lifted, again.Update("Sim101", -500, 0));
        }

        [Fact]
        public void ASimKindAndALiveKindAccountGetTheSameResults()
        {
            // The guard has no notion of kind at all; the two accounts differ only in name.
            var g = Guard();
            foreach (var name in new[] { "Sim101", "LIVE-TEST" })
            {
                Assert.Equal(DailyLossDecision.None, g.Update(name, -100, 0));
                Assert.Equal(DailyLossDecision.BlockNow, g.Update(name, -300, -200));
                Assert.Equal(DailyLossDecision.Blocked, g.Update(name, -300, -250));
            }
        }

        [Fact]
        public void TheWholeGuardStatusIsOneEntryWithGuardAtItsTopLevel()
        {
            var g = Guard();
            off.Add("LIVE-TEST");
            g.Update("Sim101", -100, 0);
            var on = g.Status("Sim101").EntryJson("Sim101", TimeZoneInfo.Utc);
            Assert.Equal("Sim101", on.GetString("account"));
            Assert.Equal("on", on.GetString("guard"));
            Assert.Equal(100, on.Get("status").GetDouble("lossUsd"));
            Assert.Equal(400, on.Get("status").GetDouble("roomUsd"));
            var offJson = g.Status("LIVE-TEST").EntryJson("LIVE-TEST", TimeZoneInfo.Utc);
            Assert.Equal("off", offJson.GetString("guard"));
            Assert.Equal(500, offJson.Get("status").GetDouble("limitUsd"));
            Assert.Equal(JsonKind.Null, offJson.Get("status").Get("lossUsd").Kind);
            Assert.False(offJson.Get("status").GetBool("blocked"));
        }

        // ---- the stored toggle (RiskSettings) and the migration ----

        private RiskSettings Load()
        {
            string warning;
            var r = RiskSettings.Load(dir, out warning);
            Assert.Null(warning);
            return r;
        }

        [Fact]
        public void NoRecordMeansOff_AndSavingALimitTurnsItOn()
        {
            var r = Load();
            Assert.False(r.GuardOn("Sim101"));
            r.Set("Sim101", 500m);
            Assert.True(r.GuardOn("Sim101"));
            Assert.True(Load().GuardOn("Sim101"));
        }

        [Fact]
        public void AnOldFileWithLimitsAndNoToggleKeyMigratesToOn()
        {
            File.WriteAllText(Path.Combine(dir, RiskSettings.FileName), "{\"dailyLossLimitUsd\":{\"Sim101\":500,\"Sim102\":250}}");
            var r = Load();
            Assert.True(r.GuardOn("Sim101"));
            Assert.True(r.GuardOn("Sim102"));
            Assert.False(r.GuardOn("Sim103"));
            r.SetGuard("Sim102", false);   // the next save writes the new key
            var text = File.ReadAllText(Path.Combine(dir, RiskSettings.FileName));
            Assert.Contains("dailyLossGuard", text);
            var back = Load();
            Assert.True(back.GuardOn("Sim101"));
            Assert.False(back.GuardOn("Sim102"));
            Assert.Equal(250m, back.LimitFor("Sim102"));   // the limit is kept while the guard is off: flipping back needs no retyping
        }

        [Fact]
        public void TheGuardCannotBeTurnedOnWithoutALimit_AndOffKeepsTheLimit()
        {
            var r = Load();
            var ex = Assert.Throws<ArgumentException>(() => r.SetGuard("Sim101", true));
            Assert.Contains("Enter a limit first", ex.Message);
            r.Set("Sim101", 500m);
            r.SetGuard("Sim101", false);
            Assert.False(r.GuardOn("Sim101"));
            Assert.Equal(500m, r.LimitFor("Sim101"));
            r.SetGuard("Sim101", true);
            Assert.True(r.GuardOn("Sim101"));
        }

        [Fact]
        public void EditingTheLimitOfAnAccountWhoseGuardIsOffKeepsItOff_RemovingTheLimitRemovesTheToggle()
        {
            var r = Load();
            r.Set("Sim101", 500m);
            r.SetGuard("Sim101", false);
            r.Set("Sim101", 700m);
            Assert.False(r.GuardOn("Sim101"));
            Assert.Equal(700m, r.LimitFor("Sim101"));
            r.Set("Sim101", null);
            Assert.False(r.GuardOn("Sim101"));
            r.Set("Sim101", 100m);
            Assert.True(r.GuardOn("Sim101"));   // a first limit for an account with no record is on
        }

        [Fact]
        public void ABadToggleKeyMakesTheWholeFileUnreadableWithAWarning()
        {
            File.WriteAllText(Path.Combine(dir, RiskSettings.FileName), "{\"dailyLossLimitUsd\":{\"Sim101\":500},\"dailyLossGuard\":{\"Sim101\":\"yes\"}}");
            string warning;
            var r = RiskSettings.Load(dir, out warning);
            Assert.NotNull(warning);
            Assert.Null(r.LimitFor("Sim101"));
            Assert.False(r.GuardOn("Sim101"));
        }

        [Fact]
        public void AnAccountWithAToggleButNoLimitHasNoGuard()
        {
            File.WriteAllText(Path.Combine(dir, RiskSettings.FileName), "{\"dailyLossLimitUsd\":{},\"dailyLossGuard\":{\"Sim101\":true}}");
            Assert.False(Load().GuardOn("Sim101"));
        }
    }
}
