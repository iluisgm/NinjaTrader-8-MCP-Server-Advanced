using System;
using System.Collections.Generic;

namespace AgentBridge.Core.Plans
{
    // The adapter contract of PLANS.md §6 (D-002). Setup-specific logic ("trend", "confirmed break", the stop candle) lives
    // in the owner's own adapter, outside this repo; this repo ships only these interfaces and the generic SampleAdapter.

    public enum AdapterItemKind { Condition, BarSelector, Price, Sizer }

    /// <summary>One parameter of an adapter item. Type: "int" | "double" | "bool" | "string" | "enum".</summary>
    public sealed class AdapterParam
    {
        public string Name;
        public string Type;
        public bool Required;
        public object Default;
        public double? Min, Max;
        public string[] Options;
    }

    public sealed class AdapterItem
    {
        /// <summary>Lowercase [a-z0-9_]+; referenced as "&lt;adapter&gt;.&lt;id&gt;".</summary>
        public string Id;
        public AdapterItemKind Kind;
        public string Description;
        public IList<AdapterParam> Params = new List<AdapterParam>();
    }

    /// <summary>Ok = false is an ERROR (the plan cancels ADAPTER_ERROR), never "false".</summary>
    public struct AdapterResult<T>
    {
        public bool Ok;
        public T Value;
        public string Error;

        public static AdapterResult<T> Success(T value) { return new AdapterResult<T> { Ok = true, Value = value }; }
        public static AdapterResult<T> Fail(string error) { return new AdapterResult<T> { Ok = false, Error = error }; }
    }

    /// <summary>The host chart's series, closed bars only. barsAgo 0 = the trigger bar.</summary>
    public interface IBarView
    {
        int Count { get; }
        double Open(int barsAgo);
        double High(int barsAgo);
        double Low(int barsAgo);
        double Close(int barsAgo);
        double Volume(int barsAgo);
        DateTimeOffset Time(int barsAgo);
    }

    /// <summary>Indicators on the host chart, read by name and plot name: the number on the screen.</summary>
    public interface IIndicatorView
    {
        AdapterResult<double?> Value(string indicatorName, string plotName, int barsAgo);
    }

    public interface IPlanContext
    {
        string Instrument { get; }
        double TickSize { get; }
        double PointValue { get; }
        /// <summary>"long" | "short"</summary>
        string Side { get; }
        IBarView Bars { get; }
        IIndicatorView Indicators { get; }
        DateTimeOffset Now { get; }
        /// <summary>Per plan and adapter; kept while the plan is armed, cleared when it ends.</summary>
        IDictionary<string, object> State { get; }
    }

    public interface IPlanAdapter
    {
        /// <summary>Lowercase [a-z0-9_]+, unique among installed adapters.</summary>
        string Name { get; }
        string Version { get; }
        IList<AdapterItem> Items { get; }
        AdapterResult<bool> EvaluateCondition(string itemId, IDictionary<string, object> args, IPlanContext ctx);
        /// <summary>barsAgo of the selected bar, or null for none (→ STOP_UNRESOLVED).</summary>
        AdapterResult<int?> SelectBar(string itemId, IDictionary<string, object> args, IPlanContext ctx);
        /// <summary>A price, or null for none (→ LEVEL_MISSING).</summary>
        AdapterResult<double?> ComputePrice(string itemId, IDictionary<string, object> args, IPlanContext ctx);
        AdapterResult<int?> ComputeQty(string itemId, IDictionary<string, object> args, IPlanContext ctx, double entryRef, double stopPrice, double riskUsd);
    }
}
