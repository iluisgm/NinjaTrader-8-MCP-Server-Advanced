using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using AgentBridge.Core.Json;
using AgentBridge.Core.Wire;

namespace AgentBridge.Core.Plans
{
    /// <summary>
    /// The installed adapters (PLANS.md §6). Discovery: public, non-abstract classes implementing <see cref="IPlanAdapter"/> with
    /// a public parameterless constructor. Two adapters with the same name are <b>both</b> disabled; a bad name or item id is
    /// skipped. Each problem becomes a warning for the window.
    /// </summary>
    public sealed class AdapterRegistry
    {
        private static readonly Regex NameRx = new Regex("^[a-z0-9_]+$", RegexOptions.CultureInvariant);

        private readonly Dictionary<string, IPlanAdapter> _adapters = new Dictionary<string, IPlanAdapter>(StringComparer.Ordinal);
        public IList<string> Warnings { get; private set; }

        public AdapterRegistry(IEnumerable<IPlanAdapter> adapters)
        {
            Warnings = new List<string>();
            var list = (adapters ?? Enumerable.Empty<IPlanAdapter>()).ToList();
            foreach (var group in list.GroupBy(a => SafeName(a)))
            {
                if (group.Key == null || !NameRx.IsMatch(group.Key))
                {
                    Warnings.Add("Adapter name '" + group.Key + "' is not lowercase [a-z0-9_]+: disabled.");
                    continue;
                }
                if (group.Count() > 1)
                {
                    Warnings.Add("Two adapters are named '" + group.Key + "' (" + string.Join(", ", group.Select(a => a.GetType().FullName)) + "): both disabled.");
                    continue;
                }
                _adapters[group.Key] = group.Single();
            }
        }

        /// <summary>Finds adapters in <paramref name="assemblies"/> by reflection.</summary>
        public static AdapterRegistry Discover(IEnumerable<Assembly> assemblies)
        {
            var found = new List<IPlanAdapter>();
            var warnings = new List<string>();
            foreach (var asm in assemblies)
            {
                Type[] types;
                try { types = asm.GetTypes(); }
                catch (ReflectionTypeLoadException ex) { types = ex.Types.Where(t => t != null).ToArray(); }
                foreach (var t in types)
                {
                    if (!typeof(IPlanAdapter).IsAssignableFrom(t) || !t.IsClass || t.IsAbstract || !t.IsPublic || t.GetConstructor(Type.EmptyTypes) == null) continue;
                    try { found.Add((IPlanAdapter)Activator.CreateInstance(t)); }
                    catch (Exception ex) { warnings.Add("Adapter " + t.FullName + " could not be created: " + (ex.InnerException ?? ex).Message); }
                }
            }
            var r = new AdapterRegistry(found);
            foreach (var w in warnings) r.Warnings.Add(w);
            return r;
        }

        public IList<IPlanAdapter> Adapters { get { return _adapters.Values.OrderBy(a => a.Name, StringComparer.Ordinal).ToList(); } }

        /// <summary>"&lt;adapter&gt;.&lt;item&gt;" of the given kind. Null + <paramref name="error"/> when it is not installed or has another kind.</summary>
        public IPlanAdapter Resolve(string reference, AdapterItemKind kind, out AdapterItem item, out string error)
        {
            item = null;
            error = null;
            var dot = reference == null ? -1 : reference.IndexOf('.');
            IPlanAdapter a;
            if (dot <= 0 || !_adapters.TryGetValue(reference.Substring(0, dot), out a))
            {
                error = "Adapter '" + (dot > 0 ? reference.Substring(0, dot) : reference) + "' is not installed (or disabled).";
                return null;
            }
            var id = reference.Substring(dot + 1);
            item = SafeItems(a).FirstOrDefault(i => i.Id == id);
            if (item == null) { error = "Adapter '" + a.Name + "' has no item '" + id + "'."; return null; }
            if (item.Kind != kind) { error = "'" + reference + "' is a " + KindText(item.Kind) + ", not a " + KindText(kind) + "."; item = null; return null; }
            return a;
        }

