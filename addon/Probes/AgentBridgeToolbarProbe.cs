// P17 probe (design/PROBES.md section P17): can an AddOn or indicator put a button into a chart window's TOOLBAR? TEMPORARY: NOT FOR
// RELEASE, never installed by scripts/install-addon.ps1 and never packaged. Copy it into bin\Custom\AddOns\AgentBridge\ for the run,
// delete it after (like the P15 and P16 probes beside it).
//
// Why: the owner wants a small on/off control for the "LF Candles Front" indicator in the chart's toolbar (the icon row at the top of the
// chart window), not drawn on the chart. Nobody has looked at that window's visual tree on this PC.
//
// What it does: READS the chart window's visual tree and writes a text report; `add` puts one button labelled "P17" into the first toolbar
// container it can write to, `remove` takes it out again. What it never does: place, change or cancel an order, call a trading or account API,
// change a chart's period, parameters or template, touch a setting or a drawing.
//
// How to run (NinjaTrader running, any chart that has the helper; NOT the 30-second strategy chart):
//   write  <bridge folder>\probe-p17.go  with one line:  <command> <chartId>      (e.g.  tree c1)
//   commands: tree | add | remove
//   result: probe-p17-<command>.txt next to it (local only; do not commit)
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using NinjaTrader.Gui.Chart;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    public class AgentBridgeToolbarProbe : AddOnBase
    {
        private const string GoFile = "probe-p17.go";
        private const string ButtonName = "AgentBridgeP17Button";
        private static Timer timer;
        private static readonly object Gate = new object();
        private static bool running;

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults) Name = "AgentBridgeToolbarProbe";
            else if (State == State.Active) timer = new Timer(_ => Check(), null, 2000, 2000);
            else if (State == State.Terminated && timer != null) { timer.Dispose(); timer = null; }
        }

        private static void Check()
        {
            var host = AgentBridgeAddOn.CurrentHost;
            if (host == null || host.Dir == null) return;
            var go = Path.Combine(host.Dir, GoFile);
            if (!File.Exists(go)) return;
            lock (Gate) { if (running) return; running = true; }
            var sb = new StringBuilder();
            string command = "error";
            try
            {
                var parts = File.ReadAllText(go).Trim().Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                File.Delete(go);
                command = parts.Length > 0 ? parts[0].ToLowerInvariant() : "error";
                string chartId = parts.Length > 1 ? parts[1] : null;
                sb.AppendLine("P17 " + command + " " + DateTime.Now.ToString("s", CultureInfo.InvariantCulture));
                var cc = chartId != null ? ChartRegistry.Find(chartId) : null;
                if (cc == null) sb.AppendLine("no chart " + chartId);
                else
                {
                    // WPF objects belong to the UI thread: Window.GetWindow too, so everything runs inside the chart's dispatcher.
                    cc.Dispatcher.Invoke(new Action(() =>
                    {
                        var window = Window.GetWindow(cc);
                        sb.AppendLine("chart window: " + (window != null ? window.GetType().FullName : "null"));
                        if (window != null) Run(command, window, sb);
                    }));
                }
            }
            catch (Exception ex) { sb.AppendLine("FATAL " + ex.GetType().Name + ": " + ex.Message); }
            try { File.WriteAllText(Path.Combine(host.Dir, "probe-p17-" + command + ".txt"), sb.ToString()); } catch (Exception) { }
            lock (Gate) running = false;
        }

        private static void Run(string command, DependencyObject window, StringBuilder o)
        {
            switch (command)
            {
                case "tree": Tree(window, 0, o, 9); break;
                case "items": Items(window, o); break;
                case "add": Add(window, o); break;
                case "remove": Remove(window, o); break;
                default: o.AppendLine("unknown command '" + command + "' (tree | items | add | remove)"); break;
            }
        }

        /// <summary>The visual tree to a depth, with names and what each element is. Rows marked * look like toolbar containers.</summary>
        private static void Tree(DependencyObject d, int depth, StringBuilder o, int max)
        {
            if (d == null || depth > max) return;
            var fe = d as FrameworkElement;
            string name = fe != null ? fe.Name : "";
            string type = d.GetType().Name;
            bool bar = type.IndexOf("ToolBar", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("ToolBar", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("Toolbar", StringComparison.OrdinalIgnoreCase) >= 0;
            int n = VisualTreeHelper.GetChildrenCount(d);
            o.AppendLine(new string(' ', depth * 2) + (bar ? "* " : "- ") + type + (string.IsNullOrEmpty(name) ? "" : " '" + name + "'") + "  children=" + n
                + (fe != null ? "  size=" + (int)fe.ActualWidth + "x" + (int)fe.ActualHeight : ""));
            for (int i = 0; i < n; i++) Tree(VisualTreeHelper.GetChild(d, i), depth + 1, o, max);
        }

        private static IEnumerable<DependencyObject> All(DependencyObject d)
        {
            if (d == null) yield break;
            yield return d;
            int n = VisualTreeHelper.GetChildrenCount(d);
            for (int i = 0; i < n; i++) foreach (var c in All(VisualTreeHelper.GetChild(d, i))) yield return c;
        }

        /// <summary>The toolbar is a WPF ToolBar whose items are generated from a bound list: what is that list, and what is in it?</summary>
        private static void Items(DependencyObject window, StringBuilder o)
        {
            foreach (var d in All(window))
            {
                var bar = d as ItemsControl;
                if (bar == null || d.GetType().Name.IndexOf("ToolBar", StringComparison.OrdinalIgnoreCase) < 0) continue;
                o.AppendLine("-- " + d.GetType().FullName + " '" + ((FrameworkElement)d).Name + "'");
                var src = bar.ItemsSource;
                o.AppendLine("   ItemsSource = " + (src == null ? "null" : src.GetType().FullName));
                var list = src as IList;
                if (list != null) o.AppendLine("   IList: Count=" + list.Count + " IsFixedSize=" + list.IsFixedSize + " IsReadOnly=" + list.IsReadOnly);
                o.AppendLine("   Items.Count=" + bar.Items.Count + "  HasItems=" + bar.HasItems);
                int i = 0;
                foreach (var item in bar.Items)
                {
                    var fe = item as FrameworkElement;
                    o.AppendLine("   [" + i++ + "] " + (item == null ? "null" : item.GetType().Name) + (fe != null && !string.IsNullOrEmpty(fe.Name) ? " '" + fe.Name + "'" : "")
                        + (fe != null ? " tooltip=" + (fe.ToolTip != null ? fe.ToolTip.ToString() : "") : ""));
                    if (i > 40) { o.AppendLine("   ..."); break; }
                }
            }
        }

        private static void Add(DependencyObject window, StringBuilder o)
        {
            foreach (var d in All(window))
            {
                var fe = d as FrameworkElement;
                if (fe != null && fe.Name == ButtonName) { o.AppendLine("the P17 button is already there"); return; }
            }
            // Candidates: any element whose type or name says toolbar, that is a Panel (Children) or an ItemsControl (Items).
            foreach (var d in All(window))
            {
                var fe = d as FrameworkElement;
                if (fe == null) continue;
                string type = d.GetType().Name, name = fe.Name ?? "";
                if (type.IndexOf("ToolBar", StringComparison.OrdinalIgnoreCase) < 0 && name.IndexOf("ToolBar", StringComparison.OrdinalIgnoreCase) < 0) continue;
                var button = new Button { Name = ButtonName, Content = "P17", Margin = new Thickness(4, 0, 4, 0), MinWidth = 28 };
                var panel = d as Panel;
                try
                {
                    if (panel != null) { panel.Children.Add(button); o.AppendLine("ADDED to Panel " + type + " '" + name + "' (children now " + panel.Children.Count + ")"); return; }
                    var items = d as ItemsControl;
                    if (items != null && !items.IsLocked()) { items.Items.Add(button); o.AppendLine("ADDED to ItemsControl " + type + " '" + name + "'"); return; }
                    var bound = items != null ? items.ItemsSource as IList : null;
                    if (bound != null && !bound.IsFixedSize && !bound.IsReadOnly)
                    {
                        bound.Add(button);
                        o.AppendLine("ADDED to the bound list " + bound.GetType().Name + " of " + type + " '" + name + "' (Items.Count now " + items.Items.Count + ")");
                        return;
                    }
                    o.AppendLine("candidate " + type + " '" + name + "' is neither a Panel nor an editable ItemsControl; skipped");
                }
                catch (Exception ex) { o.AppendLine("candidate " + type + " '" + name + "' threw " + ex.GetType().Name + ": " + ex.Message); }
            }
            // Second route (how third-party indicators such as an indicator manager do it, inferred from their screenshots): the ToolBar's own
            // template holds a Border with a DockPanel; a Panel that is not the ItemsPanel accepts a child. Dock it at the right edge.
            foreach (var d in All(window))
            {
                var fe = d as FrameworkElement;
                if (fe == null || fe.Name != "PART_ToolBar") continue;
                var border = VisualTreeHelper.GetChildrenCount(fe) > 0 ? VisualTreeHelper.GetChild(fe, 0) : null;
                var dock = border != null && VisualTreeHelper.GetChildrenCount(border) > 0 ? VisualTreeHelper.GetChild(border, 0) as DockPanel : null;
                if (dock == null) { o.AppendLine("PART_ToolBar has no Border > DockPanel in its template"); break; }
                try
                {
                    var button = new Button { Name = ButtonName, Content = "P17", Margin = new Thickness(4, 0, 4, 0), MinWidth = 28 };
                    DockPanel.SetDock(button, Dock.Right);
                    dock.Children.Insert(0, button);
                    o.AppendLine("ADDED to the DockPanel of PART_ToolBar, docked right (children now " + dock.Children.Count + ")");
                    return;
                }
                catch (Exception ex) { o.AppendLine("DockPanel route threw " + ex.GetType().Name + ": " + ex.Message); }
            }
            o.AppendLine("no toolbar container accepted a button: run `tree` and look at the rows marked *");
        }

        private static void Remove(DependencyObject window, StringBuilder o)
        {
            int removed = 0;
            foreach (var d in All(window).ToList())
            {
                var fe = d as FrameworkElement;
                if (fe == null || fe.Name != ButtonName) continue;
                try
                {
                    // 2026-10-18: a button put in a ToolBar's bound list lives there first; its visual parent is the ItemsPanel, which cannot be edited.
                    bool done = false;
                    for (DependencyObject up = VisualTreeHelper.GetParent(fe); up != null && !done; up = VisualTreeHelper.GetParent(up))
                    {
                        var bar = up as ItemsControl;
                        var bound = bar != null ? bar.ItemsSource as IList : null;
                        if (bound != null && bound.Contains(fe)) { bound.Remove(fe); removed++; done = true; }
                    }
                    if (done) continue;
                    var parent = VisualTreeHelper.GetParent(fe);
                    var panel = parent as Panel;
                    var items = parent as ItemsControl;
                    if (panel != null) { panel.Children.Remove(fe); removed++; }
                    else if (items != null) { items.Items.Remove(fe); removed++; }
                }
                catch (Exception ex) { o.AppendLine("remove threw " + ex.GetType().Name + ": " + ex.Message); }
            }
            o.AppendLine("removed " + removed + " P17 button(s)");
        }
    }

    internal static class ItemsControlExtensions
    {
        /// <summary>An ItemsControl bound to an ItemsSource cannot take Items.Add.</summary>
        internal static bool IsLocked(this ItemsControl c) { return c.ItemsSource != null; }
    }
}
