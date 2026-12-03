using System;
using System.Collections.Generic;
using System.Globalization;
using AgentBridge.Core.Alerts;
using AgentBridge.Core.Drawings;
using AgentBridge.Core.Events;
using AgentBridge.Core.Json;
using AgentBridge.Core.Plans;
using AgentBridge.Core.Risk;
using AgentBridge.Core.Wire;

namespace AgentBridge.Core.Tests.Wire
{
    /// <summary>
    /// Fixed fake data (Sim101, MNQ 12-26, Eastern time) behind the golden files in shared/vectors/wire.
    /// The TypeScript fake bridge serves those files, so both sides share one set of shapes.
    /// </summary>
    public static class FakeData
    {
        public static readonly TimeZoneInfo Tz = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");

        /// <summary>Friday 2026-09-25 hh:mm:ss in New York → wire time.</summary>
        public static string Ny(int h, int m, int s = 0)
        {
            var local = new DateTime(2026, 9, 25, h, m, s, DateTimeKind.Unspecified);
            return WireTime.Format(TimeZoneInfo.ConvertTimeToUtc(local, Tz), Tz);
        }

        public static ChartInfo Chart(string id)
        {
            switch (id)
            {
                case "c1": return new ChartInfo { ChartId = "c1", Instrument = "MNQ 12-26", Period = new Period("Minute", 1), Window = "Chart - MNQ 12-26", Tab = "MNQ 1m", Helper = "ready", LastBarTime = Ny(9, 50), BarsLoaded = 4210, TickSize = 0.25 };
                case "c2": return new ChartInfo { ChartId = "c2", Instrument = "MNQ 12-26", Period = new Period("Minute", 5), Window = "Chart - MNQ 12-26", Tab = "MNQ 5m", Helper = "ready", LastBarTime = Ny(9, 50), BarsLoaded = 1500, TickSize = 0.25 };
                case "c3": return new ChartInfo { ChartId = "c3", Instrument = "MNQ 12-26", Period = new Period("Second", 30), Window = "Chart - MNQ 12-26 (2)", Tab = "MNQ 30s", Helper = "ready", LastBarTime = Ny(9, 50, 30), BarsLoaded = 6000, TickSize = 0.25 };
                default: return new ChartInfo { ChartId = "c4", Instrument = "MNQ 12-26", Period = new Period("Minute", 2), Window = "Chart - MNQ 12-26 (3)", Tab = "MNQ 2m", Helper = "missing", LastBarTime = null, BarsLoaded = 0, TickSize = 0.25 };
            }
        }

        public static JsonValue Status()
        {
            return new StatusWire
            {
                NtVersion = "8.1.x.x", StartedAt = Ny(9, 14, 2), DisplayTimeZone = "Eastern Standard Time",
                Connections = { new StatusWire.Connection { Name = "Simulated Data Feed", Status = "Connected" } },
                HelpersReady = 3, HelpersLoading = 0, PlansDraft = 0, PlansArmed = 0, MaxQtyCeiling = 1,
                FeatureBarsRequest = true, FeatureScreenshot = true,
                FeatureIndicatorParameter = true, FeatureIndicatorVisibility = true, FeatureChartPeriod = true, FeatureChartTemplate = false,   // PROBES §P9
                AlertsActive = 0, FeatureAlertTick = false, FeatureAlertBarClose = true,   // tick waits for probe T-090 (§P11)
            }.ToJson();
        }

        public static JsonValue Charts() { return ChartInfo.List(new[] { Chart("c1"), Chart("c2"), Chart("c3"), Chart("c4") }); }

