#region Using declarations
using System;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows.Threading;
using NinjaTrader.Gui.Chart;
#endregion

namespace NinjaTrader.NinjaScript.Indicators
{
    /// <summary>
    /// Agent Bridge chart helper (DESIGN §2): registers its chart with the bridge so the chart gets a stable chartId, and
    /// reports bar.closed / helper.changed events (API.md §5.4). No plots, draws nothing, trades nothing. State is "loading" until the first State.Realtime, then "ready".
    /// Every state change is written to the bridge log (PROBES §P3).
    /// </summary>
    public class AgentBridgeHelper : Indicator
    {
        private static int nextInstanceId;
        private readonly int instanceId = Interlocked.Increment(ref nextInstanceId);
        private ChartControl registeredChart;
        private volatile bool isReady;
        private volatile ZoneLabel[] zoneLabels = new ZoneLabel[0];
        private bool renderFaulted;

        /// <summary>One open-ended agent zone shown on this chart, for the size text (design/ideas/zone-size-labels.md).</summary>
        internal sealed class ZoneLabel
        {
            public double Top, Bottom;
            public string Label;
            public float R, G, B;
        }

        /// <summary>Set by DrawingsHandler after each paint of this chart: the zones whose size text to draw. Never null.</summary>
        internal void SetZoneLabels(ZoneLabel[] labels)
        {
            zoneLabels = labels ?? new ZoneLabel[0];
            var chart = registeredChart;
            if (chart != null) chart.Dispatcher.InvokeAsync(() => { try { ForceRefresh(); } catch { } });
        }

        /// <summary>True once the helper has reached State.Realtime. Internal so it stays out of the Properties grid.</summary>
        internal bool IsReady { get { return isReady; } }

        /// <summary>The chart's primary bars. Read them only inside <see cref="RunOnChart{T}"/>.</summary>
        internal global::NinjaTrader.Data.Bars GetBars() { return Bars; }

        /// <summary>
        /// Runs <paramref name="func"/> on the chart's dispatcher inside TriggerCustomEvent (API.md §5.2: inferred to be
        /// the safe way to read Bars from outside OnBarUpdate). Throws TimeoutException after <paramref name="timeoutMs"/>.
        /// Exceptions from <paramref name="func"/> are rethrown to the caller.
        /// </summary>
        internal T RunOnChart<T>(Func<T> func, int timeoutMs = 5000)
        {
            var chart = registeredChart;
            if (chart == null) throw new InvalidOperationException("The helper is not attached to a chart.");
            T result = default(T);
            Exception error = null;
            bool ran = false;
            var op = chart.Dispatcher.InvokeAsync(() => TriggerCustomEvent(o =>
            {
                ran = true;
                try { result = func(); }
                catch (Exception ex) { error = ex; }
            }, null));
            if (op.Wait(TimeSpan.FromMilliseconds(timeoutMs)) != DispatcherOperationStatus.Completed)
                throw new TimeoutException("The chart did not answer within " + timeoutMs + " ms.");
            if (!ran) throw new InvalidOperationException("TriggerCustomEvent did not run the read synchronously.");
            if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
            return result;
        }

        protected override void OnStateChange()
        {
            try
            {
                global::NinjaTrader.NinjaScript.AddOns.AgentBridge.BridgeLog.Info(
                    "helper state " + State + " instance " + instanceId + " thread " + Thread.CurrentThread.ManagedThreadId
                    + " chartControl " + (ChartControl != null ? "set" : "null"));

                if (State == State.SetDefaults)
                {
                    Name = "Agent Bridge Helper";
                    IsOverlay = true;
                    Calculate = Calculate.OnBarClose;
                    DisplayInDataBox = false;
                    PaintPriceMarkers = false;
                }
                else if (State == State.DataLoaded || State == State.Historical || State == State.Realtime)
                {
                    // Register at DataLoaded; the later states are a fallback in case ChartControl was not set yet.
                    if (registeredChart == null && ChartControl != null)
                    {
                        // The registry returns the tab this helper really sits on (a helper on an unselected tab can
                        // report the selected tab's ChartControl, found 2026-09-29).
                        registeredChart = global::NinjaTrader.NinjaScript.AddOns.AgentBridge.ChartRegistry.Register(ChartControl, this);
                        global::NinjaTrader.NinjaScript.AddOns.AgentBridge.EventSources.HelperChanged(registeredChart);
                    }
                    if (State == State.Realtime)
                    {
                        isReady = true;
                        global::NinjaTrader.NinjaScript.AddOns.AgentBridge.EventSources.HelperChanged(registeredChart);
                        global::NinjaTrader.NinjaScript.AddOns.AgentBridge.DrawingsHandler.RestoreOn(this);   // T-042: redraw the agent drawings
                    }
                }
                else if (State == State.Terminated)
                {
                    if (registeredChart != null)
                    {
                        global::NinjaTrader.NinjaScript.AddOns.AgentBridge.ChartRegistry.Unregister(registeredChart, this);
                        // Reports the registry's state, so a replacement helper that already registered stays "ready".
                        global::NinjaTrader.NinjaScript.AddOns.AgentBridge.EventSources.HelperChanged(registeredChart);
                    }
                    registeredChart = null;
                }
            }
            catch (Exception ex)
            {
                global::NinjaTrader.NinjaScript.AddOns.AgentBridge.BridgeLog.Error("helper OnStateChange " + State + " failed: " + ex);
            }
        }

