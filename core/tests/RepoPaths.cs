using System;
using System.IO;

namespace AgentBridge.Core.Tests
{
    /// <summary>Finds files in the repository from the test binaries (walks up to the folder that has design/ and shared/).</summary>
    public static class RepoPaths
    {
        public static string Root
        {
            get
            {
                var dir = new DirectoryInfo(AppContext.BaseDirectory);
                while (dir != null)
                {
                    if (Directory.Exists(Path.Combine(dir.FullName, "shared", "vectors")) && Directory.Exists(Path.Combine(dir.FullName, "design")))
                        return dir.FullName;
                    dir = dir.Parent;
                }
                throw new InvalidOperationException("Repository root (with shared/vectors and design/) not found above " + AppContext.BaseDirectory);
            }
        }

        public static string Vectors(string topic) { return Path.Combine(Root, "shared", "vectors", topic); }
    }
}
