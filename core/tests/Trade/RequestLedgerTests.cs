using System;
using System.IO;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using AgentBridge.Core.Trade;
using Xunit;

namespace AgentBridge.Core.Tests.Trade
{
    /// <summary>The request ledger (spec §2.1, D-064): replay, reuse, in-flight duplicates, a refusal that is not pinned, restart, pruning, persistence.</summary>
    public class RequestLedgerTests : IDisposable
    {
        private readonly string dir = Path.Combine(Path.GetTempPath(), "ab-ledger-" + Guid.NewGuid().ToString("N"));
        private DateTimeOffset now = new DateTimeOffset(2026, 10, 5, 14, 0, 0, TimeSpan.Zero);

        public RequestLedgerTests() { Directory.CreateDirectory(dir); }

        public void Dispose() { try { Directory.Delete(dir, true); } catch (IOException) { } }

        private RequestLedger Open()
        {
            string warning;
            var l = RequestLedger.Load(dir, out warning, () => now);
            Assert.Null(warning);
            return l;
        }

        private static ActionResult Result(string id, string actionId, string state, string sent, string tool = TradeAction.Close)
        {
            return new ActionResult { RequestId = id, ActionId = actionId, Action = tool, State = state, Sent = sent, Account = "Sim101", Instrument = "MNQ 12-26" };
        }

        [Fact]
        public void TheBodyHashIgnoresKeyOrderAndTheRequestIdButNotTheValues()
        {
            var a = BridgeJson.Parse("{\"requestId\":\"abcdefgh\",\"account\":\"Sim101\",\"to\":{\"price\":1,\"x\":[1,2]}}");
            var b = BridgeJson.Parse("{\"to\":{\"x\":[1,2],\"price\":1},\"account\":\"Sim101\",\"requestId\":\"zzzzzzzz\"}");
            var c = BridgeJson.Parse("{\"requestId\":\"abcdefgh\",\"account\":\"Sim101\",\"to\":{\"price\":2,\"x\":[1,2]}}");
            Assert.Equal(RequestLedger.BodyHash(a), RequestLedger.BodyHash(b));
            Assert.NotEqual(RequestLedger.BodyHash(a), RequestLedger.BodyHash(c));
            Assert.Equal(16, RequestLedger.BodyHash(a).Length);
        }

        [Fact]
        public void ANewIdIsNewAndGetsTheNextBridgeCounter()
        {
            var l = Open();
            var a = l.Begin("req-0001a", TradeAction.Close, "h1");
            var b = l.Begin("req-0002a", TradeAction.Close, "h2");
            Assert.Equal(LedgerKind.New, a.Kind);
            Assert.Equal("t_0001", a.Row.ActionId);
            Assert.Equal("t_0002", b.Row.ActionId);
        }

        [Fact]
        public void SameIdAndBodyAfterSendingReplaysTheStoredResultAndNothingIsDoneAgain()
        {
            var l = Open();
            var a = l.Begin("req-0001a", TradeAction.Close, "h1");
            l.Record(Result("req-0001a", a.Row.ActionId, ActionState.Completed, SentState.Yes));
            var again = l.Begin("req-0001a", TradeAction.Close, "h1");
            Assert.Equal(LedgerKind.Replay, again.Kind);
            Assert.Equal(ActionState.Completed, again.Row.Result.State);
            Assert.Equal(a.Row.ActionId, again.Row.ActionId);
        }

        [Fact]
        public void SameIdWithAnotherBodyOrAnotherToolIsRequestIdReused()
        {
            var l = Open();
            var a = l.Begin("req-0001a", TradeAction.Close, "h1");
            l.Record(Result("req-0001a", a.Row.ActionId, ActionState.Pending, SentState.Yes));
            var ex = Assert.Throws<BridgeException>(() => l.Begin("req-0001a", TradeAction.Close, "other"));
            Assert.Equal("REQUEST_ID_REUSED", ex.Error.Code);
            Assert.Equal(409, ex.Error.Status);
            Assert.Throws<BridgeException>(() => l.Begin("req-0001a", TradeAction.AccountCloseOut, "h1"));
        }

