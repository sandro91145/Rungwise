using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TiaMcpBridge.Offline;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>offline_sequence_table (backlog item 54): a GRAPH sequence as a table, with branches, jumps and what always runs.</summary>
    public class OfflineSequenceTests : IDisposable
    {
        readonly string dir = Path.Combine(Path.GetTempPath(), "tia-mcp-tests", Guid.NewGuid().ToString("N"));

        public void Dispose() { try { Directory.Delete(dir, true); } catch { } }

        void Save(string folder, string name, string inner)
        {
            var at = Path.Combine(dir, "PLC_1", folder);
            Directory.CreateDirectory(at);
            File.WriteAllText(Path.Combine(at, name + ".xml"), "<?xml version=\"1.0\" encoding=\"utf-8\"?><Document><Engineering version=\"V20\" />" + inner + "</Document>");
        }

        static string Access(int id, string scope, params string[] names) =>
            "<Access Scope=\"" + scope + "\" UId=\"" + id + "\"><Symbol>" + string.Concat(names.Select(n => "<Component Name=\"" + n + "\" />")) + "</Symbol></Access>";

        /// <summary>All operands in one AND box, or with nothing the power rail, on the coil.</summary>
        static string Net(string coil, params string[][] operands)
        {
            var parts = string.Concat(operands.Select((o, i) => Access(100 + i, o[0].StartsWith("#") ? "LocalVariable" : "GlobalVariable", o.Select(n => n.TrimStart('#')).ToArray())));
            var wires = operands.Length == 0 ? "<Wire UId=\"50\"><Powerrail /><NameCon UId=\"30\" Name=\"in\" /></Wire>"
                : string.Concat(operands.Select((o, i) => "<Wire UId=\"" + (60 + i) + "\"><IdentCon UId=\"" + (100 + i) + "\" /><NameCon UId=\"20\" Name=\"in" + (i + 1) + "\" /></Wire>")) +
                  "<Wire UId=\"51\"><NameCon UId=\"20\" Name=\"out\" /><NameCon UId=\"30\" Name=\"in\" /></Wire>";
            return "<FlgNet><Parts>" + parts + (operands.Length == 0 ? "" : "<Part Name=\"A\" UId=\"20\"><TemplateValue Name=\"Card\" Type=\"Cardinality\">" + operands.Length + "</TemplateValue></Part>") +
                   "<Part Name=\"" + coil + "\" UId=\"30\" /></Parts><Wires>" + wires + "</Wires></FlgNet>";
        }

        static string Step(int number, string name, string actions = "", string more = "") =>
            "<Step Number=\"" + number + "\" Init=\"" + (number == 1 ? "true" : "false") + "\" Name=\"" + name + "\" MaximumStepTime=\"T#" + number + "S\" WarningTime=\"T#500MS\"><Actions>" + actions + "<Action /></Actions>" + more + "</Step>";
        static string Action(string qualifier, string text, string more = "") => "<Action Qualifier=\"" + qualifier + "\"" + more + "><Token Text=\"" + text.Replace("\"", "&quot;") + "\" /></Action>";
        static string Transition(int number, string name, params string[][] operands) => "<Transition Number=\"" + number + "\" Name=\"" + name + "\" ProgrammingLanguage=\"FBD\">" + Net("TrCoil", operands) + "</Transition>";

        /// <summary>"S1&gt;T1", "B1.0&gt;T2", "T5&gt;S1!" (a jump).</summary>
        static string Links(string links) => string.Concat(links.Split(' ').Select(l =>
        {
            string Node(string n, string port)
            {
                var p = n.Substring(1).Split('.');
                return n == "END" ? "<EndConnection />" : n[0] == 'S' ? "<StepRef Number=\"" + p[0] + "\" />" : n[0] == 'T' ? "<TransitionRef Number=\"" + p[0] + "\" />" : "<BranchRef Number=\"" + p[0] + "\" " + port + "=\"" + (p.Length > 1 ? p[1] : "0") + "\" />";
            }
            var ends = l.TrimEnd('!').Split('>');
            return "<Connection><NodeFrom>" + Node(ends[0], "Out") + "</NodeFrom><NodeTo>" + Node(ends[1], "In") + "</NodeTo><LinkType>" + (l.EndsWith("!") ? "Jump" : "Direct") + "</LinkType></Connection>";
        }));

        void Graph(string folder, string name, string steps, string transitions, string branches, string links, string pre = "", string post = "", string members = "") => Save(folder, name,
            "<SW.Blocks.FB ID=\"0\"><AttributeList><Interface><Sections xmlns=\"http://www.siemens.com/automation/Openness/SW/Interface/v5\"><Section Name=\"Static\">" + members + "</Section></Sections></Interface><Name>" + name + "</Name><Number>5</Number><ProgrammingLanguage>GRAPH</ProgrammingLanguage></AttributeList>" +
            "<ObjectList><SW.Blocks.CompileUnit ID=\"1\" CompositionName=\"CompileUnits\"><AttributeList><NetworkSource><Graph xmlns=\"http://www.siemens.com/automation/Openness/SW/NetworkSource/Graph/v5\"><PreOperations>" + pre + "</PreOperations><Sequence><Steps>" + steps +
            "</Steps><Transitions>" + transitions + "</Transitions><Branches>" + branches + "</Branches><Connections>" + Links(links) + "</Connections></Sequence><PostOperations>" + post + "</PostOperations></Graph></NetworkSource><ProgrammingLanguage>GRAPH</ProgrammingLanguage></AttributeList></SW.Blocks.CompileUnit></ObjectList></SW.Blocks.FB>");

        void Tags(params (string name, string address, string comment)[] tags)
        {
            var id = 1;
            Save("PLC tags", "Inputs", "<SW.Tags.PlcTagTable ID=\"0\"><AttributeList><Name>Inputs</Name></AttributeList><ObjectList>" + string.Concat(tags.Select(t =>
                "<SW.Tags.PlcTag ID=\"" + id++ + "\" CompositionName=\"Tags\"><AttributeList><DataTypeName>Bool</DataTypeName><LogicalAddress>" + t.address + "</LogicalAddress><Name>" + t.name + "</Name></AttributeList><ObjectList><MultilingualText ID=\"" + id++ + "\" CompositionName=\"Comment\"><ObjectList>" +
                "<MultilingualTextItem ID=\"" + id++ + "\" CompositionName=\"Items\"><AttributeList><Culture>de-DE</Culture><Text>" + t.comment + "</Text></AttributeList></MultilingualTextItem></ObjectList></MultilingualText></ObjectList></SW.Tags.PlcTag>")) + "</ObjectList></SW.Tags.PlcTagTable>");
        }

        Dictionary<string, object> Ask(string name, string? file = null, bool overwrite = false, bool full = true) { OfflineExports.Open(dir); return OfflineExports.SequenceTable(dir, null, name, file, overwrite, full); }
        List<string> Lines(string name, bool full = true) => ((string)Ask(name, full: full)["table"]).Split('\n').ToList();
        static string[] Cells(List<string> lines, string start) => lines.Single(l => l.StartsWith("| " + start, StringComparison.Ordinal)).Trim('|', ' ').Split(new[] { " | " }, StringSplitOptions.None);

        void Station(string folder = "Program blocks/Station")
        {
            Tags(("BG1", "%I1.0", "Part there"), ("BG2", "%I1.1", "Gripper closed"), ("BG3", "%I1.2", "Gripper closed"));
            Graph(folder, "Seq",
                Step(1, "Home") + Step(2, "Choose", Action("N", "\"Valve\"") + Action("S", "\"Lamp\"", " Interlock=\"true\""), "<Supervisions><Supervision ProgrammingLanguage=\"FBD\">" + Net("SvCoil", new[] { "#Choose", "U" }, new[] { "Door" }) + "</Supervision></Supervisions><Interlocks><Interlock ProgrammingLanguage=\"FBD\">" + Net("IlCoil", new[] { "Safe" }) + "</Interlock></Interlocks>") +
                Step(3, "Left") + Step(4, "Right") + Step(5, "Both A") + Step(6, "Both B"),
                Transition(1, "Start", new[] { "BG1" }, new[] { "#ready" }) + Transition(2, "To left", new[] { "BG2" }) + Transition(3, "To right", new[] { "BG3" }) + Transition(4, "Left done") + Transition(5, "Split", new[] { "BG1" }) + Transition(6, "Join", new[] { "BG1" }),
                "<Branch Number=\"1\" Type=\"AltBegin\" Cardinality=\"2\" /><Branch Number=\"2\" Type=\"SimBegin\" Cardinality=\"2\" /><Branch Number=\"3\" Type=\"SimEnd\" Cardinality=\"2\" />",
                "S1>T1 T1>S2 S2>B1 B1.1>T3 B1.0>T2 T2>S3 T3>S4 S3>T4 T4>S1! S4>T5 T5>B2 B2.0>S5 B2.1>S6 S5>B3.0 S6>B3.1 B3>T6 T6>END",
                "<PermanentOperation ProgrammingLanguage=\"FBD\"><Title><MultiLanguageText Lang=\"en-US\">Mode</MultiLanguageText></Title><FlgNet><Parts>" + Access(21, "GlobalVariable", "BG1") + Access(22, "GlobalVariable", "Out") +
                "<Part Name=\"Coil\" UId=\"23\" /></Parts><Wires><Wire UId=\"1\"><IdentCon UId=\"21\" /><NameCon UId=\"23\" Name=\"in\" /></Wire><Wire UId=\"2\"><IdentCon UId=\"22\" /><NameCon UId=\"23\" Name=\"operand\" /></Wire></Wires></FlgNet></PermanentOperation>",
                "<PermanentOperation ProgrammingLanguage=\"FBD\"><Title><MultiLanguageText Lang=\"en-US\">Reset</MultiLanguageText></Title></PermanentOperation>",
                "<Member Name=\"ready\" Datatype=\"Bool\"><Comment><MultiLanguageText Lang=\"en-US\">Station is ready</MultiLanguageText></Comment></Member>");
        }

        [Fact]
        public void Each_way_out_of_a_step_has_its_own_line_from_left_to_right()
        {
            Station();
            var lines = Lines("Seq");
            var left = Cells(lines, "S2 'Choose' |");
            var right = Cells(lines, "S2 'Choose' (other way out)");
            Assert.StartsWith("Way 1 of 2: “Gripper closed” (\"BG2\")", left[3]);              // two tags with one comment: the names tell them apart
            Assert.Equal("T2 'To left' → S3 'Left'", left[4]);
            Assert.StartsWith("Way 2 of 2: “Gripper closed” (\"BG3\")", right[3]);
            Assert.Equal("T3 'To right' → S4 'Right'", right[4]);
            Assert.Equal("T4 'Left done' → S1 'Home' (jump)", Cells(lines, "S3 ")[4]);
            Assert.Equal("nothing, it goes on at once", Cells(lines, "S3 ")[3]);
            Assert.Contains("S3 'Left' by T4 (jump)", Cells(lines, "S1 ")[1]);
        }

        [Fact]
        public void Parallel_paths_are_named_where_they_begin_and_end()
        {
            Station();
            var lines = Lines("Seq");
            Assert.Equal("T5 'Split' → S5 'Both A' and S6 'Both B' (parallel paths, all at the same time)", Cells(lines, "S4 ")[4]);
            Assert.Equal("S4 'Right' by T5, at the same time as S6 'Both B'", Cells(lines, "S5 ")[1]);
            Assert.EndsWith("; and S6 'Both B' must be active too (parallel paths end here)", Cells(lines, "S5 ")[3]);
            Assert.Equal("T6 'Join' → the end of the sequence", Cells(lines, "S6 ")[4]);
        }

        [Fact]
        public void Actions_times_supervision_interlock_comments_and_what_always_runs_are_there()
        {
            Station();
            var lines = Lines("\"Seq\"");
            var step = Cells(lines, "S2 'Choose' |");
            Assert.Equal("on while active: \"Valve\"; sets, and it stays on: \"Lamp\" (only with the interlock)", step[2]);
            Assert.Equal("Error while [time in S2 'Choose' without disturbance] AND \"Door\"; Interlock fulfilled while \"Safe\"; Step time: at most T#2S, warning after T#500MS", step[5]);
            var first = Cells(lines, "S1 ");
            Assert.Equal("“Part there” AND “Station is ready”", first[3]);
            Assert.Equal("“Part there” = \"BG1\" %I1.0; “Station is ready” = #ready", first[6]);
            Assert.Equal("nothing, it only waits", first[2]);
            Assert.Contains("- Mode: \"Out\" on when “Part there”", lines);
            Assert.Contains("- Reset: empty", lines);
            Assert.True(lines.IndexOf("**Always, before the sequence**") < lines.IndexOf("**Always, after the sequence**"));
        }

        [Fact]
        public void A_long_one_needs_a_file_and_a_folder_gives_all_its_sequences()
        {
            Station();
            Graph("Program blocks/Station/Deep", "Long", string.Concat(Enumerable.Range(1, 40).Select(n => Step(n, "Step  " + n + " <b>"  .Replace("<", "&lt;").Replace(">", "&gt;"), Action("N", "#text := 'a   b'")))),
                  string.Concat(Enumerable.Range(1, 39).Select(n => Transition(n, "T" + n))), "", string.Join(" ", Enumerable.Range(1, 39).Select(n => "S" + n + ">T" + n + " T" + n + ">S" + (n + 1))));
            var error = Assert.Throws<UserError>(() => Ask("Long"));
            Assert.Contains("Long has 40 steps", error.Message);
            Assert.Contains("too long for a table in the chat", error.Message);

            var html = Path.Combine(dir, "all.html");
            Assert.Equal(2, ((List<string>)Ask("Station", html)["sequences"]).Count);
            var page = File.ReadAllText(html);
            Assert.Contains("<h1>Seq</h1>", page);
            Assert.Contains("<h1>Long</h1>", page);
            Assert.DoesNotContain("<b>", page);
            Assert.Contains("while active: #text := &#39;a   b&#39;", page);
            Assert.Contains("no transition follows: once active it stays active", page);
            Assert.Throws<UserError>(() => Ask("Long", html));                                   // there already
            Assert.Throws<UserError>(() => Ask("Long", Path.Combine(dir, "all.txt")));

            var csv = Path.Combine(dir, "long.csv");
            Ask("Long", csv);
            var rows = File.ReadAllLines(csv);
            Assert.Equal(41, rows.Length);
            Assert.Contains("'a   b'", rows[1]);                                                  // blanks in a text constant are part of it
        }

        [Theory]
        [InlineData("\"a\" AND \"b\" AND NOT \"c\"", "\"a\" AND \"b\" AND NOT \"c\"")]
        [InlineData("\"a\" AND NOT \"b\" AND \"c\" AND \"d\" AND \"e\"", "\"a\" AND NOT \"b\" AND \"c\", + 2 more")]
        [InlineData("\"a\" OR \"b\" OR \"c\" OR \"d\" OR \"e\"", "one of 5 conditions")]
        [InlineData("(\"a\" AND \"b\") OR (\"c\" AND \"d\")", "one of 2 conditions with 4 signals")]
        [InlineData("\"a\" AND \"b\" OR \"c\" AND \"d\"", "one of 2 conditions with 4 signals")]
        [InlineData("((\"a\" AND \"b\") OR \"c\") OR \"d\"", "one of 3 conditions with 4 signals")]
        [InlineData("NOT (\"a\" OR \"b\" OR \"c\" OR \"d\")", "NOT (one of 4 conditions)")]
        [InlineData("NOT (\"a\" AND \"b\" AND \"c\" AND \"d\")", "NOT (all of 4 signals)")]
        [InlineData("NOT (\"a\" OR \"b\") AND \"c\" AND \"d\"", "NOT (\"a\" OR \"b\") AND \"c\", + 1 more")]
        [InlineData("(\"a\" OR \"b\" OR \"c\" OR \"d\") AND NOT \"e\"", "(one of 4 conditions) AND NOT \"e\"")]
        [InlineData("\"a\" AND \"b\" AND NOT (\"c\" OR \"d\") AND \"e\"", "\"a\" AND \"b\" AND NOT (one of 2 conditions), + 1 more")]
        [InlineData("\"a\" XOR \"b\" XOR \"c\" XOR \"d\"", "an odd number of 4 conditions")]
        [InlineData("“Door open AND (locked” AND \"x OR y\" AND [time in S2 'A AND B'] > T#5S", "“Door open AND (locked” AND \"x OR y\" AND [time in S2 'A AND B'] > T#5S")]
        [InlineData("\"a\" AND (\"b\" AND \"c\" AND \"d\" AND \"e\"", "\"a\" AND (\"b\" AND \"c\" AND \"d\" AND \"e\"")]     // brackets that do not match: not touched
        public void A_long_condition_is_shortened_without_changing_its_sense(string whole, string brief)
        {
            Assert.Equal(brief, OfflineWhyOff.Shorten(whole, out var cut));
            Assert.Equal(whole != brief, cut);
        }

        // [ ] is a group in brackets, | the next line
        [Theory]
        [InlineData("\"a\"", "\"a\"")]
        [InlineData("NOT \"a\"", "NOT \"a\"")]
        [InlineData("NOT (NOT \"a\")", "\"a\"")]
        [InlineData("\"a\" AND NOT \"b\" AND \"c\"", "&[\"a\", NOT \"b\", \"c\"]")]
        [InlineData("\"a\" OR \"b\"", "≥1[\"a\", \"b\"]")]
        [InlineData("\"a\" XOR \"b\"", "X[\"a\", \"b\"]")]
        [InlineData("\"a\" AND \"b\" OR \"c\"", "≥1[&[\"a\", \"b\"], \"c\"]")]
        [InlineData("\"a\" AND (\"b\" OR NOT \"c\")", "&[\"a\", ≥1[\"b\", NOT \"c\"]]")]
        [InlineData("NOT (\"a\" OR \"b\") AND \"c\"", "&[NOT ≥1[\"a\", \"b\"], \"c\"]")]
        [InlineData("NOT (\"a\" AND \"b\")", "NOT &[\"a\", \"b\"]")]
        [InlineData("\"a\" AND (\"b\" AND (\"c\" AND \"d\"))", "&[\"a\", \"b\", \"c\", \"d\"]")]
        [InlineData("\"a\" AND NOT (\"b\" AND \"c\")", "&[\"a\", NOT &[\"b\", \"c\"]]")]
        [InlineData("\"a\" AND (\"b\" OR (\"c\" AND \"d\"))", "&[\"a\", ≥1[\"b\", all of 2 signals]]")]
        [InlineData("\"a\" AND (\"b\" OR NOT (\"c\" OR \"d\" AND \"e\"))", "&[\"a\", ≥1[\"b\", NOT one of 2 conditions with 3 signals]]")]
        [InlineData("\"s1\" AND \"s2\" AND \"s3\" AND \"s4\" AND \"s5\" AND \"s6\" AND \"s7\" AND \"s8\" AND \"s9\" AND \"s10\"", "&[\"s1\", \"s2\", \"s3\", \"s4\", \"s5\", \"s6\", \"s7\", \"s8\", + 2]")]
        [InlineData("\"s1\" OR \"s2\" OR \"s3\" OR \"s4\" OR \"s5\" OR \"s6\" OR \"s7\" OR \"s8\" OR \"s9\"", "≥1[\"s1\", \"s2\", \"s3\", \"s4\", \"s5\", \"s6\", \"s7\", \"s8\", + 1]")]
        [InlineData("\"a\" AND (\"s1\" OR \"s2\" OR \"s3\" OR \"s4\" OR \"s5\" OR \"s6\" OR \"s7\" OR \"s8\" OR \"s9\" OR \"s10\")", "&[\"a\", ≥1[\"s1\", \"s2\", \"s3\", \"s4\", \"s5\", \"s6\", \"s7\", + 3]]")]
        [InlineData("\"s1\" AND \"s2\" AND \"s3\" AND \"s4\" AND \"s5\" AND \"s6\" AND \"s7\" AND (\"x\" OR \"y\" OR \"z\")", "&[\"s1\", \"s2\", \"s3\", \"s4\", \"s5\", \"s6\", \"s7\", one of 3 conditions]")]
        [InlineData("“x AND (y” >= 5 AND \"b\"", "&[“x AND (y” >= 5, \"b\"]")]
        [InlineData("\"a\" AND (\"b\" AND \"c\" OR \"d\" AND \"e\" OR \"f\" AND \"g\")", "&[\"a\", one of 3 conditions with 6 signals]")]
        public void In_the_drawing_a_condition_is_a_box_with_its_signals(string whole, string boxes)
        {
            string Said(Viewer.ConditionPart p) => (p.Not ? "NOT " : "") + (p.Box == null ? p.Text : p.Box + "[" + string.Join(", ", p.Parts.Select(Said)) + (p.More > 0 ? ", + " + p.More : "") + "]");
            Assert.Equal(boxes, Said(OfflineWhyOff.InBoxes(whole, out var cut)));
            Assert.Equal(boxes.Contains("+ ") || boxes.Contains(" of "), cut);
        }

        [Fact]
        public void The_short_table_has_three_columns_and_names_the_next_step_only_when_it_is_not_the_next_line()
        {
            Station();
            var lines = Lines("Seq", full: false);
            Assert.Contains("| Step | Does | Goes on when |", lines);
            Assert.Equal(new[] { "S1 Home", "waits", "“Part there” AND “Station is ready”" }, Cells(lines, "S1 "));
            Assert.Equal(new[] { "S2 Choose", "\"Valve\"; set \"Lamp\" (with interlock)", "“Gripper closed” (\"BG2\") → S3" }, Cells(lines, "S2 Choose"));      // one comment, two tags: the names
            Assert.Equal("“Gripper closed” (\"BG3\") → S4", Cells(lines, "S2, other way").Last());
            Assert.Equal("at once → S1 (jump)", Cells(lines, "S3 ").Last());
            Assert.Equal("“Part there” → S5 and S6 (parallel, at the same time)", Cells(lines, "S4 ").Last());
            Assert.Equal("“Part there”; and S6 active too (parallel paths end) → end", Cells(lines, "S5 ").Last());
            Assert.Contains("Not shown here: 1 step has a supervision, 1 step has an interlock, 2 permanent instructions, the step times. Ask for the full table (full=true).", lines);
            Assert.DoesNotContain(lines, l => l.Contains("Mode: ") || l.Contains("T#"));

            var csv = Path.Combine(dir, "short.csv");
            Ask("Seq", csv, full: false);
            var rows = File.ReadAllLines(csv);
            Assert.Equal(9, rows.Length);                                                          // the heads, 7 ways out, what is left out
            Assert.Contains("Not shown here: ", rows[8]);
            var html = Path.Combine(dir, "short.html");
            Ask("Seq", html, full: false);
            var page = File.ReadAllText(html);
            Assert.Contains("Not shown here: ", page);
            Assert.Contains("<svg ", page);                                                       // the sequence as it is drawn in the editor (item 64)
            Assert.DoesNotContain("<table", page);
            Assert.DoesNotContain("Mode: ", page);
        }

        [Fact]
        public void The_short_table_marks_every_cut_and_keeps_the_faults()
        {
            var never = "<Transition Number=\"2\" Name=\"T2\" ProgrammingLanguage=\"FBD\"><FlgNet><Parts><Part Name=\"TrCoil\" UId=\"30\" /></Parts><Wires><Wire UId=\"50\"><OpenCon UId=\"1\" /><NameCon UId=\"30\" Name=\"in\" /></Wire></Wires></FlgNet></Transition>";
            Graph("Program blocks", "Seq",
                Step(1, "Home", string.Concat(Enumerable.Range(1, 5).Select(n => Action(n == 2 ? "R" : "N", "\"Out" + n + "\"", n == 5 ? " Interlock=\"true\"" : "")))) + Step(2, "Stuck") + Step(3, "Dead end") + Step(4, "Lost"),
                Transition(1, "T1", Enumerable.Range(1, 7).Select(n => new[] { "In" + n }).ToArray()) + never + Transition(3, "T3"), "", "S1>T1 T1>S2 S2>T2 T2>S3 S4>T3 T3>S1!");
            var lines = Lines("Seq", full: false);
            Assert.Equal(new[] { "S1 Home", "\"Out1\"; reset \"Out2\"; \"Out3\"; + 2 more (1 with interlock)", "\"In1\" AND \"In2\" AND \"In3\", + 4 more" }, Cells(lines, "S1 "));
            Assert.Equal("never true: its input is open", Cells(lines, "S2 ").Last());
            Assert.Equal("never: no transition follows, once active it stays active", Cells(lines, "S3 ").Last());
            Assert.StartsWith("S4 Lost (never active: no transition leads to it)", Cells(lines, "S4 ")[0]);
            Assert.Contains("Not shown here: 1 condition is shortened, 1 step does more than is shown, the step times. Ask for the full table (full=true).", lines);
        }

        [Fact]
        public void A_signal_of_a_device_has_the_short_name_of_the_device_and_the_comment_of_the_signal()
        {
            // the owner, 2026-12-30: "some texts on the transitions have too much text like 'periphery stuff'"
            string Tag(string name, string type, string comment) => "<SW.Tags.PlcTag ID=\"1\" CompositionName=\"Tags\"><AttributeList><DataTypeName>" + type + "</DataTypeName><LogicalAddress>%I100.0</LogicalAddress><Name>" + name +
                "</Name></AttributeList><ObjectList><MultilingualText ID=\"2\" CompositionName=\"Comment\"><ObjectList><MultilingualTextItem ID=\"3\" CompositionName=\"Items\"><AttributeList><Culture>en-US</Culture><Text>" + comment +
                "</Text></AttributeList></MultilingualTextItem></ObjectList></MultilingualText></ObjectList></SW.Tags.PlcTag>";
            string Member(string name, string comment) => "<Member Name=\"" + name + "\" Datatype=\"Bool\"><Comment><MultiLanguageText Lang=\"en-US\">" + comment + "</MultiLanguageText></Comment></Member>";
            Save("PLC tags", "Robots", "<SW.Tags.PlcTagTable ID=\"0\"><AttributeList><Name>Robots</Name></AttributeList><ObjectList>" + Tag("Robot_1_PI_APPL", "&quot;UDT_Robot&quot;", "Periphery interface inputs of the application") +
                Tag("Robot_2_PI_APPL", "&quot;UDT_Robot&quot;", "Periphery interface inputs of the application") + "</ObjectList></SW.Tags.PlcTagTable>");
            Save("PLC data types", "UDT_Robot", "<SW.Types.PlcStruct ID=\"0\"><AttributeList><Interface><Sections xmlns=\"http://www.siemens.com/automation/Openness/SW/Interface/v5\"><Section Name=\"None\">" +
                Member("Q0121", "in position, take part 1") + string.Concat(Enumerable.Range(1, 5).Select(i => Member("X" + i, "!* Action variable"))) + "</Section></Sections></Interface><Name>UDT_Robot</Name></AttributeList></SW.Types.PlcStruct>");
            Graph("Program blocks", "Seq", Step(1, "Home") + Step(2, "Take"), Transition(1, "Go", new[] { "Robot_1_PI_APPL", "Q0121" }, new[] { "Robot_2_PI_APPL", "Q0121" }, new[] { "Robot_1_PI_APPL", "X3" }) + Transition(2, "End"), "", "S1>T1 T1>S2 S2>T2 T2>END");
            var brief = Lines("Seq", full: false).Single(l => l.Contains("in position"));
            Assert.Contains("“Robot_1: in position, take part 1” AND “Robot_2: in position, take part 1”", brief);
            Assert.DoesNotContain("Periphery", brief);
            Assert.DoesNotContain("Action variable", brief);                                                 // five members share it: the name says more
            Assert.Contains("\"Robot_1_PI_APPL\".X3", brief);
            Assert.Contains("“Periphery interface inputs of the application, in position, take part 1”", string.Join("\n", Lines("Seq")));      // the full table keeps the whole
        }

        [Fact]
        public void An_unknown_name_is_answered_with_the_sequences_there_are()
        {
            Station();
            Assert.Contains("The GRAPH blocks are: Seq.", Assert.Throws<UserError>(() => Ask("Sequence")).Message);
        }

        [Fact]
        public void A_block_that_only_SCL_inside_a_LAD_block_calls_as_its_own_member_has_a_caller()
        {
            // the members of a block were looked for one level too high: the call was missing in the call tree (bug 187)
            Save("Program blocks", "Pump", "<SW.Blocks.FB ID=\"0\"><AttributeList><Name>Pump</Name><Number>7</Number><ProgrammingLanguage>LAD</ProgrammingLanguage></AttributeList><ObjectList /></SW.Blocks.FB>");
            Save("Program blocks", "Station", "<SW.Blocks.FB ID=\"0\"><AttributeList><Interface><Sections xmlns=\"http://www.siemens.com/automation/Openness/SW/Interface/v5\"><Section Name=\"Static\"><Member Name=\"pump1\" Datatype=\"&quot;Pump&quot;\" /></Section></Sections></Interface>" +
                 "<Name>Station</Name><Number>8</Number><ProgrammingLanguage>LAD</ProgrammingLanguage></AttributeList><ObjectList><SW.Blocks.CompileUnit ID=\"1\" CompositionName=\"CompileUnits\"><AttributeList><NetworkSource><StructuredText xmlns=\"http://www.siemens.com/automation/Openness/SW/NetworkSource/StructuredText/v4\">" +
                 "<Access Scope=\"Call\" UId=\"21\"><CallInfo BlockType=\"FB\" UId=\"22\"><Instance Scope=\"LocalVariable\" UId=\"23\"><Component Name=\"pump1\" UId=\"24\" /></Instance><Token Text=\"(\" UId=\"25\" /><Token Text=\")\" UId=\"26\" /></CallInfo></Access><Token Text=\";\" UId=\"27\" /></StructuredText></NetworkSource>" +
                 "<ProgrammingLanguage>SCL</ProgrammingLanguage></AttributeList></SW.Blocks.CompileUnit></ObjectList></SW.Blocks.FB>");
            OfflineExports.Open(dir);
            Assert.Equal(new[] { "Station" }, OfflineCallTree.CallersOf(OfflineExports.FindOrOpen(dir), "PLC_1", "Pump"));
        }

        [Fact]
        public void A_stored_value_nobody_writes_is_called_that_and_not_written_by_the_HMI()
        {
            Station();
            OfflineExports.Open(dir);
            var trace = string.Join("\n", (List<string>)OfflineChecks.Check(dir, null, "why_off", null, operand: "Seq#S1")["trace"]);
            Assert.Contains("#ready: a stored value of the block that its own networks do not write", trace);
        }

        [Fact]
        public void A_long_condition_is_cut_in_the_chat_and_says_where_the_whole_one_is()
        {
            Graph("Program blocks", "Seq", Step(1, "Home"), Transition(1, "T1", Enumerable.Range(1, 30).Select(n => new[] { "A_rather_long_name_" + n }).ToArray()), "", "S1>T1 T1>S1!");
            var table = (string)Ask("Seq")["table"];
            Assert.Contains(" … | T1 → S1 'Home' (jump)", table);
            Assert.Contains("A text that ends with … was cut.", table);
            Assert.Contains("operand='Seq#S…'", table);
        }
    }
}
