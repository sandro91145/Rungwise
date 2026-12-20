using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>
    /// Every relative link and #anchor in README.md, CHANGELOG.md and docs/*.md leads somewhere (reviewer, 2026-12-10: many
    /// docs were added or moved). Anchors follow GitHub's rule: the heading in lower case, punctuation dropped, spaces as
    /// hyphens, a repeated heading with -1, -2.
    /// </summary>
    public class DocLinksTests
    {
        static string Root()
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
                if (File.Exists(Path.Combine(dir.FullName, "README.md")) && File.Exists(Path.Combine(dir.FullName, "build.ps1"))) return dir.FullName;
            throw new FileNotFoundException("The repository was not found above " + AppContext.BaseDirectory);
        }

        /// <summary>Every list in the app and the dashboard shows a cut-off cell's whole text (reviewer, 2026-12-14): a new list without it fails here.</summary>
        [Fact]
        public void Every_list_shows_the_whole_text_of_a_cut_off_cell()
        {
            var lists = 0;
            foreach (var file in Directory.GetFiles(Path.Combine(Root(), "src", "TiaMcpBridge"), "*.cs", SearchOption.AllDirectories)
                                          .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)))
            {
                var code = File.ReadAllText(file);
                var made = Regex.Matches(code, @"(\w+) = new ListView\b").Cast<Match>().Select(m => m.Groups[1].Value).ToList();
                var attached = string.Join(" ", Regex.Matches(code, @"[^\n]*CellTips\.Attach\([^\n]*").Cast<Match>().Select(m => m.Value));
                foreach (var list in made)
                    Assert.True(Regex.IsMatch(attached, @"\b" + list + @"\b"), Path.GetFileName(file) + ": '" + list + "' has no CellTips.Attach");
                lists += made.Count;
            }
            Assert.True(lists >= 8, lists + " lists found");
        }

        static readonly Regex Link = new Regex(@"\]\(([^)\s]+)(?:\s+""[^""]*"")?\)");
        static readonly Regex Heading = new Regex(@"^#{1,6}\s+(.*?)\s*$");

        /// <summary>GitHub's anchor for a heading.</summary>
        internal static string Slug(string heading)
        {
            var h = heading.ToLowerInvariant();
            h = Regex.Replace(h, @"\[([^\]]*)\]\([^)]*\)", "$1");   // a link in the heading keeps its text
            h = Regex.Replace(h, @"[`*]", "");                    // emphasis marks go, underscores stay
            h = Regex.Replace(h, @"[^\w\- ]", "");
            return h.Replace(' ', '-');
        }

        static IEnumerable<(int line, string text)> Prose(string file)
        {
            var inCode = false;
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                if (lines[i].TrimStart().StartsWith("```", StringComparison.Ordinal)) { inCode = !inCode; continue; }
                if (!inCode) yield return (i + 1, Regex.Replace(lines[i], "`[^`]*`", ""));   // links in code are not links
            }
        }

        static HashSet<string> Anchors(string file)
        {
            var anchors = new HashSet<string>(StringComparer.Ordinal);
            var seen = new Dictionary<string, int>();
            foreach (var (_, text) in Prose(file))
            {
                var m = Heading.Match(text);
                if (!m.Success) continue;
                var slug = Slug(m.Groups[1].Value);
                seen.TryGetValue(slug, out var n);
                seen[slug] = n + 1;
                anchors.Add(n == 0 ? slug : slug + "-" + n);
            }
            return anchors;
        }

        [Fact]
        public void Every_relative_link_and_anchor_in_the_docs_leads_somewhere()
        {
            var root = Root();
            var files = new[] { "README.md", "CHANGELOG.md" }.Select(f => Path.Combine(root, f))
                        .Concat(Directory.GetFiles(Path.Combine(root, "docs"), "*.md")).ToList();
            Assert.True(files.Count >= 5, "found only " + files.Count + " docs");
            var anchors = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            var broken = new List<string>();
            var checkedLinks = 0;
            foreach (var file in files)
                foreach (var (line, text) in Prose(file))
                    foreach (Match m in Link.Matches(text))
                    {
                        var target = m.Groups[1].Value;
                        if (Regex.IsMatch(target, "^(https?|mailto):", RegexOptions.IgnoreCase)) continue;
                        checkedLinks++;
                        var hash = target.IndexOf('#');
                        var path = hash < 0 ? target : target.Substring(0, hash);
                        var anchor = hash < 0 ? null : target.Substring(hash + 1);
                        var resolved = path.Length == 0 ? file : Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, Uri.UnescapeDataString(path)));
                        var where = file.Substring(root.Length).TrimStart('\\', '/') + ":" + line + ": " + target;
                        if (!File.Exists(resolved) && !Directory.Exists(resolved)) { broken.Add(where + " (no such file)"); continue; }
                        if (string.IsNullOrEmpty(anchor) || !resolved.EndsWith(".md", StringComparison.OrdinalIgnoreCase)) continue;
                        if (!anchors.TryGetValue(resolved, out var known)) anchors[resolved] = known = Anchors(resolved);
                        if (!known.Contains(anchor.ToLowerInvariant())) broken.Add(where + " (no such heading)");
                    }
            Assert.True(checkedLinks >= 10, "only " + checkedLinks + " relative links found: is the link pattern still right?");
            Assert.True(broken.Count == 0, "Links that lead nowhere:\n" + string.Join("\n", broken));
        }

        [Theory]
        [InlineData("Review only: Claude reads, never changes", "review-only-claude-reads-never-changes")]
        [InlineData("Dashboard (Activity & backups)", "dashboard-activity--backups")]
        [InlineData("`tia_status` and *Safety*", "tia_status-and-safety")]
        [InlineData("Every TIA Portal version", "every-tia-portal-version")]
        public void Anchors_follow_GitHubs_rule(string heading, string anchor) => Assert.Equal(anchor, Slug(heading));
    }
}
