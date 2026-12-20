using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>Read-only and review mode from Claude Desktop's settings: a value that is neither on nor off fails closed.</summary>
    public class SwitchTests
    {
        [Theory]
        [InlineData(null, false)]
        [InlineData("", false)]
        [InlineData("  ", false)]
        [InlineData("0", false)]
        [InlineData("false", false)]
        [InlineData("False", false)]
        [InlineData(" no ", false)]
        [InlineData("off", false)]
        [InlineData("1", true)]
        [InlineData("true", true)]
        [InlineData("TRUE ", true)]
        [InlineData("yes", true)]
        [InlineData("on", true)]
        // was off before (reviewer, 2026-12-07: every guard fails closed): another spelling, a placeholder left unfilled
        [InlineData("ja", true)]
        [InlineData("${user_config.read_only}", true)]
        [InlineData("tru", true)]
        public void A_safety_switch_is_off_only_when_it_says_so(string? value, bool on) =>
            Assert.Equal(on, Switches.On(value!, "TIA_MCP_READ_ONLY"));

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("false")]
        [InlineData("true")]   // what Claude Desktop passes (seen 2026-12-07: "false" for both settings left at their default)
        public void A_clear_value_needs_no_explanation(string? value) => Assert.Null(Switches.Unclear(value!, "TIA_MCP_REVIEW"));

        [Fact]
        public void An_unfilled_placeholder_is_explained()
        {
            // reviewer, 2026-12-07: a host that does not fill the extension's placeholders starts the bridge read-only with review on
            var why = Switches.Unclear("${user_config.review_changes}", "TIA_MCP_REVIEW")!;
            Assert.Contains("TIA_MCP_REVIEW='${user_config.review_changes}'", why);
            Assert.Contains("counts as on", why);
            Assert.Contains("did not fill in", why);
            Assert.Contains("true or false", why);
            Assert.DoesNotContain("did not fill in", Switches.Unclear("ja", "TIA_MCP_REVIEW")!);   // just another spelling
        }

        [Fact]
        public void Read_only_says_what_turned_it_on()
        {
            Assert.Equal("started with the option --read-only", Switches.ReadOnlyReason(true, "false"));
            Assert.Null(Switches.ReadOnlyReason(false, "false"));
            Assert.Null(Switches.ReadOnlyReason(false, null!));
            Assert.Contains("TIA_MCP_READ_ONLY='true'", Switches.ReadOnlyReason(false, " true")!);
            Assert.Contains("extension's settings in Claude Desktop", Switches.ReadOnlyReason(false, " true")!);
            Assert.Contains("did not fill in", Switches.ReadOnlyReason(false, "${user_config.read_only}")!);
        }

        [Fact]
        public void Tia_status_reports_read_only_and_why()
        {
            var before = (Switches.ReadOnly, Switches.ReadOnlyBecause);
            try
            {
                Switches.ReadOnly = false; Switches.ReadOnlyBecause = null;
                var report = TiaMcpBridge.Tools.Diagnostics.Report(null);
                Assert.Equal(false, report["read_only"]);
                Assert.False(report.ContainsKey("read_only_because"));
                Assert.True(report.ContainsKey("review_mode"));

                Switches.ReadOnly = true; Switches.ReadOnlyBecause = Switches.ReadOnlyReason(false, "${user_config.read_only}");
                report = TiaMcpBridge.Tools.Diagnostics.Report(null);
                Assert.Equal(true, report["read_only"]);
                Assert.Contains("did not fill in", (string)report["read_only_because"]);
            }
            finally { (Switches.ReadOnly, Switches.ReadOnlyBecause) = before; }
        }
    }
}
