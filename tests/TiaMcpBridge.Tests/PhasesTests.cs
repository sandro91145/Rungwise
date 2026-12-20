using System.Threading;
using Xunit;

namespace TiaMcpBridge.Tests
{
    public class PhasesTests
    {
        [Fact]
        public void Steps_inside_a_phase_are_summed_without_ending_it()
        {
            // the F-CPU's first write spent 9-13 s in "import: safety": the sums say which Openness call inside it was slow
            Phases.Start("tia_write_source");
            try
            {
                Assert.Equal(7, Phases.Timed("safety: find block", () => 7));
                for (var i = 0; i < 3; i++) Phases.Timed("list: describe", () => Thread.Sleep(5));
                Phases.Mark("import: safety");
                var line = Phases.Line();
                Assert.StartsWith("phases of tia_write_source: import: safety ", line);
                // no exact times: the first call of a step can take a millisecond or more (seen on net48: JIT)
                Assert.Matches(@"; in it: safety: find block \d+ ms, list: describe \d+ ms \(3×\)$", line);
            }
            finally { Phases.Finish(); }
            Assert.Null(Phases.Line());
            Assert.Equal(3, Phases.Timed("outside a call", () => 3));   // no call running: just runs the step
        }
    }
}
