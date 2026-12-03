using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using AgentBridge.Core.Avatar;
using AgentBridge.Core.Json;
using AgentBridge.Core.Plans;
using AgentBridge.Core.Wire;
using Xunit;

namespace AgentBridge.Core.Tests.Avatar
{
    /// <summary>
    /// T-138: Kaze speaks plainly. shared/vectors/avatar/tool-phrases.json is the guard shared with the MCP tests (a tool
    /// the server registers must have an entry there); this file keeps the vector and the C# table equal and checks the
    /// rules on every line Kaze can say, in every moment, with any tool.
    /// </summary>
    public class AvatarPhrasesTests
    {
        private static JsonValue Doc() { return BridgeJson.Parse(File.ReadAllText(Path.Combine(RepoPaths.Vectors("avatar"), "tool-phrases.json"))); }

        public static IEnumerable<object[]> VectorTools() { return Doc().Get("tools").Items.Select(t => new object[] { t.GetString("tool") }); }

        /// <summary>Never in a line: an underscore, a brace, a plan id (p_0042) or a code (HOST_CHART_CHANGED).</summary>
        private static readonly Regex Code = new Regex(@"_|\{|\}|p_0|[A-Z]{3,}_");

        /// <summary>Technical words that do not belong in what Kaze says.</summary>
        private static readonly Regex Jargon = new Regex(@"\b(api|json|http|https|url|mcp|route|routes|endpoint|payload|schema|tool|tools|id|ids|null|undefined)\b", RegexOptions.IgnoreCase);

        private static readonly Regex Acronym = new Regex(@"\b[A-Z]{2,}\b");

        private static void AssertPlain(string line, string where)
        {
            Assert.False(string.IsNullOrWhiteSpace(line), where + ": empty line");
            Assert.False(Code.IsMatch(line), where + ": code text in \"" + line + "\"");
            Assert.False(Jargon.IsMatch(line), where + ": technical word in \"" + line + "\"");
            Assert.DoesNotContain("  ", line);
            Assert.Equal(line.Trim(), line);
        }

        // ---- the vector and the table ----

        [Fact]
        public void VectorToolsAreUniqueAndIncludeThePlannedOnes()
        {
            var tools = Doc().Get("tools").Items.Select(t => t.GetString("tool")).ToList();
            Assert.Equal(tools.Count, tools.Distinct().Count());
            var planned = Doc().Get("planned").Items.Select(p => p.StringValue).ToList();
            foreach (var p in new[] { "get_market_context", "draw_batch", "ultra_off" })
            {
                Assert.Contains(p, planned);
                Assert.Contains(p, tools);
            }
            foreach (var p in planned) Assert.Contains(p, tools);
            Assert.True(tools.Count >= 39, "the vector lost tools: " + tools.Count);
        }

        [Theory]
        [MemberData(nameof(VectorTools))]
        public void TheTableSaysWhatTheVectorSays(string tool)
        {
            var t = Doc().Get("tools").Items.Single(x => x.GetString("tool") == tool);
            Assert.True(AvatarPhrases.Has(tool), tool + " is in the vector but has no entry in AvatarPhrases");
            Assert.Equal(t.GetString("present"), AvatarPhrases.Present(tool));
            Assert.Equal(t.GetString("past"), AvatarPhrases.Past(tool));
        }

        [Fact]
        public void TheTableHasNothingTheVectorLacks()
        {
            var vector = Doc().Get("tools").Items.Select(t => t.GetString("tool")).OrderBy(x => x, StringComparer.Ordinal).ToList();
            var table = AvatarPhrases.Tools.OrderBy(x => x, StringComparer.Ordinal).ToList();
            Assert.Equal(vector, table);
        }

