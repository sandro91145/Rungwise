using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using TiaMcpBridge.Tia;
using TiaMcpBridge.Tools;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>
    /// The README and the tools Claude sees stay in step (reviewer, 2026-12-07): every tool is in the README's list of
    /// all tools, the count above it is right, and every safety parameter (allow_*) is in the README's table of them,
    /// next to each tool that has it, with the "only after the user agreed" rule in its own description.
    /// </summary>
    public class ReadmeToolsTests
    {
        static readonly string Readme = File.ReadAllText(FindReadme());

        static string FindReadme()
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            {
                var path = Path.Combine(dir.FullName, "README.md");
                if (File.Exists(path) && File.Exists(Path.Combine(dir.FullName, "build.ps1"))) return path;
            }
            throw new FileNotFoundException("README.md of the repository not found above " + AppContext.BaseDirectory);
        }

        static System.Collections.Generic.List<TiaMcpBridge.Mcp.Tool> Tools() => ToolCatalog.Build(new TiaSession(), readOnly: false);

        /// <summary>The README's "All N tools:" table, up to the next blank line after it.</summary>
        static (int count, string table) AllToolsTable()
        {
            var m = Regex.Match(Readme, @"All (\d+) tools:\r?\n\r?\n((?:\|.*\r?\n)+)");
            Assert.True(m.Success, "README.md has no 'All N tools:' table");
            return (int.Parse(m.Groups[1].Value), m.Groups[2].Value);
        }

        [Fact]
        public void Every_offline_tool_and_check_is_named_in_the_README_the_offline_guide_and_the_release_notes()
        {
            // reviewer, 2026-12-18: a tool or offline_check kind added without a line in the docs fails here
            var root = Path.GetDirectoryName(FindReadme())!;
            var docs = new[] { "README.md", Path.Combine("docs", "OFFLINE-MODE.md"), "CHANGELOG.md" }
                .ToDictionary(d => d, d => File.ReadAllText(Path.Combine(root, d)));
            var tools = Tools().Where(t => t.Name.StartsWith("offline_", StringComparison.Ordinal)).ToList();
            Assert.True(tools.Count >= 7);
            var kinds = tools.Single(t => t.Name == "offline_check").InputSchema["properties"]!["what"]!["enum"]!.AsArray()
                .Select(k => k!.GetValue<string>()).ToList();
            Assert.Contains("why_off", kinds);
            var missing = (from d in docs
                           from name in tools.Select(t => "`" + t.Name).Concat(kinds.Select(k => "what=" + k))
                           let text = d.Value.Replace("what='", "what=").Replace("`what=", "what=")
                           where !(name.StartsWith("what=", StringComparison.Ordinal)
                                   ? Regex.IsMatch(text, Regex.Escape(name) + @"(?![\w])") || text.Contains("`" + name.Substring(5) + "`")
                                   : Regex.IsMatch(text, Regex.Escape(name) + @"(?![\w])"))
                           select d.Key + ": " + name).ToList();
            Assert.True(missing.Count == 0, "Not named: " + string.Join("; ", missing));
        }

        [Fact]
        public void Every_tool_is_in_the_README_list_of_all_tools()
        {
            var (count, table) = AllToolsTable();
            var names = Tools().Select(t => t.Name).ToList();
            var missing = names.Where(n => !table.Contains("`" + n + "`")).ToList();
            Assert.True(missing.Count == 0, "Missing from README.md's 'All tools' table: " + string.Join(", ", missing));
            Assert.Equal(names.Count, count);
            var listed = Regex.Matches(table, @"`((?:tia|offline)_[a-z_]+)`").Cast<Match>().Select(m => m.Groups[1].Value).Distinct().ToList();
            var unknown = listed.Except(names).ToList();
            Assert.True(unknown.Count == 0, "README.md lists tools that do not exist: " + string.Join(", ", unknown));
        }

        [Fact]
        public void The_README_review_only_section_lists_exactly_the_tools_read_only_offers()
        {
            // reviewer, 2026-12-10: "Review only" lists what stays offered; it must not drift from ToolCatalog
            var m = Regex.Match(Readme, @"Claude is then offered these (\d+) tools, and no other:\r?\n\r?\n([^\r\n]+)");
            Assert.True(m.Success, "README.md has no 'Claude is then offered these N tools, and no other:' list");
            var listed = Regex.Matches(m.Groups[2].Value, @"`((?:tia|offline)_[a-z_]+)`").Cast<Match>().Select(x => x.Groups[1].Value).ToList();
            var offered = ToolCatalog.Build(new TiaSession(), readOnly: true).Select(t => t.Name).ToList();
            Assert.True(offered.Except(listed).Count() == 0, "Offered in read-only mode but not in README.md: " + string.Join(", ", offered.Except(listed)));
            Assert.True(listed.Except(offered).Count() == 0, "In README.md's read-only list but not offered: " + string.Join(", ", listed.Except(offered)));
            Assert.Equal(offered.Count, listed.Count);
            Assert.Equal(offered.Count, int.Parse(m.Groups[1].Value));
        }

        [Fact]
        public void Every_safety_parameter_is_in_the_README_with_each_of_its_tools()
        {
            var rows = Regex.Matches(Readme, @"^\s*\| `(allow_[a-z_]+)` \|([^|]*)\|", RegexOptions.Multiline).Cast<Match>()
                .ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);
            var found = 0;
            foreach (var tool in Tools())
            {
                if (!(tool.InputSchema["properties"] is JsonObject props)) continue;
                foreach (var p in props.Where(p => p.Key.StartsWith("allow_", StringComparison.Ordinal)))
                {
                    found++;
                    Assert.True(rows.ContainsKey(p.Key), "README.md's table of safety parameters has no row for " + p.Key);
                    Assert.True(rows[p.Key].Contains("`" + tool.Name + "`"), "README.md's row for " + p.Key + " does not name " + tool.Name);
                    var description = (string)p.Value!["description"]!;
                    Assert.True(Regex.IsMatch(description, @"(?i)\bonly (set this )?(after|when) the user"),
                        tool.Name + "." + p.Key + " does not say when Claude may use it: " + description);
                }
            }
            Assert.True(found >= 6, "expected the allow_* parameters of tia_write_source, tia_import_xml, tia_restore_backup and tia_delete_block");
            var gone = rows.Keys.Where(k => !Tools().Any(t => t.InputSchema["properties"] is JsonObject o && o.ContainsKey(k))).ToList();
            Assert.True(gone.Count == 0, "README.md documents safety parameters no tool has: " + string.Join(", ", gone));
        }

        [Fact]
        public void Parameters_the_README_names_with_a_value_exist()
        {
            // `upgrade=true`, with_ui=false, `save=false` ...: a parameter written with a value is one of some tool's
            var all = Tools().SelectMany(t => t.InputSchema["properties"] is JsonObject o ? o.Select(p => p.Key) : Enumerable.Empty<string>()).ToHashSet();
            var named = Regex.Matches(Readme, @"\b([a-z][a-z_]{2,})=(?:true|false|\d+|'[^']*')").Cast<Match>().Select(m => m.Groups[1].Value).Distinct().ToList();
            var unknown = named.Where(n => !all.Contains(n)).ToList();
            Assert.True(unknown.Count == 0, "README.md names parameters no tool has: " + string.Join(", ", unknown));
        }

        [Fact]
        public void The_export_review_in_DAILY_USE_names_only_tools_checks_and_parameters_that_exist()
        {
            // reviewer, 2026-12-18: a step-by-step review of a new export for the owner; a renamed check must not leave it behind
            var path = Path.Combine(Path.GetDirectoryName(FindReadme())!, "docs", "DAILY-USE.md");
            var doc = File.ReadAllText(path);
            var start = doc.IndexOf("## Reviewing an export, step by step", StringComparison.Ordinal);
            Assert.True(start >= 0, "DAILY-USE.md has no 'Reviewing an export, step by step'");
            var end = doc.IndexOf("\n## ", start + 5, StringComparison.Ordinal);
            var section = doc.Substring(start, (end < 0 ? doc.Length : end) - start);
            var tools = Tools().ToDictionary(t => t.Name);
            var named = Regex.Matches(section, @"`(offline_\w+)`").Cast<Match>().Select(m => m.Groups[1].Value).Distinct().ToList();
            Assert.True(named.Count >= 4, "too few tools named: " + string.Join(", ", named));
            foreach (var n in named) Assert.True(tools.ContainsKey(n), n + " is not a tool");
            var kinds = tools["offline_check"].InputSchema.ToJsonString();
            foreach (Match m in Regex.Matches(section, @"`what=(\w+)`")) Assert.Contains("\"" + m.Groups[1].Value + "\"", kinds);
            var parameters = string.Concat(named.Select(n => tools[n].InputSchema.ToJsonString()));
            foreach (Match m in Regex.Matches(section, @"`(\w+)=true`|`(other_plc|other_export)`"))
                Assert.Contains("\"" + (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value) + "\"", parameters);
        }

        [Fact]
        public void The_extension_settings_are_named_and_described_as_in_the_readme()
        {
            // reviewer, 2026-12-10: what Claude Desktop shows under Settings → Extensions matches what the README tells the user
            var config = TiaMcpBridge.Setup.McpbBuilder.BuildManifest()["user_config"]!.AsObject();
            Assert.Equal(new[] { "read_only", "review_changes", "tia_version" }, config.Select(kv => kv.Key).OrderBy(k => k, StringComparer.Ordinal));
            string Text(string key, string field) => config[key]![field]!.ToString();
            var env = TiaMcpBridge.Setup.McpbBuilder.BuildManifest()["server"]!["mcp_config"]!["env"]!;

            // step 4 of the install names all three with their titles and defaults
            Assert.Contains("Its settings: *" + Text("tia_version", "title") + "* (`auto` or 17–21), *" + Text("read_only", "title") +
                            "* and *" + Text("review_changes", "title") + "* (both off by default).", Readme);

            Assert.Equal("TIA Portal version", Text("tia_version", "title"));
            Assert.Equal("auto", Text("tia_version", "default"));
            Assert.Contains("'auto'", Text("tia_version", "description"));
            Assert.Contains("17, 18, 19, 20 or 21", Text("tia_version", "description"));
            Assert.Contains("Settings → Extensions → TIA Portal (Openness) → TIA Portal version* (`auto` or 17–21)", Readme);

            Assert.Equal("Read-only mode", Text("read_only", "title"));
            Assert.Equal("false", Text("read_only", "default"));
            Assert.Contains("not change", Text("read_only", "description"));
            Assert.Contains("switch on **Read-only mode** in Claude Desktop → Settings → Extensions → TIA Portal", Readme);

            Assert.Equal("Review changes first", Text("review_changes", "title"));
            Assert.Equal("false", Text("review_changes", "default"));
            Assert.Contains("Pending changes", Text("review_changes", "description"));
            Assert.Contains("'Review: on' button in the app's header", Text("review_changes", "description"));
            Assert.Contains("Switch **Review: on** in the app header (or *Review changes first* in Claude Desktop → Settings → Extensions → TIA Portal)", Readme);

            // and the environment variables they become are the ones in the README's options table
            foreach (var (variable, key) in new[] { ("TIA_MCP_VERSION", "tia_version"), ("TIA_MCP_READ_ONLY", "read_only"), ("TIA_MCP_REVIEW", "review_changes") })
            {
                Assert.Equal("${user_config." + key + "}", env[variable]!.GetValue<string>());
                Assert.Matches(@"\| `" + variable + @"[`=]", Readme);
            }
        }
    }
}
