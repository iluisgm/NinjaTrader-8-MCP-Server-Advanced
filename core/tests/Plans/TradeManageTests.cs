using System;
using System.Collections.Generic;
using System.Linq;
using AgentBridge.Core.Config;
using AgentBridge.Core.Json;
using AgentBridge.Core.Plans;
using AgentBridge.Core.Plans.Manage;
using Xunit;

namespace AgentBridge.Core.Tests.Plans
{
    /// <summary>
    /// D-056 (A): one approval per trade. An entry plan carries its management (scale_in, scale_out, stop rules, exit_all);
    /// when it fills, the bridge builds a management plan from it (<see cref="ManageDraft.FromTrade"/>). A scale-in grows the
    /// one stop by what it added. No orders here: the engine only proposes.
    /// </summary>
    public class TradeManageTests
    {
        private const double Tick = 0.25;
        private static readonly DateTimeOffset T0 = new DateTimeOffset(2026, 9, 30, 14, 0, 0, TimeSpan.Zero);

        private static JsonValue J(string s) { return BridgeJson.Parse(s.Replace('\'', '"')); }

        /// <summary>The owner's 4-minute test: long 1, +2 one bar later, −1 the bar after, exit all the bar after that.</summary>
        private const string OwnersRules =
            "[{'scale_in':{'qty':2},'after':{'bars_since_entry':1}}," +
            "{'scale_out':{'qty':1},'after':{'bars_since_entry':2}}," +
            "{'exit_all':{},'after':{'bars_since_entry':3}}]";

        private static string Entry(string manage = "{'rules':" + OwnersRules + "}", string intent = "entry", int maxQty = 3, string sizing = "{'mode':'risk','riskUsd':120,'maxQty':1}")
        {
            return "{'name':'TM one plan','account':'Sim101','instrument':'MNQ 12-26','hostChartId':'c1','intent':'" + intent + "','side':'long'," +
                   "'expectedPosition':" + (intent == "entry" ? "{'side':'flat'}" : "{'side':'long','qty':1}") + ",'trigger':{'condition':{'time':{'from':'00:00','to':'23:59'}}}," +
                   "'entry':{'type':'market'},'stop':{'type':'bar_extreme','bar':{'extreme_of_last':5},'extreme':'auto','offsetTicks':2,'minTicks':8}," +
                   "'sizing':" + sizing + ",'maxRiskUsd':120,'maxQty':" + maxQty + (manage != null ? ",'manage':" + manage : "") + "}";
        }

        private static PlanDraft ParseOk(string json)
        {
            var r = PlanParser.Parse(J(json));
            Assert.True(r.Ok, string.Join("; ", r.Issues.Select(i => i.Code + " " + i.Path + " " + i.Message)));
            return r.Draft;
        }

        private static List<string> AllIssues(string json)
        {
            var r = PlanParser.Parse(J(json));
            if (!r.Ok) return r.Issues.Select(i => i.Code + " " + i.Path).ToList();
            return StaticChecks.Run(r.Draft, T0, BridgeConfig.Defaults()).Where(i => i.Severity == Issue.Error).Select(i => i.Code + " " + i.Path).ToList();
        }

        // ---- the plan language ----

        [Fact]
        public void AnEntryPlanCarriesItsManagementAndRoundTrips()
        {
            var d = ParseOk(Entry());
            Assert.NotNull(d.Trade);
            Assert.Equal(new[] { ManageRuleKind.ScaleIn, ManageRuleKind.ScaleOut, ManageRuleKind.ExitAll }, d.Trade.Rules.Select(r => r.Kind).ToArray());
            Assert.Equal(1, d.Sizing.MaxQty);
            Assert.Equal("bars_since_entry 1", d.Trade.Rules[0].After.Describe());
            var again = PlanParser.Parse(BridgeJson.Parse(d.ToJson().ToString()));
            Assert.True(again.Ok);
            Assert.Equal(d.Hash(), again.Draft.Hash());
            Assert.Empty(AllIssues(Entry()));
        }

