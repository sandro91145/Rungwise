using System;
using System.Linq;
using TiaMcpBridge.Viewer;
using Xunit;

namespace TiaMcpBridge.Tests
{
    public class StlCrossReferenceTests
    {
        const string English = @"FUNCTION_BLOCK ""Conveyor""
TITLE = Conveyor in STL
VERSION : 0.1
   VAR_INPUT
      Start : Bool;   // ""NotUsed""
   END_VAR
BEGIN
NETWORK
TITLE = Run latch
      A     #Start;
      O     ""Conveyor_DB"".Running;
      AN    ""Motor M1"";
      AN    I 0.1;            // stop button, classic notation
      =     ""Conveyor_DB"".Running;
      S     %M10.0;
      R     ""Alarms"".Jam;
      FP    #EdgeMemory;
      JC    M001;
NETWORK
TITLE = Speed
M001: L     %IW64;
      T     ""Conveyor_DB"".Speed;
      L     ""Conveyor_DB"".Speed;
      T     QW 4;
      CALL  ""Motor_FB"" , ""Motor_IDB""
      (  Start := ""Conveyor_DB"".Running ,
         Done  := #Done
      );
END_FUNCTION_BLOCK
";

        [Fact]
        public void English_stl_reads_writes_calls_and_networks()
        {
            var u = CrossReference.FromStl(English, "Conveyor", "FB");
            string Access(string operand, int index = 0) => u.Where(x => x.Operand == operand).ElementAt(index).Access;

            Assert.Equal("R", Access("#Start"));
            Assert.Equal("R", Access("\"Conveyor_DB\".Running"));          // O
            Assert.Equal("W", Access("\"Conveyor_DB\".Running", 1));       // =
            Assert.Equal("R", Access("\"Motor M1\""));
            Assert.DoesNotContain(u, x => x.Operand == "%M1");             // not an address inside a symbol
            Assert.Equal("R", Access("%I0.1"));                            // "I 0.1" without %
            Assert.Equal("W", Access("%M10.0"));                           // S
            Assert.Equal("W", Access("\"Alarms\".Jam"));                   // R
            Assert.Equal("RW", Access("#EdgeMemory"));                     // FP
            Assert.DoesNotContain(u, x => x.Operand.Contains("M001"));     // jump label
            Assert.Equal("R", Access("%IW64"));
            Assert.Equal("W", Access("\"Conveyor_DB\".Speed"));            // T
            Assert.Equal("W", Access("%QW4"));                             // T QW 4
            Assert.Equal("Call", Access("\"Motor_FB\""));
            Assert.Equal("Call", Access("\"Motor_IDB\""));
            Assert.Equal("Param", Access("\"Conveyor_DB\".Running", 2));
            Assert.Equal("Param", Access("#Done"));
            Assert.DoesNotContain(u, x => x.Operand == "\"NotUsed\"" || x.Operand == "\"Conveyor\""); // comment, block name

            var speed = u.First(x => x.Operand == "%IW64");
            Assert.Equal(2, speed.Network);
            Assert.Equal("Speed", speed.NetworkTitle);
            Assert.Equal(1, u.First(x => x.Operand == "#Start").Network);
            Assert.Equal("STL =", u.First(x => x.Access == "W").Context);
        }

        [Fact]
        public void German_mnemonics_and_areas_are_understood()
        {
            const string german = @"BEGIN
NETWORK
      U     E 0.0;
      UN    A 4.1;
      =     A 4.0;
      L     EW 64;
      T     AW 2;
      SPB   ende;
";
            var u = CrossReference.FromStl(german, "Deutsch", "FC");
            Assert.Equal(new[] { "%I0.0", "%Q4.1", "%Q4.0", "%IW64", "%QW2" }, u.Select(x => x.Operand));
            Assert.Equal(new[] { "R", "R", "W", "R", "W" }, u.Select(x => x.Access));
        }

        [Fact]
        public void Address_queries_match_any_notation()
        {
            var u = CrossReference.FromStl("BEGIN\nNETWORK\n      A     E 0.0;\n      =     %Q4.0;\n", "X", "FC");
            Assert.Single(CrossReference.Search(u, "%I0.0", contains: false));
            Assert.Single(CrossReference.Search(u, "I0.0", contains: false));
            Assert.Single(CrossReference.Search(u, "E 0.0", contains: false));
            Assert.Single(CrossReference.Search(u, "A 4.0", contains: false)); // German output
            Assert.Equal("%I0.0", CrossReference.AbsoluteAddress("e0.0"));
            Assert.Equal("%QW4", CrossReference.AbsoluteAddress("AW 4"));
            Assert.Equal("%DBX2.1", CrossReference.AbsoluteAddress("DBX 2.1"));
            Assert.Null(CrossReference.AbsoluteAddress("Motor"));
        }

