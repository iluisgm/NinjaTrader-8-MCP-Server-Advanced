using System;
using AgentBridge.Core.Json;
using Xunit;

namespace AgentBridge.Core.Tests.Json
{
    public class BridgeJsonTests
    {
        [Fact]
        public void NestedObjectRoundTrips()
        {
            const string src = "{\"a\":1,\"b\":[true,false,null,\"x\"],\"c\":{\"d\":-0.25,\"e\":{}},\"f\":[]}";
            Assert.Equal(src, BridgeJson.Parse(src).ToString());
        }

        [Fact]
        public void UnicodeEscapeDecodes()
        {
            Assert.Equal("é", BridgeJson.Parse("\"\\u00e9\"").StringValue);
        }

        [Fact]
        public void DuplicateKeyThrows()
        {
            Assert.Throws<JsonParseException>(() => BridgeJson.Parse("{\"a\":1,\"a\":2}"));
        }

        [Theory]
        [InlineData("{\"a\":1,}")]
        [InlineData("[1,2,]")]
        public void TrailingCommaThrows(string src)
        {
            Assert.Throws<JsonParseException>(() => BridgeJson.Parse(src));
        }

        [Fact]
        public void Depth64IsAllowedAnd65Throws()
        {
            BridgeJson.Parse(new string('[', 64) + new string(']', 64));
            Assert.Throws<JsonParseException>(() => BridgeJson.Parse(new string('[', 65) + new string(']', 65)));
        }

        [Fact]
        public void ExponentParses()
        {
            Assert.Equal(1000.0, BridgeJson.Parse("1e3").NumberValue);
        }

        [Fact]
        public void NegativeFractionKeepsExactText()
        {
            var v = BridgeJson.Parse("-0.25");
            Assert.Equal(-0.25, v.NumberValue);
            Assert.Equal("-0.25", v.ToString());
        }

        [Fact]
        public void PriceKeepsExactText()
        {
            Assert.Equal("[20100.25]", BridgeJson.Parse("[20100.25]").ToString());
        }

        [Fact]
        public void WriterEscapesTabAndControlChars()
        {
            var s = new JsonWriter().Value("a\tb\u0001\"\\").ToString();
            Assert.Equal("\"a\\tb\\u0001\\\"\\\\\"", s);
        }

        [Fact]
        public void WriterRefusesNaN()
        {
            Assert.Throws<ArgumentException>(() => new JsonWriter().Value(double.NaN));
            Assert.Throws<ArgumentException>(() => new JsonWriter().Value(double.PositiveInfinity));
        }

        [Fact]
        public void EnsureOnlyThrowsOnExtraKey()
        {
            var o = BridgeJson.Parse("{\"a\":1,\"zz\":2}");
            var ex = Assert.Throws<UnknownFieldException>(() => o.EnsureOnly("a"));
            Assert.Equal("zz", ex.Field);
            o.EnsureOnly("a", "zz");
        }

        [Theory]
        [InlineData("01")]
        [InlineData("1.")]
        [InlineData("+1")]
        [InlineData(".5")]
        [InlineData("1e")]
        [InlineData("tru")]
        [InlineData("\"abc")]
        [InlineData("\"a\\x\"")]
        [InlineData("{\"a\" 1}")]
        [InlineData("{a:1}")]
        [InlineData("[1] [2]")]
        [InlineData("")]
        public void InvalidInputThrows(string src)
        {
            Assert.Throws<JsonParseException>(() => BridgeJson.Parse(src));
        }

        [Fact]
        public void RawControlCharInStringThrows()
        {
            Assert.Throws<JsonParseException>(() => BridgeJson.Parse("\"a\nb\""));
        }

        [Fact]
        public void InputOverOneMegabyteThrows()
        {
            var big = "\"" + new string('a', BridgeJson.MaxLength) + "\"";
            Assert.Throws<JsonParseException>(() => BridgeJson.Parse(big));
        }

        [Fact]
        public void TypedGettersCheckTypes()
        {
            var o = BridgeJson.Parse("{\"s\":\"x\",\"n\":2,\"f\":2.5,\"b\":true}");
            Assert.Equal("x", o.GetString("s"));
            Assert.Equal(2, o.GetInt("n"));
            Assert.Equal(2.5, o.GetDouble("f"));
            Assert.True(o.GetBool("b"));
            Assert.Throws<FieldTypeException>(() => o.GetInt("f"));
            Assert.Throws<FieldTypeException>(() => o.GetString("n"));
            Assert.Throws<MissingJsonFieldException>(() => o.GetString("missing"));
        }

        [Fact]
        public void IndentedWriterIsStable()
        {
            var v = BridgeJson.Parse("{\"a\":[1,2],\"b\":{}}");
            Assert.Equal("{\n  \"a\": [\n    1,\n    2\n  ],\n  \"b\": {}\n}", JsonWriter.Serialize(v, true));
        }

        [Fact]
        public void WriterBuildsObjects()
        {
            var s = new JsonWriter().BeginObject().Name("k").Value(1.5).Name("n").Null().Name("a").BeginArray().Value(1).Value("x").EndArray().EndObject().ToString();
            Assert.Equal("{\"k\":1.5,\"n\":null,\"a\":[1,\"x\"]}", s);
        }

        [Fact]
        public void WholeDoubleWritesWithoutFraction()
        {
            Assert.Equal("20100", new JsonWriter().Value(20100.0).ToString());
        }
    }
}
