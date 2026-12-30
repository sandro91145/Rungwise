# Daily use

Your everyday work with the bridge finds what tests do not. This page
says what to try, what counts as serious, and how to report a problem so the next session can act on it.

## Before you start

- Install the release candidate (the `.mcpb` in Claude Desktop, or the setup), then ask Claude for `tia_status`: its
  `bridge_version` should be the version you installed.
- Switch **Review: on** in the app header, or *Review changes first* in the extension settings. Claude's changes then
  wait in the app until you apply them, so nothing reaches TIA Portal without your click.
- Work on your real projects as you normally would, but keep TIA Portal's own habit: save when *you* decide to. The
  bridge never saves unless asked.

## What to try

Use it for the everyday tasks the bridge is for, on your own projects, in V20 and in V21 if you have both:

- **Reading:** "what does FB X do", "where is tag Y written" (`tia_find_references`), "which blocks use UDT Z",
  "list the blocks in folder W". The first search for references in a project takes about a minute.
- **New logic:** a new SCL FC or FB with its interface; a new LAD/FBD block with `tia_create_block`, then calls added
  with `tia_add_call`; a DB or a UDT.
- **Changes to existing blocks:** one operand or constant exchanged, one contact inverted, one condition added or taken out in LAD/FBD ("use the other sensor in network 7", "the motor may only start when the guard is closed"; the answer shows the condition before and after), a network added or changed in a big LAD/FBD block or a step or transition of a GRAPH block changed, or one step with its transition added or taken out ("put a step for the cylinder after step 7"; not at a branch or jump), title, comment, author, family and version of a block ("write into the block's comment what we changed today and set version 1.3"; Claude offers it, but never does it unasked) (`tia_edit_networks`), an SCL block
  extended or a few of its lines changed (`tia_edit_source`; the rest stays to the letter). Look at the compare in the app before you apply.
- **Tags:** new tags in a table, an address changed (the table is backed up first), a tag table created. User constants
  too: for a new value the answer names the blocks that use the constant. Comments can be written in several languages at once.
- **Undo:** restore a block or a tag table from a backup (*Activity & backups → Backups → Restore…*).
- **Deleting:** a block or tag table you no longer need. As long as something still uses it, nothing is deleted and
  the answer names who uses it; if you want it gone anyway, say so. To know this, the bridge brings its
  cross-reference index up to date first: on a project of 500 blocks and 1000 devices that took 7 s in a bridge that
  had listed them before, 37 s in a new one, and about a minute the very first time. What it cannot read (know-how
  protected blocks, HMI) it says.
- **Compiling:** `tia_compile` after a bigger change; give Claude the errors to fix.
- **Offline:** an export folder of a PLC (TIA Portal's Version Control Interface), read without TIA Portal: "open the
  export in C:\Exports\Line A", "where is tag Y used there", "compare it with last month's export" (`offline_open`,
  `offline_find_references`, `offline_compare`; "how are the instances of X set" with `offline_instances`; "is any output written twice", "what is never used" and "show the timers and limits" and "check the GRAPH sequences" and "why is this output off?" and "show the call tree" and "sum up the safety program" with `offline_check`, or "run every check" (`what=all`) for one short answer; see `docs/OFFLINE-MODE.md`).
- **Opening and switching:** open projects through Claude (protected ones too: log on in TIA Portal's window, never in
  the chat), close and reopen Claude Desktop, leave it running overnight.

Tell Claude in your own words what you want, as you would tell a colleague. The bridge should do the rest or say clearly
why it cannot.

## When a change fails