        [Fact]
        public void Stl_networks_inside_lad_blocks_use_the_stl_rules()
        {
            var block = new BlockDocument { Name = "Mixed", BlockType = "FB", Language = "LAD" };
            block.Networks.Add(new Network { Index = 4, Title = "STL part", Language = "STL", Text = "A \"In\"\n= \"Out\"\n" });
            var u = CrossReference.FromBlock(block);
            Assert.Equal(new[] { ("\"In\"", "R"), ("\"Out\"", "W") }, u.Select(x => (x.Operand, x.Access)));
            Assert.All(u, x => Assert.Equal(4, x.Network));
        }

        [Fact]
        public void The_pointer_of_an_indirect_address_is_read_whatever_the_instruction_writes()
        {
            // seen on V20 (ZZ_Stl_Ind): T MW [#ptr] and = M [#ptr] reported #ptr as written
            const string net = "L     MW [#ptr]\nT     MW [#ptr]\n=     M [#ptr]\nOPN   DB [#dbNo]\nT     DBW [AR1, P#0.0]\nT     #arr[#i]\n";
            var u = CrossReference.FromStl(net, "ZZ_Stl_Ind", "FC", hasHeader: false);
            Assert.All(u.Where(x => x.Operand == "#ptr" || x.Operand == "#dbNo"), x => Assert.Equal("R", x.Access));
            Assert.Equal(3, u.Count(x => x.Operand == "#ptr"));
            Assert.Equal("W", u.Single(x => x.Operand == "#arr[#i]").Access);       // an array element is written as before
            Assert.Contains(u, x => x.Operand == "#ptr" && x.Context == "STL T, pointer");
        }

        [Fact]
        public void A_query_with_hash_finds_only_locals()
        {
            var u = new[]
            {
                new Usage { Operand = "#ptr", Block = "A" },
                new Usage { Operand = "\"DB_Ghost\".pTrigReset", Block = "B" },
                new Usage { Operand = "#VB.emptrySection", Block = "C" },
            };
            Assert.Equal(new[] { "#ptr", "#VB.emptrySection" }, CrossReference.Search(u, "#ptr").Select(x => x.Operand).OrderBy(x => x));
            Assert.Equal(3, CrossReference.Search(u, "ptr").Count);                    // without # it stays as broad as before
        }

        // the shape of an STL network inside a V20 FBD export (cut down, names made up)
        const string StlInFbd = @"<?xml version=""1.0"" encoding=""utf-8""?>
<Document><SW.Blocks.FB ID=""0""><AttributeList><Name>Mixed_FB</Name><ProgrammingLanguage>FBD</ProgrammingLanguage></AttributeList><ObjectList>
<SW.Blocks.CompileUnit ID=""1"" CompositionName=""CompileUnits""><AttributeList><NetworkSource>
<StatementList xmlns=""http://www.siemens.com/automation/Openness/SW/NetworkSource/StatementList/v5"">
  <StlStatement UId=""21""><LineComment><Text> Group message</Text></LineComment><StlToken Text=""COMMENT"" /></StlStatement>
  <StlStatement UId=""22""><StlToken Text=""A_BRACK"" /></StlStatement>
  <StlStatement UId=""23""><StlToken Text=""O"" /><Access Scope=""LocalVariable""><Symbol><Component Name=""Tmp"" /><Component Name=""msg1"" /></Symbol></Access></StlStatement>
  <StlStatement UId=""24""><StlToken Text=""BRACKET"" /></StlStatement>
  <StlStatement UId=""25""><StlToken Text=""Assign"" /><Access Scope=""LocalVariable""><Symbol><Component Name=""fault"" /></Symbol></Access></StlStatement>
  <StlStatement UId=""26""><StlToken Text=""EMPTY_LINE"" /></StlStatement>
  <StlStatement UId=""27""><LabelDeclaration><Label Name=""M1"" /></LabelDeclaration><StlToken Text=""L"" /><Access Scope=""LocalVariable""><Symbol><Component Name=""count"" /></Symbol></Access></StlStatement>
  <StlStatement UId=""28""><StlToken Text=""EQ_I"" /></StlStatement>
  <StlStatement UId=""29""><StlToken Text=""CALL"" /><Access Scope=""Call""><Instruction Name=""MOVE""><Parameter Name=""IN""><Access Scope=""LocalVariable""><Symbol><Component Name=""StM"" /></Symbol></Access></Parameter><Parameter Name=""OUT""><Access Scope=""GlobalVariable""><Symbol><Component Name=""Status_DB"" /><Component Name=""StM"" /></Symbol></Access></Parameter></Instruction></Access></StlStatement>
</StatementList></NetworkSource><ProgrammingLanguage>STL</ProgrammingLanguage></AttributeList></SW.Blocks.CompileUnit>
</ObjectList></SW.Blocks.FB></Document>";

