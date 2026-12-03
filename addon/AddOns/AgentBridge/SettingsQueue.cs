using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using AgentBridge.Core.Settings;
using S = NinjaTrader.NinjaScript.AddOns.AgentBridge.BridgeWindowStyle;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    /// <summary>
    /// The window's Settings queue tab (T-059, API.md §5.7): the agent's proposed platform-setting changes with **Approve**
    /// and **Reject**, the only way to approve one. Approving changes nothing now: nt8bridge-apply writes approved changes
    /// with NinjaTrader closed. Rows are rebuilt only when the list changes.
    /// </summary>
    internal sealed class SettingsQueue
    {
        private readonly StackPanel list = new StackPanel();
        private readonly TextBlock message;
        private string shown;

        public UIElement Pane { get; private set; }

        public SettingsQueue()
        {
            var sp = new StackPanel();
            var note = S.Label("Setting changes the agent proposed. Approving changes nothing now: run nt8bridge-apply with NinjaTrader closed to apply the approved ones (a backup is made first).", S.Sub, 11.5);
            note.Margin = new Thickness(12, 10, 12, 4);
            note.TextWrapping = TextWrapping.Wrap;
            note.TextTrimming = TextTrimming.None;
            sp.Children.Add(note);
            message = S.Label("", S.Err, 11.5);
            message.Margin = new Thickness(12, 4, 12, 4);
            message.TextWrapping = TextWrapping.Wrap;
            message.Visibility = Visibility.Collapsed;
            sp.Children.Add(message);
            sp.Children.Add(list);
            Pane = S.Box(S.Card, 8, new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = sp }, new Thickness(0));
        }

        /// <summary>From the window's timer (UI thread).</summary>
        public void Refresh(bool force = false)
        {
            var host = AgentBridgeAddOn.CurrentHost;
            var h = host != null ? host.SettingsQueue : null;
            var items = h != null ? h.ForWindow() : new System.Collections.Generic.List<SettingProposal>();
            bool enabled = h != null && h.HasAllowList;
            string sig = (h == null ? "down" : enabled ? "on" : "off") + "|" + string.Join(",", items.Select(p => p.ProposalId + p.Status));
            if (!force && sig == shown) return;
            shown = sig;
            list.Children.Clear();
            if (h == null) { list.Children.Add(Empty("The bridge is restarting, or settings failed to start (see the bridge log).")); return; }
            if (!enabled) { list.Children.Add(Empty("No platform settings are enabled yet: you pick which ones the agent may propose (design/settings-candidates.md, T-055).")); return; }
            if (items.Count == 0) { list.Children.Add(Empty("No proposals. Ask the agent, e.g. \"turn tooltips off\"; it proposes, you approve here.")); return; }
            foreach (var p in items) list.Children.Add(Row(p, h));
        }

        private static UIElement Empty(string text)
        {
            var t = S.Label(text, S.Sub, 12);
            t.Margin = new Thickness(12);
            t.TextWrapping = TextWrapping.Wrap;
            t.TextTrimming = TextTrimming.None;
            return t;
        }

        private UIElement Row(SettingProposal p, SettingsHandler h)
        {
            var row = new DockPanel { LastChildFill = true };
            if (p.Status == SettingProposal.Proposed)
            {
                var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                var approve = S.FlatButton("Approve");
                approve.Click += (o, e) => Decide(h, p.ProposalId, true);
                var reject = S.FlatButton("Reject", true);
                reject.Margin = new Thickness(6, 0, 0, 0);
                reject.Click += (o, e) => Decide(h, p.ProposalId, false);
                buttons.Children.Add(approve);
                buttons.Children.Add(reject);
                DockPanel.SetDock(buttons, Dock.Right);
                row.Children.Add(buttons);
            }
            var left = new StackPanel();
            left.Children.Add(S.Label(p.Key + ":  " + (p.From ?? "—") + "  →  " + p.To, S.Text, 12));
            var sub = S.Label(Status(p) + (string.IsNullOrEmpty(p.Reason) ? "" : " · \"" + p.Reason + "\"") + " · " + p.ProposalId + " · "
                + TimeZoneInfo.ConvertTime(p.CreatedAt, BridgeHost.DisplayTimeZone).ToString("MMM d HH:mm", CultureInfo.InvariantCulture), S.Sub, 11.5);
            sub.TextWrapping = TextWrapping.Wrap;
            sub.TextTrimming = TextTrimming.None;
            left.Children.Add(sub);
            row.Children.Add(left);
            var border = S.Box(S.Ink, 6, row, new Thickness(12, 8, 12, 8));
            border.Margin = new Thickness(12, 4, 12, 4);
            return border;
        }

        private static string Status(SettingProposal p)
        {
            switch (p.Status)
            {
                case SettingProposal.Proposed: return "waiting for you";
                case SettingProposal.Approved: return "approved: applied by nt8bridge-apply with NinjaTrader closed";
                case SettingProposal.Failed: return "failed: " + p.Error;
                default: return p.Status;
            }
        }

        private void Decide(SettingsHandler h, string id, bool approve)
        {
            try
            {
                h.Decide(id, approve);
                message.Visibility = Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                message.Text = "Not " + (approve ? "approved" : "rejected") + ": " + ex.Message;
                message.Visibility = Visibility.Visible;
            }
            Refresh(true);
        }
    }
}
