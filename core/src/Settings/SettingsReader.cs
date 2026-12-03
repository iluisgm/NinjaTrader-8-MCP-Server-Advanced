using System;
using System.Collections.Generic;
using System.IO;
using System.Xml;

namespace AgentBridge.Core.Settings
{
    /// <summary>
    /// API.md §5.7 (T-056): reads **only** the allow-listed elements from Config.xml / UI.xml on disk (what NinjaTrader loaded
    /// at start or saved last). Never writes. An xpath matching no element or more than one gives null for that key.
    /// DTDs are never processed and external entities never resolved.
    /// </summary>
    public static class SettingsReader
    {
        /// <param name="fileFor">Full path of "Config.xml" / "UI.xml" (the AddOn passes NinjaTrader's user folder).</param>
        public static IDictionary<string, string> Read(SettingsAllowList list, Func<string, string> fileFor)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            var docs = new Dictionary<string, XmlDocument>(StringComparer.Ordinal);
            foreach (var e in list.Entries)
            {
                XmlDocument doc;
                if (!docs.TryGetValue(e.File, out doc))
                {
                    doc = Load(fileFor(e.File));
                    docs[e.File] = doc;
                }
                string v = null;
                if (doc != null)
                {
                    var nodes = doc.SelectNodes(e.XPath);
                    if (nodes != null && nodes.Count == 1) v = nodes[0].InnerText;
                }
                result[e.Key] = v;
            }
            return result;
        }

        private static XmlDocument Load(string path)
        {
            if (path == null || !File.Exists(path)) return null;
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true };
            var doc = new XmlDocument { XmlResolver = null };
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var r = XmlReader.Create(fs, settings))
                doc.Load(r);
            return doc;
        }
    }
}
