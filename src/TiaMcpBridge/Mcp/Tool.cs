using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;

namespace TiaMcpBridge.Mcp
{
    internal sealed class Tool
    {
        public string Name { get; set; }
        public string Title { get; set; }
        public string Description { get; set; }
        public JsonObject InputSchema { get; set; }

        /// <summary>Changes the TIA project. Hidden in --read-only mode.</summary>
        public bool Writes { get; set; }
        /// <summary>
        /// Changes no code, but TIA Portal marks the project as changed (a compile). Hidden in --read-only mode too (reviewer, 2026-12-29);
        /// not Writes: its errors must not say that nothing was changed or point to a backup.
        /// </summary>
        public bool MarksProject { get; set; }
        /// <summary>Writes files into a folder the user names and nothing into a project: still there with --read-only, but not marked as read-only.</summary>
        public bool WritesFiles { get; set; }
        public bool Destructive { get; set; }
        public Func<ToolArgs, object> Handler { get; set; }

        public JsonObject ToJson() => new JsonObject
        {
            ["name"] = Name,
            ["title"] = Title,
            ["description"] = Description,
            ["inputSchema"] = InputSchema.DeepClone(),
            ["annotations"] = new JsonObject
            {
                ["title"] = Title,
                ["readOnlyHint"] = !Writes && !MarksProject && !WritesFiles,
                ["destructiveHint"] = Destructive,
                ["openWorldHint"] = false,
            },
        };
    }

    /// <summary>Builds a JSON schema for tool input.</summary>
    internal sealed class Schema
    {
        /// <summary>No description where the name says it all: every character rides along with every message.</summary>
        static JsonObject Typed(string type, string description)
        {
            var p = new JsonObject { ["type"] = type };
            if (description != null) p["description"] = description;
            return p;
        }

        readonly JsonObject properties = new JsonObject();
        readonly JsonArray required = new JsonArray();

        public Schema Str(string name, string description, bool isRequired = false, params string[] allowed)
        {
            var p = Typed("string", description);
            if (allowed != null && allowed.Length > 0)
            {
                var values = new JsonArray();
                foreach (var a in allowed) values.Add(a);
                p["enum"] = values;
            }
            return Add(name, p, isRequired);
        }

        public Schema Bool(string name, string description, bool defaultValue)
        {
            var p = Typed("boolean", description);      // never "description": null, a client drops the whole tool for it (bug 201)
            p["default"] = defaultValue;
            return Add(name, p, false);
        }

        /// <summary>A boolean without a default: leaving it out means something of its own.</summary>
        public Schema Bool(string name, string description) => Add(name, Typed("boolean", description), false);

        public Schema Int(string name, string description, int? defaultValue = null)
        {
            var p = Typed("integer", description);
            if (defaultValue.HasValue) p["default"] = defaultValue.Value;
            return Add(name, p, false);
        }

        public Schema Add(string name, JsonObject schema, bool isRequired)
        {
            properties[name] = schema;
            if (isRequired) required.Add(name);
            return this;
        }

        public JsonObject Build()
        {
            var o = new JsonObject { ["type"] = "object", ["properties"] = properties.DeepClone() };
            if (required.Count > 0) o["required"] = required.DeepClone();
            return o;
        }
    }

    /// <summary>Typed access to the "arguments" object of tools/call.</summary>
    internal sealed class ToolArgs
    {
        readonly JsonObject args;

        public ToolArgs(JsonObject args) => this.args = args ?? new JsonObject();

        /// <summary>
        /// A number or true/false argument that is neither: refused, instead of being taken as not given (wait_seconds="abc"
        /// used to be ignored without a word).
        /// </summary>
        public void CheckTypes(JsonObject inputSchema)
        {
            if (!(inputSchema?["properties"] is JsonObject properties)) return;
            foreach (var p in properties)
            {
                var type = (p.Value?["type"] as JsonValue)?.GetValue<string>();
                if (!(Node(p.Key) is JsonNode n) || type != "integer" && type != "boolean") continue;
                if (type == "integer" && Int(p.Key) == null && !(n is JsonValue v && v.TryGetValue<string>(out var empty) && empty.Trim() == ""))
                    throw new UserError("Argument '" + p.Key + "' must be a whole number, e.g. " + p.Key + "=10; got " + n.ToJsonString() + ".");
                if (type == "boolean" && BoolOrNull(p.Key) == null)
                    throw new UserError("Argument '" + p.Key + "' must be true or false; got " + n.ToJsonString() + ".");
            }
        }

