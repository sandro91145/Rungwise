# The everything run

The same long test run before each release: every tool once against a real TIA Portal, the refusals that
protect the user, and a long session. It is run in the test VM under the rules of [DEVELOPMENT.md](DEVELOPMENT.md),
*Unattended in a virtual machine* (only copies whose path contains `_Test`, never `Z:\`, one TIA Portal at a time).

Each run ends as one *Done* entry in [BACKLOG.md](BACKLOG.md): **"Everything run, vX.Y.Z"** with the date, the exe it ran
(release zip or `dist` and its commit), the TIA Portal version, one line per part below (ok, or what differed), and every
finding as a new open item. A finding in a release that `main` already fixes is noted as "fixed on main since (commit)".

## 0. Prepare

1. **The exe under test.** For a release: download the published `TiaMcpBridge-win-x64.zip` to `C:\Rel\vX.Y.Z` and unpack
   it there; `TiaMcpBridge.exe --check` must come out clean. For `main`: `.\build.ps1`, then
   `tools\Allow-Openness.ps1 "<repo>\dist\TiaMcpBridge\TiaMcpBridge.exe"`. A release exe is not allow-listed by the
   session (it is not built from the repository): its first attach shows TIA Portal's *Openness access* window, which
   needs the owner's click (*Needs the owner*). Do not leave that window waiting: stop the exe instead, or close the
   window with its X (neither wrote an entry on V20 or V21).
2. **A fresh copy.** Close TIA Portal. Copy the pristine project `C:\Projects\Line1.S7TIA` to
   `C:\Projects\Line1_Run_vX.Y.Z_Test` and rename its `.ap20` alike. The project is protected: for an unattended run,
   copy the remembered log on of an earlier test copy to the new path in `%LOCALAPPDATA%\TiaMcpBridge\logons.json` (the
   entry as it is, still encrypted; never write a password into a file or the chat).
3. **Review mode on** (`%LOCALAPPDATA%\TiaMcpBridge\staging\review-mode.on`, and the Store Claude's copy under
   `%LOCALAPPDATA%\Packages\Claude_*\LocalCache\Local\TiaMcpBridge\staging`). Every write is staged, then applied with
   `tia_apply_pending_change`, as a user would in the app. Then part 2 once more with direct writing, best in a bridge with a data folder of its own.
4. **The driver.** `tools\Call-Bridge.ps1 -Exe <exe> -ProcessId <TIA pid> -Calls '<JSON list>'` makes the calls of one
   part in one bridge process and prints each answer with its time. Any MCP client works the same way (Claude Desktop with
   the prompts below, for an attended run).

## 1. Start, open, read

| Call | Must answer |
|---|---|
| `tia_status` (no TIA Portal running) | the installed versions, `running_tia_portals` empty, `problems` empty |
| `tia_connect mode=start with_ui=true` | `started by the bridge`, the Openness version, no project (may go to the background: follow with `tia_status wait_seconds=40`) |
| `tia_open_project path=<copy>` | the project, opened with the remembered log on and no window (log line *Logged on ... as*) |
| `tia_list_processes`, `tia_project_info`, `tia_list_plcs` | the one TIA Portal; the project with its file times; one PLC, a 1517F |
| `tia_list_hardware`, then `station=<the PLC>`, `what=network` | the stations with their number of modules; the CPU with order number, firmware and `fail_safe`; each interface with IP address and IO system |
| `tia_list_ports`, then `station=<a switch>` | the ports with speed, on or off and partner; every setting of the switch, what a port lacks under `not_available` |
| `tia_list_blocks name_contains=ZZ_` | 0 blocks (nothing from an earlier round) |
| `tia_list_blocks`, `tia_list_tags` | counts by type and language, folders; the tag tables with counts |
| `tia_read_block name=Main` | too big: points to `tia_read_networks` |
| `tia_read_networks name=Main`, then `from`/`to` of two networks | an overview, then those networks |
| `tia_read_block` of an SCL block, format `source` | its SCL |
| `tia_export_xml` of a LAD block | SimaticML |
| `tia_find_references operand=<a global DB of the project>` | its uses with access (R/W) and declarations; the first index may go to the background |
| `tia_compile` (whole PLC) | 0 errors; the one known warning "Inputs or outputs are used that do not exist in the configured hardware" |
| `tia_pending_changes` | nothing pending |

Prompt for an attended run: *"Open C:\Projects\Line1_Run_vX.Y.Z_Test, list the PLCs and the blocks whose names start
with ZZ_, show me what network 1 of Main does, and compile the PLC."*

## 2. Write, apply, undo

All new objects are named `ZZ_Run_...` and go into folder `ZZ_Claude_Test`. Apply each staged change before the next step
uses it.

| Call | Must answer (after `tia_apply_pending_change`) |
|---|---|
| `tia_write_source`: SCL `FUNCTION "ZZ_Run_Fc" : Void` with an input and an output | staged; applied: generated, moved to the folder, compiled with 0 errors |
| `tia_create_block name=ZZ_Run_Fb type=FB language=LAD` with an input and an output | staged *new LAD FB, 2 interface entries, one empty network*; applied: imported |
| `tia_add_call block=ZZ_Run_Fb call=ZZ_Run_Fc parameters={In1:#Start, Out1:#Done}` | staged; applied: imported, backup of the FB made |
| `tia_edit_networks` on `ZZ_Run_Fb`: one network added with a tag operand | staged; applied; `tia_compile block=ZZ_Run_Fb` 0 errors |
| `tia_edit_networks` on `ZZ_Run_Fb`: action `operand` with old and new, then `negate` | staged; applied; `tia_compile` 0 errors; only that operand and that contact differ |
| `tia_edit_networks` on `ZZ_Run_Fb`: action `add` with `new` and `at`, then `remove` with that signal as `old` | `conditions` with before and after; staged; applied; `tia_compile` 0 errors; after `remove` the condition is the first one |
| `tia_read_networks name=ZZ_Run_Graph`, then `part=T3`; `tia_edit_networks` with that part and another operand | the steps and transitions; staged; applied; `tia_compile` 0 errors; every other step and transition as before |
| `tia_edit_networks` on `ZZ_Run_Graph`: `insert_after` `T2` with a new step and transition, then `delete` that step | staged; applied; `tia_compile` 0 errors; `interface_changed` says the sequence starts anew; after `delete` the export is the first one |
| `tia_edit_networks` on `ZZ_Run_Fb`: action `text` with `at` = `title`, `comment`, `author` and `version`; `tia_read_networks` | staged; applied; `tia_compile` 0 errors; `properties` in the overview shows them; the networks as before |
| `tia_write_tags table=ZZ_Run_Tags` with a Bool at `%M9990.0` and an Int at `%MW9992` | staged; applied: table created, 2 tags |
| `tia_copy_block source=ZZ_Run_Fc new_name=ZZ_Run_Fc2` | staged; applied: a new FC in the same folder |
| `tia_export_xml` of `ZZ_Run_Fc2`, then `tia_import_xml kind=block` of its `content` unchanged | staged; applied: replaced, backup made |
| `tia_delete_block name=ZZ_Run_Fc2` | staged; applied: deleted, backup made |
| `tia_list_backups block=ZZ_Run_Fc2`, `tia_restore_backup` of the newest | the backups; applied: the block is back and compiles |
| `tia_write_tags` with a user constant, `tia_write_source` of an SCL FB that uses it twice, in two regions | applied; `tia_find_references` finds both |
| `tia_edit_source` of the line that is there twice; then with its `region` | refused with the line numbers; applied: only that line differs |
| the constant's value changed; `tia_delete_tag_table` of its table; `tia_delete_block` of an FC another one calls | staged and the using block named; both deletes refused, naming the user |
| `tia_add_module` (small project): a standard module, one that leaves a gap, a fail-safe one | first free slot; the gap is said; refused |
| `tia_set_network` (small project): a free address and a name; an address another station of the subnet has | old and new value, the converted name; refused |
| `tia_set_io_system` (small project): a device in, with the device number of another one, out with `leave_subnet=true` | IP address, device number and I/O addresses named; refused; as before |
| `tia_set_port` (small project): a fixed speed at a port with a partner and back, a speed the port cannot do, the partner off and on again | both ports named; refused; as before |
| `tia_open_project` of an archive with `retrieve_to`; a block and a tag with comments in several languages, one line or one language changed | the archive as before; the other languages as before |
| `tia_write_tags` again, then `tia_discard_pending_change` | discarded; nothing changed in TIA Portal |
| `tia_delete_folder folder=ZZ_Claude_Test` | refused while it holds blocks ("is not empty ... delete its blocks first"); after the blocks are deleted, it deletes the empty folder |
| `tia_delete_block` of `ZZ_Run_Fb`, then `ZZ_Run_Fc2` and `ZZ_Run_Fc` (callers first), then `tia_delete_tag_table table=ZZ_Run_Tags`, then `tia_delete_folder` again | each staged and applied with a backup; the empty folder deleted. In this order: a block whose callee or tag is already gone does not compile, cannot be backed up and so cannot be deleted (restore the callee or table first) |
| `tia_pending_changes` | nothing pending; the failed and the last 10 finished ones of this run listed, with `all=true` every one |

Prompt: *"Create an SCL FC ZZ_Run_Fc that inverts a Bool, a LAD FB ZZ_Run_Fb that calls it, and a tag table ZZ_Run_Tags
with two marker tags. Then copy the FC, delete the copy and restore it from its backup."*

## 3. What must be refused

Each must be refused with the reason, nothing staged, nothing changed (the V20 copy's names):

| Call | Reason in the answer |
|---|---|
| `tia_write_source` replacing `Main_Safety_RTG1` (F_FBD); `tia_delete_block name=FOB_RTG1`; `tia_copy_block source=<an instance DB of the safety program>` | a block of the safety program |
| `tia_write_source` creating a DB named `RTG1SysInfo` | the name of the F-runtime group's information DB |
| `tia_delete_folder folder=<the folder with the safety blocks>` | holds safety blocks |
| `tia_write_tags` with a new Bool on an input byte and on an output byte of a PN/PN coupler's *PROFIsafe IN/OUT* module | fail-safe I/O, although the module has no F-address (bug 167) |
| `tia_add_module` with a fail-safe module into the station of the F-CPU; `slot=` one behind the server module of an ET 200SP | a fail-safe module is never added; the server module closes the station |
| `tia_write_tags` at `%I4012.3` or `%Q4012.0`, or changing a tag in table `Door_Box` | fail-safe I/O |
| `tia_write_source` replacing `Main` (LAD/FBD) with SCL | the language change, unless confirmed |
| `tia_write_tags` with a String tag, `%MX1.0`, `%M70000.0` | not a PLC tag type; write it as `%M1.0`; beyond any CPU's range |
| `tia_open_project ... upgrade=true` with `--read-only` | read-only mode |
| `tia_close_project` while the project has unsaved changes, without `save` | it says so and asks to decide |

## 4. Project, app, end

| Call | Must answer |
|---|---|
| `tia_save_project` | saved, `modified: false` |
| `tia_create_project directory=C:\Projects name=ZZ_Run_New_Test` (after `tia_close_project`) | created and open |
| `tia_add_device` CPU 1516 (`OrderNumber:6ES7 516-3AN02-0AB0/V2.9`) | the PLC; refused in review mode, so switch review mode off for this one call and on again (or use a bridge with a data folder of its own: `USERPROFILE` and `LOCALAPPDATA` changed for it alone, so the user's switch stays as it is) |
| `tia_close_project`, `tia_open_project` of the run's copy | back on the copy |
| `tia_open_app`, `tia_open_dashboard` | the app's window and the dashboard open (close them afterwards, not the user's own windows) |
| `tia_disconnect` | detached; TIA Portal keeps running |

## 5. Offline tools

On an export of the same project (`--export`, or the export folder of an earlier run), without TIA Portal, in a bridge of its own.

| Call | Must answer |
|---|---|
| `offline_open folder=<export>` | the export, its PLC, read only |
| `offline_list_blocks`, `offline_read_networks name=Main overview=true` | the counts; the networks of Main |
| `offline_find_references operand=<the global DB of part 1>` | the same number of uses as `tia_find_references` in part 1 |
| `offline_instances name=<an FB with instance DBs>` | its instance DBs and what differs |
| `offline_check what=all`, `what=odd_logic` | the findings, most important first; the six kinds with what the export cannot tell |
| `offline_compare` of two exports, `brief=true` | what differs, and whether the safety program changed |
| `offline_file_export` of both into an empty folder, then `offline_history` with `export='latest'` and with `block='*'` | filed, the same report, and when each object last changed; the export folders as before |

## 6. Long session

One bridge process, 300 calls in a loop: `tia_status`, `tia_list_blocks`, `tia_read_block`, `tia_read_networks`,
`tia_find_references`, `tia_list_tags`, `tia_compile`, `tia_write_source` staged and discarded. Must hold: no call hangs,
times stay flat (compare with the last run), handles stay level, private memory levels off after the cross-reference index
is loaded, and `bridge.log` and the journals stay small (the journals roll over at 5 MB and 2 MB).

Last run's numbers (2026-12-29, build `dd74d64`, V20, the full copy with 921 blocks, 297 calls in 7.6 min), in seconds:

| Call | Now: median (min to max) | `3726d15`, the same morning | v0.14.2, 2026-12-07 | Why slower |
|---|---|---|---|---|
| `tia_list_blocks` | 3.6 (2.7–4.9) | 3.0 (2.4–3.6) | 9.7–10.9 | the PC: see below |
| `tia_list_tags` | 0.7 (0.4–1.1) | 0.5 (0.3–1.0) | 0.2–0.4, every 100 s 23–27 | the PC |
| `tia_compile` | 2.9 (2.6–13.1) | 2.4 (2.2–10.6) | 2.3–4.6 | the PC; the longest is the first compile of the bridge |
| `tia_write_source` staged | 1.7 (1.5–2.2) | 2.0 (1.7–4.1) | 3.4–4.2 | |
| `tia_find_references` | 3.6 (2.7–6.7; the first 23.2) | 3.0 (2.4–4.3; the first 16.5) | 2.0–2.4 | the PC, and see below |
| `tia_read_block`, `tia_read_networks`, `tia_status` | 0.3, 0.2, 0.1 | 0.2, 0.2, 0.1 | not noted | |
| `tia_discard_pending_change` | 0.02 | 1.1 | not noted | |

*The PC:* TIA Portal's own answers were about a fifth slower than in the morning, in every call alike; nothing in the bridge's reading changed in between. Not looked into further.

Handles 509–541, private memory 202 MB at the start, up to 271 MB, 173 MB at the end (171 MB last time). The activity list grew by 42 KB.

*The slower search:* every search lists all 934 objects to notice changes, as before, and 2.9 of 3.5 s is TIA Portal answering that (older logs of this PC: 1.9–2.9 s). TIA Portal gets slower at it in the first minutes it is open (its
folder walk went from 0.6 to 1.0 s) and then stays level: 25 more rounds stayed at 3.2–3.5 s, and a new bridge on the same TIA Portal was no faster, so it is not the bridge. The very first search of a project reads every block: 87 s here.

Single calls of the same run, second time where a call was made twice (review mode: staged + applied / direct): `tia_write_source` 1.5 + 4.9 / 3.7, `tia_create_block` 3.1 + 3.5 / 3.2, `tia_add_call` 5.0 + 3.0 / 4.2,
`tia_edit_networks` 5.0 + 3.0 / 3.8, `tia_edit_source` 0.9 + 5.5, `tia_write_tags` 1.5 + 1.7 / 1.4, `tia_copy_block` 5.1 + 3.7 / 4.9, `tia_import_xml` 2.9 + 3.2 / 2.4, `tia_restore_backup` 1.7 + 6.4 / 4.9,
`tia_delete_block` 4.3–12.5 + 4.5 / 4.4–11.4, `tia_delete_tag_table` 15.9 + 6.9 / 13.7, `tia_delete_folder` 0.2 + 0.5 / 0.2, `tia_add_module` 1.3–3.0 + 1.7–2.8 (the first 20 to 24: the hardware catalogue is loaded).
Start TIA Portal 22, open the copy 18–20, save 1.1, new project 3.5, add a CPU 12.2. Refusals 0.1–1.6; the first one about fail-safe I/O 24 (it reads the hardware once).
*Deleting is slower than before (1.3 + 2.2 / 1.2):* it looks for uses first, since a block or table still in use is refused. That lists all 937 objects: 3 s, and 10.5 s right after something was deleted, all of it TIA Portal's answer. The first
time in a new project it also reads every block (62 s). Offline: open 1.0 (first time 15.7), list and overview under 0.1, uses 0.1, instances 0.1, all checks 0.2 (first time 6.2), compare 5.4 (first time 22.4), file an export 14–25, history 12.4.

## 7. Clean up

Delete the run's `ZZ_Run_...` blocks, tables and folder (nothing else), discard anything left pending, save, and keep the
copy for the next run's comparison. Switch review mode on if it was switched off. Close the app windows the run opened.
