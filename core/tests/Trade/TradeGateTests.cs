using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using AgentBridge.Core.Trade;
using Xunit;

namespace AgentBridge.Core.Tests.Trade
{
    /// <summary>
    /// The gate (spec §2.1, D-062 to D-069) over shared/vectors/trade/gate.json, the same table the fake bridge's decideGate runs. Every case
    /// that names an account kind has a twin with the other kind and the same answer: the kind changes nothing (D-063).
    /// </summary>
    public class TradeGateTests
    {
        private static JsonValue Doc() { return BridgeJson.Parse(File.ReadAllText(Path.Combine(RepoPaths.Vectors("trade"), "gate.json"))); }

        public static IEnumerable<object[]> Cases()
        {
            return Doc().Get("cases").Items.Select((c, i) => new object[] { i, c.GetString("case") });
        }

        private static PositionNow Pos(JsonValue v) { return v.Kind == JsonKind.Null ? null : new PositionNow(v.GetString("side"), v.GetInt("qty")); }

        private static JsonValue Merged(JsonValue defaults, JsonValue c)
        {
            var m = JsonValue.NewObject();
            foreach (var kv in defaults.Properties) m.Set(kv.Key, kv.Value);
            foreach (var kv in c.Properties) m.Set(kv.Key, kv.Value);
            return m;
        }

        internal static GateInput From(JsonValue m)
        {
            Func<string, int?> num = k => m.Get(k).Kind == JsonKind.Null ? (int?)null : m.GetInt(k);
            return new GateInput
            {
                Op = m.GetString("op"), AccountKind = m.GetString("accountKind"), AgentOn = m.GetBool("agentOn"), AccountKnown = m.GetBool("accountKnown"),
                AccountConnected = m.GetBool("accountConnected"), OrdersSwitch = m.GetString("ordersSwitch"), PlansSwitch = m.GetBool("plansSwitch"),
                DailyLossGuard = m.GetBool("dailyLossGuard"), DailyLossBlocked = m.GetBool("dailyLossBlocked"), Ceiling = num("ceiling"),
                Position = Pos(m.Get("position")), ArmedManagePlan = m.GetBool("armedManagePlan"), PlanTriggered = m.GetBool("planTriggered"), Qty = num("qty"), RiskSized = m.GetBool("riskSized"),
                ExpectedPosition = Pos(m.Get("expectedPosition")), Loosens = m.GetBool("loosens"), LeavesUnprotected = m.GetBool("leavesUnprotected"),
                AccountMismatch = m.GetBool("accountMismatch"), TargetsManagedStop = m.GetBool("targetsManagedStop"),
            };
        }

        [Theory]
        [MemberData(nameof(Cases))]
        public void TheSharedVector(int index, string name)
        {
            var doc = Doc();
            var c = doc.Get("cases").Items[index];
            Assert.Equal(c.GetString("expect"), TradeGate.Decide(From(Merged(doc.Get("defaults"), c))));
            _ = name;
        }

        [Fact]
        public void TheVectorIsTheWholeTable_EveryCaseWithAKindHasATwinWithTheOtherKindAndTheSameAnswer()
        {
            var doc = Doc();
            var cases = doc.Get("cases").Items.ToList();
            Assert.True(cases.Count >= 75, "the table lost cases: " + cases.Count);
            // The kind is not read by any check: flip it on every case and nothing changes.
            foreach (var c in cases)
            {
                var m = Merged(doc.Get("defaults"), c);
                var g = From(m);
                var flipped = From(m);
                flipped.AccountKind = g.AccountKind == "sim" ? "live" : "unknown-kind-from-the-platform";
                Assert.Equal(TradeGate.Decide(g), TradeGate.Decide(flipped));
            }
            Assert.Contains(cases, c => c.Has("accountKind") && c.GetString("accountKind") == "live");
        }

        [Fact]
        public void EveryCodeTheGateCanReturnIsAnHttpErrorCodeWithASentence()
        {
            var seen = new HashSet<string>();
            var doc = Doc();
            foreach (var c in doc.Get("cases").Items)
            {
                var code = c.GetString("expect");
                if (code == "allow" || !seen.Add(code)) continue;
                var g = From(Merged(doc.Get("defaults"), c));
                var ex = TradeGate.Refuse(code, g, "Sim101", "MNQ 12-26");
                Assert.Equal(code, ex.Error.Code);
                Assert.True(ex.Message.Length > 10);
                if (code != "AGENT_PAUSED") Assert.Contains("Nothing was sent", ex.Message);
            }
            Assert.True(seen.Count >= 10);
        }

