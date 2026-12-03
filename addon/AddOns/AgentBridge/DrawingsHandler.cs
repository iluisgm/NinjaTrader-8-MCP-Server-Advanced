using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Media;
using AgentBridge.Core.Drawings;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using AgentBridge.Core.Wire;
using NinjaTrader.Gui.Chart;
using DT = NinjaTrader.NinjaScript.DrawingTools;
using Drawing = AgentBridge.Core.Drawings.Drawing;   // not System.Windows.Media.Drawing
using Helper = NinjaTrader.NinjaScript.Indicators.AgentBridgeHelper;
using CoreAlert = AgentBridge.Core.Alerts.Alert;
using CorePlan = AgentBridge.Core.Plans.Plan;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    /// <summary>
    /// Drawings (API.md §5.5, T-042): GET /v1/charts/{chartId}/drawings, POST /v1/drawings, PATCH /v1/drawings/{tag},
    /// POST /v1/drawings/delete. Keeps the agent drawing store (drawings.json) and paints it on every chart that has a
    /// ready helper, with the helper as the drawing's owner, inside the helper's RunOnChart. Hand drawings (IsUserDrawn)
    /// and indicator drawings are read from the helper's DrawObjects and never stored. Draws; never trades.
    /// </summary>
    internal sealed class DrawingsHandler
    {
        private const string AgentPrefix = "AB_";
        private const int TimeoutMs = 5000;
        private static volatile DrawingsHandler current;

        private readonly DrawingStore store;
        private readonly string dir;
        private readonly object saveGate = new object();

        public DrawingsHandler(string dir)
        {
            this.dir = dir;
            string warning;
            store = DrawingStore.Load(dir, out warning);
            if (warning != null)
            {
                BridgeLog.Error(warning);
                ActivityLog.Add("WARN", warning);
            }
            current = this;
        }

        public void Detach() { if (current == this) current = null; }

        /// <summary>
        /// The Settings tab's "Delete all agent drawings" button (D-060): removes every drawing the agent made, on every chart,
        /// with no agent and no MCP call (for when the trader has no AI usage left). Hand-made and indicator drawings stay.
        /// Returns how many were removed, or -1 when the bridge is not running.
        /// </summary>
        public static int DeleteAllAgentFromWindow()
        {
            var h = current;
            if (h == null) return -1;
            var removed = h.store.DeleteAllAgent();
            h.Save();
            h.RepaintAll();
            foreach (var d in removed) EventSources.DrawingChanged(FirstChartShowing(d), d.Tag, "deleted");
            ActivityLog.Add("BRIDGE", "You deleted all " + removed.Count + " agent drawing(s) from the Settings tab.");
            return removed.Count;
        }

        /// <summary>Called by a helper when it reaches Realtime: paint the store on its chart, off NinjaTrader's thread.</summary>
        public static void RestoreOn(Helper helper)
        {
            var h = current;
            if (h == null || helper == null) return;
            Task.Run(() =>
            {
                try { h.Paint(helper); }
                catch (Exception ex) { BridgeLog.Error("restore drawings: " + ex.GetType().Name + ": " + ex.Message); }
            });
        }

        // ---- routes ----

        public JsonValue List(HttpRequest req)
        {
            var chartId = req.PathParams["chartId"];
            var owner = DrawingWire.ParseOwner(req.QueryValue("owner"));
            SyncFromCharts();   // a drawing he moved or locked by hand is read before it is listed
            var helper = BarsHandler.ResolveHelper(chartId);
            var cc = ChartRegistry.Find(chartId);
            var foreign = Run(helper, chartId, () => ReadForeign(helper, chartId, cc));
            var key = Key(cc);
            return DrawingWire.List(chartId, key != null ? store.ForChart(key) : new List<Drawing>(), foreign, owner, BridgeHost.DisplayTimeZone);
        }

        public JsonValue Create(HttpRequest req)
        {
            var spec = DrawingSpec.Parse(Body(req));
            var helper = BarsHandler.ResolveHelper(spec.ChartId);
            var cc = ChartRegistry.Find(spec.ChartId);
            var key = Key(cc);
            if (key == null) throw new BridgeException(ErrorCode.Unsupported, "This chart's bar type has no API period type.", Details("chartId", spec.ChartId));
            var d = store.Create(spec, key, TickSize(key.Instrument));
            Save();
            RepaintAll();
            EventSources.DrawingChanged(spec.ChartId, d.Tag, "created");
            ActivityLog.Add("AGENT", "drew " + d.Tag + " (" + d.Kind + ") on " + spec.ChartId);
            return d.ToJson(spec.ChartId, BridgeHost.DisplayTimeZone);
        }

        public JsonValue Patch(HttpRequest req)
        {
            var tag = req.PathParams["tag"];
            var body = Body(req);
            var mine = store.Find(tag);
            if (mine != null)
            {
                SyncFromCharts();
                mine = store.Find(tag) ?? mine;
                var r = store.Patch(tag, body, TickSize(mine.Instrument), null);
                Save();
                RepaintAll();
                var chartId = FirstChartShowing(r.Updated);
                EventSources.DrawingChanged(chartId, tag, "updated");
                return r.Updated.ToJson(chartId, BridgeHost.DisplayTimeZone);
            }
            var foreign = ReadAllForeign();
            var f = foreign.FirstOrDefault(x => x.Tag == tag);
            var result = store.Patch(tag, body, f != null ? TickSize(f.Instrument) : 0.25, foreign);   // throws NOT_FOUND / INDICATOR_DRAWING
            var change = result.User;
            var helper = BarsHandler.ResolveHelper(change.Before.ChartId);
            var cc = ChartRegistry.Find(change.Before.ChartId);
            var after = Run(helper, change.Before.ChartId, () => ApplyToHandDrawing(helper, cc, change));
            EventSources.DrawingChanged(change.Before.ChartId, tag, "updated");
            ActivityLog.Add("AGENT", "changed the trader's drawing '" + tag + "' on " + change.Before.ChartId);
            return after.ToJson(BridgeHost.DisplayTimeZone);
        }

        public JsonValue Delete(HttpRequest req)
        {
            var body = Body(req);
            // D-061: hand-made drawings of a protected type (the trader's risk tool, whose lines drive orders) are never deleted
            // by the agent: they are left out of what a delete can match.
            var trade = AgentBridgeAddOn.CurrentHost != null ? AgentBridgeAddOn.CurrentHost.Trade : null;
            var foreign = ReadAllForeign().Where(f => trade == null || !trade.IsProtected(f.Kind)).ToList();
            var r = store.Delete(body, foreign, id => Key(ChartRegistry.Find(id)));
            if (r.DryRun) return r.ToJson(BridgeHost.DisplayTimeZone);

            if (r.AgentDeleted.Count > 0) { Save(); RepaintAll(); }
            foreach (var u in r.UserToDelete)
            {
                var helper = BarsHandler.ResolveHelper(u.ChartId);
                var cc = ChartRegistry.Find(u.ChartId);
                Run(helper, u.ChartId, () => { RemoveUserDrawing(helper, cc, u); return true; });
                EventSources.DrawingChanged(u.ChartId, u.Tag, "deleted");
            }
            foreach (var d in r.AgentDeleted) EventSources.DrawingChanged(FirstChartShowing(d), d.Tag, "deleted");
            if (r.Deleted.Count > 0) ActivityLog.Add("AGENT", "deleted " + r.Deleted.Count + " drawing(s): " + string.Join(", ", r.Deleted.Take(10)));
            return r.ToJson(BridgeHost.DisplayTimeZone);
        }

        // ---- display (D-070): hide / show, price marker, layer ----

        /// <summary>
        /// D-070 item 5: set by the host. The plans that can still act and the active alerts, read only, so that
        /// set_drawing_display can name the ones that use what it changed.
        /// </summary>
        internal Func<IList<CorePlan>> OpenPlans;
        internal Func<IList<CoreAlert>> ActiveAlerts;

        /// <summary>POST /v1/drawings/display. Changes the store, repaints every ready chart, never touches an order.</summary>
        public JsonValue SetDisplay(HttpRequest req)
        {
            var body = Body(req);
            RefuseUnverifiedLayer(body);
            SyncFromCharts();   // lock changes and moves he made by hand are adopted before this call changes the lock
            // Hand and indicator drawings are read from the charts only to name them in a refusal.
            var foreign = AllTagsAreOurs(body) ? null : ReadAllForeign();
            var r = store.SetDisplay(body, foreign, id => Key(ChartRegistry.Find(id)));
            if (!r.DryRun && r.Changed > 0)
            {
                Save();
                RepaintAll();
                foreach (var d in r.Updated) EventSources.DrawingChanged(FirstChartShowing(d), d.Tag, "updated");
                ActivityLog.Add("AGENT", "changed the display of " + r.Changed + " drawing(s): " + string.Join(", ", r.Updated.Take(10).Select(d => d.Tag)));
            }

            // Plans and alerts read the drawing, not its picture: say which ones use what changed and whether the level is
            // hidden where they read it (for a dry run: where it would be).
            var tags = new HashSet<string>(r.Updated.Select(d => d.Tag), StringComparer.Ordinal);
            Func<string, Drawing> after = tag => r.Updated.FirstOrDefault(d => d.Tag == tag) ?? store.Find(tag);
            var tz = BridgeHost.DisplayTimeZone;
            var plans = OpenPlans != null ? OpenPlans() : new List<CorePlan>();
            var alerts = ActiveAlerts != null ? ActiveAlerts() : new List<CoreAlert>();
            var json = r.ToJson(DrawingUsage.AffectedPlans(plans, tags, after, tz), DrawingUsage.AffectedAlerts(alerts, tags, after, tz));

            // Which open charts the override reaches: every chart with that instrument and period follows it.
            if (r.AppliedTo != null)
            {
                var ids = new List<string>();
                foreach (var h in ChartRegistry.ReadyHelpers())
                {
                    var cc = ChartRegistry.FindChartOf(h);
                    var k = cc != null ? Key(cc) : null;
                    if (k != null && k.Key == r.AppliedTo.Key) ids.Add(ChartRegistry.IdFor(cc));
                }
                json.Get("appliedTo").Add("chartIds", J.Strs(ids.OrderBy(x => x, StringComparer.Ordinal)));
            }
            return json;
        }

        /// <summary>True when the body names tags only and every one is an agent drawing: no chart needs to be read.</summary>
        private bool AllTagsAreOurs(JsonValue body)
        {
            JsonValue tags;
            if (!body.TryGet("tags", out tags) || tags.Kind != JsonKind.Array || tags.Count == 0) return body.Has("filter");
            foreach (var t in tags.Items)
                if (t.Kind != JsonKind.String || store.Find(t.StringValue) == null) return false;
            return true;
        }

        /// <summary>
        /// "behindBars" is accepted only once probe P15 has shown a way that works on this NinjaTrader (PROBES §P15); until then
        /// it answers UNSUPPORTED and nothing changes, never a silent no-op. See <see cref="LayerVerified"/>.
        /// </summary>
        private static void RefuseUnverifiedLayer(JsonValue body)
        {
            JsonValue v;
            if (LayerVerified || !body.TryGet("layer", out v) || v.Kind != JsonKind.String || v.StringValue != DrawingDisplay.LayerBehindBars) return;
            throw new BridgeException(ErrorCode.Unsupported,
                "Putting a drawing behind the candles is not available yet: no way that works on this NinjaTrader has been verified (probe P15). Nothing was changed.",
                Details("probe", "P15"));
        }

        /// <summary>D-070 item 5: adds levelHidden / hiddenLevels to a plan read when a drawing it uses is hidden where it reads it.</summary>
        internal static JsonValue AnnotatePlan(JsonValue json, CorePlan p)
        {
            var h = current;
            return h == null ? json : DrawingUsage.AnnotatePlan(json, p, h.store.Find);
        }

        /// <summary>As <see cref="AnnotatePlan"/>, for an alert read.</summary>
        internal static JsonValue AnnotateAlert(JsonValue json, CoreAlert a)
        {
            var h = current;
            return h == null ? json : DrawingUsage.AnnotateAlert(json, a, h.store.Find);
        }


        // ---- painting (runs inside the helper's RunOnChart) ----

        /// <summary>Makes the chart's AB_ drawings equal the store: draws or redraws each, removes the ones that are gone.</summary>
        private void Paint(Helper helper)
        {
            var cc = ChartRegistry.FindChartOf(helper);
            var key = Key(cc);
            if (cc == null || key == null || !helper.IsReady) return;
            // D-070: a drawing hidden on this chart (its own value or this chart's override) is left out, so the stale
            // removal below takes it off the chart while the store keeps the record.
            var wanted = store.ForChart(key).Where(d => d.IsShownOn(key)).ToList();
            var chartId = ChartRegistry.IdFor(cc);
            if (wanted.Count > 0) BridgeLog.Info("painting " + wanted.Count + " agent drawing(s) on " + chartId);
            bool adopted = false;
            Run(helper, chartId, () =>
            {
                // 2026-10-18: what he moved or (un)locked by hand on the chart is read into the store first, so the repaint below
                // does not put a drawing back where the agent left it.
                adopted = AdoptFromChart(helper);
                if (adopted) wanted = store.ForChart(key).Where(d => d.IsShownOn(key)).ToList();
                var wantedTags = new HashSet<string>(wanted.Select(d => d.Tag), StringComparer.Ordinal);
                var stale = helper.DrawObjects.ToList().OfType<DT.DrawingTool>()
                    .Where(o => o.Tag != null && o.Tag.StartsWith(AgentPrefix, StringComparison.Ordinal) && !o.IsUserDrawn && !wantedTags.Contains(o.Tag))
                    .Select(o => o.Tag).ToList();
                foreach (var tag in stale) helper.RemoveDrawObject(tag);
                foreach (var d in wanted) DrawOne(helper, d, d.Display.Effective(key));
                return true;
            });
            if (adopted) Save();
            helper.SetZoneLabels(ZoneLabels(wanted));
        }

        /// <summary>The open-ended zones (no end time) whose size text the helper paints at the right edge (zone-size-labels.md).</summary>
        private static Helper.ZoneLabel[] ZoneLabels(IEnumerable<Drawing> shown)
        {
            return shown.Where(d => d.IsZone && !d.To.HasValue && d.Top.HasValue && d.Bottom.HasValue).Select(d =>
            {
                var z = new Helper.ZoneLabel { Top = d.Top.Value, Bottom = d.Bottom.Value, Label = d.Label };
                global::AgentBridge.Core.Drawings.ZoneSizeText.TextColor(d.Style.Color, out z.R, out z.G, out z.B);
                return z;
            }).ToArray();
        }

        private void RepaintAll()
        {
            foreach (var h in ChartRegistry.ReadyHelpers())
            {
                try { Paint(h); }
                catch (Exception ex) { BridgeLog.Error("repaint: " + ex.GetType().Name + ": " + ex.Message); }
            }
        }

        private static void DrawOne(Helper owner, Drawing d, EffectiveDisplay eff)
        {
            PrepareLayer(owner, d.Tag, eff.Layer);
            if (d.IsTool) { DrawTool(owner, d, eff); ApplyLayer(owner, d.Tag, eff.Layer); ApplyLock(owner, d.Tag, eff.Locked); return; }
            var tz = BridgeHost.DisplayTimeZone;
            var bars = owner.GetBars();
            var color = MakeBrush(d.Style.Color);
            var dash = Dash(d.Style.Dash);
            if (d.IsZone && !d.From.HasValue && !d.To.HasValue)
            {
                // Full width: NinjaTrader's Region Highlight Y has no time anchors, so it costs nothing to render. A rectangle
                // ending a year in the future made 30-second charts lag (§P8).
                ReplaceIfOtherType(owner, d.Tag, "RegionHighlightY");
                var band = DT.Draw.RegionHighlightY(owner, d.Tag, false, d.Top.Value, d.Bottom.Value, MakeBrush(d.Style.Outline ?? d.Style.Color), color, d.Style.Opacity);
                // The visible border of a Region Highlight is its OutlineStroke (the Draw call gives it the outline brush at
                // width 1); AnchorLineStroke is only drawn while the object is selected. Observed 2026-10-15 (PENDING-TESTS 4a.6).
                if (band != null) band.OutlineStroke = new NinjaTrader.Gui.Stroke(MakeBrush(d.Style.Outline ?? d.Style.Color), dash, d.Style.Width, d.Style.OutlineOpacity);
            }
            else if (d.IsZone)
            {
                ReplaceIfOtherType(owner, d.Tag, "Rectangle");
                DateTime start = d.From.HasValue ? Local(d.From.Value, tz) : bars.GetTime(0);
                // "to: null" with a start: to OpenEndBars bar-lengths past the last bar, extended at each bar close.
                DateTime end = d.To.HasValue ? Local(d.To.Value, tz) : OpenEnd(bars);
                var rect = DT.Draw.Rectangle(owner, d.Tag, false, start, d.Top.Value, end, d.Bottom.Value,
                    MakeBrush(d.Style.Outline ?? d.Style.Color), color, d.Style.Opacity, true);
                if (rect != null) rect.OutlineStroke = new NinjaTrader.Gui.Stroke(MakeBrush(d.Style.Outline ?? d.Style.Color), dash, d.Style.Width, d.Style.OutlineOpacity);
            }
            else if (d.Kind == "hline")
            {
                var hl = DT.Draw.HorizontalLine(owner, d.Tag, false, d.Price.Value, color, dash, d.Style.Width);
                // Draw.HorizontalLine sets IsPriceMarkerVisible back to true on every call (NinjaTrader's source), so the wanted
                // value is applied after each paint (D-070).
                if (hl != null)
                {
                    hl.IsPriceMarkerVisible = eff.PriceMarker;
                    // The screenshot does not show price-axis markers, so the read-back goes to the log: evidence that the value stuck.
                    if (hl.IsPriceMarkerVisible != eff.PriceMarker)
                        BridgeLog.Error("price marker: wanted " + eff.PriceMarker + " but NinjaTrader reports " + hl.IsPriceMarkerVisible + " on " + d.Tag);
                    else if (!eff.PriceMarker)
                        BridgeLog.Info("price marker off on " + d.Tag + " (read back " + hl.IsPriceMarkerVisible + ")");
                }
            }
            else
            {
                var start = Local(d.From.Value, tz);
                DT.Draw.Ray(owner, d.Tag, start, d.Price.Value, start.AddMinutes(1), d.Price.Value, color, dash, d.Style.Width, true);
            }
            ApplyLayer(owner, d.Tag, eff.Layer);
            ApplyLock(owner, d.Tag, eff.Locked);
        }

        // ---- layer (D-070) and lock (2026-10-18) ----

        /// <summary>
        /// True since probe P15 was run on 2026-10-18 (NinjaTrader 8.1.8.3, PROBES.md P15): a bridge drawing with
        /// ZOrderType = AlwaysDrawnFirst is drawn under the candles, on both the dated Rectangle and the full-width
        /// RegionHighlightY. Variants Normal with ZOrder -1 and -100000 gave the same picture.
        /// </summary>
        internal static volatile bool LayerVerified = true;

        /// <summary>Drawings (helper id + tag) that were put behind the bars, so a return to "default" can put them back.</summary>
        private static readonly HashSet<string> Layered = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>The lock the bridge last put on each object (helper id + tag): a different value on the chart means the trader changed it by hand.</summary>
        private static readonly Dictionary<string, bool> AppliedLock = new Dictionary<string, bool>(StringComparer.Ordinal);

        private static string ObjectKey(Helper owner, string tag) { return System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(owner) + "|" + tag; }

        /// <summary>Before a draw: an object that was layered and no longer should be is removed, so Draw.* makes a fresh one in the default place.</summary>
        private static void PrepareLayer(Helper owner, string tag, string layer)
        {
            bool behind = LayerVerified && layer == DrawingDisplay.LayerBehindBars;
            bool wasLayered;
            lock (Layered) wasLayered = !behind && Layered.Remove(ObjectKey(owner, tag));
            if (wasLayered) owner.RemoveDrawObject(tag);
        }

        /// <summary>After a draw: "behindBars" = ZOrderType AlwaysDrawnFirst (P15 variant 1). Members are reached by name so a wrong name is a log line, not a crash.</summary>
        private static void ApplyLayer(Helper owner, string tag, string layer)
        {
            if (!LayerVerified || layer != DrawingDisplay.LayerBehindBars) return;
            var tool = FindTool(owner, tag);
            if (tool == null) return;
            try
            {
                var zt = tool.GetType().GetProperty("ZOrderType");
                if (zt == null || !zt.PropertyType.IsEnum) { BridgeLog.Error("layer: no ZOrderType on " + tool.GetType().Name); return; }
                zt.SetValue(tool, Enum.Parse(zt.PropertyType, "AlwaysDrawnFirst"), null);
                lock (Layered) Layered.Add(ObjectKey(owner, tag));
            }
            catch (Exception ex) { BridgeLog.Error("layer: " + ex.GetType().Name + ": " + ex.Message); }
        }

        /// <summary>After a draw: the object's lock follows the store. A bridge drawing is locked by default (P16: IsLocked = false makes it draggable).</summary>
        private static void ApplyLock(Helper owner, string tag, bool locked)
        {
            var tool = FindTool(owner, tag);
            if (tool == null) return;
            try
            {
                tool.IsLocked = locked;
                lock (AppliedLock) AppliedLock[ObjectKey(owner, tag)] = locked;
            }
            catch (Exception ex) { BridgeLog.Error("lock: " + ex.GetType().Name + ": " + ex.Message); }
        }

        /// <summary>
        /// Owner's decision 2026-10-18: what he does by hand to an agent drawing is kept. Inside the helper's RunOnChart. For each agent
        /// drawing on this chart: a lock that differs from the one the bridge last applied was changed by hand (right-click, Lock), so the
        /// store follows; a drawing that is unlocked (in the store or now by hand) has its live anchors read into the store, so a move
        /// with the mouse survives the next repaint, a re-lock and a list. True when the store changed.
        /// </summary>
        private bool AdoptFromChart(Helper helper)
        {
            var cc = ChartRegistry.FindChartOf(helper);
            var key = Key(cc);
            if (key == null) return false;
            var bars = helper.GetBars();
            double tick = bars != null && bars.Instrument != null ? bars.Instrument.MasterInstrument.TickSize : 0.25;
            var tz = BridgeHost.DisplayTimeZone;
            bool changed = false;
            foreach (var d in store.ForChart(key))
            {
                var tool = FindTool(helper, d.Tag);
                if (tool == null) continue;
                try
                {
                    bool handChanged;
                    lock (AppliedLock)
                    {
                        bool applied;
                        handChanged = AppliedLock.TryGetValue(ObjectKey(helper, d.Tag), out applied) && applied != tool.IsLocked;
                    }
                    if (handChanged)
                    {
                        if (store.SetLockFromChart(d.Tag, tool.IsLocked)) changed = true;
                        lock (AppliedLock) AppliedLock[ObjectKey(helper, d.Tag)] = tool.IsLocked;
                    }
                    if (!tool.IsLocked)
                    {
                        var live = new List<Anchor>();
                        foreach (var a in tool.Anchors)
                            if (a != null) live.Add(new Anchor { Time = a.Time.Year > 1990 ? ToWire(a.Time, tz) : null, Price = a.Price });
                        if (store.AdoptAnchors(d.Tag, live, tick)) changed = true;
                    }
                }
                catch (Exception ex) { BridgeLog.Error("adopt " + d.Tag + ": " + ex.GetType().Name + ": " + ex.Message); }
            }
            return changed;
        }

        /// <summary>Before a list, a patch or a display change: adopt on every ready chart (only when some drawing is unlocked or was applied), then save.</summary>
        private void SyncFromCharts()
        {
            bool any = false;
            foreach (var h in ChartRegistry.ReadyHelpers())
            {
                try
                {
                    var cc = ChartRegistry.FindChartOf(h);
                    var chartId = cc != null ? ChartRegistry.IdFor(cc) : null;
                    if (chartId == null) continue;
                    var k = Key(cc);
                    if (k == null || store.ForChart(k).Count == 0) continue;   // nothing of ours there: no need to go to that chart's thread
                    any |= Run(h, chartId, () => AdoptFromChart(h));
                }
                catch (Exception ex) { BridgeLog.Error("sync drawings: " + ex.GetType().Name + ": " + ex.Message); }
            }
            if (any) Save();
        }

        /// <summary>
        /// D-034 tools, each with NinjaTrader's own Draw method (NinjaScript sources in bin\Custom\DrawingTools, read only).
        /// Lines keep full stroke opacity; shapes use style.opacity as their fill.
        /// </summary>
        private static void DrawTool(Helper owner, Drawing d, EffectiveDisplay eff)
        {
            var tz = BridgeHost.DisplayTimeZone;
            var a = d.Anchors;
            Func<int, DateTime> t = i => Local(a[i].Time.Value, tz);
            Func<int, double> p = i => a[i].Price;
            var color = MakeBrush(d.Style.Color);
            var outline = MakeBrush(d.Style.Outline ?? d.Style.Color);
            var dash = Dash(d.Style.Dash);
            int width = d.Style.Width;
            int fill = d.Style.Opacity;
            string tag = d.Tag;
            switch (d.Kind)
            {
                case "line":
                    ReplaceIfOtherType(owner, tag, "Line");
                    DT.Draw.Line(owner, tag, false, t(0), p(0), t(1), p(1), color, dash, width);
                    break;
                case "ray":
                    ReplaceIfOtherType(owner, tag, "Ray");
                    DT.Draw.Ray(owner, tag, t(0), p(0), t(1), p(1), color, dash, width, true);
                    break;
                case "extendedLine":
                    ReplaceIfOtherType(owner, tag, "ExtendedLine");
                    DT.Draw.ExtendedLine(owner, tag, t(0), p(0), t(1), p(1), color, dash, width);
                    break;
                case "arrowLine":
                    ReplaceIfOtherType(owner, tag, "ArrowLine");
                    DT.Draw.ArrowLine(owner, tag, false, t(0), p(0), t(1), p(1), color, dash, width, true);
                    break;
                case "vline":
                    ReplaceIfOtherType(owner, tag, "VerticalLine");
                    DT.Draw.VerticalLine(owner, tag, t(0), color, dash, width);
                    break;
                case "rectangle":
                {
                    ReplaceIfOtherType(owner, tag, "Rectangle");
                    var r = DT.Draw.Rectangle(owner, tag, false, t(0), p(0), t(1), p(1), outline, color, fill, true);
                    if (r != null) r.OutlineStroke = new NinjaTrader.Gui.Stroke(outline, dash, width, d.Style.OutlineOpacity);
                    break;
                }
                case "ellipse":
                {
                    ReplaceIfOtherType(owner, tag, "Ellipse");
                    var e = DT.Draw.Ellipse(owner, tag, false, t(0), p(0), t(1), p(1), outline, color, fill);
                    if (e != null) e.OutlineStroke = new NinjaTrader.Gui.Stroke(outline, dash, width, d.Style.OutlineOpacity);
                    break;
                }
                case "triangle":
                {
                    ReplaceIfOtherType(owner, tag, "Triangle");
                    var tr = DT.Draw.Triangle(owner, tag, false, t(0), p(0), t(1), p(1), t(2), p(2), outline, color, fill);
                    if (tr != null) tr.OutlineStroke = new NinjaTrader.Gui.Stroke(outline, dash, width, d.Style.OutlineOpacity);
                    break;
                }
                case "regionX":
                {
                    ReplaceIfOtherType(owner, tag, "RegionHighlightX");
                    var rx = DT.Draw.RegionHighlightX(owner, tag, t(0), t(1), outline, color, fill);
                    // Same as the Y band: the border is the OutlineStroke.
                    if (rx != null) rx.OutlineStroke = new NinjaTrader.Gui.Stroke(outline, dash, width, d.Style.OutlineOpacity);
                    break;
                }
                case "text":
                    ReplaceIfOtherType(owner, tag, "Text");
                    DT.Draw.Text(owner, tag, false, d.Text, t(0), p(0), 0, color, new NinjaTrader.Gui.Tools.SimpleFont("Arial", 12),
                        System.Windows.TextAlignment.Center, null, null, 0);
                    break;
                case "marker":
                    DrawMarker(owner, d, t(0), p(0), color);
                    break;
                case "fibRetracement":
                    ReplaceIfOtherType(owner, tag, "FibonacciRetracements");
                    DT.Draw.FibonacciRetracements(owner, tag, false, t(0), p(0), t(1), p(1));
                    break;
                case "fibExtension":
                    ReplaceIfOtherType(owner, tag, "FibonacciExtensions");
                    DT.Draw.FibonacciExtensions(owner, tag, false, t(0), p(0), t(1), p(1), t(2), p(2));
                    break;
                case "riskReward":
                    // anchor 0 = entry, anchor 1 = stop; the target comes from the ratio (NinjaTrader's Risk-Reward tool).
                    ReplaceIfOtherType(owner, tag, "RiskReward");
                    DT.Draw.RiskReward(owner, tag, false, t(0), p(0), t(1), p(1), d.Ratio ?? 1, true);
                    break;
            }
        }

        private static void DrawMarker(Helper owner, Drawing d, DateTime time, double price, Brush color)
        {
            var names = new Dictionary<string, string>
            {
                { "arrowUp", "ArrowUp" }, { "arrowDown", "ArrowDown" }, { "dot", "Dot" }, { "diamond", "Diamond" },
                { "square", "Square" }, { "triangleUp", "TriangleUp" }, { "triangleDown", "TriangleDown" },
            };
            ReplaceIfOtherType(owner, d.Tag, names[d.Marker]);
            switch (d.Marker)
            {
                case "arrowUp": DT.Draw.ArrowUp(owner, d.Tag, false, time, price, color); break;
                case "arrowDown": DT.Draw.ArrowDown(owner, d.Tag, false, time, price, color); break;
                case "dot": DT.Draw.Dot(owner, d.Tag, false, time, price, color); break;
                case "diamond": DT.Draw.Diamond(owner, d.Tag, false, time, price, color); break;
                case "square": DT.Draw.Square(owner, d.Tag, false, time, price, color); break;
                case "triangleUp": DT.Draw.TriangleUp(owner, d.Tag, false, time, price, color); break;
                case "triangleDown": DT.Draw.TriangleDown(owner, d.Tag, false, time, price, color); break;
            }
        }

        private const int OpenEndBars = 20;

        private static DateTime OpenEnd(global::NinjaTrader.Data.Bars bars)
        {
            int n = bars.Count;
            var last = bars.GetTime(n - 1);
            var step = n > 1 ? last - bars.GetTime(n - 2) : TimeSpan.FromMinutes(1);
            if (step <= TimeSpan.Zero || step > TimeSpan.FromDays(7)) step = TimeSpan.FromMinutes(1);
            return last + TimeSpan.FromTicks(step.Ticks * OpenEndBars);
        }

        /// <summary>A tag drawn before as another tool type (e.g. a zone that gained or lost its times) is removed first.</summary>
        private static void ReplaceIfOtherType(Helper owner, string tag, string typeName)
        {
            var existing = FindTool(owner, tag);
            if (existing != null && existing.GetType().Name != typeName) owner.RemoveDrawObject(tag);
        }

        /// <summary>
        /// Called at each bar close (EventSources.BarClosed): charts that show an open-ended rectangle are repainted so the
        /// rectangle keeps reaching past the last bar. Nothing to do for full-width zones and lines.
        /// </summary>
        public static void OnBarClosed(ChartControl cc)
        {
            var h = current;
            if (h == null || cc == null) return;
            var key = Key(cc);
            if (key == null || !h.store.ForChart(key).Any(d => d.IsZone && d.From.HasValue && !d.To.HasValue)) return;
            var helper = ChartRegistry.HelperOn(cc);
            if (helper == null) return;
            Task.Run(() =>
            {
                try { h.Paint(helper); }
                catch (Exception ex) { BridgeLog.Error("extend drawings: " + ex.GetType().Name + ": " + ex.Message); }
            });
        }

        // ---- hand and indicator drawings ----

        /// <summary>Every drawing on the chart that is not ours: IsUserDrawn → user, anything else → indicator (D-014).</summary>
        private static List<ForeignDrawing> ReadForeign(Helper helper, string chartId, ChartControl cc)
        {
            var list = new List<ForeignDrawing>();
            var instrument = helper.GetBars() != null && helper.GetBars().Instrument != null ? helper.GetBars().Instrument.FullName : null;
            var tz = BridgeHost.DisplayTimeZone;
            foreach (var dt in helper.DrawObjects.ToList().OfType<DT.DrawingTool>())
            {
                if (dt.Tag == null) continue;
                if (dt.Tag.StartsWith(AgentPrefix, StringComparison.Ordinal) && !dt.IsUserDrawn) continue;   // ours
                bool user = dt.IsUserDrawn;
                var f = new ForeignDrawing
                {
                    Tag = dt.Tag, Owner = user ? "user" : "indicator", Kind = (user ? "user:" : "indicator:") + dt.GetType().Name,
                    ChartId = chartId, Instrument = instrument,
                };
                foreach (var a in dt.Anchors)
                    if (a != null) f.Anchors.Add(new Anchor { Time = ToWire(a.Time, tz), Price = a.Price });
                if (user) foreach (var s in StyleFieldsOf(dt)) f.StyleFields.Add(s);
                list.Add(f);
            }
            return list;
        }

        private static IEnumerable<string> StyleFieldsOf(DT.DrawingTool dt)
        {
            var t = dt.GetType();
            if (t.GetProperty("Stroke") != null && t.GetProperty("Stroke").PropertyType == typeof(NinjaTrader.Gui.Stroke))
                return new[] { "color", "width", "dash", "opacity" };
            var fields = new List<string>();
            if (t.GetProperty("OutlineStroke") != null) fields.AddRange(new[] { "color", "width", "dash" });
            if (t.GetProperty("AreaOpacity") != null) fields.Add("opacity");
            return fields;
        }

        private List<ForeignDrawing> ReadAllForeign()
        {
            var all = new List<ForeignDrawing>();
            foreach (var h in ChartRegistry.ReadyHelpers())
            {
                var cc = ChartRegistry.FindChartOf(h);
                if (cc == null) continue;
                var id = ChartRegistry.IdFor(cc);
                try { all.AddRange(Run(h, id, () => ReadForeign(h, id, cc))); }
                catch (BridgeException ex) { BridgeLog.Error("read drawings on " + id + ": " + ex.Message); }
            }
            return all;
        }

        private static DT.DrawingTool FindTool(Helper helper, string tag)
        {
            return helper.DrawObjects.ToList().OfType<DT.DrawingTool>().FirstOrDefault(d => d.Tag == tag);
        }

        /// <summary>D-024: moves / restyles one hand drawing. The old values go to the bridge log first (API.md §5.5).</summary>
        private static ForeignDrawing ApplyToHandDrawing(Helper helper, ChartControl cc, UserChange c)
        {
            var dt = FindTool(helper, c.Before.Tag);
            if (dt == null) throw new BridgeException(ErrorCode.DrawingNotFound, "The drawing '" + c.Before.Tag + "' is no longer on the chart.", Details("tag", c.Before.Tag));
            BridgeLog.Info("hand drawing before change: " + Describe(dt));
            var tz = BridgeHost.DisplayTimeZone;
            var anchors = dt.Anchors.Where(a => a != null).ToList();
            var bars = helper.GetBars();
            double tick = bars != null && bars.Instrument != null ? bars.Instrument.MasterInstrument.TickSize : 0.25;
            if (c.MoveTicks.HasValue)
                foreach (var a in anchors) a.Price = DrawingStore.RoundToTick(a.Price + c.MoveTicks.Value * tick, tick);
            foreach (var ch in c.Anchors)
            {
                if (ch.Index >= anchors.Count) continue;
                if (ch.Price.HasValue) anchors[ch.Index].Price = ch.Price.Value;
                if (ch.Time.HasValue) anchors[ch.Index].Time = Local(ch.Time.Value, tz);
            }
            ApplyStroke(dt, c);
            dt.ForceRefresh();
            cc.InvalidateVisual();
            BridgeLog.Info("hand drawing after change: " + Describe(dt));
            var chartId = ChartRegistry.IdFor(cc);
            return ReadForeign(helper, chartId, cc).First(f => f.Tag == c.Before.Tag);
        }

        private static void ApplyStroke(DT.DrawingTool dt, UserChange c)
        {
            if (c.Color == null && !c.Width.HasValue && c.Dash == null && !c.Opacity.HasValue) return;
            var t = dt.GetType();
            var strokeProp = t.GetProperty("Stroke") ?? t.GetProperty("OutlineStroke");
            var old = strokeProp != null ? strokeProp.GetValue(dt) as NinjaTrader.Gui.Stroke : null;
            if (strokeProp != null && old != null && (c.Color != null || c.Width.HasValue || c.Dash != null || (c.Opacity.HasValue && t.GetProperty("AreaOpacity") == null)))
            {
                var brush = c.Color != null ? MakeBrush(c.Color) : old.Brush;
                var s = new NinjaTrader.Gui.Stroke(brush, c.Dash != null ? Dash(c.Dash) : old.DashStyleHelper, c.Width.HasValue ? c.Width.Value : old.Width,
                    c.Opacity.HasValue && t.GetProperty("AreaOpacity") == null ? c.Opacity.Value : old.Opacity);
                strokeProp.SetValue(dt, s);
            }
            var area = t.GetProperty("AreaOpacity");
            if (c.Opacity.HasValue && area != null) area.SetValue(dt, c.Opacity.Value);
        }

        private static void RemoveUserDrawing(Helper helper, ChartControl cc, ForeignDrawing u)
        {
            var dt = FindTool(helper, u.Tag);
            if (dt == null) return;   // already gone
            BridgeLog.Info("hand drawing deleted on request (redraw by hand if needed): " + Describe(dt));
            helper.RemoveDrawObject(u.Tag);
            if (FindTool(helper, u.Tag) != null)
                throw new BridgeException(ErrorCode.Unsupported, "NinjaTrader did not remove the hand drawing '" + u.Tag + "' (PROBES §P8). Nothing was changed; delete it by hand.",
                    Details("probe", "P8"));
            cc.InvalidateVisual();
        }

        private static string Describe(DT.DrawingTool dt)
        {
            var parts = dt.Anchors.Where(a => a != null).Select(a => a.Time.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "@" + a.Price.ToString("R", CultureInfo.InvariantCulture));
            var t = dt.GetType();
            var stroke = (t.GetProperty("Stroke") ?? t.GetProperty("OutlineStroke"))?.GetValue(dt) as NinjaTrader.Gui.Stroke;
            var style = stroke != null ? " stroke " + stroke.Brush + " w" + stroke.Width + " " + stroke.DashStyleHelper + " op" + stroke.Opacity : "";
            return t.Name + " '" + dt.Tag + "' anchors " + string.Join(" ", parts) + style;
        }

        // ---- counts for the chart state (ChartStateHandler) ----

        /// <summary>agent / manual / indicator drawing counts on the chart. Call inside the helper's RunOnChart.</summary>
        internal static void Count(Helper helper, out int agent, out int manual, out int indicator)
        {
            agent = manual = indicator = 0;
            foreach (var dt in helper.DrawObjects.ToList().OfType<DT.DrawingTool>())
            {
                if (dt.Tag == null) continue;
                if (dt.IsUserDrawn) manual++;
                else if (dt.Tag.StartsWith(AgentPrefix, StringComparison.Ordinal)) agent++;
                else indicator++;
            }
        }

        // ---- helpers ----

        private void Save()
        {
            lock (saveGate) store.Save(dir);
        }

        /// <summary>On the chart's thread (T-076): the plan levels of this chart, agent drawings shown on it and its hand drawings.</summary>
        internal static global::AgentBridge.Core.Plans.DrawingLevels LevelsOnChart(Helper helper, string chartId, ChartControl cc)
        {
            var h = current;
            var key = Key(cc);
            var agent = h != null && key != null ? h.store.ForChart(key) : new List<Drawing>();
            return new global::AgentBridge.Core.Plans.DrawingLevels(agent, ReadForeign(helper, chartId, cc));
        }

        /// <summary>S8 (T-076): an agent drawing with this tag exists (any chart).</summary>
        internal static bool AgentDrawingExists(string tag)
        {
            var h = current;
            return h != null && tag != null && h.store.Find(tag) != null;
        }

        /// <summary>On the chart's thread (T-076, S8): the tags of the hand drawings on this chart.</summary>
        internal static HashSet<string> HandTagsOnChart(Helper helper, string chartId, ChartControl cc)
        {
            return new HashSet<string>(ReadForeign(helper, chartId, cc).Where(f => f.IsUser && f.Tag != null).Select(f => f.Tag), StringComparer.Ordinal);
        }

        internal static ChartKey Key(ChartControl cc)
        {
            if (cc == null || cc.PrimaryBars == null || cc.PrimaryBars.Bars == null || cc.PrimaryBars.Bars.Instrument == null) return null;
            var p = ChartsHandler.ToPeriod(cc.PrimaryBars.Bars.BarsPeriod);
            return p == null ? null : new ChartKey(cc.PrimaryBars.Bars.Instrument.FullName, p.Value + " " + p.Type);
        }

        private static string FirstChartShowing(Drawing d)
        {
            foreach (var h in ChartRegistry.ReadyHelpers())
            {
                var cc = ChartRegistry.FindChartOf(h);
                if (cc != null && d.ShowsOn(Key(cc))) return ChartRegistry.IdFor(cc);
            }
            return null;
        }

        private static double TickSize(string instrument)
        {
            var i = instrument != null ? global::NinjaTrader.Cbi.Instrument.GetInstrument(instrument, false) : null;
            return i != null ? i.MasterInstrument.TickSize : 0.25;
        }

        private static T Run<T>(Helper helper, string chartId, Func<T> f)
        {
            try { return helper.RunOnChart(f, TimeoutMs); }
            catch (TimeoutException) { throw new BridgeException(ErrorCode.Timeout, "The chart did not answer within 5 s.", Details("chartId", chartId)); }
            catch (InvalidOperationException ex) when (BarsHandler.HelperGone(ex)) { throw BarsHandler.Reloading(chartId); }
        }

        private static JsonValue Body(HttpRequest req)
        {
            if (string.IsNullOrEmpty(req.Body)) throw BridgeException.InvalidField("body", "A JSON body is required.");
            try { return BridgeJson.Parse(req.Body); }
            catch (JsonParseException) { throw BridgeException.InvalidField("body", "The body is not valid JSON."); }
        }

        private static Brush MakeBrush(string hex)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();   // DESIGN §6
            return b;
        }

        private static NinjaTrader.Gui.DashStyleHelper Dash(string dash)
        {
            return dash == "dash" ? NinjaTrader.Gui.DashStyleHelper.Dash : dash == "dot" ? NinjaTrader.Gui.DashStyleHelper.Dot : NinjaTrader.Gui.DashStyleHelper.Solid;
        }

        /// <summary>An instant → NinjaTrader's display-time-zone clock (bar times use it; inferred for anchors).</summary>
        private static DateTime Local(DateTimeOffset t, TimeZoneInfo tz)
        {
            return DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeFromUtc(t.UtcDateTime, tz), DateTimeKind.Unspecified);
        }

        private static DateTimeOffset? ToWire(DateTime displayTime, TimeZoneInfo tz)
        {
            if (displayTime == DateTime.MinValue || displayTime.Year < 1900) return null;
            try { return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(displayTime, DateTimeKind.Unspecified), tz)); }
            catch (ArgumentException) { return null; }
        }

        private static JsonValue Details(string key, string value) { return JsonValue.NewObject().Add(key, JsonValue.String(value)); }
    }
}