        [Fact]
        public void APlanWithoutManageHashesAsBefore()
        {
            var d = ParseOk(Entry(manage: null, sizing: "{'mode':'risk','riskUsd':120}"));
            Assert.DoesNotContain("manage", d.ToJson().ToString());
            Assert.DoesNotContain("maxQty\":1", d.ToJson().Get("sizing").ToString());
        }

        [Fact]
        public void ManageIsForEntryPlansAndSizingMaxQtyStaysUnderMaxQty()
        {
            Assert.Contains("INTENT_FIELDS manage", AllIssues(Entry(intent: "scale_in", sizing: "{'mode':'fixed','qty':1}")));
            Assert.Contains("INTENT_FIELDS sizing.maxQty", AllIssues(Entry(maxQty: 1, sizing: "{'mode':'risk','riskUsd':120,'maxQty':2}")));
        }

        [Fact]
        public void BarsSinceEntryIsOnlyForManagementRules()
        {
            var r = PlanParser.Parse(J(Entry().Replace("{'time':{'from':'00:00','to':'23:59'}}", "{'bars_since_entry':1}")));
            Assert.Contains(r.Issues, i => i.Code == Issue.BadValue && i.Path == "trigger.condition");
            Assert.Contains(AllIssues(Entry("{'rules':[{'scale_in':{'qty':0}}]}")), x => x == "BAD_VALUE manage.rules[0].scale_in.qty");
            Assert.Contains(AllIssues(Entry("{'rules':[]}")), x => x == "BAD_VALUE manage.rules");
        }

        [Fact]
        public void AStandaloneManagementPlanNeedsAPositionCapForAScaleInButNoRiskCap()
        {
            var body = "{'name':'m','intent':'manage','position':{'account':'Sim101','instrument':'MNQ 12-26'},'hostChartId':'c1'," +
                       "'expectedPosition':{'side':'long','qty':1},'rules':[{'scale_in':{'qty':1}}]}";
            var r = PlanParser.ParseManage(J(body));
            Assert.False(r.Ok);
            Assert.Contains(r.Issues, i => i.Code == Issue.MissingField && i.Path == "maxQty");
            // Luis 2026-10-18: no risk cap by default. maxRiskUsd is optional; given, it is still honoured.
            Assert.DoesNotContain(r.Issues, i => i.Path == "maxRiskUsd");
            Assert.True(PlanParser.ParseManage(J(body.Replace("'rules'", "'maxQty':2,'rules'"))).Ok);
            Assert.True(PlanParser.ParseManage(J(body.Replace("'rules'", "'maxQty':2,'maxRiskUsd':100,'rules'"))).Ok);
        }

        [Fact]
        public void TheFillBuildsTheManagementPlanWithTheTradesCaps()
        {
            var m = ManageDraft.FromTrade(ParseOk(Entry()), "p_0041", 1);
            Assert.Equal("p_0041", m.ParentPlanId);
            Assert.Equal(1, m.ExpectedQty);
            Assert.Equal(3, m.MaxQty);
            Assert.Equal(120, m.MaxRiskUsd);
            Assert.Equal(3, m.Rules.Count);
            // The stored form re-parses (plans.json), so a restart reads the same plan.
            var again = PlanParser.Parse(m.ToPlanDraft().ToJson());
            Assert.True(again.Ok, string.Join("; ", again.Issues.Select(i => i.Code + " " + i.Path)));
            Assert.Equal(m.ToPlanDraft().Hash(), again.Draft.Hash());
        }

        [Fact]
        public void BarsSinceEntryOutsideManagementIsLevelMissingNotFalse()
        {
            var c = PlanParser.ParseManage(J("{'name':'m','intent':'manage','position':{'account':'Sim101','instrument':'MNQ 12-26'},'hostChartId':'c1'," +
                "'expectedPosition':{'side':'long','qty':1},'rules':[{'exit_all':{},'after':{'bars_since_entry':2}}]}")).Draft.Rules[0].After;
            var r = Evaluator.Condition(c, Ctx(new[] { 101.0, 99, 100 }));
            Assert.False(r.Ok);
            Assert.Equal(EvalCodes.LevelMissing, r.Code);
        }

