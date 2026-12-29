using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using TiaMcpBridge.Tia;

namespace TiaMcpBridge.Mcp
{
    /// <summary>
    /// Minimal Model Context Protocol server over stdio (newline-delimited JSON-RPC 2.0).
    /// Implements initialize, ping, tools/list and tools/call.
    /// </summary>
    internal sealed class McpServer
    {
        public const string ServerName = "tia-portal";
        static readonly string[] SupportedProtocols = { "2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05" };

        /// <summary>How many characters an answer takes in the conversation (tools keep big answers under a budget).</summary>
        internal static int AnswerChars(object answer) => JsonSerializer.Serialize(answer, ResultJson).Length;

        /// <summary>The same in bytes: what the 60 KB a client takes in one answer are counted in.</summary>
        internal static int AnswerBytes(object answer) => JsonSerializer.SerializeToUtf8Bytes(answer, ResultJson).Length;

        static readonly JsonSerializerOptions ResultJson = new JsonSerializerOptions
        {
            WriteIndented = false,   // compact: indentation was 15% of every chat (Line1, 40 questions; reviewer, 2026-12-21)
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // keep umlauts etc. readable in tool output
        };

        readonly List<Tool> tools;
        readonly Dictionary<string, Tool> byName;
        readonly string instructions;

        public McpServer(IEnumerable<Tool> tools, string instructions)
        {
            this.tools = tools.ToList();
            byName = this.tools.ToDictionary(t => t.Name, StringComparer.Ordinal);
            this.instructions = instructions;
        }

        public IReadOnlyList<Tool> Tools => tools;

        /// <summary>
        /// How long a tool call may take before it is answered with "still running in the background".
        /// Claude Desktop gives up on a request after about a minute (and may restart the bridge), so this stays well below.
        /// </summary>
        public TimeSpan CallTimeout { get; set; } = TimeSpan.FromSeconds(EnvSeconds("TIA_MCP_CALL_TIMEOUT", 40));

        static int EnvSeconds(string name, int fallback) =>
            int.TryParse(Environment.GetEnvironmentVariable(name), out var v) && v >= 1 ? v : fallback;

        /// <summary>A tool call running on the TIA thread.</summary>
        sealed class Job
        {
            public string Title;
            public string Name;
            public bool Writes;         // a tool that may change the project (Tool.Writes)
            public DateTime Started = DateTime.UtcNow;
            public DateTime? Finished;
            public JsonObject Response;
            public bool AnsweredLate;   // the call was already answered with "still running"
            public readonly ManualResetEventSlim Done = new ManualResetEventSlim();
            public int Seconds => (int)((Finished ?? DateTime.UtcNow) - Started).TotalSeconds;
        }

        readonly object sync = new object();
        readonly object writeLock = new object();
        Job current;        // the call running now
        Job pendingReport;  // finished after its call was answered; its result goes with the next answer

        /// <summary>Tests only: a call answered with "continues in the background" has finished and its result waits for the next answer.</summary>
        internal Action<string> BackgroundFinished;
        TiaThread worker;

        /// <summary>
        /// Serves stdin/stdout. Protocol messages (initialize, ping, tools/list) are answered at once on this thread,
        /// tool calls run one at a time on the TIA thread, so the bridge always answers, even while TIA Portal is busy for minutes.
        /// </summary>
        public void Run(TextReader input, TextWriter output)
        {
            Log.Info("MCP server ready (" + tools.Count + " tools).");
            void Write(JsonNode response)
            {
                if (response == null) return;
                lock (writeLock)
                {
                    output.WriteLine(response.ToJsonString());
                    output.Flush();
                }
            }

            var waiters = new List<Task>();
            using (worker = new TiaThread())
            {
                string line;
                while ((line = input.ReadLine()) != null)
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    JsonObject call = null;
                    try
                    {
                        if (JsonNode.Parse(line) is JsonObject o && o["method"]?.GetValue<string>() == "tools/call" && o.ContainsKey("id")) call = o;
                    }
                    catch (JsonException) { /* HandleLine answers with a parse error */ }

                    try
                    {
                        if (call == null) Write(HandleLine(line));
                        else
                        {
                            var waiter = StartCall(call, Write);
                            if (waiter != null) { waiters.RemoveAll(t => t.IsCompleted); waiters.Add(waiter); }
                        }
                    }
                    catch (Exception e)
                    {
                        // nothing on this thread may stop the bridge: answer with an error instead
                        Log.Error("Request failed before it reached TIA Portal: " + e);
                        if (call != null) Write(Error(call["id"]?.DeepClone(), -32603, "Internal error in the bridge: " + e.Message));
                    }
                }
                Log.Info("stdin closed; shutting down.");
                Task.WaitAll(waiters.ToArray(), CallTimeout + TimeSpan.FromSeconds(5));
            }
        }

