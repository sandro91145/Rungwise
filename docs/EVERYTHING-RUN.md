# The everything run

The same long test run after each release (and before 1.0): every tool once against a real TIA Portal, the refusals that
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
   `tia_apply_pending_change`, as a user would in the app.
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
| `tia_write_tags table=ZZ_Run_Tags` with a Bool at `%M9990.0` and an Int at `%MW9992` | staged; applied: table created, 2 tags |
| `tia_copy_block source=ZZ_Run_Fc new_name=ZZ_Run_Fc2` | staged; applied: a new FC in the same folder |
| `tia_export_xml` of `ZZ_Run_Fc2`, then `tia_import_xml kind=block` of its `content` unchanged | staged; applied: replaced, backup made |
| `tia_delete_block name=ZZ_Run_Fc2` | staged; applied: deleted, backup made |
| `tia_list_backups block=ZZ_Run_Fc2`, `tia_restore_backup` of the newest | the backups; applied: the block is back and compiles |
| `tia_write_tags` again, then `tia_discard_pending_change` | discarded; nothing changed in TIA Portal |
| `tia_delete_folder folder=ZZ_Claude_Test` | refused while it holds blocks ("is not empty ... delete its blocks first"); after the blocks are deleted, it deletes the empty folder |
| `tia_delete_block` of `ZZ_Run_Fb`, then `ZZ_Run_Fc2` and `ZZ_Run_Fc` (callers first), then `tia_delete_tag_table table=ZZ_Run_Tags`, then `tia_delete_folder` again | each staged and applied with a backup; the empty folder deleted. In this order: a block whose callee or tag is already gone does not compile, cannot be backed up and so cannot be deleted (restore the callee or table first) |
| `tia_pending_changes` | nothing pending; the applied, failed and discarded ones of this run listed |

Prompt: *"Create an SCL FC ZZ_Run_Fc that inverts a Bool, a LAD FB ZZ_Run_Fb that calls it, and a tag table ZZ_Run_Tags
with two marker tags. Then copy the FC, delete the copy and restore it from its backup."*

## 3. What must be refused

Each must be refused with the reason, nothing staged, nothing changed (the V20 copy's names):

| Call | Reason in the answer |
|---|---|
| `tia_write_source` replacing `Main_Safety_RTG1` (F_FBD); `tia_delete_block name=FOB_RTG1`; `tia_copy_block source=<an instance DB of the safety program>` | a block of the safety program |
| `tia_write_source` creating a DB named `RTG1SysInfo` | the name of the F-runtime group's information DB |
| `tia_delete_folder folder=<the folder with the safety blocks>` | holds safety blocks |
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
| `tia_add_device` CPU 1516 (`OrderNumber:6ES7 516-3AN02-0AB0/V2.9`) | the PLC; refused in review mode, so switch review mode off for this one call and on again |
| `tia_close_project`, `tia_open_project` of the run's copy | back on the copy |
| `tia_open_app`, `tia_open_dashboard` | the app's window and the dashboard open (close them afterwards, not the user's own windows) |
| `tia_disconnect` | detached; TIA Portal keeps running |

## 5. Long session

One bridge process, 300 calls in a loop: `tia_status`, `tia_list_blocks`, `tia_read_block`, `tia_read_networks`,
`tia_find_references`, `tia_list_tags`, `tia_compile`, `tia_write_source` staged and discarded. Must hold: no call hangs,
times stay flat (compare with the last run), handles stay level, private memory levels off after the cross-reference index
is loaded, and `bridge.log` and the journals stay small (the journals roll over at 5 MB and 2 MB).

Last run's numbers (v0.14.2, 2026-12-07, the full copy, 13.4 min): `tia_list_blocks` 9.7–10.9 s, `tia_list_tags` 0.2–0.4 s
with a 23–27 s spike about every 100 s (the F-I/O ranges re-read), `tia_compile` 2.3–4.6 s, `tia_write_source` staged
3.4–4.2 s, `tia_find_references` 2.0–2.4 s, handles 484–520, private memory 120–267 MB without growth.

## 6. Clean up

Delete the run's `ZZ_Run_...` blocks, tables and folder (nothing else), discard anything left pending, save, and keep the
copy for the next run's comparison. Switch review mode on if it was switched off. Close the app windows the run opened.
