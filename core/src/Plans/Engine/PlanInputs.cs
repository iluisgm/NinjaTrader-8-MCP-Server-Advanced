using System;
using System.Collections.Generic;

namespace AgentBridge.Core.Plans
{
    /// <summary>
    /// Evaluates what the trigger checks need on one closed bar of the host chart (T-073, T-076): the condition with its
    /// trace, the stop (entry and scale_in) and the trader's sizer. Used by check_plan (<see cref="TriggerChecks.Check"/>)
    /// and by the engine (<see cref="TriggerChecks.Evaluate"/>), so both read the market the same way. Pure: all state is
    /// in <paramref name="ctx"/>.
    /// </summary>
    public static class PlanInputs
    {
        public static TriggerInput Build(Plan plan, EvalContext ctx, DateTimeOffset triggerBarTime, TimeSpan barPeriod)
        {
            if (plan == null) throw new ArgumentNullException("plan");
            if (ctx == null) throw new ArgumentNullException("ctx");
            var d = plan.Draft;
            var trace = new List<ConditionTrace>();
            var input = new TriggerInput { TriggerBarTime = triggerBarTime, BarPeriod = barPeriod, Trace = trace };
            input.Condition = Evaluator.Condition(d.Trigger, ctx, trace);
            if (d.Intent != PlanDraft.IntentScaleOut && d.Stop != null) input.Stop = Evaluator.Stop(d.Stop, ctx);
            if (d.Sizing != null && d.Sizing.Sizer != null)
            {
                var sizer = d.Sizing.Sizer;
                input.Sizer = (entryRef, stop, riskUsd) => Evaluator.Sizer(sizer, ctx, entryRef, stop, riskUsd);
            }
            return input;
        }
    }
}
