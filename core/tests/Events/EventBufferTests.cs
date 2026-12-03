using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AgentBridge.Core.Events;
using AgentBridge.Core.Json;
using Xunit;

namespace AgentBridge.Core.Tests.Events
{
    public class EventBufferTests
    {
        private static readonly DateTimeOffset T = new DateTimeOffset(2026, 9, 26, 9, 31, 0, TimeSpan.FromHours(-4));

        [Fact]
        public void NoCursorReturnsCurrentSeq()
        {
            var b = new EventBuffer(10);
            b.Append("bar.closed", null, T);
            b.Append("execution", null, T);
            var r = b.Query(null, null, 0);
            Assert.Empty(r.Events);
            Assert.Equal(2, r.Next);
        }

        [Fact]
        public void ReturnsInOrderAfterCursor()
        {
            var b = new EventBuffer(10);
            for (int i = 0; i < 5; i++) b.Append("bar.closed", JsonValue.Number((long)i), T);
            var r = b.Query(2, null, 0);
            Assert.Equal(new long[] { 3, 4, 5 }, r.Events.Select(e => e.Seq));
            Assert.Equal(5, r.Next);
            Assert.False(r.Gap);
        }

        [Fact]
        public void TypeFilter()
        {
            var b = new EventBuffer(10);
            b.Append("bar.closed", null, T);
            b.Append("execution", null, T);
            b.Append("bar.closed", null, T);
            var r = b.Query(0, new HashSet<string> { "execution" }, 0);
            Assert.Single(r.Events);
            Assert.Equal(2, r.Events[0].Seq);
            Assert.Equal(3, r.Next);
        }

        [Fact]
        public void WaitReturnsEarlyWhenEventArrives()
        {
            var b = new EventBuffer(10);
            var sw = Stopwatch.StartNew();
            var t = Task.Run(() => b.Query(0, null, 5000));
            Thread.Sleep(300);
            long appendedAt = sw.ElapsedMilliseconds;
            b.Append("bar.closed", null, T);
            var r = t.Result;
            Assert.Single(r.Events);
            Assert.True(sw.ElapsedMilliseconds - appendedAt < 200, "returned " + (sw.ElapsedMilliseconds - appendedAt) + " ms after the append");
        }

        [Fact]
        public void WaitIgnoresNonMatchingEvents()
        {
            var b = new EventBuffer(10);
            var t = Task.Run(() => b.Query(0, new HashSet<string> { "execution" }, 800));
            Thread.Sleep(100);
            b.Append("bar.closed", null, T);
            var r = t.Result;
            Assert.Empty(r.Events);
            Assert.Equal(1, r.Next);
        }

        [Fact]
        public void WaitTimesOutEmpty()
        {
            var b = new EventBuffer(10);
            var sw = Stopwatch.StartNew();
            var r = b.Query(0, null, 300);
            Assert.Empty(r.Events);
            Assert.InRange(sw.ElapsedMilliseconds, 250, 2000);
        }

        [Fact]
        public void GapAfterOverflow()
        {
            var b = new EventBuffer(3);
            for (int i = 0; i < 10; i++) b.Append("bar.closed", null, T);
            var r = b.Query(2, null, 0);
            Assert.True(r.Gap);
            Assert.Equal(new long[] { 8, 9, 10 }, r.Events.Select(e => e.Seq));
            Assert.False(b.Query(7, null, 0).Gap);
        }

        [Fact]
        public void CursorFromAnEarlierBridgeIsAGap()
        {
            var b = new EventBuffer(10);
            b.Append("bar.closed", null, T);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var r = b.Query(500, null, 2000);
            Assert.True(r.Gap);
            Assert.Empty(r.Events);
            Assert.Equal(1, r.Next);
            Assert.True(sw.ElapsedMilliseconds < 500, "must not wait");
        }

        [Fact]
        public void WaitOutOfRangeThrows()
        {
            var b = new EventBuffer(3);
            Assert.Throws<ArgumentOutOfRangeException>(() => b.Query(0, null, 25001));
            Assert.Throws<ArgumentOutOfRangeException>(() => b.Query(0, null, -1));
        }

        [Fact]
        public void ParallelAppendsGetUniqueSeqs()
        {
            var b = new EventBuffer(5000);
            var seqs = new System.Collections.Concurrent.ConcurrentBag<long>();
            Parallel.For(0, 4, _ => { for (int i = 0; i < 1000; i++) seqs.Add(b.Append("execution", null, T)); });
            Assert.Equal(4000, seqs.Distinct().Count());
            Assert.Equal(4000, b.CurrentSeq);
        }
    }
}
