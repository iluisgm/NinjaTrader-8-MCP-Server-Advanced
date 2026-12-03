using System;
using AgentBridge.Core.Avatar;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    /// <summary>
    /// What the avatar needs from the bridge (T-100/T-101): the agent's calls as they start and answer, the MCP client's
    /// name, and the last fill. Filled by BridgeHost (every routed request) and EventSources (executions); read by the
    /// window. Thread-safe; it only records, it never acts.
    /// </summary>
    internal static class AvatarFeed
    {
        internal sealed class Snapshot
        {
            public int ChangeCallsInFlight;
            public AvatarCall LastCall;
            public DateTime LastCallUtc = DateTime.MinValue;
            public string LastTool;
            public string Client;
            public DateTime LastFillUtc = DateTime.MinValue;
            public long Fills;
        }

        private static readonly object Gate = new object();
        private static readonly Snapshot State = new Snapshot();

        /// <summary>Before the router handles a request. Returns whether it counts as a change in flight (pass it to <see cref="End"/>).</summary>
        public static bool Begin(string method, string path)
        {
            if (AvatarCalls.Classify(method, path, 200) != AvatarCall.Change) return false;
            lock (Gate) State.ChangeCallsInFlight++;
            return true;
        }

        /// <summary>After the answer. <paramref name="tool"/> and <paramref name="client"/> are the raw optional headers.</summary>
        public static void End(bool counted, string method, string path, int status, string tool, string client)
        {
            var call = AvatarCalls.Classify(method, path, status);
            string cleanTool = AvatarClient.Clean(tool);   // same rule as the client name: it is shown on screen
            string cleanClient = AvatarClient.Clean(client);
            lock (Gate)
            {
                if (counted && State.ChangeCallsInFlight > 0) State.ChangeCallsInFlight--;
                if (cleanClient != null) State.Client = cleanClient;
                if (call == AvatarCall.None) return;
                State.LastCall = call;
                State.LastCallUtc = DateTime.UtcNow;
                State.LastTool = cleanTool;
            }
        }

        public static void Fill()
        {
            lock (Gate)
            {
                State.LastFillUtc = DateTime.UtcNow;
                State.Fills++;
            }
        }

        /// <summary>What Kaze shows now, wherever he is drawn (the window header and the floating Kaze).</summary>
        internal sealed class View
        {
            public AvatarMoment Moment;
            public string Colour, Say, Client;
            /// <summary>WP-B5: the silent note on show, when it owns the line (null otherwise). The floating Kaze gives its bubble a quiet amber border.</summary>
            public string Notice;
            public long Fills;
        }

        // WP-B5 (D-067): the agent's silent notes. Display only; higher-priority moments (worried, fill, refused) still own the line.
        private static readonly NoticeBoard Notices = new NoticeBoard();

        /// <summary>POST /v1/notices: queues a note whose text already passed NoticeRules. Throws LIMIT_EXCEEDED past six in a minute.</summary>
        public static NoticePosted Notice(string text) { return Notices.Post(text); }

        private static DateTime stateAt = DateTime.MinValue;
        private static int onGuard, held;
        private static bool dataLost;

        // T-138: one sequencer for every reader (the window header and the floating Kaze each read Now() every 250 ms),
        // used only under Gate. It lets each move play to its end and hold before the next (core AvatarSequencer).
        private static readonly AvatarSequencer Sequencer = new AvatarSequencer();

        /// <summary>
        /// What Kaze shows: the moment (core <see cref="AvatarMoments.Pick"/> through the <see cref="AvatarSequencer"/>, so
        /// a move is never cut short), the client colour and the line to say, from the calls and fills recorded here plus
        /// the plans and connections (read at most once a second). Any thread. The line is not yet masked: the caller
        /// passes it through ScreenPrivacy.
        /// </summary>
        public static View Now()
        {
            var host = AgentBridgeAddOn.CurrentHost;
            RefreshState(host);   // outside the lock: it reads the plan store and NinjaTrader's connections
            bool off = host != null && host.Switches != null && !host.Switches.AgentOn;
            lock (Gate)
            {
                string colour = AvatarClient.ColourFor(State.Client);
                if (off)
                {
                    Sequencer.Reset();   // switched off at once: no move to finish; switched on again, he starts afresh
                    return new View
                    {
                        Moment = AvatarMoment.Idle, Colour = colour, Client = State.Client, Fills = State.Fills,
                        Say = "Switched off. Switch me on in Controls.",
                    };
                }
                var inputs = new AvatarInputs
                {
                    NowUtc = DateTime.UtcNow,   // read inside the lock, so the two timers' times arrive in order
                    ChangeCallsInFlight = State.ChangeCallsInFlight, LastCall = State.LastCall, LastCallUtc = State.LastCallUtc,
                    PlansOnGuard = onGuard, PlansHeld = held, DataLost = dataLost, LastFillUtc = State.LastFillUtc,
                };
                // A change call still in flight has not told its tool yet (LastTool is the call before it): no tool, so the
                // line is the generic one until the call answers.
                var shown = Sequencer.Step(inputs, State.ChangeCallsInFlight > 0 ? null : State.LastTool, State.Fills);
                var note = Notices.Current();
                bool owns = note != null && shown.Moment != AvatarMoment.Worried && shown.Moment != AvatarMoment.Fill && shown.Moment != AvatarMoment.Refused;
                return new View
                {
                    Moment = shown.Moment, Colour = colour, Client = State.Client, Fills = State.Fills,
                    Say = owns ? note : AvatarSay.Text(shown.Moment, shown.Tool),
                    Notice = owns ? note : null,
                };
            }
        }

        private static void RefreshState(BridgeHost host)
        {
            lock (Gate)
            {
                if ((DateTime.UtcNow - stateAt).TotalMilliseconds < 1000) return;
                stateAt = DateTime.UtcNow;
            }
            int g = 0, h = 0;
            bool lost = false;
            try
            {
                var plans = host != null ? host.Plans : null;
                if (plans != null)
                {
                    g = plans.CountIn(global::AgentBridge.Core.Plans.PlanState.Armed);
                    h = plans.CountIn(global::AgentBridge.Core.Plans.PlanState.Held);
                }
                var connections = global::NinjaTrader.Cbi.Connection.Connections;
                lock (connections) lost = System.Linq.Enumerable.Any(connections, c => c != null && c.Status == global::NinjaTrader.Cbi.ConnectionStatus.ConnectionLost);
            }
            catch (Exception) { }
            lock (Gate) { onGuard = g; held = h; dataLost = lost; }
        }

        public static Snapshot Read()
        {
            lock (Gate)
            {
                return new Snapshot
                {
                    ChangeCallsInFlight = State.ChangeCallsInFlight, LastCall = State.LastCall, LastCallUtc = State.LastCallUtc,
                    LastTool = State.LastTool, Client = State.Client, LastFillUtc = State.LastFillUtc, Fills = State.Fills,
                };
            }
        }
    }
}