        // ---- the engine ----

        private static EvalContext Ctx(params double[][] hlc)
        {
            var rows = hlc.Select((b, i) => new EvalBar { Time = T0.AddMinutes(i), O = b[2], H = b[0], L = b[1], C = b[2] }).ToList();
            return new EvalContext { Instrument = "MNQ 12-26", TickSize = Tick, Bars = new ArrayBarView(rows), Now = T0.AddMinutes(rows.Count), DisplayTimeZone = TimeZoneInfo.Utc };
        }

        /// <summary>The position and its one stop, as the runner leaves them after each confirmed action.</summary>
        private static ManageSnapshot Snap(int qty, double last, double stop, int bar)
        {
            var s = new ManageSnapshot { Side = qty > 0 ? "long" : "flat", Qty = qty, AvgPrice = 100, LastPrice = last, TickSize = Tick, PointValue = 2, BarTime = T0.AddMinutes(bar) };
            if (qty > 0) s.Stops.Add(new ManagedStop { OrderId = "S0", Price = stop, Qty = qty });
            return s;
        }

        private static ManageState Arm(ManageDraft d, ManageSnapshot s)
        {
            ManageAction place;
            string refusal;
            var st = ManageEngine.Arm(d, s, Ctx(new[] { 101.0, 99, 100 }), 1, 100, 95, out place, out refusal);
            Assert.True(st != null, refusal);
            return st;
        }

        [Fact]
        public void TheOwnersFourMinuteTradeRunsBarByBar()
        {
            var d = ManageDraft.FromTrade(ParseOk(Entry()), "p_0041", 1);
            var st = Arm(d, Snap(1, 100, 95, 0));
            var ctx = Ctx(new[] { 101.0, 99, 100 });

            // Bar 1 after the fill: add 2; the one stop grows to 3 (at its price).
            var s1 = ManageEngine.OnBar(d, st, Snap(1, 100, 95, 1), ctx, 1, 3);
            var add = Assert.Single(s1.Actions);
            Assert.Equal((ManageActionKind.ScaleIn, 2, 3), (add.Kind, add.Qty.Value, add.StopQtyAfter.Value));
            ManageEngine.Commit(st, s1);
            Assert.Equal(3, st.ExpectedQty);

            // Bar 2: sell 1; the stop is resized to 2 first.
            var s2 = ManageEngine.OnBar(d, st, Snap(3, 100, 95, 2), ctx, 1, 3);
            var cut = Assert.Single(s2.Actions);
            Assert.Equal((ManageActionKind.ScaleOut, 1, 2), (cut.Kind, cut.Qty.Value, cut.StopQtyAfter.Value));
            ManageEngine.Commit(st, s2);

            // Bar 3: exit the rest.
            var s3 = ManageEngine.OnBar(d, st, Snap(2, 100, 95, 3), ctx, 1, 3);
            Assert.Equal(ManageActionKind.ExitAll, Assert.Single(s3.Actions).Kind);
        }

        [Fact]
        public void AScaleInNeverGrowsThePositionPastItsCap()
        {
            var d = ManageDraft.FromTrade(ParseOk(Entry()), "p_0041", 1);
            var st = Arm(d, Snap(1, 100, 95, 0));
            // The bridge ceiling is 2: only 1 of the 2 is added.
            var s1 = ManageEngine.OnBar(d, st, Snap(1, 100, 95, 1), Ctx(new[] { 101.0, 99, 100 }), 1, 2);
            Assert.Equal(1, Assert.Single(s1.Actions).Qty);
            // Already at the cap: skipped, and it does not wait for a later bar.
            var st2 = Arm(d, Snap(1, 100, 95, 0));
            var s2 = ManageEngine.OnBar(d, st2, Snap(1, 100, 95, 1), Ctx(new[] { 101.0, 99, 100 }), 1, 1);
            Assert.Empty(s2.Actions);
            Assert.Contains(s2.Notes, n => n.Contains("at its cap"));
            ManageEngine.Commit(st2, s2);
            Assert.True(st2.Done[0]);
        }

