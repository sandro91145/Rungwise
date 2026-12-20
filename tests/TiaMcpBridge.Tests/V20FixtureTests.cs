using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using TiaMcpBridge.Tia;
using TiaMcpBridge.Viewer;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>
    /// Real TIA Portal V20 exports (Fixtures/SimaticML/V20_*.xml): blocks the bridge created in the VM test project, compiled
    /// and exported by TIA Portal itself. One of each kind the bridge has to read: LAD FB, FBD FC, FBD FB with a multi-instance
    /// call and nested array operands, SCL FB, global DB, PLC data type.
    /// </summary>
    public class V20FixtureTests
    {
        static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "SimaticML", "V20_" + name + ".xml"));

        [Theory]
        [InlineData("ZZ_Test_LAD", "FB", "LAD", 2)]
        [InlineData("ZZ_Test_FBD", "FC", "FBD", 2)]
        [InlineData("ZZ_FbdFb_Test", "FB", "FBD", 1)]
        [InlineData("ZZ_Callee", "FB", "SCL", 1)]
        [InlineData("ZZ_Data", "GlobalDB", "DB", 0)]
        [InlineData("ZZ_Udt_Motor", "PlcStruct", null, 0)]
        public void Every_kind_is_parsed_and_shown(string name, string blockType, string language, int networks)
        {
            var block = SimaticMl.Parse(Fixture(name));
            Assert.Equal(name, block.Name);
            Assert.Equal(blockType, block.BlockType);
            Assert.Equal(language, block.Language);
            Assert.Equal(networks, block.Networks.Count);
            Assert.Contains(block.Interface, m => !m.IsSection);

            var view = new BlockView(block);
            Assert.NotEmpty(view.Parts);
            if (networks == 0) Assert.Equal(2, view.Parts.Count);                  // header and "No networks." (members: the interface list)
            else Assert.All(view.Parts.Skip(1), d => Assert.Contains(d.Kind, new[] { "LAD", "FBD", "Code", "Empty" }));
            Assert.All(view.Parts.Skip(1), d => Assert.True(d.Width > 0 && d.Height > 0));
        }

        [Theory]
        [InlineData("ZZ_Test_LAD")]
        [InlineData("ZZ_Test_FBD")]
        [InlineData("ZZ_FbdFb_Test")]
        [InlineData("ZZ_Callee")]
        public void Every_network_survives_a_round_trip_through_the_network_editor(string name)
        {
            // what tia_edit_networks does with a network it reads and sends back unchanged
            var xml = Fixture(name);
            var units = NetworkEdit.Units(XDocument.Parse(xml));
            var edits = units.Select((u, i) => new NetworkEdit.Edit { Action = "replace", Network = i + 1, Xml = u.ToString() }).ToList();
            var merged = NetworkEdit.Merge(xml, edits, out var before, out var after);
            Assert.Equal(units.Count, before);
            Assert.Equal(units.Count, after);
            var diff = BlockDiff.Compare(SimaticMl.Parse(xml), SimaticMl.Parse(merged));
            Assert.False(diff.Any);
        }

        [Fact]
        public void Multi_instance_call_and_nested_array_operands_are_read_like_tia_portal_shows_them()
        {
            var block = SimaticMl.Parse(Fixture("ZZ_FbdFb_Test"));
            var graph = block.Networks.Single().Graph;
            var call = graph.Elements.Values.Single(e => e.IsCall);
            Assert.Equal("ZZ_Callee", call.Name);
            Assert.Equal("#callee1", call.Instance);
            var operands = graph.Operands.Values.Select(o => o.Text).ToList();
            Assert.Contains("\"ZZ_Nested\".grid[1,2]", operands);
            Assert.Contains("\"ZZ_Nested\".items[\"ZZ_Data\".lastResult].en", operands);
            Assert.Contains("\"ZZ_Nested\".items[#Speed].sub[#Speed]", operands);
            Assert.Contains(block.Interface, m => m.Section == "Static" && m.Name == "callee1" && m.Datatype == "\"ZZ_Callee\"");
        }

        [Fact]
        public void A_v20_lad_block_has_its_calls_with_instance_and_return_value()
        {
            var block = SimaticMl.Parse(Fixture("ZZ_Test_LAD"));
            var calls = block.Networks.SelectMany(n => n.Graph.Elements.Values).Where(e => e.IsCall).ToList();
            Assert.Contains(calls, c => c.Name == "ZZ_Callee" && c.Instance == "#callee");
            Assert.Contains(calls, c => c.Name == "ZZ_Scale" && c.CallBlockType == "FC" && c.Parameters.Any(p => p.Section == "Return"));
            Assert.Contains("#list[#i]", block.Networks[0].Graph.Operands.Values.Select(o => o.Text));
        }

        [Fact]
        public void The_scl_fb_is_read_as_source_and_as_the_interface_tia_add_call_uses()
        {
            var xml = Fixture("ZZ_Callee");
            var code = SimaticMl.Parse(xml).Networks.Single().Text;
            Assert.Contains("#OutVal := #InVal * 2;", code);
            Assert.Contains("END_IF;", code);
            var pins = CallNetwork.InterfaceFromXml(xml);
            Assert.Equal(new[] { "InVal:Input:Int", "Enable:Input:Bool", "OutVal:Output:Int" }, pins.Select(p => p.Name + ":" + p.Section + ":" + p.Type));
        }

        [Fact]
        public void The_data_type_keeps_its_nested_struct_start_values_and_comments()
        {
            var members = SimaticMl.Parse(Fixture("ZZ_Udt_Motor")).Interface.Where(m => !m.IsSection).ToList();
            Assert.Contains(members, m => m.Name == "speed" && m.StartValue == "100" && m.Comment == "rpm" && m.Depth == 1);
            Assert.Contains(members, m => m.Name == "cfg" && m.Datatype == "Struct");
            Assert.Contains(members, m => m.Name == "ramp" && m.StartValue == "T#2S" && m.Depth == 2);
            Assert.Contains(members, m => m.Name == "label" && m.Datatype == "String[20]" && m.Depth == 2);
        }
    }
}
