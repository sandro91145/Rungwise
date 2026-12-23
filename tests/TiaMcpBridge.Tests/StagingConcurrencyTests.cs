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
            var left = Staging.List().Select(i => i.Id).ToList();
            Assert.Equal(new[] { recent.Id, failed.Id, pending.Id }.OrderBy(x => x), left.OrderBy(x => x));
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
