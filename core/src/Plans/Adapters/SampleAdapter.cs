using System;
using System.Collections.Generic;

namespace AgentBridge.Core.Plans
{
    /// <summary>
    /// The generic <c>sample</c> adapter (PLANS.md §6), for Sim testing only. It is <b>not</b> the owner's definition of trend,
    /// confirmed break or the stop candle (those live in his own adapter, D-002). Everything is computed from the host bars:
    /// an SMA of closes over <c>period</c> bars ending at the bar in question.
    /// </summary>
    public sealed class SampleAdapter : IPlanAdapter
    {
        public string Name { get { return "sample"; } }
        public string Version { get { return "0.1.0"; } }

        private static AdapterParam Period() { return new AdapterParam { Name = "period", Type = "int", Required = false, Default = 20, Min = 1, Max = 500 }; }

        public IList<AdapterItem> Items
        {
            get
            {
                return new List<AdapterItem>
                {
                    new AdapterItem { Id = "close_vs_sma", Kind = AdapterItemKind.Condition,
                        Description = "True when the trigger bar closes on the given side (above or below) of the SMA of closes.",
                        Params = { Period(), new AdapterParam { Name = "side", Type = "enum", Required = true, Options = new[] { "above", "below" } } } },
                    new AdapterItem { Id = "cross_extreme_bar", Kind = AdapterItemKind.BarSelector,
                        Description = "Since the close last crossed the SMA against the plan's side (down for long, up for short): the bar with the lowest low (long) or highest high (short).",
                        Params = { Period() } },
                    new AdapterItem { Id = "sma", Kind = AdapterItemKind.Price,
                        Description = "The SMA of closes on the trigger bar.",
                        Params = { Period() } },
                };
            }
        }

        public AdapterResult<bool> EvaluateCondition(string itemId, IDictionary<string, object> args, IPlanContext ctx)
        {
            if (itemId != "close_vs_sma") return AdapterResult<bool>.Fail("no condition '" + itemId + "'");
            int n = (int)args["period"];
            double? sma = Sma(ctx.Bars, n, 0);
            if (!sma.HasValue) return AdapterResult<bool>.Fail("needs " + n + " bars, has " + ctx.Bars.Count);
            double c = ctx.Bars.Close(0);
            return AdapterResult<bool>.Success((string)args["side"] == "above" ? c > sma.Value : c < sma.Value);
        }

        public AdapterResult<int?> SelectBar(string itemId, IDictionary<string, object> args, IPlanContext ctx)
        {
            if (itemId != "cross_extreme_bar") return AdapterResult<int?>.Fail("no bar selector '" + itemId + "'");
            int n = (int)args["period"];
            bool isLong = ctx.Side == "long";
            // The newest bar j whose close crossed the SMA against the side: long → from above (or on) to below.
            int? cross = null;
            for (int j = 0; j + 1 < ctx.Bars.Count; j++)
            {
                double? now = Sma(ctx.Bars, n, j), before = Sma(ctx.Bars, n, j + 1);
                if (!now.HasValue || !before.HasValue) break;
                double c = ctx.Bars.Close(j), cPrev = ctx.Bars.Close(j + 1);
                bool crossed = isLong ? c < now.Value && cPrev >= before.Value : c > now.Value && cPrev <= before.Value;
                if (crossed) { cross = j; break; }
            }
            if (!cross.HasValue) return AdapterResult<int?>.Success(null);
            int best = 0;
            for (int k = 1; k <= cross.Value; k++)
                if (isLong ? ctx.Bars.Low(k) < ctx.Bars.Low(best) : ctx.Bars.High(k) > ctx.Bars.High(best)) best = k;
            return AdapterResult<int?>.Success(best);
        }

        public AdapterResult<double?> ComputePrice(string itemId, IDictionary<string, object> args, IPlanContext ctx)
        {
            if (itemId != "sma") return AdapterResult<double?>.Fail("no price '" + itemId + "'");
            int n = (int)args["period"];
            double? sma = Sma(ctx.Bars, n, 0);
            return sma.HasValue ? AdapterResult<double?>.Success(sma) : AdapterResult<double?>.Fail("needs " + n + " bars, has " + ctx.Bars.Count);
        }

        public AdapterResult<int?> ComputeQty(string itemId, IDictionary<string, object> args, IPlanContext ctx, double entryRef, double stopPrice, double riskUsd)
        {
            return AdapterResult<int?>.Fail("the sample adapter has no sizer");
        }

        /// <summary>SMA of closes over <paramref name="n"/> bars ending <paramref name="barsAgo"/> bars back; null if there are too few.</summary>
        public static double? Sma(IBarView bars, int n, int barsAgo)
        {
            if (barsAgo + n > bars.Count) return null;
            double sum = 0;
            for (int i = barsAgo; i < barsAgo + n; i++) sum += bars.Close(i);
            return sum / n;
        }
    }
}
