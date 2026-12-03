using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using AgentBridge.Core.Wire;
using NinjaTrader.Gui.Chart;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    /// <summary>
    /// GET /v1/charts/{chartId}/screenshot?maxWidth=1600 (API.md §5.2, limits §9). Captures the chart with
    /// NinjaTrader's own screenshot on the chart window's dispatcher, scaled down to maxWidth. A PNG above 4 MB is
    /// captured again at 3/4 of the size until it fits. 10 s in total → TIMEOUT.
    /// The helper is not needed: any listed chart works.
    /// </summary>
    internal sealed class ScreenshotHandler
    {
        public const int MinWidth = 400, MaxWidth = 2400, DefaultWidth = 1600;
        public const int MaxPngBytes = 4 * 1024 * 1024;
        private const int TimeoutMs = 10000;
        private const double ShrinkStep = 0.75;

        public JsonValue Handle(HttpRequest req)
        {
            var chartId = req.PathParams["chartId"];
            int maxWidth = ParseMaxWidth(req.QueryValue("maxWidth"));
            ChartControl chart = ChartRegistry.Find(chartId);
            if (chart == null)
                throw new BridgeException(ErrorCode.ChartNotFound, "No open chart with id '" + chartId + "'. Call list_charts.", Details(chartId));

            var clock = Stopwatch.StartNew();
            double scale = 1.0;   // relative to the maxWidth-limited size
            while (true)
            {
                var shot = Render(chart, chartId, maxWidth, scale, TimeoutMs - (int)clock.ElapsedMilliseconds);
                if (shot.Png.Length <= MaxPngBytes)
                    return new ScreenshotWire { ChartId = chartId, Width = shot.Width, Height = shot.Height, Base64 = Convert.ToBase64String(shot.Png) }.ToJson();
                BridgeLog.Info("screenshot " + chartId + " " + shot.Width + "x" + shot.Height + " is " + shot.Png.Length + " bytes; shrinking");
                scale *= ShrinkStep;
            }
        }

        private sealed class Shot
        {
            public int Width, Height;
            public byte[] Png;
            public Hidden Hidden;   // set instead of Png when the chart is not on screen
        }

        private sealed class Hidden
        {
            public string Reason, Window, Tab;
        }

        /// <summary>Captures and encodes on the chart's dispatcher (WPF imaging is kept on its UI thread).</summary>
        private static Shot Render(ChartControl chart, string chartId, int maxWidth, double scale, int timeLeftMs)
        {
            if (timeLeftMs <= 0) throw Timeout(chartId);
            var op = chart.Dispatcher.InvokeAsync(() => CaptureOnDispatcher(chart, maxWidth, scale));
            if (op.Wait(TimeSpan.FromMilliseconds(timeLeftMs)) != DispatcherOperationStatus.Completed)
            {
                op.Abort();
                throw Timeout(chartId);
            }
            if (op.Result.Hidden != null) throw NotVisible(chartId, op.Result.Hidden);
            return op.Result;
        }

        /// <summary>
        /// Runs on the chart's dispatcher. NinjaTrader draws the plot with SharpDX, so a RenderTargetBitmap of the
        /// ChartControl comes out blank (PROBES §P7); NinjaTrader's own Chart.GetScreenshot(ShareScreenshotType.Chart)
        /// captures the window's selected chart, which the visibility check makes sure is this one.
        /// </summary>
        private static Shot CaptureOnDispatcher(ChartControl chart, int maxWidth, double scale)
        {
            var window = Window.GetWindow(chart) as Chart;
            var hidden = FindHidden(chart, window);
            if (hidden != null) return new Shot { Hidden = hidden };

            RenderTargetBitmap full = window.GetScreenshot(ShareScreenshotType.Chart);
            if (full == null || full.PixelWidth < 1) return new Shot { Hidden = new Hidden { Reason = "notOnScreen" } };
            double fit = Math.Min(1.0, (double)maxWidth / full.PixelWidth) * scale;
            BitmapSource bitmap = full;
            if (fit < 1.0) bitmap = new TransformedBitmap(full, new ScaleTransform(fit, fit));
            bitmap.Freeze();
            return new Shot { Width = bitmap.PixelWidth, Height = bitmap.PixelHeight, Png = Encode(bitmap) };
        }

        /// <summary>Why the chart cannot be captured now, or null if it is on screen (PROBES §P7).</summary>
        private static Hidden FindHidden(ChartControl chart, Chart window)
        {
            if (window == null) return new Hidden { Reason = "notOnScreen" };
            string title = !string.IsNullOrEmpty(window.Title) ? window.Title : window.Caption;
            if (window.WindowState == WindowState.Minimized) return new Hidden { Reason = "minimized", Window = title };
            if (chart.ActualWidth >= 1 && chart.ActualHeight >= 1 && chart.IsVisible) return null;
            string tab = null;
            foreach (var item in window.MainTabControl.Items)
            {
                var tabItem = item as TabItem;
                var chartTab = (tabItem != null ? tabItem.Content : item) as ChartTab;
                if (chartTab != null && ReferenceEquals(chartTab.ChartControl, chart)) tab = chartTab.ActualTabName;
            }
            return new Hidden { Reason = tab != null ? "tabNotSelected" : "notOnScreen", Window = title, Tab = tab };
        }

        private static byte[] Encode(BitmapSource bitmap)
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var ms = new MemoryStream())
            {
                encoder.Save(ms);
                return ms.ToArray();
            }
        }

        private static int ParseMaxWidth(string text)
        {
            if (text == null) return DefaultWidth;
            int n;
            if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out n) || n < MinWidth)
                throw BridgeException.InvalidField("maxWidth", "maxWidth must be a whole number from " + MinWidth + " to " + MaxWidth + ".");
            if (n > MaxWidth)
                throw new BridgeException(ErrorCode.LimitExceeded, "maxWidth must be at most " + MaxWidth + ".",
                    JsonValue.NewObject().Add("field", JsonValue.String("maxWidth")).Add("max", JsonValue.Number((long)MaxWidth)));
            return n;
        }

        /// <summary>CHART_NOT_VISIBLE (D-030): says what the trader has to do, so the agent can ask for exactly that.</summary>
        private static BridgeException NotVisible(string chartId, Hidden h)
        {
            string message;
            if (h.Reason == "minimized")
                message = "The chart window '" + h.Window + "' is minimized. Ask the trader to restore it, then take the screenshot again.";
            else if (h.Reason == "tabNotSelected")
                message = "The chart is in tab '" + h.Tab + "' of window '" + h.Window + "', which is not the selected tab. Ask the trader to select that tab, then take the screenshot again.";
            else
                message = "The chart is not on screen. Ask the trader to bring it into view, then take the screenshot again.";
            var details = Details(chartId).Add("reason", JsonValue.String(h.Reason));
            if (h.Window != null) details.Add("window", JsonValue.String(h.Window));
            if (h.Tab != null) details.Add("tab", JsonValue.String(h.Tab));
            return new BridgeException(ErrorCode.ChartNotVisible, message, details);
        }

        private static BridgeException Timeout(string chartId)
        {
            return new BridgeException(ErrorCode.Timeout, "The chart did not render within 10 s.", Details(chartId));
        }

        private static JsonValue Details(string chartId)
        {
            return JsonValue.NewObject().Add("chartId", JsonValue.String(chartId));
        }
    }
}
