using System;
using AgentBridge.Core.Wire;

namespace AgentBridge.Core.Plans
{
    /// <summary>How readable a host chart is right now (T-139).</summary>
    public enum HostChartStatus
    {
        /// <summary>The chart is open, its Agent Bridge Helper is ready and its instrument and period were read.</summary>
        Ready,
        /// <summary>No open chart has this id (closed, or an id from before a restart).</summary>
        NotOpen,
        /// <summary>The chart is open but has no ready helper (not added, or still loading after a reload).</summary>
        HelperNotReady,
        /// <summary>Something else stopped the read. Fail closed: treated like a change.</summary>
        Unreadable
    }

    /// <summary>
    /// A host chart as it is now, read by the AddOn from its chart registry (T-139, A13). <see cref="Instrument"/> is the
    /// instrument's <c>FullName</c> text; <see cref="Period"/> is null when the chart's bar type has no API period type
    /// (Renko and similar), which the bridge cannot name.
    /// </summary>
    public sealed class HostChartReading
    {
        public HostChartStatus Status;
        public string Instrument;
        public Period Period;

        public static HostChartReading Of(HostChartStatus status) { return new HostChartReading { Status = status }; }
        public static HostChartReading Ready(string instrument, Period period) { return new HostChartReading { Status = HostChartStatus.Ready, Instrument = instrument, Period = period }; }
    }

    /// <summary>What A13 reads from the platform: one host chart, as it is now. Read only.</summary>
    public interface IHostChartWorld
    {
        /// <summary>The chart named by <paramref name="chartId"/> now. Never null: a chart that cannot be read says so in its status.</summary>
        HostChartReading ReadHostChart(string chartId);
    }

    /// <summary>The outcome of A13 for one plan.</summary>
    public sealed class HostChartVerdict
    {
        public bool Passed;
        /// <summary><see cref="HostChartCheck.Changed"/> or <see cref="HostChartCheck.Unknown"/>; null when the check passed.</summary>
        public string Code;
        /// <summary>The sentence for the trader and the agent; null when the check passed.</summary>
        public string Reason;
        /// <summary>One line for <c>check_plan</c>: the code and reason, or what matched.</summary>
        public string Detail;
    }

    /// <summary>
    /// T-139, A13 (PLANS.md §5.2): a plan keeps the chart it was written for. Chart ids (c5, c12 …) are assigned per build
    /// and can move after an install, so a draft written for the 1-minute chart could otherwise be armed on whatever chart
    /// the id names later. At draft time the bridge records the chart's instrument and period (<see cref="Record"/>, from its
    /// own chart registry, never from the agent); A13 then runs <b>last</b> at the trader's Arm, the pop-up's Approve,
    /// Continue after <c>held</c>, when the management plan of a trade starts and in <c>check_plan</c>: the chart that
    /// <c>hostChartId</c> names now must be open, have its helper ready and show the stored instrument (compared as
    /// <c>FullName</c> text) and period exactly, and the record must have been taken in this load of the bridge (chart ids
    /// restart with every load). <b>It only adds refusals</b>: it runs after every other arm check, so it can turn a pass
    /// into a refusal and nothing else, and it places, changes or cancels no order (D-001).
    /// <para>
    /// <see cref="LostReason"/> is the same comparison at run time (D-016): the engine asks it before it judges a bar of an armed
    /// plan and before it sends an order, and ends the plan cancelled HOST_CHART_LOST when the chart is no longer the one the
    /// plan was written for.
    /// </para>
    /// </summary>
    public static class HostChartCheck
    {
        public const string Changed = "HOST_CHART_CHANGED";
        public const string Unknown = "HOST_CHART_UNKNOWN";

        /// <summary>The sentence of <see cref="Unknown"/>: a plan with no stored chart is redrafted, never armed.</summary>
        public const string UnknownReason =
            "no chart is recorded for this plan (it was drafted before host-chart safety, or its chart could not be read then): redraft";

        /// <summary>
        /// The sentence of <see cref="Unknown"/> for a record taken in an earlier load of the bridge: chart ids restart with every
        /// load, so the chart that "c5" names now may be another one. Redraft.
        /// </summary>
        public const string RestartedReason = "the bridge restarted since this plan was written: redraft";

        /// <summary>
        /// Draft time (POST and PUT /v1/plans): the chart a plan is being written for, as the world shows it now. Null when it
        /// cannot be recorded (not open, no ready helper, or a bar type without an API period): the plan then has no chart
        /// and A13 answers <see cref="Unknown"/> until it is redrafted.
        /// </summary>
        public static HostChartRef Record(IHostChartWorld world, string chartId)
        {
            if (world == null) throw new ArgumentNullException("world");
            var r = world.ReadHostChart(chartId);
            if (r == null || r.Status != HostChartStatus.Ready || string.IsNullOrEmpty(r.Instrument) || r.Period == null) return null;
            return new HostChartRef(r.Instrument, r.Period);
        }

