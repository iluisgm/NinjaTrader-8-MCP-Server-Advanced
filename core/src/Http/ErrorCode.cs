using System.Collections.Generic;

namespace AgentBridge.Core.Http
{
    /// <summary>The error codes of API.md §4 with their HTTP status and retryable flag.</summary>
    public sealed class ErrorCode
    {
        public string Code { get; private set; }
        public int Status { get; private set; }
        public bool Retryable { get; private set; }

        private ErrorCode(string code, int status, bool retryable) { Code = code; Status = status; Retryable = retryable; }

        public static readonly ErrorCode InvalidArgument = new ErrorCode("INVALID_ARGUMENT", 400, false);
        public static readonly ErrorCode Unauthorized = new ErrorCode("UNAUTHORIZED", 401, false);
        public static readonly ErrorCode ForbiddenOrigin = new ErrorCode("FORBIDDEN_ORIGIN", 403, false);
        public static readonly ErrorCode ForbiddenHost = new ErrorCode("FORBIDDEN_HOST", 403, false);
        public static readonly ErrorCode IndicatorDrawing = new ErrorCode("INDICATOR_DRAWING", 403, false);
        public static readonly ErrorCode NotFound = new ErrorCode("NOT_FOUND", 404, false);
        public static readonly ErrorCode ChartNotFound = new ErrorCode("CHART_NOT_FOUND", 404, false);
        public static readonly ErrorCode IndicatorNotFound = new ErrorCode("INDICATOR_NOT_FOUND", 404, false);
        public static readonly ErrorCode DrawingNotFound = new ErrorCode("DRAWING_NOT_FOUND", 404, false);
        public static readonly ErrorCode PlanNotFound = new ErrorCode("PLAN_NOT_FOUND", 404, false);
        public static readonly ErrorCode InstrumentNotFound = new ErrorCode("INSTRUMENT_NOT_FOUND", 404, false);
        public static readonly ErrorCode AccountNotFound = new ErrorCode("ACCOUNT_NOT_FOUND", 404, false);
        public static readonly ErrorCode RequestNotFound = new ErrorCode("REQUEST_NOT_FOUND", 404, false);
        public static readonly ErrorCode OrderNotFound = new ErrorCode("ORDER_NOT_FOUND", 404, false);
        public static readonly ErrorCode TemplateNotFound = new ErrorCode("TEMPLATE_NOT_FOUND", 404, false);
        public static readonly ErrorCode SettingNotFound = new ErrorCode("SETTING_NOT_FOUND", 404, false);
        public static readonly ErrorCode AlertNotFound = new ErrorCode("ALERT_NOT_FOUND", 404, false);
        public static readonly ErrorCode HelperMissing = new ErrorCode("HELPER_MISSING", 409, false);
        public static readonly ErrorCode ChartLoading = new ErrorCode("CHART_LOADING", 409, true);
        public static readonly ErrorCode ChartNotVisible = new ErrorCode("CHART_NOT_VISIBLE", 409, false);
        public static readonly ErrorCode IndicatorChanged = new ErrorCode("INDICATOR_CHANGED", 409, false);
        public static readonly ErrorCode ConfirmationRequired = new ErrorCode("CONFIRMATION_REQUIRED", 409, false);
        public static readonly ErrorCode PlanNotEditable = new ErrorCode("PLAN_NOT_EDITABLE", 409, false);
        public static readonly ErrorCode RevisionMismatch = new ErrorCode("REVISION_MISMATCH", 409, false);
        // D-062 to D-069: the trade routes (API.md §5.11). Nothing here depends on the account's kind.
        public static readonly ErrorCode RequestIdReused = new ErrorCode("REQUEST_ID_REUSED", 409, false);
        public static readonly ErrorCode OrdersDry = new ErrorCode("ORDERS_DRY", 409, false);
        public static readonly ErrorCode PlansOff = new ErrorCode("PLANS_OFF", 409, false);
        public static readonly ErrorCode DailyLossLimit = new ErrorCode("DAILY_LOSS_LIMIT", 409, false);
        public static readonly ErrorCode PositionMismatch = new ErrorCode("POSITION_MISMATCH", 409, false);
        public static readonly ErrorCode ManagerBusy = new ErrorCode("MANAGER_BUSY", 409, false);
        public static readonly ErrorCode AccountNotConnected = new ErrorCode("ACCOUNT_NOT_CONNECTED", 409, false);
        public static readonly ErrorCode AccountMismatch = new ErrorCode("ACCOUNT_MISMATCH", 409, false);
        public static readonly ErrorCode NoPosition = new ErrorCode("NO_POSITION", 409, false);
        public static readonly ErrorCode OrderNotWorking = new ErrorCode("ORDER_NOT_WORKING", 409, false);
        public static readonly ErrorCode StopMissing = new ErrorCode("STOP_MISSING", 409, false);
        public static readonly ErrorCode StopAmbiguous = new ErrorCode("STOP_AMBIGUOUS", 409, false);
        public static readonly ErrorCode StopChanged = new ErrorCode("STOP_CHANGED", 409, false);
        public static readonly ErrorCode StopWrongSide = new ErrorCode("STOP_WRONG_SIDE", 409, false);
        public static readonly ErrorCode StopTooClose = new ErrorCode("STOP_TOO_CLOSE", 409, false);
        public static readonly ErrorCode StopTooFar = new ErrorCode("STOP_TOO_FAR", 409, false);
        public static readonly ErrorCode StopUnresolved = new ErrorCode("STOP_UNRESOLVED", 409, false);
        public static readonly ErrorCode WouldLoosenStop = new ErrorCode("WOULD_LOOSEN_STOP", 409, false);
        public static readonly ErrorCode SetupOversized = new ErrorCode("SETUP_OVERSIZED", 409, false);
        public static readonly ErrorCode RiskExceeded = new ErrorCode("RISK_EXCEEDED", 409, false);
        public static readonly ErrorCode WorkingOrdersPresent = new ErrorCode("WORKING_ORDERS_PRESENT", 409, false);
        public static readonly ErrorCode StalePrice = new ErrorCode("STALE_PRICE", 409, false);
        public static readonly ErrorCode PositionUnsettled = new ErrorCode("POSITION_UNSETTLED", 409, false);
        public static readonly ErrorCode EntryRefused = new ErrorCode("ENTRY_REFUSED", 409, false);
        public static readonly ErrorCode ArmRefused = new ErrorCode("ARM_REFUSED", 409, false);
        public static readonly ErrorCode QtyAboveCeiling = new ErrorCode("QTY_ABOVE_CEILING", 422, false);
        public static readonly ErrorCode AgentPaused = new ErrorCode("AGENT_PAUSED", 423, false);
        public static readonly ErrorCode PayloadTooLarge = new ErrorCode("PAYLOAD_TOO_LARGE", 413, false);
        public static readonly ErrorCode LimitExceeded = new ErrorCode("LIMIT_EXCEEDED", 422, false);
        public static readonly ErrorCode SettingNotAllowed = new ErrorCode("SETTING_NOT_ALLOWED", 422, false);
        public static readonly ErrorCode Unsupported = new ErrorCode("UNSUPPORTED", 501, false);
        public static readonly ErrorCode NtNotReady = new ErrorCode("NT_NOT_READY", 503, true);
        public static readonly ErrorCode Timeout = new ErrorCode("TIMEOUT", 504, true);
        public static readonly ErrorCode Internal = new ErrorCode("INTERNAL", 500, false);

