using System;
using System.Threading;

namespace AgentBridge.Core.Telegram
{
    /// <summary>Typed cancellation of window work only; this core has no NinjaTrader/order references.</summary>
    public static class OperationStop
    {
        public static void Request(CancellationTokenSource source)
        {
            if (source == null) return;
            try { source.Cancel(); } catch (ObjectDisposedException) { }
        }
    }
}