        // a quick call that is still running (e.g. parallel tool calls) is waited for, up to CallTimeout; only a long one makes the
        // next call "busy"
        Task StartCall(JsonObject request, Action<JsonNode> write) => StartCallNow(request, write, DateTime.UtcNow + CallTimeout);

        Task StartCallNow(JsonObject request, Action<JsonNode> write, DateTime queueUntil)
        {
            var id = request["id"]?.DeepClone();
            var p = request["params"] as JsonObject;
            var name = p?["name"]?.GetValue<string>() ?? "";
            var args = p?["arguments"] as JsonObject;
            Job job;
            lock (sync)
            {
                if (current != null)
                {
                    var busy = current;
                    if (name == "tia_status")
                        return Task.Run(() => write(StatusWhileBusy(id, busy, args)));
                    // queued: wait for the running call, then try again under the lock (with three parallel calls the
                    // third must not take the second's "running 0 s" for a long action). A call that already went on
                    // in the background is long: refuse at once.
                    var left = queueUntil - DateTime.UtcNow;
                    if (!busy.AnsweredLate && left > TimeSpan.Zero)
                        return Task.Run(() =>
                        {
                            busy.Done.Wait(left);
                            StartCallNow(request, write, queueUntil)?.Wait();
                        });
                    Log.Info("tool " + name + " refused: busy with " + busy.Title);
                    write(Reply(id, ToolResult("TIA Portal is still busy with '" + busy.Title + "' (running " + busy.Seconds + " s). " + ProgressText() +
                        "Call tia_status with wait_seconds=40 to wait until it is done, then try again.", isError: true)));
                    return null;
                }
                job = current = new Job { Title = Describe(name, args), Name = name, Writes = byName.TryGetValue(name, out var t) && t.Writes };
            }

            JobProgress.Set(null);
            worker.Post(() =>
            {
                JsonObject response;
                try { response = Handle(request); }
                catch (Exception e) { response = Error(id, -32603, "Internal error: " + Offline.PlainWords.Said(e)); }
                lock (sync)
                {
                    job.Response = response;
                    job.Finished = DateTime.UtcNow;
                    current = null;
                    if (job.AnsweredLate)
                    {
                        pendingReport = job;
                        Log.Info("background action finished: " + job.Title + " (" + job.Seconds + " s)");
                    }
                }
                job.Done.Set();
                if (job.AnsweredLate) BackgroundFinished?.Invoke(job.Title);
            });

            return Task.Run(() =>
            {
                var asked = WaitOrAccessWindow(job);
                JsonObject answer;
                lock (sync)
                {
                    if (job.Finished != null) answer = job.Response;
                    else
                    {
                        job.AnsweredLate = true;
                        Log.Info("tool " + name + " continues in the background after " + job.Seconds + " s" + (asked != null ? ": TIA Portal asks for access" : ""));
                        answer = asked != null ? Reply(id, ToolResult("'" + job.Title + "' waits for the user. Action needed: " + asked + " TIA Portal's button in " +
                            "the taskbar flashes. Tell the user this now, before the next call. The call continues in the background and finishes by itself " +
                            "after the answer (it is NOT cancelled): then call tia_status with wait_seconds=40 for the result. Do not start it again.", isError: false)) : Reply(id, ToolResult("'" + job.Title + "' takes longer than " + (int)CallTimeout.TotalSeconds +
                            " s and continues in the background (it is NOT cancelled). " + ProgressText(late: true) +
                            (MayBePartlyChanged(job) is string partly ? partly + " " : "") +
                            "Call tia_status with wait_seconds=40 to wait for the result. Do not start it again.", isError: false));
                    }
                }
                write(WithPendingReport(answer, job));
            });
        }

