using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using S = NinjaTrader.NinjaScript.AddOns.AgentBridge.BridgeWindowStyle;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    /// <summary>
    /// The Settings tab of the bridge window (D-060/D-061, T-142, D-066, D-068): Ultra, the defaults for trades sent through the
    /// agent, the contract ceiling, the daily-loss limit and guard switch of each account (the section the window hands in), and the
    /// "Delete all agent drawings" button. Window only: no route changes these values, and the agent cannot ask for it. Nothing here
    /// places, changes or cancels an order; the delete button removes the agent's own drawings only.
    /// </summary>
    internal sealed class TradeSettingsPane
    {
        private readonly StackPanel root = new StackPanel();
        private readonly TextBox stopBox, qtyBox, accountBox, typesBox, ceilingBox;
        private readonly CheckBox chartTrader;
        private readonly TextBlock message;
        private readonly StackPanel confirmRow;
        private readonly PillToggle ultraToggle = new PillToggle();
        private readonly TextBlock ultraState;

        public UIElement Pane { get; private set; }

        /// <param name="dailyLoss">The daily-loss section (limit and guard switch per account), built by the window: its code is there.</param>
        public TradeSettingsPane(UIElement dailyLoss)
        {
            // D-060/D-061: Ultra. Only this click turns it on; it keeps its state across restarts; the agent can only turn it off.
            var ultraRow = new DockPanel { Margin = new Thickness(12, 12, 12, 8), LastChildFill = true };
            var holder = new ContentControl { Content = ultraToggle.Button, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 4, 0) };
            DockPanel.SetDock(holder, Dock.Right);
            ultraRow.Children.Add(holder);
            var left = new StackPanel();
            left.Children.Add(S.Label("Ultra", S.Text, 12.5, true));
            ultraState = S.Label("…", S.Text, 12);
            left.Children.Add(ultraState);
            var ultraNote = S.Label("On: a clear request from the agent (direction, entry, stop) is armed at once, with no pop-up and no click, and \"enter now\" fires at once. The checks on every order still run. A misheard request reaches the account directly. Only you switch it on, here; the agent can switch it off. (The agent's own order tools, for \"go long now\" and the like, are separate: they work only on your explicit words and never use Ultra.)", S.Sub, 11.5);
            ultraNote.TextWrapping = TextWrapping.Wrap;
            ultraNote.TextTrimming = TextTrimming.None;
            left.Children.Add(ultraNote);
            ultraRow.Children.Add(left);
            root.Children.Add(new Border { BorderBrush = S.Line, BorderThickness = new Thickness(0, 0, 0, 1), Child = ultraRow });
            ultraToggle.Button.Click += (o, e) =>
            {
                var t = Settings();
                if (t == null) { Show("The bridge is not running.", true); return; }
                bool on = !t.Ultra;
                t.SetUltra(on);
                ActivityLog.Add("BRIDGE", on ? "You switched Ultra ON: clear requests from the agent are armed with no click." : "You switched Ultra OFF.");
                Refresh();
            };

            // D-066: the contract ceiling. The trader's own, set here, applied at once, never by the agent or through propose_setting_change.
            root.Children.Add(Section("Contract ceiling",
                "The most contracts one order, or the net position of an account and an instrument, may reach. Above it the agent's request is refused, never cut to fit. Applies to every account, at once: nothing to reload, no plan is disarmed. Only you set it, here."));
            ceilingBox = Field("Contract ceiling (1 to 50; empty = none)", "Empty means no ceiling. Saved on Enter or when you leave the box.");

            root.Children.Add(Section("Defaults for trades sent through the agent",
                "Used only when your request leaves something out. Your own trades (Chart Trader, your trade tool) are never changed."));

            stopBox = Field("Default stop for Ultra (USD, whole position)", "Ultra only: used when an Ultra trade has no stop, e.g. \"enter now\" with no stop. The agent's own order tools (enter, add, move a stop) always send their stop and never read this. For 1 MNQ, 150 USD is 75 points. Saved on Enter or when you leave the box.");
            qtyBox = Field("Default size (contracts)", "Used when your request names no size. With a dollar risk the bridge sizes the trade from the stop instead.");
            accountBox = Field("Default account", "Used when your request names no account and Chart Trader's account cannot be read.");
            chartTrader = new CheckBox
            {
                Content = "Use the account selected in Chart Trader (your 30-second chart) when the request names none",
                Foreground = S.Text, FontFamily = S.Ui, FontSize = 12, Margin = new Thickness(12, 2, 12, 10),
            };
            chartTrader.Click += (o, e) => Commit(t => t.SetAccountFromChartTrader(chartTrader.IsChecked == true), "Account source saved.");
            root.Children.Add(chartTrader);

            // D-068: the daily-loss limit and the on/off guard of each account (rows, drop list and messages are the window's).
            if (dailyLoss != null)
            {
                var hold = new Border { BorderBrush = S.Line, BorderThickness = new Thickness(0, 1, 0, 1), Margin = new Thickness(0, 6, 0, 0), Child = dailyLoss };
                root.Children.Add(hold);
            }

            root.Children.Add(Section("Drawings",
                "The agent may move and delete your hand-made drawings and its own, never an indicator's."));
            typesBox = Field("Protected drawing types (comma separated)", "Hand-made drawing types the agent never deletes, e.g. the risk tool your strategy uses (its lines drive your orders). Type the names as NinjaTrader shows them.");

            var delete = S.FlatButton("Delete all agent drawings");
            delete.HorizontalAlignment = HorizontalAlignment.Left;
            delete.Margin = new Thickness(12, 8, 12, 4);
            delete.ToolTip = "Removes every drawing the agent made, on every chart. Works with no AI: for when you have no usage left. Your own drawings and indicator drawings stay.";
            delete.Click += (o, e) => { confirmRow.Visibility = Visibility.Visible; };
            root.Children.Add(delete);

            confirmRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 4, 12, 4), Visibility = Visibility.Collapsed };
            confirmRow.Children.Add(S.Label("Delete every agent drawing on every chart?", S.Text, 12));
            var yes = S.FlatButton("Delete");
            yes.Margin = new Thickness(10, 0, 0, 0);
            yes.Click += (o, e) => DeleteAll();
            var no = S.FlatButton("Cancel", true);
            no.Margin = new Thickness(6, 0, 0, 0);
            no.Click += (o, e) => { confirmRow.Visibility = Visibility.Collapsed; };
            confirmRow.Children.Add(yes);
            confirmRow.Children.Add(no);
            root.Children.Add(confirmRow);

            message = S.Label("", S.Sub, 11.5);
            message.Margin = new Thickness(12, 6, 12, 12);
            message.TextWrapping = TextWrapping.Wrap;
            message.TextTrimming = TextTrimming.None;
            root.Children.Add(message);

            Wire(stopBox, (t, text) =>
            {
                double usd;
                if (!double.TryParse(text.Trim().TrimStart('$'), NumberStyles.Float, CultureInfo.InvariantCulture, out usd)) throw new FormatException("Type a dollar amount, e.g. 150.");
                t.SetDefaultStopUsd(usd);
            });
            Wire(qtyBox, (t, text) =>
            {
                int q;
                if (!int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out q)) throw new FormatException("Type a whole number of contracts, e.g. 1.");
                t.SetDefaultQty(q);
            });
            Wire(ceilingBox, (t, text) =>
            {
                t.SetCeiling(global::AgentBridge.Core.Control.TradeSettings.ParseCeilingText(text));   // 1 to 50, or empty = none; applied at once
                ActivityLog.Add("BRIDGE", t.MaxQtyCeiling.HasValue ? "You set the contract ceiling to " + t.MaxQtyCeiling.Value + "." : "You removed the contract ceiling.");
            });
            Wire(accountBox, (t, text) => t.SetDefaultAccount(text));
            Wire(typesBox, (t, text) => t.SetProtectedDrawingTypes(text.Split(',')));

            Pane = S.Box(S.Card, 8, new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = root }, new Thickness(0));
            Refresh();
        }

        /// <summary>Shows the saved values (called when the tab is shown and after each change).</summary>
        public void Refresh()
        {
            var t = Settings();
            bool on = t != null;
            foreach (var b in new[] { stopBox, qtyBox, accountBox, typesBox, ceilingBox }) b.IsEnabled = on;
            chartTrader.IsEnabled = on;
            if (!on) { Show("The bridge is not running.", true); ultraToggle.Button.IsEnabled = false; return; }
            ultraToggle.Button.IsEnabled = true;
            ultraToggle.Show(t.Ultra);
            ultraState.Text = t.Ultra ? "ON · clear requests are armed with no click" : "OFF · every plan waits for your Approve";
            ultraState.Foreground = t.Ultra ? S.Amber : S.Text;
            if (!ceilingBox.IsKeyboardFocused) ceilingBox.Text = t.MaxQtyCeiling.HasValue ? t.MaxQtyCeiling.Value.ToString(CultureInfo.InvariantCulture) : "";
            if (!stopBox.IsKeyboardFocused) stopBox.Text = t.DefaultStopUsd.ToString("0.##", CultureInfo.InvariantCulture);
            if (!qtyBox.IsKeyboardFocused) qtyBox.Text = t.DefaultQty.ToString(CultureInfo.InvariantCulture);
            if (!accountBox.IsKeyboardFocused) accountBox.Text = ScreenPrivacy.Show(t.DefaultAccount ?? "", t.DefaultAccount ?? "");
            accountBox.IsReadOnly = ScreenPrivacy.Hidden;
            if (!typesBox.IsKeyboardFocused) typesBox.Text = string.Join(", ", t.ProtectedDrawingTypes);
            chartTrader.IsChecked = t.AccountFromChartTrader;
        }

        private void DeleteAll()
        {
            confirmRow.Visibility = Visibility.Collapsed;
            int n;
            try { n = DrawingsHandler.DeleteAllAgentFromWindow(); }
            catch (Exception ex)
            {
                BridgeLog.Error("delete all agent drawings: " + ex.GetType().Name + ": " + ex.Message);
                Show("Could not delete the agent's drawings: " + ex.Message, true);
                return;
            }
            if (n < 0) Show("The bridge is not running.", true);
            else Show(n == 0 ? "There were no agent drawings." : "Deleted " + n + " agent drawing" + (n == 1 ? "" : "s") + " from every chart.", false);
        }

        private static global::AgentBridge.Core.Control.TradeSettings Settings()
        {
            var host = AgentBridgeAddOn.CurrentHost;
            return host != null ? host.Trade : null;
        }

        private void Wire(TextBox box, Action<global::AgentBridge.Core.Control.TradeSettings, string> apply)
        {
            Action commit = () =>
            {
                if (box.IsReadOnly) return;
                var t = Settings();
                if (t == null) { Show("The bridge is not running.", true); return; }
                try
                {
                    apply(t, box.Text ?? "");
                    box.BorderBrush = S.Line2;
                    Show("Saved.", false);
                }
                catch (Exception ex)
                {
                    box.BorderBrush = S.Err;
                    Show(ex is ArgumentOutOfRangeException ? ((ArgumentOutOfRangeException)ex).Message.Split('\n')[0] : ex.Message, true);
                }
            };
            box.KeyDown += (o, e) => { if (e.Key == System.Windows.Input.Key.Enter) commit(); };
            box.LostKeyboardFocus += (o, e) => commit();
        }

        private void Commit(Action<global::AgentBridge.Core.Control.TradeSettings> apply, string done)
        {
            var t = Settings();
            if (t == null) { Show("The bridge is not running.", true); return; }
            try { apply(t); Show(done, false); }
            catch (Exception ex) { Show(ex.Message, true); }
        }

        private TextBox Field(string title, string note)
        {
            var row = new StackPanel { Margin = new Thickness(12, 6, 12, 6) };
            row.Children.Add(S.Label(title, S.Text, 12, true));
            var n = S.Label(note, S.Sub, 11.5);
            n.TextWrapping = TextWrapping.Wrap;
            n.TextTrimming = TextTrimming.None;
            row.Children.Add(n);
            var box = new TextBox
            {
                Width = 260, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0),
                Background = S.Ink, Foreground = S.Text, BorderBrush = S.Line2, CaretBrush = S.Text, Padding = new Thickness(4, 2, 4, 2),
            };
            row.Children.Add(box);
            root.Children.Add(row);
            return box;
        }

        private static UIElement Section(string title, string note)
        {
            var sp = new StackPanel { Margin = new Thickness(12, 12, 12, 4) };
            sp.Children.Add(S.Label(title, S.Text, 12.5, true));
            var n = S.Label(note, S.Sub, 11.5);
            n.TextWrapping = TextWrapping.Wrap;
            n.TextTrimming = TextTrimming.None;
            sp.Children.Add(n);
            return new Border { BorderBrush = S.Line, BorderThickness = new Thickness(0, 0, 0, 1), Child = sp };
        }

        private void Show(string text, bool error)
        {
            message.Text = text ?? "";
            message.Foreground = error ? S.Err : S.Sub;
        }
    }
}
