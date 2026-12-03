using Xunit;

namespace AgentBridge.Core.Tests
{
    public class BridgeInfoTests
    {
        [Fact]
        public void ApiVersionIsOnePointZero()
        {
            Assert.Equal("1.0", BridgeInfo.ApiVersion);
        }
    }
}
