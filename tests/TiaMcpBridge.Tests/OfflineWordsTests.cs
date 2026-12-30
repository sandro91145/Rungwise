using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TiaMcpBridge.Offline;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>offline_find_references words=true (backlog item 52): places by the words in names, titles and comments, in every language.</summary>
    public class OfflineWordsTests : IDisposable
    {
        readonly string dir = Path.Combine(Path.GetTempPath(), "tia-mcp-tests", Guid.NewGuid().ToString("N"));
        int id = 1;

        public void Dispose() { try { Directory.Delete(dir, true); } catch { } }

        string Texts(string kind, params (string language, string text)[] texts) =>
            "<MultilingualText ID=\"" + ++id + "\" CompositionName=\"" + kind + "\"><ObjectList>" + string.Concat(texts.Select(t =>
                "<MultilingualTextItem ID=\"" + ++id + "\" CompositionName=\"Items\"><AttributeList><Culture>" + t.language + "</Culture><Text>" + t.text + "</Text></AttributeList></MultilingualTextItem>")) + "</ObjectList></MultilingualText>";

        string Network(params (string, string)[] title) =>
            "<SW.Blocks.CompileUnit ID=\"" + ++id + "\" CompositionName=\"CompileUnits\"><AttributeList><NetworkSource /><ProgrammingLanguage>LAD</ProgrammingLanguage></AttributeList><ObjectList>" + Texts("Title", title) + "</ObjectList></SW.Blocks.CompileUnit>";

        void Block(string name, string title, params string[] networks) => Save("Program blocks", name,
            "<SW.Blocks.FC ID=\"0\"><AttributeList><Name>" + name + "</Name><Number>" + ++id + "</Number><ProgrammingLanguage>LAD</ProgrammingLanguage></AttributeList><ObjectList>" +
            string.Concat(networks) + (title == null ? "" : Texts("Title", ("de-DE", title))) + "</ObjectList></SW.Blocks.FC>");

        void Save(string folder, string name, string inner)
        {
            var at = Path.Combine(dir, "PLC_1", folder);
            Directory.CreateDirectory(at);
            File.WriteAllText(Path.Combine(at, name + ".xml"), "<?xml version=\"1.0\" encoding=\"utf-8\"?><Document><Engineering version=\"V20\" />" + inner + "</Document>");
        }

        Dictionary<string, object> Ask(string words, int? limit = null) { OfflineExports.Open(dir); return OfflineExports.FindWords(dir, null, words, limit); }
        static List<Dictionary<string, object>> Rows(Dictionary<string, object> answer) => (List<Dictionary<string, object>>)answer["found"];
        static string First(Dictionary<string, object> answer) => (string)Rows(answer)[0].First().Value;
        static List<string> Places(Dictionary<string, object> row) => (List<string>)row["places"];

        [Theory]
        [InlineData("Schutztür Station 3")]
        [InlineData("SCHUTZTUER station_3")]
        [InlineData("safety door station 3")]
        [InlineData("porta de segurança estação 3")]
        [InlineData("porta seguranca estacao 3")]
        public void One_place_is_found_in_three_languages_and_spellings(string words)
        {
            Block("Doors", null, Network(("de-DE", "Etwas anderes")),
                  Network(("de-DE", "Schutztür Station 3"), ("en-US", "Safety door station 3"), ("pt-BR", "Porta de segurança estação 3")));
            Block("Other", null, Network(("de-DE", "Schutztür Station 30"), ("en-US", "Safety door station 30"), ("pt-BR", "Porta de segurança estação 30")));

            var answer = Ask(words);

            Assert.Equal("Doors", First(answer));
            Assert.StartsWith("network 2 // ", Places(Rows(answer)[0])[0]);
            Assert.StartsWith("All words together in 1 block", (string)answer["result"]);      // station 30 is another station
        }

        [Fact]
        public void All_words_in_one_place_come_before_words_far_apart_and_that_is_said()
        {
            Block("Apart", null, Network(("de-DE", "Greifer")), Network(("de-DE", "Ventil öffnen")));
            Block("Together", null, Network(("de-DE", "Greifer öffnen")));

            var rows = Rows(Ask("Greifer öffnen"));

            Assert.Equal(new[] { "Together", "Apart" }, rows.Select(r => (string)r["block"]));
            Assert.False(rows[0].ContainsKey("words_here"));
            Assert.Equal("all, but far apart", rows[1]["words_here"]);
        }

        [Fact]
        public void The_title_of_the_block_counts_for_its_networks()
        {
            Block("FC_80", "Drehtisch", Network(("de-DE", "Kein Bauteil vorhanden")));
            var row = Rows(Ask("Bauteil Drehtisch"))[0];
            Assert.Equal("FC_80", row["block"]);
            Assert.Contains("name, title or folder", (string)row["words_from"]);
        }

        [Fact]
        public void A_word_that_is_nowhere_is_named_and_small_words_are_left_out()
        {
            Block("Air", null, Network(("de-DE", "Druckluft Ein")));
            var answer = Ask("Wo ist die Druckluft im Vakuum");
            Assert.Equal(new[] { "vakuum" }, (List<string>)answer["words_nowhere"]);
            Assert.Equal(new[] { "druckluft", "vakuum" }, (List<string>)answer["words"]);
            Assert.StartsWith("No place has all words", (string)answer["result"]);

            var none = Ask("Vakuum");
            Assert.Empty(Rows(none));
            Assert.Equal("None of the words is in a name, title or comment.", none["result"]);
        }

        [Fact]
        public void A_common_word_is_grouped_by_block_and_the_rest_counted()
        {
            for (var i = 10; i < 40; i++) Block("Valve_" + i, null, Enumerable.Range(1, 7).Select(n => Network(("de-DE", "Ventil " + n))).ToArray());
            var answer = Ask("Ventil");
            Assert.Equal(15, Rows(answer).Count);
            Assert.Equal(4, Places(Rows(answer)[0]).Count);
            Assert.Equal(3, Rows(answer)[0]["more_places"]);
            Assert.StartsWith("15 blocks", ((List<string>)answer["left_out"])[0]);
            Assert.Equal(20, Rows(Ask("Ventil", 20)).Count);
        }

        [Fact]
        public void A_tag_is_found_by_its_comment_with_its_address()
        {
            Block("Main", null, Network(("de-DE", "Leer")));
            Save("PLC tags", "Inputs", "<SW.Tags.PlcTagTable ID=\"0\"><AttributeList><Name>Inputs</Name></AttributeList><ObjectList><SW.Tags.PlcTag ID=\"1\" CompositionName=\"Tags\"><AttributeList><DataTypeName>Bool</DataTypeName>" +
                 "<LogicalAddress>%I4.0</LogicalAddress><Name>BG3</Name></AttributeList><ObjectList>" + Texts("Comment", ("de-DE", "Wartungsklappe zu")) + "</ObjectList></SW.Tags.PlcTag></ObjectList></SW.Tags.PlcTagTable>");
            var row = Rows(Ask("Wartungsklappe"))[0];
            Assert.Equal("Inputs", row["tag_table"]);
            Assert.Equal("BG3 (%I4.0) // Wartungsklappe zu; no use found", Places(row)[0]);
        }

        [Fact]
        public void Steps_and_transitions_of_a_sequence_are_found_by_name()
        {
            Save("Program blocks", "Seq", "<SW.Blocks.FB ID=\"0\"><AttributeList><Name>Seq</Name><Number>5</Number><ProgrammingLanguage>GRAPH</ProgrammingLanguage></AttributeList><ObjectList><SW.Blocks.CompileUnit ID=\"1\" CompositionName=\"CompileUnits\"><AttributeList>" +
                 "<NetworkSource><Graph xmlns=\"http://www.siemens.com/automation/Openness/SW/NetworkSource/Graph/v5\"><Sequence><Steps><Step Number=\"7\" Name=\"Close_Gripper\"><Actions><Title><MultiLanguageText Lang=\"de-DE\">Greifer zu</MultiLanguageText></Title></Actions></Step></Steps>" +
                 "<Transitions><Transition Number=\"3\" Name=\"Gripper_closed\" /></Transitions></Sequence></Graph></NetworkSource><ProgrammingLanguage>GRAPH</ProgrammingLanguage></AttributeList></SW.Blocks.CompileUnit></ObjectList></SW.Blocks.FB>");
            Assert.Equal(new[] { "step 7 'Close_Gripper' // Greifer zu" }, Places(Rows(Ask("Greifer zu"))[0]));
            Assert.Contains("transition 3 'Gripper_closed'", Places(Rows(Ask("gripper"))[0]));
        }

        [Fact]
        public void Comments_and_members_of_a_source_file_are_found_with_their_line()
        {
            var at = Path.Combine(dir, "PLC_1", "Program blocks");
            Directory.CreateDirectory(at);
            File.WriteAllText(Path.Combine(at, "Lift.scl"), "FUNCTION_BLOCK \"Lift\"\nVERSION : 0.1\nVAR_INPUT\n  liftUp : Bool; // Hubtisch oben\nEND_VAR\nBEGIN\n  // Hubtisch wartet\n  #a := 'Hubtisch // kein Kommentar';\nEND_FUNCTION_BLOCK\n");
            var places = Places(Rows(Ask("Hubtisch"))[0]);
            Assert.Equal(2, places.Count);
            Assert.Contains("line 7 // Hubtisch wartet", places);
            Assert.Contains("member liftUp : Bool // Hubtisch oben", places);
        }

        [Theory]
        [InlineData("Not-Halt Taste", "not-halt", true)]
        [InlineData("NOTHALT", "not-halt", true)]
        [InlineData("Not | Halt", "not-halt", false)]           // two texts
        [InlineData("StM.eStop", "estop", true)]
        [InlineData("12AB_100", "12ab-100", true)]
        [InlineData("12AB_1001", "12ab-100", false)]
        [InlineData("ST03", "3", true)]
        [InlineData("ST30", "3", false)]
        [InlineData("Motor", "tor", false)]                     // short words only at the beginning
        [InlineData("Torverriegelung", "tor", true)]
        public void Spelling(string text, string word, bool found) =>
            Assert.Equal(found, OfflineWords.Has(string.Join(" | ", text.Split('|').Select(OfflineWords.Plainly)), word));
    }
}
