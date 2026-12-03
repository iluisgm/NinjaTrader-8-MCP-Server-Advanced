using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace AgentBridge.Core.Json
{
    /// <summary>Streaming JSON writer. Culture-invariant; refuses NaN/Infinity.</summary>
    public sealed class JsonWriter
    {
        private readonly StringBuilder _sb = new StringBuilder();
        private readonly Stack<Frame> _stack = new Stack<Frame>();
        private readonly bool _indent;
        private bool _rootWritten;

        private sealed class Frame { public bool IsObject; public int Count; public bool NameWritten; }

        public JsonWriter() : this(false) { }
        public JsonWriter(bool indent) { _indent = indent; }

        public JsonWriter BeginObject() { BeforeValue(); _sb.Append('{'); _stack.Push(new Frame { IsObject = true }); return this; }
        public JsonWriter EndObject() { return End(true, '}'); }
        public JsonWriter BeginArray() { BeforeValue(); _sb.Append('['); _stack.Push(new Frame { IsObject = false }); return this; }
        public JsonWriter EndArray() { return End(false, ']'); }

        public JsonWriter Name(string name)
        {
            if (_stack.Count == 0 || !_stack.Peek().IsObject) throw new InvalidOperationException("Name() outside an object");
            var f = _stack.Peek();
            if (f.NameWritten) throw new InvalidOperationException("Name() twice without a value");
            if (f.Count > 0) _sb.Append(',');
            NewLine(_stack.Count);
            WriteString(name);
            _sb.Append(_indent ? ": " : ":");
            f.NameWritten = true;
            return this;
        }

        public JsonWriter Value(string s) { if (s == null) return Null(); BeforeValue(); WriteString(s); return this; }
        public JsonWriter Value(bool b) { BeforeValue(); _sb.Append(b ? "true" : "false"); return this; }
        public JsonWriter Value(long l) { BeforeValue(); _sb.Append(l.ToString(CultureInfo.InvariantCulture)); return this; }
        public JsonWriter Value(int i) { return Value((long)i); }
        public JsonWriter Value(double d)
        {
            if (double.IsNaN(d) || double.IsInfinity(d)) throw new ArgumentException("JSON cannot hold NaN or Infinity");
            BeforeValue();
            _sb.Append(d.ToString("R", CultureInfo.InvariantCulture));
            return this;
        }
        public JsonWriter Value(double? d) { return d.HasValue ? Value(d.Value) : Null(); }
        public JsonWriter Value(int? i) { return i.HasValue ? Value((long)i.Value) : Null(); }
        public JsonWriter Null() { BeforeValue(); _sb.Append("null"); return this; }

        /// <summary>Writes a whole value tree.</summary>
        public JsonWriter Value(JsonValue v)
        {
            if (v == null) return Null();
            switch (v.Kind)
            {
                case JsonKind.Null: return Null();
                case JsonKind.Bool: return Value(v.BoolValue);
                case JsonKind.String: return Value(v.StringValue);
                case JsonKind.Number: BeforeValue(); _sb.Append(v.NumberText); return this;
                case JsonKind.Array:
                    BeginArray();
                    foreach (var item in v.Items) Value(item);
                    return EndArray();
                default:
                    BeginObject();
                    foreach (var p in v.Properties) { Name(p.Key); Value(p.Value); }
                    return EndObject();
            }
        }

        public override string ToString()
        {
            if (_stack.Count != 0) throw new InvalidOperationException("Unclosed object or array");
            return _sb.ToString();
        }

        public static string Serialize(JsonValue v, bool indent)
        {
            return new JsonWriter(indent).Value(v).ToString();
        }

        private void BeforeValue()
        {
            if (_stack.Count == 0)
            {
                if (_rootWritten) throw new InvalidOperationException("Only one root value");
                _rootWritten = true;
                return;
            }
            var f = _stack.Peek();
            if (f.IsObject)
            {
                if (!f.NameWritten) throw new InvalidOperationException("Value in an object needs Name() first");
                f.NameWritten = false;
            }
            else
            {
                if (f.Count > 0) _sb.Append(',');
                NewLine(_stack.Count);
            }
            f.Count++;
        }

        private JsonWriter End(bool isObject, char close)
        {
            if (_stack.Count == 0 || _stack.Peek().IsObject != isObject) throw new InvalidOperationException("Mismatched End");
            var f = _stack.Pop();
            if (f.NameWritten) throw new InvalidOperationException("Name() without a value");
            if (f.Count > 0) NewLine(_stack.Count);
            _sb.Append(close);
            return this;
        }

        private void NewLine(int depth)
        {
            if (!_indent) return;
            _sb.Append('\n');
            _sb.Append(' ', depth * 2);
        }

        private void WriteString(string s)
        {
            _sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': _sb.Append("\\\""); break;
                    case '\\': _sb.Append("\\\\"); break;
                    case '\b': _sb.Append("\\b"); break;
                    case '\f': _sb.Append("\\f"); break;
                    case '\n': _sb.Append("\\n"); break;
                    case '\r': _sb.Append("\\r"); break;
                    case '\t': _sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) _sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else _sb.Append(c);
                        break;
                }
            }
            _sb.Append('"');
        }
    }
}
