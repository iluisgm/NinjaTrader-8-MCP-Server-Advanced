using System;
using System.Collections.Generic;
using AgentBridge.Core.Avatar;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using AgentBridge.Core.Wire;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    /// <summary>
    /// <c>POST /v1/notices</c> (WP-B5, D-067, spec §5.3): the agent leaves the trader one short plain-text note. **Display only**: it shows in
    /// Kaze's bubble (the floating Kaze and the window header) for 8 seconds and in the Activity tab, through ScreenPrivacy like every line Kaze
    /// says. No sound, no NinjaTrader alert, no pop-up, no order, no plan, no state change. The text follows Kaze's line rules exactly (core
    /// <see cref="NoticeRules"/>, the shared vector); six a minute, then 422 LIMIT_EXCEEDED. The call does not move Kaze to Working or Done
    /// (core <see cref="AvatarCalls"/> classifies it as nothing); the notice board does (<see cref="AvatarFeed.Notice"/>).
    /// </summary>
    internal sealed class NoticeHandler
    {
        public JsonValue Post(HttpRequest req)
        {
            if (string.IsNullOrEmpty(req.Body)) throw BridgeException.InvalidField("body", "A JSON body is required: { \"text\": \"…\" }.");
            JsonValue body;
            try { body = BridgeJson.Parse(req.Body); }
            catch (JsonParseException) { throw BridgeException.InvalidField("body", "The body is not valid JSON."); }
            var text = NoticeRules.ParseBody(body, NoticeRules.RegisteredTools());
            var posted = AvatarFeed.Notice(text);   // LIMIT_EXCEEDED past six in a minute
            // Every notice is also written to Activity: the bubble can be switched off, and a repeat inside a minute is not shown again.
            ActivityLog.Add("BRIDGE", "Note from the agent: " + text);
            var surfaces = new List<string>();
            if (posted.Shown)
            {
                surfaces.Add("window");                    // the window header shows it while the window is open
                if (KazeFloat.IsOn && KazeFloat.BubbleOn) surfaces.Add("float");
            }
            return J.Obj().Add("shown", J.B(posted.Shown)).Add("surfaces", J.Strs(surfaces)).Add("expiresInMs", J.I(posted.ExpiresInMs));
        }
    }
}
