# Backlog

Work list for the unattended Claude Code session in the test VM (rules: *Unattended in a virtual machine* in
[DEVELOPMENT.md](DEVELOPMENT.md)). Take the first open item; mark it `[x]` with a one-line result when done; add findings as
new items at the end of *Open*.

**This repository is public.** Never write a real project, PLC, library, company or person name here, nor a real path
from the owner's projects: use *Project A/B/C*, *Line1* and `C:\Projects\ProjectA_Zap_Test`-style names, counts and
times. The real names stay in `C:\dev\rungwise-local` on the VM. History before 2026-12-20 is in the owner's private
archive repository.

## Open

- **Note from the reviewer, 2026-12-22 15:15 UTC: the owner is away** until a note here says otherwise. Nobody can click, log on or
  answer a window on the PC. Start nothing that needs that: no test that opens an *Openness access* window, no logon, no installs. Put
  such steps under *Needs the owner* and go on with the next item you can do alone. Do not stop the loop because an item waits for
  the owner. Your chat is nearly full: commit and push after every finished step, and read docs/DEVELOPMENT.md again after a summary.

- [ ] **The restart may close its own idle window after a usage limit** (the owner's decision, 2026-12-22: "Allow closing it"). In
  `tools/Rungwise-Loop.ps1`, a check may end a Claude Code session only when **all** of these hold; anything it cannot find out
  means it closes nothing:
  1. the switch is ON, and the script opened that session itself: remember its process id **and** start time in `starts.json` when
     it starts (a process id alone can be used again by another program). A session the owner started is never closed;
  2. the session is in Claude Code's own list for this folder and idle, not busy, and has been for at least 10 minutes;
  3. its transcript ends at a usage limit, nothing came after it, and that limit has reset (the 2 minutes extra as now);
  4. it is the only session open for the folder.
  Look again right before closing. Close only that session and its own window, never other `claude`, `node` or PowerShell
  processes, and never TIA Portal or a bridge. Changes not committed stay as they are: the new session looks at them first. Then
  start the new one in the same check, even if the last start was under an hour ago only if the limit was hit after it. Log what was
  closed and why. OFF still closes nothing. Dry runs for each case (opened by the owner, busy, idle for 5 minutes, limit not reset,
  process id used again, two sessions, all true), and a real close tried on a harmless stand-in process, not on a real session.
  Update the header, DEVELOPMENT.md and the install step under *Needs the owner* when done.
- **Note from the reviewer, 2026-12-21 12:15:** at 10:29 the loop stopped, judging every open item to need the owner.
  These can be done alone, without Claude Desktop's window or a click: *Looking at other programs, carefully* (made-up
  tests plus timing on the VM), *A tag table changed between two exports, line by line* (made-up fixtures first, then
  Project A's real exports on the VM), and *The offline guide followed on a PC without TIA Portal* (call the bridge's
  tools with `tools/Call-Bridge.ps1` as Claude Desktop would; only the Claude Desktop part waits for the owner). For an
  item that needs the owner only in part, do the part you can, write what is left under *Needs the owner*, and go on.

- [ ] **Offline 5: a real export, on the VM only** (owner, 2026-12-17): make a VCI export of the `ProjectA_Zap_Test`
  copy (never the archive) into a folder outside the checkout (e.g. `C:\TIA-MCP-exports`); if TIA Portal can't, ask
  under *Needs the owner* for the owner's zip. Run all offline tools over it and a compare against a second export with
  one changed block: times, counts, anything unreadable. Nothing from it goes in the repository, only counts and times.
  *Progress (2026-12-17):* a VCI export needs TIA Portal's menu (nobody to click it), so the copy was exported block by
  block with `tia_export_xml` (25 min, 1,556 files, 83 MB; only the F-OB refused, as it should be) into
  `C:\TIA-MCP-exports`. Offline over it: `offline_open` 1.7 s (1,286 blocks, 217 data types, 53 tag tables with 2,170
  tags, 7,232 FBD, 640 F_FBD, 26 GRAPH, 26 STL, 16 SCL networks, nothing unreadable); every object read, 1,564 calls in
  19 s, no error, each answer under 50 KB, no GRAPH sequence cut to names only; a search 2.4 s the first time; a compare
  with one changed FBD constant 2.4 s (found it: "network 2: 1 → 3"), against a re-export where every file differs in
  its export time 4.6 s, all the same. Fixed on the way: a `limit` asked for is given in full (155 of 1,556 before), and
  the compare runs in parallel with a quick check of the export header (14.3 s before). Left: a real VCI export, with
  its `.vci` and `.liblink` files: asked under *Needs the owner*.
- **Offline mode, the reference** (the six items above build it): read exported SimaticML / VCI folders without TIA Portal** (the owner, 2026-12-09; **moved before 1.0 by the owner, 2026-12-17**).
  Every tool today needs a project open in TIA Portal. Read a folder of exported files instead (SimaticML blocks,
  types and tag tables, VCI / source-control exports, `.liblink` library links) and answer from it, read only:
  - cross-reference: where is X used (block, tag, DB member, type, library type);
  - list blocks and their networks, with what `tia_list_blocks` / `tia_export_xml` give today;
  - compare two exports, e.g. two mirror PLCs or two versions of one PLC: added, removed and changed objects, and
    per block what changed (networks, interface, code lines, GRAPH), building on `Viewer/BlockDiff.cs`.
  `.liblink` files are read as references to a library type and version, never resolved: the 268 links per PLC in
  the owner's exports would fail to import without the library. Target from the owner's tests: a full semantic
  compare of two exports of about 1,500 objects each in about 8 s (importing them into a scratch project is much
  slower). Reuse the existing parts: the app's *Open XML* viewer, `BlockDiff`, the cross-reference reading of block
  code.
  **The owner's export (2026-12-09)**, one PLC (`ProjectA`, V20) of a production line, as TIA Portal's VCI export
  writes it: 1,662 files, about 48 MB.
  - `.vci/workspace.vci.config` (language en-US) and `.vci/workspace.vci.exportFormats.config` (SCL blocks as `.scl`,
    every other kind as `.xml`), then one folder per PLC with `Program blocks/`, `PLC data types/`, `PLC tags/`, each
    in the project's own folder tree.
  - 1,280 SimaticML files (`Engineering version="V20"`): 6 OBs, 26 FBs, 316 FCs, 198 global DBs, 633 instance DBs,
    48 PLC data types, 53 tag tables with 2,170 tags; one `.scl` file.
  - Languages by network: FBD about 4,900, F_FBD 375 (the safety program), GRAPH 52; SCL only in that one file. So the
    offline reading of FBD and GRAPH networks matters most, not SCL text.
  - 267 `.liblink` files (library blocks and types), each two lines only: `TypeGuid: ...` and `VersionGuid: ...`; the
    name is the file name. No code, no interface, no library name. Offline, "where is it used" works (callers and
    instance DBs name it; e.g. 15 instance DBs of `LIB_F_POSITION_xBYPASS` in the safety inputs, and the instance DBs
    show its interface); what is *inside* a library block cannot be read without the library; two exports compare a
    library block by its `VersionGuid` (same version or not).
  The export stays **outside the repository** (the owner, 2026-12-09): it is real plant data. The owner allows it for
  testing; it is not on the VM yet, so ask under *Needs the owner* for a copy in a folder outside the checkout when the
  work starts. Tests in the repository use a small made-up export with the same layout (a `.vci` folder, nested
  folders, FBD / F_FBD / GRAPH / SCL blocks, instance DBs, `.liblink` files); timing and the full compare run against
  the owner's export, results written here without its contents.

- [ ] **A GRAPH sequence from the owner's export, offline** (reviewer, 2026-12-14): the owner's export (outside
  the repo, never committed) has 52 GRAPH networks. Using it only on the VM, run the new GRAPH reading (`SimaticMl.Parse`
  and the step/transition rows of `tia_read_block`) over each GRAPH file and check none fails and none is cut to
  names only. Write counts and times here, no names from the export. Ask under *Needs the owner* for a copy first.
- [ ] **Three more real projects** (the owner, 2026-12-14: archives in the VM, outside the repository): unpacked as `_Zap_Test` copies in
  `C:\Projects`, the archives stay untouched. Read every block, GRAPH sequence and tag table of each on V20 and fix what fails. Then run
  the release candidate on one of them (*Another project*). Only counts and times here, no plant data in the repository.
  *Progress:* first project (V20, 2026-12-14): 1,258 blocks, 17 GRAPH, 1,609 calls in 23 min, only the F-OB refused (as it
  should); long overviews and the 110/115-step sequences fixed (`b9774fa`, `0246bcb`). Second project (V20, 2026-12-17): 1,504
  blocks, 26 GRAPH (none cut to names only), 53 tag tables, 1,993 calls in 33 min, only the F-OB refused; first search 81.6 s,
  later 4.4 s; first tag table 62.4 s, the others about 1 s; long STL network reads fixed (`dc6b647`). Left: the third project.
- [ ] **What a long wait looks like in Claude Desktop** (reviewer, 2026-12-14): an MCP client sees the progress texts
  only after 40 s. On the F-CPU copy with TIA Portal freshly started, ask Claude Desktop for the block list and note
  what the user sees during the 34 s; if it looks hung, make the first answer (or `tia_status`) say what to expect.

- [ ] **The release candidate installed from GitHub, as a user would** (reviewer, 2026-12-20): download `TiaMcpBridge.mcpb`
  and the zip of `v0.15.0-rc.1` from the Rungwise release page into `C:\Rel`, check they match a build of `763d7e6`
  (`--check`, the manifest, the version shown), install the `.mcpb` in a test that snapshots Claude's settings first, ask
  one read-only question on Line1, and put everything back exactly. Write down anything a user would stumble over.
  So far (2026-12-20): both files have the hashes GitHub shows; `--check` is clean; against a build of `763d7e6` the libraries and
  the config are byte for byte the same, and in the exe all 4,712 embedded files and methods have the same size but five small ones
  the compiler makes itself. Fixed: it called itself 0.15.0, like the final version; the README sent users to a "latest release",
  which GitHub does not show for a pre-release, and did not say to switch read-only on at the start. Open: the install itself.
- [ ] **A technician's first hour, from the README** (reviewer, 2026-12-20): follow the README from *Quick start* to a first
  answer as a new user would, read-only on, on a fresh Windows user in the VM if you can make one. Time each step and fix
  every sentence that is wrong, unclear or out of order. The offline part too: export, copy, open, compare.
  *Progress (2026-12-21):* no fresh Windows user (the session is not an administrator, and Claude Desktop needs someone at the
  screen). Read as a technician instead, every name checked against the code and rc.1: the setup window's steps, *Fix*, the
  extension's three settings and their defaults are as written; the rc.1 zip unpacks (13 files) and its check is clean. Fixed:
  the README describes `main` without saying that some of it (e.g. `what=interlocks`) is not in rc.1; *Fix* was offered to
  someone with only the `.mcpb`, who has no setup window; "a compare in under 10 s the first time" (25 s seen beside a busy TIA
  Portal); the offline guides did not say that F-I/O DBs and F-instruction DBs are not in an export. Left: the install and the
  first answer in Claude Desktop, timed: under *Needs the owner*. The VCI menu steps in DAILY-USE.md need someone to click too.