        readonly HashSet<string> read = new HashSet<string>(StringComparer.Ordinal);

        JsonNode Node(string name)
        {
            read.Add(name);
            return args.TryGetPropertyValue(name, out var n) ? n : null;
        }

        /// <summary>
        /// The arguments given that the tool does not have, in words with the ones it has, or null. tia_list_tags with name_contains
        /// answered with every table as if it had filtered (2026-12-22). One the tool did read is known, listed or not.
        /// </summary>
        public string Unknown(Tool tool)
        {
            var has = (tool.InputSchema?["properties"] as JsonObject)?.Select(p => p.Key).ToList() ?? new List<string>();
            var unknown = args.Where(a => a.Value != null && !has.Contains(a.Key) && !read.Contains(a.Key)).Select(a => "'" + (a.Key.Length > 60 ? a.Key.Substring(0, 60) + "…" : a.Key) + "'").ToList();
            if (unknown.Count == 0) return null;
            return tool.Name + " has no argument " + string.Join(", ", unknown.Take(5)) + (unknown.Count > 5 ? " and " + (unknown.Count - 5) + " more" : "") +
                   (has.Count == 0 ? "; it takes none" : "; it has: " + string.Join(", ", has));
        }

        public string Str(string name, bool required = false)
        {
            var n = Node(name);
            if (n == null)
            {
                if (required) throw new UserError("Missing required argument '" + name + "'.");
                return null;
            }
            if (n is JsonValue v && v.TryGetValue<string>(out var s))
            {
                if (required && string.IsNullOrWhiteSpace(s)) throw new UserError("Argument '" + name + "' must not be empty.");
                return s;
            }
            return n.ToJsonString();
        }

        public bool Bool(string name, bool defaultValue)
        {
            var n = Node(name);
            if (n is JsonValue v)
            {
                if (v.TryGetValue<bool>(out var b)) return b;
                if (v.TryGetValue<string>(out var s) && bool.TryParse(s, out b)) return b;
            }
            return defaultValue;
        }

        /// <summary>The value, or null when the argument was not given (so "not given" can be told from false).</summary>
        public bool? BoolOrNull(string name)
        {
            var n = Node(name);
            if (n is JsonValue v)
            {
                if (v.TryGetValue<bool>(out var b)) return b;
                if (v.TryGetValue<string>(out var s) && bool.TryParse(s, out b)) return b;
            }
            return null;
        }

        public int? Int(string name)
        {
            var n = Node(name);
            if (n is JsonValue v)
            {
                if (v.TryGetValue<int>(out var i)) return i;
                if (v.TryGetValue<double>(out var d)) return (int)d;
                if (v.TryGetValue<string>(out var s) && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out i)) return i;
            }
            return null;
        }

        /// <summary>A JSON object argument (some clients send it as a JSON string).</summary>
        public JsonObject Object(string name)
        {
            var n = Node(name);
            if (n == null) return null;
            if (n is JsonObject o) return o;
            if (n is JsonValue v && v.TryGetValue<string>(out var s))
                try { if (JsonNode.Parse(s) is JsonObject parsed) return parsed; } catch { /* not an object */ }
            // a list, number or other text is refused, not taken as not given: tia_create_block with interface=[...] made an FB
            // with no interface and said nothing (the whole run, 2026-12-10)
            throw new UserError("Nothing was changed: '" + name + "' must be an object (" + ObjectExample(name) + "), not " +
                                (n is JsonArray ? "a list" : "the value " + n.ToJsonString()) + ".");
        }

        static string ObjectExample(string name) =>
            name == "interface" ? "sections, e.g. {\"input\": [\"Enable : Bool\"], \"output\": [\"Done : Bool\"]}" :
            "e.g. {\"Start\": \"\\\"Tag\\\"\"}";

        public JsonArray Array(string name, bool required = false)
        {
            var n = Node(name);
            if (n == null)
            {
                if (required) throw new UserError("Nothing was changed: argument '" + name + "' is missing; it must be a list.");
                return null;
            }
            if (n is JsonArray a) return a;
            if (n is JsonValue v && v.TryGetValue<string>(out var s))
            {
                // Some clients send nested arrays as a JSON string.
                try { if (JsonNode.Parse(s) is JsonArray parsed) return parsed; } catch { /* fall through */ }
            }
            // an object or a plain value is refused, also where the list is optional (reviewer, 2026-12-14)
            throw new UserError("Nothing was changed: '" + name + "' must be a list ([...]), not " +
                                (n is JsonObject ? "an object" : "the value " + n.ToJsonString()) + ".");
        }
    }
}