        public static JsonValue ChartC1()
        {
            return new ChartState
            {
                Chart = Chart("c1"),
                Indicators =
                {
                    new IndicatorInfo
                    {
                        IndicatorId = "i0", Name = "EMA", DisplayName = "EMA(21)", Panel = 1, Visible = true,
                        Parameters = { new ParameterInfo { Name = "Period", Type = "int", Value = JsonValue.Number(21L), Min = 1, Max = null, Editable = true } },
                        Plots = { "EMA" }
                    },
                    new IndicatorInfo
                    {
                        IndicatorId = "i1", Name = "VOL", DisplayName = "VOL", Panel = 2, Visible = true,
                        Parameters =
                        {
                            new ParameterInfo { Name = "Mode", Type = "enum", Value = JsonValue.String("Bars"), Editable = true, Options = new List<string> { "Bars", "Line" } },
                            new ParameterInfo { Name = "BarBrush", Type = "other", Value = JsonValue.String("#FF808080"), Editable = false }
                        },
                        Plots = { "Volume" }
                    }
                },
                DrawingsAgent = 2, DrawingsManual = 1, DrawingsIndicator = 1
            }.ToJson();
        }

        /// <summary>20 one-minute bars 09:31..09:50, deterministic.</summary>
        public static IList<BarRow> Bars()
        {
            var rows = new List<BarRow>();
            double close = 20100.0;
            for (int i = 0; i < 20; i++)
            {
                double open = close;
                double delta = ((i * 7) % 5 - 2) * 1.25;
                close = open + delta;
                rows.Add(new BarRow
                {
                    Time = Ny(9, 31 + i), Open = open, Close = close,
                    High = Math.Max(open, close) + 1.5, Low = Math.Min(open, close) - 1.0, Volume = 500 + i * 13
                });
            }
            return rows;
        }

        public static JsonValue BarsC1()
        {
            return new BarsResponse { ChartId = "c1", Instrument = "MNQ 12-26", Period = new Period("Minute", 1), Bars = Bars(), LastIsForming = true }.ToJson();
        }

        public static JsonValue BarsRequest()
        {
            return new BarsResponse { ChartId = null, FromRequest = true, Instrument = "MNQ 12-26", Period = new Period("Minute", 5), Bars = new List<BarRow>(Bars()).GetRange(0, 4), LastIsForming = false }.ToJson();
        }

        public static JsonValue IndicatorValuesC1()
        {
            var bars = Bars();
            var v = new IndicatorValues { ChartId = "c1" };
            var ema = new IndicatorValues.Item { IndicatorId = "i0", Name = "EMA", DisplayName = "EMA(21)" };
            var emaPlot = new IndicatorValues.Plot { Name = "EMA" };
            var vol = new IndicatorValues.Item { IndicatorId = "i1", Name = "VOL", DisplayName = "VOL" };
            var volPlot = new IndicatorValues.Plot { Name = "Volume" };
            for (int i = 0; i < bars.Count; i++)
            {
                v.Times.Add(bars[i].Time);
                emaPlot.Values.Add(i < 2 ? (double?)null : Math.Round(bars[i].Close - 1.75, 2));
                volPlot.Values.Add(bars[i].Volume);
            }
            ema.Plots.Add(emaPlot);
            vol.Plots.Add(volPlot);
            v.Indicators.Add(ema);
            v.Indicators.Add(vol);
            return v.ToJson();
        }

        public const string OnePixelPng = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==";

        public static JsonValue Screenshot() { return new ScreenshotWire { ChartId = "c1", Width = 1, Height = 1, Base64 = OnePixelPng }.ToJson(); }

        public static JsonValue Instrument()
        {
            return new InstrumentInfo
            {
                FullName = "MNQ 12-26", MasterName = "MNQ", TickSize = 0.25, PointValue = 2.0, Currency = "USD",
                TradingHours = "CME US Index Futures ETH", LastPrice = 20103.0, LastPriceTime = Ny(9, 50, 12)
            }.ToJson();
        }

        public static JsonValue Accounts()
        {
            return AccountWire.Accounts(new[]
            {
                new AccountWire.Account { Name = "Sim101", Kind = "sim", Connection = "Simulated Data Feed", Connected = true, Currency = "USD", CashValue = 50000, RealizedPnl = 0, UnrealizedPnl = -12.5, Settling = false }
            });
        }

        public static PositionSnapshot PositionShort()
        {
            return new PositionSnapshot { Account = "Sim101", Instrument = "MNQ 12-26", Side = "short", Qty = 2, AvgPrice = 20100.0, PointValue = 2.0 };
        }

