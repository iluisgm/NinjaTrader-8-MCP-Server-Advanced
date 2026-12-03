using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using AgentBridge.Core.Config;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using AgentBridge.Core.Wire;

namespace AgentBridge.Core.Drawings
{
    /// <summary>A change to one of the trader's hand drawings (D-024), validated here and applied by the AddOn.</summary>
    public sealed class UserChange
    {
        public sealed class AnchorChange { public int Index; public double? Price; public DateTimeOffset? Time; }

        public ForeignDrawing Before;
        public int? MoveTicks;
        public IList<AnchorChange> Anchors = new List<AnchorChange>();
        public string Color, Dash;
        public int? Width, Opacity;
    }

    public sealed class PatchResult
    {
        /// <summary>Set for an agent drawing (already saved in the store).</summary>
        public Drawing Updated;
        /// <summary>Set for a hand drawing: the AddOn applies it on the chart.</summary>
        public UserChange User;
    }

    public sealed class DeleteResult
    {
        public sealed class Item { public string Tag, Owner, Kind; }

        public bool DryRun;
        public IList<Item> WouldDelete = new List<Item>();
        public string ConfirmId;
        public DateTimeOffset? ConfirmExpiresAt;
        /// <summary>Real call: every deleted tag (agent drawings are already gone from the store).</summary>
        public IList<string> Deleted = new List<string>();
        public IList<Drawing> AgentDeleted = new List<Drawing>();
        /// <summary>Real call: the hand drawings the AddOn must remove from their charts (and log, API.md §5.5).</summary>
        public IList<ForeignDrawing> UserToDelete = new List<ForeignDrawing>();

        public JsonValue ToJson(TimeZoneInfo tz)
        {
            if (DryRun)
            {
                var o = J.Obj().Add("wouldDelete", J.Arr(WouldDelete.Select(i => J.Obj().Add("tag", J.S(i.Tag)).Add("owner", J.S(i.Owner)).Add("kind", J.S(i.Kind)))));
                if (ConfirmId != null) o.Add("confirmId", J.S(ConfirmId)).Add("confirmExpiresAt", J.S(WireTime.Format(ConfirmExpiresAt.Value, tz)));
                return o;
            }
            return J.Obj().Add("deleted", J.Strs(Deleted)).Add("dryRun", J.B(false));
        }
    }

    /// <summary>The outcome of <see cref="DrawingStore.SetDisplay"/> (D-070).</summary>
    public sealed class DisplayResult
    {
        public bool DryRun;
        /// <summary>The chart whose override was set, or null when the drawing's own value was set.</summary>
        public ChartKey AppliedTo;
        /// <summary>Every matched drawing, in its state after the change (for a dry run: the state it would have).</summary>
        public IList<Drawing> Updated = new List<Drawing>();
        public int Changed;
        /// <summary>Per-chart overrides removed because the drawing's own value was set.</summary>
        public int ClearedOverrides;

        /// <summary>
        /// The wire answer. <paramref name="affectedPlans"/> and <paramref name="affectedAlerts"/> come from
        /// <see cref="DrawingUsage"/> (the AddOn knows the plans and alerts, the store does not); null = none.
        /// </summary>
        public JsonValue ToJson(JsonValue affectedPlans = null, JsonValue affectedAlerts = null)
        {
            var o = J.Obj()
                .Add("updated", J.Arr(Updated.OrderBy(d => d.Tag, StringComparer.Ordinal)
                    .Select(d => J.Obj().Add("tag", J.S(d.Tag)).Add("kind", J.S(d.Kind)).Add("display", d.Display.ToJson()))))
                .Add("scope", J.S(AppliedTo != null ? "chart" : "drawing"));
            o.Add("appliedTo", AppliedTo != null
                ? J.Obj().Add("instrument", J.S(AppliedTo.Instrument)).Add("period", J.S(AppliedTo.PeriodText)).Add("chartKey", J.S(AppliedTo.Key))
                : JsonValue.Null());
            return o.Add("changed", J.I(Changed)).Add("clearedOverrides", J.I(ClearedOverrides))
                .Add("affectedPlans", affectedPlans ?? J.Arr(new JsonValue[0]))
                .Add("affectedAlerts", affectedAlerts ?? J.Arr(new JsonValue[0]))
                .Add("dryRun", J.B(DryRun));
        }
    }


    /// <summary>
    /// The agent drawing store (API.md §5.5, §8; D-014, D-024): creates, patches and deletes agent drawings, validates
    /// changes to hand drawings, and runs the two-step delete for them. Hand and indicator drawings are passed in by the
    /// caller as read from the charts; the store keeps agent drawings only. Thread-safe. The clock is injected for tests.
    /// </summary>
    public sealed class DrawingStore
    {
        public const string FileName = "drawings.json";
        /// <summary>Written by this build. 2 adds display, overrides and style.outlineOpacity (D-070); version 1 files still load.</summary>
        public const int CurrentVersion = 2;
        /// <summary>A copy of the file as the build before D-070 wrote it, made once, before this build first saves.</summary>
        public const string PreDisplayBackupName = "drawings.pre-display.json";
        public const int MaxPerInstrument = 500;
        public const int MaxPerDelete = 200;
        public static readonly TimeSpan ConfirmTtl = TimeSpan.FromSeconds(120);

        private readonly object _lock = new object();
        private readonly Func<DateTimeOffset> _clock;
        private readonly List<Drawing> _drawings = new List<Drawing>();
        private readonly Dictionary<string, Pending> _pending = new Dictionary<string, Pending>(StringComparer.Ordinal);
        private int _nextZone = 1, _nextLine = 1, _nextDraw = 1;

        /// <summary>The version of the file this store was parsed from (1 = written before D-070); CurrentVersion for a new store.</summary>
        public int SourceVersion { get; private set; } = CurrentVersion;

        private sealed class Pending { public string SetHash; public DateTimeOffset Expires; }

