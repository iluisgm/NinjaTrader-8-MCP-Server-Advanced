using System.Collections.Generic;
using System.IO;
using System.Linq;
using AgentBridge.Core.Json;
using AgentBridge.Core.Redaction;
using Xunit;

namespace AgentBridge.Core.Tests.Redaction
{
    public class RedactorTests
    {
        public static IEnumerable<object[]> Vectors()
        {
            return Directory.GetFiles(RepoPaths.Vectors("redaction"), "*.json").OrderBy(f => f).Select(f => new object[] { Path.GetFileName(f) });
        }

        [Theory]
        [MemberData(nameof(Vectors))]
        public void VectorPasses(string file)
        {
            var v = BridgeJson.Parse(File.ReadAllText(Path.Combine(RepoPaths.Vectors("redaction"), file)));
            int count;
            var scrubbed = Redactor.Scrub(v.Get("input"), out count);
            Assert.Equal(v.Get("expected").ToString(), scrubbed.ToString());
            Assert.Equal(v.GetInt("count"), count);
        }

        [Fact]
        public void AtLeastEightVectorsExist()
        {
            Assert.True(Vectors().Count() >= 8);
        }

        [Fact]
        public void ScrubDoesNotChangeTheInput()
        {
            var input = BridgeJson.Parse("{\"token\":\"t\"}");
            int n;
            Redactor.Scrub(input, out n);
            Assert.Equal("{\"token\":\"t\"}", input.ToString());
        }
    }
}