        [Fact]
        public void AScaleInIsCutToItsRiskAndSkippedWhenOneContractIsTooMuch()
        {
            // 5 points to the stop = $10 a contract; maxRiskUsd 15 → 1 of the 2.
            var d = ManageDraft.FromTrade(ParseOk(Entry().Replace("'maxRiskUsd':120", "'maxRiskUsd':15").Replace("'riskUsd':120", "'riskUsd':15")), "p_0041", 1);
            var st = Arm(d, Snap(1, 100, 95, 0));
            var s1 = ManageEngine.OnBar(d, st, Snap(1, 100, 95, 1), Ctx(new[] { 101.0, 99, 100 }), 1, 3);
            Assert.Equal(1, Assert.Single(s1.Actions).Qty);
            // 50 points away = $100 a contract: skipped.
            var st2 = Arm(d, Snap(1, 150, 100, 0));
            var s2 = ManageEngine.OnBar(d, st2, Snap(1, 150, 100, 1), Ctx(new[] { 151.0, 149, 150 }), 1, 3);
            Assert.Empty(s2.Actions);
            Assert.Contains(s2.Notes, n => n.Contains("maxRiskUsd"));
        }

        [Fact]
        public void AScaleInIsSkippedWhenTheStopIsTooCloseToThePrice()
        {
            var d = ManageDraft.FromTrade(ParseOk(Entry()), "p_0041", 1);
            var st = Arm(d, Snap(1, 100, 95, 0));
            var s1 = ManageEngine.OnBar(d, st, Snap(1, 95.5, 95, 1), Ctx(new[] { 101.0, 95, 95.5 }), 1, 3);
            Assert.DoesNotContain(s1.Actions, a => a.Kind == ManageActionKind.ScaleIn);
            Assert.Contains(s1.Notes, n => n.Contains("too close"));
        }

        // ---- 2026-10-18 p_0062: short 1 @ 29707.50, stop 29803.75; add 1 at <= 29600, stop both 29800, exit 1 at 29400, rest at 29268 ----

        private static string P0062(string extra)
        {
            return "{'name':'Scale in 29600 stop 29800 exits 29400 and 29268','intent':'manage','position':{'account':'Sim101','instrument':'MNQ 12-26'}," +
                   "'hostChartId':'c1','expectedPosition':{'side':'short','qty':1}," + extra + "'rules':[" +
                   "{'scale_in':{'qty':1},'after':{'touch':'at_or_below','level':29600}}," +
                   "{'move_stop':{'to':29800},'after':{'touch':'at_or_below','level':29600}}," +
                   "{'scale_out':{'qty':1},'after':{'touch':'at_or_below','level':29400}}," +
                   "{'exit_all':{},'after':{'touch':'at_or_below','level':29268}}]}";
        }

        private static ManageSnapshot ShortSnap(int qty, double last, double stop, int bar)
        {
            var s = new ManageSnapshot { Side = "short", Qty = qty, AvgPrice = 29707.5, LastPrice = last, TickSize = Tick, PointValue = 2, BarTime = T0.AddMinutes(bar) };
            s.Stops.Add(new ManagedStop { OrderId = "S0", Price = stop, Qty = qty });
            return s;
        }

        private static ManageState ArmShort(ManageDraft d)
        {
            ManageAction place;
            string refusal;
            var st = ManageEngine.Arm(d, ShortSnap(1, 29720, 29803.75, 0), Ctx(new[] { 29725.0, 29715, 29720 }), 1, 29707.5, 29803.75, out place, out refusal);
            Assert.True(st != null, refusal);
            return st;
        }

