# Rungwise

**AI review and compare for Siemens TIA Portal projects, read-only first.** The program, the Claude Desktop extension and
the files in this repository are still called *TIA MCP Bridge* (`TiaMcpBridge`).

> Rungwise is an independent project. It is not made, endorsed or supported by Siemens. *Siemens*, *TIA Portal*,
> *STEP 7*, *SIMATIC* and *PLCSIM* are trademarks of Siemens AG.
>
> **What Claude reads leaves your PC.** Block code, tag names and comments that Claude reads are sent to Anthropic's
> cloud to answer you. Check your company's rules before you use it on production projects. Read-only mode and the
> offline tools reduce what can change, not what is sent.


Connects **Claude** (Claude Desktop, Claude Code or any MCP client) to **Siemens TIA Portal V17, V18, V19, V20, V21 and later** through the official TIA Portal Openness API. It also includes an **app** to look at the project next to it.

- **Claude works in your TIA project.** You ask, for example: *"Create an FB for a conveyor with start/stop, a jam timeout and fault reset, then compile it."* Claude reads your program, writes SCL, imports it, compiles it, reads the errors and fixes them.
- **The app shows the project the way TIA Portal does:** project tree, LAD/FBD diagrams, SCL/STL code, GRAPH sequences in a single step view, cross-references and compile results, in a light or dark modern design.
- **It's safe by default.** Every changed or deleted block is backed up first, it never downloads to a PLC, and nothing is saved unless you ask.
- **It also works without TIA Portal.** Claude reads, searches and compares a folder TIA Portal exported (VCI export): two versions of a PLC, or two mirror lines, compared in seconds. See [Offline, with pictures](#offline-an-export-folder-without-tia-portal).

![The app: project tree, a LAD block drawn like in TIA Portal, and the cross-references of the clicked operand](docs/images/app-lad-cross-references.png)
<sub>The app with a LAD block. A click on an operand highlights it and lists where it is read and written. (Screenshots from the demo project.)</sub>

> **Latest version: see [Releases](https://github.com/sandro91145/Rungwise/releases).** Download `TiaMcpBridge.mcpb` (Claude Desktop extension) or `TiaMcpBridge-win-x64.zip` (program with setup).
>
> **Now: release candidate [0.15.0-rc.3](https://github.com/sandro91145/Rungwise/releases/tag/v0.15.0-rc.3)** (pre-release). Start with **Read-only mode** on (see [Review only](#review-only-claude-reads-never-changes)). The files are not code-signed, so Windows may warn when you install them. This page describes the newest code on `main`; what each version brought is in [CHANGELOG.md](CHANGELOG.md).

---

## Quick start

### 1. Requirements
- Windows with TIA Portal **V17 or later**, installed **with the "TIA Openness" option** (selected in the TIA Portal setup).
- Your Windows user is in the local group **`Siemens TIA Openness`** (Computer Management → Local Users and Groups). **Log off and on** after adding it. The setup window (`TiaMcpBridge.exe` from the zip, see *Install*) can do this for you with its **Fix** button. Adding it is the only step that needs administrator rights: *Fix* asks Windows for an administrator's password; without one, ask your administrator. Everything else installs for your Windows user only, see [Without administrator rights](#without-administrator-rights).
- Claude Desktop (or Claude Code).

### 2. Install

**Claude Desktop (recommended, required for the Microsoft Store version):** install it as an extension.
1. Download **`TiaMcpBridge.mcpb`** from the newest entry on the [Releases](https://github.com/sandro91145/Rungwise/releases) page (it may be marked *Pre-release*; the file is under *Assets*).
2. In Claude Desktop, go to **Settings → Extensions → Advanced settings → Install Extension…** and choose the file. (Double-clicking the file often only opens Windows' "choose an app" dialog. Close that and use this way instead.)
3. Restart Claude Desktop: quit it from the tray icon, then start it again.
4. Check **Settings → Extensions**: *TIA Portal (Openness)* should be enabled. Its settings: *TIA Portal version* (`auto` or 17–21), *Read-only mode* and *Review changes first* (both off by default). **For the start, switch *Read-only mode* on** and restart Claude Desktop once more: Claude can then read the project, but not change it.

**With the setup window (also for Claude Code, and to get the Start menu app):**
1. Unzip `TiaMcpBridge-win-x64.zip`. If Windows blocks it, first right-click the zip → Properties → **Unblock**.
2. Double-click `TiaMcpBridge.exe`, then click **Setup** (the gear icon).
3. Work through the steps: **1. Check your PC**, **2. Choose settings**, **3. Install / Update**. This installs to `%LOCALAPPDATA%\Programs\TiaMcpBridge`, adds the tools to Claude Desktop and/or Claude Code, and creates **Start → TIA MCP Bridge**. In the same window, **Add as Claude Desktop extension** installs the `.mcpb` for you.

**Update:** install the new `.mcpb` the same way (or run the new exe → *Install / Update*), then restart Claude Desktop. TIA Portal asks once more for Openness access after every update.
A bridge that was already running keeps the old version until it restarts. It no longer connects to TIA Portal and says so (a version before this one made TIA Portal ask for *Openness access* instead, an answer nobody should give). So restart everything that uses the TIA tools: quit Claude Desktop (right-click its tray icon → *Quit*) and start it again, type `/mcp` in open Claude Code sessions to reconnect, and close the app. *Install / Update* says so when an old bridge is still running.
What the bridge keeps in its data folder (see *Where files are*: pending changes, backups, remembered folders, the change log, saved logons, the activity list) stays and is read by the new version; there is nothing to do by hand. Only the cross-reference index is built again, so the first *where is X used* after an update takes longer.

**Going back to an older version** works the same way, and your backups, pending changes, saved logons and settings stay usable (tested going from this version back to v0.14.2 and forward again). Before you install it, quit Claude Desktop (tray icon → Quit) and close the TIA MCP Bridge app: the older installer cannot replace files a running bridge holds, so it stops with "Could not replace … because it is in use" and changes nothing. After you switch versions, the first search for cross-references in a project takes longer, because each version rebuilds that project's index in its own format (about a minute for a large project). The older version does not have the newer checks and answers. For example, it lists a change whose apply was interrupted as still pending (applying it again there is safe), and its cross-references leave out declarations.

**Which bridge answers?** You can have two without noticing: the Claude Desktop extension and the installed program (setup window) are separate, and each is updated on its own.
- Ask Claude: *"Call tia_status and show me bridge_version."* Ask in Claude Desktop and in Claude Code: each may use another one. The app shows its version in the title bar.
- **The extension:** Claude Desktop → *Settings → Extensions* shows its version. Install the new `.mcpb`, or remove it there.
- **The installed program** (`%LOCALAPPDATA%\Programs\TiaMcpBridge`), used by Claude Code and by the `tia-portal` entry in `claude_desktop_config.json`: *Install / Update* from the new version replaces it; *Uninstall* removes it with its entries.
- **Both in Claude Desktop:** with the extension installed, *Install / Update* no longer adds the `tia-portal` entry to `claude_desktop_config.json`, and takes out an old one that starts the installed program. It does not update the extension: *Add as Claude Desktop extension* does.
- **An entry made by hand** for a program file somewhere else: `claude mcp list` shows it in Claude Code, `claude mcp remove <name>` removes it.

Then restart Claude Desktop, and type `/mcp` in open Claude Code sessions. All versions use the same data folder, so removing an old one loses nothing.

**Uninstall:** *Uninstall* in the setup window (or `TiaMcpBridge.exe --uninstall`) removes the program folder, the Start menu entry and the bridge's entries in Claude Desktop's and Claude Code's configuration. It keeps, and names in its answer:
- the data folder (see [Where files are](#where-files-are)): backups, pending changes, the history of Claude's changes, settings, the cross-reference cache, the log and your **saved project logons** (`logons.json`, encrypted for your Windows user). A new install finds all of it again. Delete the folder yourself if you no longer need it, or just `logons.json` to drop the logons.
- `claude_desktop_config.json.bak` next to each Claude Desktop config it changed: the file as it was before.
- the Claude Desktop extension, which is Claude Desktop's: remove it under *Settings → Extensions*.
- TIA Portal's own *Openness access* answers for the bridge (registry, `HKLM\SOFTWARE\Siemens\Automation\Openness`). They are harmless: they only cover this exact program file, so the same version installed again is not asked about, a new version is.

Tested in the test VM: uninstall, then install again, came back with the same Claude Desktop and Claude Code entries and the same settings, and the data folder was untouched.

### 3. First steps
1. Open TIA Portal with your project, or don't: Claude can start it (see below).
2. In Claude Desktop, ask: *"Connect to TIA Portal and list the blocks of my PLC."*
3. **The first time, TIA Portal asks whether to allow access** for TiaMcpBridge. Click **Yes** (or *Yes to all*).
4. Optional: open the app with **Start → TIA MCP Bridge**, or ask Claude *"open the TIA app"*.

**Opening a project through Claude:** *"Open the project F:\Projects\Line1\Line1.ap20"*.
- **If no TIA Portal is running,** the bridge starts it **as its own program with the project**, exactly like a double-click on the file. It keeps running even if Claude Desktop or the bridge restarts.
- **Protected projects** (user management): TIA Portal shows **its own Log on box**. If TIA Portal is already running, the bridge shows the same **Log on** window (user type, user name, password) on top of everything. The password goes straight to TIA Portal. **Never type it in the chat**: Claude never sees it.

  <img src="docs/images/logon-window.png" alt="The bridge's Log on window for a protected project" width="420">
- **Big projects** take minutes to load. Claude reports *"still loading in the background"*, keeps checking, and continues when the project is open.

---

## What you can ask Claude

| You ask… | Claude uses |
|---|---|
| "Which PLCs and blocks are in the project?" · "Explain FB *MotorSoftstart* network by network." | `tia_list_plcs`, `tia_list_blocks`, `tia_read_block` |
| "Create an FB for … in SCL and compile it." · "Fix the compile errors in FB100." | `tia_write_source`, `tia_compile` |
| "In the SCL block Motor, change the delay in the region *Start* to 5 s." | `tia_edit_source` (only those lines; the rest stays to the letter) |
| "In FB14, change network 12 so that …" · "Add a network after network 20 that …" | `tia_read_networks`, `tia_edit_networks` |
| "Call the FB Motor_RunTime in Main with #running" | `tia_add_call` (builds the call network and the instance DB) |
| "Create a LAD FC Conveyor_Call with input Enable" | `tia_create_block` (interface + empty network, in the project's TIA Portal format) |
| "Where is `"Valve_In"` written?" · "Which inputs are not used?" | `tia_find_references`, `tia_list_tags` |
| "Add tags DI_Start %I0.0 and DO_Lamp %Q0.0 to the tag table." | `tia_write_tags` |
| "Restore the previous version of Main." · "Which backups exist for FB14?" | `tia_list_backups`, `tia_restore_backup` |
| "Create a new project with a CPU 1516." | `tia_create_project`, `tia_add_device` |
| "Add a 6ES7 521-1BH00-0AB0 to the station of PLC_1." | `tia_add_module` (never a fail-safe one) |
| "Give ET_1 the address 192.168.0.20 and the name conveyor-1." | `tia_set_network` (in the project; not on the real device) |
| "Put ET_1 into the IO system of PLC_1." | `tia_set_io_system` (in the project; also to another PLC, or out) |
| "Set port P2 of ET_1 to 100 Mbit/s full duplex." | `tia_set_port` (in the project; also on/off, monitoring, boundaries, the partner port) |
| "Export FB14 as XML." · "Import this LAD block." | `tia_export_xml`, `tia_import_xml` |
| "Open the dashboard / the app." · "What is the TIA Portal status?" | `tia_open_dashboard`, `tia_open_app`, `tia_status` |

All 54 tools:

| Area | Tools |
|---|---|
| Connection | `tia_status`, `tia_list_processes`, `tia_connect`, `tia_disconnect`, `tia_open_app`, `tia_open_dashboard` |
| Review mode | `tia_pending_changes`, `tia_apply_pending_change`, `tia_discard_pending_change` |
| Project | `tia_open_project`, `tia_create_project`, `tia_project_info`, `tia_save_project`, `tia_close_project` |
| Hardware | `tia_list_plcs`, `tia_list_hardware`, `tia_write_io_list` (the I/O list as a file for Excel), `tia_hardware_changes` (what changed in the hardware since a file was saved), `tia_list_ports`, `tia_add_device`, `tia_add_module` (a standard module into a free slot; an ET 200SP's server module makes room), `tia_set_network` (IP address, subnet mask, PROFINET device name), `tia_set_io_system` (into a controller's IO system, to another one, or out), `tia_set_port` (one setting of a port, or its partner) |
| Program | `tia_list_blocks` (with counts per type and language), `tia_read_block`, `tia_write_source` (SCL/DB/UDT/STL → blocks into a folder of your choice, then compiles those blocks), `tia_edit_source` (a few lines of an SCL block), `tia_compile`, `tia_find_references` |
| Big blocks | `tia_read_networks` (overview, then single networks; GRAPH: single steps and transitions), `tia_edit_networks` (replace / insert / delete networks by number; LAD/FBD: exchange one operand or constant, invert one contact or input, add or take out one condition; GRAPH: replace a step or transition, add or take out one step with its transition; any block: title, comment, author, family and version, title and comment of a network), `tia_copy_block` (copy under a new name and number), `tia_add_call` (a network calling an FB/FC, built from its interface, instance DB created), `tia_create_block` (a new LAD/FBD FC/FB with interface) |
| Deleting | `tia_delete_block`, `tia_delete_tag_table`, `tia_delete_folder` (empty folders only); everything deleted is backed up first |
| Backups | `tia_list_backups`, `tia_restore_backup` |
| Tags | `tia_list_tags`, `tia_write_tags` |
| XML (LAD/FBD/GRAPH) | `tia_export_xml`, `tia_import_xml` |
| Offline (an export folder, no TIA Portal) | `offline_open`, `offline_list_blocks`, `offline_read_networks`, `offline_find_references`, `offline_compare`, `offline_instances`, `offline_sequence_table` (a GRAPH sequence as a table, or drawn to print), `offline_file_export` and `offline_history` (the change history of a PLC), `offline_check` (`what=`: `written_twice`, `never_used`, `timers_and_limits`, `graph`, `why_off`, `call_tree`, `safety`, `interlocks`, `odd_logic`, `built_alike`, `all`); see `docs/OFFLINE-MODE.md` |

**Not possible yet:** downloading to a PLC or going online (watch values, forcing); free LAD/FBD logic, whole new networks of contacts and coils (Claude can add or take out one condition, exchange an operand, create a LAD/FBD block and add networks that call an FB or FC, writes other new logic in SCL, and asks before it would turn an existing LAD/FBD block into SCL); GRAPH branches and jumps, or several new steps at once; changing the safety program (see [Safety](#safety)); HMI screens. See the [roadmap](#roadmap).

---

## The app

Open it with **Start → TIA MCP Bridge**, by double-clicking `TiaMcpBridge.exe`, or by asking Claude. It works next to TIA Portal and Claude Desktop. It does not edit blocks itself: changes come from Claude, and the app shows them (press **Refresh**); in [review mode](#review-first-claudes-changes-wait-in-the-app) you apply them here.

- **Header:** Connect, Open project (with **recently used** projects, like TIA Portal's start page), Refresh, **Compile**, Open XML, a status pill (TIA Portal version and project), Activity, Setup, and the light/dark switch.
- **Project tree with search:** PLCs, block folders, OB/FB/FC/DB with number and language, PLC data types, tag tables. Inconsistent blocks are shown in red.
- **LAD and FBD** are drawn as in TIA Portal: contacts, coils, compares, edges, boxes, block calls with instance DBs, timers, RS/SR, parallel branches. Click a network title to fold it, or use **Collapse / Expand all networks**. The **Block interface** bar folds the interface table away. **Ctrl + mouse wheel** zooms.
- **SCL, STL, DBs and data types** are shown as colour-highlighted code; **tag tables** as a grid.
- **Without a mouse:** Tab goes from the header to the search box, the tree, the open blocks and the lists below; Enter or Space presses a button, Enter opens what is selected in the tree or a list, **Ctrl+F** jumps to the search box, the arrow keys choose a tab and **Ctrl+F4** (or Ctrl+W) closes it. At 125% and 150% Windows scaling the window opens inside the screen.
- **GRAPH** opens in a **single step view like TIA Portal's**:
  - A **Navigation** pane: permanent pre-instructions, the sequence as a small clickable chart, permanent post-instructions, and alarms (steps with supervision).
  - **Click a step** to see its actions, interlock (C) and supervision (V), and the transition(s) after it with their conditions. **Click a transition** to see it together with its step.
  - **Full view** shows the whole sequence chart (branches, jumps, action tables) with every step and transition below it.

  ![GRAPH single step view: navigation with the sequence chart on the left, step S3 with transition T4 on the right](docs/images/graph-single-step.png)

- **Cross-references ("where is it used?"):** **click any operand** in a diagram. It turns yellow, and the list shows every place it is **read or written**: block, network or SCL line, and instruction (contact, coil, `TON.PT`, `MOVE.OUT1`, …). Double-click a result to jump there.
  - It works for LAD, FBD, SCL, STL (`=`, `S`, `R`, `FP`/`FN`, `CALL`, English and German mnemonics, `E 0.0` = `%I0.0`) and GRAPH.
  - A DB name also finds all its members.
  - An address (`%I5.2`, `E 5.2`, also a whole byte `%Q4`) finds the uses of its tag, and the answer names other tags on the same bits.
  - The first search reads every block; after that, only changed blocks are read again.
- **What Claude changed:** every change Claude makes is marked as soon as it happens.
  - **In the project tree:** changed blocks and tag tables get a **"changed"**, **"new"** or **"restored"** label, and every folder above them gets a dot, so you see at once where to look. The tree and open blocks refresh by themselves.
  - **In the block:** a bar shows *"Changed by Claude · 17:04 · 1 network changed"*. Every **changed or added network is marked** (bar, tinted title), and **exactly the operands that changed are highlighted**. The block opens at the first change. In GRAPH, changed steps and transitions are framed in the navigation chart.
  - **Compare with before:** the version before Claude's change (from the automatic backup) and now **side by side**, aligned network by network. Both sides scroll together, unchanged networks are folded, **Next change** jumps through the changes, and the interface changes are listed. SCL/STL code is compared line by line.
  - **Changes by Claude** (bottom tab): every block Claude created, changed, deleted or restored, and every changed tag table. A double-click opens the block; for a deleted block it opens its backup.
  - **Not finished:** if a change was cut off (the bridge or Claude Desktop closed while TIA Portal was still writing), the block's bar says *not finished: compare with the backup*. TIA Portal may or may not have made the change, so look at **Compare with before**.
  - **Mark as seen** (per block) or **Mark all as seen** removes the marks. Until then they stay, also after restarting the app.

  ![Changes by Claude: marks in the tree, the changed GRAPH step with the changed operands highlighted, and the list of changes](docs/images/changes-by-claude.png)

  ![Compare with before: the backup and the block now side by side, the changed operand highlighted on both sides](docs/images/compare-view.png)

- **Ports** (the button in the header): pick a device of the project, press a port on its drawing, and a small card shows what matters about it and what is worth a look; the rest is behind *more settings*. Press the port again, or Esc, and the card closes. **Connected to** follows the cable to the device at the other end. **Map of the network** shows all controllers, switches and devices with the cables of the topology between them: point at a device, and a cross marks what loses its way to the controller when it fails; press it to open it; there are a search and a zoom. It works with the keyboard too (arrows, Home, End, Enter), and shows the project, not the real cables. The switches and lists on the card only propose a change (on or off, speed, monitoring, partner): it opens as a review with old and new value, the card marks it *Waits for review*, and nothing is written before you press *Apply*. Stations with a safety side are refused.

  ![The Ports tab: the devices on the left, a switch drawn with its eight ports, and the card of the chosen port beside it](docs/images/ports-tab.png)

  **Tags and addresses** on the card opens a window that can stay open: every address of the device at the other end (or of the IO-Link port itself), the tag on it with type and comment, and where it is used. Press a use and its block opens at that network. The tags are those of the PLC the device belongs to; you can search, and show only addresses with no tag or with no use found. The first time, the uses take about a minute; what could not be read is named, and *no use found* is no proof that a tag is not used.

  ![The window with the tags behind a port: address, tag, type, comment and where it is used, and below the uses of the chosen tag](docs/images/port-signals.png)

  **Do tags and hardware fit together?** (right-click the PLC in the project tree) compares a whole PLC: tags on addresses no module has, words that reach past the end of their module, addresses the program uses without a module, two tags on the same bits, and modules nobody uses. A list to check, not a verdict.

  **Sockets of I/O modules:** a module whose front is known is drawn with its real sockets, so far the Festo CPX-M-16DE-D (*16DI-D*). Press one and the card shows for each pin the address and the tag on it, or *No tag*. On other I/O modules press *I*, *Q* or *I/Q*: the card gives the addresses of the whole module and leads to its tags, and says that its sockets are not known here.

  ![An I/O station with input modules drawn with their eight sockets, and the card of socket X1: pin 4 with its tag, pin 2 without one](docs/images/ports-sockets.png)

  Each device is drawn as one of five general shapes: controller, switch, I/O station, other device, drive.

  ![The five general shapes, with made-up devices](docs/images/ports-shapes.png)

- **Compile results:** errors and warnings with their location. Double-click one to open the block.
- **Open XML:** view exported blocks and backups without TIA Portal.
- **Light and dark theme:** follows Windows by default. The sun/moon button switches it, and the choice is remembered. The dashboard and setup use the same theme.

  ![The app in the dark theme](docs/images/app-dark.png)

### Dashboard (Activity & backups)
Open it from **Activity** in the app, **Start → TIA MCP Bridge Dashboard**, or by asking Claude *"open the dashboard"*.
- **Activity:** every action Claude takes in TIA Portal, live: result, duration and errors.
- **Backups:** every block backup, with preview, **View** (as a diagram), **Restore…**, **Show file** and **Delete**, how many there are and how much space they take, and **Clean up old backups…** (see [Safety](#safety)).
- **Log:** the bridge log, live.

---

## Big blocks (30 networks and more)

Openness can only replace a block as a whole, and a LAD/FBD block with many networks is a very long XML export. So for changes in big blocks Claude does not rewrite the block:

0. To try something on a copy first: `tia_copy_block` copies the block inside the bridge (new name, a free number from 9000, same folder), however big it is.
1. `tia_read_networks` without a range gives an **overview**: every network with number, title, language, the blocks it calls and the operands it uses.
2. Claude reads **only the networks it needs** (at most 10 at a time).
3. `tia_edit_networks` sends **only the changes**: *replace network 12*, *insert after network 15*, *delete network 20*. Several in one call; the numbers always refer to the block before the call. For *"use the other sensor in network 7"* it names only the network, the old and the new operand: the bridge exchanges exactly that place, checks that the new operand exists and has the same data type, and says when an output is written elsewhere too.
4. The bridge exports the block, merges the networks in, renumbers the IDs and imports it, with a backup first and, in review mode, waiting for your Apply.

The compare then shows exactly those networks as changed, added or removed. Networks that only got a new number because one was inserted or deleted before them count as unchanged. Big changes are best made in several small steps, each one reviewed.

---

## Review first: Claude's changes wait in the app

Switch **Review: on** in the app header (or *Review changes first* in Claude Desktop → Settings → Extensions → TIA Portal). From then on Claude **does not change TIA Portal**:

- Every change Claude makes (new or changed blocks from SCL, XML imports, tags, deletes, restores) becomes a **pending change**. Claude is told that it waits for your review.
- The app shows them under **Pending changes**, and the affected blocks and tag tables get a purple **"pending"** label in the project tree.
- **Review** (double-click) shows **what is in TIA Portal now** next to **Claude's proposal**, opened **right at the first change**. LAD/FBD/GRAPH blocks are compared network by network: the changed operands are highlighted, and **changed contacts, boxes and wires are drawn in amber** (for example a normally open contact that becomes normally closed). SCL/STL sources and tags are compared line by line.
- **Opening a pending block** from the tree shows the bar *"Claude proposes a change to this block (not in TIA Portal yet)"* with **Review / Apply / Discard**, and marks the networks that will change.
- **Apply to TIA Portal** (one change) or **Apply all** carries it out, with the usual backup first. The block then shows "changed"/"new" with *Compare with before*. **Discard** throws it away; TIA Portal stays as it is.
- The list shows what waits first, then the failed ones and the last 10 finished ones; ask Claude for older ones (*"list the pending changes since yesterday"*).
- If applying fails (for example a syntax error in the SCL), the change stays in the list with the error, and Claude can read it with `tia_pending_changes`.

Claude cannot compile its own changes in this mode, because they are not in TIA Portal yet. Compile after applying, and tell Claude the errors. `tia_apply_pending_change` lets Claude apply a change, but only when you ask it to.

![Review first: the change waits in the app; TIA Portal now on the left, Claude's proposal on the right](docs/images/review-pending.png)

### When a change fails

Every failed change says what it did to the project. Claude's answer, the app's message, the change in **Pending changes** and the entry under *Activity & backups → Activity* all say the same:

| It says | What it means | What you do |
|---|---|---|
| *Nothing was changed.* | It was refused before TIA Portal was asked to change anything. | Nothing to check. Let Claude fix the reason it gives and try again. |
| *'X' was not changed (checked after the failure).* | TIA Portal was asked and gave an error. The bridge looked afterwards: the block is as it was. | The same. |
| *Part of it may be staged: tia_pending_changes lists what waits for review.* | Only in review mode. TIA Portal was not changed, but a first step (for example the instance DB of a new call) may already wait under **Pending changes**. | Let Claude try again, or **Discard** the leftover if you do not want it. |
| *TIA Portal may have changed part of it before this stopped: check 'X' …* | TIA Portal stopped half way, or the bridge could not see whether it did. | Look at each block it names, as described below, before you save the project. |
| *TIA Portal compiled 'X' so that it could be read; nothing else was changed.* | TIA Portal only gives out compiled blocks, so the bridge had X compiled before it refused the change. The code of X is as it was. | Nothing to check. |
| *TIA Portal compiled 'X' so that it could be read. That can have updated its calls to the blocks it uses …* | The same, but the date of X moved. TIA Portal did what its own **Compile** does: a call of a block whose interface has changed since may now show the new interface. The bridge cannot see whether it did, and the app does not mark X. | Nothing to undo. To see it, open X in TIA Portal and look at its calls, above all if X was work you had not finished. |

To check a block it names: it is marked **"changed"** or **"new"** in the project tree, or its bar says *not finished*. Open it and click **Compare with before**. Keep the change if it is right. If not, bring the version before it back with *Activity & backups → Backups → Restore…* (or ask Claude to restore it); a new block has no backup, so delete it. A block listed after *Not changed:* needs no look. If it names no block but *the project*, look where you asked for the change, and at **Changes by Claude**.

When TIA Portal refuses only some tags of a list, the answer names the tags that were written and those that were not, with the reason.

## Review only: Claude reads, never changes

For someone who only looks at a project, for example to review it: switch on **Read-only mode** in Claude Desktop → Settings → Extensions → TIA Portal (with setup: *2. Choose settings*, then *Install / Update*; by hand: `--read-only`), then restart Claude Desktop.

Claude is then offered these 33 tools, and no other:

`tia_status`, `tia_open_dashboard`, `tia_open_app`, `tia_list_processes`, `tia_connect`, `tia_disconnect`, `tia_open_project`, `tia_project_info`, `tia_close_project`, `tia_list_plcs`, `tia_list_hardware`, `tia_write_io_list`, `tia_hardware_changes`, `tia_list_ports`, `tia_list_blocks`, `tia_read_block`, `tia_list_backups`, `tia_find_references`, `tia_list_tags`, `tia_export_xml`, `tia_read_networks`, `tia_pending_changes`, `tia_discard_pending_change`, `offline_open`, `offline_list_blocks`, `offline_read_networks`, `offline_find_references`, `offline_compare`, `offline_file_export`, `offline_history`, `offline_instances`, `offline_sequence_table`, `offline_check`

- **Refused, with the reason:** every tool that changes the project (writing, deleting, compiling, saving, applying a pending change, restoring a backup) is not offered at all; if Claude calls one anyway, the answer says the bridge is read-only, why, and that nothing was changed. Opening with `upgrade=true` and closing with `save` are refused too.
- **The app and the dashboard** opened from that bridge follow it: they do not apply pending changes or restore backups, and say so.
- **Compiling is not offered either,** nor by the app's *Compile* button: it changes no code, but TIA Portal then marks the project as changed. Compile in TIA Portal and tell Claude the errors. Discarding a pending change only removes it from the app's list.
- **"Save changes?" on a project Claude only read:** TIA Portal V20 marks a project as changed as soon as Claude opens it (`tia_open_project`), before anything is read, and asks whether to save when you close it. If nobody edited it, choose **No**: the file stays as it was. The bridge itself saves only when asked (`tia_save_project`, or closing with `save=true`).
- **With review mode on too,** read-only wins and is said once: no change is staged or applied, `tia_status` adds
  `review_mode_effect`, the app's header button reads *Read-only*, and Claude's instructions say read-only first.
- `tia_status` says whether the bridge is read-only and why.

---

Developing or testing the bridge itself (build, tests, testing against a real TIA Portal, releases): see [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md).

## Offline: an export folder, without TIA Portal

Claude can also read a folder TIA Portal exported for source control (the Version Control Interface's export), with no
TIA Portal, project or connection: *"Open the export in C:\Exports\Line A"*, then list its blocks, read one, ask where
a tag is used, or compare two exports or two PLCs of one (for example two mirror lines). This only reads: nothing is
written into the folder or imported into TIA Portal, and it works in read-only mode too. Library blocks are links only
in an export, so their insides cannot be read; their callers and instance DBs can. How to make the export, what each
tool answers and what it cannot see: [docs/OFFLINE-MODE.md](docs/OFFLINE-MODE.md).

| Tool | What it answers |
|---|---|
| `offline_open` | The export's PLCs, TIA Portal version, language and counts, and the files it could not read |
| `offline_list_blocks` | Blocks, data types, tag tables and library links, by folder |
| `offline_read_networks` | One object, as `tia_read_networks` does online: networks, GRAPH steps and transitions, SCL and STL lines, DB members, tags |
| `offline_find_references` | Where a tag, block or member is used; library blocks through their callers and instance DBs. With `words=true`: finds a place by words (*door station 3*) in names, titles and comments of every language |
| `offline_compare` | Two exports, or two PLCs of one: what is the same, changed, only on one side; safety blocks listed first. `format=markdown` gives a table to paste into a ticket |
| `offline_instances` | Every instance DB of one function block, and which one is set unlike the others (start values that differ from the rest) |
| `offline_sequence_table` | One GRAPH sequence, or all of a folder, as a short table: what each step does and when it goes on (`full=true`: also supervision, interlock, times, names and permanent instructions). Longer ones as a drawing like in the GRAPH editor to print (`.html`), or for Excel (`.csv`) |
| `offline_file_export` | Keeps a checked copy of an export in a history folder you name, by PLC and date, and says what changed since the one before |
| `offline_history` | What changed in each filed export, since when a block is as it is, and the report of one export for a ticket |
| `offline_check` | What in the whole export is worth a look: written twice, GRAPH, never used, timers and limits; also *why is this output off*. A list to check, not a verdict |

### A change history on the office PC

*"File this export in D:\Exports\History"*, then *"what changed on this PLC since the last export?"* and *"when did Conveyor_Ctrl last change?"*

- **Nothing runs on the plant.** No service, no connection and no installation there. Export with TIA Portal's own menu, bring the export out the way
  your company already allows for project backups (approved USB stick, file transfer, project server), and file it on an office PC.
- **The export is only read.** The history gets a copy that is checked against it. The history is a folder of its own, with a folder per PLC and export,
  each openable like any export; there is no database and nothing runs in the background.
- **What Claude reads leaves the company.** Filing itself stays on your PC, but Claude answers with block names, changed values and comments, and those go
  to Anthropic's cloud. Check your company's rules before you use it on production projects.
- An export that lost files on the way is kept and named as incomplete; what is not in it counts as missing, not as deleted.

How dates, incomplete exports and two PLCs of the same name are handled: [docs/OFFLINE-MODE.md](docs/OFFLINE-MODE.md#the-change-history).

In the app, the *Open an export folder* button shows an export as a tree with what is worth a look, and *Compare two export folders* lists what was added, removed and changed. Measured on
a real export of about 1,500 objects: a compare in about 3 to 5 seconds; the first one after opening took up to 25 seconds with TIA Portal busy on the same PC.

**Open an export folder:** the PLC's blocks as a tree, and next to it what is worth a look, for example an enable input that is always FALSE.

![An export folder open in the app without TIA Portal: the PLC's folders and blocks on the left, what is worth a look on the right](docs/images/offline-export.png)

**Compare two export folders:** what changed between two dates, with the safety program first.

![Two exports of one line compared: the safety program changed, then the list of changed and added blocks and tag tables](docs/images/offline-compare.png)

**Double-click a changed block** to see both versions side by side, with each change in words and highlighted.

![One FBD block from both exports side by side: the changed operand and the changed timer preset are highlighted](docs/images/offline-compare-block.png)

<sub>Screenshots with a made-up demo export; the app was not connected to TIA Portal.</sub>

**A table for a ticket:** ask Claude *"compare the two exports briefly, as a table for a ticket"*. Part of the answer for the same two exports:

| Kind | Object | Change |
|---|---|---|
| safety | F_Guard | safety block, network 2: call "Belt_Calc" Enable: TRUE → FALSE |
| logic | Door_Logic | network 1: OR in2: "Manual" → "Manual_Released" |
| logic | tag table Outputs Line A | Door_Closed: %I4.0 → %I6.0 |
| values | Door_Logic | network 2: TON PT: T#2S → T#5S |
| structure | Conveyor_Ctrl | interface Input Speed: Int := 100 → Int := 120 |

**At plants that keep engineering PCs off the network:** export in TIA Portal as usual, take the folder out the way
project backups already leave the plant, and review and compare it on an office PC. Nothing is installed on a factory
PC, and the office PC needs no TIA Portal. A step-by-step guide is in [docs/DAILY-USE.md](docs/DAILY-USE.md), *At the
machine without TIA Portal*.

## Safety

- The bridge **never downloads to a PLC** and never goes online.
- **Nothing is saved** until you (or Claude, when you ask) save the project. Closing without saving discards the changes.
- **Safeguard:** `tia_write_source` refuses replacements that would lose work. That covers a LAD/FBD/GRAPH/STL block rewritten as SCL (for example Main/OB1), FC ↔ FB, know-how protected blocks and a block number that is already taken. Claude has to ask you first.
- **Nothing is replaced or deleted without a backup:** when a block cannot be backed up (for example a LAD block that does not compile), `tia_write_source`, `tia_import_xml`, `tia_restore_backup` and `tia_delete_block` refuse and change nothing.
- **A block you have open in TIA Portal's editor** can still be changed by Claude. TIA Portal does not refuse it: it closes the editor without a message (seen on V20). The bridge reads the block as it stands in the editor, so edits you have not saved are in what Claude reads and in the backup. Changing single networks keeps your other edits; replacing or deleting the block takes them with it, and *Restore* brings them back. In review mode nothing happens to your editor until you click *Apply*.
- **Safety parameters, only after you agreed:** four parameters lift a refusal. Claude may set one only after you explicitly said yes to exactly that, never on its own:

  | Parameter | Tools | What it allows |
  |---|---|---|
  | `allow_language_change` | `tia_write_source` | Replacing an existing LAD/FBD/GRAPH/STL block with SCL: its networks are lost. |
  | `allow_without_backup` | `tia_write_source`, `tia_import_xml`, `tia_restore_backup`, `tia_delete_block` | Replacing or deleting a block of which no backup can be made: its current version is lost for good. |
  | `allow_in_use` | `tia_delete_block`, `tia_delete_tag_table` | Deleting something that is still used: the blocks that use it no longer compile until it is back. |
  | `allow_other_project` | `tia_restore_backup` | Restoring a backup taken in another project, another copy of this one, or another PLC. |

  None of them reaches the safety program: fail-safe blocks and tags stay refused.
- **The safety program is off limits:** fail-safe blocks (F_LAD, F_FBD, F_STL, F_DB, F_CALL) and the blocks an F-runtime group names (its F-OB, the main safety block and its instance DB, the information DB, pre- and post-processing) are refused by every tool that writes, copies, deletes or restores, also in review mode. So are tags on the addresses of fail-safe modules (F-I/O); `tia_list_tags` marks them with `safety_io`. The *PROFIsafe* modules of a PN/PN coupler count as fail-safe too. Not recognised: a plain transfer area (I-device, or a coupler's normal `IN/OUT` module) over which two safety programs exchange data; there only the tags a safety block uses are refused. A tag of a PLC data type or an array is measured as TIA Portal lays it out (checked against TIA Portal V20's own sizes); one whose size cannot be worked out is refused when fail-safe I/O follows it in the same area, and `tia_list_tags` marks it `safety_io_possible`. When the bridge cannot tell (the F-runtime groups or the fail-safe modules cannot be read, or an F-CPU has no fail-safe module at all), it refuses rather than guesses: on such a PLC every `%I`/`%Q` tag change is refused, while `%M` and DB tags work as usual. Claude can read them; changing them is for a person in TIA Portal.
- **Automatic backups:** every block that is replaced or deleted is exported as XML first, and so is a tag table before Claude deletes it, replaces it or changes one of its existing tags.
  - They are in `%LOCALAPPDATA%\TiaMcpBridge\backups`. Older Microsoft Store versions of Claude Desktop put the extension's files in `%LOCALAPPDATA%\Packages\Claude_<id>\LocalCache\Local\TiaMcpBridge\backups` instead (see [Where files are](#where-files-are)).
  - Restoring works even after the project was saved, and it backs up the current version first.
  - A restored tag table has exactly the tags of the backup: tags added since are gone (they are in the backup of the current table). Addresses come back as they were, also one the bridge would refuse for a new tag, like `%M1.8`.
  - An inconsistent block is compiled first so that it can be backed up. Backups are never deleted automatically.
  - **How big they get:** a typical block backup is 1–40 KB, a large LAD/FBD block up to about 1 MB. Three days of heavy testing made 55 backups, 10 MB. A large block changed 20 times a day for a year would add up to about 6 GB, a 20 KB block about 150 MB. The dashboard's **Backups** tab shows the count and the folder's size.
  - **Cleaning up old ones:** in the dashboard's **Backups** tab click **Clean up old backups…**. For each block of each project and PLC, everything of the last 30 days stays, and of the older backups the newest 20, also when the block no longer exists. What a pending change or an undo still needs stays too. You see the list and the space first, and nothing goes until you click **Delete**; that cannot be undone. Only you can do this: Claude has no tool for it, and it never happens by itself. It also works in read-only mode, because it changes no project.
  - **Deleting old ones by hand:** select a backup in the dashboard and click **Delete backup…** (one at a time), or delete files in the folder above (one folder per project and PLC): each backup is a `.json` with an `.xml` (or a source file such as `.scl`) of the same name; delete both. Leave the `last-imported` folders alone: the bridge uses them to back up a block that no longer compiles.
  - **Review mode keeps its changes too:** every pending change, also after it was applied or discarded, stays in `%LOCALAPPDATA%\TiaMcpBridge\staging` (about 50 KB each; 150 changes in three days of testing made 8.5 MB). To delete old ones, first close the app and Claude Desktop (or stop the bridge), then delete the `.json` and the `.payload` of the same name. Never delete a change that is still pending: open the `.json` and check that its `status` is `applied` or `discarded` (a `failed` one can still be applied after a fix).
  - **Applied is not saved:** an applied change is in TIA Portal, and in the project file only when someone saves there. Until then the list says *not saved in TIA Portal yet*; if TIA Portal crashes or the project is closed without saving, the change waits again, with the reason. It is never applied by itself.
- **Passwords** of protected projects never pass through Claude, the log or the activity file. *Remember the password on this PC* is optional and saved encrypted for your Windows user. **Setup → Forget saved logons** removes all saved passwords.
- **Review mode** (*Review: on* in the app header, or *Review changes first* in the extension settings): Claude's changes do not go into TIA Portal at all until you apply them in the app (adding a device cannot wait there, so it is refused). See [Review first](#review-first-claudes-changes-wait-in-the-app).
- **Read-only mode** (setup or extension settings, or `--read-only`) hides every tool that changes the project. Opening a project with `upgrade=true` (which makes an upgraded copy that the older TIA Portal cannot open) and closing with `save` (which saves, or throws away your unsaved edits) are refused. So is a **compile**: it changes no code, but TIA Portal then marks the project as changed and asks to save it when you close it (seen on V20 and V21). Reading, listing, searching and exporting compile nothing and leave the project unchanged: TIA Portal does not give out a LAD, FBD or GRAPH block that is not compiled (for example right after an upgrade), so such a block is not read and the answer says so; compile the PLC in TIA Portal first. Without read-only mode, reading compiles such a block first, just that one. A **safety block** is never compiled to be read, in any mode: compile the safety program in TIA Portal.
- Especially at the start, **work on a copy of the project** or use version control.

---

## How it works

### Every TIA Portal version
The bridge contains **no Siemens DLL**. At start it finds the installed Openness versions and loads the matching `Siemens.Engineering.dll` (V21 and later: `Siemens.Engineering.Base.dll` and the parts next to it). All calls are late-bound, so the same program works with V17 through V21, and with later versions as long as Siemens keeps the API names. The version is chosen in this order:
1. `--openness-dll <path>`
2. `--tia-version <n>` (or the setting)
3. the version of the **TIA Portal that is running** (Openness can only attach to its own version)
4. when Claude opens a project file and nothing is loaded yet: the file's version (`.ap20` → V20)
5. the newest installed version

With two versions running at the same time (for example V20 and V21), the newest is used. Set the version to choose the other.

**One version per start.** A running bridge, the app window and the setup window each load one Openness version and keep it until they are closed. To switch:
- **Claude Desktop extension:** *Settings → Extensions → TIA Portal (Openness) → TIA Portal version* (`auto` or 17–21), then restart Claude Desktop.
- **Installed with setup** (Claude Desktop config or Claude Code): **Setup → TIA Portal version**, then **Install / Update** and restart Claude. By hand: `--tia-version <n>` in the config.
- **App window:** close it and open it again. With *Automatic* it follows the TIA Portal that is running; **Setup → TIA Portal version** fixes it.

If the version does not match, the bridge says so and how to switch: `tia_status` names a running TIA Portal of another version, and opening a project of another version is refused before TIA Portal is touched.

**An upgraded project cannot go back.** A V21 bridge opens a `.ap20` project only when Claude is asked to upgrade it (`upgrade=true`). TIA Portal V21 then writes the upgraded project to a new folder next to the old one (`<folder>_V21`, with a `.ap21` file of the same name, which is also the upgraded project's name; seen with V20 → V21), adds its conversion log to the old folder's `Logs` and keeps an upgrade backup in `<folder>_V21.backup`. Claude is told the new path, and works there from then on. Backups and changes from before the upgrade stay with the old project: restoring one of its backups into the upgraded project needs `allow_other_project`. **V20 cannot open the upgraded project**, so changes made there stay in V21. The old project stays in its folder, but upgrade a copy anyway, never your only one. Read-only mode refuses upgrades.

Installations are found in the registry (`HKLM\SOFTWARE\Siemens\Automation\Openness\<ver>\PublicAPI`) or in `C:\Program Files\Siemens\Automation\Portal V*\PublicAPI`.

### The bridge stays responsive
TIA work runs on its own thread, so Claude Desktop's checks are always answered at once and it no longer restarts the bridge while TIA Portal is busy. A tool call that takes longer than 40 s answers *"continues in the background"* and keeps running. `tia_status` with `wait_seconds` shows the progress and returns the result. Other TIA calls during that time get a clear *"still busy"* answer. A write that runs on says that the project may be partly changed until it ends (the backups of `tia_list_backups` show what it was); after 5 minutes `tia_status` says the call looks stuck, the last step it reached, and to look in TIA Portal for a window waiting for an answer.

### TIA Portal started by the bridge
When no TIA Portal is running, the bridge starts it through Windows Explorer, like a double-click on the project file, and then attaches. That TIA Portal is not tied to the bridge: it keeps running if Claude Desktop restarts. `tia_connect mode=start with_ui=false` is the only case that still starts a hidden TIA Portal inside the bridge, and that one closes with it.

### Protected projects
- When TIA Portal opens the project itself, TIA's own Log on box appears.
- When the bridge opens it inside a running TIA Portal, the bridge's **Log on** window appears. It has the same fields as TIA's: *Local user* or *Global user (UMC)*, user name and password.
  - The window stays on top, flashes in the taskbar, and closes as *Cancel* after 10 minutes without an answer.
  - A wrong password brings it back with TIA Portal's message (3 attempts). The user name is remembered per project.
  - The bridge supports both Openness ways of passing the credentials (UMAC delegate and the `Authentication` event).

---

## Reference

### Options

| Option | Env variable | Meaning |
|---|---|---|
| `--tia-version <n>` | `TIA_MCP_VERSION` | Force a TIA Portal version (17, 18, 19, 20, 21, …) |
| `--openness-dll <path>` | `TIA_MCP_OPENNESS_DLL` | Use a specific `Siemens.Engineering.dll` |
| `--read-only` | `TIA_MCP_READ_ONLY=1` | Hide every tool that changes the project |
| `--log <file>` | `TIA_MCP_LOG` | Also write the log to a file |
| | `TIA_MCP_REVIEW=1` | Review mode: changes wait in the app until they are applied |
| | `TIA_MCP_CALL_TIMEOUT` | Seconds before a long call continues in the background (default 40) |
| | `TIA_MCP_THEME` | `light`, `dark` or `system` for the app windows |
| `--check` | | Print diagnostics and exit |
| `--app [file.xml …]` | | Open the app (same as double-clicking); XML files open as tabs |
| `--setup` | | Open the setup window |
| `--dashboard [--tab activity\|backups\|log]` | | Open the dashboard |
| `--install` / `--uninstall` | | Install or remove without a window (IT deployment) |
| `--build-mcpb <file>` | | Pack the program as a Claude Desktop extension |
| `--render-block <xml> <png>` | | Draw an exported block as a PNG |

The two safety switches are off only when empty or `0`, `false`, `no`, `off`; any other value turns them on, also a
placeholder another MCP client left unfilled. `tia_status` says whether each is on and why (`read_only_because`,
`review_mode_because`) and lists such a value under `problems`.

### Manual configuration
Instead of the setup or the extension:

Claude Desktop: in `%APPDATA%\Claude\claude_desktop_config.json` (ignored by the Microsoft Store version; use the extension there):
```json
{
  "mcpServers": {
    "tia-portal": {
      "command": "C:\\Tools\\TiaMcpBridge\\TiaMcpBridge.exe",
      "args": ["--log", "C:\\Tools\\TiaMcpBridge\\bridge.log"]
    }
  }
}
```

Claude Code:
```
claude mcp add --scope user tia-portal -- C:\Tools\TiaMcpBridge\TiaMcpBridge.exe
```

### Where files are
| What | Claude Desktop extension | Otherwise |
|---|---|---|
| Log, activity, change log, backups, saved logons, pending changes, cross-reference cache | `%LOCALAPPDATA%\TiaMcpBridge` | `%LOCALAPPDATA%\TiaMcpBridge` |
| Installed program | inside the extension (`%LOCALAPPDATA%\Claude-Data\claude_<id>\Claude Extensions\…` for the Microsoft Store version) | `%LOCALAPPDATA%\Programs\TiaMcpBridge` |

How big they get: the log (`bridge.log`, written only with `--log`) and the activity list start a new file at 5 MB, the change
log at 2 MB, and each keeps one old file (`.1`), so together they stay under about 25 MB. The cross-reference cache is
one file per project and PLC in `xref\<project>\<PLC>.json`, as big as that PLC's program needs: measured 17 MB for a PLC of
500 blocks and 1000 devices (938 objects), 4 to 9 KB for test projects of a few blocks and one tag table. The cache of a project not searched for 60 days is deleted at the
first search for references after the bridge starts; the next search there builds it again (about a minute for the big PLC). To free the space sooner, delete the project's folder
under `xref`. A finished pending change (discarded, or applied and saved) moves to `staging\done` and is deleted 30 days after it finished; pending and failed ones stay until someone
applies or discards them. Backups are kept until you delete them (*Safety* says how). Measured on the test PC after two weeks of
unattended tests on seven project copies: 147 MB of cross-reference caches, 20 MB of finished changes, 15 MB of backups.

So the extension, Claude Code and the TIA MCP Bridge app share one review mode and one list of pending changes. Older Microsoft Store versions of Claude Desktop ran the extension inside the app's container, and Windows redirected its files to `%LOCALAPPDATA%\Packages\Claude_<id>\LocalCache\Local\TiaMcpBridge`; version 18.35363 (December 2026) no longer does. The dashboard and the setup's *Forget saved logons* look in both places.

### Without administrator rights
| Step | Needs an administrator? |
|---|---|
| The setup window, *Install / Update*, *Uninstall*, the Start menu app | No: they write only to `%LOCALAPPDATA%`, your Start menu and your Claude configuration. |
| The Claude Desktop extension | No: Claude Desktop installs it for your user. |
| Joining `Siemens TIA Openness` | Yes, once. *Fix* in the setup window asks for an administrator's password. If Windows refuses, the setup says whom to ask and gives the command: `net localgroup "Siemens TIA Openness" "<DOMAIN\user>" /add`. |
| *Yes to all* in TIA Portal's *Openness access* window | TIA Portal keeps that answer under `HKLM\SOFTWARE\Siemens\Automation\Openness`. On the test PC only the Windows user who installed TIA Portal and the administrators may write there, so another standard user may be asked again each time. *Yes* still works for that session. Answer the window, *Yes* or *No*. Closing it with its X, or stopping the program while it is still open, wrote no entry on V20 or V21, and the next start was asked again. Left unanswered, it lets nothing in: on 2026-12-10 a program waited 15 minutes on V20 and 60 minutes on V21 without its wait ending, and no entry was written; the window stayed open after the program was stopped, and the program was asked again the next time. On 2026-12-04 V20 ended such a wait after about 20 minutes with "The operation has timed out".   |

Not yet tried as a real standard user: this comes from the code and from the permissions on the test PC.

### A program allowed by mistake

*Yes to all* in TIA Portal's *Openness access* window allows one exact program file for good: its path and its contents
(*Yes* allows it only until TIA Portal is closed).
A program that is rebuilt, updated, copied or moved is asked about again, and an entry for a file that has changed
since lets nothing in.

TIA Portal keeps these entries under `HKLM\SOFTWARE\Siemens\Automation\Openness`: `20.0\Whitelist` for V20,
`AllowList` for V21. To see them (no administrator needed):

```powershell
Get-ChildItem 'HKLM:\SOFTWARE\Siemens\Automation\Openness' -Recurse | Where-Object PSChildName -match '^Entry' |
  ForEach-Object { Get-ItemProperty $_.PSPath } | Select-Object Path, DateModified
```

To take one program's entries away, in PowerShell started as administrator, with the program's full path:

```powershell
$exe = 'C:\full\path\to\Program.exe'
Get-ChildItem 'HKLM:\SOFTWARE\Siemens\Automation\Openness' -Recurse |
  Where-Object { $_.PSChildName -match '^Entry' -and (Get-ItemProperty $_.PSPath).Path -eq $exe } | Remove-Item
```

Add `-WhatIf` after `Remove-Item` first to see what it would remove. The next time that program connects, TIA Portal
asks again.

---

## Troubleshooting

| Symptom | Fix |
|---|---|
| The TIA tools don't appear in Claude Desktop | Microsoft Store version: install the **extension** (`.mcpb`), see [Install](#2-install). Then check *Settings → Extensions*. |
| `No TIA Portal Openness installation … found` | Re-run the TIA Portal setup and add the *TIA Openness* option, or pass `--openness-dll`. |
| Access denied / security exception on connect | Your user must be in `Siemens TIA Openness` (adding it needs an administrator), then log off and on. `tia_status` says whether you are in it. |
| Claude answers as an older version would, or a new option is missing | An old bridge may still be registered next to the new one: see *Which bridge answers?* under [Install](#2-install). |
| *There is no room left on the disk …* | The disk with the backups (or with Windows' temporary files) is full, so nothing was changed: the bridge never replaces a block without its backup. Free some space and ask again. See [Where files are](#where-files-are). |
| Connect hangs | Look in TIA Portal for the Openness access prompt and click *Yes*. It may be behind other windows: TIA Portal's button in the taskbar flashes, and Claude says so within seconds (`tia_status` names any TIA Portal window that waits for an answer). It appears again after each update. |
| `No running TIA Portal V19 was found`, but one is running | The bridge uses another version (the message names the one that runs). Set the version (setup, extension settings or `--tia-version`) and restart Claude, or close and reopen the app window. See [Every TIA Portal version](#every-tia-portal-version). |
| Protected project: no Log on window | Update to v0.7.1 or later. Look for the flashing taskbar entry. Alternatively, open the project in TIA Portal, log on there, then ask Claude to connect. |
| Claude says the bridge stopped answering while opening a project | Update to v0.7.0 or later (long actions continue in the background). |
| `TIA Portal Vxx Openness does not offer something the bridge needs for this` | That operation doesn't exist in this version's API: do the step in TIA Portal. Please report it with the log; the end of the message names what is missing. |

Send the end of `bridge.log` (see [Where files are](#where-files-are)) together with any problem report. If Claude reports *"Connection closed"*, the log tells why: `stdin closed` means Claude Desktop restarted the bridge (for example because an extension was installed while Claude was working), `FATAL` means a crash with its cause. Claude Desktop's own log of the bridge is `mcp-server-TIA Portal (Openness).log` in `%LOCALAPPDATA%\Packages\Claude_<id>\LocalCache\Roaming\Claude\logs` (Microsoft Store version) or `%APPDATA%\Claude\logs`.

---

## What's new

| Version | Changes |
|---|---|
| **0.15.0-rc.3** | Third release candidate. **Safety:** Claude can no longer change a tag or constant that the safety program uses, the PROFIsafe modules of a PN/PN coupler count as fail-safe, and reading never compiles a safety block. **New:** lists of the hardware and the PROFINET ports, a *Ports* drawing in the app, adding a standard module, changing a few lines of an SCL block, user constants, comments in several languages, project archives. **Offline:** a change history of your exports and more checks. What is still used is no longer deleted by mistake. See [CHANGELOG.md](CHANGELOG.md) |
| **0.15.0-rc.2** | Second release candidate. **Safer writing:** a tool that changes the project refuses an argument it does not know, and you are told before an import loses texts in another language. **Offline:** a short compare table to paste into a ticket, and *Worth a look* as a short list with fixed safety interlocks first (`offline_check what=interlocks`). **The app** can be used with the keyboard and at 125 % to 200 % Windows scaling. Many answers that were wrong or incomplete on real projects are right now. See [CHANGELOG.md](CHANGELOG.md) |
| **0.15.0-rc.1** | Release candidate. **Offline mode:** seven read-only tools that read, search and compare a folder TIA Portal exported, without TIA Portal, and an export tree and two-folder compare in the app. **TIA Portal V21** next to V20. About a hundred fixes from a week of testing on real V20 and V21 projects, among them a 1000-device project with a safety program: clearer refusals that say what to do next, every replace backed up first, safer behaviour with two bridges at once and after an update. See [CHANGELOG.md](CHANGELOG.md) |
| **0.14.2** | More unattended testing on TIA Portal V20, now with the project's safety program: every write tool refuses safety (F) blocks and tags on fail-safe I/O, and refuses when it cannot tell ("could not be checked") instead of letting the change through; `tia_write_tags` and tag-table imports refuse tags TIA Portal stores but rejects at the first use (an Int at `%M1.3`, a Bool without address, an LReal at `%MB520`) and names that exist in another table, and then write nothing; `tia_find_references` lists operands used as array indexes and the pointer of an STL indirect address as reads, and `#name` finds only locals; copies staged in a row get different block numbers; a big GRAPH block is read as its steps and transitions instead of 250 KB of XML; clearer answers for UDT and DB type changes |
| 0.14.1 | From a day of unattended testing on a real TIA Portal V20: `tia_close_project` no longer discards unsaved changes unless `save=false` is given; a block number that is already taken is refused (TIA Portal imported a second FB 48 silently), also for new blocks waiting in review mode; applying a pending source compiles it; a block that no longer compiles is backed up and can be repaired with `tia_edit_networks` (from the XML the bridge imported last); `tia_add_call` declares a missing multi-instance; `tia_create_block` writes `retain` on FB inputs/outputs and refuses start values TIA Portal does not accept; data type typos and unquoted UDTs are reported at once; big blocks and compiles with hundreds of identical errors no longer flood the answer; clearer messages for know-how protected blocks, keyword member names, a TIA Portal that crashed and its unanswered "Openness access" window; parallel calls wait instead of answering "busy"; TIA Portal's own background process is no longer listed as a second TIA Portal |
| 0.14.0 | New `tia_create_block`: a new LAD/FBD FC or FB with its interface and one empty network, in the format of the project's own exports (the first `tia_add_call` fills that network) – new LAD/FBD logic without any hand-written SimaticML. `tia_add_call` takes array elements (`"DB".values[3]`, `#list[#i]`). `tia_read_block` lists the retentive members of DBs and FBs |
| 0.13.1 | `tia_add_call`: titles and comments in all project languages; also into a block that is itself still a pending change. "Apply all" follows the dependencies (a new FB before the network calling it). Imported XML is checked when it is staged and gets the `<Namespace />` TIA Portal V20 needs. `tia_status` shows the project open in each running TIA Portal, with its file dates |
| 0.13.0 | New `tia_add_call`: adds a LAD/FBD network that calls an FB or FC, built by the bridge from the called block's interface (no hand-written SimaticML), creates a missing instance DB, works with an FB that is still a pending change |
| 0.12.8 | From the first real task in review mode: a pending change that uses a block another pending change creates waits for it (and says so); network edits are listed as "+1 network (35)" instead of "replaces the existing one"; the project info shows the file's folder and when it was saved (tells a copy from the original); cross-references always name the PLC |
| 0.12.7 | Fix: `moved_to.folder` names the folder again (was an empty list in 0.12.6); `tia_list_blocks` leaves out empty keys; tool descriptions mention `include_folders` |
| 0.12.6 | `tia_restore_backup` compiles the restored block and returns the result; a broken block restored into the root is moved back into its original folder by the next `tia_write_source` that compiles (no `folder` needed); `tia_list_blocks` option `include_folders=false` for short lookups |
| 0.12.5 | `tia_list_blocks` lists only the folders that match the filters (name and folder); `tia_restore_backup` says where the block went (`restored_to`) |
| 0.12.4 | `tia_list_blocks` lists every folder (empty ones too) with its block count, and a folder that does not exist is an error; replacing or re-importing a block that does not compile backs it up as source instead of skipping the backup; a restored broken block explains why it is in the root |
| 0.12.3 | `tia_write_source` with `folder` creates the folder first and also moves a replaced block that is elsewhere (a block with compile errors is moved once it compiles); blocks that compiled are no longer reported as inconsistent; broken blocks can be deleted (backed up as SCL source, restorable; without any backup only with `allow_without_backup` and your consent); moving a block can no longer lose it |
| 0.12.2 | **Fix: `tia_write_source` no longer stops the bridge** when the SCL source contains a `//` comment (the cause of the "Connection closed" errors since 0.7.0) |
| 0.12.1 | `tia_write_source`: new blocks into a folder and with a chosen number; compiles only the blocks it wrote (whole PLC with `compile_all`) |
| 0.12.0 | Fixes from the full test on a real project: a closed TIA Portal is released automatically, status lists only real TIA Portals, block counts per type and language, delete tag tables and empty folders, Claude can discard its own proposals |
| 0.11.1 | `tia_copy_block` (copies big blocks inside the bridge); new blocks are compiled automatically when they must be read; overview shows up to 40 operands; an applied change can no longer be marked discarded |
| 0.11.0 | Big blocks: read and change single networks (`tia_read_networks`, `tia_edit_networks`); compare ignores renumbered networks and stays fast for big blocks |
| 0.10.1 | See the changed point before applying: review opens at the first change, changed contacts/boxes/wires drawn in amber, pending blocks show the proposal in the block itself |
| 0.10.0 | Review mode: Claude's changes wait in the app as pending changes; compare and apply them to TIA Portal yourself |
| 0.9.1 | Crashes are written to the log with their cause; low-level Openness errors no longer stop the bridge |
| 0.9.0 | What Claude changed: marks in the project tree, changed networks and operands highlighted, compare with before side by side, "Changes by Claude" list |
| 0.8.0 | GRAPH single step view with navigation pane, like TIA Portal |
| 0.7.1 | Log on window visible on top (it was created hidden); closes after 10 min; parallel calls wait |
| 0.7.0 | Bridge stays responsive (background calls, `tia_status wait_seconds`); TIA Portal starts as its own program and survives restarts |
| 0.6.0 | Log on to protected projects; recently used projects; saved logons |
| 0.5.0 | Modern design, light and dark theme |
| 0.4.0 | GRAPH viewer, STL cross-references |
| 0.3.x | Search and cross-references, click an operand to find its uses |
| 0.2.x | App with project tree, LAD/FBD diagrams, folding networks, interface bar |
| 0.1.x | Bridge, setup, Claude Desktop extension, safeguard, automatic backups, dashboard |

---

## Development

### Building
Needs the .NET 8 SDK or newer. It builds on Windows, Linux or macOS; no Siemens DLL is needed.

```powershell
.\build.ps1            # runs the tests, publishes dist\TiaMcpBridge and dist\TiaMcpBridge.zip
```
or by hand:
```
dotnet test tests/TiaMcpBridge.Tests
dotnet publish src/TiaMcpBridge -c Release -f net48 -o dist/TiaMcpBridge
```

**Tests:**
- The viewer is tested against real TIA Portal V21 exports in `tests/TiaMcpBridge.Tests/Fixtures/SimaticML` (MIT, from [simaticml-decoder](https://github.com/Czarnak/simaticml-decoder)).
- Everything else runs against `tests/FakeOpenness`, an in-memory stand-in with the Openness type and member names. It covers the MCP protocol, every tool, protected projects, background calls and the separate TIA Portal start.
- These tests **do not replace testing against a real TIA Portal**.

### Releasing
1. Create a tag `vX.Y.Z` on `main`, for example in GitHub Desktop: *History* → right-click the commit → *Create Tag…* → *Push origin*.
2. The GitHub Actions build then runs the tests, builds the zip and the `.mcpb` (checked against the official MCPB schema), and attaches both to the release for that tag.
   A build can also be started by hand (*Actions* → *build* → *Run workflow*).
3. A tag with a suffix, such as `v1.2.0-rc.1`, becomes a **pre-release** by itself; `v1.2.0` becomes a normal release. Edit the release to add the notes.

### Project layout
```
src/TiaMcpBridge/
  Program.cs               command line, stdio setup
  Log.cs                   log to stderr and the log file
  Mcp/McpServer.cs         MCP (JSON-RPC 2.0 over stdio), TIA thread, background calls
  Mcp/Tool.cs              tool definitions, schemas, argument parsing
  Mcp/ActivityJournal.cs   activity.jsonl for the dashboard
  Tools/ToolCatalog.cs     the tools Claude sees (names, descriptions, handlers)
  Tools/Diagnostics.cs     tia_status / --check
  Tia/OpennessLocator.cs   finds installed TIA Portal versions and Portal.exe
  Tia/OpennessRuntime.cs   loads Siemens.Engineering.dll, assembly resolving
  Tia/Late.cs              reflection layer (version independence)
  Tia/TiaSession.cs        attach / start TIA Portal as its own program, projects, PLCs
  Tia/ProjectLogon.cs      protected projects (UMAC delegate / Authentication event), saved logons
  Tia/PlcOps.cs            blocks, sources, compile, tags, XML, safeguard
  Tia/Backups.cs           XML backups before blocks are replaced or deleted
  Tia/BackupCleanup.cs     which old backups may go (the dashboard's clean-up button)
  Tia/ChangeLog.cs         changes.jsonl: which blocks Claude created, changed, deleted, restored
  Tia/Staging.cs           review mode: pending changes, apply / discard
  Tia/NetworkEdit.cs       big blocks: read single networks, merge changed networks into the block
  Tia/ModulePlug.cs        tia_add_module: a standard module into a free slot of a station
  Tia/NetworkSettings.cs   tia_set_network: IP address, mask and PROFINET name, with the checks TIA Portal does not make
  Tia/IoSystems.cs         tia_set_io_system: a device into an IO system, to another controller, or out
  Tia/PortSettings.cs      tia_set_port: one setting of a port, or its partner in the topology
  Tia/SourceEdit.cs        tia_edit_source: a few lines of an SCL block, looked up in the source as it is now
  Tia/CallNetwork.cs       tia_add_call: a network calling an FB/FC, built from its interface
  Tia/NewBlock.cs          tia_create_block: a new LAD/FBD block in the project's own export format
  Tia/FolderPath.cs        folder paths: a slash inside a folder's name is written %2F
  Tia/OtherLanguages.cs    puts a replaced block's comments in the other languages back where they surely fit
  Tia/TagConstants.cs      a tag table's user constants: checks before one is written, and the safety program's guard
  Tia/ProjectArchive.cs    project archives (.zap): what is checked before one is unpacked
  Tia/Safety.cs            safety program guard: F blocks, F-runtime group blocks, fail-safe I/O tags
  Tia/OpennessPrompt.cs    TIA Portal windows that wait for an answer (Openness access, Log on, ...)
  Tia/XrefIndex.cs         cross-reference index, cached per project and PLC
  Setup/SetupCore.cs       install, Claude config, Start Menu, checks, settings
  Setup/SetupForm.cs       setup window
  Setup/DashboardForm.cs   dashboard (activity, backups, log)
  Setup/McpbBuilder.cs     packs the Claude Desktop extension (.mcpb)
  Setup/WinFormsHost.cs    starts the windows (DPI, theme, error handling)
  App/AppForm.cs           the app window
  App/AppControls.cs       diagram canvas, block view, code view, TIA worker thread
  App/GraphPane.cs         GRAPH single step view with navigation
  App/ChangeTracking.cs    change marks, Changes list, compare view
  App/PendingChanges.cs    review of pending changes (now vs. proposed), Apply / Discard bar
  App/LogonDialog.cs       Log on window, Open project with recently used
  App/ProjectTree.cs       project structure for the tree
  App/Theme.cs             light/dark palettes, theme switching, line icons
  App/ModernControls.cs    header bar, flat buttons, tabs, search box, status pill, tree
  Viewer/BlockModel.cs     SimaticML parser (interface, LAD/FBD, SCL, STL, GRAPH)
  Viewer/BlockView.cs      a parsed block with its layout, ready to draw
  Viewer/DiagramLayout.cs  LAD (series-parallel rungs) and FBD layout
  Viewer/GraphLayout.cs    GRAPH chart, navigation chart, single step view
  Viewer/DiagramPainter.cs GDI+ drawing (and --render-block)
  Viewer/CrossReference.cs operand uses (read/write) in LAD/FBD, SCL, STL, GRAPH
  Viewer/BlockDiff.cs      compare two versions: networks, GRAPH elements, interface, code lines
  Mcpb/manifest.json       extension manifest template
tests/
  FakeOpenness/            fake Siemens.Engineering.dll for tests
  TiaMcpBridge.Tests/      xUnit tests
```

---

## Roadmap

**Now:** release candidate 0.15.0-rc.3, and the features being built next:
- **Hardware:** lists, standard modules, IP addresses, device names, the IO system, an I/O list for Excel and what changed in the hardware since last time are in.
- **Ports:** the list, the checks, the drawing, changing settings and the map of the network are in; next come exact drawings for more device types.
- **Small changes in LAD and FBD:** one operand, constant or condition, without writing the network anew.

There is no fixed goal such as a 1.0: a new version comes when enough useful work is finished and tested.

**Planned, not fixed to a version:**
- **Testing with PLCSIM Advanced:** read and write values of a simulated PLC, step through scans, download, and run
  test sequences that Claude writes, with a pass or fail report. Only ever a simulated PLC; a real PLC is refused.
- GRAPH: add and remove branches and jumps.
- Library types and versions; HMI (WinCC Unified).

---

## Privacy

What the program sends and stores: [Privacy policy](docs/PRIVACY.md).

## License

MIT, see [LICENSE](LICENSE). The test fixtures in `tests/TiaMcpBridge.Tests/Fixtures/SimaticML` come from
[simaticml-decoder](https://github.com/Czarnak/simaticml-decoder) under its own MIT licence (see the file there).
