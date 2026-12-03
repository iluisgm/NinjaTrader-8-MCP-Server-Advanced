using System;
using System.Linq;
using AgentBridge.Core.Json;
using AgentBridge.Core.Plans;

namespace AgentBridge.Core.Wire
{
    /// <summary>
    /// CheckResult on the wire (PLANS.md §5.3; POST /v1/plans/check, check_plan, plans' lastCheck). Each check is
    /// { id, passed, detail }: the key is "passed", not "pass", which the credential scrubber would blank (D-029).
    /// </summary>
    public static class CheckResultWire
    {
        public static JsonValue ToJson(CheckResult r, TimeZoneInfo tz)
        {
            var cond = J.Obj().Add("value", r.ConditionValue.HasValue ? J.B(r.ConditionValue.Value) : JsonValue.Null())
                .Add("detail", J.Arr(r.ConditionDetail.Select(t => t.ToJson())));
            if (r.ConditionError != null) cond.Add("error", J.S(r.ConditionError));
            var o = J.Obj()
                .Add("at", J.S(WireTime.Format(r.At, tz)))
                .Add("planId", J.S(r.PlanId))
                .Add("revision", r.Revision.HasValue ? J.I(r.Revision.Value) : JsonValue.Null())
                .Add("triggerBarTime", J.S(r.TriggerBarTime.HasValue ? WireTime.Format(r.TriggerBarTime.Value, tz) : null))
                .Add("condition", cond)
                .Add("checks", J.Arr(r.Checks.Select(c => J.Obj().Add("id", J.S(c.Id)).Add("passed", J.B(c.Passed)).Add("detail", J.S(c.Detail)))))
                .Add("entryRef", J.N(r.EntryRef))
                .Add("stopPrice", J.N(r.StopPrice))
                .Add("qty", r.Qty.HasValue ? J.I(r.Qty.Value) : JsonValue.Null())
                .Add("riskUsd", J.N(r.RiskUsd));
            if (r.CappedFrom.HasValue) o.Add("cappedFrom", J.I(r.CappedFrom.Value));
            return o.Add("wouldEnter", J.B(r.WouldEnter)).Add("issues", J.Arr(r.Issues.Select(i => i.ToJson())));
        }
    }
}