        /// <summary>
        /// Waits until the call is done or CallTimeout is over. Ends early, with what to tell the user, when an attach waits for TIA
        /// Portal's 'Openness access' window: the user learned of it only after 40 s (the owner's test, 2026-12-28, bug 125).
        /// </summary>
        string WaitOrAccessWindow(Job job)
        {
            var until = DateTime.UtcNow + CallTimeout;
            while (true)
            {
                var left = until - DateTime.UtcNow;
                if (left <= TimeSpan.Zero || job.Done.Wait(left < AccessWindow.Every ? left : AccessWindow.Every)) return null;
                if (AccessWindow.Holding && OpennessPrompt.Hint() is string hint) return hint;
            }
        }

        /// <summary>tia_status while a call runs: waits up to wait_seconds for it, never touches TIA Portal.</summary>
        JsonObject StatusWhileBusy(JsonNode id, Job busy, JsonObject args)
        {
            var wait = 0;
            if (args?["wait_seconds"] is JsonValue v && v.TryGetValue<int>(out var w)) wait = Math.Max(0, Math.Min(w, 50));
            busy.Done.Wait(TimeSpan.FromSeconds(wait));
            lock (sync)
            {
                if (busy.Finished != null)
                {
                    if (pendingReport == busy) pendingReport = null;
                    return Reply(id, Report(busy));
                }
            }
            var result = new Dictionary<string, object>
            {
                ["busy"] = true,
                ["running"] = busy.Title,
                ["running_seconds"] = busy.Seconds,
                ["progress"] = JobProgress.Current,
                // e.g. tia_connect waiting for TIA Portal's access window: say so, or it looks hung (seen for 15 minutes and more)
                ["action_needed"] = OpennessPrompt.Hint(),
                ["hint"] = "Still running in the background. Call tia_status with wait_seconds=40 again; the bridge stays responsive meanwhile.",
            };
            if (MayBePartlyChanged(busy) is string partly) result["project"] = partly;
            if (DateTime.UtcNow - busy.Started >= LongWait)
                result["waiting_long"] = "Running for " + (int)(DateTime.UtcNow - busy.Started).TotalMinutes + " min, " +
                    (string.IsNullOrEmpty(JobProgress.Current) ? "waiting on TIA Portal" : "last step: " + JobProgress.Current.TrimEnd('.', ' ')) +
                    ". TIA Portal has not answered the bridge since. Look at TIA Portal for a window waiting for an answer; the bridge " +
                    "cannot cancel the call, closing TIA Portal ends it (unsaved changes are then lost). Tell the user before doing anything else.";
            return Reply(id, ToolResult(result, isError: false));
        }

        /// <summary>After this long, tia_status says a call looks stuck and what to do (reviewer, 2026-12-18).</summary>
        public TimeSpan LongWait { get; set; } = TimeSpan.FromMinutes(5);

        /// <summary>Tools that change the project at once, also in review mode (there the other writes only stage a change).</summary>
        static readonly HashSet<string> ChangeAlsoInReview = new HashSet<string>(StringComparer.Ordinal)
            { "tia_apply_pending_change", "tia_restore_backup" };

        /// <summary>
        /// A write that has not answered: part of it may be in the project already. Null for reads and for writes that
        /// only stage a change (review mode). Must not throw: it runs while the TIA thread is busy.
        /// </summary>
        static string MayBePartlyChanged(Job job)
        {
            try
            {
                if (!job.Writes || !ChangeAlsoInReview.Contains(job.Name ?? "") && global::TiaMcpBridge.Tia.Staging.ReviewMode) return null;
            }
            catch { if (!job.Writes) return null; }
            return "The project may be partly changed until it ends: each block is backed up before it is replaced or deleted " +
                   "(tia_list_backups lists them, newest first), so it can be compared or brought back.";
        }

