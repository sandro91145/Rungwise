using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using TiaMcpBridge.Mcp;
using TiaMcpBridge.Tia;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>
    /// Files more than one bridge and the app write (reviewer, 2026-12-08, "Every shared file, two bridges"). Each test is
    /// the other process's part done with a second handle or thread: a named mutex is owned per thread.
    /// </summary>
    public class SharedFileTests : IDisposable
    {
        readonly string dir = Path.Combine(Path.GetTempPath(), "tia-mcp-shared-tests", Guid.NewGuid().ToString("N"));
        readonly string changeLog, backups, xref;

        public SharedFileTests()
        {
            Directory.CreateDirectory(dir);
            changeLog = ChangeLog.FilePath;
            backups = Backups.Root;
            xref = XrefIndex.Root;
            ChangeLog.FilePath = Path.Combine(dir, "changes.jsonl");
            Backups.Root = Path.Combine(dir, "backups");
            XrefIndex.Root = Path.Combine(dir, "xref");
        }

        public void Dispose()
        {
            ChangeLog.FilePath = changeLog;
            Backups.Root = backups;
            XrefIndex.Root = xref;
            try { Directory.Delete(dir, true); } catch { }
        }

        [Fact]
        public void A_temporary_file_left_by_a_killed_writer_is_removed_by_the_next_write()
        {
            // reviewer, 2026-12-10: no ~*.tmp may be left behind. A bridge killed between writing the temp file and moving it
            // leaves one; the next write of the same file removes it once it is older than a minute
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "wanted-folders.json");
            var stale = Path.Combine(dir, "~wanted-folders.json.0badf00d.tmp");
            var inFlight = Path.Combine(dir, "~wanted-folders.json.1234abcd.tmp");
            var other = Path.Combine(dir, "~logons.json.0badf00d.tmp");
            foreach (var f in new[] { stale, other }) { File.WriteAllText(f, "{"); File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddMinutes(-5)); }
            File.WriteAllText(inFlight, "{");                                    // another writer's, a moment ago

            SharedFile.WriteWhole(path, "{}");

            Assert.Equal("{}", File.ReadAllText(path));
            Assert.False(File.Exists(stale), "the stale temp file is still there");
            Assert.True(File.Exists(inFlight), "a temp file still being written was removed");
            Assert.True(File.Exists(other), "another file's temp file was touched");
            Assert.Equal(new[] { "wanted-folders.json" }, Directory.GetFiles(dir, "wanted-folders.json*").Select(Path.GetFileName));
        }

        [Fact]
        public void Every_log_stays_within_two_files_however_much_is_written()
        {
            // reviewer, 2026-12-10, "Logs that never stop growing": bridge.log, the activity journal and the change log each
            // start a new file past their limit and keep one old one, so a day of use cannot fill the disk
            var changeMax = ChangeLog.MaxBytes;
            var journalMax = ActivityJournal.MaxBytes;
            var logMax = Log.MaxBytes;
            var journal = ActivityJournal.FilePath;
            var log = Path.Combine(dir, "bridge.log");
            const int limit = 20 * 1024, lines = 400;   // each writer passes its limit four times and more
            ChangeLog.MaxBytes = ActivityJournal.MaxBytes = Log.MaxBytes = limit;
            ActivityJournal.FilePath = Path.Combine(dir, "activity.jsonl");
            Log.Init(log);
            try
            {
                for (var i = 0; i < lines; i++)
                {
                    ChangeLog.Record(null, null, "Block" + i, ChangeLog.Kinds.Changed, "FB", "backup-" + i, "tia_write_source");
                    ActivityJournal.Record("tia_list_blocks", null, true, 12, "line " + i + " " + new string('x', 150), null);
                    Log.Info("line " + i + " " + new string('y', 150));
                }
            }
            finally
            {
                Log.Close();
                ChangeLog.MaxBytes = changeMax;
                ActivityJournal.MaxBytes = journalMax;
                Log.MaxBytes = logMax;
            }
            try
            {
                foreach (var file in new[] { ChangeLog.FilePath, ActivityJournal.FilePath, log })
                {
                    var name = Path.GetFileName(file);
                    var kept = Directory.GetFiles(dir, name + "*").Select(Path.GetFileName).OrderBy(n => n).ToArray();
                    Assert.Equal(new[] { name, name + ".1" }, kept);                      // never a third file
                    var allowed = limit + (file == log ? 70 * 1024 : 2048);   // bridge.log checks its size every 64 KB written
                    foreach (var f in kept)
                        Assert.True(new FileInfo(Path.Combine(dir, f)).Length <= allowed, f + " is " + new FileInfo(Path.Combine(dir, f)).Length + " bytes");
                }
                Assert.Empty(Directory.GetFiles(dir, "~*.tmp"));
                // the newest entries are still read, across the two files
                Assert.Contains(ChangeLog.Read(new[] { ChangeLog.FilePath }, DateTime.MinValue), e => e.Block == "Block" + (lines - 1));
                Assert.Contains(ActivityJournal.Read(new[] { ActivityJournal.FilePath }), e => e.Summary.StartsWith("line " + (lines - 1) + " "));
                Assert.Contains("line " + (lines - 1) + " ", File.ReadAllText(log));
            }
            finally { ActivityJournal.FilePath = journal; }
        }

        [Fact]
        public void The_cross_reference_cache_is_one_file_per_plc_however_often_it_is_saved()
        {
            // the fourth file that grows with use: saved again after every change, written whole each time, so its size is
            // the project's, not the day's
            var path = Path.Combine(XrefIndex.Root, "Line1", "PLC_1.json");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            XrefIndex.PlcIndex Index(int blocks) => new XrefIndex.PlcIndex
            {
                Format = 1, Project = "Line1", Plc = "PLC_1", Updated = DateTime.Now,
                Blocks = Enumerable.Range(0, blocks).ToDictionary(i => "B" + i, i => new XrefIndex.BlockEntry { Name = "B" + i, BlockType = "FC", Modified = "x" }),
            };
            for (var i = 0; i < 50; i++) XrefIndex.Save(path, Index(200 + i));
            XrefIndex.Save(path, Index(10));                                         // a project that got smaller
            Assert.Equal(new[] { "PLC_1.json" }, Directory.GetFiles(Path.GetDirectoryName(path)!).Select(Path.GetFileName));
            Assert.Equal(10, XrefIndex.Load(path)!.Blocks.Count);
            Assert.True(new FileInfo(path).Length < 4096, "the cache is " + new FileInfo(path).Length + " bytes for 10 blocks");
        }

        [Fact]
        public void A_change_log_line_goes_in_while_another_bridge_has_the_file_open()
        {
            // File.AppendAllText does not share writing: the second bridge's line was lost with "being used by another process"
            ChangeLog.Record(null, null, "First", ChangeLog.Kinds.Tags, "TagTable", "b1", "tia_write_tags");
            using (var other = new FileStream(ChangeLog.FilePath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
            {
                other.Seek(0, SeekOrigin.End);
                ChangeLog.Record(null, null, "Second", ChangeLog.Kinds.Tags, "TagTable", "b2", "tia_write_tags");
            }

            var lines = File.ReadAllLines(ChangeLog.FilePath);
            Assert.Equal(2, lines.Length);
            Assert.Contains("\"Second\"", lines[1]);
        }

        [Fact]
        public void Remembered_folders_from_two_processes_at_once_are_all_kept()
        {
            // before: each loaded, changed and saved on its own, and one's entry was lost
            var threads = Enumerable.Range(0, 2).Select(t => new Thread(() =>
            {
                for (var i = 0; i < 40; i++) Backups.UpdateWanted(map => { map["P|PLC_1|B" + t + "_" + i] = "F" + t; return true; });
            })).ToList();
            threads.ForEach(t => t.Start());
            threads.ForEach(t => t.Join());

            Assert.Equal(80, Backups.ReadWanted().Count);
        }

        [Fact]
        public void Remembered_folders_that_cannot_be_read_are_not_saved_over()
        {
            Directory.CreateDirectory(Backups.Root);
            File.WriteAllText(Backups.WantedFile, "{ not json");

            Backups.UpdateWanted(map => { map["P|PLC_1|Block"] = "Folder"; return true; });

            Assert.Equal("{ not json", File.ReadAllText(Backups.WantedFile));
            Assert.Null(Backups.ReadWanted());
        }

        [Fact]
        public void The_cross_reference_cache_is_saved_while_another_bridge_saves_and_reads_it()
        {
            var path = Path.Combine(XrefIndex.Root, "P", "PLC_1.json");
            XrefIndex.Save(path, new XrefIndex.PlcIndex { Plc = "PLC_1", Format = 1 });

            // the other bridge is writing its ".tmp" (before, both used the same one) and reading the cache for a moment
            using (new FileStream(path + ".tmp", FileMode.Create, FileAccess.Write, FileShare.None))
            {
                var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using (new Timer(_ => reader.Dispose(), null, 100, Timeout.Infinite))
                    XrefIndex.Save(path, new XrefIndex.PlcIndex { Plc = "PLC_1", Format = 2 });
                reader.Dispose();
            }

            Assert.Equal(2, XrefIndex.Load(path).Format);
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path), "~*.tmp"));
        }
    }
}
