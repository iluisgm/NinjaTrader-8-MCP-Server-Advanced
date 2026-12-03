using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AgentBridge.Core.Avatar;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using Xunit;

namespace AgentBridge.Core.Tests.Avatar
{
    /// <summary>The silent notice (WP-B5, spec §5.3, D-067): the text rules (shared vector, run by the fake bridge too) and the queue behind Kaze's bubble.</summary>
    public class NoticeTests
    {
        private static JsonValue Doc() { return BridgeJson.Parse(File.ReadAllText(Path.Combine(RepoPaths.Vectors("notices"), "rules.json"))); }

        private static IList<string> VectorTools() { return Doc().Get("toolNames").Items.Select(i => i.StringValue).ToList(); }

        public static IEnumerable<object[]> Accepted() { return Doc().Get("accept").Items.Select(t => new object[] { t.StringValue }); }

        public static IEnumerable<object[]> Rejected() { return Doc().Get("reject").Items.Select(r => new object[] { r.GetString("text"), r.GetString("reason") }); }

        [Theory]
        [MemberData(nameof(Accepted))]
        public void TheVectorAcceptsThese(string text)
        {
            Assert.Null(NoticeRules.Problem(text, VectorTools()));
            Assert.Null(NoticeRules.Problem(text, NoticeRules.RegisteredTools()));   // and none of them contains a real tool name
        }

        [Theory]
        [MemberData(nameof(Rejected))]
        public void TheVectorRefusesTheseWithTheFirstFailingRule(string text, string reason)
        {
            Assert.Equal(reason, NoticeRules.Problem(text, VectorTools()));
        }

        [Fact]
        public void TheRuleOrderIsTheTypeScriptOrder_LengthShapeIdToolNameCharsAcronymWord()
        {
            // a text that breaks several rules answers the first one in the order
            Assert.Equal("LENGTH", NoticeRules.Problem("", new string[0]));
            Assert.Equal("SHAPE", NoticeRules.Problem("lower p_0001 get_bars VWAP api", new[] { "get_bars" }));
            Assert.Equal("ID", NoticeRules.Problem("See p_0001 get_bars VWAP api.", new[] { "get_bars" }));
            Assert.Equal("TOOL_NAME", NoticeRules.Problem("See get_bars VWAP api.", new[] { "get_bars" }));
            Assert.Equal("CHARS", NoticeRules.Problem("See x_y VWAP api.", new string[0]));
            Assert.Equal("ACRONYM", NoticeRules.Problem("See VWAP api.", new string[0]));
            Assert.Equal("WORD", NoticeRules.Problem("See the api.", new string[0]));
        }

        [Fact]
        public void TheFullStopIsAllowedAndTheCapitalRuleIsCaseSensitive_TheWordRuleIsNot()
        {
            Assert.Null(NoticeRules.Problem("Level 20000.25 held.", new string[0]));    // '.' inside is fine (the TypeScript charset has it)
            Assert.Null(NoticeRules.Problem("Plan A is on.", new string[0]));           // one capital is not an acronym
            Assert.Equal("ACRONYM", NoticeRules.Problem("It is OK.", new string[0]));
            Assert.Equal("WORD", NoticeRules.Problem("Open the API list.".Replace("API", "Api"), new string[0]));   // WORD ignores case; Api is not an acronym
            Assert.Equal("WORD", NoticeRules.Problem("Hit the JSON file.".Replace("JSON", "Json"), new string[0]));
        }

        [Theory]
        [InlineData("Line one.\nLine two.")]
        [InlineData("A note\r.")]
        public void ALineBreakIsNotAShapeNorAllowedCharacters(string text)
        {
            var p = NoticeRules.Problem(text, new string[0]);
            Assert.Contains(p, new[] { "SHAPE", "CHARS" });
            Assert.NotNull(p);
        }

        [Fact]
        public void ATrailingNewlineIsNotAFullStop_TheShapeEndsAtTheEndOfTheText()
        {
            Assert.Equal("SHAPE", NoticeRules.Problem("Done.\n", new string[0]));   // $ in .NET would pass this one: the rule is the JavaScript one
        }

        [Fact]
        public void RegisteredToolsComeFromTheSameTableKazeSpeaksFrom()
        {
            var tools = NoticeRules.RegisteredTools();
            Assert.Contains("send_notice", tools);
            Assert.Contains("arm_plan", tools);
            Assert.Equal("TOOL_NAME", NoticeRules.Problem("I used flatten_account.", tools));
        }