        [Theory]
        [MemberData(nameof(VectorTools))]
        public void EveryToolHasAPresentAndAPastLineInPlainWords(string tool)
        {
            string present = AvatarPhrases.Present(tool), past = AvatarPhrases.Past(tool);
            foreach (var line in new[] { present, past })
            {
                AssertPlain(line, tool);
                Assert.True(line.Length <= AvatarPhrases.MaxLength, tool + ": " + line.Length + " characters in \"" + line + "\"");
                Assert.False(Acronym.IsMatch(line), tool + ": an acronym in \"" + line + "\"");
                Assert.True(line.All(c => c < 128), tool + ": not plain ASCII in \"" + line + "\"");
                Assert.True(char.IsUpper(line[0]), tool + ": \"" + line + "\" does not start with a capital");
                Assert.EndsWith(".", line);
            }
            Assert.NotEqual(present, past);
            Assert.DoesNotContain(tool, present);
            Assert.DoesNotContain(tool, past);
        }

        [Theory]
        [MemberData(nameof(VectorTools))]
        public void ToolNamesSurviveTheCleaningTheWindowAppliesToTheHeader(string tool)
        {
            // AvatarFeed keeps AvatarClient.Clean(X-NT8Bridge-Tool); the lookup must still find the tool afterwards
            Assert.Equal(tool, AvatarClient.Clean(tool));
            Assert.Equal(AvatarPhrases.Present(tool), AvatarPhrases.Present(AvatarClient.Clean(tool)));
        }

        [Fact]
        public void TheOwnersExampleLinesAreThere()
        {
            Assert.Equal("Checking that everything is connected.", AvatarPhrases.Present("bridge_status"));
            Assert.Equal("Drawing a zone on your chart.", AvatarPhrases.Present("draw_zone"));
            Assert.Equal("Zone drawn.", AvatarPhrases.Past("draw_zone"));
        }

        // ---- what Kaze says ----

        private static readonly string[] OddTools =
        {
            null, "", "   ", "mystery_tool_9", "(startup)", "startup", "(version check)", "version check", "p_0042", "HOST_CHART_CHANGED", "{\"a\":1}", "GET_BARS",
        };

        [Fact]
        public void NoLineInAnyMomentWithAnyToolHasCodeText()
        {
            var tools = AvatarPhrases.Tools.Concat(OddTools).ToList();
            foreach (AvatarMoment m in Enum.GetValues(typeof(AvatarMoment)))
                foreach (var tool in tools)
                {
                    string line = AvatarSay.Text(m, tool);
                    AssertPlain(line, m + " / " + (tool ?? "(none)"));
                    Assert.True(line.Length <= 60, m + ": " + line.Length + " characters in \"" + line + "\"");
                }
        }

        [Fact]
        public void AnUnknownToolNameIsNeverShown()
        {
            foreach (AvatarMoment m in new[] { AvatarMoment.Reading, AvatarMoment.Working, AvatarMoment.Done, AvatarMoment.Refused, AvatarMoment.Draft })
            {
                string line = AvatarSay.Text(m, "mystery_tool_9");
                Assert.DoesNotContain("mystery", line);
                Assert.DoesNotContain("9", line);
            }
        }

        [Fact]
        public void ReadingAndWorkingSayTheToolsPresentLineAndDoneItsPastLine()
        {
            foreach (var tool in AvatarPhrases.Tools)
            {
                Assert.Equal(AvatarPhrases.Present(tool), AvatarSay.Text(AvatarMoment.Reading, tool));
                Assert.Equal(AvatarPhrases.Present(tool), AvatarSay.Text(AvatarMoment.Working, tool));
                Assert.Equal(AvatarPhrases.Past(tool), AvatarSay.Text(AvatarMoment.Done, tool));
            }
            Assert.Equal("Checking that everything is connected.", AvatarSay.Text(AvatarMoment.Reading, "bridge_status"));
        }