        public static IList<OrderSnapshot> Orders()
        {
            return new List<OrderSnapshot>
            {
                new OrderSnapshot { OrderId = "ord-0001", Account = "Sim101", Instrument = "MNQ 12-26", Action = "BuyToCover", Type = "StopMarket", State = "Accepted", Qty = 2, Filled = 0, StopPrice = 20150.0 },
                new OrderSnapshot { OrderId = "ord-0002", Account = "Sim101", Instrument = "MNQ 12-26", Action = "BuyToCover", Type = "Limit", State = "Working", Qty = 1, Filled = 0, LimitPrice = 20000.0 }
            };
        }

        public static JsonValue Positions()
        {
            var p = PositionShort();
            return AccountWire.Positions(new[]
            {
                new AccountWire.Position { Account = p.Account, Instrument = p.Instrument, Side = p.Side, Qty = p.Qty, AvgPrice = p.AvgPrice, UnrealizedPnl = -12.5, Settling = false, LastFillTime = Ny(9, 34, 23) }
            });
        }

        public static JsonValue OrdersJson()
        {
            return AccountWire.Orders(new[]
            {
                new AccountWire.Order { OrderId = "ord-0001", Account = "Sim101", Instrument = "MNQ 12-26", Name = "Stop1", Action = "BuyToCover", Type = "StopMarket", Qty = 2, Filled = 0, LimitPrice = null, StopPrice = 20150.0, State = "Accepted", Oco = "oco-0001", Origin = "atm", Time = Ny(9, 34, 23) },
                new AccountWire.Order { OrderId = "ord-0002", Account = "Sim101", Instrument = "MNQ 12-26", Name = "Target1", Action = "BuyToCover", Type = "Limit", Qty = 1, Filled = 0, LimitPrice = 20000.0, StopPrice = null, State = "Working", Oco = "oco-0001", Origin = "atm", Time = Ny(9, 34, 23) }
            });
        }

        public static JsonValue Risk() { return AccountWire.Risk(new[] { OpenRisk.Compute(PositionShort(), Orders()) }); }

        public static JsonValue Events()
        {
            var b = new EventBuffer(100);
            var t = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(new DateTime(2026, 9, 25, 9, 50, 0), Tz));
            var bar = Bars()[19];
            b.Append("bar.closed", JsonValue.NewObject().Add("chartId", JsonValue.String("c1")).Add("instrument", JsonValue.String("MNQ 12-26"))
                .Add("period", new Period("Minute", 1).ToJson()).Add("bar", bar.ToJson()), t);
            b.Append("execution", JsonValue.NewObject().Add("account", JsonValue.String("Sim101")).Add("instrument", JsonValue.String("MNQ 12-26"))
                .Add("action", JsonValue.String("SellShort")).Add("qty", JsonValue.Number(1L)).Add("price", JsonValue.Number(20100.0))
                .Add("orderId", JsonValue.String("ord-0003")).Add("origin", JsonValue.String("manual")), t.AddSeconds(5));
            return EventsWire.ToJson(b.Query(0, null, 0), Tz);
        }

        // ---- drawings (phase 2, API.md §5.5) ----

