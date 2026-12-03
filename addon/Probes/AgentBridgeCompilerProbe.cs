// Compiler probe for NinjaTrader (BUILD-PLAN T-003/T-004). Not part of the product.
// Copied into bin\Custom\AddOns\ only by T-004 (NinjaTrader closed), then deleted again.
// One method per C# feature we plan to use. If NinjaTrader's compiler rejects one, the error names the method.
// No NinjaTrader types on purpose.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridgeProbe
{
    internal static class AgentBridgeCompilerProbe
    {
        // C# 6
        internal static string StringInterpolation(int x) { return $"x={x}"; }
        internal static string NameOf() { return nameof(StringInterpolation); }
        internal static int ExpressionBodied(int x) => x * 2;
        internal static int? NullConditional(string s) { return s?.Length; }

        // C# 7.0
        internal static bool OutVar(string s) { return int.TryParse(s, out var n) && n > 0; }
        internal static bool PatternMatchingIs(object o) { return o is int i && i > 0; }
        internal static string PatternMatchingSwitch(object o)
        {
            switch (o)
            {
                case int i when i > 0: return "positive";
                case string s: return s;
                default: return "other";
            }
        }
        internal static int LocalFunction(int x)
        {
            int Twice(int y) => y * 2;
            return Twice(x);
        }
        internal static (int a, string b) ValueTuple() { return (1, "b"); }
        internal static string ThrowExpression(string s) { return s ?? throw new ArgumentNullException(nameof(s)); }
        internal static int RefLocal(int[] arr) { ref int first = ref arr[0]; first = 5; return arr[0]; }
        internal static int DigitSeparator() { return 1_000; }

        // C# 7.1 / 7.2
        internal static int DefaultLiteral() { int x = default; return x; }
        internal readonly struct ReadOnlyStruct { public readonly int Value; public ReadOnlyStruct(int v) { Value = v; } }
        internal static int InParameter(in ReadOnlyStruct s) { return s.Value; }

        // Framework APIs the bridge relies on
        internal static int ConcurrentDictionary() { var d = new ConcurrentDictionary<string, int>(); d["a"] = 1; return d.Count; }
        internal static Task<int> TaskRun() { return Task.Run(() => 1); }
        internal static Type TcpListenerType() { return typeof(System.Net.Sockets.TcpListener); }
        internal static int Sha256() { using (var h = System.Security.Cryptography.SHA256.Create()) { return h.HashSize; } }
        internal static Type XDocumentType() { return typeof(System.Xml.Linq.XDocument); }

        internal static IList<string> FeatureNames()
        {
            return new List<string> { "StringInterpolation", "NameOf", "ExpressionBodied", "NullConditional", "OutVar",
                "PatternMatchingIs", "PatternMatchingSwitch", "LocalFunction", "ValueTuple", "DefaultLiteral",
                "ThrowExpression", "RefLocal", "ReadOnlyStruct", "DigitSeparator", "InParameter",
                "ConcurrentDictionary", "TaskRun", "TcpListenerType", "Sha256", "XDocumentType" };
        }
    }
}
