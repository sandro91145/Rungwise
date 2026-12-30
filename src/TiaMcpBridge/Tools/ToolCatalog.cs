using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TiaMcpBridge.Mcp;
using TiaMcpBridge.Tia;

namespace TiaMcpBridge.Tools
{
    internal static class ToolCatalog
    {
        /// <summary>The instructions for a read-only bridge: what it is, first, so the workflow below is read as reading only.</summary>
        public static string InstructionsFor(bool readOnly) => readOnly
            ? "READ-ONLY: this bridge offers only tools that read. It does not write, delete, compile, save, apply pending changes or " +
              "restore backups, and review mode has no effect; the steps below that change the project do not apply. If the user wants a " +
              "change, tell them read-only is on (tia_status says why) and describe the change for them to make in TIA Portal.\n\n" + Instructions
            : Instructions;

        public const string Instructions =
@"This server controls Siemens TIA Portal (V17 and later) through the Openness API.

Typical workflow:
1. tia_status to see installed versions and the connection state.
2. tia_connect to attach to the TIA Portal the engineer has open (TIA Portal may show an Openness access prompt the user must accept the first time).
3. tia_open_project if no project is open yet. The tools find the PLC themselves; tia_list_plcs (slow on a big project) only when the project has several.
4. tia_list_blocks / tia_read_block / tia_list_tags to understand the existing program BEFORE changing it.
5. tia_write_source to create or update SCL blocks, DBs and UDTs (use 'folder' to keep new blocks together). It compiles the written blocks and returns errors; fix them and call it again until there are no errors. Compile the whole PLC (tia_compile) at the end of bigger changes.
6. tia_save_project only when the user asks for it.
Exported files (no TIA Portal needed): offline_open with the export folder, then the offline_ tools (offline_compare for two exports); never tia_connect for them.

Rules:
- tia_write_source REPLACES existing blocks with the same name. Read a block first if you are modifying it, and keep everything you were not asked to change.
- Never rewrite an existing LAD/FBD/GRAPH/STL block (for example Main/OB1) as SCL. Put new logic in a NEW block and call it; tia_write_source refuses such replacements unless the user explicitly confirmed and you pass allow_language_change=true.
- Every replaced or deleted block is backed up automatically as XML. Tell the user the backup id when you replace something important. tia_list_backups / tia_restore_backup bring the original back, also after the project was saved.
- To copy a block use tia_copy_block (never export and re-import it through the chat).
- A new LAD/FBD block: tia_create_block (interface + empty network), then tia_add_call / tia_edit_networks. Never write a whole block's SimaticML by hand.
- To call an FB/FC from a LAD/FBD block use tia_add_call (the bridge builds the network and the instance DB). For one operand, constant or condition: tia_edit_networks with operand / negate / add / remove, no SimaticML.
- Big LAD/FBD/STL blocks (many networks): never rewrite or re-import the whole block for a change. Use tia_read_networks (overview, then only the networks you need) and tia_edit_networks with only the changed / new / deleted networks. Make big changes in several small steps.
- Prefer SCL for generated logic. Write TIA Portal SCL (FUNCTION_BLOCK ""Name"", VERSION, VAR_INPUT ..., BEGIN ... END_FUNCTION_BLOCK), use #name for local variables and ""Name"" for global ones.
- Use symbolic names; avoid absolute addresses except in tag tables.
- To open a project when no TIA Portal is running, call tia_open_project directly (not tia_connect mode='start' first): TIA Portal then starts with the project and shows its own log on for protected projects.
- Protected projects (user management): tia_open_project shows a 'Log on' window on the user's PC. Never ask for or accept passwords in the chat; tell the user to enter them in that window. Opening the project in TIA Portal and logging on there, then tia_connect, also works.
- Review mode (switched on by the user): write tools do not change TIA Portal; they answer ""staged"" and the change waits in the app for the user to review and apply. Then do not compile or read back those blocks until tia_pending_changes shows them applied; ask the user to apply them, and fix problems they report.
- Fail-safe (F) blocks, the blocks of the safety program and tags on fail-safe I/O are read only: every write tool refuses them. Changing them is for a person in TIA Portal.
- GRAPH blocks: tia_read_networks lists the steps and transitions and reads single ones (part 'S7' or 'T3'); tia_edit_networks replaces one, or adds or takes out one step with its transition. Branches and jumps are changed in TIA Portal's GRAPH editor.
- Title, comment, author, family and version of a block (also SCL and DBs), title and comment of a network: tia_edit_networks with action text. After a change you may offer to note it there; never do it unasked.
- This bridge never downloads to a PLC. Testing on real hardware is the engineer's decision.";

        const string PlcArg = "PLC, CPU or device; optional if only one.";

        const string ReadOnlyRefusal = "Nothing was changed: the bridge runs in read-only mode. ";

        /// <summary>What became of the call that TIA Portal's end cut off.</summary>
        static string AfterLosing(Tool tool)
        {
            switch (tool.Name)
            {
                case "tia_save_project":
                case "tia_close_project":
                case "tia_create_project":
                case "tia_open_project":
                    return " It happened during " + tool.Name + ": when the project is open again, check whether the last changes are in it.";
            }
            return tool.Writes ? " What this call was writing was not saved, so it is lost with them: when the project is open again, do it again." : "";
        }