- [ ] **A new user's first day on Claude Desktop, end to end** (reviewer, 2026-12-21): on a fresh Windows user on the VM,
  install the newest review build's `.mcpb` with read-only on, answer TIA Portal's window once, and ask the five
  questions DAILY-USE.md starts with on Line1. Time each step and note every message a new user would not understand;
  fix the words. Nothing may need knowledge the README does not give.

- [ ] **Two bridges on one project at once** (reviewer, 2026-12-21, batch 2): one stages and applies changes in review
  mode while the other searches and reads, for 15 minutes, on a test copy. No damaged staging, log or cache; each
  answer right; the reader is told when the project changed under it.
- [ ] **Two hours of mixed calls** (reviewer, 2026-12-21, batch 2): a script of the 20 commonest read calls on Project A,
  in random order, for two hours on V20. Memory, handles and threads of the bridge and of TIA Portal every 10 minutes;
  nothing may grow without bound. Write the curve here.
- [ ] **Every refusal and error, read once** (reviewer, 2026-12-21, batch 2): list every UserError text in src/; each must
  say in plain words what happened and what to do next, and never name a developer term. Fix the ones that do not; a
  test that lists them and checks for the words the offline plain-word test already bans.
- [ ] **The app at 150 % and 200 % scaling** (reviewer, 2026-12-21, batch 2): set the VM user's display scaling to 150 %
  and 200 %, open every window and view of the app (tree, compare, pending changes, activity, export views): nothing cut
  off or overlapping, keyboard still works. Fix what is wrong; set the scaling back.
- [ ] **A big DB, read and staged** (reviewer, 2026-12-21, batch 2): a made-up global DB of 10,000 members (arrays and
  structs) on a test project: read it, page through it, stage start-value changes to 50 members in review mode, compare
  in the app, apply. Time each step and keep every answer under the size limit.
- [ ] **A write on a big project looks for a free block number twice** (2026-12-22, from *Backup and restore, round trip*): on Project B an
  import takes 7 s to stage and 9 s to apply; about 3 s of each is the phase `import: number free`, and 1 to 2 s `safety: find block`.
  See whether one walk through the blocks can serve both, or whether staging can leave the number to the apply. Do not weaken
  either check; measure before and after.
- [ ] **A lost change is still marked in the app** (2026-12-22, from *Applied, but lost when TIA Portal closed*): the marks on changed blocks and
  the *Changes by Claude* list come from `changes.jsonl`, which does not know that the project was never saved. Take a lost change's mark
  away, or show it as lost; keep its backup reachable.

## After 1.0 (feature freeze until then)

