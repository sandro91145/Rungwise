using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using TiaMcpBridge.Mcp;
using Xunit;

namespace TiaMcpBridge.Tests
{
    public class ActivityJournalTests : IDisposable
    {
        readonly string dir = Path.Combine(Path.GetTempPath(), "tia-mcp-journal-tests", Guid.NewGuid().ToString("N"));
        readonly string previous;

        public ActivityJournalTests()
        {
            Directory.CreateDirectory(dir);
            previous = ActivityJournal.FilePath;
            ActivityJournal.FilePath = Path.Combine(dir, "activity.jsonl");
        }

        public void Dispose()
        {
            ActivityJournal.FilePath = previous;
            try { Directory.Delete(dir, true); } catch { }
        }

        [Fact]
        public void Summaries_are_short_and_human()
        {
            Assert.Equal("Project closed.", ActivityJournal.Summarize("Project closed.\nmore"));
            Assert.Equal("42 items", ActivityJournal.Summarize(new Dictionary<string, object> { ["count"] = 42 }));
            // seen in the pending changes on V20: "deleted  · 1 backup" for a tag table
            Assert.Equal("deleted tag table ZZ Tabelle ä · 1 backup", ActivityJournal.Summarize(new Dictionary<string, object>
                { ["deleted"] = true, ["tag_table"] = "ZZ Tabelle ä", ["tags"] = 3, ["backup"] = new Dictionary<string, object> { ["id"] = "x" } }));
            Assert.Equal("deleted folder ZZ_Claude_Test/Sub", ActivityJournal.Summarize(new Dictionary<string, object> { ["deleted"] = true, ["folder"] = "ZZ_Claude_Test/Sub" }));
            Assert.Equal("attached to TIA Portal process 4242", ActivityJournal.Summarize(new Dictionary<string, object> { ["connected"] = "attached to TIA Portal process 4242" }));
            Assert.Equal("added device PLC_1", ActivityJournal.Summarize(new Dictionary<string, object> { ["device"] = "PLC_1", ["plcs"] = new List<object>() }));
            Assert.Equal("project Line1", ActivityJournal.Summarize(new Dictionary<string, object> { ["name"] = "Line1", ["path"] = "C:\\p\\Line1.ap20" }));
            Assert.Equal("compile: Error, 2 errors, 1 warnings",
                ActivityJournal.Summarize(new Dictionary<string, object> { ["state"] = "Error", ["errors"] = 2, ["warnings"] = 1 }));

            var restore = new Dictionary<string, object>
            {
                ["restored_from"] = new Dictionary<string, object> { ["block"] = "Main", ["created"] = "2026-11-08 03:55:31" },
                ["backup_of_replaced_version"] = new Dictionary<string, object> { ["id"] = "x" },
                ["imported"] = new Dictionary<string, object> { ["imported"] = new List<string> { "Main" } },
            };
            Assert.Equal("restored Main from backup 2026-11-08 03:55:31 · 1 backup", ActivityJournal.Summarize(restore));

            var deleted = new Dictionary<string, object> { ["name"] = "Old_FB", ["deleted"] = true, ["backup"] = new Dictionary<string, object> { ["id"] = "y" } };
            Assert.Equal("deleted Old_FB · 1 backup", ActivityJournal.Summarize(deleted));
        }

        [Fact]
        public void Another_bridge_writing_the_journal_loses_no_entry()
        {
            // VM, 2026-12-07: two bridges, "Could not write the activity journal: ... being used by another process" (File.AppendAllText
            // does not share writing), and the entry was gone
            var file = ActivityJournal.FilePath;
            ActivityJournal.Record("tia_status", null, true, 1, "first", null);
            using (var other = new FileStream(file, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
            {
                other.Seek(0, SeekOrigin.End);                                      // another bridge, mid-write
                ActivityJournal.Record("tia_list_plcs", null, true, 2, "while the other writes", null);
                var bytes = System.Text.Encoding.UTF8.GetBytes("{\"tool\":\"other bridge\"}\n");
                other.Seek(0, SeekOrigin.End);
                other.Write(bytes, 0, bytes.Length);
            }

            // an older bridge holds it without sharing for a moment: the write waits and then goes in
            var old = new FileStream(file, FileMode.Open, FileAccess.Write, FileShare.Read);
            var release = new System.Threading.Timer(_ => old.Dispose(), null, 40, System.Threading.Timeout.Infinite);
            ActivityJournal.Record("tia_compile", null, true, 3, "after the old bridge", null);
            release.Dispose();
            old.Dispose();

            var lines = File.ReadAllLines(file);
            Assert.Equal(4, lines.Length);
            Assert.Contains("\"tia_list_plcs\"", lines[1]);
            Assert.Equal("{\"tool\":\"other bridge\"}", lines[2]);
            Assert.Contains("\"tia_compile\"", lines[3]);
        }

        [Fact]
        public void Entries_are_read_newest_first_across_files_and_partial_lines_are_skipped()
        {
            ActivityJournal.Record("tia_list_blocks", new JsonObject { ["plc"] = "PLC_1" }, true, 12, new Dictionary<string, object> { ["count"] = 3 }, null);
            ActivityJournal.Record("tia_compile", null, false, 900, null, "Not connected");

            var other = Path.Combine(dir, "other.jsonl");
            File.WriteAllText(other, "{\"time\":\"2000-01-01T00:00:00\",\"tool\":\"tia_status\",\"ok\":true,\"ms\":1,\"summary\":\"old\"}\n{\"time\":\"2000-01-01T00:0");

            var entries = ActivityJournal.Read(new[] { ActivityJournal.FilePath, other, Path.Combine(dir, "missing.jsonl") });
            Assert.Equal(new[] { "tia_compile", "tia_list_blocks", "tia_status" }, entries.Select(e => e.Tool));
            Assert.Equal("Not connected", entries[0].Summary);
            Assert.Equal("3 items", entries[1].Summary);
            Assert.Contains("PLC_1", entries[1].Args);
        }

        [Fact]
        public void Large_journals_are_rotated()
        {
            File.WriteAllText(ActivityJournal.FilePath, new string('x', 5 * 1024 * 1024 + 10));
            ActivityJournal.Record("tia_status", null, true, 1, "ok", null);
            Assert.True(File.Exists(ActivityJournal.FilePath + ".1"));
            Assert.Single(File.ReadAllLines(ActivityJournal.FilePath));
        }
    }
}