        [Fact]
        public void A_bit_of_a_word_read_from_an_export_names_the_bit_in_every_language()
        {
            // two real exports (V20), 2026-12-22: "AN #mask.%X0" in TIA Portal was "AN #mask" here, 1,091 times
            var bit = SimaticMl.Parse(StlInFbd.Replace(@"<Component Name=""fault"" />", @"<Component Name=""state"" SliceAccessModifier=""x3"" />"));
            Assert.Contains("\n= #state.%X3\n", bit.Networks.Single().Text.Replace("\r", ""));
            Assert.Equal("W", CrossReference.FromBlock(bit).Single(u => u.Operand == "#state.%X3").Access);
            Assert.Single(CrossReference.Search(CrossReference.FromBlock(bit), "#state"));               // the word finds its bits
            string Text(string access) => SimaticMl.OperandText(System.Xml.Linq.XElement.Parse(access));
            Assert.Equal("\"Line\".flags.%B1", Text(@"<Access Scope=""GlobalVariable""><Symbol><Component Name=""Line"" /><Component Name=""flags"" SliceAccessModifier=""b1"" /></Symbol></Access>"));
            Assert.Equal("#words[2].%X15", Text(@"<Access Scope=""LocalVariable""><Symbol><Component Name=""words"" AccessModifier=""Array"" SliceAccessModifier=""x15""><Access Scope=""LiteralConstant""><Constant><ConstantValue>2</ConstantValue></Constant></Access></Component></Symbol></Access>"));
        }

        [Fact]
        public void Comments_behind_stl_instructions_and_what_a_call_compares_are_shown_and_are_no_operands()
        {
            // two real exports (V20), 2026-12-22: a comment behind an instruction lies inside its operand, and 2,394 were not shown;
            // T_COMP with relation GT and with LT read the same
            var xml = StlInFbd
                .Replace(@"<Component Name=""msg1"" /></Symbol>", @"<Component Name=""msg1"" /></Symbol><LineComment><Text> from the gate</Text></LineComment>")
                .Replace(@"<Instruction Name=""MOVE"">", @"<Instruction Name=""T_COMP""><Token Text="","" /><LineComment><Text> too late?</Text></LineComment>" +
                         @"<TemplateValue Name=""date_type"" Type=""Type"">DTL</TemplateValue><TemplateValue Name=""relation"" Type=""Operation"">GT</TemplateValue>" +
                         @"<TemplateValue Name=""card"" Type=""Cardinality"">2</TemplateValue>")
                .Replace(@"<Component Name=""StM"" /></Symbol></Access></Parameter><Parameter", @"<Component Name=""StM"" /></Symbol></Access><LineComment><Text> now</Text></LineComment></Parameter><Parameter");
            var block = SimaticMl.Parse(xml);
            var text = block.Networks.Single().Text.Replace("\r", "");
            Assert.Contains("\nO #Tmp.msg1 // from the gate\n", text);
            Assert.EndsWith("\nCALL T_COMP // too late?\n(  date_type := DTL ,\n   relation := GT ,\n   IN := #StM , // now\n   OUT := \"Status_DB\".StM\n)", text);
            // the same uses as without them
            string Uses(string of) => string.Join("; ", CrossReference.FromBlock(SimaticMl.Parse(of)).Select(u => u.Operand + " " + u.Access));
            Assert.Equal(Uses(StlInFbd), Uses(xml));
        }

        [Fact]
        public void Stl_networks_in_an_export_read_as_stl_and_assignments_are_writes()
        {
            // seen on V20: "= #faultExt" in the STL networks of library FBD blocks was listed as a read ("STL ASSIGN"),
            // and the viewer showed Assign, EMPTY_LINE and "CALL MOVEIN#StMOUT#..."
            var block = SimaticMl.Parse(StlInFbd);
            var text = block.Networks.Single().Text.Replace("\r", "");
            Assert.Equal("// Group message\nA(\nO #Tmp.msg1\n)\n= #fault\n\nM1: L #count\n==I\nCALL MOVE\n(  IN := #StM ,\n   OUT := \"Status_DB\".StM\n)", text);
            var u = CrossReference.FromBlock(block);
            Assert.Equal("W", u.Single(x => x.Operand == "#fault").Access);
            Assert.Equal("R", u.Single(x => x.Operand == "#Tmp.msg1").Access);
            Assert.Contains(u, x => x.Operand == "\"Status_DB\".StM");
            Assert.DoesNotContain(u, x => x.Operand.Contains("EMPTY") || x.Operand.Contains("Assign"));
        }

