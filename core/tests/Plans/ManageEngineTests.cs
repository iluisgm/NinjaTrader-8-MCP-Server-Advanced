using System;
using System.Collections.Generic;
using System.Linq;
using AgentBridge.Core.Json;
using AgentBridge.Core.Plans;
using AgentBridge.Core.Plans.Manage;
using Xunit;

namespace AgentBridge.Core.Tests.Plans
{
    /// <summary>PLANS.md §9 (T-085, D-048): management plans as pure core. No orders anywhere.</summary>
    public class ManageEngineTests
    {
        private const double Tick = 0.25;
        private static readonly DateTimeOffset T0 = new DateTimeOffset(2026, 9, 29, 14, 0, 0, TimeSpan.Zero);

        private static JsonValue J(string s) { return BridgeJson.Parse(s.Replace('\'', '"')); }

        private static ManageDraft Draft(string rules, string side = "long", int qty = 2, string extra = "")
        {
            var r = PlanParser.ParseManage(J("{'name':'m','intent':'manage','position':{'account':'Sim101','instrument':'MNQ 12-26'},'hostChartId':'c2'," +
                "'expectedPosition':{'side':'" + side + "','qty':" + qty + "},'rules':" + rules + extra + "}"));
            Assert.True(r.Ok, string.Join("; ", r.Issues.Select(i => i.Code + " " + i.Path + " " + i.Message)));
            return r.Draft;
        }

        private static string[] Issues(string body)
        {
            var r = PlanParser.ParseManage(J(body));
            Assert.False(r.Ok);
            return r.Issues.Select(i => i.Code + " " + i.Path).ToArray();
        }

        /// <summary>Bars oldest first as (high, low, close); one minute apart; the last is the closed bar judged now.</summary>
        private static EvalContext Ctx(params double[][] hlc)
        {
            var rows = hlc.Select((b, i) => new EvalBar { Time = T0.AddMinutes(i), O = b[2], H = b[0], L = b[1], C = b[2] }).ToList();
            return new EvalContext { Instrument = "MNQ 12-26", TickSize = Tick, Bars = new ArrayBarView(rows), Now = T0.AddMinutes(rows.Count), DisplayTimeZone = TimeZoneInfo.Utc };
        }

        private static ManageSnapshot Snap(string side, int qty, double last, double stop, int bar, int stops = 1, bool atm = false, double avg = 100)
        {
            var s = new ManageSnapshot { Side = side, Qty = qty, AvgPrice = avg, LastPrice = last, TickSize = Tick, BarTime = T0.AddMinutes(bar) };
            for (int i = 0; i < stops; i++) s.Stops.Add(new ManagedStop { OrderId = "S" + i, Price = stop, Qty = qty / stops + (i == 0 ? qty % stops : 0), AtmOwned = atm });
            return s;
        }

        private static ManageState Arm(ManageDraft d, ManageSnapshot s, EvalContext ctx, double minDistance = 1)
        {
            ManageAction place;
            string refusal;
            var st = ManageEngine.Arm(d, s, ctx, minDistance, null, null, out place, out refusal);
            Assert.True(st != null, refusal);
            return st;
        }

        // ---- parsing (S15, S16) ----

        [Fact]
        public void TheOwnersExampleParses()
        {
            var d = Draft("[{'scale_out':{'fraction':0.5},'after':{'touch':'at_or_above','level':{'r':2}}}," +
                          "{'trail_stop':{'bar':{'extreme_of_last':3},'extreme':'auto','offsetTicks':1,'every':3},'after':{'touch':'at_or_above','level':{'r':3}}}," +
                          "{'exit_all':{},'after':{'time':{'from':'16:00','to':'16:05'}}}]");
            Assert.Equal(new[] { ManageRuleKind.ScaleOut, ManageRuleKind.TrailStop, ManageRuleKind.ExitAll }, d.Rules.Select(r => r.Kind).ToArray());
            Assert.Equal(3, d.Rules[1].Every);
            Assert.True(d.UsesR);
            Assert.Equal("{\"scale_out\":{\"fraction\":0.5},\"after\":{\"touch\":\"at_or_above\",\"level\":{\"r\":2}}}", JsonWriter.Serialize(d.Rules[0].ToJson(), false));
        }

