// P15 probe (DC-0, design/ideas/drawing-controls.md; design/PROBES.md section P15). TEMPORARY: NOT FOR RELEASE, never installed by
// scripts/install-addon.ps1 and never packaged. Copy it into bin\Custom\AddOns\AgentBridge\ for the run, delete it after.
//
// UNCHECKED TEXT: written without NinjaTrader's DLLs, so it has never been compiled. Members are reached by reflection where a
// name is only inferred, so a wrong name is reported in the result file instead of breaking the compile. If the compiler
// rejects a line, fix that line locally and say so in PROBES.md.
//
// What it does: draws temporary objects tagged PROBE15_* on ONE chart through that chart's Agent Bridge helper (the same way
// the bridge paints), reads members back, and writes a text report. What it never does: place, change or cancel an order,
// call any trading or account API, change a chart's period, parameters or template, touch a setting, or touch a drawing whose
// tag does not start with PROBE15_ (the bridge's own AB_ drawings and the trader's drawings are left alone).
//
// How to run (a local session, NinjaTrader running, a Sim or Playback chart that has the helper, market open or closed):
//   write a file  <bridge folder>\probe-p15.go  containing one line:  <command> <chartId>      (e.g.  dump c1)
//   commands: dump | z | marker | opacity | cleanup
//   the result is written next to it:  probe-p15-<command>.txt   (local only; do not commit it)
//   after z, marker and opacity the objects STAY on the chart: take screenshot_chart (or look), then run cleanup.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Media;
using NinjaTrader.Gui.Chart;
using DT = NinjaTrader.NinjaScript.DrawingTools;
using Helper = NinjaTrader.NinjaScript.Indicators.AgentBridgeHelper;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    public class AgentBridgeDrawingProbe : AddOnBase
    {
        private const string Prefix = "PROBE15_";
        private const string GoFile = "probe-p15.go";
        private static Timer timer;
        private static readonly object Gate = new object();
        private static bool running;

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults) Name = "AgentBridgeDrawingProbe";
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
                sb.AppendLine("P15 " + command + " " + DateTime.Now.ToString("s", CultureInfo.InvariantCulture));
                sb.AppendLine("NinjaTrader.Core " + typeof(NinjaTrader.Cbi.Instrument).Assembly.GetName().Version);
                Dispatch(command, chartId, sb);
            }
            catch (Exception ex) { sb.AppendLine("FATAL " + ex.GetType().Name + ": " + ex.Message); }
            try { File.WriteAllText(Path.Combine(host.Dir, "probe-p15-" + command + ".txt"), sb.ToString()); } catch (Exception) { }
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
                case "dump": OnChart(helper, () => { Dump(helper, cc, o); return true; }); break;
                case "z": OnChart(helper, () => { ZMatrix(helper, cc, o); return true; }); break;
                case "marker": OnChart(helper, () => { Marker(helper, cc, o); return true; }); break;
                case "opacity": OnChart(helper, () => { Opacity(helper, cc, o); return true; }); break;
                default: o.AppendLine("unknown command '" + command + "' (dump | z | marker | opacity | cleanup)"); break;
            }
        }

        private static T OnChart<T>(Helper h, Func<T> f) { return h.RunOnChart(f, 15000); }

        // ================= 1 dump: signatures and the chart's z-order list =================

        private static readonly Regex Interesting = new Regex("ZOrder|Visible|Marker|Opacity|Stroke|Panel|Global|Axis|Layer|Brush|Anchor", RegexOptions.IgnoreCase);

        private static void Dump(Helper helper, ChartControl cc, StringBuilder o)
        {
            o.AppendLine("== 1 members of the drawing tools (public, instance). * = name matches ZOrder|Visible|Marker|Opacity|Stroke|Panel|Global|Axis|Layer|Brush|Anchor");
            foreach (var t in new[] { typeof(DT.HorizontalLine), typeof(DT.Ray), typeof(DT.Rectangle), typeof(DT.RegionHighlightY) })
            {
                o.AppendLine("-- " + t.FullName);
                var chain = new List<string>();
                for (var b = t; b != null; b = b.BaseType) chain.Add(b.Name);
                o.AppendLine("   chain: " + string.Join(" : ", chain));
                for (var b = t; b != null && b != typeof(object); b = b.BaseType)
                {
                    foreach (var p in b.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).OrderBy(p => p.Name))
                        o.AppendLine("   " + (Interesting.IsMatch(p.Name) ? "*" : " ") + " " + b.Name + "." + p.Name + " : " + p.PropertyType.Name
                            + (p.CanRead ? " get" : "") + (p.CanWrite && p.GetSetMethod() != null ? " set" : ""));
                    foreach (var m in b.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Where(m => !m.IsSpecialName && Interesting.IsMatch(m.Name)).OrderBy(m => m.Name))
                        o.AppendLine("   * " + b.Name + "." + m.Name + "(" + string.Join(", ", m.GetParameters().Select(x => x.ParameterType.Name + " " + x.Name)) + ") : " + m.ReturnType.Name);
                }
            }

            o.AppendLine("== 2 z-order enumeration");
            var zp = typeof(DT.DrawingTool).GetProperty("ZOrderType");
            if (zp == null) o.AppendLine("DrawingTool has no ZOrderType property");
            else
            {
                o.AppendLine("ZOrderType : " + zp.PropertyType.FullName);
                if (zp.PropertyType.IsEnum)
                    foreach (var n in Enum.GetNames(zp.PropertyType)) o.AppendLine("   " + n + " = " + Convert.ToInt32(Enum.Parse(zp.PropertyType, n), CultureInfo.InvariantCulture));
            }

            o.AppendLine("== 3 the chart's panels and their chart objects (is the price series in this list, and at what ZOrder?)");
            var panels = Get(cc, "ChartPanels") as IEnumerable;
            if (panels == null) { o.AppendLine("ChartControl.ChartPanels: not found"); return; }
            int pi = 0;
            foreach (var panel in panels)
            {
                o.AppendLine("-- panel " + pi++ + " " + (panel != null ? panel.GetType().Name : "null"));
                if (panel == null) continue;
                foreach (var p in panel.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => Interesting.IsMatch(p.Name) || p.Name.IndexOf("Object", StringComparison.OrdinalIgnoreCase) >= 0 || p.Name.IndexOf("Bars", StringComparison.OrdinalIgnoreCase) >= 0))
                    o.AppendLine("   * panel." + p.Name + " : " + p.PropertyType.Name);
                var objs = Get(panel, "ChartObjects") as IEnumerable;
                if (objs == null) { o.AppendLine("   ChartObjects: not found"); continue; }
                int count = 0;
                foreach (var obj in objs)
                {
                    count++;
                    if (count > 80) continue;
                    o.AppendLine("   " + obj.GetType().FullName + "  tag/name=" + Str(Get(obj, "Tag") ?? Get(obj, "Name")) + "  ZOrder=" + Str(Get(obj, "ZOrder"))
                        + "  ZOrderType=" + Str(Get(obj, "ZOrderType")) + "  IsVisible=" + Str(Get(obj, "IsVisible")));
                }
                o.AppendLine("   objects: " + count + (count > 80 ? " (first 80 listed)" : ""));
            }
        }

        // ================= 2 z matrix: where does a zone sit against the candles? =================

        private sealed class Variant
        {
            public string Name;
            public Action<object, StringBuilder> Apply;
        }

        private static List<Variant> ZVariants(int below)
        {
            return new List<Variant>
            {
                new Variant { Name = "0 default (as the bridge draws today)", Apply = (x, o) => { } },
                new Variant { Name = "1 ZOrderType=AlwaysDrawnFirst", Apply = (x, o) => SetOn(x, "ZOrderType", "AlwaysDrawnFirst", o) },
                new Variant { Name = "2 ZOrderType=Normal, ZOrder=" + below + " (one below the lowest object on the panel)", Apply = (x, o) => { SetOn(x, "ZOrderType", "Normal", o); SetOn(x, "ZOrder", below, o); } },
                new Variant { Name = "3 ZOrderType=Normal, ZOrder=-100000", Apply = (x, o) => { SetOn(x, "ZOrderType", "Normal", o); SetOn(x, "ZOrder", -100000, o); } },
                new Variant { Name = "4 ZOrderType=AlwaysDrawnLast (control: expect on top)", Apply = (x, o) => SetOn(x, "ZOrderType", "AlwaysDrawnLast", o) },
                new Variant { Name = "5 IsVisible=false (control: expect nothing drawn)", Apply = (x, o) => SetOn(x, "IsVisible", false, o) },
            };
        }

        private static void ZMatrix(Helper helper, ChartControl cc, StringBuilder o)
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
            int below = MinZOrder(cc) - 1;
            o.AppendLine("last " + (w * slices) + " bars span " + F(lo) + " .. " + F(hi) + "; lowest ZOrder on the panel = " + (below + 1) + ", variant 2 uses " + below);
            var fill = MakeBrush("#FF00FF");
            var line = MakeBrush("#00FFFF");
            var variants = ZVariants(below);

            o.AppendLine("== A Rectangle (dated), one 8-bar time slice per variant, oldest slice = variant 0. Fill 70 %, so candles are easy to compare.");
            for (int k = 0; k < slices; k++)
            {
                int a = first + k * w, b = a + w - 1;
                string tag = Prefix + "Z_RECT_" + k;
                try
                {
                    var r = DT.Draw.Rectangle(helper, tag, false, bars.GetTime(a), hi, bars.GetTime(b), lo, line, fill, 70, true);
                    o.AppendLine(variants[k].Name + "  tag=" + tag + "  type=" + (r != null ? r.GetType().Name : "null"));
                    if (r != null) { variants[k].Apply(r, o); ReadBack(r, o); Refresh(r); }
                }
                catch (Exception ex) { o.AppendLine(tag + " threw " + ex.GetType().Name + ": " + ex.Message); }
            }

            o.AppendLine("== B RegionHighlightY (full width, what an undated bridge zone is), one price band per variant, lowest band = variant 0.");
            double h = (hi - lo) / slices;
            for (int k = 0; k < slices; k++)
            {
                string tag = Prefix + "Z_BAND_" + k;
                try
                {
                    var r = DT.Draw.RegionHighlightY(helper, tag, false, lo + k * h, lo + (k + 1) * h - tick, line, fill, 70);
                    o.AppendLine(variants[k].Name + "  tag=" + tag + "  type=" + (r != null ? r.GetType().Name : "null"));
                    if (r != null) { variants[k].Apply(r, o); ReadBack(r, o); Refresh(r); }
                }
                catch (Exception ex) { o.AppendLine(tag + " threw " + ex.GetType().Name + ": " + ex.Message); }
            }
            cc.InvalidateVisual();
            o.AppendLine("NEXT: screenshot_chart on this chart. For each variant say whether candle bodies and wicks are drawn OVER the magenta (= zone behind candles) or the magenta covers them. Then run: cleanup");
        }

        // ================= 3 marker: IsPriceMarkerVisible =================

        private static void Marker(Helper helper, ChartControl cc, StringBuilder o)
        {
            var bars = helper.GetBars();
            int n = bars.Count;
            if (n < 2) { o.AppendLine("no bars"); return; }
            double tick = bars.Instrument.MasterInstrument.TickSize;
            double p0 = RoundTick(bars.GetClose(n - 1), tick);
            var dash = NinjaTrader.Gui.DashStyleHelper.Solid;
            o.AppendLine("last close " + F(p0) + ", tick " + F(tick));

            o.AppendLine("== A hline drawn with Draw.HorizontalLine and left alone (green, +8 ticks). Source says Draw sets IsPriceMarkerVisible = true.");
            var a = DT.Draw.HorizontalLine(helper, Prefix + "M_A", false, p0 + 8 * tick, MakeBrush("#00FF00"), dash, 2);
            ReadMarker(a, o);

            o.AppendLine("== B hline, IsPriceMarkerVisible set false after the Draw call (red, +16 ticks)");
            var b = DT.Draw.HorizontalLine(helper, Prefix + "M_B", false, p0 + 16 * tick, MakeBrush("#FF0000"), dash, 2);
            SetOn(b, "IsPriceMarkerVisible", false, o);
            Refresh(b);
            ReadMarker(b, o);

            o.AppendLine("== C the SAME tag drawn again (what a bridge repaint does) without setting anything: does the false survive?");
            var c = DT.Draw.HorizontalLine(helper, Prefix + "M_B", false, p0 + 16 * tick, MakeBrush("#FF0000"), dash, 2);
            o.AppendLine("same object as B: " + ReferenceEquals(b, c));
            ReadMarker(c, o);
            o.AppendLine("   then set false again (the bridge must do this after every Draw):");
            SetOn(c, "IsPriceMarkerVisible", false, o);
            Refresh(c);
            ReadMarker(c, o);

            o.AppendLine("== D other kinds: is there any price-marker member? (yellow ray +24 ticks; blue band; orange dated rectangle)");
            var ray = DT.Draw.Ray(helper, Prefix + "M_RAY", bars.GetTime(n - 6), p0 + 24 * tick, bars.GetTime(n - 1), p0 + 24 * tick, MakeBrush("#FFFF00"), dash, 2, true);
            ReadMarker(ray, o);
            var band = DT.Draw.RegionHighlightY(helper, Prefix + "M_BAND", false, p0 - 12 * tick, p0 - 8 * tick, MakeBrush("#0080FF"), MakeBrush("#0080FF"), 20);
            ReadMarker(band, o);
            var rect = DT.Draw.Rectangle(helper, Prefix + "M_RECT", false, bars.GetTime(n - 6), p0 - 24 * tick, bars.GetTime(n - 1), p0 - 16 * tick, MakeBrush("#FF8000"), MakeBrush("#FF8000"), 20, true);
            ReadMarker(rect, o);
            cc.InvalidateVisual();
            o.AppendLine("NEXT: screenshot_chart; look at the price axis. Expected if the source is right: a green label (A), NO red label (B/C after the final set), no label for the ray/band/rectangle. Then run: cleanup");
        }

        private static void ReadMarker(object x, StringBuilder o)
        {
            if (x == null) { o.AppendLine("   (null: the Draw call returned no object)"); return; }
            o.AppendLine("   " + x.GetType().Name + " IsPriceMarkerVisible=" + Str(Get(x, "IsPriceMarkerVisible"))
                + "  GetPriceMarkersSupported()=" + Str(Call(x, "GetPriceMarkersSupported")));
        }

        // ================= 4 opacity: border opacity on both zone paths =================

        private static void Opacity(Helper helper, ChartControl cc, StringBuilder o)
        {
            var bars = helper.GetBars();
            int n = bars.Count;
            const int w = 8, slices = 4;
            if (n < w * slices + 2) { o.AppendLine("the chart needs at least " + (w * slices + 2) + " bars; it has " + n); return; }
            int first = n - w * slices - 1;
            double hi = double.MinValue, lo = double.MaxValue;
            for (int i = first; i < n; i++) { hi = Math.Max(hi, bars.GetHigh(i)); lo = Math.Min(lo, bars.GetLow(i)); }
            double tick = bars.Instrument.MasterInstrument.TickSize;
            hi += 2 * tick; lo -= 2 * tick;
            var fill = MakeBrush("#FFFF99");
            var red = MakeBrush("#FF0000");
            var redQuarter = MakeBrush("#40FF0000");   // alpha 0x40 inside the brush itself (WPF order #AARRGGBB)
            var dash = NinjaTrader.Gui.DashStyleHelper.Solid;
            var cases = new List<KeyValuePair<string, Func<NinjaTrader.Gui.Stroke>>>
            {
                new KeyValuePair<string, Func<NinjaTrader.Gui.Stroke>>("0 Stroke(red, width 4, opacity 100)", () => new NinjaTrader.Gui.Stroke(red, dash, 4f, 100)),
                new KeyValuePair<string, Func<NinjaTrader.Gui.Stroke>>("1 Stroke(red, width 4, opacity 50)", () => new NinjaTrader.Gui.Stroke(red, dash, 4f, 50)),
                new KeyValuePair<string, Func<NinjaTrader.Gui.Stroke>>("2 Stroke(red, width 4, opacity 0)", () => new NinjaTrader.Gui.Stroke(red, dash, 4f, 0)),
                new KeyValuePair<string, Func<NinjaTrader.Gui.Stroke>>("3 Stroke(brush alpha 0x40, width 4, opacity 100)", () => new NinjaTrader.Gui.Stroke(redQuarter, dash, 4f, 100)),
            };
            o.AppendLine("fill = pale yellow at 8 % (the owner's zones); border = red, width 4, so it is easy to see.");

            o.AppendLine("== A Rectangle: OutlineStroke replaced after the Draw call (the bridge's dated-zone path). Slice k = case k, oldest first.");
            for (int k = 0; k < slices; k++)
            {
                int a = first + k * w, b = a + w - 1;
                string tag = Prefix + "O_RECT_" + k;
                try
                {
                    var r = DT.Draw.Rectangle(helper, tag, false, bars.GetTime(a), hi, bars.GetTime(b), lo, red, fill, 8, true);
                    var stroke = cases[k].Value();
                    SetOn(r, "OutlineStroke", stroke, o);
                    Refresh(r);
                    o.AppendLine(cases[k].Key + "  tag=" + tag + "  read back OutlineStroke.Opacity=" + Str(Get(Get(r, "OutlineStroke"), "Opacity")));
                }
                catch (Exception ex) { o.AppendLine(tag + " threw " + ex.GetType().Name + ": " + ex.Message); }
            }

            o.AppendLine("== B RegionHighlightY: AnchorLineStroke replaced after the Draw call (the bridge's full-width path). Band k = case k, lowest first.");
            double h = (hi - lo) / slices;
            for (int k = 0; k < slices; k++)
            {
                string tag = Prefix + "O_BAND_" + k;
                try
                {
                    var r = DT.Draw.RegionHighlightY(helper, tag, false, lo + k * h, lo + (k + 1) * h - tick, red, fill, 8);
                    var stroke = cases[k].Value();
                    SetOn(r, "AnchorLineStroke", stroke, o);
                    Refresh(r);
                    o.AppendLine(cases[k].Key + "  tag=" + tag + "  read back AnchorLineStroke.Opacity=" + Str(Get(Get(r, "AnchorLineStroke"), "Opacity"))
                        + "  OutlineStroke.Opacity=" + Str(Get(Get(r, "OutlineStroke"), "Opacity")));
                }
                catch (Exception ex) { o.AppendLine(tag + " threw " + ex.GetType().Name + ": " + ex.Message); }
            }
            cc.InvalidateVisual();
            o.AppendLine("NEXT: screenshot_chart. Per case: is the red border full, half, none, or quarter? Does the pale-yellow fill stay the same in every case? Then change the chart background (light/dark) by hand and screenshot again. Then run: cleanup");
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
                        if (cc != null) cc.InvalidateVisual();
                        return tags.Count;
                    });
                    removed += n;
                    o.AppendLine("chart " + (cc != null ? ChartRegistry.IdFor(cc) : "?") + ": removed " + n);
                }
                catch (Exception ex) { o.AppendLine("a chart threw " + ex.GetType().Name + ": " + ex.Message); }
            }
            o.AppendLine("removed " + removed + " PROBE15_ object(s) in all");
        }

        // ================= helpers =================

        private static int MinZOrder(ChartControl cc)
        {
            int min = 0;
            var panels = Get(cc, "ChartPanels") as IEnumerable;
            if (panels == null) return min;
            foreach (var panel in panels)
            {
                var objs = Get(panel, "ChartObjects") as IEnumerable;
                if (objs == null) continue;
                foreach (var obj in objs)
                {
                    var z = Get(obj, "ZOrder");
                    if (z is int && (int)z < min) min = (int)z;
                }
                break;   // the price panel is the first
            }
            return min;
        }

        /// <summary>Reads a public property by name; null when there is none or it throws.</summary>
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

        /// <summary>Calls a public no-argument method by name; null when there is none or it throws.</summary>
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

        /// <summary>Sets a public property by name (an enum from its name); says what happened.</summary>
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

        private static void ReadBack(object r, StringBuilder o)
        {
            o.AppendLine("   read back: ZOrder=" + Str(Get(r, "ZOrder")) + " ZOrderType=" + Str(Get(r, "ZOrderType")) + " IsVisible=" + Str(Get(r, "IsVisible")));
        }

        private static void Refresh(object r)
        {
            try { var d = r as DT.DrawingTool; if (d != null) d.ForceRefresh(); } catch (Exception) { }
        }

        private static string Str(object v) { return v == null ? "(none)" : Convert.ToString(v, CultureInfo.InvariantCulture); }

        private static string F(double d) { return d.ToString("0.####", CultureInfo.InvariantCulture); }

        private static double RoundTick(double v, double tick) { return tick <= 0 ? v : Math.Round(Math.Round(v / tick) * tick, 10); }

        private static System.Windows.Media.Brush MakeBrush(string hex)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }
    }
}
