using System;
using System.IO;
using System.Linq;
using TiaMcpBridge.Viewer;
using Xunit;

namespace TiaMcpBridge.Tests
{
    public class CrossReferenceTests
    {
        static BlockDocument Fixture(string name) =>
            SimaticMl.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "SimaticML", name + ".xml")));

        [Fact]
        public void Lad_contacts_are_reads_and_coils_are_writes()
        {
            var usages = CrossReference.FromBlock(Fixture("Inputs_FB"));
            var write = usages.Single(u => u.Operand == "\"InputValues_DB\".InputsDigital.EmergencyStop");
            Assert.Equal("W", write.Access);
            Assert.Equal("Coil", write.Context);
            Assert.Equal(2, write.Network);
            Assert.Equal("Emergency stop", write.NetworkTitle);

            var reads = usages.Where(u => u.Operand == "\"Simulation_DB\".Simulation").ToList();
            Assert.True(reads.Count > 10);
            Assert.All(reads, u => Assert.Equal("R", u.Access));
            Assert.Contains(reads, u => u.Context == "Contact (NC)");
        }

        [Fact]
        public void Box_pins_timer_instances_and_flip_flops_are_classified()
        {
            var usages = CrossReference.FromBlock(Fixture("MotorSoftstart"));
            Assert.Contains(usages, u => u.Operand == "#Timers.CircuitProtection" && u.Access == "Call" && u.Context == "TON (instance)");
            Assert.Contains(usages, u => u.Operand == "\"HMI_Settings_DB\".AlarmDelays.Protection" && u.Access == "R" && u.Context == "TON.PT");
            Assert.Contains(usages, u => u.Operand == "#FQ_AlarmCircuitProtection" && u.Access == "W" && u.Context == "RS");

            var counter = CrossReference.FromBlock(Fixture("TIME_COUNTER_FB"));
            Assert.Contains(counter, u => u.Operand == "#FIQ_TIMER.S" && u.Access == "RW" && u.Context == "INC");
            Assert.Contains(counter, u => u.Operand == "#FIQ_TIMER.S" && u.Access == "W" && u.Context == "MOVE.OUT1");
            Assert.Contains(counter, u => u.Operand == "#E1" && u.Access == "RW" && u.Context == "P contact.BIT");
            Assert.DoesNotContain(counter, u => u.Operand == "0" || u.Operand == "60"); // constants are not operands
        }

        [Fact]
        public void Block_calls_record_parameters_and_instance()
        {
            var usages = CrossReference.FromBlock(Fixture("Inputs_FB"));
            Assert.Contains(usages, u => u.Operand == "#TankLevel[1]" && u.Access == "Call" && u.Context == "AnalogInput (instance)");
            Assert.Contains(usages, u => u.Operand == "\"InputValues_DB\".TankLevel[1]" && u.Access == "W" && u.Context == "AnalogInput.processValue");
            Assert.Contains(usages, u => u.Operand == "\"AI_TankLevel1\"" && u.Access == "R" && u.Context == "AnalogInput.analogValue");
            Assert.Contains(usages, u => u.Operand == "\"AnalogInput\"" && u.Access == "Call" && u.Context == "call of FB");
        }

        [Fact]
        public void Scl_networks_and_sources_give_lines_and_access()
        {
            var alarms = CrossReference.FromBlock(Fixture("AlarmsContainer"));
            var scl = alarms.Where(u => u.Context == "SCL").ToList();
            Assert.Contains(scl, u => u.Operand == "#tempBool" && u.Access == "W" && u.Network == 3 && u.Line > 0);
            Assert.Contains(scl, u => u.Operand == "\"InputValues_DB\".InputsDigital.Reset" && u.Access == "R");

            const string source = @"FUNCTION_BLOCK ""Motor""
VERSION : 0.1
   VAR_INPUT
      Start : Bool;   // ""NotAnOperand""
   END_VAR
BEGIN
   // ""Commented"" := TRUE;
   IF #Start AND NOT ""Alarms"".Active THEN
      #Running := TRUE;
   END_IF;
   ""Timer_DB"".T1(IN := #Running, PT := T#5S, Q => ""Out"".Done);
   %MW10 := 'text with ""quotes""';
END_FUNCTION_BLOCK
";
            var usages = CrossReference.FromSource(source, "Motor", "FB");
            Assert.Equal(new[] { "#Start", "\"Alarms\".Active", "#Running", "\"Timer_DB\".T1", "#Running", "\"Out\".Done", "%MW10" }, usages.Select(u => u.Operand));
            Assert.Equal(new[] { "R", "R", "W", "Call", "R", "W", "W" }, usages.Select(u => u.Access));
            Assert.Equal(9, usages[2].Line);
        }

        [Fact]
        public void Scl_names_with_spaces_and_umlauts_are_whole_operands()
        {
            // seen on V20 (ZZ_Größe.Test 1): #"mit Leerzeichen" was listed as the global "mit Leerzeichen"
            var source = "FUNCTION_BLOCK \"ZZ_Größe.Test 1\"\nBEGIN\n" +
                         "   IF #\"mit Leerzeichen\" AND #Ölstand.Über THEN\n" +
                         "      #Maß := \"ZZ_Größe.Test 1_DB\".Länge;\n" +
                         "   END_IF;\nEND_FUNCTION_BLOCK\n";
            var usages = CrossReference.FromSource(source, "ZZ_Größe.Test 1", "FB");
            Assert.Equal(new[] { "#\"mit Leerzeichen\"", "#Ölstand.Über", "#Maß", "\"ZZ_Größe.Test 1_DB\".Länge" }, usages.Select(u => u.Operand));
            Assert.Equal(new[] { "R", "R", "W", "R" }, usages.Select(u => u.Access));
            Assert.Single(CrossReference.Search(usages, "#\"mit Leerzeichen\"", contains: false));
            Assert.Single(CrossReference.Search(usages, "#mit Leerzeichen", contains: false));
            Assert.DoesNotContain(CrossReference.Search(usages, "\"mit Leerzeichen\"", contains: false), u => !u.Operand.StartsWith("#"));
        }


        [Fact]
        public void Operands_used_as_array_indexes_are_reads_of_their_own()
        {
            // seen on V20: searching "ZZ_Data" missed "ZZ_Data".lastResult inside "ZZ_Nested".items["ZZ_Data".lastResult].en
            var source = "FUNCTION \"Idx\" : Void\nVERSION : 0.1\nBEGIN\n" +
                         "  \"Nested\".items[\"Data\".last].en := #flags[#i, #j];\n" +
                         "  #x := \"Grid\".cells[\"Map\".rows[#k]].v;\n" +
                         "END_FUNCTION\n";
            var usages = CrossReference.WithIndexOperands(CrossReference.FromSource(source, "Idx", "FC"));

            var data = Assert.Single(CrossReference.Search(usages, "Data", contains: false));
            Assert.Equal("\"Data\".last", data.Operand);
            Assert.Equal("R", data.Access);
            Assert.Equal(4, data.Line);
            Assert.StartsWith("index of \"Nested\".items", data.Context);
            Assert.Single(CrossReference.Search(usages, "#i", contains: false));
            Assert.Single(CrossReference.Search(usages, "#j", contains: false));
            Assert.Single(CrossReference.Search(usages, "#k", contains: false));                // nested: an index of an index
            Assert.Single(CrossReference.Search(usages, "Map", contains: false));
            Assert.Single(CrossReference.Search(usages, "Nested", contains: false));            // the outer operand once, as before

            var again = CrossReference.WithIndexOperands(usages);                                 // idempotent
            Assert.Equal(usages.Count, again.Count);
        }
        [Fact]
        public void Search_matches_whole_operands_and_their_members()
        {
            var usages = CrossReference.FromBlock(Fixture("Inputs_FB"));
            var db = CrossReference.Search(usages, "Simulation_DB", contains: false);
            Assert.Contains(db, u => u.Operand == "\"Simulation_DB\".Simulation");
            Assert.Contains(db, u => u.Operand == "\"Simulation_DB\".DigitalInputs.EmergencyStop");
            Assert.DoesNotContain(db, u => u.Operand.Contains("InputValues_DB"));

            Assert.NotEmpty(CrossReference.Search(usages, "emergencystop"));              // contains, case-insensitive
            Assert.Empty(CrossReference.Search(usages, "emergencystop", contains: false)); // not a whole operand
            var exact = CrossReference.Search(usages, "\"DI_EmergencyStop\"");
            Assert.Equal("\"DI_EmergencyStop\"", exact.First().Operand);                    // exact matches first
        }
    }
}