        private const string Base = "{'name':'m','intent':'manage','hostChartId':'c2','expectedPosition':{'side':'long','qty':2},";

        [Theory]
        [InlineData(Base + "'rules':[{'breakeven':{}}]}", "INTENT_FIELDS ")]
        // parentPlanId and position together are allowed (the stored form of a parentPlanId plan); S13 checks they match the parent.
        [InlineData(Base + "'parentPlanId':'p_0001','rules':[]}", "BAD_VALUE rules")]
        [InlineData(Base + "'parentPlanId':'p_0001','rules':[{'scale_out':{'qty':2}}]}", "BAD_VALUE rules[0].scale_out.qty")]
        [InlineData(Base + "'parentPlanId':'p_0001','rules':[{'scale_out':{'fraction':1.5}}]}", "BAD_VALUE rules[0].scale_out.fraction")]
        [InlineData(Base + "'parentPlanId':'p_0001','rules':[{'breakeven':{}}],'basis':{'entryPrice':100,'stopPrice':100}}", "BAD_VALUE basis")]
        [InlineData(Base + "'parentPlanId':'p_0001','rules':[{'trail_stop':{'bar':{'bars_ago':1},'every':0}}]}", "BAD_VALUE rules[0].trail_stop.every")]
        [InlineData(Base + "'parentPlanId':'p_0001','rules':[{'hold':{}}]}", "BAD_VALUE rules[0]")]
        [InlineData(Base + "'parentPlanId':'p_0001','rules':[{'breakeven':{}}],'minStopDistance':{'points':3,'ticks':12}}", "BAD_VALUE minStopDistance")]
        [InlineData(Base + "'parentPlanId':'p_0001','rules':[{'breakeven':{},'after':{'reject':'from_above','level':100}}]}", "BAD_VALUE rules[0].after")]
        public void BadDraftsNameThePlace(string body, string issue)
        {
            Assert.Contains(issue, Issues(body));
        }

        [Fact]
        public void AFractionOnOneContractIsRefused()
        {
            Assert.Contains("BAD_VALUE rules[0].scale_out.fraction",
                Issues("{'name':'m','intent':'manage','hostChartId':'c2','parentPlanId':'p_1','expectedPosition':{'side':'long','qty':1},'rules':[{'scale_out':{'fraction':0.5}}]}"));
        }

        // ---- Continue after a hold (§9.6): Resume keeps what the plan learned ----

        [Fact]
        public void ResumeKeepsTheBasisTheDoneRulesAndTheReducedQty()
        {
            var d = Draft("[{'scale_out':{'fraction':0.5},'after':{'touch':'at_or_above','level':{'r':1}}}," +
                          "{'trail_stop':{'bar':{'bars_ago':0},'extreme':'auto','offsetTicks':0,'every':1},'after':{'touch':'at_or_above','level':{'r':3}}}]");
            var st = Arm(d, Snap("long", 2, 100.5, 98, 0), Ctx(new[] { 101.0, 99, 100.5 }));   // basis 100 / 98: 1R = 2 points
            var step = ManageEngine.OnBar(d, st, Snap("long", 2, 102.5, 98, 1), Ctx(new[] { 101.0, 99, 100.5 }, new[] { 103.0, 101, 102.5 }), 1);
            Assert.Contains(step.Actions, a => a.Kind == ManageActionKind.ScaleOut && a.Qty == 1);
            ManageEngine.Commit(st, step);
            Assert.Equal(1, st.ExpectedQty);
            Assert.True(st.Done[0]);

            // Held (say the trader moved the stop); Continue re-reads the stop as the new baseline and keeps the rest.
            string why;
            var resumed = ManageEngine.Resume(d, st, Snap("long", 1, 102.5, 99, 2), out why);
            Assert.Null(why);
            Assert.Equal((100.0, 98.0), (resumed.BasisEntry, resumed.BasisStop));   // R levels do not move
            Assert.Equal(99, resumed.StopBaseline);
            Assert.Equal(1, resumed.ExpectedQty);                                   // the reduced position
            Assert.True(resumed.Done[0]);                                           // the scale-out stays done
            Assert.Equal(st.LastBarTime, resumed.LastBarTime);
            Assert.Equal(new[] { "S0" }, resumed.StopIds.ToArray());
            Assert.Equal(1, st.ExpectedQty);                                        // the old state is untouched
            Assert.Equal(98, st.StopBaseline);

            Assert.Null(ManageEngine.Resume(d, st, Snap("flat", 0, 102.5, 99, 2, stops: 0), out why));
            Assert.Equal("POSITION_FLAT", why);
            Assert.Null(ManageEngine.Resume(d, st, Snap("short", 1, 102.5, 104, 2), out why));
            Assert.Equal("POSITION_MISMATCH", why);
            Assert.Null(ManageEngine.Resume(d, st, Snap("long", 1, 102.5, 99, 2, stops: 0), out why));
            Assert.Equal("NO_STOP", why);
            var under = Snap("long", 2, 102.5, 99, 2);
            under.Stops[0].Qty = 1;
            Assert.Null(ManageEngine.Resume(d, st, under, out why));
            Assert.Equal("STOPS_QTY_MISMATCH", why);
        }

