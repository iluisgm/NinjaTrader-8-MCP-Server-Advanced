using System;
using System.Collections.Generic;

namespace AgentBridge.Core.Avatar
{
    /// <summary>
    /// What Kaze says about each MCP tool, in plain words (T-138, owner 2026-10-02): a present-tense line while he reads or
    /// works ("Drawing a zone on your chart.") and a past-tense line when the call is done ("Zone drawn."). One entry per
    /// tool the MCP server registers, plus the planned ones (get_market_context, draw_batch, ultra_off) so they speak
    /// plainly the day they arrive. Rules for every line: at most <see cref="MaxLength"/> characters, no tool names, no
    /// underscores, no codes, no plan ids, no technical words (API, route, JSON).
    /// shared/vectors/avatar/tool-phrases.json repeats this table: a core test keeps the two equal, and an MCP test fails
    /// for a registered tool that has no entry, so a new tool cannot ship without its lines.
    /// An unknown tool gets the generic line of its moment; its name is never shown. Pure: no clock, no I/O.
    /// </summary>
    public static class AvatarPhrases
    {
        public const int MaxLength = 48;

        public const string ReadingGeneric = "Looking things over.";
        public const string WorkingGeneric = "Working on it…";
        public const string DoneGeneric = "Done.";

        // tool, present tense (Reading or Working), past tense (Done)
        private static readonly string[][] Table =
        {
            new[] { "bridge_status", "Checking that everything is connected.", "Connections checked." },
            new[] { "list_charts", "Looking at which charts are open.", "Open charts checked." },
            new[] { "get_chart", "Checking one of your charts.", "Chart checked." },
            new[] { "get_bars", "Reading the price bars.", "Price bars read." },
            new[] { "get_indicator_values", "Reading your indicator values.", "Indicator values read." },
            new[] { "screenshot_chart", "Taking a picture of your chart.", "Picture of the chart taken." },
            new[] { "get_instrument", "Looking up the instrument details.", "Instrument details looked up." },
            new[] { "list_accounts", "Looking at your accounts.", "Accounts checked." },
            new[] { "get_positions", "Checking your open positions.", "Positions checked." },
            new[] { "get_orders", "Checking your orders.", "Orders checked." },
            new[] { "get_open_risk", "Checking how much is at risk.", "Risk checked." },
            new[] { "get_events", "Catching up on what just happened.", "Caught up on what happened." },
            new[] { "list_drawings", "Looking at the drawings on your chart.", "Drawings checked." },
            new[] { "draw_zone", "Drawing a zone on your chart.", "Zone drawn." },
            new[] { "draw_line", "Drawing a line on your chart.", "Line drawn." },
            new[] { "update_drawing", "Adjusting a drawing on your chart.", "Drawing adjusted." },
            new[] { "draw_tool", "Adding a drawing to your chart.", "Drawing added." },
            new[] { "delete_drawings", "Removing drawings from your chart.", "Drawings removed." },
            new[] { "set_drawing_display", "Showing or hiding a drawing.", "Drawing display updated." },
            new[] { "set_indicator_parameter", "Changing an indicator setting.", "Indicator setting changed." },
            new[] { "set_indicator_visible", "Showing or hiding an indicator.", "Indicator updated." },
            new[] { "set_chart_period", "Changing your chart's timeframe.", "Timeframe changed." },
            new[] { "list_chart_templates", "Looking at your chart templates.", "Templates checked." },
            new[] { "apply_chart_template", "Applying a template to your chart.", "Template applied." },
            new[] { "list_platform_settings", "Looking at your platform settings.", "Settings checked." },
            new[] { "propose_setting_change", "Suggesting a settings change.", "Suggestion ready for you to review." },
            new[] { "list_setting_proposals", "Checking the settings suggestions.", "Suggestions checked." },
            new[] { "list_plan_adapters", "Checking which setups I can use.", "Setups checked." },
            new[] { "draft_plan", "Writing a plan for you to review.", "Plan written. Have a look." },
            new[] { "check_plan", "Checking a plan against your chart.", "Plan checked." },
            new[] { "list_plans", "Looking at your plans.", "Plans checked." },
            new[] { "get_plan", "Reading one of your plans.", "Plan read." },
            new[] { "discard_draft", "Discarding a draft plan.", "Draft plan discarded." },
            new[] { "disarm_plan", "Disarming a plan.", "Plan disarmed." },
            new[] { "create_price_alert", "Setting a price alert.", "Price alert set." },
            new[] { "create_condition_alert", "Setting an alert on your chart.", "Alert set." },
            new[] { "list_alerts", "Looking at your alerts.", "Alerts checked." },
            new[] { "remove_alert", "Removing an alert.", "Alert removed." },
            new[] { "pause_agent", "Switching myself off.", "Switched off. Switch me on in Controls." },
            new[] { "disarm_all_plans", "Disarming all your plans.", "All plans disarmed." },
            // D-062 to D-069 (agent execution) and the silent notice (WP-B5): registered in the trader and observer profiles
            new[] { "arm_plan", "Arming a plan at your request.", "Plan armed at your request." },
            new[] { "reject_draft", "Rejecting a draft plan.", "Draft plan rejected." },
            new[] { "enter_position", "Sending your entry.", "Entry sent. Checking the fill." },
            new[] { "scale_in_position", "Adding to your position.", "Add sent. Checking the fill." },
            new[] { "scale_out_position", "Taking some off your position.", "Partial exit sent. Checking it." },
            new[] { "close_position", "Closing your position.", "Close sent. Checking it." },
            new[] { "flatten_account", "Closing everything on the account.", "Close sent for the whole account." },
            new[] { "cancel_order", "Cancelling an order.", "Cancel sent. Checking it." },
            new[] { "move_stop", "Moving your stop.", "Stop change sent. Checking it." },
            new[] { "get_action_result", "Checking what happened.", "Result checked." },
            new[] { "send_notice", "Leaving you a quiet note.", "Note left for you." },
            // planned (CONCLUSION-PLAN §3, D-053): not registered yet
            new[] { "get_market_context", "Reading the day and its key levels.", "Day and key levels read." },
            new[] { "draw_batch", "Drawing several things on your chart.", "Drawings added." },
            new[] { "ultra_off", "Switching Ultra mode off.", "Ultra mode is off." },
        };