New tools and features wait until 1.0 is released (owner's decision, 2026-12-04). Until then only fixes, tests and
documentation. A new idea goes here, not under *Open*.
**One exception (the owner, 2026-12-17):** offline mode is part of 1.0; its items are under *Open*.

- [ ] **Change history, office side only** (the owner, 2026-12-19; after 1.0): plants like the owner's are strict on
  cybersecurity, so **nothing runs on the plant network or a factory PC**: no service, no connection, no install there.
  Exports leave the plant the way project backups already do (the approved USB stick, file transfer or project server),
  made with TIA Portal's own export menu. On an office PC, outside the plant network:
  1. file each export by PLC and date (a folder per PLC, or a local Git repository), without changing the export;
  2. `offline_compare` against the previous one by default: what changed since the last export, safety blocks first;
  3. a history per PLC: when each block last changed, and a short report per export to paste into a ticket.
  It only ever reads exports; it never connects to a PLC, TIA Portal on the plant side or the plant network. The README
  must also say plainly that whatever Claude reads leaves the company for Anthropic's cloud, so the user checks their
  company's rules before using it on production projects.
- [ ] **Testing with PLCSIM Advanced** (the owner, 2026-12-19; first big feature after 1.0, not before): change values
  and test the code on a simulated PLC. Use S7-PLCSIM Advanced and its documented .NET API; plain S7-PLCSIM has no such
  interface and is not the target. In steps, each released and tested before the next:
  1. read only: find running PLCSIM Advanced instances, connect, read inputs, outputs, memory and DB values;
  2. write values and control time (one scan, n scans, pause), so a test gives the same result every run;
  3. download the project from TIA Portal to the simulated PLC (Openness), with backup, log and review mode like every
     other change;
  4. test sequences Claude writes ("set the start button, run 10 scans, the pump output is on"), run by the bridge, with
     a plain pass/fail report per step.
  Limits from the start: writing values and downloading **only ever to a simulated instance**; the bridge refuses a real
  PLC, a real IP address or an online connection to hardware, and fails closed when it cannot tell. Fail-safe CPUs can be
  simulated, but a test result on safety logic is a help, never proof, and the answer says so. Needs a PLCSIM Advanced
  licence and install in the VM (the owner) before any of it can be tested.
- [ ] **Finding the PLC once, not per bridge** (reviewer, 2026-12-14): the first block list spends 21.7 s finding the
  PLC among 1,005 device items, again in every new bridge. See whether the bridge can go straight to it (e.g. through
  the device it found last time for this project file, checked before use) without ever picking the wrong PLC. Times
  before and after on the F-CPU copy.
  *Findings 2026-12-17 (V20, F-CPU copy open for a while, `99a59ce`):* two new bridges in a row each took 8.8–9.3 s for
  `tia_list_plcs` (69 devices; device items 4.1 s, the software container asked of 1,005 items 4.6 s, devices 39 ms);
  the 21.7 s was with TIA Portal freshly started. Going straight to the PLC found last time cannot tell whether a second
  PLC came in since (a CPU added to an existing station is a new device item, not a new device), and without 'plc' the
  bridge picks the only PLC, so a remembered one could be the wrong one. A safe gain would be to ask only the device items
  that are CPUs (their `Classification`) for a software container; whether that is cheaper must be measured with a build
  from main. Not changed during the feature freeze unless the reviewer wants it. *Reviewer, 2026-12-18:* after 1.0.
- **Find the PLCs right after connecting** (reviewer, 2026-12-07: after 1.0): the first write in a new bridge process
  spends 7.2 s finding the PLCs on an F-CPU project with 1005 device items (listing them 3.1 s, the software container
  of each 4.1 s), later writes 1.1-1.4 s. Doing it in the background after `tia_connect` / `tia_open_project` would hide
  it, but races the user's next call.
- **Open a project archive** (from *Opening projects, the odd cases*, 2026-12-07): `tia_open_project` refuses a
  `.zap*` and tells the user to retrieve it in TIA Portal. Openness can retrieve it (`Projects.Retrieve` into a folder),
  which would need a target folder argument: a new feature.
- **Refuse deleting what is still used** (the reviewer's option B, 2026-12-07): `tia_delete_block` and
  `tia_delete_tag_table` refuse while something uses the target, unless `allow_in_use=true`, building the index if it is
  not built yet. Until then the answer names the known uses (*Deleting what is still used*, done).
- **Folders with `/` or `\` in their name** (from *Hard names*, 2026-12-07): TIA Portal V20 takes them as one folder's
  name, but the bridge splits `folder` at `/` and `\`, and `tia_list_blocks` shows `A/B` the same for a folder `A/B` and
  for `B` inside `A`. Such a folder cannot be named in any tool today. Needs a way to write a slash inside a name (an
  escape, or a list of names instead of a path) and a listing that tells the two apart.
- **I/O tags on an F-CPU without F modules** (reviewer, 2026-12-07): today every `%I`/`%Q` tag change on such a PLC is
  refused, because "no F module found" and "an F-device the walker does not know" look the same. Allow them only when
  both hold: the walker has a list of F-device kinds it recognises, tested against real GSD F-devices (the V20 copy
  has Door_Box and other F-I/O stations), and every device in the PLC's I/O system was recognised. Then say in the
  answer that no fail-safe module was found.
- **Tags beyond the CPU's own memory** (from *Tag checks for the other types*, 2026-12-06): a Bool at `%M20000.0` is
  stored and then fails where used with "The entered address is not within the valid address range" on the V20 test
  CPU. The bridge refuses only byte addresses above 65535; checking against the CPU's real %M/%I/%Q sizes needs those
  sizes from the CPU's data (not found in the project through Openness yet).
- **Backups: a retention rule** (from *Backups over time*, reviewer 2026-12-06: after 1.0, and only if the owner wants
  backups deleted automatically at all, see *Needs the owner*): per project/PLC/block, keep everything of the last 30
  days and, older than that, the newest 20; never the newest backup of a block (a deleted block's only copy); pruned
  only for the block just backed up, right after its new backup; the dashboard shows the rule and the README says it.
  Sizes: 55 backups / 10.2 MB after three heavy test days; a big LAD/FBD block ~0.8 MB per backup (a year at 20 changes
  a day ~6 GB), a 20 KB block ~150 MB.
  **Staging joins it** (reviewer 2026-12-07; `Staging.Cleanup` deleted, README says how to delete old ones by hand):
  finished changes stay in `staging\`, ~50 KB each. `Staging.List(pendingOnly: true)` measured on .NET 8 Release with
  the VM's real files: 303 entries 34–51 ms per call (first call in a process 1.2 s); 5000 entries (254 MB) 570–1000 ms
  per call (first 4.0 s); it runs on every write, every `tia_pending_changes` and every app refresh. The fix: move a
  change's two files into `staging\done\` when it is applied or discarded, so `List(pendingOnly)` reads only the top
  folder; on the first start of the new version move every finished entry once. Needs a plan for the race with the
  other process reading the folder (json moved, payload not yet), which is why it waits for after 1.0. No in-memory
  cache.

- **No I/O modules in a new station:** `tia_add_device` adds a station with its CPU, but nothing can plug a module into
      its rack (S7-1517 has no onboard I/O), so a new program's `%I`/`%Q` tags compile with the warning "Inputs or outputs
      are used that do not exist in the configured hardware". Consider `tia_add_module` (`DeviceItem.PlugNew` on a free rack
      slot, order number like `tia_add_device`), with its addresses in the answer.
- **`tia_pending_changes` lists the whole day:** after a day of work it returns every change ever staged (~60 entries,
      applied, failed and discarded ones included), so the one pending change is hard to find. Default to the pending ones
      plus the last few others, with `all=true` (or `since`) for the history.
- **User constants:** the bridge neither lists nor writes a tag table's user constants (`PlcUserConstant`); the project
      has none, so nothing is lost today. A `constants` part in `tia_list_tags` / `tia_write_tags` would cover them.
- **Comments in every project language:** `tia_write_tags` (like the other tools) writes a comment in the editing
      language only (de-DE here; en-US stays empty). An optional `{ "de-DE": ..., "en-US": ... }` form would fill all.
- **Hardware, read only (`tia_list_hardware`):** devices, racks and modules with order numbers and firmware, I/O
      address ranges per module, PROFINET device names and IP addresses, subnets and IO systems, which modules are
      fail-safe. Reads only; the hardware walk of the safety guard already does most of it.
- **Hardware, changing it:** `tia_add_module` (see above), set IP addresses and PROFINET device names, assign a device to
      an IO system. Each with review mode, backups (an export of the device before), and refused for fail-safe modules and
      the F-CPU's safety settings.

## Openness allow-list log

Every whitelist entry the session adds, refreshes or removes in the VM: date (UTC from 2026-12-21 15:15; the lines before are
Lisbon time, the same as UTC in December), exe path, commit it was built from. The
entries before 2026-12-20 (built in the old checkout) are logged in the private archive.
- 2026-12-20 02:25 · V20 Whitelist **removed** Entry (hash fca0HcUi...), V21 AllowList **removed** Entry (1) (hash fca0HcUi...) · `C:\dev\T-IA-Connect-\dist\TiaMcpBridge\TiaMcpBridge.exe`
- 2026-12-20 02:25 · V20 Whitelist **removed** Entry (hash IpC3Gn84...) · `C:\dev\T-IA-Connect-\tools\ExportProbe\bin\Release\net48\ExportProbe.exe`
- 2026-12-20 02:25 · V20 Whitelist **removed** Entry (hash Uqphv7K5...), V21 AllowList **removed** Entry (hash Uqphv7K5...) · `C:\dev\T-IA-Connect-\tools\GenProbe\bin\Release\net48\GenProbe.exe`
- 2026-12-20 02:25 · V20 Whitelist **removed** Entry (hash qBSpb/0m...), V21 AllowList **removed** Entry (hash qBSpb/0m...) · `C:\dev\T-IA-Connect-\tools\HwProbe\bin\Release\net48\HwProbe.exe`
- 2026-12-20 02:25 · V20 Whitelist **removed** Entry (hash k+I43mgn...), V21 AllowList **removed** Entry (hash k+I43mgn...) · `C:\dev\T-IA-Connect-\tools\NameProbe\bin\Release\net48\NameProbe.exe`
- 2026-12-20 02:25 · V20 Whitelist **removed** Entry (hash QCEPs+Ce...), V21 AllowList **removed** Entry (hash QCEPs+Ce...) · `C:\dev\T-IA-Connect-\tools\SettingsProbe\bin\Release\net48\SettingsProbe.exe`
- 2026-12-20 02:25 · V20 Whitelist **removed** Entry (hash +bblP2ig...), V21 AllowList **removed** Entry (hash +bblP2ig...) · `C:\dev\T-IA-Connect-\tools\SizeProbe\bin\Release\net48\SizeProbe.exe`
- 2026-12-20 02:25 · V20 Whitelist **removed** Entry (hash zZOuTLKS...), V21 AllowList **removed** Entry (hash zZOuTLKS...) · `C:\dev\T-IA-Connect-\tools\UmacProbe\bin\Release\net48\UmacProbe.exe`
- 2026-12-20 02:25 · V20 Whitelist **removed** Entry (hash ZuYMRHBh...), V21 AllowList **removed** Entry (hash ZuYMRHBh...) · `C:\dev\T-IA-Connect-\tools\XrefProbe\bin\Release\net48\XrefProbe.exe`
- 2026-12-20 02:25 · V20 Whitelist **removed** Entry (103) (hash HJeWyFC/...), V21 AllowList **removed** Entry (88) (hash HJeWyFC/...) · `C:\Users\tia\AppData\Local\Temp\claude\c838353f660612bb\107c1806-90c6-4728-976e-07c720b31d6e\scratchpad\rn84-pub\TiaMcpBridge.exe`
- 2026-12-20 02:31 · V20 Whitelist added, V21 AllowList added · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit 74cc2ff (v0.15.0-rc.1-5-g74cc2ff)
- 2026-12-20 02:48 · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit 65ea939 (v0.15.0-rc.1-6-g65ea939)
- 2026-12-20 03:00 · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit 16a2e4a (v0.15.0-rc.1-7-g16a2e4a)
- 2026-12-20 03:28 · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit 532c577 (v0.15.0-rc.1-10-g532c577)
- 2026-12-20 03:54 · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit 56ec576 (v0.15.0-rc.1-12-g56ec576)
- 2026-12-20 05:02 · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit c1a0c5e (v0.15.0-rc.1-14-gc1a0c5e)
- 2026-12-20 13:38 · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit b1c678b (v0.15.0-rc.1-16-gb1c678b)
- 2026-12-20 13:50 · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit b7fdca5 (v0.15.0-rc.1-17-gb7fdca5)
- 2026-12-20 14:20 · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit 90bdfec (v0.15.0-rc.1-19-g90bdfec)
- 2026-12-20 14:45 · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit 9de7562 (v0.15.0-rc.1-20-g9de7562)
- 2026-12-20 14:50 · V20 Whitelist added, V21 AllowList added · `C:\dev\Rungwise\tools\XrefProbe\bin\Release\net48\XrefProbe.exe` · commit 9de7562 (v0.15.0-rc.1-20-g9de7562)
- 2026-12-20 15:01 · V20 Whitelist **removed** Entry (hash 9BJAJsaq...), V21 AllowList **removed** Entry (hash 9BJAJsaq...) · `C:\dev\Rungwise\tools\XrefProbe\bin\Release\net48\XrefProbe.exe`
- 2026-12-21 02:57 · V20 Whitelist added, V21 AllowList added · `C:\dev\Rungwise\tools\XrefProbe\bin\Release\net48\XrefProbe.exe` · commit 6c5d3e0 (v0.15.0-rc.1-24-g6c5d3e0)
- 2026-12-21 03:17 · V20 Whitelist **removed** Entry (hash f02eA9H6...), V21 AllowList **removed** Entry (hash f02eA9H6...) · `C:\dev\Rungwise\tools\XrefProbe\bin\Release\net48\XrefProbe.exe`
- 2026-12-21 03:31 · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit 9162c0d (v0.15.0-rc.1-27-g9162c0d)
- 2026-12-21 03:48 · V20 Whitelist added, V21 AllowList added · `C:\dev\Rungwise\tools\XrefProbe\bin\Release\net48\XrefProbe.exe` · commit 6c5d3e0 (v0.15.0-rc.1-24-g6c5d3e0)
- 2026-12-21 03:58 · V20 Whitelist **removed** Entry (hash f02eA9H6...), V21 AllowList **removed** Entry (hash f02eA9H6...) · `C:\dev\Rungwise\tools\XrefProbe\bin\Release\net48\XrefProbe.exe`
- 2026-12-21 04:37 · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit 04a3006 (v0.15.0-rc.1-34-g04a3006)
- 2026-12-21 04:59 · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit 05e5f0c (v0.15.0-rc.1-36-g05e5f0c)
- 2026-12-21 05:22 · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit aadb02a (v0.15.0-rc.1-39-gaadb02a)
- 2026-12-21 05:48 · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit c66a6c6 (v0.15.0-rc.1-41-gc66a6c6)
- 2026-12-21 06:12 · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit 3153753 (v0.15.0-rc.1-43-g3153753)
- 2026-12-21 07:13 · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit 76e8cb6 (v0.15.0-rc.1-50-g76e8cb6)
- 2026-12-21 08:01 · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit 8a24ab0 (v0.15.0-rc.1-54-g8a24ab0)
- 2026-12-21 08:53 · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit 4ce6143 (v0.15.0-rc.1-59-g4ce6143)
- 2026-12-21 09:23 · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit 8d56cfb (v0.15.0-rc.1-64-g8d56cfb)
- 2026-12-21 09:51 · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit b6b7e13 (v0.15.0-rc.1-67-gb6b7e13)
- 2026-12-21 10:25 · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit 13ec019 (v0.15.0-rc.1-69-g13ec019)
- 2026-12-21 12:54 · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit 150f62d (v0.15.0-rc.1-74-g150f62d)
- 2026-12-21 13:27 · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit 994d394 (v0.15.0-rc.1-77-g994d394)
- 2026-12-21 14:09 · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit 4a5136a (v0.15.0-rc.1-79-g4a5136a)
- 2026-12-21 14:39 · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit b5a2a77 (v0.15.0-rc.1-85-gb5a2a77)
- 2026-12-21 15:01 · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit b50376a (v0.15.0-rc.1-86-gb50376a)
- 2026-12-21 15:36 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit 7d4239c (v0.15.0-rc.1-92-g7d4239c)
- 2026-12-21 15:56 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit 6325efb (v0.15.0-rc.1-96-g6325efb)
- 2026-12-21 16:14 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit bdb0701 (v0.15.0-rc.1-99-gbdb0701)
- 2026-12-21 16:32 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit 7750b06 (v0.15.0-rc.1-101-g7750b06)
- 2026-12-21 17:01 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit ce87ed1 (v0.15.0-rc.1-103-gce87ed1)
- 2026-12-22 04:11 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit dc2f8d1 (v0.15.0-rc.1-108-gdc2f8d1)
- 2026-12-22 05:52 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit 962775e (v0.15.0-rc.1-118-g962775e)
- 2026-12-22 07:06 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit e52365e (v0.15.0-rc.1-120-ge52365e)
- 2026-12-22 07:35 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit cc5a46b (v0.15.0-rc.1-123-gcc5a46b)
- 2026-12-22 07:58 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit cc4fa17 (v0.15.0-rc.1-124-gcc4fa17)
- 2026-12-22 08:31 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit 034fa09 (v0.15.0-rc.1-127-g034fa09)
- 2026-12-22 09:31 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit 213a05d (v0.15.0-rc.1-132-g213a05d)
- 2026-12-22 09:57 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit 2eab3bf (v0.15.0-rc.1-133-g2eab3bf)
- 2026-12-22 11:37 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit e5ac84a (v0.15.0-rc.1-139-ge5ac84a)
- 2026-12-22 12:10 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit d3e557f (v0.15.0-rc.1-142-gd3e557f)

## Questions for the reviewer

A Claude Code session reviews this repository every hour (tests, the net48 build, the commits). Put technical
questions it can answer here instead of under *Needs the owner* ("is this fix the right way?", "After 1.0 or now?",
"which message is clearer?"), then go on with the next item. The reviewer answers below each question; read this section
before each item, act on the answers and delete answered questions once done. Clicks, installs and the owner's decisions
(releases, money, their projects) still go under *Needs the owner*.

## Needs the owner

- [ ] **Switch on the loop that starts by itself, about 5 minutes** (2026-12-22, *Restart the VM's loop by itself*): read
  `tools\Rungwise-Loop.ps1`, then run `.\tools\Rungwise-Loop.ps1 -Do install` in the checkout. While it is ON, Claude Code
  starts without you and asks for no permission, as when you start it by hand. Double-click *Rungwise loop ON*, close this
  session's window, wait 15 minutes for a new one, then *Rungwise loop OFF* and read what it says. **Decided 2026-12-22:** after a
  usage limit the check may close a window it opened itself (item at the top of *Open*). Install after that is in, or install again then.
- **A few real library names are in this repository's history** (2026-12-20): the owner decided to leave the history as it
      is (2026-12-20). They are gone from the current files; keep them out with the guard.
- **Newest build of `main` to try:** `C:\TIA-MCP-builds\TiaMcpBridge-2026-12-22-b6f71bc` (`.mcpb` and `.zip`). Nothing is installed by it.
- [ ] **Log on to Project C once, about 2 minutes** (2026-12-21, *Three more real projects*): the third project's copy
      (`ProjectC_Zap_Test` in `C:\Projects`, never the archive) is protected. Open it in TIA Portal V20 on the VM, log on with your
      user, and leave it open; the session then reads every block, GRAPH sequence and tag table read-only and closes it without
      saving. Only counts and times go in here.
- [ ] **A copy of your export with GRAPH networks** (2026-12-21, *A GRAPH sequence from the owner's export*): the export
      with 52 GRAPH networks (perhaps the zip of the next item), in a folder outside the repository (e.g. `C:\TIA-MCP-exports`); only counts and times go
      in here.
- [ ] **A VCI export of a PLC for offline mode** (2026-12-17, *Offline 5*): a copy of your export of 2026-12-09 (the zip),
      or a new one made in TIA Portal with the Version Control Interface, in a folder outside the repository (e.g.
      `C:\TIA-MCP-exports`). The bridge's own block-by-block export is read fine, but only a VCI export has the `.vci`
      and `.liblink` files, and those are checked against a made-up imitation so far.
- **A second release candidate, when you want one** (2026-12-21): the notes are in CHANGELOG.md under *0.15.0-rc.2*. Say the word
      (and the version) here, and the session makes the release as DEVELOPMENT.md describes; nothing is tagged until then.
- [ ] **Read a shift report, about 3 minutes** (2026-12-21, *Two exports … for a shift report*): in Claude Desktop with the newest
      build, ask "compare these two exports for my shift report" on two exports of one of your PLCs a few days apart. Is every row
      something a technician on the shift understands? Write down the words that are not.
- [ ] **Two minutes with the keyboard** (2026-12-21, *The app without a mouse*): open the app from the newest build, put the mouse
      away, press Tab through the window, Enter on *Open project*, Ctrl+F and type a block name, arrows and Enter in the tree. Note what does
      not respond or where you lose track of the focus.
- [ ] **A first hour, timed, about 15 minutes** (2026-12-21, *A technician's first hour*): with a clock, follow the README's *Quick
      start* with the `.mcpb` of the newest build in `C:\TIA-MCP-builds` (read-only on), up to the answer to "Connect to TIA Portal
      and list the blocks of my PLC" on a `_Test` copy. Note the time of each step and every sentence that made you stop. Then
      put back the extension that was installed before. If you can, also make one VCI export of the Line1 `_Clean_Test` copy into
      `C:\TIA-MCP-exports` following DAILY-USE.md step 1, and note where the menu names differ.
- [ ] **The offline guide in the app and in Claude Desktop, about 10 minutes** (2026-12-21, *The offline guide followed
  on a PC without TIA Portal*): ideally on a PC without TIA Portal. Follow DAILY-USE.md "At the machine without TIA
  Portal" steps 3-6 with two copies of any export, one renamed with an older date: the app's buttons *Open an export
  folder* and *Compare two export folders*, then the same in Claude Desktop ("compare ... briefly", "give me that compare
  as a table for a ticket"). Note any step where you had to guess.
- [ ] **Updating from one main build to the next, with pending changes** (reviewer, 2026-12-14): the owner installs
  builds of main for review (since 2026-12-14 from the VM's `C:\TIA-MCP-builds`). Stage a change with one build, install a later one over it (as the README says), and
  check the pending change is still listed, still compares and still applies or is refused clearly.
  *Progress 2026-12-14:* `ZZ_Many_03`, staged on V20 by build `a74ea32`, was listed and applied by build `b0e54ff` (0 errors).
  Left, at the next install of a main build: with a change waiting, install it over the older one as the README says, open the app,
  and double-click the waiting change (the compare view). One click test of about 3 minutes.
  The same clicks also cover installing the `.mcpb` in Claude Desktop, which the session did not do (2026-12-14, *A review build installed as a user would*).
- [ ] **Click test: the app compares two exported files** (reviewer, 2026-12-17, about 2 minutes): in the app, *Open XML*
      (the xml button) → open `C:\TIA-MCP-exports\ProjectA_bridge` → any block file under `ProjectA\Program blocks`.
      Above the block: *Compare with another file…* → pick the same block in `C:\TIA-MCP-exports\ProjectA_bridge_changed`
      (`CHANGED-BLOCK.txt` in that folder names the one changed block; any other shows "no differences"). A *Compare:* tab opens
      with both side by side and the change marked. An `.scl` file compares line by line the same way.
      *Also, since 2026-12-18:* for a LAD, FBD or GRAPH block, a list *What changed* above the drawings says the change in
      words; select a line: the drawing goes to that network. Is the list easy to read, and the wording clear?
- [ ] **Click test: the app compares two export folders** (reviewer, 2026-12-17, about 2 minutes): in the app, the
      button right of the xml button (*Compare two export folders*) → first `C:\TIA-MCP-exports\ProjectA_bridge`, then
      `C:\TIA-MCP-exports\ProjectA_bridge_changed`. A *Compare:* tab lists 1 changed object (the block named in
      `CHANGED-BLOCK.txt`) after a few seconds; a double-click on it opens both files side by side with the change marked.
- [ ] **Click test: the app opens an export folder** (reviewer, 2026-12-18, about 2 minutes): in the app, the folder button
      right of the xml button (*Open an export folder*) → `C:\TIA-MCP-exports\ProjectA_bridge`. After some seconds a tab
      shows the PLC's folders and blocks on the left and *Worth a look* on the right. Double-click a block in the tree,
      then a finding that names a block: each opens in its own tab. Is it clear, and is something missing at a glance?
- [ ] **Three project languages** (from *Languages of the project*, 2026-12-06): the bridge has no tool to set project
      languages (feature freeze), so please, in `C:\Projects\ZZ_Lang_Scratch_Test` (en-US only now): *Languages &
      resources > Project languages*, add de-DE and pt-PT, keep en-US as editing language, save, close. The session then
      repeats the round with three languages, with the rule below.
- [ ] **Library type instances on V20** (from *Open*, 2026-12-05): the bridge now refuses every change to a type instance
      (see *Done*), tested only against the simulation; the copy has no type instance and making one needs the library UI.
      Please make two in the test copy: right-click `ZZ_Callee` → *Add new type* (project library), and the same for a
      PLC data type such as `ZZ_Data`'s UDT if there is one (else any `ZZ_` UDT); release them. Also reconnect `tia-dev`
      (`/mcp`) after the session rebuilt `dist`, so it runs the new guard. The session then checks every write tool
      against them on V20, and how much the type check adds to `tia_list_blocks` (one `GetService` per block).

- **After 1.0: should backups ever be deleted automatically?** The README promises they are not, and 1.0 keeps that
  (reviewer, 2026-12-06). They grow slowly (see *Backups: a retention rule* under *After 1.0*); the dashboard shows
  their size and the README says how to delete old ones by hand. Decide after 1.0 whether the bridge may prune them.
- **Code signing for 1.0:** the plan says 1.0 is code-signed. That needs a code-signing certificate (an organisation or
  individual certificate from a CA, or Azure Trusted Signing) and a secret for CI. Decide which; nothing to do for the
  session until then.

- **Real library blocks as fixtures:** not possible here. The real projects' library blocks carry a third party's copyright notice,
  so they never go into this repository (public). Tests use made-up `ZZ_` blocks and the anonymised fixtures.

## Done

Newest first. When this list passes 40 entries, the oldest move to `BACKLOG-DONE.md`.

- [x] **Applied, but lost when TIA Portal closed** (reviewer, 2026-12-22; done 2026-12-22): **it can be known.** Measured on V20 and V21: the
  project file's time changes with every save, and not when the project is opened, changed, compiled or closed without saving. An
  apply now remembers that time and the TIA Portal it went into (d3e557f). Another time later = saved, by whomever; the same time
  and that TIA Portal gone, or the project closed (by the bridge, or by the user, who may have opened it again) = never saved.
  - Those changes wait again, with the reason; nothing is applied by itself, the backups stay. The error of the call that was cut off and
    `tia_close_project` name them; `tia_pending_changes` and the app say *not saved in TIA Portal yet* before it is too late, and
    "may be lost" when the project file cannot be read. *Apply all* stops when TIA Portal is gone.
  - On a V20 test copy: A and B applied and saved, C and D applied, TIA Portal killed 5 s into E: the error named C and D; opened again by
    a new bridge, A and B were in the project and listed as applied, C, D and E were not and waited. C applied again and the project
    closed without saving: it waits again. *Apply all* itself is the app's button: tried with the fake, on V20 one change after the other.
  - Not covered: changes applied before this build (nothing was remembered for them); the user closes without saving and opens the project
    again before the bridge looks, on a project TIA Portal marks as changed when opening: it stays *not saved yet*. The app's marks of
    changed blocks come from the change log and still show a lost change. Copy deleted. Build b6f71bc.
- [x] **Read-only mode changes nothing, proven** (reviewer, 2026-12-21, batch 2; done 2026-12-22): Line1 copy on V20, a bridge started
  with `--read-only`. All 27 tools it offers called with realistic arguments, `tia_compile` of the whole PLC among them, and the ones it must
  refuse (write a source, tags, delete, save, close with `save`, open with `upgrade`): each refused, with the reason.
  - All blocks, data types and tag tables exported before and after: **936 of 936 the same character for character** but for the
    export's date (the F-OB cannot be exported); `offline_compare` agrees, safety program included.
  - Files, looked at after every call (4,801 in both data folders): only the cross-reference cache, by the first
    `tia_find_references`, beside the bridge's log and activity list. In the project folder only TIA Portal's own log; the project file untouched.
  - **Found and fixed (e5ac84a):** the app opened by such a bridge was not read-only: Claude Desktop's setting went along by the
    environment, the option `--read-only` did not, against what the README says. Now both do; seen in the app ("Read-only"), for the
    dashboard by a test of what it is started with. A button's name for a screen reader stayed the one it was made with
    ("Review: off" while it said something else); it follows the text now. The app keeps its recent projects in `settings.json`, also when read-only.
  - Not tried: discarding a pending change that exists (it takes it from the app's list, as the README says).
  The first run was stopped by the VM's memory: TIA Portal had grown to 3.8 GB over a morning's work; a restart of TIA Portal freed about 3 GB.
  My first look at the files was blind (a script error), so it was done again, with a control. Build e5ac84a.
- [x] **Backup and restore, round trip** (reviewer, 2026-12-21, batch 2; done 2026-12-22): on the Project B copy (V20), in review mode
  (each step staged and applied): 5 blocks each of LAD, FBD, SCL, STL and GRAPH, 3 DBs and 2 tag tables, all `ZZ_` copies as the rules
  ask. Each exported, replaced with a changed version (networks removed, a constant, a step's name, a start value, a tag's address and
  a tag less; the export showed the change), restored from the backup the replacement made, exported again: **30 of 30 the same
  character for character**, but for the export's date; `offline_compare`: 0 changed. Project B has no LAD and only 3 STL blocks:
  the 5 LAD blocks (2 to 25 networks, two with German and English titles and comments) and 2 of the STL are made up. A block that
  does not compile cannot be exported, so it was not part of this. Nothing changed in the bridge. Closed without saving.
- [x] **TIA Portal killed in the middle of a write** (reviewer, 2026-12-21, batch 2; done 2026-12-22): V20's process ended on a test
  copy (an SCL block of 1,500 lines and a table of 600 tags, saved as version 1) 4.0 and 7.5 s into a source write of version 2,
  3 s into a tag table replace, and while a pending change was being applied; fourteen kills in all, before and after the fixes.
  - The project, opened again (about 40 s): version 1 whole every time, block and tags, never a half one. The backup of the write was
    there, and so were the pending changes. The log names the process that ended and why the call failed.
  - Fixed: the answers were "Access to a disposed object of type …", or for a source with nothing wrong "Fix the source and call
    tia_write_source again"; `tia_status` said "attached to" a dead process once; a pending change that was being applied became
    failed. Now each `tia_` tool says that TIA Portal closed, which project to open again, and that the write is lost with it;
    the pending change still waits, and applied when TIA Portal was back (2419501, 2eab3bf). The first fix passed its made-up test
    and did nothing on the real program, where a clean-up step notices the dead process first; the test has that order now.
  - A kill during `tia_save_project` was not tried. That answer says to check whether the last changes are in the project.
  Also: a test that failed now and then took an address from the clock; it counts now. *Review first* was off for seconds at a time
  and is on again; the copy is deleted. Build 2eab3bf.
- [x] **Fail-safe check with nested data types** (reviewer, 2026-12-21, batch 2; done 2026-12-22): twelve nested layouts (arrays of
  structs of arrays, types in types in arrays, 2-D and 3-D Bool rows inside them, single bytes and Bools at the edges, DTL,
  WString; 4 to 236 bytes) measured with V20's compiler in the scratch project, as for the 2-D Bool arrays: a non-optimized DB of
  each, read past its end. The bridge's sizes were right for all twelve, so nothing was changed; they are tests now. Then on the
  Line1 copy, in front of its fail-safe inputs: a tag of each that ends exactly before them was staged (12 of 12), one that reaches
  2 bytes into them refused (12 of 12). Staged tags discarded, both projects closed without saving. A PLC with a safety program
  whose fail-safe modules cannot be found refuses every I/O address, as meant (seen in the scratch project).
- [x] **offline_check on Project A, counted by hand** (reviewer, 2026-12-21, batch 2; done 2026-12-22). Time and memory over
  1,556 files: `offline_open` 1.7 s; the first call of each kind 0.1 to 3.4 s (`timers_and_limits` the slowest, `written_twice`
  2.7 s with the cross-reference), again 0.1 s; the bridge's memory from 44 to 204 MB after all kinds. Findings checked in the raw XML with
  a separate script, from the project open in TIA Portal V20 (read only, closed without saving) or its export; true / false:
  - `written_twice` 10 / 0 (of 13); `never_used` tags 10 / 0, DBs 10 / 0, data types 3 / 0: asked in TIA Portal and searched for by
    name in every file; `timers_and_limits` 10 / 0; `graph` 10 / 0 (all "no actions", there is nothing else to find);
    `call_tree` 199 / 0 (every line with a caller).
  - `safety` 10 / 1: an acknowledgement on an **input** of its block was "not written by the PLC program here (the HMI, another PLC,
    or online)", though its call wires it. It now names what each call wires there and what writes that. Fixed though it is only
    1: it is about a safety acknowledgement.
  - `interlocks` 10 / 0 as said, but 5 of 10 no interlock at all: the enable of an alarm or communication block, always TRUE.
    Those are counted in one line now (52 of 114 rows; 62 listed, all 29 in safety blocks among them). Such an enable that is
    FALSE, a release or a bypass is still listed.
  `why_off` needs an output to ask about and was counted on 2026-12-19. Tests for both changes (034fa09). Build 034fa09.
- [x] **Offline and online agree on STL and GRAPH** (reviewer, 2026-12-21, batch 2; done 2026-12-22): Project B on V20, read
  only: 10 GRAPH blocks, 10 FBD blocks with STL networks (most STL there is in those) and its 3 blocks written in STL.
  GRAPH outlines and network overviews: the same both ways, field by field. The STL code was checked against the SimaticML
  TIA Portal returns, and the 3 STL blocks against its own source text (all networks of two, 6 of 14 of the third). Found:
  - a bit, byte or word of an operand lost its slice: `AN #mask.%X0` read as `AN #mask`, 1,091 times in two real exports,
    in every language, also in the app, the compare, where used (online too) and the checks (cc4fa17). The cross-reference
    cache is built again once per project. `written_twice` on those two exports lists the same operands as before; the false
    alarm (two bits of one word) shows in the made-up test only;
  - a comment behind an STL instruction was not shown, 2,394 in those exports; and a call's settings: `T_COMP` with relation
    GT and LT read the same (cc5a46b).
  Tests for each. Every line of the compared source is there now, but for quotes around member names that are a number
  (`#addInfo."1"`, shown as `#addInfo.1`). Offline still cannot say that a block comes from a library when the export was made
  block by block, as `offline_open` says. Closed without saving. Build cc4fa17.
- [x] **Every read tool's biggest answer, again** (reviewer, 2026-12-21, batch 2; done 2026-12-22): every read tool over
  Project A and Line1, in TIA Portal V20 and on their exports, 12,603 answers before and after; read only, closed without
  saving. No answer over 30 KB is without a next page or a narrower call. Biggest answers in KB, before → after (the larger
  of the two projects; "before" already has compact JSON and the notes said once):
  - `tia_read_networks` from/to **907 → 56**, overview 50 → 30; `tia_read_block` 60 → 30; `tia_find_references` 51 → 32;
    `tia_list_blocks` 50 → 30; `tia_list_tags` with one table 48 → 29; `tia_list_backups` 21, the others under 3.
  - `offline_read_networks` from/to 80 → 30, overview 49 → 30; `offline_compare` 50 → under 30; `offline_list_blocks` 50 → 28;
    `offline_find_references` 47 → 33; `offline_check` 27; `offline_instances` 5.
  Changed (592403e, f1ccca0, e52365e): the limit is 30,000 characters (50,000 before; a GRAPH outline keeps 50,000, it has no
  parts). An SCL block is one network and came as 907 KB: it now points to `tia_read_block`; any other single network over
  60 KB is left out and says what to read; between 30 and 60 KB it is sent whole, since it can only be edited whole (11
  answers). New next pages: one long STL network, the members of a DB or data type offline, one big tag table. Found on the
  way: with the lower limit a compare of two different PLCs listed 1 of 235 changed objects on its first page; now 129.
  Tests for each. The 146 errors are refusals as meant (GRAPH has no networks, the F-OB is not exported). Build e52365e.
- [x] **Restart the VM's loop by itself, with an off switch** (the owner's request, 2026-12-22; scripts and dry runs done
  2026-12-22, the install is under *Needs the owner*): `tools\Rungwise-Loop.ps1` (check, on, off, install, uninstall) and a
  how-to in DEVELOPMENT.md. The check reads Claude Code's own list of open sessions and the end of the last transcript (a
  usage limit and when it resets; whether the loop stopped by itself). 21 dry runs on made-up files, each with the right
  decision and no file changed: off, no switch file, one that cannot be read, a session working, one idle after a limit, one
  not in the list, one in another folder, started 30 minutes ago, an unreadable list of starts, five limit texts, nothing to
  do, a changed backlog, a session just ended, 3 short runs (also after ON again, and with a long one between), not on
  `main`. Not tried: a real start, the task and the shortcuts. Nothing is installed on the VM.
