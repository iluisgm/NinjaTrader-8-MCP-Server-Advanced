using System;
using System.Collections.Generic;

namespace AgentBridge.Core.Telegram
{
    public enum SupervisorState { Off, Starting, Running, Degraded, Backoff, NeedsSetup, NeedsAttention, Busy, Failed, NotInstalled }

    /// <summary>Clock-injected decisions only; never starts, kills or enumerates a process.</summary>
    public sealed class SupervisorPolicy
    {
        private readonly Queue<DateTimeOffset> failures = new Queue<DateTimeOffset>();
        private static readonly int[] Delays = { 5, 15, 60, 300 };
        private int lockRetries;
        public bool Wanted { get; private set; }
        public SupervisorState State { get; private set; }
        public string Reason { get; private set; }
        public DateTimeOffset? NextStart { get; private set; }
        public void Enable(bool on, DateTimeOffset now)
        {
            Wanted = on; State = on ? SupervisorState.Starting : SupervisorState.Off; Reason = null; NextStart = on ? (DateTimeOffset?)now : null;
            failures.Clear(); lockRetries = 0;
        }
        public bool Due(DateTimeOffset now) { return Wanted && NextStart.HasValue && now >= NextStart.Value; }
        public void Started() { NextStart = null; State = SupervisorState.Starting; }
        public void Observed(bool degraded) { if (Wanted) { State = degraded ? SupervisorState.Degraded : SupervisorState.Running; Reason = null; } }
        public void CannotStart(string reason) { State = SupervisorState.NotInstalled; Reason = reason; NextStart = null; }
        public void Exited(int code, DateTimeOffset now, bool requested = false)
        {
            NextStart = null;
            if (!Wanted || requested || code == 0) { State = SupervisorState.Off; return; }
            if (code == 10) { State = SupervisorState.NeedsSetup; Reason = "CONFIG_INVALID"; return; }
            if (code == 11 || code == 12) { State = SupervisorState.NeedsAttention; Reason = code == 11 ? "TOKEN_REJECTED" : "DESTINATION_UNAVAILABLE"; return; }
            if (code == 13)
            {
                lockRetries++;
                if (lockRetries <= 10) { State = SupervisorState.Starting; Reason = "LOCK_HELD"; NextStart = now.AddSeconds(1); }
                else { State = SupervisorState.Busy; Reason = "FOREIGN_INSTANCE"; }
                return;
            }
            lockRetries = 0;
            while (failures.Count > 0 && now - failures.Peek() >= TimeSpan.FromMinutes(10)) failures.Dequeue();
            failures.Enqueue(now);
            if (failures.Count >= 5) { State = SupervisorState.Failed; Reason = "RESTART_LIMIT"; return; }
            State = SupervisorState.Backoff; Reason = "UNEXPECTED_EXIT"; NextStart = now.AddSeconds(Delays[Math.Min(failures.Count - 1, Delays.Length - 1)]);
        }
    }
}
