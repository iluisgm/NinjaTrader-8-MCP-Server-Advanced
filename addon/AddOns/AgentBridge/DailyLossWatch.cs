using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using AgentBridge.Core.Config;
using AgentBridge.Core.Json;
using AgentBridge.Core.Plans;
using AgentBridge.Core.Risk;
using AgentBridge.Core.Wire;
using Cbi = global::NinjaTrader.Cbi;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    /// <summary>
    /// The daily loss limit per account (T-120, DESIGN §9.2, D-041, D-068). Once a second, for each account with a limit and the
    /// trader's guard switched on for it (Settings tab in the window), reads the session's realized and unrealized P&amp;L
    /// (<c>Account.Get</c>, PROBES §P13; *inferred* to be the session values, T-122 part 2b) into the core
    /// <see cref="DailyLossGuard"/>. The loss counts both together (owner answer A-19). When it reaches the limit: the account is
    /// blocked until the next session, its armed and held plans are disarmed DAILY_LOSS_LIMIT, one alert, and **on every account kind**
    /// (D-063: there is no live gate) every working order is cancelled and every position closed
    /// (<see cref="OrderGateway.CloseAccount"/>); a position that appears later is closed too. With the guard off for an account (or no
    /// limit) the watcher does nothing for it, and turning it off lifts a block at once. Unknown P&amp;L blocks entries and closes nothing.
    /// A8 (Arm) and T16 (trigger) ask <see cref="CanRisk"/>; the trade gate asks <see cref="IsBlocked"/>. The limits and the toggle are
    /// never writable through the API.
    /// </summary>
    internal sealed class DailyLossWatch : IDisposable
    {
        private const int TickMs = 1000;
        private const int ReCloseMs = 5000;

        private static volatile DailyLossWatch current;

        private readonly BridgeHost host;
        private readonly DailyLossGuard guard;
        private readonly string path;
        private readonly Timer timer;
        private readonly Dictionary<string, DateTime> lastClose = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        private volatile bool stopped;

        public DailyLossWatch(BridgeHost host)
        {
            this.host = host;
            guard = new DailyLossGuard(a => host.Risk != null ? host.Risk.LimitFor(a) : null, host.Config, null, a => host.Risk != null && host.Risk.GuardOn(a));   // D-068
            path = Path.Combine(host.Dir, DailyLossGuard.FileName);
            try { if (File.Exists(path)) guard.LoadJson(File.ReadAllText(path)); }
            catch (Exception ex) { BridgeLog.Error(DailyLossGuard.FileName + " not read: " + ex.GetType().Name + ": " + ex.Message); }
            current = this;
            timer = new Timer(_ => Tick(), null, TickMs, TickMs);
        }

        public void Dispose()
        {
            stopped = true;
            if (current == this) current = null;
            try { timer.Dispose(); } catch (Exception) { }
        }

        /// <summary>A8 / T16: may a plan risking <paramref name="riskUsd"/> go on this account? No watcher (failed to start) → yes.</summary>
        public static bool CanRisk(string account, double riskUsd, out string reason)
        {
            reason = null;
            var w = current;
            if (w == null || account == null) return true;
            return w.guard.CanRisk(account, (decimal)Math.Max(0, riskUsd), out reason);
        }

        public static bool IsBlocked(string account)
        {
            var w = current;
            return w != null && account != null && w.guard.IsBlocked(account);
        }

        /// <summary>The window's Risk rows: loss, room, blocked.</summary>
        public static DailyLossStatus StatusFor(string account)
        {
            var w = current;
            return w != null && account != null ? w.guard.Status(account) : null;
        }

        /// <summary>"dailyLoss" in /v1/status: one entry per account that has a limit; null when none has.</summary>
        public static JsonValue StatusJson()
        {
            var w = current;
            if (w == null || w.host.Risk == null) return null;
            var limits = w.host.Risk.All;
            if (limits.Count == 0) return null;
            var arr = JsonValue.NewArray();
            foreach (var name in limits.Keys.OrderBy(k => k, StringComparer.Ordinal))   // every account that has a limit, guard on or off (D-068)
                arr.Add(w.guard.Status(name).EntryJson(name, BridgeHost.DisplayTimeZone));
            return arr;
        }

        private void Tick()
        {
            if (stopped) return;
            try
            {
                var risk = host.Risk;
                if (risk == null) return;
                foreach (var kv in risk.All)
                {
                    var acct = PlanContextAdapter.FindAccount(kv.Key);
                    double? realized = null, unrealized = null;
                    if (risk.GuardOn(kv.Key) && acct != null && acct.ConnectionStatus == Cbi.ConnectionStatus.Connected)   // D-068: a guard that is off reads nothing
                    {
                        try
                        {
                            realized = acct.Get(Cbi.AccountItem.RealizedProfitLoss, Cbi.Currency.UsDollar);
                            unrealized = acct.Get(Cbi.AccountItem.UnrealizedProfitLoss, Cbi.Currency.UsDollar);
                        }
                        catch (Exception ex) { BridgeLog.Info("daily loss read " + ex.GetType().Name); realized = unrealized = null; }
                    }
                    var decision = guard.Update(kv.Key, realized, unrealized);
                    switch (decision)
                    {
                        case DailyLossDecision.Lifted:
                            Save();   // the block file no longer holds this account
                            Activity(kv.Key + ": you turned the daily-loss guard off, so its block is lifted.");
                            break;
                        case DailyLossDecision.BlockNow: Block(kv.Key, acct); break;
                        case DailyLossDecision.Blocked: KeepClosed(kv.Key, acct); break;
                        case DailyLossDecision.UnknownNow:
                            Alert(kv.Key, "the session P&L of " + kv.Key + " cannot be read, so its daily loss limit cannot be checked. New plan entries are refused; nothing is closed.");
                            break;
                    }
                }
            }
            catch (Exception ex)
            {
                BridgeLog.Error("daily loss tick: " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        private void Block(string account, Cbi.Account acct)
        {
            Save();
            var plans = host.Plans;
            int disarmed = plans != null ? plans.EngineDisarmAccount(account) : 0;
            Alert(account, account + " reached its daily loss limit. It is blocked until the next session (18:00 New York)"
                + (disarmed > 0 ? "; " + disarmed + " plan(s) disarmed" : "")
                + ". Every working order on it is being cancelled and every position closed at market.");
            Close(account, acct);
        }

        /// <summary>DESIGN §9.2 step 5: a position that appears on a blocked account is closed too (at most every 5 s).</summary>
        private void KeepClosed(string account, Cbi.Account acct)
        {
            if (acct == null || !OrderGateway.HasExposure(acct)) return;
            DateTime last;
            if (lastClose.TryGetValue(account, out last) && (DateTime.UtcNow - last).TotalMilliseconds < ReCloseMs) return;
            ActivityLog.Add("WARN", account + " is blocked by its daily loss limit: the new position or order on it is being closed.");
            Close(account, acct);
        }

        private static void Activity(string text)
        {
            ActivityLog.Add("BRIDGE", "Daily loss limit: " + text);
            BridgeLog.Info("daily loss: " + text);
        }

        private void Close(string account, Cbi.Account acct)
        {
            lastClose[account] = DateTime.UtcNow;
            if (acct == null) { Alert(account, account + " could NOT be closed: the account is not there. Close it yourself now."); return; }
            try { OrderGateway.CloseAccount(acct); }
            catch (Exception ex)
            {
                var text = "Daily loss limit: " + account + " could NOT be closed (" + ex.GetType().Name + ": " + ex.Message + "). Close it yourself now.";
                BridgeLog.Error(text);
                ActivityLog.Add("ERROR", text);
            }
        }

        private void Save()
        {
            try { AtomicFile.WriteAllText(path, guard.ToJson()); }
            catch (Exception ex) { BridgeLog.Error(DailyLossGuard.FileName + " not saved: " + ex.GetType().Name + ": " + ex.Message); }
        }

        private static readonly System.Windows.Media.Brush AlertBack = Frozen(System.Windows.Media.Color.FromRgb(0x3a, 0x2a, 0x10));
        private static readonly System.Windows.Media.Brush AlertFore = Frozen(System.Windows.Media.Colors.White);

        private static System.Windows.Media.Brush Frozen(System.Windows.Media.Color c)
        {
            var b = new System.Windows.Media.SolidColorBrush(c);
            b.Freeze();   // DESIGN §6
            return b;
        }

        /// <summary>One line in Activity and NinjaTrader's Alerts log (D-006), no sound.</summary>
        private static void Alert(string account, string text)
        {
            ActivityLog.Add("ERROR", "Daily loss limit: " + text);
            BridgeLog.Error("daily loss: " + text);
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    var id = "AB_DAILYLOSS_" + DateTime.UtcNow.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    global::NinjaTrader.NinjaScript.Alert.AlertCallback(null, "Agent Bridge", id, DateTime.Now, Priority.High, "Agent Bridge: " + text, "", AlertBack, AlertFore, 0);
                }
                catch (Exception ex) { BridgeLog.Error("daily loss alert: " + ex.GetType().Name + ": " + ex.Message); }
            });
        }
    }
}
