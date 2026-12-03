using System;
using System.Globalization;
using System.Text;

namespace AgentBridge.Core.Json
{
    /// <summary>Strict RFC 8259 parser: no trailing commas, no duplicate keys, depth ≤ 64, input ≤ 1 MB.</summary>
    public static class BridgeJson
    {
        public const int MaxDepth = 64;
        public const int MaxLength = 1024 * 1024;

        public static JsonValue Parse(string text)
        {
            if (text == null) throw new ArgumentNullException("text");
            if (text.Length > MaxLength) throw new JsonParseException(0, "JSON input larger than 1 MB");
            var p = new Parser(text);
            p.SkipWs();
            var v = p.ParseValue(0);
            p.SkipWs();
            if (p.Pos != text.Length) throw new JsonParseException(p.Pos, "Unexpected text after the JSON value");
            return v;
        }

        private sealed class Parser
        {
            private readonly string _s;
            public int Pos;

            public Parser(string s) { _s = s; }

            public void SkipWs()
            {
                while (Pos < _s.Length)
                {
                    char c = _s[Pos];
                    if (c == ' ' || c == '\t' || c == '\n' || c == '\r') Pos++;
                    else break;
                }
            }

            private JsonParseException Err(string m) { return new JsonParseException(Pos, m); }

            public JsonValue ParseValue(int depth)
            {
                if (depth > MaxDepth) throw Err("JSON nested deeper than " + MaxDepth);
                if (Pos >= _s.Length) throw Err("Unexpected end of JSON");
                char c = _s[Pos];
                switch (c)
                {
                    case '{': return ParseObject(depth + 1);
                    case '[': return ParseArray(depth + 1);
                    case '"': return JsonValue.String(ParseString());
                    case 't': Expect("true"); return JsonValue.Bool(true);
                    case 'f': Expect("false"); return JsonValue.Bool(false);
                    case 'n': Expect("null"); return JsonValue.Null();
                    default:
                        if (c == '-' || (c >= '0' && c <= '9')) return ParseNumber();
                        throw Err("Unexpected character '" + c + "'");
                }
            }

            private void Expect(string word)
            {
                if (string.CompareOrdinal(_s, Pos, word, 0, word.Length) != 0) throw Err("Invalid literal");
                Pos += word.Length;
            }

            private JsonValue ParseObject(int depth)
            {
                if (depth > MaxDepth) throw Err("JSON nested deeper than " + MaxDepth);
                Pos++; // {
                var obj = JsonValue.NewObject();
                SkipWs();
                if (Pos < _s.Length && _s[Pos] == '}') { Pos++; return obj; }
                while (true)
                {
                    SkipWs();
                    if (Pos >= _s.Length || _s[Pos] != '"') throw Err("Expected a string key");
                    int keyPos = Pos;
                    string key = ParseString();
                    SkipWs();
                    if (Pos >= _s.Length || _s[Pos] != ':') throw Err("Expected ':'");
                    Pos++;
                    SkipWs();
                    var v = ParseValue(depth);
                    if (obj.Has(key)) throw new JsonParseException(keyPos, "Duplicate key '" + key + "'");
                    obj.Add(key, v);
                    SkipWs();
                    if (Pos >= _s.Length) throw Err("Unexpected end of JSON in object");
                    if (_s[Pos] == ',') { Pos++; SkipWs(); if (Pos < _s.Length && _s[Pos] == '}') throw Err("Trailing comma"); continue; }
                    if (_s[Pos] == '}') { Pos++; return obj; }
                    throw Err("Expected ',' or '}'");
                }
            }

            private JsonValue ParseArray(int depth)
            {
                if (depth > MaxDepth) throw Err("JSON nested deeper than " + MaxDepth);
                Pos++; // [
                var arr = JsonValue.NewArray();
                SkipWs();
                if (Pos < _s.Length && _s[Pos] == ']') { Pos++; return arr; }
                while (true)
                {
                    SkipWs();
                    arr.Add(ParseValue(depth));
                    SkipWs();
                    if (Pos >= _s.Length) throw Err("Unexpected end of JSON in array");
                    if (_s[Pos] == ',') { Pos++; SkipWs(); if (Pos < _s.Length && _s[Pos] == ']') throw Err("Trailing comma"); continue; }
                    if (_s[Pos] == ']') { Pos++; return arr; }
                    throw Err("Expected ',' or ']'");
                }
            }

            private string ParseString()
            {
                Pos++; // opening quote
                var sb = new StringBuilder();
                while (true)
                {
                    if (Pos >= _s.Length) throw Err("Unterminated string");
                    char c = _s[Pos++];
                    if (c == '"') return sb.ToString();
                    if (c < 0x20) throw Err("Control character in string");
                    if (c != '\\') { sb.Append(c); continue; }
                    if (Pos >= _s.Length) throw Err("Unterminated escape");
                    char e = _s[Pos++];
                    switch (e)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            if (Pos + 4 > _s.Length) throw Err("Bad \\u escape");
                            int code;
                            if (!int.TryParse(_s.Substring(Pos, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out code))
                                throw Err("Bad \\u escape");
                            sb.Append((char)code);
                            Pos += 4;
                            break;
                        default: throw Err("Invalid escape '\\" + e + "'");
                    }
                }
            }

            private JsonValue ParseNumber()
            {
                int start = Pos;
                if (_s[Pos] == '-') Pos++;
                if (Pos >= _s.Length) throw Err("Bad number");
                if (_s[Pos] == '0') Pos++;
                else if (_s[Pos] >= '1' && _s[Pos] <= '9') { while (Pos < _s.Length && char.IsDigit(_s[Pos]) && _s[Pos] < 128) Pos++; }
                else throw Err("Bad number");
                if (Pos < _s.Length && _s[Pos] == '.')
                {
                    Pos++;
                    int d = Pos;
                    while (Pos < _s.Length && _s[Pos] >= '0' && _s[Pos] <= '9') Pos++;
                    if (Pos == d) throw Err("Bad number: digits expected after '.'");
                }
                if (Pos < _s.Length && (_s[Pos] == 'e' || _s[Pos] == 'E'))
                {
                    Pos++;
                    if (Pos < _s.Length && (_s[Pos] == '+' || _s[Pos] == '-')) Pos++;
                    int d = Pos;
                    while (Pos < _s.Length && _s[Pos] >= '0' && _s[Pos] <= '9') Pos++;
                    if (Pos == d) throw Err("Bad number: digits expected in exponent");
                }
                string text = _s.Substring(start, Pos - start);
                double value = double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
                if (double.IsInfinity(value)) throw new JsonParseException(start, "Number out of range");
                return JsonValue.NumberFromText(text, value);
            }
        }
    }
}