        [Fact]
        public void ARefusalBeforeSendingIsNotPinned_ThePlainRetryAndACorrectedBodyAreBothJudgedAfresh()
        {
            var l = Open();
            var a = l.Begin("req-0001a", TradeAction.Enter, "h1");
            l.Record(Result("req-0001a", a.Row.ActionId, ActionState.Rejected, SentState.No, TradeAction.Enter));
            var retry = l.Begin("req-0001a", TradeAction.Enter, "h1");
            Assert.Equal(LedgerKind.New, retry.Kind);
            l.Record(Result("req-0001a", retry.Row.ActionId, ActionState.Rejected, SentState.No, TradeAction.Enter));
            var corrected = l.Begin("req-0001a", TradeAction.Enter, "h2-corrected");   // A-15: the corrected body, same id
            Assert.Equal(LedgerKind.New, corrected.Kind);
            l.Record(Result("req-0001a", corrected.Row.ActionId, ActionState.Completed, SentState.Yes, TradeAction.Enter));
            Assert.Equal(LedgerKind.Replay, l.Begin("req-0001a", TradeAction.Enter, "h2-corrected").Kind);
            Assert.Throws<BridgeException>(() => l.Begin("req-0001a", TradeAction.Enter, "h1"));
        }

        [Fact]
        public void ACallStillWorkingIsAReplayOfItself_NotASecondExecution()
        {
            var l = Open();
            var first = l.Begin("req-0001a", TradeAction.Close, "h1");
            var dup = l.Begin("req-0001a", TradeAction.Close, "h1");   // arrives while the first has not written anything yet
            Assert.Equal(LedgerKind.Replay, dup.Kind);
            Assert.Equal(first.Row.ActionId, dup.Row.ActionId);
            Assert.Equal(ActionState.Requested, dup.Row.Result.State);
            Assert.Throws<BridgeException>(() => l.Begin("req-0001a", TradeAction.Close, "other"));
            l.Release("req-0001a");   // the first call ended without an answer: the id is free again
            Assert.Equal(LedgerKind.New, l.Begin("req-0001a", TradeAction.Close, "h1").Kind);
        }

        [Fact]
        public void ARestartMakesEveryInFlightRowUnknownAndAReplayReturnsThat()
        {
            var l = Open();
            var a = l.Begin("req-0001a", TradeAction.Enter, "h1");
            l.Record(Result("req-0001a", a.Row.ActionId, ActionState.Pending, SentState.Yes, TradeAction.Enter));
            var done = l.Begin("req-0002a", TradeAction.Close, "h2");
            l.Record(Result("req-0002a", done.Row.ActionId, ActionState.Completed, SentState.Yes));
            var neverSent = l.Begin("req-0003a", TradeAction.Close, "h3");   // the call died in the gate, before anything was written
            Assert.NotNull(neverSent);

            var again = Open();   // a new bridge reads the file
            Assert.Equal(1, again.MarkRestart());
            var r = again.Find("req-0001a");
            Assert.Equal(ActionState.Unknown, r.State);
            Assert.Equal(SentState.Maybe, r.Sent);
            Assert.Equal("BRIDGE_RESTARTED", r.Result.Reason.Code);
            Assert.True(r.Result.Final);
            Assert.True(r.Pinned);
            Assert.Equal(ActionState.Completed, again.Find("req-0002a").State);
            Assert.Null(again.Find("req-0003a"));
            var replay = again.Begin("req-0001a", TradeAction.Enter, "h1");
            Assert.Equal(LedgerKind.Replay, replay.Kind);
            Assert.Equal("BRIDGE_RESTARTED", replay.Row.Result.Reason.Code);
            // the counter goes on after the highest stored id
            Assert.Equal("t_0003", again.Begin("req-0009a", TradeAction.Close, "h9").Row.ActionId);
        }

        [Fact]
        public void ALateSettleOfWorkThatWasInFlightCannotUndoTheRestartMark()
        {
            var l = Open();
            var a = l.Begin("req-0001a", TradeAction.Enter, "h1");
            l.Record(Result("req-0001a", a.Row.ActionId, ActionState.Pending, SentState.Yes, TradeAction.Enter));
            l.MarkRestart();
            var stored = l.Record(Result("req-0001a", a.Row.ActionId, ActionState.Completed, SentState.Yes, TradeAction.Enter));
            Assert.Equal(ActionState.Unknown, stored.State);
            Assert.Equal(ActionState.Unknown, l.Find("req-0001a").State);
        }