        private static readonly Dictionary<string, string[]> ByTool = Build();

        private static Dictionary<string, string[]> Build()
        {
            var map = new Dictionary<string, string[]>(StringComparer.Ordinal);
            foreach (var row in Table) map[row[0]] = row;
            return map;
        }

        /// <summary>Every tool that has its own lines, in table order.</summary>
        public static IList<string> Tools
        {
            get
            {
                var list = new List<string>();
                foreach (var row in Table) list.Add(row[0]);
                return list;
            }
        }

        /// <summary>Whether the tool has its own lines (not just the generic ones).</summary>
        public static bool Has(string tool) { return Find(tool) != null; }

        /// <summary>The line to say while the tool's call is being read or worked on; null for a tool with no entry.</summary>
        public static string Present(string tool)
        {
            var row = Find(tool);
            return row == null ? null : row[1];
        }

        /// <summary>The line to say once the tool's call is done; null for a tool with no entry.</summary>
        public static string Past(string tool)
        {
            var row = Find(tool);
            return row == null ? null : row[2];
        }

        private static string[] Find(string tool)
        {
            string key = Key(tool);
            string[] row;
            return key != null && ByTool.TryGetValue(key, out row) ? row : null;
        }

        /// <summary>
        /// The table key for the header value: trimmed, lower case. The MCP server's own start-up and version checks send
        /// "(startup)" and "(version check)" (the window cleans them to "startup" and "version check"): both read the
        /// bridge's status, so they speak like bridge_status.
        /// </summary>
        private static string Key(string tool)
        {
            if (string.IsNullOrWhiteSpace(tool)) return null;
            string k = tool.Trim().Trim('(', ')').Trim().ToLowerInvariant();
            if (k == "startup" || k == "version check") return "bridge_status";
            return k.Length == 0 ? null : k;
        }
    }
}