        /// <summary>
        /// Turns plan params (an object of scalars) into the adapter's arguments, with defaults. Null + <paramref name="error"/>
        /// for an unknown param, a missing required one, a wrong type, a value out of range or not among the options (S5).
        /// </summary>
        public static IDictionary<string, object> BuildArgs(AdapterItem item, JsonValue parameters, out string error)
        {
            error = null;
            var args = new Dictionary<string, object>(StringComparer.Ordinal);
            var given = parameters != null && parameters.Kind == JsonKind.Object ? parameters : JsonValue.NewObject();
            foreach (var kv in given.Properties)
                if (!item.Params.Any(p => p.Name == kv.Key)) { error = "Unknown param '" + kv.Key + "' for " + item.Id + "."; return null; }
            foreach (var p in item.Params)
            {
                JsonValue v;
                if (!given.TryGet(p.Name, out v) || v.Kind == JsonKind.Null)
                {
                    if (p.Required && p.Default == null) { error = "Param '" + p.Name + "' is required."; return null; }
                    if (p.Default != null) args[p.Name] = p.Default;
                    continue;
                }
                object value = null;
                switch (p.Type)
                {
                    case "int":
                        if (v.Kind == JsonKind.Number && v.NumberValue == Math.Floor(v.NumberValue) && Math.Abs(v.NumberValue) <= int.MaxValue) value = (int)v.NumberValue;
                        break;
                    case "double":
                        if (v.Kind == JsonKind.Number) value = v.NumberValue;
                        break;
                    case "bool":
                        if (v.Kind == JsonKind.Bool) value = v.BoolValue;
                        break;
                    case "string":
                        if (v.Kind == JsonKind.String) value = v.StringValue;
                        break;
                    case "enum":
                        if (v.Kind == JsonKind.String && p.Options != null && p.Options.Contains(v.StringValue)) value = v.StringValue;
                        break;
                }
                if (value == null)
                {
                    error = "Param '" + p.Name + "' must be " + (p.Type == "enum" && p.Options != null ? "one of " + string.Join(", ", p.Options) : "a " + p.Type) + ".";
                    return null;
                }
                if (value is int || value is double)
                {
                    var d = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                    if ((p.Min.HasValue && d < p.Min.Value) || (p.Max.HasValue && d > p.Max.Value)) { error = "Param '" + p.Name + "' is out of range."; return null; }
                }
                args[p.Name] = value;
            }
            return args;
        }

        /// <summary>GET /v1/adapters (API.md §5.8, PLANS.md §6).</summary>
        public JsonValue ToJson()
        {
            return J.Obj().Add("adapters", J.Arr(Adapters.Select(a => J.Obj()
                .Add("name", J.S(a.Name)).Add("version", J.S(a.Version))
                .Add("items", J.Arr(SafeItems(a).Select(i => J.Obj()
                    .Add("id", J.S(a.Name + "." + i.Id)).Add("kind", J.S(KindText(i.Kind))).Add("description", J.S(i.Description))
                    .Add("params", J.Arr(i.Params.Select(ParamJson)))))))));
        }

        public static string KindText(AdapterItemKind k)
        {
            switch (k)
            {
                case AdapterItemKind.Condition: return "condition";
                case AdapterItemKind.BarSelector: return "bar_selector";
                case AdapterItemKind.Price: return "price";
                default: return "sizer";
            }
        }

        private static JsonValue ParamJson(AdapterParam p)
        {
            JsonValue def;
            if (p.Default == null) def = JsonValue.Null();
            else if (p.Default is bool) def = J.B((bool)p.Default);
            else if (p.Default is string) def = J.S((string)p.Default);
            else def = J.N(Convert.ToDouble(p.Default, CultureInfo.InvariantCulture));
            return J.Obj().Add("name", J.S(p.Name)).Add("type", J.S(p.Type)).Add("required", J.B(p.Required)).Add("default", def)
                .Add("min", J.N(p.Min)).Add("max", J.N(p.Max)).Add("options", p.Options != null ? J.Strs(p.Options) : JsonValue.Null());
        }

        private static string SafeName(IPlanAdapter a)
        {
            try { return a.Name; }
            catch (Exception) { return null; }
        }

        private static IEnumerable<AdapterItem> SafeItems(IPlanAdapter a)
        {
            IList<AdapterItem> items;
            try { items = a.Items ?? new List<AdapterItem>(); }
            catch (Exception) { items = new List<AdapterItem>(); }
            return items.Where(i => i != null && i.Id != null && NameRx.IsMatch(i.Id));
        }
    }
}
