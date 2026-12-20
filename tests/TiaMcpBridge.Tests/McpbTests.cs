using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json.Nodes;
using TiaMcpBridge.Setup;
using Xunit;

namespace TiaMcpBridge.Tests
{
    public class McpbTests : IDisposable
    {
        readonly string dir = Path.Combine(Path.GetTempPath(), "tia-mcp-mcpb-tests", Guid.NewGuid().ToString("N"));

        public McpbTests() => Directory.CreateDirectory(dir);

        public void Dispose()
        {
            try { Directory.Delete(dir, true); } catch { }
        }

        [Fact]
        public void Extension_contains_manifest_icon_and_program_files()
        {
            var program = Path.Combine(dir, "program");
            Directory.CreateDirectory(program);
            File.WriteAllText(Path.Combine(program, "TiaMcpBridge.exe"), "exe");
            File.WriteAllText(Path.Combine(program, "System.Text.Json.dll"), "dll");
            File.WriteAllText(Path.Combine(program, "old.mcpb"), "skip");
            File.WriteAllText(Path.Combine(program, "release.zip"), "skip");

            var output = McpbBuilder.Build(program, Path.Combine(dir, "out", "TiaMcpBridge.mcpb"));

            using (var zip = ZipFile.OpenRead(output))
            {
                var names = zip.Entries.Select(e => e.FullName).OrderBy(n => n).ToArray();
                Assert.Equal(new[] { "icon.png", "manifest.json", "server/System.Text.Json.dll", "server/TiaMcpBridge.exe" }, names);

                JsonNode manifest;
                using (var reader = new StreamReader(zip.GetEntry("manifest.json")!.Open())) manifest = JsonNode.Parse(reader.ReadToEnd())!;

                Assert.Equal("0.3", manifest["manifest_version"]!.GetValue<string>());
                Assert.Equal("tia-portal", manifest["name"]!.GetValue<string>());
                Assert.Equal(typeof(McpbBuilder).Assembly.GetName().Version!.ToString(3), manifest["version"]!.GetValue<string>());
                Assert.StartsWith("Version " + BridgeVersion.Text + "\n", manifest["long_description"]!.GetValue<string>());
                Assert.Equal("binary", manifest["server"]!["type"]!.GetValue<string>());

                // the entry point must exist inside the bundle
                var entry = manifest["server"]!["entry_point"]!.GetValue<string>();
                Assert.Contains(entry, names);
                Assert.Equal("${__dirname}/server/TiaMcpBridge.exe", manifest["server"]!["mcp_config"]!["command"]!.GetValue<string>());

                // every tool is listed with a one-line description
                var tools = manifest["tools"]!.AsArray();
                Assert.Equal(42, tools.Count);
                Assert.All(tools, t => Assert.DoesNotContain("\n", t!["description"]!.GetValue<string>()));

                var png = zip.GetEntry("icon.png")!;
                using (var s = png.Open())
                {
                    var header = new byte[8];
                    s.Read(header, 0, 8);
                    Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, header);
                }
            }

            // rebuilding replaces the old file
            Assert.Equal(output, McpbBuilder.Build(program, output));
        }

        [Fact]
        public void Extension_settings_are_passed_as_environment_variables_the_server_understands()
        {
            var env = McpbBuilder.BuildManifest()["server"]!["mcp_config"]!["env"]!;
            Assert.Equal("${user_config.tia_version}", env["TIA_MCP_VERSION"]!.GetValue<string>());
            Assert.Equal("${user_config.read_only}", env["TIA_MCP_READ_ONLY"]!.GetValue<string>());

            // "auto" (the default) and an unsubstituted placeholder both mean: choose automatically
            Assert.Null(TiaMcpBridge.Tia.OpennessLocator.ParseMajor("auto"));
            Assert.Null(TiaMcpBridge.Tia.OpennessLocator.ParseMajor("${user_config.tia_version}"));
            Assert.Equal(19, TiaMcpBridge.Tia.OpennessLocator.ParseMajor("19"));
        }

        [Fact]
        public void Missing_program_is_reported()
        {
            var e = Assert.Throws<UserError>(() => McpbBuilder.Build(dir, Path.Combine(dir, "x.mcpb")));
            Assert.Contains("TiaMcpBridge.exe", e.Message);
        }
    }
}
