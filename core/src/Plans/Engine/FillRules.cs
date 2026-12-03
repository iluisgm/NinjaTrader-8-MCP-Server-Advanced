using System;
using System.Collections.Generic;

namespace AgentBridge.Core.Plans
{
    public enum FillActionKind { SubmitStop, ChangeStopQty, Flatten, CancelEntryRemainder, Done }

    /// <summary>
    /// An instruction for the order code (BUILD-PLAN T-079, SIM ONLY). Order names: entry AB:&lt;planId&gt;:E, stop
    /// AB:&lt;planId&gt;:S, flatten AB:&lt;planId&gt;:X (PLANS.md §5.2). This core never calls the platform.
    /// </summary>
    public sealed class FillAction
    {
        public FillActionKind Kind;
        public string OrderName;
        public int Qty;
        /// <summary>SubmitStop: the stop price. ChangeStopQty: the stop's own current price, re-sent (DESIGN §6).</summary>
        public double Price;
        /// <summary>Done: the plan's end state ("filled" or "failed") and reason (e.g. PARTIAL, STOP_REJECTED).</summary>
        public string State, Reason;

        public override string ToString()
        {
            switch (Kind)
            {
                case FillActionKind.SubmitStop: return "SubmitStop(" + Qty + " @ " + Price + ")";
                case FillActionKind.ChangeStopQty: return "ChangeStopQty(" + Qty + " @ " + Price + ")";
                case FillActionKind.Flatten: return "Flatten(" + Qty + ")";
                case FillActionKind.CancelEntryRemainder: return "CancelEntryRemainder";
                default: return "Done(" + State + (Reason != null ? ", " + Reason : "") + ")";
            }
        }
    }

    /// <summary>
    /// F1–F5 of PLANS.md §5.2 as a state machine over the events of one triggered entry or scale-in. The caller feeds it:
    /// the entry's fills, the stop's state (with its live price), the entry's rejection, the last price and a timer in ms
    /// since the entry was sent; it returns what to do. Fail-closed: a stop that cannot be placed, is rejected or is not
    /// acknowledged in 3000 ms flattens every filled contract; a fill that arrives after a failure is flattened at once.
    /// Scale-out order handling (PLANS.md §7 D, §9) is not here: T-081 finishes that design.
    /// </summary>
    public sealed class FillRules
    {
        public const int StopAckMs = 3000;
        public const int EntryFillMs = 5000;

        private readonly string _planId;
        private readonly bool _isLong;
        private readonly int _orderedQty;
        private double _stopPrice;
        private double? _last;
        private int _filled;
        private bool _stopSubmitted, _stopConfirmed, _entryClosed, _done, _failed;
        private long _stopSubmittedAt, _now;

        public FillRules(string planId, string side, int orderedQty, double stopPrice)
        {
            _planId = planId;
            _isLong = side == "long";
            _orderedQty = orderedQty;
            _stopPrice = stopPrice;
        }

        public int Filled { get { return _filled; } }
        public bool IsDone { get { return _done; } }
        private string Name(char c) { return "AB:" + _planId + ":" + c; }

        public IList<FillAction> LastPrice(double price)
        {
            _last = price;
            return new List<FillAction>();
        }

        /// <summary>One execution of the entry order (qty of this execution). <paramref name="price"/> also counts as the last price.</summary>
        public IList<FillAction> EntryFill(int qty, double? price = null)
        {
            var a = new List<FillAction>();
            if (qty <= 0) return a;
            if (price.HasValue) _last = price;
            if (_failed)
            {
                // Late fill after a failure: never leave it unprotected.
                a.Add(new FillAction { Kind = FillActionKind.Flatten, OrderName = Name('X'), Qty = qty });
                return a;
            }
            if (_done) return a;
            _filled += qty;
            if (!_stopSubmitted)
            {
                // F2: a stop already on or past price can never be placed → flatten what filled.
                if (_last.HasValue && (_isLong ? _stopPrice >= _last.Value : _stopPrice <= _last.Value))
                    return Fail(a, "STOP_UNPLACEABLE");
                // F1: first fill → the stop for the filled qty.
                a.Add(new FillAction { Kind = FillActionKind.SubmitStop, OrderName = Name('S'), Qty = _filled, Price = _stopPrice });
                _stopSubmitted = true;
                _stopSubmittedAt = _now;
            }
            else
            {
                // F1: later fills → the stop covers the cumulative qty, re-sending its own current price.
                a.Add(new FillAction { Kind = FillActionKind.ChangeStopQty, OrderName = Name('S'), Qty = _filled, Price = _stopPrice });
            }
            if (_filled >= _orderedQty) _entryClosed = true;
            return Finish(a);
        }

