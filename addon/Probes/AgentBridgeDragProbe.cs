// P16 probe (design/PROBES.md section P16): can a rectangle that the bridge draws be made draggable with the mouse? TEMPORARY: NOT FOR
// RELEASE, never installed by scripts/install-addon.ps1 and never packaged. Copy it into bin\Custom\AddOns\AgentBridge\ for the run,
// delete it after (NinjaTrader closed), exactly like the P15 probe next to it.
//
// Why: drawings painted by the bridge are owned by the chart helper; the owner reports that the mouse cannot move them, and ARRSYNC's own
// notes say a script-owned drawing is read-only (IsUserDrawn is computed, no setter). Nobody has run the one experiment that settles whether
// IsLocked, DrawingState or an owner-less construction changes that.
//
// What it does: draws temporary rectangles tagged PROBE16_* on ONE chart through that chart's Agent Bridge helper, applies one different
// attempt to each, and writes a text report. YOU then try to drag each rectangle with the mouse, and run `report`: the probe compares
// every rectangle's anchors with what it drew, so a moved rectangle is proof. What it never does: place, change or cancel an order, call a
// trading or account API, change a chart's period, parameters or template, touch a setting, or touch a drawing whose tag does not start
// with PROBE16_ (the bridge's AB_ drawings, the owner's hand drawings and any AdvancedRiskReward are only READ by `dump`, never changed).
//
// UNCHECKED TEXT beyond the compile: members whose names are only inferred are reached by reflection, so a wrong name is reported in the
// result file instead of breaking the build.
//
// How to run (a local session, NinjaTrader running, a Sim or Playback chart that has the helper; NOT the 30-second strategy chart):
//   write a file  <bridge folder>\probe-p16.go  containing one line:  <command> <chartId>      (e.g.  dump c1)
//   commands: dump | drag | report | cleanup
//   the result is written next to it:  probe-p16-<command>.txt   (local only; do not commit it)
//   dump   : lists every chart object on the chart with Tag, type, IsUserDrawn, IsLocked, IsSelected, DrawingState. First draw ONE rectangle
//            by hand on that chart, so the report shows how a hand drawing differs from a bridge drawing (the key comparison).
//   drag   : draws six rectangles (variants 0..5), labelled by a text drawing; then YOU try to drag each with the mouse.
//   report : prints each rectangle's current anchors against the drawn ones: MOVED = the mouse could drag it.
//   cleanup: removes every PROBE16_ object on all charts.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Media;
using NinjaTrader.Gui.Chart;
using DT = NinjaTrader.NinjaScript.DrawingTools;
using Helper = NinjaTrader.NinjaScript.Indicators.AgentBridgeHelper;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    public class AgentBridgeDragProbe : AddOnBase
    {
        private const string Prefix = "PROBE16_";
        private const string GoFile = "probe-p16.go";
        private static Timer timer;
        private static readonly object Gate = new object();
        private static bool running;
        private static readonly Dictionary<string, string> Drawn = new Dictionary<string, string>();   // tag -> "t0|p0|t1|p1" as drawn

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults) Name = "AgentBridgeDragProbe";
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
                sb.AppendLine("P16 " + command + " " + DateTime.Now.ToString("s", CultureInfo.InvariantCulture));
                sb.AppendLine("NinjaTrader.Core " + typeof(NinjaTrader.Cbi.Instrument).Assembly.GetName().Version);
                Dispatch(command, chartId, sb);
            }
            catch (Exception ex) { sb.AppendLine("FATAL " + ex.GetType().Name + ": " + ex.Message); }
            try { File.WriteAllText(Path.Combine(host.Dir, "probe-p16-" + command + ".txt"), sb.ToString()); } catch (Exception) { }
            lock (Gate) running = false;
        }

        private static void Dispatch(string command, string chartId, StringBuilder o)
        {
            if (command == "cleanup") { Cleanup(o); return; }
            if (chartId == null) { o.AppendLine("give a chartId: <command> <chartId>"); return; }
            Helper helper;
            try { helper = BarsHandler.ResolveHelper(chartId); }
            catch (Exception ex) { o.AppendLine("no ready helper on " + chartId + ": " + ex.Message); return; }
            var cc = ChartRegistry.Find(chartId);
            switch (command)
            {
                case "dump": OnChart(helper, () => { Dump(helper, o); return true; }); break;
                case "drag": OnChart(helper, () => { Drag(helper, cc, o); return true; }); break;
                case "report": OnChart(helper, () => { Report(helper, o); return true; }); break;
                default: o.AppendLine("unknown command '" + command + "' (dump | drag | report | cleanup)"); break;
            }
        }

        private static T OnChart<T>(Helper h, Func<T> f) { return h.RunOnChart(f, 15000); }

        // ================= dump: how does a hand drawing differ from a bridge drawing? =================

        private static readonly string[] Members = { "IsUserDrawn", "IsLocked", "IsSelected", "IsEditing", "DrawingState", "IsAttachedToChart", "IsGlobalDrawingTool",
            "ZOrderType", "IsVisible", "OwnerChartPanel", "AttachedTo" };

        private static void Dump(Helper helper, StringBuilder o)
        {
            o.AppendLine("== every drawing tool the helper can see on this chart (read only)");
            foreach (var d in helper.DrawObjects.ToList().OfType<DT.DrawingTool>())
            {
                o.AppendLine("-- " + d.GetType().Name + " tag=" + d.Tag);
                foreach (var m in Members) o.AppendLine("   " + m + " = " + Str(Get(d, m)) + "   (" + Access(d, m) + ")");
            }
            o.AppendLine("== read the rows: compare IsUserDrawn / IsLocked / DrawingState of your hand-drawn rectangle with an AB_ one.");
        }

        // ================= drag: six attempts =================

        private static void Drag(Helper helper, ChartControl cc, StringBuilder o)
        {
            var bars = helper.GetBars();
            int n = bars.Count;
            const int w = 8, slices = 6;
            if (n < w * slices + 2) { o.AppendLine("the chart needs at least " + (w * slices + 2) + " bars; it has " + n); return; }
            int first = n - w * slices - 1;
            double hi = double.MinValue, lo = double.MaxValue;
            for (int i = first; i < n; i++) { hi = Math.Max(hi, bars.GetHigh(i)); lo = Math.Min(lo, bars.GetLow(i)); }
            double tick = bars.Instrument.MasterInstrument.TickSize;
            hi += 2 * tick; lo -= 2 * tick;
            var fill = new SolidColorBrush(Color.FromRgb(0xFF, 0x00, 0xFF)); fill.Freeze();
            var line = new SolidColorBrush(Color.FromRgb(0x00, 0xFF, 0xFF)); line.Freeze();
            Drawn.Clear();
            var names = new[]
            {
                "0 default (as the bridge draws today)",
                "1 IsLocked=false",
                "2 IsLocked=false + DrawingState=Normal",
                "3 IsLocked=false + IsSelected=true",
                "4 built without an owner script (Activator + chart panel ChartObjects.Add)",
                "5 default again (control: expect NOT draggable)",
            };
            o.AppendLine("Draw order: oldest 8-bar slice on the left = variant 0. Try to drag each rectangle by its edge or body. Then run `report`.");
            for (int k = 0; k < slices; k++)
            {
                int a = first + k * w, b = a + w - 1;
                string tag = Prefix + "RECT_" + k;
                try
                {
                    object r = null;
                    if (k == 4) r = BuildOwnerless(cc, bars.GetTime(a), hi, bars.GetTime(b), lo, tag, line, fill, o);
                    else r = DT.Draw.Rectangle(helper, tag, false, bars.GetTime(a), hi, bars.GetTime(b), lo, line, fill, 40, true);
                    o.AppendLine(names[k] + "  tag=" + tag + "  type=" + (r != null ? r.GetType().Name : "null"));
                    if (r == null) continue;
                    if (k == 1 || k == 2 || k == 3) SetOn(r, "IsLocked", false, o);
                    if (k == 2) SetOn(r, "DrawingState", "Normal", o);
                    if (k == 3) SetOn(r, "IsSelected", true, o);
                    foreach (var m in Members) o.AppendLine("   " + m + " = " + Str(Get(r, m)));
                    var anchors = Anchors(r);
                    Drawn[tag] = anchors;
                    o.AppendLine("   anchors drawn: " + anchors);
                    Call(r, "ForceRefresh");
                }
                catch (Exception ex) { o.AppendLine(tag + " threw " + ex.GetType().Name + ": " + (ex.InnerException != null ? ex.InnerException.Message : ex.Message)); }
            }
            if (cc != null) cc.InvalidateVisual();
        }

        /// <summary>Variant 4: a Rectangle made like a hand drawing: no owner script, put straight on the first chart panel.</summary>
        private static object BuildOwnerless(ChartControl cc, DateTime t0, double p0, DateTime t1, double p1, string tag, Brush line, Brush fill, StringBuilder o)
        {
            try
            {
                var rect = new DT.Rectangle();
                SetOn(rect, "Tag", tag, o);
                var anchors = ((IEnumerable)Get(rect, "Anchors")).Cast<object>().Where(x => x != null).ToList();
                if (anchors.Count < 2) { o.AppendLine("   owner-less Rectangle exposes " + anchors.Count + " anchors"); return null; }
                SetOn(anchors[0], "Time", t0, o); SetOn(anchors[0], "Price", p0, o); SetOn(anchors[1], "Time", t1, o); SetOn(anchors[1], "Price", p1, o);
                SetOn(rect, "AreaBrush", fill, o);
                var panels = Get(cc, "ChartPanels") as IEnumerable;
                object panel = null;
                if (panels != null) foreach (var x in panels) { panel = x; break; }
                var objs = Get(panel, "ChartObjects") as IList;
                if (objs == null) { o.AppendLine("   chart panel has no writable ChartObjects list"); return null; }
                objs.Add(rect);
                Call(rect, "ForceRefresh");
                return rect;
            }
            catch (Exception ex) { o.AppendLine("   owner-less build threw " + ex.GetType().Name + ": " + (ex.InnerException != null ? ex.InnerException.Message : ex.Message)); return null; }
        }

        // ================= report =================

        private static void Report(Helper helper, StringBuilder o)
        {
            if (Drawn.Count == 0) o.AppendLine("nothing recorded in this NinjaTrader session: run `drag` first (the record is in memory only)");
            var all = helper.DrawObjects.ToList().OfType<DT.DrawingTool>().ToList();
            foreach (var kv in Drawn.OrderBy(k => k.Key))
            {
                var d = all.FirstOrDefault(x => x.Tag == kv.Key);
                if (d == null)
                {
                    // variant 4 lives outside the helper's list: look in the chart panel
                    o.AppendLine(kv.Key + ": not in the helper's DrawObjects (variant 4 is expected; look at the chart)");
                    continue;
                }
                var now = Anchors(d);
                o.AppendLine(kv.Key + ": " + (now == kv.Value ? "NOT MOVED" : "MOVED") + "   drawn " + kv.Value + "   now " + now);
            }
        }

        // ================= cleanup =================

        private static void Cleanup(StringBuilder o)
        {
            int removed = 0;
            foreach (var h in ChartRegistry.ReadyHelpers())
            {
                var helper = h;
                var cc = ChartRegistry.FindChartOf(helper);
                try
                {
                    int n = OnChart(helper, () =>
                    {
                        var tags = helper.DrawObjects.ToList().OfType<DT.DrawingTool>()
                            .Where(d => d.Tag != null && d.Tag.StartsWith(Prefix, StringComparison.Ordinal)).Select(d => d.Tag).ToList();
                        foreach (var t in tags) helper.RemoveDrawObject(t);
                        // variant 4 sits in the chart panel's own list
                        var panels = cc != null ? Get(cc, "ChartPanels") as IEnumerable : null;
                        if (panels != null)
                            foreach (var panel in panels)
                            {
                                var objs = Get(panel, "ChartObjects") as IList;
                                if (objs == null) continue;
                                var mine = objs.Cast<object>().Where(x => Str(Get(x, "Tag")).StartsWith(Prefix, StringComparison.Ordinal)).ToList();
                                foreach (var x in mine) { objs.Remove(x); tags.Add(Str(Get(x, "Tag"))); }
                            }
                        if (cc != null) cc.InvalidateVisual();
                        return tags.Count;
                    });
                    removed += n;
                    o.AppendLine("chart " + (cc != null ? ChartRegistry.IdFor(cc) : "?") + ": removed " + n);
                }
                catch (Exception ex) { o.AppendLine("a chart threw " + ex.GetType().Name + ": " + ex.Message); }
            }
            Drawn.Clear();
            o.AppendLine("removed " + removed + " PROBE16_ object(s) in all");
        }

        // ================= helpers =================

        private static string Anchors(object d)
        {
            var list = (Get(d, "Anchors") as IEnumerable);
            if (list == null) return "(no anchors)";
            var parts = new List<string>();
            foreach (var a in list.Cast<object>().Where(x => x != null))
                parts.Add(Str(Get(a, "Time")) + "@" + Str(Get(a, "Price")));
            return string.Join(" ", parts);
        }

        private static string Access(object o, string name)
        {
            var p = o.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
            if (p == null) return "no such member";
            return (p.CanRead ? "get " : "") + (p.CanWrite && p.GetSetMethod() != null ? "set" : "read-only");
        }

        private static string Str(object v)
        {
            if (v == null) return "null";
            if (v is double) return ((double)v).ToString("R", CultureInfo.InvariantCulture);
            if (v is DateTime) return ((DateTime)v).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            return v.ToString();
        }

        private static object Get(object o, string name)
        {
            if (o == null) return null;
            try
            {
                var p = o.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
                return p != null && p.CanRead ? p.GetValue(o, null) : null;
            }
            catch (Exception) { return null; }
        }

        private static object Call(object o, string name)
        {
            if (o == null) return null;
            try
            {
                var m = o.GetType().GetMethod(name, BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
                return m != null ? m.Invoke(o, null) : null;
            }
            catch (Exception) { return null; }
        }

        private static void SetOn(object o, string name, object value, StringBuilder sb)
        {
            if (o == null) { sb.AppendLine("   set " + name + ": no object"); return; }
            try
            {
                var p = o.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
                if (p == null) { sb.AppendLine("   set " + name + ": NO SUCH MEMBER on " + o.GetType().Name); return; }
                if (!p.CanWrite || p.GetSetMethod() == null) { sb.AppendLine("   set " + name + ": READ ONLY on " + o.GetType().Name); return; }
                object v = value;
                if (p.PropertyType.IsEnum && value is string) v = Enum.Parse(p.PropertyType, (string)value);
                p.SetValue(o, v, null);
                sb.AppendLine("   set " + name + " = " + value + ": ok");
            }
            catch (Exception ex) { sb.AppendLine("   set " + name + " = " + value + ": threw " + ex.GetType().Name + ": " + (ex.InnerException != null ? ex.InnerException.Message : ex.Message)); }
        }
    }
}