        public static readonly IList<ErrorCode> All = new List<ErrorCode>
        {
            InvalidArgument, Unauthorized, ForbiddenOrigin, ForbiddenHost, IndicatorDrawing, NotFound, ChartNotFound,
            IndicatorNotFound, DrawingNotFound, PlanNotFound, InstrumentNotFound, AccountNotFound, TemplateNotFound,
            SettingNotFound, AlertNotFound, HelperMissing, ChartLoading, ChartNotVisible, IndicatorChanged, ConfirmationRequired, PlanNotEditable,
            RevisionMismatch, AgentPaused, PayloadTooLarge, LimitExceeded, SettingNotAllowed, Unsupported, NtNotReady, Timeout, Internal,
            RequestNotFound, OrderNotFound, RequestIdReused, OrdersDry, PlansOff, DailyLossLimit, PositionMismatch, ManagerBusy, AccountNotConnected,
            AccountMismatch, NoPosition, OrderNotWorking, StopMissing, StopAmbiguous, StopChanged, StopWrongSide, StopTooClose, StopTooFar, StopUnresolved,
            WouldLoosenStop, SetupOversized, RiskExceeded, WorkingOrdersPresent, StalePrice, PositionUnsettled, EntryRefused, ArmRefused, QtyAboveCeiling
        }.AsReadOnly();

        /// <summary>The code with this text (a plan check or arm code that is also an HTTP code), or null.</summary>
        public static ErrorCode ByCode(string code)
        {
            foreach (var e in All) if (e.Code == code) return e;
            return null;
        }

        public override string ToString() { return Code; }
    }
}
