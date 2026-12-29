using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcpBridge.Setup;

namespace TiaMcpBridge.Mcp
{
    /// <summary>
    /// One line of JSON per tool call in %LOCALAPPDATA%\TiaMcpBridge\activity.jsonl. The dashboard reads it to show
    /// live what Claude does in TIA Portal. Large arguments (source text, XML) are stored as their size only.
    /// </summary>
    internal static class ActivityJournal
    {
        public const string FileName = "activity.jsonl";
        internal static long MaxBytes { get; set; } = 5 * 1024 * 1024;   // then one old file (.1); settable for tests
        static readonly object Gate = new object();
        static string path;

        public static string FilePath
        {
            get => path ?? Path.Combine(SetupPaths.DataDir, FileName);
            set => path = value;
        }

        /// <summary>Disabled in tests that do not set a path explicitly.</summary>
        public static bool Enabled { get; set; } = true;

        internal sealed class Entry
        {
            public DateTime Time { get; set; }
            public string Tool { get; set; }
            public bool Ok { get; set; }
            public long Ms { get; set; }
            public string Summary { get; set; }
            public string Args { get; set; }
            public int Pid { get; set; }
        }

        public static void Record(string tool, JsonObject args, bool ok, long ms, object result, string error)
        {
            if (!Enabled) return;
            try
            {
                var line = new JsonObject
                {
                    ["time"] = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss.fff"),
                    ["tool"] = tool,
                    ["ok"] = ok,
                    ["ms"] = ms,
                    ["summary"] = ok ? Summarize(result) : error,
                    ["args"] = SummarizeArgs(args),
                    ["pid"] = System.Diagnostics.Process.GetCurrentProcess().Id,
                };
                var text = line.ToJsonString(new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
                // several bridges write one journal (VM, 2026-12-07: with two of them, entries were lost with "being used by
                // another process", File.AppendAllText does not share writing): one at a time, to the end, sharing the file
                lock (Gate) SharedFile.Append(FilePath, "Journal", text, MaxBytes);
            }
            catch (Exception e)
            {
                Log.Warn("Could not write the activity journal: " + e.Message);
            }
        }

        /// <summary>Reads the newest entries of one or more journals (newest first).</summary>
        public static List<Entry> Read(IEnumerable<string> files, int max = 500)
        {
            var entries = new List<Entry>();
            foreach (var file in files.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string[] lines;
                try
                {
                    if (!File.Exists(file)) continue;
                    using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var reader = new StreamReader(stream, Encoding.UTF8))
                        lines = reader.ReadToEnd().Split('\n');
                }
                catch { continue; }

                foreach (var line in Enumerable.Reverse(lines).Take(max * 2))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    try
                    {
                        var o = JsonNode.Parse(line) as JsonObject;
                        if (o == null) continue;
                        entries.Add(new Entry
                        {
                            Time = DateTime.TryParse(o["time"]?.GetValue<string>(), out var t) ? t : DateTime.MinValue,
                            Tool = o["tool"]?.GetValue<string>(),
                            Ok = o["ok"]?.GetValue<bool>() ?? false,
                            Ms = o["ms"]?.GetValue<long>() ?? 0,
                            Summary = o["summary"]?.GetValue<string>(),
                            Args = o["args"]?.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }),
                            Pid = o["pid"]?.GetValue<int>() ?? 0,
                        });
                    }
                    catch { /* partial line while it is being written */ }
                }
            }
            return entries.OrderByDescending(e => e.Time).Take(max).ToList();
        }

        static JsonObject SummarizeArgs(JsonObject args)
        {
            var o = new JsonObject();
            if (args == null) return o;
            foreach (var kv in args)
            {
                var node = kv.Value;
                if (kv.Key == "user" && node != null) { o[kv.Key] = "<not kept>"; continue; }      // who logs on to a project: the list is sent with a problem report
                if (node is JsonValue v && v.TryGetValue<string>(out var s))
                    o[kv.Key] = s.Length > 80 || kv.Key == "source" || kv.Key == "xml" ? "<" + s.Length + " characters>" : s;
                else if (node is JsonArray a)
                    o[kv.Key] = "<" + a.Count + " items>";
                else
                    o[kv.Key] = node?.DeepClone();
            }
            return o;
        }

        /// <summary>A one-line, human summary of a tool result, e.g. "Test_Motor generated · compile: Success, 0 errors · 1 backup".</summary>
        internal static string Summarize(object result)
        {
            if (result == null) return "done";
            if (result is string s) return Clip(s.Split('\n')[0]);
            if (!(result is IDictionary dict)) return "done";

            var parts = new List<string>();
            string Str(object x) => x?.ToString();
            IEnumerable<IDictionary> Dicts(object x) => (x as IEnumerable)?.OfType<IDictionary>() ?? Enumerable.Empty<IDictionary>();
            // TIA Portal's errors put the reason last ("Error when calling method 'Create' ...\r\n\r\nAn attempt was made ...")
            string LastLine(string s) => (s ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).LastOrDefault() ?? "";

            if (dict.Contains("restored_from") && dict["restored_from"] is IDictionary from)
                parts.Add("restored " + Str(from["block"]) + " from backup " + Str(from["created"]));
            if (dict.Contains("generated"))
            {
                var names = Dicts(dict.Contains("blocks") ? dict["blocks"] : null).Select(b => Str(b["name"])).ToList();
                parts.Add((names.Count > 0 ? string.Join(", ", names) : "blocks") + " generated");
                if (dict.Contains("not_generated") && dict["not_generated"] is IEnumerable missing)
                    parts.Add("NOT generated: " + string.Join(", ", missing.Cast<object>().Select(Str)));
            }
            // a block names itself in "name", a tag table in "tag_table", a folder in "folder" (seen: "deleted  · 1 backup")
            if (dict.Contains("deleted"))
                parts.Add("deleted " + (dict.Contains("name") ? Str(dict["name"])
                                       : dict.Contains("tag_table") ? "tag table " + Str(dict["tag_table"])
                                       : dict.Contains("folder") ? "folder " + Str(dict["folder"]) : "").TrimEnd());
            if (dict.Contains("imported") && dict["imported"] is IEnumerable imported && !(dict["imported"] is string) && !(dict["imported"] is IDictionary))
                parts.Add("imported " + string.Join(", ", imported.Cast<object>().Select(Str)));

            var compile = dict.Contains("compile") ? dict["compile"] as IDictionary : (dict.Contains("state") && dict.Contains("errors") ? dict : null);
            if (compile != null)
                parts.Add("compile: " + Str(compile["state"]) + ", " + Str(compile["errors"]) + " errors, " + Str(compile["warnings"]) + " warnings");

            if (parts.Count == 0 && dict.Contains("table") && ((dict.Contains("tags") && dict["tags"] is ICollection) || (dict.Contains("constants") && dict["constants"] is ICollection)))
            {
                // seen on V20: a 129-character tag name failed in TIA Portal ("values that are not allowed") while the summary
                // said "1 tag written"
                List<IDictionary> Rows(string key) => dict.Contains(key) && dict[key] is ICollection ? Dicts(dict[key]).ToList() : new List<IDictionary>();
                bool Wrong(IDictionary t) => t.Contains("status") && Str(t["status"]) == "error";
                var failed = Rows("constants").Concat(Rows("tags")).Where(Wrong).ToList();
                string Written(string key, string one)
                {
                    var n = Rows(key).Count(t => !Wrong(t));
                    return Rows(key).Count == 0 ? null : n + " " + one + (n == 1 ? "" : "s");
                }
                parts.Add(string.Join(" and ", new[] { Written("tags", "tag"), Written("constants", "constant") }.Where(w => w != null)) + " written to " + Str(dict["table"]) +
                          (failed.Count == 0 ? "" : ", " + failed.Count + " failed (" + Str(failed[0]["name"]) + ": " +
                                                    LastLine(failed[0].Contains("error") ? Str(failed[0]["error"]) : "") + ")"));
            }

            var backups = dict.Contains("backups") ? Dicts(dict["backups"]).Count() : 0;
            if (dict.Contains("backup") && dict["backup"] is IDictionary) backups++;
            if (dict.Contains("backup_of_replaced_version")) backups++;
            if (backups > 0) parts.Add(backups + (backups == 1 ? " backup" : " backups"));
            if (dict.Contains("backup_warnings") || dict.Contains("backup_warning")) parts.Add("backup warning");

            if (parts.Count == 0 && dict.Contains("connected")) parts.Add(Str(dict["connected"]));
            if (parts.Count == 0 && dict.Contains("device")) parts.Add("added device " + Str(dict["device"]));
            if (parts.Count == 0 && dict.Contains("path") && dict.Contains("name")) parts.Add("project " + Str(dict["name"]));
            if (parts.Count == 0 && dict.Contains("count")) parts.Add(Str(dict["count"]) + " items");
            if (parts.Count == 0 && dict.Contains("name")) parts.Add(Str(dict["name"]));
            return parts.Count == 0 ? "done" : Clip(string.Join(" · ", parts));
        }

        static string Clip(string s) => s.Length > 300 ? s.Substring(0, 297) + "..." : s;
    }
}
