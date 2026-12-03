namespace AgentBridge.Core.Plans
{
    /// <summary>Plan states and reasons (PLANS.md §4.1). A plan is armed by the trader's click or, on his explicit words, by arm_plan (D-062); the engine never re-arms after a restart.</summary>
    public static class PlanState
    {
        public const string Draft = "draft";
        public const string Armed = "armed";
        public const string Held = "held";
        public const string Triggered = "triggered";
        public const string Filled = "filled";
        public const string Cancelled = "cancelled";
        public const string Expired = "expired";
        public const string Disarmed = "disarmed";
        public const string Failed = "failed";
        /// <summary>A management plan ended normally: the position is flat, or exit_all closed it (PLANS.md §9.6).</summary>
        public const string Completed = "completed";

        public static readonly string[] All = { Draft, Armed, Held, Triggered, Filled, Cancelled, Expired, Disarmed, Failed, Completed };

        /// <summary>Draft, armed, held or triggered: counts toward the 50-plan limit and is not pruned.</summary>
        public static bool IsOpen(string s) { return s == Draft || s == Armed || s == Held || s == Triggered; }

        public static bool IsEnded(string s) { return !IsOpen(s); }

        // reasons
        public const string DisarmedInWindow = "DISARMED_IN_WINDOW";
        /// <summary>D-056: the trader's Reject click on a draft (it ends cancelled, archived like any ended plan).</summary>
        public const string RejectedInWindow = "REJECTED_IN_WINDOW";
        /// <summary>D-062: the agent rejected a draft on the trader's words (reject_draft). Ends cancelled, archived like any ended plan; no alert.</summary>
        public const string RejectedByAgent = "REJECTED_BY_AGENT";
        /// <summary>D-062, spec §2.4: flatten_account disarmed the account's armed and held plans along with closing everything.</summary>
        public const string DisarmedByCloseOut = "DISARMED_BY_FLATTEN";
        /// <summary>D-056: a trade's management plan could not be armed when its entry filled (the position keeps its stop).</summary>
        public const string TradeNotStarted = "TRADE_NOT_STARTED";
        public const string DisarmedByAgent = "DISARMED_BY_AGENT";
        public const string DisarmedAll = "DISARMED_ALL";
        public const string BridgeRestarted = "BRIDGE_RESTARTED";
        public const string Interrupted = "INTERRUPTED";
        public const string ExpiredAtTime = "EXPIRED";
        public const string SessionCutoff = "SESSION_CUTOFF";
        /// <summary>
        /// D-016: an armed plan's host chart is no longer the chart it was written for (closed, unreadable, or showing another
        /// instrument or period). The engine ends the plan cancelled with this reason, and an alert, before it judges the next bar
        /// and before it sends any order (T-139; <see cref="HostChartCheck.LostReason"/>).
        /// </summary>
        public const string HostChartLost = "HOST_CHART_LOST";
        public const string DataDropped = "DATA_DROPPED";
        public const string ChartReloaded = "CHART_RELOADED";
        public const string DryRunWouldEnter = "DRY_RUN_WOULD_ENTER";
        public const string EntryRejected = "ENTRY_REJECTED";
        public const string StopRejected = "STOP_REJECTED";
        public const string StopUnplaceable = "STOP_UNPLACEABLE";
        /// <summary>T-120: the account reached its daily loss limit (disarm reason, A8 refusal, T16 cancel).</summary>
        public const string DailyLossLimit = "DAILY_LOSS_LIMIT";
        // management plans (PLANS.md §9.3, §9.6, T-087)
        public const string PositionChanged = "POSITION_CHANGED";
        public const string OrdersChanged = "ORDERS_CHANGED";
        public const string PositionFlat = "POSITION_FLAT";
        public const string Exited = "EXITED";
        public const string ManagerBusy = "MANAGER_BUSY";

        // arm / continue refusals (A1–A7, PLANS.md §5.2)
        public const string NotDraft = "PLAN_NOT_EDITABLE";
        public const string StaticIssues = "STATIC_ISSUES";
        public const string RevisionMismatch = "REVISION_MISMATCH";
        public const string NoTradeWindow = "NO_TRADE_WINDOW";
        public const string ExpiryTooSoon = "EXPIRY_TOO_SOON";
        public const string ExpiryOutOfSession = "EXPIRY_OUT_OF_SESSION";
        public const string TooManyArmed = "TOO_MANY_ARMED";
        public const string PlansOff = "PLANS_OFF";

        /// <summary>
        /// Whether a transition raises an alert (the "Alert?" column of PLANS.md §4.1, D-006): a cancel (except a dry run),
        /// a hold, a failure, and a disarm by restart. Everything else is silent.
        /// </summary>
        public static bool NeedsAlert(string to, string reason)
        {
            switch (to)
            {
                case Cancelled: return reason != DryRunWouldEnter && reason != RejectedInWindow && reason != RejectedByAgent;
                case Held: return true;
                case Failed: return true;
                case Disarmed: return reason == BridgeRestarted;
                default: return false;
            }
        }
    }
}
