using System.Collections.Generic;
using AgentBridge.Core.Config;
using AgentBridge.Core.Plans;
using AgentBridge.Core.Wire;
using Xunit;

namespace AgentBridge.Core.Tests.Plans
{
    /// <summary>ArmChecks (A1 live part, A4–A6, A13) and the dry-run outcome text (T-077, T-139).</summary>
    public class ArmChecksTests
    {
        private static readonly HostChartRef WrittenFor = new HostChartRef("MNQ 12-26", new Period("Minute", 1));

        private sealed class World : IArmWorld
        {
            public Dictionary<string, string> Kinds = new Dictionary<string, string> { { "Sim101", "sim" }, { "LIVE1", "live" } };
            public bool Connected = true, ChartLive = true;
            public HashSet<string> Drawings = new HashSet<string> { "AB_Z_0003" };
            /// <summary>T-139: the chart as it is now. The default is the chart every fixture plan was written for.</summary>
            public HostChartReading Chart = HostChartReading.Ready("MNQ 12-26", new Period("Minute", 1));
            public bool InstrumentExists(string n) { return n == "MNQ 12-26"; }
            public string AccountKind(string a) { string k; return Kinds.TryGetValue(a, out k) ? k : null; }
            public string HostChartProblem(string id, string inst) { return null; }
            public bool DrawingExists(string tag) { return Drawings.Contains(tag); }
            public bool AccountConnected(string a) { return Connected; }
            public bool HostChartLive(string id) { return ChartLive; }
            public HostChartReading ReadHostChart(string id) { return Chart; }
        }

        private static readonly AdapterRegistry Adapters = new AdapterRegistry(new IPlanAdapter[] { new SampleAdapter() });

        /// <summary>A draft plan with the chart it was written for recorded (T-139); <paramref name="chart"/> false: an older plan with none.</summary>
        private static Plan Plan(string account = "Sim101", bool chart = true)
        {
            var d = EvalFixture.Draft("{'close':'above','level':{'drawing':'AB_Z_0003','edge':'top'}}");
            d.Account = account;
            return new Plan { PlanId = "p_0001", State = PlanState.Draft, Draft = d, HostChart = chart ? WrittenFor : null };
        }

        private static string Live(Plan p, World w, BridgeConfig c = null) { return ArmChecks.Live(p, w, c ?? BridgeConfig.Defaults(), Adapters, id => null); }

        [Fact]
        public void AllGoodOnASimAccount() { Assert.Null(Live(Plan(), new World())); }

        [Fact]
        public void ALiveKindAccountPassesTheSameChecksAsSim()
        {
            // D-063: A5 is gone. A connected account of any kind arms the same way; nothing depends on the kind.
            Assert.Null(Live(Plan("LIVE1"), new World()));
            Assert.Equal("NOT_CONNECTED", Live(Plan("LIVE1"), new World { Connected = false }));
            Assert.Equal(Live(Plan("Sim101"), new World { ChartLive = false }), Live(Plan("LIVE1"), new World { ChartLive = false }));
        }

        [Fact]
        public void A4DisconnectedA6ChartNotLiveAndA1LiveIssues()
        {
            Assert.Equal("NOT_CONNECTED", Live(Plan(), new World { Connected = false }));
            Assert.Equal("HOST_CHART_NOT_LIVE", Live(Plan(), new World { ChartLive = false }));
            var w = new World();
            w.Drawings.Clear();
            Assert.Equal("DRAWING_UNKNOWN", Live(Plan(), w));
            Assert.Equal("ACCOUNT_UNKNOWN", Live(Plan("Nope"), new World()));
        }

        [Fact]
        public void TheDryOutcomeSaysWhatWouldBeSentAndThatNothingWas()
        {
            var p = Plan();
            p.Draft.Side = "short";
            var r = new CheckResult { Qty = 1, CappedFrom = 3, EntryRef = 20100, StopPrice = 20125, RiskUsd = 50 };
            Assert.Equal("WOULD ENTER short 1 (capped from 3) @ 20100.00 stop 20125.00 risk 50.00 USD · nothing was sent (dry run)", DryRun.WouldEnter(p, r));
        }

        // ---- A13 (T-139): the chart a plan was written for. It runs last and can only add a refusal. ----

        private static string LiveSkippingA13(Plan p, World w, BridgeConfig c = null)
        {
            return ArmChecks.LiveWithoutHostChart(p, w, c ?? BridgeConfig.Defaults(), Adapters, id => null);
        }