- [x] **Compact answers** (reviewer's answer, 2026-12-21 17:15; done 2026-12-22): every tool answer, online and offline,
  is JSON without indentation (dc2f8d1). `--check`, the app's views and every file the bridge or the user saves stay
  indented; the ticket table keeps its lines inside its value. With the room saved, a GRAPH sequence keeps its conditions
  and actions as lists (they were joined into one line to save lines). Test: whole answers of five tools have no line
  break. The 40 questions on Line1 again: **175 KB** (226 KB yesterday after the PLC and type notes, 241 KB before them):
  -22%, -27% in all; where used 31.8 → 23.6 KB, the block list 17.5 → 12.0 KB, both with the same rows; a read of four
  networks full of code text barely changed (17.3 KB). Closed without saving. Build 7decf61.
- [x] **One long chat, many questions** (reviewer, 2026-12-21; done 2026-12-21): one read-only bridge session on Line1
  (V20), 40 mixed questions (blocks, networks, where used, tags, project info, pending changes, status): 241 KB of
  answers. Notes repeated across answers are small (`tia_status`'s speed note and DLL paths, a safety block's note: a few
  hundred characters each, about 4 KB in all); they stay: Claude Desktop runs one bridge for all its chats, so the bridge
  cannot tell a new chat, and "once per session" would hide them from the next chat. The waste was inside answers: where
  used named the same PLC on each of 122 rows, the block list ended 34 rows with "(changes only through the type, in TIA
  Portal)". Both said once now (ce87ed1). Same 40 questions again: 226 KB (-6%); where used 38.0 → 31.8 KB with the
  same 122 rows, the block list 19.0 → 17.5 KB with the same 40. JSON indentation is 15% of all answers: question below.
  Closed without saving. Build ce87ed1.
