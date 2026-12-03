using System;
using System.Globalization;
using System.Text;
using AgentBridge.Core.Plans;

namespace AgentBridge.Core.Avatar
{
    /// <summary>
    /// What Kaze shows in the bridge window header (T-100, D-037, D-049; design/ideas/agent-avatar.md). The avatar only
    /// shows state: nothing here acts. <see cref="OnGuard"/> is the mockup's "Armed" moment (a plan is armed).
    /// </summary>
    public enum AvatarMoment
    {
        /// <summary>No agent call for a while: meditating.</summary>
        Idle,
        /// <summary>A call not long ago, nothing happening now: the standing portrait.</summary>
        Awake,
        /// <summary>A read call in the last few seconds.</summary>
        Reading,
        /// <summary>A change call in flight or just made.</summary>
        Working,
        /// <summary>A change call went through.</summary>
        Done,
        /// <summary>A plan was just drafted.</summary>
        Draft,
        /// <summary>At least one plan is armed (the trader armed it).</summary>
        OnGuard,
        /// <summary>A fill: one pass of the slash per fill.</summary>
        Fill,
        /// <summary>The agent's last call was refused (4xx/5xx).</summary>
        Refused,
        /// <summary>A data connection is lost or a plan is on hold.</summary>
        Worried,
    }

    /// <summary>How one finished agent request counts for the avatar.</summary>
    public enum AvatarCall
    {
        /// <summary>Not counted (e.g. the long poll on /v1/events, which is waiting, not reading).</summary>
        None,
        Read,
        Change,
        Draft,
        Refused,
    }

    /// <summary>Everything the moment depends on, taken by the AddOn from what the bridge already knows. Times are UTC.</summary>
    public sealed class AvatarInputs
    {
        public DateTime NowUtc;
        /// <summary>Change calls (not reads) that started and have not answered yet.</summary>
        public int ChangeCallsInFlight;
        public AvatarCall LastCall;
        /// <summary>When the last counted call answered; DateTime.MinValue when none.</summary>
        public DateTime LastCallUtc = DateTime.MinValue;
        public int PlansOnGuard;
        public int PlansHeld;
        public bool DataLost;
        /// <summary>The last execution the bridge saw; DateTime.MinValue when none.</summary>
        public DateTime LastFillUtc = DateTime.MinValue;
    }

    /// <summary>
    /// Picks the moment (T-100). Pure: no clock of its own (the time is an input), no I/O. Priority, highest first:
    /// worried &gt; fill &gt; refused &gt; on guard &gt; done &gt; working &gt; reading &gt; draft &gt; awake &gt; idle.
    /// A change call shows Working for <see cref="WorkingSeconds"/> after it answers (most answer in milliseconds, too fast to
    /// see in flight), then Done for <see cref="DoneSeconds"/>. These are what is *wanted* now; what is shown is decided by
    /// <see cref="AvatarSequencer"/>, which lets every move play to its end and hold (T-138).
    /// </summary>
    public static class AvatarMoments
    {
        public const double FillSeconds = 3.4;       // one 3.2 s pass of the slash, plus a beat
        public const double RefusedSeconds = 4.0;
        public const double WorkingSeconds = 1.2;
        public const double DoneSeconds = 2.4;
        public const double ReadingSeconds = 3.0;
        public const double DraftSeconds = 10.0;
        public const double IdleSeconds = 60.0;

        public static AvatarMoment Pick(AvatarInputs i)
        {
            if (i == null) return AvatarMoment.Idle;
            if (i.DataLost || i.PlansHeld > 0) return AvatarMoment.Worried;
            if (Within(i.NowUtc, i.LastFillUtc, FillSeconds)) return AvatarMoment.Fill;

            double since = Since(i.NowUtc, i.LastCallUtc);
            if (i.LastCall == AvatarCall.Refused && since < RefusedSeconds) return AvatarMoment.Refused;
            if (i.PlansOnGuard > 0) return AvatarMoment.OnGuard;
            if (i.ChangeCallsInFlight > 0) return AvatarMoment.Working;
            if (i.LastCall == AvatarCall.Change && since < WorkingSeconds + DoneSeconds)
                return since >= WorkingSeconds ? AvatarMoment.Done : AvatarMoment.Working;
            if (i.LastCall == AvatarCall.Read && since < ReadingSeconds) return AvatarMoment.Reading;
            if (i.LastCall == AvatarCall.Draft && since < DraftSeconds) return AvatarMoment.Draft;
            return since < IdleSeconds ? AvatarMoment.Awake : AvatarMoment.Idle;
        }

        /// <summary>Seconds from <paramref name="then"/> to <paramref name="now"/>; infinity when <paramref name="then"/> is unset.</summary>
        private static double Since(DateTime now, DateTime then)
        {
            if (then == DateTime.MinValue) return double.PositiveInfinity;
            return (now - then).TotalSeconds;
        }

