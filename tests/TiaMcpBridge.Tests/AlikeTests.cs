#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using TiaMcpBridge.Offline;
using TiaMcpBridge.Viewer;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>Blocks built alike (backlog item 47): one planted difference of each kind, and what must stay quiet.</summary>
    public class AlikeTests
    {
        /// <summary>One valve block: a call of "Valve" (enable = guard AND start, time, sensor, output) and a coil.</summary>
        sealed class Valve
        {
            public string Name = "010XV01_Call", Guard, Start, Time = "T#2S", Sensor, Extra;
            public bool GuardNot, NoCoil, Swapped;
        }

        static OfflineAlike.Member Build(Valve v)
        {
            var own = v.Name.Replace("_Call", "");
            var net = new FlgNet();
            var id = 20;
            string Op(string text) { var u = (++id).ToString(); net.Operands[u] = new Operand { UId = u, Text = text, Scope = text[0] == '"' ? "GlobalVariable" : "LiteralConstant" }; return u; }
            Element El(string name, bool call = false) { var u = (++id).ToString(); return net.Elements[u] = new Element { UId = u, Name = name, IsCall = call, Cardinality = 2 }; }
            void In(string operand, Element to, string pin) { var w = new Wire { Source = new Endpoint { Kind = EndpointKind.Operand, UId = Op(operand) } }; w.Targets.Add(new Endpoint { Kind = EndpointKind.Pin, UId = to.UId, Pin = pin }); net.Wires.Add(w); }
            void Link(Element from, string pin, Element to, string at) { var w = new Wire { Source = new Endpoint { Kind = EndpointKind.Pin, UId = from.UId, Pin = pin } }; w.Targets.Add(new Endpoint { Kind = EndpointKind.Pin, UId = to.UId, Pin = at }); net.Wires.Add(w); }
            var valve = El("Valve", true);
            valve.Instance = "\"DB_" + own + "\"";
            var and = El("A");
            var guard = v.Guard ?? "\"Guard\".closed";
            In(v.Swapped ? v.Start ?? "\"DB_" + own + "\".start" : guard, and, "in1");
            In(v.Swapped ? guard : v.Start ?? "\"DB_" + own + "\".start", and, "in2");
            if (v.GuardNot) and.Negated.Add("in1");
            Link(and, "out", valve, "enable");
            In(v.Time, valve, "time");
            In(v.Sensor ?? "\"" + own + "_S1\"", valve, "sensor");
            if (!v.NoCoil) { var coil = El("Coil"); In("\"DB_" + own + "\".lamp", coil, "operand"); In("\"DB_" + own + "\".ready", coil, "in"); }
            if (v.Extra != null) { var coil = El("Coil"); In(v.Extra, coil, "operand"); In("\"DB_" + own + "\".ready", coil, "in"); }
            var doc = new BlockDocument { Name = v.Name, BlockType = "FC", Language = "FBD" };
            doc.Networks.Add(new Network { Index = 3, Language = "FBD", Graph = net });
            return OfflineAlike.Read(v.Name, doc);
        }

        static List<OfflineAlike.Group> Groups(Action<Valve> plant, int count = 12)
        {
            var valves = Enumerable.Range(1, count).Select(i => new Valve { Name = "0" + (i % 4 + 1) + "0XV" + i.ToString("00") + "_Call" }).ToList();
            plant?.Invoke(valves[4]);
            return OfflineAlike.Grouped(valves.Select(Build).ToList());
        }

        static string[] Said(Action<Valve> plant) { var g = Assert.Single(Groups(plant)); Assert.Equal(12, g.Members.Count); return g.Differences.Select(d => d.ToString()).ToArray(); }

        [Fact]
        public void Blocks_that_differ_only_by_their_name_have_no_difference() => Assert.Empty(Said(null));

        [Fact]
        public void The_order_of_an_AND_is_no_difference() => Assert.Empty(Said(v => v.Swapped = true));

        [Fact]
        public void A_negated_condition_is_named() =>
            Assert.Equal(new[] { "020XV05_Call, network 3: \"Valve\".enable: without \"Guard\".closed; with NOT \"Guard\".closed; the others the other way round (1 of 12 built alike)" }, Said(v => v.GuardNot = true));

        [Fact]
        public void Another_constant_is_named_with_both_values() =>
            Assert.Equal(new[] { "020XV05_Call, network 3: \"Valve\".time: T#5S here; the others T#2S (1 of 12 built alike)" }, Said(v => v.Time = "T#5S"));

        [Fact]
        public void Another_wire_and_the_sensor_of_a_sister_are_named()
        {
            Assert.Equal(new[] { "020XV05_Call, network 3: \"Valve\".sensor: \"020XV06_S1\" here; the others \"‹own›_S1\" (1 of 12 built alike)" }, Said(v => v.Sensor = "\"020XV06_S1\""));
            Assert.Equal(new[] { "020XV05_Call, network 3: \"Valve\".enable: without \"Guard\".closed; with \"Door\".closed; the others the other way round (1 of 12 built alike)" }, Said(v => v.Guard = "\"Door\".closed"));
        }

        [Fact]
        public void A_missing_and_an_extra_output_are_named()
        {
            Assert.Equal(new[] { "020XV05_Call: \"DB_‹own›\".lamp is written: missing here (1 of 12 built alike)" }, Said(v => v.NoCoil = true));
            Assert.Equal(new[] { "020XV05_Call, network 3: \"Horn\" is written: only here (1 of 12 built alike)" }, Said(v => v.Extra = "\"Horn\""));
        }

        [Fact]
        public void A_guard_missing_in_one_is_found_though_every_block_has_a_start_of_its_own()
        {
            var valves = Enumerable.Range(1, 12).Select(i => new Valve { Name = "010XV" + i.ToString("00") + "_Call", Start = "\"Robot_" + (char)('A' + i) + "\".free" }).ToList();
            valves[4].Guard = "\"Robot_Z\".free";
            var g = Assert.Single(OfflineAlike.Grouped(valves.Select(Build).ToList()));
            Assert.Equal(new[] { "010XV05_Call, network 3: \"Valve\".enable: does not ask for \"Guard\".closed; the others do (1 of 12 built alike)" }, g.Differences.Select(d => d.ToString()));
        }

        [Fact]
        public void Where_half_of_them_differ_nobody_is_the_odd_one()
        {
            var valves = Enumerable.Range(1, 12).Select(i => new Valve { Name = "010XV" + i.ToString("00") + "_Call", Time = i % 2 == 0 ? "T#2S" : "T#5S" }).ToList();
            Assert.Empty(Assert.Single(OfflineAlike.Grouped(valves.Select(Build).ToList())).Differences);
        }

        [Fact]
        public void Two_are_no_group() => Assert.Empty(Groups(null, 2));

        [Theory]
        [InlineData("010AB001-QM1_Call", "\"DB_010AB001-QM1\".x", "\"DB_‹own›\".x")]
        [InlineData("010AB001-QM1_Call", "\"010AB001-QM10\"", "\"‹device›-QM10\"")]          // QM1 is not in QM10
        [InlineData("010AB001-QM1_Call", "\"010AB001_QM1\"", "\"‹own›\"")]                    // "-" here, "_" there
        [InlineData("010AB001-QM1_Call", "\"DB_DEMO_010CD02\"", "\"DB_DEMO_‹station›CD02\"")]
        [InlineData("010AB001-QM11_Call", "\"010AB001-QM11BG11:4\"", "\"‹own›BG11:4\"")]     // the 11 of BG11 is another one
        [InlineData("Main", "\"Main_1\"", "\"Main_1\"")]
        public void What_follows_from_the_name_is_replaced(string block, string operand, string template) => Assert.Equal(template, OfflineAlike.Template(block)(operand));
    }
}
