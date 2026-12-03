using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using CoreAlert = AgentBridge.Core.Alerts.Alert;
using AlertSpec = AgentBridge.Core.Alerts.AlertSpec;
using S = NinjaTrader.NinjaScript.AddOns.AgentBridge.BridgeWindowStyle;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    /// <summary>
    /// The window's Alerts tab (T-093 plan issue): one row per active price alert with a ✕ that removes it
    /// (REMOVED_IN_WINDOW). Alerts only ring and log; nothing here touches an order. Rows are rebuilt only when the
    /// list changes, so the window's 2-second refresh does not flicker.
    /// </summary>
    internal sealed class AlertList
    {
        private readonly StackPanel list = new StackPanel();
        private readonly TextBlock message;
        private string shownSignature;

        public UIElement Pane { get; private set; }

        public AlertList()
        {
            var sp = new StackPanel();
            var note = S.Label("Price alerts the agent set. When one fires you hear a sound and see a line in NinjaTrader's Alerts log. Alerts never place an order.", S.Sub, 11.5);
            note.Margin = new Thickness(12, 10, 12, 4);
            note.TextWrapping = TextWrapping.Wrap;
            note.TextTrimming = TextTrimming.None;
            sp.Children.Add(note);
            message = S.Label("", S.Err, 11.5);
            message.Margin = new Thickness(12, 4, 12, 4);
            message.TextWrapping = TextWrapping.Wrap;
            message.TextTrimming = TextTrimming.None;
            message.Visibility = Visibility.Collapsed;
            sp.Children.Add(message);
            sp.Children.Add(list);
            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = sp };
            Pane = S.Box(S.Card, 8, scroll, new Thickness(0));
        }

        /// <summary>From the window's timer (UI thread). Rebuilds only when something changed, or when forced (the eye).</summary>
        public void Refresh(bool force = false)
        {
            var host = AgentBridgeAddOn.CurrentHost;
            var handler = host != null ? host.Alerts : null;
            IList<CoreAlert> alerts = new List<CoreAlert>();
            try { if (handler != null) alerts = handler.ActiveForWindow(); }
            catch (Exception ex) { BridgeLog.Error("alert list: " + ex.GetType().Name + ": " + ex.Message); }

            string sig = (handler == null ? "down" : "up") + "|" + string.Join(",", alerts.Select(a => a.AlertId + (a.Watching ? "w" : "-")));
            if (!force && sig == shownSignature) return;
            shownSignature = sig;

            list.Children.Clear();
            if (handler == null)
            {
                list.Children.Add(Empty(host == null ? "The bridge is restarting (after a compile). Alerts come back in a few seconds." : "Alerts failed to start in this bridge. See the bridge log."));
                return;
            }
            if (alerts.Count == 0)
            {
                list.Children.Add(Empty("No active alerts. Ask the agent to set one, for example: \"alert me when MNQ crosses above …\"."));
                return;
            }
            foreach (var a in alerts) list.Children.Add(Row(a, handler));
        }

        private static UIElement Empty(string text)
        {
            var t = S.Label(text, S.Sub, 12);
            t.Margin = new Thickness(12);
            t.TextWrapping = TextWrapping.Wrap;
            t.TextTrimming = TextTrimming.None;
            return t;
        }

        private UIElement Row(CoreAlert a, AlertsHandler handler)
        {
            var row = new DockPanel { LastChildFill = true };
            var id = a.AlertId;
            var remove = S.IconButton(S.GlyphClose, "Remove this alert (it will not fire)");
            remove.Margin = new Thickness(10, 0, 0, 0);
            remove.Click += (o, e) => RemoveClicked(handler, id);
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);

            var left = new StackPanel();
            var head = new StackPanel { Orientation = Orientation.Horizontal };
            // Green: a price source is watching it. Amber: nothing feeds it yet (a bar-close alert needs a chart).
            head.Children.Add(S.Dot(a.Watching ? S.Green : S.Amber));
            head.Children.Add(S.Label(ScreenPrivacy.Show(AlertsHandler.Describe(a)), S.Text, 12));
            left.Children.Add(head);

            var parts = new List<string>();
            if (!string.IsNullOrEmpty(a.Message)) parts.Add("\"" + a.Message + "\"");
            parts.Add("expires " + Local(a.ExpiresAt));
            if (a.Kind == CoreAlert.KindCondition && a.CheckAt.HasValue)   // D-047: the last closed bar it judged
                parts.Add("last bar " + TimeZoneInfo.ConvertTime(a.CheckAt.Value, BridgeHost.DisplayTimeZone).ToString("HH:mm", CultureInfo.InvariantCulture)
                    + (a.CheckValue.HasValue ? (a.CheckValue.Value ? " true" : " false") : " error") + (string.IsNullOrEmpty(a.CheckNote) ? "" : ": " + a.CheckNote));
            if (!a.Sound) parts.Add("no sound");
            if (!a.Watching)
                parts.Add(a.On == AlertSpec.OnBarClose && a.Period != null
                    ? "not watching: open a " + a.Period.ToText() + " chart of this instrument with the helper"
                    : "not watching: no price feed yet");
            if (!a.Watching && a.NotWatchingReason != null && a.NotWatchingReason != CoreAlert.NoPriceSource && a.IsActive)
                parts[parts.Count - 1] = "not watching: " + a.NotWatchingReason;
            var sub = S.Label(ScreenPrivacy.Show(string.Join(" · ", parts)), a.Watching ? S.Sub : S.Amber, 11.5);
            sub.TextWrapping = TextWrapping.Wrap;
            sub.TextTrimming = TextTrimming.None;
            left.Children.Add(sub);
            row.Children.Add(left);

            var border = S.Box(S.Ink, 6, row, new Thickness(12, 8, 12, 8));
            border.Margin = new Thickness(12, 4, 12, 4);
            return border;
        }

        private void RemoveClicked(AlertsHandler handler, string alertId)
        {
            try
            {
                handler.RemoveFromWindow(alertId);
                ShowMessage(null);
            }
            catch (Exception ex)
            {
                ShowMessage("Not removed: " + ex.Message);
                BridgeLog.Error("alert remove in window: " + ex.GetType().Name + ": " + ex.Message);
            }
            Refresh(true);
        }

        private void ShowMessage(string text)
        {
            message.Text = text ?? "";
            message.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        }

        private static string Local(DateTimeOffset t)
        {
            return TimeZoneInfo.ConvertTime(t, BridgeHost.DisplayTimeZone).ToString("MMM d HH:mm", CultureInfo.InvariantCulture);
        }
    }
}

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    /// <summary>
    /// D-045: the pop-up of an alert set with popup=true. On top of NinjaTrader, stays until the trader clicks OK.
    /// Shown in addition to the sound and the Alerts log line. It only shows text: it has no button that acts.
    /// </summary>
    internal sealed class AlertPopup : Window
    {
        /// <summary>From any thread: opens the pop-up on NinjaTrader's UI dispatcher.</summary>
        public static void ShowFor(CoreAlert a)
        {
            global::NinjaTrader.Core.Globals.RandomDispatcher.BeginInvoke(new Action(() =>
            {
                try { new AlertPopup(a).Show(); }
                catch (Exception ex) { BridgeLog.Error("alert popup " + a.AlertId + ": " + ex.GetType().Name + ": " + ex.Message); }
            }));
        }

        private AlertPopup(CoreAlert a)
        {
            Title = "Agent Bridge · price alert";
            Width = 420;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Topmost = true;
            ShowInTaskbar = true;
            Background = S.Card;

            var sp = new StackPanel { Margin = new Thickness(16, 14, 16, 14) };
            var head = new StackPanel { Orientation = Orientation.Horizontal };
            head.Children.Add(S.Dot(S.Amber));
            head.Children.Add(S.Label("Price alert fired", S.Text, 15, true));
            sp.Children.Add(head);

            if (!string.IsNullOrEmpty(a.Message))
                sp.Children.Add(Wrapped(ScreenPrivacy.Show(a.Message), S.Text, 13, new Thickness(0, 10, 0, 0)));
            sp.Children.Add(Wrapped(ScreenPrivacy.Show(AlertsHandler.Describe(a)), S.Sub, 12, new Thickness(0, 8, 0, 0)));
            string at = TimeZoneInfo.ConvertTime(a.EndedAt ?? DateTimeOffset.UtcNow, BridgeHost.DisplayTimeZone).ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            string price = a.Price.HasValue ? " at " + a.Price.Value.ToString("0.#####", CultureInfo.InvariantCulture) : "";
            string late = a.Late ? " (late: it crossed while NinjaTrader was not watching)" : "";
            sp.Children.Add(Wrapped("Fired " + at + price + late + ". Alerts never place an order.", S.Muted, 11.5, new Thickness(0, 4, 0, 0)));

            var ok = S.FlatButton("OK");
            ok.HorizontalAlignment = HorizontalAlignment.Right;
            ok.Margin = new Thickness(0, 14, 0, 0);
            ok.Click += (o, e) => Close();
            sp.Children.Add(ok);
            Content = sp;
            KeyDown += (o, e) => { if (e.Key == System.Windows.Input.Key.Enter || e.Key == System.Windows.Input.Key.Escape) Close(); };
        }

        private static TextBlock Wrapped(string text, System.Windows.Media.Brush fg, double size, Thickness margin)
        {
            var t = S.Label(text, fg, size);
            t.TextWrapping = TextWrapping.Wrap;
            t.TextTrimming = TextTrimming.None;
            t.Margin = margin;
            return t;
        }
    }
}