        [Fact]
        public void AnUnknownOrMissingToolGetsTheGenericLineOfItsMoment()
        {
            foreach (var tool in new[] { null, "", "   ", "mystery_tool_9", "ultra_on" })
            {
                Assert.Equal(AvatarPhrases.ReadingGeneric, AvatarSay.Text(AvatarMoment.Reading, tool));
                Assert.Equal(AvatarPhrases.WorkingGeneric, AvatarSay.Text(AvatarMoment.Working, tool));
                Assert.Equal(AvatarPhrases.DoneGeneric, AvatarSay.Text(AvatarMoment.Done, tool));
            }
            Assert.False(AvatarPhrases.Has("mystery_tool_9"));
            Assert.Null(AvatarPhrases.Present("mystery_tool_9"));
            Assert.Null(AvatarPhrases.Past(null));
        }

        [Fact]
        public void TheServersOwnChecksSpeakLikeTheStatusCall()
        {
            // the MCP server sends "(startup)" and "(version check)"; the window cleans them to these (AvatarClient.Clean)
            foreach (var label in new[] { "(startup)", "startup", "(version check)", "version check", "  Startup " })
                Assert.Equal(AvatarPhrases.Present("bridge_status"), AvatarPhrases.Present(label));
            Assert.Equal("startup", AvatarClient.Clean("(startup)"));
            Assert.Equal("version check", AvatarClient.Clean("(version check)"));
        }

        [Fact]
        public void TheToolNameIsMatchedWithoutCareForCaseOrSpaces()
        {
            Assert.Equal(AvatarPhrases.Present("get_bars"), AvatarPhrases.Present("GET_BARS"));
            Assert.Equal(AvatarPhrases.Past("get_bars"), AvatarPhrases.Past("  get_bars  "));
        }

        [Fact]
        public void TheLinesWithNoToolInThemAreTheOwnersWords()
        {
            Assert.Equal("Resting. Call me when you need me.", AvatarSay.Text(AvatarMoment.Idle, null));
            Assert.Equal("I wrote a plan. Have a look: only you can arm it.", AvatarSay.Text(AvatarMoment.Draft, null));
            Assert.Equal("A plan is armed. I'm watching it with you.", AvatarSay.Text(AvatarMoment.OnGuard, null));
            Assert.Equal("Filled. The details are in Activity.", AvatarSay.Text(AvatarMoment.Fill, null));
            Assert.Equal("That didn't go through. The reason is in Activity.", AvatarSay.Text(AvatarMoment.Refused, null));
            Assert.Equal("Something needs you. Check the Plans tab.", AvatarSay.Text(AvatarMoment.Worried, null));
            // the same whatever tool made the call
            foreach (var m in new[] { AvatarMoment.Draft, AvatarMoment.Refused, AvatarMoment.Fill, AvatarMoment.Worried, AvatarMoment.OnGuard, AvatarMoment.Idle, AvatarMoment.Awake })
                Assert.Equal(AvatarSay.Text(m, null), AvatarSay.Text(m, "draw_zone"));
        }

        // ---- the client's name ----

        [Theory]
        [InlineData("claude-code", "Claude Code")]
        [InlineData("Claude-Code", "Claude Code")]
        [InlineData("claude-ai", "Claude")]
        [InlineData("claude.ai", "Claude")]
        [InlineData("Claude.AI", "Claude")]
        [InlineData("Claude Desktop", "Claude Desktop")]
        [InlineData("my-cool_client.v2", "My Cool Client V2")]
        [InlineData("  spaced   out name ", "Spaced Out Name")]
        [InlineData("cursor", "Cursor")]
        [InlineData("---", null)]
        [InlineData("\u0001\u0002", null)]
        [InlineData("", null)]
        [InlineData(null, null)]
        public void TheClientNameIsShownAsPeopleSayIt(string raw, string want)
        {
            Assert.Equal(want, AvatarClient.Display(raw));
        }

        [Fact]
        public void TheClientNameInCapitalsIsWhatTheHeaderReads()
        {
            Assert.Equal("KAZE · VIA CLAUDE CODE", "KAZE · VIA " + AvatarClient.Display("claude-code").ToUpperInvariant());
        }

