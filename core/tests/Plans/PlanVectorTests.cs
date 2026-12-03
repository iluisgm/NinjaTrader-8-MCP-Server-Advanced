using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AgentBridge.Core.Config;
using AgentBridge.Core.Json;
using AgentBridge.Core.Plans;
using AgentBridge.Core.Wire;
using Xunit;

namespace AgentBridge.Core.Tests.Plans
{
    /// <summary>
    /// shared/vectors/plans (BUILD-PLAN T-070): every valid draft parses with no issue; every invalid one yields exactly its
    /// expectedIssues ({code, path}) from the parser (S1) or, when it parses, from the static checks S6, S7, S9, S12, S14.
    /// </summary>
    public class PlanVectorTests
    {
        private static string Dir(string kind) { return Path.Combine(RepoPaths.Vectors("plans"), kind); }

        public static IEnumerable<object[]> Valid() { return Directory.GetFiles(Dir("valid"), "*.json").Select(f => new object[] { Path.GetFileName(f) }); }
        public static IEnumerable<object[]> Invalid() { return Directory.GetFiles(Dir("invalid"), "*.json").Select(f => new object[] { Path.GetFileName(f) }); }

        private static JsonValue Load(string kind, string file) { return BridgeJson.Parse(File.ReadAllText(Path.Combine(Dir(kind), file))); }

        /// <summary>All issues for the vector: S1 if the parse fails, else the static checks at the vector's "now".</summary>
        private static List<string> IssuesOf(JsonValue v, out PlanDraft draft)
        {
            var r = PlanParser.Parse(v.Get("draft"));
            draft = r.Draft;
            var issues = r.Ok ? StaticChecks.Run(r.Draft, WireTime.Parse(v.GetString("now")), BridgeConfig.Defaults()) : r.Issues;
            return issues.Select(i => i.Code + " @ " + i.Path).OrderBy(s => s, StringComparer.Ordinal).ToList();
        }

        private static List<string> Expected(JsonValue v)
        {
            return v.Get("expectedIssues").Items.Select(i => i.GetString("code") + " @ " + i.GetString("path")).OrderBy(s => s, StringComparer.Ordinal).ToList();
        }

        [Theory]
        [MemberData(nameof(Valid))]
        public void ValidDraftHasNoIssue(string file)
        {
            var v = Load("valid", file);
            PlanDraft d;
            Assert.Equal(new List<string>(), IssuesOf(v, out d));
            Assert.Empty(v.Get("expectedIssues").Items);
            // The draft's own JSON parses back to the same hash (nothing lost or invented).
            var again = PlanParser.Parse(BridgeJson.Parse(d.ToJson().ToString()));
            Assert.True(again.Ok, string.Join("; ", again.Issues));
            Assert.Equal(d.Hash(), again.Draft.Hash());
        }

        [Theory]
        [MemberData(nameof(Invalid))]
        public void InvalidDraftHasExactlyItsIssues(string file)
        {
            var v = Load("invalid", file);
            PlanDraft d;
            var got = IssuesOf(v, out d);
            Assert.NotEmpty(got);
            Assert.Equal(Expected(v), got);
        }

        [Fact]
        public void EnoughVectors()
        {
            Assert.True(Valid().Count() >= 6);
            Assert.True(Invalid().Count() >= 15);
            foreach (var f in Invalid()) Assert.NotEmpty(Load("invalid", (string)f[0]).Get("expectedIssues").Items);
        }

        [Fact]
        public void ANonObjectIsOneIssueAtTheRoot()
        {
            var r = PlanParser.Parse(BridgeJson.Parse("[1]"));
            Assert.False(r.Ok);
            Assert.Equal("WRONG_TYPE @ ", r.Issues.Single().Code + " @ " + r.Issues.Single().Path);
        }

        [Fact]
        public void IssueJsonShape()
        {
            var r = PlanParser.Parse(BridgeJson.Parse("{}"));
            var j = r.Issues.First().ToJson();
            Assert.Equal(new[] { "severity", "code", "path", "message" }, j.Properties.Select(p => p.Key).ToArray());
            Assert.Equal("error", j.GetString("severity"));
        }

        [Fact]
        public void DefaultsAndOptionalFields()
        {
            var d = PlanParser.Parse(Load("valid", "f-overnight-extreme-of-last.json").Get("draft")).Draft;
            Assert.Null(d.Stop.OffsetTicks);
            Assert.Equal(1, d.Stop.EffectiveOffsetTicks);
            Assert.Equal(BarKind.ExtremeOfLast, d.Stop.Bar.Kind);
            Assert.Equal(5, d.Stop.Bar.N);
            Assert.Equal("18:00", d.Trigger.Children[0].From);
            var c = PlanParser.Parse(Load("valid", "c-uc8-scale-in.json").Get("draft")).Draft;
            Assert.Null(c.Trigger.Children[0].Level.Params);
            Assert.Equal("AB_Z_0007", c.Trigger.Children[1].Level.Tag);
        }
    }
}
