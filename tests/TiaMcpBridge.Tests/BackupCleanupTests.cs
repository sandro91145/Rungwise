using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using TiaMcpBridge.Tia;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>The dashboard's clean-up button (item 34). Only made-up backups in a temporary folder.</summary>
    public class BackupCleanupTests : IDisposable
    {
        static readonly DateTime Now = new DateTime(2026, 6, 30, 12, 0, 0);
        static readonly HashSet<string> None = new HashSet<string>();
        readonly string dir = Path.Combine(Path.GetTempPath(), "tia-mcp-tests", "cleanup-" + Guid.NewGuid().ToString("N"));

        public BackupCleanupTests()
        {
            Directory.CreateDirectory(Path.Combine(dir, "backups"));
            Backups.Root = Path.Combine(dir, "backups");
            Staging.Root = Path.Combine(dir, "staging");
            ChangeLog.FilePath = Path.Combine(dir, "changes.jsonl");
        }

        public void Dispose()
        {
            Backups.Root = null; Staging.Root = null; ChangeLog.FilePath = null;
            try { Directory.Delete(dir, true); } catch { }
        }

        static Backups.Entry Entry(double daysOld, string block = "Motor", string plc = "PLC_1", string project = "Line1", string? path = @"C:\P\Line1.ap20", string kind = "block")
        {
            var created = Now.AddDays(-daysOld);
            return new Backups.Entry { Id = created.ToString("yyyyMMdd-HHmmss-fff") + "_" + block, Block = block, Kind = kind, BlockType = "FB", Project = project, ProjectPath = path, Plc = plc, Reason = "before replacement", Created = created };
        }

        /// <summary>On the disk, as the bridge writes it.</summary>
        string Put(Backups.Entry e)
        {
            var folder = Path.Combine(Backups.Root, e.Project, e.Plc);
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, e.Id + ".json"), JsonSerializer.Serialize(e));
            File.WriteAllText(Path.Combine(folder, e.Id + ".xml"), "<Document />");
            return Path.Combine(folder, e.Id + ".xml");
        }

        string[] Files() => Directory.GetFiles(dir, "*", SearchOption.AllDirectories).OrderBy(f => f).ToArray();

        [Fact]
        public void Day_30_and_the_20th_are_the_borders()
        {
            var exactly = Entry(30);
            var justOlder = Entry(30 + 1 / 1440.0);
            var older = Enumerable.Range(0, 20).Select(i => Entry(40 + i)).ToList();
            var recent = Enumerable.Range(0, 50).Select(i => Entry(i / 2.0)).ToList();          // however many: none of them goes, and they do not count towards the 20

            Assert.Empty(BackupCleanup.Choose(recent.Concat(older), None, Now));                   // 20 older ones: all stay
            var gone = Assert.Single(BackupCleanup.Choose(recent.Concat(older).Append(exactly).Append(justOlder), None, Now));   // 21: the oldest goes
            Assert.Equal(older[19].Id, gone.Id);
        }

        [Fact]
        public void The_newest_backup_of_a_block_always_stays()
        {
            Assert.Empty(BackupCleanup.Choose(new[] { Entry(2000) }, None, Now));                  // a single old one; whether the block still exists is not asked
            var many = Enumerable.Range(0, 100).Select(i => Entry(1000 + i)).ToList();
            var go = BackupCleanup.Choose(many, None, Now);
            Assert.Equal(80, go.Count);
            Assert.DoesNotContain(go, b => many.Take(20).Contains(b));
            Assert.Equal(many[99].Id, go[0].Id);                                                   // oldest first
        }

        [Fact]
        public void Two_PLCs_projects_or_kinds_with_the_same_name_are_counted_apart()
        {
            IEnumerable<Backups.Entry> Twenty(Func<double, Backups.Entry> make) => Enumerable.Range(0, 20).Select(i => make(100 + i));
            var all = Twenty(d => Entry(d)).Concat(Twenty(d => Entry(d, plc: "PLC_2"))).Concat(Twenty(d => Entry(d, project: "Line2"))).Concat(Twenty(d => Entry(d, path: @"C:\Copy\Line1.ap20")))
                .Concat(Twenty(d => Entry(d, path: null))).Concat(Twenty(d => Entry(d, kind: "tagtable"))).ToList();
            Assert.Empty(BackupCleanup.Choose(all, None, Now));
            var one = Assert.Single(BackupCleanup.Choose(all.Append(Entry(500, block: "MOTOR", plc: "plc_2")), None, Now));   // TIA Portal does not tell upper from lower case
            Assert.Equal("MOTOR", one.Block);
        }

        [Fact]
        public void After_a_clock_set_back_dates_in_the_future_stay_and_do_not_push_others_out()
        {
            var future = Enumerable.Range(1, 30).Select(i => Entry(-i)).ToList();
            var older = Enumerable.Range(0, 20).Select(i => Entry(50 + i)).ToList();
            Assert.Empty(BackupCleanup.Choose(future.Concat(older), None, Now));
        }

        [Fact]
        public void What_was_shown_is_what_goes()
        {
            var paths = Enumerable.Range(0, 25).Select(i => Put(Entry(100 + i))).ToList();
            Put(Entry(3));
            var before = Files();
            var plan = BackupCleanup.Make(Now);
            Assert.Equal(before, Files());                                                          // the preview deletes nothing
            Assert.Equal(5, plan.Go.Count);
            Assert.Equal(21, plan.StayCount);
            Assert.Equal(plan.GoBytes, paths.Skip(20).Sum(p => new FileInfo(p).Length + new FileInfo(Path.ChangeExtension(p, ".json")).Length));
            var result = BackupCleanup.Delete(plan, Now);
            Assert.Equal((5, plan.GoBytes, 0), (result.Deleted, result.Bytes, result.Skipped.Count));
            Assert.Equal(before.Except(paths.Skip(20).SelectMany(p => new[] { p, Path.ChangeExtension(p, ".json") })), Files());
            Assert.Equal(plan.StayBytes, Backups.FolderSize());
            Assert.Empty(BackupCleanup.Make(Now).Go);
        }

        [Fact]
        public void What_changed_since_the_preview_is_looked_at_again()
        {
            var paths = Enumerable.Range(0, 23).Select(i => Put(Entry(100 + i))).ToList();
            var plan = BackupCleanup.Make(Now);
            Assert.Equal(3, plan.Go.Count);
            Stage(Path.GetFileNameWithoutExtension(paths[22]), "pending");                          // another bridge staged a restore of the oldest
            File.Delete(paths[21]);                                                                  // someone deleted one by hand
            var late = Put(Entry(99));                                                               // and one more older one: paths[19] may go now, but was not shown
            var result = BackupCleanup.Delete(plan, Now);
            Assert.Equal(1, result.Deleted);
            Assert.False(File.Exists(paths[20]));
            Assert.True(File.Exists(paths[22]) && File.Exists(paths[19]) && File.Exists(late));
            Assert.Contains(result.Skipped, s => s.Contains("needed now"));
            Assert.Contains(result.Skipped, s => s.Contains("gone already"));
        }

        [Fact]
        public void A_file_in_use_is_named_and_the_rest_goes_on()
        {
            var paths = Enumerable.Range(0, 23).Select(i => Put(Entry(100 + i))).ToList();
            var plan = BackupCleanup.Make(Now);
            using (new FileStream(Path.ChangeExtension(paths[21], ".json"), FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var result = BackupCleanup.Delete(plan, Now);
                Assert.Equal(2, result.Deleted);
                Assert.StartsWith("Motor from ", Assert.Single(result.Skipped));
            }
            Assert.True(File.Exists(paths[21]) && File.Exists(Path.ChangeExtension(paths[21], ".json")));   // both files, not half a backup
        }

        [Fact]
        public void Only_files_the_bridge_wrote_in_its_own_folder_go()
        {
            for (var i = 0; i < 20; i++) Put(Entry(100 + i));
            var folder = Path.Combine(Backups.Root, "Line1", "PLC_1");
            void Odd(string where, string name, Backups.Entry e, bool json = true, bool xml = true)
            {
                Directory.CreateDirectory(where);
                if (json) File.WriteAllText(Path.Combine(where, name + ".json"), JsonSerializer.Serialize(e));
                if (xml) File.WriteAllText(Path.Combine(where, name + ".xml"), "<Document />");
            }
            var e = Entry(900);
            Odd(folder, "my own copy", e);                                                            // renamed by the user
            Odd(Path.Combine(folder, "kept by me"), e.Id, e);                                         // a folder of the user's
            Odd(folder, Entry(901).Id, Entry(901), xml: false);                                       // one of the two files only
            Odd(folder, Entry(902).Id, Entry(902), json: false);
            Odd(Path.Combine(folder, "last-imported"), "Motor", e, json: false);
            var strange = Entry(903); strange.Format = @"x\..\..\y"; Odd(folder, strange.Id, strange);
            var undated = Entry(904); undated.Created = default; Odd(folder, undated.Id, undated);
            File.WriteAllText(Path.Combine(folder, "notes.txt"), "mine");
            var before = Files();
            var plan = BackupCleanup.Make(Now);
            Assert.Empty(plan.Go);
            BackupCleanup.Delete(plan, Now);
            Assert.Equal(before, Files());
        }

        [Fact]
        public void A_link_is_not_followed()
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return;                       // mklink
            var outside = Path.Combine(dir, "outside");
            Directory.CreateDirectory(outside);
            for (var i = 0; i < 25; i++)
            {
                var moved = Put(Entry(100 + i, plc: "PLC_9"));
                foreach (var f in new[] { moved, Path.ChangeExtension(moved, ".json") }) File.Move(f, Path.Combine(outside, Path.GetFileName(f)));
            }
            var link = Path.Combine(Backups.Root, "Line1", "PLC_9");
            Directory.Delete(link);
            using (var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", "/d /c mklink /J \"" + link + "\" \"" + outside + "\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!) p.WaitForExit();
            Assert.True((File.GetAttributes(link) & FileAttributes.ReparsePoint) != 0);
            try { Assert.Empty(BackupCleanup.Make(Now).Go); }
            finally { Directory.Delete(link); }                                                       // the link only
            Assert.Equal(50, Directory.GetFiles(outside).Length);
        }

        void Stage(string backup, string status, DateTime? saved = null)
        {
            Directory.CreateDirectory(Staging.Root);
            var item = new Staging.Item { Id = Guid.NewGuid().ToString("N"), Backup = backup, Status = status, Saved = saved, Dir = Staging.Root };
            File.WriteAllText(Path.Combine(Staging.Root, item.Id + ".json"), JsonSerializer.Serialize(item));
        }

        [Fact]
        public void What_a_pending_change_or_an_undo_needs_stays()
        {
            Stage("waits", "pending"); Stage("failed", "failed"); Stage("unsaved", "applied"); Stage("saved", "applied", Now); Stage("thrown away", "discarded");
            File.WriteAllText(Path.Combine(Staging.Root, "half.json"), "{ \"id\": \"x\", \"backup\": \"in half a file\", \"stat");
            string Line(DateTime t, string block, string backup) => JsonSerializer.Serialize(new Dictionary<string, object> { ["time"] = t.ToString("yyyy-MM-ddTHH:mm:ss.fff"), ["project"] = "Line1", ["plc"] = "PLC_1", ["block"] = block, ["kind"] = "changed", ["backup"] = backup });
            File.WriteAllLines(ChangeLog.FilePath, new[] { Line(Now.AddDays(-90), "Motor", "before the start"), Line(Now.AddDays(-50), "Motor", "seen"), Line(Now.AddDays(-40), "Motor", "not seen"), Line(Now.AddDays(-50), "Valve", "never looked at") });
            var key = ChangeLog.Read(new[] { ChangeLog.FilePath }, DateTime.MinValue).First(c => c.Block == "Motor").Key;
            var needed = BackupCleanup.Needed(new[] { Staging.Root }, new[] { ChangeLog.FilePath }, Now.AddDays(-60), new Dictionary<string, DateTime> { [key] = Now.AddDays(-45) });
            Assert.Equal(new[] { "failed", "in half a file", "never looked at", "not seen", "unsaved", "waits" }, needed.OrderBy(i => i, StringComparer.Ordinal));

            var old = Enumerable.Range(0, 22).Select(i => Entry(100 + i)).ToList();
            Assert.Equal(old[20].Id, Assert.Single(BackupCleanup.Choose(old, new HashSet<string> { old[21].Id }, Now)).Id);
        }

        [Fact]
        public void When_it_cannot_be_read_what_is_needed_nothing_goes()
        {
            var paths = Enumerable.Range(0, 23).Select(i => Put(Entry(100 + i))).ToList();
            var plan = BackupCleanup.Make(Now);
            Stage("x", "pending");
            using (new FileStream(Directory.GetFiles(Staging.Root)[0], FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Assert.Contains("Nothing was deleted", Assert.Throws<UserError>(() => BackupCleanup.Delete(plan, Now)).Message);
            Assert.All(paths, p => Assert.True(File.Exists(p)));
        }

        [Fact]
        public void Claude_has_no_tool_for_it()
        {
            using var session = new TiaSession();
            Assert.DoesNotContain(TiaMcpBridge.Tools.ToolCatalog.Build(session, readOnly: false), t => t.Name.Contains("clean") || t.Name.Contains("delete_backup"));
        }

#if NETFRAMEWORK
        [Fact]
        public void The_window_says_what_goes_and_Enter_and_Esc_mean_no()
        {
            Exception? failed = null;
            var thread = new System.Threading.Thread(() =>
            {
                try
                {
                    var plan = new BackupCleanup.Plan { Go = Enumerable.Range(0, 5000).Select(i => Entry(100 + i)).ToList(), GoBytes = 10 * 1024 * 1024, StayCount = 1, StayBytes = 2048 };
                    using var form = new TiaMcpBridge.Setup.CleanupForm(plan);
                    Assert.Equal(form.No, form.AcceptButton);
                    Assert.Equal(form.No, form.CancelButton);
                    Assert.Equal(System.Windows.Forms.DialogResult.No, form.No.DialogResult);
                    Assert.Equal(5000, form.List.VirtualListSize);
                    Assert.StartsWith("5000 backups go (10.0 MB). 1 backup stays; the backup folder is then 2 KB.", form.Summary.Text);
                    Assert.Contains("cannot be undone", form.Summary.Text);
                    if (Environment.GetEnvironmentVariable("RUNGWISE_SHOT") is string shot)
                    {
                        form.Show(); System.Windows.Forms.Application.DoEvents();
                        using var bmp = new System.Drawing.Bitmap(form.Width, form.Height);
                        form.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, form.Width, form.Height)); bmp.Save(shot);
                    }
                }
                catch (Exception e) { failed = e; }
            });
            thread.SetApartmentState(System.Threading.ApartmentState.STA);
            thread.Start(); thread.Join();
            Assert.Null(failed);
        }
#endif
    }
}