        /// <summary>A13 for a stored plan. Read only.</summary>
        public static HostChartVerdict Run(Plan p, IHostChartWorld world)
        {
            string body;
            switch (Find(p, world, out body))
            {
                case Finding.Same: return new HostChartVerdict { Passed = true, Detail = body };
                case Finding.NoRecord: return Fail(Unknown, UnknownReason);
                case Finding.OtherLoad: return Fail(Unknown, RestartedReason);
                case Finding.NoHelper: return Fail(Changed, body + ": wait until it is ready, or redraft");
                default: return Fail(Changed, body + ": redraft");
            }
        }

        /// <summary>
        /// D-016 at run time: an armed plan must still watch the chart it was written for. Null while it does; else the
        /// sentence for the alert, e.g. <c>written for MNQ 12-26 · 1 Minute; c5 is now MNQ 12-26 · 5 Minute</c>. The same
        /// comparison as A13, so a chart that is not open, has no ready helper, cannot be read, shows another instrument or
        /// period, or a plan with no record of this load all count as lost: fail closed, and the engine ends the plan cancelled
        /// HOST_CHART_LOST with an alert and sends nothing. Read only (no RunOnChart: the AddOn's registry read is a plain
        /// property read, as S4 and A6 do), so it is safe on the chart's thread and off it.
        /// </summary>
        public static string LostReason(Plan p, IHostChartWorld world)
        {
            string body;
            switch (Find(p, world, out body))
            {
                case Finding.Same: return null;
                case Finding.NoRecord: return "no chart is recorded for this plan";
                case Finding.OtherLoad: return "the bridge restarted since this plan was written";
                default: return body;
            }
        }

        /// <summary>
        /// The chart a plan was written for, in plain words, for the card and the pop-up (the trader reviews this before Arm).
        /// </summary>
        public static string WrittenForText(Plan p)
        {
            if (p == null) throw new ArgumentNullException("p");
            var d = p.Draft;
            if (p.HostChart != null && p.HostChart.FromThisLoad) return "Written for the " + p.HostChart.Describe() + " chart (" + d.HostChartId + ")";
            if (p.HostChart != null)
                return "Written for the " + p.HostChart.Describe() + " chart (" + d.HostChartId + ") before the bridge restarted"
                    + (p.State == PlanState.Draft ? ": it cannot be armed. Ask the agent to redraft it." : ".");
            return "No chart is recorded for this plan (" + d.Instrument + ", " + d.HostChartId + ")"
                + (p.State == PlanState.Draft ? ": it cannot be armed. Ask the agent to redraft it." : ": it was drafted before host-chart safety.");
        }

        private enum Finding { Same, NoRecord, OtherLoad, NotOpen, NoHelper, Unreadable, NoPeriod, Different }

        /// <summary>
        /// The one comparison behind A13 and the run-time check. <paramref name="body"/> is what to say: for <see cref="Finding.Same"/>
        /// the line for check_plan, otherwise <c>written for X; c5 …</c> without the advice that closes an arm-time reason.
        /// </summary>
        private static Finding Find(Plan p, IHostChartWorld world, out string body)
        {
            if (p == null) throw new ArgumentNullException("p");
            if (world == null) throw new ArgumentNullException("world");
            body = null;
            var written = p.HostChart;
            if (written == null) return Finding.NoRecord;
            if (!written.FromThisLoad) return Finding.OtherLoad;
            string id = p.Draft.HostChartId;
            string prefix = "written for " + written.Describe() + "; " + id + " ";
            var now = world.ReadHostChart(id);
            if (now == null || now.Status == HostChartStatus.Unreadable || (now.Status == HostChartStatus.Ready && string.IsNullOrEmpty(now.Instrument)))
            {
                body = prefix + "cannot be read now";
                return Finding.Unreadable;
            }
            if (now.Status == HostChartStatus.NotOpen)
            {
                body = prefix + "is not open now";
                return Finding.NotOpen;
            }
            if (now.Status == HostChartStatus.HelperNotReady)
            {
                body = prefix + "has no ready Agent Bridge Helper now";
                return Finding.NoHelper;
            }
            if (now.Status != HostChartStatus.Ready)   // fail closed on anything else
            {
                body = prefix + "cannot be read now";
                return Finding.Unreadable;
            }
            if (now.Period == null)
            {
                body = prefix + "is now " + now.Instrument + " · a bar type this bridge cannot name";
                return Finding.NoPeriod;
            }
            var shown = new HostChartRef(now.Instrument, now.Period);
            if (!written.Equals(shown))
            {
                body = prefix + "is now " + shown.Describe();
                return Finding.Different;
            }
            body = id + " shows " + written.Describe() + ", the chart this plan was written for";
            return Finding.Same;
        }

        private static HostChartVerdict Fail(string code, string reason)
        {
            return new HostChartVerdict { Passed = false, Code = code, Reason = reason, Detail = code + ": " + reason };
        }
    }
}