        // ---- Arm (A8, A9) ----

        [Fact]
        public void ArmChecksThePositionAndTheStops()
        {
            var d = Draft("[{'breakeven':{}}]");
            var ctx = Ctx(new[] { 101.0, 99, 100.5 });
            ManageAction place;
            string why;
            Assert.Null(ManageEngine.Arm(d, Snap("long", 3, 100.5, 98, 0), ctx, 1, null, null, out place, out why));
            Assert.Equal("POSITION_MISMATCH", why);
            var two = Snap("long", 2, 100.5, 98, 0, stops: 2);
            two.Stops[1].Price = 97.5;
            Assert.Null(ManageEngine.Arm(d, two, ctx, 1, null, null, out place, out why));
            Assert.Equal("STOPS_NOT_ONE_PRICE", why);
            var under = Snap("long", 2, 100.5, 98, 0);
            under.Stops[0].Qty = 1;
            Assert.Null(ManageEngine.Arm(d, under, ctx, 1, null, null, out place, out why));
            Assert.Equal("STOPS_QTY_MISMATCH", why);
            var none = Snap("long", 2, 100.5, 98, 0, stops: 0);
            Assert.Null(ManageEngine.Arm(d, none, ctx, 1, null, null, out place, out why));
            Assert.Equal("NO_STOP", why);

            var st = Arm(d, Snap("long", 2, 100.5, 98, 0), ctx);
            Assert.Equal(100, st.BasisEntry);          // the position's average price
            Assert.Equal(98, st.BasisStop);            // the stop at Arm
        }

        [Fact]
        public void AProtectiveStopIsPlacedWhenThereIsNone()
        {
            var d = Draft("[{'breakeven':{}}]", extra: ",'protectiveStop':{'type':'bar_extreme','bar':{'trigger_bar':true},'extreme':'auto','offsetTicks':2}");
            var ctx = Ctx(new[] { 101.0, 99, 100.5 });
            ManageAction place;
            string why;
            var st = ManageEngine.Arm(d, Snap("long", 2, 100.5, 0, 0, stops: 0), ctx, 1, null, null, out place, out why);
            Assert.NotNull(st);
            Assert.Equal(ManageActionKind.PlaceStop, place.Kind);
            Assert.Equal(98.5, place.StopPrice);        // the bar's low 99 − 2 ticks
            Assert.Equal(2, place.Qty);
            ManageEngine.StopPlaced(st, "NEW1");
            Assert.Contains("NEW1", st.StopIds);
            // Too close to the price → Arm refused.
            Assert.Null(ManageEngine.Arm(d, Snap("long", 2, 99, 0, 0, stops: 0), ctx, 3, null, null, out place, out why));
            Assert.Equal("STOP_TOO_CLOSE", why);
        }

        // ---- bars ----

