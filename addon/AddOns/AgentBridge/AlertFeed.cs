using System;
using System.Collections.Generic;
using System.Linq;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    /// <summary>
    /// Tick feed for price alerts (DESIGN §8, PROBES §P11 feed B): one NinjaTrader market-data subscription per instrument
    /// that has an active <c>tick</c> alert, no chart needed. Every Last trade goes to <see cref="AlertsHandler"/>. Read
    /// only: it never touches an order. NinjaTrader raises Update on one background thread (verified in P11); the handler
    /// only passes the price on and never blocks it.
    /// </summary>
    internal sealed class AlertFeed : IDisposable
    {
        private sealed class Sub
        {
            public global::NinjaTrader.Data.MarketData Md;
            public EventHandler<global::NinjaTrader.Data.MarketDataEventArgs> Handler;
            public double? Last;
        }

        private readonly object gate = new object();
        private readonly Dictionary<string, Sub> subs = new Dictionary<string, Sub>(StringComparer.Ordinal);
        private readonly Action<string, double> onTrade;
        private volatile bool disposed;

        public AlertFeed(Action<string, double> onTrade) { this.onTrade = onTrade; }

        public bool Has(string instrument) { lock (gate) return subs.ContainsKey(instrument); }

        /// <summary>The last trade this feed saw for the instrument, or null.</summary>
        public double? LastPrice(string instrument)
        {
            lock (gate)
            {
                Sub s;
                return subs.TryGetValue(instrument, out s) ? s.Last : null;
            }
        }

        /// <summary>Subscribes to the instrument if not yet subscribed (MarketData is not IDisposable: P11).</summary>
        public void Ensure(global::NinjaTrader.Cbi.Instrument instrument)
        {
            if (instrument == null) return;
            var name = instrument.FullName;
            lock (gate)
            {
                if (disposed || subs.ContainsKey(name)) return;
                var sub = new Sub();
                sub.Handler = (o, e) => OnUpdate(name, sub, e);
                sub.Md = new global::NinjaTrader.Data.MarketData(instrument);
                sub.Md.Update += sub.Handler;
                subs[name] = sub;
            }
            BridgeLog.Info("alert feed on " + name);
        }

        /// <summary>Keeps exactly the instruments in <paramref name="needed"/> subscribed.</summary>
        public void Reconcile(IEnumerable<string> needed)
        {
            var want = new HashSet<string>(needed, StringComparer.Ordinal);
            List<string> drop;
            lock (gate) drop = subs.Keys.Where(k => !want.Contains(k)).ToList();
            foreach (var name in drop) Drop(name);
            foreach (var name in want)
            {
                if (Has(name)) continue;
                global::NinjaTrader.Cbi.Instrument inst = null;
                try { inst = global::NinjaTrader.Cbi.Instrument.GetInstrument(name, false); } catch (Exception) { }
                if (inst != null) Ensure(inst);
            }
        }

        private void Drop(string name)
        {
            Sub s;
            lock (gate)
            {
                if (!subs.TryGetValue(name, out s)) return;
                subs.Remove(name);
            }
            try { s.Md.Update -= s.Handler; } catch (Exception ex) { BridgeLog.Error("alert feed off " + name + ": " + ex.GetType().Name); }
            BridgeLog.Info("alert feed off " + name);
        }

        private void OnUpdate(string name, Sub sub, global::NinjaTrader.Data.MarketDataEventArgs e)
        {
            if (disposed || e == null) return;
            try
            {
                if (e.MarketDataType != global::NinjaTrader.Data.MarketDataType.Last) return;
                sub.Last = e.Price;
                onTrade(name, e.Price);
            }
            catch (Exception ex)
            {
                BridgeLog.Error("alert feed " + name + ": " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        public void Dispose()
        {
            disposed = true;
            List<string> all;
            lock (gate) all = subs.Keys.ToList();
            foreach (var name in all) Drop(name);
        }
    }
}