        public DrawingStore(Func<DateTimeOffset> clock = null) { _clock = clock ?? (() => DateTimeOffset.UtcNow); }

        public IList<Drawing> All { get { lock (_lock) return _drawings.Select(d => d.Clone()).ToList(); } }

        /// <summary>
        /// The window's "Delete all agent drawings" button (D-060): forgets every drawing the agent made, on every chart, so
        /// the next paint removes them and nothing repaints them. Needs no agent. Hand-made and indicator drawings are not in
        /// this store, so they are never touched. Returns what was removed.
        /// </summary>
        public IList<Drawing> DeleteAllAgent()
        {
            lock (_lock)
            {
                var removed = _drawings.Select(d => d.Clone()).ToList();
                _drawings.Clear();
                return removed;
            }
        }

        public Drawing Find(string tag)
        {
            lock (_lock)
            {
                var d = _drawings.FirstOrDefault(x => x.Tag == tag);
                return d != null ? d.Clone() : null;
            }
        }

        /// <summary>The agent drawings that show on this chart (scope chart: same instrument and period).</summary>
        public IList<Drawing> ForChart(ChartKey chart)
        {
            lock (_lock) return _drawings.Where(d => d.ShowsOn(chart)).Select(d => d.Clone()).ToList();
        }

        // ---- create ----

        /// <summary>Stores a new agent drawing. Prices are rounded to <paramref name="tickSize"/>.</summary>
        public Drawing Create(DrawingSpec spec, ChartKey chart, double tickSize)
        {
            if (spec == null) throw new ArgumentNullException("spec");
            lock (_lock)
            {
                if (_drawings.Count(x => x.Instrument == chart.Instrument) >= MaxPerInstrument)
                    throw new BridgeException(ErrorCode.LimitExceeded, "At most " + MaxPerInstrument + " agent drawings per instrument. Delete some first.",
                        JsonValue.NewObject().Add("max", JsonValue.Number((long)MaxPerInstrument)));
                var now = _clock();
                if (spec.IsTool)
                {
                    bool timeOnly = ToolKinds.Kinds[spec.Kind].TimeOnly;
                    var t = new Drawing
                    {
                        Tag = "AB_D_" + (_nextDraw++).ToString("D4", CultureInfo.InvariantCulture),
                        Kind = spec.Kind, Scope = spec.Scope, Instrument = chart.Instrument, PeriodText = chart.PeriodText,
                        Anchors = spec.Anchors.Select(a => new Anchor { Time = a.Time, Price = timeOnly ? 0 : RoundToTick(a.Price, tickSize) }).ToList(),
                        Text = spec.Text, Marker = spec.Marker, Ratio = spec.Ratio,
                        Label = spec.Label, Style = spec.Style.Clone(), CreatedAt = now, UpdatedAt = now,
                    };
                    ToolKinds.Validate(t.Kind, t.Anchors);   // again after rounding
                    _drawings.Add(t);
                    return t.Clone();
                }
                var d = new Drawing
                {
                    Tag = spec.Kind == "zone" ? "AB_Z_" + (_nextZone++).ToString("D4", CultureInfo.InvariantCulture)
                                              : "AB_L_" + (_nextLine++).ToString("D4", CultureInfo.InvariantCulture),
                    Kind = spec.Kind, Scope = spec.Scope, Instrument = chart.Instrument, PeriodText = chart.PeriodText,
                    Top = Round(spec.Top, tickSize), Bottom = Round(spec.Bottom, tickSize), Price = Round(spec.Price, tickSize),
                    From = spec.From, To = spec.To, Label = spec.Label, Style = spec.Style.Clone(),
                    CreatedAt = now, UpdatedAt = now,
                };
                if (d.IsZone && d.Top <= d.Bottom) throw BridgeException.InvalidField("top", "top must be above bottom (after rounding to the tick).");
                _drawings.Add(d);
                return d.Clone();
            }
        }

        // ---- patch ----

        public PatchResult Patch(string tag, JsonValue body, double tickSize, IList<ForeignDrawing> foreign)
        {
            if (body == null || body.Kind != JsonKind.Object) throw BridgeException.InvalidField("body", "The body must be a JSON object.");
            if (body.Count == 0) throw BridgeException.InvalidField("body", "Nothing to change.");
            lock (_lock)
            {
                var index = _drawings.FindIndex(x => x.Tag == tag);
                if (index >= 0) return new PatchResult { Updated = PatchAgent(index, body, tickSize) };
            }
            var f = (foreign ?? new List<ForeignDrawing>()).FirstOrDefault(x => x.Tag == tag);
            if (f == null) throw NotFound(tag);
            if (!f.IsUser) throw IndicatorDrawing(tag);
            return new PatchResult { User = PatchUser(f, body, tickSize) };
        }