        [Fact]
        public void TheOwnersExampleRunsBarByBar()
        {
            // Long 2 at 100, stop 98 → 1R = 2. Half out at 2R (104); trail every 3 bars after 3R (106); exit at 16:00.
            var d = Draft("[{'scale_out':{'fraction':0.5},'after':{'touch':'at_or_above','level':{'r':2}}}," +
                          "{'trail_stop':{'bar':{'bars_ago':0},'extreme':'auto','offsetTicks':1,'every':3},'after':{'touch':'at_or_above','level':{'r':3}}}," +
                          "{'exit_all':{},'after':{'time':{'from':'16:00','to':'16:05'}}}]");
            var bars = new List<double[]> { new[] { 101.0, 99.5, 100.5 } };
            var st = Arm(d, Snap("long", 2, 100.5, 98, 0), Ctx(bars.ToArray()));

            bars.Add(new[] { 104.25, 102.0, 104.0 });   // bar 1 reaches 2R: resize the stop to 1, then exit 1
            var s1 = ManageEngine.OnBar(d, st, Snap("long", 2, 104, 98, 1), Ctx(bars.ToArray()), 1);
            Assert.Equal("resize stops to 1, then exit 1 at market", s1.Actions.Single().ToString());
            Assert.Equal(2, st.ExpectedQty);            // nothing changed yet (pure)
            ManageEngine.Commit(st, s1);
            Assert.Equal(1, st.ExpectedQty);

            bars.Add(new[] { 106.5, 104.0, 106.0 });    // bar 2 reaches 3R: the trail fires now (low 104 − 1 tick)
            var s2 = ManageEngine.OnBar(d, st, Snap("long", 1, 106, 98, 2), Ctx(bars.ToArray()), 1);
            Assert.Equal("move stop to 103.75", s2.Actions.Single().ToString());
            ManageEngine.Commit(st, s2);

            bars.Add(new[] { 107.0, 105.0, 106.5 });    // bars 3 and 4: every 3 → no move
            var s3 = ManageEngine.OnBar(d, st, Snap("long", 1, 106.5, 103.75, 3), Ctx(bars.ToArray()), 1);
            Assert.Empty(s3.Actions);
            ManageEngine.Commit(st, s3);
            bars.Add(new[] { 108.0, 106.0, 107.5 });
            var s4 = ManageEngine.OnBar(d, st, Snap("long", 1, 107.5, 103.75, 4), Ctx(bars.ToArray()), 1);
            Assert.Empty(s4.Actions);
            ManageEngine.Commit(st, s4);
            bars.Add(new[] { 109.0, 107.0, 108.5 });    // bar 5: the third judged bar since activation → low 107 − 1 tick
            var s5 = ManageEngine.OnBar(d, st, Snap("long", 1, 108.5, 103.75, 5), Ctx(bars.ToArray()), 1);
            Assert.Equal("move stop to 106.75", s5.Actions.Single().ToString());
        }

        [Fact]
        public void ExitAllAtATimeWinsOverEverything()
        {
            var d = Draft("[{'breakeven':{}},{'exit_all':{},'after':{'time':{'from':'14:01','to':'14:10'}}}]");   // the judged bar closes at 14:01
            var st = Arm(d, Snap("long", 2, 101, 98, 0), Ctx(new[] { 101.0, 99, 101 }));
            var s = ManageEngine.OnBar(d, st, Snap("long", 2, 103, 98, 2), Ctx(new[] { 101.0, 99, 101 }, new[] { 103.0, 101, 103 }), 1);
            Assert.Equal(ManageActionKind.ExitAll, s.Actions.Single().Kind);
            ManageEngine.Commit(st, s);
            Assert.True(st.Ended);
        }

        [Fact]
        public void OnlyTightenAndTheMinimumDistanceEndsThePlan()
        {
            var d = Draft("[{'move_stop':{'to':97}}]");
            var st = Arm(d, Snap("long", 2, 100, 98, 0), Ctx(new[] { 101.0, 99, 100 }));
            var s = ManageEngine.OnBar(d, st, Snap("long", 2, 100, 98, 1), Ctx(new[] { 101.0, 99, 100 }, new[] { 101.0, 99, 100 }), 1);
            Assert.Empty(s.Actions);                    // 97 would loosen a 98 stop: never
            Assert.Null(s.EndCode);

            var near = Draft("[{'move_stop':{'to':99.5}}]");
            var st2 = Arm(near, Snap("long", 2, 100, 98, 0), Ctx(new[] { 101.0, 99, 100 }));
            var s2 = ManageEngine.OnBar(near, st2, Snap("long", 2, 100, 98, 1), Ctx(new[] { 101.0, 99, 100 }, new[] { 101.0, 99, 100 }), 3);
            Assert.Equal("failed", s2.EndState);        // 0.5 from the price, the plan asks for 3 points (D-048)
            Assert.Equal("STOP_TOO_CLOSE", s2.EndCode);
            Assert.Empty(s2.Actions);
        }

