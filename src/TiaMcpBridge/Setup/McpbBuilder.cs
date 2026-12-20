using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcpBridge.Tia;
using TiaMcpBridge.Tools;

namespace TiaMcpBridge.Setup
{
    /// <summary>
    /// Builds a Claude Desktop extension (.mcpb: a zip with manifest.json, icon.png and server/*) from the program files.
    /// Claude Desktop installs it through Settings > Extensions, which also works for the Microsoft Store version
    /// that ignores claude_desktop_config.json.
    /// </summary>
    internal static class McpbBuilder
    {
        public const string FileName = "TiaMcpBridge.mcpb";

        public static string DefaultOutputPath => Path.Combine(SetupPaths.DataDir, FileName);

        /// <summary>The manifest with version and tool list filled in.</summary>
        public static JsonObject BuildManifest()
        {
            var manifest = JsonNode.Parse(ReadResource("mcpb.manifest.json"))!.AsObject();
            manifest["version"] = typeof(McpbBuilder).Assembly.GetName().Version.ToString(3);
            // Claude Desktop compares the version, so it stays three numbers; a person reads the full one here
            manifest["long_description"] = "Version " + BridgeVersion.Text + "\n\n" + manifest["long_description"]!.GetValue<string>();

            var tools = new JsonArray();
            using (var session = new TiaSession()) // only used for the tool list; never connects
            {
                foreach (var tool in ToolCatalog.Build(session, readOnly: false))
                    tools.Add(new JsonObject { ["name"] = tool.Name, ["description"] = FirstSentence(tool.Description) });
            }
            manifest["tools"] = tools;
            return manifest;
        }

        /// <summary>Packs the files of <paramref name="programDir"/> into an .mcpb. Returns the output path.</summary>
        public static string Build(string programDir, string outputPath)
        {
            var exe = Path.Combine(programDir, SetupPaths.ExeName);
            if (!File.Exists(exe)) throw new UserError("TiaMcpBridge.exe was not found in " + programDir + ".");

            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath)));
            var temp = outputPath + ".tmp";
            if (File.Exists(temp)) File.Delete(temp);

            using (var stream = new FileStream(temp, FileMode.CreateNew))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                WriteEntry(zip, "manifest.json", JsonBytes(BuildManifest()));
                WriteEntry(zip, "icon.png", ReadResourceBytes("mcpb.icon.png"));
                foreach (var file in Directory.GetFiles(programDir).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                {
                    var name = Path.GetFileName(file);
                    var ext = Path.GetExtension(name).ToLowerInvariant();
                    if (ext == ".zip" || ext == ".mcpb" || ext == ".tmp" || ext == ".log") continue;
                    zip.CreateEntryFromFile(file, "server/" + name, CompressionLevel.Optimal);
                }
            }

            if (File.Exists(outputPath)) File.Delete(outputPath);
            File.Move(temp, outputPath);
            return outputPath;
        }

        static void WriteEntry(ZipArchive zip, string name, byte[] content)
        {
            using (var s = zip.CreateEntry(name, CompressionLevel.Optimal).Open()) s.Write(content, 0, content.Length);
        }

        static byte[] JsonBytes(JsonNode node)
        {
            using (var stream = new MemoryStream())
            {
                using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
                    node.WriteTo(writer);
                return stream.ToArray();
            }
        }

        static string FirstSentence(string text)
        {
            var end = text.IndexOf(". ", StringComparison.Ordinal);
            var first = end > 0 ? text.Substring(0, end + 1) : text;
            var newline = first.IndexOf('\n');
            return (newline > 0 ? first.Substring(0, newline) : first).Trim();
        }

        static string ReadResource(string name)
        {
            using (var reader = new StreamReader(new MemoryStream(ReadResourceBytes(name)))) return reader.ReadToEnd();
        }

        static byte[] ReadResourceBytes(string name)
        {
            using (var s = typeof(McpbBuilder).Assembly.GetManifestResourceStream(name) ?? throw new InvalidOperationException("Missing resource " + name))
            using (var m = new MemoryStream())
            {
                s.CopyTo(m);
                return m.ToArray();
            }
        }
    }
}
