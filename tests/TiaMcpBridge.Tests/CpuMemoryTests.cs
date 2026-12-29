using System;
using System.Linq;
using System.Text.Json.Nodes;
using TiaMcpBridge.Tia;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>Tag addresses the CPU does not have (backlog item 31): the borders as TIA Portal V20's compiler drew them.</summary>
    public class CpuMemoryTests
    {
        static (string? problem, string? note) Check(string order, string type, string address)
        {
            Assert.Null(PlcOps.TagAddressProblem(type, address));      // the address itself is a good one
            var (area, first, length) = PlcOps.AddressEnd(type, address)!.Value;
            return CpuMemory.Check(order, area, first, length, address);
        }

        [Theory]
        [InlineData("6ES7 516-3AN02-0AB0", 16384, 32768)]
        [InlineData("6ES7 517-3FP00-0AB0", 16384, 32768)]
        [InlineData("6ES7 212-1AE40-0XB0", 4096, 1024)]
        [InlineData("6ES7 212-1AG50-0XB0", 8192, 1024)]
        [InlineData("6ES7 214-1AG40-0XB0", 8192, 1024)]
        [InlineData("6ES7317-2EK14-0AB0", 4096, 8192)]
        public void The_last_address_passes_and_the_next_one_is_refused(string order, int m, int iq)
        {
            foreach (var (area, end) in new[] { ("M", m), ("I", iq), ("Q", iq), ("E", iq), ("A", iq) })
                foreach (var (type, inside, beyond) in new[]
                {
                    ("Bool", (end - 1) + ".7", end + ".0"), ("Byte", "B" + (end - 1), "B" + end), ("Int", "W" + (end - 2), "W" + (end - 1)),
                    ("Real", "D" + (end - 4), "D" + (end - 3)), ("LReal", (end - 8) + ".0", (end - 7) + ".0"), ("\"UDT_Motor\"", (end - 1) + ".0", end + ".0"),
                })
                {
                    Assert.Equal((null, null), Check(order, type, "%" + area + inside));
                    var (problem, note) = Check(order, type, "%" + area + beyond);
                    Assert.Contains("beyond the memory of this CPU", problem);
                    Assert.Contains("at byte " + (end - 1), problem);
                    Assert.Null(note);
                }
        }

        [Fact]
        public void A_CPU_not_asked_yet_gets_a_note_and_no_refusal()
        {
            foreach (var order in new[] { "6ES7 999-1XX00-0AB0", "", null })
            {
                Assert.Equal((null, null), Check(order!, "Word", "%MW2046"));           // every CPU has it
                Assert.Equal((null, null), Check(order!, "Word", "%IW1022"));
                var (problem, note) = Check(order!, "Word", "%MW2047");
                Assert.Null(problem);
                Assert.Contains("not known here", note);
            }
            Assert.Null(PlcOps.AddressEnd("Timer", "%T5"));
        }
    }
}
