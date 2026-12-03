using System;
using System.Threading;
using System.Threading.Tasks;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    /// <summary>
    /// Entry point NinjaTrader loads. Starts one <see cref="BridgeHost"/> when an instance reaches Active and stops it
    /// when that same instance terminates. NinjaTrader also creates throwaway instances (SetDefaults → Terminated);
    /// they never own the host. After an F5 recompile the old and new assemblies each have their own statics, so the
    /// host retries the port briefly and only deletes the session file if it still holds its own token.
    /// Every state change is written to the bridge log (PROBES §P2).
    /// </summary>
    public class AgentBridgeAddOn : AddOnBase
    {
        private static readonly object Gate = new object();
        private static BridgeHost host;
        private static AgentBridgeAddOn hostOwner;
        private static int nextInstanceId;

        private readonly int instanceId = Interlocked.Increment(ref nextInstanceId);
        private global::NinjaTrader.Gui.Tools.NTMenuItem newMenu, bridgeMenuItem;

        /// <summary>The running bridge host, or null (read by the bridge window).</summary>
        internal static BridgeHost CurrentHost { get { lock (Gate) return host; } }

        protected override void OnStateChange()
        {
            try
            {
                BridgeLog.Info("addon state " + State + " instance " + instanceId + " thread " + Thread.CurrentThread.ManagedThreadId);
                if (State == State.SetDefaults)
                {
                    Name = "Agent Bridge";
                }
                else if (State == State.Active)
                {
                    StartHost();
                }
                else if (State == State.Terminated)
                {
                    RemoveMenuItem();
                    StopHost();
                }
            }
            catch (Exception ex)
            {
                BridgeLog.Error("OnStateChange " + State + " failed: " + ex);
            }
        }

        /// <summary>Control Center > New > Agent Bridge (T-038; the AddOn Framework pattern, inferred).</summary>
        protected override void OnWindowCreated(System.Windows.Window window)
        {
            try
            {
                var cc = window as global::NinjaTrader.Gui.ControlCenter;
                if (cc == null || bridgeMenuItem != null) return;
                newMenu = cc.FindFirst("ControlCenterMenuItemNew") as global::NinjaTrader.Gui.Tools.NTMenuItem;
                if (newMenu == null) return;
                bridgeMenuItem = new global::NinjaTrader.Gui.Tools.NTMenuItem
                {
                    Header = "Agent Bridge",
                    Style = System.Windows.Application.Current.TryFindResource("MainMenuItem") as System.Windows.Style,
                };
                bridgeMenuItem.Click += OnBridgeMenuClick;
                newMenu.Items.Add(bridgeMenuItem);
            }
            catch (Exception ex)
            {
                BridgeLog.Error("menu item: " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        protected override void OnWindowDestroyed(System.Windows.Window window)
        {
            if (window is global::NinjaTrader.Gui.ControlCenter) RemoveMenuItem();
        }

        /// <summary>On the Control Center's thread; also at Terminated, so a recompile leaves no stale menu item behind.</summary>
        private void RemoveMenuItem()
        {
            var item = bridgeMenuItem;
            var menu = newMenu;
            bridgeMenuItem = null;
            newMenu = null;
            if (item == null || menu == null) return;
            try
            {
                menu.Dispatcher.InvokeAsync(() =>
                {
                    try
                    {
                        item.Click -= OnBridgeMenuClick;
                        if (menu.Items.Contains(item)) menu.Items.Remove(item);
                    }
                    catch (Exception ex) { BridgeLog.Error("menu item remove: " + ex.GetType().Name + ": " + ex.Message); }
                });
            }
            catch (Exception ex)
            {
                BridgeLog.Error("menu item remove: " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        private void OnBridgeMenuClick(object sender, System.Windows.RoutedEventArgs e)
        {
            global::NinjaTrader.Core.Globals.RandomDispatcher.BeginInvoke(new Action(() => new BridgeWindow().Show()));
        }

        private void StartHost()
        {
            BridgeHost h;
            lock (Gate)
            {
                if (host != null)
                {
                    BridgeLog.Info("host already running; instance " + instanceId + " does not start another");
                    return;
                }
                h = new BridgeHost();
                host = h;
                hostOwner = this;
            }
            // Binding may retry for a few seconds; never block NinjaTrader's thread.
            Task.Run(() => h.Start());
            TelegramHost.StartIfEnabled(h);   // optional hidden child; failures never fail the bridge
            KazeFloat.StartIfOn();   // Kaze on the screen (owner, 2026-09-29); a picture only
        }

        private void StopHost()
        {
            BridgeHost h;
            lock (Gate)
            {
                if (!ReferenceEquals(hostOwner, this)) return;
                h = host;
                host = null;
                hostOwner = null;
            }
            KazeFloat.Stop();   // never outlive this assembly (a recompile loads a new one)
            PlanPopup.Stop();   // D-056: the same for an open plan pop-up
            TelegramHost.Stop();   // signal child before closing the listener; never wait on NinjaTrader's thread
            if (h != null) h.Stop();
        }
    }
}
