using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using AgentBridge.Core.Risk;
using AgentBridge.Core.Wire;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    /// <summary>
    /// GET /v1/accounts, /v1/positions, /v1/orders, /v1/risk (API.md §5.3). READ ONLY: these handlers copy NinjaTrader's
    /// account collections into the core snapshots and never call a method that places, alters or removes an order.
    /// Instruments are compared by FullName (DESIGN §6); order prices are read from the live Order at request time.
    /// </summary>
    internal sealed class AccountsHandler
    {
        private static readonly Regex AtmOrderName = new Regex(@"^(Stop|Target)\d+$", RegexOptions.CultureInvariant);
        private readonly ExecutionTracker tracker;

        public AccountsHandler(ExecutionTracker tracker) { this.tracker = tracker; }

        public JsonValue Accounts(HttpRequest req)
        {
            tracker.EnsureSubscribed();
            var rows = new List<AccountWire.Account>();
            foreach (var a in SelectAccounts(null))
            {
                var currency = a.Denomination;
                rows.Add(new AccountWire.Account
                {
                    Name = a.Name,
                    Kind = Kind(a),
                    Connection = ConnectionName(a),
                    Connected = a.ConnectionStatus == global::NinjaTrader.Cbi.ConnectionStatus.Connected,
                    Currency = Iso(currency),
                    CashValue = a.Get(global::NinjaTrader.Cbi.AccountItem.CashValue, currency),
                    RealizedPnl = a.Get(global::NinjaTrader.Cbi.AccountItem.RealizedProfitLoss, currency),
                    UnrealizedPnl = a.Get(global::NinjaTrader.Cbi.AccountItem.UnrealizedProfitLoss, currency),
                    Settling = tracker.AccountSettling(a.Name),
                });
            }
            return AccountWire.Accounts(rows);
        }

        public JsonValue Positions(HttpRequest req)
        {
            tracker.EnsureSubscribed();
            var tz = BridgeHost.DisplayTimeZone;
            var rows = new List<AccountWire.Position>();
            foreach (var a in SelectAccounts(req.QueryValue("account")))
            {
                foreach (var p in CopyPositions(a))
                {
                    var side = Side(p.MarketPosition);
                    if (side == null || p.Quantity == 0 || p.Instrument == null) continue;   // flat positions are left out
                    var name = p.Instrument.FullName;
                    var last = tracker.LastFill(a.Name, name);
                    rows.Add(new AccountWire.Position
                    {
                        Account = a.Name,
                        Instrument = name,
                        Side = side,
                        Qty = p.Quantity,
                        AvgPrice = p.AveragePrice,
                        UnrealizedPnl = p.GetUnrealizedProfitLoss(global::NinjaTrader.Cbi.PerformanceUnit.Currency),
                        Settling = tracker.PositionSettling(a.Name, name),
                        LastFillTime = last.HasValue ? WireTime.Format(last.Value, tz) : null,
                    });
                }
            }
            return AccountWire.Positions(rows);
        }

        public JsonValue Orders(HttpRequest req)
        {
            var stateFilter = req.QueryValue("state") ?? "working";
            if (stateFilter != "working" && stateFilter != "all")
                throw BridgeException.InvalidField("state", "state must be working or all.");
            var tz = BridgeHost.DisplayTimeZone;
            var rows = new List<AccountWire.Order>();
            foreach (var a in SelectAccounts(req.QueryValue("account")))
            {
                foreach (var o in CopyOrders(a))
                {
                    if (stateFilter == "working" && global::NinjaTrader.Cbi.Order.IsTerminalState(o.OrderState)) continue;
                    var snap = Snapshot(o, a.Name);
                    rows.Add(new AccountWire.Order
                    {
                        OrderId = snap.OrderId,
                        Account = a.Name,
                        Instrument = snap.Instrument,
                        Name = o.Name,
                        Action = snap.Action,
                        Type = snap.Type,
                        Qty = snap.Qty,
                        Filled = snap.Filled,
                        LimitPrice = snap.LimitPrice,
                        StopPrice = snap.StopPrice,
                        State = snap.State,
                        Oco = string.IsNullOrEmpty(o.Oco) ? null : o.Oco,
                        Origin = Origin(o),
                        Time = ChartsHandler.BarTime(o.Time, tz),
                    });
                }
            }
            return AccountWire.Orders(rows);
        }

        public JsonValue Risk(HttpRequest req)
        {
            tracker.EnsureSubscribed();
            var rows = new List<RiskRow>();
            foreach (var a in SelectAccounts(req.QueryValue("account")))
            {
                var orders = CopyOrders(a).Select(o => Snapshot(o, a.Name)).ToList();
                foreach (var p in CopyPositions(a))
                {
                    var side = Side(p.MarketPosition);
                    if (side == null || p.Quantity == 0 || p.Instrument == null) continue;
                    var name = p.Instrument.FullName;
                    var snap = new PositionSnapshot
                    {
                        Account = a.Name,
                        Instrument = name,
                        Side = side,
                        Qty = p.Quantity,
                        AvgPrice = p.AveragePrice,
                        PointValue = p.Instrument.MasterInstrument.PointValue,
                        Currency = Iso(a.Denomination),
                        Settling = tracker.PositionSettling(a.Name, name),
                    };
                    rows.Add(OpenRisk.Compute(snap, orders));
                }
            }
            return AccountWire.Risk(rows);
        }

        /// <summary>All accounts, or the named one (404 ACCOUNT_NOT_FOUND if it does not exist).</summary>
        private static List<global::NinjaTrader.Cbi.Account> SelectAccounts(string name)
        {
            List<global::NinjaTrader.Cbi.Account> accounts;
            var all = global::NinjaTrader.Cbi.Account.All;
            lock (all) accounts = all.Where(a => a != null).ToList();   // locking the collection is inferred
            if (name == null) return accounts;
            var match = accounts.Where(a => string.Equals(a.Name, name, StringComparison.Ordinal)).ToList();
            if (match.Count == 0)
                throw new BridgeException(ErrorCode.AccountNotFound, "No account named '" + name + "'.",
                    JsonValue.NewObject().Add("account", JsonValue.String(name)));
            return match;
        }

        internal static List<global::NinjaTrader.Cbi.Position> CopyPositions(global::NinjaTrader.Cbi.Account a)
        {
            lock (a.Positions) return a.Positions.Where(p => p != null).ToList();
        }

        internal static List<global::NinjaTrader.Cbi.Order> CopyOrders(global::NinjaTrader.Cbi.Account a)
        {
            lock (a.Orders) return a.Orders.Where(o => o != null).ToList();
        }

        /// <summary>Order → core snapshot. Prices come from the live Order object now, never a cache (DESIGN §6).</summary>
        internal static OrderSnapshot Snapshot(global::NinjaTrader.Cbi.Order o, string account)
        {
            var type = o.OrderType;
            bool hasLimit = type == global::NinjaTrader.Cbi.OrderType.Limit || type == global::NinjaTrader.Cbi.OrderType.StopLimit;
            bool hasStop = type == global::NinjaTrader.Cbi.OrderType.StopMarket || type == global::NinjaTrader.Cbi.OrderType.StopLimit
                           || type == global::NinjaTrader.Cbi.OrderType.MIT;
            var master = o.Instrument != null ? o.Instrument.MasterInstrument : null;
            Func<double, double> tick = v => master != null ? master.RoundToTickSize(v) : v;
            return new OrderSnapshot
            {
                OrderId = o.OrderId,
                Account = account,
                Instrument = o.Instrument != null ? o.Instrument.FullName : null,
                Action = o.OrderAction.ToString(),
                Type = type.ToString(),
                State = o.OrderState.ToString(),
                Qty = o.Quantity,
                Filled = o.Filled,
                LimitPrice = hasLimit ? tick(o.LimitPrice) : (double?)null,
                StopPrice = hasStop ? tick(o.StopPrice) : (double?)null,
            };
        }

        private static readonly Dictionary<string, string> IsoCurrency = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "AustralianDollar", "AUD" }, { "BritishPound", "GBP" }, { "CanadianDollar", "CAD" }, { "Euro", "EUR" },
            { "HongKongDollar", "HKD" }, { "JapaneseYen", "JPY" }, { "SwissFranc", "CHF" }, { "UsDollar", "USD" },
            { "KoreanWon", "KRW" }, { "IndianRupee", "INR" }, { "SwedishKrona", "SEK" }, { "MexicanPeso", "MXN" },
            { "BrazilianReal", "BRL" }, { "SingaporeDollar", "SGD" }, { "ChinaYuan", "CNY" }, { "MalaysiaRinggit", "MYR" },
            { "ThailandBaht", "THB" }, { "TaiwanNewDollar", "TWD" }, { "NewZealandDollar", "NZD" }, { "SouthAfricanRand", "ZAR" },
            { "CzechRepublicKoruna", "CZK" }, { "NorwayKrone", "NOK" }, { "DenmarkKrone", "DKK" }, { "HungaryForint", "HUF" },
            { "PolandZloty", "PLN" }, { "TurkeyLira", "TRY" }, { "IsraeliShekel", "ILS" }, { "RussiaRuble", "RUB" },
            { "SaudiRiyal", "SAR" },
        };

        /// <summary>NinjaTrader's Currency enum ("UsDollar") → ISO 4217 ("USD"), as in API.md. Unknown names pass through.</summary>
        internal static string Iso(global::NinjaTrader.Cbi.Currency c)
        {
            string iso;
            var name = c.ToString();
            return IsoCurrency.TryGetValue(name, out iso) ? iso : name;
        }

        internal static string Side(global::NinjaTrader.Cbi.MarketPosition mp)
        {
            if (mp == global::NinjaTrader.Cbi.MarketPosition.Long) return "long";
            if (mp == global::NinjaTrader.Cbi.MarketPosition.Short) return "short";
            return null;
        }

        /// <summary>
        /// "sim" only for NinjaTrader's own simulator and playback providers (inferred, PROBES §P6). Anything else,
        /// including a prop-firm evaluation account at a broker, is "live": unknown is treated as live (API.md §5.3).
        /// </summary>
        internal static string Kind(global::NinjaTrader.Cbi.Account a)
        {
            var p = a.Provider;
            return p == global::NinjaTrader.Cbi.Provider.Simulator || p == global::NinjaTrader.Cbi.Provider.Playback ? "sim" : "live";
        }

        /// <summary>D-007: only the connection's display name (Options.Name) is read; nothing else from Options.</summary>
        private static string ConnectionName(global::NinjaTrader.Cbi.Account a)
        {
            var c = a.Connection;
            return c != null && c.Options != null ? c.Options.Name : null;
        }

        /// <summary>Best effort (API.md §5.3): classify plan and ATM order names for reads and events; otherwise "unknown".</summary>
        internal static string Origin(global::NinjaTrader.Cbi.Order o)
        {
            return global::AgentBridge.Core.Orders.OrderOrigin.FromName(o.Name);
        }
    }
}