        /// <summary>
        /// Calculate.OnBarClose: in Realtime each call is the bar that just closed (index CurrentBar; inferred). Only the
        /// helper registered on its chart reports it, so a second helper on the same chart adds no duplicates.
        /// </summary>
        protected override void OnBarUpdate()
        {
            if (State != State.Realtime || BarsInProgress != 0 || registeredChart == null) return;
            if (!ReferenceEquals(global::NinjaTrader.NinjaScript.AddOns.AgentBridge.ChartRegistry.GetHelper(registeredChart), this)) return;
            global::NinjaTrader.NinjaScript.AddOns.AgentBridge.EventSources.BarClosed(registeredChart, Bars, CurrentBar);
        }

        /// <summary>
        /// Paints each zone's size text ("ON low · $80.00 · 40 pts") pinned to the right edge of the price panel, so it never
        /// scrolls with the bars. Inside the zone's top edge when the zone is tall enough, else just above it. Skipped in the
        /// hit-test pass so the text is not clickable (it would block LF Chart Move panning). A fault is logged once and
        /// stops only the text; the helper keeps reporting.
        /// </summary>
        protected override void OnRender(ChartControl chartControl, ChartScale chartScale)
        {
            if (IsInHitTest || renderFaulted) return;
            var labels = zoneLabels;
            if (labels.Length == 0 || RenderTarget == null || ChartPanel == null || chartControl == null) return;
            try
            {
                double pointValue = Instrument != null && Instrument.MasterInstrument != null ? Instrument.MasterInstrument.PointValue : 0;
                float panelTop = ChartPanel.Y, panelBottom = ChartPanel.Y + ChartPanel.H;
                float right = ChartPanel.X + ChartPanel.W - 4;
                using (var format = chartControl.Properties.LabelFont.ToDirectWriteTextFormat())
                {
                    foreach (var z in labels)
                    {
                        float yTop = chartScale.GetYByValue(z.Top), yBottom = chartScale.GetYByValue(z.Bottom);
                        if (yBottom < panelTop || yTop > panelBottom) continue;   // the zone is off screen
                        string text = global::AgentBridge.Core.Drawings.ZoneSizeText.Format(z.Top, z.Bottom, z.Label, pointValue);
                        using (var layout = new SharpDX.DirectWrite.TextLayout(NinjaTrader.Core.Globals.DirectWriteFactory, text, format, ChartPanel.W, format.FontSize * 3))
                        using (var brush = new SharpDX.Direct2D1.SolidColorBrush(RenderTarget, new SharpDX.Color4(z.R, z.G, z.B, 1f)))
                        {
                            float w = layout.Metrics.Width, h = layout.Metrics.Height;
                            // Placement lives in core (ZoneSizeText.LabelY) so it can be tuned with a live install;
                            // this helper file only installs with NinjaTrader closed.
                            float? y = global::AgentBridge.Core.Drawings.ZoneSizeText.LabelY(yTop, yBottom, h, panelTop, panelBottom);
                            if (y.HasValue) RenderTarget.DrawTextLayout(new SharpDX.Vector2(right - w, y.Value), layout, brush);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                renderFaulted = true;
                global::NinjaTrader.NinjaScript.AddOns.AgentBridge.BridgeLog.Error("helper zone size text stopped: " + ex);
            }
        }
    }
}