        private static bool Within(DateTime now, DateTime then, double seconds)
        {
            double s = Since(now, then);
            return s >= 0 && s < seconds;
        }
    }

    /// <summary>How a finished request counts (T-100). Every request the router handled comes from the agent.</summary>
    public static class AvatarCalls
    {
        public static AvatarCall Classify(string method, string path, int status)
        {
            if (string.IsNullOrEmpty(method) || string.IsNullOrEmpty(path)) return AvatarCall.None;
            string p = path.Split('?')[0].TrimEnd('/');
            if (method == "GET" && p == "/v1/events") return AvatarCall.None;   // the long poll waits; it is not reading
            if (method == "POST" && p == "/v1/notices") return AvatarCall.None;   // WP-B5: a silent note is shown by the notice board, so the call itself does not move Kaze or replace his line with a tool line
            if (status >= 400) return AvatarCall.Refused;
            if (method == "GET") return AvatarCall.Read;
            if (method == "POST" && p == "/v1/plans/check") return AvatarCall.Read;   // a dry run reads the market
            if ((method == "POST" && p == "/v1/plans") || (method == "PUT" && p.StartsWith("/v1/plans/", StringComparison.Ordinal))) return AvatarCall.Draft;
            return AvatarCall.Change;
        }
    }

    /// <summary>The MCP client's name (optional X-NT8Bridge-Client header) and its colour. Shown on screen, so cleaned.</summary>
    public static class AvatarClient
    {
        public const int MaxLength = 32;

        /// <summary>The client colours (D-037): Orange (default), Rose, Violet, Teal, Slate. No red (ARMED only), no gold.</summary>
        public static readonly string[] Colours = { "#ff7a1a", "#ff5c8a", "#9d8cff", "#3fb6b2", "#8aa4c8" };

        /// <summary>Letters, digits, '.', '_', '-' and spaces only, trimmed, at most 32 characters; null when nothing is left.</summary>
        public static string Clean(string raw)
        {
            if (raw == null) return null;
            var sb = new StringBuilder();
            foreach (char c in raw)
            {
                if (sb.Length >= MaxLength) break;
                if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '.' || c == '_' || c == '-' || c == ' ')
                    sb.Append(c);
            }
            string s = sb.ToString().Trim();
            return s.Length == 0 ? null : s;
        }

        /// <summary>
        /// The name as people say it (T-138): "claude-code" becomes "Claude Code", "claude-ai" and "claude.ai" become
        /// "Claude"; any other name: '-', '_' and '.' become spaces and each word starts with a capital letter. Null when
        /// there is no name. Cleaned first, like everything shown on screen. The window shows it in capitals.
        /// </summary>
        public static string Display(string raw)
        {
            string name = Clean(raw);
            if (name == null) return null;
            if (string.Equals(name, "claude-ai", StringComparison.OrdinalIgnoreCase) || string.Equals(name, "claude.ai", StringComparison.OrdinalIgnoreCase))
                return "Claude";
            var sb = new StringBuilder();
            bool newWord = true;
            foreach (char c in name)
            {
                if (c == '-' || c == '_' || c == '.' || c == ' ') { newWord = true; continue; }
                if (newWord && sb.Length > 0) sb.Append(' ');
                sb.Append(newWord ? char.ToUpperInvariant(c) : c);
                newWord = false;
            }
            return sb.Length == 0 ? null : sb.ToString();
        }