        [Theory]
        [InlineData("Assign", "=")]
        [InlineData("A_BRACK", "A(")]
        [InlineData("ON_BRACK", "ON(")]
        [InlineData("BRACKET", ")")]
        [InlineData("GE_I", ">=I")]
        [InlineData("NE_R", "<>R")]
        [InlineData("MUL_R", "*R")]
        [InlineData("NOP_0", "NOP 0")]
        [InlineData("L_DINO", "L DINO")]
        [InlineData("MOD_D", "MOD")]
        [InlineData("JCN", "JCN")]
        [InlineData("Rise", "FP")]
        [InlineData("Fall", "FN")]
        [InlineData("NEG", "NOT")]
        [InlineData("INV_I", "INVI")]
        [InlineData("NEG_R", "NEGR")]
        [InlineData("ABS_R", "ABS")]
        [InlineData("RND_P", "RND+")]
        [InlineData("OnDelay", "SD")]
        [InlineData("LAR2_ACCU1", "LAR2")]
        [InlineData("OPEN_DI", "OPN DI")]
        [InlineData("SRSW", "SSI")]
        [InlineData("SRSD", "SSD")]
        [InlineData("CAC", "TAK")]
        public void Exported_stl_token_names_become_mnemonics(string token, string mnemonic) =>
            Assert.Equal(mnemonic, SimaticMl.StlMnemonic(token));

        [Fact]
        public void Every_stl_token_of_TIA_Portals_export_schema_has_a_mnemonic_an_engineer_knows()
        {
            // the names TIA Portal V20 lists in SW.PlcBlocks.STL_v4.xsd; PSEUDO, MOVE and MOVE_BLOCK are no STL instructions
            var tokens = ("A AN O ON X XN S R Assign Rise Fall L T LAR1 LAR2 TAR1 TAR2 Extend Free LC OffDelay Retentive OnDelay Pulse CD CU CALL CC UC OPEN_DB OPEN_DI " +
                "LT_I LT_R LT_D LE_I LE_R LE_D EQ_I EQ_R EQ_D GE_I GE_R GE_D GT_I GT_R GT_D NE_I NE_R NE_D JU JC JO JZ JP JM JN JCN JCB JNB JBI JNBI JOS JUN JMZ JPZ LOOP JL " +
                "ADD SLD SLW SRD SRW SRSD SRSW RLD RRD BLD ADDAR1 ADDAR2 INC DEC AW OW XW AD OD XD A_BRACK AN_BRACK O_BRACK ON_BRACK X_BRACK XN_BRACK INV_I NEG_I INV_D NEG_D NEG_R " +
                "ABS_R SQRT SQR LN EXP SIN ASIN COS ACOS TAN ATAN RLDA RRDA BTI ITB BTD DTB DTR RND RND_M RND_P TRUNC ITD CAW CAD TAR1_ACCU1 TAR2_ACCU1 ADD_I SUB_I MUL_I DIV_I " +
                "ADD_D SUB_D MUL_D DIV_D MOD_D L_DBLG L_DILG L_DBNO L_DINO ADD_R SUB_R MUL_R DIV_R CAC LEAVE PUSH POP SET NEG CLR BEC BRACKET SAVE NOP_0 NOP_1 MCR_BRACK BRACK_MCR " +
                "MCRA MCRD ENT LAR1_ACCU1 LAR1_AR2 LAR2_ACCU1 TAR1_AR2 CAR CDB COMMENT EMPTY_LINE BE BEU").Split(' ');
            Assert.Equal(169, tokens.Length);
            Assert.DoesNotContain(tokens, t => SimaticMl.StlMnemonic(t).Any(c => c == '_' || char.IsLower(c)));
        }

        [Fact]
        public void An_edge_and_an_address_register_in_an_exported_stl_network_write_their_memory()
        {
            string Line(string token, string local) => "<StlStatement><StlToken Text=\"" + token + "\" /><Access Scope=\"LocalVariable\"><Symbol><Component Name=\"" + local + "\" /></Symbol></Access></StlStatement>";
            var start = StlInFbd.IndexOf("  <StlStatement UId=\"21\">", StringComparison.Ordinal);
            var block = SimaticMl.Parse(StlInFbd.Substring(0, start) + Line("A", "start") + Line("Rise", "edgeMemory") + "<StlStatement><StlToken Text=\"NEG\" /></StlStatement>" +
                                        Line("Assign", "pulse") + Line("TAR1", "pointer") + Line("LAR1", "source") + StlInFbd.Substring(StlInFbd.IndexOf("</StatementList>", StringComparison.Ordinal)));
            Assert.Equal("A #start\nFP #edgeMemory\nNOT\n= #pulse\nTAR1 #pointer\nLAR1 #source", block.Networks.Single().Text.Replace("\r", "").Trim());
            Assert.Equal(new[] { "#start R", "#edgeMemory RW", "#pulse W", "#pointer W", "#source R" }, CrossReference.FromBlock(block).Select(u => u.Operand + " " + u.Access));
        }
    }
}
