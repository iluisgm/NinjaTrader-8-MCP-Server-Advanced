using System.Collections.Generic;
using System.IO;
using System.Linq;
using AgentBridge.Core.Control;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using AgentBridge.Core.Wire;
using Xunit;

namespace AgentBridge.Core.Tests.Control
{
    /// <summary>T-051: every case of shared/vectors/control/coercion.json.</summary>
    public class ParameterCoercionTests
    {
        private static JsonValue Doc() { return BridgeJson.Parse(File.ReadAllText(Path.Combine(RepoPaths.Vectors("control"), "coercion.json"))); }

        public static IEnumerable<object[]> ParameterCases() { return Doc().Get("parameters").Items.Select(c => new object[] { c.GetString("name") }); }

        public static IEnumerable<object[]> PeriodCases() { return Doc().Get("periods").Items.Select(c => new object[] { c.GetString("text") }); }

        private static ParameterInfo Param(JsonValue o)
        {
            var p = new ParameterInfo
            {
                Name = o.GetString("name"), Type = o.GetString("type"), Editable = o.GetBool("editable"),
                Min = o.Get("min").Kind == JsonKind.Null ? (double?)null : o.GetDouble("min"),
                Max = o.Get("max").Kind == JsonKind.Null ? (double?)null : o.GetDouble("max"),
            };
            if (o.Has("options")) p.Options = o.Get("options").Items.Select(x => x.StringValue).ToList();
            return p;
        }

        [Theory]
        [MemberData(nameof(ParameterCases))]
        public void CoercionVector(string name)
        {
            var c = Doc().Get("parameters").Items.Single(x => x.GetString("name") == name);
            var p = Param(c.Get("param"));
            if (c.Has("error"))
            {
                var ex = Assert.Throws<BridgeException>(() => ParameterCoercion.Coerce(p, c.Get("value")));
                Assert.Equal("INVALID_ARGUMENT", ex.Error.Code);
                Assert.Equal("value", ex.Details.GetString("field"));
                return;
            }
            var got = ParameterCoercion.Coerce(p, c.Get("value"));
            var want = c.Get("expect");
            switch (want.Kind)
            {
                case JsonKind.Number: Assert.Equal(want.NumberValue, System.Convert.ToDouble(got)); break;
                case JsonKind.Bool: Assert.Equal(want.BoolValue, got); break;
                default: Assert.Equal(want.StringValue, got); break;
            }
        }

        [Fact]
        public void IntComesBackAsLong()
        {
            Assert.IsType<long>(ParameterCoercion.Coerce(new ParameterInfo { Name = "Period", Type = "int", Editable = true }, JsonValue.Number(21L)));
        }

        [Theory]
        [MemberData(nameof(PeriodCases))]
        public void PeriodVector(string text)
        {
            var c = Doc().Get("periods").Items.Single(x => x.GetString("text") == text);
            if (c.Has("error"))
            {
                var ex = Assert.Throws<BridgeException>(() => Period.Parse(text));
                Assert.Equal("INVALID_ARGUMENT", ex.Error.Code);
                return;
            }
            var p = Period.Parse(text);
            Assert.Equal(c.Get("expect").GetString("type"), p.Type);
            Assert.Equal(c.Get("expect").GetInt("value"), p.Value);
        }

        [Fact]
        public void PeriodErrorListsTheAcceptedForms()
        {
            var ex = Assert.Throws<BridgeException>(() => Period.Parse("2m"));
            Assert.Contains("Minute", ex.Message);
        }
    }
}