        [Fact]
        public void WithoutARiskCapTheAddJoinsTheExistingStopAndTheStopMovesAfterIt()
        {
            var d = PlanParser.ParseManage(J(P0062("'maxQty':2,"))).Draft;
            Assert.Null(d.MaxRiskUsd);
            var st = ArmShort(d);
            // The bar that touches 29600 closes at 29595: one contract risks (29803.75 - 29595) × 2 = $417.50, which is not a reason to skip.
            var s1 = ManageEngine.OnBar(d, st, ShortSnap(1, 29595, 29803.75, 1), Ctx(new[] { 29610.0, 29590, 29595 }), 1, 5);
            var add = Assert.Single(s1.Actions, a => a.Kind == ManageActionKind.ScaleIn);
            Assert.Equal((1, 2), (add.Qty.Value, add.StopQtyAfter.Value));
            Assert.Equal(29803.75, add.StopPrice.Value);
            var move = Assert.Single(s1.Actions, a => a.Kind == ManageActionKind.MoveStop);
            Assert.Equal(29800, move.StopPrice.Value);
            Assert.True(s1.Actions.IndexOf(add) < s1.Actions.IndexOf(move));
            Assert.Empty(s1.Skips);
        }

        [Fact]
        public void AnExplicitRiskCapStillSkipsTheAddAndTheSkipCarriesItsNumbers()
        {
            var d = PlanParser.ParseManage(J(P0062("'maxQty':2,'maxRiskUsd':400,"))).Draft;
            var st = ArmShort(d);
            var s1 = ManageEngine.OnBar(d, st, ShortSnap(1, 29600, 29803.75, 1), Ctx(new[] { 29610.0, 29595, 29600 }), 1, 5);
            Assert.DoesNotContain(s1.Actions, a => a.Kind == ManageActionKind.ScaleIn);
            Assert.Contains(s1.Actions, a => a.Kind == ManageActionKind.MoveStop);   // the independent stop move still runs
            var skip = Assert.Single(s1.Skips);
            Assert.Equal((0, "MAX_RISK_USD"), (skip.RuleIndex, skip.Code));
            Assert.Contains("29600.00", skip.Text);
            Assert.Contains("29803.75", skip.Text);
            Assert.Contains("407.50", skip.Text);
            Assert.Contains("400.00", skip.Text);
        }

        [Fact]
        public void EveryScaleInSkipIsRecordedWithACode()
        {
            // Position at its cap.
            var d = PlanParser.ParseManage(J(P0062("'maxQty':1,"))).Draft;
            var s1 = ManageEngine.OnBar(d, ArmShort(d), ShortSnap(1, 29595, 29803.75, 1), Ctx(new[] { 29610.0, 29590, 29595 }), 1, 5);
            var cap = Assert.Single(s1.Skips);
            Assert.Equal((0, "POSITION_CAP"), (cap.RuleIndex, cap.Code));
            // Stop too close to the price (minimum distance 300 points).
            var d2 = PlanParser.ParseManage(J(P0062("'maxQty':2,"))).Draft;
            var s2 = ManageEngine.OnBar(d2, ArmShort(d2), ShortSnap(1, 29595, 29803.75, 1), Ctx(new[] { 29610.0, 29590, 29595 }), 300, 5);
            Assert.Contains(s2.Skips, k => k.RuleIndex == 0 && k.Code == "STOP_TOO_CLOSE");
        }

        [Fact]
        public void ADependentScaleOutThatCannotLeavePartOfThePositionIsReportedOnce()
        {
            var d = PlanParser.ParseManage(J(P0062("'maxQty':1,"))).Draft;
            var st = ArmShort(d);
            var s1 = ManageEngine.OnBar(d, st, ShortSnap(1, 29595, 29803.75, 1), Ctx(new[] { 29610.0, 29590, 29595 }), 1, 5);
            ManageEngine.Commit(st, s1);
            // Bar 2 reaches 29400 with still 1 contract: the scale-out cannot leave part of it. Reported.
            var s2 = ManageEngine.OnBar(d, st, ShortSnap(1, 29395, 29800, 2), Ctx(new[] { 29420.0, 29390, 29395 }), 1, 5);
            Assert.DoesNotContain(s2.Actions, a => a.Kind == ManageActionKind.ScaleOut);
            var skip = Assert.Single(s2.Skips);
            Assert.Equal((2, "SCALE_OUT_NO_REMAINDER"), (skip.RuleIndex, skip.Code));
            ManageEngine.Commit(st, s2);
            // Bar 3: the same skip is not reported again.
            var s3 = ManageEngine.OnBar(d, st, ShortSnap(1, 29390, 29800, 3), Ctx(new[] { 29410.0, 29385, 29390 }), 1, 5);
            Assert.Empty(s3.Skips);
        }

