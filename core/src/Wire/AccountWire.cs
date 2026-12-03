using System;
using System.Collections.Generic;
using System.Linq;
using AgentBridge.Core.Json;
using AgentBridge.Core.Risk;

namespace AgentBridge.Core.Wire
{
    /// <summary>Wire shapes of API.md §5.3 (read-only account data).</summary>
    public static class AccountWire
    {
        public sealed class Account
        {
            public string Name, Kind, Connection, Currency;
            public bool Connected, Settling;
            public double CashValue, RealizedPnl, UnrealizedPnl;
        }

        public sealed class Position
        {
            public string Account, Instrument, Side, LastFillTime;
            public int Qty;
            public double AvgPrice, UnrealizedPnl;
            public bool Settling;
        }

        public sealed class Order
        {
            public string OrderId, Account, Instrument, Name, Action, Type, State, Oco, Origin, Time;
            public int Qty, Filled;
            public double? LimitPrice, StopPrice;
        }

        public static double Money(double d) { return Math.Round(d, 2, MidpointRounding.AwayFromZero); }

        public static JsonValue Accounts(IEnumerable<Account> accounts)
        {
            return J.Obj().Add("accounts", J.Arr(accounts.Select(a => J.Obj()
                .Add("name", J.S(a.Name)).Add("kind", J.S(a.Kind)).Add("connection", J.S(a.Connection))
                .Add("connected", J.B(a.Connected)).Add("currency", J.S(a.Currency))
                .Add("cashValue", J.N(Money(a.CashValue))).Add("realizedPnl", J.N(Money(a.RealizedPnl)))
                .Add("unrealizedPnl", J.N(Money(a.UnrealizedPnl))).Add("settling", J.B(a.Settling)))));
        }

        public static JsonValue Positions(IEnumerable<Position> positions)
        {
            return J.Obj().Add("positions", J.Arr(positions.Select(p => J.Obj()
                .Add("account", J.S(p.Account)).Add("instrument", J.S(p.Instrument)).Add("side", J.S(p.Side))
                .Add("qty", J.I(p.Qty)).Add("avgPrice", J.N(p.AvgPrice)).Add("unrealizedPnl", J.N(Money(p.UnrealizedPnl)))
                .Add("settling", J.B(p.Settling)).Add("lastFillTime", J.S(p.LastFillTime)))));
        }

        public static JsonValue Orders(IEnumerable<Order> orders)
        {
            return J.Obj().Add("orders", J.Arr(orders.Select(o => J.Obj()
                .Add("orderId", J.S(o.OrderId)).Add("account", J.S(o.Account)).Add("instrument", J.S(o.Instrument))
                .Add("name", J.S(o.Name)).Add("action", J.S(o.Action)).Add("type", J.S(o.Type))
                .Add("qty", J.I(o.Qty)).Add("filled", J.I(o.Filled))
                .Add("limitPrice", J.N(o.LimitPrice)).Add("stopPrice", J.N(o.StopPrice))
                .Add("state", J.S(o.State)).Add("oco", J.S(o.Oco)).Add("origin", J.S(o.Origin)).Add("time", J.S(o.Time)))));
        }

        public static JsonValue Risk(IEnumerable<RiskRow> rows)
        {
            return J.Obj().Add("risk", J.Arr(rows.Select(r => J.Obj()
                .Add("account", J.S(r.Account)).Add("instrument", J.S(r.Instrument)).Add("side", J.S(r.Side))
                .Add("qty", J.I(r.Qty)).Add("avgPrice", J.N(r.AvgPrice)).Add("pointValue", J.N(r.PointValue))
                .Add("currency", J.S(r.Currency))
                .Add("stops", J.Arr(r.Stops.Select(s => J.Obj().Add("orderId", J.S(s.OrderId)).Add("stopPrice", J.N(s.StopPrice)).Add("qty", J.I(s.Qty)))))
                .Add("protectedQty", J.I(r.ProtectedQty)).Add("unprotectedQty", J.I(r.UnprotectedQty))
                .Add("riskToStops", J.N(r.RiskToStops)).Add("settling", J.B(r.Settling))
                .Add("notes", J.Strs(r.Notes)))));
        }
    }
}