        [Fact]
        public void TheClientNameIsStillCleanedAndClipped()
        {
            Assert.Equal("Scriptalert1script", AvatarClient.Display("<script>alert(1)</script>"));
            Assert.True(AvatarClient.Display(new string('a', 100)).Length <= AvatarClient.MaxLength);
        }

        // ---- the new-plan bubble ----

        [Theory]
        [InlineData("entry", "long", "MNQ 12-26", "Second", 30, "New plan: long MNQ on the 30-second chart. Click to review.")]
        [InlineData("entry", "short", "MNQ 12-26", "Minute", 1, "New plan: short MNQ on the 1-minute chart. Click to review.")]
        [InlineData("entry", "long", "ES 12-26", "Minute", 5, "New plan: long ES on the 5-minute chart. Click to review.")]
        [InlineData("entry", "long", "MNQ 12-26", "Day", 1, "New plan: long MNQ on the daily chart. Click to review.")]
        [InlineData("entry", "long", "EUR/USD", "Minute", 15, "New plan: long EUR/USD on the 15-minute chart. Click to review.")]
        [InlineData("entry", "long", "MNQ 12-26", null, 0, "New plan: long MNQ. Click to review.")]
        [InlineData("entry", "long", "MNQ 12-26", "Parsec", 3, "New plan: long MNQ. Click to review.")]
        [InlineData("scale_in", "short", "MNQ 12-26", "Second", 30, "New plan: add to your short MNQ on the 30-second chart. Click to review.")]
        [InlineData("scale_out", "long", "MNQ 12-26", "Minute", 2, "New plan: trim your long MNQ on the 2-minute chart. Click to review.")]
        [InlineData("manage", "long", "MNQ 12-26", "Second", 30, "New plan: manage your long MNQ trade on the 30-second chart. Click to review.")]
        [InlineData("manage", null, null, "Second", 30, "New plan: manage your trade on the 30-second chart. Click to review.")]
        [InlineData("entry", null, "MNQ 12-26", "Second", 30, "New plan: MNQ on the 30-second chart. Click to review.")]
        [InlineData("entry", null, null, "Second", 30, "New plan on the 30-second chart. Click to review.")]
        [InlineData("entry", null, null, null, 0, "New plan. Click to review.")]
        public void TheNewPlanBubbleIsBuiltFromTheDraftsFields(string intent, string side, string instrument, string periodType, int periodValue, string want)
        {
            Assert.Equal(want, AvatarSay.NewPlan(intent, side, instrument, periodType, periodValue));
        }

        [Fact]
        public void TheNewPlanBubbleUsesTheDraftsFieldsAndNotItsFreeText()
        {
            var draft = new PlanDraft
            {
                Name = "Sim101 p_0042 HOST_CHART_CHANGED", Notes = "tok=abc", Account = "Sim101", Instrument = "MNQ 12-26",
                HostChartId = "c5", Intent = PlanDraft.IntentEntry, Side = "long",
            };
            string text = AvatarSay.NewPlan(draft.Intent, draft.Side, draft.Instrument, "Second", 30);
            Assert.Equal("New plan: long MNQ on the 30-second chart. Click to review.", text);
            foreach (var secret in new[] { "Sim101", "p_0042", "HOST_CHART", "tok", "c5", "12-26" }) Assert.DoesNotContain(secret, text);
        }

        private static Plan PlanOf(string intent, string side, string instrument, HostChartRef chart)
        {
            return new Plan
            {
                PlanId = "p_0042", HostChart = chart,
                Draft = new PlanDraft { Name = "Sim101 p_0042 HOST_CHART_CHANGED", Account = "Sim101", Instrument = instrument, HostChartId = "c5", Intent = intent, Side = side },
            };
        }

