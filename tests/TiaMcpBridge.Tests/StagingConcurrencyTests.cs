using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TiaMcpBridge.Mcp;
using TiaMcpBridge.Tia;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>
    /// The app and the server (and a second server) share the staging folder: one applies or discards while the other
    /// stages, lists and reads payloads. Threads with their own file handles behave like the two processes here.
    /// </summary>
    public class StagingConcurrencyTests : IDisposable
    {
        readonly string root = Path.Combine(Path.GetTempPath(), "tia-mcp-tests", "staging-race-" + Guid.NewGuid().ToString("N"));

        public StagingConcurrencyTests() { Staging.Root = root; }

        public void Dispose()
        {
            Staging.Root = TestIsolation.StagingRoot;
            try { Directory.Delete(root, true); } catch { }
        }

        [Fact]
        public void A_finished_change_is_deleted_a_month_after_it_finished_a_pending_or_failed_one_stays()
        {
            // reviewer, 2026-12-21: a week of tests left 1,700 finished changes, read on every refresh of the app
            Staging.Item Aged(string status, int daysAgo)
            {
                var item = NewChange();
                var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(item.JsonPath))!;
                json["status"] = status;
                json["done"] = status == Staging.States.Pending ? null : DateTime.Now.AddDays(-daysAgo);
                File.WriteAllText(item.JsonPath, json.ToJsonString());
                return item;
            }
            var applied = Aged(Staging.States.Applied, 31);
            var discarded = Aged(Staging.States.Discarded, 31);
            var recent = Aged(Staging.States.Applied, 29);
            var failed = Aged(Staging.States.Failed, 200);
            var pending = Aged(Staging.States.Pending, 0);
            var left = Staging.Listed(null, null).Select(i => i.Id).ToList();
            Assert.Equal(new[] { recent.Id, failed.Id, pending.Id }.OrderBy(x => x), left.OrderBy(x => x));
            Assert.True(File.Exists(Path.Combine(root, "done", recent.Id + ".json")));                 // finished: out of the way
            recent = Staging.Find(recent.Id);
            Assert.False(File.Exists(applied.JsonPath) || File.Exists(applied.PayloadPath) || File.Exists(discarded.PayloadPath));
            Assert.True(File.Exists(failed.PayloadPath) && File.Exists(recent.PayloadPath) && File.Exists(pending.PayloadPath));
        }

        static Staging.Item NewChange(string payload = "[]") =>
            Staging.Stage(null, null, "tia_write_tags", Staging.Kinds.Tags, payload, i => { i.Targets.Add("Table_" + i.Id); i.Table = "Table_" + i.Id; });

        static string Payload(int n) => new string('x', n % 2 == 0 ? 40000 : 10) + "|" + n + "|END";

        [Fact]
        public void Writing_while_the_other_process_reads_never_fails_hides_the_change_or_gives_half_a_file()
        {
            var item = NewChange(Payload(0));
            var problems = new List<string>();
            // 3 s, and longer on a busy machine until there are enough rounds (15 writes in 3 s with both suites at once, 2026-12-23)
            var (until, atMost) = (DateTime.UtcNow.AddSeconds(3), DateTime.UtcNow.AddSeconds(30));
            int writes = 0, reads = 0;
            bool GoOn() => DateTime.UtcNow < until || (DateTime.UtcNow < atMost && (Volatile.Read(ref writes) <= 20 || Volatile.Read(ref reads) <= 20));

            var writer = Task.Run(() =>
            {
                for (var n = 1; GoOn(); n++)
                {
                    try
                    {
                        item.Summary = new string('s', n % 2 == 0 ? 50000 : 5) + n;        // a big and a small json in turn
                        Staging.Save(item);
                        Staging.UpdatePayload(item, Payload(n), null);
                        writes++;
                    }
                    catch (Exception e) { lock (problems) problems.Add("write: " + e.GetType().Name + ": " + e.Message); }
                }
            });
            var reader = Task.Run(() =>
            {
                while (GoOn())
                {
                    try
                    {
                        var listed = Staging.List().FirstOrDefault(i => i.Id == item.Id);
                        if (listed == null) { lock (problems) problems.Add("read: the change was missing from the list"); continue; }
                        var payload = Staging.Payload(listed);
                        if (!payload.EndsWith("|END")) lock (problems) problems.Add("read: half a payload (" + payload.Length + " chars)");
                        reads++;
                    }
                    catch (Exception e) { lock (problems) problems.Add("read: " + e.GetType().Name + ": " + e.Message); }
                }
            });
            Task.WaitAll(writer, reader);

            Assert.True(writes > 20 && reads > 20, "too few rounds: " + writes + " writes, " + reads + " reads");
            Assert.True(problems.Count == 0, problems.Count + " problems in " + writes + " writes / " + reads + " reads, e.g.\n" +
                                             string.Join("\n", problems.Distinct().Take(5)));
            Assert.Empty(Directory.GetFiles(root).Where(f => !f.EndsWith(".json") && !f.EndsWith(".payload")));   // no temp files left
        }

        [Fact]
        public void A_change_being_applied_in_the_other_process_is_neither_applied_again_nor_discarded()
        {
            var item = NewChange();
            var claimed = new ManualResetEventSlim();
            var done = new ManualResetEventSlim();
            var app = Task.Run(() =>                                           // the app is applying it right now (its own thread)
            {
                using (Staging.Claim(item)) { claimed.Set(); done.Wait(); }
            });
            claimed.Wait();
            try
            {
                var other = Staging.Find(item.Id);                             // Claude's view of the same change
                var apply = Assert.Throws<UserError>(() => Staging.Apply(null, other));
                Assert.Contains("being applied or discarded right now", apply.Message);
                Assert.Throws<UserError>(() => Staging.Discard(other));
                Assert.Throws<UserError>(() => Staging.UpdatePayload(other, "[1]", "more"));
            }
            finally { done.Set(); app.Wait(); }
            Assert.Equal(Staging.States.Pending, Staging.Find(item.Id).Status);   // nothing happened to it
            Assert.Equal("[]", Staging.Payload(item));

            Staging.Discard(Staging.Find(item.Id));                            // once the other side is done, it works again
            Assert.Equal(Staging.States.Discarded, Staging.Find(item.Id).Status);
            Assert.False(File.Exists(Path.Combine(root, item.Id + ".lock")));
        }

        [Fact]
        public void A_stale_copy_of_a_change_the_other_process_finished_is_not_applied()
        {
            var item = NewChange();
            var stale = Staging.Find(item.Id);                                 // the app's list, loaded before
            Staging.Discard(Staging.Find(item.Id));                            // Claude discards it meanwhile
            var e = Assert.Throws<UserError>(() => Staging.Apply(null, stale));
            Assert.Contains("discarded", e.Message);
        }

        [Fact]
        public void A_finished_change_moves_to_done_and_is_still_found_and_never_done_again()
        {
            var item = NewChange("[1]");
            var stale = Staging.Find(item.Id);                                 // the other process still has it as pending
            Staging.Discard(Staging.Find(item.Id));
            Staging.List();                                                    // the listing puts it away
            Assert.Empty(Directory.GetFiles(root, "*.json").Concat(Directory.GetFiles(root, "*.payload")));
            Assert.Empty(Staging.List());
            Assert.Equal(Staging.States.Discarded, Staging.Find(item.Id).Status);                      // an id from before the move
            Assert.Contains("is discarded, not pending", Assert.Throws<UserError>(() => Staging.Apply(null, stale)).Message);
            Assert.Contains("already discarded", Assert.Throws<UserError>(() => Staging.Discard(NewCopy(stale))).Message);
            Assert.Throws<UserError>(() => Staging.UpdatePayload(NewCopy(stale), "[2]", "more"));
            Assert.Empty(Directory.GetFiles(root, "*.json"));                                          // none of them brought it back
            Assert.Equal("[1]", Staging.Payload(NewCopy(stale)));                                      // the app shows it from its old list
            Assert.Throws<UserError>(() => Staging.Find("..\\" + item.Id));
        }

        static Staging.Item NewCopy(Staging.Item of) => new Staging.Item { Id = of.Id, Dir = Staging.Root, Status = Staging.States.Pending, Kind = of.Kind, Targets = of.Targets };

        [Fact]
        public void A_finished_change_whose_record_cannot_be_read_is_not_applied_again()
        {
            var item = NewChange("[1]");
            var stale = Staging.Find(item.Id);
            Staging.Discard(Staging.Find(item.Id));
            Staging.List();
            Assert.Equal("[1]", Staging.Payload(stale));                                               // the app compares it first: that finds it in done
            File.WriteAllText(Path.Combine(root, "done", item.Id + ".json"), "{ cut off");
            Staging.ForgetDone();
            Assert.Contains("was finished before", Assert.Throws<UserError>(() => Staging.Apply(null, stale)).Message);
        }

        [Fact]
        public void A_move_cut_off_between_its_two_files_is_finished_by_the_next_listing()
        {
            var item = NewChange("[1]");
            Staging.Discard(Staging.Find(item.Id));
            var done = Directory.CreateDirectory(Path.Combine(root, "done")).FullName;
            if (File.Exists(item.PayloadPath)) File.Move(item.PayloadPath, Path.Combine(done, item.Id + ".payload"));   // the payload goes first
            Assert.Equal("[1]", Staging.Payload(Staging.Find(item.Id)));
            Staging.List();
            Assert.Equal(new[] { item.Id + ".json", item.Id + ".payload" }, Directory.GetFiles(done).Select(Path.GetFileName).OrderBy(f => f));
            Assert.Empty(Directory.GetFiles(root));
        }

        [Fact]
        public void The_waiting_ones_are_listed_first_then_the_failed_ones_and_the_last_few_finished()
        {
            Staging.Item With(string status, int minutesAgo)
            {
                var item = NewChange();
                item.Status = status;
                item.Done = status == Staging.States.Pending ? (DateTime?)null : DateTime.Now.AddMinutes(-minutesAgo);
                Staging.Save(item);
                if (status != Staging.States.Pending) File.SetLastWriteTime(item.JsonPath, item.Done!.Value);
                return item;
            }
            var first = With(Staging.States.Pending, 0);
            var finished = Enumerable.Range(1, 30).Select(n => With(n % 2 == 0 ? Staging.States.Applied : Staging.States.Discarded, n)).ToList();
            var failed = With(Staging.States.Failed, 500);
            var second = With(Staging.States.Pending, 0);
            Assert.Equal(new[] { first.Id, second.Id, failed.Id }.Concat(finished.Take(Staging.Few).Select(i => i.Id)), Staging.Listed(null, null).Select(i => i.Id));
            Assert.Equal(33, Staging.Listed(null, null, all: true).Count);
            Assert.Equal(3 + 19, Staging.Listed(null, null, since: DateTime.Now.AddMinutes(-19.5)).Count);
            Assert.Equal(3, Directory.GetFiles(root, "*.json").Length);                                // waiting and failed ones stay where they are
        }