        public static List<Tool> Build(TiaSession s, bool readOnly)        {
            var all = new List<Tool>
            {
                // ------------------------------------------------------------ connection
                new Tool
                {
                    Name = "tia_status",
                    Title = "TIA Portal status",
                    Description = "Shows the TIA Portal versions, the connection, the open project and setup problems. A call over about 40 s goes on in the background and other calls answer 'busy': call tia_status with wait_seconds to get its result.",
                    InputSchema = new Schema()
                        .Int("wait_seconds", "Max 50: wait for the action in the background.")
                        .Build(),
                    Handler = a => Diagnostics.Report(s),
                },
                new Tool
                {
                    Name = "tia_open_dashboard",
                    Title = "Open dashboard",
                    Description = "Opens the dashboard on the user's PC, when they ask to see what happened: actions, backups with restore, the log.",
                    InputSchema = new Schema().Build(),
                    Handler = a => Setup.SetupActions.OpenDashboard(),
                },
                new Tool
                {
                    Name = "tia_open_app",
                    Title = "Open TIA app",
                    Description = "Opens the app on the user's PC, when they want to look themselves: blocks, tag tables, ports.",
                    InputSchema = new Schema().Build(),
                    Handler = a => Setup.SetupActions.OpenApp(),
                },
                new Tool
                {
                    Name = "tia_list_processes",
                    Title = "List running TIA Portal instances",
                    Description = "Lists running TIA Portals with process id and open project.",
                    InputSchema = new Schema().Build(),
                    Handler = a =>
                    {
                        // the processes first: listing them loads Openness, and its label read before was null on the first call
                        var processes = TiaSession.DescribeProcesses(s.GetProcesses());
                        return new Dictionary<string, object> { ["openness"] = OpennessRuntimeLabel(s), ["processes"] = processes };
                    },
                },
                new Tool
                {
                    Name = "tia_connect",
                    Title = "Connect to TIA Portal",
                    Description = "Attaches to a running TIA Portal (default) or, with mode='start', starts one that keeps running on its own (with_ui=false: a " +
                                  "hidden one that closes with the bridge). The first attach shows an Openness access prompt inside TIA Portal that the user " +
                                  "must allow.",
                    InputSchema = new Schema()
                        .Str("mode", "'attach' to a running TIA Portal or 'start' a new one.", false, "attach", "start")
                        .Int("process_id", "From tia_list_processes.")
                        .Bool("with_ui", "When starting: show its window.", true)
                        .Build(),
                    Handler = a =>
                    {
                        var mode = a.Str("mode") ?? "attach";
                        if (!mode.Equals("attach", StringComparison.OrdinalIgnoreCase) && !mode.Equals("start", StringComparison.OrdinalIgnoreCase))
                            throw new UserError("'mode' must be 'attach' (to the TIA Portal the user has open) or 'start' (a new TIA Portal); got '" + mode + "'.");
                        s.Connect(mode.ToLowerInvariant(), a.Int("process_id"), a.Bool("with_ui", true));
                        return new Dictionary<string, object>
                        {
                            ["connected"] = s.ConnectionDescription,
                            ["openness"] = OpennessRuntimeLabel(s),
                            ["projects"] = s.OpenProjects().Select(s.DescribeProject).ToList(),
                        };
                    },
                },
                new Tool
                {
                    Name = "tia_disconnect",
                    Title = "Disconnect from TIA Portal",
                    Description = "Releases the connection. A TIA Portal the bridge started is closed, an attached one keeps running.",
                    InputSchema = new Schema().Build(),
                    Handler = a => { s.Disconnect(); return "Disconnected."; },
                },

                // ------------------------------------------------------------ projects
                new Tool
                {
                    Name = "tia_open_project",
                    Title = "Open project",
                    Description = "Opens a TIA Portal project (.ap17 to .ap21) or archive (.zap); starts TIA Portal when none runs. Big projects take minutes: " +
                                  "check with tia_status wait_seconds=40. Protected projects: a 'Log on' " +
                                  "window opens on the PC; tell the user. NEVER ask the user for the password in the chat.",
                    InputSchema = new Schema()
                        .Str("path", "Full path, e.g. C:\\Projects\\Line1\\Line1.ap19", true)
                        .Bool("upgrade", "An older project: an upgraded copy goes to a new folder; the original stays.", false)
                        .Str("retrieve_to", "For an archive: new or empty folder the user names.")
                        .Str("user", "Protected projects: user name for the Log on window (never a password).", false)
                        .Str("user_type", "'local' (user of the project, default) or 'global' (UMC user).", false, "local", "global")
                        .Build(),
                    Handler = a =>
                    {
                        // an upgrade writes an upgraded copy (seen: a new <name>_V21 folder) that the old TIA Portal version cannot open
                        if (readOnly && a.Bool("upgrade", false))
                            throw new UserError(ReadOnlyRefusal + "upgrade=true writes an upgraded project to a new folder next to this one, and the older " +
                                                "TIA Portal version cannot open it. Upgrade a copy in TIA Portal, or ask the user to turn read-only mode off.");
                        var requested = a.Str("path", true);
                        var upgrade = a.Bool("upgrade", false);
                        var answer = s.DescribeProject(s.OpenProject(requested, upgrade, a.Str("user", false), a.Str("user_type", false), a.Str("retrieve_to")));
                        if (ProjectArchive.Is(requested))
                            answer["retrieved_from"] = requested + " (not changed; from now on work with the project file in path)";
                        else if (upgrade) UpgradedTo(answer, requested);
                        return answer;
                    },
                },
                new Tool
                {
                    Name = "tia_create_project",
                    Title = "Create project",
                    Description = "Creates a new, empty project in <directory>\\<name>. Use tia_add_device to add a PLC.",
                    Writes = true,
                    InputSchema = new Schema()
                        .Str("directory", "Parent directory, e.g. C:\\Projects", true)
                        .Str("name", "Project name", true)
                        .Build(),
                    Handler = a => s.DescribeProject(s.CreateProject(a.Str("directory", true), a.Str("name", true))),
                },
                new Tool
                {
                    Name = "tia_project_info",
                    Title = "Project info",
                    Description = "Shows the open project and its PLCs.",
                    InputSchema = new Schema().Build(),
                    Handler = a => new Dictionary<string, object>
                    {
                        ["project"] = s.DescribeProject(s.Project),
                        ["plcs"] = DescribePlcs(s),
                    },
                },
                new Tool
                {
                    Name = "tia_save_project",
                    Title = "Save project",
                    Description = "Saves the open project. Only call this when the user asked for it.",
                    Writes = true,
                    InputSchema = new Schema().Build(),
                    Handler = a => { s.SaveProject(); return s.DescribeProject(s.Project); },
                },
                new Tool
                {
                    Name = "tia_close_project",
                    Title = "Close project",
                    Description = "Closes the open project. If it has unsaved changes, say what happens to them: save=true saves them, " +
                                  "save=false DISCARDS them (only when the user said so); without 'save' such a project is not closed.",
                    Destructive = true,
                    InputSchema = new Schema().Bool("save", "true: save before closing. false: close and discard unsaved changes. " +
                                                            "Leave it out to close only a project without unsaved changes.").Build(),
                    Handler = a =>
                    {
                        // save=true writes the project, save=false throws away the user's own unsaved edits
                        if (readOnly && a.BoolOrNull("save") != null)
                            throw new UserError(ReadOnlyRefusal + "tia_close_project with 'save' either saves the project or discards the user's unsaved " +
                                                "changes. Call it without 'save' to close a project that has no unsaved changes; one with unsaved changes the user saves or closes in TIA Portal.");
                        return "Project closed." + s.CloseProject(a.BoolOrNull("save"));
                    },
                },

                // ------------------------------------------------------------ hardware
                new Tool
                {
                    Name = "tia_list_plcs",
                    Title = "List PLCs",
                    Description = "Lists the PLCs of the open project.",
                    InputSchema = new Schema().Build(),
                    Handler = a => s.Plcs.Count == 0 ? (object)new Dictionary<string, object> { ["count"] = 0, ["plcs"] = new object[0], ["note"] = s.NoPlcText() + " Add one with tia_add_device, or open another project with tia_open_project." } : DescribePlcs(s),
                },
                new Tool
                {
                    Name = "tia_list_hardware",
                    Title = "List hardware",
                    Description = "Lists the stations; with 'station' the modules (order number, firmware, I/O addresses, " +
                                  "fail-safe) and network (IP, PROFINET name, IO system).",
                    InputSchema = new Schema()
                        .Str("station", "Station or CPU name, or a part of it.")
                        .Str("what", "network: also IPs used twice; addresses: tags, uses and modules that do not match (station = CPU).", false, "stations", "modules", "network", "addresses", "all")
                        .Int("from", "First row (next page).")
                        .Int("limit", null)
                        .Build(),
                    Handler = a => Hardware.List(s, a.Str("station"), a.Str("what"), a.Int("from"), a.Int("limit")),
                },
                new Tool
                {
                    Name = "tia_write_io_list",
                    Title = "Write the I/O list",
                    Description = "Writes the I/O list of a PLC as a CSV for Excel, with tags, modules, sockets, uses and free channels.",
                    WritesFiles = true,
                    InputSchema = new Schema()
                        .Str("file", "Full path, .csv.", true)
                        .Str("station", null)
                        .Str("plc", PlcArg)
                        .Bool("overwrite", "Only if the user agreed.", false)
                        .Build(),
                    Handler = a => PortSignals.WriteListAnswer(s, a.Str("plc"), a.Str("station"), a.Str("file", true), a.Bool("overwrite", false)),
                },
                new Tool
                {
                    Name = "tia_hardware_changes",
                    Title = "What changed in the hardware",
                    Description = "Keeps the hardware in a file (save), or says what changed since (compare): stations, modules, addresses, IPs, ports.",
                    WritesFiles = true,
                    InputSchema = new Schema()
                        .Str("what", null, true, "save", "compare")
                        .Str("file", "Full path, .json.", true)
                        .Bool("overwrite", "Only if the user agreed.", false)
                        .Int("from", null)
                        .Build(),
                    Handler = a => HardwareChanges.Answer(s, a.Str("what", true), a.Str("file", true), a.Bool("overwrite", false), a.Int("from"), null),
                },
                new Tool
                {
                    Name = "tia_list_ports",
                    Title = "List ports",
                    Description = "Lists the PROFINET and IO-Link ports: on or off, speed, partner in the topology, and what is worth a look (off but " +
                                  "connected, speeds that differ). Not online.",
                    InputSchema = new Schema()
                        .Str("station", "As for tia_list_hardware; gives every setting.")
                        .Bool("only_to_check", "Only ports worth a look.", false)
                        .Int("from", "First row (next page).")
                        .Int("limit", null)
                        .Build(),
                    Handler = a => Ports.List(s, a.Str("station"), a.Bool("only_to_check", false), a.Int("from"), a.Int("limit")),
                },
                new Tool
                {
                    Name = "tia_add_device",
                    Title = "Add device",
                    Description = "Adds a device, e.g. a CPU. The firmware version must be one your TIA Portal supports.",
                    Writes = true,
                    InputSchema = new Schema()
                        .Str("type_identifier", "E.g. 'OrderNumber:6ES7 516-3AN02-0AB0/V2.9'.", true)
                        .Str("name", "Of the CPU or head module, e.g. PLC_1.", true)
                        .Str("device_name", "Of the station (default: name).")
                        .Build(),
                    Handler = a =>
                    {
                        // seen on V20: in review mode the device went into the project at once; review mode promises that nothing
                        // changes before the user applies it, and a device cannot wait as a pending change
                        if (Staging.ReviewMode)
                            throw new UserError("Review mode is on, and adding a device cannot wait as a pending change, so nothing was added. " +
                                                "Ask the user to add it in TIA Portal (or to switch review mode off for it).");
                        var device = s.AddDevice(a.Str("type_identifier", true), a.Str("name", true), a.Str("device_name"));
                        return new Dictionary<string, object> { ["device"] = Late.Str(device, "Name"), ["plcs"] = DescribePlcs(s) };
                    },
                },

                new Tool
                {
                    Name = "tia_add_module",
                    Title = "Add a module",
                    Description = "Plugs one module into a free slot of a station; only a server module moves, one slot on, to make room. Fail-safe modules are refused. Tell the user what 'safety' says.",
                    Writes = true,
                    InputSchema = new Schema()
                        .Str("station", null, true)
                        .Str("order_number", "E.g. 6ES7 521-1BH00-0AB0.", true)
                        .Str("firmware", "Default: the newest that fits.")
                        .Int("slot", "Default: first free.")
                        .Str("name", null)
                        .Build(),
                    Handler = a => ModulePlug.Add(s, a.Str("station", true), a.Str("order_number", true), a.Str("firmware"), a.Int("slot"), a.Str("name"), Staging.ReviewMode),
                },

                new Tool
                {
                    Name = "tia_set_network",
                    Title = "Set IP address and PROFINET name",
                    Description = "Sets the IP address, mask or PROFINET name of a station in the project. Refused: taken or wrong ones, stations with a safety side.",
                    Writes = true,
                    InputSchema = new Schema()
                        .Str("station", null, true)
                        .Str("interface", "E.g. X1; needed if it has several.")
                        .Str("ip", null)
                        .Str("mask", null)
                        .Str("profinet_name", "'(automatic)': TIA Portal's own.")
                        .Build(),
                    Handler = a => NetworkSettings.Set(s, a.Str("station", true), a.Str("interface"), a.Str("ip"), a.Str("mask"), a.Str("profinet_name"), Staging.ReviewMode),
                },
                new Tool
                {
                    Name = "tia_set_io_system",
                    Title = "Put a device into an IO system",
                    Description = "Puts a device into a controller's IO system, moves it to another or takes it out. Refused: fail-safe devices. At a fail-safe PLC: always reviewed.",
                    Writes = true,
                    InputSchema = new Schema()
                        .Str("station", null, true)
                        .Str("controller", "Station or CPU; '(none)': out.", true)
                        .Str("interface", null)
                        .Str("controller_interface", null)
                        .Int("device_number", "Default: a free one.")
                        .Bool("leave_subnet", "With '(none)'.")
                        .Build(),
                    Handler = a => IoSystems.Set(s, a.Str("station", true), a.Str("interface"), a.Str("controller", true), a.Str("controller_interface"), a.Int("device_number"), a.BoolOrNull("leave_subnet") ?? false, Staging.ReviewMode),
                },
                new Tool
                {
                    Name = "tia_set_port",
                    Title = "Set a port or its partner",
                    Description = "Sets one setting of a PROFINET port, or its partner in the topology; names and values as in tia_list_ports. Refused: stations with a safety side.",
                    Writes = true,
                    InputSchema = new Schema()
                        .Str("station", null, true)
                        .Str("port", "E.g. X1 P1R.", true)
                        .Str("setting", "on, speed, monitoring, end_of_..., or partner.", true)
                        .Str("value", "For partner: 'ET_1, X1 P2R' or '(none)'.", true)
                        .Build(),
                    Handler = a => PortSettings.Set(s, a.Str("station", true), a.Str("port", true), a.Str("setting", true), a.Str("value", true), Staging.ReviewMode),
                },

                // ------------------------------------------------------------ program
                new Tool
                {
                    Name = "tia_list_blocks",
                    Title = "List blocks",
                    Description = "Lists program blocks and PLC data types (UDT) with folder, number and language, and the folders " +
                                  "with their own count and the total with_subfolders. consistent=false: not compiled (short lists or check_compiled).",
                    InputSchema = new Schema()
                        .Str("plc", PlcArg)
                        .Str("folder", "This folder and below, e.g. 'Conveyors/Motors'; %2F: slash in a name.")
                        .Str("name_contains", "Only items whose name contains this text.")
                        .Bool("include_types", "Also list PLC data types.", true)
                        .Int("limit", "Most items (default: as many as fit).", 500)
                        .Bool("include_folders", "Also list the folders.", true)
                        .Bool("check_compiled", "Also read 'consistent' (slow).", false)
                        .Build(),
                    Handler = a => (object)NoPlc(s, a, "items") ?? PlcOps.ListBlocks(s.ResolvePlc(a.Str("plc")), a.Str("folder"), a.Str("name_contains"),
                        a.Bool("include_types", true), a.Int("limit"), a.Bool("include_folders", true), a.Bool("check_compiled", false)),
                },
                new Tool
                {
                    Name = "tia_read_block",
                    Title = "Read block",
                    Description = "Returns a block or PLC data type. SCL/STL blocks, DBs and UDTs as source text, as tia_write_source takes it (with 'retain': the members kept through a power cycle); LAD/FBD/GRAPH blocks as Openness XML (retentive members there have Remanence=\"Retain\").",
                    InputSchema = new Schema()
                        .Str("name", "Block or PLC data type name.", true)
                        .Str("plc", PlcArg)
                        .Str("format", "Default auto.", false, "auto", "source", "xml")
                        .Bool("whole", "true: everything at once; otherwise a big block comes in parts or points to tia_read_networks.", false)
                        .Int("from_line", "Next part of a big source ('next' names it).")
                        .Build(),
                    Handler = a => PlcOps.ReadBlock(s.ResolvePlc(a.Str("plc")), a.Str("name", true), a.Str("format"), a.Bool("whole", false), a.Int("from_line"), s.ShownCulture()),
                },
                new Tool
                {
                    Name = "tia_write_source",
                    Title = "Write SCL / STL / DB / UDT source",
                    Description = "Writes source text into the PLC: generates the blocks/types it declares (existing ones are REPLACED), " +
                                  "compiles them and returns the errors. For a few lines of SCL use tia_edit_source. Several units: dependencies first. Refused, nothing changed: " +
                                  "replacing a block of another language (LAD/FBD/GRAPH/STL -> SCL) or type (FC vs FB), a know-how protected or a fail-safe (F) " +
                                  "block, a block number already taken. Members named like source keywords (name, title, version, author, family, type, time, " +
                                  "timer, counter) must be in quotes: \"name\" : String;\n\nExample:\nFUNCTION_BLOCK \"Motor\"\n{ S7_Optimized_Access := 'TRUE' " +
                                  "}\nVERSION : 0.1\nVAR_INPUT\nStart : Bool;\nEND_VAR\nVAR_OUTPUT\nRunning : Bool;\nEND_VAR\nBEGIN\n" +
                                  "#Running := #Start;\nEND_FUNCTION_BLOCK",
                    Writes = true,
                    Destructive = true,
                    InputSchema = new Schema()
                        .Str("source", null, true)
                        .Str("plc", PlcArg)
                        .Str("source_type", "scl (default) also takes TYPE and DATA_BLOCK; awl = STL.", false, "scl", "db", "udt", "awl")
                        .Str("source_name", null)
                        .Bool("keep_source", "Keep it in the project.", false)
                        .Bool("compile", null, true)
                        .Bool("compile_all", "The whole PLC, callers too.", false)
                        .Str("folder", "Folder (created if missing); a replaced block is moved there once it compiles.")
                        .Int("number", "For the one NEW block (default: next free).")
                        .Bool("allow_language_change", "Replace a LAD/FBD/GRAPH/STL block (its networks are lost). Only after the user explicitly confirmed it.", false)
                        .Bool("allow_without_backup", "Replace without a backup. ONLY after the user explicitly agreed to lose the current version.", false)
                        .Build(),
                    Handler = a => PlcOps.WriteSource(s, s.ResolvePlc(a.Str("plc")), a.Str("source", true), a.Str("source_name"),
                        a.Str("source_type"), a.Bool("keep_source", false), a.Bool("compile", true), a.Bool("allow_language_change", false), Staging.ReviewMode,
                        a.Str("folder"), a.Int("number"), a.Bool("compile_all", false), a.Bool("allow_without_backup", false)),
                },
                new Tool
                {
                    Name = "tia_edit_source",
                    Title = "Change lines of an SCL block",
                    Description = "Replaces a few lines of an SCL block without rewriting it (backup first, then compiled). Each old_text must be there exactly once, " +
                                  "as tia_read_block shows it; the rest stays the same to the letter.",
                    Writes = true,
                    InputSchema = new Schema()
                        .Str("name", null, true)
                        .Str("plc", PlcArg)
                        .Add("edits", new System.Text.Json.Nodes.JsonObject
                        {
                            ["type"] = "array",
                            ["description"] = "All refer to the block BEFORE this call. region: look only in that REGION.",
                            ["items"] = new System.Text.Json.Nodes.JsonObject
                            {
                                ["type"] = "object",
                                ["properties"] = new System.Text.Json.Nodes.JsonObject
                                {
                                    ["old_text"] = new System.Text.Json.Nodes.JsonObject { ["type"] = "string" },
                                    ["new_text"] = new System.Text.Json.Nodes.JsonObject { ["type"] = "string" },
                                    ["region"] = new System.Text.Json.Nodes.JsonObject { ["type"] = "string" },
                                },
                                ["required"] = new System.Text.Json.Nodes.JsonArray("old_text", "new_text"),
                            },
                        }, true)
                        .Build(),
                    Handler = a => SourceEdit.Run(s, s.ResolvePlc(a.Str("plc")), a.Str("name", true), a.Array("edits", true), Staging.ReviewMode),
                },
                new Tool
                {
                    Name = "tia_compile",
                    Title = "Compile",
                    MarksProject = true,
                    Description = "Compiles the PLC software (or a single block) and returns errors and warnings with their location.",
                    InputSchema = new Schema()
                        .Str("plc", PlcArg)
                        .Str("block", "Compile only this block.")
                        .Bool("include_info", "Also return informational messages.", false)
                        .Build(),
                    Handler = a => (object)NoPlc(s, a, "messages") ?? PlcOps.Compile(s.ResolvePlc(a.Str("plc")), a.Str("block"), a.Bool("include_info", false)),
                },
                new Tool
                {
                    Name = "tia_delete_block",
                    Title = "Delete block",
                    Description = "Deletes a block or PLC data type. Only use this when the user explicitly asked for it. A backup is taken first (XML, or the " +
                                  "source of a block TIA Portal cannot export); without one nothing is deleted. Refused while something still uses it.",
                    Writes = true,
                    Destructive = true,
                    InputSchema = new Schema()
                        .Str("name", "Block or PLC data type name.", true)
                        .Str("plc", PlcArg)
                        .Bool("allow_in_use", "Delete although it is still used. ONLY when the user wants that.", false)
                        .Bool("allow_without_backup", "Delete without a backup. ONLY after the user explicitly agreed to lose it for good.", false)
                        .Build(),
                    Handler = a => PlcOps.DeleteBlock(s, s.ResolvePlc(a.Str("plc")), a.Str("name", true), Staging.ReviewMode, a.Bool("allow_without_backup", false), a.Bool("allow_in_use", false)),
                },
                new Tool
                {
                    Name = "tia_list_backups",
                    Title = "List block backups",
                    Description = "Lists the automatic backups of blocks, data types and tag tables, taken before they were replaced, deleted or restored, " +
                                  "newest first, for the open project file (a copy of the project has its own) and PLC. tia_restore_backup takes the id.",
                    InputSchema = new Schema()
                        .Str("plc", PlcArg)
                        .Str("block", "Only backups of this block.")
                        .Bool("all_projects", "List backups of every project and PLC.", false)
                        .Build(),
                    Handler = a => PlcOps.ListBackups(s, a.Bool("all_projects", false) || (string.IsNullOrWhiteSpace(a.Str("plc")) && !s.HasPlc) ? null : s.ResolvePlc(a.Str("plc")), a.Str("block"), a.Bool("all_projects", false)),
                },
                new Tool
                {
                    Name = "tia_restore_backup",
                    Title = "Restore block backup",
                    Description = "Restores a block, PLC data type or tag table from a backup (tia_list_backups) into its original folder and language, and " +
                                  "compiles it. The current version is backed up first, so a restore can be undone. A backup saved as source that still does not " +
                                  "compile lands in the root (folder_note).",
                    Writes = true,
                    Destructive = true,
                    InputSchema = new Schema()
                        .Str("id", "Backup id from tia_list_backups.", true)
                        .Str("plc", "PLC name. Default: the PLC the backup was taken in.")
                        .Bool("allow_other_project", "Allow a backup of another project, copy or PLC. ONLY when the user explicitly asked to bring it into this one.", false)
                        .Bool("compile", "Compile the restored block and return the result.", true)
                        .Bool("allow_without_backup", "Replace without a backup. ONLY after the user explicitly agreed to lose the current version.", false)
                        .Build(),
                    Handler = a => PlcOps.RestoreBackup(s, PlcOps.BackupPlc(s, a.Str("id", true), a.Str("plc")), a.Str("id", true), a.Bool("allow_other_project", false), Staging.ReviewMode, a.Bool("compile", true), a.Bool("allow_without_backup", false)),
                },

                new Tool
                {
                    Name = "tia_find_references",
                    Title = "Cross-references",
                    Description = "Lists every use of a tag, DB member, local (#x) or address (%I0.0, also E 0.0) in all blocks, with block, network or SCL " +
                                  "line, access (R, W, RW, Call) and instruction (Coil, TON.PT, block parameter); uses inside safety blocks are marked. A DB " +
                                  "name also finds its members, a PLC data type or FB name its declarations and instance DBs. The first search reads everything " +
                                  "(a minute or two on big projects).",
                    InputSchema = new Schema()
                        .Str("operand", "E.g. DI_Start, \"Motor_DB\".Speed or %Q4.0; #Fault: only locals.", true)
                        .Str("plc", "Only this PLC.")
                        .Bool("contains", "Also operands that only contain the text.", true)
                        .Int("limit", "Most usages.", 200)
                        .Build(),
                    Handler = a => (object)NoPlc(s, a, "usages") ?? XrefIndex.Find(s, a.Str("plc"), a.Str("operand", true), a.Bool("contains", true), a.Int("limit")),
                },

                // ------------------------------------------------------------ tags
                new Tool
                {
                    Name = "tia_list_tags",
                    Title = "List PLC tags",
                    Description = "Lists PLC tag tables with their tags (name, data type, address, comment) and user constants. Tags on the addresses of fail-safe I/O are marked " +
                                  "safety_io. Over " + PlcOps.MaxListedTags + " tags and no 'table': only the tables and their tag counts.",
                    InputSchema = new Schema()
                        .Str("plc", PlcArg)
                        .Str("table", "Only this table.")
                        .Bool("include_tags", "false: table names and counts only.", true)
                        .Int("from", "With table: first tag, for the next page.")
                        .Bool("languages", "Comments in every language.", false)
                        .Bool("whole", "Every tag, however long the answer.", false)
                        .Build(),
                    Handler = a => (object)NoPlc(s, a, "tables") ?? PlcOps.ListTags(s.ResolvePlc(a.Str("plc")), a.Str("table"), a.Bool("include_tags", true), s, a.Bool("whole", false), a.Int("from"), a.Bool("languages", false)),
                },
                new Tool
                {
                    Name = "tia_write_tags",
                    Title = "Create / update PLC tags",
                    Description = "Creates PLC tags and user constants or updates existing ones (matched by name) in a tag table (created if missing; without 'table' the default " +
                                  "one); the table is backed up before an existing tag changes. Refused, and nothing written: an address that does not fit the " +
                                  "data type, String/DTL (declare those in a DB), a name used in another table, tags on fail-safe I/O addresses.",
                    Writes = true,
                    InputSchema = new Schema()
                        .Add("tags", new System.Text.Json.Nodes.JsonObject
                        {
                            ["type"] = "array",
                            ["description"] = "Tags to write.",
                            ["items"] = new System.Text.Json.Nodes.JsonObject
                            {
                                ["type"] = "object",
                                ["properties"] = new System.Text.Json.Nodes.JsonObject
                                {
                                    ["name"] = new System.Text.Json.Nodes.JsonObject { ["type"] = "string" },
                                    ["data_type"] = new System.Text.Json.Nodes.JsonObject { ["type"] = "string", ["description"] = "e.g. Bool, Int, Real, Word" },
                                    ["address"] = new System.Text.Json.Nodes.JsonObject { ["type"] = "string", ["description"] = "e.g. %I0.0, %Q4.1, %MW10, %IW64" },
                                    ["comment"] = new System.Text.Json.Nodes.JsonObject { ["description"] = "Text, or per language: {\"de-DE\": \"...\"}" },
                                },
                                ["required"] = new System.Text.Json.Nodes.JsonArray("name"),
                            },
                        }, false)
                        .Add("constants", new System.Text.Json.Nodes.JsonObject
                        {
                            ["type"] = "array",
                            ["description"] = "User constants: {name, data_type, value, comment}.",
                            ["items"] = new System.Text.Json.Nodes.JsonObject { ["type"] = "object" },
                        }, false)
                        .Str("plc", PlcArg)
                        .Str("table", "Tag table name.")
                        .Build(),
                    Handler = a => PlcOps.WriteTags(s, s.ResolvePlc(a.Str("plc")), a.Str("table"), a.Array("tags"), Staging.ReviewMode, a.Array("constants")),
                },

                // ------------------------------------------------------------ XML
                new Tool
                {
                    Name = "tia_export_xml",
                    Title = "Export XML",
                    Description = "Exports a block, PLC data type or tag table as Openness XML (SimaticML). A big one comes without its content and says what to " +
                                  "use instead; whole=true returns it anyway.",
                    InputSchema = new Schema()
                        .Str("name", "Name of the block, type or tag table.", true)
                        .Str("kind", "'block' (also for types) or 'tagtable'.", false, "block", "tagtable")
                        .Str("plc", PlcArg)
                        .Bool("with_defaults", "Include default values (larger output).", false)
                        .Bool("whole", "Return it however big it is.", false)
                        .Build(),
                    Handler = a => PlcOps.ExportXmlByName(s.ResolvePlc(a.Str("plc")), a.Str("kind") ?? "block", a.Str("name", true), a.Bool("with_defaults", false), a.Bool("whole", false), culture: s.ShownCulture()),
                },
                new Tool
                {
                    Name = "tia_import_xml",
                    Title = "Import XML",
                    Description = "Imports Openness XML (SimaticML) for a block, PLC data type or tag table into a folder. Existing items with the same name are REPLACED. " +
                                  "Use this for LAD/FBD blocks; for SCL prefer tia_write_source.",
                    Writes = true,
                    Destructive = true,
                    InputSchema = new Schema()
                        .Str("xml", null, true)
                        .Str("kind", null, true, "block", "type", "tagtable")
                        .Str("folder", "Target folder (created if missing).")
                        .Str("plc", PlcArg)
                        .Bool("allow_without_backup", "Replace without a backup. ONLY after the user explicitly agreed to lose the current version.", false)
                        .Build(),
                    Handler = a => PlcOps.ImportXml(s, s.ResolvePlc(a.Str("plc")), a.Str("kind", true), a.Str("xml", true), a.Str("folder"), review: Staging.ReviewMode, allowWithoutBackup: a.Bool("allow_without_backup", false)),
                },
            };

            all.Add(new Tool
            {
                Name = "tia_delete_tag_table",
                Title = "Delete a tag table",
                Description = "Deletes a PLC tag table with all its tags (not the default tag table) after an XML backup (tia_restore_backup). " +
                              "Refused while something still uses its tags.",
                Writes = true,
                InputSchema = new Schema().Str("table", "Name of the tag table.", true).Str("plc", PlcArg)
                    .Bool("allow_in_use", "Delete although its tags are still used. ONLY when the user wants that.", false).Build(),
                Handler = a => PlcOps.DeleteTagTable(s, s.ResolvePlc(a.Str("plc")), a.Str("table", true), Staging.ReviewMode, a.Bool("allow_in_use", false)),
            });
            all.Add(new Tool
            {
                Name = "tia_delete_folder",
                Title = "Delete an empty folder",
                Description = "Deletes an EMPTY folder of program blocks. One that still holds blocks or subfolders is refused with the list of what is in " +
                              "it.",
                Writes = true,
                InputSchema = new Schema().Str("folder", "Folder path, e.g. 'Tests' or 'Machine/Tests'.", true).Str("plc", PlcArg).Build(),
                Handler = a => PlcOps.DeleteFolder(s, s.ResolvePlc(a.Str("plc")), a.Str("folder", true), Staging.ReviewMode),
            });
            all.Add(new Tool
            {
                Name = "tia_copy_block",
                Title = "Copy a block",
                Description = "Copies a block or PLC data type under a new name inside TIA Portal, however big it is (nothing goes through the chat). The " +
                              "copy is not called anywhere and still uses the original's tags and instance DBs.",
                Writes = true,
                InputSchema = new Schema()
                    .Str("source", "Name of the block / data type to copy.", true)
                    .Str("new_name", "Name of the copy.", true)
                    .Int("number", "Block number of the copy (default: a free one from 9000).")
                    .Str("folder", "Folder for the copy, e.g. 'Machine/Tests' (default: the original's; created if missing).")
                    .Str("plc", PlcArg)
                    .Build(),
                Handler = a => PlcOps.CopyBlock(s, s.ResolvePlc(a.Str("plc")), a.Str("source", true), a.Str("new_name", true), a.Int("number"), a.Str("folder"), Staging.ReviewMode),
            });
            all.Add(new Tool
            {
                Name = "tia_read_networks",
                Title = "Read networks of a block",
                Description = "For big LAD/FBD/STL blocks and GRAPH, instead of the whole block. Without from/to: an overview of the networks " +
                              "(number, title, language, called blocks, operands; at most " + NetworkEdit.MaxOverviewRows + " rows). With " +
                              "from/to: those networks (at most " + NetworkEdit.MaxNetworksPerRead + ") as SimaticML, ready to change and send to " +
                              "tia_edit_networks.",
                InputSchema = new Schema()
                    .Str("name", null, true)
                    .Str("plc", PlcArg)
                    .Int("from", "First network (1 = first).")
                    .Int("to", "Default: from.")
                    .Str("part", "GRAPH: e.g. 'S7,T3'.")
                    .Bool("overview", "With from/to: overview rows.", false)
                    .Build(),
                Handler = a => NetworkEdit.Read(s.ResolvePlc(a.Str("plc")), a.Str("name", true), a.Int("from"), a.Int("to"), a.Bool("overview", false), s, a.Str("part")),
            });
            all.Add(new Tool
            {
                Name = "tia_edit_networks",
                Title = "Change networks of a block",
                Description = "Replaces, inserts or deletes single networks of a LAD/FBD/STL block (backup first). Network numbers are those " +
                              "BEFORE this call. Replace/insert take one <SW.Blocks.CompileUnit> per network (as from tia_read_networks). LAD/FBD, one operand or constant: " +
                              "operand with old, new (\"Tag\", #x, T#5s); contact or input inverted: negate with old; one condition more: add with new (or NOT \"Tag\"), at = coil, box input or signal (that branch only); less: remove with old. Any block or network: text with new, at = title, comment (or title de-DE), author, family, version. GRAPH: replace 'part' with the whole <Step> or <Transition>; insert_after (<Step> + <Transition>) or delete a step. Then compile.",
                Writes = true,
                InputSchema = new Schema()
                    .Str("name", null, true)
                    .Str("plc", PlcArg)
                    .Add("edits", new System.Text.Json.Nodes.JsonObject
                    {
                        ["type"] = "array",
                        ["items"] = new System.Text.Json.Nodes.JsonObject
                        {
                            ["type"] = "object",
                            ["properties"] = new System.Text.Json.Nodes.JsonObject
                            {
                                ["action"] = new System.Text.Json.Nodes.JsonObject { ["type"] = "string", ["enum"] = new System.Text.Json.Nodes.JsonArray("replace", "insert_after", "insert_before", "delete", "operand", "negate", "add", "remove", "text") },
                                ["network"] = new System.Text.Json.Nodes.JsonObject { ["type"] = "integer", ["description"] = "insert_after 0 = at the start." },
                                ["part"] = new System.Text.Json.Nodes.JsonObject { ["type"] = "string", ["description"] = "GRAPH: S7 or T3." },
                                ["xml"] = new System.Text.Json.Nodes.JsonObject { ["type"] = "string", ["description"] = "Replace, insert." },
                                ["old"] = new System.Text.Json.Nodes.JsonObject { ["type"] = "string" },
                                ["new"] = new System.Text.Json.Nodes.JsonObject { ["type"] = "string" },
                                ["at"] = new System.Text.Json.Nodes.JsonObject { ["type"] = "string" },
                                ["all"] = new System.Text.Json.Nodes.JsonObject { ["type"] = "boolean" },
                            },
                            ["required"] = new System.Text.Json.Nodes.JsonArray("action"),
                        },
                    }, true)
                    .Build(),
                Handler = a => NetworkEdit.EditNetworks(s, s.ResolvePlc(a.Str("plc")), a.Str("name", true), a.Array("edits", true), Staging.ReviewMode),
            });
            all.Add(new Tool
            {
                Name = "tia_create_block",
                Title = "Create a LAD/FBD block",
                Description = "Creates a new, empty LAD or FBD block (FC or FB) with its interface and one empty network. Then " +
                              "tia_add_call or tia_edit_networks. For SCL blocks, DBs and UDTs use tia_write_source.",
                Writes = true,
                InputSchema = new Schema()
                    .Str("name", null, true)
                    .Str("type", null, false, "FC", "FB")
                    .Str("language", null, false, "LAD", "FBD")
                    .Add("interface", new System.Text.Json.Nodes.JsonObject
                    {
                        ["type"] = "object",
                        ["description"] = "Sections: input, output, in_out, static (FB only), temp, constant. Each a list of \"Name : Type := start // comment\" (UDTs and FBs in quotes: \"Motor : \\\"UDT_Motor\\\"\") " +
                                          "or {\"name\", \"type\", \"start_value\", \"comment\", \"retain\"}. " +
                                          "Start values and retain only in an FB's input, output, in_out and static; start values also in constants.",
                    }, false)
                    .Str("return_type", "FC only (default Void).")
                    .Int("number", "Default: lowest free.")
                    .Str("folder", "Folder (created if missing).")
                    .Str("title", null)
                    .Str("comment", null)
                    .Str("plc", PlcArg)
                    .Build(),
                Handler = a => NewBlock.Create(s, s.ResolvePlc(a.Str("plc")), a.Str("name", true), a.Str("type"), a.Str("language"), a.Object("interface"),
                    a.Str("return_type"), a.Int("number"), a.Str("folder"), a.Str("title"), a.Str("comment"), Staging.ReviewMode),
            });
            all.Add(new Tool
            {
                Name = "tia_add_call",
                Title = "Add a call network",
                Description = "Adds ONE new LAD/FBD network that calls an FB or FC, built from its interface (also for a " +
                              "pending FB). Operands as in TIA Portal: \"Tag\", \"DB\".values[3], #list[#i], TRUE, T#5s. An FC needs all its inputs and in/outs assigned; other parameters left out stay open. For an FB " +
                              "the instance DB is created when missing, or with multi_instance=true a static variable of the calling FB. Then compile.",
                Writes = true,
                InputSchema = new Schema()
                    .Str("block", null, true)
                    .Str("call", null, true)
                    .Add("parameters", new System.Text.Json.Nodes.JsonObject
                    {
                        ["type"] = "object",
                        ["description"] = "Operand per parameter, e.g. {\"Running\": \"\\\"Motor_DB\\\".busy\"}.",
                        ["additionalProperties"] = new System.Text.Json.Nodes.JsonObject { ["type"] = "string" },
                    }, false)
                    .Str("instance", "FB only: name of the instance DB (default <FB>_DB) or of the static variable.")
                    .Bool("multi_instance", "FB only.", false)
                    .Str("instance_folder", "Of a new instance DB (default: the FB's).")
                    .Int("after_network", "0 = at the start. Default: at the end.")
                    .Str("title", null)
                    .Str("comment", null)
                    .Str("plc", PlcArg)
                    .Build(),
                Handler = a => CallNetwork.AddCall(s, s.ResolvePlc(a.Str("plc")), a.Str("block", true), a.Str("call", true), a.Str("instance"), a.Bool("multi_instance", false),
                    a.Object("parameters"), a.Int("after_network"), a.Str("title"), a.Str("comment"), a.Str("instance_folder"), Staging.ReviewMode),
            });
            all.Add(new Tool
            {
                Name = "tia_pending_changes",
                Title = "Pending changes (review mode)",
                Description = "Review mode: changes Claude made wait in the TIA MCP Bridge app until the user applies them there. Lists the pending ones, then the last few others (applied, failed, discarded), and whether review mode is on.",
                InputSchema = new Schema().Bool("all", "Also all finished ones.", false).Str("since", "Finished since: 2026-12-28.").Build(),
                Handler = a =>
                {
                    var project = s.IsConnected ? Backups.ProjectName(s) : null;
                    var projectPath = s.IsConnected ? TiaSession.ProjectPath(s.CurrentProjectOrNull()) : null;
                    var gone = s.NoticeUnsaved();                    // the user closed the project without saving, perhaps opened it again
                    var all1 = a.Bool("all", false);
                    DateTime? since = null;
                    if (!string.IsNullOrWhiteSpace(a.Str("since")))
                        since = DateTime.TryParseExact(a.Str("since").Trim(), new[] { "yyyy-MM-dd", "yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss" }, System.Globalization.CultureInfo.InvariantCulture,
                                                       System.Globalization.DateTimeStyles.None, out var day) ? day : throw new UserError("'since' is a day or a time, as 2026-12-28 or 2026-12-28 14:30; got '" + a.Str("since") + "'.");
                    var here = Staging.List(project, projectPath: projectPath);
                    var items = Staging.Listed(project, projectPath, all1, since, here);
                    var shown = items.ToList();
                    var answer = new Dictionary<string, object>
                    {
                        ["review_mode"] = Staging.ReviewMode,
                        ["pending"] = items.Count(i => i.Status == Staging.States.Pending),
                    };
                    var failed = items.Count(i => i.Status == Staging.States.Failed);
                    if (failed > 0) answer["failed"] = failed;
                    var unsaved = here.Count(i => i.SaveState == Staging.NotSaved);
                    if (unsaved > 0)
                        answer["not_saved"] = (unsaved == 1 ? "1 applied change is" : unsaved + " applied changes are") + " not saved in TIA Portal yet: lost if it closes without saving. Save there, or with tia_save_project when the user asks.";
                    if (gone.Length > 0) answer["waiting_again"] = gone.Trim();
                    if (!all1 && since == null && items.Count(i => i.Status == Staging.States.Applied || i.Status == Staging.States.Discarded) >= Staging.Few)
                        answer["older"] = "Of the finished changes only the last " + Staging.Few + " are listed: since='2026-12-28' lists those from that day on, all=true every one.";
                    // over the budget: finished changes go first, oldest first; the pending ones are what Claude needs (V20: 23 changes, 9 KB)
                    while (shown.Count > 1 && Mcp.McpServer.AnswerChars(new Dictionary<string, object>(answer) { ["changes"] = shown.Select(i => i.Describe()).ToList() }) > PlcOps.MaxListChars)
                    {
                        var drop = Math.Max(1, shown.Count / 10);                            // the list ends with the oldest finished ones
                        shown.RemoveRange(shown.Count - drop, drop);
                    }
                    answer["changes"] = shown.Select(i => i.Describe()).ToList();
                    if (shown.Count < items.Count)
                        answer["left_out"] = (items.Count - shown.Count) + " of " + items.Count + " changes are left out to keep the answer short (finished ones first, " +
                                             "the oldest first); since= with a later day lists fewer.";
                    return answer;
                },
            });
            all.Add(new Tool
            {
                Name = "tia_discard_pending_change",
                Title = "Discard a pending change",
                Description = "Throws away a waiting change, not one already applied. Use it when the user asks, or for your own proposal that a newer one replaces, and tell the user.",
                InputSchema = new Schema().Str("id", "Id from tia_pending_changes.", true).Build(),
                Handler = a =>
                {
                    var item = Staging.Find(a.Str("id", true));
                    Staging.Discard(item);
                    return new Dictionary<string, object> { ["discarded"] = true, ["pending_change"] = item.Describe() };
                },
            });
            all.Add(new Tool
            {
                Name = "tia_apply_pending_change",
                Title = "Apply a pending change",
                Description = "Applies a change that waits in review mode to TIA Portal (with the usual backups). ONLY when the user explicitly asks Claude to apply it; " +
                              "normally the user applies changes in the app after reviewing them.",
                Writes = true,
                InputSchema = new Schema().Str("id", "Id from tia_pending_changes.", true).Build(),
                Handler = a => Staging.Apply(s, Staging.Find(a.Str("id", true))),
            });
            // ------------------------------------------------------------ offline: an export folder, no TIA Portal (docs/OFFLINE-MODE.md)
            all.Add(new Tool
            {
                Name = "offline_open",
                Title = "Open an export folder (offline)",
                Description = "Opens a folder TIA Portal exported, so the offline_ tools can answer about that PLC program without TIA Portal; call it " +
                              "first (the tia_ tools when TIA Portal has the project open). A VCI export or SimaticML files (.xml, .scl, .liblink; one " +
                              "folder per PLC). Only read; read again when it changed. Answers its PLCs, language and unreadable files.",
                InputSchema = new Schema().Str("folder", "Of the export or one PLC in it.", true).Str("language", "Of comments.").Build(),
                Handler = a => Offline.OfflineExports.Open(a.Str("folder", true), a.Str("language")),
            });
            all.Add(new Tool
            {
                Name = "offline_list_blocks",
                Title = "List blocks of an export folder (offline)",
                Description = "What is in an opened export: its blocks, data types, tag tables and library links; use it to find a name for offline_read_networks. Per item folder, type, " +
                              "number, language, networks (GRAPH: steps; SCL: lines), an instance DB's block, and the file. Library links hold no code.",
                InputSchema = new Schema()
                    .Str("export", "When several.")
                    .Str("plc", "PLC folder, when several.")
                    .Str("folder", "Only this folder and below, e.g. 'Line A/Conveyors'.")
                    .Str("name_contains", null)
                    .Bool("include_types", "Data types too.", true)
                    .Bool("include_tag_tables", "Tag tables too.", true)
                    .Int("limit", null, 500)
                    .Build(),
                Handler = a => Offline.OfflineExports.ListBlocks(a.Str("export"), a.Str("plc"), a.Str("folder"), a.Str("name_contains"),
                    a.Bool("include_types", true), a.Bool("include_tag_tables", true), a.Int("limit")),
            });
            all.Add(new Tool
            {
                Name = "offline_read_networks",
                Title = "Read a block of an export folder (offline)",
                Description = "What one block, DB, data type or tag table of an opened export holds (where it is used: offline_find_references). A block: its interface and an overview of its networks, then with from/to the networks you need (SCL and STL: numbered lines, LAD and FBD: SimaticML). GRAPH: steps and transitions with their actions and tags. DBs and data types: members. Safety (F) blocks show their code.",
                InputSchema = new Schema()
                    .Str("name", null, true)
                    .Str("export", "Name or path.")
                    .Str("plc", "When several.")
                    .Int("from", "First network (SCL: line, DB: member, tag table: tag).")
                    .Int("to", "Last one (default: networks from, others the end).")
                    .Int("from_line", "In one long STL network (from): first line.")
                    .Bool("overview", "With from/to: the overview rows of those networks instead of their content.", false)
                    .Build(),
                Handler = a => Offline.OfflineExports.ReadNetworks(a.Str("export"), a.Str("plc"), a.Str("name", true), a.Int("from"), a.Int("to"), a.Bool("overview", false), a.Int("from_line")),
            });
            all.Add(new Tool
            {
                Name = "offline_find_references",
                Title = "Where is it used, in an export folder (offline)",
                Description = "Where one tag, DB member, block or address is used in an opened export, read or written; why an output is off: offline_check what='why_off'. " +
                              "Uses inside library blocks are not in an export. words=true finds a place by words. With other_plc or " +
                              "other_export: two lines side by side, per block the uses on both and on one side.",
                InputSchema = new Schema()
                    .Str("operand", "E.g. Conveyor_Run, \"Line_Data\".cycleCount, %Q10.0 or a block name; #Fault: only locals.", true)
                    .Str("export", "Name or path.")
                    .Str("plc", "Default: all.")
                    .Bool("contains", "Also operands that only contain the text.", true)
                    .Bool("words", "operand is words (door station 3) in names, titles, comments", false)
                    .Int("limit", null, 200)
                    .Str("other_plc", "Side by side: a second PLC (of other_export, if given).")
                    .Str("other_export", "Side by side: a second export.")
                    .Build(),
                Handler = a => a.Bool("words", false) ? Offline.OfflineExports.FindWords(a.Str("export"), a.Str("plc"), a.Str("operand", true), a.Int("limit"))
                    : string.IsNullOrWhiteSpace(a.Str("other_plc")) && string.IsNullOrWhiteSpace(a.Str("other_export"))
                    ? Offline.OfflineExports.FindReferences(a.Str("export"), a.Str("plc"), a.Str("operand", true), a.Bool("contains", true), a.Int("limit"))
                    : Offline.OfflineExports.FindReferencesOnTwo(a.Str("export"), a.Str("plc"), a.Str("other_export"), a.Str("other_plc"), a.Str("operand", true), a.Bool("contains", true), a.Int("limit")),
            });
            all.Add(new Tool
            {
                Name = "offline_check",
                Title = "Check a whole export (offline)",
                Description = "What in an opened export is worth a look, one kind per call (not a verdict); start with what='all'; for one " +
                              "operand use offline_find_references. 'written_twice': outputs, memory and data written in several places. 'never_used': what " +
                              "the program does not use. 'timers_and_limits': timer presets, GRAPH supervision times and compared constants per block; with " +
                              "other_plc or other_export two PLCs. 'graph': steps never reached or never left, transitions always true, false " +
                              "or empty. 'why_off' with operand=…: what writes an output and its conditions, 3 levels back (no live values), or what a " +
                              "GRAPH step waits for. 'call_tree': which OB calls which block, with instance DBs and cycles. 'safety': for review only: what " +
                              "the safety program calls, its ESTOP, ACK and muting boxes with their tags. 'interlocks': interlock, release or bypass inputs " +
                              "fixed to TRUE/FALSE or left open. 'odd_logic': timers with time 0, outputs never reset or never on, double assignments, " +
                              "overlapping limits. 'built_alike': where one of the copies differs.",
                InputSchema = new Schema()
                    .Str("what", null, true, "written_twice", "never_used", "timers_and_limits", "graph", "why_off", "call_tree", "safety", "interlocks", "odd_logic", "built_alike", "all")
                    .Str("export", "Name or path.")
                    .Str("plc", "When several.")
                    .Int("limit", "Most rows (default: 100; call_tree: 200).")
                    .Int("from", "call_tree: next page.")
                    .Str("operand", "why_off: the bit to trace: Conveyor_Run, %Q10.0, a block's own Counter#fault, a GRAPH step Sequence_A#S12.")
                    .Str("other_plc", "For timers_and_limits.")
                    .Str("other_export", null)
                    .Bool("include_values", "written_twice: also moves, arithmetic, variable indexes.", false)
                    .Str("format", "what='all' only; 'markdown': a table for a ticket.", false, "json", "markdown")
                    .Build(),
                Handler = a =>
                {
                    var paste = Offline.OfflineReport.Wanted(a.Str("format"));
                    if (paste && !string.Equals(a.Str("what", true).Trim(), "all", StringComparison.OrdinalIgnoreCase))
                        throw new UserError("format='markdown' is for what='all' only: call offline_check with what='all', or leave 'format' out.");
                    var answer = Offline.OfflineChecks.Check(a.Str("export"), a.Str("plc"), a.Str("what", true), a.Int("limit"), a.Bool("include_values", false), a.Str("other_export"), a.Str("other_plc"), a.Str("operand"), a.Int("from"));
                    return paste ? Offline.OfflineReport.OfCheck(answer, a.Str("export")) : answer;
                },
            });
            all.Add(new Tool
            {
                Name = "offline_instances",
                Title = "How are the instances of a block set (offline)",
                Description = "Which instance DB of one function block is set unlike the others, in an opened export; for whole blocks or two exports use offline_compare. Per instance DB the start values that differ from the most common value.",
                InputSchema = new Schema()
                    .Str("name", "The function block, e.g. Bypass_Ctrl.", true)
                    .Str("export", "Name or path.")
                    .Str("plc", "When several.")
                    .Int("limit", "Default 50.")
                    .Build(),
                Handler = a => Offline.OfflineCompare.Instances(a.Str("export"), a.Str("plc"), a.Str("name", true), a.Int("limit")),
            });
            all.Add(new Tool
            {
                Name = "offline_compare",
                Title = "Compare two exports (offline)",
                Description = "What changed between two exports (two versions of one PLC) or differs between two PLCs of one export (mirror lines), object " +
                              "by object; for one tag use offline_find_references with other_plc. Counts, and one line " +
                              "per changed object ('next': where to go on). For a table or ticket always call this with " +
                              "format='markdown', also after a compare; never write your own.",
                InputSchema = new Schema()
                    .Str("left", null)
                    .Str("right", "Leave out to compare two PLCs of the left one.")
                    .Str("left_plc", null)
                    .Str("right_plc", null)
                    .Str("name", "One object: list its differences.")
                    .Str("match", "'folder' (default): pair by folder and name; 'name': by name in any folder.", false, "folder", "name")
                    .Int("from", "First changed object.")
                    .Int("to", "Default: from + 199.")
                    .Bool("code_only", "SCL and STL: ignore comments and blank lines.", false)
                    .Bool("brief", "At most 30 lines, most important first.", false)
                    .Str("rename", "Mirror lines: 'L1_=L2_' (several with ';') reads that part of the left's names as the right's.")
                    .Str("format", "'markdown': a table for a ticket.", false, "json", "markdown")
                    .Build(),
                Handler = a =>
                {
                    var paste = Offline.OfflineReport.Wanted(a.Str("format"));
                    if (paste && (!string.IsNullOrWhiteSpace(a.Str("name")) || a.Int("from") > 1))
                        throw new UserError("format='markdown' is the table of the whole compare: leave 'name' and 'from' out, or leave 'format' out.");
                    var answer = Offline.OfflineCompare.Compare(a.Str("left"), a.Str("right"), a.Str("left_plc"), a.Str("right_plc"), a.Str("name"), a.Str("match"), a.Int("from"), a.Int("to"), a.Bool("code_only", false), brief: paste || a.Bool("brief", false), rename: a.Str("rename"));
                    return paste ? Offline.OfflineReport.OfCompare(answer, a.Str("left"), a.Str("right")) : answer;
                },
            });
            all.Add(new Tool
            {
                Name = "offline_sequence_table",
                Title = "A GRAPH sequence as a table (offline)",
                Description = "One GRAPH block of an export, or all of a folder, as a short table: what each step does, when it goes on; one step: offline_check. " +
                              "Long ones need 'file'.",
                WritesFiles = true,
                InputSchema = new Schema()
                    .Str("name", "Block or folder.", true)
                    .Bool("full", null, false)
                    .Str("file", "Full path, .html (drawn) or .csv.")
                    .Bool("overwrite", "Only if user agreed.", false)
                    .Str("export", null)
                    .Str("plc", null)
                    .Build(),
                Handler = a => Offline.OfflineExports.SequenceTable(a.Str("export"), a.Str("plc"), a.Str("name", true), a.Str("file"), a.Bool("overwrite", false), a.Bool("full", false)),
            });
            all.Add(new Tool
            {
                Name = "offline_file_export",
                Title = "File an export in the history",
                Description = "Keeps a checked copy of one PLC's export in a history folder, by PLC and date, and says what changed since the one before (then see offline_history). " +
                              "The export is only read. Only when the user asks, and into the folder they name.",
                WritesFiles = true,
                InputSchema = new Schema()
                    .Str("export", "Export name or path.", true)
                    .Str("history", "Full path.", true)
                    .Str("plc", "When several.")
                    .Str("as", "Another name for the PLC in the history.")
                    .Str("date", "Day of the export, if the files lost it: 2026-12-29.")
                    .Bool("complete", "The user says: what is not in it was deleted.", false)
                    .Build(),
                Handler = a => Offline.OfflineHistory.File(a.Str("export", true), a.Str("plc"), a.Str("history", true), a.Str("as"), a.Str("date"), a.Bool("complete", false)),
            });
            all.Add(new Tool
            {
                Name = "offline_history",
                Title = "Change history of a PLC (offline)",
                Description = "What changed in each export of a PLC, and since when a block is as it is, from the exports filed with offline_file_export.",
                InputSchema = new Schema()
                    .Str("history", null, true)
                    .Str("plc", "PLC, when several.")
                    .Str("export", "'latest' or a date: the ticket report against the one before.")
                    .Str("block", "When this object changed; '*': the last change of each.")
                    .Int("from", "First row (next page).")
                    .Build(),
                Handler = a => Offline.OfflineHistory.History(a.Str("history", true), a.Str("plc"), a.Str("export"), a.Str("block"), a.Int("from")),
            });
            // TIA Portal killed or crashed in the middle of any call: said as that, not as the dead object's error (V20, 2026-12-22)
            foreach (var tool in all.Where(t => t.Name.StartsWith("tia_", StringComparison.Ordinal)))
            {
                var run = tool.Handler;
                tool.Handler = a =>
                {
                    try
                    {
                        var answer = run(a);
                        if (answer is Dictionary<string, object> said && ChangeLog.ByOthers(s?.ProjectFile) is string changed) said["changed_meanwhile"] = changed;
                        return answer;
                    }                    catch (Exception e)
                    {
                        if (s?.LostDuring(e) is string lost) throw new UserError(lost + AfterLosing(tool)) { ProjectChecked = true };
                        // "No block named X" while another bridge replaces X
                        if (!tool.Writes && e is UserError u && ChangeLog.ByOthers(s?.ProjectFile) is string changed) throw new UserError(u.Message + " " + changed, u.Details) { ProjectChecked = u.ProjectChecked };
                        throw;
                    }
                };
            }
            HiddenWhenReadOnly = new HashSet<string>(all.Where(t => t.Writes || t.MarksProject).Select(t => t.Name));
            return readOnly ? all.Where(t => !HiddenWhenReadOnly.Contains(t.Name)).ToList() : all;
        }

