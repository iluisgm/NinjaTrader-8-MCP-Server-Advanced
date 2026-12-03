using System;
using System.IO;
using System.Linq;
using AgentBridge.Core.Http;
using AgentBridge.Core.Settings;
using Xunit;

namespace AgentBridge.Core.Tests.Settings
{
    /// <summary>API.md §5.7 (T-056): allow-list (deny rule), reader (listed paths only), proposals.</summary>
    public class SettingsTests
    {
        private static string Fixture(string name) { return Path.Combine(RepoPaths.Root, "shared", "fixtures", "settings", name); }
        private static SettingsAllowList Sample() { return SettingsAllowList.Parse(File.ReadAllText(Fixture("allowlist-sample.json"))); }
        private static string FileFor(string f) { return Fixture(f == "Config.xml" ? "config-synthetic.xml" : "ui-synthetic.xml"); }

        private static string Entry(string xpath, string key = "option.x", string type = "bool", string extra = "")
        {
            return "{\"version\":1,\"entries\":[{\"kind\":\"option\",\"key\":\"" + key + "\",\"label\":\"x\",\"file\":\"Config.xml\",\"xpath\":\"" + xpath + "\",\"type\":\"" + type + "\"" + extra + "}]}";
        }

        [Theory]
        [InlineData("/NinjaTrader/Connection/Name")]
        [InlineData("/NinjaTrader/connections/X")]
        [InlineData("/NinjaTrader/Accounts/Sim101")]
        [InlineData("/NinjaTrader/X/Password")]
        [InlineData("/NinjaTrader/X/UserName")]
        [InlineData("/NinjaTrader/DataProvider/X")]
        public void AnAllowListEntryPointingIntoConnectionOrAccountIsRejected(string xpath)
        {
            var ex = Assert.Throws<ArgumentException>(() => SettingsAllowList.Parse(Entry(xpath)));
            Assert.Contains("never be on the allow-list", ex.Message);
        }

        [Theory]
        [InlineData("//Password", "bool", "")]                          // not a plain element path
        [InlineData("/NinjaTrader/X[@a='1']", "bool", "")]              // predicates are not allowed
        [InlineData("/NinjaTrader/X", "color", "")]                     // unknown type
        [InlineData("/NinjaTrader/X", "enum", "")]                      // an enum needs options
        public void BadEntriesMakeTheWholeFileInvalid(string xpath, string type, string extra)
        {
            Assert.Throws<ArgumentException>(() => SettingsAllowList.Parse(Entry(xpath, "option.x", type, extra)));
        }

        [Fact]
        public void TheReaderReadsOnlyListedPathsAndNeverThePassword()
        {
            var values = SettingsReader.Read(Sample(), FileFor);
            Assert.Equal("true", values["option.showToolTips"]);
            Assert.Equal("Slate Dark", values["option.skin"]);
            Assert.Equal("30", values["option.logsMaintainedDays"]);
            Assert.Equal("None", values["hotkey.drawHorizontalLine"]);
            Assert.Null(values["option.twice"]);                         // two elements match: no value
            Assert.DoesNotContain(values.Values, v => v != null && v.Contains("FAKE"));
            Assert.Equal(6, values.Count);
            var missing = SettingsReader.Read(Sample(), f => Fixture("does-not-exist.xml"));
            Assert.All(missing.Values, Assert.Null);
        }

        [Fact]
        public void ProposalsAreCheckedAgainstTheEntryType()
        {
            var list = Sample();
            var store = new ProposalStore();
            Assert.Equal("INVALID_ARGUMENT", Assert.Throws<BridgeException>(() => store.Propose(list, "option.showToolTips", "yes", null, "true")).Error.Code);
            Assert.Equal("INVALID_ARGUMENT", Assert.Throws<BridgeException>(() => store.Propose(list, "option.skin", "Neon", null, "Slate Dark")).Error.Code);
            Assert.Equal("INVALID_ARGUMENT", Assert.Throws<BridgeException>(() => store.Propose(list, "hotkey.drawRay", "Ctrl+Banana", null, "Alt+R")).Error.Code);
            Assert.Equal("SETTING_NOT_ALLOWED", Assert.Throws<BridgeException>(() => store.Propose(list, "option.connectionPassword", "x", null, null)).Error.Code);
            Assert.Equal("UNSUPPORTED", Assert.Throws<BridgeException>(() => store.Propose(null, "option.showToolTips", "false", null, null)).Error.Code);
            var p = store.Propose(list, "hotkey.drawHorizontalLine", "Ctrl+H", "Owner asked in chat", "None");
            Assert.Equal("s_0001", p.ProposalId);
            Assert.Equal("proposed", p.Status);
            Assert.Equal("None", p.From);
            Assert.Equal("Ctrl+H", p.To);
        }

        [Fact]
        public void ANewerProposalSupersedesAnUndecidedOneAndDecisionsAreOneWay()
        {
            var list = Sample();
            var store = new ProposalStore();
            store.Propose(list, "option.logsMaintainedDays", "60", null, "30");
            var b = store.Propose(list, "option.logsMaintainedDays", "90", null, "30");
            Assert.Equal("superseded", store.List("all").Single(x => x.ProposalId == "s_0001").Status);
            Assert.Equal("approved", store.Decide(b.ProposalId, true).Status);
            Assert.Throws<InvalidOperationException>(() => store.Decide(b.ProposalId, false));   // already decided
            Assert.Throws<InvalidOperationException>(() => store.Decide("s_0001", true));        // superseded
            Assert.Equal(new[] { "s_0002" }, store.List("approved").Select(x => x.ProposalId).ToArray());
            Assert.Throws<BridgeException>(() => store.List("pending"));
        }

        [Fact]
        public void TheStoreRoundTrips()
        {
            var list = Sample();
            var store = new ProposalStore();
            store.Propose(list, "option.showToolTips", "false", "less noise", "true");
            store.Decide("s_0001", false);
            var again = ProposalStore.Parse(store.ToJson());
            Assert.Equal(store.ToJson(), again.ToJson());
            Assert.Equal("s_0002", again.Propose(list, "option.skin", "Dark", null, "Slate Dark").ProposalId);
        }
    }
}
