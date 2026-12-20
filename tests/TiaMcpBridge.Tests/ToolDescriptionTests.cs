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

        [Fact]
        public void Each_offline_tool_says_first_what_it_answers_and_when_to_use_another()
        {
            var offline = Tools().Where(t => t.Name.StartsWith("offline_", StringComparison.Ordinal)).ToList();
            Assert.Equal(7, offline.Count);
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