        /// <summary>The tools read-only mode does not offer: a direct call to one is answered with why (V20, 2026-12-10: "Unknown tool").</summary>
        public static HashSet<string> HiddenWhenReadOnly { get; private set; } = new HashSet<string>();

        /// <summary>
        /// In a project without a PLC a listing tool answers that plainly, with the empty list, instead of an error (reviewer,
        /// 2026-12-14). Null when there is a PLC or one was named (a named PLC that is not there stays an error).
        /// </summary>
        static Dictionary<string, object> NoPlc(TiaSession s, ToolArgs a, string listName)
        {
            if (!string.IsNullOrWhiteSpace(a.Str("plc")) || s.HasPlc) return null;
            var answer = new Dictionary<string, object> { ["plc"] = null, ["count"] = 0 };
            if (listName != null) answer[listName] = new object[0];
            answer["note"] = s.NoPlcText() + " Nothing was changed. Add a PLC with tia_add_device, or open another project with tia_open_project.";
            return answer;
        }

        static List<Dictionary<string, object>> DescribePlcs(TiaSession s) =>
            s.Plcs.Select(p => new Dictionary<string, object>
            {
                ["name"] = p.Name,
                ["cpu"] = p.ItemName,
                ["device"] = p.DeviceName,
                ["type"] = Late.Str(p.DeviceItem, "TypeIdentifier"),
            }).ToList();