        [Fact]
        public void TheNewPlanBubbleNamesThePeriodTheBridgeRecordedOnThePlan()
        {
            // T-139: the chart the plan is enforced on (A13), not a second read of the chart window
            var chart = new HostChartRef("MNQ 12-26", new Period("Second", 30));
            Assert.Equal("New plan: long MNQ on the 30-second chart. Click to review.", AvatarSay.NewPlan(PlanOf("entry", "long", "MNQ 12-26", chart)));
            Assert.Equal("New plan: short MNQ on the 2-minute chart. Click to review.",
                AvatarSay.NewPlan(PlanOf("entry", "short", "MNQ 12-26", new HostChartRef("MNQ 12-26", new Period("Minute", 2)))));
            Assert.Equal("New plan: manage your long MNQ trade on the 30-second chart. Click to review.", AvatarSay.NewPlan(PlanOf("manage", "long", "MNQ 12-26", chart)));
            Assert.Equal("New plan: add to your short MNQ on the daily chart. Click to review.",
                AvatarSay.NewPlan(PlanOf("scale_in", "short", "MNQ 12-26", new HostChartRef("MNQ 12-26", new Period("Day", 1)))));
        }

        [Fact]
        public void WithNoRecordedChartTheNewPlanBubbleLeavesTheChartOut()
        {
            // a plan from before T-139, or a chart the bridge could not read: no period is guessed
            Assert.Equal("New plan: long MNQ. Click to review.", AvatarSay.NewPlan(PlanOf("entry", "long", "MNQ 12-26", null)));
            Assert.Equal("New plan: manage your long MNQ trade. Click to review.", AvatarSay.NewPlan(PlanOf("manage", "long", "MNQ 12-26", null)));
        }

        [Fact]
        public void TheNewPlanBubbleOfAPlanHasNoAccountNameNoIdAndNoFreeText()
        {
            var plan = PlanOf("entry", "long", "MNQ 12-26", new HostChartRef("MNQ 12-26", new Period("Second", 30)));
            string text = AvatarSay.NewPlan(plan);
            foreach (var secret in new[] { "Sim101", "p_0042", "HOST_CHART", "c5", "12-26" }) Assert.DoesNotContain(secret, text);
            Assert.False(Code.IsMatch(text), text);
        }

        [Fact]
        public void TheNewPlanBubbleOfNoPlanIsPlain()
        {
            Assert.Equal("New plan. Click to review.", AvatarSay.NewPlan((Plan)null));
            Assert.Equal("New plan. Click to review.", AvatarSay.NewPlan(new Plan()));
        }

        [Fact]
        public void TheNewPlanBubbleKeepsOnlyASafeInstrumentRoot()
        {
            string text = AvatarSay.NewPlan("entry", "long", "ab_cd<x> 12-26", "Second", 30);
            Assert.False(Code.IsMatch(text), text);
            Assert.DoesNotContain("<", text);
            Assert.Contains("abcdx", text);
            Assert.Contains("MNQ", AvatarSay.NewPlan("entry", "long", "  MNQ 12-26", "Second", 30));
            string longName = AvatarSay.NewPlan("entry", "long", new string('A', 60) + " 12-26", "Second", 30);
            Assert.True(longName.Length < 90, longName);
        }

        [Theory]
        [InlineData("Second", 30, "30-second")]
        [InlineData("Minute", 1, "1-minute")]
        [InlineData("Minute", 240, "240-minute")]
        [InlineData("minute", 5, "5-minute")]
        [InlineData("Day", 1, "daily")]
        [InlineData("Day", 3, "3-day")]
        [InlineData("Week", 1, "weekly")]
        [InlineData("Week", 2, "2-week")]
        [InlineData("Tick", 1000, "1000-tick")]
        [InlineData("Volume", 500, "500-volume")]
        [InlineData("Range", 8, "8-range")]
        [InlineData("Renko", 4, null)]
        [InlineData(null, 5, null)]
        [InlineData("Minute", 0, null)]
        [InlineData("Minute", -3, null)]
        public void ThePeriodInWords(string type, int value, string want)
        {
            Assert.Equal(want, AvatarSay.PeriodWords(type, value));
        }
    }
}