        /// <summary>The result of a finished background call, as a tool result.</summary>
        static JsonObject Report(Job job)
        {
            var result = job.Response?["result"]?.DeepClone() as JsonObject
                         ?? ToolResult(job.Response?["error"]?["message"]?.GetValue<string>() ?? "failed", isError: true);
            if (result["content"] is JsonArray content)
                content.Insert(0, new JsonObject { ["type"] = "text", ["text"] = "Background action '" + job.Title + "' finished after " + job.Seconds + " s:" });
            return result;
        }

        /// <summary>Adds the result of a background call that finished meanwhile to the next answer.</summary>
        JsonObject WithPendingReport(JsonObject answer, Job job)
        {
            Job report;
            lock (sync)
            {
                report = pendingReport;
                if (report == null || report == job || answer?["result"]?["content"] is not JsonArray) return answer;
                pendingReport = null;
            }
            var content = (JsonArray)answer["result"]["content"];
            var reportContent = Report(report)["content"] as JsonArray;
            var i = 0;
            foreach (var item in reportContent.ToList()) { reportContent.Remove(item); content.Insert(i++, item); }
            return answer;
        }

        /// <summary>
        /// What the running call does, and an open 'Openness access' window: TIA Portal answers no Openness call while it is
        /// open, whichever program it asks about (seen on V20, 2026-12-06: the extension's first attach left one open, and
        /// tia-dev's tia_list_blocks of 17 blocks took 91 s, until the window was closed).
        /// </summary>
        static string ProgressText(bool late = false)
        {
            var text = string.IsNullOrEmpty(JobProgress.Current) ? "" : "Now: " + JobProgress.Current.TrimEnd('.', ' ') + ". ";
            var prompt = OpennessPrompt.Hint();
            // seen 2026-12-04: a plain tia_list_blocks waited 93 s for another program's access window and said only "takes longer"
            return prompt != null ? text + "Action needed: " + prompt + " " : late ? text + OpennessPrompt.MaybeDialog + " " : text;
        }

        /// <summary>The arguments that name what a call works on, best first. Source text and XML are never used for the title.</summary>
        static readonly string[] TitleKeys = { "name", "new_name", "source", "path", "table", "folder", "id", "source_name", "block", "plc" };
        static readonly HashSet<string> NeverInTitle = new HashSet<string>(StringComparer.Ordinal) { "source", "xml", "edits", "tags" };

        /// <summary>
        /// A short title for a call, e.g. "tia_open_project Line1.ap20". Pure string work: it must never throw, because it runs on
        /// the thread that reads Claude's messages (a source text with a "//" comment once crashed the bridge here, in Path.GetFileName).
        /// </summary>
        internal static string Describe(string name, JsonObject args)
        {
            try
            {
                string detail = null;
                foreach (var key in TitleKeys.Concat(args?.Select(kv => kv.Key) ?? Enumerable.Empty<string>()))
                {
                    if (args == null || NeverInTitle.Contains(key) && key != "source" || !args.TryGetPropertyValue(key, out var node)) continue;
                    if (!(node is JsonValue v) || !v.TryGetValue<string>(out var text) || string.IsNullOrWhiteSpace(text)) continue;
                    // only short single-line values: a block name, a path, a table; never code (tia_copy_block's 'source' is a block name)
                    if (text.IndexOf('\n') >= 0 || text.IndexOf('\r') >= 0 || text.Length > 260) continue;
                    if (key == "source" && name != "tia_copy_block") continue;
                    detail = text.Trim();
                    break;
                }
                if (detail == null) return name;
                var cut = Math.Max(detail.LastIndexOf('\\'), detail.LastIndexOf('/'));
                if (cut >= 0 && cut < detail.Length - 1) detail = detail.Substring(cut + 1);
                if (detail.Length > 60) detail = detail.Substring(0, 60) + "...";
                return name + " " + detail;
            }
            catch { return name; }
        }

