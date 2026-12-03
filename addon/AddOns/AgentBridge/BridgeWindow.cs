using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;
using AgentBridge.Core.Config;
using NinjaTrader.Gui.Tools;
using S = NinjaTrader.NinjaScript.AddOns.AgentBridge.BridgeWindowStyle;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    /// <summary>
    /// One line per bridge request, for the window's Activity tab (T-038). Method, path, status, ms and the
    /// X-NT8Bridge-Tool label only: no bodies, no query values, never the token (API.md §7). Thread-safe, last 2000.
    /// </summary>
    internal static class ActivityLog
    {
        public const int Capacity = 2000;

        internal sealed class Entry
        {
            public long Seq;
            public DateTime Local;
            public string Level;   // READ | AGENT | BRIDGE | WARN | ERROR
            public string Message;
        }

        private static readonly object Gate = new object();
        private static readonly LinkedList<Entry> Lines = new LinkedList<Entry>();
        private static long seq;
        private static DateTime lastCallUtc;

        /// <summary>Called by BridgeHost for every request that reached the router.</summary>
        public static void Request(string method, string path, int status, long ms, string tool, string profile = null)
        {
            string level = status >= 500 ? "ERROR" : status >= 400 ? "WARN" : method == "GET" ? "READ" : "AGENT";
            string label = string.IsNullOrWhiteSpace(tool) ? "" : Clip(tool.Trim(), 40) + "  ";
            string who = string.IsNullOrEmpty(profile) || profile == "standard" ? "" : "  [" + Clip(profile, 12) + "]";   // the observer or trader profile, so the lines can be told apart
            Add(level, label + method + " " + path + "  " + status + "  " + ms + " ms" + who);
            lock (Gate) lastCallUtc = DateTime.UtcNow;
        }

        public static void Add(string level, string message)
        {
            lock (Gate)
            {
                Lines.AddLast(new Entry { Seq = ++seq, Local = DateTime.Now, Level = level, Message = message });
                while (Lines.Count > Capacity) Lines.RemoveFirst();
            }
        }

        public static List<Entry> After(long afterSeq)
        {
            lock (Gate) return Lines.Where(e => e.Seq > afterSeq).ToList();
        }

        /// <summary>UTC time of the last request, or DateTime.MinValue if none since NinjaTrader started.</summary>
        public static DateTime LastCallUtc { get { lock (Gate) return lastCallUtc; } }

        private static string Clip(string s, int max) { return s.Length <= max ? s : s.Substring(0, max); }
    }

    /// <summary>
    /// The window's eye (D-042, T-123): while on, account names and dollar amounts show as asterisks in every Agent
    /// Bridge window (plan cards, Risk list, Activity). On screen only: the agent still receives every value.
    /// UI thread only.
    /// </summary>
    internal static class ScreenPrivacy
    {
        private static List<string> accounts = new List<string>();

        public static bool Hidden { get; private set; }

        public static void Set(bool hidden)
        {
            Hidden = hidden;
            if (hidden) RefreshAccounts();
        }

        /// <summary>NinjaTrader's account names (names only), cached so masking 2000 Activity lines does not lock each time.</summary>
        public static void RefreshAccounts()
        {
            try
            {
                var all = global::NinjaTrader.Cbi.Account.All;
                lock (all) accounts = all.Where(a => a != null && a.Name != null).Select(a => a.Name).ToList();   // locking the collection is inferred
            }
            catch (Exception ex)
            {
                BridgeLog.Error("privacy accounts: " + ex.GetType().Name);
            }
        }

        /// <summary>The text as it should be shown: unchanged while the eye is off.</summary>
        public static string Show(string text, params string[] moreAccounts)
        {
            if (!Hidden) return text;
            return global::AgentBridge.Core.Redaction.ScreenMask.Text(text, moreAccounts == null ? accounts : accounts.Concat(moreAccounts));
        }
    }

    /// <summary>
    /// Control Center > New > Agent Bridge (T-038; mockup design/mockups/bridge-window.html, D-010). Tiles (Agent,
    /// Charts, Plans), the Controls tab (the Agent and Plans switches, D-039, and Settings > Risk, D-041), the Activity
    /// log and the Connection tab; Plans and Settings queue arrive in phases 4 and 3.
    /// Never shows the access key. Saved and restored with the workspace (IWorkspacePersistence).
    /// </summary>
    public class BridgeWindow : NTWindow, IWorkspacePersistence
    {
        private const int AgentIdleMinutes = 20;
        private static readonly string[] TabNames = { "Controls", "Settings", "Plans", "Alerts", "Telegram", "Activity", "Settings queue", "Connection" };
        /// <summary>The tabs before Controls existed; old workspaces stored an index into this list.</summary>
        private static readonly string[] OldTabNames = { "Plans", "Activity", "Settings queue", "Connection" };

        private readonly DispatcherTimer logTimer;
        private readonly DispatcherTimer tileTimer;
        private readonly DispatcherTimer kazeTimer;

        // Kaze (T-101, D-049): a picture of the state, never a control that acts.
        private KazeView kaze;
        private TextBlock kazeWho, kazeSay;
        private long kazeFills;
        private int kazePreview = -1;   // right-click cycles the nine moments for the owner's walk-through; -1 = live
        private readonly StackPanel logLines = new StackPanel();
        private readonly ScrollViewer logScroll;
        private readonly List<Button> tabButtons = new List<Button>();
        private readonly List<UIElement> panes = new List<UIElement>();
        private readonly List<Button> filterButtons = new List<Button>();
        private readonly List<ActivityLog.Entry> shown = new List<ActivityLog.Entry>();
        private long lastSeq;
        private string filter = "all";
        private int tab = Array.IndexOf(TabNames, "Activity");
        private bool refreshing;
        private Button eyeButton;
        private bool? eyeApplied;   // the ScreenPrivacy state this window last drew

        private Border agentDot, chartsDot;
        private TextBlock agentValue, agentSub, chartsValue, chartsSub, plansSub, plansValue;
        private Border plansDot;
        private readonly PlanCards planCards = new PlanCards();
        private readonly AlertList alertList = new AlertList();
        private readonly SettingsQueue settingsQueue = new SettingsQueue();   // T-059
        private TextBlock listening, sessionPath, limits;
        private Border agentSwitchDot, plansSwitchDot;
        private TextBlock agentSwitchText, plansSwitchText, switchMessage, riskMessage;
        private PillToggle agentToggle, plansToggle, ordersToggle, manageToggle, floatToggle;
        private Border floatSwitchDot;
        private TextBlock floatSwitchText;
        private PillToggle popupToggle, planBubbleToggle;   // D-056
        private Border popupSwitchDot, planBubbleSwitchDot;
        private TextBlock popupSwitchText, planBubbleSwitchText;
        private Border ordersSwitchDot, manageSwitchDot;
        private TextBlock ordersSwitchText, manageSwitchText;
        private Border plansLock;
        private FrameworkElement plansLeft;
        private bool? plansLockShown;
        private readonly StackPanel riskRows = new StackPanel();
        private readonly Dictionary<string, TextBlock> riskState = new Dictionary<string, TextBlock>(StringComparer.Ordinal);
        private readonly Dictionary<string, PillToggle> riskToggle = new Dictionary<string, PillToggle>(StringComparer.Ordinal);
        private ComboBox riskAdd;
        private TextBlock riskAddHidden;   // replaces the drop list while the eye is on (no greyed-out control, D-043)
        private bool fillingRiskAdd;
        /// <summary>Accounts added from the drop list whose box is still empty (nothing saved for them yet).</summary>
        private readonly List<string> riskPending = new List<string>();

        public BridgeWindow()
        {
            Caption = "NT8 Agent Bridge   v" + global::AgentBridge.Core.BridgeInfo.BridgeVersion;
            Width = 780;
            Height = 680;
            logScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = logLines };
            Content = Build();
            SelectTab(tab);
            SelectFilter(filter);

            logTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Background, (o, e) => PullLog(), Dispatcher);
            tileTimer = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (o, e) => RefreshTiles(), Dispatcher);
            kazeTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (o, e) => RefreshKaze(), Dispatcher);
            if (kaze == null) kazeTimer.Stop();
            Loaded += (o, e) =>
            {
                if (WorkspaceOptions == null) WorkspaceOptions = new WorkspaceOptions("AgentBridge-" + Guid.NewGuid().ToString("N"), this);
                PullLog();
                RefreshTiles();
                BuildRiskRows();
                RefreshKaze();
                KazeMotion();
            };
            StateChanged += (o, e) => KazeMotion();
            IsVisibleChanged += (o, e) => KazeMotion();
            Closed += (o, e) => { logTimer.Stop(); tileTimer.Stop(); kazeTimer.Stop(); if (kaze != null) kaze.SetMotion(false); };
        }

        // ---- layout ----

        private UIElement Build()
        {
            var root = new DockPanel { Background = S.Ink, Margin = new Thickness(0), LastChildFill = true };
            var inner = new DockPanel { Margin = new Thickness(14, 14, 14, 12), LastChildFill = true };
            root.Children.Add(inner);

            // A grid, not a docked row: the eye's column ends exactly where the tiles card ends (owner, 2026-09-28).
            var header = new Grid { Margin = new Thickness(0, 0, 0, 10), HorizontalAlignment = HorizontalAlignment.Stretch };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });   // Kaze (T-101)
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });   // the eye
            header.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            header.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var title = S.Label("Agent Bridge", S.Text, 16, true);
            header.Children.Add(title);
            eyeButton = S.IconButton(EyeGlyph(), "");
            eyeButton.Click += (o, e) => ToggleEye();
            ShowEye();
            eyeButton.HorizontalAlignment = HorizontalAlignment.Right;
            eyeButton.VerticalAlignment = VerticalAlignment.Top;
            eyeButton.Margin = new Thickness(8, 0, -6, 0);   // the button's 6 px padding: the glyph lines up with the card edge
            Grid.SetColumn(eyeButton, 2);
            header.Children.Add(eyeButton);
            var tag = S.Label("Lets an AI agent read your charts, draw, change settings and draft plans. It never places, changes or cancels an order. Plans run only after you arm them here.", S.Muted, 11);
            tag.TextWrapping = TextWrapping.Wrap;
            tag.TextTrimming = TextTrimming.None;
            Grid.SetRow(tag, 1);
            header.Children.Add(tag);
            var agent = BuildKaze();
            if (agent != null)
            {
                Grid.SetColumn(agent, 1);
                Grid.SetRowSpan(agent, 2);
                header.Children.Add(agent);
            }
            DockPanel.SetDock(header, Dock.Top);
            inner.Children.Add(header);

            var tiles = new UniformGridLite(3, 8);
            tiles.Add(Tile("Agent", out agentDot, out agentValue, out agentSub));
            tiles.Add(Tile("Charts", out chartsDot, out chartsValue, out chartsSub));
            tiles.Add(Tile("Plans", out plansDot, out plansValue, out plansSub));
            plansValue.Text = "0 armed · 0 drafts";
            var tilesCard = S.Box(S.Card, 8, tiles.Panel, new Thickness(12));
            tilesCard.Margin = new Thickness(0, 0, 0, 10);
            DockPanel.SetDock(tilesCard, Dock.Top);
            inner.Children.Add(tilesCard);

            var strip = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var name in TabNames) strip.Children.Add(TabButton(name, tabButtons.Count));
            var stripBorder = new Border { BorderBrush = S.Line, BorderThickness = new Thickness(0, 0, 0, 1), Child = strip, Margin = new Thickness(0, 0, 0, 8) };
            DockPanel.SetDock(stripBorder, Dock.Top);
            inner.Children.Add(stripBorder);

            var paneHost = new Grid();
            panes.Add(ControlsPane());
            tradeSettings = new TradeSettingsPane(DailyLossPanel());
            panes.Add(tradeSettings.Pane);   // T-142, D-060/D-061, D-066 (ceiling), D-068 (daily-loss limit and guard)
            panes.Add(planCards.Pane);   // T-077
            panes.Add(alertList.Pane);   // T-093 plan issue
            try { telegram = new TelegramPane(); panes.Add(telegram.Pane); }
            catch (Exception ex) { BridgeLog.Error("Telegram pane: " + ex.GetType().Name); panes.Add(S.Label("Telegram unavailable. Other tabs remain available.", S.Sub)); }
            panes.Add(ActivityPane());
            panes.Add(settingsQueue.Pane);   // T-059
            panes.Add(ConnectionPane());
            foreach (var p in panes) paneHost.Children.Add(p);
            inner.Children.Add(paneHost);
            return root;
        }

        private static UIElement Tile(string label, out Border dot, out TextBlock value, out TextBlock sub)
        {
            var sp = new StackPanel();
            var head = new StackPanel { Orientation = Orientation.Horizontal };
            dot = S.Dot(S.Neutral);
            head.Children.Add(dot);
            head.Children.Add(S.Caps(label));
            sp.Children.Add(head);
            value = S.Label("…", S.Text, 15, true);
            value.Margin = new Thickness(0, 2, 0, 0);
            sp.Children.Add(value);
            sub = S.Label("", S.Sub, 11);
            sp.Children.Add(sub);
            return S.Box(S.Ink, 6, sp, new Thickness(10, 8, 10, 8));
        }

        private Button TabButton(string name, int index)
        {
            var text = S.Label(name, S.Sub);
            var b = new Button
            {
                Content = new Border { Padding = new Thickness(14, 7, 14, 8), BorderThickness = new Thickness(0, 0, 0, 2), BorderBrush = S.Transparent, Background = S.Transparent, Child = text },
                Template = S.BareTemplate(), Cursor = System.Windows.Input.Cursors.Hand, Focusable = false,
            };
            b.Click += (o, e) => SelectTab(index);
            tabButtons.Add(b);
            return b;
        }

        private TradeSettingsPane tradeSettings;
        private TelegramPane telegram;

        private void SelectTab(int index)
        {
            if (tradeSettings != null && index >= 0 && index < TabNames.Length && TabNames[index] == "Settings") tradeSettings.Refresh();
            if (telegram != null && index >= 0 && index < TabNames.Length && TabNames[index] == "Telegram") telegram.Refresh();
            tab = index;
            for (int i = 0; i < tabButtons.Count; i++)
            {
                var border = (Border)tabButtons[i].Content;
                border.BorderBrush = i == index ? S.Blue : S.Transparent;
                ((TextBlock)border.Child).Foreground = i == index ? S.White : S.Sub;
            }
            for (int i = 0; i < panes.Count; i++) panes[i].Visibility = i == index ? Visibility.Visible : Visibility.Collapsed;
        }

        private UIElement ActivityPane()
        {
            var tools = new DockPanel { Margin = new Thickness(10, 8, 10, 8), LastChildFill = false };
            var fil = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var f in new[] { "Actions", "Warnings", "All" }) fil.Children.Add(FilterButton(f));
            var filBox = new Border { BorderBrush = S.Line2, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Child = fil };
            tools.Children.Add(filBox);
            var clear = S.FlatButton("Clear", true);
            clear.Click += (o, e) => { shown.Clear(); logLines.Children.Clear(); };
            DockPanel.SetDock(clear, Dock.Right);
            tools.Children.Add(clear);

            var dock = new DockPanel();
            var toolsBorder = new Border { BorderBrush = S.Line, BorderThickness = new Thickness(0, 0, 0, 1), Child = tools };
            DockPanel.SetDock(toolsBorder, Dock.Top);
            dock.Children.Add(toolsBorder);
            var foot = S.Label("Every call the agent makes, as it happens. READ = it looked; AGENT = it changed something; BRIDGE = the bridge itself; WARN / ERROR = refused.", S.Muted, 11);
            foot.Margin = new Thickness(10, 7, 10, 7);
            var footBorder = new Border { BorderBrush = S.Line, BorderThickness = new Thickness(0, 1, 0, 0), Child = foot };
            DockPanel.SetDock(footBorder, Dock.Bottom);
            dock.Children.Add(footBorder);
            dock.Children.Add(logScroll);
            return S.Box(S.Card, 8, dock, new Thickness(0));
        }

        private Button FilterButton(string name)
        {
            var text = S.Label(name, S.Sub);
            var b = new Button
            {
                Content = new Border { Padding = new Thickness(11, 4, 11, 4), Background = S.Transparent, Child = text },
                Template = S.BareTemplate(), Cursor = System.Windows.Input.Cursors.Hand, Focusable = false, Tag = name.ToLowerInvariant(),
            };
            b.Click += (o, e) => { SelectFilter((string)b.Tag); Redraw(); };
            filterButtons.Add(b);
            return b;
        }

        private void SelectFilter(string f)
        {
            filter = f;
            foreach (var b in filterButtons)
            {
                var border = (Border)b.Content;
                bool on = (string)b.Tag == f;
                border.Background = on ? S.FilterOn : S.Transparent;
                ((TextBlock)border.Child).Foreground = on ? S.Text : S.Sub;
            }
        }

        // ---- eye (D-042, T-123) ----

        private static string EyeGlyph() { return ScreenPrivacy.Hidden ? S.GlyphHide : S.GlyphView; }

        private void ShowEye()
        {
            var glyph = (TextBlock)((Border)eyeButton.Content).Child;
            glyph.Text = EyeGlyph();
            glyph.FontSize = 15;
            glyph.Margin = new Thickness(0);
            glyph.Foreground = ScreenPrivacy.Hidden ? S.Amber : S.Sub;
            eyeButton.ToolTip = ScreenPrivacy.Hidden
                ? "Account names and dollar amounts are hidden on screen. Click to show them."
                : "Hide account names and dollar amounts on screen (for screenshots and screen shares). The agent still sees them.";
        }

        private void ToggleEye()
        {
            System.Windows.Input.Keyboard.ClearFocus();   // a limit being typed is saved before its box is masked
            ScreenPrivacy.Set(!ScreenPrivacy.Hidden);
            ApplyEye();
        }

        /// <summary>Redraws everything that can show a name or an amount. Other open windows follow at their next refresh.</summary>
        private void ApplyEye()
        {
            eyeApplied = ScreenPrivacy.Hidden;
            ShowEye();
            ShowRisk("", false);
            BuildRiskRows();
            planCards.Refresh(true);
            alertList.Refresh(true);
            Redraw();
        }

        // ---- controls (D-039, D-041, D-043) ----

        private UIElement ControlsPane()
        {
            var sp = new StackPanel();
            agentToggle = new PillToggle();
            agentToggle.Button.Click += (o, e) => ToggleAgent();
            FrameworkElement agentLeft;
            agentSwitchText = SwitchRow(sp, "Agent", "Master switch. Off: the AI and NinjaTrader do not talk at all (nothing is read or changed) and Plans go off too. The agent can switch it off when you ask; only you switch it on, here.", agentToggle.Button, out agentSwitchDot, out agentLeft);

            // Plans: while the Agent is off the row is dimmed and a lock chip replaces the pill, so there is no button
            // that cannot be used (D-043). The core still refuses Plans on while the Agent is off (D-039).
            plansToggle = new PillToggle();
            plansToggle.Button.Click += (o, e) => TogglePlans();
            plansLock = S.LockChip("Agent off");
            plansLock.Visibility = Visibility.Collapsed;
            plansLock.ToolTip = "Switch the Agent on first: Plans cannot run while the Agent is off.";
            var plansHolder = new Grid();
            plansHolder.Children.Add(plansToggle.Button);
            plansHolder.Children.Add(plansLock);
            plansSwitchText = SwitchRow(sp, "Plans", "Execution switch. Off: every armed plan is disarmed and none can be armed. The agent can still read, draw, draft and set alerts. Plans that already triggered keep their stop.", plansHolder, out plansSwitchDot, out plansLeft);

            // D-050, D-063: what a triggered plan does. Dry run by default; on sends real orders, on any account.
            ordersToggle = new PillToggle();
            ordersToggle.Button.Click += (o, e) => ToggleOrdersSim();
            FrameworkElement ordersLeft;
            ordersSwitchText = SwitchRow(sp, "Plan orders", "Off (dry run): a plan that triggers only logs what it would do, and the agent's direct order tools (enter, add, trim, close, cancel, move a stop) refuse. On: a triggered plan sends the entry and its stop, and those tools work, on any account (Sim, Playback or live). Only you switch it, here.", ordersToggle.Button, out ordersSwitchDot, out ordersLeft);
            manageToggle = new PillToggle();
            manageToggle.Button.Click += (o, e) => ToggleManageSim();
            FrameworkElement manageLeft;
            floatToggle = new PillToggle();
            floatToggle.Button.Click += (o, e) => { KazeFloat.SetOn(!KazeFloat.IsOn); RefreshControls(); };
            FrameworkElement floatLeft;
            floatSwitchText = SwitchRow(sp, "Kaze on screen", "Kaze floats on top of your screen, so you see what the agent is doing with this window closed. Drag him anywhere; right-click him for size, the speech bubble or to hide him. A picture only: he never does anything.", floatToggle.Button, out floatSwitchDot, out floatLeft);
            // D-056: how a new plan from the agent is announced (window-only settings; nothing here arms a plan).
            popupToggle = new PillToggle();
            popupToggle.Button.Click += (o, e) => { PlanPopup.SetPopup(!PlanPopup.PopupOn); RefreshControls(); };
            FrameworkElement popupLeft;
            popupSwitchText = SwitchRow(sp, "New-plan pop-up", "When the agent drafts or changes a plan, a small window shows what it does with Approve, Reject and Later. It never takes the focus and never approves by itself; Approve asks once more.", popupToggle.Button, out popupSwitchDot, out popupLeft);
            planBubbleToggle = new PillToggle();
            planBubbleToggle.Button.Click += (o, e) => { PlanPopup.SetKazeBubble(!PlanPopup.KazeBubbleOn); RefreshControls(); };
            FrameworkElement planBubbleLeft;
            planBubbleSwitchText = SwitchRow(sp, "New-plan bubble (Kaze)", "The floating Kaze says \"New plan\" in his bubble for 30 seconds; click the bubble to open the plan pop-up.", planBubbleToggle.Button, out planBubbleSwitchDot, out planBubbleLeft);
            manageSwitchText = SwitchRow(sp, "Trade management", "Off (dry run): a management plan only logs the stop moves and exits it would make. On: it moves stops and scales out, on any account.", manageToggle.Button, out manageSwitchDot, out manageLeft);

            switchMessage = S.Label("", S.Err, 11.5);
            switchMessage.Margin = new Thickness(12, 6, 12, 6);
            switchMessage.TextWrapping = TextWrapping.Wrap;
            switchMessage.TextTrimming = TextTrimming.None;
            switchMessage.Visibility = Visibility.Collapsed;
            sp.Children.Add(switchMessage);


            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = sp };
            return S.Box(S.Card, 8, scroll, new Thickness(0));
        }

        /// <summary>
        /// The daily-loss section of the Settings tab (D-068, owner answer A-13): one row per account that has a limit, with its limit box and
        /// its guard switch, and a drop list to add an account. Window only: no route changes a limit or a switch.
        /// </summary>
        private UIElement DailyLossPanel()
        {
            // Risk (D-041, D-068): per account a limit and an on/off switch, plus a drop list to add one. It lives in the Settings tab (DailyLossPanel).
            var risk = new StackPanel { Margin = new Thickness(12, 12, 12, 12) };
            var head = new StackPanel { Orientation = Orientation.Horizontal };
            head.Children.Add(S.Label("Daily loss guard · limit per account (USD)", S.Text, 12.5, true));
            var notActive = S.Chip("WATCHED");
            notActive.Margin = new Thickness(8, 0, 0, 0);
            notActive.ToolTip = "Watched every second while the guard is on for the account (T-120). When the loss reaches the limit the account is blocked until the next session, its plans are disarmed, every working order is cancelled and every position is closed, on any account. Turn the guard off and none of it happens.";
            head.Children.Add(notActive);
            var info = S.Glyph(S.GlyphInfo, S.Muted, 12);
            info.Margin = new Thickness(8, 0, 0, 0);
            info.Background = S.Transparent;
            info.ToolTip = "Realized + unrealized P&L together for the session (18:00-16:00 New York). Once it reaches the limit the account is blocked until the next session and everything on it is closed.";
            head.Children.Add(info);
            risk.Children.Add(head);
            var how = S.Label("Each account has a limit and a switch. Off: the guard does nothing for that account and trading needs no limit at all (the limit you typed is kept). On: realized + unrealized for the session (18:00-16:00 New York); at the limit the account is blocked until the next session, its plans are disarmed, every working order is cancelled and every position is closed, whatever kind of account it is. Turning it off lifts a block at once. A backup to your own stops. An account not listed has no guard.", S.Sub, 11.5);
            how.TextWrapping = TextWrapping.Wrap;
            how.TextTrimming = TextTrimming.None;
            how.Margin = new Thickness(0, 3, 0, 0);
            risk.Children.Add(how);
            riskRows.Margin = new Thickness(0, 8, 0, 6);
            risk.Children.Add(riskRows);
            riskAdd = new ComboBox { Width = 220, HorizontalAlignment = HorizontalAlignment.Left, FontFamily = S.Ui, FontSize = 12 };
            riskAdd.DropDownOpened += (o, e) => FillRiskAdd();
            riskAdd.SelectionChanged += (o, e) => OnRiskAddPicked();
            risk.Children.Add(riskAdd);
            riskAddHidden = S.Label("Names hidden. Click the eye at the top to add or change a limit.", S.Muted, 11.5);
            riskAddHidden.Visibility = Visibility.Collapsed;
            risk.Children.Add(riskAddHidden);
            riskMessage = S.Label("", S.Sub, 11.5);
            riskMessage.Margin = new Thickness(0, 6, 0, 0);
            riskMessage.TextWrapping = TextWrapping.Wrap;
            riskMessage.TextTrimming = TextTrimming.None;
            risk.Children.Add(riskMessage);
            return risk;
        }

        /// <summary>One switch row: dot, title, state line and note on the left, the switch on the right.</summary>
        private static TextBlock SwitchRow(Panel parent, string title, string note, UIElement control, out Border dot, out FrameworkElement leftPanel)
        {
            var row = new DockPanel { Margin = new Thickness(12, 11, 12, 11), LastChildFill = true };
            var holder = new ContentControl { Content = control, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 4, 0) };
            DockPanel.SetDock(holder, Dock.Right);
            row.Children.Add(holder);
            var left = new StackPanel();
            var head = new StackPanel { Orientation = Orientation.Horizontal };
            dot = S.Dot(S.Neutral);
            head.Children.Add(dot);
            head.Children.Add(S.Label(title, S.Text, 12, true));
            left.Children.Add(head);
            var state = S.Label("…", S.Text, 12);
            left.Children.Add(state);
            var n = S.Label(note, S.Sub, 11.5);
            n.TextWrapping = TextWrapping.Wrap;
            n.TextTrimming = TextTrimming.None;
            left.Children.Add(n);
            row.Children.Add(left);
            parent.Children.Add(new Border { BorderBrush = S.Line, BorderThickness = new Thickness(0, 0, 0, 1), Child = row });
            leftPanel = left;
            return state;
        }

        private void ToggleAgent()
        {
            var sw = SwitchesOrNull();
            if (sw == null) return;
            ShowSwitchMessage(null);
            if (sw.AgentOn)
            {
                sw.PauseAgent("window");
                ActivityLog.Add("BRIDGE", "You switched the Agent OFF (Plans off too).");
            }
            else
            {
                sw.ResumeAgent();
                ActivityLog.Add("BRIDGE", "You switched the Agent ON. Plans stay off until you switch them on.");
            }
            RefreshControls();
            RefreshAgent(AgentBridgeAddOn.CurrentHost);
        }

        private void TogglePlans()
        {
            var sw = SwitchesOrNull();
            if (sw == null) return;
            ShowSwitchMessage(null);
            if (sw.PlansOn)
            {
                sw.TurnPlansOff("window");
                ActivityLog.Add("BRIDGE", "You switched Plans OFF.");
            }
            else
            {
                try
                {
                    sw.TurnPlansOn();
                    ActivityLog.Add("BRIDGE", "You switched Plans ON.");
                }
                catch (InvalidOperationException ex)
                {
                    ShowSwitchMessage(ex.Message);   // the lock should prevent this; the core check still answers
                }
            }
            RefreshControls();
        }

        /// <summary>T-120, D-068: each Risk row shows its guard switch and the room left, "blocked" or "P&amp;L unknown" (amounts masked by the eye); "OFF" when the guard is off.</summary>
        private void RefreshRiskState()
        {
            var host = AgentBridgeAddOn.CurrentHost;
            foreach (var kv in riskState)
            {
                bool on = host != null && host.Risk != null && host.Risk.GuardOn(kv.Key);
                PillToggle pill;
                if (riskToggle.TryGetValue(kv.Key, out pill)) pill.Show(on);
                var st = DailyLossWatch.StatusFor(kv.Key);
                if (!on) { kv.Value.Text = host != null && host.Risk != null && host.Risk.LimitFor(kv.Key).HasValue ? "OFF · nothing is watched" : ""; kv.Value.Foreground = S.Muted; continue; }
                if (st == null || !st.LimitUsd.HasValue) { kv.Value.Text = ""; continue; }
                if (st.Blocked) { kv.Value.Text = "BLOCKED until 18:00 New York"; kv.Value.Foreground = S.Err; continue; }
                if (st.Unknown) { kv.Value.Text = "P&L cannot be read: entries refused"; kv.Value.Foreground = S.Amber; continue; }
                kv.Value.Foreground = S.Sub;
                kv.Value.Text = st.RoomUsd.HasValue ? ScreenPrivacy.Show("room $" + st.RoomUsd.Value.ToString("0.##", CultureInfo.InvariantCulture)) : "";
            }
        }

        private void ToggleOrdersSim()
        {
            var sw = SwitchesOrNull();
            if (sw == null) return;
            bool on = !sw.OrdersSim;
            sw.SetOrdersSim(on);
            ActivityLog.Add("BRIDGE", on ? "You switched plan orders ON: a plan that triggers sends real orders, and the agent's order tools work, on any account." : "You switched plan orders to DRY RUN: nothing is sent.");
            RefreshControls();
        }

        private void ToggleManageSim()
        {
            var sw = SwitchesOrNull();
            if (sw == null) return;
            bool on = !sw.ManageSim;
            sw.SetManageSim(on);
            ActivityLog.Add("BRIDGE", on ? "You switched trade management ON: management plans move stops and scale out, on any account." : "You switched trade management to DRY RUN: nothing is changed.");
            RefreshControls();
        }

        private void ShowSwitchMessage(string text)
        {
            switchMessage.Text = text ?? "";
            switchMessage.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        }

        private static global::AgentBridge.Core.Control.Switches SwitchesOrNull()
        {
            var host = AgentBridgeAddOn.CurrentHost;
            return host != null ? host.Switches : null;
        }

        private void RefreshControls()
        {
            var sw = SwitchesOrNull();
            agentToggle.Button.IsEnabled = sw != null;
            plansToggle.Button.IsEnabled = sw != null;
            ordersToggle.Button.IsEnabled = sw != null;
            manageToggle.Button.IsEnabled = sw != null;
            if (sw == null)
            {
                agentSwitchText.Text = "Bridge stopped";
                plansSwitchText.Text = "Bridge stopped";
                agentSwitchDot.Background = S.Err;
                plansSwitchDot.Background = S.Err;
                return;
            }
            bool agent = sw.AgentOn, plans = sw.PlansOn;
            agentSwitchDot.Background = agent ? S.Green : S.Amber;
            agentSwitchText.Text = agent ? "ON · the agent can work" : "OFF · no communication with the AI";
            agentToggle.Show(agent);
            agentToggle.Button.ToolTip = agent ? "Switch the Agent off" : "Switch the Agent on";

            bool locked = !agent;
            plansSwitchDot.Background = locked ? S.Neutral : plans ? S.Green : S.Amber;
            plansSwitchText.Text = plans ? "ON · you can arm plans" : locked ? "Locked · switch the Agent on first" : "OFF · every plan disarmed; arming refused";
            plansToggle.Show(plans);
            plansToggle.Button.ToolTip = plans ? "Switch Plans off" : "Switch Plans on";
            plansToggle.Button.Visibility = locked ? Visibility.Collapsed : Visibility.Visible;
            plansLock.Visibility = locked ? Visibility.Visible : Visibility.Collapsed;
            ShowPlansLocked(locked);

            RefreshRiskState();
            bool floating = KazeFloat.IsOn;
            floatToggle.Show(floating);
            floatToggle.Button.ToolTip = floating ? "Hide the floating Kaze" : "Show Kaze on the screen";
            floatSwitchDot.Background = floating ? S.Green : S.Neutral;
            floatSwitchText.Text = floating ? "ON · Kaze floats on top of the screen" : "OFF · Kaze only in this window";
            bool popup = PlanPopup.PopupOn, planBubble = PlanPopup.KazeBubbleOn;
            popupToggle.Show(popup);
            popupToggle.Button.ToolTip = popup ? "No pop-up for new plans" : "Pop up new plans";
            popupSwitchDot.Background = popup ? S.Green : S.Neutral;
            popupSwitchText.Text = popup ? "ON · a new plan pops up with Approve / Reject / Later" : "OFF · new plans only in the Plans tab";
            planBubbleToggle.Show(planBubble);
            planBubbleToggle.Button.ToolTip = planBubble ? "Kaze stays quiet about new plans" : "Kaze announces new plans";
            planBubbleSwitchDot.Background = planBubble ? S.Green : S.Neutral;
            planBubbleSwitchText.Text = planBubble ? (floating ? "ON · Kaze announces new plans" : "ON · shown when Kaze floats on the screen") : "OFF";
            bool orders = sw.OrdersSim, manage = sw.ManageSim;
            ordersToggle.Show(orders);
            ordersToggle.Button.ToolTip = orders ? "Back to dry run" : "Let plans and the agent's order tools send real orders";
            ordersSwitchDot.Background = orders ? S.Green : S.Neutral;
            ordersSwitchText.Text = orders ? "ON · a triggered plan sends orders; the agent's order tools work" : "DRY RUN · a triggered plan sends nothing; the order tools refuse";
            manageToggle.Show(manage);
            manageToggle.Button.ToolTip = manage ? "Back to dry run" : "Let management plans move stops and scale out";
            manageSwitchDot.Background = manage ? S.Green : S.Neutral;
            manageSwitchText.Text = manage ? "ON · management plans change stops and scale out" : "DRY RUN · management plans change nothing";
        }

        /// <summary>Fades the Plans row's text; only when the state changes, so the 2-second refresh does not replay it.</summary>
        private void ShowPlansLocked(bool locked)
        {
            if (plansLockShown == locked) return;
            bool animate = plansLockShown.HasValue;
            plansLockShown = locked;
            double to = locked ? 0.45 : 1.0;
            if (animate)
                plansLeft.BeginAnimation(UIElement.OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(to, TimeSpan.FromMilliseconds(180)));
            else
            {
                plansLeft.BeginAnimation(UIElement.OpacityProperty, null);
                plansLeft.Opacity = to;
            }
        }

        // ---- risk rows (D-041, D-043) ----

        /// <summary>One row per account that has a limit (or was just added), then the drop list of the others.</summary>
        private void BuildRiskRows()
        {
            riskRows.Children.Clear();
            riskState.Clear();
            riskToggle.Clear();
            var host = AgentBridgeAddOn.CurrentHost;
            if (host == null || host.Risk == null) { ShowRisk("The bridge is not running.", true); return; }
            var names = host.Risk.All.Keys.ToList();
            foreach (var p in riskPending) if (!names.Contains(p)) names.Add(p);
            foreach (var n in names.OrderBy(x => x, StringComparer.OrdinalIgnoreCase)) AddRiskRow(n, host.Risk.LimitFor(n), false);
            ShowRiskEmpty();
            FillRiskAdd();
        }

        private void ShowRiskEmpty()
        {
            if (riskRows.Children.Count == 0)
                riskRows.Children.Add(new TextBlock { Text = "No limits set.", Foreground = S.Muted, FontFamily = S.Ui, FontSize = 11.5, Tag = "empty" });
        }

        private void AddRiskRow(string name, decimal? limit, bool focus)
        {
            foreach (var c in riskRows.Children.OfType<FrameworkElement>().Where(c => "empty".Equals(c.Tag)).ToList()) riskRows.Children.Remove(c);
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2), LastChildFill = false };
            bool hidden = ScreenPrivacy.Hidden;
            var label = S.Label(ScreenPrivacy.Show(name, name), S.Text, 12);
            label.Width = 220;
            label.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(label);
            var box = new TextBox
            {
                Width = 110, Text = hidden ? global::AgentBridge.Core.Redaction.ScreenMask.Stars : limit.HasValue ? limit.Value.ToString("0.##", CultureInfo.InvariantCulture) : "",
                IsReadOnly = hidden,
                Background = S.Ink, Foreground = S.Text, BorderBrush = S.Line2, CaretBrush = S.Text, Padding = new Thickness(4, 2, 4, 2),
                ToolTip = hidden ? "Hidden (eye). Click the eye at the top to show and edit." : "Dollars, e.g. 500. Saved when you press Enter or leave the box.",
            };
            box.KeyDown += (o, e) => { if (e.Key == System.Windows.Input.Key.Enter) CommitRisk(name, box, row); };
            box.LostKeyboardFocus += (o, e) => CommitRisk(name, box, row);
            row.Children.Add(box);
            // D-068: the guard switch of this account. Off: nothing is watched and no limit is needed; the limit stays in the box.
            var toggle = new PillToggle();
            toggle.Button.Margin = new Thickness(10, 0, 0, 0);
            toggle.Button.ToolTip = "Guard on or off for this account. Off: nothing is watched and a block is lifted; the limit is kept.";
            toggle.Button.Click += (o, e) => ToggleGuard(name, toggle);
            var hostNow = AgentBridgeAddOn.CurrentHost;
            toggle.Show(hostNow != null && hostNow.Risk != null && hostNow.Risk.GuardOn(name));
            riskToggle[name] = toggle;
            row.Children.Add(toggle.Button);
            var remove = S.IconButton(S.GlyphClose, "Remove: no limit for this account");
            remove.Margin = new Thickness(6, 0, 0, 0);
            remove.Click += (o, e) => RemoveRisk(name, row);
            if (hidden) remove.Visibility = Visibility.Collapsed;
            row.Children.Add(remove);
            var state = S.Label("", S.Sub, 11.5);   // T-120: room left / blocked, refreshed every 2 s
            state.Margin = new Thickness(10, 0, 0, 0);
            state.VerticalAlignment = VerticalAlignment.Center;
            riskState[name] = state;
            row.Children.Add(state);
            riskRows.Children.Add(row);
            if (focus) Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => { box.Focus(); System.Windows.Input.Keyboard.Focus(box); }));
        }

        /// <summary>Saves one box. Empty on a saved row removes the limit; empty on a new row saves nothing yet.</summary>
        private void CommitRisk(string name, TextBox box, UIElement row)
        {
            if (!riskRows.Children.Contains(row)) return;   // the row was removed; its box lost focus on the way out
            if (box.IsReadOnly) return;                     // the eye is on: the box shows asterisks, not a limit
            var host = AgentBridgeAddOn.CurrentHost;
            if (host == null || host.Risk == null) { ShowRisk("The bridge is not running.", true); return; }
            decimal? v;
            try { v = global::AgentBridge.Core.Config.RiskSettings.ParseText(box.Text); }
            catch (ArgumentException ex)
            {
                box.BorderBrush = S.Err;
                ShowRisk(name + ": " + ex.Message + " Not saved.", true);
                return;
            }
            box.BorderBrush = S.Line2;
            var old = host.Risk.LimitFor(name);
            if (v == old) return;
            try
            {
                host.Risk.Set(name, v);
                if (v.HasValue) riskPending.Remove(name);
                else if (!riskPending.Contains(name)) riskPending.Add(name);   // keep the row until ✕
                bool guardOn = host.Risk.GuardOn(name);
                ShowRisk(v.HasValue
                    ? "Saved " + DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + (guardOn ? ". The guard is on for this account." : ". The guard is off for this account: switch it on to watch it.")
                    : "Limit removed. No limit and no guard for this account.", false);
                ActivityLog.Add("BRIDGE", v.HasValue ? "You saved a daily loss limit" + (guardOn ? " (watched from now on)." : " (the guard is off for that account).") : "You removed a daily loss limit.");
                RefreshRiskState();
            }
            catch (Exception ex)
            {
                box.BorderBrush = S.Err;
                ShowRisk("Not saved: " + ex.Message, true);
                BridgeLog.Error("risk save: " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        /// <summary>D-068: the guard switch of one account. Turning it on needs a limit; turning it off keeps the limit and lifts a block at the watcher's next second.</summary>
        private void ToggleGuard(string name, PillToggle toggle)
        {
            var host = AgentBridgeAddOn.CurrentHost;
            if (host == null || host.Risk == null) { ShowRisk("The bridge is not running.", true); return; }
            bool on = host.Risk.GuardOn(name);
            try
            {
                host.Risk.SetGuard(name, !on);
                ShowRisk(!on ? "Guard ON for this account." : "Guard OFF for this account. It watches nothing now, and a block on it is lifted.", false);
                ActivityLog.Add("BRIDGE", !on ? "You switched the daily-loss guard ON for an account." : "You switched the daily-loss guard OFF for an account (a block on it is lifted).");
            }
            catch (ArgumentException ex) { ShowRisk(ex.Message, true); }
            catch (Exception ex)
            {
                ShowRisk("Not saved: " + ex.Message, true);
                BridgeLog.Error("risk guard: " + ex.GetType().Name + ": " + ex.Message);
            }
            toggle.Show(host.Risk.GuardOn(name));
            RefreshRiskState();
        }

        private void RemoveRisk(string name, UIElement row)
        {
            riskRows.Children.Remove(row);
            riskPending.Remove(name);
            var host = AgentBridgeAddOn.CurrentHost;
            if (host != null && host.Risk != null && host.Risk.LimitFor(name) != null)
            {
                try
                {
                    host.Risk.Set(name, null);
                    ShowRisk("Limit removed. No limit for this account.", false);
                    ActivityLog.Add("BRIDGE", "You removed a daily loss limit.");
                }
                catch (Exception ex)
                {
                    ShowRisk("Not removed: " + ex.Message, true);
                    BridgeLog.Error("risk remove: " + ex.GetType().Name + ": " + ex.Message);
                    BuildRiskRows();
                    return;
                }
            }
            ShowRiskEmpty();
            FillRiskAdd();
        }

        /// <summary>The drop list: "Add account…" then every NinjaTrader account (names only) not listed above.</summary>
        private void FillRiskAdd()
        {
            if (riskAdd == null) return;
            var names = new List<string>();
            try
            {
                var all = global::NinjaTrader.Cbi.Account.All;
                lock (all) names = all.Where(a => a != null).Select(a => a.Name).ToList();   // locking the collection is inferred
            }
            catch (Exception ex)
            {
                BridgeLog.Error("risk accounts: " + ex.GetType().Name);
            }
            var host = AgentBridgeAddOn.CurrentHost;
            var listed = new HashSet<string>(riskPending, StringComparer.Ordinal);
            if (host != null && host.Risk != null) foreach (var n in host.Risk.All.Keys) listed.Add(n);
            fillingRiskAdd = true;
            try
            {
                riskAdd.Items.Clear();
                riskAdd.Items.Add(new ComboBoxItem { Content = names.Count == 0 ? "No accounts yet (connect first)" : "Add account…", IsEnabled = false });
                foreach (var n in names.Where(x => !listed.Contains(x)).OrderBy(x => x, StringComparer.OrdinalIgnoreCase)) riskAdd.Items.Add(n);
                riskAdd.SelectedIndex = 0;
                riskAdd.Visibility = ScreenPrivacy.Hidden ? Visibility.Collapsed : Visibility.Visible;
                riskAddHidden.Visibility = ScreenPrivacy.Hidden ? Visibility.Visible : Visibility.Collapsed;
            }
            finally { fillingRiskAdd = false; }
        }

        private void OnRiskAddPicked()
        {
            if (fillingRiskAdd || riskAdd.SelectedIndex <= 0) return;
            var name = riskAdd.SelectedItem as string;
            if (name == null) return;
            if (!riskPending.Contains(name)) riskPending.Add(name);
            AddRiskRow(name, null, true);
            ShowRisk("Type the limit for " + name + " and press Enter.", false);
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(FillRiskAdd));   // not inside SelectionChanged
        }

        private void ShowRisk(string text, bool error)
        {
            riskMessage.Foreground = error ? S.Err : S.Sub;
            riskMessage.Text = text;
        }

        private UIElement ConnectionPane()
        {
            var sp = new StackPanel();
            listening = Detail(sp, "Listening", null);
            var open = S.FlatButton("Open folder");
            open.Click += (o, e) => OpenFolder();
            sessionPath = Detail(sp, "Session file", open, "A new access key at every NinjaTrader start. Never shown.");
            Detail(sp, "Accounts", null, "Every account behaves the same: Sim, Playback or live. The agent places, changes or cancels an order only when your words name it, and you are the last guard.");
            limits = Detail(sp, "Limits", null);
            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = sp };
            return S.Box(S.Card, 8, scroll, new Thickness(0));
        }

        /// <summary>One row of the Connection tab; returns its detail line so it can be filled later.</summary>
        private static TextBlock Detail(Panel parent, string title, UIElement right, string note = null)
        {
            var row = new DockPanel { Margin = new Thickness(12, 11, 12, 11), LastChildFill = true };
            if (right != null)
            {
                var holder = new ContentControl { Content = right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
                DockPanel.SetDock(holder, Dock.Right);
                row.Children.Add(holder);
            }
            var left = new StackPanel();
            left.Children.Add(S.Label(title, S.Text, 12, true));
            var detail = S.Label("", S.Sub, 11.5);
            detail.FontFamily = S.Mono;
            detail.TextWrapping = TextWrapping.Wrap;
            detail.TextTrimming = TextTrimming.None;
            left.Children.Add(detail);
            if (note != null)
            {
                var n = S.Label(note, S.Sub, 11.5);
                n.TextWrapping = TextWrapping.Wrap;
                n.TextTrimming = TextTrimming.None;
                left.Children.Add(n);
            }
            row.Children.Add(left);
            parent.Children.Add(new Border { BorderBrush = S.Line, BorderThickness = new Thickness(0, 0, 0, 1), Child = row });
            return detail;
        }

        // ---- activity ----

        private void PullLog()
        {
            var fresh = ActivityLog.After(lastSeq);
            if (fresh.Count == 0) return;
            lastSeq = fresh[fresh.Count - 1].Seq;
            bool atBottom = logScroll.VerticalOffset >= logScroll.ScrollableHeight - 2;
            foreach (var e in fresh)
            {
                shown.Add(e);
                if (Matches(e)) logLines.Children.Add(Line(e));
            }
            while (shown.Count > ActivityLog.Capacity) shown.RemoveAt(0);
            while (logLines.Children.Count > ActivityLog.Capacity) logLines.Children.RemoveAt(0);
            if (atBottom) logScroll.ScrollToEnd();
        }

        private void Redraw()
        {
            logLines.Children.Clear();
            foreach (var e in shown) if (Matches(e)) logLines.Children.Add(Line(e));
            logScroll.ScrollToEnd();
        }

        private bool Matches(ActivityLog.Entry e)
        {
            if (filter == "actions") return e.Level == "AGENT" || e.Level == "PLAN" || e.Level == "BRIDGE";
            if (filter == "warnings") return e.Level == "WARN" || e.Level == "ERROR";
            return true;
        }

        private static UIElement Line(ActivityLog.Entry e)
        {
            var g = new Grid { Margin = new Thickness(10, 1, 10, 1) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(66) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(58) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bool act = e.Level == "AGENT" || e.Level == "PLAN" || e.Level == "BRIDGE";
            var levelBrush = e.Level == "WARN" ? S.Amber : e.Level == "ERROR" ? S.Err : act ? S.White : S.Muted;
            AddCell(g, 0, e.Local.ToString("HH:mm:ss", CultureInfo.InvariantCulture), S.Muted, 11.5);
            AddCell(g, 1, e.Level, levelBrush, 10.5);
            AddCell(g, 2, ScreenPrivacy.Show(e.Message), act ? S.White : S.Sub, 11.5);
            return g;
        }

        private static void AddCell(Grid g, int col, string text, Brush fg, double size)
        {
            var t = S.Label(text, fg, size);
            t.FontFamily = S.Mono;
            t.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(t, col);
            g.Children.Add(t);
        }

        // ---- tiles and connection details ----

        /// <summary>Reads the chart list off this window's thread (it waits on each chart window's dispatcher).</summary>
        private void RefreshTiles()
        {
            var host = AgentBridgeAddOn.CurrentHost;
            if (eyeApplied != ScreenPrivacy.Hidden) ApplyEye();
            else if (ScreenPrivacy.Hidden) ScreenPrivacy.RefreshAccounts();   // an account that connected since
            RefreshAgent(host);
            RefreshControls();
            RefreshPlans(host);
            RefreshConnection(host);
            if (refreshing) return;
            refreshing = true;
            Task.Run(() =>
            {
                List<global::AgentBridge.Core.Wire.ChartInfo> charts = null;
                try { charts = ChartsHandler.ListAll(); } catch (Exception) { }
                Dispatcher.BeginInvoke(new Action(() => { refreshing = false; ShowCharts(charts); }));
            });
        }

        private void RefreshPlans(BridgeHost host)
        {
            planCards.Refresh();
            alertList.Refresh();
            settingsQueue.Refresh();
            var plans = host != null ? host.Plans : null;
            if (plans == null) return;
            int armed = plans.CountIn(global::AgentBridge.Core.Plans.PlanState.Armed), drafts = plans.CountIn(global::AgentBridge.Core.Plans.PlanState.Draft);
            int held = plans.CountIn(global::AgentBridge.Core.Plans.PlanState.Held);
            plansValue.Text = armed + " armed · " + drafts + " draft" + (drafts == 1 ? "" : "s") + (held > 0 ? " · " + held + " held" : "");
            plansDot.Background = held > 0 ? S.Amber : armed > 0 ? S.Green : S.Neutral;
        }

        private void RefreshAgent(BridgeHost host)
        {
            if (host == null)
            {
                // Between the old bridge stopping and the new one starting (an F5 compile): normal, a few seconds.
                agentDot.Background = S.Amber;
                agentValue.Text = "Restarting…";
                agentSub.Text = "Back in a few seconds (after a compile)";
                return;
            }
            if (!host.IsListening)
            {
                agentDot.Background = S.Err;
                agentValue.Text = "Bridge stopped";
                agentSub.Text = "See the bridge log";
                return;
            }
            if (host.Switches != null && !host.Switches.AgentOn)
            {
                agentDot.Background = S.Amber;
                agentValue.Text = "Off";
                agentSub.Text = "Switched off · Controls tab";
                return;
            }
            var last = ActivityLog.LastCallUtc;
            if (last == DateTime.MinValue)
            {
                agentDot.Background = S.Neutral;
                agentValue.Text = "Idle";
                agentSub.Text = "No calls yet · bridge listening";
                return;
            }
            var ago = DateTime.UtcNow - last;
            bool connected = ago.TotalMinutes < AgentIdleMinutes;
            agentDot.Background = connected ? S.Green : S.Neutral;
            agentValue.Text = connected ? "Connected" : "Idle";
            agentSub.Text = connected ? "MCP server · last call " + Ago(ago) + " ago" : "No calls in " + AgentIdleMinutes + " min · bridge still listening";
        }

        // ---- Kaze (T-101, D-049) ----

        /// <summary>The header card: Kaze, "Kaze · via client", one line. Null (and logged) if it fails: the window works without him.</summary>
        private UIElement BuildKaze()
        {
            try
            {
                kaze = new KazeView(82);
                kaze.Show(global::AgentBridge.Core.Avatar.AvatarMoment.Idle, null);
                var who = new StackPanel { Orientation = Orientation.Horizontal };
                who.Children.Add(S.Dot(S.Green));
                kazeWho = S.Label("KAZE · VIA MCP", S.Muted, 10.5);
                who.Children.Add(kazeWho);
                kazeSay = S.Label("", S.Text, 11.5);
                kazeSay.TextWrapping = TextWrapping.Wrap;
                kazeSay.TextTrimming = TextTrimming.None;
                kazeSay.MinHeight = 31;
                kazeSay.Margin = new Thickness(0, 2, 0, 0);
                var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
                text.Children.Add(who);
                text.Children.Add(kazeSay);
                var row = new DockPanel { LastChildFill = true };
                DockPanel.SetDock(kaze, Dock.Left);
                row.Children.Add(kaze);
                row.Children.Add(text);
                var card = new Border
                {
                    Background = S.Card, BorderBrush = S.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(4, 4, 10, 4), Margin = new Thickness(14, 0, 0, 0), MinWidth = 280, MaxWidth = 340, Child = row,
                    VerticalAlignment = VerticalAlignment.Top,
                    ToolTip = "Kaze shows what the agent is doing. Right-click: preview his moments.",
                };
                card.MouseRightButtonUp += (o, e) => { e.Handled = true; NextKazePreview(); };
                return card;
            }
            catch (Exception ex)
            {
                kaze = null;
                BridgeLog.Error("avatar: " + ex.GetType().Name + ": " + ex.Message);
                return null;
            }
        }

        private static readonly global::AgentBridge.Core.Avatar.AvatarMoment[] KazePreviewOrder =
        {
            global::AgentBridge.Core.Avatar.AvatarMoment.Idle, global::AgentBridge.Core.Avatar.AvatarMoment.Reading,
            global::AgentBridge.Core.Avatar.AvatarMoment.Working, global::AgentBridge.Core.Avatar.AvatarMoment.Done,
            global::AgentBridge.Core.Avatar.AvatarMoment.Draft, global::AgentBridge.Core.Avatar.AvatarMoment.OnGuard,
            global::AgentBridge.Core.Avatar.AvatarMoment.Fill, global::AgentBridge.Core.Avatar.AvatarMoment.Refused,
            global::AgentBridge.Core.Avatar.AvatarMoment.Worried, global::AgentBridge.Core.Avatar.AvatarMoment.Awake,
        };

        /// <summary>Right-click: the next moment as a labelled preview; after the last one, back to live.</summary>
        private void NextKazePreview()
        {
            if (kaze == null) return;
            kazePreview++;
            if (kazePreview >= KazePreviewOrder.Length) { kazePreview = -1; RefreshKaze(); return; }
            var m = KazePreviewOrder[kazePreview];
            var s = AvatarFeed.Read();
            kaze.Show(m, global::AgentBridge.Core.Avatar.AvatarClient.ColourFor(s.Client));
            if (m == global::AgentBridge.Core.Avatar.AvatarMoment.Fill) kaze.Replay();
            kazeWho.Text = "PREVIEW " + (kazePreview + 1) + " / " + KazePreviewOrder.Length + " · " + m.ToString().ToUpperInvariant() + " · RIGHT-CLICK: NEXT";
            kazeSay.Text = global::AgentBridge.Core.Avatar.AvatarSay.Text(m, PreviewTool(m));
        }

        /// <summary>The walk-through shows real lines: a read, and a drawing call for Working and Done (T-138).</summary>
        private static string PreviewTool(global::AgentBridge.Core.Avatar.AvatarMoment m)
        {
            switch (m)
            {
                case global::AgentBridge.Core.Avatar.AvatarMoment.Reading: return "get_bars";
                case global::AgentBridge.Core.Avatar.AvatarMoment.Working:
                case global::AgentBridge.Core.Avatar.AvatarMoment.Done: return "draw_zone";
                default: return null;
            }
        }

        private void RefreshKaze()
        {
            if (kaze == null || kazePreview >= 0) return;
            try
            {
                var v = AvatarFeed.Now();
                var m = v.Moment;
                bool newFill = v.Fills != kazeFills;
                kazeFills = v.Fills;
                bool wasFill = kaze.Moment == global::AgentBridge.Core.Avatar.AvatarMoment.Fill;
                kaze.Show(m, v.Colour);
                if (newFill && wasFill && m == global::AgentBridge.Core.Avatar.AvatarMoment.Fill) kaze.Replay();
                // the client as people say it: "claude-code" reads "KAZE · VIA CLAUDE CODE" (T-138)
                kazeWho.Text = "KAZE · VIA " + (global::AgentBridge.Core.Avatar.AvatarClient.Display(v.Client) ?? "MCP").ToUpperInvariant();
                kazeSay.Text = ScreenPrivacy.Show(v.Say);
            }
            catch (Exception ex)
            {
                BridgeLog.Error("avatar refresh: " + ex.GetType().Name + ": " + ex.Message);
                kazeTimer.Stop();
            }
        }

        /// <summary>Motion only while the window is shown, not minimized, and Windows' client-area animation is on (inferred API).</summary>
        private void KazeMotion()
        {
            if (kaze == null) return;
            kaze.SetMotion(IsVisible && WindowState != WindowState.Minimized && SystemParameters.ClientAreaAnimation);
        }


        private void ShowCharts(List<global::AgentBridge.Core.Wire.ChartInfo> charts)
        {
            if (charts == null)
            {
                chartsDot.Background = S.Amber;
                chartsValue.Text = "—";
                chartsSub.Text = "A chart window did not answer";
                return;
            }
            int ready = charts.Count(c => c.Helper == "ready");
            var missing = charts.FirstOrDefault(c => c.Helper == "missing");
            chartsValue.Text = ready + " of " + charts.Count + " ready";
            chartsDot.Background = charts.Count == 0 ? S.Neutral : missing != null ? S.Amber : S.Green;
            chartsSub.Text = charts.Count == 0 ? "No chart is open"
                : missing != null ? missing.Instrument + " · " + missing.Period.Value + " " + missing.Period.Type + " has no helper"
                : "Every chart has the helper";
        }

        private void RefreshConnection(BridgeHost host)
        {
            if (host == null) return;
            var cfg = host.Config;
            listening.Text = host.IsListening ? "127.0.0.1:" + host.Port + " · this PC only · API " + global::AgentBridge.Core.BridgeInfo.ApiVersion + " · up since " + host.StartedAt : "not listening";
            sessionPath.Text = host.Dir != null ? SessionFile.PathIn(host.Dir) : "";
            if (cfg == null) return;
            limits.Text = (cfg.HasCeiling ? "Contract ceiling " + cfg.MaxQtyCeiling : "No contract ceiling") + " · minimum stop distance " + cfg.MinStopDistanceTicks + " ticks";
            plansSub.Text = cfg.HasCeiling ? "Ceiling " + cfg.MaxQtyCeiling + " contract" + (cfg.MaxQtyCeiling == 1 ? "" : "s") : "No contract ceiling";
        }

        private static string Ago(TimeSpan t)
        {
            if (t.TotalSeconds < 60) return Math.Max(0, (int)t.TotalSeconds) + " s";
            if (t.TotalMinutes < 60) return (int)t.TotalMinutes + " min";
            return (int)t.TotalHours + " h";
        }

        private static void OpenFolder()
        {
            try
            {
                var host = AgentBridgeAddOn.CurrentHost;
                if (host != null && host.Dir != null && Directory.Exists(host.Dir)) Process.Start("explorer.exe", "\"" + host.Dir + "\"");
            }
            catch (Exception ex)
            {
                BridgeLog.Error("open folder: " + ex.GetType().Name);
            }
        }

        /// <summary>
        /// D-032 for the window: after a recompile an open Agent Bridge window still runs the previous build and shows
        /// "Bridge stopped". Close each such window and open a current one at the same place. Never touches anything else.
        /// </summary>
        internal static void ReplaceStaleWindows()
        {
            try
            {
                List<Window> windows;
                var all = global::NinjaTrader.Core.Globals.AllWindows;
                lock (all) windows = all.ToList();   // locking the collection is inferred
                foreach (var w in windows)
                {
                    var t = w.GetType();
                    if (t.Name != "BridgeWindow" || t == typeof(BridgeWindow)) continue;
                    var old = w;
                    old.Dispatcher.InvokeAsync(() =>
                    {
                        double left = old.Left, top = old.Top, width = old.Width, height = old.Height;
                        old.Close();
                        global::NinjaTrader.Core.Globals.RandomDispatcher.BeginInvoke(new Action(() =>
                        {
                            var fresh = new BridgeWindow { Left = left, Top = top, Width = width, Height = height };
                            fresh.Show();
                        }));
                        ActivityLog.Add("BRIDGE", "Agent Bridge window reopened after the recompile.");
                    });
                }
            }
            catch (Exception ex)
            {
                BridgeLog.Error("replace window: " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        // ---- workspace (inferred: NinjaTrader recreates the window with the parameterless constructor, then Restore) ----

        public WorkspaceOptions WorkspaceOptions { get; set; }

        public void Restore(XDocument document, XElement element)
        {
            var e = element.Element("AgentBridge");
            if (e == null) return;
            int t = Array.IndexOf(TabNames, (string)e.Attribute("tabName"));
            // Workspaces saved before the Controls tab stored an index into Plans, Activity, Settings queue, Connection.
            int old;
            if (t < 0 && int.TryParse((string)e.Attribute("tab"), NumberStyles.Integer, CultureInfo.InvariantCulture, out old) && old >= 0 && old < OldTabNames.Length)
                t = Array.IndexOf(TabNames, OldTabNames[old]);
            if (t >= 0 && t < panes.Count) SelectTab(t);
            var f = (string)e.Attribute("filter");
            if (f == "actions" || f == "warnings" || f == "all") SelectFilter(f);
            if ((string)e.Attribute("hideNumbers") == "true") ScreenPrivacy.Set(true);   // drawn at the next refresh
        }

        public void Save(XDocument document, XElement element)
        {
            element.Elements("AgentBridge").Remove();
            element.Add(new XElement("AgentBridge", new XAttribute("tabName", TabNames[tab]), new XAttribute("filter", filter), new XAttribute("hideNumbers", ScreenPrivacy.Hidden ? "true" : "false")));
        }

        /// <summary>Equal-width columns with a gap (the mockup's 3-tile grid).</summary>
        private sealed class UniformGridLite
        {
            public readonly Grid Panel = new Grid();
            private readonly double gap;

            public UniformGridLite(int columns, double gap)
            {
                this.gap = gap;
                for (int i = 0; i < columns; i++) Panel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            }

            public void Add(UIElement e)
            {
                int col = Panel.Children.Count;
                var fe = e as FrameworkElement;
                if (fe != null) fe.Margin = new Thickness(col == 0 ? 0 : gap / 2, 0, col == Panel.ColumnDefinitions.Count - 1 ? 0 : gap / 2, 0);
                Grid.SetColumn(e, col);
                Panel.Children.Add(e);
            }
        }
    }
}
