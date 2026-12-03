using System.Threading;
using AgentBridge.Core.Telegram;
using Xunit;

namespace AgentBridge.Core.Tests.Telegram
{
    public class OperationStopTests
    {
        [Fact]
        public void OperationCancellationIsSynchronousSoLateResultsCannotRepopulateTheWindow()
        {
            using (var source = new CancellationTokenSource())
            {
                bool observed = false;
                source.Token.Register(() => observed = true);
                OperationStop.Request(source);
                Assert.True(source.IsCancellationRequested); Assert.True(observed);
            }
        }
        [Fact]
        public void ClosingAnAlreadyDisposedOrAbsentOperationIsSafe()
        {
            OperationStop.Request(null);
            var source = new CancellationTokenSource(); source.Dispose(); OperationStop.Request(source);
        }
    }
}