        static JsonObject Reply(JsonNode id, JsonObject result) => new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result };

        internal JsonNode HandleLine(string line)
        {
            JsonNode message;
            try { message = JsonNode.Parse(line); }
            catch (JsonException e) { return Error(null, -32700, "Parse error: " + e.Message); }

            if (message is JsonArray batch)
            {
                var responses = new JsonArray();
                foreach (var item in batch)
                {
                    var r = item is JsonObject o ? Handle(o) : Error(null, -32600, "Invalid request");
                    if (r != null) responses.Add(r);
                }
                return responses.Count > 0 ? responses : null;
            }
            return message is JsonObject obj ? Handle(obj) : Error(null, -32600, "Invalid request");
        }

        internal JsonObject Handle(JsonObject request)
        {
            var method = request["method"]?.GetValue<string>();
            var hasId = request.TryGetPropertyValue("id", out var idNode);
            var id = idNode?.DeepClone();

            if (method == null) return null;  // a response to something we never send; ignore
            if (!hasId) return null;          // notification (initialized, cancelled, ...)

            try
            {
                if (request["params"] != null && !(request["params"] is JsonObject))
                    throw new RpcError(-32602, "Invalid params: 'params' must be an object, not " + (request["params"] is JsonArray ? "a list" : "the value " + request["params"].ToJsonString()) + ". Nothing was changed.");
                var p = request["params"] as JsonObject;
                JsonNode result;
                switch (method)
                {
                    case "initialize": result = Initialize(p); break;
                    case "ping": result = new JsonObject(); break;
                    case "tools/list": result = new JsonObject { ["tools"] = new JsonArray(tools.Select(t => (JsonNode)t.ToJson()).ToArray()) }; break;
                    case "tools/call": result = CallTool(p); break;
                    case "resources/list": result = new JsonObject { ["resources"] = new JsonArray() }; break;
                    case "prompts/list": result = new JsonObject { ["prompts"] = new JsonArray() }; break;
                    default: return Error(id, -32601, "Method not found: " + method);
                }
                return new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result };
            }
            catch (RpcError e)
            {
                return Error(id, e.Code, e.Message);
            }
            catch (Exception e)
            {
                Log.Error(method + " failed: " + e);
                return Error(id, -32603, "Internal error: " + Offline.PlainWords.Said(e));
            }
        }

        JsonObject Initialize(JsonObject p)
        {
            var requested = p?["protocolVersion"]?.GetValue<string>();
            var version = SupportedProtocols.Contains(requested) ? requested : SupportedProtocols[1];
            var client = p?["clientInfo"]?["name"]?.GetValue<string>() ?? "unknown client";
            Log.Info("initialize from " + client + " (protocol " + requested + " -> " + version + ", bridge " + BridgeVersion.Text + ")");

            return new JsonObject
            {
                ["protocolVersion"] = version,
                ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = false } },
                ["serverInfo"] = new JsonObject
                {
                    ["name"] = ServerName,
                    ["title"] = "TIA Portal (Openness)",
                    ["version"] = BridgeVersion.Text,
                },
                ["instructions"] = instructions,
            };
        }

#if NETFRAMEWORK
        [System.Runtime.ExceptionServices.HandleProcessCorruptedStateExceptions]
        [System.Security.SecurityCritical]
