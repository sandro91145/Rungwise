using System;
using System.IO;
using System.Linq;
using TiaMcpBridge.Viewer;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>Parser and layout against real TIA Portal V21 exports (Fixtures/SimaticML, MIT licensed).</summary>
    public class ViewerTests
    {
        static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "SimaticML", name + ".xml"));

        [Fact]
        public void Block_attributes_interface_and_networks_are_parsed()
        {
            var b = SimaticMl.Parse(Fixture("TIME_COUNTER_FB"));
            Assert.Equal("TIME_COUNTER_FB", b.Name);
            Assert.Equal("FB", b.BlockType);
            Assert.Equal("LAD", b.Language);
            Assert.Equal(2, b.Networks.Count);
            Assert.Equal("COUNTERS INCREMENT", b.Networks[0].Title);
            Assert.Contains(b.Interface, m => m.IsSection && m.Name == "Input");
            Assert.Contains(b.Interface, m => m.Section == "InOut" && m.Name == "FIQ_TIMER" && m.Datatype == "\"UDT_WORK_CNT\"");
        }

        [Fact]
        public void Operands_are_shown_like_tia_portal()
        {
            var b = SimaticMl.Parse(Fixture("Inputs_FB"));
            var operands = b.Networks.Where(n => n.Graph != null).SelectMany(n => n.Graph.Operands.Values).Select(o => o.Text).ToList();
            Assert.Contains("\"Simulation_DB\".Simulation", operands);
            Assert.Contains("\"InputValues_DB\".InputsDigital.ContactorON[1]", operands);
            Assert.Contains("#ResetEdge", operands);

            var calls = b.Networks.Where(n => n.Graph != null).SelectMany(n => n.Graph.Elements.Values).Where(e => e.IsCall).ToList();
            Assert.Contains(calls, c => c.Name == "AnalogInput" && c.Instance == "#TankLevel[1]" && c.Parameters.Any(p => p.Name == "processValue" && p.Section == "Output"));
        }

        [Fact]
        public void Scl_networks_inside_lad_blocks_become_source_text()
        {
            var b = SimaticMl.Parse(Fixture("AlarmsContainer"));
            var scl = b.Networks.Single(n => n.Text != null);
            Assert.StartsWith("FOR #i := 2 TO 5 DO", scl.Text);
            Assert.Contains("#tempBool := PEEK_BOOL(area := 16#81, dbNumber := 0, byteOffset := #Addr + #n, bitOffset := #j);", scl.Text);
            Assert.Contains("ELSIF \"InputValues_DB\".InputsDigital.Reset THEN", scl.Text);
        }

        [Theory]
        [InlineData("Main")]
        [InlineData("SimulationManagement")]
        [InlineData("TIME_COUNTER_FB")]
        [InlineData("Inputs_FB")]
        [InlineData("MotorSoftstart")]
        [InlineData("AlarmsContainer")]
        public void Every_lad_network_of_real_exports_is_drawn_as_a_rung(string name)
        {
            var view = new BlockView(SimaticMl.Parse(Fixture(name)));
            var networks = view.Parts.Skip(1).ToList();
            Assert.All(networks, d => Assert.Contains(d.Kind, new[] { "LAD", "Code", "Empty" }));
            Assert.All(networks, d => Assert.True(d.Width > 0 && d.Height > 0));
        }

        [Fact]
        public void Graph_blocks_do_not_break_the_viewer()
        {
            var view = new BlockView(SimaticMl.Parse(Fixture("StateMachine")));
            Assert.NotEmpty(view.Parts);
        }

        [Fact]
        public void Lad_rung_contains_contacts_branches_and_coil_text()
        {
            var view = new BlockView(SimaticMl.Parse(Fixture("Inputs_FB")));
            var emergencyStop = view.Parts.First(p => p.Items.OfType<TextPrim>().Any(t => t.Text.Contains("Emergency stop")));
            var texts = emergencyStop.Items.OfType<TextPrim>().Select(t => t.Text).ToList();
            Assert.Contains("\"DI_EmergencyStop\"", texts);
            Assert.Contains("\"InputValues_DB\".InputsDigital.EmergencyStop", texts);
            // two parallel branches -> vertical branch lines besides the rail
            Assert.True(emergencyStop.Items.OfType<LinePrim>().Count(l => l.X1 == l.X2 && !l.Thick) >= 2);
            // negated contact draws its slash
            Assert.Contains(emergencyStop.Items.OfType<LinePrim>(), l => l.X1 != l.X2 && l.Y1 != l.Y2);
        }

        [Fact]
        public void Fbd_networks_are_drawn_as_logic_boxes()
        {
            const string xml = @"<Document><SW.Blocks.FC ID=""0""><AttributeList><Name>Fbd_Test</Name><Number>5</Number><ProgrammingLanguage>FBD</ProgrammingLanguage></AttributeList>
<ObjectList><SW.Blocks.CompileUnit ID=""1"" CompositionName=""CompileUnits""><AttributeList><NetworkSource>
<FlgNet xmlns=""http://www.siemens.com/automation/Openness/SW/NetworkSource/FlgNet/v5""><Parts>
<Access Scope=""GlobalVariable"" UId=""21""><Symbol><Component Name=""Start"" /></Symbol></Access>
<Access Scope=""GlobalVariable"" UId=""22""><Symbol><Component Name=""Stop"" /></Symbol></Access>
<Access Scope=""GlobalVariable"" UId=""23""><Symbol><Component Name=""Motor"" /></Symbol></Access>
<Part Name=""A"" UId=""24""><TemplateValue Name=""Card"" Type=""Cardinality"">2</TemplateValue><Negated Name=""in2"" /></Part>
<Part Name=""Coil"" UId=""25"" /></Parts><Wires>
<Wire UId=""26""><IdentCon UId=""21"" /><NameCon UId=""24"" Name=""in1"" /></Wire>
<Wire UId=""27""><IdentCon UId=""22"" /><NameCon UId=""24"" Name=""in2"" /></Wire>
<Wire UId=""28""><NameCon UId=""24"" Name=""out"" /><NameCon UId=""25"" Name=""in"" /></Wire>
<Wire UId=""29""><IdentCon UId=""23"" /><NameCon UId=""25"" Name=""operand"" /></Wire>
</Wires></FlgNet></NetworkSource><ProgrammingLanguage>FBD</ProgrammingLanguage></AttributeList></SW.Blocks.CompileUnit></ObjectList></SW.Blocks.FC></Document>";
            var view = new BlockView(SimaticMl.Parse(xml));
            var network = view.Parts[1];
            Assert.Equal("FBD", network.Kind);
            var texts = network.Items.OfType<TextPrim>().Select(t => t.Text).ToList();
            Assert.Contains("&", texts);
            Assert.Contains("=", texts);
            Assert.Contains("\"Start\"", texts);
            Assert.Contains("\"Motor\"", texts);                  // operand above the assignment box
            Assert.Single(network.Items.OfType<CirclePrim>());   // negated input of the AND
        }

        [Fact]
        public void A_tall_block_is_split_into_pages_between_networks_and_nothing_is_left_out()
        {
            // seen: a 120-network FBD block was cut off after network ~60 in one 30000-px PNG
            var view = new BlockView(SimaticMl.Parse(Fixture("Inputs_FB")));     // 21 networks
            var limit = view.Height / 3;
            var pages = view.Pages(limit);
            Assert.True(pages.Count >= 3);
            Assert.Equal(view.Parts, pages.SelectMany(p => p));                    // every part, in order, once
            Assert.All(pages, p => Assert.True(p.Count == 1 || p.Sum(d => d.Height) <= limit));
            Assert.Single(view.Pages(view.Height));
            Assert.Equal(3, view.Pages(view.Height, maxParts: 3).Single().Count);
        }
    }
}
