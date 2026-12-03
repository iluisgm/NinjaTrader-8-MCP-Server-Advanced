using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using AgentBridge.Core.Avatar;
using AgentBridge.Core.Config;
using AgentBridge.Core.Control;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using AgentBridge.Core.Trade;
using AgentBridge.Core.Wire;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    /// <summary>
    /// Owns the loopback server, the access key and the session file (API.md §1–2, §8). Routes without a handler below
    /// answer 501 UNSUPPORTED until their task lands.
    /// </summary>
    internal sealed class BridgeHost
    {
        private const int BindAttempts = 10;
        private const int BindRetryMs = 500;

        private readonly object gate = new object();
        private bool stopped;
        private LoopbackHttpServer server;
        private Router router;
        private string dir;
        private string token;
        private ExecutionTracker tracker;
        private EventSources events;
        private DrawingsHandler drawings;
        private AlertsHandler alerts;
        private SettingsHandler settingsQueue;
        private PlansHandler plans;
        private PlanEngine engine;
        private DailyLossWatch dailyLoss;
        private TradeHandler trade;
        private RequestLedger ledger;

        public BridgeConfig Config { get; private set; }

        /// <summary>The Controls tab's Agent and Plans switches (D-039); null until started.</summary>
        public Switches Switches { get; private set; }

        /// <summary>Settings → Daily loss (D-041, D-068): the limit and the guard toggle per account; null until started.</summary>
        public RiskSettings Risk { get; private set; }

        /// <summary>The Settings tab (D-060/D-061/D-066): Ultra, default stop, size and account, protected drawing types, the contract ceiling.</summary>
        public global::AgentBridge.Core.Control.TradeSettings Trade { get; private set; }

        /// <summary>The request ledger (D-064, actions.json); null until started.</summary>
        public RequestLedger Ledger { get { lock (gate) return ledger; } }
        public string StartedAt { get; private set; }

        /// <summary>Plans (T-076); null until started and after stop.</summary>
        public PlansHandler Plans { get { lock (gate) return plans; } }

        /// <summary>Price alerts (T-093); null until started and after stop.</summary>
        public AlertsHandler Alerts { get { lock (gate) return alerts; } }
        /// <summary>Platform settings proposals (T-059); null until started or when it failed to start.</summary>
        public SettingsHandler SettingsQueue { get { lock (gate) return settingsQueue; } }

        /// <summary>The bridge folder (session file, logs); null until started.</summary>
        public string Dir { get { return dir; } }

        public bool IsListening { get { lock (gate) return server != null; } }

        public int Port { get { lock (gate) return server != null ? server.BoundPort : 0; } }

        /// <summary>NinjaTrader's display time zone (Tools > Options > General), read on every call.</summary>
        public static TimeZoneInfo DisplayTimeZone
        {
            get
            {
                var tz = global::NinjaTrader.Core.Globals.GeneralOptions.TimeZoneInfo;
                return tz ?? TimeZoneInfo.Local;
            }
        }

        public static string Now() { return WireTime.Format(DateTime.UtcNow, DisplayTimeZone); }

        public void Start()
        {
            try
            {
                dir = DataDir.Resolve();
                BridgeLog.PruneOld();   // D-042, T-123
                string warning;
                Config = BridgeConfig.Load(dir, out warning);
                if (warning != null) BridgeLog.Error(warning);
                Switches = Switches.Load(dir, out warning);
                if (warning != null) { BridgeLog.Error(warning); ActivityLog.Add("WARN", warning); }
                Switches.LogError = BridgeLog.Error;
                Switches.OnPlansOff = by => { var p = Plans; return p != null ? p.DisarmAll(by) : 0; };   // D-039, wired in T-076
                Trade = global::AgentBridge.Core.Control.TradeSettings.Load(dir, out warning);
                if (warning != null) { BridgeLog.Error(warning); ActivityLog.Add("WARN", warning); }
                Trade.LogError = BridgeLog.Error;
                Trade.BindCeiling(Config);   // D-066: the Settings tab owns the ceiling; bridge.config.json only seeds it, once
                Risk = RiskSettings.Load(dir, out warning);
                if (warning != null) { BridgeLog.Error(warning); ActivityLog.Add("WARN", warning); }
                if (Config.LegacyAllowLiveKey)
                {
                    BridgeLog.Info("allowLive in bridge.config.json is no longer used: there is no live gate (D-063).");
                    ActivityLog.Add("BRIDGE", "allowLive in bridge.config.json is no longer used: there is no live gate.");
                }
                if (Config.Faults.Any)
                {
                    var f = Config.Faults;
                    var on = new List<string>();
                    if (f.RejectEntry) on.Add("rejectEntry");
                    if (f.RejectStop) on.Add("rejectStop");
                    if (f.DelayStopAckMs > 0) on.Add("delayStopAckMs=" + f.DelayStopAckMs);
                    if (f.RejectChange) on.Add("rejectChange");
                    if (f.RejectExit) on.Add("rejectExit");
                    var line = "FAULT INJECTION IS ON (bridge.config.json: " + string.Join(", ", on) + "): orders on every account will be treated as rejected or delayed. Remove it when the drill is over.";
                    BridgeLog.Error(line);
                    ActivityLog.Add("WARN", line);
                }
                var ledgerLoaded = RequestLedger.Load(dir, out warning);
                if (warning != null) { BridgeLog.Error(warning); ActivityLog.Add("WARN", warning); }
                ledgerLoaded.LogError = BridgeLog.Error;
                int unknown = ledgerLoaded.MarkRestart();   // D-064: what was in flight before the restart is unknown BRIDGE_RESTARTED, never replayed
                if (unknown > 0) ActivityLog.Add("WARN", unknown + " order action(s) were in flight when the bridge stopped: they are marked unknown. Check your positions and orders.");
                token = TokenAuth.NewToken();
                StartedAt = Now();

                var status = new StatusHandler(this);
                var bars = new BarsHandler();
                var chartState = new ChartStateHandler();
                lock (gate)
                {
                    if (stopped) return;
                    tracker = new ExecutionTracker();
                    events = new EventSources(Config.EventBuffer);
                    ledger = ledgerLoaded;
                }
                var accounts = new AccountsHandler(tracker);
                // A failure in plans or alerts (a bad file, an adapter) must not stop the rest of the bridge: their routes then
                // answer 501 with the reason, everything else starts.
                PlansHandler plansHandler = null;
                try { plansHandler = new PlansHandler(dir, Config, tracker, () => Switches.PlansOn); }
                catch (Exception ex) { Unavailable("plans", ex); }
                PlanEngine planEngine = null;
                if (plansHandler != null)
                {
                    try { planEngine = new PlanEngine(plansHandler); }
                    catch (Exception ex) { Unavailable("plan engine", ex); }
                }
                lock (gate)
                {
                    if (stopped)
                    {
                        if (planEngine != null) planEngine.Dispose();
                        if (plansHandler != null) plansHandler.Stop();
                        return;
                    }
                    plans = plansHandler;
                    engine = planEngine;
                }
                DailyLossWatch lossWatch = null;   // T-120: after plans, so a block can disarm them
                try { lossWatch = new DailyLossWatch(this); }
                catch (Exception ex) { Unavailable("daily loss limit", ex); }
                lock (gate)
                {
                    if (stopped) { if (lossWatch != null) lossWatch.Dispose(); return; }
                    dailyLoss = lossWatch;
                }
                drawings = new DrawingsHandler(dir);
                AlertsHandler alertsHandler = null;
                try { alertsHandler = new AlertsHandler(dir, Config); }
                catch (Exception ex) { Unavailable("alerts", ex); }
                lock (gate)
                {
                    if (stopped) { if (alertsHandler != null) alertsHandler.Dispose(); return; }
                    alerts = alertsHandler;
                }
                // D-070 item 5: set_drawing_display names the plans and alerts that use what it changed.
                var plansForUsage = plansHandler;
                var alertsForUsage = alertsHandler;
                drawings.OpenPlans = plansForUsage != null ? (Func<IList<global::AgentBridge.Core.Plans.Plan>>)plansForUsage.OpenPlans : null;
                drawings.ActiveAlerts = alertsForUsage != null ? (Func<IList<global::AgentBridge.Core.Alerts.Alert>>)alertsForUsage.ActiveAlerts : null;
                SettingsHandler settingsHandler = null;
                try { settingsHandler = new SettingsHandler(dir); }
                catch (Exception ex) { Unavailable("settings", ex); }
                lock (gate) settingsQueue = settingsHandler;
                Func<HttpRequest, JsonValue> noSettings = r => { throw Down("Settings"); };
                Func<HttpRequest, JsonValue> noPlans = r => { throw Down("Plans"); };
                Func<HttpRequest, JsonValue> noAlerts = r => { throw Down("Alerts"); };
                var tradeHandler = new TradeHandler(this, plansHandler, ledgerLoaded);   // without plans: arm, reject and enter answer 501, the direct tools work
                lock (gate) trade = tradeHandler;
                var control = new ControlHandler();
                var handlers = new Dictionary<string, Func<HttpRequest, JsonValue>>
                {
                    { "GET /v1/status", status.Handle },
                    { "GET /v1/charts", new ChartsHandler().Handle },
                    { "GET /v1/charts/{chartId}/bars", bars.ChartBars },
                    { "GET /v1/bars", bars.RequestBars },
                    { "GET /v1/charts/{chartId}", chartState.State },
                    { "GET /v1/charts/{chartId}/indicators/values", chartState.Values },
                    { "GET /v1/charts/{chartId}/screenshot", new ScreenshotHandler().Handle },
                    { "GET /v1/instruments/{fullName}", new InstrumentHandler().Handle },
                    { "GET /v1/accounts", accounts.Accounts },
                    { "GET /v1/positions", accounts.Positions },
                    { "GET /v1/orders", accounts.Orders },
                    { "GET /v1/risk", accounts.Risk },
                    { "GET /v1/events", new EventsHandler(events).Handle },
                    { "GET /v1/charts/{chartId}/drawings", drawings.List },
                    { "POST /v1/drawings", drawings.Create },
                    { "PATCH /v1/drawings/{tag}", drawings.Patch },
                    { "POST /v1/drawings/delete", drawings.Delete },
                    { "POST /v1/drawings/display", drawings.SetDisplay },   // D-070
                    { "POST /v1/charts/{chartId}/indicators/{indicatorId}/parameters", control.Parameter },
                    { "POST /v1/charts/{chartId}/indicators/{indicatorId}/visibility", control.Visibility },
                    { "POST /v1/charts/{chartId}/period", control.Period },
                    { "POST /v1/charts/{chartId}/template", control.Template },
                    { "GET /v1/templates/chart", new TemplatesHandler().Chart },
                    { "GET /v1/settings", settingsHandler != null ? settingsHandler.Settings : noSettings },   // T-059
                    { "GET /v1/settings/proposals", settingsHandler != null ? settingsHandler.Proposals : noSettings },
                    { "POST /v1/settings/proposals", settingsHandler != null ? settingsHandler.Propose : noSettings },
                    { "GET /v1/adapters", plansHandler != null ? plansHandler.Adapters : noPlans },
                    { "GET /v1/plans", plansHandler != null ? plansHandler.List : noPlans },
                    { "GET /v1/plans/{planId}", plansHandler != null ? plansHandler.Get : noPlans },
                    { "POST /v1/plans", plansHandler != null ? plansHandler.Create : noPlans },
                    { "PUT /v1/plans/{planId}", plansHandler != null ? plansHandler.Replace : noPlans },
                    { "DELETE /v1/plans/{planId}", plansHandler != null ? plansHandler.Delete : noPlans },
                    { "POST /v1/plans/{planId}/disarm", plansHandler != null ? plansHandler.Disarm : noPlans },
                    { "POST /v1/plans/check", plansHandler != null ? plansHandler.Check : noPlans },
                    { "GET /v1/alerts", alertsHandler != null ? alertsHandler.List : noAlerts },
                    { "POST /v1/alerts", alertsHandler != null ? alertsHandler.Create : noAlerts },
                    { "POST /v1/alerts/conditions", alertsHandler != null ? alertsHandler.CreateCondition : noAlerts },   // D-047
                    { "DELETE /v1/alerts/{alertId}", alertsHandler != null ? alertsHandler.Remove : noAlerts },
                    { "POST /v1/agent/pause", AgentPause },
                    { "POST /v1/plans/disarm-all", AgentDisarmAll },
                    { "POST /v1/ultra/off", AgentUltraOff },
                    // D-062 to D-069 (API.md §5.11): on the trader's explicit words only; every account; the same gate for every operation.
                    { "POST /v1/plans/{planId}/arm", tradeHandler.Arm },
                    { "POST /v1/plans/{planId}/reject", tradeHandler.Reject },
                    { "POST /v1/trade/enter", tradeHandler.Enter },
                    { "POST /v1/trade/scale-in", tradeHandler.ScaleIn },
                    { "POST /v1/trade/scale-out", tradeHandler.ScaleOut },
                    { "POST /v1/trade/close", tradeHandler.Close },
                    { "POST /v1/trade/flatten", tradeHandler.AccountCloseOut },
                    { "POST /v1/trade/cancel-order", tradeHandler.CancelOrder },
                    { "POST /v1/trade/move-stop", tradeHandler.MoveStop },
                    { "GET /v1/trade/results/{requestId}", tradeHandler.Results },
                    { "POST /v1/notices", new NoticeHandler().Post },   // WP-B5: a silent note in Kaze's bubble and in Activity; display only
                };
                router = Routes.Build(handlers, Now, BridgeLog.Error, () => Switches.AgentOn);

                for (int attempt = 1; ; attempt++)
                {
                    lock (gate)
                    {
                        if (stopped) return;
                        var s = new LoopbackHttpServer(Config.Port, token, Handle, BridgeLog.Error);
                        try
                        {
                            s.Start();
                            server = s;
                            SessionFile.Write(dir, s.BoundPort, token, Process.GetCurrentProcess().Id, StartedAt);
                            BridgeLog.Info("listening on 127.0.0.1:" + s.BoundPort + " (attempt " + attempt + ")");
                            ChartReloader.ScheduleAfterStart();   // D-032
                            return;
                        }
                        catch (InvalidOperationException ex)
                        {
                            if (attempt >= BindAttempts)
                            {
                                BridgeLog.Error("bridge not started: " + ex.Message);
                                BridgeLog.Print("Agent Bridge: " + ex.Message);
                                DisposeTracker();
                                return;
                            }
                        }
                    }
                    Thread.Sleep(BindRetryMs);
                }
            }
            catch (Exception ex)
            {
                BridgeLog.Error("bridge start failed: " + ex);
                BridgeLog.Print("Agent Bridge failed to start. See the bridge log.");
            }
        }

        private static void Unavailable(string what, Exception ex)
        {
            BridgeLog.Error(what + " failed to start: " + ex);
            ActivityLog.Add("ERROR", "The bridge's " + what + " failed to start (" + ex.GetType().Name + "); everything else works. See the bridge log.");
        }

        private static BridgeException Down(string what)
        {
            return new BridgeException(ErrorCode.Unsupported, what + " failed to start in this bridge (see the bridge log in NinjaTrader's Agent Bridge folder). Everything else works.");
        }

        /// <summary>POST /v1/agent/pause (D-039): the agent switches itself off, and Plans with it.</summary>
        private JsonValue AgentPause(HttpRequest req)
        {
            bool was = Switches.AgentOn;
            var data = Switches.HandlePause(req);
            if (was) ActivityLog.Add("AGENT", "The agent switched itself OFF (Plans off too). Switch it on in Controls.");
            return data;
        }

        /// <summary>POST /v1/plans/disarm-all (D-039): the agent switches Plans off.</summary>
        private JsonValue AgentDisarmAll(HttpRequest req)
        {
            bool was = Switches.PlansOn;
            var data = Switches.HandleDisarmAll(req);
            if (was) ActivityLog.Add("AGENT", "The agent switched Plans OFF. Switch them on in Controls.");
            return data;
        }

        /// <summary>POST /v1/ultra/off (D-060): the agent switches Ultra off when the trader asks. Only the window switches it on.</summary>
        private JsonValue AgentUltraOff(HttpRequest req)
        {
            bool was = Trade != null && Trade.UltraOff();
            if (was) ActivityLog.Add("AGENT", "The agent switched Ultra OFF. Switch it on in the Settings tab.");
            return JsonValue.NewObject().Add("ultra", JsonValue.Bool(false)).Add("wasOn", JsonValue.Bool(was));
        }

        public void Stop()
        {
            lock (gate)
            {
                stopped = true;
                if (trade != null) { trade.Stop(); trade = null; }   // an F5 hands actions.json to the new bridge: nothing more is written
                if (ledger != null) { ledger.Stop(); ledger = null; }
                if (drawings != null) drawings.Detach();
                DisposeTracker();
                if (server == null) return;
                try { server.Stop(); } catch (Exception ex) { BridgeLog.Error("server stop: " + ex.GetType().Name); }
                server = null;
                DeleteSessionFileIfOurs();
                BridgeLog.Info("stopped");
            }
        }

        /// <summary>Detaches the execution and event listeners from NinjaTrader. Call under <see cref="gate"/>.</summary>
        private void DisposeTracker()
        {
            if (dailyLoss != null)
            {
                try { dailyLoss.Dispose(); } catch (Exception ex) { BridgeLog.Error("daily loss dispose: " + ex.GetType().Name); }
                dailyLoss = null;
            }
            if (engine != null)
            {
                try { engine.Dispose(); } catch (Exception ex) { BridgeLog.Error("engine dispose: " + ex.GetType().Name); }
                engine = null;
            }
            if (plans != null)
            {
                plans.Stop();
                plans = null;
            }
            if (alerts != null)
            {
                try { alerts.Dispose(); } catch (Exception ex) { BridgeLog.Error("alerts dispose: " + ex.GetType().Name); }
                alerts = null;
            }
            if (events != null)
            {
                try { events.Dispose(); } catch (Exception ex) { BridgeLog.Error("events dispose: " + ex.GetType().Name); }
                events = null;
            }
            if (tracker == null) return;
            try { tracker.Dispose(); } catch (Exception ex) { BridgeLog.Error("tracker dispose: " + ex.GetType().Name); }
            tracker = null;
        }

        /// <summary>After an F5 recompile a newer host may already have written its own session file; leave that one.</summary>
        private void DeleteSessionFileIfOurs()
        {
            try
            {
                var path = SessionFile.PathIn(dir);
                if (!File.Exists(path)) return;
                var current = BridgeJson.Parse(File.ReadAllText(path)).GetString("token");
                if (TokenAuth.Equal(current ?? "", token)) SessionFile.Delete(dir);
                else BridgeLog.Info("session file belongs to a newer bridge; left in place");
            }
            catch (Exception ex)
            {
                BridgeLog.Error("session file delete: " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        private HttpResponse Handle(HttpRequest req)
        {
            var sw = Stopwatch.StartNew();
            bool counted = AvatarFeed.Begin(req.Method, req.Path);   // the window's avatar (T-101): only records
            HttpResponse resp = null;
            try { resp = router.Handle(req); }
            finally { AvatarFeed.End(counted, req.Method, req.Path, resp != null ? resp.Status : 500, req.Header("X-NT8Bridge-Tool"), req.Header("X-NT8Bridge-Client")); }
            var profile = AvatarClient.Clean(req.Header("X-NT8Bridge-Profile"));   // D-067: a label for the logs only, never trusted for anything
            BridgeLog.Request(req.Method, req.Path, resp.Status, sw.ElapsedMilliseconds, profile);
            ActivityLog.Request(req.Method, req.Path, resp.Status, sw.ElapsedMilliseconds, req.Header("X-NT8Bridge-Tool"), profile);
            return resp;
        }
    }

    /// <summary>
    /// logs\bridge-YYYYMMDD.log in the bridge folder. Requests: method, path, status, ms only: no bodies, no query
    /// values, never the token (API.md §7). Requests refused by the server's guards (401/403) never reach the handler
    /// and are not logged here. IO errors are swallowed: logging must never break NinjaTrader.
    /// </summary>
    internal static class BridgeLog
    {
        private static readonly object Gate = new object();

        public static void Request(string method, string path, int status, long ms, string profile = null)
        {
            Write("REQ " + method + " " + path + " " + status + " " + ms + "ms" + (string.IsNullOrEmpty(profile) ? "" : " profile=" + profile));
        }

        public static void Info(string line) { Write("INFO " + line); }

        public static void Error(string line) { Write("ERROR " + line); }

        /// <summary>D-042 (T-123): deletes bridge logs older than 30 days (core LogRetention). Never throws.</summary>
        public static void PruneOld()
        {
            try
            {
                var logs = Path.Combine(DataDir.Resolve(), "logs");
                if (!Directory.Exists(logs)) return;
                int n = 0;
                foreach (var f in LogRetention.Expired(Directory.GetFiles(logs).Select(Path.GetFileName), DateTime.Now))
                {
                    try { File.Delete(Path.Combine(logs, f)); n++; }
                    catch (Exception ex) { Error("log retention " + f + ": " + ex.GetType().Name); }
                }
                if (n > 0) Info("deleted " + n + " log file(s) older than " + LogRetention.KeepDays + " days (D-042)");
            }
            catch (Exception ex)
            {
                Error("log retention: " + ex.GetType().Name);
            }
        }

        /// <summary>NinjaTrader's Output window, tab 1.</summary>
        public static void Print(string line)
        {
            try { global::NinjaTrader.Code.Output.Process(line, PrintTo.OutputTab1); } catch (Exception) { }
        }

        private static void Write(string line)
        {
            try
            {
                var logs = Path.Combine(DataDir.Resolve(), "logs");
                Directory.CreateDirectory(logs);
                var now = DateTime.Now;
                var file = Path.Combine(logs, "bridge-" + now.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".log");
                var text = now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) + " " + line + Environment.NewLine;
                lock (Gate) File.AppendAllText(file, text);
            }
            catch (Exception) { }
        }
    }
}