        /// <summary>A store on a fixed clock (Friday 09:40 New York) with one zone and one line on MNQ 12-26 1 Minute.</summary>
        public static DrawingStore DrawingStoreC1()
        {
            var t = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(new DateTime(2026, 9, 25, 9, 40, 0), Tz));
            var store = new DrawingStore(() => t);
            var chart = new ChartKey("MNQ 12-26", "1 Minute");
            store.Create(DrawingSpec.Parse(BridgeJson.Parse("{\"chartId\":\"c1\",\"kind\":\"zone\",\"scope\":\"instrument\",\"top\":20150,\"bottom\":20140,\"from\":\"" + Ny(9, 30) + "\",\"label\":\"5m supply\"}")), chart, 0.25);
            store.Create(DrawingSpec.Parse(BridgeJson.Parse("{\"chartId\":\"c1\",\"kind\":\"hline\",\"price\":20080.1,\"style\":{\"color\":\"#3fb950\",\"width\":2,\"dash\":\"dash\"}}")), chart, 0.25);
            return store;
        }

        public static List<ForeignDrawing> ForeignC1()
        {
            var t = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(new DateTime(2026, 9, 25, 9, 20, 0), Tz));
            return new List<ForeignDrawing>
            {
                new ForeignDrawing { Tag = "Horizontal Line 12", Kind = "user:HorizontalLine", Owner = "user", ChartId = "c1", Instrument = "MNQ 12-26",
                    Anchors = { new Anchor { Time = t, Price = 20060.0 } }, StyleFields = { "color", "width", "dash", "opacity" } },
                new ForeignDrawing { Tag = "PivotLevel R1", Kind = "indicator:Text", Owner = "indicator", ChartId = "c1", Instrument = "MNQ 12-26",
                    Anchors = { new Anchor { Time = t, Price = 20120.0 } } },
            };
        }

        public static JsonValue DrawingsC1() { return DrawingWire.List("c1", DrawingStoreC1().ForChart(new ChartKey("MNQ 12-26", "1 Minute")), ForeignC1(), "all", Tz); }

        public static JsonValue DrawingCreated() { return DrawingStoreC1().Find("AB_Z_0001").ToJson("c1", Tz); }

        /// <summary>set_drawing_display: the 1-minute zone hidden on the 30-second chart only (D-070).</summary>
        public static JsonValue DrawingDisplay()
        {
            var store = DrawingStoreC1();
            var r = store.SetDisplay(BridgeJson.Parse("{\"tags\":[\"AB_Z_0001\"],\"visible\":false,\"onChart\":\"c2\"}"), ForeignC1(),
                id => id == "c2" ? new ChartKey("MNQ 12-26", "30 Second") : null);
            return r.ToJson();
        }

        public static JsonValue DrawingsDelete() { return new DeleteResult { DryRun = false, Deleted = { "AB_Z_0001", "AB_L_0001" } }.ToJson(Tz); }

        public static JsonValue DrawingsDeleteDry()
        {
            var r = new DeleteResult { DryRun = true, ConfirmId = "d_7f3a1c2e", ConfirmExpiresAt = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(new DateTime(2026, 9, 25, 9, 42, 0), Tz)) };
            r.WouldDelete.Add(new DeleteResult.Item { Tag = "AB_L_0001", Owner = "agent", Kind = "hline" });
            r.WouldDelete.Add(new DeleteResult.Item { Tag = "Horizontal Line 12", Owner = "user", Kind = "user:HorizontalLine" });
            return r.ToJson(Tz);
        }

        // ---- price alerts (API.md §5.9, D-035) ----

        /// <summary>A book on a fixed clock (Friday 09:40 New York): a_0001 active tick alert, a_0002 a 1-minute bar-close alert that fired at 09:47.</summary>
        public static AlertBook AlertBookFixed()
        {
            var t = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(new DateTime(2026, 9, 25, 9, 40, 0), Tz));
            var clock = t;
            var book = new AlertBook(null, () => clock);
            book.Create(AlertSpec.Parse(BridgeJson.Parse("{\"instrument\":\"MNQ 12-26\",\"condition\":\"crossAbove\",\"level\":20150,\"message\":\"Back above the open\"}")), 0.25, 20131.5, null, true);
            book.Create(AlertSpec.Parse(BridgeJson.Parse("{\"instrument\":\"MNQ 12-26\",\"condition\":\"crossBelow\",\"level\":20100,\"on\":\"barClose\",\"period\":{\"type\":\"Minute\",\"value\":1},\"message\":\"1m close below the open\",\"sound\":false}")),
                0.25, 20121.25, t, true);
            clock = t.AddMinutes(7);
            book.OnBarClose("MNQ 12-26", new Period("Minute", 1), t.AddMinutes(7), 20099.5);
            return book;
        }

        public static JsonValue Alerts() { return AlertWire.List(AlertBookFixed().List("all"), Tz); }

        public static JsonValue AlertCreated()
        {
            var t = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(new DateTime(2026, 9, 25, 9, 40, 0), Tz));
            var book = new AlertBook(null, () => t);
            return AlertWire.Created(book.Create(AlertSpec.Parse(BridgeJson.Parse("{\"instrument\":\"MNQ 12-26\",\"condition\":\"crossAbove\",\"level\":20130}")), 0.25, 20131.5, null, true), Tz);
        }

        // ---- plans (API.md §5.8, PLANS.md §2.2; T-139 hostChart, T-140 latency stamps) ----

        private static PlanDraft PlanDraftOf(string json)
        {
            var r = PlanParser.Parse(BridgeJson.Parse(json.Replace('\'', '"')));
            if (!r.Ok) throw new InvalidOperationException("fixture plan: " + string.Join("; ", r.Issues));
            return r.Draft;
        }

        /// <summary>
        /// A plan store on a fixed clock (Friday 09:40 New York). p_0001: an entry written for the 1-minute chart c1 (the chart
        /// the bridge recorded), drafted 09:40:00, armed 42 s later, its trigger bar closed 09:41:00, fired 300 ms after that,
        /// filled 280 ms later and its stop accepted 150 ms after the fill (the T-140 example). p_0002: an entry on the same
        /// chart, armed and waiting. p_0003: an older draft with no recorded chart (drafted before host-chart safety). p_0004: a
        /// management draft written for the 5-minute chart c2.
        /// </summary>
        public static PlanStore PlanStoreFixed()
        {
            var t = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(new DateTime(2026, 9, 25, 9, 40, 0), Tz));
            var clock = t;
            var store = new PlanStore(null, () => clock);
            var m1 = new HostChartRef("MNQ 12-26", new Period("Minute", 1));
            const string entry = "{ 'name': 'Short below 20100', 'account': 'Sim101', 'instrument': 'MNQ 12-26', 'hostChartId': 'c1', 'intent': 'entry', 'side': 'short', "
                + "'expectedPosition': { 'side': 'flat' }, 'trigger': { 'condition': { 'close': 'below', 'level': 20100 } }, 'entry': { 'type': 'market' }, "
                + "'stop': { 'type': 'price', 'price': 20150, 'minTicks': 4 }, 'sizing': { 'mode': 'risk', 'riskUsd': 200 }, 'maxRiskUsd': 250, 'maxQty': 3 }";

            var filled = store.CreateDraft(PlanDraftOf(entry), m1);
            store.Arm(filled.PlanId, filled.Revision, filled.Hash, t.AddSeconds(42), p => null);
            clock = t.AddMilliseconds(60300);
            store.MarkTriggered(filled.PlanId, t.AddSeconds(60), t.AddMilliseconds(60300));
            store.Stamp(filled.PlanId, PlanStage.EntryFilled, t.AddMilliseconds(60580));
            store.Stamp(filled.PlanId, PlanStage.StopAccepted, t.AddMilliseconds(60730));
            clock = t.AddMilliseconds(60800);
            store.MarkFilled(filled.PlanId, new PlanResult
            {
                EntryOrderId = "e1", StopOrderId = "s1", FilledQty = 1, AvgFillPrice = 20100, StopPrice = 20150, RiskUsd = 100, TriggerBarTime = t.AddSeconds(60),
            });

            clock = t.AddSeconds(120);
            var armed = store.CreateDraft(PlanDraftOf(entry.Replace("Short below 20100", "Short the second try")), m1);
            clock = t.AddSeconds(130);
            store.Arm(armed.PlanId, armed.Revision, armed.Hash, t.AddSeconds(130), p => null);

            clock = t.AddSeconds(180);
            store.CreateDraft(PlanDraftOf(entry.Replace("Short below 20100", "Drafted before host-chart safety")));
            store.CreateDraft(PlanDraftOf("{ 'name': 'Trail the short', 'intent': 'manage', 'position': { 'account': 'Sim101', 'instrument': 'MNQ 12-26' }, "
                + "'hostChartId': 'c2', 'expectedPosition': { 'side': 'short', 'qty': 2 }, 'rules': [ { 'breakeven': { 'offsetTicks': 2 } } ] }"),
                new HostChartRef("MNQ 12-26", new Period("Minute", 5)));
            return store;
        }

        /// <summary>GET /v1/plans: filled (every stamp), armed (armedAt only) and two drafts (draftedAt only).</summary>
        public static JsonValue Plans()
        {
            var plans = JsonValue.NewArray();
            foreach (var p in PlanStoreFixed().List()) plans.Add(p.ToJson(Tz));
            return JsonValue.NewObject().Add("plans", plans);
        }

        /// <summary>GET /v1/plans/p_0001: the filled plan, its recorded chart, every latency stamp and its history.</summary>
        public static JsonValue PlanOne()
        {
            var p = PlanStoreFixed().Find("p_0001");
            return JsonValue.NewObject().Add("plan", p.ToJson(Tz)).Add("history", p.HistoryJson(Tz));
        }

        /// <summary>An enter_position that completed (D-064, API.md §5.11): what POST /v1/trade/enter and GET /v1/trade/results/{requestId} answer.</summary>
        public static JsonValue ActionResultEnter()
        {
            var r = new AgentBridge.Core.Trade.ActionResult
            {
                RequestId = "enter-20261005-1", ActionId = "t_0007", Action = "enter_position", State = "completed", Sent = "yes", Replayed = false,
                Account = "Sim101", Instrument = "MNQ 12-26", PlanId = "p_0052",
                Fill = new AgentBridge.Core.Trade.ActionFill { RequestedQty = 2, FilledQty = 2, AvgPrice = 20000.25 },
                Stop = new AgentBridge.Core.Trade.ActionStop { OrderId = "ord-0002", Price = 19950, Qty = 2, State = "Working" },
                After = JsonValue.NewObject().Add("position", JsonValue.NewObject().Add("side", JsonValue.String("long")).Add("qty", JsonValue.Number(2L)).Add("avgPrice", JsonValue.Number(20000.25))),
                ObservedAt = DateTimeOffset.Parse("2026-09-25T13:40:03.200Z"),
            };
            r.OrderIds.Add("ord-0001");
            r.OrderIds.Add("ord-0002");
            r.Warnings.Add("QTY_CAPPED_TO_CEILING");
            return r.ToJson(Tz);
        }

        /// <summary>The <c>dailyLoss</c> array of GET /v1/status (D-068): one entry per account that has a limit, guard on or off.</summary>
        public static JsonValue DailyLoss()
        {
            var clock = DateTimeOffset.Parse("2026-09-25T13:40:00Z");
            var limits = new Dictionary<string, decimal?> { { "Sim101", 500m }, { "LIVE-TEST", 250m } };
            var guard = new DailyLossGuard(a => { decimal? l; return limits.TryGetValue(a, out l) ? l : null; }, null, () => clock, a => a == "Sim101");
            guard.Update("Sim101", -100, -20);
            var arr = JsonValue.NewArray();
            foreach (var name in new[] { "LIVE-TEST", "Sim101" }) arr.Add(guard.Status(name).EntryJson(name, Tz));
            return arr;
        }

        public static IDictionary<string, Func<JsonValue>> All()
        {
            return new SortedDictionary<string, Func<JsonValue>>(StringComparer.Ordinal)
            {
                { "status", Status }, { "charts", Charts }, { "chart", ChartC1 }, { "bars", BarsC1 }, { "bars-request", BarsRequest },
                { "indicator-values", IndicatorValuesC1 }, { "screenshot", Screenshot }, { "instrument", Instrument },
                { "accounts", Accounts }, { "positions", Positions }, { "orders", OrdersJson }, { "risk", Risk }, { "events", Events },
                { "drawings", DrawingsC1 }, { "drawing-created", DrawingCreated }, { "drawing-display", DrawingDisplay }, { "drawings-delete", DrawingsDelete }, { "drawings-delete-dry", DrawingsDeleteDry },
                { "alerts", Alerts }, { "alert-created", AlertCreated },
                { "plans", Plans }, { "plan", PlanOne },
                { "action-result", ActionResultEnter }, { "daily-loss", DailyLoss },
            };
        }
    }
}