        static string OpennessRuntimeLabel(TiaSession s) => OpennessRuntime.Loaded?.Label;

        /// <summary>
        /// After an upgrade: where the upgraded project is, and that the original stays (reviewer, 2026-12-07). TIA Portal V21
        /// wrote it to a new folder "&lt;folder&gt;_V21" next to the original, kept an upgrade backup in "&lt;folder&gt;_V21.backup" and
        /// added only its conversion log to the original's Logs folder. Everything after the open (tia_status, pending changes,
        /// backups, the change log) goes by the opened project, so Claude must not go back to the old path.
        /// </summary>
        internal static void UpgradedTo(Dictionary<string, object> answer, string requested)
        {
            string from, to;
            try { from = Path.GetFullPath(requested); to = answer?["path"] is string p ? Path.GetFullPath(p) : null; }
            catch { return; }
            if (to == null || string.Equals(from, to, StringComparison.OrdinalIgnoreCase)) return;
            var folder = Path.GetDirectoryName(to);
            answer["upgraded_from"] = from;
            answer["note"] = "Upgraded: TIA Portal wrote the upgraded project to " + to + " and opened it there; use that path from now on. " +
                             "The original " + from + " stays as it was (the older TIA Portal version still opens it; TIA Portal only adds its " +
                             "conversion log to the original's Logs folder)" +
                             (Directory.Exists(folder + ".backup") ? ", and TIA Portal keeps an upgrade backup in " + folder + ".backup" : "") + ".";
        }
    }
}
