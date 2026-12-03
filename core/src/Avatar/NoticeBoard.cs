using System;
using System.Collections.Generic;
using System.Linq;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;

namespace AgentBridge.Core.Avatar
{
    /// <summary>What <see cref="NoticeBoard.Post"/> decided.</summary>
    public sealed class NoticePosted
    {
        /// <summary>False when the same text was shown in the last minute (dropped from the bubble; the caller still logs it).</summary>
        public bool Shown;
        /// <summary>How long it stays up, in milliseconds (0 when it was not shown).</summary>
        public int ExpiresInMs;
    }

    /// <summary>
    /// The queue behind the silent notice (spec §5.3, WP-B5): what Kaze's bubble and the window header say, and for how long. A notice is
    /// <b>display only</b>: no sound, no alert, no pop-up, no order. Rules: a notice stays up <see cref="Display"/> (8 s); a second one waits
    /// until the first has been up <see cref="MinShow"/> (3 s), then the newest waiting one takes over (the queue holds <see cref="QueueMax"/>);
    /// identical text within 60 s is dropped; at most <see cref="MaxPerMinute"/> shown notices a minute, then 422 LIMIT_EXCEEDED with
    /// <c>details.retryAfterMs</c>. Thread-safe; the clock is an input (tests).
    /// </summary>
    public sealed class NoticeBoard
    {
        public static readonly TimeSpan Display = TimeSpan.FromSeconds(8), MinShow = TimeSpan.FromSeconds(3), Dedupe = TimeSpan.FromSeconds(60), Window = TimeSpan.FromSeconds(60);
        public const int MaxPerMinute = 6, QueueMax = 3;

        private sealed class Shown { public string Text; public DateTimeOffset At; }

        private readonly object _lock = new object();
        private readonly Func<DateTimeOffset> _clock;
        private readonly List<Shown> _recent = new List<Shown>();
        private readonly List<string> _queue = new List<string>();
        private string _active;
        private DateTimeOffset _activeAt;

        public NoticeBoard(Func<DateTimeOffset> clock = null) { _clock = clock ?? (() => DateTimeOffset.UtcNow); }

        /// <summary>Takes a notice whose text already passed <see cref="NoticeRules"/>. Throws LIMIT_EXCEEDED past six in a minute.</summary>
        public NoticePosted Post(string text)
        {
            if (string.IsNullOrEmpty(text)) throw new ArgumentException("text");
            lock (_lock)
            {
                var now = _clock();
                _recent.RemoveAll(n => now - n.At >= Window);
                if (_recent.Any(n => n.Text == text && now - n.At < Dedupe)) return new NoticePosted { Shown = false, ExpiresInMs = 0 };
                if (_recent.Count >= MaxPerMinute)
                {
                    long retry = Math.Max(1, (long)(Window - (now - _recent[0].At)).TotalMilliseconds);
                    throw new BridgeException(ErrorCode.LimitExceeded, "At most " + MaxPerMinute + " notices a minute. Try again in " + (int)Math.Ceiling(retry / 1000.0) + " seconds.",
                        JsonValue.NewObject().Add("retryAfterMs", JsonValue.Number(retry)).Add("max", JsonValue.Number((long)MaxPerMinute)));
                }
                _recent.Add(new Shown { Text = text, At = now });
                Advance(now);
                if (_active == null) { _active = text; _activeAt = now; }
                else
                {
                    _queue.Add(text);
                    while (_queue.Count > QueueMax) _queue.RemoveAt(0);
                }
                return new NoticePosted { Shown = true, ExpiresInMs = (int)Display.TotalMilliseconds };
            }
        }

        /// <summary>The notice on show now, or null. Calling it moves the queue on with the clock.</summary>
        public string Current()
        {
            lock (_lock)
            {
                Advance(_clock());
                return _active;
            }
        }

        /// <summary>Call under the lock: an expired notice goes; a waiting one takes over once the shown one has had its minimum (the newest wins).</summary>
        private void Advance(DateTimeOffset now)
        {
            if (_active != null && now - _activeAt >= Display) _active = null;
            if (_queue.Count > 0 && (_active == null || now - _activeAt >= MinShow))
            {
                _active = _queue[_queue.Count - 1];
                _activeAt = now;
                _queue.Clear();
            }
        }
    }
}