        /// <summary>Call under _lock.</summary>
        private Drawing PatchAgent(int index, JsonValue body, double tickSize)
        {
            if (_drawings[index].IsTool) return PatchTool(index, body, tickSize);
            DrawingStyle.Guard(() => body.EnsureOnly("top", "bottom", "price", "from", "to", "label", "style", "moveTicks", "anchors"), null);
            if (body.Has("anchors")) throw BridgeException.InvalidField("anchors", "anchors is for the trader's hand drawings; use top/bottom/price/from/to on your own drawings.");
            var d = _drawings[index].Clone();
            int? move = OptInt(body, "moveTicks");
            if (move.HasValue)
            {
                foreach (var k in new[] { "top", "bottom", "price" })
                    if (body.Has(k)) throw BridgeException.InvalidField("moveTicks", "moveTicks cannot be combined with " + k + ".");
                double shift = move.Value * tickSize;
                if (d.Top.HasValue) d.Top = Round(d.Top + shift, tickSize);
                if (d.Bottom.HasValue) d.Bottom = Round(d.Bottom + shift, tickSize);
                if (d.Price.HasValue) d.Price = Round(d.Price + shift, tickSize);
            }
            if (body.Has("top")) d.Top = Round(RequiredPrice(body, "top"), tickSize);
            if (body.Has("bottom")) d.Bottom = Round(RequiredPrice(body, "bottom"), tickSize);
            if (body.Has("price")) d.Price = Round(RequiredPrice(body, "price"), tickSize);
            if (body.Has("from")) d.From = DrawingSpec.OptTime(body, "from");
            if (body.Has("to")) d.To = DrawingSpec.OptTime(body, "to");
            if (body.Has("label")) d.Label = DrawingSpec.OptLabel(body, "label");
            if (body.Has("style"))
            {
                DrawingStyle.CheckOutlineOpacityFor(d.Kind, body.Get("style"));
                d.Style.Apply(body.Get("style"), "style");
            }
            DrawingSpec.Validate(d.Kind, d.Top, d.Bottom, d.Price, d.From, d.To);
            if (d.Price.HasValue && d.Price <= 0 || d.Bottom.HasValue && d.Bottom <= 0)
                throw BridgeException.InvalidField("moveTicks", "The change would put a price at or below 0.");
            d.UpdatedAt = _clock();
            _drawings[index] = d;
            return d.Clone();
        }

        /// <summary>
        /// A D-034 tool drawing: moveTicks (all anchor prices), anchors [{index, price?, time?}], text, marker, ratio, label,
        /// style. Call under _lock.
        /// </summary>
        private Drawing PatchTool(int index, JsonValue body, double tickSize)
        {
            DrawingStyle.Guard(() => body.EnsureOnly("moveTicks", "anchors", "text", "marker", "ratio", "label", "style", "top", "bottom", "price", "from", "to"), null);
            var d = _drawings[index].Clone();
            foreach (var k in new[] { "top", "bottom", "price", "from", "to" })
                if (body.Has(k)) throw BridgeException.InvalidField(k, "A " + d.Kind + " is placed by anchors: use anchors or moveTicks, not " + k + ".");
            var rule = ToolKinds.Kinds[d.Kind];
            int? move = OptInt(body, "moveTicks");
            if (move.HasValue)
            {
                if (rule.TimeOnly) throw BridgeException.InvalidField("moveTicks", "A " + d.Kind + " has no price to move.");
                foreach (var a in d.Anchors) a.Price = RoundToTick(a.Price + move.Value * tickSize, tickSize);
            }
            if (body.Has("anchors"))
            {
                var arr = body.Get("anchors");
                if (arr.Kind != JsonKind.Array || arr.Count == 0) throw BridgeException.InvalidField("anchors", "anchors must be a non-empty array of { index, price?, time? }.");
                var seen = new HashSet<int>();
                foreach (var a in arr.Items)
                {
                    if (a.Kind != JsonKind.Object) throw BridgeException.InvalidField("anchors", "Each anchor change must be an object { index, price?, time? }.");
                    DrawingStyle.Guard(() => a.EnsureOnly("index", "price", "time"), "anchors");
                    int i = OptInt(a, "index") ?? -1;
                    if (i < 0 || i >= d.Anchors.Count) throw BridgeException.InvalidField("anchors.index", "anchors.index must be 0.." + (d.Anchors.Count - 1) + " for this " + d.Kind + ".");
                    if (!seen.Add(i)) throw BridgeException.InvalidField("anchors.index", "anchor " + i + " is listed twice.");
                    var p = DrawingSpec.OptPrice(a, "price");
                    if (p.HasValue && rule.TimeOnly) throw BridgeException.InvalidField("anchors.price", "A " + d.Kind + " is placed by time only.");
                    if (p.HasValue && move.HasValue) throw BridgeException.InvalidField("moveTicks", "moveTicks cannot be combined with anchor prices.");
                    var t = DrawingSpec.OptTime(a, "time");
                    if (!p.HasValue && !t.HasValue) throw BridgeException.InvalidField("anchors", "anchor " + i + " changes nothing (give price and/or time).");
                    if (p.HasValue) d.Anchors[i].Price = RoundToTick(p.Value, tickSize);
                    if (t.HasValue) d.Anchors[i].Time = t;
                }
            }
            if (body.Has("text"))
            {
                if (d.Kind != "text") throw BridgeException.InvalidField("text", "text is only for kind text.");
                var v = body.Get("text");
                if (v.Kind != JsonKind.String || v.StringValue.Trim().Length == 0 || v.StringValue.Length > ToolKinds.MaxText)
                    throw BridgeException.InvalidField("text", "text must be 1 to " + ToolKinds.MaxText + " characters.");
                d.Text = v.StringValue;
            }
            if (body.Has("marker"))
            {
                if (d.Kind != "marker") throw BridgeException.InvalidField("marker", "marker is only for kind marker.");
                var v = body.Get("marker");
                if (v.Kind != JsonKind.String || !ToolKinds.Markers.Contains(v.StringValue))
                    throw BridgeException.InvalidField("marker", "marker must be one of " + string.Join(", ", ToolKinds.Markers) + ".");
                d.Marker = v.StringValue;
            }
            if (body.Has("ratio"))
            {
                if (d.Kind != "riskReward") throw BridgeException.InvalidField("ratio", "ratio is only for kind riskReward.");
                var v = body.Get("ratio");
                if (v.Kind != JsonKind.Number || v.NumberValue <= 0 || v.NumberValue > ToolKinds.MaxRatio)
                    throw BridgeException.InvalidField("ratio", "ratio must be above 0 and at most " + ToolKinds.MaxRatio + ".");
                d.Ratio = v.NumberValue;
            }
            if (body.Has("label")) d.Label = DrawingSpec.OptLabel(body, "label");
            if (body.Has("style"))
            {
                DrawingStyle.CheckOutlineOpacityFor(d.Kind, body.Get("style"));
                d.Style.Apply(body.Get("style"), "style");
            }
            if (!rule.TimeOnly && d.Anchors.Any(a => a.Price <= 0)) throw BridgeException.InvalidField("moveTicks", "The change would put a price at or below 0.");
            ToolKinds.Validate(d.Kind, d.Anchors);
            d.UpdatedAt = _clock();
            _drawings[index] = d;
            return d.Clone();
        }

