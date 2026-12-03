using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using AgentBridge.Core.Json;
using AgentBridge.Core.Telegram;
using Microsoft.Win32;
using S = NinjaTrader.NinjaScript.AddOns.AgentBridge.BridgeWindowStyle;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    // Local owner controls only. Node validates/writes config; the AddOn owns runtime lifetime.
    internal sealed class TelegramPane
    {
        public readonly FrameworkElement Pane;
        private readonly StackPanel root = new StackPanel(), wizard = new StackPanel();
        private readonly PillToggle toggle = new PillToggle();
        private readonly TextBlock state, details, program, message, connection, overrides, aiUsage, captureText, targetText;
        private readonly PasswordBox password;
        private readonly ComboBox mode, fills, groupDetail;
        private readonly TextBox users, heartbeat;
        private readonly CheckBox alerts, connections, agentSwitch, pictures, groupPictures, showAccount, phoneCommands, audienceAcknowledged;
        private readonly Dictionary<string, CheckBox> planStates = new Dictionary<string, CheckBox>();
        private readonly Button aiButton, saveButton;
        private readonly DispatcherTimer timer;
        private JsonValue config, view, captured;
        private CancellationTokenSource operation;
        private string setupToken, botName, usersDraft = "";
        private bool binding, dirty, idsHidden;
        private int busy;
        private DateTimeOffset lastView;

        public TelegramPane()
        {
            var head = new DockPanel { Margin = new Thickness(12) };
            DockPanel.SetDock(toggle.Button, Dock.Right); head.Children.Add(toggle.Button); head.Children.Add(S.Label("Telegram", S.Text, 14, true)); root.Children.Add(head);
            state = Text("OFF"); details = Text("Telegram starts OFF until you enable it.");
            Text("Telegram cannot arm plans or place, change, cancel or close orders. Closing this window keeps Telegram running; closing NinjaTrader stops it.");
            Section("Connection"); connection = Text("Not set up yet.");
            var connectButtons = Buttons();
            AddButton(connectButtons, "Set up / change…", BeginSetup);
            AddButton(connectButtons, "Retry start", async () => await Perform(async token => await TelegramHost.SetEnabled(true), false));
            AddButton(connectButtons, "Send test / run check", async () => await Perform(async token =>
            {
                var result = await Call("doctor", JsonValue.NewObject(), token);
                var checks = result.Get("checks").Items;
                Show(string.Join("\n", checks.Select(c => c.GetString("check") + ": " + c.GetString("status"))), checks.Any(c => c.GetString("status") != "PASS"));
            }, false));
            AddButton(connectButtons, "Refresh settings", async () => await Perform(RefreshConfig, false));
            wizard.Margin = new Thickness(12, 4, 12, 8); wizard.Visibility = Visibility.Collapsed;
            WizardText("1. Create a bot with Telegram's BotFather (/newbot), then paste its token. It is sent privately to Node and never displayed back.");
            password = new PasswordBox { Width = 420, MaxLength = 512, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 6), Background = S.Ink, Foreground = S.Text };
            wizard.Children.Add(password); mode = Choice(wizard, "2. Destination", new[] { "private", "group", "topic" });
            WizardText("In groups/topics, everyone may see quantities, prices and chart pictures. Account names can be visible in picture pixels.");
            WizardText("The captured user is included when setup is saved. You can edit the allow-list later with Apply.");
            var setupButtons = new WrapPanel(); wizard.Children.Add(setupButtons);
            AddButton(setupButtons, "3. Verify token and capture phone code", async () => await Capture());
            AddButton(setupButtons, "Cancel setup", CancelSetup);
            captureText = WizardText(""); targetText = WizardText("");
            audienceAcknowledged = new CheckBox { Content = "I checked the captured destination/user and who can see this group's data/pictures.", Foreground = S.Text, Margin = new Thickness(0, 6, 0, 6) };
            wizard.Children.Add(audienceAcknowledged);
            saveButton = S.FlatButton("6. Send test and save setup"); saveButton.Visibility = Visibility.Collapsed;
            saveButton.Click += async (o, e) => await SaveSetup(); wizard.Children.Add(saveButton); root.Children.Add(wizard);

            Section("What it sends"); fills = Choice(root, "Fills", new[] { "plan", "all", "off" });
            alerts = Check("Alert notifications", true); connections = Check("Connection changes", true); agentSwitch = Check("Agent on/off notices", true);
            var states = new WrapPanel { Margin = new Thickness(12, 4, 12, 6) }; root.Children.Add(states);
            foreach (var name in new[] { "draft", "armed", "held", "triggered", "filled", "completed", "cancelled", "expired", "disarmed", "failed" })
            {
                var box = new CheckBox { Content = name, Foreground = S.Text, Margin = new Thickness(0, 2, 10, 2), IsChecked = new[] { "held", "triggered", "filled", "cancelled", "expired", "disarmed", "failed" }.Contains(name) };
                box.Click += (o, e) => MarkDirty(); states.Children.Add(box); planStates.Add(name, box);
            }
            groupDetail = Choice(root, "Group detail", new[] { "full", "basic" }); showAccount = Check("Show account names in notification text", false);
            pictures = Check("Chart pictures after fills", true); groupPictures = Check("Allow pictures in groups/topics", true);
            heartbeat = Field("Heartbeat hours (0 = off; otherwise 1 to 168)", "0");
            phoneCommands = Check("Phone commands enabled (disarm/disarm-all/pause always require confirmation)", true);
            users = Field("Allowed numeric user IDs (comma separated; turn the eye off to edit)", "");
            overrides = Text("");
            var apply = Buttons(); AddButton(apply, "Apply settings (restarts Telegram)", async () => await Apply(false));
            AddButton(apply, "Clear phone fill override", async () => await Apply(true));
            Section("Claude subscription chat"); aiUsage = Text("AI OFF by default. Claude Code subscription login; read-only tools and local usage caps.");
            var aiRow = Buttons(); aiButton = AddButton(aiRow, "Turn AI on…", async () => await ToggleAi());
            Section("Program"); program = Text("Program detection pending.");
            var programs = Buttons(); AddButton(programs, "Browse Node…", () => Browse(true)); AddButton(programs, "Browse notifier…", () => Browse(false));
            AddButton(programs, "Open data folder", () =>
            {
                var path = TelegramHost.Snapshot().Directory; if (path == null) throw new InvalidOperationException();
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            });
            AddButton(programs, "Cancel current operation", () => OperationStop.Request(operation));
            message = Text("");
            toggle.Button.Click += async (o, e) =>
            {
                var enabled = !TelegramHost.Snapshot().Enabled; OperationStop.Request(operation);
                await Perform(async token => { await TelegramHost.SetEnabled(enabled); Show(enabled ? "Telegram enabled." : "Telegram stopped.", false); }, false, true);
            };
            Pane = S.Box(S.Card, 8, new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, new Thickness(0));
            timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            timer.Tick += async (o, e) => { Refresh(); if (busy == 0 && wizard.Visibility != Visibility.Visible && DateTimeOffset.UtcNow - lastView > TimeSpan.FromSeconds(30)) await Perform(RefreshConfig, false, false, true); };
            Pane.IsVisibleChanged += async (o, e) => { if (Pane.IsVisible) { timer.Start(); Refresh(); if (busy == 0) await Perform(RefreshConfig, false, false, true); } else timer.Stop(); };
            Pane.Unloaded += (o, e) => { try { timer.Stop(); password.Clear(); setupToken = null; OperationStop.Request(operation); } catch { } };
            fills.SelectionChanged += (o, e) => MarkDirty(); groupDetail.SelectionChanged += (o, e) => MarkDirty();
        }
        private void MarkDirty() { if (!binding) dirty = true; }
        private static string NotReadyText(TelegramSnapshot s)
        {
            if (s.Starting) return "Starting… (the bridge itself is independent)";
            if (s.Reason == "TELEGRAM_ERROR") return "Telegram could not start. The bridge and MCP are unaffected; see the bridge log. F5 or a NinjaTrader restart retries.";
            return "Bridge not running.";
        }
        private static string OperationText(string code)
        {
            if (code == "TELEGRAM_STARTING") return "Telegram is still starting. Try again in a few seconds.";
            if (code == "TELEGRAM_UNAVAILABLE") return "Telegram could not start. The bridge and MCP are unaffected; see the bridge log. F5 or a NinjaTrader restart retries.";
            if (code == "BRIDGE_NOT_RUNNING") return "The bridge is not running.";
            return "Telegram: " + code + ". Check program/token/destination or correct the settings. Nothing was repeated automatically.";
        }
        public void Refresh()
        {
            try
            {
                var s = TelegramHost.Snapshot(); toggle.Show(s.Enabled);
                state.Text = !s.Available ? NotReadyText(s) : StateText(s);
                if (s.Enabled && s.Status != null && s.Status.Stale(DateTimeOffset.UtcNow)) state.Text = "Not responding; showing the last reported status.";
                if (s.ForeignPid.HasValue) state.Text = "Running outside NinjaTrader (PID " + s.ForeignPid.Value + "). Close its window or remove its task. This window never stops it.";
                details.Text = s.Status == null ? "No current managed-process status." : (s.Status.BotUsername == null ? "Bot" : "@" + s.Status.BotUsername) + " · " + s.Status.Mode + " · bridge " + s.Status.Bridge + " · delivery " + s.Status.Delivery + "\nQueue " + s.Status.QueuedText + " text / " + s.Status.QueuedPictures + " pictures · last delivery " + (s.Status.LastSendOkAt.HasValue ? s.Status.LastSendOkAt.Value.ToLocalTime().ToString("t") : "not observed");
                program.Text = s.Location == null ? (s.Available ? "Detecting Node and notifier…" : s.Starting ? "Waiting for Telegram to start…" : "Program detection unavailable.") : "Node: " + (s.Location.NodePath ?? "not found") + " (" + s.Location.NodeSource + ")\nNotifier: " + (s.Location.MainPath ?? "not found") + " (" + s.Location.MainSource + ")";
                bool ai = s.Status != null ? s.Status.AiEnabled : config != null && config.Get("ai").GetBool("enabled");
                aiButton.Content = ai ? "Turn AI off" : "Turn AI on…";
                aiUsage.Text = s.Status == null ? "AI configuration " + (ai ? "ON" : "OFF") + ". Usage available while Telegram runs; subscription limits still apply."
                    : "Claude read-only · today " + s.Status.DailyTokens.ToString("0", CultureInfo.InvariantCulture) + " / " + s.Status.DailyCap.ToString("0", CultureInfo.InvariantCulture) + " tokens · month $" + s.Status.MonthlyUsd.ToString("0.000", CultureInfo.InvariantCulture) + " / $" + s.Status.MonthlyCap.ToString("0.00", CultureInfo.InvariantCulture) + " cost-equivalent (not a subscription bill).";
                UpdatePrivacy(); ConnectionText();
            }
            catch { Show("Telegram status unavailable. The bridge remains independent.", true); }
        }
        private async Task<JsonValue> Call(string command, JsonValue fields, CancellationToken token, Action<JsonValue> progress = null)
        {
            var result = await TelegramHost.RunMachine(command, fields, progress, token);
            token.ThrowIfCancellationRequested();
            if (!result.GetBool("ok")) throw new TelegramOperationException(result.GetString("error"));
            return result;
        }
        private async Task RefreshConfig(CancellationToken token)
        {
            lastView = DateTimeOffset.UtcNow;
            try
            {
                view = await Call("config-get", JsonValue.NewObject(), token); config = view.Get("config");
                if (!dirty && wizard.Visibility != Visibility.Visible) Bind();
                var phone = view.Get("phoneOverrides");
                overrides.Text = "Phone fill override: " + (phone.Get("fills").Kind == JsonKind.Null ? "none" : phone.GetString("fills") + " (wins over Fills above)") + "\nPhone mute until: " + (phone.Get("muteUntil").Kind == JsonKind.Null ? "not muted" : phone.GetString("muteUntil"));
                if (view.GetBool("dataDirLooksSynced")) overrides.Text += "\nWarning: this data folder appears to be synced by OneDrive; saved bot tokens may sync too.";
            }
            catch (TelegramOperationException ex) { if (ex.Code != "CONFIG_MISSING") throw; config = null; view = null; connection.Text = "Not set up yet. Use Set up / change."; }
            Refresh();
        }
        private void Bind()
        {
            if (config == null) return; binding = true;
            try
            {
                var n = config.Get("notify"); fills.SelectedItem = n.GetString("fills"); alerts.IsChecked = n.GetBool("alerts"); connections.IsChecked = n.GetBool("connection"); agentSwitch.IsChecked = n.GetBool("agentSwitch");
                foreach (var p in planStates) p.Value.IsChecked = n.Get("planStates").Items.Any(s => s.StringValue == p.Key);
                var a = config.Get("audience"); groupDetail.SelectedItem = a.GetString("groupDetail"); showAccount.IsChecked = a.GetBool("showAccount");
                pictures.IsChecked = config.Get("screenshot").GetBool("onFill"); groupPictures.IsChecked = config.Get("screenshot").GetBool("inGroup");
                heartbeat.Text = config.Get("heartbeatHours").NumberText; phoneCommands.IsChecked = config.Get("commands").GetBool("enabled");
                usersDraft = string.Join(", ", config.Get("allowedUserIds").Items.Select(id => id.NumberText)); idsHidden = false; users.Text = usersDraft; UpdatePrivacy();
            }
            finally { binding = false; }
        }
        private JsonValue UserIds()
        {
            var ids = JsonValue.NewArray(); var text = idsHidden ? usersDraft : users.Text;
            foreach (var raw in (text ?? "").Split(',')) { if (string.IsNullOrWhiteSpace(raw)) continue; var v = BridgeJson.Parse(raw.Trim()); if (v.Kind != JsonKind.Number) throw new TelegramOperationException("INVALID_REQUEST"); ids.Add(v); }
            return ids;
        }
        private JsonValue Choices()
        {
            var states = JsonValue.NewArray(); foreach (var p in planStates) if (p.Value.IsChecked == true) states.Add(JsonValue.String(p.Key));
            return JsonValue.NewObject().Add("notify", JsonValue.NewObject().Add("fills", JsonValue.String((string)fills.SelectedItem)).Add("alerts", JsonValue.Bool(alerts.IsChecked == true))
                .Add("connection", JsonValue.Bool(connections.IsChecked == true)).Add("agentSwitch", JsonValue.Bool(agentSwitch.IsChecked == true)).Add("planStates", states))
                .Add("audience", JsonValue.NewObject().Add("groupDetail", JsonValue.String((string)groupDetail.SelectedItem)).Add("showAccount", JsonValue.Bool(showAccount.IsChecked == true)))
                .Add("screenshot", JsonValue.NewObject().Add("onFill", JsonValue.Bool(pictures.IsChecked == true)).Add("inGroup", JsonValue.Bool(groupPictures.IsChecked == true)))
                .Add("heartbeatHours", BridgeJson.Parse(heartbeat.Text.Trim())).Add("commands", JsonValue.NewObject().Add("enabled", JsonValue.Bool(phoneCommands.IsChecked == true)));
        }
        private async Task Apply(bool clearOverride)
        {
            await Perform(async token =>
            {
                if (config == null) throw new TelegramOperationException("CONFIG_MISSING");
                var patch = clearOverride ? JsonValue.NewObject().Add("clearPhoneFillsOverride", JsonValue.Bool(true)) : Choices().Add("allowedUserIds", UserIds());
                await Call("config-set", JsonValue.NewObject().Add("patch", patch), token); if (!clearOverride) dirty = false; await RefreshConfig(token);
            }, true);
        }
        private async Task ToggleAi()
        {
            if (busy != 0) { Show("Cancel the current operation first.", false); return; }
            var s = TelegramHost.Snapshot(); bool on = !(s.Status != null ? s.Status.AiEnabled : config != null && config.Get("ai").GetBool("enabled"));
            if (on && MessageBox.Show("Enable read-only Claude subscription chat? Your Telegram text and selected bridge data go to Anthropic. No drafting, alerts, drawings or execution tools. Existing daily-token and monthly cost-equivalent settings remain local guards; subscription limits apply. No API-key fallback.", "Claude chat", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            await Perform(async token => { await Call("config-set", JsonValue.NewObject().Add("patch", JsonValue.NewObject().Add("ai", JsonValue.NewObject().Add("enabled", JsonValue.Bool(on)))).Add("acknowledged", JsonValue.Bool(on)), token); await RefreshConfig(token); }, true);
        }
        private void BeginSetup()
        {
            if (busy != 0) { Show("Cancel the current operation first.", false); return; }
            wizard.Visibility = Visibility.Visible; setupToken = null; captured = null; password.Clear(); captureText.Text = ""; targetText.Text = "";
            saveButton.Visibility = Visibility.Collapsed; audienceAcknowledged.IsChecked = false;
            if (config != null) mode.SelectedItem = config.GetString("mode");
            if (config != null && !dirty) Bind();
            Show("Choose private/group/topic, then verify the token. Settings below are the choices saved by step 6.", false);
            var data = TelegramHost.Snapshot().Directory;
            if (data != null && data.IndexOf("OneDrive", StringComparison.OrdinalIgnoreCase) >= 0) Show("Warning: this data folder may sync bot tokens to OneDrive. Review the private data location before saving.", true);
        }
        private async Task Capture()
        {
            if (busy != 0) return; setupToken = password.Password; password.Clear(); captured = null; saveButton.Visibility = Visibility.Collapsed;
            var chosenMode = (string)mode.SelectedItem;
            await Perform(async token =>
            {
                if (string.IsNullOrWhiteSpace(setupToken)) throw new TelegramOperationException("INVALID_REQUEST");
                var probe = await Call("probe-token", JsonValue.NewObject().Add("token", JsonValue.String(setupToken)), token); botName = probe.GetString("botUsername");
                var result = await Call("capture", JsonValue.NewObject().Add("token", JsonValue.String(setupToken)).Add("mode", JsonValue.String(chosenMode)), token, progress =>
                {
                    if (!Pane.Dispatcher.HasShutdownStarted) Pane.Dispatcher.BeginInvoke(new Action(() => { if (!token.IsCancellationRequested) captureText.Text = progress.GetString("instruction"); }));
                });
                captured = result;
                var list = UserIds(); var id = captured.Get("userId"); if (!list.Items.Any(v => v.NumberValue == id.NumberValue)) list.Add(id);
                binding = true; usersDraft = string.Join(", ", list.Items.Select(v => v.NumberText)); idsHidden = false; users.Text = usersDraft; binding = false; UpdatePrivacy();
                saveButton.Visibility = Visibility.Visible; audienceAcknowledged.IsChecked = false; ConnectionText();
                Show("4. Check the captured destination/user. 5. Review allowed IDs and settings below. 6. Confirm and save.", false);
            }, false);
            if (captured == null) setupToken = null;
        }
        private async Task SaveSetup()
        {
            await Perform(async token =>
            {
                if (captured == null || setupToken == null || audienceAcknowledged.IsChecked != true) { Show("Confirm the captured destination/user and audience first.", true); return; }
                var allowed = UserIds(); var capturedOwner = captured.Get("userId");
                if (!allowed.Items.Any(id => id.NumberValue == capturedOwner.NumberValue)) allowed.Add(capturedOwner);
                var result = await Call("save", JsonValue.NewObject().Add("token", JsonValue.String(setupToken)).Add("mode", captured.Get("mode"))
                    .Add("destination", JsonValue.NewObject().Add("chatId", captured.Get("chatId")).Add("threadId", captured.Get("threadId")))
                    .Add("allowedUserIds", allowed).Add("updateOffset", captured.Get("updateOffset")).Add("options", Choices()), token);
                if (!result.GetBool("testMessageSent")) throw new TelegramOperationException("PROTOCOL_FAILED");
                setupToken = null; captured = null; password.Clear(); wizard.Visibility = Visibility.Collapsed; dirty = false; await RefreshConfig(token);
                Show("Test message sent; setup saved. AI is OFF. Telegram returns to its previous ON/OFF state.", false);
            }, false);
        }
        private void CancelSetup() { setupToken = null; captured = null; password.Clear(); wizard.Visibility = Visibility.Collapsed; saveButton.Visibility = Visibility.Collapsed; OperationStop.Request(operation); }
        private string Id(JsonValue value) { return value.Kind == JsonKind.Null ? "none" : ScreenPrivacy.Hidden ? "••••" : value.NumberText; }
        private void ConnectionText()
        {
            if (config != null) connection.Text = (botName == null ? "Bot configured" : "@" + botName) + " · " + config.GetString("mode") + " · chat " + Id(config.Get("destination").Get("chatId")) + " · topic " + Id(config.Get("destination").Get("threadId")) + " · allowed users " + config.Get("allowedUserIds").Items.Count + (view != null && !view.GetBool("hasToken") ? " · token missing: run setup" : "");
            if (captured != null) targetText.Text = "Captured " + captured.GetString("mode") + " · chat " + Id(captured.Get("chatId")) + " · topic " + Id(captured.Get("threadId")) + " · user " + Id(captured.Get("userId")) + "\nMembers: " + (captured.Get("memberCount").Kind == JsonKind.Null ? "not available; check manually" : captured.Get("memberCount").NumberText);
        }
        private void UpdatePrivacy()
        {
            if (idsHidden == ScreenPrivacy.Hidden) return; binding = true;
            if (ScreenPrivacy.Hidden) { usersDraft = users.Text; users.Text = "•••• (IDs hidden)"; users.IsReadOnly = true; idsHidden = true; }
            else { users.Text = usersDraft; users.IsReadOnly = false; idsHidden = false; }
            binding = false;
        }
        private async Task Perform(Func<CancellationToken, Task> action, bool saved, bool force = false, bool silent = false)
        {
            if (busy != 0 && !force) { if (!silent) Show("Another Telegram operation is in progress; Cancel is available.", false); return; }
            var source = new CancellationTokenSource(); operation = source; busy++;
            if (!silent) Show("Working… Cancel is available.", false);
            try { await action(source.Token); if (saved) Show("Saved. Telegram returns to its previous ON/OFF state.", false); }
            catch (OperationCanceledException) { if (!silent) Show("Cancelled. Reload settings to check whether a save completed. Previous Telegram ON/OFF state is restored.", false); }
            catch (TelegramOperationException ex) { if (!silent) Show(OperationText(ex.Code), true); }
            catch { if (!silent) Show("Telegram operation failed. Check program paths and numeric settings privately.", true); }
            finally { busy--; if (ReferenceEquals(operation, source)) operation = null; source.Dispose(); Refresh(); }
        }
        private async Task Browse(bool node)
        {
            var dialog = new OpenFileDialog { Title = node ? "Choose Node 20+ (node.exe)" : "Choose this build's dist/telegram/main.js", Filter = node ? "Node executable|node.exe" : "Telegram entry point|main.js", CheckFileExists = true };
            if (dialog.ShowDialog() == true) await Perform(async token => await TelegramHost.SetPaths(node ? dialog.FileName : null, node ? null : dialog.FileName), true);
        }
        private TextBlock Text(string value) { var t = S.Label(value, S.Sub, 12); t.Margin = new Thickness(12, 4, 12, 6); t.TextWrapping = TextWrapping.Wrap; t.TextTrimming = TextTrimming.None; root.Children.Add(t); return t; }
        private void Section(string title) { var t = Text(title); t.FontWeight = FontWeights.SemiBold; t.Foreground = S.Text; t.Margin = new Thickness(12, 14, 12, 4); }
        private TextBlock WizardText(string value) { var t = S.Label(value, S.Sub, 12); t.TextWrapping = TextWrapping.Wrap; t.TextTrimming = TextTrimming.None; t.Margin = new Thickness(0, 4, 0, 4); wizard.Children.Add(t); return t; }
        private WrapPanel Buttons() { var row = new WrapPanel { Margin = new Thickness(12, 4, 12, 4) }; root.Children.Add(row); return row; }
        private Button AddButton(Panel p, string text, Action action) { return AddButton(p, text, () => { action(); return Task.CompletedTask; }); }
        private Button AddButton(Panel p, string text, Func<Task> action) { var b = S.FlatButton(text); b.Margin = new Thickness(0, 0, 6, 6); b.Click += async (o, e) => { try { await action(); } catch { Show("Telegram control unavailable.", true); } }; p.Children.Add(b); return b; }
        private static string StateText(TelegramSnapshot s)
        {
            switch (s.Reason)
            {
                case "TOKEN_REJECTED": return "Token rejected. Use Set up / change to replace it.";
                case "DESTINATION_UNAVAILABLE": return "Destination unavailable. Check the bot's chat/topic permissions.";
                case "CHAT_MIGRATED": return "Chat moved. Set up its new destination.";
                case "CONFIG_INVALID": return "Not set up, or configuration needs private repair.";
                case "NODE_MISSING": return "Node not found. Use Browse Node.";
                case "NODE_20_REQUIRED": return "Node 20 or newer is required.";
                case "NOTIFIER_MISSING": return "Notifier not found. Build it and choose main.js with Browse.";
                case "UPDATE_NEEDED": return "Program versions differ. Build/install a matching notifier.";
                case "PROBE_FAILED": return "Program validation failed. Check the selected files.";
                case "RESTART_LIMIT": return "Stopped after repeated failures. Repair the cause, then Retry start.";
                case "NOT_RESPONDING": return "Not responding. OFF remains available.";
                case "SETTINGS_INVALID": return "Window settings were unreadable. Telegram defaults to OFF.";
                case "TELEGRAM_ERROR": return "Telegram unavailable. Other bridge functions remain independent.";
            }
            if (s.NextStart.HasValue && s.Reason != null) return "Retry scheduled in " + Math.Max(0, Math.Ceiling((s.NextStart.Value - DateTimeOffset.UtcNow).TotalSeconds)).ToString("0", CultureInfo.InvariantCulture) + " seconds.";
            return s.State.ToString();
        }
        private ComboBox Choice(Panel p, string title, string[] values) { var row = new StackPanel { Margin = new Thickness(12, 4, 12, 4) }; row.Children.Add(S.Label(title, S.Text, 12)); var box = new ComboBox { Width = 180, HorizontalAlignment = HorizontalAlignment.Left, ItemsSource = values, SelectedIndex = 0 }; row.Children.Add(box); p.Children.Add(row); return box; }
        private CheckBox Check(string title, bool on) { var b = new CheckBox { Content = title, Foreground = S.Text, IsChecked = on, Margin = new Thickness(12, 4, 12, 4) }; b.Click += (o, e) => MarkDirty(); root.Children.Add(b); return b; }
        private TextBox Field(string title, string value) { Text(title); var b = new TextBox { Text = value, Background = S.Ink, Foreground = S.Text, CaretBrush = S.Text, BorderBrush = S.Line2, Margin = new Thickness(12, 0, 12, 6), Padding = new Thickness(4), MaxLength = 3000 }; b.TextChanged += (o, e) => MarkDirty(); root.Children.Add(b); return b; }
        private void Show(string text, bool error) { message.Text = text; message.Foreground = error ? S.Err : S.Sub; }
    }
}
