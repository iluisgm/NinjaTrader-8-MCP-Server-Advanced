using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace AgentBridge.Core.Tests.Trade
{
    /// <summary>
    /// D-063 (owner answer A-09): one behavior on every account. A source scan: the words of the old live gate must not come back into
    /// <c>core/src</c> or the order-path AddOn files, and the order calls must stay in <c>OrderGateway.cs</c> only (CLAUDE.md Rule 3).
    /// The cosmetic uses of the account kind (the Kaze fill slash, the plan card label, the account list) are on an explicit list.
    /// </summary>
    public class NoLiveGateTests
    {
        private static string Root { get { return RepoPaths.Root; } }

        private static IEnumerable<string> Files(string relDir)
        {
            return Directory.GetFiles(Path.Combine(Root, relDir.Replace('/', Path.DirectorySeparatorChar)), "*.cs", SearchOption.AllDirectories)
                .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar));
        }

        private static string Rel(string full) { return full.Substring(Root.Length + 1).Replace('\\', '/'); }

        [Fact]
        public void TheWordsOfTheOldLiveGateAreGoneFromCore()
        {
            var banned = new[] { "LiveRefusedException", "LIVE_DISABLED", "LiveDisabled", "AllowLive", "IsSimAccount" };
            foreach (var f in Files("core/src"))
            {
                var text = File.ReadAllText(f);
                foreach (var w in banned)
                {
                    // BridgeConfig keeps the one word LegacyAllowLiveKey (the key is parsed and ignored): that is a different word.
                    if (w == "AllowLive" && Regex.Matches(text, "AllowLive").Count == Regex.Matches(text, "LegacyAllowLiveKey").Count) continue;
                    Assert.False(text.Contains(w), Rel(f) + " still mentions " + w);
                }
            }
        }

        /// <summary>The only places the AddOn may still read the account's kind: purely cosmetic, or information on a list. No decision depends on it.</summary>
        private static readonly string[] KindIsInformationHere =
        {
            "addon/AddOns/AgentBridge/AccountsHandler.cs",      // GET /v1/accounts reports the kind (sim | live)
            "addon/AddOns/AgentBridge/EventSources.cs",         // the Kaze fill slash: a live fill never animates (D-049)
            "addon/AddOns/AgentBridge/PlanCards.cs",            // the plan card's label
            "addon/AddOns/AgentBridge/PlanContextAdapter.cs",   // IPlanWorld.AccountKind: S3 asks only whether the account exists
            "addon/AddOns/AgentBridge/SnapshotBuilder.cs",      // the snapshot's kind field, read by no check
        };

        [Fact]
        public void NoDecisionInTheAddOnDependsOnTheAccountKind()
        {
            foreach (var f in Files("addon/AddOns/AgentBridge"))
            {
                var rel = Rel(f);
                var text = File.ReadAllText(f);
                Assert.False(text.Contains("LiveRefusedException"), rel + " still has LiveRefusedException");
                Assert.False(text.Contains("LIVE_DISABLED"), rel + " still has LIVE_DISABLED");
                Assert.False(text.Contains("IsSimAccount"), rel + " still has IsSimAccount");
                Assert.False(Regex.IsMatch(text, @"\bAllowLive\b"), rel + " still reads AllowLive");
                if (!KindIsInformationHere.Contains(rel))
                    Assert.False(Regex.IsMatch(text, @"AccountsHandler\.Kind\(|\.AccountKind\b"), rel + " reads the account kind and is not on the list");
            }
        }

        [Fact]
        public void EveryOrderCallIsInOrderGatewayOnly()
        {
            // CLAUDE.md Rule 3: "Every order call stays in OrderGateway.cs". The same grep the build checks, over every file under addon/.
            var rx = new Regex(@"Submit|Cancel\(|(?<!State)Change\(|ChangeOrder|Flatten|CreateOrder", RegexOptions.CultureInvariant);
            var hits = new List<string>();
            foreach (var f in Files("addon"))
                if (rx.IsMatch(File.ReadAllText(f)) && Path.GetFileName(f) != "OrderGateway.cs") hits.Add(Rel(f));
            Assert.Empty(hits);
            Assert.Contains("OrderGateway.cs", Files("addon").Select(Path.GetFileName));
        }

        [Fact]
        public void TheNewCoreTradeFilesNameNothingTheOrderGrepWouldCatch()
        {
            // The AddOn calls these files, so their member names must not match either (spec §7.2: DirectTrade.CloseOut, not Flatten...).
            var rx = new Regex(@"Submit|Cancel\(|(?<!State)Change\(|ChangeOrder|Flatten|CreateOrder", RegexOptions.CultureInvariant);
            foreach (var f in Files("core/src/Trade"))
                Assert.False(rx.IsMatch(File.ReadAllText(f)), Rel(f) + " would match the order grep");
        }
    }
}
