using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using TiaMcpBridge.Tia;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>Backups are never deleted automatically, so tia_list_backups and restoring by id must stay fast with thousands.</summary>
    public class BackupScaleTests : IDisposable
    {
        readonly string dir = Path.Combine(Path.GetTempPath(), "tia-mcp-tests", "backups-" + Guid.NewGuid().ToString("N"));
        readonly string before = null;

        public BackupScaleTests()
        {
            Backups.Root = dir;
            var plcDir = Path.Combine(dir, "Line1", "PLC_1");
            Directory.CreateDirectory(plcDir);
            var start = new DateTime(2026, 1, 1);
            for (var i = 0; i < 5000; i++)
            {
                var created = start.AddMinutes(i * 7);
                var id = created.ToString("yyyyMMdd-HHmmss-fff") + "_Block" + (i % 300);
                var entry = new Backups.Entry { Id = id, Block = "Block" + (i % 300), Kind = "block", BlockType = "FB", Language = "LAD",
                                                Project = "Line1", Plc = "PLC_1", Reason = "before replacement", Created = created };
                File.WriteAllText(Path.Combine(plcDir, id + ".json"), JsonSerializer.Serialize(entry));
                File.WriteAllText(Path.Combine(plcDir, id + ".xml"), "<Document />");
            }
        }

        public void Dispose()
        {
            Backups.Root = before;
            try { Directory.Delete(dir, true); } catch { }
        }

        [Fact]
        public void The_folder_size_counts_every_file_and_reads_as_text()
        {
            // the dashboard shows it next to the count: 5000 backups of a .json and a 12-byte .xml each
            var expected = new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
            Assert.Equal(expected, Backups.FolderSize());
            Assert.Equal("1 KB", Backups.SizeText(12));
            Assert.Equal("850 KB", Backups.SizeText(850 * 1024));
            Assert.Equal("10.2 MB", Backups.SizeText((long)(10.2 * 1024 * 1024)));
            Assert.Equal("6.0 GB", Backups.SizeText(6L * 1024 * 1024 * 1024));
        }

        [Fact]
        public void Five_thousand_backups_list_and_find_quickly()
        {
            // before: 4.2 s to list and about 1 s for every Find (each parsed all 5000). Counted in files read, not in time:
            // a busy machine made a timing assertion fail (reviewer, 2026-12-10)
            var ids = Directory.GetFiles(Path.Combine(dir, "Line1", "PLC_1"), "*.json").Select(Path.GetFileNameWithoutExtension)
                               .Where((id, i) => i % 250 == 0).ToList();
            Assert.Equal(20, ids.Count);
            var read = Backups.FilesRead;
            foreach (var id in ids) Assert.Equal(id, Backups.Find(id).Id);
            Assert.Equal(20, Backups.FilesRead - read);                                                // each find reads its own file only

            read = Backups.FilesRead;
            var all = Backups.List("Line1", "PLC_1", null);
            Assert.Equal(5000, all.Count);
            Assert.Equal("Block" + (4999 % 300), all[0].Block);                                       // newest first
            Assert.Equal(5000 - 20, Backups.FilesRead - read);                                         // the 20 found are not read again

            read = Backups.FilesRead;
            Assert.Equal(5000, Backups.List("Line1", "PLC_1", null).Count);
            Assert.Equal(0, Backups.FilesRead - read);                                                 // each .json is read once per process

            // a backup deleted meanwhile is not listed from memory
            Backups.Delete(all[0]);
            Assert.Equal(4999, Backups.List("Line1", "PLC_1", null).Count);
            Assert.Throws<UserError>(() => Backups.Find(all[0].Id));
        }
    }
}