#endif
        JsonObject CallTool(JsonObject p)
        {
            var name = p?["name"]?.GetValue<string>() ?? throw new RpcError(-32602, "Missing tool name.");
            if (!byName.TryGetValue(name, out var tool))
                throw new RpcError(-32602, Switches.ReadOnly && global::TiaMcpBridge.Tools.ToolCatalog.HiddenWhenReadOnly.Contains(name)
                    ? name + " is not offered: the bridge is read-only (" + Switches.ReadOnlyBecause + "), so tools that change the project are left " +
                      "out. Nothing was changed in TIA Portal. " +
                      (name == "tia_compile" ? "A compile changes no code, but TIA Portal then marks the project as changed: ask the user to compile in TIA Portal and to " +
                                               "tell you its errors. To let Claude compile, ask the user to " : "To change the project, ask the user to ") + Switches.HowToSwitchReadOnlyOff + "."
                    : "Unknown tool: " + name);

            var rawArgs = p["arguments"];
            if (rawArgs is JsonValue text && text.TryGetValue<string>(out var s))   // some clients send them as a JSON string
                try { rawArgs = JsonNode.Parse(s); } catch { /* refused below */ }
            if (rawArgs != null && !(rawArgs is JsonObject))
                throw new RpcError(-32602, "Invalid params: the arguments of " + name + " must be an object ({\"name\": value, ...}), not " +
                                           (rawArgs is JsonArray ? "a list" : "the value " + p["arguments"].ToJsonString()) + ". Nothing was changed.");
            if (rawArgs != null) p["arguments"] = rawArgs.Parent == null ? rawArgs : rawArgs.DeepClone();
            var started = DateTime.UtcNow;
            var args = p["arguments"] as JsonObject;
            long Elapsed() => (long)(DateTime.UtcNow - started).TotalMilliseconds;
            Log.Info("tool " + name + " ... (" + Thread.CurrentThread.Name + ", " + Thread.CurrentThread.GetApartmentState() + ")");
            Tia.WhatChanged.Start();   // before the arguments are checked: their refusal must not speak of the call before
            try
            {
                var toolArgs = new ToolArgs(args);
                // a write is refused before it starts: what it was asked for is not what it would do
                if (tool.Writes && toolArgs.Unknown(tool) is string notThere) throw new UserError(notThere + ". Call it again without that argument, or with the right one.");
                toolArgs.CheckTypes(tool.InputSchema);
                Phases.Start(name);
                Tia.CallMemo.Start();
                Offline.OfflineExports.StartCall();
                object value;
                Tia.TiaSession.OnlyReads = !tool.Writes && !tool.MarksProject;
                Tia.TiaSession.NotAllLookedAt = null;
                try { value = tool.Handler(toolArgs); }
                finally { Tia.TiaSession.OnlyReads = false; Tia.CallMemo.Finish(); Phases.Finish(); }
                if (Tia.TiaSession.NotAllLookedAt is string notAll && value is Dictionary<string, object> partly) partly["plcs_not_looked_for"] = notAll;
                Log.Info("tool " + name + " ok (" + Elapsed() + " ms)");
                value = WithSource(name, value);
                if (toolArgs.Unknown(tool) is string unused) value = WithUnused(value, unused + ". The answer is without it: nothing was filtered or changed by it.");
                ActivityJournal.Record(name, args, ok: true, Elapsed(), value, null);
                return ToolResult(value, isError: false);
            }
            catch (UserError e)
            {
                var said = tool.Writes ? Tia.WhatChanged.Say(e) : e.Message;
                var kept = tool.Writes ? Tia.Staging.Failure(e) : e.Message;   // read later: what to check, and TIA Portal's own error
                Log.Warn("tool " + name + ": " + kept);
                ActivityJournal.Record(name, args, ok: false, Elapsed(), null, kept);
                return ToolResult(e.Details == null ? (object)said : new Dictionary<string, object> { ["error"] = said, ["details"] = e.Details }, isError: true);
            }
            catch (Exception e) when (Tia.FunctionRights.Explain(e) is string missingRight)
            {
                var kept = tool.Writes ? Tia.Staging.Failure(e) : Tia.Staging.FailureText(e);
                Log.Warn("tool " + name + ": " + kept);
                ActivityJournal.Record(name, args, ok: false, Elapsed(), null, kept);
                return ToolResult(new Dictionary<string, object> { ["error"] = tool.Writes ? Tia.WhatChanged.Say(e, missingRight) : missingRight, ["tia_portal"] = e.Message }, isError: true);
            }
            catch (Exception e)
            {
                var said = Offline.PlainWords.Said(e);
                if (tool.Writes) said = Tia.WhatChanged.Say(e, said);
                Log.Error("tool " + name + " failed: " + (tool.Writes ? said + " " : "") + e);
                ActivityJournal.Record(name, args, ok: false, Elapsed(), null, e.GetType().Name + ": " + said);
                return ToolResult(new Dictionary<string, object>
                {
                    ["error"] = said,
                    ["exception"] = e.GetType().FullName,
                    ["openness"] = OpennessRuntime.Loaded?.Label,
                }, isError: true);
            }
            finally { Tia.WhatChanged.Finish(); }
        }

        /// <summary>
        /// Online and offline side by side (reviewer, 2026-12-18): an offline answer says which export folder it was read from;
        /// while an export is open, a tia_ answer says it comes from the project in TIA Portal, so a name found in both is
        /// never taken for the other. Lists are left as they are (their items name their PLC).
        /// </summary>
        internal static object WithSource(string tool, object value)
        {
            if (value is Dictionary<string, object> changed && tool.StartsWith("offline_", StringComparison.Ordinal) &&
                global::TiaMcpBridge.Offline.OfflineExports.ReadAgainNote() is string readAgain)
                changed["export_changed"] = readAgain;        // reviewer, 2026-12-21: one plain line when the folder was read again
            if (!(value is Dictionary<string, object> dict) || dict.ContainsKey("answer_from")) return value;
            if (tool.StartsWith("offline_", StringComparison.Ordinal))
            {
                if (dict.TryGetValue("export", out var export) && export is string name)
                    dict["answer_from"] = "offline: the export folder " + name + " (exported files, not the project in TIA Portal)";
                else if (dict.TryGetValue("left", out var left) && dict.TryGetValue("right", out var right))
                    dict["answer_from"] = "offline: the export folders " + left + " and " + right + " (exported files, not the project in TIA Portal)";
            }
            else if (tool.StartsWith("tia_", StringComparison.Ordinal) && tool != "tia_status" && global::TiaMcpBridge.Offline.OfflineExports.Opened().Count > 0)
                dict["answer_from"] = "online: the project open in TIA Portal (not an export folder opened offline)";
            return value;
        }

        /// <summary>The answer with that note first.</summary>
        static object WithUnused(object value, string note)
        {
            if (value is string text) return "NOT USED: " + note + "\n\n" + text;
            var first = new Dictionary<string, object> { ["argument_not_used"] = note };
            if (value is Dictionary<string, object> dict) foreach (var part in dict) first[part.Key] = part.Value;
            else first["answer"] = value;
            return first;
        }

        static JsonObject ToolResult(object value, bool isError)
        {
            var text = value as string ?? JsonSerializer.Serialize(value, value?.GetType() ?? typeof(object), ResultJson);
            return new JsonObject
            {
                ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
                ["isError"] = isError,
            };
        }

        static JsonObject Error(JsonNode id, int code, string message) => new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["error"] = new JsonObject { ["code"] = code, ["message"] = message },
        };

        sealed class RpcError : Exception
        {
            public int Code { get; }
            public RpcError(int code, string message) : base(message) => Code = code;
        }
    }

    /// <summary>One STA thread for every Openness call (Openness is not thread-safe).</summary>
    internal sealed class TiaThread : IDisposable
    {
        readonly System.Collections.Concurrent.BlockingCollection<Action> queue = new System.Collections.Concurrent.BlockingCollection<Action>();
        readonly Thread thread;

        public TiaThread()
        {
            thread = new Thread(() =>
            {
                while (true)
                {
                    if (queue.TryTake(out var job)) RunGuarded(job);
                    else if (queue.IsCompleted) return;
                    else if (IdleWork.Next != null) RunGuarded(IdleWork.Step);          // a call that comes now waits for one small step
                    else if (queue.TryTake(out job, Timeout.Infinite)) RunGuarded(job);
                }
            }) { IsBackground = true, Name = "TIA Openness" };
            if (OpennessLocator.IsWindows) thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }

        public void Post(Action job) => queue.Add(job);

        /// <summary>
        /// Runs one job. Also catches the low-level errors .NET normally lets crash the process (access violations inside
        /// Siemens' native code), so a failing Openness call becomes an error message instead of a dead bridge.
        /// </summary>
#if NETFRAMEWORK
        [System.Runtime.ExceptionServices.HandleProcessCorruptedStateExceptions]
        [System.Security.SecurityCritical]
#endif
        static void RunGuarded(Action job)
        {
            try { job(); }
            catch (Exception e) { Log.Error("TIA thread: " + e); }
        }

        public void Dispose() => queue.CompleteAdding();
    }
}
