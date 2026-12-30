using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using TiaMcpBridge.Offline;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>Backlog item 65, bug 190: comments in the language somebody maintains, and short.</summary>
    public class OfflineLanguageTests : IDisposable
    {
        readonly string dir = Path.Combine(Path.GetTempPath(), "tia-mcp-tests", Guid.NewGuid().ToString("N"));

        public void Dispose() { OfflineExports.CloseAll(); try { Directory.Delete(dir, true); } catch { } }

        void Save(string export, string folder, string name, string inner)
        {
            var at = Path.Combine(dir, export, "PLC_1", folder);
            Directory.CreateDirectory(at);
            File.WriteAllText(Path.Combine(at, name + ".xml"), "<?xml version=\"1.0\" encoding=\"utf-8\"?><Document><Engineering version=\"V20\" />" + inner + "</Document>");
        }

        void Config(string export, string language)
        {
            Directory.CreateDirectory(Path.Combine(dir, export, ".vci"));
            File.WriteAllText(Path.Combine(dir, export, ".vci", "workspace.vci.config"), "<Workspace Language=\"" + language + "\" />");
        }

        static string Text(string culture, string text) => text == null ? "" : "<MultilingualTextItem ID=\"9\" CompositionName=\"Items\"><AttributeList><Culture>" + culture + "</Culture><Text>" + text + "</Text></AttributeList></MultilingualTextItem>";

        void Tags(string export, IEnumerable<(string name, string type, string? german, string? english)> tags) => Save(export, "PLC tags", "Inputs",
            "<SW.Tags.PlcTagTable ID=\"0\"><AttributeList><Name>Inputs</Name></AttributeList><ObjectList>" + string.Concat(tags.Select(t =>
                "<SW.Tags.PlcTag ID=\"1\" CompositionName=\"Tags\"><AttributeList><DataTypeName>" + t.type.Replace("\"", "&quot;") + "</DataTypeName><LogicalAddress>%I1.0</LogicalAddress><Name>" + t.name + "</Name></AttributeList><ObjectList>" +
                "<MultilingualText ID=\"2\" CompositionName=\"Comment\"><ObjectList>" + Text("en-US", t.english!) + Text("de-DE", t.german!) + "</ObjectList></MultilingualText></ObjectList></SW.Tags.PlcTag>")) + "</ObjectList></SW.Tags.PlcTagTable>");

        /// <summary>German maintained, English left over from a template: many tags, few different English texts.</summary>
        static IEnumerable<(string, string, string?, string?)> Maintained(int count = 30) =>
            Enumerable.Range(1, count).Select(i => ("S" + i, "Bool", (string?)("Teil " + i + " vorhanden"), (string?)("finished gluing " + i % 3)));

        static string Json(object answer) => JsonSerializer.Serialize(answer, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        string Of(string export) => Path.Combine(dir, export);

        [Theory]
        [InlineData(null)]
        [InlineData("en-US")]                                    // also when the export itself names the other one
        public void The_language_somebody_maintains_is_shown_and_the_answer_says_why(string? configured)
        {
            Tags("A", Maintained());
            if (configured != null) Config("A", configured);
            var answer = OfflineExports.Open(Of("A"));
            Assert.Equal("de-DE", answer["language"]);
            var why = (string)answer["comment_languages"];
            Assert.Contains("comments in German: 30 different texts in the tag tables, English 3", why);
            Assert.Equal(configured != null, why.Contains("the export itself names English"));
            Assert.Contains("Teil 7 vorhanden", Json(OfflineExports.ReadNetworks(Of("A"), null, "Inputs", null, null, false)));
            // a single file, as the app opens it
            OfflineExports.CloseAll();
            Assert.Equal("de-DE", OfflineExport.LanguageFor(Path.Combine(dir, "A", "PLC_1", "PLC tags", "Inputs.xml")));
        }

        [Fact]
        public void Another_language_can_be_asked_for_and_stays_when_the_folder_is_read_again()
        {
            Tags("A", Maintained());
            foreach (var asked in new[] { "en-US", "en", "English", "english" }) Assert.Equal("en-US", OfflineExports.Open(Of("A"), asked)["language"]);
            Tags("A", Maintained(40));
            Assert.Equal("en-US", OfflineExports.FindOrOpen(Of("A")).Language);
            Assert.Equal(40, OfflineExports.FindOrOpen(Of("A")).Items.Single().Tags);
            var no = Assert.Throws<UserError>(() => OfflineExports.Open(Of("A"), "fr-FR")).Message;
            Assert.Contains("no comments or titles in 'fr-FR'. It has them in English, German.", no);
        }

        [Fact]
        public void Nothing_changes_when_only_one_language_is_there_or_both_are_maintained()
        {
            Tags("English", Enumerable.Range(1, 30).Select(i => ("S" + i, "Bool", (string?)null, (string?)("part " + i))));
            Assert.Null(OfflineExports.Open(Of("English"))["language"]);
            Assert.Equal("en-US", OfflineExports.Open(Of("English"))["comment_languages"]);
            // a translation, also one by a machine: as many different texts in both
            Tags("Both", Enumerable.Range(1, 30).Select(i => ("S" + i, "Bool", (string?)("Teil " + i), (string?)("part " + i))));
            Config("Both", "en-US");
            Assert.Equal("en-US", OfflineExports.Open(Of("Both"))["language"]);
            // a few texts say nothing
            Tags("Few", Maintained(12));
            Config("Few", "en-US");
            Assert.Equal("en-US", OfflineExports.Open(Of("Few"))["language"]);
        }

        [Fact]
        public void Two_exports_are_compared_in_one_language()
        {
            Tags("Old", Maintained());
            // in the new one somebody began to maintain English: opened alone it shows English
            Tags("New", Enumerable.Range(1, 30).Select(i => ("S" + i, "Bool", (string?)("Teil " + (i % 3) + " vorhanden"), (string?)("part " + i))));
            Assert.Equal("de-DE", OfflineExports.Open(Of("Old"))["language"]);
            Assert.Equal("en-US", OfflineExports.Open(Of("New"))["language"]);
            var answer = OfflineCompare.Compare(Of("Old"), Of("New"), null, null, "Inputs", null);
            var said = Json(answer);
            Assert.Contains("de-DE for both; opened alone, New shows en-US", said);
            Assert.Contains("Teil 7 vorhanden", said);
            Assert.DoesNotContain("part 7", said);
            Assert.Null(OfflineLanguage.Both.Value);                                                  // only while it runs
            Assert.Equal("en-US", OfflineExports.FindOrOpen(Of("New")).Items.Single().TextLanguage);
        }

        [Fact]
        public void A_device_is_named_shortly_and_never_two_alike()
        {
            Dictionary<string, string> Names(params (string, string)[] tags) => OfflineTagNotes.Shortened(tags);
            var robots = Names(("Robot_1_PI_APPL", "\"In\""), ("Robot_2_PI_APPL", "\"In\""), ("Robot_1_PO_APPL", "\"Out\""), ("Robot_2_PO_APPL", "\"Out\""), ("Feeder", "\"F\""), ("Lonely_Clamp", "\"C\""));
            Assert.Equal(new[] { "Robot_1", "Robot_2", "Robot_1", "Robot_2", "Feeder", "Lonely_Clamp" }, robots.Values);      // inputs and outputs of one robot may share it
            // left and right of one clamp have one data type: without their last word they would be one device
            var clamps = Names(("Clamp_left", "\"C\""), ("Clamp_right", "\"C\""), ("Gate_left", "\"C\""), ("Gate_right", "\"C\""));
            Assert.Equal(clamps.Keys, clamps.Values);
        }

        [Fact]
        public void A_comment_that_many_tags_share_and_one_in_another_language()
        {
            Tags("A", Maintained().Concat(Enumerable.Range(1, 5).Select(i => ("X" + i, "Bool", (string?)"!* Zusatzsensor", (string?)null)))
                .Concat(Enumerable.Range(1, 4).Select(i => ("Y" + i, "Bool", (string?)"Greifer zu", (string?)null))).Concat(new[] { ("Z", "Bool", (string?)null, (string?)"gate closed") }));
            var export = OfflineExports.FindOrOpen(Of("A"));
            Assert.Equal(new[] { "!* Zusatzsensor" }, OfflineTagNotes.EmptyWords(export, "PLC_1"));
            var comments = OfflineTagNotes.CommentsOf(export, "PLC_1");
            Assert.Equal("gate closed [English]", comments["Z"].comment);
            Assert.Equal("Teil 1 vorhanden", comments["S1"].comment);
        }
    }
}
