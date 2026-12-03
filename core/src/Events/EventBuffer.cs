using System;
using System.Collections.Generic;
using System.Diagnostics;
using AgentBridge.Core.Json;

namespace AgentBridge.Core.Events
{
    public sealed class BridgeEvent
    {
        public long Seq { get; private set; }
        public string Type { get; private set; }
        public DateTimeOffset Time { get; private set; }
        public JsonValue Data { get; private set; }

        public BridgeEvent(long seq, string type, DateTimeOffset time, JsonValue data) { Seq = seq; Type = type; Time = time; Data = data; }
    }

    public sealed class EventQueryResult
    {
        public IList<BridgeEvent> Events { get; private set; }
        /// <summary>Cursor for the next call's "after".</summary>
        public long Next { get; private set; }
        /// <summary>True when events after the caller's cursor were already dropped from the buffer.</summary>
        public bool Gap { get; private set; }

        public EventQueryResult(IList<BridgeEvent> events, long next, bool gap) { Events = events; Next = next; Gap = gap; }
    }

    /// <summary>Ring buffer of the last N events with long-poll queries (API.md §5.4). Thread-safe; Append never blocks.</summary>
    public sealed class EventBuffer
    {
        public const int MaxWaitMs = 25000;

        private readonly object _lock = new object();
        private readonly BridgeEvent[] _ring;
        private long _seq;   // last assigned sequence number (0 = none yet)

        public EventBuffer(int capacity)
        {
            if (capacity < 1) throw new ArgumentOutOfRangeException("capacity");
            _ring = new BridgeEvent[capacity];
        }

        public long CurrentSeq { get { lock (_lock) return _seq; } }

        public long Append(string type, JsonValue data, DateTimeOffset time)
        {
            if (string.IsNullOrEmpty(type)) throw new ArgumentException("type required");
            lock (_lock)
            {
                _seq++;
                _ring[(int)((_seq - 1) % _ring.Length)] = new BridgeEvent(_seq, type, time, data ?? JsonValue.NewObject());
                System.Threading.Monitor.PulseAll(_lock);
                return _seq;
            }
        }

        /// <param name="after">Cursor from a previous call; null = just return the current cursor.</param>
        /// <param name="types">Event types to return; null or empty = all.</param>
        /// <param name="waitMs">0..25000: how long to wait for a matching event when there is none yet.</param>
        public EventQueryResult Query(long? after, ICollection<string> types, int waitMs)
        {
            if (waitMs < 0 || waitMs > MaxWaitMs) throw new ArgumentOutOfRangeException("waitMs", "waitMs must be 0.." + MaxWaitMs);
            lock (_lock)
            {
                if (!after.HasValue) return new EventQueryResult(new List<BridgeEvent>(), _seq, false);
                // A cursor ahead of this buffer comes from an earlier bridge (NinjaTrader restart or recompile): say so now
                // instead of waiting for the new sequence to catch up (BUILD-PLAN plan issue, T-036).
                if (after.Value > _seq) return new EventQueryResult(new List<BridgeEvent>(), _seq, true);
                var sw = Stopwatch.StartNew();
                while (true)
                {
                    var found = Collect(after.Value, types);
                    long oldest = Math.Max(1, _seq - _ring.Length + 1);
                    bool gap = after.Value < oldest - 1;
                    long remaining = waitMs - sw.ElapsedMilliseconds;
                    if (found.Count > 0 || remaining <= 0) return new EventQueryResult(found, Math.Max(_seq, after.Value), gap);
                    System.Threading.Monitor.Wait(_lock, (int)remaining);
                }
            }
        }

        private List<BridgeEvent> Collect(long after, ICollection<string> types)
        {
            var list = new List<BridgeEvent>();
            long oldest = Math.Max(1, _seq - _ring.Length + 1);
            for (long s = Math.Max(after + 1, oldest); s <= _seq; s++)
            {
                var e = _ring[(int)((s - 1) % _ring.Length)];
                if (types == null || types.Count == 0 || types.Contains(e.Type)) list.Add(e);
            }
            return list;
        }
    }
}
