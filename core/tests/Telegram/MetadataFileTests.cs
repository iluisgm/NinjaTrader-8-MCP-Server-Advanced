using System;
using System.IO;
using AgentBridge.Core.Config;
using AgentBridge.Core.Telegram;
using Xunit;

namespace AgentBridge.Core.Tests.Telegram
{
    public class MetadataFileTests
    {
        [Fact]
        public void AnOpenMetadataReaderAllowsAtomicReplacementAndDeletionOnWindows()
        {
            var path = Path.Combine(Path.GetTempPath(), "nt8-metadata-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                AtomicFile.WriteAllText(path, "old");
                using (var reader = MetadataFile.OpenRead(path))
                {
                    AtomicFile.WriteAllText(path, "new"); Assert.Equal("new", MetadataFile.Read(path));
                    File.Delete(path); Assert.False(File.Exists(path)); Assert.Equal('o', reader.ReadByte());
                }
            }
            finally { if (File.Exists(path)) File.Delete(path); if (File.Exists(path + ".tmp")) File.Delete(path + ".tmp"); }
        }
        [Fact]
        public void OversizedMetadataIsRejectedBeforeItCanBecomeAWindowSnapshot()
        {
            var path = Path.Combine(Path.GetTempPath(), "nt8-metadata-" + Guid.NewGuid().ToString("N") + ".json");
            try { File.WriteAllText(path, new string('x', 65537)); Assert.Throws<FormatException>(() => MetadataFile.Read(path)); }
            finally { if (File.Exists(path)) File.Delete(path); }
        }
    }
}
