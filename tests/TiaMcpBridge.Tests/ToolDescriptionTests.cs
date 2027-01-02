using System;
using System.Linq;
using System.Text.RegularExpressions;
using TiaMcpBridge.Tia;
using TiaMcpBridge.Tools;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>
    /// Claude picks a tool by its description (reviewer, 2026-12-18): offline mode has 7 tools and 8 check kinds, so each says
    /// in its first sentence what it answers and when another one fits better, and none grows past what a client keeps.
    /// </summary>
    public class ToolDescriptionTests
    {
        const int MaxLength = 2048;     // 2 KB: a client that cuts long descriptions keeps all of it

        static System.Collections.Generic.List<TiaMcpBridge.Mcp.Tool> Tools() => ToolCatalog.Build(new TiaSession(), readOnly: false);

        [Fact]
        public void No_tool_description_is_longer_than_a_client_keeps()
        {
            var tooLong = Tools().Where(t => t.Description.Length > MaxLength).Select(t => t.Name + " (" + t.Description.Length + ")").ToList();
            Assert.True(tooLong.Count == 0, "over " + MaxLength + " characters: " + string.Join(", ", tooLong));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void No_tool_has_an_empty_value_in_its_schema(bool readOnly)
        {
            // Claude Desktop, 2027-01-02: "schema/properties/full/description must be string", and the whole tool was not there
            static System.Collections.Generic.IEnumerable<string> Empty(System.Text.Json.Nodes.JsonNode? node, string at) => node switch
            {
                null => new[] { at },
                System.Text.Json.Nodes.JsonObject o => o.SelectMany(p => Empty(p.Value, at + "/" + p.Key)),
                System.Text.Json.Nodes.JsonArray a => a.SelectMany((v, i) => Empty(v, at + "/" + i)),
                _ => Array.Empty<string>(),
            };
            var tools = ToolCatalog.Build(new TiaSession(), readOnly);
            Assert.Empty(tools.SelectMany(t => Empty(System.Text.Json.Nodes.JsonNode.Parse(t.InputSchema.ToJsonString()), t.Name)));
            Assert.All(tools.SelectMany(t => ((System.Text.Json.Nodes.JsonObject)t.InputSchema["properties"]!).Select(p => p.Value!)), p =>
            {
                Assert.Equal(System.Text.Json.JsonValueKind.String, p["type"]!.GetValueKind());
                if (p["description"] is { } text) Assert.Equal(System.Text.Json.JsonValueKind.String, text.GetValueKind());
            });
        }

        [Theory]
        [InlineData(false, 35000)]      // 41,300 characters before 2026-12-19
        [InlineData(true, 21000)]
        public void The_whole_tool_list_stays_small(bool readOnly, int most)
        {
            // it rides along with every message in Claude Desktop (reviewer, 2026-12-19): descriptions and arguments of every tool
            var tools = ToolCatalog.Build(new TiaSession(), readOnly);
            var plain = new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
            var size = tools.Sum(t => t.Name.Length + t.Description.Length + t.InputSchema.ToJsonString(plain).Length);
            Assert.True(size <= most, "the tool list has " + size + " characters, at most " + most + " are meant; the longest: " +
                string.Join(", ", tools.OrderByDescending(t => t.Description.Length + t.InputSchema.ToJsonString(plain).Length).Take(5).Select(t => t.Name)));
        }

        [Fact]
        public void The_rules_Claude_needs_stay_in_the_descriptions()
        {
            var tools = Tools().ToDictionary(t => t.Name, t => t.Description + " " + t.InputSchema.ToJsonString(new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            foreach (var (tool, rule) in new[]
            {
                ("tia_open_project", "NEVER ask the user for the password"), ("tia_save_project", "Only call this when the user asked"),
                ("tia_close_project", "DISCARDS"), ("tia_write_source", "REPLACED"), ("tia_write_source", "fail-safe (F) block"),
                ("tia_write_source", "know-how protected"), ("tia_write_source", "LAD/FBD/GRAPH/STL -> SCL"), ("tia_write_source", "after the user explicitly confirmed"),
                ("tia_write_source", "ONLY after the user explicitly agreed"), ("tia_import_xml", "REPLACED"), ("tia_import_xml", "ONLY after the user explicitly agreed"),
                ("tia_delete_block", "Only use this when the user explicitly asked"), ("tia_delete_block", "Refused while something still uses it"), ("tia_delete_block", "ONLY when the user wants that"), ("tia_delete_block", "ONLY after the user explicitly agreed"),
                ("tia_delete_tag_table", "Refused while something still uses its tags"), ("tia_delete_tag_table", "ONLY when the user wants that"), ("tia_restore_backup", "ONLY when the user explicitly asked"), ("tia_restore_backup", "ONLY after the user explicitly agreed"),
                ("tia_write_tags", "fail-safe I/O"), ("tia_list_tags", "safety_io"), ("tia_find_references", "safety blocks are marked"),
                ("tia_edit_networks", "BEFORE this call"), ("tia_apply_pending_change", "ONLY when the user explicitly asks"), ("tia_pending_changes", "Review mode"),
                ("offline_check", "not a verdict"), ("offline_check", "for review only"), ("offline_read_networks", "Safety (F) blocks"),
            })
                Assert.True(tools[tool].Contains(rule), tool + " no longer says: " + rule);
        }

        [Fact]
        public void Each_offline_tool_says_first_what_it_answers_and_when_to_use_another()
        {
            var offline = Tools().Where(t => t.Name.StartsWith("offline_", StringComparison.Ordinal)).ToList();
            Assert.Equal(10, offline.Count);
            foreach (var tool in offline)
            {
                var first = Regex.Match(tool.Description, @"^.*?\.(?=\s|$)").Value;
                Assert.True(first.Length > 0 && first.Length <= 300, tool.Name + ": first sentence of " + first.Length + " characters: " + first);
                var others = Regex.Matches(first, @"\b(offline|tia)_\w+").Cast<Match>().Select(m => m.Value).Where(n => n != tool.Name && n != "offline_").ToList();
                Assert.True(others.Count > 0 || first.Contains("tia_ tools"), tool.Name + ": the first sentence names no other tool to use instead: " + first);
            }
        }
    }
}
