using System;
using System.IO;
using AgentBridge.Core.Config;
using Xunit;

namespace AgentBridge.Core.Tests.Config
{
    /// <summary>Settings → Risk (D-041): the stored daily loss limits. Enforcement is T-120.</summary>
    public class RiskSettingsTests : IDisposable
    {
        private readonly string dir = Path.Combine(Path.GetTempPath(), "ab-risk-" + Guid.NewGuid().ToString("N"));

        public RiskSettingsTests() { Directory.CreateDirectory(dir); }

        public void Dispose() { try { Directory.Delete(dir, true); } catch (IOException) { } }

        private RiskSettings Load()
        {
            string warning;
            var r = RiskSettings.Load(dir, out warning);
            Assert.Null(warning);
            return r;
        }

        [Fact]
        public void NoFileNoLimits()
        {
            Assert.Null(Load().LimitFor("Sim101"));
        }

        [Fact]
        public void SetSurvivesARestartAndNullRemoves()
        {
            var r = Load();
            r.Set("Sim101", 500m);
            r.Set("Sim102", 1000.555m);
            var again = Load();
            Assert.Equal(500m, again.LimitFor("Sim101"));
            Assert.Equal(1000.56m, again.LimitFor("Sim102"));
            again.Set("Sim101", null);
            Assert.Null(Load().LimitFor("Sim101"));
            Assert.Equal(1000.56m, Load().LimitFor("Sim102"));
        }

        [Theory]
        [InlineData("", null)]
        [InlineData("  ", null)]
        [InlineData("500", "500")]
        [InlineData("$1,000.50", "1000.50")]
        public void ParseText(string text, string expected)
        {
            Assert.Equal(expected == null ? (decimal?)null : decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), RiskSettings.ParseText(text));
        }

        [Theory]
        [InlineData("0")]
        [InlineData("-5")]
        [InlineData("abc")]
        [InlineData("2000000")]
        public void ParseTextRefusesBadValues(string text)
        {
            Assert.Throws<ArgumentException>(() => RiskSettings.ParseText(text));
        }

        [Fact]
        public void UnreadableFileLoadsNoLimitsWithAWarning()
        {
            File.WriteAllText(Path.Combine(dir, RiskSettings.FileName), "{\"dailyLossLimitUsd\":{\"Sim101\":-1}}");
            string warning;
            var r = RiskSettings.Load(dir, out warning);
            Assert.Null(r.LimitFor("Sim101"));
            Assert.Contains("no daily loss limits are loaded", warning);
        }
    }
}