        /// <summary>
        /// The stop order's state: "Accepted" | "Working" confirm it; "Rejected" | "Cancelled" fail it (F3). <paramref name="livePrice"/>
        /// is Order.StopPrice read live, re-sent by the next quantity change.
        /// </summary>
        public IList<FillAction> StopState(string state, double? livePrice = null)
        {
            var a = new List<FillAction>();
            if (_done || !_stopSubmitted) return a;
            if (livePrice.HasValue) _stopPrice = livePrice.Value;
            if (state == "Accepted" || state == "Working")
            {
                _stopConfirmed = true;
                return Finish(a);
            }
            if (state == "Rejected" || state == "Cancelled") return Fail(a, "STOP_REJECTED");
            return a;
        }

        /// <summary>F5: the entry was rejected. Nothing filled → failed ENTRY_REJECTED; a part filled → it is kept, protected (as F4).</summary>
        public IList<FillAction> EntryRejected()
        {
            var a = new List<FillAction>();
            if (_done) return a;
            _entryClosed = true;
            if (_filled == 0) return Done(a, PlanState.Failed, PlanState.EntryRejected);
            return Finish(a);
        }

        /// <summary>Milliseconds since the entry was sent. F3: the stop not confirmed 3000 ms after it was sent. F4: the entry not fully filled after 5000 ms.</summary>
        public IList<FillAction> Timer(long ms)
        {
            _now = ms;
            var a = new List<FillAction>();
            if (_done) return a;
            if (_stopSubmitted && !_stopConfirmed && ms - _stopSubmittedAt >= StopAckMs) return Fail(a, "STOP_REJECTED");
            if (!_entryClosed && ms >= EntryFillMs)
            {
                a.Add(new FillAction { Kind = FillActionKind.CancelEntryRemainder, OrderName = Name('E') });
                _entryClosed = true;
                if (_filled == 0) return Done(a, PlanState.Failed, "ENTRY_TIMEOUT");
                return Finish(a);
            }
            return a;
        }

        /// <summary>
        /// Something went wrong outside the rules (an order-handling error in the AddOn): fail closed now — cancel the entry's
        /// remainder, close every filled contract, end failed with <paramref name="reason"/>. Later fills are closed too.
        /// </summary>
        public IList<FillAction> Abort(string reason)
        {
            var a = new List<FillAction>();
            if (_done) return a;
            return Fail(a, string.IsNullOrEmpty(reason) ? PlanState.Interrupted : reason);
        }

        /// <summary>Filled when the entry is closed and the stop is confirmed; "PARTIAL" when less than ordered filled.</summary>
        private IList<FillAction> Finish(List<FillAction> a)
        {
            if (_entryClosed && _stopConfirmed && _filled > 0)
                return Done(a, PlanState.Filled, _filled < _orderedQty ? "PARTIAL" : null);
            return a;
        }

        private IList<FillAction> Fail(List<FillAction> a, string reason)
        {
            if (!_entryClosed) a.Add(new FillAction { Kind = FillActionKind.CancelEntryRemainder, OrderName = Name('E') });
            _entryClosed = true;
            if (_filled > 0) a.Add(new FillAction { Kind = FillActionKind.Flatten, OrderName = Name('X'), Qty = _filled });
            _failed = true;
            return Done(a, PlanState.Failed, reason);
        }

        private IList<FillAction> Done(List<FillAction> a, string state, string reason)
        {
            a.Add(new FillAction { Kind = FillActionKind.Done, State = state, Reason = reason });
            _done = true;
            return a;
        }
    }
}