        [Fact]
        public void RowsOlderThan48HoursGoAndTheLedgerIsCappedAt5000()
        {
            var l = Open();
            var a = l.Begin("req-0001a", TradeAction.Close, "h1");
            l.Record(Result("req-0001a", a.Row.ActionId, ActionState.Completed, SentState.Yes));
            now = now.AddHours(49);
            l.Begin("req-0002a", TradeAction.Close, "h2");   // any call prunes
            Assert.Null(l.Find("req-0001a"));
            var cap = RequestLedger.InMemory(() => now);
            for (int i = 0; i < RequestLedger.MaxRows + 20; i++) cap.Begin("req-" + i.ToString("00000"), TradeAction.Close, "h");
            Assert.True(cap.Count <= RequestLedger.MaxRows);
            Assert.NotNull(cap.Find("req-" + (RequestLedger.MaxRows + 19).ToString("00000")));
            Assert.Null(cap.Find("req-00000"));
        }

        [Fact]
        public void ItIsPersistedAndAStoppedLedgerWritesNothingMore()
        {
            var l = Open();
            var a = l.Begin("req-0001a", TradeAction.Close, "h1");
            var res = Result("req-0001a", a.Row.ActionId, ActionState.Completed, SentState.Yes);
            res.Fill = new ActionFill { RequestedQty = 2, FilledQty = 2, AvgPrice = 20000.25 };
            res.Warnings.Add("UNPROTECTED");
            res.OrderIds.Add("ord-1");
            l.Record(res);
            var path = Path.Combine(dir, RequestLedger.FileName);
            Assert.True(File.Exists(path));
            var back = Open().Find("req-0001a");
            Assert.Equal(20000.25, back.Result.Fill.AvgPrice);
            Assert.Equal(new[] { "UNPROTECTED" }, back.Result.Warnings.ToArray());
            Assert.Equal(new[] { "ord-1" }, back.Result.OrderIds.ToArray());
            Assert.Equal("canonicalBodyHash", BridgeJson.Parse(File.ReadAllText(path)).Get("rows").Items[0].Properties[3].Key);
            l.Stop();
            var b = l.Begin("req-0002a", TradeAction.Close, "h2");
            l.Record(Result("req-0002a", b.Row.ActionId, ActionState.Completed, SentState.Yes));
            Assert.Null(Open().Find("req-0002a"));   // F5: the new bridge owns the file
        }

        [Fact]
        public void AnUnreadableFileIsSetAsideAndTheLedgerStartsEmptyWithAWarning()
        {
            File.WriteAllText(Path.Combine(dir, RequestLedger.FileName), "{ not json");
            string warning;
            var l = RequestLedger.Load(dir, out warning, () => now);
            Assert.NotNull(warning);
            Assert.Contains("starts empty", warning);
            Assert.Equal(0, l.Count);
            Assert.Single(Directory.GetFiles(dir, "actions.corrupt-*.json"));
        }

        [Fact]
        public void ActionResultRoundTripsThroughTheWireAndTheStore()
        {
            var r = Result("req-0001a", "t_0007", ActionState.Pending, SentState.Yes, TradeAction.Enter);
            r.PlanId = "p_0052";
            r.OrderIds.AddRange(new[] { "AB:p_0052:E", "AB:p_0052:S" });
            r.Fill = new ActionFill { RequestedQty = 3, FilledQty = 1 };
            r.Stop = new ActionStop { OrderId = "AB:p_0052:S", Price = 19950, Qty = 1, State = "Working" };
            r.Reason = new ActionReason("X", "y");
            r.ObservedAt = now;
            var wire = r.ToJson(TimeZoneInfo.Utc);
            Assert.False(wire.GetBool("final"));
            Assert.True(wire.Get("fill").GetBool("partial"));
            Assert.Equal("AB:p_0052:S", wire.Get("stop").GetString("orderId"));
            Assert.Equal("p_0052", wire.Get("refs").GetString("planId"));
            var back = ActionResult.FromStore(BridgeJson.Parse(r.ToStore().ToString()));
            Assert.Equal(r.ToStore().ToString(), back.ToStore().ToString());
        }
    }
}
