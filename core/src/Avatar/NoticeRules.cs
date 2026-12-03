using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;

namespace AgentBridge.Core.Avatar
{
    /// <summary>
    /// The text rules of the silent notice (<c>POST /v1/notices</c>, tool send_notice; spec §5.3, D-067, WP-B5): exactly Kaze's line rules
    /// (T-138), with the first rule that fails as the reason, in this order: LENGTH (1 to 48 characters), SHAPE (a capital first, a full stop
    /// last), ID (a token like p_0001), TOOL_NAME (contains the name of an MCP tool), CHARS (letters, digits, space and <c>, : ; ' - / % + ( ) .</c>
    /// only), ACRONYM (a run of two or more capitals), WORD (api json http https url mcp route routes endpoint payload schema tool tools id ids,
    /// any case). The same rules, in the same order, are in <c>mcp-server/src/fake/notices.ts</c>; the shared vector
    /// <c>shared/vectors/notices/rules.json</c> is run by both. Stated plainly: as written the rules refuse capital-letter acronyms, so a notice
    /// must spell out VWAP, EMA and the like (spec question Q2). Pure: no clock, no I/O.
    /// </summary>
    public static class NoticeRules
    {
        public const int MaxLength = 48;

        public const string Length = "LENGTH", Shape = "SHAPE", Id = "ID", ToolName = "TOOL_NAME", Chars = "CHARS", Acronym = "ACRONYM", Word = "WORD";

        // ECMAScript: \b, \d and \w are ASCII only, as in the JavaScript rules these must equal.
        private static readonly Regex IdRx = new Regex(@"\b[a-z]_\d+\b", RegexOptions.ECMAScript);
        private static readonly Regex AcronymRx = new Regex(@"\b[A-Z]{2,}\b", RegexOptions.ECMAScript);   // case-sensitive on purpose
        private static readonly Regex WordRx = new Regex(@"\b(api|json|http|https|url|mcp|route|routes|endpoint|payload|schema|tool|tools|id|ids)\b", RegexOptions.ECMAScript | RegexOptions.IgnoreCase);

        /// <summary>The registered tool names a notice must not contain: the same table Kaze's lines come from (core <see cref="AvatarPhrases"/>).</summary>
        public static IList<string> RegisteredTools() { return AvatarPhrases.Tools; }

        /// <summary>The first rule the text fails (one of the constants above), or null when it is a valid notice.</summary>
        public static string Problem(string text, IEnumerable<string> toolNames)
        {
            if (text == null || text.Length < 1 || text.Length > MaxLength) return Length;
            if (!IsShape(text)) return Shape;
            if (IdRx.IsMatch(text)) return Id;
            if (toolNames != null && toolNames.Any(t => t.Length > 0 && text.IndexOf(t, StringComparison.Ordinal) >= 0)) return ToolName;
            foreach (char c in text) if (!IsAllowed(c)) return Chars;
            if (AcronymRx.IsMatch(text)) return Acronym;
            if (WordRx.IsMatch(text)) return Word;
            return null;
        }

        /// <summary><c>^[A-Z].*\.$</c> as JavaScript reads it: a capital A to Z first, a full stop last, no line break between (a dot does not match one).</summary>
        private static bool IsShape(string t)
        {
            if (t.Length < 2) return false;
            if (t[0] < 'A' || t[0] > 'Z') return false;
            if (t[t.Length - 1] != '.') return false;
            for (int i = 1; i < t.Length - 1; i++)
            {
                char c = t[i];
                if (c == '\n' || c == '\r' || c == (char)0x2028 || c == (char)0x2029) return false;
            }
            return true;
        }

        private static bool IsAllowed(char c)
        {
            return (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || " ,:;'-/%+().".IndexOf(c) >= 0;
        }

        /// <summary>The sentence for a failed rule, for the 400 INVALID_ARGUMENT message.</summary>
        public static string Describe(string reason)
        {
            return "text: not a valid notice (" + reason + "). Use plain words, a capital first and a full stop last, at most " + MaxLength
                + " characters, no ids, tool names, underscores or capital-letter acronyms.";
        }

        /// <summary>The body of POST /v1/notices: exactly <c>{ "text": "…" }</c>. Throws INVALID_ARGUMENT naming the field; returns the text.</summary>
        public static string ParseBody(JsonValue body, IEnumerable<string> toolNames)
        {
            if (body == null || body.Kind != JsonKind.Object) throw BridgeException.InvalidField("(body)", "(body) must be a JSON object: { \"text\": \"…\" }.");
            try { body.EnsureOnly("text"); }
            catch (UnknownFieldException ex) { throw BridgeException.InvalidField(ex.Field, ex.Field + " is not a field of a notice: only text."); }
            JsonValue v;
            if (!body.TryGet("text", out v) || v.Kind != JsonKind.String)
                throw BridgeException.InvalidField("text", "text is required: a short plain-text note.");
            var problem = Problem(v.StringValue, toolNames);
            if (problem != null)
                throw new BridgeException(ErrorCode.InvalidArgument, Describe(problem), JsonValue.NewObject().Add("field", JsonValue.String("text")).Add("reason", JsonValue.String(problem)));
            return v.StringValue;
        }
    }
}
