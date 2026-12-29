using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json.Nodes;
using TiaMcpBridge.Mcp;
using TiaMcpBridge.Tia;
using TiaMcpBridge.Tools;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>Opening a project archive (backlog item 21): into a new or empty folder, everything else refused before TIA Portal is asked.</summary>
    public class ProjectArchiveTests : IDisposable
    {
        const string ProjectFile = "<?xml version=\"1.0\"?>\n<Data Type=\"Project\" Name=\"Line1\">\n";
        readonly string workDir = Path.Combine(Path.GetTempPath(), "tia-mcp-tests", Guid.NewGuid().ToString("N").Substring(0, 8));
        readonly TiaSession session = new TiaSession();
        readonly McpServer server;

        public ProjectArchiveTests()
        {
            OpennessRuntime.ConfiguredDll = Path.Combine(AppContext.BaseDirectory, "Siemens.Engineering.dll");
            Late.CallStatic(OpennessRuntime.RequireType("Siemens.Engineering.TiaPortal"), "ResetSimulation");
            Directory.CreateDirectory(workDir);
            ActivityJournal.FilePath = Path.Combine(workDir, "activity.jsonl");
            server = new McpServer(ToolCatalog.Build(session, readOnly: false), ToolCatalog.Instructions);
        }

        public void Dispose()
        {
            Stops(null);
            DiskRoom.FreeForTest = null;
            session.Dispose();
            try { Directory.Delete(workDir, true); } catch { }
        }

        static void Stops(string error) => OpennessRuntime.RequireType("Siemens.Engineering.ProjectComposition").GetField("RetrieveStops").SetValue(null, error);

        void Connect() => Assert.False(Raw(server, "tia_connect", new JsonObject { ["mode"] = "start", ["with_ui"] = false }).error);

        static (bool error, string text) Raw(McpServer on, string tool, JsonObject args)
        {
            var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = args } };
            var result = JsonNode.Parse(on.HandleLine(request.ToJsonString())!.ToJsonString())!["result"]!;
            return (result["isError"]?.GetValue<bool>() ?? false, result["content"]![0]!["text"]!.GetValue<string>());
        }

        string Zap(string name = "Line1.zap19", string project = ProjectFile, string inside = "System/PEData.plf")
        {
            var path = Path.Combine(workDir, name);
            using (var stream = File.Create(path))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
                foreach (var (file, text) in new[] { ("Line1.ap19", project), (inside, new string('x', 5000)) })
                    using (var writer = new StreamWriter(zip.CreateEntry(file).Open())) writer.Write(text);
            return path;
        }

        (bool error, string text) Open(string path, string to, bool upgrade = false)
        {
            var args = new JsonObject { ["path"] = path };
            if (to != null) args["retrieve_to"] = to;
            if (upgrade) args["upgrade"] = true;
            return Raw(server, "tia_open_project", args);
        }

        string Refused(string path, string to)
        {
            var (error, text) = Open(path, to);
            Assert.True(error, text);
            Assert.Empty(session.OpenProjects());
            return text;
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void An_archive_is_unpacked_into_a_new_or_an_empty_folder_and_stays_as_it_was(bool there)
        {
            Connect();
            var zap = Zap();
            var before = File.ReadAllBytes(zap);
            var written = File.GetLastWriteTimeUtc(zap);
            var to = Path.Combine(workDir, "Out");
            if (there) Directory.CreateDirectory(to);
            var (error, text) = Open(zap, to);
            Assert.False(error, text);
            var answer = JsonNode.Parse(text)!;
            Assert.Equal(Path.Combine(to, "Line1", "Line1.ap19"), answer["path"]!.GetValue<string>());
            Assert.Contains("not changed", answer["retrieved_from"]!.GetValue<string>());
            Assert.Equal(before, File.ReadAllBytes(zap));
            Assert.Equal(written, File.GetLastWriteTimeUtc(zap));
            Assert.Single(session.OpenProjects());
        }

        [Fact]
        public void Without_a_folder_or_with_one_that_does_not_fit_nothing_is_unpacked()
        {
            Connect();
            var zap = Zap();
            Assert.Contains("retrieve_to='<that folder>'", Refused(zap, null));
            Assert.Contains("must be a full path", Refused(zap, "Out"));
            Assert.Contains("names a file", Refused(zap, zap));

            var full = Path.Combine(workDir, "Full");
            Directory.CreateDirectory(Path.Combine(full, "Sub"));                                            // an empty folder in it is enough
            Assert.Contains("is not empty", Refused(zap, full));
            Assert.Equal(new[] { Path.Combine(full, "Sub") }, Directory.GetFileSystemEntries(full));

            var project = Path.Combine(workDir, "Line1.ap19");
            File.WriteAllText(project, ProjectFile);
            Assert.Contains("only for a project archive", Refused(project, Path.Combine(workDir, "Out")));
            Assert.False(Directory.Exists(Path.Combine(workDir, "Out")));
        }

        [Fact]
        public void A_damaged_archive_a_full_disk_and_a_path_too_long_are_seen_before_TIA_Portal_is_asked()
        {
            Connect();
            var zap = Zap();
            var to = Path.Combine(workDir, "Out");
            DiskRoom.FreeForTest = _ => 100L * 1024 * 1024;
            var text = Refused(zap, to);
            Assert.Contains("not enough room", text);
            Assert.Contains("100 MB are free", text);
            DiskRoom.FreeForTest = null;

            Assert.Contains("too long for this archive", Refused(Zap("Deep.zap19", inside: "System/" + new string('d', 240)), to));

            var cut = Path.Combine(workDir, "Cut.zap19");
            File.WriteAllBytes(cut, File.ReadAllBytes(zap).Take(200).ToArray());                             // copied halfway
            Assert.Contains("is damaged or not a TIA Portal project archive", Refused(cut, to));
            File.WriteAllText(cut, "");
            Assert.Contains("is damaged or not a TIA Portal project archive", Refused(cut, to));
            Assert.False(Directory.Exists(to));
        }

        [Fact]
        public void A_stop_in_the_middle_says_what_is_left_and_the_next_try_does_not_mix_with_it()
        {
            Connect();
            var zap = Zap();
            var to = Path.Combine(workDir, "Out");
            Stops("The archive could not be read any further.");
            var text = Refused(zap, to);
            Assert.Contains("could not be read any further", text);
            Assert.Contains("incomplete project (1 files)", text);
            Assert.Contains("The archive is as it was", text);
            Stops(null);
            Assert.Contains("is not empty", Refused(zap, to));
            Assert.False(Open(zap, to + "2").error);
        }

        [Fact]
        public void An_open_project_stays_and_nothing_is_unpacked()
        {
            Connect();
            Assert.False(Raw(server, "tia_create_project", new JsonObject { ["directory"] = workDir, ["name"] = "Mine" }).error);
            var to = Path.Combine(workDir, "Out");
            var (error, text) = Open(Zap(), to);
            Assert.True(error);
            Assert.Contains("'Mine' is already open", text);
            Assert.False(Directory.Exists(to));
        }

        [Fact]
        public void A_protected_archive_without_a_log_on_window_says_so()
        {
            Connect();
            var text = Refused(Zap(project: ProjectFile + "protected:Project:Maria:secret\n"), Path.Combine(workDir, "Out"));
            Assert.Contains("is protected", text);
            var project = Path.Combine(workDir, "Out", "Line1", "Line1.ap19");
            Assert.Contains("unpacked completely: next time open " + project, text);                         // everything is there, only nobody logged on
            Assert.DoesNotContain("Delete it", text);
        }

        [Fact]
        public void After_a_wrong_password_the_unpacked_project_is_opened_and_not_unpacked_again()
        {
            var store = LogonStore.FilePath;
            LogonStore.FilePath = Path.Combine(workDir, "logons.json");
            try
            {
                Connect();
                var asked = 0;
                session.LogonProvider = _ => new ProjectLogon { UserName = "Maria", Password = ProjectLogon.Secure(++asked == 1 ? "wrong" : "secret"), UserType = "local" };
                var to = Path.Combine(workDir, "Out");
                var (error, text) = Open(Zap(project: ProjectFile + "protected:Project:Maria:secret\n"), to);
                Assert.False(error, text);
                Assert.Equal(2, asked);
                Assert.Equal(Path.Combine(to, "Line1", "Line1.ap19"), JsonNode.Parse(text)!["path"]!.GetValue<string>());
                Assert.Single(Directory.GetDirectories(to));
            }
            finally { session.LogonProvider = null; LogonStore.FilePath = store; }
        }

        [Fact]
        public void An_archive_with_changed_bytes_is_refused_because_TIA_Portal_would_open_it()
        {
            // V20, 2026-12-29: 400 changed bytes in PEData.plf, and TIA Portal opened the project
            Connect();
            var zap = Path.Combine(workDir, "Bits.zap19");
            using (var stream = File.Create(zap))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
                foreach (var (file, text) in new[] { ("Line1.ap19", ProjectFile), ("System/PEData.plf", new string('x', 5000)) })
                    using (var writer = new StreamWriter(zip.CreateEntry(file, CompressionLevel.NoCompression).Open())) writer.Write(text);
            var bytes = File.ReadAllBytes(zap);
            bytes[bytes.Length / 2] ^= 0x5A;
            File.WriteAllBytes(zap, bytes);
            var to = Path.Combine(workDir, "Out");
            Assert.Contains("'System/PEData.plf' in it is not as it was archived", Refused(zap, to));
            Assert.False(Directory.Exists(to));
        }

        [Fact]
        public void An_archive_without_compression_is_a_folder_and_the_answer_says_what_to_do()
        {
            Connect();
            var folder = Path.Combine(workDir, "Line1.zap19");
            Directory.CreateDirectory(folder);
            Assert.Contains("open the project file (.ap19) in the copy", Refused(folder, Path.Combine(workDir, "Out")));
        }

        [Fact]
        public void Upgrading_an_archive_is_asked_for_and_refused_in_read_only_mode()
        {
            Assert.Contains("V19 project", TiaSession.ProjectVersionMismatch("Line1.zap19", ProjectArchive.MajorOf("Line1.zap19"), 21, upgrade: false));
            Assert.Null(TiaSession.ProjectVersionMismatch("Line1.zap19", 19, 21, upgrade: true));
            Assert.Null(ProjectArchive.MajorOf("Line1.ap19"));
            Assert.Null(ProjectArchive.MajorOf("Line1.zap19.txt"));

            var readOnly = new McpServer(ToolCatalog.Build(session, readOnly: true), ToolCatalog.Instructions);
            var to = Path.Combine(workDir, "Out");
            var (error, text) = Raw(readOnly, "tia_open_project", new JsonObject { ["path"] = Zap(), ["retrieve_to"] = to, ["upgrade"] = true });
            Assert.True(error, text);
            Assert.False(Directory.Exists(to));

            Connect();
            (error, text) = Open(Zap(), to, upgrade: true);
            Assert.False(error, text);
        }
    }
}
