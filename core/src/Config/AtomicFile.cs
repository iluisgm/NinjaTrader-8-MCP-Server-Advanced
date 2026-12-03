using System.IO;
using System.Text;

namespace AgentBridge.Core.Config
{
    /// <summary>Write to "&lt;path&gt;.tmp", then replace the target in one step, so readers never see half a file.</summary>
    public static class AtomicFile
    {
        public static void WriteAllText(string path, string text)
        {
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, text, new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(tmp, path, null);
            else File.Move(tmp, path);
        }
    }
}
