using System;
using AgentBridge.Core.Plans;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    /// <summary>
    /// The clocks the plans use (D-057).
    /// <see cref="Now"/> is the real clock, for everything bridge-wide: the store's history, pruning, audit times, alerts.
    /// <see cref="For(string,string,out string)"/> is the plan clock of ONE account and instrument: arming, expiry, the
    /// live-bar gate, T5, T14, check_plan. Only a Playback account (Account.Provider == Playback) leaves the real clock; Sim
    /// with live data and every live account always get the real clock, whatever the Playback state is, and Playback state
    /// is not even read for them. A replay candidate (the Playback connection's clock, Globals.Now) is accepted only when it
    /// is within 60 s of the instrument's last tick; otherwise the tick time itself is the clock (ClockChoice). C# unchecked
    /// until it is installed: which candidate NinjaTrader really keeps as replay time is recorded from the log line below.
    /// </summary>
    internal static class PlanClock
    {
        private static readonly object Gate = new object();
        private static string lastSource;
        private static DateTime lastLogged = DateTime.MinValue;

        /// <summary>The real clock.</summary>
        public static DateTimeOffset Now() { return DateTimeOffset.UtcNow; }

        public static DateTimeOffset For(string account, string instrument)
        {
            string source;
            return For(account, instrument, out source);
        }

        public static DateTimeOffset For(string account, string instrument, out string source)
        {
            var wall = DateTimeOffset.UtcNow;
            source = ClockChoice.Wall;
            try
            {
                var acct = PlanContextAdapter.FindAccount(account);
                if (acct == null || acct.Provider != global::NinjaTrader.Cbi.Provider.Playback) return wall;

                DateTimeOffset? connection = null, globals = null, tick = null;
                string connectionText = "none", globalsText = "none", tickText = "none";
                try
                {
                    var pc = global::NinjaTrader.Cbi.Connection.PlaybackConnection;
                    if (pc != null && pc.Status == global::NinjaTrader.Cbi.ConnectionStatus.Connected)
                    {
                        connection = ToOffset(pc.Now);
                        connectionText = Text(connection);
                    }
                    else connectionText = pc == null ? "no connection" : pc.Status.ToString();
                }
                catch (Exception ex) { connectionText = "error " + ex.GetType().Name; }
                try { globals = ToOffset(global::NinjaTrader.Core.Globals.Now); globalsText = Text(globals); }
                catch (Exception ex) { globalsText = "error " + ex.GetType().Name; }
                try
                {
                    var inst = PlanContextAdapter.FindInstrument(instrument);
                    var md = inst != null ? inst.MarketData : null;
                    var last = md != null ? md.Last : null;
                    if (last != null && last.Time != default(DateTime))
                    {
                        tick = PlanContextAdapter.ToOffset(last.Time);   // as the snapshot reads it: display time zone
                        tickText = Text(tick);
                    }
                }
                catch (Exception ex) { tickText = "error " + ex.GetType().Name; }

                var c = ClockChoice.Choose(true, wall, connection, globals, tick);
                source = c.Source;
                Log(c.Source, wall, connectionText, globalsText, tickText);
                return c.Now;
            }
            catch (Exception ex)
            {
                BridgeLog.Error("plan clock: " + ex.GetType().Name + ": " + ex.Message);
                source = ClockChoice.Wall;
                return wall;   // fails to the real clock: plans then skip bars visibly (T0), they never enter on a guess
            }
        }

        /// <summary>A DateTime of NinjaTrader's clocks → an instant: Utc and Local by their kind, otherwise the display time zone (as bars and ticks).</summary>
        private static DateTimeOffset? ToOffset(DateTime t)
        {
            if (t == default(DateTime)) return null;
            if (t.Kind == DateTimeKind.Utc) return new DateTimeOffset(t, TimeSpan.Zero);
            if (t.Kind == DateTimeKind.Local) return new DateTimeOffset(t.ToUniversalTime(), TimeSpan.Zero);
            return PlanContextAdapter.ToOffset(t);
        }

        private static string Text(DateTimeOffset? t) { return t.HasValue ? t.Value.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss") + "Z" : "none"; }

        /// <summary>One line when the source changes and then once a minute while Playback is in use. No connection names or logins (D-007).</summary>
        private static void Log(string source, DateTimeOffset wall, string connection, string globals, string tick)
        {
            lock (Gate)
            {
                if (source == lastSource && (DateTime.UtcNow - lastLogged).TotalSeconds < 60) return;
                lastSource = source;
                lastLogged = DateTime.UtcNow;
            }
            BridgeLog.Info("plan clock: " + source + "; wall=" + Text(wall) + ", playbackConnection=" + connection + ", globals=" + globals + ", lastTick=" + tick);
        }
    }
}
