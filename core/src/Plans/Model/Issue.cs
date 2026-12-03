using AgentBridge.Core.Json;
using AgentBridge.Core.Wire;

namespace AgentBridge.Core.Plans
{
    /// <summary>
    /// A static-check finding on a draft (PLANS.md §5.1). <c>error</c> blocks arming; <c>warning</c> does not. <c>path</c>
    /// names the field like <c>trigger.condition.all[1].level</c> (root fields bare); the same paths come out of the
    /// TypeScript schema (T-071).
    /// </summary>
    public sealed class Issue
    {
        public const string Error = "error";
        public const string Warning = "warning";

        // S1 (schema)
        public const string UnknownField = "UNKNOWN_FIELD";
        public const string MissingField = "MISSING_FIELD";
        public const string WrongType = "WRONG_TYPE";
        public const string BadValue = "BAD_VALUE";
        public const string ConditionTooDeep = "CONDITION_TOO_DEEP";
        public const string ConditionTooLarge = "CONDITION_TOO_LARGE";
        // S6, S7, S9, S12, S14
        public const string IntentFields = "INTENT_FIELDS";
        public const string ExpiryPast = "EXPIRY_PAST";
        public const string PositionIntent = "POSITION_INTENT";
        public const string MaxRiskBelowRisk = "MAX_RISK_BELOW_RISK";
        public const string ExpiryOutOfSession = "EXPIRY_OUT_OF_SESSION";

        public string Severity;
        public string Code;
        public string Path;
        public string Message;

        public Issue(string severity, string code, string path, string message)
        {
            Severity = severity; Code = code; Path = path; Message = message;
        }

        public static Issue Err(string code, string path, string message) { return new Issue(Error, code, path, message); }

        public JsonValue ToJson()
        {
            return J.Obj().Add("severity", J.S(Severity)).Add("code", J.S(Code)).Add("path", J.S(Path)).Add("message", J.S(Message));
        }

        public override string ToString() { return Severity + " " + Code + " at " + Path + ": " + Message; }
    }
}