#if NETFRAMEWORK
        [Fact]
        public void Two_real_processes_finishing_and_moving_the_same_changes_lose_none()
        {
            if (!System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows)) return;
            var all = Enumerable.Range(0, 120).Select(n => NewChange("[" + n + "]").Id).ToList();
            var script = Path.Combine(root, "other.ps1");
            // (AssemblyResolve: the program's own .config, which names its libraries' versions, does not count in PowerShell)
            // each process has all 120 in another order: discards what it can, lists in between (which moves the finished ones)
            File.WriteAllText(script, @"param($exe, $root, $data, [int]$seed)
$ErrorActionPreference = 'Stop'
$dir = [IO.Path]::GetDirectoryName($exe)
[AppDomain]::CurrentDomain.add_AssemblyResolve([ResolveEventHandler]{ param($o, $e) $p = [IO.Path]::Combine($dir, $e.Name.Split(',')[0] + '.dll'); if ([IO.File]::Exists($p)) { [Reflection.Assembly]::LoadFrom($p) } else { $null } })
$a = [Reflection.Assembly]::LoadFrom($exe); $f = [Reflection.BindingFlags]'Static,Public,NonPublic'
$a.GetType('TiaMcpBridge.Setup.SetupPaths').GetProperty('Folder', $f).SetValue($null, [Func[Environment+SpecialFolder,string]]{ param($x) [IO.Path]::Combine($data, [string]$x) })
$s = $a.GetType('TiaMcpBridge.Tia.Staging'); $s.GetProperty('Root', $f).SetValue($null, $root)
$find = $s.GetMethod('Find', $f); $discard = $s.GetMethod('Discard', $f); $list = $s.GetMethod('Listed', $f)
$ids = [IO.Directory]::GetFiles($root, '*.payload') | ForEach-Object { [IO.Path]::GetFileNameWithoutExtension($_) } | Get-Random -SetSeed $seed -Count 1000
[Console]::Out.WriteLine('ready'); [void][Console]::In.ReadLine()
$won = 0; $refused = 0; $n = 0
foreach ($id in $ids) {
  try { $i = $find.Invoke($null, [object[]]@([string]$id)); [void]$discard.Invoke($null, [object[]]@($i.PSObject.BaseObject)); $won++ }
  catch { $m = $_.Exception.GetBaseException().Message; if ($m -like '*already discarded*' -or $m -like '*right now in another window*') { $refused++ } else { 'ERROR ' + $m } }
  if (++$n % 5 -eq 0) { [void]$list.Invoke($null, [object[]]@($null, $null, $false, $null, $null)) }
}
""won $won refused $refused""
");
            var exe = Path.Combine(AppContext.BaseDirectory, "TiaMcpBridge.exe");
            var both = Enumerable.Range(1, 2).Select(seed => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("powershell.exe",
                "-NoProfile -ExecutionPolicy Bypass -File \"" + script + "\" \"" + exe + "\" \"" + root + "\" \"" + Path.Combine(root, "data") + "\" " + seed)
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardInput = true })!).ToList();
            try
            {
                foreach (var p in both) Assert.Equal("ready", p.StandardOutput.ReadLine());
                foreach (var p in both) p.StandardInput.WriteLine("go");
                var said = both.Select(p => p.StandardOutput.ReadToEndAsync()).ToList();
                foreach (var p in both) Assert.True(p.WaitForExit(120000), "not finished in 2 minutes");
                var text = string.Join("\n", said.Select(t => t.Result.Trim()));
                Assert.True(!text.Contains("ERROR"), text);
                Assert.Equal(120, System.Text.RegularExpressions.Regex.Matches(text, @"won (\d+)").Cast<System.Text.RegularExpressions.Match>().Sum(m => int.Parse(m.Groups[1].Value)));   // each by exactly one of them
                Assert.All(System.Text.RegularExpressions.Regex.Matches(text, @"won (\d+)").Cast<System.Text.RegularExpressions.Match>(), m => Assert.NotEqual("0", m.Groups[1].Value));      // and they did run at once
            }
            finally { foreach (var p in both) { try { if (!p.HasExited) p.Kill(); } catch { } p.Dispose(); } }
            while (Staging.List().Count > 0) { }
            var done = Path.Combine(root, "done");
            Assert.Equal(all.OrderBy(i => i, StringComparer.Ordinal), Directory.GetFiles(done, "*.json").Select(Path.GetFileNameWithoutExtension).OrderBy(i => i, StringComparer.Ordinal));
            Assert.Equal(120, Directory.GetFiles(done, "*.payload").Length);
            Assert.All(all, id => Assert.Equal(Staging.States.Discarded, Staging.Find(id).Status));
        }
#endif

        [Fact]
        public void Staging_from_two_processes_at_once_loses_no_change()
        {
            var ids = new System.Collections.Concurrent.ConcurrentBag<string>();
            Parallel.For(0, 4, _ =>
            {
                for (var n = 0; n < 25; n++) ids.Add(NewChange(Payload(n)).Id);
            });
            Assert.Equal(100, ids.Distinct().Count());
            Assert.Equal(100, Staging.List(pendingOnly: true).Count);
        }
    }
}
