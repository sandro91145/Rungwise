using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using TiaMcpBridge.Setup;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>
    /// The extension's manifest against the official MCPB schema, as the GitHub build checks it for a release (reviewer, 2026-12-14:
    /// GitHub does not build main any more). The schema is Fixtures/mcpb-manifest-v0.3.schema.json, unchanged from
    /// github.com/anthropics/mcpb at 70fe3b34cd6dff1b3bba046638edc72a6467a4fb, the commit the workflow is pinned to.
    /// </summary>
    public class ManifestSchemaTests
    {
        static readonly JsonObject Schema = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "mcpb-manifest-v0.3.schema.json")))!.AsObject();

        /// <summary>The manifest this code writes; with TIAMCP_CHECK_MCPB set (tools\Build-Review.ps1) also the one in that .mcpb file.</summary>
        [Fact]
        public void The_manifest_follows_the_official_schema()
        {
            Assert.Empty(Problems(JsonNode.Parse(McpbBuilder.BuildManifest().ToJsonString())));
            var built = Environment.GetEnvironmentVariable("TIAMCP_CHECK_MCPB");
            if (string.IsNullOrEmpty(built)) return;
            using (var zip = ZipFile.OpenRead(built))
            using (var reader = new StreamReader(zip.GetEntry("manifest.json")!.Open()))
                Assert.Empty(Problems(JsonNode.Parse(reader.ReadToEnd())));
        }

        [Fact]
        public void A_broken_manifest_is_noticed()
        {
            var cases = new (Action<JsonObject> spoil, string says)[]
            {
                (m => m.Remove("version"), "$: 'version' is missing"),
                (m => m["surprise"] = 1, "$: 'surprise' is not allowed"),
                (m => m["manifest_version"] = "9.9", "$.manifest_version"),
                (m => m["server"]!["type"] = "exe", "$.server.type"),
                (m => m["server"]!["mcp_config"]!["env"]!["X"] = true, "$.server.mcp_config.env.X"),
                (m => m["tools"]![0]!.AsObject().Remove("name"), "$.tools[0]: 'name' is missing"),
                (m => m["homepage"] = "not a link", "$.homepage"),
                (m => m["user_config"]!["read_only"]!["default"] = new JsonObject(), "$.user_config.read_only.default"),
            };
            foreach (var (spoil, says) in cases)
            {
                var manifest = JsonNode.Parse(McpbBuilder.BuildManifest().ToJsonString())!.AsObject();
                spoil(manifest);
                Assert.StartsWith(says, Assert.Single(Problems(manifest)));
            }
        }

        static List<string> Problems(JsonNode manifest)
        {
            var problems = new List<string>();
            Check(manifest, Schema, "$", problems);
            return problems;
        }

        /// <summary>The part of JSON Schema that file uses. A keyword it does not know fails, so a newer schema is never half checked.</summary>
        static void Check(JsonNode value, JsonObject schema, string at, List<string> problems)
        {
            if (schema["$ref"] is JsonNode reference)
            {
                JsonNode target = Schema;
                foreach (var part in reference.GetValue<string>().TrimStart('#', '/').Split('/')) target = target![part];
                Check(value, target!.AsObject(), at, problems);
                return;
            }
            var kind = value?.GetValueKind() ?? JsonValueKind.Null;
            var text = kind == JsonValueKind.String ? value!.GetValue<string>() : null;
            if (schema["type"] is JsonNode type)
            {
                var name = type.GetValue<string>();
                var fits = name == "object" ? kind == JsonValueKind.Object : name == "array" ? kind == JsonValueKind.Array : name == "string" ? kind == JsonValueKind.String
                    : name == "number" ? kind == JsonValueKind.Number : name == "boolean" ? kind == JsonValueKind.True || kind == JsonValueKind.False
                    : throw new NotSupportedException("type " + name);
                if (!fits) { problems.Add(at + ": " + kind + " instead of " + name); return; }
            }
            foreach (var rule in schema)
            {
                switch (rule.Key)
                {
                    case "type": case "description": case "$schema": break;
                    case "const": if (text != rule.Value!.GetValue<string>()) problems.Add(at + ": must be " + rule.Value); break;
                    case "enum": if (!rule.Value!.AsArray().Any(v => v!.GetValue<string>() == text)) problems.Add(at + ": '" + text + "' is not one of " + rule.Value.ToJsonString()); break;
                    case "pattern": if (!Regex.IsMatch(text!, rule.Value!.GetValue<string>())) problems.Add(at + ": '" + text + "' does not match " + rule.Value); break;
                    case "minLength": if (text!.Length < rule.Value!.GetValue<int>()) problems.Add(at + ": too short"); break;
                    case "format":
                        var format = rule.Value!.GetValue<string>();
                        if (format == "uri" ? !Uri.TryCreate(text, UriKind.Absolute, out _) : format == "email" ? !text!.Contains("@") : throw new NotSupportedException("format " + format))
                            problems.Add(at + ": '" + text + "' is no " + format);
                        break;
                    case "required":
                        foreach (var name in rule.Value!.AsArray().Select(n => n!.GetValue<string>()))
                            if (!value!.AsObject().ContainsKey(name)) problems.Add(at + ": '" + name + "' is missing");
                        break;
                    case "properties":
                        foreach (var p in rule.Value!.AsObject())
                            if (value!.AsObject().TryGetPropertyValue(p.Key, out var child)) Check(child, p.Value!.AsObject(), at + "." + p.Key, problems);
                        break;
                    case "additionalProperties":
                        foreach (var p in value!.AsObject().Where(p => schema["properties"]?.AsObject().ContainsKey(p.Key) != true))
                            if (rule.Value is JsonObject rest) Check(p.Value, rest, at + "." + p.Key, problems);
                            else if (!rule.Value!.GetValue<bool>()) problems.Add(at + ": '" + p.Key + "' is not allowed");
                        break;
                    case "items":
                        for (var i = 0; i < value!.AsArray().Count; i++) Check(value[i], rule.Value!.AsObject(), at + "[" + i + "]", problems);
                        break;
                    case "anyOf":
                        if (!rule.Value!.AsArray().Any(option => { var own = new List<string>(); Check(value, option!.AsObject(), at, own); return own.Count == 0; }))
                            problems.Add(at + ": fits none of the allowed forms");
                        break;
                    default: throw new NotSupportedException("The schema uses '" + rule.Key + "', which this check does not know.");
                }
            }
        }
    }
}
