using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    /// <summary>
    /// Remembers when the bridge last saw an execution, per account and per account + instrument FullName, so reads can
    /// say "settling" (API.md §5.3; DESIGN §6: positions lag fills by ~250–450 ms and P&amp;L double-counts right after a
    /// fill). Listens to Account.ExecutionUpdate on every account, re-checking the account list every 2 s so accounts that
    /// appear after a connection are covered. Read only: it never touches an order.
    /// </summary>
    internal sealed class ExecutionTracker : IDisposable
    {
        public const int SettlingMs = 1000;
        private const int RescanMs = 2000;

        private readonly object gate = new object();
        private readonly HashSet<global::NinjaTrader.Cbi.Account> subscribed = new HashSet<global::NinjaTrader.Cbi.Account>();
        private readonly ConcurrentDictionary<string, DateTime> lastByAccount = new ConcurrentDictionary<string, DateTime>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, DateTime> lastByPosition = new ConcurrentDictionary<string, DateTime>(StringComparer.Ordinal);
        private readonly Timer timer;
        private bool disposed;

        public ExecutionTracker()
        {
            EnsureSubscribed();
            timer = new Timer(_ => EnsureSubscribed(), null, RescanMs, RescanMs);
        }

        /// <summary>Subscribes to accounts not yet followed. Safe to call from any thread.</summary>
        public void EnsureSubscribed()
        {
            try
            {
                List<global::NinjaTrader.Cbi.Account> accounts;
                var all = global::NinjaTrader.Cbi.Account.All;
                lock (all) accounts = all.ToList();   // locking the collection is inferred
                lock (gate)
                {
                    if (disposed) return;
                    foreach (var a in accounts)
                    {
                        if (a == null || subscribed.Contains(a)) continue;
                        a.ExecutionUpdate += OnExecution;
                        subscribed.Add(a);
                    }
                }
            }
            catch (Exception ex)
            {
                BridgeLog.Error("execution tracker scan: " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        /// <summary>Only appends a time stamp; never blocks NinjaTrader's thread.</summary>
        private void OnExecution(object sender, global::NinjaTrader.Cbi.ExecutionEventArgs e)
        {
            try
            {
                var ex = e.Execution;
                var now = DateTime.UtcNow;   // real time: the settling flags below compare with it (D-057)
                var account = ex != null && ex.Account != null ? ex.Account.Name : (sender as global::NinjaTrader.Cbi.Account)?.Name;
                if (account == null) return;
                lastByAccount[account] = now;
                if (ex != null && ex.Instrument != null) lastByPosition[Key(account, ex.Instrument.FullName)] = now;
            }
            catch (Exception) { }
        }

        public bool AccountSettling(string account) { return Recent(lastByAccount, account); }

        public bool PositionSettling(string account, string instrumentFullName) { return Recent(lastByPosition, Key(account, instrumentFullName)); }

        /// <summary>When the bridge saw the last execution for this position (UTC), or null if none since the bridge started.</summary>
        public DateTime? LastFill(string account, string instrumentFullName)
        {
            DateTime t;
            return lastByPosition.TryGetValue(Key(account, instrumentFullName), out t) ? t : (DateTime?)null;
        }

        private static bool Recent(ConcurrentDictionary<string, DateTime> map, string key)
        {
            DateTime t;
            return map.TryGetValue(key, out t) && (DateTime.UtcNow - t).TotalMilliseconds < SettlingMs;
        }

        private static string Key(string account, string instrument) { return account + "|" + instrument; }

        /// <summary>Detaches from every account, so an unloaded assembly (after F5) leaves no handler behind.</summary>
        public void Dispose()
        {
            timer.Dispose();
            lock (gate)
            {
                disposed = true;
                foreach (var a in subscribed)
                {
                    try { a.ExecutionUpdate -= OnExecution; } catch (Exception) { }
                }
                subscribed.Clear();
            }
        }
    }
}