        [Fact]
        public void TwoStopRulesTheTightestThatKeepsTheDistance()
        {
            // breakeven → 100.25; move_stop → 102.5 (too close to 103 with 1 point) → breakeven wins, the plan goes on.
            var d = Draft("[{'breakeven':{'offsetTicks':1}},{'move_stop':{'to':102.5}}]");
            var st = Arm(d, Snap("long", 2, 103, 98, 0), Ctx(new[] { 103.0, 99, 103 }));
            var s = ManageEngine.OnBar(d, st, Snap("long", 2, 103, 98, 1), Ctx(new[] { 103.0, 99, 103 }, new[] { 103.5, 102, 103 }), 1);
            Assert.Null(s.EndCode);
            Assert.Equal("move stop to 100.25", s.Actions.Single().ToString());
        }

        [Fact]
        public void OthersMovingTheStopATMAndTrader()
        {
            var d = Draft("[{'move_stop':{'to':90},'after':{'close':'above','level':1000}}]");   // a rule that never acts
            var ctx = Ctx(new[] { 101.0, 99, 100 }, new[] { 101.0, 99, 100 });
            var atm = Arm(d, Snap("long", 2, 100, 98, 0, atm: true), ctx);
            var loosened = ManageEngine.OnBar(d, atm, Snap("long", 2, 100, 97, 1, atm: true), ctx, 1);
            Assert.Equal("put the stop back to 98.00", loosened.Actions.Single().ToString());   // D-048: the plan overrides the ATM

            var trader = Arm(d, Snap("long", 2, 100, 98, 0), ctx);
            Assert.Equal("ORDERS_CHANGED", ManageEngine.OnBar(d, trader, Snap("long", 2, 100, 97, 1), ctx, 1).HoldCode);

            var tightened = ManageEngine.OnBar(d, trader, Snap("long", 2, 100, 98.5, 1), ctx, 1);
            Assert.Empty(tightened.Actions);
            ManageEngine.Commit(trader, tightened);
            Assert.Equal(98.5, trader.StopBaseline);    // kept: the new baseline, never moved back out
        }

        [Fact]
        public void ThePositionChangingOrClosing()
        {
            var d = Draft("[{'breakeven':{}}]");
            var ctx = Ctx(new[] { 101.0, 99, 100 }, new[] { 101.0, 99, 100 });
            var st = Arm(d, Snap("long", 2, 100, 98, 0), ctx);
            Assert.Equal("POSITION_CHANGED", ManageEngine.OnBar(d, st, Snap("long", 3, 100, 98, 1, stops: 1), ctx, 1).HoldCode);
            var flat = ManageEngine.OnBar(d, st, new ManageSnapshot { Side = "flat", TickSize = Tick, BarTime = T0.AddMinutes(1) }, ctx, 1);
            Assert.Equal("completed", flat.EndState);
            Assert.Equal("POSITION_FLAT", flat.EndCode);
        }

        [Fact]
        public void AMissingLevelEndsThePlanFailClosed()
        {
            var d = Draft("[{'move_stop':{'to':{'drawing':'AB_Z_0001','edge':'bottom'}}}]");
            var ctx = Ctx(new[] { 101.0, 99, 100 }, new[] { 101.0, 99, 100 });
            var st = Arm(d, Snap("long", 2, 100, 98, 0), ctx);
            var s = ManageEngine.OnBar(d, st, Snap("long", 2, 100, 98, 1), ctx, 1);
            Assert.Equal("failed", s.EndState);
            Assert.Equal(EvalCodes.LevelMissing, s.EndCode);
        }

        [Fact]
        public void ABarIsJudgedOnce()
        {
            var d = Draft("[{'trail_stop':{'bar':{'bars_ago':0},'offsetTicks':0}}]");
            var ctx = Ctx(new[] { 101.0, 99, 100 }, new[] { 102.0, 100, 101.5 });
            var st = Arm(d, Snap("long", 2, 100, 98, 0), ctx);
            var s = ManageEngine.OnBar(d, st, Snap("long", 2, 101.5, 98, 1), ctx, 1);
            ManageEngine.Commit(st, s);
            Assert.Null(ManageEngine.OnBar(d, st, Snap("long", 2, 101.5, 100, 1), ctx, 1).BarTime);
        }