        private static UserChange PatchUser(ForeignDrawing f, JsonValue body, double tickSize)
        {
            foreach (var p in body.Properties)
                if (p.Key != "moveTicks" && p.Key != "anchors" && p.Key != "style")
                    throw BridgeException.InvalidField(p.Key, "A hand drawing accepts only moveTicks, anchors and style (color, width, dash, opacity); not '" + p.Key + "'.");
            var c = new UserChange { Before = f, MoveTicks = OptInt(body, "moveTicks") };
            if (body.Has("anchors"))
            {
                var arr = body.Get("anchors");
                if (arr.Kind != JsonKind.Array || arr.Count == 0) throw BridgeException.InvalidField("anchors", "'anchors' must be a non-empty array.");
                var seen = new HashSet<int>();
                foreach (var a in arr.Items)
                {
                    if (a.Kind != JsonKind.Object) throw BridgeException.InvalidField("anchors", "Each anchor must be an object {index, price?, time?}.");
                    DrawingStyle.Guard(() => a.EnsureOnly("index", "price", "time"), "anchors");
                    int i = OptInt(a, "index") ?? -1;
                    if (i < 0 || i >= f.Anchors.Count) throw BridgeException.InvalidField("anchors.index", "anchors.index must be 0.." + (f.Anchors.Count - 1) + " for this drawing.");
                    if (!seen.Add(i)) throw BridgeException.InvalidField("anchors.index", "anchor " + i + " is listed twice.");
                    var ch = new UserChange.AnchorChange { Index = i, Price = Round(DrawingSpec.OptPrice(a, "price"), tickSize), Time = DrawingSpec.OptTime(a, "time") };
                    if (!ch.Price.HasValue && !ch.Time.HasValue) throw BridgeException.InvalidField("anchors", "anchor " + i + " changes nothing (give price and/or time).");
                    if (ch.Price.HasValue && c.MoveTicks.HasValue) throw BridgeException.InvalidField("moveTicks", "moveTicks cannot be combined with anchor prices.");
                    c.Anchors.Add(ch);
                }
            }
            if (body.Has("style"))
            {
                var s = body.Get("style");
                if (s.Kind != JsonKind.Object) throw BridgeException.InvalidField("style", "'style' must be an object.");
                foreach (var p in s.Properties)
                {
                    if (p.Key != "color" && p.Key != "width" && p.Key != "dash" && p.Key != "opacity")
                        throw BridgeException.InvalidField("style." + p.Key, "A hand drawing's style takes color, width, dash or opacity; not '" + p.Key + "'.");
                    if (!f.StyleFields.Contains(p.Key))
                        throw BridgeException.InvalidField("style." + p.Key, "This drawing (" + f.Kind + ") has no " + p.Key + ".");
                }
                if (s.Has("color")) c.Color = DrawingStyle.ParseColor(s, "color", "style");
                if (s.Has("width")) c.Width = DrawingStyle.Range(s, "width", 1, 5, "style");
                if (s.Has("dash")) c.Dash = DrawingStyle.ParseDash(s, "style");
                if (s.Has("opacity")) c.Opacity = DrawingStyle.Range(s, "opacity", 0, 100, "style");
            }
            if (!c.MoveTicks.HasValue && c.Anchors.Count == 0 && c.Color == null && !c.Width.HasValue && c.Dash == null && !c.Opacity.HasValue)
                throw BridgeException.InvalidField("body", "Nothing to change.");
            return c;
        }

        // ---- delete ----