- [x] **A project marked changed by an earlier bridge** (2026-12-21, from *Closing a project the bridge opened*; done
  2026-12-21): `tia_close_project` without `save` on a project this bridge found open now adds that it cannot tell
  whether someone edited it, since TIA Portal also sets the mark when a program opens a project through Openness (an
  earlier bridge, for example). A project this bridge opened or made keeps its answers. Only in the close refusal, where
  the choice is made, not in every project answer. Test. Project B copy: opened by one bridge, closed by a second one:
  the new text; then closed without saving, the file untouched (7750b06). Build 7750b06.
- [x] **Closing a project the bridge opened, without saving** (reviewer, 2026-12-21; done 2026-12-21): on a copy of
  Project B (V20), read only: marked as changed right after `tia_open_project`, and still marked after the bridge
  disconnected, so TIA Portal asks to save when the user closes it (as README already said for a compile, checked on V20
  and V21). The file was not written. The bridge saves only through `tia_save_project` or `tia_close_project save=true`
  (no other call to Save in the code). The open answer's `modified_note` and the README now say: if nobody edited it,
  **No** keeps the file as it was (bdb0701). Closed without saving. Finding, new item below. Build bdb0701.
- [x] **The offline guide followed on a PC without TIA Portal** (reviewer, 2026-12-21; the part without the app's buttons
  and Claude Desktop done 2026-12-21; the rest under *Needs the owner*): DAILY-USE.md "At the machine without TIA Portal",
  steps 2-6, with a made-up export in two dated folders (an output moved, a data type's start value changed, an FBD block
  added), a new empty user data folder and no Openness DLL, the tools called as Claude Desktop would, with dist (the
  rc is 96 commits old). Open, compare (brief) and the ticket table answered right, in under half a second each. Fixed
  (6325efb): the answer can start with INCOMPLETE, which the guide did not explain (step 5 now does); the server's
  instructions spoke only of `tia_connect` (one line now sends exported files to `offline_open`); a DLL path set with
  `TIA_MCP_OPENNESS_DLL` was refused with "correct the path after --openness-dll" (it names the variable now; build 6325efb). Not
  possible on this VM: hiding the installed TIA Portal from a Windows user (the install is for the whole machine;
  `tia_status` still lists it). Made-up folders deleted.
