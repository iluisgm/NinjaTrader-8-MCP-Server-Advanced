using System;
using AgentBridge.Core.Telegram;
using Xunit;

namespace AgentBridge.Core.Tests.Telegram
{
    public class SupervisorPolicyTests
    {
        private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-10-19T12:00:00Z");
        [Fact]
        public void OffIsTheDefaultAndStopCancelsAnyBackoff()
        {
            var p = new SupervisorPolicy(); Assert.Equal(SupervisorState.Off, p.State); Assert.False(p.Due(Now));
            p.Enable(true, Now); Assert.True(p.Due(Now)); p.Started(); Assert.False(p.Due(Now));
            p.Observed(false); Assert.Equal(SupervisorState.Running, p.State); p.Observed(true); Assert.Equal(SupervisorState.Degraded, p.State);
            p.Exited(1, Now); Assert.Equal(SupervisorState.Backoff, p.State); p.Enable(false, Now); Assert.False(p.Due(Now.AddHours(1))); Assert.Equal(SupervisorState.Off, p.State);
        }
        [Theory]
        [InlineData(0, SupervisorState.Off)]
        [InlineData(10, SupervisorState.NeedsSetup)]
        [InlineData(11, SupervisorState.NeedsAttention)]
        [InlineData(12, SupervisorState.NeedsAttention)]
        public void PermanentAndCleanCodesNeverRestart(int code, SupervisorState expected)
        {
            var p = new SupervisorPolicy(); p.Enable(true, Now); p.Started(); p.Exited(code, Now);
            Assert.Equal(expected, p.State); Assert.False(p.Due(Now.AddDays(1)));
        }
        [Fact]
        public void LockContentionHasExactlyTenRetriesThenBusyAndNeverCountsAsCrashes()
        {
            var p = new SupervisorPolicy(); p.Enable(true, Now);
            for (int n = 0; n < 10; n++) { p.Exited(13, Now); Assert.Equal(SupervisorState.Starting, p.State); Assert.False(p.Due(Now)); Assert.True(p.Due(Now.AddSeconds(1))); p.Started(); }
            p.Exited(13, Now); Assert.Equal(SupervisorState.Busy, p.State); Assert.False(p.Due(Now.AddDays(1)));
            p.Enable(true, Now); p.Exited(1, Now); Assert.Equal(Now.AddSeconds(5), p.NextStart);
        }
        [Fact]
        public void CrashesUseTheBackoffScheduleThenStopAtFiveInTenMinutes()
        {
            var p = new SupervisorPolicy(); p.Enable(true, Now);
            foreach (var delay in new[] { 5, 15, 60, 300 }) { p.Started(); p.Exited(1, Now); Assert.Equal(Now.AddSeconds(delay), p.NextStart); Assert.Equal(SupervisorState.Backoff, p.State); }
            p.Exited(1, Now); Assert.Equal(SupervisorState.Failed, p.State); Assert.False(p.Due(Now.AddHours(1)));
            p.Enable(true, Now); p.Exited(1, Now); Assert.Equal(Now.AddSeconds(5), p.NextStart);
        }
        [Fact]
        public void OldCrashesExpireAndRequestedExitDoesNotRestart()
        {
            var p = new SupervisorPolicy(); p.Enable(true, Now); p.Exited(1, Now); p.Exited(1, Now.AddMinutes(11));
            Assert.Equal(Now.AddMinutes(11).AddSeconds(5), p.NextStart);
            p.Exited(1, Now, true); Assert.Equal(SupervisorState.Off, p.State); Assert.Null(p.NextStart);
            p.CannotStart("NODE_MISSING"); Assert.Equal(SupervisorState.NotInstalled, p.State); Assert.Null(p.NextStart);
        }
    }
}