        // ---- the safety invariant, long and short (property test) ----

        [Theory]
        [InlineData("long")]
        [InlineData("short")]
        public void EveryProposedStopTightensKeepsTheDistanceAndNeverExceedsThePosition(string side)
        {
            var rnd = new Random(20260929);
            bool isLong = side == "long";
            int moves = 0;
            for (int run = 0; run < 300; run++)
            {
                int qty = rnd.Next(1, 6);
                double entry = 100, stop = isLong ? 100 - rnd.Next(4, 40) * Tick : 100 + rnd.Next(4, 40) * Tick;
                double minDist = rnd.Next(1, 16) * Tick;
                var rules = new List<string>
                {
                    "{'breakeven':{'offsetTicks':" + rnd.Next(0, 8) + "},'after':{'touch':'" + (isLong ? "at_or_above" : "at_or_below") + "','level':{'r':" + (1 + rnd.Next(0, 3)) + "}}}",
                    "{'trail_stop':{'bar':{'extreme_of_last':" + rnd.Next(1, 5) + "},'offsetTicks':" + rnd.Next(0, 4) + ",'every':" + rnd.Next(1, 4) + "}}",
                    "{'move_stop':{'to':" + (isLong ? 100 + rnd.Next(-20, 20) * Tick : 100 + rnd.Next(-20, 20) * Tick).ToString(System.Globalization.CultureInfo.InvariantCulture) + "}}",
                };
                if (qty >= 2) rules.Add("{'scale_out':{'qty':" + rnd.Next(1, qty) + "}}");
                var d = Draft("[" + string.Join(",", rules.OrderBy(_ => rnd.Next()).Take(rnd.Next(1, rules.Count + 1))) + "]", side, qty,
                    ",'basis':{'entryPrice':" + entry + ",'stopPrice':" + stop.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}");
                var bars = new List<double[]>();
                double price = 100;
                for (int k = 0; k < 6; k++) { bars.Add(new[] { price + 0.5, price - 0.5, price }); }
                var snap = new ManageSnapshot { Side = side, Qty = qty, AvgPrice = entry, LastPrice = price, TickSize = Tick, BarTime = T0 };
                snap.Stops.Add(new ManagedStop { OrderId = "S", Price = stop, Qty = qty });
                ManageAction place;
                string why;
                var st = ManageEngine.Arm(d, snap, Ctx(bars.ToArray()), minDist, null, null, out place, out why);
                if (st == null) continue;
                for (int bar = 1; bar <= 30 && !st.Ended; bar++)
                {
                    price += rnd.Next(-8, 9) * Tick;
                    double hi = price + rnd.Next(0, 6) * Tick, lo = price - rnd.Next(0, 6) * Tick;
                    bars.Add(new[] { hi, lo, price });
                    var s = new ManageSnapshot { Side = side, Qty = st.ExpectedQty, AvgPrice = entry, LastPrice = price, TickSize = Tick, BarTime = T0.AddMinutes(bar) };
                    s.Stops.Add(new ManagedStop { OrderId = "S", Price = st.StopBaseline, Qty = st.ExpectedQty });
                    var step = ManageEngine.OnBar(d, st, s, Ctx(bars.ToArray()), minDist);
                    if (step.Stops) break;
                    foreach (var a in step.Actions)
                    {
                        if (a.Kind == ManageActionKind.MoveStop)
                        {
                            moves++;
                            Assert.True(isLong ? a.StopPrice > st.StopBaseline : a.StopPrice < st.StopBaseline, "loosened: " + a);
                            Assert.True(ManageEngine.FarEnough(side, a.StopPrice.Value, price, minDist, Tick), "too close: " + a + " last " + price);
                        }
                        if (a.Kind == ManageActionKind.ScaleOut) Assert.True(a.StopQtyAfter >= 1 && a.StopQtyAfter < st.ExpectedQty && a.StopQtyAfter + a.Qty == st.ExpectedQty);
                    }
                    ManageEngine.Commit(st, step);
                }
            }
            Assert.True(moves > 50, "the generator should produce many stop moves, got " + moves);
        }
    }
}