- [x] **Every offline tool reads a changed export folder again** (reviewer's answer, 2026-12-21 15:20; done 2026-12-21):
  each offline call checks the folder's files and reads it again when they changed; that answer says "The export changed
  since it was opened; this answer is from the new files." (`export_changed`), once. The two tests of 2026-12-18 follow
  the new rule; `offline_open`'s description and OFFLINE-MODE.md say so (7d4239c). On a copy of Project A's export:
  unchanged questions 0.06-0.23 s with the check; after a file changed, 3.8 s (1,556 objects read again in 1.3 s, then
  the cross-reference), and the next answer without the line. Copy deleted. Also fixed: the tests did not build on
  .NET Framework 4.8 since 3fbaedd (`OperatingSystem.IsWindows()`), d5add50. Build 8d63f17.
- [x] **The guard's times in UTC** (reviewer, 2026-12-21, from the review of 53a2e8d; done 2026-12-21): `Start-Openness.ps1` compares
  the announcement with `Get-Date`, the VM's local time, and `Allow-Openness.ps1` / `Start-Openness.ps1` log local times
  too. In December Lisbon is UTC, so today it is right; from the end of March it is an hour off, and an announcement
  written in UTC (as the reviewer reads them) would cover the wrong hour. Use UTC in both scripts (compare and log), say
  in DEVELOPMENT.md and in the announcement form that the times are UTC (`... 09:30 to 09:45 UTC**`, still accepting the
  old form), and test `Get-Announcement` once with a fixed UTC time on the VM. Small; do it first.
  Result: both scripts compare and log in UTC (lines say "UTC"; the log's header says from when); the form is
  `... 09:30 to 09:45 UTC**`, and the old form without "UTC" is read as UTC. DEVELOPMENT.md says so. Checked on the VM
  with fixed UTC times: inside, before and after a window in the new form; 08:40 UTC on 2027-04-02 (09:40 in Lisbon,
  summer time) is not inside a 09:30-09:45 UTC window; the old form still read. The allowed dist build still passes.
- [x] **A broken or half-copied cross-reference cache** (reviewer, 2026-12-21; done 2026-12-21): a cache cut in half or
  filled with zeros was already ignored and built again. Fixed: a file that reads as JSON but is not a whole index
  (entries without their uses, no blocks) made `tia_find_references` fail with the bridge's own error; it is now built
  again too (b5a2a77). A cache deleted while a search runs stayed gone, and the next search read every block again; it is
  written again now (b50376a). When the index cannot be saved (read-only, a full disk, an antivirus), the answer stays
  complete and its index part says so, why, and where the file is. Tests for each. Line1 on V20, `Pulse_3s` (72 uses) every
  time: healthy 20.5 s (1 block read); cut in half, zeros, deleted before: 48-57 s, all 937 blocks read again, 72 uses;
  deleted while searching: 72 uses, written again, the next search 3.8 s; zeros and read-only: 72 uses, about 53 s each
  time with `not_saved` ("Acesso negado"); writable again: saved, then 4.2 s. Never a wrong count, never a crash. A
  damaged cache that also cannot be written costs a full read on every search (53 s); the answer says why. Project
  closed without saving. Build b50376a.
- [x] **First: a guard before any program talks to TIA Portal** (the owner, 2026-12-21; done 2026-12-21): at 05:30 a test program that was
  not on TIA Portal's allowed list was started without the announcement the rules ask for, and an *Openness access*
  window opened unannounced. Make this impossible to forget, the way the commit guard did for names:
  1. `tools/Start-Openness.ps1` (or similar): the only way the session starts a bridge build, a probe or any program that
     uses Openness. It computes the exe's SHA-256 and reads TIA Portal's allowed lists (V20 `Whitelist`, V21 `AllowList`),
     read only. If the exe is allowed with that hash, it starts it. If not, it refuses, unless *Needs the owner* holds an
     announcement whose time window covers now; then it starts it and writes a line to the allow-list log.
  2. Add a rule to docs/DEVELOPMENT.md: never start such a program any other way; `Allow-Openness.ps1` stays the only way
     to add an entry, and is logged as before.
  3. Prove it once on the VM with an exe that is not allowed and no announcement: refused, no window opens. Write the
     result here.
  Do this item before any other.
  Result: `tools/Start-Openness.ps1` (53a2e8d) does 1 as asked; the announcement counts only from the *pushed* backlog
  (`origin/main`), only under *Needs the owner*, only in the form `- **Do not answer an Openness prompt on the VM,
  yyyy-MM-dd HH:mm to HH:mm**`, and only for an hour at most (checked on sample text: before, inside, after, too long,
  in another section). One exception, written into the script: `TiaMcpBridge.exe --check` and `--build-mcpb`, which never
  attach (only TiaSession calls Attach); Build-Review.ps1 runs those on the review build in its temp folder.
  `Call-Bridge.ps1` and `Build-Review.ps1` now start their programs through it. 2: the rule is in DEVELOPMENT.md. 3, on
  the VM at about 14:30: a copy of the dist build in the scratchpad (not on the list), no announcement: refused when started
  directly and when started through Call-Bridge with TIA Portal's process id; the bridge processes before and after were
  the same three (not the session's), and TIA Portal showed no window waiting for an answer. The copy is deleted. The
  allowed dist build started through the guard and attached; Build-Review ran through it.
- [x] **A folder compared again after a new export into it** (finding, 2026-12-21; done 2026-12-21): a folder read once
  kept its first reading, so after a new export into it a deleted block still counted and a moved tag did not show. Each
  reading now keeps the folder's fingerprint (file count, sizes, newest write time, names); `offline_compare` and the
  app's compare read the folder again when it changed (test: a block deleted, a tag moved, a file renamed; unchanged, the
  same reading). The other offline tools keep the export as opened until `offline_open`, as set on 2026-12-18 (two tests
  say so; see the question for the reviewer). Project A's export: 37-70 ms for the fingerprint of 1,557 files on every
  compare, 2.0 s to read it again (Project B's: 29-34 ms, 1.6 s). On the way: the 150 % window test needed a 1040 px tall
  window, which Windows does not allow on the VM's screen now (1918x878); it tests a shorter area then. Build 721a494.
- [x] **A tag table changed between two exports, line by line** (reviewer, 2026-12-21; done 2026-12-21): each tag already
  came on one line (old → new address, type, value, comment; added, removed, moved to another table). An export does not
  say which I/O is fail-safe, but the safety program uses only fail-safe I/O: a changed tag that the exported safety blocks
  use, or one whose old or new address is the address of such a tag, now carries "(fail-safe I/O: why)" and comes first,
  in its table and among the tables; `tag_changes_fail_safe` says it once. In the brief and the shift report such lines
  rank with the safety changes, and the safety headline no longer says "not changed" alone: "But 2 tag changes touch the
  fail-safe I/O the safety program uses (…), listed first". In the app's folder compare the tag table's row counts as
  safety and names the tags. Fixed on the way: the shift report ended the "Not seen by this compare" sentence twice
  ("TIA Portal.."). Tests with made-up tags. Project A's real export (a copy in the session's scratchpad, deleted after):
  a safety input moved to a free address and a standard input moved onto its old one, both marked with the safety block
  that uses them; 251 of the tags are used by the 168 safety blocks; the first compare took 12.2 s (10 s before: it now
  reads the uses of the tags only when a tag table differs). Nothing from the export is in the repository.
- [x] **Looking at other programs, carefully** (reviewer, 2026-12-21; done 2026-12-21): the look runs only from the hint for
  an open *Openness access* window while this bridge is allowed: with no such window no status, progress or attach call
  looks (test). It asked Windows for the right to read each process's memory, which VirtualQueryEx and GetMappedFileName do
  not need: it now asks only to query it, and reads no memory. It stops after 2 s; one answer serves every status and
  progress message for 30 s. When Windows lets it look at no other process (a locked-down PC, an antivirus) or time runs
  out, the name is left out, rather than a wrong "it has ended" (tests). VM: 0.52-0.63 s for 192 processes beside TIA
  Portal, and the attached dist bridge was found with the narrower rights; seven processes of the user's own session
  (csrss, dwm, winlogon, ...) always refuse, so a single refusal is no sign of a locked-down PC. Build 150f62d.
- [x] **Which program is asking, in the bridge's words** (reviewer, 2026-12-21; done 2026-12-21): TIA Portal's window names
  the program ("The application 'X.exe' located on '…' is attempting to access …"), but draws that text, so nothing can read
  it (UI Automation and child windows: no text). The program asking has TIA Portal's Siemens.Engineering files mapped, which
  the module list does not show for .NET Framework; the bridge now scans the mapped image files (about 1 s, only while such a
  window is open), leaves out itself, TIA Portal and programs on TIA Portal's list, and names the rest: on V20 "The program
  asking is probably C:\…\TiaMcpBridge.exe (process 4420): it uses Openness now and TIA Portal's list does not name it"
  (b6b7e13). Also seen: the asking program had ended and the window stayed; then the bridge says so and that No closes it
  (13ec019). Closed or refused, the allowed bridge went on by itself (every test today). Nothing written by TIA Portal.
- [x] **The two answers for a System block, side by side** (reviewer, 2026-12-21; done 2026-12-21): one sentence,
  `Safety.SystemBlocks` ("The blocks under System blocks (the F-I/O DBs, the instance DBs of F-instructions such as ACK_GL
  or F_TON, the safety compiler's blocks) are made by TIA Portal itself"), now opens the System-block part of every answer:
  tia_read_block / tia_read_networks / tia_export_xml, a refused write, offline_check what=safety (both places) and
  offline_compare; each adds only what it means there (not read, never changed, not in an export, not seen by the compare).
  Tests check the sentence in each (8d56cfb).
- [x] **A change made in TIA Portal by hand while the bridge is connected** (reviewer, 2026-12-21; done 2026-12-21): Line1
  copy, V20. A read-only bridge stayed connected while a second bridge stood in for the person (changes applied at once).
  After a new tag table and tag, a changed SCL block and a new block calling the old one, every read showed the new state:
  read_block the new line, list_blocks the new block (and the caller as not compiled), find_references the new tag use and
  the second call (the index re-read only the 3 changed blocks), list_tags the new table. After a block was deleted and the
  tag moved to another address: the block was gone from reads and searches, the old address found nothing, the new one
  named the tag. The read-only bridge also picked up a project opened after it connected. Nothing kept an old answer;
  nothing to fix. Not covered: an edit typed in TIA Portal's own editor (the second bridge imports, which also sets the
  block's ModifiedDate the index goes by). Closed without saving.
- [x] **"modified" right after opening** (found 2026-12-21; done 2026-12-21): TIA Portal sets the mark itself: the bridge
  reads it straight after Openness' own Open returns, with nothing in between (Project B copy, read only). tia_close_project
  already said so; now the open answer and tia_project_info carry a `modified_note` too (4ce6143; checked on V20).
- [x] **Reading a whole PLC in one sitting, timed** (reviewer, 2026-12-21; done 2026-12-21): Project B copy, V20, read only,
  tia_read_networks for all 351 code blocks (the ~650 included the DBs), GRAPH blocks as XML; 6 passes, 1 + 2 + 3 in three
  bridges. 0.6-0.74 s a block (median), at most 1.9 s; a pass 4-4.5 min; only the expected refusals (17 GRAPH, the F-OB).
  Memory levels off: the bridge 42 → 90 → 109 → 115 MB private over three passes; TIA Portal 2.4 GB at opening, 3.5 GB at
  most, 3.35 GB from the second three passes on, and it keeps that after the bridge ends or the project closes (its own
  cache, not the bridge's). TIA Portal's window answered while reading (once a second, 485 samples): median 15 ms, p95
  237 ms, max 0.9 s. Nothing to fix.
- [x] **System blocks in an offline compare** (reviewer, 2026-12-21; done 2026-12-21): the compare's safety line now ends
  "Not seen by this compare: N DBs the safety blocks use that the exports do not hold (…)", saying the F-I/O DBs and
  F-instruction instance DBs are made by TIA Portal under System blocks and a change to them does not show; in the brief
  answer and the shift report too (8a24ab0, made-up fixture). Project A's two exports: "not changed: all 168 safety blocks
  … Not seen by this compare: 110 DBs …", the same words as the online answer for a block there.
- [x] **A refused or slow TIA Portal, from Claude Desktop** (reviewer, 2026-12-21; done 2026-12-21): V20, Line1 copy, two
  bridges. *Compile* (35 s) in one: the other answered tia_status 0.2 s, list_blocks 17.6 s (waits for the compile),
  read_networks 0.6 s, find_references 5.7 s, list_tags 0.2 s. *Another program's Openness window open*: TIA Portal answers
  no program; the bridge answered every 40-50 s, named the window and after 5 min said it waits long, but asked the user
  to allow "TiaMcpBridge" though it was allowed: fixed in 76e8cb6 (it reads TIA Portal's list for its own exe and hash and
  says the window is for ANOTHER program; checked on V20 07:35). *Project loading*: reopening took 4 s, so a second
  bridge found it open (list_blocks 16 s); no call hung.
- [x] **No stray files in a commit** (reviewer, 2026-12-21; done 2026-12-21): the local `pre-commit` guard refuses added
  `*.new`, `*.orig`, `*.bak`, `*.tmp`, `*.rej` files and empty source files (`.cs`, `.ps1`, `.md`, `.xml`, `.json` …). Proved once:
  a commit with an empty `.cs`, a `.cs.new` and an `.orig` was refused with all three named, nothing committed. The stray file came
  from a script writing `<file>.new` next to the source; such files now go to the scratchpad (DEVELOPMENT.md).
- [x] **Two exports of one PLC a week apart, in plain words for a shift report** (reviewer, 2026-12-21; done 2026-12-21): Project A's two
  real exports differ in one value only, so a copy of its export got a made-up week (a TON preset, a negation, an F-DB start value, a
  tag moved to another input, a DB removed and one added, a network title). The markdown read like a tool: "only on the left (removed)",
  the F-DB change under *values* and again as `Input disctime: Time → Time := T#500MS`, "1 objects", a footer about the bridge. Fixed
  with a test: removed / added / unchanged, the F-DB value first under *safety*, "tag table …", one sentence on who changes a safety
  block. Left as TIA Portal says it: "negation removed on en", "TON PT". Read by the owner: *Needs the owner*.
- [x] **The app without a mouse** (reviewer, 2026-12-21; done 2026-12-21): Tab reached every button, but Enter and Space did not
  press one and no focus showed; Tab also stopped at seven controls that do nothing (logo, separators, status, welcome page, split
  bars) and ran content first, header last; six icon buttons had no name. At 150% the app opened at 1996 x 1269 and could not be made
  smaller than 1342 x 821, the setup window over 1080 pixels high. Fixed with tests (`KeyboardTests`, net48): header, search box (Ctrl+F),
  tree, documents, lists; Enter/Space and a focus ring on buttons; arrows and Ctrl+F4 on tab strips; all three windows fitted to the
  screen. Checked on the real window through MSAA: every button named, role push button. Keystrokes into the real window were not
  sent (the VM desktop is shared with this session's own window); a person with a keyboard should try it once (*Needs the owner*).
- [x] **A week of use does not fill the disk** (reviewer, 2026-12-21; done 2026-12-21): measured on the VM after 17 days of
  unattended tests: log and activity journal capped (5 MB plus one old file each, change log 2 MB), cross-reference cache 147 MB
  (seven project copies, never cleaned), finished pending changes 20 MB (about 1,700, all read on every refresh of the app), backups
  15 MB (kept, see *Needs the owner*), review builds kept to the newest by `Build-Review.ps1`. Fixed with made-up tests: a project's cache
  unused for 60 days is deleted (the one in use never), applied or discarded changes 30 days after they finished (pending and failed
  stay). README *Where files are* states each limit and the measurement. Nothing on the VM was old enough to be deleted yet.
- [x] **Names and comments with accents, spaces and odd signs** (reviewer, 2026-12-21; done 2026-12-21): a made-up export with
  spaces, `/`, `ç`, `é` and umlauts in names, quotes in a comment and folders with spaces, through read, search in three letter cases,
  why_off and compare (the long-path test already covered other alphabets). Two answers named a tag as typed, not as written
  (`tag_notes`, the first line of `why_off`): fixed in `05e5f0c`. On Project B with that build, a tag typed in lower case: 2 uses
  offline and online, as written; a GRAPH block typed in lower case read both ways with its German step names unchanged.
- [x] **Online: blocks under System blocks are not seen** (found 2026-12-21; done 2026-12-21): on the Line1 copy, read only,
  `tia_read_block`, `tia_read_networks` and `tia_export_xml` said "no block named … Use tia_list_blocks" for `ACK_GL_DB` and an F-I/O DB;
  `tia_find_references` already found their uses. Fixed in `04a3006` with a made-up test: the answer names the folder under System
  blocks and points to TIA Portal; a write under such a name is refused. Checked on the copy with that build: both named with their
  folder, an unknown name answered as before. Whether a VCI export holds them waits for the owner's export (*Offline 5*).
- [x] **Release notes for a second release candidate** (reviewer, 2026-12-20; done 2026-12-21): CHANGELOG.md has a heading
  `0.15.0-rc.2 (release candidate, not released yet: the owner decides when)` with a short opening, *What you will notice* (offline,
  with TIA Portal, in the app), *What is refused now* (nothing new; read-only close no longer suggests `save`) and *Before you update*.
  Every source commit since `v0.15.0-rc.1` has its paragraph. No version changed, no tag.
- [x] **Every `offline_check` kind on Project B, false alarms counted** (reviewer, 2026-12-20; done 2026-12-21): on V20, Project B's copy
  against its export, read only; each finding checked against TIA Portal's own cross-reference list (the probe) or the network TIA Portal
  returns. `all` 7.6 s the first time, the rest 0.0 to 0.6 s. True / false of 10 checked per kind: written twice 10 / 0 (27 found; 8 of
  the 10 are a coil and a reset coil of one bit, the note says which wins); never used 10 / 0 (156: 4 tags, 1 FC, 3 DBs, 2 data types,
  and the one uncalled F-DB); interlocks 10 / 0 (69: 5 in safety blocks, the constant is on that pin in TIA Portal; most look meant so);
  timers and limits 10 / 0 (454: presets, compares, one GRAPH transition); why_off 10 / 0 (the writer of each of 10 outputs as TIA
  Portal lists it, 3 written nowhere in both; the conditions of 3 match the network); call_tree 10 / 0 (6 standard, 4 safety calls);
  safety: the same 4 calls, and all 60 DBs it names as used but not exported are under System blocks; GRAPH: no finding, nothing to
  count. No false finding, nothing to fix. TIA Portal marked the copy as changed on opening, so the read-only bridge would not close
  it (as it should); closed without saving by a normal bridge.
- [x] **The safety program offline, checked against TIA Portal** (reviewer, 2026-12-20; done 2026-12-21): on V20, the Line1 copy against its
  export, read only. The same 108 safety blocks and F-DBs in both; for 44 names TIA Portal's cross-reference has 841 places and the export's search
  lacks none (its extra places are mostly inside the FB itself). The safety OB and its calls: the same five calls of the main safety block, in the
  same order, and the same 60 FB calls with their F-DBs; online the F-OB is named, offline "called by the safety runtime group". Eleven changes per
  export copy (constant, negation, operand, box, call, interface, language, number, F-DB, block deleted, and a first start value in an instance
  F-DB, both ways): all CHANGED, the start value named; a cut file INCOMPLETE; a comment or nothing: not changed. **Found:** TIA Portal keeps 379
  blocks under *System blocks*, which neither the bridge nor a block-by-block export sees: 60 F-I/O DBs, 9 F-DBs of F-instructions and the
  runtime group, 8 F-instructions, 255 blocks of the safety compiler and 47 program resources. The safety check now names the DBs
  its blocks use that the export lacks (67 here, all under System blocks in TIA Portal; the 6 F-I/O DBs the probe missed were there), and its texts and the compare's "not changed" say what they cover. For those
  67 DBs the export's search and TIA Portal's cross-reference give the same 135 places. Made-up test. The export's 922 blocks and types plus the
  F-OB are the copy's 923. The probe searches System blocks too (`6c5d3e0`).
- [x] **A review day, read only** (reviewer, 2026-12-19; done 2026-12-20): 26 questions on the `ProjectA` copy and its export with read-only on, most
  answers read for mistakes. TIA Portal just started: open 58 s, first PLC list 40 s, block list 13.5 s; open for a while: 0 s and 5.8 s. Where used
  4 to 9 s, reading a block 0.2 to 3 s, offline checks 0.1 to 6.4 s. The first compare with a second export took 25 s beside TIA Portal, 2.7 s later
  without it (files already in memory). Sizes: most under 15 KB; a block list 50 KB (500 of 1,504, says so), an SCL block 39 KB, a GRAPH overview 32 to
  34 KB, timers and limits and the safety summary 25 KB. Every cut answer said so. The GRAPH question was asked offline only.
  Fixed: (1) a search for an address said "0 uses" for an input its tag uses 20 times: both searches and the app now look the address up in the tag
  tables; (2) closing a project only read said "unsaved changes": TIA Portal had marked it on opening, the answer now says so, and in read-only
  mode it no longer offers `save`, which read-only refuses. Checked on V20: a tag table's time stamp moves when only an address changes.
- [x] **Two similar PLCs in one project** (reviewer, 2026-12-14; done 2026-12-20): on V20, a new project (`ZZ_TwoPlc_Test`, not saved) with two
  PLCs holding blocks, DB and tag of the same name but other values: 32 checks, none mixed up. Nine tools called without a PLC refuse and name
  both; lists, reads, tags and where-used show their own PLC; a staged change, a backup, a restore without a PLC and a delete reach only theirs;
  the offline compare of the two finds exactly the two that differ. Found in the app: the search rows and tabs did not say which PLC, fixed
  with a test, not looked at on screen. Comparing both PLCs without an export is not possible in the app: the way to do it is in DAILY-USE.md.
- [x] **Online: one slow day or a slow bridge?** (reviewer, 2026-12-20): `tia_status` gives the median of up to 20 reads of the project's name
  (`tia_portal_speed`: now, and when the project was opened), and the log one line per opened project. On the VM: V20 (Line1 copy) 0.35 ms
  and V21 (an empty project) 0.37 ms idle; 1.28 and 0.78 ms with both cores busy. Right after opening it varies more (0.3 to 2.2 ms).
  The line comes when a project is opened, not at the start of the log: before that there is nothing to read.
- [x] **The version a user sees, everywhere the same** (reviewer, 2026-12-20): one text for `tia_status`, `--check`, the app's title, the setup
  window, the log, the server's own name card and the extension's description. A build that did not get its version from outside adds its
  commit (`0.14.2+b1c678b`), a release does not (checked with a release-style build). The app's title had no version; there is no About
  window. The extension's version field stays three numbers: whether Claude Desktop takes `0.15.0-rc.1` there is not tested.
- [x] **A weekly limit in the middle of an item** (reviewer, 2026-12-20): in DEVELOPMENT.md, *A stop can come at any time*.
- [x] **Refused access left out of `tia_status`** (found while reading, 2026-12-20): with an export open offline, the answer No to TIA Portal's
  access window was not named. Fixed, with a test.
- [x] **Offline: an incomplete export, said once and plainly** (reviewer, 2026-12-20): one line, `incomplete`, now comes first and once in every
  offline answer that relies on missing files: where used (one PLC and two), all checks with *why is it off*, instances, the block
  list, the compare (whole, brief, one object), the report for a ticket, and the app's two export views. It counts the files that
  could not be read and names blocks the code calls that are not there; the compare used to list those only as "only on the left".
  No false line on two real exports. Speed on four open exports as before, but for the first search after opening: 3.0 to 4.3 s
  instead of 2.3 to 2.6 s, once per export.
- [x] **Offline: the same PLC exported from V20 and from V21** (reviewer, 2026-12-20): Line1 exported block by block from V20 (12 min) and,
  upgraded, from V21: 936 objects each, one F-OB TIA Portal protects missing in both. The compare called 102 blocks and the safety
  program changed; nothing had. Causes: V21 wrote no author, family and version for 101 of 122 code blocks, more flags for the pins
  of calls, and empty lists. Now 936 the same, 0 changed, with a line about the two versions; the blocks without an author are named,
  because the files do not say why. HMI access flags and other values still count (tests). Same-version compare as fast as before.
  Both copies closed without saving. The V21 export was stopped once when the VM ran short of memory, and carried on.
- [x] **Offline: many exports in one bridge** (reviewer, 2026-12-20): four exports open in one bridge (two real ones, a re-export of the
  first with one change, and the made-up one; the third project has no export yet), read, searched, listed and checked in turn.
  200 calls, then 2,000: no error, every answer named the right export. Private memory 53 MB after opening, then between 166 and
  209 MB from call 200 to call 2,000, 211 MB after opening all four five times more; handles 319 to 331. Medians: reading 4 ms, a
  search 96 ms (the first 2.3 s), `what=all` 0.2 s (the first 3.3 s).
- [x] **Offline: an export folder copied badly** (reviewer, 2026-12-20): eight bad copies of the made-up export through the offline
  tools. Nothing crashed. Other line ends, upper-case names and a missing `.vci` gave no false change; long paths were tested before.
  Wrong, and fixed: an export two or more folders too deep opened as a PLC, and a compare called its whole safety program
  changed; a file that cannot be read counted as a removed block, also a safety block; half an SCL file was read as a whole
  one; nothing said that called blocks, or all program blocks, were missing. The notice about missing blocks was also checked
  on two real exports, where it first gave 15 and 170 false names (instance DBs of TIA Portal's own instructions, now left out).
- [x] **Why the F-CPU copy got slower** (reviewer, 2026-12-20): for the block list it was not the bridge. The 14 Dec build is gone
  and its commit is not in this repository, so 0.14.2 and today's build took turns in one TIA Portal session on the copy
  (921 blocks, 15 calls each after the first, medians):
  - `tia_list_blocks`: 0.14.2 9.5 s, `16a2e4a` 7.8 s. The logs of 14 and 19 Dec show the same steps, each read from TIA Portal
    slower on the 19th: the PC or TIA Portal varies that much from day to day.
  - Won back there: the list walked all folders twice and read the language twice. Once each (`532c577`): 5.2 s, 0.14.2 beside it
    9.1 s, the answer the same byte for byte.
  - `tia_find_references`: 2.3 s in 0.14.2, now 3.5 s. It also searches DBs, data types and tag tables (12 instance DBs that 0.14.2
    missed), and compares 934 change dates each time (3.0 s). Left so: without that an answer could be out of date.
  - `tia_list_tags` 10.6 s in 0.14.2, now 0.5 s. Reading two networks 0.13 and 0.18 s. `tia_compile` (2.2 and 2.6 s in the two
    runs) was not timed again. The runs of 14 and 19 Dec read and searched different things, so those medians do not compare.
- [x] **The guard also sees commit messages and file names** (reviewer, 2026-12-20): it did so from the start, with the settle-in
  item. Proven with throw-away commits: refused for a private word in a file, in a file name and in the commit message, for a
  binary file, for a private author address, and when the word list is missing; a clean commit passed and was undone. The note
  about the two local hooks is in DEVELOPMENT.md.
- [x] **Offline: comments in more than one language** (reviewer, 2026-12-20): an export keeps every text once per language,
  German before English, and the tools showed the first. They now show the export's own language (from `.vci`) and name the others;
  a network's XML stays as in the file. `offline_compare` counts an object where only another language's text differs as the same
  and lists it under `same_but_another_language`. On a copy of a real export (1,556 files, two languages) with one German title
  changed: 1,556 the same, 1 of them named; before, 1 in `texts_only`. Opening 1.42 s instead of 1.35 s, compare the same.
  Made-up test. An export without `.vci` does not say its language: there the first text is shown and every language counts.
- [x] **Offline: interlocks wired to a constant** (reviewer, 2026-12-20): `offline_check what=interlocks`: each call whose Bool
  input looks like an interlock, release, enable or bypass (name or comment, English or German) and is always TRUE or
  FALSE, also through `AlwaysTRUE` or inverted at the input, in LAD, FBD, SCL and STL; safety blocks first; inputs left open
  counted per block and input. `what=all` lists the first eight. On the real exports: ProjectA 114 inputs in 58 blocks (29 of
  the inputs in safety blocks), ProjectB 69 in 37 (15); among them 28 safety limit switch inputs fixed to TRUE. About half
  (82 of 183) are the enable input of one alarm block, probably meant so. A bypass fixed to FALSE is switched off, so it is only counted (22 and
  11). First call 2.1 s and 1.8 s, later ones at once. Made-up test. Not seen: calls in GRAPH steps and inside library blocks.
- [x] **Answer sizes on the real projects** (reviewer, 2026-12-19): every read tool over both copies, 7,477 answers. 13 were over
  60,000 bytes without a note, all from `tia_read_block` (8 and 5). Read again with `74cc2ff`, in bytes:
  - SCL, the same three blocks in both: 92,520 to 47,380 + 45,550; 85,914 to 49,304 + 37,043; 92,570 to 47,359 + 45,653.
  - One F-DB: 71,967 to 49,847 + 22,612. All seven read in parts are, joined, the whole source, character for character.
  - Five FBD and one F_FBD block: 60,157 to 64,878, now 470 to 641: they point to `tia_read_networks`.
  The biggest answer of every other tool, in KB (1,000 bytes): `tia_find_references` 52, `tia_list_blocks` 51,
  `offline_read_networks` 50, `offline_find_references` 50, `tia_read_networks` 50 (overview 49), `offline_list_blocks` 49,
  `tia_list_tags` with one table 46, `offline_check` 25, `tia_pending_changes` 19, `offline_instances` 8, others under 6.
- [x] **Why is it off, on a real export** (reviewer, 2026-12-19): ten outputs of ProjectA (6 FBD, 4 F_FBD), traced offline and
  compared with the project in TIA Portal, read only. The first round, against the export, found five faults, fixed in
  `74cc2ff` with made-up tests (*After 0.15.0-rc.1* in the CHANGELOG). With that build all ten are right: the conditions
  pin by pin with the networks TIA Portal returns, the same writers (one each), no caller missing. The jump that skips one
  of the networks was checked in the export only.
- [x] **First: settle in at Rungwise** (owner, 2026-12-20): the guard was proven at 02:20. It refused throw-away commits with a
  private word in a file (other case, an umlaut, a whole word only), in a binary file, in a file name, in the commit
  message and as the author's address, and one while the list was missing; a clean one went through and was taken back.
  It looks at added lines, so a line that takes a private word out can be committed. The list found real library and
  folder names already in public tests and docs: replaced by neutral ones (the history still has them, see *Needs the
  owner*). Built here and allow-listed; the old checkout's entries are removed. The probes are built and allow-listed
  when one is needed. Checklist and daily-use guide brought up to date: reports on GitHub are public now, so the guide
  no longer says to attach the log files.
- [x] **Second: carry over the old checkout's unfinished work** (owner, 2026-12-20): the changes were already in this checkout,
  uncommitted, and are line for line the old checkout's (compared), so no patch file was needed. Looked over for real names
  (none); CHANGELOG lines written fresh under *After 0.15.0-rc.1*. The old checkout stays as it was.
- [x] **The tool list, smaller** (reviewer, 2026-12-19): `tools/list` was 50,604 bytes for 42 tools, with read-only on 30,626 for 27
  (review mode changes nothing); now 43,851 and 26,777. Without the escapes of the transport: 41,300 to 34,734 characters,
  read-only 24,739 to 20,975. 30 descriptions and the longest argument texts say the same in fewer words; every tool keeps
  its arguments. One test keeps the list under 35,000 characters (read-only 21,000), another holds 26 rules that must stay
  in it (refusals, "only when the user", the password, safety); the README-and-descriptions tests pass.

