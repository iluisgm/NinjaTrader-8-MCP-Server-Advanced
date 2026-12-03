using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using AgentBridge.Core.Wire;

namespace AgentBridge.Core.Settings
{
    /// <summary>One allow-listed setting (API.md §5.7).</summary>
    public sealed class SettingEntry
    {
        public string Kind;      // option | hotkey
        public string Key;
        public string Label;
        public string File;      // Config.xml | UI.xml
        public string XPath;
        public string Type;      // bool | int | double | enum | string | hotkey
        public IList<string> Options;

        public JsonValue Describe(string value)
        {
            var o = J.Obj().Add("kind", J.S(Kind)).Add("key", J.S(Key)).Add("label", J.S(Label)).Add("type", J.S(Type)).Add("value", J.S(value));
            if (Options != null) o.Add("options", J.Strs(Options));
            return o;
        }

        /// <summary>The value normalised for this entry's type, or an INVALID_ARGUMENT naming "value".</summary>
        public string Check(string value)
        {
            if (value == null) throw BridgeException.InvalidField("value", "value is required.");
            switch (Type)
            {
                case "bool":
                    if (value == "true" || value == "false") return value;
                    throw BridgeException.InvalidField("value", Key + " takes true or false.");
                case "int":
                    int i;
                    if (int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out i)) return i.ToString(CultureInfo.InvariantCulture);
                    throw BridgeException.InvalidField("value", Key + " takes a whole number.");
                case "double":
                    double d;
                    if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out d) && !double.IsNaN(d) && !double.IsInfinity(d)) return d.ToString("R", CultureInfo.InvariantCulture);
                    throw BridgeException.InvalidField("value", Key + " takes a number.");
                case "enum":
                    if (Options != null && Options.Contains(value)) return value;
                    throw BridgeException.InvalidField("value", Key + " takes one of: " + string.Join(", ", Options ?? new List<string>()) + ".");
                case "hotkey":
                    if (SettingsAllowList.IsHotkey(value)) return value;
                    throw BridgeException.InvalidField("value", Key + " takes a key like Ctrl+H, Alt+Shift+F5 or None.");
                default:
                    if (value.Length <= 200 && value.IndexOfAny(new[] { '\r', '\n', '<', '>' }) < 0) return value;
                    throw BridgeException.InvalidField("value", Key + " takes one line of text, at most 200 characters, without < or >.");
            }
        }
    }

    /// <summary>
    /// API.md §5.7 (T-056): the owner's settings allow-list (<c>settings-allowlist.json</c>, T-055). Only the elements named
    /// by an entry's xpath are ever read. **Connection and account sections can never be listed:** an xpath containing
    /// Connection, Account, Password, User or Provider (any case) makes the whole file invalid (RULE 3: fail closed).
    /// </summary>
    public sealed class SettingsAllowList
    {
        public const string FileName = "settings-allowlist.json";
        private static readonly Regex Denied = new Regex("connection|account|password|user|provider", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex KeyRx = new Regex(@"^[a-z][a-zA-Z0-9]*(\.[a-zA-Z0-9]+)+$", RegexOptions.CultureInvariant);
        private static readonly Regex XPathRx = new Regex(@"^(/[A-Za-z_][A-Za-z0-9_.\-]*)+$", RegexOptions.CultureInvariant);
        private static readonly Regex HotkeyRx = new Regex(@"^(None|((Ctrl|Alt|Shift|Win)\+)*([A-Z]|[0-9]|F([1-9]|1[0-9]|2[0-4])|Space|Enter|Tab|Escape|Delete|Insert|Home|End|PageUp|PageDown|Up|Down|Left|Right|OemPlus|OemMinus|OemComma|OemPeriod))$", RegexOptions.CultureInvariant);
        public static readonly string[] Types = { "bool", "int", "double", "enum", "string", "hotkey" };

        public IList<SettingEntry> Entries { get; private set; }

        private SettingsAllowList(IList<SettingEntry> entries) { Entries = entries; }

        public SettingEntry Find(string key) { return Entries.FirstOrDefault(e => e.Key == key); }

        public static bool IsHotkey(string s) { return s != null && HotkeyRx.IsMatch(s); }

        /// <summary>Parses the file. Any bad entry → ArgumentException naming it (the bridge then serves no settings: fail closed).</summary>
        public static SettingsAllowList Parse(string text)
        {
            var o = BridgeJson.Parse(text);
            if (o.Kind != JsonKind.Object) throw new ArgumentException("settings-allowlist.json must be a JSON object");
            o.EnsureOnly("version", "entries");
            if (o.GetInt("version") != 1) throw new ArgumentException("unknown settings-allowlist.json version");
            var list = new List<SettingEntry>();
            foreach (var e in o.Get("entries").Items)
            {
                e.EnsureOnly("kind", "key", "label", "file", "xpath", "type", "options");
                var s = new SettingEntry
                {
                    Kind = e.GetString("kind"), Key = e.GetString("key"), Label = e.GetString("label"),
                    File = e.GetString("file"), XPath = e.GetString("xpath"), Type = e.GetString("type"),
                };
                if (s.Kind != "option" && s.Kind != "hotkey") throw new ArgumentException("entry " + s.Key + ": kind must be option or hotkey");
                if (!KeyRx.IsMatch(s.Key ?? "")) throw new ArgumentException("entry key '" + s.Key + "' must look like option.showToolTips");
                if (s.File != "Config.xml" && s.File != "UI.xml") throw new ArgumentException("entry " + s.Key + ": file must be Config.xml or UI.xml");
                if (!XPathRx.IsMatch(s.XPath ?? "")) throw new ArgumentException("entry " + s.Key + ": xpath must be a plain element path like /NinjaTrader/General/ShowToolTips");
                if (Denied.IsMatch(s.XPath) || Denied.IsMatch(s.Key)) throw new ArgumentException("entry " + s.Key + ": connection and account settings can never be on the allow-list");
                if (Array.IndexOf(Types, s.Type) < 0) throw new ArgumentException("entry " + s.Key + ": type must be one of " + string.Join(", ", Types));
                if (s.Kind == "hotkey" && s.Type != "hotkey") throw new ArgumentException("entry " + s.Key + ": a hotkey entry has type hotkey");
                if (e.Has("options") && e.Get("options").Kind != JsonKind.Null) s.Options = e.Get("options").Items.Select(x => x.StringValue).ToList();
                if (s.Type == "enum" && (s.Options == null || s.Options.Count == 0)) throw new ArgumentException("entry " + s.Key + ": an enum needs options");
                if (list.Any(x => x.Key == s.Key)) throw new ArgumentException("duplicate key " + s.Key);
                list.Add(s);
            }
            return new SettingsAllowList(list);
        }
    }
}