        [Fact]
        public void TheCeilingRefusalSaysWhatWasAskedWhatIsThereAndWhatIsAllowed()
        {
            var g = new GateInput { Op = TradeAction.ScaleIn, Ceiling = 3, Qty = 2, Position = new PositionNow("long", 2) };
            var ex = TradeGate.Refuse("QTY_ABOVE_CEILING", g, "Sim101", "MNQ 12-26");
            Assert.Equal(422, ex.Error.Status);
            Assert.Contains("The contract ceiling is 3 and this would make 4.", ex.Message);
            Assert.Equal(2, ex.Details.GetInt("requested"));
            Assert.Equal(2, ex.Details.GetInt("position"));
            Assert.Equal(3, ex.Details.GetInt("ceiling"));
            Assert.Equal(1, ex.Details.GetInt("allowed"));
            var arm = TradeGate.Refuse("QTY_ABOVE_CEILING", new GateInput { Op = TradeAction.ArmPlan, Ceiling = 3, Qty = 5 }, "Sim101", null);
            Assert.Contains("The plan's own maxQty is 5, and the contract ceiling is 3.", arm.Message);
            Assert.Contains("Only you change the ceiling", arm.Message);
        }

        [Fact]
        public void ThereIsNoDailyLossRoomCheckOnTheDirectOperations_A19()
        {
            // The guard is on and not blocked: a loosening stop move, a scale in and an enter all pass row 8 whatever the room is.
            foreach (var op in new[] { TradeAction.Enter, TradeAction.ScaleIn, TradeAction.MoveStop })
            {
                var g = new GateInput { Op = op, DailyLossGuard = true, DailyLossBlocked = false, Loosens = true, Qty = 1, Position = op == TradeAction.Enter ? null : new PositionNow("long", 1), ExpectedPosition = new PositionNow("long", 1) };
                Assert.Equal("allow", TradeGate.Decide(g));
            }
        }

        [Fact]
        public void ATriggeredPlanOwnsItsEntryAndStopSoNoDirectOperationCancelsOrResizesThem()
        {
            // A plan's fill rules close what it filled if its stop is cancelled; a close or a close out on top of that is a second close, and the position reverses.
            var long2 = new PositionNow("long", 2);
            foreach (var op in new[] { TradeAction.ScaleIn, TradeAction.ScaleOut, TradeAction.Close, TradeAction.MoveStop })
            {
                var g = new GateInput { Op = op, PlanTriggered = true, ManagerPlanId = "p_0052", Position = long2, ExpectedPosition = long2, Qty = 1 };
                Assert.Equal("MANAGER_BUSY", TradeGate.Decide(g));
                var ex = TradeGate.Refuse("MANAGER_BUSY", g, "Sim101", "MNQ 12-26");
                Assert.Equal(409, ex.Error.Status);
                Assert.Contains("Plan p_0052 is triggered: its entry and its stop are still being placed", ex.Message);
                Assert.Contains("Nothing was sent", ex.Message);
                Assert.Equal("p_0052", ex.Details.GetString("planId"));
            }
            Assert.Equal("MANAGER_BUSY", TradeGate.Decide(new GateInput { Op = TradeAction.AccountCloseOut, PlanTriggered = true }));
            Assert.Equal("allow", TradeGate.Decide(new GateInput { Op = TradeAction.CancelOrder, PlanTriggered = true }));   // another order, not the plan's stop
            Assert.Equal("allow", TradeGate.Decide(new GateInput { Op = TradeAction.AccountCloseOut }));                      // once it has ended
        }

        [Fact]
        public void AnArmedManagementPlanBlocksOnlyTheCallsThatTouchItsStop()
        {
            var long1 = new PositionNow("long", 1);
            foreach (var op in new[] { TradeAction.ScaleIn, TradeAction.ScaleOut, TradeAction.MoveStop })
                Assert.Equal("MANAGER_BUSY", TradeGate.Decide(new GateInput { Op = op, ArmedManagePlan = true, Position = long1, ExpectedPosition = long1, Qty = 1 }));
            foreach (var op in new[] { TradeAction.Close, TradeAction.AccountCloseOut })
                Assert.Equal("allow", TradeGate.Decide(new GateInput { Op = op, ArmedManagePlan = true, Position = long1, ExpectedPosition = long1 }));
        }
    }
}
