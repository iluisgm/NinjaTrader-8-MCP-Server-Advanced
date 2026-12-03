using System.Collections.Generic;
using System.IO;
using System.Linq;
using AgentBridge.Core.Json;
using AgentBridge.Core.Risk;
using Xunit;

namespace AgentBridge.Core.Tests.Risk
{
    public class OpenRiskTests
    {
        public static IEnumerable<object[]> Vectors()
        {
            return Directory.GetFiles(RepoPaths.Vectors("risk"), "*.json").OrderBy(f => f).Select(f => new object[] { Path.GetFileName(f) });
        }

        private static double? OptNum(JsonValue o, string k)
        {
            JsonValue v;
            return o.TryGet(k, out v) && v.Kind == JsonKind.Number ? v.NumberValue : (double?)null;
        }

        [Theory]
        [MemberData(nameof(Vectors))]
        public void VectorPasses(string file)
        {
            var v = BridgeJson.Parse(File.ReadAllText(Path.Combine(RepoPaths.Vectors("risk"), file)));
            var p = v.Get("position");
            var pos = new PositionSnapshot
            {
                Account = p.GetString("account"), Instrument = p.GetString("instrument"), Side = p.GetString("side"),
                Qty = p.GetInt("qty"), AvgPrice = p.GetDouble("avgPrice"), PointValue = p.GetDouble("pointValue")
            };
            var orders = v.Get("orders").Items.Select(o => new OrderSnapshot
            {
                OrderId = o.GetString("orderId"), Account = o.GetString("account"), Instrument = o.GetString("instrument"),
                Action = o.GetString("action"), Type = o.GetString("type"), State = o.GetString("state"),
                Qty = o.GetInt("qty"), Filled = o.GetInt("filled"), StopPrice = OptNum(o, "stopPrice"), LimitPrice = OptNum(o, "limitPrice")
            }).ToList();
            var row = OpenRisk.Compute(pos, orders);
            var e = v.Get("expected");
            Assert.Equal(e.GetDouble("riskToStops"), row.RiskToStops);
            Assert.Equal(e.GetInt("protectedQty"), row.ProtectedQty);
            Assert.Equal(e.GetInt("unprotectedQty"), row.UnprotectedQty);
            Assert.Equal(e.Get("stopIds").Items.Select(i => i.StringValue), row.Stops.Select(s => s.OrderId));
            Assert.Equal(e.Get("notes").Items.Select(i => i.StringValue), row.Notes);
        }

        [Fact]
        public void AtLeastSevenVectors()
        {
            Assert.True(Vectors().Count() >= 7);
        }
    }
}
