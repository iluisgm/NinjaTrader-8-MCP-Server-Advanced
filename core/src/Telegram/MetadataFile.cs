using System;
using System.IO;
using System.Text;

namespace AgentBridge.Core.Telegram
{
    /// <summary>Short metadata reads must not deny Node's atomic replacement/deletion on Windows.</summary>
    public static class MetadataFile
    {
        public static FileStream OpenRead(string path)
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }
        public static string Read(string path)
        {
            using (var file = OpenRead(path))
            using (var reader = new StreamReader(file, Encoding.UTF8, true))
            {
                var chars = new char[65537]; var length = reader.ReadBlock(chars, 0, chars.Length);
                if (length == chars.Length) throw new FormatException("Telegram metadata too large.");
                return new string(chars, 0, length);
            }
        }
    }
}