        /// <param name="foreign">Hand and indicator drawings on the charts, as read by the AddOn.</param>
        /// <param name="resolveChart">chartId → chart, or null if no open chart has it (for filter.chartId).</param>
        public DeleteResult Delete(JsonValue body, IList<ForeignDrawing> foreign, Func<string, ChartKey> resolveChart)
        {
            if (body == null || body.Kind != JsonKind.Object) throw BridgeException.InvalidField("body", "The body must be a JSON object.");
            DrawingStyle.Guard(() => body.EnsureOnly("tags", "filter", "dryRun", "confirmId"), null);
            bool hasTags = body.Has("tags") && body.Get("tags").Kind != JsonKind.Null;
            bool hasFilter = body.Has("filter") && body.Get("filter").Kind != JsonKind.Null;
            if (hasTags == hasFilter) throw BridgeException.InvalidField("tags", "Give exactly one of tags or filter.");
            bool dryRun = body.Has("dryRun") && body.Get("dryRun").Kind != JsonKind.Null && Guarded(() => body.GetBool("dryRun"));
            string confirmId = body.Has("confirmId") && body.Get("confirmId").Kind != JsonKind.Null ? Guarded(() => body.GetString("confirmId")) : null;
            foreign = foreign ?? new List<ForeignDrawing>();

            lock (_lock)
            {
                var agent = new List<Drawing>();
                var user = new List<ForeignDrawing>();
                if (hasTags) MatchTags(body.Get("tags"), foreign, agent, user);
                else
                {
                    var f = DrawingFilter.Parse(body.Get("filter"));
                    if (f.ChartId != null)
                    {
                        f.Chart = resolveChart != null ? resolveChart(f.ChartId) : null;
                        if (f.Chart == null)
                            throw new BridgeException(ErrorCode.ChartNotFound, "No open chart with id '" + f.ChartId + "'. Call list_charts.",
                                JsonValue.NewObject().Add("chartId", JsonValue.String(f.ChartId)));
                    }
                    agent.AddRange(_drawings.Where(d => f.Matches(d)));
                    user.AddRange(foreign.Where(u => f.Matches(u)));
                }
                if (agent.Count + user.Count > MaxPerDelete)
                    throw new BridgeException(ErrorCode.LimitExceeded, "At most " + MaxPerDelete + " drawings per delete; this matches " + (agent.Count + user.Count) + ". Narrow the filter.",
                        JsonValue.NewObject().Add("max", JsonValue.Number((long)MaxPerDelete)));

                var now = _clock();
                Expire(now);
                var r = new DeleteResult { DryRun = dryRun };
                string setHash = SetHash(agent.Select(d => d.Tag).Concat(user.Select(u => u.Tag)));
                if (dryRun)
                {
                    foreach (var d in agent) r.WouldDelete.Add(new DeleteResult.Item { Tag = d.Tag, Owner = "agent", Kind = d.Kind });
                    foreach (var u in user) r.WouldDelete.Add(new DeleteResult.Item { Tag = u.Tag, Owner = "user", Kind = u.Kind });
                    if (user.Count > 0)
                    {
                        r.ConfirmId = "d_" + RandomHex(8);
                        r.ConfirmExpiresAt = now + ConfirmTtl;
                        _pending[r.ConfirmId] = new Pending { SetHash = setHash, Expires = r.ConfirmExpiresAt.Value };
                    }
                    return r;
                }

                if (user.Count > 0)
                {
                    Pending p;
                    if (confirmId == null || !_pending.TryGetValue(confirmId, out p) || p.SetHash != setHash || now > p.Expires)
                        throw new BridgeException(ErrorCode.ConfirmationRequired,
                            "Deleting the trader's hand drawings needs a confirmId from a dry run of the same set, less than 2 minutes old. Run with dryRun=true, show the trader what would go, and ask.",
                            JsonValue.NewObject().Add("userDrawings", JsonValue.Number((long)user.Count)));
                    _pending.Remove(confirmId);
                }
                foreach (var d in agent)
                {
                    _drawings.RemoveAll(x => x.Tag == d.Tag);
                    r.AgentDeleted.Add(d.Clone());
                    r.Deleted.Add(d.Tag);
                }
                foreach (var u in user)
                {
                    r.UserToDelete.Add(u);
                    r.Deleted.Add(u.Tag);
                }
                return r;
            }
        }

        /// <summary>Call under _lock. Any indicator tag or unknown tag stops the whole delete.</summary>
        private void MatchTags(JsonValue tags, IList<ForeignDrawing> foreign, List<Drawing> agent, List<ForeignDrawing> user)
        {
            if (tags.Kind != JsonKind.Array || tags.Count == 0) throw BridgeException.InvalidField("tags", "'tags' must be a non-empty array of tags.");
            if (tags.Count > MaxPerDelete)
                throw new BridgeException(ErrorCode.LimitExceeded, "At most " + MaxPerDelete + " tags per delete.",
                    JsonValue.NewObject().Add("max", JsonValue.Number((long)MaxPerDelete)));
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var t in tags.Items)
            {
                if (t.Kind != JsonKind.String || t.StringValue.Length == 0) throw BridgeException.InvalidField("tags", "Each tag must be a non-empty string.");
                var tag = t.StringValue;
                if (!seen.Add(tag)) continue;
                var d = _drawings.FirstOrDefault(x => x.Tag == tag);
                if (d != null) { agent.Add(d); continue; }
                var f = foreign.FirstOrDefault(x => x.Tag == tag);
                if (f == null) throw NotFound(tag);
                if (!f.IsUser) throw IndicatorDrawing(tag);
                user.Add(f);
            }
        }

        // ---- display (D-070) ----

        public const int MaxPerDisplayChange = MaxPerDelete;

