using System;
using System.Collections.Generic;
using System.Globalization;

namespace AgentBridge.Core.Json
{
    public enum JsonKind { Null, Bool, Number, String, Array, Object }

    /// <summary>A parsed or built JSON value. Objects keep insertion order and reject duplicate keys.</summary>
    public sealed class JsonValue
    {
        private readonly List<JsonValue> _items;
        private readonly List<KeyValuePair<string, JsonValue>> _props;
        private readonly Dictionary<string, int> _index;

        public JsonKind Kind { get; private set; }
        public bool BoolValue { get; private set; }
        public double NumberValue { get; private set; }
        /// <summary>The number exactly as written in the source (or formatted with "R"), so it round-trips.</summary>
        public string NumberText { get; private set; }
        public string StringValue { get; private set; }

        private JsonValue(JsonKind kind)
        {
            Kind = kind;
            if (kind == JsonKind.Array) _items = new List<JsonValue>();
            if (kind == JsonKind.Object)
            {
                _props = new List<KeyValuePair<string, JsonValue>>();
                _index = new Dictionary<string, int>(StringComparer.Ordinal);
            }
        }

        public static JsonValue Null() { return new JsonValue(JsonKind.Null); }
        public static JsonValue Bool(bool b) { return new JsonValue(JsonKind.Bool) { BoolValue = b }; }
        public static JsonValue String(string s)
        {
            if (s == null) return Null();
            return new JsonValue(JsonKind.String) { StringValue = s };
        }
        public static JsonValue Number(double d)
        {
            if (double.IsNaN(d) || double.IsInfinity(d)) throw new ArgumentException("JSON cannot hold NaN or Infinity");
            return new JsonValue(JsonKind.Number) { NumberValue = d, NumberText = d.ToString("R", CultureInfo.InvariantCulture) };
        }
        public static JsonValue Number(long l)
        {
            return new JsonValue(JsonKind.Number) { NumberValue = l, NumberText = l.ToString(CultureInfo.InvariantCulture) };
        }
        internal static JsonValue NumberFromText(string text, double value)
        {
            return new JsonValue(JsonKind.Number) { NumberValue = value, NumberText = text };
        }
        public static JsonValue NewArray() { return new JsonValue(JsonKind.Array); }
        public static JsonValue NewObject() { return new JsonValue(JsonKind.Object); }

        // ---- arrays ----
        public IList<JsonValue> Items { get { RequireKind(JsonKind.Array); return _items; } }
        public JsonValue Add(JsonValue v) { RequireKind(JsonKind.Array); _items.Add(v ?? Null()); return this; }

        // ---- objects ----
        public IList<KeyValuePair<string, JsonValue>> Properties { get { RequireKind(JsonKind.Object); return _props; } }

        /// <summary>Adds a property. Throws <see cref="DuplicateKeyException"/> if the key exists.</summary>
        public JsonValue Add(string key, JsonValue v)
        {
            RequireKind(JsonKind.Object);
            if (key == null) throw new ArgumentNullException("key");
            if (_index.ContainsKey(key)) throw new DuplicateKeyException(key);
            _index[key] = _props.Count;
            _props.Add(new KeyValuePair<string, JsonValue>(key, v ?? Null()));
            return this;
        }

        /// <summary>Adds or replaces a property, keeping its position if it existed.</summary>
        public JsonValue Set(string key, JsonValue v)
        {
            RequireKind(JsonKind.Object);
            int i;
            if (_index.TryGetValue(key, out i)) { _props[i] = new KeyValuePair<string, JsonValue>(key, v ?? Null()); return this; }
            return Add(key, v);
        }

        public bool Has(string key) { RequireKind(JsonKind.Object); return _index.ContainsKey(key); }

        public bool TryGet(string key, out JsonValue v)
        {
            RequireKind(JsonKind.Object);
            int i;
            if (_index.TryGetValue(key, out i)) { v = _props[i].Value; return true; }
            v = null;
            return false;
        }

        public JsonValue Get(string key)
        {
            JsonValue v;
            if (!TryGet(key, out v)) throw new MissingJsonFieldException(key);
            return v;
        }

        public string GetString(string key)
        {
            var v = Get(key);
            if (v.Kind != JsonKind.String) throw new FieldTypeException(key, "string");
            return v.StringValue;
        }

        public double GetDouble(string key)
        {
            var v = Get(key);
            if (v.Kind != JsonKind.Number) throw new FieldTypeException(key, "number");
            return v.NumberValue;
        }

        public int GetInt(string key)
        {
            var v = Get(key);
            if (v.Kind != JsonKind.Number || v.NumberValue != Math.Floor(v.NumberValue)
                || v.NumberValue > int.MaxValue || v.NumberValue < int.MinValue)
                throw new FieldTypeException(key, "integer");
            return (int)v.NumberValue;
        }

        public bool GetBool(string key)
        {
            var v = Get(key);
            if (v.Kind != JsonKind.Bool) throw new FieldTypeException(key, "boolean");
            return v.BoolValue;
        }

        /// <summary>Throws <see cref="UnknownFieldException"/> for the first key not in <paramref name="allowedKeys"/>.</summary>
        public void EnsureOnly(params string[] allowedKeys)
        {
            RequireKind(JsonKind.Object);
            var allowed = new HashSet<string>(allowedKeys ?? new string[0], StringComparer.Ordinal);
            foreach (var p in _props)
                if (!allowed.Contains(p.Key)) throw new UnknownFieldException(p.Key);
        }

        public int Count
        {
            get
            {
                if (Kind == JsonKind.Array) return _items.Count;
                if (Kind == JsonKind.Object) return _props.Count;
                throw new InvalidOperationException("Count needs an array or object, not " + Kind);
            }
        }

        public override string ToString() { return JsonWriter.Serialize(this, false); }

        private void RequireKind(JsonKind k)
        {
            if (Kind != k) throw new InvalidOperationException("JSON value is " + Kind + ", not " + k);
        }
    }

    public class JsonParseException : Exception
    {
        public int Position { get; private set; }
        public JsonParseException(int position, string message) : base(message + " (at " + position + ")") { Position = position; }
    }

    /// <summary>Base for field-level request errors; maps to INVALID_ARGUMENT with details.field.</summary>
    public class JsonFieldException : Exception
    {
        public string Field { get; private set; }
        public JsonFieldException(string field, string message) : base(message) { Field = field; }
    }

    public sealed class UnknownFieldException : JsonFieldException
    {
        public UnknownFieldException(string field) : base(field, "Unknown field '" + field + "'.") { }
    }

    public sealed class MissingJsonFieldException : JsonFieldException
    {
        public MissingJsonFieldException(string field) : base(field, "Missing field '" + field + "'.") { }
    }

    public sealed class FieldTypeException : JsonFieldException
    {
        public FieldTypeException(string field, string expected) : base(field, "Field '" + field + "' must be a " + expected + ".") { }
    }

    public sealed class DuplicateKeyException : JsonFieldException
    {
        public DuplicateKeyException(string field) : base(field, "Duplicate key '" + field + "'.") { }
    }
}