        /// <summary>Orange for none or any Claude client; others get a stable colour from their name.</summary>
        public static string ColourFor(string client)
        {
            if (string.IsNullOrEmpty(client) || client.IndexOf("claude", StringComparison.OrdinalIgnoreCase) >= 0) return Colours[0];
            uint h = 2166136261;   // FNV-1a: stable across runs (string.GetHashCode is not on .NET Core)
            foreach (char c in client.ToLowerInvariant()) { h ^= c; h *= 16777619; }
            return Colours[1 + (int)(h % (uint)(Colours.Length - 1))];
        }
    }

    /// <summary>
    /// The one line under Kaze's name, in plain language (T-138, owner 2026-10-02): never a tool name, an underscore, a
    /// code or a plan id. A tool's line comes from <see cref="AvatarPhrases"/>; an unknown tool gets the generic line of
    /// its moment. The window passes the line through the eye (ScreenPrivacy) before showing it.
    /// </summary>
    public static class AvatarSay
    {
        public static string Text(AvatarMoment m, string tool)
        {
            switch (m)
            {
                case AvatarMoment.Idle: return "Resting. Call me when you need me.";
                case AvatarMoment.Awake: return "Here. Ask me when you need me.";
                case AvatarMoment.Reading: return AvatarPhrases.Present(tool) ?? AvatarPhrases.ReadingGeneric;
                case AvatarMoment.Working: return AvatarPhrases.Present(tool) ?? AvatarPhrases.WorkingGeneric;
                case AvatarMoment.Done: return AvatarPhrases.Past(tool) ?? AvatarPhrases.DoneGeneric;
                case AvatarMoment.Draft: return "I wrote a plan. Have a look: only you can arm it.";
                case AvatarMoment.OnGuard: return "A plan is armed. I'm watching it with you.";
                case AvatarMoment.Fill: return "Filled. The details are in Activity.";
                case AvatarMoment.Refused: return "That didn't go through. The reason is in Activity.";
                case AvatarMoment.Worried: return "Something needs you. Check the Plans tab.";
                default: return "";
            }
        }

        /// <summary>
        /// The bubble line for a new draft (D-056, T-138), built from the draft's own fields and never from its free-text
        /// name or notes: "New plan: long MNQ on the 30-second chart. Click to review." <paramref name="intent"/>,
        /// <paramref name="side"/> and <paramref name="instrument"/> are the draft's; the period is the host chart's (null
        /// type: not known, the chart is left out). The instrument shows as its root ("MNQ 12-26" becomes "MNQ"). No
        /// account name appears; the floating Kaze passes the text through ScreenPrivacy anyway.
        /// </summary>
        public static string NewPlan(string intent, string side, string instrument, string periodType, int periodValue)
        {
            string position = Join(side == "long" || side == "short" ? side : null, InstrumentRoot(instrument));
            string what;
            if (intent == PlanDraft.IntentManage) what = "manage your " + (position.Length == 0 ? "" : position + " ") + "trade";
            else if (intent == PlanDraft.IntentScaleIn) what = "add to your " + (position.Length == 0 ? "position" : position);
            else if (intent == PlanDraft.IntentScaleOut) what = "trim your " + (position.Length == 0 ? "position" : position);
            else what = position;
            string period = PeriodWords(periodType, periodValue);
            return "New plan" + (what.Length == 0 ? "" : ": " + what) + (period == null ? "" : " on the " + period + " chart") + ". Click to review.";
        }

        /// <summary>
        /// The bubble line for a plan the bridge has just saved as a draft: the draft's own fields, and the chart period the
        /// bridge recorded with the plan (<see cref="Plan.HostChart"/>, T-139), the very chart A13 holds the plan to, so the
        /// bubble can never name another chart than the one the plan is enforced on. No record (a plan from before T-139, or
        /// a chart the bridge could not read): the chart is left out.
        /// </summary>
        public static string NewPlan(Plan plan)
        {
            if (plan == null || plan.Draft == null) return NewPlan(null, null, null, null, 0);
            var d = plan.Draft;
            var period = plan.HostChart == null ? null : plan.HostChart.Period;
            return NewPlan(d.IsManage ? PlanDraft.IntentManage : d.Intent, d.Side, d.Instrument, period == null ? null : period.Type, period == null ? 0 : period.Value);
        }

        /// <summary>
        /// A chart period in words, for "the … chart": "30 Second" is "30-second", "5 Minute" "5-minute", one Day "daily",
        /// one Week "weekly", "1000 Tick" "1000-tick". Null for a type that is not known or a value below 1.
        /// </summary>
        public static string PeriodWords(string type, int value)
        {
            if (value < 1) return null;
            string n = value.ToString(CultureInfo.InvariantCulture);
            switch ((type ?? "").Trim().ToLowerInvariant())
            {
                case "second": return n + "-second";
                case "minute": return n + "-minute";
                case "day": return value == 1 ? "daily" : n + "-day";
                case "week": return value == 1 ? "weekly" : n + "-week";
                case "tick": return n + "-tick";
                case "volume": return n + "-volume";
                case "range": return n + "-range";
                default: return null;
            }
        }

        /// <summary>The instrument's root, the first word of its full name ("MNQ 12-26" is "MNQ"); letters, digits and / . - ^ only, at most 12.</summary>
        private static string InstrumentRoot(string instrument)
        {
            if (string.IsNullOrWhiteSpace(instrument)) return "";
            string first = instrument.Trim().Split(' ')[0];
            var sb = new StringBuilder();
            foreach (char c in first)
            {
                if (sb.Length >= 12) break;
                if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '/' || c == '.' || c == '-' || c == '^') sb.Append(c);
            }
            return sb.ToString();
        }

        private static string Join(string a, string b)
        {
            if (string.IsNullOrEmpty(a)) return b ?? "";
            return string.IsNullOrEmpty(b) ? a : a + " " + b;
        }
    }
}
