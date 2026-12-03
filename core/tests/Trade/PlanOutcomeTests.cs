using System;
using AgentBridge.Core.Config;
using AgentBridge.Core.Json;
using AgentBridge.Core.Plans;
using AgentBridge.Core.Trade;
using Xunit;

namespace AgentBridge.Core.Tests.Trade
{
    /// <summary>How the plan an entry started reads as an outcome state (spec §2.4): a submitted order is not a fill.</summary>
    public class PlanOutcomeTests
    {
        private static readonly DateTimeOffset Now = new DateTimeOffset(2026, 9, 25, 9, 40, 1, TimeSpan.FromHours(-4));
        private static readonly InstrumentFacts Mnq = new InstrumentFacts { FullName = "MNQ 12-26", TickSize = 0.25, PointValue = 2 };

        private static PlanStore Store() { return new PlanStore(BridgeConfig.Parse("{\"maxQtyCeiling\":3}"), () => Now); }

        private static Plan Armed(PlanStore s)
        {
            var body = BridgeJson.Parse("{\"requestId\":\"enter-0001\",\"account\":\"Sim101\",\"instrument\":\"MNQ 12-26\",\"hostChartId\":\"c1\",\"side\":\"long\",\"qty\":2,\"stop\":{\"type\":\"ticks\",\"ticks\":40}}");
            var d = s.CreateDraft(EnterNow.Build(TradeRequests.ParseEnter(body), Mnq));
            var r = s.Arm(d.PlanId, d.Revision, d.Hash, Now, p => null);
            Assert.True(r.Ok, r.Code + " " + r.Message);
            return r.Plan;
        }

        private static ActionResult Describe(Plan p, int? expected = 2)
        {
            var r = new ActionResult { RequestId = "enter-0001", ActionId = "t_0001", Action = TradeAction.Enter, Account = "Sim101" };
            PlanOutcome.Describe(r, p, expected);
            return r;
        }

        [Fact]
        public void ArmedAndTriggeredAreAcceptedNotFilled()
        {
            var s = Store();
            var armed = Armed(s);
            var a = Describe(armed);
            Assert.Equal(ActionState.Accepted, a.State);
            Assert.False(a.Final);
            Assert.Equal(SentState.Yes, a.Sent);
            Assert.Equal(armed.PlanId, a.PlanId);
            Assert.Null(a.Fill);
            var t = s.MarkTriggered(armed.PlanId, Now);
            Assert.Equal(ActionState.Accepted, Describe(t).State);   // the entry is out: still not a fill
        }

        [Fact]
        public void FilledIsCompletedAndAPartialFillIsMarkedPartial()
        {
            var s = Store();
            var t = s.MarkTriggered(Armed(s).PlanId, Now);
            var full = s.MarkFilled(t.PlanId, new PlanResult { EntryOrderId = "e", StopOrderId = "s", FilledQty = 2, AvgFillPrice = 20000.25, StopPrice = 19990, RiskUsd = 40 });
            var r = Describe(full);
            Assert.Equal(ActionState.Completed, r.State);
            Assert.True(r.Final);
            Assert.Equal(2, r.Fill.FilledQty);
            Assert.False(r.Fill.Partial);
            Assert.Equal(20000.25, r.Fill.AvgPrice);
            var part = Describe(full, 3);
            Assert.True(part.Fill.Partial);
            Assert.Equal(ActionState.Completed, part.State);
            Assert.Equal(3, part.Fill.RequestedQty);
            Assert.False(Describe(full, null).Fill.Partial);   // unknown expected size: not called partial
        }

        [Theory]
        [InlineData("ENTRY_REJECTED", false)]
        [InlineData("STOP_REJECTED", true)]
        [InlineData("STOP_UNPLACEABLE", true)]
        [InlineData("INTERRUPTED", false)]
        public void FailedIsRejectedWithThePlansOwnCode_AndAStopRuleFlattenIsSaid(string reason, bool flattened)
        {
            var s = Store();
            var failed = s.MarkFailed(s.MarkTriggered(Armed(s).PlanId, Now).PlanId, reason);
            var r = Describe(failed);
            Assert.Equal(ActionState.Rejected, r.State);
            Assert.Equal(reason, r.Reason.Code);
            Assert.Equal(SentState.Yes, r.Sent);
            Assert.Equal(flattened, r.Warnings.Contains("FLATTENED_BY_STOP_RULE"));
        }

        [Fact]
        public void ADryRunIsCompletedWithItsWarning_AnyOtherTriggerCancelIsRejected()
        {
            var s = Store();
            var dry = s.MarkCancelled(Armed(s).PlanId, PlanState.DryRunWouldEnter);
            var r = Describe(dry);
            Assert.Equal(ActionState.Completed, r.State);
            Assert.Equal(new[] { "DRY_RUN_WOULD_ENTER" }, r.Warnings.ToArray());
            var s2 = Store();
            var cancelled = s2.MarkCancelled(Armed(s2).PlanId, "STOP_TOO_CLOSE");
            var c = Describe(cancelled);
            Assert.Equal(ActionState.Rejected, c.State);
            Assert.Equal("STOP_TOO_CLOSE", c.Reason.Code);
        }

        [Fact]
        public void ADisarmedPlanEndedWithoutAnEntryAndAHeldOneIsPending()
        {
            var s = Store();
            var p = Armed(s);
            var held = s.Hold(p.PlanId, PlanState.DataDropped);
            Assert.Equal(ActionState.Pending, Describe(held).State);
            Assert.False(Describe(held).Final);
            var gone = s.DisarmByAgent(p.PlanId, Now);
            var r = Describe(gone);
            Assert.Equal(ActionState.Rejected, r.State);
            Assert.Equal("DISARMED_BY_AGENT", r.Reason.Code);
        }

        [Fact]
        public void AMissingPlanIsUnknownNotInventedAsDone()
        {
            var r = Describe(null);
            Assert.Equal(ActionState.Unknown, r.State);
            Assert.Equal(SentState.Maybe, r.Sent);
        }

        [Fact]
        public void TheCeilingCutOfARiskSizedEntryIsReadFromTheLastCheckAndWarned()
        {
            var s = Store();
            var body = BridgeJson.Parse("{\"requestId\":\"enter-0001\",\"account\":\"Sim101\",\"instrument\":\"MNQ 12-26\",\"hostChartId\":\"c1\",\"side\":\"long\",\"riskUsd\":100,\"stop\":{\"type\":\"price\",\"price\":19990}}");
            var d = s.CreateDraft(EnterNow.Build(TradeRequests.ParseEnter(body), Mnq));
            var armed = s.Arm(d.PlanId, d.Revision, d.Hash, Now, p => null).Plan;
            s.SetLastCheck(armed.PlanId, BridgeJson.Parse("{\"qty\":3,\"cappedFrom\":5}"));
            var filled = s.MarkFilled(s.MarkTriggered(armed.PlanId, Now).PlanId, new PlanResult { FilledQty = 3, AvgFillPrice = 20000, StopPrice = 19990 });
            Assert.Equal(5, PlanOutcome.CappedFrom(filled));
            Assert.Equal(new[] { "QTY_CAPPED_TO_CEILING" }, Describe(filled, 3).Warnings.ToArray());
            Assert.Null(PlanOutcome.CappedFrom(Armed(Store())));
        }
    }
}