        [Fact]
        public void NoScaleInOnABarThatScalesOut()
        {
            var d = ManageDraft.FromTrade(ParseOk(Entry("{'rules':[{'scale_out':{'qty':1}},{'scale_in':{'qty':1}}]}")), "p_0041", 2);
            var st = Arm(d, Snap(2, 100, 95, 0));
            var s1 = ManageEngine.OnBar(d, st, Snap(2, 100, 95, 1), Ctx(new[] { 101.0, 99, 100 }), 1, 3);
            Assert.Equal(ManageActionKind.ScaleOut, Assert.Single(s1.Actions).Kind);
            ManageEngine.Commit(st, s1);
            var s2 = ManageEngine.OnBar(d, st, Snap(1, 100, 95, 2), Ctx(new[] { 101.0, 99, 100 }), 1, 3);
            Assert.Equal(ManageActionKind.ScaleIn, Assert.Single(s2.Actions).Kind);
        }

        /// <summary>
        /// Property: over random rule sets and bars, every proposed stop quantity equals the position that will follow the
        /// action, never exceeds the cap, never reaches zero on a scale-out, and never grows the stop beyond the position.
        /// </summary>
        [Fact]
        public void TheStopAlwaysCoversExactlyThePositionAndNeverExceedsTheCap()
        {
            var rnd = new Random(56);
            for (int run = 0; run < 400; run++)
            {
                var rules = new List<string>();
                int n = rnd.Next(1, 6);
                for (int i = 0; i < n; i++)
                {
                    int after = rnd.Next(1, 6);
                    rules.Add(rnd.Next(2) == 0
                        ? "{'scale_in':{'qty':" + rnd.Next(1, 4) + "},'after':{'bars_since_entry':" + after + "}}"
                        : "{'scale_out':{'qty':" + rnd.Next(1, 3) + "},'after':{'bars_since_entry':" + after + "}}");
                }
                int maxQty = rnd.Next(1, 6), ceiling = rnd.Next(1, 6), entryQty = 1;
                var d = ManageDraft.FromTrade(ParseOk(Entry("{'rules':[" + string.Join(",", rules) + "]}", maxQty: maxQty)), "p_0041", entryQty);
                int cap = Math.Min(maxQty, ceiling);
                var st = Arm(d, Snap(entryQty, 100, 95, 0));
                int position = entryQty;
                for (int bar = 1; bar <= 8; bar++)
                {
                    var step = ManageEngine.OnBar(d, st, Snap(position, 100, 95, bar), Ctx(new[] { 101.0, 99, 100 }), 1, ceiling);
                    foreach (var a in step.Actions)
                    {
                        if (a.Kind == ManageActionKind.ScaleIn)
                        {
                            Assert.Equal(position + a.Qty.Value, a.StopQtyAfter.Value);
                            Assert.True(a.StopQtyAfter.Value <= Math.Max(cap, position), "cap " + cap + " exceeded: " + a.StopQtyAfter);
                            position = a.StopQtyAfter.Value;
                        }
                        else if (a.Kind == ManageActionKind.ScaleOut)
                        {
                            Assert.Equal(position - a.Qty.Value, a.StopQtyAfter.Value);
                            Assert.True(a.StopQtyAfter.Value >= 1);
                            position = a.StopQtyAfter.Value;
                        }
                    }
                    ManageEngine.Commit(st, step);
                    Assert.Equal(position, st.ExpectedQty);
                }
            }
        }
    }
}