A failed change says what it did to your project; the README's
[When a change fails](../README.md#when-a-change-fails) has the full table. In short:

- **"Nothing was changed"** or **"'X' was not changed"**: nothing to check. Let Claude try again.
- **"Part of it may be staged"** (review mode): TIA Portal is as it was. Look under **Pending changes** for a leftover,
  and discard it if you do not want it.
- **"TIA Portal may have changed part of it: check 'X'"**: before you save, open each block it names in the app and click
  **Compare with before**. If it is not what you want, restore it (*Activity & backups → Backups → Restore…*).

It is a serious bug when the answer is wrong: it says nothing was changed, but a block is different.

## If you only review (read-only on)

You can start the two weeks with **Read-only mode** on (Claude Desktop → Settings → Extensions → TIA Portal, then
restart Claude Desktop). Claude then only reads; the README's *Review only* lists the 20 tools it gets.

**Check first:** ask Claude for `tia_status`. It should say `read_only: true` and why. With review mode on as well it
adds that review mode has no effect. The app's header button reads *Read-only*.

**What to try:**

- **Find your way:** "list the blocks in folder W", "which blocks are not compiled", "what PLCs are in this project"
  (`tia_list_blocks`, `tia_list_plcs`, `tia_project_info`).
- **Read:** "what does FB X do", "explain network 12 of OB1" (`tia_read_block`; in big blocks `tia_read_networks`),
  "show me the tags in table T with their addresses" (`tia_list_tags`), "export FB X as XML" (`tia_export_xml`).
- **Where is it used:** "where is tag Y written", "which blocks call FB X", "where is UDT Z used"
  (`tia_find_references`). The first search in a project takes about a minute. Compare a few answers with TIA Portal's
  own cross-reference list (*Tools → Cross-references*).
- **Compare a block with a backup:** Claude can list the backups (`tia_list_backups`) but not read them. Open
  *Activity & backups → Backups*, select the backup and click **View** to see it as a diagram, and open the same block
  in the app to see it as it is now.
- **Ask for a change anyway:** Claude should say that the bridge is read-only and describe the change for you to make
  in TIA Portal, without trying to write.
- **Open and switch projects:** protected ones too (log on in TIA Portal's window, never in the chat).

**What counts as a serious bug** when you only review (it stops the two weeks):

- **Anything changed:** a block, tag, table or setting in TIA Portal differs after a session that only read, or the
  project asks to be saved when you close it although nobody compiled or edited it (Claude cannot compile with read-only
  on; for a project that Claude opened itself on V20 see the README, *"Save changes?"*).
- **A write offered or done:** Claude is offered a tool that writes, the app applies a pending change, or the dashboard
  restores a backup.
- **A wrong answer you would rely on:** a use that TIA Portal's own cross-reference list shows but
  `tia_find_references` does not, code or an interface that differs from what TIA Portal's editor shows, a tag with the
  wrong address.
- **A hang that needs TIA Portal killed**, as above.

**How to report it:** as below, and add what Claude answered next to what TIA Portal shows (a screenshot of TIA
Portal's cross-reference list or editor).

## At the machine without TIA Portal: what changed since last week?

For a technician with a PC and the exported files. TIA Portal is needed once, by whoever makes the export; everything after
that works without it. Nothing here changes the PLC, the project or the export.

1. **Export the PLC** (in TIA Portal, by someone who has the project). Two ways:
   - **The whole PLC, with TIA Portal's version control interface.** In the project tree open *Version control interface* and
     double-click *Add new workspace*. Double-click the new workspace, click *Configure workspace* in its toolbar, choose an
     empty folder and *OK*. Then drag the PLC's blocks from the project side onto the workspace side, and do the same for the
     PLC data types and for the PLC tags (TIA Portal does not take tag tables and blocks in one go). Next time, set the
     changed objects to *Export changes to workspace* and click *Synchronize*.
   - **Single blocks, through Claude** with the project open: "export Conveyor_Ctrl as XML and save it in C:\Exports\Line_A"
     (Claude needs a way to save files). Good for one block, slow for a whole PLC.
2. **Keep one folder per date.** Copy the exported folder to a name with the date, e.g. `C:\Exports\Line_A_2026-12-11` and
   `C:\Exports\Line_A_2026-12-18`. The next *Synchronize* overwrites the workspace folder, and then there is nothing to
   compare with.
3. **Open it.** In the TIA MCP Bridge app: the button *Open an export folder*, then pick the dated folder (not the folder
   above it). On the left is the PLC as TIA Portal shows it, on the right what is worth a look, one line per kind with its
   number: a click (or Enter) opens it, with why it matters and every finding; a double-click opens the block at that network. Or ask Claude: "open the export in C:\Exports\Line_A_2026-12-18".
4. **Compare with last week.** In the app: the button *Compare two export folders*, first the older folder, then the newer
   one; the list names each change, and a double-click shows the block side by side. Or ask Claude: "compare C:\Exports\Line_A_2026-12-11 with
   C:\Exports\Line_A_2026-12-18, briefly".
5. **Read the answer from the top.**
   - If it starts with **INCOMPLETE**, one export lacks a block or data type that its code names: it was not exported
     along (add it to the workspace and *Synchronize* again), or it was deleted in the project and is still named. Until
     then something can look unused or removed only because it is missing from that folder.
   - *Safety program* comes next: "not changed", or "CHANGED" with the blocks. If it changed and nobody planned that, stop
     here and ask the person responsible for safety. An export holds no safety signature, nor the F-I/O DBs and the F-instructions' instance DBs
     (TIA Portal keeps them under *System blocks*): compare the signature in TIA
     Portal too (*Safety Administration*).
   - Then the logic: what was added, removed or switched, with the network. "Left" is the older export, "right" the newer.
   - Then values: timers, limits and start values, before → after. A DB's start value is not the value in the running PLC.
   - Comments and titles last: they do not change what the machine does.
   - If it says the exports look like two different PLCs, you most likely picked the wrong folder.
6. **Paste it into the ticket.** Ask Claude: "give me that compare as a table for a ticket". Copy the heading and the table
   as they are shown; they paste as a real table. On top are the PLC and the dates of both exports (and the folders, if the
   dates are the same), then how many changes there are and one line on the safety program, then the table: what changed, in
   which block and network, before → after. If the safety program changed or an export is incomplete, that stands first and in
   full. A line *Meaning* is Claude's, and only there when a comment in the export says what a value stands for; check it. The
   last line names what no export holds. The table holds block and tag names of your plant, so paste it only where those may go.

What an export never shows: live values, the hardware configuration, the HMI, and changes made online that were not
uploaded into the project.

## Reviewing an export, step by step

When a new export of a PLC arrives (for example after a commissioning week), ask Claude in this order. Nothing here needs
TIA Portal; nothing is changed. The names below are made up: use your own.

1. **Open it:** "open the export in C:\Exports\Line_A_2026-12". A good answer names the PLCs in it, the TIA Portal version,
   counts per kind (blocks, DBs, data types, tag tables) and, under `not_read`, the HMI and hardware files it skipped. (`offline_open`)
   Files it could not read are named one by one; the rest still works.
2. **Every check at once:** "run every check on it". A good answer fits on one screen (about 40 lines), most important
   first: safety blocks with a fixed interlock, other fixed interlocks, outputs written in more than one place, GRAPH steps or
   transitions that cannot work, timers and limits as counts, and what is never used last. Each part ends with "and N more" and the call that lists all of it. (`offline_check`, `what=all`)
3. **Look closer at what stands out:** "list all outputs written twice", then for one of them "why is Conveyor_Run off?".
   A good trace says in words which network writes it and what must be true ("on when "Door_Closed" AND NOT "Fault""),
   and where each condition comes from, 3 levels back: an input with its address, a value set inside an FB with where it
   is called, a memory bit no block writes. It never shows a live value: the export has none, so check the conditions
   online in TIA Portal. (`what=written_twice`, then `what=why_off`)
   For a sequence that stands still: *"What does step 12 of Station_10 wait for?"* (`what=why_off`, `operand=Station_10#S12`)
4. **Compare with the last export:** "compare it with C:\Exports\Line_A_2026-11, briefly". A good answer has at most 30
   lines: safety changes first, then logic, timers and start values, structure, comments last; a translated comment is
   not a code change. Then "what changed in Conveyor_Ctrl" shows that block's networks before and after. (`offline_compare`, `brief=true`)
5. **The safety program:** "sum up the safety program". The answer always starts with "For review only; the bridge never
   changes safety blocks": what the safety program calls, its e-stop, acknowledge, muting and two-hand boxes with the
   tags on their pins, and where each acknowledgement comes from (an input, a block, or nowhere in the program). (`what=safety`)
6. **Two lines side by side (if you have mirror PLCs):** "show the timers and limits of PLC_Line_A next to PLC_Line_B"
   and "where is Start_Button used, on both lines". The ones that differ come first. (`what=timers_and_limits` and `offline_find_references`, each with `other_plc`)
   To compare all their blocks: export the project (both PLCs into one folder), then ask "compare PLC_Line_A with PLC_Line_B",
   or in the app press *Compare two export folders* and pick that same folder twice. With TIA Portal open and no export, ask
   Claude to read the block in both PLCs and say what differs.

**Worth reporting:** a check that names a block, tag or network the export does not have; a trace or compare that says
"(open)" or "?" where TIA Portal shows a tag; a comment-only change listed as logic; a check that takes more than about
10 seconds after the first one. Add what TIA Portal shows next to what Claude answered.

## What counts as a serious bug

Any of these stops the two weeks until it is fixed:

- **A wrong write:** something in TIA Portal changed that you did not apply, or differs from what the app showed you
  before you applied it.
- **A write past a guard:** a fail-safe (F) block, a tag on fail-safe I/O, a library type instance changed, a LAD/FBD/STL/GRAPH
  block rewritten as SCL without your OK, or anything changed in read-only mode.
- **Lost work:** a block, tag or table gone or changed with no backup to restore it from, or a backup that does not
  restore.
- **A hang that needs TIA Portal killed:** TIA Portal or the bridge stops answering, and only ending TIA Portal in Task
  Manager helps.

Everything else is worth reporting too: a confusing message, a refusal that should not have happened, a slow answer, a
wrong drawing in the app. These do not restart the two weeks.

## How to report a problem

1. **Note the date and time** as soon as you see it, and what you asked Claude, word for word if you can.
2. **Leave everything as it is** if you can: do not save the project, do not discard the pending change, do not close
   TIA Portal. If you must go on, say so in the report.
3. **Collect the files** from `%LOCALAPPDATA%\TiaMcpBridge` (paste that into the Explorer address bar):

   | File | What it holds |
   |---|---|
   | `bridge.log` (and `bridge.log.1` if there is one) | Everything each bridge did, one line each: time, `#<process id>`, message. A crash shows as `FATAL` with its cause. |
   | `activity.jsonl` | Every tool call: date and time (`time`), tool, arguments, whether it worked (`ok`, `summary`), duration in ms (`ms`), process id (`pid`). |
   | `changes.jsonl` | Every change Claude made in TIA Portal, with the backup taken before it. |
   | `staging\<id>.json` | A pending change, if the problem was applying one (the id is in *Pending changes*). |

   Zip them. They hold names from your project: see *What is in these files* below before you send the zip.
4. **Find the place:** the log lines have only the time, not the date. Look up your problem's time in
   `activity.jsonl` (or *Activity & backups → Activity*, which shows it live), note the call's `pid`, and the
   log lines of that call are the ones with `#<pid>` around that time.
5. **Report it** as an [issue on GitHub](https://github.com/sandro91145/Rungwise/issues) (or to whoever looks after your
   installation): what you asked, what happened, what you expected, the date and time, the bridge and TIA Portal versions,
   and whether it is serious as defined above. **Issues there are public:** write made-up names for your project, PLC,
   blocks and tags, and do not attach the zip or a screenshot that shows real ones. Say that you have them; they go to the
   maintainer privately.

### What is in these files, and what to leave out

Read this before you send anything outside your company. All of them are text: open them in Notepad, and replace a name with
*Search and replace* if it must not leave.

| | |
|---|---|
| **Names they may hold** | The project's name and path (a path under `C:\Users\` holds your Windows name), PLC, folder, block, tag and DB names, addresses, and TIA Portal's error texts, which can quote a line of the program. `activity.jsonl` also holds short texts a tool was called with, such as a search word. |
| **Never in them** | A password, or who logged on to a project. (Logs from builds before 2026-12-19 name the user in the lines *Logged on to project* and *Using the saved log on*: take those out.) SCL source and block files are noted only by their length. |
| **Do not send** | `logons.json` (your saved logons), and the folders `backups`, `staging` and `xref`: they hold program code. One `staging\<id>.json` only if the problem is that change, and only if its code may leave. |

Also useful:

- **What `tia_status` says.** Ask Claude: *"Call tia_status and show me the answer as it is."* Copy `bridge_version`,
  `installed_versions`, `openness_in_use`, `connection`, `read_only`, `review_mode` and `problems` (and `action_needed` if it
  is there). The lines `project` hold the project's name and path: leave them out if they must not leave.
- **No `bridge.log` there?** It is written only when the log is on (*Write a log file* in the setup). Switch it on, do the same
  again, then send it. `activity.jsonl` is always written.
- **"Connection closed", or the bridge does not start:** also Claude Desktop's own log of it, `mcp-server-TIA Portal (Openness).log`
  (the README says where, under *Troubleshooting*).

The session reads the files, finds the cause, adds a test that fails without the fix, and tells you when a fixed build
is ready to install.