        [Fact]
        public void TheBodyIsExactlyText_AndABadOneIsInvalidArgumentWithTheField()
        {
            Assert.Equal("Done.", NoticeRules.ParseBody(BridgeJson.Parse("{\"text\":\"Done.\"}"), new string[0]));
            Func<string, BridgeException> bad = s => Assert.Throws<BridgeException>(() => NoticeRules.ParseBody(BridgeJson.Parse(s), new string[0]));
            Assert.Equal("text", bad("{}").Details.GetString("field"));
            Assert.Equal("text", bad("{\"text\":3}").Details.GetString("field"));
            Assert.Equal("extra", bad("{\"text\":\"Done.\",\"extra\":1}").Details.GetString("field"));
            var shape = bad("{\"text\":\"no capital.\"}");
            Assert.Equal("INVALID_ARGUMENT", shape.Error.Code);
            Assert.Equal("SHAPE", shape.Details.GetString("reason"));
            Assert.Contains("a capital first and a full stop last", shape.Message);
            Assert.Equal("(body)", bad("[]").Details.GetString("field"));
        }

        // ---- the board ----

        private DateTimeOffset now = new DateTimeOffset(2026, 10, 5, 14, 0, 0, TimeSpan.Zero);

        private NoticeBoard Board() { return new NoticeBoard(() => now); }

        [Fact]
        public void ANoticeStaysUpEightSecondsThenGoes()
        {
            var b = Board();
            var r = b.Post("First.");
            Assert.True(r.Shown);
            Assert.Equal(8000, r.ExpiresInMs);
            Assert.Equal("First.", b.Current());
            now = now.AddSeconds(7.9);
            Assert.Equal("First.", b.Current());
            now = now.AddSeconds(0.2);
            Assert.Null(b.Current());
        }

        [Fact]
        public void ASecondOneWaitsForTheFirstsThreeSecondsThenTheNewestWins()
        {
            var b = Board();
            b.Post("First.");
            now = now.AddSeconds(1);
            b.Post("Second.");
            now = now.AddSeconds(0.5);
            b.Post("Third.");
            Assert.Equal("First.", b.Current());          // 1.5 s in: the first keeps its minimum
            now = now.AddSeconds(1.6);                    // 3.1 s in
            Assert.Equal("Third.", b.Current());          // the newest took over, the second was passed over
            now = now.AddSeconds(8.1);
            Assert.Null(b.Current());
        }

        [Fact]
        public void TheQueueHoldsThreeAndTheNewestIsKept()
        {
            var b = Board();
            b.Post("Zero.");
            foreach (var t in new[] { "One.", "Two.", "Three.", "Four." }) b.Post(t);
            now = now.AddSeconds(3.1);
            Assert.Equal("Four.", b.Current());
        }

        [Fact]
        public void TheSameTextWithinAMinuteIsDroppedAndAfterItIsShownAgain()
        {
            var b = Board();
            Assert.True(b.Post("Same.").Shown);
            now = now.AddSeconds(20);
            var again = b.Post("Same.");
            Assert.False(again.Shown);
            Assert.Equal(0, again.ExpiresInMs);
            now = now.AddSeconds(41);
            Assert.True(b.Post("Same.").Shown);
        }

        [Fact]
        public void SevenInAMinuteIsLimitExceededWithRetryAfter()
        {
            var b = Board();
            for (int i = 0; i < 6; i++) { Assert.True(b.Post("Note number " + (char)('a' + i) + ".").Shown); now = now.AddSeconds(5); }
            var ex = Assert.Throws<BridgeException>(() => b.Post("One too many."));
            Assert.Equal("LIMIT_EXCEEDED", ex.Error.Code);
            Assert.Equal(422, ex.Error.Status);
            long retry = (long)ex.Details.GetDouble("retryAfterMs");
            Assert.InRange(retry, 29000, 30000);   // the oldest of the six is 30 s old
            now = now.AddMilliseconds(retry + 1);
            Assert.True(b.Post("One too many.").Shown);
        }

        [Fact]
        public void ADroppedDuplicateDoesNotCountAgainstTheLimit()
        {
            var b = Board();
            for (int i = 0; i < 20; i++) b.Post("Same.");
            Assert.True(b.Post("Another one.").Shown);
        }

        [Fact]
        public void TheNoticeIsNotACallThatMovesKaze_ClassifyIsNoneAtAnyStatus()
        {
            Assert.Equal(AvatarCall.None, AvatarCalls.Classify("POST", "/v1/notices", 200));
            Assert.Equal(AvatarCall.None, AvatarCalls.Classify("POST", "/v1/notices", 422));
            Assert.Equal(AvatarCall.None, AvatarCalls.Classify("POST", "/v1/notices/", 400));
            Assert.Equal(AvatarCall.Change, AvatarCalls.Classify("POST", "/v1/trade/enter", 200));
        }
    }
}