        [Fact]
        public void WithA13SkippedTheOldArmCasesGiveExactlyTheirOldResults()
        {
            // The original cases above, on plans with no stored chart and a world whose chart differs: nothing of A13 runs.
            var changed = HostChartReading.Ready("MNQ 12-26", new Period("Minute", 2));
            Assert.Null(LiveSkippingA13(Plan(chart: false), new World { Chart = changed }));
            Assert.Null(LiveSkippingA13(Plan("LIVE1", false), new World()));   // D-063: a live-kind account is no different
            Assert.Equal("NOT_CONNECTED", LiveSkippingA13(Plan(chart: false), new World { Connected = false }));
            Assert.Equal("HOST_CHART_NOT_LIVE", LiveSkippingA13(Plan(chart: false), new World { ChartLive = false }));
            var w = new World();
            w.Drawings.Clear();
            Assert.Equal("DRAWING_UNKNOWN", LiveSkippingA13(Plan(chart: false), w));
            Assert.Equal("ACCOUNT_UNKNOWN", LiveSkippingA13(Plan("Nope", false), new World()));
        }

        [Fact]
        public void A13OnlyEverAddsARefusal_OverEveryCombinationOfTheOtherChecks()
        {
            var readings = new[]
            {
                HostChartReading.Ready("MNQ 12-26", new Period("Minute", 1)),     // the chart it was written for
                HostChartReading.Ready("MNQ 12-26", new Period("Minute", 2)),     // the period changed
                HostChartReading.Ready("MES 12-26", new Period("Minute", 1)),     // the instrument changed
                HostChartReading.Of(HostChartStatus.NotOpen),
                HostChartReading.Of(HostChartStatus.HelperNotReady),
                HostChartReading.Of(HostChartStatus.Unreadable),
            };
            int cases = 0, refusedOnlyByA13 = 0;
            foreach (var account in new[] { "Sim101", "LIVE1", "Nope" })
            foreach (var connected in new[] { true, false })
            foreach (var chartLive in new[] { true, false })
            foreach (var drawing in new[] { true, false })
            foreach (var recorded in new[] { true, false })
            foreach (var reading in readings)
            {
                var cfg = BridgeConfig.Defaults();
                var world = new World { Connected = connected, ChartLive = chartLive, Chart = reading };
                if (!drawing) world.Drawings.Clear();
                var plan = Plan(account, recorded);
                string old = LiveSkippingA13(plan, world, cfg), now = ArmChecks.Live(plan, world, cfg, Adapters, id => null);
                cases++;
                if (old != null) Assert.Equal(old, now);                  // a refusal that was there stays exactly as it was
                else if (now != null)
                {
                    refusedOnlyByA13++;                                   // the only new refusals are A13's
                    Assert.True(now.StartsWith(HostChartCheck.Changed + ": ", System.StringComparison.Ordinal) || now == ArmChecks.Failure(HostChartCheck.Unknown, HostChartCheck.UnknownReason), now);
                }
                if (now == null) Assert.Null(old);                        // never a pass that was a refusal
            }
            Assert.Equal(3 * 2 * 2 * 2 * 2 * 6, cases);
            Assert.True(refusedOnlyByA13 > 0);
        }

        [Fact]
        public void A13RunsLastAndAMatchingChartPasses()
        {
            Assert.Null(Live(Plan(), new World()));
            // A refusal from an earlier check wins: A13 is not even asked.
            Assert.Equal("NOT_CONNECTED", Live(Plan(chart: false), new World { Connected = false }));
            Assert.Equal("HOST_CHART_NOT_LIVE", Live(Plan(), new World { ChartLive = false, Chart = HostChartReading.Ready("MNQ 12-26", new Period("Minute", 2)) }));
        }

        [Fact]
        public void A13RefusesAChangedPeriodAndAnOlderPlanWithTheReasonInTheFailure()
        {
            var changed = Live(Plan(), new World { Chart = HostChartReading.Ready("MNQ 12-26", new Period("Minute", 2)) });
            Assert.Equal("HOST_CHART_CHANGED: written for MNQ 12-26 · 1 Minute; c3 is now MNQ 12-26 · 2 Minute: redraft", changed);
            Assert.Equal("HOST_CHART_UNKNOWN: " + HostChartCheck.UnknownReason, Live(Plan(chart: false), new World()));
        }

        [Fact]
        public void TheFailureStringSplitsIntoTheCodeAndTheSentence()
        {
            string code, message;
            ArmChecks.SplitFailure("NOT_CONNECTED", out code, out message);
            Assert.Equal(("NOT_CONNECTED", "Check failed: NOT_CONNECTED."), (code, message));          // a plain code keeps exactly its old message
            ArmChecks.SplitFailure(ArmChecks.Failure("HOST_CHART_CHANGED", "written for A; c3 is now B: redraft"), out code, out message);
            Assert.Equal(("HOST_CHART_CHANGED", "written for A; c3 is now B: redraft"), (code, message));   // split at the first ": " only
            ArmChecks.SplitFailure("some: text", out code, out message);                                  // not code-shaped: kept whole
            Assert.Equal(("some: text", "Check failed: some: text."), (code, message));
            ArmChecks.SplitFailure(": no code", out code, out message);
            Assert.Equal((": no code", "Check failed: : no code."), (code, message));
            Assert.Equal("CODE", ArmChecks.Failure("CODE", null));
        }
    }
}
