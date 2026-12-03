// T-122 part 2 probe (temporary, NOT committed, deleted after the run). Read-only: reads account values and events of
// ONE simulation account. Never places, closes or edits an order and never calls a setter. Trigger: "probe-t122.go" in the bridge
// folder containing the account name (a Sim account). Result: "probe-t122.txt" there (local only; not committed).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using NinjaTrader.Cbi;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    public class AgentBridgePnlProbe : AddOnBase
    {
        private static Timer timer;
        private static readonly object Gate = new object();
        private static bool running;

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults) Name = "AgentBridgePnlProbe";
            else if (State == State.Active) timer = new Timer(_ => Check(), null, 2000, 2000);
            else if (State == State.Terminated && timer != null) { timer.Dispose(); timer = null; }
        }

        private static void Check()
        {
            var host = AgentBridgeAddOn.CurrentHost;
            if (host == null || host.Dir == null) return;
            var go = Path.Combine(host.Dir, "probe-t122.go");
            if (!File.Exists(go)) return;
            lock (Gate) { if (running) return; running = true; }
            var sb = new StringBuilder();
            try
            {
                string name = File.ReadAllText(go).Trim();
                File.Delete(go);
                Run(name, sb);
            }
            catch (Exception ex) { sb.AppendLine("FATAL " + ex.GetType().Name + ": " + ex.Message); }
            try { File.WriteAllText(Path.Combine(host.Dir, "probe-t122.txt"), sb.ToString()); } catch (Exception) { }
            lock (Gate) running = false;
        }

        private static string F(double d) { return d.ToString("0.##", CultureInfo.InvariantCulture); }

        private static void Run(string name, StringBuilder o)
        {
            Account acct = null;
            lock (Account.All) acct = Account.All.FirstOrDefault(a => a != null && a.Name == name);
            if (acct == null) { o.AppendLine("no account " + name); return; }
            string kind = AccountsHandler.Kind(acct);
            o.AppendLine("T-122 part 2 " + DateTime.Now.ToString("s", CultureInfo.InvariantCulture) + " account kind=" + kind);
            if (kind != "sim") { o.AppendLine("refused: not a simulation account"); return; }

            var items = new[] { AccountItem.RealizedProfitLoss, AccountItem.UnrealizedProfitLoss, AccountItem.GrossRealizedProfitLoss,
                AccountItem.NetLiquidation, AccountItem.CashValue, AccountItem.Commission, AccountItem.DailyLossLimit, AccountItem.WeeklyProfitLoss };
            o.AppendLine("== 1 Get(item, USD) now (values stay local)");
            foreach (var it in items)
            {
                try { o.AppendLine(it + " = " + F(acct.Get(it, Currency.UsDollar))); }
                catch (Exception ex) { o.AppendLine(it + " threw " + ex.GetType().Name); }
            }
            o.AppendLine("== 2 auto-liquidation settings (read only)");
            try { o.AppendLine("Account.IsAutoLiquidationEnabled (static, global)=" + Account.IsAutoLiquidationEnabled + " DailyLossLimit=" + F(acct.DailyLossLimit) + " LiquidationState=" + acct.LiquidationState); }
            catch (Exception ex) { o.AppendLine("settings threw " + ex.GetType().Name); }
            o.AppendLine("positions on the account: " + acct.Positions.Count);

            o.AppendLine("== 3 AccountItemUpdate events for 60 s (count per item, thread)");
            var counts = new Dictionary<string, int>();
            var threads = new HashSet<int>();
            EventHandler<AccountItemEventArgs> h = (s, e) =>
            {
                lock (counts)
                {
                    string k = e.AccountItem.ToString();
                    int n;
                    counts.TryGetValue(k, out n);
                    counts[k] = n + 1;
                    threads.Add(Thread.CurrentThread.ManagedThreadId);
                }
            };
            acct.AccountItemUpdate += h;
            try { Thread.Sleep(60000); }
            finally { acct.AccountItemUpdate -= h; }
            lock (counts)
            {
                o.AppendLine(counts.Count == 0 ? "no events in 60 s" : string.Join(", ", counts.OrderBy(k => k.Key).Select(k => k.Key + "=" + k.Value)));
                o.AppendLine("threads: " + threads.Count);
            }
            o.AppendLine("== 4 Get again after 60 s");
            foreach (var it in new[] { AccountItem.RealizedProfitLoss, AccountItem.UnrealizedProfitLoss })
                o.AppendLine(it + " = " + F(acct.Get(it, Currency.UsDollar)));
            o.AppendLine("done");
        }
    }
}
