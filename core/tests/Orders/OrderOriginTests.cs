using System.Collections.Generic;
using System.IO;
using System.Linq;
using AgentBridge.Core.Json;
using AgentBridge.Core.Orders;
using Xunit;

namespace AgentBridge.Core.Tests.Orders
{
    public class OrderOriginTests
    {
        // The TypeScript fake consumes this same table, without changing any wire goldens.
        public static IEnumerable<object[]> Cases()
        {
            var path = Path.Combine(RepoPaths.Root, "core", "tests", "Orders", "order-origin-cases.json");
            return BridgeJson.Parse(File.ReadAllText(path)).Items.Select(c => new object[]
            {
                c.Get("name").Kind == JsonKind.Null ? null : c.GetString("name"), c.GetString("origin")
            });
        }

        [Theory]
        [MemberData(nameof(Cases))]
        public void ClassifiesExistingOrderNames(string name, string expected)
        {
            Assert.Equal(expected, OrderOrigin.FromName(name));
        }
    }
}
