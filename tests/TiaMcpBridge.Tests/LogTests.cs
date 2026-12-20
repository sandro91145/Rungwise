using System;
using System.IO;
using System.Linq;
using Xunit;

namespace TiaMcpBridge.Tests
{
    public class LogTests : IDisposable
    {
        readonly string dir = Path.Combine(Path.GetTempPath(), "tia-mcp-tests", "log-" + Guid.NewGuid().ToString("N"));
        readonly long savedMax = Log.MaxBytes;

        public LogTests() => Directory.CreateDirectory(dir);

        public void Dispose()
        {
            Log.Close();
            Log.MaxBytes = savedMax;
            try { Directory.Delete(dir, true); } catch { }
        }

        static void Fill(int kilobytes, string tag)
        {
            var text = tag + " " + new string('x', 1000);
            for (var i = 0; i < kilobytes; i++) Log.Info(text);
        }

        [Fact]
        public void The_log_rolls_over_and_keeps_one_old_file()
        {
            // with --log the file grew without limit (about 200 KB an hour of steady work in the VM)
            Log.MaxBytes = 200 * 1024;
            var path = Path.Combine(dir, "bridge.log");
            Log.Init(path);
            Fill(700, "first");
            Log.Close();

            var size = new FileInfo(path).Length;
            Assert.True(size <= Log.MaxBytes + 70 * 1024, "bridge.log is " + size + " bytes");
            Assert.True(File.Exists(path + ".1"));
            Assert.True(new FileInfo(path + ".1").Length > Log.MaxBytes);
            Assert.Equal(new[] { "bridge.log", "bridge.log.1" }, Directory.GetFiles(dir).Select(Path.GetFileName).OrderBy(n => n));
            Assert.Contains("first", File.ReadAllText(path));

            // a big log from before is rolled over at start
            File.WriteAllText(path, new string('y', 300 * 1024));
            Log.Init(path);
            Log.Info("after start");
            Log.Close();
            Assert.Contains("after start", File.ReadAllText(path));
            Assert.Equal(300 * 1024, new FileInfo(path + ".1").Length);
        }

        [Fact]
        public void A_log_another_bridge_rolled_over_is_not_rolled_again()
        {
            // two bridges share one log: the second must not rename the fresh file the first started, or the old lines are lost
            Log.MaxBytes = 100 * 1024;
            var path = Path.Combine(dir, "bridge.log");
            Log.Init(path);
            Fill(90, "mine");
            File.Move(path, path + ".1");                                   // what the other bridge does when it rolls over
            File.WriteAllText(path, "other bridge\n");
            Fill(80, "later");                                              // still into the renamed file, until the next check
            Log.Info("after the check");
            Log.Close();

            Assert.StartsWith("other bridge", File.ReadAllText(path));      // the other bridge's new file was kept
            Assert.Contains("after the check", File.ReadAllText(path));
            Assert.Contains("mine", File.ReadAllText(path + ".1"));
        }

        [Fact]
        public void Lines_of_another_bridge_are_not_overwritten()
        {
            // FileMode.Append goes to the end only when the file is opened: with two bridges each wrote at its own position, over
            // the other's lines (the VM's shared log kept 182 of ~920 lines of one bridge)
            var path = Path.Combine(dir, "bridge.log");
            Log.Init(path);
            for (var i = 0; i < 20; i++)
            {
                Log.Info("mine " + i);
                using (var other = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                {
                    other.Seek(0, SeekOrigin.End);
                    var bytes = System.Text.Encoding.UTF8.GetBytes("other bridge " + i + Environment.NewLine);
                    other.Write(bytes, 0, bytes.Length);
                }
            }
            Log.Close();

            string text;
            using (var read = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var reader = new StreamReader(read)) text = reader.ReadToEnd();
            var lines = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(40, lines.Length);
            for (var i = 0; i < 20; i++)
            {
                Assert.EndsWith("mine " + i, lines[2 * i]);
                Assert.Equal("other bridge " + i, lines[2 * i + 1]);
            }
        }

        [Fact]
        public void Every_bridge_names_the_same_mutex_for_a_log()
        {
            var name = Log.MutexName(@"C:\Users\x\AppData\Local\TiaMcpBridge\bridge.log");
            Assert.Equal(@"Local\TiaMcpBridge.Log.C__USERS_X_APPDATA_LOCAL_TIAMCPBRIDGE_BRIDGE.LOG", name);
            Assert.Equal(name, Log.MutexName(@"c:\users\x\appdata\local\tiamcpbridge\bridge.log"));
        }
    }
}
