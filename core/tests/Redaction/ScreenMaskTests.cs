using AgentBridge.Core.Redaction;
using Xunit;

namespace AgentBridge.Core.Tests.Redaction
{
    public class ScreenMaskTests
    {
        private static readonly string[] Accounts = { "Sim101", "Sim1", "ACCOUNT_ID" };

        [Theory]
        [InlineData("Arm \"Breakout\" on Sim101? Dry run.", "Arm \"Breakout\" on *****? Dry run.")]
        [InlineData("Sim101 and ACCOUNT_ID", "***** and *****")]
        [InlineData("Sim1010 and xSim101 stay", "Sim1010 and xSim101 stay")]   // not a whole token
        [InlineData("Risk $500 · max $1,250.50", "Risk $***** · max $*****")]
        [InlineData("loss -$12 and $-7.5", "loss $***** and $*****")]
        [InlineData("WOULD ENTER long 2 @ 5012.25 stop 5008.00 risk 123.00 USD · nothing was sent", "WOULD ENTER long 2 @ 5012.25 stop 5008.00 risk ***** USD · nothing was sent")]
        [InlineData("qty 2, ceiling 3, 5 ticks", "qty 2, ceiling 3, 5 ticks")]   // prices and counts stay
        public void MasksAccountNamesAndDollars(string text, string expected)
        {
            Assert.Equal(expected, ScreenMask.Text(text, Accounts));
        }

        [Fact]
        public void EmptyInputsAreSafe()
        {
            Assert.Null(ScreenMask.Text(null, Accounts));
            Assert.Equal("", ScreenMask.Text("", Accounts));
            Assert.Equal("Sim101 $*****", ScreenMask.Text("Sim101 $5", null));
            Assert.Equal("Sim101", ScreenMask.Text("Sim101", new[] { "", " ", null }));
        }
    }
}
