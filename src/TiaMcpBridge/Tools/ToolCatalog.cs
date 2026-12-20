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
            ? "READ-ONLY: this bridge offers only tools that read. It does not write, delete, save, apply pending changes or restore " +
              "backups, and review mode has no effect; the steps below that change the project do not apply. If the user wants a " +
              "change, tell them read-only is on (tia_status says why) and describe the change for them to make in TIA Portal.\n\n" + Instructions
            : Instructions;

        public const string Instructions =
@"This server controls Siemens TIA Portal (V17 and later) through the Openness API.

Typical workflow:
1. tia_status to see installed versions and the connection state.
2. tia_connect to attach to the TIA Portal the engineer has open (TIA Portal may show an Openness access prompt the user must accept the first time).
3. tia_open_project if no project is open yet, then tia_list_plcs.
4. tia_list_blocks / tia_read_block / tia_list_tags to understand the existing program BEFORE changing it.
5. tia_write_source to create or update SCL blocks, DBs and UDTs (use 'folder' to keep new blocks together). It compiles the written blocks and returns errors; fix them and call it again until there are no errors. Compile the whole PLC (tia_compile) at the end of bigger changes.
6. tia_save_project only when the user asks for it.

Rules:
- tia_write_source REPLACES existing blocks with the same name. Read a block first if you are modifying it, and keep everything you were not asked to change.
- Never rewrite an existing LAD/FBD/GRAPH/STL block (for example Main/OB1) as SCL. Put new logic in a NEW block and call it; tia_write_source refuses such replacements unless the user explicitly confirmed and you pass allow_language_change=true.
- Every replaced or deleted block is backed up automatically as XML. Tell the user the backup id when you replace something important. tia_list_backups / tia_restore_backup bring the original back, also after the project was saved.
- To copy a block use tia_copy_block (never export and re-import it through the chat).
- A new LAD/FBD block: tia_create_block (interface + empty network), then tia_add_call / tia_edit_networks. Never write a whole block's SimaticML by hand.
- To call an FB/FC from a LAD/FBD block use tia_add_call (the bridge builds the network and the instance DB); write SimaticML by hand only for other network changes.
- Big LAD/FBD/STL blocks (many networks): never rewrite or re-import the whole block for a change. Use tia_read_networks (overview, then only the networks you need) and tia_edit_networks with only the changed / new / deleted networks. Make big changes in several small steps.
- Prefer SCL for generated logic. Write TIA Portal SCL (FUNCTION_BLOCK ""Name"", VERSION, VAR_INPUT ..., BEGIN ... END_FUNCTION_BLOCK), use #name for local variables and ""Name"" for global ones.
- Use symbolic names; avoid absolute addresses except in tag tables.
- To open a project when no TIA Portal is running, call tia_open_project directly (not tia_connect mode='start' first): TIA Portal then starts with the project and shows its own log on for protected projects.
- Protected projects (user management): tia_open_project shows a 'Log on' window on the user's PC. Never ask for or accept passwords in the chat; tell the user to enter them in that window. Opening the project in TIA Portal and logging on there, then tia_connect, also works.
- Review mode (switched on by the user): write tools do not change TIA Portal; they answer ""staged"" and the change waits in the app for the user to review and apply. Then do not compile or read back those blocks until tia_pending_changes shows them applied; ask the user to apply them, and fix problems they report.
- Fail-safe (F) blocks, the blocks of the safety program and tags on fail-safe I/O are read only: every write tool refuses them. Changing them is for a person in TIA Portal.
- GRAPH blocks: tia_read_block lists their steps and transitions; the bridge does not change their steps, transitions or actions (that is done in TIA Portal's GRAPH editor).
- This bridge never downloads to a PLC. Testing on real hardware is the engineer's decision.";

        const string PlcArg = "PLC name (software name, CPU name or device name). Optional when the project has only one PLC.";

        const string ReadOnlyRefusal = "Nothing was changed: the bridge runs in read-only mode. ";

        public static List<Tool> Build(TiaSession s, bool readOnly)
        {
            var all = new List<Tool>
            {
                // ------------------------------------------------------------ connection
                new Tool
                {
                    Name = "tia_status",
                    Title = "TIA Portal status",
                    Description = "Shows installed TIA Portal Openness versions (V17+), which one the bridge uses, running TIA Portal instances, " +
                                  "the connection, the open project and common setup problems (e.g. missing 'Siemens TIA Openness' group membership). " +
                                  "A call that takes longer than about 40 s (opening a big project, starting TIA Portal, the first cross-reference search) continues in the background, " +
                                  "and other calls answer 'busy' until it ends: call tia_status with wait_seconds to wait for it and get its result.",
                    InputSchema = new Schema()
                        .Int("wait_seconds", "If an action is still running in the background, wait up to this many seconds (max 50) for it to finish.")
                        .Build(),
                    Handler = a => Diagnostics.Report(s),
                },
                new Tool
                {
                    Name = "tia_open_dashboard",
                    Title = "Open dashboard",
                    Description = "Opens the TIA MCP Bridge dashboard window on the user's PC: live list of the actions done in TIA Portal, block backups with restore, and the log. " +
                                  "Use it when the user asks to see what happened, or to manage backups themselves.",
                    InputSchema = new Schema().Build(),
                    Handler = a => Setup.SetupActions.OpenDashboard(),
                },
                new Tool
                {
                    Name = "tia_open_app",
                    Title = "Open TIA app",
                    Description = "Opens the TIA MCP Bridge app window on the user's PC: project tree, LAD/FBD diagrams and SCL source of blocks, tag tables and compile results. " +
                                  "Use it when the user wants to look at the project or a block themselves.",
                    InputSchema = new Schema().Build(),
                    Handler = a => Setup.SetupActions.OpenApp(),
                },
                new Tool
                {
                    Name = "tia_list_processes",
                    Title = "List running TIA Portal instances",
                    Description = "Lists running TIA Portal instances of the loaded version with their process id and open project.",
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
                    Description = "Attaches to a running TIA Portal (default) or starts a new instance. With one running instance no process_id is needed. " +
                                  "The first attach shows an Openness access prompt inside TIA Portal that the user must allow. " +
                                  "mode='start' launches TIA Portal as its own program (it keeps running if the bridge restarts) and attaches; with_ui=false starts a hidden instance inside the bridge instead, which closes with it. " +
                                  "If no TIA Portal is running, tia_open_project starts one with the project by itself.",
                    InputSchema = new Schema()
                        .Str("mode", "'attach' to a running TIA Portal or 'start' a new one.", false, "attach", "start")
                        .Int("process_id", "Process id from tia_list_processes (attach mode).")
                        .Bool("with_ui", "When starting: show the TIA Portal window.", true)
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
                    Description = "Releases the connection. A TIA Portal that the bridge started itself is closed; an attached one keeps running.",
                    InputSchema = new Schema().Build(),
                    Handler = a => { s.Disconnect(); return "Disconnected."; },
                },

                // ------------------------------------------------------------ projects
                new Tool
                {
                    Name = "tia_open_project",
                    Title = "Open project",
                    Description = "Opens a TIA Portal project file (.ap17, .ap18, .ap19, .ap20, .ap21, ...). Set upgrade=true to open a project from an older version (it is upgraded). " +
                                  "If no TIA Portal is running, it starts TIA Portal as its own program with the project (TIA Portal itself then asks for the log on of a protected project) and waits until it is loaded; " +
                                  "big projects take minutes: the call then continues in the background, check with tia_status wait_seconds=40. " +
                                  "Protected projects (user management): a 'Log on' window opens on the user's PC where they choose the user type and type user name and password. " +
                                  "NEVER ask the user for the password in the chat; it goes only from that window to TIA Portal. Tell the user to look for the Log on window. " +
                                  "user / user_type only pre-fill the window.",
                    InputSchema = new Schema()
                        .Str("path", "Full path of the project file, e.g. C:\\Projects\\Line1\\Line1.ap19", true)
                        .Bool("upgrade", "Upgrade a project created with an older TIA Portal version. TIA Portal writes the upgraded project to a new folder and opens it: the answer's path (and note) name it, upgraded_from the original, which stays as it was.", false)
                        .Str("user", "Protected projects: user name to pre-fill in the Log on window (optional, never a password).", false)
                        .Str("user_type", "Protected projects: 'local' (user of the project) or 'global' (UMC user). Default local.", false, "local", "global")
                        .Build(),
                    Handler = a =>
                    {
                        // an upgrade writes an upgraded copy (seen: a new <name>_V21 folder) that the old TIA Portal version cannot open
                        if (readOnly && a.Bool("upgrade", false))
                            throw new UserError(ReadOnlyRefusal + "upgrade=true writes an upgraded project to a new folder next to this one, and the older " +
                                                "TIA Portal version cannot open it. Upgrade a copy in TIA Portal, or ask the user to turn read-only mode off.");
                        var requested = a.Str("path", true);
                        var upgrade = a.Bool("upgrade", false);
                        var answer = s.DescribeProject(s.OpenProject(requested, upgrade, a.Str("user", false), a.Str("user_type", false)));
                        if (upgrade) UpgradedTo(answer, requested);
                        return answer;
                    },
                },
                new Tool
                {
                    Name = "tia_create_project",
                    Title = "Create project",
                    Description = "Creates a new, empty TIA Portal project in <directory>\\<name>. Use tia_add_device to add a PLC.",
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
                        s.CloseProject(a.BoolOrNull("save"));
                        return "Project closed.";
                    },
                },

                // ------------------------------------------------------------ hardware
                new Tool
                {
                    Name = "tia_list_plcs",
                    Title = "List PLCs",
                    Description = "Lists the PLCs (devices with PLC software) in the open project.",
                    InputSchema = new Schema().Build(),
                    Handler = a => s.Plcs.Count == 0 ? (object)new Dictionary<string, object> { ["count"] = 0, ["plcs"] = new object[0], ["note"] = s.NoPlcText() + " Add one with tia_add_device, or open another project with tia_open_project." } : DescribePlcs(s),
                },
                new Tool
                {
                    Name = "tia_add_device",
                    Title = "Add device",
                    Description = "Adds a device (e.g. a CPU) to the project by type identifier, e.g. 'OrderNumber:6ES7 516-3AN02-0AB0/V2.9' " +
                                  "or 'OrderNumber:6ES7 214-1AG40-0XB0/V4.6'. The firmware version must be one your TIA Portal supports.",
                    Writes = true,
                    InputSchema = new Schema()
                        .Str("type_identifier", "TIA type identifier, usually 'OrderNumber:<MLFB>/<firmware>'.", true)
                        .Str("name", "Name of the CPU / device item, e.g. PLC_1.", true)
                        .Str("device_name", "Name of the station (defaults to name).")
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

                // ------------------------------------------------------------ program
                new Tool
                {
                    Name = "tia_list_blocks",
                    Title = "List blocks",
                    Description = "Lists program blocks (OB, FB, FC, DB) and PLC data types (UDT) with folder, number and language, plus the folders that match the filters (empty ones too) with their block count; include_folders=false leaves them out for a quick lookup. A block that is not compiled has consistent=false; that is read for the first 100 items only (the answer says so when the list is longer). A folder that does not exist is an error.",
                    InputSchema = new Schema()
                        .Str("plc", PlcArg)
                        .Str("folder", "Only items in this folder (and below), e.g. 'Conveyors/Motors'.")
                        .Str("name_contains", "Only items whose name contains this text.")
                        .Bool("include_types", "Also list PLC data types.", true)
                        .Int("limit", "Maximum number of items (without it: up to 500, as many as keep the answer short).", 500)
                        .Bool("include_folders", "Also list the folders that match the filters (false keeps a quick lookup short).", true)
                        .Build(),
                    Handler = a => (object)NoPlc(s, a, "items") ?? PlcOps.ListBlocks(s.ResolvePlc(a.Str("plc")), a.Str("folder"), a.Str("name_contains"),
                        a.Bool("include_types", true), a.Int("limit"), a.Bool("include_folders", true)),
                },
                new Tool
                {
                    Name = "tia_read_block",
                    Title = "Read block",
                    Description = "Returns a block or PLC data type. SCL/STL blocks, DBs and UDTs come back as source text (the same format tia_write_source accepts), " +
                                  "DBs and SCL/STL FBs also with 'retain': the members that keep their value through a power cycle, as one list; " +
                                  "LAD/FBD/GRAPH blocks as Openness XML (retentive members there have Remanence=\"Retain\").",
                    InputSchema = new Schema()
                        .Str("name", "Block or PLC data type name.", true)
                        .Str("plc", PlcArg)
                        .Str("format", "'auto' (default), 'source' or 'xml'.", false, "auto", "source", "xml")
                        .Bool("whole", "STL blocks over " + PlcOps.MaxReadChars + " characters of source and LAD/FBD/GRAPH blocks over " + PlcOps.MaxReadXmlChars + " characters of XML come without their content and point to tia_read_networks (GRAPH: list their steps and transitions instead); true returns everything anyway.", false)
                        .Build(),
                    Handler = a => PlcOps.ReadBlock(s.ResolvePlc(a.Str("plc")), a.Str("name", true), a.Str("format"), a.Bool("whole", false)),
                },
                new Tool
                {
                    Name = "tia_write_source",
                    Title = "Write SCL / STL / DB / UDT source",
                    Description =
                        "Imports source text into the PLC and generates the blocks/types it declares (existing ones with the same name are REPLACED), " +
                        "then compiles the written blocks and returns the errors. One source may hold several units (TYPE, FUNCTION, FUNCTION_BLOCK, DATA_BLOCK, ORGANIZATION_BLOCK); " +
                        "declare dependencies first. " +
                        "Safeguard: it refuses to replace an existing block of another language (LAD/FBD/GRAPH/STL -> SCL), another type (FC vs FB), a know-how protected or a fail-safe (F) block, " +
                        "and a block number that is already taken, " +
                        "and changes nothing in that case. " +
                        "Members named like source keywords (name, title, version, author, family, type, time, timer, counter) must be written in quotes, " +
                        "as TIA Portal does: \"name\" : String;\n\nExample:\n" +
                        "FUNCTION_BLOCK \"Motor_Control\"\n{ S7_Optimized_Access := 'TRUE' }\nVERSION : 0.1\n   VAR_INPUT\n      Start : Bool;\n      Stop : Bool;\n   END_VAR\n" +
                        "   VAR_OUTPUT\n      Running : Bool;\n   END_VAR\nBEGIN\n   IF #Stop THEN\n      #Running := FALSE;\n   ELSIF #Start THEN\n      #Running := TRUE;\n   END_IF;\nEND_FUNCTION_BLOCK",
                    Writes = true,
                    Destructive = true,
                    InputSchema = new Schema()
                        .Str("source", "The complete source text.", true)
                        .Str("plc", PlcArg)
                        .Str("source_type", "File type TIA Portal parses it as: scl (default; may contain TYPE, DATA_BLOCK and code blocks), db, udt or awl (STL).", false, "scl", "db", "udt", "awl")
                        .Str("source_name", "Name of the external source in the project (default: generated).")
                        .Bool("keep_source", "Keep the external source file in the project after generating.", false)
                        .Bool("compile", "Compile the generated blocks afterwards and return errors (only these blocks; see compile_all).", true)
                        .Bool("compile_all", "Compile the whole PLC software instead of only the generated blocks (slower; also checks callers).", false)
                        .Str("folder", "Folder for the written blocks, e.g. 'Tests' (created first if missing). New blocks are generated into it (also ones with errors); a replaced block that is in another folder is moved there. " +
                             "TIA Portal can only move a block that compiles: a replaced block with errors stays where it is (move_warning) and is moved when it is written again without errors. " +
                             "Without 'folder' new blocks go into the root of Program blocks and replaced blocks stay where they are.")
                        .Int("number", "Block number for the one NEW block this source creates (default: TIA Portal picks the next free one).")
                        .Bool("allow_language_change", "Allow replacing an existing LAD/FBD/GRAPH/STL block with this source (its networks are lost). " +
                              "Only set this after the user explicitly confirmed it.", false)
                        .Bool("allow_without_backup", "Replace an existing block even when no backup of it can be made (nothing is replaced without one otherwise). ONLY after the user explicitly agreed to lose its current version for good.", false)
                        .Build(),
                    Handler = a => PlcOps.WriteSource(s, s.ResolvePlc(a.Str("plc")), a.Str("source", true), a.Str("source_name"),
                        a.Str("source_type"), a.Bool("keep_source", false), a.Bool("compile", true), a.Bool("allow_language_change", false), Staging.ReviewMode,
                        a.Str("folder"), a.Int("number"), a.Bool("compile_all", false), a.Bool("allow_without_backup", false)),
                },
                new Tool
                {
                    Name = "tia_compile",
                    Title = "Compile",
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
                    Description = "Deletes a block or PLC data type. A backup is taken first: an XML export, or, for a block TIA Portal cannot export (e.g. one that does not compile), " +
                                  "its SCL/DB/UDT/STL source. Nothing is deleted if no backup can be made, unless allow_without_backup=true. Only use this when the user explicitly asked for it. " +
                                  "Blocks that use it stop compiling until it is back: when unsure whether anything uses it, call tia_find_references first. " +
                                  "The answer (and in review mode the staged change) names the known uses, from the cross-reference index brought up to date first (only when it was built before).",
                    Writes = true,
                    Destructive = true,
                    InputSchema = new Schema()
                        .Str("name", "Block or PLC data type name.", true)
                        .Str("plc", PlcArg)
                        .Bool("allow_without_backup", "Delete even when no backup can be made (e.g. a broken LAD block). ONLY after the user explicitly agreed to lose it for good.", false)
                        .Build(),
                    Handler = a => PlcOps.DeleteBlock(s, s.ResolvePlc(a.Str("plc")), a.Str("name", true), Staging.ReviewMode, a.Bool("allow_without_backup", false)),
                },
                new Tool
                {
                    Name = "tia_list_backups",
                    Title = "List block backups",
                    Description = "Lists the automatic backups (XML, or the source of a block that did not compile) taken before blocks, data types or tag tables were replaced, deleted or restored (newest first), for the open project file and PLC (a copy of the project with the same name has its own). " +
                                  "Use the id with tia_restore_backup.",
                    InputSchema = new Schema()
                        .Str("plc", PlcArg)
                        .Str("block", "Only backups of this block.")
                        .Bool("all_projects", "List backups of every project and PLC.", false)
                        .Build(),
                    Handler = a => PlcOps.ListBackups(s, a.Bool("all_projects", false) || (string.IsNullOrWhiteSpace(a.Str("plc")) && s.Plcs.Count == 0) ? null : s.ResolvePlc(a.Str("plc")), a.Str("block"), a.Bool("all_projects", false)),
                },
                new Tool
                {
                    Name = "tia_restore_backup",
                    Title = "Restore block backup",
                    Description = "Restores a block, PLC data type or tag table from a backup (tia_list_backups) into its original folder, in its original language. " +
                                  "A backup saved as source (a block that did not compile) is written again like tia_write_source; if it still does not compile it lands in the root (folder_note) " +
                                  "and is moved back into its folder by the next tia_write_source that compiles. The current version is backed up first, so a restore can be undone. " +
                                  "The restored block is compiled (compile=false to skip) and restored_to says where it is.",
                    Writes = true,
                    Destructive = true,
                    InputSchema = new Schema()
                        .Str("id", "Backup id from tia_list_backups.", true)
                        .Str("plc", "PLC name. Default: the PLC the backup was taken in.")
                        .Bool("allow_other_project", "Allow restoring a backup taken in another project (also another copy of this one: the same name in another file) or another PLC. ONLY when the user explicitly asked to bring that backup into this project or PLC.", false)
                        .Bool("compile", "Compile the restored block and return the result.", true)
                        .Bool("allow_without_backup", "Replace an existing block even when no backup of it can be made (nothing is replaced without one otherwise). ONLY after the user explicitly agreed to lose its current version for good.", false)
                        .Build(),
                    Handler = a => PlcOps.RestoreBackup(s, PlcOps.BackupPlc(s, a.Str("id", true), a.Str("plc")), a.Str("id", true), a.Bool("allow_other_project", false), Staging.ReviewMode, a.Bool("compile", true), a.Bool("allow_without_backup", false)),
                },

                new Tool
                {
                    Name = "tia_find_references",
                    Title = "Cross-references",
                    Description = "Where is an operand used? Lists every use of a tag, DB member, local (#x) or address (%I0.0, also I 0.0 / E 0.0) in the OBs, FBs and FCs " +
                                  "(LAD, FBD, SCL, STL and GRAPH: step actions, transitions, interlocks, supervisions), " +
                                  "with block, network (or SCL line), access (R read, W written, RW, Call) and instruction (Contact, Coil, TON.PT, MOVE.OUT1, block parameter). " +
                                  "A DB name also finds all its members. A PLC data type or FB name also finds its declarations: members and multi-instances in " +
                                  "interfaces, DBs and data types, instance DBs and DBs derived from a type, tags of that type (access Declaration, Multiinstance, InstanceDB). " +
                                  "The first search reads every block, DB, data type and tag table (can take a minute or two on big projects); later searches only re-read changed ones.",
                    InputSchema = new Schema()
                        .Str("operand", "What to look for, e.g. DI_Start, \"Motor_DB\".Speed, #Fault or %Q4.0. Quotes and # are optional; with # only locals match.", true)
                        .Str("plc", "Only this PLC (default: all PLCs).")
                        .Bool("contains", "Also match operands that merely contain the text.", true)
                        .Int("limit", "Maximum number of usages returned (without it: up to 200, as many as keep the answer short).", 200)
                        .Build(),
                    Handler = a => (object)NoPlc(s, a, "usages") ?? XrefIndex.Find(s, a.Str("plc"), a.Str("operand", true), a.Bool("contains", true), a.Int("limit")),
                },

                // ------------------------------------------------------------ tags
                new Tool
                {
                    Name = "tia_list_tags",
                    Title = "List PLC tags",
                    Description = "Lists PLC tag tables and their tags (name, data type, address, comment). Tags on the addresses of fail-safe I/O are marked safety_io. " +
                                  "With many tags (over " + PlcOps.MaxListedTags + ") and no 'table', only the tables and their tag counts are listed; ask for one table's tags with 'table'.",
                    InputSchema = new Schema()
                        .Str("plc", PlcArg)
                        .Str("table", "Only this tag table.")
                        .Bool("include_tags", "Include the tags (false = table names and counts only).", true)
                        .Bool("whole", "Return every tag even when that makes a very long answer.", false)
                        .Build(),
                    Handler = a => (object)NoPlc(s, a, "tables") ?? PlcOps.ListTags(s.ResolvePlc(a.Str("plc")), a.Str("table"), a.Bool("include_tags", true), s, a.Bool("whole", false)),
                },
                new Tool
                {
                    Name = "tia_write_tags",
                    Title = "Create / update PLC tags",
                    Description = "Creates PLC tags or updates existing ones (matched by name) in a tag table. The table is created if it does not exist; " +
                                  "without 'table' the default tag table is used. Tags whose address does not fit the data type (Int at %M1.3, Bool without address, String/DTL as a tag: declare those in a DB) or whose name is used in another table, and tags on fail-safe I/O addresses, are refused, and then nothing is written. " +
                                  "Before an existing tag changes, the table is backed up (the answer names the backup; tia_restore_backup brings the table back).",
                    Writes = true,
                    InputSchema = new Schema()
                        .Add("tags", new System.Text.Json.Nodes.JsonObject
                        {
                            ["type"] = "array",
                            ["description"] = "Tags to create or update.",
                            ["items"] = new System.Text.Json.Nodes.JsonObject
                            {
                                ["type"] = "object",
                                ["properties"] = new System.Text.Json.Nodes.JsonObject
                                {
                                    ["name"] = new System.Text.Json.Nodes.JsonObject { ["type"] = "string" },
                                    ["data_type"] = new System.Text.Json.Nodes.JsonObject { ["type"] = "string", ["description"] = "e.g. Bool, Int, Real, Word" },
                                    ["address"] = new System.Text.Json.Nodes.JsonObject { ["type"] = "string", ["description"] = "e.g. %I0.0, %Q4.1, %MW10, %IW64" },
                                    ["comment"] = new System.Text.Json.Nodes.JsonObject { ["type"] = "string" },
                                },
                                ["required"] = new System.Text.Json.Nodes.JsonArray("name"),
                            },
                        }, true)
                        .Str("plc", PlcArg)
                        .Str("table", "Tag table name.")
                        .Build(),
                    Handler = a => PlcOps.WriteTags(s, s.ResolvePlc(a.Str("plc")), a.Str("table"), a.Array("tags", true), Staging.ReviewMode),
                },

                // ------------------------------------------------------------ XML
                new Tool
                {
                    Name = "tia_export_xml",
                    Title = "Export XML",
                    Description = "Exports a block, PLC data type or tag table as Openness XML (SimaticML). Like tia_read_block, a big block comes without its content and says what to use instead " +
                                  "(tia_read_networks, tia_read_block for source, tia_list_tags); whole=true returns it anyway.",
                    InputSchema = new Schema()
                        .Str("name", "Name of the block, type or tag table.", true)
                        .Str("kind", "'block' (also for types) or 'tagtable'.", false, "block", "tagtable")
                        .Str("plc", PlcArg)
                        .Bool("with_defaults", "Include default values (larger output).", false)
                        .Bool("whole", "Return the XML even when it is over " + PlcOps.MaxReadXmlChars + " characters.", false)
                        .Build(),
                    Handler = a => PlcOps.ExportXmlByName(s.ResolvePlc(a.Str("plc")), a.Str("kind") ?? "block", a.Str("name", true), a.Bool("with_defaults", false), a.Bool("whole", false)),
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
                        .Str("xml", "The SimaticML document.", true)
                        .Str("kind", "What the XML contains.", true, "block", "type", "tagtable")
                        .Str("folder", "Target folder, e.g. 'Conveyors/Motors' (created if missing).")
                        .Str("plc", PlcArg)
                        .Bool("allow_without_backup", "Replace an existing block even when no backup of it can be made (nothing is replaced without one otherwise). ONLY after the user explicitly agreed to lose its current version for good.", false)
                        .Build(),
                    Handler = a => PlcOps.ImportXml(s, s.ResolvePlc(a.Str("plc")), a.Str("kind", true), a.Str("xml", true), a.Str("folder"), review: Staging.ReviewMode, allowWithoutBackup: a.Bool("allow_without_backup", false)),
                },
            };

            all.Add(new Tool
            {
                Name = "tia_delete_tag_table",
                Title = "Delete a tag table",
                Description = "Deletes a PLC tag table with all its tags (not the default tag table). It is backed up as XML first and can be restored with tia_restore_backup. " +
                              "In review mode the delete waits for the user. " +
                              "Blocks that use its tags stop compiling until it is back: when unsure whether anything uses them, call tia_find_references first. " +
                              "The answer (and in review mode the staged change) names the known uses, from the cross-reference index brought up to date first (only when it was built before).",
                Writes = true,
                InputSchema = new Schema().Str("table", "Name of the tag table.", true).Str("plc", PlcArg).Build(),
                Handler = a => PlcOps.DeleteTagTable(s, s.ResolvePlc(a.Str("plc")), a.Str("table", true), Staging.ReviewMode),
            });
            all.Add(new Tool
            {
                Name = "tia_delete_folder",
                Title = "Delete an empty folder",
                Description = "Deletes an EMPTY folder of program blocks (e.g. a test folder after its blocks were deleted with tia_delete_block). " +
                              "A folder that still contains blocks or subfolders is refused with the list of what is in it. In review mode the delete waits for the user.",
                Writes = true,
                InputSchema = new Schema().Str("folder", "Folder path, e.g. 'Tests' or 'Machine/Tests'.", true).Str("plc", PlcArg).Build(),
                Handler = a => PlcOps.DeleteFolder(s, s.ResolvePlc(a.Str("plc")), a.Str("folder", true), Staging.ReviewMode),
            });
            all.Add(new Tool
            {
                Name = "tia_copy_block",
                Title = "Copy a block",
                Description = "Copies a block or PLC data type inside TIA Portal under a new name: the bridge exports it, sets the new name (and number) and imports it, " +
                              "so nothing has to go through the chat, however big the block is. Without 'number' a free one from 9000 up is used; without 'folder' the copy goes " +
                              "into the original's folder. In review mode the copy waits for the user. The copy is not called anywhere and still uses the original's tags and instance DBs.",
                Writes = true,
                InputSchema = new Schema()
                    .Str("source", "Name of the block / data type to copy.", true)
                    .Str("new_name", "Name of the copy.", true)
                    .Int("number", "Block number of the copy (default: a free one from 9000).")
                    .Str("folder", "Folder for the copy, e.g. 'Tests' or 'Machine/Tests' (default: the original's folder; created if missing).")
                    .Str("plc", PlcArg)
                    .Build(),
                Handler = a => PlcOps.CopyBlock(s, s.ResolvePlc(a.Str("plc")), a.Str("source", true), a.Str("new_name", true), a.Int("number"), a.Str("folder"), Staging.ReviewMode),
            });
            all.Add(new Tool
            {
                Name = "tia_read_networks",
                Title = "Read networks of a block",
                Description = "For big LAD/FBD/STL blocks (many networks). Without from/to: an overview of the networks (number, title, language, called blocks, operands; at most " + NetworkEdit.MaxOverviewRows + " rows, overview=true with from/to for the rest) to find the right ones. " +
                              "With from/to: those networks (at most " + NetworkEdit.MaxNetworksPerRead + ") as SimaticML compile units, ready to change and send to tia_edit_networks. " +
                              "Use this instead of reading or rewriting the whole block.",
                InputSchema = new Schema()
                    .Str("name", "Block name.", true)
                    .Str("plc", PlcArg)
                    .Int("from", "First network to read (1 = first).")
                    .Int("to", "Last network to read (default: from).")
                    .Bool("overview", "With from/to: the overview rows of those networks instead of their SimaticML (for blocks with more than " + NetworkEdit.MaxOverviewRows + " networks).", false)
                    .Build(),
                Handler = a => NetworkEdit.Read(s.ResolvePlc(a.Str("plc")), a.Str("name", true), a.Int("from"), a.Int("to"), a.Bool("overview", false), s),
            });
            all.Add(new Tool
            {
                Name = "tia_edit_networks",
                Title = "Change networks of a block",
                Description = "Changes single networks of a LAD/FBD/STL block without rewriting it: replace, insert (before/after) or delete networks by number. " +
                              "Network numbers always refer to the block BEFORE this call; several edits can go into one call. For replace/insert send one " +
                              "<SW.Blocks.CompileUnit> element per network (from tia_read_networks, changed). The bridge merges them, renumbers the IDs and imports " +
                              "the block (backup first; in review mode it waits for the user). Afterwards compile the block.",
                Writes = true,
                InputSchema = new Schema()
                    .Str("name", "Block name.", true)
                    .Str("plc", PlcArg)
                    .Add("edits", new System.Text.Json.Nodes.JsonObject
                    {
                        ["type"] = "array",
                        ["description"] = "The changes, e.g. [{\"action\":\"replace\",\"network\":12,\"xml\":\"<SW.Blocks.CompileUnit ...>\"}, {\"action\":\"delete\",\"network\":20}].",
                        ["items"] = new System.Text.Json.Nodes.JsonObject
                        {
                            ["type"] = "object",
                            ["properties"] = new System.Text.Json.Nodes.JsonObject
                            {
                                ["action"] = new System.Text.Json.Nodes.JsonObject { ["type"] = "string", ["enum"] = new System.Text.Json.Nodes.JsonArray("replace", "insert_after", "insert_before", "delete") },
                                ["network"] = new System.Text.Json.Nodes.JsonObject { ["type"] = "integer", ["description"] = "Network number in the block before the edits; insert_after 0 = at the start." },
                                ["xml"] = new System.Text.Json.Nodes.JsonObject { ["type"] = "string", ["description"] = "One <SW.Blocks.CompileUnit> element (not for delete)." },
                            },
                            ["required"] = new System.Text.Json.Nodes.JsonArray("action", "network"),
                        },
                    }, true)
                    .Build(),
                Handler = a => NetworkEdit.EditNetworks(s, s.ResolvePlc(a.Str("plc")), a.Str("name", true), a.Array("edits", true), Staging.ReviewMode),
            });
            all.Add(new Tool
            {
                Name = "tia_create_block",
                Title = "Create a LAD/FBD block",
                Description = "Creates a new, empty LAD or FBD block (FC or FB) with its interface and one empty network, in the format this TIA Portal version " +
                              "needs (no SimaticML by hand). Then add the logic with tia_add_call (its first call fills the empty network) or tia_edit_networks. " +
                              "Interface entries are strings like \"Start : Bool // start request\" or \"Speed : Int := 100\" (UDTs and FBs in quotes: \"\\\"UDT_Motor\\\"\"). " +
                              "For SCL blocks, DBs and UDTs use tia_write_source. In review mode the block waits for the user.",
                Writes = true,
                InputSchema = new Schema()
                    .Str("name", "Name of the new block.", true)
                    .Str("type", "FC or FB.", false, "FC", "FB")
                    .Str("language", "LAD or FBD.", false, "LAD", "FBD")
                    .Add("interface", new System.Text.Json.Nodes.JsonObject
                    {
                        ["type"] = "object",
                        ["description"] = "Sections: input, output, in_out, static (FB only), temp, constant. Each a list of \"Name : Type := start // comment\" " +
                                          "or {\"name\", \"type\", \"start_value\", \"comment\", \"retain\"}. E.g. {\"input\": [\"Enable : Bool\"], \"output\": [\"Done : Bool\"]}. " +
                                          "Start values only in an FB's input, output, in_out and static, and in constants (not in an FC's parameters or in temp). " +
                                          "retain (true) only in an FB's input, output, in_out and static.",
                    }, false)
                    .Str("return_type", "FC only: data type of the return value (default Void).")
                    .Int("number", "Block number (default: the lowest free one).")
                    .Str("folder", "Folder for the block, e.g. 'ZZ_Claude_Test' (created if missing).")
                    .Str("title", "Block title.")
                    .Str("comment", "Block comment.")
                    .Str("plc", PlcArg)
                    .Build(),
                Handler = a => NewBlock.Create(s, s.ResolvePlc(a.Str("plc")), a.Str("name", true), a.Str("type"), a.Str("language"), a.Object("interface"),
                    a.Str("return_type"), a.Int("number"), a.Str("folder"), a.Str("title"), a.Str("comment"), Staging.ReviewMode),
            });
            all.Add(new Tool
            {
                Name = "tia_add_call",
                Title = "Add a call network",
                Description = "Adds ONE new LAD/FBD network to a block that calls an FB or FC. The bridge builds the network from the called block's interface " +
                              "(no SimaticML needed) and inserts it like tia_edit_networks (backup first; in review mode it waits for the user). " +
                              "Assign operands as in TIA Portal: \"Tag\", \"DB\".member, #local, \"DB\".values[3], #list[#i], TRUE, 10, T#5s. An FC needs all its inputs and in/outs assigned; other parameters left out stay open. " +
                              "For an FB a single-instance DB is used ('instance', default <FB>_DB) and created when missing; or multi_instance=true with the name of a static " +
                              "variable of the calling FB (declared by the call when missing). Works with an FB that is still a pending change. The network goes at the end unless after_network is given. Compile afterwards.",
                Writes = true,
                InputSchema = new Schema()
                    .Str("block", "The LAD/FBD block that gets the new network, e.g. 'Main' or 'Conveyor_Call'.", true)
                    .Str("call", "The FB or FC to call.", true)
                    .Add("parameters", new System.Text.Json.Nodes.JsonObject
                    {
                        ["type"] = "object",
                        ["description"] = "Operand per parameter, e.g. {\"Running\": \"\\\"Motor_DB\\\".busy\", \"Hours\": \"#hours\"}.",
                        ["additionalProperties"] = new System.Text.Json.Nodes.JsonObject { ["type"] = "string" },
                    }, false)
                    .Str("instance", "FB only: instance DB name (default <FB>_DB), or with multi_instance the static variable's name.")
                    .Bool("multi_instance", "FB only: call as a multi-instance (a static variable of the calling FB) instead of an instance DB.", false)
                    .Str("instance_folder", "Folder for a new instance DB (default: the FB's folder).")
                    .Int("after_network", "Insert after this network (0 = at the start). Default: at the end.")
                    .Str("title", "Network title (default: 'Call <block>').")
                    .Str("comment", "Network comment.")
                    .Str("plc", PlcArg)
                    .Build(),
                Handler = a => CallNetwork.AddCall(s, s.ResolvePlc(a.Str("plc")), a.Str("block", true), a.Str("call", true), a.Str("instance"), a.Bool("multi_instance", false),
                    a.Object("parameters"), a.Int("after_network"), a.Str("title"), a.Str("comment"), a.Str("instance_folder"), Staging.ReviewMode),
            });
            all.Add(new Tool
            {
                Name = "tia_pending_changes",
                Title = "Pending changes (review mode)",
                Description = "Review mode: changes Claude made are not applied to TIA Portal directly but wait in the TIA MCP Bridge app, where the user " +
                              "compares and applies them. Lists them with their status (pending, applied, failed with the error, discarded) and whether review mode is on.",
                InputSchema = new Schema().Bool("all", "Also older changes (default: the pending ones and those applied, failed or discarded in the last day).", false).Build(),
                Handler = a =>
                {
                    var project = s.IsConnected ? Backups.ProjectName(s) : null;
                    var projectPath = s.IsConnected ? TiaSession.ProjectPath(s.CurrentProjectOrNull()) : null;
                    var items = Staging.List(project, projectPath: projectPath).Where(i => a.Bool("all", false) || i.Status == Staging.States.Pending ||
                                                                 (i.Done.HasValue && i.Done.Value > DateTime.Now.AddDays(-1))).ToList();
                    var shown = items.ToList();
                    var answer = new Dictionary<string, object>
                    {
                        ["review_mode"] = Staging.ReviewMode,
                        ["pending"] = items.Count(i => i.Status == Staging.States.Pending),
                    };
                    // over the budget: finished changes go first, oldest first; the pending ones are what Claude needs (V20: 23 changes, 9 KB)
                    while (shown.Count > 1 && Mcp.McpServer.AnswerChars(new Dictionary<string, object>(answer) { ["changes"] = shown.Select(i => i.Describe()).ToList() }) > PlcOps.MaxListChars)
                    {
                        var drop = shown.Where(i => i.Status != Staging.States.Pending).Take(Math.Max(1, shown.Count / 10)).ToList();
                        if (drop.Count == 0) drop = shown.Skip(shown.Count - Math.Max(1, shown.Count / 10)).ToList();
                        foreach (var d in drop) shown.Remove(d);
                    }
                    answer["changes"] = shown.Select(i => i.Describe()).ToList();
                    if (shown.Count < items.Count)
                        answer["left_out"] = (items.Count - shown.Count) + " of " + items.Count + " changes are left out to keep the answer short (finished ones first, " +
                                             "the oldest first); the app's Pending changes list shows all of them.";
                    return answer;
                },
            });
            all.Add(new Tool
            {
                Name = "tia_discard_pending_change",
                Title = "Discard a pending change",
                Description = "Throws away a change that waits in review mode (TIA Portal stays as it is). Use it when the user asks, or for your own proposal " +
                              "that a newer one replaces, and tell the user. A change that was already applied cannot be discarded.",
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
                Description = "Opens a folder TIA Portal exported, so the offline_ tools can answer about that PLC program without TIA Portal; " +
                              "call it first, and again after a new export (use the tia_ tools instead when TIA Portal has the project open). " +
                              "The folder is a VCI export for source control (SimaticML .xml, .scl and .liblink files, " +
                              "a folder per PLC with 'Program blocks', 'PLC data types', 'PLC tags') WITHOUT TIA Portal: no TIA Portal, project or " +
                              "connection is needed, and nothing is written into the folder or imported anywhere. Answers the PLCs in it, the " +
                              "export's language and TIA Portal version, counts per kind, and the files it could not read (the rest still works). " +
                              "Call it again to read the folder anew after a new export. Then offline_list_blocks.",
                InputSchema = new Schema().Str("folder", "The export folder (the one holding the PLC folders and '.vci'), or one PLC's folder in it.", true).Build(),
                Handler = a => Offline.OfflineExports.Open(a.Str("folder", true)),
            });
            all.Add(new Tool
            {
                Name = "offline_list_blocks",
                Title = "List blocks of an export folder (offline)",
                Description = "What is in an opened export: its blocks, data types, tag tables and library links; use it to find a name for " +
                              "offline_read_networks. Lists the blocks (OB, FB, FC, DB), PLC data types, tag tables and library links (.liblink) " +
                              "with folder, type, number, language, networks (GRAPH: steps and transitions; SCL: lines), the " +
                              "instance DB's block, and the file. Library links hold no code: only their callers and instance DBs can be read. " +
                              "Needs no TIA Portal.",
                InputSchema = new Schema()
                    .Str("export", "The export folder's name or path; optional when only one is open.")
                    .Str("plc", "PLC folder name; optional when the export holds one PLC.")
                    .Str("folder", "Only items in this folder (and below), e.g. 'Line A/Conveyors'.")
                    .Str("name_contains", "Only items whose name contains this text.")
                    .Bool("include_types", "Also list PLC data types (and library types).", true)
                    .Bool("include_tag_tables", "Also list tag tables.", true)
                    .Int("limit", "Maximum number of items (without it: up to 500, as many as keep the answer short).", 500)
                    .Build(),
                Handler = a => Offline.OfflineExports.ListBlocks(a.Str("export"), a.Str("plc"), a.Str("folder"), a.Str("name_contains"),
                    a.Bool("include_types", true), a.Bool("include_tag_tables", true), a.Int("limit")),
            });
            all.Add(new Tool
            {
                Name = "offline_read_networks",
                Title = "Read a block of an export folder (offline)",
                Description = "What one block, DB, data type or tag table of an opened export holds (code, members, tags); to find where a " +
                              "tag is used, use offline_find_references instead. Reads it as tia_read_networks does in TIA Portal: a block's " +
                              "interface and an overview of its networks (calls and operands each uses), then with from/to the " +
                              "networks you need (SCL and STL: numbered code lines, LAD and FBD: SimaticML); GRAPH: its steps and transitions with their actions and the tags each condition uses (as " +
                              "tia_read_block lists them); SCL files: numbered lines; DBs and data types: their members; tag tables: their tags; " +
                              "library links: what can be known without the library. Safety (F) blocks show their code; signatures and F-parameters " +
                              "are not in an export. Needs no TIA Portal; read only.",
                InputSchema = new Schema()
                    .Str("name", "Block, data type, tag table or library link name.", true)
                    .Str("export", "The export folder's name or path; optional when only one is open.")
                    .Str("plc", "PLC folder name; optional when the export holds one PLC.")
                    .Int("from", "First network (SCL: line, tag table: tag) to read (1 = first).")
                    .Int("to", "Last one to read (networks: default from; lines and tags: default the last).")
                    .Bool("overview", "With from/to: the overview rows of those networks instead of their content.", false)
                    .Build(),
                Handler = a => Offline.OfflineExports.ReadNetworks(a.Str("export"), a.Str("plc"), a.Str("name", true), a.Int("from"), a.Int("to"), a.Bool("overview", false)),
            });
            all.Add(new Tool
            {
                Name = "offline_find_references",
                Title = "Where is it used, in an export folder (offline)",
                Description = "Where one tag, DB member, block or address is used in an opened export, read or written; for why an output is " +
                              "off use offline_check what='why_off', for whole blocks of two PLCs offline_compare. Answered as tia_find_references does (every use " +
                              "of a tag, DB member, local, address, block or data type in the OBs, FBs and FCs, per block with the network, SCL line or " +
                              "GRAPH step/transition, read or written, and the instruction; declarations and instance DBs naming a block or data type; " +
                              "when the list is cut, the count by block). Library blocks are found through their callers and instance DBs; uses inside " +
                              "them are not in the export. With other_plc or other_export: one operand on two lines side by side, per block the uses on both and each use only one side has (a missing interlock stands out). The first search of a PLC reads all its files. Needs no TIA Portal; read only.",
                InputSchema = new Schema()
                    .Str("operand", "What to look for, e.g. Conveyor_Run, \"Line_Data\".cycleCount, #Fault, %Q10.0 or a block name. Quotes and # are optional; with # only locals match.", true)
                    .Str("export", "The export folder's name or path; optional when only one is open.")
                    .Str("plc", "Only this PLC folder (default: all PLCs of the export).")
                    .Bool("contains", "Also match operands that merely contain the text.", true)
                    .Int("limit", "Maximum number of usages returned (without it: up to 200, as many as keep the answer short).", 200)
                    .Str("other_plc", "Two lines side by side: a second PLC of this export (or of other_export).")
                    .Str("other_export", "Two lines side by side: a second export folder (name or path; opened if needed).")
                    .Build(),
                Handler = a => string.IsNullOrWhiteSpace(a.Str("other_plc")) && string.IsNullOrWhiteSpace(a.Str("other_export"))
                    ? Offline.OfflineExports.FindReferences(a.Str("export"), a.Str("plc"), a.Str("operand", true), a.Bool("contains", true), a.Int("limit"))
                    : Offline.OfflineExports.FindReferencesOnTwo(a.Str("export"), a.Str("plc"), a.Str("other_export"), a.Str("other_plc"), a.Str("operand", true), a.Bool("contains", true), a.Int("limit")),
            });
            all.Add(new Tool
            {
                Name = "offline_check",
                Title = "Check a whole export (offline)",
                Description = "What in a whole opened export is worth a look, one kind of check per call (a list to check, not a verdict); " +
                              "start with what='all', then one kind for its full list; for one operand use offline_find_references. " +
                              "what='all': written twice, GRAPH, never used, timers and limits in one short answer, most important first. " +
                              "what='written_twice': outputs, memory and data written in more than one place, with the places (set/reset pairs, " +
                              "IF/ELSE in one SCL block, one GRAPH block, locals, a clear before collecting, an OR into itself and area fills left out; " +
                              "word moves counted, include_values=true lists them). " +
                              "what='never_used': tags, blocks (OBs apart), DBs and data types the program does not use, counted. " +
                              "what='timers_and_limits': timer presets, GRAPH supervision times and compared constants per block; with other_plc " +
                              "or other_export a second PLC side by side, differences first. " +
                              "what='graph': steps no transition leads to or with no way out, transitions always true, false or empty. " +
                              "what='why_off' with operand=…: what writes an output and its conditions in words, 3 levels back (no live values). " +
                              "what='call_tree': which OB calls which block, with instance DBs, cycles, blocks called from several OBs; paged with from. " +
                              "what='safety': the safety program for review only: what it calls, its ESTOP, ACK and muting boxes and their tags, " +
                              "where acknowledgement comes from. " +
                              "The export holds the PLC program only: no HMI, hardware or online values. " +
                              "Needs no TIA Portal; read only.",
                InputSchema = new Schema()
                    .Str("what", "'written_twice', 'never_used', 'timers_and_limits', 'graph', 'why_off', 'call_tree', 'safety' or 'all'.", true, "written_twice", "never_used", "timers_and_limits", "graph", "why_off", "call_tree", "safety", "all")
                    .Str("export", "The export folder's name or path; optional when only one is open.")
                    .Str("plc", "The PLC folder (needed when the export holds several PLCs).")
                    .Int("limit", "Maximum number of rows (default: 100; call_tree: 200 lines).")
                    .Int("from", "call_tree: the first line to show, for the next page.")
                    .Str("operand", "why_off: the output or memory bit to trace, e.g. Conveyor_Run or %Q10.0.")
                    .Str("other_plc", "timers_and_limits: a second PLC of the export (or of other_export) to show side by side.")
                    .Str("other_export", "timers_and_limits: a second export folder (name or path) to show side by side.")
                    .Bool("include_values", "written_twice: also list words written only by moves and arithmetic (MOVE, T, ADD …, GRAPH :=) and elements written through a variable index, often on purpose.", false)
                    .Str("format", "what='all' only: 'markdown' gives a short table to paste into a ticket or an email.", false, "json", "markdown")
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
                Description = "Which instance DB of one function block is set unlike the others, in an opened export; for whole blocks or " +
                              "two exports use offline_compare. Every instance DB of the block (also a library block), and per DB the start values " +
                              "that differ from the most common value of that member, so an odd one out stands out (fewest differences first). " +
                              "A member without a start value of its own counts as the block's default. Needs no TIA Portal; read only.",
                InputSchema = new Schema()
                    .Str("name", "The function block, e.g. Bypass_Ctrl.", true)
                    .Str("export", "The export folder's name or path; optional when only one is open.")
                    .Str("plc", "The PLC folder (needed when the export holds several PLCs).")
                    .Int("limit", "Maximum number of instance DBs that differ to list (default: 50).")
                    .Build(),
                Handler = a => Offline.OfflineCompare.Instances(a.Str("export"), a.Str("plc"), a.Str("name", true), a.Int("limit")),
            });
            all.Add(new Tool
            {
                Name = "offline_compare",
                Title = "Compare two exports (offline)",
                Description = "What changed between two exports (two versions of one PLC) or differs between two PLCs of one export (mirror " +
                              "lines), object by object; for one tag on both use offline_find_references with other_plc, for presets and limits " +
                              "offline_check what='timers_and_limits' with other_plc. Without TIA Portal: how many are the same, changed, differ only in comments or titles (a translation is not " +
                              "a code change), or are only on one side, with a one-line summary per changed object. Objects are paired by folder and " +
                              "name (match='name': by name only). Library links compare by their version. With name: that object's differences in " +
                              "the words of the app's compare (networks, interface, SCL lines, tags). A big compare gives counts per type first and the changed " +
                              "objects 200 at a time (from/to; 'next' says where to go on). code_only=true leaves out comment and blank-line changes in SCL and STL code. brief=true gives a short summary for the shift, most important first. Folders not opened yet are opened. Read only.",
                InputSchema = new Schema()
                    .Str("left", "Export folder name or path (optional when only one export is open).")
                    .Str("right", "The other export folder name or path; leave out to compare two PLCs of the left export.")
                    .Str("left_plc", "PLC folder on the left (needed when that export holds several PLCs).")
                    .Str("right_plc", "PLC folder on the right.")
                    .Str("name", "One block, data type, tag table or library link: list its differences.")
                    .Str("match", "'folder' (default): pair objects with the same folder and name; 'name': the same name in any folder.", false, "folder", "name")
                    .Int("from", "First changed object to list (1-based), for the next page of a big compare.")
                    .Int("to", "Last changed object to list (default: from + 199).")
                    .Bool("code_only", "SCL and STL code only: leave out changes to comments and blank lines (logic changes first).", false)
                    .Bool("brief", "A short summary for the shift: at most 30 lines, safety first, then logic, timers and start values, structure, comments last.", false)
                    .Str("rename", "Mirror lines whose names differ only by a part: 'L1_=L2_' (several with ';') reads that part of the left side's names as the right side's, in object names and inside the files, so they pair and only real differences show.")
                    .Str("format", "brief=true only: 'markdown' gives the summary as a short table to paste into a ticket or an email.", false, "json", "markdown")
                    .Build(),
                Handler = a =>
                {
                    var paste = Offline.OfflineReport.Wanted(a.Str("format"));
                    if (paste && (!a.Bool("brief", false) || !string.IsNullOrWhiteSpace(a.Str("name")) || a.Int("from") > 1))
                        throw new UserError("format='markdown' is for brief=true only, without 'name' or 'from': add brief=true, or leave 'format' out.");
                    var answer = Offline.OfflineCompare.Compare(a.Str("left"), a.Str("right"), a.Str("left_plc"), a.Str("right_plc"), a.Str("name"), a.Str("match"), a.Int("from"), a.Int("to"), a.Bool("code_only", false), brief: a.Bool("brief", false), rename: a.Str("rename"));
                    return paste ? Offline.OfflineReport.OfCompare(answer, a.Str("left"), a.Str("right")) : answer;
                },
            });
            HiddenWhenReadOnly = new HashSet<string>(all.Where(t => t.Writes).Select(t => t.Name));
            return readOnly ? all.Where(t => !t.Writes).ToList() : all;
        }

        /// <summary>The tools read-only mode does not offer: a direct call to one is answered with why (V20, 2026-12-10: "Unknown tool").</summary>
        public static HashSet<string> HiddenWhenReadOnly { get; private set; } = new HashSet<string>();

        /// <summary>
        /// In a project without a PLC a listing tool answers that plainly, with the empty list, instead of an error (reviewer,
        /// 2026-12-14). Null when there is a PLC or one was named (a named PLC that is not there stays an error).
        /// </summary>
        static Dictionary<string, object> NoPlc(TiaSession s, ToolArgs a, string listName)
        {
            if (!string.IsNullOrWhiteSpace(a.Str("plc")) || s.Plcs.Count > 0) return null;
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