        /// <summary>
        /// set_drawing_display: { tags | filter, visible?, priceMarker?, layer?, locked?, onChart?, dryRun? }. Values are
        /// true/false (visible, priceMarker) or "behindBars"/"default" (layer); "inherit" removes this chart's override and
        /// needs onChart. Without onChart the drawing's own value is set and that property's per-chart overrides are cleared,
        /// so "hide it" means hidden everywhere it shows. Agent drawings only; riskReward, hand and indicator drawings are
        /// refused and nothing changes. All-or-nothing. Idempotent.
        /// </summary>
        /// <param name="foreign">Hand and indicator drawings on the charts, to name them in the refusal.</param>
        /// <param name="resolveChart">chartId → chart, or null if no open chart has it (onChart and filter.chartId).</param>
        public DisplayResult SetDisplay(JsonValue body, IList<ForeignDrawing> foreign, Func<string, ChartKey> resolveChart)
        {
            if (body == null || body.Kind != JsonKind.Object) throw BridgeException.InvalidField("body", "The body must be a JSON object.");
            DrawingStyle.Guard(() => body.EnsureOnly("tags", "filter", "visible", "priceMarker", "layer", "locked", "onChart", "dryRun"), null);
            bool hasTags = body.Has("tags") && body.Get("tags").Kind != JsonKind.Null;
            bool hasFilter = body.Has("filter") && body.Get("filter").Kind != JsonKind.Null;
            if (hasTags == hasFilter) throw BridgeException.InvalidField("tags", "Give exactly one of tags or filter.");
            bool dryRun = body.Has("dryRun") && body.Get("dryRun").Kind != JsonKind.Null && Guarded(() => body.GetBool("dryRun"));
            foreign = foreign ?? new List<ForeignDrawing>();

            var visible = TriBool(body, "visible");
            var marker = TriBool(body, "priceMarker");
            var layer = LayerValue(body);
            var locked = TriBool(body, "locked");
            if (locked.Inherit) throw BridgeException.InvalidField("locked", "'locked' must be true or false (it is not set per chart).");
            if (!visible.Set && !marker.Set && !layer.Set && !locked.Set)
                throw BridgeException.InvalidField("body", "Nothing to change: give visible, priceMarker, layer or locked.");

            ChartKey chart = null;
            string onChart = body.Has("onChart") && body.Get("onChart").Kind != JsonKind.Null ? Guarded(() => body.GetString("onChart")) : null;
            if (onChart != null)
            {
                chart = resolveChart != null ? resolveChart(onChart) : null;
                if (chart == null)
                    throw new BridgeException(ErrorCode.ChartNotFound, "No open chart with id '" + onChart + "'. Call list_charts.",
                        JsonValue.NewObject().Add("chartId", JsonValue.String(onChart)));
            }
            else if (visible.Inherit || marker.Inherit || layer.Inherit)
                throw BridgeException.InvalidField("onChart", "\"inherit\" removes a chart's override; give onChart (a chartId).");

            lock (_lock)
            {
                var matched = new List<Drawing>();
                if (hasTags)
                {
                    var tags = body.Get("tags");
                    if (tags.Kind != JsonKind.Array || tags.Count == 0) throw BridgeException.InvalidField("tags", "'tags' must be a non-empty array of tags.");
                    if (tags.Count > MaxPerDisplayChange)
                        throw new BridgeException(ErrorCode.LimitExceeded, "At most " + MaxPerDisplayChange + " tags per call.",
                            JsonValue.NewObject().Add("max", JsonValue.Number((long)MaxPerDisplayChange)));
                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var t in tags.Items)
                    {
                        if (t.Kind != JsonKind.String || t.StringValue.Length == 0) throw BridgeException.InvalidField("tags", "Each tag must be a non-empty string.");
                        if (!seen.Add(t.StringValue)) continue;
                        var d = _drawings.FirstOrDefault(x => x.Tag == t.StringValue);
                        if (d != null)
                        {
                            if (chart != null && !d.ShowsOn(chart))
                                throw BridgeException.InvalidField("onChart", "'" + d.Tag + "' is not shown on that chart (scope " + d.Scope + ", " + d.Instrument + " " + d.PeriodText + ").");
                            matched.Add(d);
                            continue;
                        }
                        var f = foreign.FirstOrDefault(x => x.Tag == t.StringValue);
                        if (f == null) throw NotFound(t.StringValue);
                        if (!f.IsUser) throw IndicatorDrawing(t.StringValue);
                        throw new BridgeException(ErrorCode.Unsupported, "'" + t.StringValue + "' is the trader's hand drawing; display controls cover the agent's own drawings only.",
                            JsonValue.NewObject().Add("tag", JsonValue.String(t.StringValue)));
                    }
                }
                else
                {
                    var f = DrawingFilter.Parse(body.Get("filter"));
                    if (f.Owner != "agent")
                        throw BridgeException.InvalidField("filter.owner", "Display controls cover the agent's own drawings only; leave filter.owner out.");
                    if (f.ChartId != null)
                    {
                        f.Chart = resolveChart != null ? resolveChart(f.ChartId) : null;
                        if (f.Chart == null)
                            throw new BridgeException(ErrorCode.ChartNotFound, "No open chart with id '" + f.ChartId + "'. Call list_charts.",
                                JsonValue.NewObject().Add("chartId", JsonValue.String(f.ChartId)));
                    }
                    matched.AddRange(_drawings.Where(d => f.Matches(d) && (chart == null || d.ShowsOn(chart))));
                }
                if (matched.Count > MaxPerDisplayChange)
                    throw new BridgeException(ErrorCode.LimitExceeded, "At most " + MaxPerDisplayChange + " drawings per call; this matches " + matched.Count + ". Narrow the filter.",
                        JsonValue.NewObject().Add("max", JsonValue.Number((long)MaxPerDisplayChange)));

                foreach (var d in matched)
                {
                    if (d.Kind == "riskReward")
                        throw new BridgeException(ErrorCode.Unsupported, "'" + d.Tag + "' is a risk-reward drawing; display controls do not touch it.",
                            JsonValue.NewObject().Add("tag", JsonValue.String(d.Tag)));
                    if (marker.Set && d.Kind != "hline")
                        throw new BridgeException(ErrorCode.Unsupported, "'" + d.Tag + "' is a " + d.Kind + "; only an hline has a price marker.",
                            JsonValue.NewObject().Add("tag", JsonValue.String(d.Tag)).Add("kind", JsonValue.String(d.Kind)));
                }

                var result = new DisplayResult { DryRun = dryRun, AppliedTo = chart };
                var now = _clock();
                foreach (var original in matched)
                {
                    var d = original.Clone();
                    var before = d.Display.Signature();
                    var disp = d.Display;
                    if (locked.Set) disp.Locked = locked.Value;   // the drawing's own value, on every chart
                    if (chart == null)
                    {
                        if (visible.Set)
                        {
                            disp.Visible = visible.Value;
                            result.ClearedOverrides += ClearOverrides(disp, o => { var had = o.Visible.HasValue; o.Visible = null; return had; });
                        }
                        if (marker.Set)
                        {
                            disp.PriceMarker = marker.Value;
                            result.ClearedOverrides += ClearOverrides(disp, o => { var had = o.PriceMarker.HasValue; o.PriceMarker = null; return had; });
                        }
                        if (layer.Set)
                        {
                            disp.Layer = layer.Text;
                            result.ClearedOverrides += ClearOverrides(disp, o => { var had = o.Layer != null; o.Layer = null; return had; });
                        }
                    }
                    else
                    {
                        DisplayOverride ov;
                        if (!disp.Overrides.TryGetValue(chart.Key, out ov)) { ov = new DisplayOverride(); disp.Overrides[chart.Key] = ov; }
                        if (visible.Set) ov.Visible = visible.Inherit ? (bool?)null : visible.Value;
                        if (marker.Set) ov.PriceMarker = marker.Inherit ? (bool?)null : marker.Value;
                        if (layer.Set) ov.Layer = layer.Inherit ? null : layer.Text;
                        if (ov.IsEmpty) disp.Overrides.Remove(chart.Key);
                    }
                    bool changed = disp.Signature() != before;
                    if (changed) { d.UpdatedAt = now; result.Changed++; }
                    result.Updated.Add(d);
                    if (changed && !dryRun)
                    {
                        var i = _drawings.FindIndex(x => x.Tag == d.Tag);
                        if (i >= 0) _drawings[i] = d;
                    }
                }
                return result;
            }
        }

        /// <summary>
        /// Owner's decision 2026-10-18: an agent drawing he unlocked and moved with the mouse keeps its new place. The AddOn reads the
        /// anchors of the live object and passes them here; the stored geometry follows (zone top/bottom and dates, line price, tool
        /// anchors) so the next repaint, a re-lock or a list does not put it back. Returns true when the stored drawing changed.
        /// An open-ended zone (To is null) stays open-ended. Only prices and times that moved by at least half a tick / a second count.
        /// </summary>
        public bool AdoptAnchors(string tag, IList<Anchor> live, double tickSize)
        {
            if (live == null || live.Count == 0) return false;
            lock (_lock)
            {
                var i = _drawings.FindIndex(x => x.Tag == tag);
                if (i < 0) return false;
                var d = _drawings[i].Clone();
                bool changed = false;
                double half = tickSize > 0 ? tickSize / 2 : 0.125;
                Func<double, double, bool> far = (a, b) => Math.Abs(a - b) >= half;
                Func<DateTimeOffset?, DateTimeOffset?, bool> later = (a, b) => a.HasValue && b.HasValue && Math.Abs((a.Value - b.Value).TotalSeconds) >= 1;
                if (d.IsTool)
                {
                    if (live.Count == d.Anchors.Count)
                    {
                        bool timeOnly = ToolKinds.Kinds[d.Kind].TimeOnly;
                        for (int k = 0; k < live.Count; k++)
                        {
                            var a = d.Anchors[k];
                            if (!timeOnly && far(a.Price, live[k].Price)) { a.Price = RoundToTick(live[k].Price, tickSize); changed = true; }
                            if (later(live[k].Time, a.Time)) { a.Time = live[k].Time; changed = true; }
                        }
                    }
                }
                else if (d.IsZone)
                {
                    if (live.Count >= 2)
                    {
                        double top = RoundToTick(Math.Max(live[0].Price, live[1].Price), tickSize), bottom = RoundToTick(Math.Min(live[0].Price, live[1].Price), tickSize);
                        if (top > bottom && (far(d.Top ?? 0, top) || far(d.Bottom ?? 0, bottom))) { d.Top = top; d.Bottom = bottom; changed = true; }
                        if (d.From.HasValue && live[0].Time.HasValue && live[1].Time.HasValue)
                        {
                            var from = live[0].Time.Value < live[1].Time.Value ? live[0].Time : live[1].Time;
                            var to = live[0].Time.Value < live[1].Time.Value ? live[1].Time : live[0].Time;
                            if (later(from, d.From)) { d.From = from; changed = true; }
                            if (d.To.HasValue && later(to, d.To)) { d.To = to; changed = true; }
                        }
                    }
                }
                else if (d.Price.HasValue)
                {
                    if (far(d.Price.Value, live[0].Price)) { d.Price = RoundToTick(live[0].Price, tickSize); changed = true; }
                }
                if (!changed) return false;
                d.UpdatedAt = _clock();
                _drawings[i] = d;
                return true;
            }
        }

        /// <summary>
        /// The trader changed a drawing's lock on the chart (right-click, Lock): the chart is right, the store follows.
        /// Returns true when the stored value changed.
        /// </summary>
        public bool SetLockFromChart(string tag, bool locked)
        {
            lock (_lock)
            {
                var i = _drawings.FindIndex(x => x.Tag == tag);
                if (i < 0 || _drawings[i].Display.Locked == locked) return false;
                var d = _drawings[i].Clone();
                d.Display.Locked = locked;
                d.UpdatedAt = _clock();
                _drawings[i] = d;
                return true;
            }
        }

        /// <summary>Clears one property on every per-chart override; drops overrides that become empty. Returns how many were cleared.</summary>
        private static int ClearOverrides(DrawingDisplay disp, Func<DisplayOverride, bool> clear)
        {
            int n = 0;
            foreach (var key in disp.Overrides.Keys.ToList())
            {
                if (clear(disp.Overrides[key])) n++;
                if (disp.Overrides[key].IsEmpty) disp.Overrides.Remove(key);
            }
            return n;
        }

        private struct Tri { public bool Set, Inherit, Value; public string Text; }

        private static Tri TriBool(JsonValue body, string key)
        {
            var t = new Tri();
            JsonValue v;
            if (!body.TryGet(key, out v) || v.Kind == JsonKind.Null) return t;
            t.Set = true;
            if (v.Kind == JsonKind.Bool) t.Value = v.BoolValue;
            else if (v.Kind == JsonKind.String && v.StringValue == "inherit") t.Inherit = true;
            else throw BridgeException.InvalidField(key, "'" + key + "' must be true, false or \"inherit\".");
            return t;
        }

        private static Tri LayerValue(JsonValue body)
        {
            var t = new Tri();
            JsonValue v;
            if (!body.TryGet("layer", out v) || v.Kind == JsonKind.Null) return t;
            t.Set = true;
            if (v.Kind == JsonKind.String && v.StringValue == "inherit") t.Inherit = true;
            else if (v.Kind == JsonKind.String && DrawingDisplay.IsLayer(v.StringValue)) t.Text = v.StringValue;
            else throw BridgeException.InvalidField("layer", "'layer' must be behindBars, default or \"inherit\".");
            return t;
        }

        private void Expire(DateTimeOffset now)
        {
            foreach (var k in _pending.Where(p => now > p.Value.Expires).Select(p => p.Key).ToList()) _pending.Remove(k);
        }

        // ---- persistence (drawings.json, API.md §8) ----

        public string ToJson()
        {
            lock (_lock)
            {
                var v = J.Obj()
                    .Add("version", J.I(CurrentVersion))
                    .Add("next", J.Obj().Add("zone", J.I(_nextZone)).Add("line", J.I(_nextLine)).Add("draw", J.I(_nextDraw)))
                    .Add("drawings", J.Arr(_drawings.Select(d => d.ToStore())));
                return JsonWriter.Serialize(v, true);
            }
        }

        public static DrawingStore Parse(string text, Func<DateTimeOffset> clock = null)
        {
            var o = BridgeJson.Parse(text);
            if (o.Kind != JsonKind.Object) throw new ArgumentException("drawings.json must be a JSON object");
            // Unknown keys are ignored (D-070): the schema only ever grows by optional fields.
            int version = o.GetInt("version");
            if (version != 1 && version != CurrentVersion) throw new ArgumentException("unknown drawings.json version");
            var s = new DrawingStore(clock) { SourceVersion = version };
            var next = o.Get("next");
            s._nextZone = next.GetInt("zone");
            s._nextLine = next.GetInt("line");
            if (next.Has("draw")) s._nextDraw = next.GetInt("draw");   // files written before D-034 have no "draw"
            var list = o.Get("drawings");
            if (list.Kind != JsonKind.Array) throw new ArgumentException("drawings must be an array");
            foreach (var item in list.Items)
            {
                var d = Drawing.FromStore(item);
                if (s._drawings.Any(x => x.Tag == d.Tag)) throw new ArgumentException("duplicate tag " + d.Tag);
                s._drawings.Add(d);
            }
            return s;
        }

        public void Save(string dir) { AtomicFile.WriteAllText(Path.Combine(dir, FileName), ToJson()); }

        /// <summary>
        /// Loads drawings.json (a missing file = empty store). A file that does not parse is renamed
        /// drawings.corrupt-&lt;timestamp&gt;.json and an empty store is returned with a warning for the window (API.md §8).
        /// </summary>
        public static DrawingStore Load(string dir, out string warning, Func<DateTimeOffset> clock = null)
        {
            warning = null;
            var path = Path.Combine(dir, FileName);
            if (!File.Exists(path)) return new DrawingStore(clock);
            try
            {
                var store = Parse(File.ReadAllText(path), clock);
                if (store.SourceVersion < CurrentVersion)
                {
                    // The first save will write version 2, which the build before D-070 cannot read (it would quarantine the
                    // file and paint nothing). Keep the old file so a rollback can put it back.
                    var backup = Path.Combine(dir, PreDisplayBackupName);
                    try { if (!File.Exists(backup)) File.Copy(path, backup); }
                    catch (IOException ex) { warning = "Could not back up drawings.json before the upgrade (" + ex.Message + ")."; }
                    catch (UnauthorizedAccessException ex) { warning = "Could not back up drawings.json before the upgrade (" + ex.Message + ")."; }
                }
                return store;
            }
            catch (Exception ex) when (ex is JsonParseException || ex is JsonFieldException || ex is ArgumentException
                                       || ex is FormatException || ex is InvalidOperationException || ex is BridgeException)
            {
                var stamp = DateTime.Now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
                var corrupt = Path.Combine(dir, "drawings.corrupt-" + stamp + ".json");
                File.Move(path, corrupt);
                warning = "drawings.json was invalid (" + ex.Message + "). It was renamed to " + Path.GetFileName(corrupt)
                          + " and the agent drawings start empty.";
                return new DrawingStore(clock);
            }
        }

        // ---- helpers ----

        public static double RoundToTick(double v, double tickSize)
        {
            if (tickSize <= 0) return v;
            return Math.Round(Math.Round(v / tickSize) * tickSize, 10);
        }

        private static double? Round(double? v, double tickSize) { return v.HasValue ? RoundToTick(v.Value, tickSize) : (double?)null; }

        private static double RequiredPrice(JsonValue o, string key)
        {
            var p = DrawingSpec.OptPrice(o, key);
            if (!p.HasValue) throw BridgeException.InvalidField(key, "'" + key + "' cannot be null.");
            return p.Value;
        }

        private static int? OptInt(JsonValue o, string key)
        {
            JsonValue v;
            if (!o.TryGet(key, out v) || v.Kind == JsonKind.Null) return null;
            if (v.Kind != JsonKind.Number || v.NumberValue != Math.Floor(v.NumberValue) || Math.Abs(v.NumberValue) > 100000)
                throw BridgeException.InvalidField(key, "'" + key + "' must be a whole number.");
            return (int)v.NumberValue;
        }

        private static T Guarded<T>(Func<T> f)
        {
            try { return f(); }
            catch (JsonFieldException ex) { throw BridgeException.InvalidField(ex.Field, ex.Message); }
        }

        private static string SetHash(IEnumerable<string> tags)
        {
            var joined = string.Join("\n", tags.OrderBy(t => t, StringComparer.Ordinal));
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(joined))).Replace("-", "");
        }

        private static string RandomHex(int chars)
        {
            var bytes = new byte[(chars + 1) / 2];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant().Substring(0, chars);
        }

        private static BridgeException NotFound(string tag)
        {
            return new BridgeException(ErrorCode.DrawingNotFound, "No drawing with tag '" + tag + "'. Call list_drawings.",
                JsonValue.NewObject().Add("tag", JsonValue.String(tag)));
        }

        private static BridgeException IndicatorDrawing(string tag)
        {
            return new BridgeException(ErrorCode.IndicatorDrawing, "'" + tag + "' belongs to an indicator or strategy and can never be changed or deleted. Nothing was changed.",
                JsonValue.NewObject().Add("tag", JsonValue.String(tag)));
        }
    }
}
