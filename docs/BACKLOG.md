# Backlog

Work list for the unattended Claude Code session in the test VM (rules: *Unattended in a virtual machine* in
[DEVELOPMENT.md](DEVELOPMENT.md)). Take the first open item; mark it `[x]` with a one-line result when done; add findings as
new items at the end of *Open*.

**This repository is public.** Never write a real project, PLC, library, company or person name here, nor a real path
from the owner's projects: use *Project A/B/C*, *Line1* and `C:\Projects\ProjectA_Zap_Test`-style names, counts and
times. The real names stay in `C:\dev\rungwise-local` on the VM. History before 2026-12-20 is in the owner's private
archive repository.

## Open

- [x] **39. Fail-safe modules without an F-address are recognised too** `changes` `safety guard` (bug 167, serious; found by the session on 2026-12-29 while preparing item 32) **Before anything else. It holds up 0.15.0-rc.3: the owner makes no tag until this is fixed.**
  - *What it gives:* Every fail-safe module is protected, also one that has no F-address in TIA Portal.
  - *Today:* `Safety.IsFModule` only asks for `Failsafe_FDestinationAddress` and `Failsafe_FSourceAddress`. The PROFIsafe modules of a PN/PN coupler (`PROFIsafe IN/OUT 6 Byte / 12 Byte` and the other way round) have neither, so their addresses count as standard I/O. They are in all three projects read so far. The same check decides in
    `tia_add_module`, in the hardware list and in the ports drawing. A tag that a safety block uses is refused on its own (item 35), but a new tag on such an address, or one that no safety block uses, is not.
  - *What to build:* (1) Confirm it with the release candidate's build on a `_Test` copy, in review mode, nothing applied. (2) Read all attributes, the type identifier and the type name of these modules on V20 and V21, and write down here what marks them. (3) A module counts as fail-safe when any sign says so: an F-address, any other attribute that starts with
    `Failsafe_` on a module that is not the CPU, or PROFIsafe in its type name or type identifier. When the signs disagree, or one cannot be read, it is fail-safe. The user's own name for a module never makes it standard. (4) List every module in the three projects that looks fail-safe by type but is not recognised, and explain each one that stays standard.
  - *What can go wrong:* A name rule alone misses a maker who writes it differently, so say in the answer and the docs what is not recognised. The CPU itself has `Failsafe_` attributes and must not make all of its own I/O fail-safe. Three more reads per item make the walk slower: measure it.
  - *Done when:* On V20 and V21 a new, changed, imported, restored or deleted tag on these addresses is refused, and a module is not added to such a station; the list in (4) is written here without real names; tests with a coupler like this one fail without the fix; both full suites pass; the refusal part of `docs/EVERYTHING-RUN.md` is run again with the
    new build and has a line for the coupler.
  - *Not in it:* Item 32. This finding shows why it stays refused: "no F module found" was not true for these stations.
  - *Built and shown on V20 (2026-12-29, build dcf1453):* the signs are the F-address, `Failsafe_FSIL` (a part of a key panel has only that), and PROFIsafe in the type name or type identifier of a GSD module. *Not* every `Failsafe_` attribute, as asked for in (3): the network interfaces of an F-CPU have `Failsafe_DefaultFmonitoringTimeDecentral`
    too. On the Line1 copy only the coupler's two PROFIsafe modules were added to the list, its normal ones stay standard. A new tag on their first and last bytes, one that reaches into them, a moved tag, an import, and a module for that station: all refused, nothing applied. One round and the refusals of the everything run: 58 rows, none bad.
    Changing, restoring or deleting a tag that already is there ran only in the tests with an F module: no copy has a tag on these bytes, and the bridge refuses to make one.
  - *What marks them (read with `HwProbe show` on V20 and `HwProbe coupler` on V21, the same on both):* `TypeName` and `ShortDesignation` say `PROFIsafe IN/OUT 6 Byte / 12 Byte`, also when the module has another name. `TypeIdentifier` and `GsdId` say only `GETV4_6 Bytes Input / 12 Bytes Output`, and the normal modules begin with `GETV4_` too. No attribute starts with `Failsafe_`.
  - *The list of (4), V20, build dcf1453:* newly marked: 2 modules on Line1, 2 in Project A, 8 in Project B, all PROFIsafe modules of a coupler; nothing lost its mark. What sounds fail-safe by type and stays standard in A and B: heads of I/O blocks and the part `X0...X3 FDI/FDO` (no I/O bytes of their own; the station's part with the safety bytes is marked);
    the head of the KP32F panel (its bytes are the normal keys and lamps, the F part is marked); ET 200SP modules with `HF`, which means High Feature. *Not recognised:* a maker's module without F-parameters that does not write PROFIsafe in its type, and a plain transfer area. The README says the second.
  - *Result (V21, 2026-12-29 16:27 UTC, build dcf1453, the owner logged on; review mode, nothing applied, project unmodified):* 14 of 14 refused: replacing, deleting and copying a safety block, a DB with the F-runtime group's name, the safety folder, tags on an F module's input and output, and for the coupler's bytes a new tag on the first and last ones,
    one that reaches into them, a moved tag, an import, and a module for that station. Two ordinary tags (`%M`, and the byte just before the coupler's) were staged as they should be, then discarded. *Only in the tests, on both versions:* changing, restoring and deleting a tag that already is on such a byte.
  - *Reviewer, 2026-12-29:* this fix goes to `main` although `src/` waits for the tag; items 30, 31, 33 and the rest of 32 keep waiting on their branches.

- [x] **35. The safety program's constants and tags are not changed through a tag table** (bug 158, serious: before anything else, also before the writing part of item 23) `safety guard`
  - *What it gives:* No tool of the bridge can change what the safety program does through a constant or tag it uses.
  - *Today:* `RefuseSafetyTags` only looks at tags on fail-safe I/O. `tia_import_xml` and `tia_restore_backup` of a tag table can give a constant another value, rename it or leave it out, and with `allow_in_use` `tia_delete_tag_table` deletes one, also when a safety block uses it.
  - *What to build:* The rule in the reviewer's answer under *Questions for the reviewer*, in one place, called by import, restore, delete and later by writing; when a change is staged and again when it is applied. Compare the old table with the new one, so only constants that really change count.
  - *What can go wrong:* A constant used only inside a constant or an array bound of a data type or DB that a safety block uses. An index that is out of date. A table that is imported unchanged must not be refused.
  - *Done when:* A test for each way in (import, restore, delete, staged and direct, `allow_in_use`), each failing without the guard; a refusal seen on the F-CPU `_Test` copy, nothing saved; the bug line closed.
  - *So far (2026-12-29, 1454ce6):* built (`TagConstants.Guard`), with tests for every way in, staged, applied and direct; three of them fail without the guard. **F-CPU copy, V20:** a constant that no safety block uses stays free, with every safety block read except the F-OB.
    **Answered 2026-12-29:** the tests are enough for constants, and for tags no proof on a project is needed.
  - *Result (2026-12-29, 888b464, bugs 163 and 164):* the same guard covers tags: another address or data type, a new name and a removal, on writing, import, restore and delete, staged and applied, also with `allow_in_use`. It follows DBs, data types and the types of tags.
    Five tests fail without it. **F-CPU copy, V20, only staged, nothing saved:** the new refusal could not be shown there: all 134 tags that its safety blocks use are on fail-safe I/O, which was refused before too. What must stay free does: a tag that only standard blocks use, an unused one and a new one (up to 37 s, most of it the hardware check).
    A PLC without safety blocks is not read for it.
  - *Not in it:* DBs and memory a safety block reads that the standard program writes: that is allowed in TIA Portal too.

Labels after each title, for finding things (the order of the work stays the order of this list): `tests` hard tests of what is there; `review` finding faults and comparing;
`hardware` modules and ports; `changes` changing a project, and the guards around it; `app` setup, speed and handling; `simulation` PLCSIM. A second label says what is
special: `only reads`, `changes projects`, `safety guard`, ... A new item gets the next free number, a label and the six points at the end of
each item (the owner, 2026-12-29: "detailed info on all the points from now on"): what it gives, today, what to build, what can go wrong, done when, not in it.
They were written from the desk: where the project or TIA Portal shows something else, correct the point and say so.

- [x] **37. Release candidate 0.15.0-rc.3: the last checks** (done 2026-12-29) `tests` `the owner asked for it on 2026-12-29` **Next, before any other item.** The reviewer writes the notes, the README and the checklist; the owner makes the tag.
  - *What it gives:* The owner's Claude Desktop gets the safety guard for tags and constants and all that came since rc.2, in one tested version.
  - *Today:* rc.2 still has serious bugs that `main` has fixed, among them 158 and 163.
  - *What to build:* Nothing new. First finish what is left of step 1 of item 26 without a click (taking a module out on V21, the refusal on the F-CPU copy, the hardware compile). Then the everything run (`docs/EVERYTHING-RUN.md`) on the newest `main` with a review build: V20 with a fresh
    Line1 copy, the F-CPU copy, and parts 1 to 3 on V21. New since the last run, so look at them there too: `tia_add_module`, `tia_edit_source` (not tried on V21 yet), user constants, opening an archive, comments in several languages, deleting what is still used. Both full suites (.NET 8 and .NET Framework 4.8).
  - *What can go wrong:* A change in `src/` after the run started: then the run no longer speaks for the version. **From the start of the run until the owner's tag, push nothing in `src/` except a fix for something the run found,** and repeat the part it touches. Keep other code on a local branch and take items without code.
  - *Done when:* The entry "Everything run, 0.15.0-rc.3" is written with the commit it ran, no serious bug is open, and this item is ticked with one plain sentence: ready, or what is in the way.
  - *Not in it:* The tag and the release. Never make them yourself.
  **Bug 167, serious, came up after the run (item 39).** Fixed on `main`, build dcf1453. Repeated on V20 with that build: one round of changes in review mode and all refusals, now with the coupler, 58 rows, none bad; the hardware lists of Line1, Project A and B. Both full suites pass.
  The refusals ran on V21 too, on the F-CPU copy: 14 of 14 refused (item 39). Nothing known is in the way of the tag any more.
  **Reviewer, 2026-12-29:** README, changelog and checklist are written. The owner tags the commit that adds this line; until `v0.15.0-rc.3` exists, push nothing in `src/`. **It exists since 2026-12-29 16:31 UTC, on 8b37c0d, and the release is out: items 30, 31, 33 and 34 may go to `main`, one by one, each with both full suites.**
  **Result of the run: ready, with one thing not shown: the refusals for safety blocks and fail-safe I/O ran on V20 only,** because the V21 copy with an F-CPU asks for the owner's log on.
  *Everything run, 0.15.0-rc.3, `main` at `dd74d64` (2026-12-29), the review build:* **V20, a fresh copy of Line1 (the F-CPU):** (1) start, open, read, hardware, ports: ok. (2) write, apply, undo: ok, two rounds with *Review first* and two with direct writing. (3) refusals: ok, all
  of them, nothing staged, nothing changed; also a module into the F-CPU's station and behind a server module. (4) save, new project, CPU, app, dashboard, disconnect: ok. (5) offline tools with filing and change history: ok, the same 19 uses offline and in TIA Portal. (6) long
  session: ok, 297 calls, no failure, memory level. **V20 and V21, small projects:** an archive, texts in three languages (14 of 14 kept), `tia_edit_source`, user constants, deleting what is still used, `tia_add_module`: ok. **V21:** parts 1 to 3 on a small project, *Review first* and
  direct, one round each: ok, without the seven refusals that need the big copy. No bug found. Both full suites passed on the same code, on .NET 8 and .NET Framework 4.8 (1,088 and 1,160 tests). No bug is open.
  Slower than in the last run: deleting (it looks for uses first) and, by about a fifth, every answer of TIA Portal; the times are in `docs/EVERYTHING-RUN.md`.
- [x] **36. The list of modules in the four projects, for the owner to choose from** `hardware` `only reads` **Do this next, as soon as what you are in the middle of is pushed** (the owner, 2026-12-29; it is the first step of item 33 and was due right after item 35).
  - *What it gives:* The owner sees which modules they really have and says which are drawn first.
  - *Today:* `tia_list_hardware` reads one project; nobody has counted over the projects.
  - *What to build:* No code. Read the `_Test` copies of Line1 and Project A, B and C, read only, one after the other. One line per order number and version: how often, in how many projects, kind, port names; most used first.
  - *What can go wrong:* A device without an order number (GSD): list it by its type name. The same module in two versions with other ports: two lines.
  - *Done when:* The list is in a local file on the VM and the owner is told its path under *Needs the owner* (path and number of lines only, no plant data in the repository).
  - *Not in it:* Searching for pictures and drawing: that is item 33.
  - **So far (2026-12-29):** Line1, Project A and Project B read on V20 (their `_Test` copies, closed without saving, about 4 minutes): 1,172 modules and 772 ports, every one of them in the list; 112 lines, 31 of them devices with network ports of their own.
    No order number and version came with two different sets of ports. The ports of a station are counted at its head device; those of a bus adapter or a plug-in are marked.
    **Result (2026-12-29, build dcf1453):** Project C read too, after the owner's log on (nothing changed, left open): 458 modules, 331 ports, nothing skipped. All four: 1,630 modules, 1,103 ports, 113 lines, still 31 with network ports of their own; Project C added one line, without ports, so the choice of drawings does not change.
    The *Fail-safe* column now has the couplers' PROFIsafe modules (bug 167) in all four. Port checks on Project C: 3 of 113 stations have no partner.
- **The owner is away since 2026-12-30 03:40 UTC ("i will be away keep going").** Nobody can click *Yes* in an *Openness access* window, type a password or answer a question. Work on in the order of the list; use only programs with a valid allow-list entry and projects that open without a log on. If a window waits for an answer, do not click it:
  end your own program, write it down and take the next piece that needs nobody. Put questions and looks under *Needs the owner* and go on. Leave windows alone that you did not start.
- **Order while the owner is away (the owner, 2026-12-30 04:59 UTC: "I'm not here yet give him tasks that don't need me"): 42, 40, 41, 33, 45, 46, 47, 30, 48.** None of them needs the owner to begin or to be built; where *Done when* says that the owner looks at it, build it, put the look under *Needs the owner* and go on.
  In 33 the list of everything that looks blank comes first, then the drawings whose documents are there. In 30 only the copies that open without a log on; the rest stays open. 43 and 44 wait for the owner's look. **27 waits:** it needs a running simulated PLC, which the owner starts; do not start one.
- **Note from the reviewer, 2026-12-28 22:00 UTC: the owner's tests with rc.2 are done, batch 3 is below.** All passed; what they found is in batch 3, items 1 to 3.
  The app fixes of today are read and good. Take the twelve items in order. Look first
  what is open, and close nothing you did not open. The Openness access window is the owner's to answer: never click it, never write a script that does.
  Every bug still gets its line in `docs/BUGS.md` (see DEVELOPMENT.md).

- **Offline mode, the reference** (the six items above build it): read exported SimaticML / VCI folders without TIA Portal** (the owner, 2026-12-09; the owner, 2026-12-17: build it now).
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

- [x] **Three more real projects** (done 2026-12-28) (the owner, 2026-12-14: archives in the VM, outside the repository): unpacked as `_Zap_Test` copies in
  `C:\Projects`, the archives stay untouched. Read every block, GRAPH sequence and tag table of each on V20 and fix what fails. Then run
  the release candidate on one of them (*Another project*). Only counts and times here, no plant data in the repository.
  *Progress:* first project (V20, 2026-12-14): 1,258 blocks, 17 GRAPH, 1,609 calls in 23 min, only the F-OB refused (as it
  should); long overviews and the 110/115-step sequences fixed (`b9774fa`, `0246bcb`). Second project (V20, 2026-12-17): 1,504
  blocks, 26 GRAPH (none cut to names only), 53 tag tables, 1,993 calls in 33 min, only the F-OB refused; first search 81.6 s,
  later 4.4 s; first tag table 62.4 s, the others about 1 s; long STL network reads fixed (`dc6b647`). Left: the third project.
  *Third project (V20, 2026-12-24, builds `845ac56` and `56b19e4`, read only):* 1,461 blocks and data types, 30 GRAPH, 13 tag tables. First 107 were refused
  because they did not compile, 28 GRAPH sequences among them. After one compile of the whole PLC in the test copy (allowed by the owner), only 4 of them
  are still refused for that reason (1 FBD, 3 GRAPH), and the F-OB, as it should be: **1,456 of 1,461 read**. About 2,070 calls, median 1 s a block, longest 13.8 s,
  no other error, longest answer 50 KB (the block list apart). TIA Portal asked for nothing. The compile's own counts and the reasons for the 4 are not known:
  the script that made the call stopped waiting too early (`Call-Bridge.ps1`, fixed). Closed without saving; the project file is unchanged.
  *The release candidate on the second project (V20, 2026-12-28, a build of rc.1's commit `763d7e6`, started `--read-only`):* opened in 79 s; 103 calls in 176 s:
  all 26 GRAPH sequences, 4 blocks of every other kind and language, the tag tables, three refusals; median 0.8 s, longest 66 s (the first question, TIA Portal
  still loading). Nothing failed: the F-OB was refused as it should be, and so were writing, saving and closing with save. First search 114 s, later ones 3.4 s.
  Today's `main` (`72ed851`) gave the same answers to the same calls in 117 s, its lists about a third shorter; it differs only where it was fixed since (rc.1
  finds 0 uses of a `%M` address that is used once, and names library types differently). Nothing was written.
- [x] **What a long wait looks like in Claude Desktop** (done 2026-12-28) (reviewer, 2026-12-14): an MCP client sees the progress texts
  only after 40 s. On the F-CPU copy with TIA Portal freshly started, ask Claude Desktop for the block list and note
  what the user sees during the 34 s; if it looks hung, make the first answer (or `tia_status`) say what to expect.
  *Result (the owner, rc.2, Line1 copy):* the first answer took about 4 minutes. The access window was **behind Claude Desktop**, and the owner needed about a minute and
  a half to answer it. With TIA Portal still loading (seen in a Claude Code window with an older bridge, not in Claude Desktop), Claude said so, waited and connected by
  itself. What to change: batch 3, items 1 and 2.

- [x] **The release candidate installed from GitHub, as a user would** (done 2026-12-28) (reviewer, 2026-12-20): download `TiaMcpBridge.mcpb`
  and the zip of `v0.15.0-rc.1` from the Rungwise release page into `C:\Rel`, check they match a build of `763d7e6`
  (`--check`, the manifest, the version shown), install the `.mcpb` in a test that snapshots Claude's settings first, ask
  one read-only question on Line1, and put everything back exactly. Write down anything a user would stumble over.
  So far (2026-12-20): both files have the hashes GitHub shows; `--check` is clean; against a build of `763d7e6` the libraries and
  the config are byte for byte the same, and in the exe all 4,712 embedded files and methods have the same size but five small ones
  the compiler makes itself. Fixed: it called itself 0.15.0, like the final version; the README sent users to a "latest release",
  which GitHub does not show for a pre-release, and did not say to switch read-only on at the start. Open: the install itself.
  *Result (2026-12-28, `v0.15.0-rc.2`):* both files have the hashes GitHub shows, unpack clean and say `0.15.0-rc.2+de9e5e3` (reviewer). The owner installed the `.mcpb`
  in Claude Desktop with read-only on and used it for the tests below. Not done: the byte compare with a build of the same commit, as was done for rc.1.
- [x] **A technician's first hour, from the README** (done 2026-12-28) (reviewer, 2026-12-20): follow the README from *Quick start* to a first
  answer as a new user would, read-only on, on a fresh Windows user in the VM if you can make one. Time each step and fix
  every sentence that is wrong, unclear or out of order. The offline part too: export, copy, open, compare.
  *Progress (2026-12-21):* no fresh Windows user (the session is not an administrator, and Claude Desktop needs someone at the
  screen). Read as a technician instead, every name checked against the code and rc.1: the setup window's steps, *Fix*, the
  extension's three settings and their defaults are as written; the rc.1 zip unpacks (13 files) and its check is clean. Fixed:
  the README describes `main` without saying that some of it (e.g. `what=interlocks`) is not in rc.1; *Fix* was offered to
  someone with only the `.mcpb`, who has no setup window; "a compare in under 10 s the first time" (25 s seen beside a busy TIA
  Portal); the offline guides did not say that F-I/O DBs and F-instruction DBs are not in an export. Left: the install and the
  first answer in Claude Desktop, timed: under *Needs the owner*. The VCI menu steps in DAILY-USE.md need someone to click too.
  *Result (the owner, 2026-12-28):* rc.2 installed, read-only on, first answer after about 4 minutes. The install itself was not timed and the VCI menu steps were not
  followed again.

- [x] **A new user's first day on Claude Desktop, end to end** (done 2026-12-28) (reviewer, 2026-12-21): on a fresh Windows user on the VM,
  install the newest review build's `.mcpb` with read-only on, answer TIA Portal's window once, and ask the five
  questions DAILY-USE.md starts with on Line1. Time each step and note every message a new user would not understand;
  fix the words. Nothing may need knowledge the README does not give.
  *Result (the owner, their own Windows user, rc.2, Line1 copy):* five questions, all answered well. Block list: 755 blocks and 192 data types, the totals by type and
  folder add up. What a library block does: the owner checked the three points that matter and found them right, length fine; 86 s, of which 61 s the first search. Tags of
  a block with the line of the only write; a data type nobody uses, naming the one block that could not be read; a folder with its 22 blocks.

- [x] **The app at 150 % and 200 % scaling** (done 2026-12-28) (reviewer, 2026-12-21, batch 2): set the VM user's display scaling to 150 %
  and 200 %, open every window and view of the app (tree, compare, pending changes, activity, export views): nothing cut
  off or overlapping, keyboard still works. Fix what is wrong; set the scaling back.
  *Result (2026-12-28):* at a real 150 % (1920x1080) and 200 % (3840x2160) nothing but the texts grew. Five bugs found and fixed, 120 to 124: scaling, header
  buttons hidden in a narrow window, Setup not reachable to its end on a low screen, white scroll bars in the compare, "no project" while a big project is read.
  Looked at again with the fixed build at both: tree, blocks (LAD, FBD, GRAPH, DB), pending changes, export, compare, Setup, *Open project*, dashboard, Log on.
  Not looked at: the window to choose between two running TIA Portals (it needs two). Keyboard: Enter and Escape in the real windows; the keyboard tests also with
  the app at 150 % and 200 %: all pass. This screen (1918x878) offers 125 % at most, so the resolution was changed too; both are set back.

### Batch 3 (reviewer, 2026-12-28)

- [x] **1. The access window hides behind Claude Desktop** (done 2026-12-28) (the owner's test, bug 125): the bridge knows that TIA Portal's *Openness access* window is open
  (`OpennessPrompt`), but nothing shows it to the user, and `tia_connect` says so only when its 40 s are over. Two changes. (a) As soon as the window is seen, let TIA Portal's
  own window flash in the taskbar (`FlashWindowEx`, as `LogonDialog` does), once per window. **Only flash:** do not bring it to the front and do not give it the focus, so that nobody
  answers a security question with an Enter meant for another program; never click or answer it. (b) `tia_connect` answers within about 3 s of seeing the window, while the
  attach goes on in the background: what to click, where, and that the window may be behind others. Also new for the comment in `OpennessPrompt`: V20 gave up after 220 s on
  2026-12-28. Test both with a window of your own that has that title, and see the real one only in an announced window.
  *Progress (2026-12-28, `5f25d01`):* both done, tried with own windows of that title (found, the right taskbar button, no focus taken) and in the server: the answer comes at the next look, every
  0.5 s, for any call that attaches.
  *Result (V20, the real window, announced, 22:35 UTC):* `tia_connect` answered after 1.1 s; Windows reported TIA Portal's own taskbar button flashing from 0.8 s; Claude Desktop kept the
  focus. The bridge was stopped and that TIA Portal ended, nobody answered the window.
- [x] **2. The first answer in seconds, not minutes** (done 2026-12-28) (the owner's test, bug 128): the question "Connect to TIA Portal and list the blocks of my PLC" took about 4 minutes on Line1. In the
  bridge: attach 52 s (the owner's click in it), finding the PLC among 69 devices 16.2 s, the block list 11.4 s. The rest was Claude, working out an overview by folder. Measure first, then:
  (a) `tia_list_blocks` describes up to 500 rows and then sends the 155 that fit: describe only what is sent; (b) half of the list is `IsConsistent` for 100 rows that nobody
  asked for: read it only when asked or when the list is short, and say so in the answer; (c) give each folder its total with all folders below it next to its own count, so that Claude does
  not add up by itself (a run on another bridge got one folder wrong that way); (d) the search for the PLC: look at the devices that can be a PLC first. It still has to know **every** PLC before anything
  is written, and must say when it has not looked at all devices yet. Write the times before and after here.
  *Before (V20, Line1 copy, TIA Portal just started, `27129bf`):* first list 43.5 s: finding the PLC 28.2 s (devices 6.7, their 1,005 items 15.3, software container 5.9), "compiled" for 100 rows
  8.0 s, the rest of describing 500 rows 2.9 s. The same list again 5.3 s.
  *Result (`27aa1c5`, the same copy, TIA Portal just started again):* first list **14.5 s**: finding the PLC 9.3 s (listing the devices 5.8 of it, TIA Portal's own first time), "compiled" not read,
  describing 155 rows 1.8 s. The same list again 2.9 s. (d): 65 of the 69 devices (GSD stations, switches, ident systems, key panels; 927 of 1,005 items) hold no PLC and wait; a kind not known is looked at
  first. The answer says so; a write, a compile and `tia_list_plcs` look at all (15.0 s after the list, the same one PLC). The walk of Claude's instructions no longer starts with `tia_list_plcs`. Found on the way: bug 129.
- [x] **3. Failed changes and the status line in plain words** (done 2026-12-28) (the owner's screenshots, bugs 126 and 127): in *Pending changes* a failed line starts with "Error when calling method 'Import' of
  type 'Siemens.Engineering…'" and the real reason is cut off. Put the reason first, in plain words, and the technical text behind it or in the details. Go through every kind of failed change in the
  list on the VM. And the status line said "No TIA Portal V21 is running" to someone who only uses V20: when none runs, name no version, or name all that are installed.
  *Result (`b4dc4a5`):* all 41 failed changes on the VM read, 12 kinds: the reason now stands first, then what became of the project, TIA Portal's own text last; in the list, above the change, in the
  message window and on the dashboard. Changed where it is shown, so old failures read well too; Claude still gets TIA Portal's text. With none running no version is named, by the app or the tools.
- [x] **4. Tidy up the test changes, then an update with one really waiting** (done 2026-12-28): the app lists 90 changes, most of them failed leftovers of your tests (`ZZ_…`). First look: write down how many there are per project and
  state. Copy the folder of staged changes outside the repository. Then discard, with the bridge's own discard, only those that are `ZZ_` objects in a `_Test` project **and** come from your tests; leave everything
  else and list it here by count. Then the part the owner's update test could not cover: stage a change with the rc.2 files from GitHub, open it with today's build, look at its compare, and apply it.
  *Result, tidy up:* 131 were left: 90 waiting, all the same block `ZZ_Run_Long` in one test copy of Line1 (runs of 10 and 14 December), and 41 failed: 12 and 5 in test copies of Line1, 12 in a test copy of another
  project, 12 in my own `ZZ_` projects. All `ZZ_` objects in `_Test` projects; 21 of the failed ones (4 to 7 December) are from before a change noted its project's path, so there only the name says so. Copied first
  (`%LOCALAPPDATA%\TiaMcpBridge\staging-copy-2026-12-28`), then all 131 discarded with `tia_discard_pending_change`. Nothing else was there: 0 left.
  *Result, the update:* a new version of a `ZZ_` FB and a tag table, staged by rc.2 on a test copy of Line1 (V20). Today's app (`5fc656f`) listed both, its compare showed the FB now and as proposed, and today's
  bridge applied both: backup made, block and tag read back as proposed. Closed without saving, my changes discarded. **Not as asked:** rc.2 was built here from its commit `de9e5e3`; the file from GitHub was only
  downloaded and its hash checked, as it is not on TIA Portal's list and would have needed the owner's click.
- [x] **5. From an old version to today's, settings and all** (done 2026-12-28): the Claude Code window on the VM still uses bridge 0.14.1, so a user can have two versions without knowing. Take settings, staged changes, backups
  and saved indexes written by 0.14.1 or 0.14.2 (in a copy of the data folder, never the real one) and use them with today's build: nothing lost, nothing misread, a clear word where something is too old.
  Say in the README how to see which bridge answers and how to remove an old one. Do not change Claude's settings on the VM: write down where the old one is registered.
  *Result:* the VM's own data folder, in use since 4 December, copied and read with today's program (`5fc656f`; the program loaded without TIA Portal, no bridge started). Staged changes 2,241 of 2,241 with the same
  state, PLC, blocks and summary, 358 of them in the shape v0.14.2 and earlier wrote (no project path); backups 719 of 719 (93 in the old shape; counted in the real folder, only read, as one path got too long
  in the deeper copy); change log 2,911 lines, exactly the 1,384 changes they make once "started" and "finished" are joined; activity 45,998 of 45,998; settings the same; 8 saved passwords of 9 logons readable
  (whether the ninth ever had one was not checked). Applying a change in the old shape is a unit test (`Data_left_by_v0_14_2_is_read_by_todays_bridge`), not done again on TIA Portal here. Cross-reference indexes of
  older formats (15 of the 18 files) are not used and built again, and the progress text says "Building the cross-reference index". No bug found. README: *Which bridge answers?*, and a troubleshooting row.
  *Where the old one is registered on the VM (0.14.1, `%LOCALAPPDATA%\Programs\TiaMcpBridge`, nothing changed):* `tia-portal` in `.claude.json` (Claude Code) **and** `tia-portal` in `claude_desktop_config.json`, next to
  the extension, which is rc.2: Claude Desktop starts both. Two more entries, `tia-dev`, name the `dist` folder of the old checkout.
- [x] **6. Planted faults: how many does Claude's toolbox find?** (done 2026-12-28) Finding logic faults is the weakest part (the reviewer's estimate: 67 %), and nobody has counted. Make 20 small made-up `ZZ_` blocks, each with one
  typical fault a technician would know: two coils on one output, an interlock wired to TRUE, a timer whose time is 0, a set without a reset, a step nobody can leave, a sensor used the wrong way round,
  a limit compared with the wrong unit, and so on, in LAD, FBD, SCL and GRAPH. Write the list of faults down **before** you run anything. Count which ones `offline_check`, `why is it off` and *Worth a look*
  show, which they could show, and which need knowledge that is not in the code. Fix what is a bug; do not build new checks, note them as a new item.
  *Result ([PLANTED-FAULTS.md](PLANTED-FAULTS.md), the list committed before the run, `a46f43a`):* of 20, a check **names 8**; 8 more are in an answer without being called odd (the reader must notice), 3 need knowledge
  of the machine, 1 is missed (one timer instance used twice). *Worth a look* and `what='all'` name 7. Not measured: whether Claude sees the 8 that are only shown. Fixed: bugs 130 and 131.
- [x] **7. What does this block do, ten times** (done 2026-12-29): ten different standard blocks on Line1 and Project A (valve, drive, robot, counter, a GRAPH sequence, an SCL block, an STL block…). Read each with the tools a technician's question uses, write down what the
  answers say about inputs, conditions, faults and reset, and check every statement against the block itself in full. Anything the tools left out, cut or named misleadingly is a finding. No names here, only counts.
  *Result (from the exports of Line1 and Project A, not from the open project; compared with the raw XML by a script of its own):* ten blocks, 203 questions, 176 networks (titles, languages, operands, calls), 47 of them SCL or
  STL with 1,890 operands, 2 GRAPH sequences (22 steps, 26 transitions): nothing wrong. Of 128 *why is it off* questions, 26 on a block's own `#` names were not traced (bug 132) and 1 said the opposite (bug 133). With the fix, asked for
  919 of the 9,380 coils of both exports (cut off after 400 s, mostly Line1): 857 conditions equal by truth table, 0 differ, 89 the script could not compare; only 12 of the compared coils were inverted.
  Also fixed: bugs 134 and 135, and the note on a long interface (cut at 150 members) now says where the rest is. More than 40 operands in a network are cut in the overview, and it says so. Fixes: `0cc0a39`.
  *Not checked:* whether Claude's own words about a block are right; only what the tools tell it.
- [x] **8. A review day on V21** (done 2026-12-29): the same as the review day on V20, on a V21 copy, read only, with today's build: overview, blocks of every language, searches, tags, `offline_check` on an export
  of the same PLC. Then the same questions on V20 and compare the answers: they may differ only where TIA Portal does.
  *Result (build `8fe91b4`, `--read-only`, the Line1 test copy in V20 and the same copy upgraded to V21):* 50 answers each. 25 are the same to the letter, all 16 offline ones but the version in `offline_open`; the others differ
  in version, process, file dates and sizes, and in "not compiled", as an upgraded project is. No wrong answer seen. Times V20 / V21: open 71 s / 543 s with the upgrade; first search 86 s (index partly there) / 644 s
  (nothing there, 250 blocks to compile, little free memory); later searches 5 to 23 s / 84 to 96 s (bug 137). Fixed: bugs 136 and 137 (`3423d79`), and the progress text that promised a minute.
  *Checked later (build `f53290f`, the V20 copy upgraded to V21 again, so nothing compiled):* with `--read-only` nothing was compiled and the project stayed unmarked; 232 standard blocks and 19 safety blocks were left
  unread, and the answer says so by count (first search 80 s). Without it the 232 were compiled, each once (211 FBD, 20 GRAPH, 1 LAD; none is a safety block), the 19 still not; first search
  467 s, the next two 3.2 s and 5.2 s instead of 84 to 96 s (bugs 137 and 139). Closed without saving. A V21 copy has no saved log on, so it was opened through `upgrade=true` from the V20 copy; the older copies are
  now `..._Clean_Test_V21_1220_Test` and `..._Clean_Test_V21_0129_Test`.
- [x] **9. TIA Portal comes and goes** `tests`: one bridge stays open for a whole day while TIA Portal is closed, opened with another project, ended and started again. Ten rounds, with a read, a search and a
  staged change (not applied) in between, always asked for the project that is open **now**. No answer may come from the project before, no change may land in the wrong one.
  *Progress (2026-12-29, V20, three small test projects with the same block names, build `6327ad3`):* rounds 1 to 9 with one bridge, back to back: 69 checks, no answer from an earlier project; every staged change
  of another project was refused with both files named; my nine staged changes discarded. Found: bug 138. Not a whole day: it does not show what many hours do to the bridge.
  *Result (2026-12-29, V20, build `18ac7d3`):* round 10 with a new bridge process, the project opened outside the bridge (started by the script, as a user would) after the bridge's own TIA Portal had ended: all checks good, no answer from the project before, its staged change refused, nothing of it in the
  project. While TIA Portal started the bridge said so and told not to start another one (bug 138's new wording), and answered by itself 78 s later, when the project was open. At its end: 46 MB, 555 handles.
  *Result (2026-12-29, V20, four hours, the big copy, a block list and a search every ten minutes beside my other work):* all 24 looks right. Handles 494 at the start, 472 to 516 in between, 509 at the end. Private memory 74 MB at the start, then up and down
  between 86 and 453 MB (it falls again by itself), 289 MB at the end: no steady growth. List 2.2 s and search 3.7 s when nothing else ran, up to 11.6 s and 31.6 s while the test suites used the CPU; no slower at the end than after an hour.
  Threads were not noted.
  - *What it gives:* You can close TIA Portal, change project or lose it in a crash during the day, and Claude still answers from the project that is open now.
  - *Today:* Nine of ten rounds passed on V20 with no answer from an earlier project (see *Progress*). Nothing is known yet about many hours in a row.
  - *What to build:* Run round 10 with the current build and look at bug 138's new wording on a real TIA Portal. Then leave one bridge open for some hours beside the other work and note its memory, handles and threads at the start, every hour and at the end.
  - *What can go wrong:* A TIA Portal the script did not start is never closed. Two projects with the same block names are the hard case: check the project's path in the answer, not only its name.
  - *Done when:* Ten rounds are written down, every wrong answer or refusal is explained, and memory and handles do not keep growing (or a bug is logged with the numbers).
  - *Not in it:* Several TIA Portals open at once; that is covered by the tests of *Which TIA Portal*.
- [x] **`tia_compile` out of read-only mode** `only reads` (the reviewer's answer, 2026-12-29; done 2026-12-29): not offered any more (26 tools), a call by name gets the read-only refusal with the hint to compile in TIA Portal, and an answer
  that needs a compiled block says so without naming the tool. The app's *Compile* button follows the same rule. `tia_compile` is also no longer announced to Claude as a tool that only reads.
- [x] **10. No room on the disk** `tests`: a small virtual disk or a folder with a quota, never the VM's own disk filled up. Backup before a replace, an export, the saved index, the staged change: when the space ends in the
  middle, the write into the project must not happen without its backup, no half file may pass for a good one, and the message says what to do.
  *Progress (2026-12-29):* every file the bridge writes was gone through, and the disk made "full" at each of them in tests (`DiskRoomTests`: the rest of the bytes fails as Windows fails, and half a file is there): backup, its list
  entry, tag table backup, staged change, extended change, apply, change log, search index, Claude Desktop's settings. Four bugs, 140 to 143, fixed. An export or source that TIA Portal wrote while less than 1 MB was free is not trusted.
  *Not tried on a real full disk:* a small virtual disk needs an administrator, which this session is not; see *Needs the owner*. What stays open until then: what TIA Portal itself says or leaves when its export does not fit.
  - *What it gives:* A full disk never costs you a block: no change goes into the project without its backup, and no half file is taken for a good one.
  - *Today:* Tested with a simulated full disk at every file the bridge writes; four bugs found and fixed (see *Progress*). Not tried on a disk that is really full.
  - *What to build:* What is left needs a small virtual disk: export, backup, search index and staged change while its space runs out, with TIA Portal's own export too.
  - *What can go wrong:* Never fill the VM's own disk. TIA Portal may leave a cut-off export behind without an error: compare size and last XML element.
  - *Done when:* Each of the four was seen on a really full disk, or this item says plainly which part was only simulated.
  - *Not in it:* Freeing space for the user; the clean-up of old backups is item 34.
  *Reviewer, 2026-12-29 03:43 UTC:* the owner made the test disk `T:` (64 MB, label `ZZ_Small`); this item no longer waits. First check that `T:` really is that disk (label and size), otherwise write nothing there and say so here.
  Fill only `T:`. It is gone after a restart of Windows, so do this soon. When finished, say under *Needs the owner* that `C:\Projects\ZZ_Small_Test.vhdx` can be deleted after the next restart; detaching it needs an administrator.
  *Result (2026-12-29, V20, build `cd01512`, the disk `T:`, checked by label and size, everything the bridge writes put there):* with 900, 200, 60 and 0 KB free a replace of a 4,000-line block was refused each time, the block stayed as it was,
  no backup or export file was left behind, and the change still waited; with room again it went in, with a whole backup (2.7 MB, read back). Staging, the search index and an export of TIA Portal's own the same. TIA Portal reported each export that did
  not fit as an error; it never gave a cut-off file as a good one here. Three bugs found in the first run and fixed, 147 to 149 (one serious: a search said "count 0" and "complete" with every block unread). *Only simulated:* the change log,
  Claude Desktop's settings, and tag table backups.
- [x] **11. The PC sleeps in the middle** `tests`: suspend the bridge's process for some minutes instead of the VM (the loop needs it), during a read, a search, a compile and an apply. Afterwards it goes on or says clearly what
  happened; nothing is applied twice. Say here what a real sleep could do that this does not show.
  *Result (2026-12-29, V20, build `18ac7d3`, a small test project):* the bridge's process stopped for 60 to 150 s in an apply of 120 blocks (once while it checked the blocks, once after TIA Portal had taken them but before the change was
  noted as applied), a compile, a search and a read. Each went on by itself: 120 of 120 blocks both times, a second apply refused, the compile's result, a complete search, the right block. No bug found. The call that passed 40 s in the
  meantime said that it goes on in the background, and `tia_status` gave the result.
  *What this does not show:* only the bridge slept. In a real sleep TIA Portal and Claude Desktop stop too, and afterwards the clock has jumped, the network, a project on a server, a multiuser server, a licence server or a USB licence key
  can be gone for a while, and Claude Desktop may have given up the call. Not tried either: a stop inside TIA Portal's own import of the blocks (one call, which TIA Portal finishes without the bridge).
  *And longer than the 5 minutes after which the bridge speaks of a long wait (2026-12-29, build `cd01512`):* an apply stopped for 330 s, again after TIA Portal had taken the 120 blocks: it finished 4 s after it went on, 120 of 120 blocks,
  a second apply refused.
  - *What it gives:* A laptop that is closed in the middle of a change does not leave you guessing whether the change went in.
  - *Today:* Never tested. A read or an apply that is interrupted by sleep looks like a very long wait.
  - *What to build:* Suspend and resume the bridge's process at four moments: during a read, a search, a compile and an apply. Suspend for longer than each time limit in the code, so that the limits really pass.
  - *What can go wrong:* Time limits that count the sleeping time and fire at once after waking; an apply reported as failed that did go in; a second apply of the same change; a lock file that looks abandoned; the clock jumping forward.
  - *Done when:* For each moment the result in the project is compared with what the answer said, and nothing was applied twice. What only a real sleep does (network drives gone, TIA Portal asleep too) is listed here.
  - *Not in it:* Putting the VM itself to sleep: the loop needs it.
- [x] **12. The everything run on today's main** (done 2026-12-29) `tests`: `docs/EVERYTHING-RUN.md` from start to end on V20 with the build that has items 1 to 3, both modes. Its last numbers there are from v0.14.2: replace them, and explain every
  time that got worse. Then a review build for the owner in `C:\TIA-MCP-builds`.
  - *What it gives:* One full pass over every tool shows that the many small changes since v0.14.2 work together, and how fast it is now.
  - *Today:* The numbers in `docs/EVERYTHING-RUN.md` are old, and several tools are newer than the page.
  - *What to build:* First add the missing tools to the page, then run it from start to end on V20: once with *Review first* on, once with direct writing. Take each time twice and write down the second.
  - *What can go wrong:* Do not run anything heavy beside it: the times would be worthless. Only `_Test` copies. *Review first* goes back on at the end.
  - *Done when:* Every row has a result and a time from this run, every slower time has a reason or a bug, and the review build is in `C:\TIA-MCP-builds` with its name under *Needs the owner*.
  - *Not in it:* A version number, a tag or a release.
  *Everything run, `main` at `3726d15` (2026-12-29), TIA Portal V20, a fresh copy of Line1, the review build:* (1) start, open, read: ok. (2) write, apply, undo: ok, two rounds with *Review first* and two with direct writing. (3) refusals:
  ok, all of them, nothing staged, nothing changed. (4) save, new project, CPU, app, dashboard, disconnect: ok. (5) offline tools, new on the page: ok, the same 19 uses offline and in TIA Portal. (6) long session: ok, 297 calls, no failure.
  No bug found. All times are in `docs/EVERYTHING-RUN.md`; slower than v0.14.2 are only the search and the tag list, by TIA Portal's own answers (reason there).
  *Noted:* on this PC (12 GB) the first long session was stopped from outside for lack of memory; TIA Portal had grown to 4.3 GB after the parts before it. It was run again on a freshly started TIA Portal: 3.2 GB, the bridge at most 192 MB.

- [x] **13. Setup must not leave two bridges in Claude Desktop** (done 2026-12-29) `app` (reviewer, 2026-12-29; log it in BUGS.md under the next free number: annoying, reviewer, old): `SetupActions.Install` writes the `tia-portal` entry into
  `claude_desktop_config.json` also when the extension is installed (`ExtensionDirs()` knows), so Claude Desktop starts two bridges, perhaps of two versions; it happened on the VM. When the extension is there: do not
  write the entry, take an old one of ours out (only one that starts our own installed program, with the `.bak` as today), and say in the log that the extension must be updated with *Add as Claude Desktop extension*. Say the same in the
  README under *Which bridge answers?*. A second fault next to it (its own line in BUGS.md, annoying, reviewer, old): `InstallExtension` builds from the installed program whenever there is one, so started from a **newer**
  build it makes an extension of the older version. It must use the newer of the two, or the one that is running, and name the version in the log. Tests with a made-up profile folder; never the VM's real Claude settings.
  Also from the owner's Uninstall (2026-12-29): with the extension still there it ended "Restart Claude Desktop to drop the TIA Portal tools", which is not so: say that the extension's bridge stays and is the one in use. And the
  line above it still said "Your PC looks ready. Choose your settings and click 'Install / Update'", which would bring the second bridge back: not after an uninstall, nor as the advice when the extension is installed.
  *Result:* as asked, bugs 144 to 146. An entry in Claude Desktop's settings that starts another program file than the installed one is the user's: it stays and is named. With equal version numbers (two builds of `main`) the running program is
  used for the extension, and its full version is in the log. *Bridge installed* under the checks no longer says "Not installed yet" when the extension is there. Tried with made-up profile folders only, not in the real setup window.
  - *What it gives:* After setup there is exactly one bridge in Claude Desktop, and you know which version it is.
  - *Today:* Setup adds its own entry although the extension is there. Two bridges start, perhaps of two versions; it happened on the VM and had to be removed by hand.
  - *What to build:* One decision at the start of setup: is the extension installed? If yes, no entry, the old one of ours is taken out, and the log says how to update the extension. After an uninstall the window says what is left and does not offer *Install / Update* as the next step.
  - *What can go wrong:* An entry the user wrote for another program or another folder stays. A settings file that cannot be read is not touched. Claude Desktop from the Microsoft Store and the normal one keep their settings in different places: both were seen on the VM.
  - *Done when:* Tests with made-up profiles cover: nothing installed, only the entry, only the extension, both, an entry of someone else, a broken file, newer and older versions. The texts of the window are in the tests.
  - *Not in it:* Updating the extension by itself: Claude Desktop asks the user for that.

- [x] **14. Six more fault checks, offline** `review` `only reads` (the owner, 2026-12-29; see [PLANTED-FAULTS.md](PLANTED-FAULTS.md)). Read only, on exports, in
  `offline_check` with `what='all'` and *Worth a look*: (a) a timer whose time is a constant 0; (b) an output or bit that is set and nowhere reset (count resets by a whole word, a DB, SCL, an in/out parameter and the HMI-writable
  bits as "cannot tell", not as a fault); (c) a contact and its opposite in series, so the coil can never be on; (d) an output assigned twice in one SCL block, both outside IF/CASE/loops; (e) on and off limits of one output
  that overlap or are swapped; (f) one timer or counter instance called in two places (fault 20, the one that was missed).
  **First count, then decide:** write each check, run it on the real exports of Line1 and Project A to C, look at up to 20 hits per check by hand and write here how many are real and how many are false (counts only, no names). More
  than about 1 false alarm in 5: make it stricter, or leave it out and say so here. Words: "a list to check", never "fault". Then run the 20 planted faults again with the same list and write the new
  numbers next to the old ones; add 5 blocks that look like these faults but are correct, and none of them may be named. Speed: `what='all'` on a real export at most 20 % slower than before, times here.
  - *What it gives:* Claude names more of the faults it already sees in the code but does not point out. In the planted test it named 8 of 20 by itself.
  - *Today:* These six are readable in the answers, or missed (the double timer), but no check says "look here".
  - *What to build:* One check at a time in `OfflineChecks`, each with its own short text: what was found, where, and why it may be meant that way. Count on the real exports after each one, before the next.
  - *What can go wrong:* Correct code that looks wrong: a time of 0 as a deliberate "off", a bit reset by the HMI or by a whole word, two calls of one timer in branches that never run together, a set and a reset in different blocks.
  - *Done when:* Per check the counts "real / false / cannot tell" stand here, the 20 planted faults were run again, the 5 look-alikes stay silent, and the time is within the limit.
  - *Not in it:* Deciding that something *is* a fault, or changing code.
  *Result (2026-12-29):* `what='odd_logic'`, in `what='all'` and in *Worth a look*. Counted on the exports of three real PLCs (936 to 1,556 objects), the hits looked up in the code (of the 48 rows of one repeated pattern in (d), the first ones; the rest have the same operands and line steps); that block is in all three, so rows / different places:

  | Check | Real | False | Cannot tell |
  |---|---|---|---|
  | (a) timer with time 0 | 0 | 0 | |
  | (b) set and nowhere reset | 0 | 0 | 142 bits (memory, DB members, words, calls), only counted |
  | (c) never on | 2 rows / 1 place | 0 | |
  | (d) assigned twice in one SCL block | 48 rows / 16 places in one block | 0; at first 9 rows, the return value of a function called again: left out now | |
  | (e) limits overlap | 0 | 0 | |
  | (f) timer called twice | 2 rows / 2 timers | 0 | |

  (a), (b) and (e) had no hit on real code: for them only the planted faults and the tests speak. (b) names outputs (`%Q`) only. Counted: Project A, Project B and Line1. *Project C was not:* there is no export of it, and opening it needs the owner's log on.
  Planted faults again: 14 of 20 named (8 before), nothing said about the block without a fault. Look-alikes: more than the 5 asked for, in `OfflineOddLogicTests`, all silent. `what='all'` on two real exports: 4.1 to 4.5 s and 3.0 to 3.3 s,
  8 to 10 % slower.

- **Batch 4: new features** (the owner, 2026-12-29: "start adding the other features to the list"). Take them in this order, after 9 to 14: first what
  only reads, then what changes a project. For each: made-up data in tests and pictures; tests on both targets; tried on a `_Test` copy in V20 and V21; README, CHANGELOG and the list of tools; one feature per commit series, so
  that one can be left out. **What changes a project** also gets: hidden in read-only mode, *Review first*, a backup before, refused for anything fail-safe, and refused when the bridge cannot tell. A feature that is not solid is
  taken out again, with a new item that says why.
- [x] **15. Hardware, read only** (done 2026-12-29) `hardware` `only reads` Never write; answer in parts on a big station (69 devices), with times here.
  - **Hardware, read only (`tia_list_hardware`):** devices, racks and modules with order numbers and firmware, I/O
    address ranges per module, PROFINET device names and IP addresses, subnets and IO systems, which modules are
    fail-safe. Reads only; the hardware walk of the safety guard already does most of it.
  - *What it gives:* Ask "which modules are in this station, with which firmware, address and IP?" and get a list you can paste into a mail or a spare-parts order.
  - *Today:* No tool answers this. `Safety.cs` already walks through the hardware to find fail-safe modules, so the way is known, and it is slow on a big project.
  - *What to build:* `tia_list_hardware` with an optional `station` and `what` (stations, modules, network). Without arguments a short list: one line per station with its number of modules. Per module: slot, name, order number, firmware, I/O addresses, fail-safe or not.
  - *What can go wrong:* GSD devices without an order number, modules without addresses, sub-slots, a device in no IO system, two devices with the same IP address (say so), devices TIA Portal shows as "ungrouped". An attribute that is missing is "not available", never empty without a word.
  - *Done when:* Compared by hand with TIA Portal's device view for one PLC station, one I/O station and one GSD device; times for the short list and the full one on 69 devices are here; the answer stays small enough for one reply or is cut with a clear note.
  - *Not in it:* Online data (what is really plugged in), diagnostics, and any change; that is item 26.
  *Result (2026-12-29, V20, Line1 with 69 devices, second time each):* short list 4.0 s (6.7 KB), the PLC station 4.1 s, one I/O station 0.7 s, one GSD device 0.5 s, all modules 11.8 s for the first page (41 stations, 126 of 293 modules,
  cut at a whole station with "go on with from=42"), network 12.8 s (71 interfaces, 17 KB). The PLC, an I/O station, a GSD device and a reader whose addresses hang below its rack give the same order numbers, firmware, addresses, IP and
  device numbers as `HwProbe show` read from the project. That is the same programming interface, not the device view: **still to do is one look by hand** (*Needs the owner*). To make room for the tool in the list of all tools (limit 35,000
  characters) some argument texts of other tools were shortened.
  - *The owner's look (2026-12-29, rc.3, V20, Line1):* a PLC station, a valve terminal and a robot against the device view: modules, types, first addresses and the CPU's three interface addresses agree. The pictures did not show firmware, the last addresses or the devices' own IP addresses.
  - *Left: bug 170.* TIA Portal's yellow mark is on the terminal's safety part only, not on its 24 coils; the list says `fail_safe` for the module and puts both parts' addresses under it. When a module has fail-safe and standard parts, say which addresses belong to which
    (e.g. `fail_safe_addresses` beside `addresses`), also in the app; a module that is all fail-safe stays as it is. Unknown stays unknown, never standard. Test with a made-up module of two parts, and look at such a terminal in a `_Test` copy, read only.
  - *Bug 170 fixed (2026-12-29, 2669367):* a module with fail-safe and standard parts names the fail-safe ones under `fail_safe_addresses`, by the rule of the safety guard (a part marked itself, or below one that is); the *Ports* drawing marks it *F part*, and *F ?* when it could not be read.
    An F-CPU with inputs of its own says *none of these addresses*. Tests on made-up modules. **Left:** one look at a real terminal in a `_Test` copy, read only; they all ask for a log on now (*Needs the owner*).
  - *Seen on Line1 (2026-12-29, V20, 2d6b934):* all 12 terminals of the owner's kind name the 6 input and 6 output bytes of their safety part and leave out the 3 bytes of the 24 coils, as TIA Portal's yellow mark does; the 51 other fail-safe modules are all fail-safe and stay as they were. All 69 stations in one answer: 36.8 s, no station unread.
- [x] **28. Ports: list and checks, read only** (done 2026-12-29) `hardware` `only reads` (the owner, 2026-12-29; comes right after 15 and shares its walk through the hardware.)
  - **`tia_list_ports`:** one row per PROFINET port: device, interface, port, partner ports (`NetworkPort.ConnectedPorts`), and the
    attributes the port really has: `PortActivation`, `TransmissionRateAndDuplex`, `TransmissionRateAutoNegotiation`,
    `PortMonitoring`, `EndOfTopologyDiscovery`, `EndOfDetectionOfAccessibleDevices`, `EndOfSyncDomain`, `AlternativePartnerPorts`,
    `MediumAttachmentType`, `CableName`, `CableLength`, `SignalDelaySelection`, `SignalDelayTime`. They are dynamic: one a port lacks
    is reported as not available, never as off or as an error. Ask which ones exist and are writable (`GetAttributeInfos`).
  - **Checks, a list to look at, not a verdict:** connected ports with different speed settings; a port that is off but has a
    partner; no partner where the rest of the IO system has its topology set; monitoring on for only some ports. Count false
    alarms on Project A, B and C first; a check with too many stays out.
  - The answer says plainly that this is the project, not the real cables: never online, no diagnostics. IO-Link ports are left out.
  - *What it gives:* See at a glance which ports are off, which speeds do not match and where a device is not in the topology, without clicking through every device.
  - *Today:* Only TIA Portal's topology view and each port's own properties show it, one device at a time.
  - *What to build:* `tia_list_ports` on top of item 15's walk, filtered by device or by "only with something to check". Values in words ("100 Mbit/s full duplex"), with TIA Portal's own value beside it when a word is not known.
  - *What can go wrong:* A port with several possible partners (tool changer), a partner in another project part, ports of a switch that belongs to no IO system, a PC station. "Automatic" on both sides is fine, a fixed speed against automatic is worth a line.
  - *Done when:* The rows of three devices match TIA Portal's properties window; per check the counts "real / false" on Project A, B and C stand here; a device without any port attributes gives a clear line.
  - *Not in it:* IO-Link ports (item 40), live link status, cable faults.
  *Result (2026-12-29, V20):* `tia_list_ports`. Three devices of Line1 (a small switch, a robot by GSD, a big switch with fibre): 168 settings and all partners the same as `HwProbe show` read, what a port lacks under `not_available`.
  Whole project: 20 s for 225 ports, one station about 1 s. The checks, counted on three projects (772 ports):

  | Check | Line1 (225 ports, 69 stations) | Project A (332, 117) | Project B (215, 81) | False |
  |---|---|---|---|---|
  | Speeds of two partners differ | 0 | 0 | 0 | 0 |
  | Off, but connected | 0 | 0 | 0 | 0 |
  | Station without a partner, the others have one | 0 | 16 | 1 | 0: they have none; whether that is on purpose the project cannot say |
  | Monitoring on for only some connected ports | 0 | 0 | 0 | 0 |

  For the three checks without a hit only the tests speak. **Still to do, both need a person:** one look at the properties window (*Needs the owner*, with item 15), and the counts on Project C, which asks for a log on.
  - *The owner's look (2026-12-29, rc.3, V20, Line1):* four ports of a 16-port switch (fibre without a partner, copper without, copper to the CPU, a spare one) against *Port interconnection* and *Port options*: on, speed, autonegotiation, monitoring, both boundaries, partner, medium and alternative partners agree.
    Where the list has no value, TIA Portal shows the field greyed out (*End of topology discovery* and *Alternative partners* with a partner; sync domain, cable length and delay on all four). The *Ports* drawing in the app: partners, free ports and settings are right; the owner found the order wrong (bug 172, fixed in 290104f: by interface, then by number; plug-in ports carry the only interface's name, as in TIA Portal), and the plug-in ports drawn again as modules beside the switch (bug 173, fixed in cc35fe3: "it is one with many ports"). See it once on Line1's 16-port switch.
  - *Left: bug 171.* The unconnected fibre port has `CableName` = `FO_Standard_Cable_9` through Openness, but TIA Portal shows "---". Find out with `HwProbe` (read only, a `_Test` copy) when the value is real: fibre with and without a partner, before and after a cable is chosen by hand in an empty ZZ_ project.
    If it cannot be told apart from a chosen one, give the cable only for a port with a partner, else "not available"; the same in the app. Look at the other cable values in the same round.
  - *Bug 171 fixed (2026-12-29, 2a9c5a8):* `HwProbe cables` on V20, two XF204-2 in a scratch project, never saved: an untouched fibre port answers `FO_Standard_Cable_GP_50`, and the same after connecting and after taking it apart; copper answers `None`. A default cannot be told from a choice, so the cable is given
    only for a port with a partner, else *not available*, also in the app. These ports have no cable length or signal delay at all, so nothing was changed there. Not shown: what a cable chosen by hand answers (the one other cable the probe tried to write was refused by TIA Portal).
- [x] **29. Ports: the clickable drawing in the app, read only** `hardware` `only reads` (the owner, 2026-12-29: a picture of each device type where every port can be pressed.) After 28.
  - **The owner's agreed sketch is [port-view-sketch.html](port-view-sketch.html)**, made-up devices, open it in a browser. A *Ports* tab: pick a
    device, see it drawn with depth, press a port, its settings on the right, *Connected to* jumps to the partner, a mark on
    ports with something to check. In this item the settings are only shown; no fields to change, no Apply.
  - **Drawn by the app from the project's data** (kind of device, modules in their slots, ports with their real labels), in GDI+
    with the theme's colours: a few general shapes (controller, I/O station, switch, drive, other), so a new device needs no
    new picture. Never product photos, logos or pictures out of TIA Portal or a GSD file: the repository is public.
  - Keep each shape as data (outline, places for modules and ports) apart from the code that draws it, chosen by article number or
    GSD name with the general shape as the fallback, so better drawings can be added one at a time later (item 33).
  - Works with the keyboard (every port reachable, a plain list of ports beside the picture), at 100 to 200 % scaling and in
    both themes; never by colour alone; a device with many ports or modules stays readable. Screenshots only from made-up data.
  - *What it gives:* Press a port on a picture of the device and read its settings, and jump along the cable to the device at the other end.
  - *Today:* There is only the sketch the owner agreed to. The app has no hardware page.
  - *What to build:* First the shapes as data and the drawing on its own, tested as pictures from made-up devices; then the tab around it; then the marks from item 28. The hardware is read in the background, with a cancel button.
  - *What can go wrong:* A device with 24 or more ports, a station with 60 modules, very long names, 100 to 200 % scaling, dark theme, closing the project while the tab is open.
  - *Done when:* Every device of a `_Test` copy opens without an error, all ports can be reached with the keyboard, and pictures of the five general shapes are in the README, from made-up data.
  - *Not in it:* Changing a setting (item 26, fourth step) and pictures that look exactly like one product (item 33).
  - *Progress (2026-12-29):* the first step is there: five general shapes as data (`Viewer/DeviceShapes.cs`), their drawing (`Viewer/DevicePainter.cs`), a click and the arrow keys find each port; tested with 0 to 52 ports and 0 to 60 modules, both themes, 100 and 200 %. `BRIDGE_TEST_PICTURES=<folder>` saves the test's pictures. 
    Second step the same day: the *Ports* tab (`App/PortsView.cs`, its data from `Tia/PortPictures.cs`) with the marks of item 28 and the README's pictures. One device is read at a time, the picked one first; *Stop reading*;
    after three failures in a row it stops by itself. 
  - *Result (2026-12-29, V20, build 369ef19):* in the real app on a copy of Line1 all 69 devices opened, none with an error; the tab is there after 1 s, all devices are read after about 55 s in the background (62 MB, 555 handles).
    Seen on the first real pictures and fixed: the mark "to check" was out of view in a narrow window, and the mounting rail was drawn as a module. Every port can be reached with the keyboard (tests, 100 to 200 %). A station without
    a partner is not marked here: that check needs the whole project, `tia_list_ports` has it.
- [x] **16. Change history, office side** `review` `only reads` Offline and local only. The history lives in a folder of its own that the user names, never in the export folder.
  - **Change history, office side only** (the owner, 2026-12-19): plants like the owner's are strict on
    cybersecurity, so **nothing runs on the plant network or a factory PC**: no service, no connection, no install there.
    Exports leave the plant the way project backups already do (the approved USB stick, file transfer or project server),
    made with TIA Portal's own export menu. On an office PC, outside the plant network:
    1. file each export by PLC and date (a folder per PLC, or a local Git repository), without changing the export;
    2. `offline_compare` against the previous one by default: what changed since the last export, safety blocks first;
    3. a history per PLC: when each block last changed, and a short report per export to paste into a ticket.
    It only ever reads exports; it never connects to a PLC, TIA Portal on the plant side or the plant network. The README
    must also say plainly that whatever Claude reads leaves the company for Anthropic's cloud, so the user checks their
    company's rules before using it on production projects.
  - *What it gives:* "What changed on this PLC since the last export, and when did this block last change?", answered on the office PC, without anything on the plant network.
  - *Today:* `offline_compare` compares two folders the user names each time. Nobody keeps the order of the exports.
  - *What to build:* A tool that files an export (copy, date, PLC, size, a check that the copy is complete), one that lists the history, and "since when" per block. Compare with the one before by default. The report uses the same table as today's ticket report.
  - *What can go wrong:* The same export filed twice, an export of another PLC with the same name, an incomplete export (blocks missing is not "deleted"), dates from the files against the date of filing, two people filing at once, a history folder on a slow network drive.
  - *Done when:* Five exports of a made-up PLC give the right history per block, an incomplete one is named as such, the export folder is unchanged (compared before and after), and the README explains the way of the files and what Claude's cloud sees.
  - *Not in it:* Fetching exports from the plant, a service that runs by itself, and any connection to a PLC.
  - *Result (2026-12-29):* `offline_file_export` and `offline_history`; how it works is in [OFFLINE-MODE.md](OFFLINE-MODE.md#the-change-history). Tested with five exports of the made-up PLC (one of them
    incomplete), the export folder compared before and after, three filings at once, another PLC of the same name, a wrong or older date. On five real exports of Project A (1,556 files, 83 MB each, nothing else
    open but the long-open bridge of item 9): filing takes 49 to 69 s, the list and "when did each block last change" come at once, a report takes 10 s; the export folders are unchanged. Each filed export takes its full size on the disk.
    Found by the tests and fixed: a PLC put back to an older state was taken for that older export filed twice; a comment in SCL code counted as a change. Not tried: a real network drive.
- [x] **17. The last two checks from the planted faults** `review` `only reads` Read only. The same rule as item 14: count false alarms first, then decide.
  - **More checks the planted faults suggest** (2026-12-28, [PLANTED-FAULTS.md](PLANTED-FAULTS.md); six of them are item 14): interlock inputs left open also in `what='all'`; the tag's comment (its unit) next to a limit. Each needs a count of false alarms on a real PLC first.
  - *What it gives:* Two more kinds of mistake are pointed out: an interlock input that nobody connected, and a limit in the wrong unit.
  - *Today:* Open interlock inputs are shown only when asked for by name; the unit in a tag's comment is never compared with the limit beside it.
  - *What to build:* (a) open interlock inputs in `what='all'`, with the block's own default value next to it; (b) the tag's comment and unit printed beside the limit, for a person to compare. (b) says nothing about right or wrong.
  - *What can go wrong:* Inputs that are open on purpose because the default is safe, library blocks with dozens of unused inputs, comments in other languages, units inside names.
  - *Done when:* Counts "real / false" from the real exports stand here for (a), and (b) shows the comment for the planted fault it came from.
  - *Not in it:* Converting units or guessing the right limit.
  - *Result (2026-12-29), (a):* open inputs with such a name on three real PLCs: 280 (Project A), 137 (Project B), 121 (Line1), nearly all unused places of a block made for many (`enable_2` to `enable_16`). So `what='all'` names only
    those that at least half of the block's calls wire (a numbered input: at least two calls) or that keep TRUE, and counts the others. That leaves 3, 0 and 2 rows, and the planted fault 12. **Real 0, false 0, cannot tell 5:** three times one input of a
    sequence block that 23 of 26 calls wire, and twice a limit switch input that keeps TRUE; only someone who knows the machine can say if that is on purpose. `what='interlocks'` still lists every open input, now with the value it keeps.
    *(b):* the comment stands after `//` beside the limit, also for DB members and a block's own members: 204 of 389, 165 of 279 and 177 of 297 lines have one. The planted fault 7 reads `> 6000.0 // Pressure in bar, 0 to 10`.
- [x] **18. Pending changes: short, and finished ones out of the way** `app` Also the staging part of *Backups: a retention rule* below (finished changes to `staging\done\`), with a test for two processes at once. Nothing is deleted.
  - **`tia_pending_changes` lists the whole day:** after a day of work it returns every change ever staged (~60 entries,
    applied, failed and discarded ones included), so the one pending change is hard to find. Default to the pending ones
    plus the last few others, with `all=true` (or `since`) for the history.
  - *What it gives:* The one change that waits for you is at the top, not hidden among 60 finished ones. During the tests with rc.2 the app showed 90 entries, and none was really waiting.
  - *Today:* `tia_pending_changes` returns every change ever staged, and each call reads all of their files.
  - *What to build:* Waiting changes first, then the last few finished ones; `all=true` or `since` for the rest. Finished ones move to `staging\done\`; the app's list and counter follow the same rule ("90" becomes the number that really waits).
  - *What can go wrong:* Two bridges moving the same change, a move that is interrupted between its two files, an older version of the app reading the folder, an id from before the move that Claude still knows.
  - *Done when:* A test with two processes loses no change; an old id is still found; the time for the list with 300 finished changes is here, before and after.
  - *Not in it:* Deleting finished changes.
  - *Result (2026-12-29):* the app and `tia_pending_changes` follow one rule: waiting ones first, then the failed ones and the last 10 finished; `since` and `all=true` for the rest. To `staging\done\` go discarded changes and applied ones known to be saved;
    failed ones stay (someone has to decide), and applied ones not saved yet too (they may wait again). The rule from before stays: a finished change is deleted after 30 days, now looked for once a day.
    **The time for one listing (the app does one every 2 s):** 300 finished changes 74 ms before, 2 ms now; a copy of this VM's 2,324 changes 883 ms before, 12 ms now (the first 23 listings move 100 each and take up to 1.5 s).
    **Two processes:** 120 changes discarded and moved by two real processes at once: each by exactly one of them, none lost (three runs). An apply or discard with a list from before the move finds the change in `done` and is refused; without that it
    would have been applied a second time. A move cut off between its two files is finished by the next listing. An older version of the app does not see `done`: it says "no pending change" for such an id, and refuses to apply it, because the payload is gone.
- [x] **19. List the tags at once** `app` A write must still wait for the mark; test that first.
  - **List the tags at once, the fail-safe mark later** (reviewer, 2026-12-24, from bug 98): a first list without waiting for the hardware, saying that the mark is still
    missing; writes wait for it as now. The data types' sizes are not kept between calls: a stale one could let a write miss a fail-safe range.
  - *What it gives:* On a big project the tag list comes in seconds; today the first one waits until the hardware has been read.
  - *Today:* The list waits for the fail-safe mark (is this address used by an F module?), which needs the walk through all devices.
  - *What to build:* Answer with the tags at once and one line "the fail-safe mark is still being worked out"; the mark is there at the next call. The walk goes on in the background.
  - *What can go wrong:* A write that comes before the mark is ready must wait for it, not pass. A project closed or changed while the walk runs. The user reading "no mark" as "not fail-safe": the wording decides.
  - *Done when:* A test proves that a write waits; first list before and after on the F-CPU copy with times here.
  - *Not in it:* Keeping the sizes of data types between calls (a decision, see above).
  - *Result (2026-12-29, 787b478):* the first list waits 3 s at most for the hardware, then answers: `safety_io_pending` says how far it is, and each open I/O tag is marked `not checked yet`, so no mark never reads as "not fail-safe".
    The walk goes on one device at a time on the thread for TIA Portal while no call waits, and ends when the project closes or the bridge changes the hardware.
    **On the F-CPU copy (V20, 69 devices, 1,005 device items, 60 F modules; a table of 22 tags):** first list 22 s before, 5 to 6 s now; the whole mark was there at the next look 25 s later (0.8 s); a call in between took 0.4 to 0.8 s.
    **A write right after the first list waited for all 69 devices** (27 s, 9 s of it for finding every PLC) and was refused at the fail-safe address. Tests: a direct and a staged write, deleting the table, project closed, device added.
- [x] **20. Folders with a slash in their name** `app` Old calls with a plain path must work as before.
  - **Folders with `/` or `\` in their name** (from *Hard names*, 2026-12-07): TIA Portal V20 takes them as one folder's
    name, but the bridge splits `folder` at `/` and `\`, and `tia_list_blocks` shows `A/B` the same for a folder `A/B` and
    for `B` inside `A`. Such a folder cannot be named in any tool today. Needs a way to write a slash inside a name (an
    escape, or a list of names instead of a path) and a listing that tells the two apart.
  - *What it gives:* Folders called, for example, `Pumps/Valves` can be read, written and named like any other.
  - *Today:* The bridge takes the slash as "folder inside folder", so such a folder cannot be reached by any tool.
  - *What to build:* One way of writing it that works in every tool with a `folder`, the same in lists and in answers, so that a copied path always works. Decide between an escape and a list of names here first, with the reason.
  - *What can go wrong:* `A/B` as one folder beside `A` with `B` inside it; names with a backslash or with the escape sign itself; the folders remembered for restored blocks; pending changes staged before this change; the app's tree.
  - *Done when:* Create, list, read, write, copy, delete and restore work in both kinds of folder in the same project, on V20 and V21, and every old path in the tests still works.
  - *Not in it:* Renaming folders.
  - *Decided (2026-12-29):* an escape. A slash inside a name is written `%2F`, a backslash `%5C` (`%25` for a percent sign only where it would read as one of these). Not a list of names: `folder` would become another type in every tool, and a path
    copied from a list would not fit. Not `\/`: `\` already separates folders. Not `//`: it cannot tell a slash at the end of one name from one at the start of the next. An old path changes only if a folder's name really holds `%2F`, `%5C` or `%25`.
  - *So far (2026-12-29, 953cda3):* **V20 done** on the big copy: `ZZ_Slash/Pumps` as one folder next to `Pumps` inside `ZZ_Slash`; write, list, read, copy into both, delete, delete the folder, restore (the folder was made again): each time the right one.
    The app's tree shows the real names and needed nothing.
  - *Result (2026-12-29):* the same round on V21 (a small upgraded project, 33b49e2): both kinds of folder side by side, each step in the right one, everything deleted again.
- [x] **21. Open a project archive** `app` Into a new, empty folder that the user names; refuse a folder that has files; the archive itself is never changed.
  - **Open a project archive** (from *Opening projects, the odd cases*, 2026-12-07): `tia_open_project` refuses a
    `.zap*` and tells the user to retrieve it in TIA Portal. Openness can retrieve it (`Projects.Retrieve` into a folder),
    which would need a target folder argument: a new feature.
  - *What it gives:* Give Claude a `.zap20` or `.zap21` file and it opens the project, without retrieving it by hand first.
  - *Today:* `tia_open_project` refuses an archive and explains how to retrieve it in TIA Portal.
  - *What to build:* A target folder as an argument. Before: is it empty, is there room for the unpacked project, does the version match? Then retrieve and open, and say where the project now lies.
  - *What can go wrong:* An archive from an older version (it would be upgraded: ask, never silently), one with a password, a damaged one, a path that gets longer than 260 characters, a stop in the middle that leaves half a project behind.
  - *Done when:* An archive of a `_Test` copy opens on V20 and V21, every refusal above was seen, and the archive is the same to the byte afterwards.
  - *Not in it:* Making archives, and opening an archive in read-only mode if it has to be upgraded.
  - *So far (2026-12-29):* written and tested with a simulated TIA Portal: `retrieve_to` on `tia_open_project`. TIA Portal makes no archive of a project with unsaved changes (seen on V20).
  - *Result (2026-12-29, 33b49e2, real archives of `_Test` projects):* a `.zap` is a ZIP file. **V20 and V21:** an archive of the own version opened in 2 s; one of V20 was refused on V21 and, with `upgrade=true`, upgraded (the V20 project stays next to it).
    The project lands in `<folder>\<its own name>`, not the archive's name, so the check for paths that are too long can only guess that part. The archives were the same to the byte afterwards.
    Seen refused: no folder given, a folder with files, a path too long, a half copied archive, no archive at all, another version, a project already open. No room: only with the simulated TIA Portal.
    **Found: bugs 154 to 156.** TIA Portal opened an archive with 400 changed bytes without a word; the bridge now checks every file first (97 MB in under 2 s). Protected project: it is unpacked, then the Log on window comes (nobody was there: 10 minutes); logging on to one was not tried.
  - *From the review (2026-12-29 09:08):* also try a password-protected archive with a wrong password first, then the right one. The bridge asks up to three times and calls `Retrieve` again each time, into the same folder: does TIA Portal unpack before it asks,
    and does the second call then fail or mix with the files of the first? If so, unpack once and only log on again. The accepted log on is also saved under the archive's path, not the unpacked project's: see that opening the `.ap` file afterwards finds it.
  - *Answer (2026-12-29, 33b49e2):* yes, V20 unpacks before it asks: after a log on nobody answered, all 260 files were there. So now it is unpacked once: after a wrong password the bridge opens the unpacked `.ap` file, and the accepted log on is saved under
    that file's path. Tested with the simulated TIA Portal (wrong password, then the right one). On the real one it needs someone to type a password: under *Needs the owner*.
- [x] **22. Refuse deleting what is still used** `changes` `safety guard` Building the index can take a minute: say so while it runs.
  - **Refuse deleting what is still used** (the reviewer's option B, 2026-12-07): `tia_delete_block` and
    `tia_delete_tag_table` refuse while something uses the target, unless `allow_in_use=true`, building the index if it is
    not built yet. Until then the answer names the known uses (*Deleting what is still used*, done).
  - *What it gives:* A block that is still called somewhere is not deleted by mistake.
  - *Today:* The answer names the known uses, but the deletion goes through.
  - *What to build:* Refuse and list the uses (first ten, then a number); `allow_in_use=true` deletes anyway, and the review page shows that this was asked for. The search index is brought up to date first.
  - *What can go wrong:* Uses the search cannot see: know-how protected blocks, HMI, calls by number, blocks that are not compiled. Then say "could not look everywhere" instead of "not used". A block that only its own instance DB uses. Deleting a whole folder whose blocks only use each other.
  - *Done when:* Tests for each of these; on the F-CPU copy a used block is refused, an unused one goes with its backup, and the time with and without an index is here.
  - *Not in it:* Deleting the callers too.
  - *Decided (2026-12-29):* used or not checkable: refused, when staged and again when applied, unless `allow_in_use=true`. A user that itself waits to be deleted, or to be replaced by a version that no longer names it, does not count when staging, but must be applied first.
    Only its own instance DB uses it: refused with "delete the DB first" (that order always works). Two blocks that only use each other need `allow_in_use` once. What cannot be read does not refuse: "no use found, but could not look everywhere: ...".
  - *So far (2026-12-29, 2ce804f):* a test for each case. **F-CPU copy, V20:** a used block refused with its caller named, 18 s in a new bridge (finding the PLC and bringing the index up to date); after its caller was deleted, it went with a backup.
    On an F-CPU the answer always names the know-how protected F-OB as not read.
  - *Result (2026-12-29, 2ce804f):* the first delete with no index at all: 67 s on that copy (the index is built, and the wait says so); with one 14 to 18 s in a new bridge.
- [x] **23. User constants, and comments in every language** `changes` `changes projects` Changes a project: rules above.
  - **User constants:** the bridge neither lists nor writes a tag table's user constants (`PlcUserConstant`); the project
    has none, so nothing is lost today. A `constants` part in `tia_list_tags` / `tia_write_tags` would cover them.
  - **Comments in every project language:** `tia_write_tags` (like the other tools) writes a comment in the editing
    language only (de-DE here; en-US stays empty). An optional `{ "de-DE": ..., "en-US": ... }` form would fill all.
  - *What it gives:* Tag tables with constants are complete in Claude's answers, and a comment can be written in all project languages at once.
  - *Today:* User constants are neither listed nor written. A comment goes only into the editing language; the others stay empty.
  - *What to build:* Reading first: constants in `tia_list_tags`, comments in every language when asked. Then writing: a `constants` part in `tia_write_tags`, and a comment either as one text (as now) or per language.
  - *What can go wrong:* A constant that blocks use with another value than before (name the uses), a data type the value does not fit, a language the project does not have (refuse and list those it has), a table restored from an older backup without constants.
  - *Done when:* Write, change, delete and restore work on V20 and V21; a round trip leaves other languages unchanged; replacing a table never loses its constants without a word.
  - *Not in it:* Translating texts, and system constants.
  - *So far (2026-12-29, 8bba6cb):* **reading done:** constants with type, value and comment in `tia_list_tags`; `languages=true` gives every comment in all languages. Tried on V21 with a small test project by importing tables: TIA Portal stores **any** text as a value
    without a word (`abc` for an Int, 70000 for an Int), so the bridge must check it; an import without the constants removes them without a word, and the blocks that use them no longer compile. Found: bug 157.
  - *So far (2026-12-29, bf7f44d and 1454ce6):* **writing done:** `constants` in `tia_write_tags`, a comment as one text or per language, values checked against their type (also in an imported table), the users of a changed constant named.
    **V21, small test project:** five constants of different types created, one changed (users in LAD and SCL named, the blocks compile), the table refused while used, deleted with `allow_in_use`, restored with all values and comments.
    Found there: bug 160, a constant in a LAD network was not seen by any search. A single constant is not deleted on its own: only with its table, or by importing the table without it.
  - *Result (2026-12-29, 1454ce6):* **done.** **V20 and V21, a project with three languages:** a tag and a constant with a comment in two languages; one text changes only the editing language, a text for one language only that one, the others stay; a language
    the project does not have is refused with the list of those it has; the table deleted and restored comes back with the last values and all comments (V21 and V20). **F-CPU copy, V20 (nothing saved):** a constant changed with its user named, 80 s the first time
    (939 objects read for the index), then 19 s; the used table refused in 8 s, deleted after its user was gone. Only the F-OB cannot be read there, and it does not block the change. The line under *Pending changes* counted only tags; it counts constants too now.
- [x] **24. Put the other languages back after a source replaced a block** `changes` `changes projects` Changes a project: rules above. When a text cannot be placed for certain, leave it out and say so.
  - **Put the texts in other languages back after a source replaced a block** (reviewer, 2026-12-24, from bug 114): until then the answer says which are lost. It needs a
    second import, and old texts must not end up on the wrong member or network.
  - *What it gives:* Comments and titles in a second language survive when Claude replaces an SCL block.
  - *Today:* They are lost, and the answer says which ones.
  - *What to build:* Read all texts before the change, replace the block, then put back the texts of members, networks and the title that can be matched for certain, in a second import. The answer lists what came back and what did not.
  - *What can go wrong:* A renamed or moved member, two members with the same name in different structures, a comment whose meaning changed with the code, the second import failing after the first went in (the block must stay usable, with its backup named).
  - *Done when:* A block in two languages comes back with every text that belongs to an unchanged member, nothing on a wrong one, on V20 and V21.
  - *Not in it:* Texts inside the SCL code: they exist only once.
  - *Result (2026-12-29, b2f6813):* **done.** A text goes back only when the member (whole path and data type) or the network (by its content, never its place) is the same **and** its text in the editing language is the same as before; everything else is named in the
    answer. When the second import fails, the block stays as the source made it (tested). **V20 and V21, a project with three languages:** a function block, a data block, a data type and an STL block, each replaced by changed source: 24 texts back in German and
    Portuguese, in the right places also with a new network in front; a comment with another meaning and a removed member left out and named; all compile. Each replace took under a second.
- [x] **25. SCL: replace one region or a few lines** `changes` `changes projects` instead of the whole source (from the README's roadmap). Changes a project: rules above. The rest of the block must stay the same to the letter; refuse when the old text is
  not found exactly once; compare in *Review first* as for networks.
  - *What it gives:* Claude changes three lines in a block with 2,000 lines, and you review three lines.
  - *Today:* The whole source is written again: slow, expensive in tokens, and it carries the risk that something else changes on the way.
  - *What to build:* A tool that gets the old text, the new text and if needed the region's name. It works on the source TIA Portal gives, checks that the old text is there exactly once, puts the new text in and goes the usual way: backup, review, import, compile messages.
  - *What can go wrong:* The same text twice, tabs against blanks, line ends, a change in the declaration part, `REGION` inside `REGION`, a block changed by someone since Claude read it (refuse), texts in other languages (item 24).
  - *Done when:* Everything outside the change is the same to the letter in tests with long blocks, the review page shows only the changed lines, and the refusals above were seen.
  - *Not in it:* STL, and search-and-replace over many blocks.
  - *Result (2026-12-29, 0968e2f):* `tia_edit_source`: several old and new texts in one call, each there exactly once, if needed within one `REGION`. It goes the way of `tia_write_source` (guards, backup, review, compile).
    **V20, own scratch project, nothing saved:** three places changed in an SCL block of 2,320 lines, read back before and after: only those lines differ, 0 errors. Seen there: a text that is there 99 times, one with other blanks (TIA Portal indents a new
    source anew, so the text must be as `tia_read_block` shows it), a DB, further edits going into the waiting change, and a waiting change refused because the block was changed meanwhile. Not tried on V21.
- [x] **38. Open inputs that make no difference are not reported** (done 2026-12-29) `only reads` `the owner asked for it on 2026-12-29` **Do this now, on a local branch (reviewer, 2026-12-29, 16:10 UTC): it needs no TIA Portal and no owner; it goes to `main` after the tag of 0.15.0-rc.3.** The five open inputs found on the owner's projects were looked at in the code: three were false alarms.
  - *What it gives:* A shorter *Worth a look*: an open interlock input is named only when the calls that wire it really do something else.
  - *Today:* The check counts how many calls of a block wire the input. On Project A, 23 of 26 calls of one library block wire it, but each only passes in the same member of its own instance DB, which nothing in the program writes. An open input keeps that same
    member's value, so all 26 calls behave alike, and the three open ones were reported. In every call the comment says what the input is for; the finding did not show it.
  - *What to build:* (a) A call that wires an input to the same member of its own instance DB counts as open, not as wired. (b) If nothing in the export writes that member, say so once per block, not once per call; if something does write it, keep the finding and name the writer. (c) A constant equal to
    the start value counts as "same as open". (d) The block's or network's own comment on that input, when there is one, stands beside the finding. The same for `what='all'`, `what='interlocks'` and the app.
  - *What can go wrong:* A real finding goes quiet. An HMI or another PLC can write the member, and an export does not show it: so the count of what was left out stays in the answer, with that reason. A safety block's input is never left out. A missing instance DB or start value counts as "not known": report it.
  - *Done when:* Tests with made-up blocks for each case, also writer present, start value TRUE, multi-instance and missing DB. On the three real exports: list every finding that went away, and why, in this item (only counts and Project A/B/C, no real names).
  - *Not in it:* Judging whether an open input is right. That stays the person's.
  *Result (2026-12-29, 9d8ee64):* what went away, on the three real exports (*all*; before → after, same speed):

  | Export | Named | Why |
  |---|---|---|
  | Project A | 3 → 0 | the three false alarms: 23 of 26 calls of one block pass only their own instance DB's value, which nothing writes |
  | Project B | 0 → 0 | |
  | Line1 | 2 → 2 | both keep TRUE; now with the block's comment on the input |

  The full list names that input once per block on all three (17 to 26 calls). An input whose start value or instance DB is not in the export, one of a safety block, and one the program writes stay as they were or name the writer.
- [x] **26. Hardware, changing it** `hardware` `changes projects` **Done 2026-12-30:** Claude can add a standard module, set IP address and PROFINET name, put a device into an IO system and set a port; a port also from the *Ports* tab. All with review, tried on V20 and V21. A standard device at a fail-safe PLC too, always with review, as the owner allowed. The riskiest one, so last, and in four steps, each finished before the next: a module, then name and IP address, then the IO system, then port settings. Only on `_Test` copies; before the first, write here how it is undone.
  - **No I/O modules in a new station:** `tia_add_device` adds a station with its CPU, but nothing can plug a module into
    its rack (S7-1517 has no onboard I/O), so a new program's `%I`/`%Q` tags compile with the warning "Inputs or outputs
    are used that do not exist in the configured hardware". Consider `tia_add_module` (`DeviceItem.PlugNew` on a free rack
    slot, order number like `tia_add_device`), with its addresses in the answer.
  - **Hardware, changing it:** `tia_add_module` (see above), set IP addresses and PROFINET device names, assign a device to
    an IO system. Each with review mode, backups (an export of the device before), and refused for fail-safe modules and
    the F-CPU's safety settings.
  - **Port settings, the fourth step** (the owner, 2026-12-29; needs 28 and 29): change the writable port attributes and the partner
    port (`ConnectToPort`, `DisconnectFromPort`) from the *Ports* tab and as a tool. Old and new value shown before anything is
    applied, old values saved so they can be put back, a setting the port lacks stays greyed out, read back after writing. If it
    is not solid, 28 and 29 ship without it. It reaches the PLC only when the user downloads.
  - *What it gives:* Claude prepares a station: plugs the modules, sets IP address and device name, puts it into the IO system and sets its ports. You check it before it goes in.
  - *Today:* Only a station with its CPU can be added.
  - *What to build:* Four steps, each finished and released on its own. Every one: show old and new, save the device before (export), apply, read back, compare. Order number and firmware must exist in the installed catalogue, otherwise the nearest ones are named.
  - *What can go wrong:* An IP address or device name that is taken, a slot that is taken, addresses that move because a module is plugged in between (name the tags that no longer fit), a device that belongs to an F-CPU's safety program, hardware that will not compile afterwards.
  - *Done when:* For each step: undone completely on a `_Test` copy, in V20 and V21, every fail-safe module refused, and the hardware compiles as before.
  - *Not in it:* Fail-safe modules and settings, downloading, drives, whole stations out of AML files.
  - **Step 1, a module: how it is undone** (V20, `tools/HwProbe plug`, 2026-12-29): `DeviceItem.Delete` on the plugged module; the station is then as before. Nothing is replaced (a taken slot is refused by TIA Portal too) and no address of another
    module moved, also with a module plugged in between, so there is nothing to save before; the review page shows the station before and after. The catalogue (`HardwareCatalog.Find`, 0.2 s) knows every firmware version, and says "fail-safe" and "PROFIsafe"
    in its description, so a fail-safe module is refused before it is plugged. `CanPlugNew` (30 ms) says no to a taken slot, a slot that does not exist, a module of another system and an unknown firmware. `PlugNew` 0.1 s.
    An ET 200SP module without an IO system has no address yet (-1).
  - **Step 1, so far (2026-12-29, 0fd3208):** `tia_add_module`, with review. **V20 and V21, own scratch project, nothing saved:** three modules plugged, one of them between two others, no address moved, all read back; a taken slot, an unknown firmware
    and order number (the nearest named), an ET 200SP module and a fail-safe module refused; the same answers in both versions. The first one takes 23 s (the catalogue is loaded), the next 1 to 3 s.
    **Taking it out, V20 and V21 (`tools/HwProbe undo`, own scratch project, nothing saved):** station and addresses exactly as before; the hardware compiles as before (the same 3 errors and 1 warning about passwords the empty scratch project always has).
    With the module in slot 5 and 2 to 4 empty there were 3 more errors, "There is a gap in the rack": the tool now says so. **F-CPU copy (V20):** the CPU's station and an ET 200SP with a fail-safe module refused. An ET 200SP without one showed
    bug 166: the module went behind the server module, which closes the station; refused since dd74d64, seen on the same station.
    **Left:** the owner's decision about standard modules in stations of an F-CPU (the reviewer wants facts first, after rc.3: see *Questions for the reviewer*). *Idea:* most ET 200SP stations end with a server module, so there the tool can add nothing
    until a person moves it; whether the bridge may move it by one slot (it has no addresses) is worth a probe.
  - **Step 1b, standard modules in stations with a safety side: do this next, before step 2** (the owner, 2026-12-29, 21:25 UTC: "we need those, they are important"). This replaces the reviewer's "stays refused" under *Questions for the reviewer*.
    - *What it gives:* Claude can also add a normal input or output module to the F-CPU's own rack and to an ET 200SP station with F modules, which are most stations of the owner's projects.
    - *Today:* every station with a safety side is refused. Plugging alone changed none of 3,316 safety values; compiling was not tried.
    - *What to build, first the test:* a probe, on an F-CPU `_Test` copy, never saved, never downloaded, closed without saving at the end. Compile hardware and software once **without** the module and read all safety values; then plug the module, compile again and read them again. Compare the two compiled states, not the state before compiling.
      For this probe only, and only in such a copy, compiling the safety program is allowed; the bridge's own rule (reading never compiles a safety block) stays. If TIA Portal asks for a safety password, stop and write it here. Both places: the F-CPU's rack, and between two modules of an ET 200SP with F modules. V20, and V21 where a copy can be opened.
    - *Then the guard:* refuse only when the **module** is fail-safe, not when the station is. Before plugging, read the F-addresses, I/O addresses and attributes of the station's fail-safe items; after plugging, read them again. Any difference, or a value that cannot be read: take the module out again and say so. The review page says in plain words that the station has a safety side,
      what was compared, and that a person checks the F-signature in TIA Portal after compiling.
    - *What can go wrong:* an F address or signature that differs after compiling (then **stop**: keep the refusal, write the values here, the owner decides again); an unknown module type counted as standard (what cannot be read counts as fail-safe, as now); taking out fails (name the slot, tell the person to close without saving).
    - *Done when:* the comparison after compiling shows no difference in both places, tests cover the F module refused, the difference that takes the module out again, and the unreadable value; the full suites pass.
    - **The test, V20 (2026-12-29, `tools/HwProbe fbeside compile`, e31eda7, F-CPU copy with 62 F items and 108 safety blocks, no safety password, closed without saving): 0 differences in 3,424 values**, each time after compiling hardware and software: compiled twice without the module,
      with `6ES7 521-1BH00-0AB0` in slot 2 of the F-CPU's rack, taken out again, with `6ES7 131-6BF01-0BA0` in an ET 200SP with 8 F items between its last module and the server module (moved one slot on for the test), taken out again. No errors.
      **What it does not show:** the hardware was compiled anew (17 to 21 s, 3 s when nothing changed), but TIA Portal saw no reason to compile a safety block again (software 2 s, no block with another date), so a forced rebuild of the safety program was not tried.
      The collective F-signature cannot be read by Openness, only each block's. **V21 not tried:** its F-CPU copies ask for a log on.
    - **The guard is built (2026-12-29, 501a43d):** as above; also, when a fail-safe value still differs after the module was taken out again, the answer says so and to close without saving. **Tried on the V20 F-CPU copy**, closed without saving: `6ES7 526-1BH00-0AB0` (fail-safe) refused; `6ES7 521-1BH00-0AB0` waited for review with the
      safety note, was applied into slot 2 in 9 s, 8 fail-safe values of the CPU compared, nothing changed. An ET 200SP was refused because its server module closes it, so **the tool's compare of F modules' own values has only run in the tests**; the probe read the same attributes on the copy, all readable.
      *Idea for the owner:* most ET 200SP stations end with a server module (step 1), so there the tool helps only once it may move that module one slot on; the probe did that without a difference.
    - **Reviewer, 2026-12-29, 22:10 UTC:** test and guard are good; step 1b is finished for the CPU's rack. The server module is the owner's decision (*Needs the owner*): until a yes, the tool does not move it. Go on with step 2, which keeps refusing stations with a safety side.
    - *Not in it:* fail-safe modules and their settings, moving a server module, downloading. Step 2 keeps refusing stations with a safety side until the owner says otherwise.
  - **Step 2, name and IP address: how it is undone** (V20, `tools/HwProbe names`, 2026-12-29, own stations in an empty scratch project, nothing saved): writing the old value back; on an ET 200SP everything was then as before, alone and in a subnet, and no other station changed. Each write takes 10 to 40 ms.
    - The name can only be written when `PnDeviceNameAutoGeneration` is off; switching it on again brings the automatic name back.
    - **TIA Portal takes almost everything, so the tool has to check:** an address another station has, the network's own address (.0), the broadcast address (.255), another network than the subnet's; a name another station has, an empty one, one with two dots, one of 300 characters (its converted name is then empty). It refuses only what is no address or mask at all.
    - A name with capitals, spaces or `_` is taken and converted (`PnDeviceNameConverted`); the device gets the converted one, so the answer has to show it.
    - Putting a station into a subnet can change its address by itself (192.168.0.1 became .2 and .3).
    - **In an IO system the devices follow the controller:** the CPU's address 192.168.0.1 -> 10.20.30.40 made the devices 10.20.30.2 and .3 at once, and its mask is theirs too (a device's own mask cannot be written there). Within the same network nothing else moves. Writing the CPU's old value back brought all of them back.
    - The CPU's interfaces answer like an ET 200SP, and **V21 answers like V20** (c1058dd, the same 377 lines).
    - **Built (2026-12-29):** `tia_set_network` (IP address, mask, PROFINET name of one interface), with review. It refuses what is listed above, a new network or mask for a controller with devices, and stations with a safety side; every Ethernet interface of the project is read before and after, and the old values are put back when something else
      changed. The old values are saved first in `network-settings-before.jsonl` beside the activity log. **Tried on the V20 F-CPU copy** (dd1fa5b, closed without saving): a switch of the IO system got a free address and the name `ZZ_Test 1` (on the device `zzxbtestxa17567`), 69 other interfaces read before and after, then the old values again; the F-CPU, a taken address and one outside the controller's network refused.
      14 to 20 s a call, because every station is read. An automatic name could not be made automatic again: `profinet_name='(automatic)'` does it now. **Again with e597b3a, V20:** address and name changed and undone completely, the automatic name too; the F-CPU's station compiled before, changed and undone: 0 errors and the same 2 warnings each time, and the compiler's consistency check says "the safety program is already consistent".
      **V21** (scratch project, a CPU without a subnet): address, mask and name changed and undone, the broadcast address refused, the hardware compiled with the same 3 errors about passwords and 1 warning each time. **Not tried in V21:** the tool on a station in an IO system (the probe wrote there, with V20's answers).
    - **Step 2 is finished**, except stations with a safety side, which stay refused until the owner says otherwise.
    - **Reviewer, 2026-12-29, 23:12 UTC:** steps 1c and 2 read, both good. One bug fixed (176, 3449a73): IO systems were compared by name, and two controllers can have one of the same name. Now the objects are compared; the name with the same subnet counts only when no object is equal.
      **Please check with your step 3 probe**, two controllers in one subnet, both IO systems named alike: does `Equals` say "the same" for one IO system reached through the controller and through a device, in V20 and V21? Step 3 needs that too. `Ports.NotInTopology` groups by the name as well: two such systems are counted as one there; correct it in step 3 if the probe shows that the names can be equal.
  - **Step 1c, make room before the server module** (the owner, 2026-12-29, 22:43 UTC: "Allow moving it"). Finish what you are building in step 2 first, then this, before step 3.
    - *What it gives:* `tia_add_module` also works in ET 200SP stations that end with a server module.
    - *Today:* they are refused, because the server module closes the station.
    - *What to build:* only when the wanted slot is the server module's own: move it one slot on (`CanPlugMove`, `PlugMove`), plug the new module into the freed slot, read everything back. No other module is ever moved. The review page and the answer say it in plain words: "the server module moves from slot 8 to 9". With a safety side, the fail-safe values are
      read before the move and compared after plugging, as in step 1b.
    - *What can go wrong:* no slot left behind the server module (refuse before anything moves); the module does not fit after the move, a value or address differs, or something cannot be read (take the module out, put the server module back, read again and say whether all is as before); putting it back fails (name both slots, tell the person to close without saving); a last
      module that is not certainly a server module (refuse).
    - *Done when:* tried on a `_Test` copy, never saved, in an ET 200SP with F modules (this also runs the tool's compare of F modules' own values for the first time) and in one without, V20, and V21 where a copy opens; tests for each case above; the full suites pass.
    - *Not in it:* moving any other module, fail-safe modules, closing gaps.
    - **Step 1c is finished** (155a58d, 2026-12-29). Both suites pass; tests cover no slot behind it, two server modules, the module or an address or a fail-safe value that is not right after the move, a move that fails, and putting back that fails.
      **V20 F-CPU copy, closed without saving:** `6ES7 131-6BF00-0CA0` into slot 4 of an ET 200SP without F modules (server module 4 -> 5) and into slot 10 of one with 8 F modules (10 -> 11): no address moved, the 328 fail-safe values of the second one unchanged, an F module and a slot behind the server module refused.
      The F-CPU's station compiled before and with both modules in: 0 errors and the same 2 warnings, the safety program "already consistent", not compiled anew. **V21, the same two stations:** the same answers, 344 fail-safe values unchanged; **not compiled there**, because right after an upgrade it would compile the whole safety program.
      **Seen in tests only:** the bridge putting both modules back when something is wrong; in the two projects nothing was wrong. Taking the module out and the server module back was done by the probe in step 1b (V20).
    - *A V21 copy with an F-CPU that opens without a question:* an old V20 run copy opened with `upgrade=true` (319 s) uses the saved log on. The upgraded copy stays under `C:\Projects` (its name ends with `_Test_V21`); item 30's V21 times can be taken the same way.
  - **Step 3, the IO system: how it is undone** (V20, `tools/HwProbe iosystem`, 2026-12-30, own stations in an empty scratch project, nothing saved): out of the IO system, out of the subnet, and the old values written back; then everything read is as before.
    - A device has to be in the controller's subnet first; without it, and while it is in another IO system, TIA Portal refuses. Going into the subnet gives it a free IP address, going into the IO system a device number and its first I/O addresses.
    - **Going out loses the device number**; in again it gets the lowest free one (77 became 1). An own update time and watchdog are only hidden while it is out: in again they are there, also at another controller (V21). The IP address and the I/O addresses stay. To another controller: the IP address follows into its network (192.168.0.50 -> 10.1.1.50), the I/O addresses stay.
    - **TIA Portal takes a device number another device has**, so the tool has to check it. It refuses a taken I/O address and names the next free one.
    - **The reviewer's question:** yes, `Equals` (and the hash code) say "the same" for one IO system reached through its controller, through a device and as created, and "not the same" for a second one with the same name and number in the same subnet. TIA Portal allows such a second one, so `Ports.NotInTopology` was wrong too: bug 177, fixed.
    - **V21 answers like V20.**
    - **Built:** `tia_set_io_system` (in, to another controller, out), with review. All stations are read before and after: network settings, device numbers, connector settings, I/O addresses; if anything else changed the device goes back with its own settings. The old values are saved first, in the same file as those of step 2.
      It refuses a taken device number or PROFINET name, a PLC as device, a device shared by two IO systems, a controller without an IO system, and a safety side on the device or on a controller, the old one too.
    - **Tried on V21 (682f5ad) and V20 (d629eb8)**, own stations in an empty scratch project, two controllers whose IO systems have the same name, nothing saved: a loose device in with a wanted number and out again, a device with an own update time to the other controller and back; each waited for review and was applied. The same answers in both.
      Afterwards the hardware list was as before, except the IP address and the I/O bytes of the loose device, which the answer names (the I/O bytes cannot be taken back, the address with `tia_set_network`). The controller's hardware compiled with the same 3 errors about passwords and 1 warning as always. Four wrong requests refused. About 2 s a call with 5 stations.
      **Seen in tests only:** putting the device back when something else changed. **Not tried:** a big project (every station is read twice, so expect the 14 to 20 s of step 2), a refusal on the F-CPU copy.
    - **Built: a standard device at a fail-safe PLC (984f846)**, with the owner's limits: a device with a fail-safe module is refused; it always waits for review, also when *Review first* is off; the fail-safe values of all stations of the project are read before and after,
      and if one differs or cannot be read the device goes back; the answer asks the user to check the collective F-signature. Between two PLCs both are looked at. A test for each limit.
      **Tried on the F-CPU copy, V20,** with an own station, into the IO system and out: 2,514 fail-safe values, none changed; closed without saving. Applying took 111 s and 105 s there, because every station is read twice. *Not tried:* the tool on V21, and with a device the project already had.
    - **Step 3 is finished.** *Idea:* a controller without an IO system is refused; the tool could create one. *Next:* step 4, the port settings.
  - **Step 4, port settings: what TIA Portal does** (`tools/HwProbe portset`, 2026-12-30, V20 and V21 the same; a CPU 1516, two ET 200SP and a switch in an empty scratch project, nothing saved):
    - *Taken and put back completely:* port on/off, port monitoring, the three boundaries (accessible devices, sync domain, topology discovery), alternative partners, signal delay by length or time. A port that is off lists none of its other settings, but they are all back when it is on again.
    - *Speed:* TIA Portal refuses every value the port cannot do; there is no list to ask, so it has to be tried. The CPU and ET 200SP ports took only automatic and TP 100 Mbit/s full duplex, the switch also TP 10 half/full and TP 100 half.
      **A fixed speed can switch port monitoring on, and it stays on when the speed is automatic again**: so monitoring must be saved and written back too.
    - *With a partner, speed, monitoring and signal delay change at both ports;* on/off and the boundaries tried do not. The answer must name the partner's port.
    - *Partner:* setting and taking apart works from either side (20 to 40 ms), needs no common subnet, and all is as before afterwards. Refused by TIA Portal: a port that has a partner already, the port itself, two ports of one device, taking apart what is not connected; the text is only "No interconnection can be created", so the tool must say why itself.
      A partner hides the boundary for topology discovery. A port that is off can get a partner; the hardware compile then warns "is interconnected but disabled".
      With alternative partners on, a second partner was refused; not known why, so the tool leaves alternative partners alone.
    - *Not tried:* writing another cable length or cable, fibre ports, ports of a shared device, a port with a safety side.
  - **Step 4, the tool: built** (55e0e09): `tia_set_port` with station, port, setting and value, named as `tia_list_ports` prints them; `partner` is a setting too. One setting a call, with review. All ports of the stations concerned are read before and after; what TIA Portal changes at the partner is said, and
    if anything else changed the old values are written back. The old values are saved first, in the same file as those of steps 2 and 3. Left out: cable length, signal delay, alternative partners. Refused with a safety side, also at the partner's station.
    - **Tried on V21 and V20 (55e0e09)**, own stations in an empty scratch project, nothing saved: a port off and on, a partner on and off, a fixed speed and back, monitoring back. The same answers in both, and the port lists before and after are identical. Five wrong requests refused. 1 to 3 s a call.
      Seen in tests only: putting back when something else changed. Not tried: a big project (only the stations concerned are read, so it should not matter), fibre.
    - Found there: after a complete put-back the answer still warned that TIA Portal may have changed part of it (bug 178, also in steps 2 and 3).
    - **From the *Ports* tab: built.** Select a setting, *Change...* (or a double-click): it opens as a review with old and new value, and is written with *Apply* there, also while *Review first* is off. What the port lacks is grey. Both ends are read again afterwards. **Tried in the app (4b7af7d)** on V20 and V21, own stations, nothing saved: a speed chosen in the tab, seen in the review as "chosen in the app", applied, read back by the bridge, and the tab showed it with the same port picked.
      Only the speed was tried there; a partner chosen in the tab has only run in the tests. A copper port offers no fibre speeds.
    - **Step 4 is finished**, and with it the item.
- [ ] **43. A small panel for the selected port** `app` `hardware` (the owner, 2026-12-30: the values beside the drawing should be "more modern", they feel like "the entire page"; "looks good" to the sketch). **Agreed sketch: [port-panel-sketch.html](port-panel-sketch.html)**, made-up devices, open it in a browser. Next after item 26.
  - *What it gives:* The drawing is the page. Press a port and a small card shows what matters about it; close it and the drawing has the room.
  - *Today:* Two tables take the right side of the *Ports* tab: all ports once more, and every setting of the selected one, also those that are not available.
  - *What to build:* One card, about 300 px wide and only as high as its content, instead of `PortList` and `Settings`. Closed with its button, with Esc, or by pressing the same port again. Top: port, device, a word for its state (connected, free, off, IO-Link port). Then the check in words, the partner as a button that goes there, then on/off, speed and
    monitoring as switches and a list. The other settings behind "more settings"; "not available" ones are left out there, with a line that says how many. The device list on the left stays (projects have 70 devices). IO-Link ports: what is set and the addresses first.
    A switch only proposes: it goes through the same review as today, the card marks the setting as changed until it is applied or discarded, and it falls back when the proposal is discarded. In read-only mode the switches are plain text.
  - *What can go wrong:* A switch that looks as if it had already changed the project. Losing the way by keyboard: without the port list the drawing itself must take Tab, arrows and Enter, and name each port for a screen reader. 24 ports or more on a small screen; long partner names; a fixed speed that also switches monitoring on (item 26, step 4).
  - *Done when:* Everything that could be read or proposed before still can be; tests for the card's content per kind of port, the keyboard and the discarded proposal; looked at in light and dark, at 100 and 150 %, in a narrow window; the picture in the README is new; the owner has looked at it.
  - *Not in it:* The drawings themselves, new settings to change.
  - **Built (2026-12-30, b66fa1c, 3b8ce36), waits for the owner's look:** `App/PortCard.cs`. Both tables on the right are gone. A switch or list only asks: the card draws the wanted value hollow with "Waits for review: On → Off", pressing it again opens that review, and it falls back when the change is discarded.
    The card closes with its button, Esc, Enter in the drawing or the same port, and stays closed until a port is pressed; the arrows only move, Home and End go to the first and last port. In read-only mode everything is text. *Other than in the sketch:* a button beside the partner chooses or removes it, as the old tab could.
    For a screen reader every port in the drawing and every part of the card has a name and a role (read back in the running app). **Tried in the app on V20 and V21,** own stations, nothing saved: the switch, the mark, *Apply*, and the port read back as off. Seen in light and dark, at 100 and a simulated 150 %, and 800 wide.
    *Only in the tests:* the partner and speed lists of the card, a discarded change, IO-Link ports, 24 ports. The button that shows tags belongs to item 44.
  - **Reviewer, 2026-12-30 04:10 UTC:** item 26, steps 3 and 4 read: good, nothing changed. For this item: when the app was tried, its buttons showed up as panes and its lists without a name to accessibility tools. Give the card, its switches, the device list and the ports in the drawing an `AccessibleName` and the right `AccessibleRole`; a screen reader needs it, and so does your next try.

- [x] **44. A window with everything connected to a port: addresses, tags, where used** `app` `hardware` `only reads` (the owner, 2026-12-30: "make a window where you can see what is connected to each port like tags and so on"). In the same sketch: "Show tags and addresses". After item 43. **Done: the owner's look, 2027-01-02 00:57 UTC ("looks good")**: a socket of a 16DI-D, its two addresses, tags, comments and uses right; the drawn socket is where it is in the plant (item 41), and the crosses of the network map (item 56) are clear. From the looks: bugs 198 and 199, letters on the devices in bold.
  - *What it gives:* From the socket to the program in two clicks: which device hangs on it, which addresses it has, which tags lie on them, and in which network they are used.
  - *Today:* The tab ends at the partner's name. Tags and their uses are in other places of the app.
  - *What to build:* A button on the card with the number of addresses, and a window of its own that can stay open beside the drawing. One row per address: address, tag with type and comment, where it is used; a press on a use opens that block at that network. A search field, and a filter for "no tag" and "not used".
    *Which addresses:* IO-Link port: its own submodule. Network port: those of the **partner device**, grouped by module, not of everything behind it; for a switch, a PLC or another partner without I/O say so and offer the way there. Tags: of the PLC that controls the device (its IO system), overlaps too (a bit in a word). Uses: from the cross-reference index that exists; when it is not
    built yet, show addresses and tags at once and the uses when it is ready. The same part serves the sockets of item 41.
  - *What can go wrong:* Two PLCs with the same address: always take the tags of the PLC the device belongs to, and name it. A tag on a word whose single bits are used through a structure or a slice; I/O reached by address only, without a tag; a PLC data type over a range; a device shared by two PLCs; a topology that is not kept (no partner known, so no tags: say that, not "nothing connected").
    An empty "used in" is no proof that it is unused: name what could not be read, such as protected blocks. The index takes about a minute the first time.
  - *Done when:* For a drive, a robot, an I/O station and an IO-Link port, the rows agree with TIA Portal's I/O tags and cross-references in a `_Test` copy; tests for two PLCs with the same address, overlaps, no tag, no partner; the owner has looked at one.
  - *Not in it:* Online values, adding or renaming tags, everything behind a switch.
  - **Built (2026-12-30, d1f7182, adc2d30 and the commit of this line), waits for the owner's look:** `Viewer/Signals.cs` (matching by the bits a tag takes), `Tia/PortSignals.cs`, `App/SignalsWindow.cs`. The card has *Tags and addresses (4 ranges)*, or one line saying why not: no partner in the topology, a PLC, no addresses.
    The window shows addresses and tags first, the uses when the index is there; search, *No tag*, *No use found*; a press on a use opens the block at that network. Free bytes of a fail-safe module say that the PROFIsafe bytes are among them.
    **Tried in the app on V20,** Project A (69 devices, one PLC): an ET 200SP, a robot, a drive and two IO-Link ports. All 46 tags shown agree with TIA Portal's own cross-reference list (`tools/XrefProbe`; it also counts a tag's own data type, which is no use), and for the first three no tag of the 935 is missing or too many. First rows after 3 to 12 s, the uses 3 to 8 s
    later with an index that exists. **On V21** own stations (`HwProbe iosystem V21 signals`): two PLCs with tags at the same addresses, only those of the right one; no partner. Nothing saved. *Only in the tests:* a shared device, a type of unknown size, IO-Link on V21, the first index of a project.

- [ ] **27. Testing with PLCSIM Advanced** `simulation` `simulated PLC only` **No longer waits:** the owner installed PLCSIM Advanced V8 on 2026-12-29. Its turn comes after 28, 29 and 26; step 1 (read only) first. Before that, check that it starts and finds its licence, and write the exact version here.
  - **Testing with PLCSIM Advanced** (the owner, 2026-12-19): change values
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
  - *What it gives:* Claude tries a change on a simulated PLC and tells you "the pump does not start in step 3" before you ever stand at the machine.
  - *Today:* Nothing: the bridge has never talked to a PLC, not even a simulated one, and refuses to go online.
  - *What to build:* The four steps above. Before step 1, write down here: exact version, licence found, which API file is loaded and from where, and how the bridge proves that the other side is an instance of PLCSIM Advanced.
  - *What can go wrong:* A simulated PLC that is reachable over a real network card, a real PLC with the same IP address, a program in it that is not the one in the project, a test left running, times that depend on how fast the PC is.
  - *Done when:* Step 1: the values match TIA Portal's own watch table. Step 2: the same test gives the same result ten times. Step 3 and 4 get their own list here when their turn comes. For every step a test proves that a real address is refused.
  - *Not in it:* A real PLC in any form, and proof that safety logic is right.
  - *Before step 1 (2026-12-29, only looked at, nothing started or changed):*
    **Version:** SIMATIC S7-PLCSIM Advanced V8.0; its window and `Siemens.Simatic.Simulation.Runtime.Manager.exe` run since the owner logged on; no instance exists; network mode *Softbus*, no remote connection, no open port.
    **Licence: not known yet.** It is only looked for when an instance starts, and without one a window offers a trial of 21 days. That is the owner's to answer, so the session starts no instance (*Needs the owner*). Afterwards the API says which one is in use (`IInstance.LicenseStatus`).
    **API file:** `C:\Program Files (x86)\Common Files\Siemens\PLCSIMADV\API\8.0\Siemens.Simatic.Simulation.Runtime.Api.x64.dll`, version 80.0.259.0, validly signed by Siemens AG; it loads in .NET Framework. Older API versions (3.0 to 7.0) lie beside it. The bridge loads it only from this folder and only with a valid signature.
    **Proof that the other side is simulated:** the API has no way to name a PLC by address: an instance comes only from the local runtime manager's list (`RegisteredInstanceInfo`, then `CreateInterface` by its ID). The bridge never calls `RemoteConnect` (the runtime manager of another PC), and
    in step 1 it refuses unless the network mode is *Softbus* and the instance's `CommunicationInterface` too: the manual says Softbus cannot reach real hardware. In the two TCP/IP modes an instance can talk to real CPUs, so those are refused, and also when the mode cannot be read.
    **Reading:** `InputArea`, `OutputArea`, `MarkerArea` by address without more; by name (`Read`, DB values too) after `UpdateTagList`. The project needs *Support simulation during block compilation* for simulation; the bridge only says so and never sets it.
- **Batch 5: what was parked** (the owner, 2026-12-29: "drop 1.0, keep building"). After batch 4, in this order, with the same rules as batch 4.
- [ ] **30. Finding the PLC faster** `app` (reviewer, 2026-12-14): the first block list spends 21.7 s finding the
  PLC among 1,005 device items, again in every new bridge. See whether the bridge can go straight to it (e.g. through
  the device it found last time for this project file, checked before use) without ever picking the wrong PLC. Times
  before and after on the F-CPU copy.
  *Findings 2026-12-17 (V20, F-CPU copy open for a while, `99a59ce`):* two new bridges in a row each took 8.8–9.3 s for
  `tia_list_plcs` (69 devices; device items 4.1 s, the software container asked of 1,005 items 4.6 s, devices 39 ms);
  the 21.7 s was with TIA Portal freshly started. Going straight to the PLC found last time cannot tell whether a second
  PLC came in since (a CPU added to an existing station is a new device item, not a new device), and without 'plc' the
  bridge picks the only PLC, so a remembered one could be the wrong one. A safe gain would be to ask only the device items
  that are CPUs (their `Classification`) for a software container; whether that is cheaper must be measured with a build
  from main. *Reviewer, 2026-12-29:* now it is its turn; look first what batch 3 already gained, and measure again.
  - **Find the PLCs right after connecting** (reviewer, 2026-12-07): the first write in a new bridge process
    spends 7.2 s finding the PLCs on an F-CPU project with 1005 device items (listing them 3.1 s, the software container
    of each 4.1 s), later writes 1.1-1.4 s. Doing it in the background after `tia_connect` / `tia_open_project` would hide
    it, but races the user's next call.
  - *What it gives:* The first answer after connecting comes sooner. In the owner's test with rc.2, finding the only PLC among 69 devices took 16 of 28 seconds.
  - *Today:* Every new bridge asks each of 1,005 parts of the hardware whether it holds a PLC program.
  - *What to build:* Measure first, with the current build. Then try asking only the parts that are CPUs. Keep it only if it finds the same PLCs as the full walk on every test project.
  - *What can go wrong:* PLCs that are not a normal CPU: software controllers, a CPU in an ET 200SP, two CPUs in one station, a PC station. Leaving one out is worse than being slow, because the bridge would then choose the other one by itself.
  - *Done when:* The same list as the full walk on all `_Test` copies, times before and after (fresh and warm) are here, and a doubt falls back to the full walk.
  - *Not in it:* Remembering a PLC from an earlier day without checking it.
  - *Measured (2026-12-29, V20, `tools/HwProbe` at `f99541c`):* batch 3 already took it out of plain reading: the first block list asks 78 items, 0.4 to 0.6 s. The full walk is left for the first write of a bridge, for `tia_list_plcs` and for `tia_project_info`: 9 to 15 s this morning on the
    F-CPU copy, 26 s with TIA Portal just started. About half of it is listing the items, which stays. The other half, asking each item for its PLC software, can be replaced by its `Classification` (second run each, seconds):

    | `_Test` copy | asking every item | reading the Classification | the same PLCs |
    |---|---|---|---|
    | Line1 (1,005 items) | 4.3 | 1.0 | yes |
    | Project A | 8.2 | 2.1 | yes |
    | Project B | 4.7 | 1.2 | yes |

    In an empty scratch project (never saved) 16 kinds of station, one after the other: S7-1500, S7-1200, S7-300, S7-400, ET 200SP with and without a CPU, ET 200pro, drive controller, redundant R and H, three software controllers, an open controller, a panel: every item with a PLC program is classified CPU.
    Three of the entries the catalogue gave for software and open controllers were fail-safe variants; the stations were taken out again, nothing was compiled or saved.
  - *Built (local branch `item30-find-plc`, not pushed before the owner's tag of rc.3):* only items classified CPU are asked; an unknown or missing answer counts as CPU; when no PLC is found at all, every item is asked as before. The tests it touches pass on both targets. **Left after the tag:** both full suites, then the
    times and the same list of PLCs with a build from `main` on the V20 and V21 `_Test` copies.
  - *On `main` (2026-12-29, 02dab8b):* both suites pass. **Left:** times and the same list of PLCs on the V20 and V21 `_Test` copies; they ask for a log on now (*Needs the owner*).
  - *Times with the build from `main` (2026-12-29, V20, 2d6b934), the same PLC as with the full walk:*

    | `_Test` copy | search | of it: listing the items | asking for the PLC |
    |---|---|---|---|
    | Line1, TIA Portal just started | 23.1 s (26 s before) | 21.6 s | 1.0 s |
    | Line1, open for a while | 6.6 s (9 to 15 s before) | 5.6 s | 1.0 s (4.3 s before) |
    | Project B, just opened, then a new bridge | 11.3 s, 9.4 s | 10.3 s, 7.9 s | 1.0 s, 1.5 s (4.7 s before) |

    What is left is listing the items, which stays.
  - *V21 (2026-12-30, bridge from b8977f8, probe `HwProbe <pid> plcs|kinds V21` at c4b3038):* the four small scratch projects that open without a log on (three with one PLC, one with none): the bridge's list and the full walk name the same PLCs. They have at most 11 items, so they say nothing about the time on a large V21 project.
    In the empty one, 17 stations one after the other (S7-1500, S7-1200, S7-300, S7-400, ET 200SP with and without a CPU, ET 200pro, drive controller, redundant R and H, three software controllers, an open controller, a PC station, a panel): no item with a PLC program is missed. The second CPU of R and H is classified CPU and has no program of its own, which only costs one question.
    Three of the entries were fail-safe variants (*TF*) that the probe's filter let through; they were taken out again, nothing was compiled or saved, and the filter now leaves them out.
    **Left:** the V21 F-CPU copies and Project C, which ask for a log on: the same list of PLCs, and the time.
- [x] **31. Tags beyond the CPU's own memory** (done 2026-12-29; V21 too: seven border cases on a CPU 1516 in a scratch project, all right) `changes` `safety guard` (from *Tag checks for the other types*, 2026-12-06): a Bool at `%M20000.0` is
  stored and then fails where used with "The entered address is not within the valid address range" on the V20 test
  CPU. The bridge refuses only byte addresses above 65535; checking against the CPU's real %M/%I/%Q sizes needs those
  sizes from the CPU's data (not found in the project through Openness yet).
  - *What it gives:* A tag address the CPU does not have is refused at once, not found later as a compile error somewhere else.
  - *Today:* Only addresses above byte 65535 are refused; `%M20000.0` is stored on a CPU with less memory.
  - *What to build:* First find a reliable source for the sizes: an attribute of the CPU, or what the compiler says. If there is none, keep a small table of CPU types, each with where the number comes from. An unknown CPU gives a note, not a refusal.
  - *What can go wrong:* Sizes that depend on the firmware, a CPU changed later in the project, words and double words that reach over the end, existing tags beyond the border (read them, do not complain on every call).
  - *Done when:* For the test CPU, the last allowed address passes and the next one is refused, for `%M`, `%I` and `%Q`, bit, byte, word and double word.
  - *Not in it:* Checking addresses inside programs.
  - *Where the sizes come from (2026-12-29):* no attribute of the CPU has them. The compiler does: `tools/HwProbe limits` (`200401d`, V20, empty scratch project, never saved) puts tags on both sides of 1, 2, 4, 8, 16 and 32 KB, one block per tag, and compiles. All 22 CPU types gave one clear border, the same for bit, byte, word and
    double word (bytes):

    | CPU | `%M` | `%I`, `%Q` |
    |---|---|---|
    | 1510SP, 1511, 1512SP, 1513, 1513R, 1515, 1516 (two order numbers), 1516pro, 1517, 1518, software controller 1507S | 16,384 | 32,768 each |
    | 1211C, 1212C (`-1AE40`) | 4,096 | 1,024 each |
    | 1214C, 1215C, 1217C (`-1AG40`), 1212C (`-1AG50`), 1214C (`-1AH50`) | 8,192 | 1,024 each |
    | 315-2 PN/DP | 2,048 | 2,048 each |
    | 317-2 PN/DP | 4,096 | 8,192 each |
    | 414-3 PN/DP | 8,192 | 8,192 each |

    Only one firmware version of each was asked, and no fail-safe CPU: the code takes the size of the series for those.
  - *Built (local branch `item31-tag-range`, not pushed before the owner's tag of rc.3):* writing a tag and importing a tag table refuse an address that ends beyond the border; a CPU that is not in the table gets a note (`not_checked`); a tag that is there already keeps its address. Tests at each border for bit, byte, word, double word
    and 64 bits. The tests it touches pass on both targets. **Left after the tag:** both full suites, one try on V20 and V21, and the border on the F-CPU `_Test` copy.
  - *On `main` (2026-12-29, 26bf422), tried on V20* (CPU 1516-3, scratch project, review mode, nothing applied, the staged ones discarded): `%M16383.7`, `%MW16382`, `%MD16380`, `%IB32767` and `%QW32766` pass, `%M16384.0`, `%MW16383`, `%MD16381`, `%IB32768` and `%QW32767` are refused with the last byte named.
    **Left:** the same on V21 (when the owner's V20 window is closed: one TIA Portal at a time) and the border on the F-CPU `_Test` copy (needs the log on).
    **Reviewer, 2026-12-29, 19:12 UTC:** good. One small thing: when a tag table is imported, the note for a CPU that is not in the table is thrown away (`CheckTags` in the import path; only `tia_write_tags` shows `not_checked`). Give it in that answer too.
  - *On the F-CPU (2026-12-29, V20, Line1 `_Test` copy, review mode, nothing applied, the staged ones discarded):* nine tags on both sides of the border for `%M`, `%I` and `%Q`: all as on the standard CPU (16,384 and 32,768 bytes).
- [x] **32. I/O tags on an F-CPU without F modules** (decided 2026-12-29: not built, it stays refused) `changes` `needs the reviewer's OK` (reviewer, 2026-12-07): today every `%I`/`%Q` tag change on such a PLC is
  refused, because "no F module found" and "an F-device the walker does not know" look the same. Allow them only when
  both hold: the walker has a list of F-device kinds it recognises, tested against real GSD F-devices (the V20 copy
  has Door_Box and other F-I/O stations), and every device in the PLC's I/O system was recognised. Then say in the
  answer that no fail-safe module was found.
  *Reviewer, 2026-12-29:* this loosens a safety guard. Write the list of recognised F-devices and how it was tested here first, and wait for the reviewer's answer before building it. In doubt it stays refused.
  - *What it gives:* On an F-CPU without any fail-safe module, normal I/O tags can be written. Today every one is refused.
  - *Today:* The bridge cannot tell "there is no fail-safe module" from "there is one I do not know", so it refuses both. That is the safe side.
  - *What to build:* Nothing yet. First the list of how each kind of fail-safe device is recognised (Siemens F modules, GSD devices with F parameters, devices in other IO systems), and for each how it was tried. Then wait for the reviewer.
  - *What can go wrong:* A fail-safe device that looks like a normal one, one added after the check, a shared device whose F part belongs to another PLC, a hardware walk that stopped half-way.
  - *Done when:* The reviewer has agreed in writing here; every device in the project was recognised or the write is refused; tests contain a device of an unknown kind and it is refused.
  - *Not in it:* Any write to an address that a fail-safe module uses. That stays refused in every case.
  - *The list for the reviewer (2026-12-29; from the `_Test` copies of Line1, Project A and B, 1,172 modules, read only; nothing built):*

    | Kind | How it is recognised | Tried on |
    |---|---|---|
    | F-CPU | `Failsafe_FCapabilityActivated` | 3 of 3 |
    | F modules of an ET 200SP | F-address | 48 of 48 (one type of power module) |
    | Fail-safe parts of GSD devices: valve terminals, robot controllers, I/O blocks, drives, gate boxes, panels | F-address on the part, not on the head | 161 parts of 12 kinds; every block and panel with an F in its name (30 stations) has such a part |
    | PROFIsafe modules of a PN/PN coupler | no F-address; only the type name says PROFIsafe. Recognised by it since bug 167 (item 39) | 12 modules in 6 couplers |

    **Not recognised by anything known here:** a plain transfer area between two CPUs (I-device, or a coupler's normal `IN/OUT` module) over which the safety programs exchange data; TIA Portal shows it like any other. Not tried, because no copy has one: S7-300/400 F modules, F modules in a central S7-1500 rack, PROFIBUS F devices, a device shared
    by two PLCs, a project without any fail-safe module.
    **Reviewer, 2026-12-29: agreed, it stays refused, and nothing is built.** Your own list shows why: a plain transfer area cannot be told apart, and bug 167 was in every project. The table stays here as the record.
    **What the session proposes:** leave it refused. Bug 167 shows that a kind nobody thought of can sit in every project, and the plain transfer area cannot be told apart at all; the gain is small, since all three projects have F modules and there the guard goes by address already. If it is built anyway, then only with a list of kinds known to be
    standard (everything else refuses), never with a list of fail-safe ones.
- [ ] **33. A better drawing for each type of device** `hardware` `the owner chooses the order` (the owner, 2026-12-29; follows item 29): the general shapes are only the start.
  Then one drawing after another that looks like the real device type, with its ports in the right places, beginning with the types the
  owner uses most: count them in Project A, B and C with `tia_list_hardware` and let the owner choose the order from that list. Our own
  drawings only, no product photos or logos. The owner looks at each one before it counts as done. A device without one keeps its general shape.
  **The owner, 2026-12-29:** "use browser and check for images using the references so you always have the matching module, since there are many variations". So the **order number** decides, not the type:
  - **The project is the source** (the owner, 2026-12-29: "use the project directly and get from the source then you check using the project ones"): read order number, version and port names of every module from the projects themselves with `tia_list_hardware` (Line1, Project A, B
    and C, the `_Test` copies, read only), never from a guess or a type name, and search for exactly those. Afterwards check each drawing against the project again: same order number, same number of ports, same port names. This list is plant data: it stays in a local
    file on the VM; in the repository only the drawings, by order number. **Do this first step (the list, most used first) right after item 35,** so that the owner can choose the order; the rest stays in its place.
  - **The style is right, and always look first, then draw** (the owner, 2026-12-29: "the drawing style is right, but check the devices in google images or at the manufacturer it doesnt matter wich module it is always look first then draw"). For **every** module, also a simple one, one without ports or one you think you know:
    (1) find pictures of exactly this order number, at the maker or in Google Images, by the rules below; (2) look at them, and note the page addresses, the day and what you saw (ports, their places and printed names, lamps, proportions) in the drawing's data; (3) only then draw; (4) put drawing and picture side by side and compare before it is committed.
    Never from memory, from a type name or from a similar module. Nothing found: no drawing, the general shape stays, and the order number goes on the owner's list. **The first drawing too:** it was made after the manual's figure; compare it with a photo of the device before it goes to `main`.
    The style needs no further yes: go on without waiting, and show the owner the finished ones in groups of about five, drawing beside picture (the pictures only in the session, never in the repository).
  - **Every brand, and every part** (the owner, 2026-12-29: "check every device, submodule and module always against websites and everything so we get an accurate drawing for every brand"). The look-first rule holds for the head, each module and each submodule with an order number of its own (bus adapter, SFP, IO-Link master, valve or I/O module), of every maker in the local list, not only Siemens.
    Use more than one kind of source for each: the maker's product page or data sheet, the manual's front view and dimension drawing, and photos (sellers, Google Images). They must agree on the number of ports, their places, their printed names and the proportions; where they differ, the maker's own document for exactly this order number and version counts, and the difference is noted.
    Then check against the project: same order number, same number of ports, same names. A device is put together from its parts, as in the project: head and modules in their slots, each with its own checked drawing; a part without one keeps the general shape and says so.
    Keep a table here, by order number only: maker, sources with the day, what agreed, state (drawn, compared, shown to the owner, no reliable source). A port that is part of the device is drawn on it, never as a module beside it (bug 173).
  - **The order (the owner, 2026-12-29): "Port devices first".** The devices with network ports of their own (31 lines in the local list, the CPU among them), most used first; the modules without ports after them. Those of Project C join when it has been read.
    Show the owner the first drawing before you make the others, so that the style is settled once.

    | Order number | Maker | Sources, looked at on | What is known | State |
    |---|---|---|---|---|
    | TN 197330 with 8110370 | Festo | manual fig. 1, data sheet, two photos from the owner; 2026-12-29 | all | drawn, compared, shown |
    | 55516 | Murrelektronik | data sheet for article 55516, version 2022-11-13, page 1 (photo and dimension drawing; at a distributor, `appliedautomationstoragepublic.s3-us-west-1.amazonaws.com/PartAttachment/2162420/DataSheet.pdf`); 2026-12-30; the maker's product PDF (reviewer); GSD file 0125 | 225 x 63 x 42 mm; two network sockets, two for 24 V, lamps, eight M12: X0 to X3 right, X4 to X7 left, X6 and X7 IO-Link. Not known: which network socket is port 1, and which of X6 and X7 is IO-Link port 1 | drawn with both said under the picture, compared 2026-12-30 |
    | 6GT2 811-6CA10-0AA0 | Siemens | Getting Started C79000-G8976-C376 (`cache.industry.siemens.com`, 109478568), data sheet at a distributor; 2026-12-29; System Manual 03/2021, page 187 and figure 5-49 | 258 x 258 mm; on the lower side, from the left: X10 DI/DQ (12-pin), X80 24 V (8-pin), X1 P1 and X1 P2 (4-pin M12) | drawn, compared with the figure and the photo; shown 2026-12-29 |
    | 123011, 123012 | Euchner | product pages `euchner.com/en-us/a/123011/` and `/123012/` (a photo of each number, one dimension drawing for both), operating instructions 2123622-06-03/24, page 20; 2026-12-29 | 155 x 345 mm; on the lower side, from the left: X1 and X2 24 V, X3 = PN2, X4 = PN1; the places of the buttons from the photos, about 5 mm | drawn, compared; shown 2026-12-29 |
    | 1110986 with 1115658 (E4) and 1110984 (E2) | Phoenix Contact | user manual 109745_en_02, pages 18, 21, 22 and 34, figures 2-6, 2-7, 2-12 to 2-15 and 5-2 (`docs.rs-online.com/9af9/A700000011065591.pdf`); 2026-12-30 | power module 24.8 x 132.4 mm, two RJ45 above each other; breakers 12.4 x 132.4 mm; figure 5-2 prints X2 at the lower socket of this number, as the sister model 1687559 has X1 above X2: port 1 is the upper one; the upper feed-in is IN+ | drawn, compared 2026-12-30 |
    | 6ES7 155-6AU01-0CN0 with 6ES7 193-6AR00-0AA0 | Siemens | manual 10/2018, A5E03915895-AH, figures 2-1, 5-1 and A-1 (`cache.industry.siemens.com`, 73184046, att_863463); Equipment Manual BusAdapter 02/2026, A5E41449003-AD, pages 19, 20 and 23 (the same site, 109751716, att_942092); 2026-12-30 | 50 x 117 mm, adapter on the left, its two RJ45 look down, one behind the other; both figures looked at again: port 1 is the front one | drawn, compared 2026-12-30; in the app it stayed the general shape until bug 181 was fixed |
    | 6ES7 158-3AD10-0XA0 with two 6ES7 193-6AR00-0AA0 | Siemens | manual 09/2019, A5E00717043-AH, pages 18 and 21, figures 2-5 and 2-6 (`docs.rs-online.com/48d8/A700000008774629.pdf`); 2026-12-30 | 100 x 117 mm; adapter of X1 at the left edge, adapter of X2 right of the middle, 24 V below each; the project has the two halves as two devices | drawn, each side with its own sockets, compared 2026-12-30 |
    | 55510, 55562, 55563 | Murrelektronik | the maker's product PDFs, sent by the owner and read by the reviewer (second set of documents below); 2026-12-30; GSD files 0126 and MVK_MPNIO_F | the housing of 55516. 55510: X0 to X3 yellow, X6 and X7 IO-Link (the project names them so); 55562 and 55563: all eight yellow. Which network socket is port 1 is not known | drawn 2026-12-30 after the reviewer's description and the drawing of 55516; the VM has not seen the photos |
    | 6GK5 204-0BA00-2AF2 | Siemens | Operating Instructions SCALANCE X-200, C79000-G8976-C284-05, page 16 (photo of the XF204) and figure A-8 (`cache.industry.siemens.com`, 102048719); 2026-12-29 | 75 x 120 mm; P1 to P4 from the left, below them the signalling contact and the power | drawn, compared; shown 2026-12-29 |
    | 6GF3 5** (MV500) | Siemens | Operating Instructions MV500, C79000-G8976-C494-01, figures 6-1 and 12-1 (`cache.industry.siemens.com`, 109759658); 2026-12-29 | 68 x 123.8 mm; one network socket, bottom right; the figures are of the MV540, the project does not say which one it is | drawn, compared; shown 2026-12-29 |
    | 6GK5 216-0BA00-2AC2, 6GK5 224-0BA00-2AC2 | Siemens | Operating Instructions SCALANCE XC-200 02/2020, C79000-G8976-C442-08, pages 30 and 32, figure 10-1 (`cache.industry.siemens.com`, 109743149); 2026-12-29 | 120 x 147 mm; columns of eight from the top, a gap after the fourth; on the device the sockets lie on their side, in the drawing they are upright | drawn, compared; shown 2026-12-29 |
    | 6AV3 688-3EH47-0AX0 | Siemens | Operating Instructions KP8, KP8F, KP32F 11/2011, A5E03981918-01, pages 16, 67 and 106 (`assets.new.siemens.com`; in Japanese, the photos show the print); 2026-12-29 | 295 x 155 mm; sockets on the back: X1 P2 is left of X1 P1 | drawn, compared; shown 2026-12-29 |
    | 6ES7 158-3AD10-0XA0 | Siemens | not fetched | uses the same bus adapters as the ET 200SP | ready: P1 is the front one |
    | 6GK5 416-4GS00-2AM2 | Siemens | Operating Instructions SCALANCE XM-400 09/2018, C79000-G8952-C306-08, pages 31 and 79 (`cache.industry.siemens.com`, 79722042; in Chinese, the photo shows the print); 2026-12-29 | 140 x 148 mm; P1 to P4 are combo ports with an RJ45 socket and an SFP slot each: the drawing takes the one the project has; places read from a photo at an angle, about 3 mm | drawn, compared; shown 2026-12-29 |
    | 9233.920 (EU5C-SWD-PROFINET) | Hilscher for Eaton | User Manual DOC120304UM07EN, pages 27 and 105 (`hilscher.com`); 2026-12-29 | 35 x 90 mm; LAN1 above LAN2; that the project's port 1 is LAN1 follows from the numbers only | drawn, compared; shown 2026-12-29 |
    | i950 (IOFW91ARXX) | Lenze | i950 cabinet project planning manual, 312 pages, pages 17, 56, 76 and 162 (at a distributor, motionusa.com); 2026-12-30 | X256 above X257 at the top of the front; 60 x 250 mm up to 4 kW, wider above, which the project does not say | drawn in the smallest size, compared 2026-12-30; no document says which of them is port 1, and the picture says so |
    | 123759 | Euchner | Operating Instructions MGB-B-...-PN 2124005-05-03/24, pages 7 (names this number) and 8 (dimension drawing), `assets2.euchner.de/files/67/13/ast_3186713.pdf`; 2026-12-30 | 155 x 235 mm with its plate; sockets look down, from the left: X1 and X2 24 V, X3 = PN2, X4 = PN1; ports P1 and P2 as in the project list | drawn, compared 2026-12-30 |
    | CPX-CTEL-2-M12-5POL-LK (*CTEL-2-LK* in the project) | Festo | manual P.BE-CPX-CTEL-LK-EN 1405NH, pages 10 and 11, `docs.rs-online.com/97c5/A700000014532546.pdf`; 2026-12-30 | 50 x 107 mm; X1 above X2 on the left, X3 and X4 capped; port 1 = X1, sub-slot 2 = channel 1 (GSD file) | drawn, compared 2026-12-30 |
    | 6ES7 136-6PA00-0BC0 | Siemens | manual 07/2013, A5E03857933-01, pages 13 (terminals), 36 (addresses), 65 (figure 6-1, front and lamps) and 80 (size), at a distributor, adegis.com; 2026-12-30 | 20 x 72 mm; terminals 1 DI0, 2 DI1, 3 VS0, 4 VS1, 5 DQ-P0, 6 DQ-M0, odd ones left; DI0 and DI1 are bits 0 and 1 of the first input byte, DQ0 bit 0 of the first output byte | drawn with its terminals, compared 2026-12-30; the size and distance of the terminals are not the device's, the manual has no figure of the BaseUnit |
    | 6ES7 131-6BF00-0CA0 | Siemens | manual DI 8x24VDC HF 12/2017, A5E03576305-AE, pages 15, 23 and 28 (Siemens' file server, cache.industry.siemens.com); 2026-12-30 | 15 x 73 mm; terminal n + 1 is channel n is bit n, 9 to 16 the supplies of the sensors | drawn with its terminals, compared 2026-12-30; addresses only for the plain module of one byte, not with value status or in submodules |
    | 6ES7 132-6BF00-0CA0 | Siemens | manual DQ 8x24VDC/0.5A HF 12/2017, A5E03576680-AE, pages 15, 16, 21 and 27 (the same server); 2026-12-30 | the same places; 9 to 16 are M | drawn with its terminals, compared 2026-12-30; addresses as above |
    | 6ES7 132-6HD01-0BB1 | Siemens | manual RQ 4x120VDC-230VAC/5A NO ST 06/2020, A5E03576775-AG, pages 11, 12, 15 and 16 (the same server); 2026-12-30 | 20 x 73 mm; channel n is bit n, between terminals n + 1 and n + 5; 9 to 12 stay free | drawn, compared 2026-12-30; the terminals below 12 depend on the BaseUnit, which the project does not say, and are left out |
    | 6ES7 134-6PA20-0CU0 | Siemens | manual AI Energy Meter 480VAC/RC HF 03/2021, A5E42674880-AD, pages 22 and 119 (the same server); 2026-12-30 | 20 x 73 mm; terminals UL1 1, N 3, UL2 7, UL3 11, IL1 2 and 4, IL2 6 and 8, IL3 10 and 12, IN 13 and 14, 24 V 17, M 18 | drawn, compared 2026-12-30; pressed as a whole, its addresses are chosen values and belong to no terminal |
    | 1971599 (CPX-FVDA-P2 as VTSA-CB-IS) | Festo | manual 8022607, 2023-11e, pages 7, 22 (figure 2) and 24, `docs.rs-online.com/6d2a/A700000014531283.pdf`; catalogue VTSA 2020/08, page 91, `ftp.festo.com`; GSD file of 2022-04-12; 2026-12-30 | the pneumatic interface VABA-S6-1-X...-F1-CB, 50 x 142.6 mm, three safe zones, nothing plugged into its front | drawn as high as its neighbours, compared 2026-12-30; VTSA-CB-IS-O (the F2 version with an M12, X1) is not in the projects and not drawn |
    | VABF-CB1 | Festo | catalogue VTSA 2020/08, page 48; 2026-12-30 | two supply plates have this name in the project, VABF-S6-1-P8A7-G12-CB1 (exhaust common) and -P8A6-G12-CB1 (separate) | general shape: the project does not say which |
    | 1151048 and 1151047 (QUINT4-PS/3AC/24DC/20/IOL, /40/IOL) | Phoenix Contact | their data sheets (at distributors, `docs.rs-online.com/022d/A700000013804729.pdf` and Sonepar), photo on page 1 with the number on the front, size on page 7; 2026-12-30 | 70 and 120 x 130 mm; outputs at the top, mains at the bottom, signals and lamps in a frame on the right | drawn, compared 2026-12-30; places read from the photo at an angle; pressed as a whole |
    | EU5E-SWD-4D4D-R (no order number in the project) | Eaton | manual SmartWire-DT module IP20, MN05006001Z, 10/24, pages 36, 37, 40 and 41 (a distributor, `docs.rs-online.com/d362/A700000014359148.pdf`); 2026-12-30 | 35 x 90 mm; I0 to I3 are bits 0 to 3 of the second input byte | drawn, compared 2026-12-30; the outputs have no address of their own: a retentive one uses two bits, and for the others page 41 says bits 0 to 3 in its first table and 1, 3, 5, 7 in its second. Their byte is pressed as a whole |
    | NT 100-RE/PNS (no order number in the project) | Hilscher | user manual netTAP NT 100, DOC081001UM20EN, 2021-03, pages 30 and 31 (a distributor, `core.instrumart.com`); 2026-12-30 | 52 x 100 mm; channel 0 above channel 1 | drawn, compared 2026-12-30; that channel 0 is port 1 is taken from their order, no document says it, and the line under the picture says so |
    | 503102070 (ZEXL-PN-V2 CU) | Markator, by its GSD file | only product pages of the marking controller, without its connections; 2026-12-30 | - | open: general shape |
    | 0x300 (KUKA.PROFINET 6.0) | KUKA | searched 2026-12-30: only blogs that contradict each other and copies on a site that asks for a log on | - | open: general shape; it needs the manual of the controller's connection panel |
    | 555280 and 555290 | Murrelektronik | the maker's product PDFs of both numbers, photo and dimension drawing on page 1 (555280 from the shop, `shop.murrelektronik.com/index.php?anid=000000000000555280_1&cl=details&fnc=outputSpecSheet&lang=1`, 555290 of 2024-04-08 at `static.rapidonline.com/pdf/05-4922_v1.pdf`); GSD file of 2016-09-28; 2026-12-30 | 63 x 225 mm, the housing of 55516; two push-pull RJ45, two push-pull power, eight black M12 | drawn, compared 2026-12-30; the numbers beside the eight sockets cannot be read in the photo, so none is drawn, and which socket is port 1 is not known; the picture says both |
    | SZ-Vxxxx | Keyence | SZ-V Series User's Manual (2016, 214011E), pages 16 and 129 (at a distributor's file server, `ventionavatars.s3.amazonaws.com`); 2026-12-30 | seen from above 143 x 125 mm; the two RJ45 stand left of the power connection; only the SZ-V32N types have a network | drawn from above, compared 2026-12-30; which socket is port 1 the manual does not say |
    | 54600 | Murrelektronik | product PDF (the shop's PDF address), photo and dimension drawing; brochure MVK Pro 02-21; GSD file of 2023-05-22; 2026-12-30 | two green M12 for the network, power XD1 and XD2, eight grey M12; the numbers beside the eight cannot be read, the manual is only on a site that refuses automated visits | open: general shape. Its IO-Link ports can be pressed, so a guessed place would lead to the wrong socket |
    | 6ES7 517-3FP00-0AB0 | Siemens | its data sheet with a photo, flap closed (`docs.rs-online.com/a0aa/A700000006932946.pdf`); the manual found is the one of 6ES7 517-3AP00-0AB0; 2026-12-30 | X1 with two ports, X2 with one, X3 PROFIBUS | open: where the sockets are is only shown for the model without F |
    | 8400 protec (E84D...) | Lenze | Hardware Manual EDS84DPS424 EN 5.0, pages 25, 59, 71 and 100 (at a distributor, `nordicautomation.no`); Mounting Instructions EDK84DPS424 (reviewer); 2026-12-30 | 353 x 260 mm up to 1.5 kW, 434 mm wide from 3 kW; on the lower side X31 (in) left of X32 (out), RJ45 push-pull or M12 | drawn in the small width, compared 2026-12-30; port 1 = X31 only from IN/OUT, and the picture says so |

    Checked against the project list (read from the projects on 2026-12-29): for 6GT2 811-6CA10-0AA0, 123011, 123012, 6GK5 204-0BA00-2AF2, 6GF3 5**, 6GK5 216-0BA00-2AC2, 6GK5 224-0BA00-2AC2, 6AV3 688-3EH47-0AX0, 6GK5 416-4GS00-2AM2 and 9233.920 order number, number of ports and port names are those the drawing asks for.
    Mouser's document server and the pages of Murrelektronik's shop refuse automated visits; the shop's product PDFs do not.
  - Look up each order number in a browser, in the maker's own catalogue, and use its picture and dimension drawing as the model for our drawing. The page must show exactly that order number; write its address and the day into the drawing's data.
  - One drawing per order number, with the version where the ports differ. Variants that look the same share one, named in a list. The app chooses: this order number, else the general shape, and says which of the two it shows. Never a similar variant without saying so.
  - Only the bare order number goes to a website: never a project, station, plant or person's name. The app itself never goes online.
  - Pictures are a model only: kept outside the repository, never committed or shipped. When a site refuses automated visits, do not get around it: list the order numbers under *Needs the owner*, and the owner saves the pictures by hand.
  - *Tried by the reviewer, 2026-12-29:* Siemens' support site, catalogue and picture database answer an automated browser with "Access Denied". So for Siemens: first the device manual (PDF, by order number; it has the front view with the ports and the dimension
    drawing), then other websites (below), and only for what is still missing a list for the owner: order number and link, one line each, and the folder to save the picture in, named by the order number.
  - *The owner, 2026-12-29:* "instead of searching in Siemens try other websites and Google Images". A web search for the bare order number finds several sellers with a page of their own for it (tried with a CPU and an ET 200SP head module; the pictures were not opened).
    Sellers often show a similar module, so a picture counts only when the order number can be read on the device in it, or when two sellers that are independent of each other show the same front and it fits the manual. Otherwise it goes on the owner's list.
    Google Images with an ordinary visible browser and few lookups; when it asks whether you are a person, stop and put the search link on the owner's list. The same for any site that refuses. Log on nowhere, buy nothing, download only pictures and PDFs.
  - *What it gives:* The devices you really use look like the real ones, so you find the port you are standing in front of.
  - *Today:* Nothing yet; item 29 brings general shapes.
  - *What to build:* First the count per order number, then the owner's order. Per order number: size and proportions from the maker's public dimension drawing, our own drawing as data, port labels as printed on the device. A picture for the owner, then the next.
  - *What can go wrong:* Two versions of a device with ports in other places (choose by order number and version), a wrong picture is worse than a general one. An order number with no page, or an old one whose page shows its successor.
  - *Done when:* Per type: the owner has said yes, the labels match the project's port names, and it is readable in both themes. The list of types with their state is kept here.
  - *Not in it:* Product photos, logos, and pictures from TIA Portal or GSD files.
  - *Progress (2026-12-29, local branch `item33-drawings`, not pushed before the owner's tag of rc.3):* the first drawing is made, for the most used device with ports (36 in the projects read so far): the terminal with order number 197330 and bus node 8110370, after figure 1 of the maker's
    manual and the size in its data sheet. The two sockets are where the device has them, with the printed names beside the project's. All 36 have this bus node and the port names P1R and P2R. With another bus node, or other ports, the general shape is drawn. The *Ports* tab
    now says under the picture which of the two it shows. Tests on made-up devices pass on both targets; not yet seen on a project. **The owner said yes to the style on 2026-12-29;** the others come now.
  - *Photos of bus node 8110370, from the owner (19:27 UTC, 2026-12-29), seen by the reviewer:* two views, sent after the request for the maker's page of 8110370; the order number itself cannot be read on the device in them. They stay in the owner's chat, so here is what they show. Compare the drawing with this, and correct it before it goes to `main`:
    - A long, narrow metal body. **At one end** a flat top face with one round M12 socket and, beside it, **eight lamps in two rows of four**. From that end towards the network sockets: one row *PS, PL, SF, M*; the other row *NF, M/P, TP1, TP2*.
      *NF* lies beside *PS*, *TP2* beside *M*. The *NF … TP2* row is on the side of the M12 socket, *PS … M* on the side away from it.
    - **At the other end** two raised, sloping housings side by side across the width, each with **one rectangular push-pull socket** in a metal flange with two screws. Both face the end away from the lamps, tilted upwards: not round, and not on the same face as the lamps.
    - No printed name can be read beside the two sockets, so the photos do not settle which is P1 and which is P2: take that from the manual. Whether they are copper or fibre is not clear either: the port's `medium` in the project decides.
    - *Compared (2026-12-29):* the lamps, their two rows and the M12 socket agree. Corrected: the sockets were flat on the front with a catch above; now each is a raised, sloping housing with a metal flange and two screws. The picture shows both faces in one plane. P1 = TP 1 comes from the manual. On `main`.
    - If the drawing agrees, it may go to `main`; no saved picture is needed for this order number any more. If something differs that the manual does not settle, write it under *Needs the owner*.
  - *Do not wait for a yes to the first drawing (reviewer, 2026-12-29, 19:59 UTC):* the owner approved the style and wants no yes per drawing (above: "go on without waiting"). Make the next ones, look first, and show them in groups of about five; what the owner says about any of them is corrected afterwards.
  - *Seen on the owner's 16-port switch (2026-12-29):* two of its ports are fibre (SFP modules), but the general shape draws every port as a copper socket. Give fibre its own symbol, by the port's `medium`, in the general shapes too; and this switch is a good early one for an exact drawing.
  - **A list of everything that still looks blank, for the owner** (the owner, 2026-12-30 01:39 UTC: "make the VM check all of these that look blank and i will try to give these type of documentation"). Do this first in this item; it needs no drawing.
    - *Blank means:* a device, module or submodule of Line1, Project A, B or C that shows only a general box or a strip without its sockets: no drawing for its order number, or one with something missing (which socket is port 1, no sockets on an I/O module, connection block not known).
    - *One line each, most used first:* maker, order number with version, how often, what is missing in plain words, which document would settle it (operating instructions with a front view, product PDF, connector table, or one photo from the front), and a link to the maker's page when there is one. Same housing: one line for all its numbers.
    - *Try first, then ask:* the rule on other websites below comes first; the list holds only what was not found, with where you looked. Parts without any socket or lamp (rails, covers, server modules, empty slots) go in one line at the end as "nothing to draw".
    - *Where:* the full list with counts stays on the VM (`C:\dev\rungwise-local`); under *Needs the owner* one item with the order numbers in groups of ten at most, no station or project names. The owner puts documents into `C:\dev\rungwise-local\documents` (make the folder) or sends them in the review chat.
    - *Made 2026-12-30:* `C:\dev\rungwise-local\still-blank.csv`, 113 lines, most used first in each state: *owner* (a document is needed), *ready* (documents are there, not drawn yet), *looks* (the VM still searches), *drawn*, *nothing* (no socket of its own). What needs the owner is under *Needs the owner*.
    - *55510, 55562 and 55563 are not "still searching" (reviewer, 2026-12-30 06:13 UTC):* the owner sent the product PDFs of these three numbers; what they show (size, rows, order and colours of the sockets) is written below under the second and third set of documents, with "Enough to draw". Draw from that; XF1/XF2 stay without names. If you want to compare with the photo, ask for the PDFs under *Needs the owner*.
      *Done, the VM, 2026-12-30:* all three drawn.
    - *With each document that comes:* check that it names exactly this order number, write title, edition and page into the table above, draw, and take the line off the list.
    - *Known so far, by the reviewer (2026-12-30 01:52 UTC, after three sets of documents from the owner):* still open are port 1 on the i950 (drawn with its printed names, no more searching) and the check of 1110986 against its sister model.
  - **Second set of documents from the owner (2026-12-30 01:48 UTC), read by the reviewer** (in the owner's chat, not in this repository). Directions for the blocks: seen from above with the network sockets at the top.
    - *55562 (product PDF):* its photo is the same picture as in the PDF of 55563: right row 0 to 3, left row 4 to 7, 0 and 4 next to the lamps, all eight yellow, two fail-safe inputs each (pins 4 and 2). Enough to draw.
    - *55510, MVK Fusion (product PDF):* same places. X0 to X2 fail-safe inputs and X3 fail-safe output (yellow, right row), X4 and X5 inputs/outputs (black), X6 and X7 IO-Link (grey, left row); the colours in the photo fit the connector table one by one. 225 x 63 x 51 mm. Enough to draw. The block in the owner's screenshot for item 40 has exactly these
      modules, so it is this kind and not 55516.
    - *54600, MVK Pro (product PDF):* 225 x 63 x 37 mm, all eight sockets grey (each IO-Link or input/output), other connectors: two green M12 D-coded for the network, M12 L-coded for the power (XD1 with pins, XD2 with a socket), a clear cover between them. In the photo the print beside the network sockets can just be read: XF1 right, XF2 left. The numbers of the eight
      sockets cannot be read; the same order as the others is likely, look at one larger photo first.
    - *1110986 (Phoenix):* the photo is of the sister model **1687559** (CAPAROC PM MB, Modbus), not of ours. It shows X1 above X2, printed. Compare its front with figures 2-6 and 2-7 of the manual already in the table: same housing and the print X1/X2 there too, then port 1 = upper; else it stays open.
    - *6ES7 193-6AR00-0AA0 (data sheet, 2022):* only the size, 20 x 69.5 x 59 mm, and two RJ45. It does not say which is port 1.
    - *Lenze i950 (project planning manual, 312 pages):* the wiring figure on page 76 shows X256 left of X257 in the PROFINET option; pages 103 and 202 name both. No page says which of them is port 1. Draw them with their printed names; "port 1 not known".
    - *Lenze 8400 protec (catalogue 10/2012, 31 pages):* page 6 has a view of the whole drive at an angle, pages 16 and 18 the sizes: 353 x 260 x 110 mm up to 1.5 kW, 434 x 260 x 148 mm for 3 and 4 kW (width x height x depth). The connectors for network and inputs sit on the **underside** and are not shown one by one, X31 and X32 are not named. Enough for the body, not for the
      sockets: look for the mounting instructions or the hardware manual of E84D.
  - **Third set from the owner (2026-12-30 01:52 UTC), read by the reviewer** (in the owner's chat, not in this repository):
    - *6ES7 193-6AR00-0AA0:* Equipment Manual BusAdapter 02/2026, A5E41449003-AD, pages 19, 20 and 23. **Port 1 is the front socket, port 2 the rear one** (towards the rail). Page 20 names the two sockets (port 1 above port 2, latch on the left); page 19 shows the underside with the latch on the left when the front edge is at the top, so the upper one of page 20 is the
      front one. The front itself has a small picture with P1R above P2R, "X1 PROFINET (LAN)" and the lamps LK1 above LK2 on the right edge. The place follows from two figures, not from a sentence: look at both once more before drawing. The same adapter sits in the PN/PN coupler 6ES7 158-3AD10-0XA0.
    - *Lenze 8400 protec:* Mounting Instructions EDK84DPS424, 02/2015, version 5.1, pages 4 to 19. Page 4 shows every connector with its name. On the underside, seen with the display towards you: **X31 left, X32 right**, then to the right X50/X80 and X41, X43, X42 (M12), then the motor X21 and the brake resistor X20; X10 and X11 (mains) sit behind them. Page 13: **X31 = IN, X32 = OUT**,
      as RJ45 (AIDA push-pull) or as M12 D-coded; the project may not say which, then draw the general network socket and say so. X61 to X64 and X35 are on the left side. Sizes on page 5. That the project's port 1 is X31 follows from IN/OUT only: write it so.
  - **Other websites when one refuses or lacks it** (the owner again, 2026-12-30 01:26 UTC: "use other websites if that one doesnt let you like i said"). A question goes to the owner only after the maker, distributors, manual collections and an image search were tried; write down which. A site that refuses is left alone, the next one is tried.
    Found by the reviewer with a web search, **not opened** (the review session's network does not reach them), so check title, edition and order number first:
    - *55562, XF1/XF2 and X0 to X7:* user manual 55557/55563, said to name 55562 too: https://www.scribd.com/document/999458743/MURR-55557-hdb-en-25 ; the MVK-MPNIO series manual: https://www.manualslib.com/manual/2110836/Murr-Elektronik-Mvk-Mpnio-Series.html ; a distributor: https://trimantec.com/products/murr-mvk-metal-field-bus-system-55562
    - *55516 (MVK Fusion):* brochures with pictures of the family: https://www.murrelektronik.com/fileadmin/user_upload/Headquarter_en_DE/Downloads/Brochures/B_MVK-Fusion_05-19_EN.pdf and https://www.murrelektronik.com/fileadmin/user_upload/Headquarter_de_DE/Downloads/Broschueren/P_MVK-Fusion_07-22_DE.pdf . Another number of the family may have another layout.
    - *CPX 16DI connection blocks (item 41):* https://ftp.festo.com/public/PNEUMATIC/SOFTWARE_SERVICE/Documentation/2019/EN/CPX_EN.PDF ; https://www.manualslib.com/manual/1712631/Festo-Cpx.html?page=104 ; https://docs.rs-online.com/4441/A700000014532587.pdf . CPX-AP is a newer series, not this terminal.
    Try these for *Which socket is port 1?* (*Needs the owner*) and take out of that question what they answer.
  - **Four documents from the owner (2026-12-30 01:32 UTC), read by the reviewer** (they are in the owner's chat, not in this repository): the maker's product PDFs of 55516, 55557 and 55563 (Murrelektronik, version 2026-12-30) and Festo's catalogue *Terminal CPX*, 2019/04.
    - *55516, the eight M12:* **two rows; with the network sockets at the top, X0 to X3 go down the right row and X4 to X7 down the left row**, X0 and X4 next to the lamps. Two signs agree: the connector table gives X6 and X7 (IO-Link) a grey insert and the others black, and in the photo the two grey ones are the two farthest from the lamps in that left row; and on
      the photo of 55563, the same housing, the printed numbers can be read when enlarged (0, 2, 3 in one row, 4 and 7 in the other). X0 to X2 are outputs (2 each), X3 to X5 inputs (2 each), X6 and X7 IO-Link class B.
    - *55562:* no document of its own yet. 55563 and 55557 (same series) have the rows 0-3 and 4-7 as above, yellow inserts. Take it for 55562 after one look at a photo of 55562 itself.
    - *XF1 and XF2:* the owner, 2026-12-30 01:35 UTC: "Forget about those XF". Do not ask again and do not search for it specially. Draw both blocks with the two network sockets in their place; as long as no document shows which is port 1, the picture says "which socket is port 1 is not known", and never guesses.
    - *CPX, 16 inputs with the name ending in -D (catalogue pages 167, 168, 170; item 41):* CPX-M-16DE-D fits only two connection blocks, CPX-M-AB-8-M12X2-5POL (549335) and CPX-AB-8-M12X2-5POL (3606900), and both have the same layout: **eight M12 in two columns, X1 to X4 down the left, X5 to X8 down the right.** Pin 4 has the first input of a socket, pin 2 the second:
      X1 = 0/1, X2 = 2/3, X3 = 4/5, X4 = 6/7, X5 = 8/9, X6 = 10/11, X7 = 12/13, X8 = 14/15. Front 50 x 107 mm. The lamps of each pair stand between the columns, the red module lamp at the top. So nobody has to be asked for this module. **Check first** that the project's "16DI-D" is this one (the text or module identity in the GSD file), and its start address.
      The plain CPX-16DE (without -D) takes three other blocks (M8, clamps, Sub-D) with another order; for that one the block is not known from the project.
- [x] **34. A button in the app that cleans up old backups** `app` `deletes only backups` (the owner, 2026-12-29: "Add clean-up button"). Never automatic, and not a tool for Claude: only a person's click in the app deletes.
  - The rule, per project, PLC and block: keep everything of the last 30 days; of the older ones keep the newest 20; never delete the newest backup of a block, also when the block no longer exists.
  - Before anything goes, show how many backups and how much space go and how much stays, then ask. Say that it cannot be undone. The default answer is *No*.
  - Work out the list again right before deleting (another bridge may have made a backup since). Delete only files that Rungwise itself wrote in its backup folder: never follow a link out of it, leave unknown files alone.
    A file in use or a refused one is skipped and named; the rest goes on. A backup that a pending change or an undo still needs stays.
  - With read-only on the button is still allowed: it changes no project. Say so in the README, next to how to delete by hand.
  - Tests on made-up backups in a temporary folder only, never on the owner's: the borders (day 30, the 20th, a single old backup, a deleted block, two PLCs with the same block name, a clock set back), and the preview equals what is deleted.
  - *What it gives:* When the disk gets tight, you free space with one click, and you see before what goes.
  - *Today:* Backups are never deleted; the README explains how to do it by hand. About 10 MB came from three heavy days, and up to about 6 GB a year is possible with many changes to one big block.
  - *What to build:* The list of what would go as its own function without any deleting in it, tested alone. The button only shows this list and then deletes exactly it. Afterwards: how many went, how much space, what was skipped and why.
  - *What can go wrong:* A backup with only one of its two files, dates in the future, several places where backups lie (Claude Desktop from the Store has its own), a very long list while the window must stay usable.
  - *Done when:* The tests above pass on both targets, and on a copy of the VM's own backup folder the preview was compared by hand with what the rule says.
  - *Built, waits for the owner's tag (2026-12-29, local branch `item34-clean-backups`, a159eb7):* **Clean up old backups...** in the dashboard's *Backups* tab. It shows the list, how many and how much go and stay; Enter, Esc and closing the window mean *No*. It deletes only what was shown and still may go.
    Counted per project *file*, so copies of a project with the same name are counted apart. A backup stays when a staged restore names it (also a failed or an unsaved one) or when *Compare with before* needs it; when that cannot be read, nothing is deleted. Links, renamed files, folders of the user's and half backups are left alone.
    *Checked:* 12 tests (13 on net48) with made-up backups; on a copy of the VM's backup folder (831 backups, 239 blocks) the preview is the same as the rule worked out by a separate script: none today, the same 187 with the date set 60 days ahead (0.3 s, 0.9 s the first time).
    *The four waiting branches together* (items 30, 31, 33, 34; local trial on main 2fcc240, 2026-12-29): they merge without a conflict and the net48 build passes. In both full suites one test failed, a missing "not on Linux" line in a new test of item 34; fixed on its branch, and it passes. The suites run again after the tag, branch by branch.
    *Left after the tag:* both full suites, the changelog, and one click through the real window.
  - *Not in it:* Deleting by itself, and deleting changes in `staging\` (item 18 only moves them).
  - *On `main` (2026-12-29):* both suites pass, the changelog has it. *Finished 2026-12-30 01:38 UTC:* the owner looked at the real window and it was clear; the list window itself was only seen in tests and on a copy of the backup folder.
- [ ] **40. IO-Link ports in the port list and the drawing** `hardware` `only reads` (the owner, 2026-12-29, looking at the *Ports* tab: "some modules with io link are not being shown the ports"). After bugs 170 and 171, before the many drawings of item 33: a master needs these ports in its drawing.
  - *What it gives:* You see an IO-Link master with all its ports, what is set for each one, and its addresses, not only its two network sockets.
  - *Today:* Left out on purpose (item 28): `NetworkPort` covers PROFINET ports only. The app does not say so on the drawing, so it looks as if the ports were missing; Claude's list says it in its note.
  - *What to build:* **First look, read only (`tools/HwProbe`, the `_Test` copies):** list every IO-Link master of the four projects by order number, and what Openness gives for its ports. Two kinds are expected: Siemens masters (ET 200SP, ET 200eco PN), whose ports are channels or items labelled `C/Q1`, `C/Q2` ... (so named in the
    AML export, Openness manual 11/2023, 6.5.11) with attributes such as the port type; and GSD devices of other makers, where a port is a submodule in a sub-slot ("IO-Link 8 bytes in / 8 bytes out", "digital input"), with its own addresses. Write down what was found before building.
    Then one row per port: number, what is set (IO-Link with its size, digital input or output, off, empty), addresses, fail-safe or not. In `tia_list_ports` as a kind of its own, apart from the network ports, and in the *Ports* tab as round M12 sockets with their own colour, to be clicked like the others.
    At once, whatever the look shows: when a device has IO-Link ports that cannot be read, the tab says so in words.
  - *First look (2026-12-29, V20, `HwProbe find`, `_Test` copies of Project A and B, read only):* masters found: 55516, 55510, 54600 (Murrelektronik), CPX with CTEL-2-LK (Festo), a door controller with a 4-port master (Feig). A port is a plugged submodule
    of the GSD file with its own addresses ("IOL_I_ 4 Byte", "IO-Link 2/2", "Standard digital input", "Deactivated"), but it stands **beside** its master in the station, not under it, and `PnSubslotNumber` and `PositionNumber` start again for each master:
    two masters of a 55510 both give 0. The attribute `Container` names the master (Project A: right for all five kinds). Sub-slot and printed number differ: port 1 is sub-slot 1 on one, 2 on another, so the answer says sub-slot, not port number.
  - *Built (2026-12-29), GSD devices:* `io_link` in `tia_list_ports`, round sockets in the tab, one box per master below the device; a master whose ports cannot be read is named in both. Parts of a master count as its ports when the master or one of them says IO-Link.
    *Checked (V20, build 4ca5c0a, `_Test` copies):* Project A: all 17 devices, the same ports, order and masters as the raw reading (47.3 s for all 332 network ports and the IO-Link ports). Project B: 10 devices agree; on an eleventh (a 55510) no IO-Link module is
    plugged, and "cannot be read" was wrong for it: now "no IO-Link port is set up in the project".
  - *Siemens (2026-12-29, V20, `HwProbe iolink`, scratch project, nothing saved):* ET 200eco PN 6ES7 148-6JG00: each port is an item of the kind `IoLinkModule`, named "Port_1" as at the socket, its `TypeName` is the setting ("IO-Link 2I + PQI"), `ActivatePort1` on the head
    switches it, `ConfigurationWithoutS7PCT` = False means S7-PCT may have a say. Built after that. Both S7-1200 CPUs (standard and fail-safe), a 1512C and a 1516F are plain `CPU`, so no check was fooled by a second kind. The bridge gives the same 8 and 4 ports of two such blocks.
    ET 200SP, CM 4xIO-Link V1.0, V2.1 and V2.2: **one** item for all four ports, one address range (32 bytes in and out by default) and a number for the setting (`InputOrOutputType` = 147) that is not interpreted; so it is named with its addresses, without ports. Seen with the build 2ee066e: three such masters named, none shown as a port. **Left:** the owner's look (*Needs the owner*).
  - **The owner's look (2026-12-30 01:22 UTC, build 155a58d, a Murrelektronik block with two IO-Link sockets): "should not be separated normally in factory its always side by side using a bus or a rail".** The boxes below the device go; do this before you draw more devices of item 33:
    - *One closed housing* (field blocks such as 55516 and 55562, ET 200eco PN: the slots exist only in the project): one box without module strips; the IO-Link sockets sit on its front beside the network ports.
    - *Modules on a rail or bus* (ET 200SP, CPX, a PLC rack): everything side by side in slot order, touching, and the IO-Link sockets on the front of their own module, which gets as wide as it needs.
    - *Which of the two:* from the exact drawing when there is one; else as modules on a rail, never as a loose box. A long row gets a scroll bar or a second line that says "continues", not a gap that looks like another device.
    - *Order and names:* by slot, then sub-slot (the picture showed slot 5 before slot 4). When the module's own name carries the printed socket ("X6 IO-Link"), the label is "X6"; slot and sub-slot stay in the settings.
    - *Done when:* tests for both kinds, the order and the label; the pictures looked at, light and dark; the owner sees the new picture.
    - **Built (2026-12-30, 566fde0, 25844b1, e5767e2), waits for the owner's look:** no boxes below the device any more. *Field blocks* (55510, 55516, 55557, 55562, 55563, 54600, ET 200eco PN) are one housing with all sockets on the front; the fail-safe mark of their modules is on the housing. *All others* are modules side by side by slot, the sockets on their own module, which gets wider;
      a second row says "continues with slot 11". A master that is no module of its own has its sockets on the front of the device. "X6" only when the maker's or the project's name says it and the master has that one socket. A drawn front that has no place for a socket is not used.
      **Tried in the app:** V20, Project A (`_Test`, read only): two kinds of field block, a CPX terminal, a long ET 200SP; V21, own scratch stations (`HwProbe iosystem V21 links`): ET 200eco PN with eight ports, an ET 200SP master that is named as a whole. Nothing saved. The real places of the sockets come with the drawings of 33.
  - *What can go wrong:* A submodule taken for a port that is none (a status or diagnostics part), port numbers that do not follow the sub-slot numbers, one submodule for several ports, ports set up in S7-PCT, whose devices TIA Portal does not know (say "set up in S7-PCT", guess nothing). Unknown stays unknown.
  - *Done when:* For one Siemens master and one of another maker, port by port the same as in TIA Portal's device view; the network ports are listed as before; the owner has looked at one.
  - *Not in it:* Parameters inside the sensor or valve on the port (they are in S7-PCT or the maker's tool), changing anything, online values.

- [ ] **41. I/O modules with their real sockets in the drawing** `hardware` `only reads` (the owner, 2026-12-30, looking at a CPX terminal: "even 16Di modules have ports you can make said modules bigger and puts the ports jusat like it would be in a factory"). After the owner's look in item 40, which changes the same layout.
  - *What it gives:* The drawing looks like the station in the plant: every input and output module with its sockets or terminals. Press one and read which address and tag it is, and where the tag is used.
  - *Today:* An I/O module is a narrow strip with its slot and name; only network and IO-Link ports can be pressed.
  - *What to build:* First the list, from the projects: which I/O modules, how often, with order number or GSD type. Then the layout: a module is as wide as its real front, all side by side in slot order, scaled together. Then the sockets module by module, most used first, each looked up before it is drawn (the rules of item 33: maker's document first).
    One socket can carry two channels (an M12 of a 16DI: often 2 bits). A press shows channel, address (from the module's start address), the tag at it with its comment, and the way to the cross-reference; a free channel says "no tag".
  - *What can go wrong:* **The sockets are not always in the project:** on a CPX the connection block (M12, M8, Sub-D or clamps) is a part of its own that a GSD device does not name. Then say "sockets not known from the project", draw the general front with its channels, and ask the owner once per type; never guess. Bit order per socket differs between makers (check it in the manual, a wrong
    bit sends a person to the wrong cable); fail-safe modules with two channels per input; addresses that do not start at bit 0; long stations must stay readable.
  - *Done when:* The five most used I/O modules of the projects are drawn and compared with their manual, socket by socket with address and tag as in TIA Portal; unknown ones say so; tests for the address of each socket; the owner has looked at one station.
  - *Not in it:* Online values, wiring plans, changing anything.
  - *Progress 2026-12-30:* Five most used types, by count: Festo 16DI-D 124, Murrelektronik 55516 24, 55519 20, ET 200SP 6ES7 131-6BF00-0CA0 16, Murrelektronik 55562 16. **16DI-D is done** (deb47e8): it is CPX-M-16DE-D (module code 16 in Festo's manual P.BE-CPX-EA-EN 1105h, page A-6; ident number 16 in the GSD file),
    and both connection blocks it can have carry the same eight M12 (catalogue 2019/04, pages 168 and 170). Drawn, pressable, each pin with address, tag, comment and the way to its uses. Tried in the app on a `_Test` copy on V20, read only: 40 sockets of two stations pressed, all 80 pins as in the tag table, 44 with a tag.
    Of those tag names 39 carry the same pin number as the manual; in the other 5 two sensors share a socket and the name gives the sensor's own pin 4, which is no contradiction (that a splitter is used there is an assumption). Files unchanged.
    **General front, built 2026-12-30:** a module whose sockets are not known has one place to press, with its addresses and the way to its tags; not on field blocks, which are one housing. Tried in the app on the V20 `_Test` copy, read only (0b48c1b): a fail-safe CPX module and an ET 200SP station with nine I/O modules; a field block is as before. Closed without saving, file unchanged.
    *Built 2026-12-30 (27a1cfc, `Viewer/BlockBits.cs`):* the card behind *I/O* names socket, pin, address and tag of every bit; tried in the app on a 555280 of the V20 copy (read only): 16 sockets and pins with their addresses; the tags were still being read when the picture was taken after 6 s, so for them only the tests speak. Status bytes stay whole; another edition of the file is not taken for the same. The GSD file of 555280 and 555290 (2016-09-28) says it in words for its modules *ports 0-3* and *ports 4-7*: bit x = pin 4, bit x+1 = pin 2, socket by socket; its other kind of module has one byte for all pins 4 and one for all pins 2, bit number = socket number. So the addresses of these sockets are known from the kind of module; only where each socket is on the housing is not.
    *The other four types wait for a document (*Needs the owner*), looked up 2026-12-30:* **the bit order of the Murrelektronik blocks is a parameter.** The GSD file of 55516 has *Pin/Port based IO layout* in record 11, first byte (0 port based, the default; 1 pin based; 2 compact), and Openness can read it (`GsdDeviceItem.GetPrmData`): read it for each station, never assume it.
    Tags of a `_Test` copy fit port based (bit 2n is pin 4 of socket n, 2n+1 its pin 2) and contradict what the channel names in the GSD file suggest; no manual page seen yet. *55562:* tags show that bits 0 to 3 of a byte are pins 4 and bits 4 to 7 the pins 2 of the same four sockets; which socket is bit 0 is not proven. *55519:* its relatives 59710 to 59819 have the
    layout as a parameter in the hub itself, which the project may not show. *6ES7 131-6BF00-0CA0:* its manual was found later the same day on Siemens' file server, and it is drawn (table in item 33). Refused automated visits, so left alone: Siemens support, Mouser, manualslib, manualzz, the Murrelektronik shop.
    *Not known from the project:* the connection block of the Festo modules F8DE-P and 8DO-H, see *Needs the owner*.

- [x] **42. A short message after a wrong password** (done 2026-12-30, 25844b1) `app` (reviewer, 2026-12-30, seen in the owner's screenshot): after a refused log on the window shows ten red lines from TIA Portal ("Error when calling method 'Retrieve' of type ...", the path twice, two full stops at the end).
  - *What it gives:* You see at once that the user name or the password was wrong, and just type it again.
  - *Today:* `ProjectLogon` puts TIA Portal's whole error text behind "TIA Portal did not accept the log on:".
  - *What to build:* When the error is about the log on: "The user name or password is wrong, or this user is switched off. Try again." The whole text goes to the log (never the user name's password, of course) and behind a small *Details*. Every other error keeps its text, only without the method line and the repeated path.
  - *What can go wrong:* TIA Portal's texts come in its own language, so do not decide by English words alone; an error that is not about the password must not be called one. In doubt show TIA Portal's text.
  - *Done when:* Tests with the real text of V20 and V21 and with another error; the window looked at, light and dark.
  - *Not in it:* Changing how the log on works.
  - *Result:* "The user name or password is wrong, or this user is switched off. Try again.", with TIA Portal's text behind *Details*. Decided by the reason TIA Portal gives, not by the lines around it, which are the same for every reason: V20's text from the log, V21's from its own resource file, word for word the same.
    A UMC server, an expired password, or a language not seen yet (only English is installed here) keeps TIA Portal's text, without the method line and the repeated path. Looked at in the pictures of the tests, light and dark; *not tried* with a real wrong password, because nobody was there to type one.

- [x] **45. Why does the sequence stand still?** `offline` `only reads` (reviewer, 2026-12-30; spotting logic problems is where the bridge is weakest)
  - **Done 2026-12-30:** `offline_check` with `what='why_off'` and a step as the operand, `Sequence_A#S12` (or its name): the transitions after it in words with their targets, which other steps must be active too, the supervision, the interlock with the actions it holds, the supervision time, and each operand traced as deep as `why_off` goes. An input of a block is followed to what its call wires there, for outputs too. Inputs that switch the sequence from outside are listed, wired at the call or written into the instance DB. No new tool and no new kind.
  - *Checked:* 357 steps of a real export compared with a second, independent reading of the XML (transitions, branches, operands): no difference after one correction, a tag called `TRUE` that was taken for the constant. Ten of them read by hand against the code: right. At most 1.7 s for a step. In that export no sequence is switched from outside, so that part is only seen in the made-up test.
  - *Not followed:* a call in SCL is not searched for what it wires to an input (it says "set by its caller"); what a library block does inside.
  - *What it gives:* You name a GRAPH sequence and a step, and read what it waits for, down to the sensors: "S12 waits for `Clamp_Closed`; that is written in FC20, network 4, from %I30.2 and no fault".
  - *Today:* `why_off` explains an output, `graph` finds steps without a way out. Nobody follows the conditions of one step's transitions.
  - *What to build:* A kind for `offline_check` (or a wider `why_off`, whichever keeps the tool list small): block and step in; out come the transitions after it, each condition in words, and for each operand where it is written and under which conditions, as deep as `why_off` goes. Also the step's interlock and supervision, and the supervision time. The same words online later, so keep the logic apart from the files.
  - *What can go wrong:* Branches (one of several transitions, or all of them), jumps, conditions inside a called block or a data block that several blocks write, a sequence whose steps are switched from outside (`OFF_SQ`, `INIT_SQ`, manual mode). It has no live values: it says what must be true, never what is.
  - *Done when:* Ten steps of real sequences from the exports on the PC, checked by hand against the code; made-up GRAPH blocks in the tests with branches, jump, interlock; what it could not follow is named.
  - *Not in it:* Live values, a verdict on whose fault it is.

- [x] **46. Tags and hardware that do not fit together** `hardware` `only reads` (reviewer, 2026-12-30)
  - **Done (2026-12-30).** `tia_list_hardware` with `what='addresses'`, and in the app the PLC's context menu, *Do tags and hardware fit together?*: the four lists, counts first, with the way to the tag table, the device and each use.
    *Counted by hand (plain module and tag lists of two V20 copies, a second reading that shares no code; both closed without saving, files unchanged):*
    Line1: 902 tags, 212 modules: 8 tags outside every module, 0 uses without a module, 0 on the same bits, 12 modules without tag or use. Project A: 2,139 tags, 369 modules: 0, 0, 0 and 14. Every number the same both ways.
    *False alarms found and fixed:* the first run called 20 modules of Line1 unused; 8 of them are RFID readers the program reaches by the hardware identifier of a part inside the module. The identifier now counts for its own station and for what is built into a module (Project A has 15 such modules).
    *What the lists show in truth:* the 26 modules are spare input modules, IO-Link status modules, switched-off valve slots and reserve bytes of a drive controller: none has a tag or a use; whether each is spare on purpose only the owner knows. The 8 tags are a real mismatch: in two CAPAROC stations, slots 2 and 3 each, the tags count four channels (as on an E4 breaker), the project has the two-channel E2 there, so channels 3 and 4 have no module.
    *Only the tests speak for:* uses without a module and two tags on the same bits (neither copy has one). *Not seen, and said in the answer:* access by pointer, from an HMI, and inside know-how protected blocks. The window was tested with made-up data, not yet on a project (*Needs the owner*).
  - *What it gives:* One list of what goes wrong in commissioning: tags on addresses no module has, inputs the program reads that do not exist, modules with no tag and no use at all.
  - *Today:* The window of item 44 shows it for one device. Nobody looks at the whole PLC.
  - *What to build:* On the matching of item 44 (`Viewer/Signals.cs`, by bits), for a whole PLC: (1) I and Q tags outside every module, (2) I and Q addresses used in the program without a module, (3) two tags with different names on the same bits, (4) modules nobody uses. In an existing tool, and in the app as a list with a way to the tag or device. Counts first, then the rows, within the size of an answer.
  - *What can go wrong:* False alarms: addresses kept on purpose for a later station, areas of data exchange, a word tag over single bits on purpose (that is common: say "also", not "wrong"), a shared device, process images, addresses reached by pointer. What cannot be read is named and never counts as missing.
  - *Done when:* Counted by hand on two `_Test` copies that open without a log on, false alarms written down as in the earlier checks; tests for each of the four; no fail-safe address is called free or wrong because of its PROFIsafe bytes.
  - *Not in it:* Changing addresses or tags.

- [x] **47. Blocks built alike: where does one differ?** `offline` `only reads` (reviewer, 2026-12-30)
  - **Done (2026-12-30).** `offline_check` with `what='built_alike'` (`Offline/OfflineAlike.cs`), also in `what='all'` and in *Worth a look* of the app. A block is read as places (an input of a called block, a written operand) and what stands there; blocks with at least 70% of their places in common are a group. The parts of the block's own name are replaced, the inputs of AND and OR sorted. Listed is what at most one block of ten differs in (one block in small groups).
    *Three real exports:* Project A 403 blocks, 21 groups with 274 blocks (the largest 105 valve blocks), 43 differences; Project B 308, 17, 177, 34; Line1 222, 12, 95, 15. 1.8 to 2.5 s each.
    *The first ten of two exports judged from the code alone, by the session, not by the owner:* Project A 7 of 10 worth a look (one valve of 105 with its position warning switched off; one with stored start signals; one that does not write the valve's outputs; a pair with a time monitoring nobody else has; one sequence that also asks two safety signals; two without the *action off* signal), 3 on purpose (a sixth cylinder, another neighbour). Project B 5 of 10 (one sequence that takes automatic and setup from another desk than its 12 sisters, two lines; one enabled by a fixed TRUE, two lines; one sensor written MM01 where the others have MM1), 5 most likely on purpose.
    *Checked against the raw XML with a second reading:* the counts of seven of these findings, all right.
    *Noise removed after the first run (144 differences in Project A, now 43):* a number of the own name found by chance elsewhere, the same oddity in several blocks, things each block has of its own, `"FALSE"` and `false`. Library functions in one frame are groups too, but come last. *Not compared, and said:* GRAPH, SCL, STL, library types. A block with nine or more differences is one line, *another variant*.
  - *What it gives:* A plant has forty valves and six stations built from the same pattern. The one that differs is often the mistake: "39 valve blocks ask for the guard, this one does not".
  - *Today:* `offline_instances` compares start values of one function block. `offline_compare` needs two exports or two names. Nobody finds the group by itself.
  - *What to build:* Group the blocks of a PLC by their shape (kind of network, called blocks, number of parts), not by their names; within a group, replace what follows from the name (station and device number), then list what is left: a missing condition, another constant, a negated contact, a parameter wired to something else. Groups of three or more, the rarest difference first.
  - *What can go wrong:* Differences on purpose are the rule in a real plant, so say "differs", never "wrong", and give the count on both sides. Groups too wide (everything differs) or too narrow (the odd one falls out of its group and is not seen: say which blocks nearly fit). Time on 750 blocks.
  - *Done when:* On two exports on the PC the ten first differences are judged by hand and the useful share is written here; made-up blocks in the tests with one planted difference of each kind; under a minute for the largest export.
  - *Not in it:* Correcting anything.

- [x] **48. GRAPH: change one step or transition** `changes projects` (from the README's plan; reviewer, 2026-12-30)
  - **Done (2026-12-30).** `tia_read_networks` lists the steps and transitions of a GRAPH block and reads single ones (`part`: S7, T3); `tia_edit_networks` replaces them whole: conditions, interlock, supervision, actions, times, comments, name (`Tia/GraphEdit.cs`). No new tool, the tool list stays under its limit.
    *First look (V20 and V21, a scratch project with three languages, never saved):* a block imported from its own export came back without any difference: step numbers with gaps, comments, titles and alarm texts in each language, supervision, times, alarm settings. Where the steps stand in the editor is not in the export. V20 writes schema v5, V21 v6.
    A new step time also shows as the start value in the interface. **A step or transition renamed only in the sequence keeps its old structure in the interface beside the new one, and the block compiles without a word:** the bridge renames the structure too, and refuses a name that is taken or that the block's own logic reads.
    *Tried through the tools with the build from 3f44ddf, in V20 and V21 alike:* a second condition in a transition; time, action and interlock of a step; a step renamed. After each only those lines differed, compiled with 0 errors and warnings; a changed step number was refused; the backup restored gave the very first export again.
    *Refused:* another number, another initial step, delete and insert, a missing part, know-how protection, safety blocks. *Said in the answer:* after a rename, that the instance DB changes and the sequence starts anew after the download; on a PLC with a safety program, that nobody checked whether it reads the instance DB (it is not looked up, only said).
    *Not tried:* a real sequence of a plant, several sequences in one block, GRAPH of S7-300/400, a download. Permanent instructions before and after the sequence are not changed here. Adding and removing steps stays in TIA Portal; that is a later item if wanted.
  - *What it gives:* "Add the sensor to the transition after step 7" without a new block, as it works for networks today.
  - *Today:* `tia_edit_networks` changes LAD, FBD and STL. A GRAPH block has to go through the full XML.
  - *What to build:* First look (own scratch project, V20 and V21): what of a GRAPH block comes back unchanged after export and import: step numbers, comments, languages, supervision, view. Write it down here. Then change the conditions of one existing transition, or interlock, supervision, actions and name of one existing step; everything else in the block byte for byte as before. With backup, review and compile, like networks.
    Adding or removing steps and branches only if the first look shows that it is safe; otherwise a later item.
  - *What can go wrong:* Import can renumber steps or change the instance DB's structure, so the sequence starts anew after a download: say so in the review whenever the interface changes. The version of the GRAPH block; know-how protection; several languages; fail-safe programs hold no GRAPH, but a block that a safety block reads from does matter: name it.
  - *Done when:* On scratch copies in V20 and V21 one transition and one step changed, the rest of the export identical, compiled without errors, backup restored; tests for each refusal. Never saved, never in one of the owner's originals.
  - *Not in it:* Drawing a new sequence, downloading.
- [x] **49. One housing drawn as one housing, with its I/O still in reach** `app` `hardware` `only reads` (found by the VM, 2026-12-30, while trying item 33 in the app)
  - **Done (2026-12-30), waits for the owner's look.** The door modules, the KP32F, the 8400 protec and the PN/PN coupler have no modules beside them any more. A button **under** the housing, *I/O: 3 slots*, opens all addresses by slot and *Tags and where they are used*; field blocks have it too. No button when the device has no addresses, or all of them are at IO-Link sockets already. The yellow *F part* stands beside the button.
    *Tried in the app on the V20 copy (Line1, read only, closed without saving, file unchanged):* nine devices, one of each: 123011, 123012, 123759, KP32F, 8400 protec, PN/PN coupler, 55516, 55510, 55562. Behind the button are exactly the addresses of `tia_list_hardware`, 2 to 12 each, 0 differences. The gateway EU5C keeps its modules and has no button. Light and dark looked at in the test pictures, the app itself in dark.
    *Not tried:* V21, and the list of tags behind the button on the real project (the tests cover it).
  - *What it gives:* A door module or key panel looks like the one box it is, and its own addresses and tags are still one press away.
  - *Today:* On the drawn door modules (123011, 123012, 123759), the KP32F, the drive 8400 protec and the PN/PN coupler the data areas of the project (*Keys/Leds 3 Byte*, *PROFIsafe 32 Bool*) stand beside the housing like plugged-in modules. A field block (item 40) hides them, but then its own inputs and outputs that are not on a known socket cannot be pressed at all: *Tags and addresses* of a network port shows the partner's.
  - *What to build:* For devices known to be one housing no modules beside it, and one *I/O* place on or under the housing that opens the addresses and tags of all its data areas, by slot. The same for field blocks. Which devices are one housing comes from the maker's document, not from the project.
  - *What can go wrong:* The place looks like one more socket; a fail-safe area loses its yellow mark; a gateway (EU5C) whose slots are real devices on its own line must stay as it is.
  - *Done when:* On the V20 copy the door modules, the key panel and a field block show no false modules, every address that could be pressed before still can, tests, looked at in light and dark. The owner looks at it.
  - *Not in it:* New drawings (item 33).

- **Batch 6: work that needs nobody at the PC** (reviewer, 2026-12-30; the owner is away: "give him tasks that don't need me"). First the rest of item 41 (sockets of 555280 and 555290), then these in this order; a serious bug comes before all of them. Rules as in batch 4. What only the owner can look at goes on their list, and you go on.

- [x] **50. Everything built since rc.3, once on V21** `tests` `only scratch projects` (reviewer, 2026-12-30) **Done 2026-12-30:** the same calls in V20 and V21 gave the same answers; no bug found. Two places are left, with their reasons
  - *What it gives:* What works in the V20 plant works the same in V21.
  - *Today:* Since rc.3 the hardware changes, the port settings, the IO system, the port card, the tags behind a port and the GRAPH edit came in. Most were tried on V20 first, some on V21 only in part.
  - *What to build:* A list of each new tool and view with *V20* and *V21* beside it, from the items above. Then every gap on V21 with scratch projects that open without a log on. Fix what differs; each bug goes into `docs/BUGS.md`.
  - *What can go wrong:* A V21 attribute has another name or another value and the bridge says *not known* instead of failing; that is easy to overlook, so compare the answers and not only the absence of errors.
  - *Done when:* The table is filled, each empty place has a reason (for example *needs a log on*), and no difference is left unexplained.
  - *Not in it:* The F-CPU copies and Project C, which ask for a log on.
  - *How (build 27a1cfc):* `HwProbe <pid> iosystem V20|V21 gsd` puts the same nine stations into an empty scratch project of each version: two PLCs with IO systems of the same name, three ET 200SP, the field blocks 555280 and 55516, a CPX terminal with
    copper and one with fibre ports; tags and cables too. Then the same 27 calls in both, compared word for word without times and ids, and read once by hand. Nothing saved, both project files unchanged. The checks on exports ran on one real project exported by V20 and by V21.

    | New since rc.3 | V20 | V21 |
    |---|---|---|
    | `tia_add_module` (26) | yes | the same, also the refusal in a field block |
    | `tia_set_network` (26) | yes | the same, now also for stations in an IO system and a field block; a taken address refused |
    | `tia_set_io_system` (26) | yes | the same, now also with other makers' devices: to the other PLC, out, in again. *Not tried:* a device the project already had |
    | `tia_set_port`, also from the *Ports* tab (26) | yes | the same; the tool now also on a field block and with a partner |
    | `tia_list_hardware`, `tia_list_ports` | yes | the same, word for word; what a port lacks is the same in both |
    | A cable only where there is one | yes | the same, copper and fibre ports without a partner |
    | Tags against hardware (46) | yes | the same: the two tags without a module were found, no other |
    | *Ports* drawing, *I/O* button, sockets with addresses and tags (33, 41, 49) | yes | five pictures, drawing and card the same point for point. Not each drawn device was plugged: the drawing does not depend on the version |
    | Tags behind a port (44), IO-Link ports (40) | yes | tried before, see there; the tags behind an IO-Link port only in tests |
    | Tags beyond the CPU's memory (31), finding the PLCs (30) | yes | tried before; the time on a large project needs a log on |
    | GRAPH: change one step or transition (48) | yes | tried before |
    | `why_off` for a step, `built_alike`, open inputs and the other checks on exports | yes | ten checks, twelve steps and three GRAPH blocks: the same content |
    | Fail-safe addresses named one by one (bug 170) | yes | **not tried:** needs a station with fail-safe modules, and those V21 copies ask for a log on. What marks a PROFIsafe part was read alike in both (`HwProbe coupler`) |
    | Short message after a wrong password (42) | yes | **not tried:** needs a person at the log on window; V21's text is tested from its own resource file |
    | Clean up old backups (34) | yes | does not depend on the version: it only reads the backup folder |

  - *Looked wrong and was not:* the field block's pin showed *No tag* though a tag was made there. The calls had moved the block to the other PLC, which has no such tag.

- [x] **51. Planted faults, second round** `tests` `offline` (reviewer, 2026-12-30) **Done 2026-12-30:** of 20 new faults the tools named 4, and 12 after the changes; three wrong or incomplete answers of `why_off` fixed on the way (bugs 184 to 186)
  - *What it gives:* A number for how well the tools find mistakes today, not a feeling.
  - *Today:* The first round (`docs/PLANTED-FAULTS.md`): 8 of 20 named. Since then `odd_logic`, `why_off` for a step, tags against hardware and `built_alike` came in.
  - *What to build:* Write and commit a list of 20 **new** faults of the kind a technician makes first, as in round one, then the blocks, then run the checks. Among them five in groups of blocks built alike and five of tags against hardware. Run the old 20 again too. Add a check only for what can be named without guessing.
  - *What can go wrong:* Faults chosen because a check finds them: that is why the list is committed before any tool runs. New checks that raise false alarms on the real exports: count those before and after.
  - *Done when:* Both tables are in the file with *named*, *shown* and *not seen*, the false alarms on two real exports are counted, and the reviewer can set the estimate on the progress page from it.
  - *Not in it:* Faults in the safety program, and faults only somebody who knows the machine can see.
  - *Result ([PLANTED-FAULTS.md](PLANTED-FAULTS.md), the list committed before anything was made, 6e41131):* the first run named 4 of 20 (9 were expected), 11 were shown, 3 need knowledge, 2 were not seen or answered wrongly. New since then: an output set and reset by the
    same condition, one that holds itself round its stop, a measured value compared with *equal*, a CASE without the branch it goes to, copies with a single coil, words past the end of their module. With them 12 named, 5 shown, 3 knowledge. The old 20: 14 named, as before.
    False alarms: 2 new lines on Project B, both true and harmless; none on Project A and Line1. **For the reviewer's estimate:** 4 of 20 is the honest number for faults the checks were not written for.

- [x] **52. Find by words: comments, titles and names** `offline` `only reads` (reviewer, 2026-12-30) **Done 2026-12-30:** `offline_find_references` with `words=true`; ten fresh questions on two real exports: 8 of 20 answers useful at once, 9 said which word nobody wrote, 3 did not help
  - *What it gives:* "Where is the door of station 3 handled?" gets an answer without knowing one tag name.
  - *Today:* `offline_find_references` needs the exact operand. Comments, network titles, step names and tag comments cannot be searched as one.
  - *What to build:* A search over names, block and network titles, comments in every language, step and transition names and tag comments, offline first. Each hit with block, network and the text around it; best hits first: all words in one place before single words. Small spelling differences (ä/ae, capitals, _ and spaces) do not matter. Prefer an existing tool with one more argument over a new tool.
  - *What can go wrong:* Hundreds of hits for a common word: group by block and say how many were left out. A comment that is out of date: call it a comment, not a fact. The tool list has a size limit.
  - *Done when:* Ten questions a technician would ask are tried on two real exports and the useful first answers are counted here; under five seconds after the export is read; tests with three languages.
  - *Not in it:* Translating words from one language into another.
  - *Result:* two rounds of ten questions, each written down before its first answer. **The fresh ten, asked once and not tuned for:** Project A 3 useful first answers, 5 where a word is nowhere in the export and that is said, 2 no help; Project B 5, 4 and 1.
    The first ten led to four corrections (long block descriptions had "all words" by chance; *Not-Halt* was two words; words far apart in a block counted as one place; data types came before the block); after them 9 of 10 useful on Project A and 5 of 10 on Project B, which is flattering, because they were tuned for.
    What did not help: the program says it in other words (*Handbetrieb* / *Einrichten*), or the words stand in different places of one block; then the answer says "all, but far apart". Whether an answer is useful was judged by me, not by a technician.
    Speed: opened in 1.4 to 1.7 s; the first question under 3 s, every later one about 0.1 s (about 59,000 and 51,000 places).

- [x] **53. The I/O list as a table for Excel** `hardware` `only reads` (reviewer, 2026-12-30) **Done 2026-12-30:** *I/O list for Excel...* in *Ports* and `tia_write_io_list`; on Line1 every bit of the hardware list and all 902 tags are in it. Opening it in Excel is on the owner's list: there is no Excel on the VM
  - *What it gives:* The electrician gets one file: address, tag, comment, station, module, socket, and whether the program uses it.
  - *Today:* All of it is in the bridge (hardware list, tags, sockets, uses), but only device by device on the screen.
  - *What to build:* One file for a PLC or a station, written to a folder the user names: a CSV that Excel opens with umlauts and separate columns. Rows also for channels without a tag and tags without a channel, marked as such. A button in *Ports* and a way for Claude to write it; Claude's answer is only the path and the counts.
  - *What can go wrong:* A text that starts with `=`, `+`, `-` or `@` is run by Excel as a formula: write it so that it stays text. An existing file: never overwrite without being told. Sockets that are not known stay empty and are not guessed.
  - *Done when:* On the V20 copy the rows agree with the hardware list and the tag tables (counts and ten rows by hand), the file opens in the order of the stations, tests for the formula case and for umlauts.
  - *Not in it:* Reading a list back in, and pictures.
  - *Result (4c2e786, V20 copy of Line1, project unchanged):* 1,672 lines for 61 stations. Compared by a script of its own with `tia_list_hardware` and `tia_list_tags`: all 45,888 input and output bits covered at their station, no free channel twice or outside a module, 902 of 902 tags with the same address, type, comment and table,
    8 tags without a module (the same 8 as in *Do tags and hardware fit together?*), the stations in the order of the hardware list; ten random lines agree. The first try had 2,802 lines: single PROFIsafe bits and one tag repeated for each area of a key panel; both gone, and *Covers* says which bytes a structure takes.
    91 s for the PLC the first time, 8 s for one station afterwards. An existing file is refused unless told. Formula, date and umlaut cases are in the tests. **An apostrophe is seen in the cell** before names such as *-KF1*: a CSV has no other way to keep them text. The file is split at this PC's list separator.
    Not tried: opening it in Excel, and the button with its save window in the running app (the button itself is in the tests).

- [x] **54. The sequences of a station as one table** `offline` `only reads` (reviewer, 2026-12-30) **Done 2026-12-30:** `offline_sequence_table`, for one GRAPH block or a folder: in the chat, as a page to print or for Excel. All 63 sequences of three real exports (9 to 115 steps; 2,306 steps, 2,648 ways out) were compared with the export by a separate script: steps, actions, times, branches, jumps and the truth of every condition, no difference left. Of a call or box in a permanent instruction only the name and what it writes is shown. Found on the way: bugs 187 and 188. How it reads and prints is on the owner's list
  - *What it gives:* A readable sheet of what a station does, step by step, made from the program as it really is.
  - *Today:* The checks look at single steps and `why_off` explains one; nobody gives the whole sequence for reading or printing.
  - *What to build:* For one GRAPH block or all of a folder: step, what it switches on, what it waits for, its time and supervision, where it goes next, branches marked. Conditions in the plain words of `why_off`, tag comments instead of names where there are any. As a table in the chat for a short one, as a file for more.
  - *What can go wrong:* Parallel and alternative branches read as one line and mislead. A condition too long for a cell: shorten it and say where the whole one is. Permanent instructions before and after the sequence are easily forgotten.
  - *Done when:* Three real sequences of different length are compared with the export line by line, one with branches; made-up ones in the tests; nothing left out without a word.
  - *Not in it:* Comparing with a sequence chart from engineering: the owner says those are rarely right.

- [x] **62. Modules without an exact drawing stand upright** `hardware` `app` `only reads` **Done 2026-12-30:** one column for one or two ports, two up to 16, more above that, filled from top to bottom; the general field block the same. The whole row grows with its highest module; beside an exact front or a drawn head only the module that needs it is higher, with the same top edge, and the exact ones keep their size. Tests for 1, 2, 3, 4, 8, 16 and 20 ports; pictures before and after looked at, light and dark, with made-up devices, not yet in the app on a real project. (the owner, 2026-12-30 13:23 UTC: "do you know why he puts the module with the portsd horizontally", then "Draw them upright"). **Next, as soon as item 55 is finished, before 56.**
  - *What it gives:* A module or field block we have no exact drawing of looks like one in the plant: tall and narrow, its ports from top to bottom, not a wide box.
  - *Today:* `DeviceLayout.Rail` fits the rows into the height of the row of modules (about two rows of ports at 236 to 240 units) and adds columns for the rest, numbered from left to right: eight ports become two rows of four. The general field block (`DeviceShape`, "field block", 260 x 240) has three ports in a row. The real field blocks drawn so far are 63 x 225 mm.
  - *What to build:* (1) In `Rail`, a module with sockets but without a usable front gets at most two columns, filled from top to bottom (four ports: 1 and 2 on the left, 3 and 4 on the right; one or two ports: one column), and the row of modules grows as high as its tallest module needs. (2) The general field block the same way: upright, two columns. (3) Beside a head or modules with their exact front the scale of those does not change; decide how a higher neighbour stands beside them (same top edge) and look at it. (4) More than 16 ports on one module: more columns are allowed, so that the picture stays readable.
    The line under the picture goes on saying that the places of the sockets are not known. The general shapes of a switch, a controller, a drive and an I/O station's head stay as they are.
  - *What can go wrong:* A real front that is no longer used because the height of the row changed (`ShowsFront` compares heights); rows on the second rail that overlap or are cut off; the order of the arrow keys and of the screen reader, which must follow the numbers; the yellow fail-safe mark and the name on top of a socket; a long station that no longer fits the window without scrolling both ways.
  - *Done when:* Tests for 1, 2, 4, 8 and 20 ports on one module and for a field block: never wider than two columns up to 16 ports, numbers from top to bottom, nothing overlaps, exact fronts unchanged. Pictures before and after looked at, light and dark, of a long station with IO-Link masters and of a field block. Then a line under *Needs the owner* with the name of the build.
  - *Not in it:* The real places of the ports (items 33 and 41): upright is closer to the plant, but still a general shape.

- [x] **55. What changed in the hardware since last time** `hardware` `only reads` (reviewer, 2026-12-30) **Done 2026-12-30:** `tia_hardware_changes` saves the hardware in a file and compares the project with it. In V20 and V21 a probe made 18 changes one after the other in a scratch project: each was named, and none that was not made. On the Line1 copy (69 stations, 297 modules, 225 ports) nothing changed gave no line; saving took 90 s, comparing 57 s. A group moved and a changed IO-Link port were tried only in the tests, fail-safe marks too, because no fail-safe module is plugged for a trial
  - *What it gives:* "Since Monday station 12 has another module and the robot another address", without looking through the device view.
  - *Today:* Two exports can be compared, but an export holds the program only. The hardware is only read as it is now.
  - *What to build:* Keep the answer of the hardware and port list as a file, on request, and compare the project with it: stations added or gone, module, order number, firmware, address, IP address, device name, port settings, partner. In words, most important first; fail-safe parts marked.
  - *What can go wrong:* A station renamed looks like one gone and one new: match by more than the name and say so. A file from another project: refuse or warn. The file holds plant data: it stays in the user's folder and never goes into the repository.
  - *Done when:* On a scratch project each kind of change is made by hand in V20 and V21 and named exactly; no change gives no line; tests for each kind.
  - *Not in it:* Putting old values back.

- [x] **63. The sequence table: short as the standard** `offline` `only reads` **Done 2026-12-30:** three columns by default, `full=true` as before (it still agrees with all 63 sequences of the three exports). A separate script compared the short table of the same 63 (2,306 steps) with the export: every step and way out is there, every cut is marked and its number is right; one wrong count, of an OR inside an OR, was found and corrected. Printed on A4: 9 steps 1 page (8 before), 46 steps 3 (14), 52 steps 3 (23), 115 steps 8 (60). The chat takes 60 lines. (the owner, 2026-12-30 13:26 UTC, about item 54: "its too much text i dont believe anyone is going to read it", then "Make it short"). **After item 62, before 56.**
  - *What it gives:* A sequence on one or two pages that somebody at the machine reads.
  - *Today:* `offline_sequence_table` always writes everything: seven columns, every condition in full, the names behind the comments, and what always runs. Complete, but nobody reads it.
  - *What to build:* `offline_sequence_table` answers short by default, in the chat, as `.html` and as `.csv`; `full=true` gives today's table unchanged. Short means three columns: **Step** (number, name), **Does**, **Goes on when**.
    One line for each way out, with the comment in place of the tag name (the name only where there is no comment, or two signals share one). The next step is named only when it is not simply the next line ("→ 8"); a jump, parallel paths and the end always are.
    A long condition shows its first three signals, then "+ 4 more". OR and NOT must stay readable: when cutting would change the sense, say "one of 5 conditions" or "7 signals" instead. Actions the same way: the first three, then "+ 2 more".
    Left out: *Comes from*, *Names*, step times, supervision, interlock, permanent instructions, what switches it from outside. **One line at the bottom says what was left out and how to get it**, with counts ("9 steps have a supervision, 51 permanent instructions: ask for the full table").
    Drop the introduction on the page to one line. The limit of 30 lines in the chat may rise when the short lines allow it.
  - *What can go wrong:* A cut condition read as the whole one: "+ n more" is never missing. A NOT lost by shortening. An action that only runs with the interlock must still say so in a word. A step nobody can leave, or a transition that is never true, must stay visible in the short table too: they are faults, not details.
  - *Done when:* The three sequences of different length used in item 54, short: pages counted before and after, about 20 steps on at most two A4 pages; a separate script shows that every step and every way out is in the short table and that every cut is marked; tests for OR, NOT, a jump, parallel paths and the never-true transition; `full=true` gives the same as before. `docs/OFFLINE-MODE.md`, README and CHANGELOG say it. The owner's line about item 54 under *Needs the owner* then asks about the short table.
  - *Not in it:* A picture of the sequence (the app draws GRAPH blocks already), which step is active.

- [x] **56. A map of the network** `app` `only reads` (reviewer, 2026-12-30) **Done 2026-12-30:** *Map of the network* in *Ports*; the sketch is `docs/network-map-sketch.html`. Line1 copy in V20, in the real app: 69 devices, and a separate script finds each of the 68 cables of `tia_list_ports` there once, none missing and none more. It opens in 8 s (22 s at first: it now asks the subnets for the interfaces and names only ports with a cable; a cable between two interfaces in no subnet comes when the devices are read). Looked at dark in the app on that project; light, narrow and at 150 % only with made-up devices. Not tried in V21. The owner's look is under *Needs the owner*
  - *What it gives:* See at a glance which switch feeds which station, and what goes dark when one fails.
  - *Today:* *Ports* shows one device and its partners. The whole network is only a list.
  - *What to build:* A view in the app: controllers, switches and devices as boxes, the cables of the topology between them, by IO system. Click a box to open it in *Ports*. Findings of the port checks as a mark at the cable. Devices without a cable in the topology stand apart and are counted. First a sketch as an HTML file with made-up devices in `docs`, for the owner; build after it, do not wait.
  - *What can go wrong:* Seventy devices as a tangle: switches first, their devices in a tidy column, zoom and a search. A project without topology: say it, and show the devices by IO system instead. It shows the project and not the real cabling: say that in the view.
  - *Done when:* On the V20 copy every cable of `tia_list_ports` is on the map once and none more, it opens in a few seconds, looked at in light and dark and at 150 %, usable with the keyboard. The owner looks at it.
  - *Not in it:* Changing cables on the map, and online states.

- [x] **64. A printed sequence is a drawing** `offline` `app` `only reads` **Done 2026-12-30:** a `.html` file is the drawing. All 83 sequences of the four exports: a separate script follows the lines of each drawing and finds 2,816 steps, 3,076 transitions and every one of the 6,843 connections and jumps leading where the block leads (it found 24 of 24 damages made on purpose); the browser measured 27,919 texts, none over another, a line or the edge. Four printed to PDF: as many pages as drawn (9 steps 2 pages, 64: 10, 80: 17, 110: 23). That is more paper than the short table. **The arrangement is not taken from `GraphLayout`:** that one lets all paths of a branch meet at one place, which was wrong for 17 of the 83 (bug 189, fixed right after). No real sequence has a fault, so the fault marks were only tried on made-up ones. The item as written (the owner, 2026-12-30 14:12 UTC: "is there a way intead of showing text to show the actual graph drawing", then "Use the drawing"). **After item 56, before 57.** The sketch: `docs/sequence-drawing-sketch.html` (made-up data).
  - *What it gives:* A sequence on paper or in the browser that looks like the GRAPH editor: steps, transitions, branches and jumps, with the few words somebody at the machine needs.
  - *Today:* `offline_sequence_table` writes a table as `.html` (short since item 63). The app draws a GRAPH block (`Viewer/GraphLayout.cs`, `Viewer/DiagramPainter.cs`), but nothing prints or saves that drawing.
  - *What to build:* (1) `.html` for a sequence is the drawing by default, as SVG in one file without anything from the internet; the short table stays the answer in the chat and the `.csv`; `full=true` stays the full table in every format. (2) Take the arrangement from `GraphLayout` if it fits, so that app and paper agree. (3) Beside a step its first three actions, beside a transition its condition, with the wording and the shortening of item 63 ("+ 4 more", "one of 5 conditions"). (4) A4 upright, about six to eight steps a page, split only between steps, with "continues on page 2" and "from page 1"; a jump names its step and, when that is elsewhere, its page. (5) On the screen a jump is a link to its step. (6) The last line of the short table (what is not shown) stays under the drawing.
  - *What can go wrong:* Parallel or alternative branches wider than the page: make them smaller down to a readable size, then carry a branch on to another page and say so, never cut it off. A branch split by the end of a page. Text that runs over a line or its neighbour: measure it, no guess at the width of a letter. Comments with `<`, `&` or umlauts. Faults (a step nobody can leave, one never reached, a transition never true) must stay visible, not only by colour: it is printed in black and white too.
  - *Done when:* All 63 sequences of the three exports are drawn, and a separate script finds every step, every transition and every jump in the drawing, with nothing overlapping or outside the page. Four of them (short, long, with parallel and with alternative branches) printed to PDF and looked at. Tests for the split between pages, a jump to another page, parallel paths and the faults. README, `docs/OFFLINE-MODE.md` and CHANGELOG say it. The owner's look under *Needs the owner* then asks about the drawing in place of the short table.
  - *Not in it:* Which step is active (item 27), changing anything in the drawing, a button in the app.

- [x] **65. Comments in the language somebody maintains, and short** `offline` `only reads` **Done 2026-12-30 (9167052):** the four exports now show German; facts below. (the owner, 2026-12-30 15:13 UTC, about the drawing: "some texts on the transitions have to much text like 'perifhery stuff' why?"; bug 190). **Next, before going on with 57: it shows a wrong meaning.**
  - *What it gives:* Beside a transition stands what the signal really means, in a few words.
  - *Today:* `OfflineExport.ReadLanguage` takes one language for the whole export. In the real export of Project A that is English, but the plant maintains the German comments, and the English ones are left over from the template. A robot signal is "In position, take part 1 from station 3" in German and "finished Gluing 2" in English, so the drawing says something wrong. Counted there: 108 robot signals have 543 different German texts and 136 English ones; all comments together 13,484 filled in German (2,788 different), 10,106 in English (922 different).
    It is also long: `CommentOf` in `OfflineSequence.cs` puts the comment of the tag before the comment of its member ("peripherie interface inputs from KRC4 application, Q0121 ..."), the same words at every robot signal: a third of all letters at the conditions of one real sequence.
  - *What to build:* (1) Choose the language by what is in the export: the one with clearly more different texts, else as today. Say in the answer of `offline_open` which one and why ("comments in German: 2,788 different texts, English 922"). An optional `language` there chooses another. (2) Where only one text is filled in, show that one and mark its language. (3) For a member of a tag with a data type write the short name of the device and the member's comment ("Robot_1: in position, take part 1"), not the comment of the tag; the whole of it stays in the full table. (4) A comment that many different tags share says nothing ("!* Action variable", "!* Additional sensor 1"): then show the name in its place and not both. Find such texts by counting, not by a list of words. (5) Everything that shows comments uses the same choice: sequences, *why off*, find by words, networks, compare, I/O list. Look at which language the bridge and the app show when connected to TIA Portal, and write down here whether they have the same fault.
  - *What can go wrong:* A project whose texts are really maintained in English; a comparison of two exports where each gets another language (choose one for both); a language that is only a machine translation, with as many different texts; a shortened name that two devices share.
  - *Done when:* On the four exports the chosen language is written down here with the counts. All sequences are drawn again: letters at the conditions before and after, pages before and after, and the structure check of item 64 still finds everything. Tests for: German maintained and English from a template, only English, two exports compared, the same comment at many tags, two devices with one short name. Close bug 190.
  - *Not in it:* Translating comments, changing them in the project.
  - *Chosen, by different texts in the tag tables:* Project A German 714, English 453; Project B German 242, English 59; Line1 (V20 and V21 alike) German 291, English 58. All files together differ much less (Project A 17,350 to 13,940), because library blocks carry both languages; so the tag tables decide, and all files only when the tables do not. The leader needs at least 20 different texts and 1.25 times the next, else it is as before. None of the four has a `.vci` folder, so before this the first text of each object was shown. Counting takes less than 0.1 s.
  - *All 83 sequences drawn again:* letters at the conditions 388,753 before, 326,251 after; pages 569 before, 547 after; the structure check finds all 6,843 connections, 0 wrong. The overlap check in the browser was not run again for this item; item 66 draws these texts anew and runs it.
  - *A comment that says nothing:* one that at least 5 tags of a table, or 5 members of a structure, share; the name stands in its place. Two tags of one data type that would get the same short name keep their whole names.
  - *Connected to TIA Portal:* the bridge takes the project's editing language and, where that has no text, the first one there is. It does not count, so a project whose editing language is the unmaintained one shows the same wrong texts. Read in the code, not tried on a project. The user sets that language in TIA Portal and sees the same texts there, so it is left as it is.

- [x] **66. A condition as lines, one signal each** `offline` `only reads` **Done 2026-12-30 (5c0ba79):** facts below; the owner's look is on the list. (the owner, 2026-12-30 15:24 UTC, about the drawing: "to be easier to understand we should make it like SCL the info inside the transitions / A condition 1 / A condition 2 / ect"). **Right after item 65, before 57.**
  - *What it gives:* At a transition one sees at a glance how many signals are needed and which, as in SCL code, and not a sentence to take apart.
  - *Today:* The drawing of item 64 writes a condition as running text that breaks wherever the line is full: `“a” AND NOT “b” AND (one of 4 conditions), + 2 more`.
  - *What to build:* (1) In the drawing each signal has a line of its own, with its operator in front, in a column of its own so that the signals stand exactly below each other:

        “Part there”
        AND      “Gripper open”
        AND NOT  “Robot in area”
        AND      one of 4 conditions
        + 2 more

    The first line has only NOT in front, or nothing. (2) An OR the same way with OR in front; a group in brackets that fits is moved in one step with its own lines, one that does not is counted as today. A comparison stays on one line where it fits. (3) A signal too long for its line goes on below its own beginning, never below the operator. (4) At most four signals, then "+ n more"; the rules of item 63 for what may be cut stay. (5) Actions have a line each already: look whether both look alike. (6) The short table in the chat the same way where the format allows it (`<br>` in a cell shows in Claude Desktop? try it, else leave the table as it is); the `.csv` stays one line.
  - *What can go wrong:* AND and OR at one level without brackets: AND binds first, so the lines must show the groups, not a list that reads otherwise. A sequence that takes many more pages. Three paths side by side, where a line has room for few letters.
  - *Done when:* All sequences are drawn again, pages before and after counted, and the structure check and the overlap check of item 64 find nothing. A separate script reads each condition back from its lines and compares it with the export: same signals, same NOT, same groups, every cut marked. Four pages looked at: a long condition, an OR, a group in an AND, three paths side by side. Tests for these. The owner's look at the drawing under *Needs the owner* names this build.
  - *Not in it:* The full table, the GRAPH chart in the app.
  - *Built:* as asked, with two choices. The first signal stands in the column of the signals, not at the left edge, so that all of them are exactly below each other. A group is written in brackets, also an AND between ORs that has none in the block, so nobody has to know that AND binds first. In a narrow column where a word would be broken, the operator has a line of its own (79 of 4,543).
  - *Checked on all 83 sequences:* 612 pages (547 before); the structure check finds 0 wrong, the overlap check 0 in 34,374 texts. A script of its own builds each condition from the wires in the export and reads the drawn one back from its lines: 3,075 of 3,076 are the same (signals, NOT, groups, order, numbers of what is cut). In the one left the drawing counts a fixed FALSE at an input as a signal, "27 signals" where the script counts 26; the sense is right. Six kinds of planted faults were all noticed. Pages with a long condition, an OR, a group in an AND and three paths side by side were looked at.
  - *Actions* have a box line each and no operators; left as they are. *The short table in the chat* is left as it is too: whether `<br>` shows in Claude Desktop needs somebody at Claude Desktop.

- [x] **57. LAD and FBD: change one operand or one constant** `changes projects` (reviewer, 2026-12-30) **Done 2026-12-30 (458f7b4, 7e1a34a):** actions `operand` and `negate` of `tia_edit_networks`. Scratch blocks in LAD and FBD, V20 and V21 with the same result: five rounds each (tag, constant, time, own constant, array, slice, member of a DB, TRUE, several places, opposite), 0 errors and 0 warnings at every compilation, only the asked places differ, the backup gives the first export again, every refusal tried in TIA Portal changed nothing. In LAD only contacts turn into their opposite: TIA Portal V20 refuses it at the input of a call (bug 191).
  - *What it gives:* "Use the other sensor in network 7" is a small, sure change and not a network written anew.
  - *Today:* `tia_edit_networks` replaces a whole network from XML that Claude writes. A small slip there changes more than was asked.
  - *What to build:* An edit that names network, old operand and new operand (or constant, or turns a contact into its opposite) and changes exactly that place in the export, everything else character for character, as item 48 does it. Several places in one network: refuse and list them, unless all are asked for. The same way through backup, review and compile as every change.
  - *What can go wrong:* Another data type, an operand that does not exist, a local name that is also a tag, a slice or an index. An output exchanged for one that is written elsewhere: say so. Fail-safe blocks stay refused.
  - *Done when:* Each kind of change on scratch blocks in V20 and V21: only that place differs in the export after, 0 errors when compiled, the backup gives the first export again; one test for each refusal.
  - *Not in it:* Adding a contact: item 58.

- [x] **67. The conditions of the drawing in FBD** `offline` `only reads` **Done 2026-12-30 (2fba251):** facts below; the owner's look is on the list. (the owner, 2026-12-30 15:56 UTC, about the drawing: "can you show instead of text the actual drawing in fbd / its more compact"). **Next, before 58.** It takes the place of the lines of item 66. The sketch: `docs/sequence-drawing-sketch.html` (made-up data).
  - *What it gives:* At a transition one sees at a glance which signals are needed and what belongs together, as in the GRAPH editor, without AND, OR and brackets to take apart.
  - *Today:* Since item 66 each signal has a line of its own with AND, OR or NOT in front.
  - *What to build:* (1) A condition as FBD boxes, one signal on each line: `&`, `≥1`, `X` for XOR, a small circle at the box for NOT. The box stands at the transition and its signals to the right of it, the other way round than in the editor: so the names stand below each other and need no room on the left. (2) One signal alone has no box; one with NOT alone has the circle at its line. (3) A group is a box in the box, at most two deep; what is deeper is counted ("one of 5 conditions with 9 signals"). (4) A comparison, an edge, a timer or a call of a block is one line in words, as today; it is not drawn as a box of its own. (5) At most eight lines at one transition, then "+ n more signals" at the box they belong to; for an OR that is cut the same line says it, so that nobody takes the shown ones for all. (6) A signal too long for its line goes on below its own beginning. (7) One line at the end of the first page explains the signs. (8) The short table in the chat, the full table and the `.csv` stay in words.
  - *What can go wrong:* A NOT in front of a group: the circle belongs at the line between the two boxes. AND inside OR and OR inside AND. The same signal twice. Two or three paths side by side, where boxes take room from the names. More pages.
  - *Done when:* All sequences are drawn again, pages before and after counted, and the structure check and the overlap check of item 64 find nothing. A separate script reads each condition back from its boxes and lines and compares it with the export: same signals, same NOT, same groups, every cut marked; it finds damages made on purpose. Four pages looked at, also in black and white: a long condition, an OR in an AND, a NOT in front of a group, three paths side by side. Tests for these. The owner's look at the drawing under *Needs the owner* names this build.
  - *Not in it:* LAD as a choice, the full table, the GRAPH chart in the app.
  - *All 83 sequences drawn again:* pages 612 before, 691 after (up to eight lines at a transition instead of four). The structure check finds all 6,843 connections, 0 wrong; the overlap check 0 of 33,275 texts.
  - *Read back:* a separate script goes from the tick along each wire to the box, the circle and the name, and compares with the export: 3,075 of 3,076 conditions are the same. The one other differs only in a count, as in item 66: a fixed FALSE is counted as a signal. Eleven kinds of damage made on purpose: ten always found; a changed name is found only when its signal also stands at another place of the sequence (10 of 12).
  - *Decided here:* a group in which every line would only be a count ("all of 2 signals", six times) is one line: "one of 6 conditions with 12 signals". 359 of the 3,076 conditions are cut or counted somewhere, and say so.
  - *Looked at:* a long condition, an OR in an AND, three paths side by side, in grey too. No real sequence has a NOT in front of a group: looked at on a made-up one. In narrow paths a long word is still broken.

- [x] **58. LAD and FBD: add or take out one condition** `changes projects` (reviewer, 2026-12-30) **Done 2026-12-30 (eb4d3cc, 5cc18b7):** actions `add` and `remove` of `tia_edit_networks`; facts below.
  - *What it gives:* "The motor may only start when the guard is closed" as one contact in the right place.
  - *Today:* The README says it: contacts and coils are not possible. Claude has to write the network's XML by itself or use SCL.
  - *What to build:* After item 57. Add a normally open or closed contact in series with a coil or a box input (in FBD: one more input of the AND in front of it), and take a named one out. The bridge builds the wires. The answer says the condition before and after in the words of `why_off`.
  - *What can go wrong:* Parallel branches: in series with the whole or only with one branch is a big difference, so the condition before and after decides, and when the place is not clear the edit is refused with the choices. Numbers of parts and wires that collide. Edges, set and reset coils.
  - *Done when:* Twelve made-up networks (series, parallel, box, set and reset, FBD with and without AND) in V20 and V21: opened, compiled with 0 errors, and `why_off` gives exactly the asked condition; the backup gives the first export again.
  - *Not in it:* Drawing whole new networks, and safety blocks.
  - *Tried in V20 and V21, same result:* fourteen networks, seven in LAD and seven in FBD (series, parallel, timer, set, reset, two coils, comparison, call, inverted AND). Six rounds of adding and taking out each: 0 errors and 0 warnings at every compilation, all 35 conditions exactly as asked, taken out again they are the first ones, and the backup gives the first export again. Unclear places, a Real and a tag that does not exist are refused.
  - *On networks of three real exports, not written anywhere:* 3,847 conditions added and taken out again and 1,055 that stood there taken out; none gave another condition than asked. All but one of them are FBD, so for LAD the seven networks above are the proof.
  - *Found in the first trial:* TIA Portal imports a network only when the parts stand in the order of the wire's targets (bug 193, corrected).

- [x] **68. Connected: titles and comments in the project's editing language** `app` `only reads` **Done 2026-12-30 (ea3fd9c):** facts below. (reviewer, 2026-12-30 16:11 UTC; bug 192). **After 67, before 59.**
  - *What it gives:* A block opened from TIA Portal shows the same comments as TIA Portal itself.
  - *Today:* Item 65 says that the connected bridge takes the project's editing language. That is so for the comments of tags, but not for a block: `tia_read_networks` (`NetworkEdit.ReadUnits` without `culture`) and the app (`AppForm.ShowOpened`, `ProjectTree`, `PendingChanges`: `SimaticMl.Parse(xml)` without a language) take the first text in the export, whatever language that is. In a project whose template left English texts behind, that is bug 190 again. Read in the code, not tried on a project.
  - *What to build:* Give `TiaSession.EditingCulture()` to these places (read once per project, on the thread that talks to TIA Portal, and again after another project is opened). Also `GraphEdit.Read`, `tia_read_block`, a backup opened beside the block of today, and the preview of a pending change: both sides in one language. Where the block has no text in that language, the first one there is, as offline.
  - *What can go wrong:* Text written back: the XML that is imported must stay as it was exported, only what is shown is put in order. A project without a readable language setting.
  - *Done when:* On a scratch project with German and English texts that differ, and the editing language set once to each: block view, networks, a sequence, a pending change and a backup show the same language as TIA Portal, on V20 and V21. Tests with the simulated TIA Portal. Close bug 192.
  - *Not in it:* Counting which language is maintained: connected, the user sees and sets the language in TIA Portal.
  - *Tried in V20 and V21:* a block with German and English titles, the editing language set to each (`tools\LanguageProbe`). TIA Portal writes German first into the export both times; the bridge gives the titles in the language set, in `tia_read_networks` and in the list of uses. A title that exists only in English is shown in English.
  - *Only with the simulated TIA Portal:* the block, the backup and the waiting change in the app (they use the same reading). A sequence got the same change but no try of its own.
  - *Also changed:* the titles in the saved list of uses, which the item did not name. After another language is set, the blocks with titles are read again once. The language is asked for each time and not once per project, so a changed setting counts at once.

- [x] **59. GRAPH: add and take out a step** `changes projects` (reviewer, 2026-12-30)
  - **Done (2026-12-30), waits for the owner's look in the editor.** `tia_edit_networks` on a GRAPH block: `insert_after` a step or transition puts in one step with its transition, `delete` a step takes it out with the transition behind it (`Tia/GraphEdit.cs`). No new tool.
    *First look (V20 and V21 alike, a scratch project, never saved):* a step and a transition put between a transition and what follows it came back exactly as sent, with their numbers (31 behind a gap, or a free low one) and their place in the lists; 0 errors, 0 warnings; the other numbers stay. The interface gets their two structures by itself.
    **Taken out only in the sequence, the two structures stay in the interface and in the instance DB, and the block compiles without a word:** the bridge takes them out too. Then putting in and taking out gives the first export again, block and instance DB, 0 lines differ.
    *Tried through the tools with the build from 2f9a995, V20 and V21 alike:* put in at a straight place, at the end of a path before the paths meet, and before parallel paths; each taken out again; an old step taken out and brought back from the backup. 8 compilations in each version, 0 errors and warnings, only the expected connections differ.
    *Tried on the 83 real sequences (export files only, not imported):* every sixth step or transition: 942 times put in and taken out, each time the first text again; 336 old steps taken out, no connection left open and no structure left over. The other cases were refused with their reason.
    *Refused:* the initial step, where a jump follows or arrives, a step beside a branch, a taken name or number, a step that the block's own logic or another step's action names, more than one such edit in a call. *Said in the answer:* the instance DB changes, the sequence starts anew after the download, and the look in the editor was not checked.
    *Not tried:* a download, a real sequence imported, GRAPH of S7-300/400.
  - *What it gives:* "Put a step for the cylinder between 7 and 8" without the editor.
  - *Today:* Item 48 changes what is there. Steps and branches are added in TIA Portal.
  - *What to build:* First only look, on scratch projects in V20 and V21: a step with its transition put into a straight part, exported again, compiled, the interface and the step numbers compared. If that is safe: put one step and transition after a named one, and take one out, in straight parts only. If not: write down why, and leave it out.
  - *What can go wrong:* Jumps and branches that point at the neighbour, a number that is taken, the first step, structures left over in the interface (item 48 found that). The instance DB changes and the sequence starts anew after the download: say it. How it looks in the editor cannot be read from the export.
  - *Done when:* The first look stands here with its facts. If built: a step added and taken out again gives the first export, 0 errors, tests for each refusal; the look in the editor goes on the owner's list.
  - *Not in it:* Branches, and several steps at once.

- [ ] **60. Title, comment, author and version of a block** `changes projects` (reviewer, 2026-12-30)
  - *What it gives:* After a change the block says who changed what and when, as many plants ask for.
  - *Today:* The bridge reads some of it and changes none of it by itself; it is in the README's plan.
  - *What to build:* Read and set title, comment (each language), author, family and version of a block, and title and comment of a network. Only what is named changes. Offer it in the answer after a change, never do it unasked.
  - *What can go wrong:* A version in another form than 0.1, a language the project does not have, fields TIA Portal sets itself. Blocks of a library type and protected blocks: refuse with the reason. Fail-safe blocks: refuse.
  - *Done when:* Set and read back in V20 and V21, the logic part of the export identical, other languages kept, a test for each refusal.
  - *Not in it:* Writing comments for a whole block by itself.
  - **Where it stands (reviewer, 2026-12-30 22:18 UTC, from the VM's log of 17:10 UTC; that session is closed):** built and pushed as 3efc9ea. *The trial through the tools, V20 and V21 alike:* the test blocks (SCL, LAD, FBD, STL, GRAPH, a global and an instance DB) took title, comment, author, family and version, compiled with 0 errors and 0 warnings, and only the named fields differ in the exports. Versions up to 99.99 compile. A language the project does not have, an author that is too long and a PLC data type were refused with the reason.
    **Left:** bug 194: for a data block `tia_read_networks` answers "has only 0 networks" and not its title, author and version. Correct it with a test, run both suites, make the review build, tick the item. The uncommitted allow-list lines in the checkout belong to this trial: commit them, and take the trial build's entry off the list when it is no longer used.

- [ ] **71. The compare before applying: room to see the change, and only real changes marked** `app` `only reads` (the owner, 2027-01-02 00:11 UTC, on a GRAPH step under *Pending changes*: "when i try and check the changes its very claustrofobic"; bug 195). **Next, right after 60 and before the run of 70:** this is the window where the owner says yes to a change.
  - *What it gives:* One sees at once what changes and where, without scrolling in a low strip, and nothing is marked that stays the same.
  - *Today:* *What changed*, the interface list and the two side titles stand above each other and leave the drawings less than half of the height. In a GRAPH chart the pieces are compared by their place (`BlockDiff`, the changed lines and boxes): one step put in moves all below it, so unchanged actions, arrows and steps are marked. Both drawings start at the same height, so S12 left stands beside the new S23 right.
  - *What to build:* (1) The drawings get the height: *What changed* as a narrow column on the left that can be folded, and the interface as one closed line ("Interface: 2 added") that opens on a press. (2) A button *Large* that shows the compare in a window of its own, over the whole screen, with *Apply* and *Discard* in it if the normal view has them; Escape goes back. (3) In a GRAPH chart steps and transitions are paired by their number, and what hangs on them is compared within the pair, without its place: only new, gone and really changed pieces are marked. (4) The same steps stand beside each other: where one side has a step more, the other side has a gap. (5) A press on a line of *What changed* brings that step or transition into the middle of both drawings.
    (6) **Bug 197 first, find the cause:** after both changes (a step put in, then an input at the AND of T12) the bar above the open tab said "00:28 (2 changes since 00:25)", but *Compare with before* listed only the step; T12 was missing, though TIA Portal showed it and the block had been compiled. The compare itself is right: the reviewer made the same two changes on a real exported sequence, and `BlockDiff` and `OfflineCompare.Words` name T12. So the tab seems to have held the block from before the second change. Not explained by the code (`ApplyPending` reads the tab again after the change). Look first at the change log, the activity list and bridge.log of 2027-01-02, 00:20 to 00:40 UTC, on this PC; then repeat it with the block open in TIA Portal's editor, with and without a compile between. The app was the build e31e0bc, the extension e32f82e. (7) TIA Portal's own counters in `RT_DATA` (`S_CNT`, `T_CNT`, `OFFSETS`) are one closed line, "28 internal values of TIA Portal", and not in the count: one step gave "interface: 30 changes" of which two were real.
  - *What can go wrong:* A real change no longer marked: an action, a time, a jump or a branch that goes elsewhere. Parallel paths, where a gap must not pull other paths apart. The offline compare uses the same view. 125 and 150 % scaling, a narrow window, the dark theme.
  - *Done when:* Tests: a step put in and one taken out mark only these and the changed way; a changed action, jump and condition are still marked, also below a new step. The two changes of bug 197 one after the other on an open tab: both are listed, in V20 and V21. Measured at 1366 x 768 and 1920 x 1080: the drawings have at least 70 % of the height of the view. Looked at with a made-up block in both themes; two pictures for the owner. Both full suites.
  - *Not in it:* Changing something in the compare, another way of applying.

- [ ] **70. Release candidate 0.15.0-rc.4: the last checks** `tests` `the owner asked for it on 2026-12-30` **Right after 60 and 71; before 69 and 61.** The reviewer writes the notes, the README and the checklist; the owner makes the tag.
  - *What it gives:* The owner's Claude Desktop gets everything since rc.3 in one tested version: the network map, sequences drawn to print, small changes in LAD, FBD and GRAPH, the I/O list, the port views.
  - *Today:* rc.3 can show old template comments (bugs 190 and 192) and can join GRAPH branches in the wrong place (bug 189); `main` has these fixed.
  - *What to build:* Nothing new. (1) Finish item 60: read its trial, tick it, bring in the two allow-list lines that are not committed yet. (2) The everything run (`docs/EVERYTHING-RUN.md`) with a review build of the newest `main`: V20 with a fresh Line1 copy, and parts 1 to 3 on V21. New since the last run, so look at them there too: `tia_edit_networks` with operand, negate, add, remove and text, and `insert_after` and `delete` of a GRAPH step; standard devices in a fail-safe PLC's IO system, with review; the hardware saved and compared; the map of the network, the port card and the window with tags; the I/O list; a sequence as a table and as a drawing; comments in the right language, connected and offline. **Bug 196, found by the owner on a real sequence (2027-01-02), must be shown here:** make a GRAPH test block whose steps and transitions are retentive (`Remanence="Retain"`, as in every one of 26 real sequences looked at; the made-up ones are not), put a step in, apply, compile, take it out again, in V20 and V21; also rename a step and change an operand in it. Do the same once with a copy of a real sequence of Line1. Corrected in e32f82e by the reviewer, tried only without TIA Portal. **Also look at two small changes by the reviewer (b7591fd), compiled there but never seen:** the network map with its port names as big as the device names, more room between the columns and 75 % as the smallest first size (bug 199: picture it with 69 devices and with a ring, both themes, 100 and 150 %), and *Inputs and outputs* instead of *IO-Link port* in the window of a 16DI-D socket (bug 198); add a net48 test for that text. Third: the letters printed on the devices in *Ports* (socket, slot, lamp and label names) are bold and one size bigger, the owner's wish of 2027-01-02. Picture every exact drawing and the general shapes in both themes: no text may run into another, over the edge of its device or end in dots; where one does, make room or that text smaller. The drop-down *All addresses* in that window is white in the dark theme: give it the colours of the theme, like the one in the address window. **Bug 200 (the owner, 2027-01-02):** "Draw the sequence ... to print, from the export ... Save it as ....html" made Claude Desktop write a page of its own, all text, because `offline_sequence_table` spoke only of a table. Its text says now that it draws. Ask the same in new chats, three times in different words: the tool must be used each time and the file be its drawing with FBD conditions. If not, say it in the answer of the tools that read a sequence, within the size limit of the tool list. **The main cause was bug 201:** the tool, and `tia_write_source` too, were not in Claude Desktop at all since 2026-12-30, because a yes/no argument had `"description": null`. Corrected with a test over every tool. In this run compare the names Claude Desktop shows with the catalogue, one by one, in both modes: none may be missing. (3) The review build installed fresh, and as an update over the released rc.3 with its settings, backups and pending changes kept. (4) Both full suites (.NET 8 and .NET Framework 4.8).
  - *What can go wrong:* A change in `src/` after the run started: then the run no longer speaks for the version. **From the start of the run until the owner's tag, push nothing in `src/` except a fix for something the run found,** and repeat the part it touches. Keep other code on a local branch. The owner may be away: what needs a log on or a click in the *Openness access* window goes on their list with its reason, and the rest goes on.
  - *Done when:* The entry "Everything run, 0.15.0-rc.4" is written with the commit it ran, what was not shown is named, no serious bug is open, and this item is ticked with one plain sentence: ready, or what is in the way.
  - *Not in it:* The tag and the release. Never make them yourself. The owner's two looks in the GRAPH editor (an added step, a changed condition) are theirs; the reviewer waits for them before the tag.
  **Both looks are done, good (the owner, 2027-01-02 00:29 UTC; V20, the Line1 copy, a real retentive sequence of 23 steps with branches):** with the build of e32f82e a step put in after S11 was applied and stands with its transition at its place in the editor, the steps and the branch line below as before (the first try with e31e0bc was refused, bug 196). Then a sixth, inverted input at the AND of T12: applied, the five old ones unchanged, the rest of the sequence as before. The block with both changes compiled without errors (the owner). The project was closed without saving. Nothing is left of items 48 and 59 for the owner.

- [ ] **72. The I/O list as a real Excel file** `hardware` `only reads` (the owner, 2027-01-02 01:04 UTC, on the CSV of item 53: "its very all over can we do it more organized"; said yes to the sample). **Agreed sample: [io-list-sample.xlsx](io-list-sample.xlsx)**, made-up data. After the rc.4 tag, before 69.
  - *What it gives:* A list an electrician can read, filter and print as it opens, without pulling columns first.
  - *Today:* A CSV with 15 columns of the same width; addresses without a tag stand between the signals, often one line for each bit; "no use found (1 block not read)" in hundreds of lines; slot numbers with an apostrophe; Excel warns of lost data. While it is written only the status line says so, and the owner took it for "not generating any kind of file".
  - *What to build:* (1) An `.xlsx` written with `ZipArchive` and XML, no new package and no Excel needed. Sheets as in the sample: *Signals* (Station, Slot, Module, Socket, Pin, Address, Tag, Comment, Type, Used in), *Free addresses* (stretches of one module in one line, with how many), *Tags without module*, *About* (PLC, project, time, blocks not read, what yellow means, "not the real wiring"). Fixed header, filter, widths after the content with a limit, a line and a shading for each station, fail-safe addresses yellow, each use on its own line (at most five, then "and 12 more"), A4 landscape one page wide with the header on each page. What a tag covers stays in the address ("%I900...903"). (2) The save window offers Excel first and CSV second; `tia_write_io_list` takes both by the file's ending. The CSV stays as it is. (3) The button shows that it is writing, with the progress; at the end a message with the path and *Open file* and *Show in folder*. The same for an error.
  - *What can go wrong:* Every cell is text, never a formula (names such as -KF1, =A1, +24V): inline or shared strings, then no apostrophe is needed. Characters that XML does not allow. Names of sheets and files. A file still open in Excel: say so in plain words. Big projects: 10,000 lines within seconds and without filling the memory. An address in both lists, or in none.
  - *Done when:* Tests read the file back: every row of the CSV is in exactly one of the three sheets; formulas, umlauts, line breaks and forbidden characters; the parts are valid and open without a repair message in Excel (and LibreOffice where there is one). Written from Line1 and looked at in Excel; two pictures for the owner. README, DAILY-USE and the tool's text. Both full suites.
  - *Not in it:* Reading a changed list back into the project, other file formats.

- [ ] **69. The drawing of a sequence on fewer pages** `offline` `only reads` (reviewer, 2026-12-30 17:09 UTC). **After 70.** Its code goes to `main` only once the tag of rc.4 exists.
  - *What it gives:* Less paper at the machine. The owner asked for FBD boxes because they are "more compact" (item 67), and the drawing became longer instead.
  - *Today:* A real sequence of 27 steps went from 6 pages to 10, all 83 sequences from 612 to 691. Of its ten pages at least four are half empty or more: a path that does not fit whole begins on a new page, and the rest of the page before stays white.
  - *What to build:* (1) Fill the pages: a path may begin in the free part of a page when its first step with its transition fits, and goes on with "continues on page N" as today. (2) Short pieces that stand alone (two steps and a jump) side by side when both fit in readable width. (3) Less empty height between a step and its transition and below a box. Measure each of the three alone and keep only what saves pages.
  - *What can go wrong:* A step parted from its transition, a page number that no longer fits after moving, names broken in narrow columns, paths side by side that look like a branch. Smaller letters are not the way: the paper is read standing at the machine.
  - *Done when:* All sequences are drawn again and the pages counted before and after, in total and for the 27-step one (aim: at most 7); the structure check, the overlap check and the read-back of item 67 find nothing new; three pages looked at, one with pieces side by side.
  - *Not in it:* Showing fewer signals, smaller letters, pages at the end with the full conditions (the owner does not want them).

- [ ] **61. One long day with the new views** `app` `only reads` (reviewer, 2026-12-30)
  - *What it gives:* The app is as quick in the evening as in the morning.
  - *Today:* Long runs were tried before the *Ports* tab, the drawings, the port card and the tag window existed.
  - *What to build:* A script that opens and closes these views on the V20 copy for an hour, through all devices, in light and dark, with projects opened and closed between; memory, Windows drawing handles, open files and the time of each step written down. Fix what grows. Then `docs/DAILY-USE.md` and the README's *Hardware* and *Ports* lines brought in step with what is there now.
  - *What can go wrong:* Growth that is only a cache: say what it is and where it ends. A picture or font that is never released shows after hours only, so count handles and not only memory.
  - *Done when:* After the hour the handles are as at the start (within what is explained), no step is slower than twice its first time, and the numbers stand here.
  - *Not in it:* New features.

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
- 2026-12-22 15:37 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit 8680c16 (v0.15.0-rc.1-151-g8680c16)
- 2026-12-22 16:03 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit 3adda25 (v0.15.0-rc.1-152-g3adda25)
- 2026-12-22 16:20 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit 478577b (v0.15.0-rc.1-154-g478577b)
- 2026-12-22 16:53 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit db3c459 (v0.15.0-rc.1-155-gdb3c459)
- 2026-12-22 17:35 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit b60fc5f (v0.15.0-rc.1-157-gb60fc5f)
- 2026-12-22 20:57 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit 8cac1a2 (v0.15.0-rc.1-162-g8cac1a2)
- 2026-12-23 23:32 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit 845ac56 (v0.15.0-rc.1-171-g845ac56)
- 2026-12-24 00:41 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit 56b19e4 (v0.15.0-rc.1-177-g56b19e4)
- 2026-12-24 13:42 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit 954f7dc (v0.15.0-rc.1-181-g954f7dc)
- 2026-12-24 14:01 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit 40104f5 (v0.15.0-rc.1-182-g40104f5)
- 2026-12-24 14:23 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit aebc01a (v0.15.0-rc.1-184-gaebc01a)
- 2026-12-24 14:45 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit 4bf590b (v0.15.0-rc.1-186-g4bf590b)
- 2026-12-24 15:25 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit 2a80a84 (v0.15.0-rc.1-190-g2a80a84)
- 2026-12-24 15:51 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit d67e36f (v0.15.0-rc.1-192-gd67e36f)
- 2026-12-24 16:13 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit 992debe (v0.15.0-rc.1-195-g992debe)
- 2026-12-28 19:24 UTC · V20 Whitelist added, V21 AllowList added · `C:\Users\tia\AppData\Local\Temp\claude\s\810502032638\scratchpad\rc1\TiaMcpBridge.exe` · commit 763d7e6 (v0.15.0-rc.1)
- 2026-12-28 19:24 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit 72ed851 (v0.15.0-rc.1-199-g72ed851)
- 2026-12-28 20:00 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit 0dafd1b (v0.15.0-rc.1-202-g0dafd1b)
- 2026-12-28 20:10 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit 42e59c2 (v0.15.0-rc.1-204-g42e59c2)
- 2026-12-28 20:19 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit 204a2ae (v0.15.0-rc.1-208-g204a2ae)
- 2026-12-28 20:31 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\dist\TiaMcpBridge\TiaMcpBridge.exe` · commit 0710f9b (v0.15.0-rc.1-210-g0710f9b)
- 2026-12-28 20:34 UTC · V20 Whitelist **removed** Entry (14) (hash fI+AJZpM...), V21 AllowList **removed** Entry (4) (hash fI+AJZpM...) · `C:\Users\tia\AppData\Local\Temp\claude\s\810502032638\scratchpad\rc1\TiaMcpBridge.exe`
- 2026-12-28 22:35 UTC · started **not on the list**, under the announcement 2026-12-28 22:35 to 23:20 UTC · `C:\Users\tia\AppData\Local\Temp\claude\s\189546422089\scratchpad\pub-item1\TiaMcpBridge.exe` · hash HtzeOy0P...
- 2026-12-28 22:35 UTC · started **not on the list**, under the announcement 2026-12-28 22:35 to 23:20 UTC · `C:\Users\tia\AppData\Local\Temp\claude\s\189546422089\scratchpad\pub-item1\TiaMcpBridge.exe` · hash HtzeOy0P...
- 2026-12-28 22:36 UTC · V20 Whitelist added, V21 AllowList added · `C:\Users\tia\AppData\Local\Temp\claude\s\189546422089\scratchpad\pub-item1\TiaMcpBridge.exe` · commit 27129bf (v0.15.0-rc.2-5-g27129bf)
- 2026-12-28 22:56 UTC · V20 Whitelist **removed** Entry (14) (hash HtzeOy0P...), V21 AllowList **removed** Entry (4) (hash HtzeOy0P...) · `C:\Users\tia\AppData\Local\Temp\claude\s\189546422089\scratchpad\pub-item1\TiaMcpBridge.exe`
- 2026-12-28 22:56 UTC · V20 Whitelist added, V21 AllowList added · `C:\Users\tia\AppData\Local\Temp\claude\s\189546422089\scratchpad\pub-item2\TiaMcpBridge.exe` · commit d83d1c8 (v0.15.0-rc.2-7-gd83d1c8)
- 2026-12-28 22:56 UTC · V20 Whitelist added, V21 AllowList added · `C:\dev\Rungwise\tools\HwProbe\bin\Release\net48\HwProbe.exe` · commit d83d1c8 (v0.15.0-rc.2-7-gd83d1c8)
- 2026-12-28 22:59 UTC · V20 Whitelist **removed** Entry (hash dyUUhhDU...), V21 AllowList **removed** Entry (hash dyUUhhDU...) · `C:\dev\Rungwise\tools\HwProbe\bin\Release\net48\HwProbe.exe`
- 2026-12-28 23:06 UTC · V20 Whitelist **removed** Entry (14) (hash ckRkvI+o...), V21 AllowList **removed** Entry (4) (hash ckRkvI+o...) · `C:\Users\tia\AppData\Local\Temp\claude\s\189546422089\scratchpad\pub-item2\TiaMcpBridge.exe`
- 2026-12-28 23:06 UTC · V20 Whitelist added, V21 AllowList added · `C:\Users\tia\AppData\Local\Temp\claude\s\189546422089\scratchpad\pub-item2d\TiaMcpBridge.exe` · commit 27aa1c5 (v0.15.0-rc.2-8-g27aa1c5)
- 2026-12-28 23:19 UTC · V20 Whitelist added, V21 AllowList added · `C:\Users\tia\AppData\Local\Temp\claude\s\189546422089\scratchpad\pub-rc2\TiaMcpBridge.exe` · commit de9e5e3 (v0.15.0-rc.2)
- 2026-12-28 23:19 UTC · V20 Whitelist added, V21 AllowList added · `C:\Users\tia\AppData\Local\Temp\claude\s\189546422089\scratchpad\pub-today\TiaMcpBridge.exe` · commit 5fc656f (v0.15.0-rc.2-11-g5fc656f)
- 2026-12-28 23:19 UTC · V20 Whitelist **removed** Entry (14) (hash RYe2K10f...), V21 AllowList **removed** Entry (4) (hash RYe2K10f...) · `C:\Users\tia\AppData\Local\Temp\claude\s\189546422089\scratchpad\pub-item2d\TiaMcpBridge.exe`
- 2026-12-28 23:27 UTC · V20 Whitelist **removed** Entry (15) (hash UUZ3BVno...), V21 AllowList **removed** Entry (5) (hash UUZ3BVno...) · `C:\Users\tia\AppData\Local\Temp\claude\s\189546422089\scratchpad\pub-rc2\TiaMcpBridge.exe`
- 2026-12-28 23:52 UTC · V20 Whitelist **removed** Entry (16) (hash 5J+YE425...), V21 AllowList **removed** Entry (6) (hash 5J+YE425...) · `C:\Users\tia\AppData\Local\Temp\claude\s\189546422089\scratchpad\pub-today\TiaMcpBridge.exe`
- 2026-12-28 23:52 UTC · V20 Whitelist added, V21 AllowList added · `C:\Users\tia\AppData\Local\Temp\claude\s\189546422089\scratchpad\pub-item7\TiaMcpBridge.exe` · commit 30d5229 (v0.15.0-rc.2-16-g30d5229)
- 2026-12-29 00:30 UTC · V20 Whitelist **removed** Entry (14) (hash 3FayP0TT...), V21 AllowList **removed** Entry (4) (hash 3FayP0TT...) · `C:\Users\tia\AppData\Local\Temp\claude\s\189546422089\scratchpad\pub-item7\TiaMcpBridge.exe`
- 2026-12-29 00:31 UTC · V20 Whitelist added, V21 AllowList added · `C:\Users\tia\AppData\Local\Temp\claude\s\189546422089\scratchpad\rv8\TiaMcpBridge\TiaMcpBridge.exe` · commit 8fe91b4 (v0.15.0-rc.2-19-g8fe91b4)
- 2026-12-29 01:45 UTC · V20 Whitelist **removed** Entry (14) (hash a6OVTIAq...), V21 AllowList **removed** Entry (4) (hash a6OVTIAq...) · `C:\Users\tia\AppData\Local\Temp\claude\s\189546422089\scratchpad\rv8\TiaMcpBridge\TiaMcpBridge.exe`
- 2026-12-29 01:45 UTC · V20 Whitelist added, V21 AllowList added · `C:\Users\tia\AppData\Local\Temp\claude\s\189546422089\scratchpad\rv9\TiaMcpBridge\TiaMcpBridge.exe` · commit 6327ad3 (v0.15.0-rc.2-23-g6327ad3)
- 2026-12-29 02:32 UTC · V20 Whitelist **removed** Entry (14) (hash /PO4ykTz...), V21 AllowList **removed** Entry (4) (hash /PO4ykTz...) · `C:\Users\tia\AppData\Local\Temp\claude\s\189546422089\scratchpad\rv9\TiaMcpBridge\TiaMcpBridge.exe`
- 2026-12-29 02:32 UTC · V20 Whitelist added, V21 AllowList added · `C:\Users\tia\AppData\Local\Temp\claude\s\189546422089\scratchpad\rvA\TiaMcpBridge\TiaMcpBridge.exe` · commit f53290f (v0.15.0-rc.2-30-gf53290f)
- 2026-12-29 02:50 UTC · V20 Whitelist **removed** Entry (14) (hash H0X0HpfB...), V21 AllowList **removed** Entry (4) (hash H0X0HpfB...) · `C:\Users\tia\AppData\Local\Temp\claude\s\189546422089\scratchpad\rvA\TiaMcpBridge\TiaMcpBridge.exe`
- 2026-12-29 03:39 UTC · V20 Whitelist added, V21 AllowList added · `C:\Users\tia\AppData\Local\Temp\claude\s\433610507841\scratchpad\rvB\TiaMcpBridge.exe` · commit 18ac7d3 (v0.15.0-rc.2-46-g18ac7d3)
- 2026-12-29 03:57 UTC · V20 Whitelist **removed** Entry (14) (hash FtDgSw4Z...), V21 AllowList **removed** Entry (4) (hash FtDgSw4Z...) · `C:\Users\tia\AppData\Local\Temp\claude\s\433610507841\scratchpad\rvB\TiaMcpBridge.exe`
- 2026-12-29 04:04 UTC · V20 Whitelist added, V21 AllowList added · `C:\Users\tia\AppData\Local\Temp\claude\s\433610507841\scratchpad\rvB\TiaMcpBridge.exe` · commit 3955051 (v0.15.0-rc.2-52-g3955051)
- 2026-12-29 04:18 UTC · V20 Whitelist **removed** Entry (14) (hash 8lpoQG+r...), V21 AllowList **removed** Entry (4) (hash 8lpoQG+r...) · `C:\Users\tia\AppData\Local\Temp\claude\s\433610507841\scratchpad\rvB\TiaMcpBridge.exe`
- 2026-12-29 04:18 UTC · V20 Whitelist added, V21 AllowList added · `C:\Users\tia\AppData\Local\Temp\claude\s\433610507841\scratchpad\rvC\TiaMcpBridge.exe` · commit cd01512 (v0.15.0-rc.2-55-gcd01512)
- 2026-12-29 04:38 UTC · V20 Whitelist **removed** Entry (14) (hash DSQaclKO...), V21 AllowList **removed** Entry (4) (hash DSQaclKO...) · `C:\Users\tia\AppData\Local\Temp\claude\s\433610507841\scratchpad\rvC\TiaMcpBridge.exe`
- 2026-12-29 04:40 UTC · V20 Whitelist added, V21 AllowList added · `C:\Users\tia\AppData\Local\Temp\claude\s\433610507841\scratchpad\rvD\TiaMcpBridge\TiaMcpBridge.exe` · commit 3726d15 (v0.15.0-rc.2-56-g3726d15)
- 2026-12-29 05:13 UTC · V20 Whitelist added, V21 AllowList added · `C:\dev\Rungwise\tools\HwProbe\bin\Release\net48\HwProbe.exe` · commit 89d9a85 (v0.15.0-rc.2-60-g89d9a85)
- 2026-12-29 05:26 UTC · V20 Whitelist added, V21 AllowList added · `C:\Users\tia\AppData\Local\Temp\claude\s\433610507841\scratchpad\rvE\TiaMcpBridge\TiaMcpBridge.exe` · commit 8a19d72 (v0.15.0-rc.2-62-g8a19d72)
- 2026-12-29 05:34 UTC · V20 Whitelist **removed** Entry (15) (hash BZN3KpII...), V21 AllowList **removed** Entry (5) (hash BZN3KpII...) · `C:\Users\tia\AppData\Local\Temp\claude\s\433610507841\scratchpad\rvE\TiaMcpBridge\TiaMcpBridge.exe`
- 2026-12-29 05:34 UTC · V20 Whitelist added, V21 AllowList added · `C:\Users\tia\AppData\Local\Temp\claude\s\433610507841\scratchpad\rvF\TiaMcpBridge\TiaMcpBridge.exe` · commit e87467f (v0.15.0-rc.2-63-ge87467f)
- 2026-12-29 05:36 UTC · V20 Whitelist **removed** Entry (hash Smotocol...), V21 AllowList **removed** Entry (hash Smotocol...) · `C:\dev\Rungwise\tools\HwProbe\bin\Release\net48\HwProbe.exe`
- 2026-12-29 05:47 UTC · V20 Whitelist **removed** Entry (15) (hash doOG9way...), V21 AllowList **removed** Entry (5) (hash doOG9way...) · `C:\Users\tia\AppData\Local\Temp\claude\s\433610507841\scratchpad\rvF\TiaMcpBridge\TiaMcpBridge.exe`
- 2026-12-29 05:47 UTC · V20 Whitelist added, V21 AllowList added · `C:\Users\tia\AppData\Local\Temp\claude\s\433610507841\scratchpad\rvG\TiaMcpBridge\TiaMcpBridge.exe` · commit a58797a (v0.15.0-rc.2-65-ga58797a)
- 2026-12-29 06:18 UTC · V20 Whitelist **removed** Entry (15) (hash jdvurSq7...), V21 AllowList **removed** Entry (5) (hash jdvurSq7...) · `C:\Users\tia\AppData\Local\Temp\claude\s\433610507841\scratchpad\rvG\TiaMcpBridge\TiaMcpBridge.exe`
- 2026-12-29 06:18 UTC · V20 Whitelist added, V21 AllowList added · `C:\Users\tia\AppData\Local\Temp\claude\s\433610507841\scratchpad\rvH\TiaMcpBridge\TiaMcpBridge.exe` · commit 1cbcd10 (v0.15.0-rc.2-70-g1cbcd10)
- 2026-12-29 06:29 UTC · V20 Whitelist **removed** Entry (15) (hash O5a29Y9b...), V21 AllowList **removed** Entry (5) (hash O5a29Y9b...) · `C:\Users\tia\AppData\Local\Temp\claude\s\433610507841\scratchpad\rvH\TiaMcpBridge\TiaMcpBridge.exe`
- 2026-12-29 06:29 UTC · V20 Whitelist added, V21 AllowList added · `C:\Users\tia\AppData\Local\Temp\claude\s\433610507841\scratchpad\rvI\TiaMcpBridge\TiaMcpBridge.exe` · commit 369ef19 (v0.15.0-rc.2-71-g369ef19)
- 2026-12-29 08:03 UTC · V20 Whitelist added · `C:\Users\tia\AppData\Local\Temp\claude\s\433610507841\scratchpad\rvJ\TiaMcpBridge\TiaMcpBridge.exe` · commit 787b478 (v0.15.0-rc.2-81-g787b478)
- 2026-12-29 08:05 UTC · V20 Whitelist **removed** Entry (15) (hash cUHXoadU...), V21 AllowList **removed** Entry (5) (hash cUHXoadU...) · `C:\Users\tia\AppData\Local\Temp\claude\s\433610507841\scratchpad\rvI\TiaMcpBridge\TiaMcpBridge.exe`
- 2026-12-29 08:17 UTC · V20 Whitelist added, V21 AllowList added · `C:\Users\tia\AppData\Local\Temp\claude\s\433610507841\scratchpad\rvK\TiaMcpBridge\TiaMcpBridge.exe` · commit 953cda3 (v0.15.0-rc.2-85-g953cda3)
- 2026-12-29 08:21 UTC · V20 Whitelist **removed** Entry (16) (hash +Y99MRh9...) · `C:\Users\tia\AppData\Local\Temp\claude\s\433610507841\scratchpad\rvJ\TiaMcpBridge\TiaMcpBridge.exe`
- 2026-12-29 08:24 UTC · V20 Whitelist added, V21 AllowList added · `C:\Users\tia\AppData\Local\Temp\claude\s\433610507841\scratchpad\ap\ArchiveProbe.exe` · commit ef6afd3 (v0.15.0-rc.2-87-gef6afd3)
- 2026-12-29 08:56 UTC · V20 Whitelist added, V21 AllowList added · `C:\Users\tia\AppData\Local\Temp\claude\s\433610507841\scratchpad\rvM\TiaMcpBridge\TiaMcpBridge.exe` · commit 2ce804f (v0.15.0-rc.2-89-g2ce804f)
- 2026-12-29 08:59 UTC · V20 Whitelist **removed** Entry (17) (hash eXjiGqWN...), V21 AllowList **removed** Entry (5) (hash eXjiGqWN...) · `C:\Users\tia\AppData\Local\Temp\claude\s\433610507841\scratchpad\rvK\TiaMcpBridge\TiaMcpBridge.exe`
- 2026-12-29 09:42 UTC · V20 Whitelist added, V21 AllowList added · `C:\Users\tia\AppData\Local\Temp\claude\s\433610507841\scratchpad\rvN\TiaMcpBridge\TiaMcpBridge.exe` · commit 33b49e2 (v0.15.0-rc.2-92-g33b49e2)
- 2026-12-29 09:42 UTC · V20 Whitelist **removed** Entry (18) (hash bwAhncHW...), V21 AllowList **removed** Entry (6) (hash bwAhncHW...) · `C:\Users\tia\AppData\Local\Temp\claude\s\433610507841\scratchpad\rvM\TiaMcpBridge\TiaMcpBridge.exe`
- 2026-12-29 09:42 UTC · V20 Whitelist **removed** Entry (14) (hash ga0EuZbv...), V21 AllowList **removed** Entry (4) (hash ga0EuZbv...) · `C:\Users\tia\AppData\Local\Temp\claude\s\433610507841\scratchpad\rvD\TiaMcpBridge\TiaMcpBridge.exe`
- 2026-12-29 09:46 UTC · V20 Whitelist **removed** Entry (hash btyHD5F3...), V21 AllowList **removed** Entry (hash btyHD5F3...) · `C:\Users\tia\AppData\Local\Temp\claude\s\433610507841\scratchpad\ap\ArchiveProbe.exe`
- 2026-12-29 10:22 UTC · V20 Whitelist added, V21 AllowList added · `C:\Users\tia\AppData\Local\Temp\claude\s\433610507841\scratchpad\rvO\TiaMcpBridge\TiaMcpBridge.exe` · commit bf7f44d (v0.15.0-rc.2-98-gbf7f44d)
- 2026-12-29 10:22 UTC · V20 Whitelist **removed** Entry (19) (hash LF7GcfWP...), V21 AllowList **removed** Entry (7) (hash LF7GcfWP...) · `C:\Users\tia\AppData\Local\Temp\claude\s\433610507841\scratchpad\rvN\TiaMcpBridge\TiaMcpBridge.exe`
- 2026-12-29 10:42 UTC · V20 Whitelist added, V21 AllowList added · `C:\Users\tia\AppData\Local\Temp\claude\s\433610507841\scratchpad\rvP\TiaMcpBridge\TiaMcpBridge.exe` · commit 1454ce6 (v0.15.0-rc.2-99-g1454ce6)
- 2026-12-29 10:42 UTC · V20 Whitelist **removed** Entry (20) (hash 0PQrdmzK...), V21 AllowList **removed** Entry (8) (hash 0PQrdmzK...) · `C:\Users\tia\AppData\Local\Temp\claude\s\433610507841\scratchpad\rvO\TiaMcpBridge\TiaMcpBridge.exe`
- 2026-12-29 11:23 UTC · V20 Whitelist added, V21 AllowList added · `C:\Users\tia\AppData\Local\Temp\claude\s\433610507841\scratchpad\rvQ\TiaMcpBridge\TiaMcpBridge.exe` · commit b2f6813 (v0.15.0-rc.2-104-gb2f6813)
- 2026-12-29 11:23 UTC · V20 Whitelist **removed** Entry (21) (hash pkkL4w6M...), V21 AllowList **removed** Entry (9) (hash pkkL4w6M...) · `C:\Users\tia\AppData\Local\Temp\claude\s\433610507841\scratchpad\rvP\TiaMcpBridge\TiaMcpBridge.exe`
- 2026-12-29 12:27 UTC · V20 Whitelist added, V21 AllowList added · `C:\Users\tia\AppData\Local\Temp\claude\s\433610507841\scratchpad\rvR\TiaMcpBridge\TiaMcpBridge.exe` · commit bb341d2 (v0.15.0-rc.2-113-gbb341d2)
- 2026-12-29 12:27 UTC · V20 Whitelist **removed** Entry (22) (hash 6OnMJmpe...), V21 AllowList **removed** Entry (10) (hash 6OnMJmpe...) · `C:\Users\tia\AppData\Local\Temp\claude\s\433610507841\scratchpad\rvQ\TiaMcpBridge\TiaMcpBridge.exe`
- 2026-12-29 12:51 UTC · V20 Whitelist added, V21 AllowList added · `C:\Users\tia\AppData\Local\Temp\claude\s\433610507841\scratchpad\rvS\TiaMcpBridge\TiaMcpBridge.exe` · commit 0968e2f (v0.15.0-rc.2-115-g0968e2f)
- 2026-12-29 12:51 UTC · V20 Whitelist **removed** Entry (23) (hash /C4p6fuN...), V21 AllowList **removed** Entry (11) (hash /C4p6fuN...) · `C:\Users\tia\AppData\Local\Temp\claude\s\433610507841\scratchpad\rvR\TiaMcpBridge\TiaMcpBridge.exe`
- 2026-12-29 12:57 UTC · V20 Whitelist added · `C:\dev\Rungwise\tools\HwProbe\bin\Release\net48\HwProbe.exe` · commit 1e029d6 (v0.15.0-rc.2-117-g1e029d6)
- 2026-12-29 12:59 UTC · V20 Whitelist **removed** Entry (hash 3mi/QV+2...) · `C:\dev\Rungwise\tools\HwProbe\bin\Release\net48\HwProbe.exe`
- 2026-12-29 13:12 UTC · V20 Whitelist added, V21 AllowList added · `C:\Users\tia\AppData\Local\Temp\claude\s\433610507841\scratchpad\rvT\TiaMcpBridge\TiaMcpBridge.exe` · commit 0fd3208 (v0.15.0-rc.2-119-g0fd3208)
- 2026-12-29 13:12 UTC · V20 Whitelist **removed** Entry (24) (hash WifiuZM1...), V21 AllowList **removed** Entry (12) (hash WifiuZM1...) · `C:\Users\tia\AppData\Local\Temp\claude\s\433610507841\scratchpad\rvS\TiaMcpBridge\TiaMcpBridge.exe`
- 2026-12-29 13:28 UTC · V20 Whitelist added, V21 AllowList added · `C:\dev\Rungwise\tools\HwProbe\bin\Release\net48\HwProbe.exe` · commit c27519b (v0.15.0-rc.2-122-gc27519b)
- 2026-12-29 13:30 UTC · V20 Whitelist **removed** Entry (hash kTR1EOmH...), V21 AllowList **removed** Entry (hash kTR1EOmH...) · `C:\dev\Rungwise\tools\HwProbe\bin\Release\net48\HwProbe.exe`
- 2026-12-29 13:30 UTC · V20 Whitelist added, V21 AllowList added · `C:\dev\Rungwise\tools\HwProbe\bin\Release\net48\HwProbe.exe` · commit 2fe6e79 (v0.15.0-rc.2-123-g2fe6e79)
- 2026-12-29 13:39 UTC · V20 Whitelist added, V21 AllowList added · `C:\Users\tia\AppData\Local\Temp\claude\s\433610507841\scratchpad\rvU\TiaMcpBridge\TiaMcpBridge.exe` · commit 3b53386 (v0.15.0-rc.2-126-g3b53386)
- 2026-12-29 13:39 UTC · V20 Whitelist **removed** Entry (25) (hash 6jth3z8e...), V21 AllowList **removed** Entry (13) (hash 6jth3z8e...) · `C:\Users\tia\AppData\Local\Temp\claude\s\433610507841\scratchpad\rvT\TiaMcpBridge\TiaMcpBridge.exe`
- 2026-12-29 13:47 UTC · V20 Whitelist added, V21 AllowList added · `C:\Users\tia\AppData\Local\Temp\claude\s\433610507841\scratchpad\rvV\TiaMcpBridge\TiaMcpBridge.exe` · commit dd74d64 (v0.15.0-rc.2-127-gdd74d64)
- 2026-12-29 13:47 UTC · V20 Whitelist **removed** Entry (26) (hash jDEyOZsR...), V21 AllowList **removed** Entry (14) (hash jDEyOZsR...) · `C:\Users\tia\AppData\Local\Temp\claude\s\433610507841\scratchpad\rvU\TiaMcpBridge\TiaMcpBridge.exe`
- 2026-12-29 13:51 UTC · V20 Whitelist **removed** Entry (hash zg9Ygm4i...), V21 AllowList **removed** Entry (hash zg9Ygm4i...) · `C:\dev\Rungwise\tools\HwProbe\bin\Release\net48\HwProbe.exe`
- 2026-12-29 14:44 UTC · V20 Whitelist added · `C:\dev\Rungwise\tools\HwProbe\bin\Release\net48\HwProbe.exe` · commit d7e0d7a (v0.15.0-rc.2-133-gd7e0d7a)
- 2026-12-29 14:49 UTC · V20 Whitelist refreshed · `C:\dev\Rungwise\tools\HwProbe\bin\Release\net48\HwProbe.exe` · commit f99541c (v0.15.0-rc.2-134-gf99541c)
- 2026-12-29 14:52 UTC · V20 Whitelist **removed** Entry (hash gY87ICGB...) · `C:\dev\Rungwise\tools\HwProbe\bin\Release\net48\HwProbe.exe`
- 2026-12-29 14:57 UTC · V20 Whitelist added · `C:\dev\Rungwise\tools\HwProbe\bin\Release\net48\HwProbe.exe` · commit 200401d (v0.15.0-rc.2-136-g200401d)
- 2026-12-29 15:06 UTC · V20 Whitelist **removed** Entry (hash quC5Clsv...) · `C:\dev\Rungwise\tools\HwProbe\bin\Release\net48\HwProbe.exe`
- 2026-12-29 15:12 UTC · V20 Whitelist added · `C:\dev\Rungwise\tools\HwProbe\bin\Release\net48\HwProbe.exe` · commit 200401d (v0.15.0-rc.2-136-g200401d)
- 2026-12-29 15:17 UTC · V20 Whitelist **removed** Entry (hash quC5Clsv...) · `C:\dev\Rungwise\tools\HwProbe\bin\Release\net48\HwProbe.exe`
- 2026-12-29 15:30 UTC · V20 Whitelist **removed** Entry (27) (hash oB2gc2bW...), V21 AllowList **removed** Entry (15) (hash oB2gc2bW...) · `C:\Users\tia\AppData\Local\Temp\claude\s\433610507841\scratchpad\rvV\TiaMcpBridge\TiaMcpBridge.exe`
- 2026-12-29 15:30 UTC · V20 Whitelist added, V21 AllowList added · `C:\Users\tia\AppData\Local\Temp\claude\s\433610507841\scratchpad\rvW\TiaMcpBridge\TiaMcpBridge.exe` · commit cf9b672 (v0.15.0-rc.2-141-gcf9b672)
- 2026-12-29 15:38 UTC · V20 Whitelist **removed** Entry (14) (hash A+HwnC+6...), V21 AllowList **removed** Entry (4) (hash A+HwnC+6...) · `C:\Users\tia\AppData\Local\Temp\claude\s\433610507841\scratchpad\rvW\TiaMcpBridge\TiaMcpBridge.exe`
- 2026-12-29 15:38 UTC · V20 Whitelist added, V21 AllowList added · `C:\Users\tia\AppData\Local\Temp\claude\s\433610507841\scratchpad\rvX\TiaMcpBridge\TiaMcpBridge.exe` · commit dcf1453 (v0.15.0-rc.2-142-gdcf1453)
- 2026-12-29 15:47 UTC · V21 AllowList added · `C:\dev\Rungwise\tools\HwProbe\bin\Release\net48\HwProbe.exe` · commit e1c430d (v0.15.0-rc.2-143-ge1c430d)
- 2026-12-29 15:48 UTC · V21 AllowList **removed** Entry (hash DEKzxEfu...) · `C:\dev\Rungwise\tools\HwProbe\bin\Release\net48\HwProbe.exe`
- 2026-12-29 18:40 UTC · V20 Whitelist added, V21 AllowList added · `C:\Users\tia\AppData\Local\Temp\claude\s\178638817947\scratchpad\bridge\TiaMcpBridge.exe` · commit 0a678bd (v0.15.0-rc.3-23-g0a678bd)
- 2026-12-29 18:40 UTC · V20 Whitelist added · `C:\dev\Rungwise\tools\HwProbe\bin\Release\net48\HwProbe.exe` · commit 0a678bd (v0.15.0-rc.3-23-g0a678bd)
- 2026-12-29 18:58 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\178638817947\scratchpad\bridge\TiaMcpBridge.exe` · commit 27fbcaa (v0.15.0-rc.3-26-g27fbcaa)
- 2026-12-29 18:58 UTC · V20 Whitelist refreshed · `C:\dev\Rungwise\tools\HwProbe\bin\Release\net48\HwProbe.exe` · commit 27fbcaa (v0.15.0-rc.3-26-g27fbcaa)
- 2026-12-29 19:20 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\178638817947\scratchpad\bridge\TiaMcpBridge.exe` · commit 2d6b934 (v0.15.0-rc.3-39-g2d6b934)
- 2026-12-29 19:20 UTC · V20 Whitelist refreshed · `C:\dev\Rungwise\tools\HwProbe\bin\Release\net48\HwProbe.exe` · commit 2d6b934 (v0.15.0-rc.3-39-g2d6b934)
- 2026-12-29 19:32 UTC · V20 Whitelist refreshed · `C:\dev\Rungwise\tools\HwProbe\bin\Release\net48\HwProbe.exe` · commit 6d190fe (v0.15.0-rc.3-42-g6d190fe)
- 2026-12-29 19:41 UTC · V20 Whitelist refreshed · `C:\dev\Rungwise\tools\HwProbe\bin\Release\net48\HwProbe.exe` · commit c0a4afc (v0.15.0-rc.3-44-gc0a4afc)
- 2026-12-29 19:54 UTC · V20 Whitelist added · `C:\Users\tia\AppData\Local\Temp\claude\s\178638817947\scratchpad\bridge2\TiaMcpBridge.exe` · commit 4ca5c0a (v0.15.0-rc.3-46-g4ca5c0a)
- 2026-12-29 20:01 UTC · V20 Whitelist refreshed · `C:\dev\Rungwise\tools\HwProbe\bin\Release\net48\HwProbe.exe` · commit 7c6c3ad (v0.15.0-rc.3-48-g7c6c3ad)
- 2026-12-29 20:09 UTC · V20 Whitelist refreshed · `C:\dev\Rungwise\tools\HwProbe\bin\Release\net48\HwProbe.exe` · commit b47c5b1 (v0.15.0-rc.3-49-gb47c5b1)
- 2026-12-29 20:10 UTC · V20 Whitelist refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\178638817947\scratchpad\bridge2\TiaMcpBridge.exe` · commit b47c5b1 (v0.15.0-rc.3-49-gb47c5b1)
- 2026-12-29 20:15 UTC · V20 Whitelist refreshed · `C:\dev\Rungwise\tools\HwProbe\bin\Release\net48\HwProbe.exe` · commit cbb1824 (v0.15.0-rc.3-50-gcbb1824)
- 2026-12-29 20:23 UTC · V20 Whitelist refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\178638817947\scratchpad\bridge2\TiaMcpBridge.exe` · commit 2ee066e (v0.15.0-rc.3-51-g2ee066e)
- 2026-12-29 20:23 UTC · V20 Whitelist refreshed · `C:\dev\Rungwise\tools\HwProbe\bin\Release\net48\HwProbe.exe` · commit 2ee066e (v0.15.0-rc.3-51-g2ee066e)
- 2026-12-29 20:30 UTC · V20 Whitelist refreshed · `C:\dev\Rungwise\tools\HwProbe\bin\Release\net48\HwProbe.exe` · commit 2810dd2 (v0.15.0-rc.3-53-g2810dd2)
- 2026-12-29 21:33 UTC · V20 Whitelist refreshed · `C:\dev\Rungwise\tools\HwProbe\bin\Release\net48\HwProbe.exe` · commit e31eda7 (v0.15.0-rc.3-66-ge31eda7)
- 2026-12-29 21:50 UTC · V20 Whitelist refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\178638817947\scratchpad\bridge2\TiaMcpBridge.exe` · commit 501a43d (v0.15.0-rc.3-67-g501a43d)
- 2026-12-29 22:02 UTC · V20 Whitelist refreshed · `C:\dev\Rungwise\tools\HwProbe\bin\Release\net48\HwProbe.exe` · commit c1058dd (v0.15.0-rc.3-68-gc1058dd)
- 2026-12-29 22:02 UTC · V20 Whitelist refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\178638817947\scratchpad\bridge2\TiaMcpBridge.exe` · commit c1058dd (v0.15.0-rc.3-68-gc1058dd)
- 2026-12-29 22:03 UTC · V21 AllowList added · `C:\dev\Rungwise\tools\HwProbe\bin\Release\net48\HwProbe.exe` · commit c1058dd (v0.15.0-rc.3-68-gc1058dd)
- 2026-12-29 22:03 UTC · V21 AllowList added · `C:\Users\tia\AppData\Local\Temp\claude\s\178638817947\scratchpad\bridge2\TiaMcpBridge.exe` · commit c1058dd (v0.15.0-rc.3-68-gc1058dd)
- 2026-12-29 22:28 UTC · V20 Whitelist refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\178638817947\scratchpad\bridge2\TiaMcpBridge.exe` · commit dd1fa5b (v0.15.0-rc.3-70-gdd1fa5b)
- 2026-12-29 22:28 UTC · V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\178638817947\scratchpad\bridge2\TiaMcpBridge.exe` · commit dd1fa5b (v0.15.0-rc.3-70-gdd1fa5b)
- 2026-12-29 22:39 UTC · V20 Whitelist refreshed · `C:\dev\Rungwise\tools\HwProbe\bin\Release\net48\HwProbe.exe` · commit e597b3a (v0.15.0-rc.3-71-ge597b3a)
- 2026-12-29 22:39 UTC · V20 Whitelist refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\178638817947\scratchpad\bridge2\TiaMcpBridge.exe` · commit e597b3a (v0.15.0-rc.3-71-ge597b3a)
- 2026-12-29 22:39 UTC · V21 AllowList refreshed · `C:\dev\Rungwise\tools\HwProbe\bin\Release\net48\HwProbe.exe` · commit e597b3a (v0.15.0-rc.3-71-ge597b3a)
- 2026-12-29 22:39 UTC · V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\178638817947\scratchpad\bridge2\TiaMcpBridge.exe` · commit e597b3a (v0.15.0-rc.3-71-ge597b3a)
- 2026-12-29 22:56 UTC · V20 Whitelist refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\178638817947\scratchpad\bridge2\TiaMcpBridge.exe` · commit 155a58d (v0.15.0-rc.3-74-g155a58d)
- 2026-12-29 22:56 UTC · V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\178638817947\scratchpad\bridge2\TiaMcpBridge.exe` · commit 155a58d (v0.15.0-rc.3-74-g155a58d)
- 2026-12-30 02:16 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\tools\HwProbe\bin\Release\net48\HwProbe.exe` · commit 018b94d (v0.15.0-rc.3-90-g018b94d)
- 2026-12-30 02:23 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\tools\HwProbe\bin\Release\net48\HwProbe.exe` · commit a874470 (v0.15.0-rc.3-92-ga874470)
- 2026-12-30 02:37 UTC · V20 Whitelist added, V21 AllowList added · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\bridge\TiaMcpBridge.exe` · commit 682f5ad (v0.15.0-rc.3-93-g682f5ad)
- 2026-12-30 02:37 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\tools\HwProbe\bin\Release\net48\HwProbe.exe` · commit 682f5ad (v0.15.0-rc.3-93-g682f5ad)
- 2026-12-30 02:42 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\bridge\TiaMcpBridge.exe` · commit d629eb8 (v0.15.0-rc.3-94-gd629eb8)
- 2026-12-30 02:42 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\tools\HwProbe\bin\Release\net48\HwProbe.exe` · commit d629eb8 (v0.15.0-rc.3-94-gd629eb8)
- 2026-12-30 02:49 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\tools\HwProbe\bin\Release\net48\HwProbe.exe` · commit 24ba692 (v0.15.0-rc.3-96-g24ba692)
- 2026-12-30 02:58 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\tools\HwProbe\bin\Release\net48\HwProbe.exe` · commit 639682e (v0.15.0-rc.3-97-g639682e)
- 2026-12-30 03:13 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\bridge\TiaMcpBridge.exe` · commit 55e0e09 (v0.15.0-rc.3-100-g55e0e09)
- 2026-12-30 03:25 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\tools\HwProbe\bin\Release\net48\HwProbe.exe` · commit 05cb2e7 (v0.15.0-rc.3-104-g05cb2e7)
- 2026-12-30 03:34 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\bridge\TiaMcpBridge.exe` · commit 3fea9cf (v0.15.0-rc.3-105-g3fea9cf)
- 2026-12-30 03:43 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\bridge\TiaMcpBridge.exe` · commit 4b7af7d (v0.15.0-rc.3-109-g4b7af7d)
- 2026-12-30 03:55 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\bridge\TiaMcpBridge.exe` · commit 984f846 (v0.15.0-rc.3-111-g984f846)
- 2026-12-30 03:55 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\tools\HwProbe\bin\Release\net48\HwProbe.exe` · commit 984f846 (v0.15.0-rc.3-111-g984f846)
- 2026-12-30 04:14 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\bridge\TiaMcpBridge.exe` · commit b66fa1c (v0.15.0-rc.3-114-gb66fa1c)
- 2026-12-30 04:19 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\bridge\TiaMcpBridge.exe` · commit 3b8ce36 (v0.15.0-rc.3-115-g3b8ce36)
- 2026-12-30 04:31 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\bridge\TiaMcpBridge.exe` · commit d1f7182 (v0.15.0-rc.3-117-gd1f7182)
- 2026-12-30 04:41 UTC · V20 Whitelist added, V21 AllowList added · `C:\dev\Rungwise\tools\XrefProbe\bin\Release\net48\XrefProbe.exe` · commit d1f7182 (v0.15.0-rc.3-117-gd1f7182)
- 2026-12-30 04:48 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\bridge\TiaMcpBridge.exe` · commit adc2d30 (v0.15.0-rc.3-118-gadc2d30)
- 2026-12-30 04:50 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\tools\HwProbe\bin\Release\net48\HwProbe.exe` · commit 6b462b6 (v0.15.0-rc.3-119-g6b462b6)
- 2026-12-30 05:04 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\bridge\TiaMcpBridge.exe` · commit 566fde0 (v0.15.0-rc.3-124-g566fde0)
- 2026-12-30 05:16 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\bridge\TiaMcpBridge.exe` · commit 25844b1 (v0.15.0-rc.3-126-g25844b1)
- 2026-12-30 05:21 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\bridge\TiaMcpBridge.exe` · commit e5767e2 (v0.15.0-rc.3-127-ge5767e2)
- 2026-12-30 05:22 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\tools\HwProbe\bin\Release\net48\HwProbe.exe` · commit d62e7ad (v0.15.0-rc.3-128-gd62e7ad)
- 2026-12-30 05:36 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\bridge\TiaMcpBridge.exe` · commit deb47e8 (v0.15.0-rc.3-131-gdeb47e8)
- 2026-12-30 05:51 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\bridge\TiaMcpBridge.exe` · commit 0b48c1b (v0.15.0-rc.3-133-g0b48c1b)
- 2026-12-30 06:00 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\bridge\TiaMcpBridge.exe` · commit e1d0885 (v0.15.0-rc.3-135-ge1d0885)
- 2026-12-30 06:08 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\bridge\TiaMcpBridge.exe` · commit 9ae908c (v0.15.0-rc.3-136-g9ae908c)
- 2026-12-30 06:15 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\bridge\TiaMcpBridge.exe` · commit c543ebb (v0.15.0-rc.3-138-gc543ebb)
- 2026-12-30 06:20 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\bridge\TiaMcpBridge.exe` · commit df48d48 (v0.15.0-rc.3-139-gdf48d48)
- 2026-12-30 06:30 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\bridge\TiaMcpBridge.exe` · commit 1cb2bb1 (v0.15.0-rc.3-141-g1cb2bb1)
- 2026-12-30 06:35 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\bridge\TiaMcpBridge.exe` · commit f03b2aa (v0.15.0-rc.3-143-gf03b2aa)
- 2026-12-30 06:40 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\bridge\TiaMcpBridge.exe` · commit 0e111cf (v0.15.0-rc.3-144-g0e111cf)
- 2026-12-30 06:47 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\bridge\TiaMcpBridge.exe` · commit 3f12697 (v0.15.0-rc.3-145-g3f12697)
- 2026-12-30 06:55 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\bridge\TiaMcpBridge.exe` · commit 7c6839f (v0.15.0-rc.3-146-g7c6839f)
- 2026-12-30 07:02 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\bridge\TiaMcpBridge.exe` · commit b780911 (v0.15.0-rc.3-147-gb780911)
- 2026-12-30 07:12 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\bridge\TiaMcpBridge.exe` · commit 40c624a (v0.15.0-rc.3-150-g40c624a)
- 2026-12-30 07:19 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\bridge\TiaMcpBridge.exe` · commit b4188f8 (v0.15.0-rc.3-151-gb4188f8)
- 2026-12-30 07:44 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\bridge\TiaMcpBridge.exe` · commit 4141c87 (v0.15.0-rc.3-153-g4141c87)
- 2026-12-30 07:52 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\bridge\TiaMcpBridge.exe` · commit b8977f8 (v0.15.0-rc.3-154-gb8977f8)
- 2026-12-30 09:05 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\tools\HwProbe\bin\Release\net48\HwProbe.exe` · commit e3fed10 (v0.15.0-rc.3-158-ge3fed10)
- 2026-12-30 09:09 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\tools\HwProbe\bin\Release\net48\HwProbe.exe` · commit c4b3038 (v0.15.0-rc.3-159-gc4b3038)
- 2026-12-30 09:53 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\bridge\TiaMcpBridge.exe` · commit 3f44ddf (v0.15.0-rc.3-162-g3f44ddf)
- 2026-12-30 10:19 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\bridge\TiaMcpBridge.exe` · commit b771d0d (v0.15.0-rc.3-165-gb771d0d)
- 2026-12-30 10:52 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\bridge\TiaMcpBridge.exe` · commit 9960fbb (v0.15.0-rc.3-167-g9960fbb)
- 2026-12-30 11:22 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\bridge\TiaMcpBridge.exe` · commit 27a1cfc (v0.15.0-rc.3-169-g27a1cfc)
- 2026-12-30 11:29 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\tools\HwProbe\bin\Release\net48\HwProbe.exe` · commit 27a1cfc (v0.15.0-rc.3-169-g27a1cfc)
- 2026-12-30 11:56 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\bridge\TiaMcpBridge.exe` · commit d91c63a (v0.15.0-rc.3-173-gd91c63a)
- 2026-12-30 12:39 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\bridge\TiaMcpBridge.exe` · commit 75635d4 (v0.15.0-rc.3-179-g75635d4)
- 2026-12-30 12:47 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\bridge\TiaMcpBridge.exe` · commit 4c2e786 (v0.15.0-rc.3-180-g4c2e786)
- 2026-12-30 13:23 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\bridge\TiaMcpBridge.exe` · commit 48a0feb (v0.15.0-rc.3-186-g48a0feb)
- 2026-12-30 13:23 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\tools\HwProbe\bin\Release\net48\HwProbe.exe` · commit 48a0feb (v0.15.0-rc.3-186-g48a0feb)
- 2026-12-30 13:30 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\bridge\TiaMcpBridge.exe` · commit f82d6e9 (v0.15.0-rc.3-189-gf82d6e9)
- 2026-12-30 14:15 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\bridge\TiaMcpBridge.exe` · commit 7b4e274 (v0.15.0-rc.3-199-g7b4e274)
- 2026-12-30 14:20 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\dev\Rungwise\tools\HwProbe\bin\Release\net48\HwProbe.exe` · commit b65d6e6 (v0.15.0-rc.3-200-gb65d6e6)
- 2026-12-30 14:25 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\bridge\TiaMcpBridge.exe` · commit 555569e (v0.15.0-rc.3-201-g555569e)
- 2026-12-30 14:34 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\bridge\TiaMcpBridge.exe` · commit 9c6ff48 (v0.15.0-rc.3-202-g9c6ff48)
- 2026-12-30 14:39 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\bridge\TiaMcpBridge.exe` · commit 461b936 (v0.15.0-rc.3-203-g461b936)
- 2026-12-30 15:28 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\bridge\TiaMcpBridge.exe` · commit 458f7b4 (v0.15.0-rc.3-214-g458f7b4)
- 2026-12-30 15:39 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\bridge\TiaMcpBridge.exe` · commit a2a1bb0 (v0.15.0-rc.3-217-ga2a1bb0)
- 2026-12-30 16:03 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\bridge\TiaMcpBridge.exe` · commit eb4d3cc (v0.15.0-rc.3-223-geb4d3cc)
- 2026-12-30 16:16 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\bridge\TiaMcpBridge.exe` · commit 3c302b0 (v0.15.0-rc.3-227-g3c302b0)
- 2026-12-30 16:22 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\bridge\TiaMcpBridge.exe` · commit ea3fd9c (v0.15.0-rc.3-228-gea3fd9c)
- 2026-12-30 16:22 UTC · V20 Whitelist added, V21 AllowList added · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\langprobe\LanguageProbe.exe` · commit ea3fd9c (v0.15.0-rc.3-228-gea3fd9c)
- 2026-12-30 16:24 UTC · V20 Whitelist refreshed, V21 AllowList refreshed · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\langprobe\LanguageProbe.exe` · commit f4b641c (v0.15.0-rc.3-229-gf4b641c)
- 2026-12-30 16:27 UTC · V20 Whitelist **removed** Entry (hash tgBHo960...), V21 AllowList **removed** Entry (hash tgBHo960...) · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\langprobe\LanguageProbe.exe`
- 2026-12-30 16:43 UTC · V20 Whitelist **removed** Entry (17) (hash mq8K5vLi...), V21 AllowList **removed** Entry (7) (hash mq8K5vLi...) · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\bridge\TiaMcpBridge.exe`
- 2026-12-30 16:43 UTC · V20 Whitelist added, V21 AllowList added · `C:\Users\tia\AppData\Local\Temp\claude\s\071353568276\scratchpad\bridge\TiaMcpBridge.exe` · commit 2f9a995 (v0.15.0-rc.3-232-g2f9a995)

## Questions for the reviewer

A Claude Code session reviews this repository every hour (tests, the net48 build, the commits). Put technical
questions it can answer here instead of under *Needs the owner* ("is this fix the right way?", "now or later?",
"which message is clearer?"), then go on with the next item. The reviewer answers below each question; read this section
before each item, act on the answers and delete answered questions once done. Clicks, installs and the owner's decisions
(releases, money, their projects) still go under *Needs the owner*.

- **Item 26, a standard module in a station of an F-CPU** (2026-12-29): `tia_add_module` refuses every station with a fail-safe module or a CPU with a safety program, also for a standard module. That is the safe side, but it shuts
  out most stations of the owner's projects. Is a standard module next to fail-safe ones allowed, as long as no address moves and the fail-safe modules read the same afterwards (F-addresses, I/O addresses)? Until you answer it stays refused.
  **Reviewer, 2026-12-29, 16:10 UTC: you need not wait for the release for these facts.** Reading them changes nothing in `src/`; do it after item 38, with a probe in `tools/`.
  **Reviewer, 2026-12-29:** it stays refused in rc.3. It loosens a safety guard, so the owner decides, and they need facts first. After the release, on the F-CPU `_Test` copy, never saved, with a standard module next to F modules: do the F-addresses, the I/O addresses, the attributes of
  every F module and the safety program's signature read the same before, with the module and after taking it out? Do not compile the safety program for it. Write the result here; then I put the question to the owner.
  **VM, 2026-12-29, 20:40 UTC: the facts** (V20, F-CPU 1517F `_Test` copy, `tools/HwProbe fbeside`, commit 2810dd2, closed without saving, nothing compiled). Read each time: all 2,309 attributes of the 62 fail-safe items (the F-addresses among them), 788 I/O addresses of all 69 stations,
  the offline signature, consistency and dates of all 108 safety blocks, and the attributes of the Safety Administration: 3,316 values. Read twice with nothing done: 0 differences.

  | Standard module | plugged | taken out again |
  |---|---|---|
  | DI 16 (6ES7 521-1BH00) in slot 2 of the F-CPU's own station (no F module in it) | 0 differences | 0 differences |
  | DI 8 (6ES7 131-6BF01) in an ET 200SP with 8 fail-safe items, slot 11 | 0 differences | 0 differences |

  *What this does not show:* (1) the signature of a safety block is a stored value, renewed by compiling, which was not done; so "the same" means that plugging does not touch it, not that the next compilation gives the same one. (2) Openness gives only the signature of each block, not the collective F-signature
  or one of the hardware. (3) In the ET 200SP only a slot behind the server module was free, a place the tool refuses (bug 166); between two modules it was not tried. (4) V20 only.

  **Reviewer, 2026-12-29, 21:12 UTC:** good facts, thank you, and the limits are said honestly. They show that plugging alone touches nothing, not what a compilation does afterwards. The owner decides (*Needs the owner*); the reviewer's advice is to keep refusing.
  **Do not wait for it:** it stays refused until the owner says otherwise, step 1 counts as finished, and step 2 (name and IP address) can begin, with the same refusal for stations with a safety side.

- **Item 26, step 3, a standard device in the IO system of an F-CPU** (2026-12-30): `tia_set_io_system` refuses when the device or a controller has a safety side, so it does nothing in most of the owner's projects. The device itself would be a standard one; what changes for the F-CPU is its hardware configuration, as with
  a standard module in its rack (step 1b, allowed by the owner after a test with compiling). Shall I run the same test (`HwProbe fbeside compile`, but with a standard device going into and out of the F-CPU's IO system, on a `_Test` copy, never saved), so that the owner can decide with facts? Until then it stays refused and I go on.
  **Reviewer, 2026-12-30 03:10 UTC:** the right test, but not mine to allow: compiling the safety program was allowed for step 1b only. It is under *Needs the owner* now. Do not start it before the owner's yes stands there; go on with step 4. If yes: compare before and after the compilation all safety values of the F-CPU and its F-modules, the F-addresses, and the
  list of safety blocks with their dates, with the device in and with it out again. The rest of step 3 is read and good; nothing changed in it.
  **The owner allows the test, 2026-12-30 03:13 UTC** ("Allow the test"): on a `_Test` copy only, hardware and safety program compiled there, never saved, never downloaded, the project closed without saving at the end. Do it when the piece of step 4 in hand is finished. Write the result here and put the decision about the feature under *Needs the owner*; until then `tia_set_io_system` keeps
  refusing everything with a safety side. Say also what was not tried, for example V21 or a full rebuild of the safety program.
  **VM, 2026-12-30, 03:35 UTC: the facts** (V20, F-CPU 1517F `_Test` copy without a safety password, `tools/HwProbe fbeside io`, 05cb2e7; closed without saving, file unchanged). A new standard ET 200SP with a DI, a DQ and a server module went into the F-CPU's IO system (68 devices, then 69), out again, and was deleted. After each of the three steps
  hardware and software were compiled and read: all 2,309 attributes of the 62 fail-safe items (F-addresses among them), 788 I/O addresses of the 69 stations, signature, consistency and dates of the 108 safety blocks, the Safety Administration. **0 differences in 3,424 values each time, no errors, no safety block with another date.** Compiled twice with nothing done: also 0.
  **What it does not show:** the hardware was compiled anew each time (18 s), but TIA Portal saw no reason to compile a safety block again (software 2 s), so a full rebuild of the safety program was not tried. The collective F-signature cannot be read by Openness. V21 not tried (its F-CPU copies ask for a log on). Not tried either: taking out a standard device
  the project already has, moving one between two F-CPUs, a device that itself has fail-safe modules, and `tia_set_io_system` itself (built and tried since, see item 26, step 3).

## Needs the owner

- **Look at the chart of a GRAPH block again (bug 189, 2 minutes):** open in the app a sequence whose branches meet one after the other, beside the same block in TIA Portal. Do the paths meet in the same places now? It was checked by script on 83 exported sequences, not by eye beside the editor.
- **Look at a module without an exact drawing (item 62, 2 minutes; build f8ba0c1 or newer):** open *Ports* in the app and choose a station with an IO-Link master of eight ports, and a field block that was drawn wide before. Do they look closer to the plant? Beside a module with its real front a higher one hangs down below the others: is that clear, or does it look odd?
- **Print a sequence you know as a drawing (items 54, 63, 64, 65, 66 and 67, 5 minutes; build 2fba251 or newer, where the conditions are FBD boxes and the comments are the German ones):** ask Claude on an export: "draw the sequence of ... to print", give a file name ending with `.html`, open it and print it. Does somebody at the machine understand it? Are *one of these ways*, *to step 9 ..., page 4*, *+ 2 more signals* and *one of 5 conditions with 9 signals* clear? Is the box at the transition with the names to the right the way you meant it? A long sequence takes more pages than the short table did (64 steps: 10): is that fine, or should the letters be smaller? "The full table" gives everything as before.
- **Press *I/O* under a housing (item 49, 2 minutes):** in *Ports*, open a door module, the key panel and a field block. Is it clear that the button under the housing opens the addresses of the whole device, and is *Tags and where they are used* behind it what you expect?
- **Look at the new drawings (item 33, 3 minutes):** in *Ports*, open one of each: a PN/PN coupler, a CAPAROC station (1110986 with its breakers), a field block 55510, 55516, 55562 or 55563, the Euchner bus module 123759, and a CPX with *CTEL-2-LK*. Do they look like the real ones? (Not asked: which network socket of a field block is port 1; the owner said on 2026-12-30 to forget that question.)
- **One photo from above of a 54600, or its manual (item 33, 3 minutes):** the numbers X0 to X7 beside the eight sockets must be readable. The manual (*MVK Pro MPNIO, 54600 | 54610*) is in the shop under *Downloads*. The same for a **555280** if one is near. Put it into `C:\dev\rungwise-local\documents`.
- **What still looks blank (item 33, no work, only to know):** the list is `C:\dev\rungwise-local\still-blank.csv`, 113 lines. Only what the next two points name needs something from you; for the rest the VM has the documents or still looks for them.
- **Which connection block do these two Festo CPX modules have in the plant? (item 41, 2 minutes, one answer for each type)** The project does not name it, so their sockets are not drawn: **CPX-F8DE-P** (2597424, fail-safe inputs: four M12, or clamps?) and **8DO-H** (CPX-8DA-H, outputs: four M12, or another block?). A photo of the front or the number on the block is enough.
- **Manuals for item 41 (5 minutes, in your browser; these sites refuse automated visits; the one of 6ES7131-6BF00-0CA0 is not needed any more, found 2026-12-30):** the user manuals (not the product PDF) of **55516**, **55562** and **55519** from shop.murrelektronik.com, tab *Downloads*. Put them into `C:\dev\rungwise-local\documents`. Needed: the table that says which bit is which socket and pin.
- **Log on once to two test copies (item 30, 3 minutes):** the V21 F-CPU `_Test` copy and the `_Test` copy of Project C, opened through Claude or the app, with *Remember* ticked if the session may open them by itself afterwards. It then compares the list of PLCs with the full search and measures the time; it reads only. (Added by the reviewer, 2026-12-30.)
- **Which copy differs? (item 47, 3 minutes):** ask Claude, on an export: "which of the blocks built alike differs?" Are the first ten lines worth reading to you? In Project B one sequence takes automatic and setup from another desk than its 12 sisters: is that right?
- **Do tags and hardware fit together? (item 46, 2 minutes):** in the app, right-click the PLC in the project tree and choose *Do tags and hardware fit together?*. Is the list useful in this form, and does a double-click bring you where you want to be? Are spare modules worth a line, or should they stand apart? On Line1 it lists 8 tags of two CAPAROC stations, slots 2 and 3: the tags expect breakers with four channels (E4), the project has E2 with two. Which of them is right in the plant?

- [x] **May Claude put a standard device into the IO system of a fail-safe PLC, and take it out?** **Yes, with review (the owner, 2026-12-30 03:38 UTC: "Allow with review"). Built in 984f846.** Build it in item 26, step 3, with exactly these limits: only a device without any fail-safe module; **always** as a change to review, also when *Review first* is off; all fail-safe values and
  F-addresses of the PLC and its stations read before and after, the device put back if one differs or cannot be read; the answer tells the user to check the collective F-signature in TIA Portal after compiling. Moving a device between two PLCs: both are checked. Fail-safe devices stay refused. Tests for each limit, then a try on the `_Test` copy, not saved. *The question was:* (2026-12-30, item 26, step 3; a decision). The test you allowed is done: 0 differences in 3,424 safety values and addresses after compiling, with the device in, out and deleted (details under *Questions for the reviewer*). If yes, as for a standard module: only a device without
  any fail-safe module, always as a change to review, all fail-safe values and F-addresses read before and after, the device put back if one differs, and you check the collective F-signature in TIA Portal after compiling. If no, it stays as it is: every PLC with a safety program is refused.
- [x] **May the VM test a standard device in the IO system of a fail-safe PLC?** **Yes, for the test (the owner, 2026-12-30 03:13 UTC).** (2026-12-30, item 26, step 3; a decision). On a `_Test` copy, never saved, never downloaded: put a standard device into the F-CPU's IO system and take it out, compile hardware and safety program, compare all safety values. Until a yes stands here, `tia_set_io_system` keeps
  refusing every PLC with a safety program. The yes is for the test only; whether Claude may do it is decided with the result.

- [x] **Faster tests: leave the test folder out of Windows Defender**: done 2026-12-24, about 16:00 UTC, by the owner. Write down here how long both suites take
  now, side by side; if nothing changed, check that the folder in the exclusion is the one the tests write to.
  *Measured 2026-12-24:* both side by side took 7½ to 9 minutes before, 5 minutes after (836 and 853 tests).
- [x] **Switch on the loop that starts by itself**: installed and ON since 2026-12-23 22:19 UTC; it opened its first session itself at 22:34. It waited until
  the last session the owner had started was closed, as it should. Not tried yet: the OFF shortcut.
- [x] **One look at the device view, 3 minutes** (done 2026-12-29 with rc.3: all agrees but for bugs 170, 171 and 172, see items 15 and 28; those two items are done when 170 and 171 are fixed) (2026-12-29, item 15): ask Claude "which modules are in station X?" for a PLC, an I/O station and a GSD device (a robot, for example), and compare the answer with TIA Portal's
  device view: order number, firmware, I/O addresses, IP address. Then the same for ports (item 28): "which settings do the ports of switch X have?", next to the port's properties. Any project will do; with Project C open, also "are there ports worth a look?". Tell the session what differs, or that all is the same; then items 15 and 28 are done. While it is open, press *Ports* in the app: is the drawing what you had in mind?
- [x] **A photo of one device, 2 minutes** (done 2026-12-29: the owner sent two photos, described in item 33, and the drawing was corrected after them) (2026-12-29, item 33): bus node `8110370` (CPX-M-FB44), the front from straight ahead. Its drawing follows the figure in the maker's manual and waits for a comparison with a photo. The maker's shop and two distributors refuse an automated visit, a third shows no picture.
  Open https://www.festo.com/se/en/a/8110370 (or a photo of a real one in a plant, without names or addresses in it) and save the picture as `C:\dev\rungwise-local\pictures\8110370.png` or `.jpg`; that folder is not in the repository.
- [x] **IO-Link ports, 2 minutes** (done 2026-12-30 01:23 UTC: the owner looked; the ports belong on the device and not in boxes of their own, see item 40).
- [x] **The drawing of the CPX terminal, 1 minute** (done 2026-12-30 01:23 UTC: the owner looked at it, nothing wrong with the bus node; the I/O modules beside it should show their sockets too: item 41).
- [x] **Which socket is port 1? 5 minutes** (done 2026-12-30 01:52 UTC: answered by the documents the owner sent, all in item 33. 1110986 is left for the session: compare it with its sister model first, and ask again only if that and other websites do not settle it. XF1 is dropped by the owner.)
- [x] **Decision: standard modules in stations with a safety side** (done 2026-12-29 21:25 UTC: the owner wants them, "we need those, they are important"; see item 26): `tia_add_module` may add a standard module there once the test after compiling is good. Fail-safe modules stay refused.
- [x] **Decision: may the bridge move the server module one slot on?** (done 2026-12-29 22:43 UTC: the owner said "Allow moving it"; see item 26, step 1c.)
- [x] **The clean-up button, 1 minute** (done 2026-12-30 01:38 UTC, build 155a58d: with 832 backups, 54.8 MB, the window said "There is nothing to clean up" with the rule, and the owner found it clear. The window with a list to delete was not seen, because nothing is old enough.)
- [x] **Log on to Line1 once, 1 minute** (done 2026-12-29 19:16 UTC, in another way: Claude Desktop from the Store keeps its own `logons.json` under `%LOCALAPPDATA%\Packages\Claude_*\LocalCache\Local\TiaMcpBridge`, and Line1 opened there without a question. The owner copied that file to `%LOCALAPPDATA%\TiaMcpBridge`, where the session's bridge looks. Try Line1 first; if a *Log on* window still comes, stop and write it here as a new item. Only `_Test` copies, as always. The owner was asked to close Line1 and V20: look whether V20 is closed before the short try on V21) (2026-12-29, items 30, 31 and bug 170): the remembered log ons are gone from the VM (`logons.json` was there on 2026-12-28; only *Forget saved logons* or a person deletes it, *Uninstall* does not).
  Open the Line1 `_Clean_Test` copy in TIA Portal V20 through Claude or the app, log on and tick *Remember*, if you want the session to open it by itself again; if you removed them on purpose, say so and it stays that way. It is needed for the border of the tag addresses on the F-CPU and for the times of item 30. The session goes on with Project A and B meanwhile.
- **A few real library names are in this repository's history** (2026-12-20): the owner decided to leave the history as it
      is (2026-12-20). They are gone from the current files; keep them out with the guard.
- [x] **A small test disk, 2 minutes, as an administrator** (the owner, 2026-12-29 03:43 UTC: "disk is there") (2026-12-29, batch 3 item 10): PowerShell as administrator on the VM, these lines (a 64 MB disk `T:` in one file, nothing else is touched):
  *Finished 2026-12-29:* after the next restart of Windows `C:\Projects\ZZ_Small_Test.vhdx` can be deleted (detaching it before needs an administrator). Until then `T:` holds only the test's own files.
  `'create vdisk file=C:\Projects\ZZ_Small_Test.vhdx maximum=64 type=fixed','select vdisk file=C:\Projects\ZZ_Small_Test.vhdx','attach vdisk','create partition primary','format fs=ntfs quick label=ZZ_Small','assign letter=T' | Set-Content $env:TEMP\zz-small.txt -Encoding ascii; diskpart /s $env:TEMP\zz-small.txt`
  The session then fills `T:` and tries the bridge's backups and TIA Portal's exports on it. It is gone after a restart of Windows; the file can be deleted then. Nothing else waits for this.
- [x] **Log on to Project C, 2 minutes** (done 2026-12-29, item 36): open its `_Zap_Test` copy under `C:\Projects` in TIA Portal V20, log on, leave it open and tell the session. It reads modules and ports only (about 2 minutes) and adds them to the list; item 28 needs the same project.
  The choice above need not wait for it.
- [x] **Start one simulated PLC, 1 minute** (done 2026-12-29 18:09 UTC: the owner says `ZZ_Sim` is running; not said whether a licence window came, so read that from the instance. It is gone after a restart of Windows. **Stopped again by the owner, 18:31 UTC, on the reviewer's advice:** it took one of the two processor cores all the time and slowed the tests; PLCSIM Advanced itself stays open. No priority to set back. When the turn of item 27 comes, add a new item here that asks the owner to start it, and go on with other work until then) (2026-12-29, item 27): in the window of PLCSIM Advanced leave the online access on *PLCSIM* (Softbus), type the name `ZZ_Sim`, press *Start*, and leave it running. If a window asks about a licence, the answer is yours (a trial lasts 21 days); tell the session
  what it said. The session then reads which licence is in use and starts step 1.
- [x] **The first device drawing, 1 minute** (done 2026-12-29: the style is right; always look at pictures first, see item 33) (2026-12-29, item 33): the session sent you two pictures of it, light and dark. Is the style right for all the others? Say yes, or what to change.
- [x] **The safety refusals on V21, before the tag of 0.15.0-rc.3: log on once, 2 minutes** (done 2026-12-29: all refused) (2026-12-29, items 37 and 39) They are shown on V20 only, and item 39 (bug 167) asks for V21 as well. Open the V21 `_Test` copy with the F-CPU under `C:\Projects`, log on (2 minutes), leave it open and tell the session.
- [ ] **Look at the new card in the *Ports* tab** (item 43, 2 minutes): use a switch on the card and discard the change. Is it what the sketch promised? And on a field block or a CPX with IO-Link (item 40): do the sockets sit on the device as you meant it? (The card itself and the window with tags are seen and good, 2027-01-02.)
- **Newest build of `main` to try:** `C:\TIA-MCP-builds\TiaMcpBridge-2026-12-30-e31e0bc` (`.mcpb` and `.zip`; new in it: put one step with its transition into a GRAPH sequence or take one out (ask Claude, on a `_Test` copy); the conditions in the drawing of a sequence as FBD boxes; add or take out one condition in a LAD or FBD network (ask Claude, on a `_Test` copy); connected, titles and comments in the project's editing language; comments of an export in the language somebody maintains; change one operand, constant or contact of a LAD or FBD network (ask Claude, on a `_Test` copy); a sequence drawn to print (ask Claude, on an export); the chart of a GRAPH block with the right meeting points; the map of the network (*Ports*, *Map of the network*); the sequence table is short, the full one on request; modules without an exact drawing stand upright; what changed in the hardware since a file was saved (ask Claude to save the hardware, later to compare); the sequence of a station as a table to print (ask Claude, on an export); the I/O list for Excel (*Ports*, or ask Claude); find a place in an export by words (ask Claude: "where is the door of station 3 handled?"); four more kinds of odd code and words past their module; change one step or transition of a GRAPH block (ask Claude, on a `_Test` copy), which of the blocks built alike differs (ask Claude, on an export), do tags and hardware fit together (right-click the PLC in the project tree), what a step of a sequence waits for (ask Claude, on an export: "what does step 12 of ... wait for?"), the SmartWire module EU5E-SWD-4D4D-R, the gateway NT 100-RE/PNS, the Festo valve interface VTSA-CB-IS, the power supplies QUINT4 of a CAPAROC, the relay module RQ 4x120VDC-230VAC/5A NO ST and the AI Energy Meter 480VAC/RC HF, the real look of the ET 200SP head with its RJ45 adapter, the modules F-PM-E, DI 8x24VDC HF and DQ 8x24VDC/0.5A HF with their terminals, the Lenze drives 8400 protec and i950, the PN/PN coupler, the CAPAROC power distribution, four Murrelektronik field blocks, the Euchner bus module 123759 and the Festo IO-Link master, input modules with their real sockets, every I/O module can be pressed for its addresses and tags, IO-Link sockets on the device itself, a short message after a wrong password, the tags and addresses behind a port with where they are used, a small card for the selected port in *Ports*, a standard device can go into the IO system of a fail-safe PLC, always with review, a port can be changed by Claude and in the *Ports* tab, a device can be put into an IO system, moved to another controller or taken out, a server module makes room for a new module, IP address, mask and PROFINET name of a station can be set, standard modules may go into stations with a safety side, IO-Link ports, the drawings of eleven devices in *Ports* (CPX terminal, RF685R, Euchner 123011 and 123012, XF204, XC216, XC224, XM416-4C, MV500, KP32F, EU5C-SWD-PROFINET), the button that cleans up old backups, fail-safe addresses of valve terminals, fewer false alarms about open inputs). Nothing is installed by it.
- [x] **Two bridges in Claude Desktop on the VM** (found 2026-12-28, batch 3 item 5; steps corrected by the reviewer 2026-12-29): the extension is rc.2, but `claude_desktop_config.json` and Claude Code still start
  0.14.1. When it suits you: quit Claude Desktop, run `TiaMcpBridge.exe` from the newest build above → *Setup* → **Uninstall**. It removes the old installed program and its entries; the extension, settings, backups and
  pending changes stay. Then start Claude Desktop: one bridge is left. (Not *Install / Update*: it writes the second entry again. Not *Add as Claude Desktop extension* before that: it is built from the installed 0.14.1.) Nothing waits for this.
  **Done 2026-12-29:** the owner ran Uninstall; the entries are gone from Claude Desktop and Claude Code, the extension (rc.2) stays.
- [x] **Log on to Project C once**: done 2026-12-23, about 22:35 UTC: logged on and open in TIA Portal V20 for the session.
- [x] **A copy of your export with GRAPH networks**: done 2026-12-23: in `C:\TIA-MCP-exports\Exp_2026-12-09\Exp`, 26 files with GRAPH.
- [x] **A VCI export of a PLC for offline mode**: done 2026-12-23: the same folder, with 267 `.liblink` and 3 `.vci` files.
- [x] **A second release candidate**: the owner asked for it on 2026-12-28, about 20:40 UTC, in the reviewer's chat: `v0.15.0-rc.2`.
- [x] **Read a shift report**: done 2026-12-23 with build `8cac1a2`. One change of 1,556 objects, both dates, what it means for the shift; the owner found every
  word clear.
- [x] **Two minutes with the keyboard**: done 2026-12-23 with build `8cac1a2`. The app can be used without a mouse, but the focus gets lost in places: see *The app with the
  keyboard* in *Open*.
- [x] **The new ticket table in Claude Desktop, 2 minutes** (done 2026-12-28 with rc.2: both dates, one line on safety, the change, a *Meaning* line) (2026-12-23): with the next build, compare two exports, then ask "give me that as a table for a
      ticket". It should be the new form with both dates, not a table of Claude's own; paste it into a document. If a comment says what the value
      means, there should be a *Meaning* line, otherwise none.
- [x] **A first hour, timed, about 15 minutes** (done 2026-12-28 with rc.2, see *Open*) (2026-12-21, *A technician's first hour*): with a clock, follow the README's *Quick
      start* with the `.mcpb` of the newest build in `C:\TIA-MCP-builds` (read-only on), up to the answer to "Connect to TIA Portal
      and list the blocks of my PLC" on a `_Test` copy. Note the time of each step and every sentence that made you stop. Then
      put back the extension that was installed before. If you can, also make one VCI export of the Line1 `_Clean_Test` copy into
      `C:\TIA-MCP-exports` following DAILY-USE.md step 1, and note where the menu names differ.
  *Partly (2026-12-23):* the newest `.mcpb` was installed with read-only on and answered the question on a scratch project. No times were noted.
  *Reviewer, 2026-12-28:* the same sitting also closes *A new user's first day on Claude Desktop* in *Open*: after the block list, ask four more questions on the
  Line1 copy: what does a block do, where is a tag written, which blocks use a data type, list the blocks in a folder. The owner's own Windows user is
  enough for both; a fresh one is not needed.
- [x] **What a long wait looks like in Claude Desktop, 3 minutes** (done 2026-12-28 with rc.2, see *Open*) (2026-12-28; the item of that name in *Open* waits for it): TIA Portal closed, then started with the
      Line1 `_Test` copy; at once ask Claude Desktop "Connect to TIA Portal and list the blocks of my PLC" and note what is on the screen until the answer comes.
- [x] **The offline guide in the app and in Claude Desktop**: done 2026-12-23 with build `8cac1a2`. Open, compare, ticket table and shift report all worked, on the PC with TIA
  Portal (not on one without it). The ticket table gets a new form: see *Open*.
- [x] **Updating from one main build to the next, with pending changes** (done 2026-12-28) (reviewer, 2026-12-14): the owner installs
  builds of main for review (since 2026-12-14 from the VM's `C:\TIA-MCP-builds`). Stage a change with one build, install a later one over it (as the README says), and
  check the pending change is still listed, still compares and still applies or is refused clearly.
  *Progress 2026-12-14:* `ZZ_Many_03`, staged on V20 by build `a74ea32`, was listed and applied by build `b0e54ff` (0 errors).
  Left, at the next install of a main build: with a change waiting, install it over the older one as the README says, open the app,
  and double-click the waiting change (the compare view). One click test of about 3 minutes.
  The same clicks also cover installing the `.mcpb` in Claude Desktop, which the session did not do (2026-12-14, *A review build installed as a user would*).
  *2026-12-23:* build `8cac1a2` was installed, but no change was waiting, so this stays for the next build.
  *2026-12-28:* build `8cac1a2` listed 90 changes, `v0.15.0-rc.2` the same 90 with the same first one. None seen was still waiting: that part is in batch 3, item 4.
- [x] **Click test: the app compares two exported files**: done 2026-12-23 with build `8cac1a2`. Works; a click under *What changed* goes to the network. Small things: see *The app with the keyboard* in *Open*.
- [x] **Click test: the app compares two export folders**: done 2026-12-23 with build `8cac1a2`. 1,555 the same, 1 changed, as in `CHANGED-BLOCK.txt`; opens at the changed network. See *The compare of
  two export folders, easier to read* in *Open*.
- [x] **Click test: the app opens an export folder**: done 2026-12-23 with build `8cac1a2`. 1,556 objects in about 15 s; tree and findings open their block. See *"Worth a look" as a short list of
  questions* in *Open*.
- [x] **Three project languages**: done 2026-12-23: de-DE and pt-PT added, en-US still the editing language, saved.
- [x] **Library type instances on V20**: done 2026-12-23: `ZZ_Callee` and `ZZ_Udt_Motor`, released as 0.0.1, saved. A block has no *Add new type* in its
  right-click menu there: drag it onto *Project library > Types*.

- **Backups are never deleted automatically** (the owner, 2026-12-29). A clean-up button in the app instead: item 34.
- [x] **PLCSIM Advanced for item 27**: the owner has a licence (2026-12-29) and installs it on the VM's PC, with a restart of Windows; the session is stopped for that. When it is installed the owner says so here through the
  reviewer, with its version. Until then leave item 27.
- **No code signing** (the owner, 2026-12-29, final): releases are unsigned; the README and the release notes say that Windows may warn. Nothing to do.

- **Real library blocks as fixtures:** not possible here. The real projects' library blocks carry a third party's copyright notice,
  so they never go into this repository (public). Tests use made-up `ZZ_` blocks and the anonymised fixtures.
  **Done 2026-12-29:** the owner reports it is installed (V8).
- [x] **A protected project from an archive** (done 2026-12-30 with build 155a58d: after a wrong password the *Log on* window came back, and the project opened after the right one) (item 21): ask Claude to open an archive of a protected `_Test` project into a new folder. In the Log on window give a wrong password first, then the right one.
  Expected: the project opens, there is one project folder in the target, and opening its `.ap` file later works as for any protected project.
  *The owner's try (2026-12-29, rc.3, V20):* the wrong password was refused and the archive unpacked, but then the bridge failed with "The argument 'path' cannot be a relative path" (bug 169). Claude opened the unpacked `.ap20` in a second call, the owner logged on, and it opened.
  *The owner's second try (2026-12-30 01:58 UTC, build 155a58d, V20):* a wrong password first: the *Log on* window came back by itself with the full path; then the right one, and the project opened in the same call. **Bug 169 is confirmed fixed in the real TIA Portal.** What was still not nice is item 42.
  Fixed in 1c12d5a, with the simulated TIA Portal as strict as V20. **For the session:** run `After_a_wrong_password_the_unpacked_project_is_opened_and_not_unpacked_again` on .NET Framework (only there it failed). **Left for the owner, when convenient:** the same once more with a build that has the fix; the Log on window should come again by itself.

## Done

Newest first. When this list passes 40 entries, the oldest move to `BACKLOG-DONE.md`.

- [x] **A big DB, read and staged** (reviewer, 2026-12-21, batch 2; done 2026-12-24, V20): 10,000 made-up members, 50 new start values. Read: first part 2.3 s, a later
  part 0.9 s, about 26,000 characters each; whole (342,000 characters) only when asked for; as XML it says it is too big. Staged in 1.3 s, applied in 8 s, all 50 values read
  back; closed unsaved. **Found, bug 119:** the app's compare said "10648 lines changed" for the 50, equal lines marked too: above 25 million line pairs it gave up. Now 50, in
  0.9 s instead of 5.9 s; the same comparison serves the offline compare. Seen once and not explained for certain: the very first staging took 21 s in reading the 2,240 old
  changes in the staging folder, 0.6 s every time after; Defender had just been given new settings and definitions.
- [x] **A tag table with many data types is slow to list** (2026-12-22; done 2026-12-24, bug 98): 21 s for every list became 6 s, and the first list of a session, which walks
  through the hardware (39 s for 1,693 device items on Project A), now says so while it runs and in its answer (`took_long`). Not "once per session", as the question to the
  reviewer said: lists keep the result for 15 minutes, a change looks anew after one minute. What is left: item 30.
- [x] **A write on a big project looks for a free block number twice** (2026-12-22; done 2026-12-24, bug 99, `bb8c2b7`): both checks stay, but each reads the
  numbers first and a name only where the number is the one asked for. Staging a new block on Project B (V20), first write after opening: 47 s before, 20 s after; the
  check itself 24 s before, 2 s after. The apply was not timed again. `safety: find block` is as it was.
- [x] **Every refusal and error, read once** (reviewer, 2026-12-21, batch 2; done 2026-12-24): all 270 read. None named a developer term; 26 did not say what to do
  next (or that nothing was changed) and now do. A new test goes through every refusal in `src/`, `ToolCatalog.cs` too, for the banned words; whether
  a text says what to do next no test can tell.
- [x] **A lost change is still marked in the app** (2026-12-22; done 2026-12-24, bug 97, `2a80a84`): when an applied change turns out never to have been saved, one line in
  the change log takes back exactly what was written between the start and the end of its apply, and the app drops those marks. Applied again, it is marked
  again; when it cannot be known whether the project was saved, the mark stays. Backups stay. Checked on V20 with a block applied and the project closed unsaved.
- [x] **An argument a tool does not have is ignored without a word** (2026-12-22; done 2026-12-24, bug 96): checked in one place for all tools. A reading tool
  answers as before, with `argument_not_used` first: which argument it does not have and which ones it has. A tool that changes the project refuses the
  call before it starts. A test sends a wrong argument to every writing tool; the check found one in an older test of our own.
- [x] **Offline 5: a real VCI export, and its GRAPH sequences offline** (owner, 2026-12-17, and reviewer, 2026-12-14; done 2026-12-24): the owner's export, only on the VM:
  1,180 blocks, 48 data types, 53 tag tables with 2,170 tags, 267 library links, nothing unreadable. Opened in 11.4 s the first time, 1.3 s the second; every check
  1.5 s or less; all 1,548 objects read in 36 s without an error, no answer over 31 KB. Against a copy with one FBD constant changed: 2.2 s, exactly that one
  change. All 26 GRAPH sequences (841 steps) read, every step listed, none cut to names. **Found:** each check began with INCOMPLETE. That is true (11 blocks
  named in the code have no file), but they are all safety blocks of a library with only their F-DBs in the export, and "export the folder again" was poor
  advice; the line now says they are safety blocks and to look at them in TIA Portal (bug 117). Why TIA Portal's export lacks them is not known.
- [x] **The app with the keyboard, and small things around opening files** (owner, 2026-12-23; done 2026-12-24): a block opened with Enter leaves the focus in
  the tree (the drawing took it when the pointer rested over it), and the splitters are no Tab stops. Escape closes *Open project* and *Choose TIA Portal*
  (*Log on* did already; Setup and the dashboard are main windows and stay). Down in the search box goes to the first hit, Enter opens it. Tabs of the same
  name say where they are from ("Main · Monday", "Main · TIA Portal"). A compare's result stands in the status bar only while its tab is in front. **"Loading
  Main..." for 9 seconds:** measured on that scratch project, the block itself takes 2.5 s the first time after opening a project and 0.2 s after that,
  marked inconsistent or not; the rest was most likely the queue (the app reads the project first). The tab now says what it waits for.
- [x] **Two wrong notes in the compare of a VCI export with a bridge export** (done 2026-12-24, bugs 108 and 109): `IEC_TIMER` and TIA Portal's other timer, counter
  and edge types are no longer called missing (a block of the project such as `TON_Motor` still is); a library block that is a link in one export and the
  block itself in the other is said to be just that, not "another version". Tested with made-up exports; the real pair comes with *Offline 5*.
- [x] **The compare of two export folders, easier to read, and two small things in *Open an export folder*** (owner, 2026-12-23; done 2026-12-24): looked at in
  both themes in pictures of the app's window: no white areas, the corner between two scroll bars blends in, *Previous* points up. Found and
  fixed there: a single changed member was half hidden behind the scroll bar, and its column said "Now" where the side said "After".
- [x] **Three project languages, V20** (2026-12-23; done 2026-12-24): a block, a tag table and a DB with texts in en-US (editing), de-DE and pt-PT, every
  kind of write on them in review mode, applied. Kept: tag comments, copies, `tia_add_call`, new networks, and every network not touched. **Two paths lost
  the other languages without a word, both fixed:** `tia_edit_networks` replacing a network with XML in one language (it now keeps the languages the XML does
  not name; one sent empty is emptied), and `tia_write_source` over an existing block (a source has only the editing language: the answer and the pending
  change now say which languages go and that the backup has them). `tia_list_tags` shows the editing language's comment first.
- [x] **The library type guard against real type instances, V20** (2026-12-23; done 2026-12-24): both types in the Line1 copy against every write tool: 11
  of 12 attempts refused in plain words. **One got through, fixed (`40104f5`):** `tia_import_xml kind=type` over `ZZ_Udt_Motor`; applied, V20 took it and silently
  cut the link to the library. Now refused on V20, also when it was staged by an older build. Reading works as before; a copy of a type instance is a plain
  block. The check costs 2.3 to 3.4 s in a list of all 947 objects (8 to 11 s in all), 1 to 4 ms in one of five. Both copies closed without saving.
- [x] **"Worth a look" as a short list of questions** (2026-12-24, `846ecfd`): closed groups in the owner's order, each with its reason and all its entries;
  Enter opens a finding at its network. Seen on a real export of 1,556 objects, dark theme; an opened finding also in the light one. In a narrow window
  the end of a finding is cut off (scroll sideways to read it).
- [x] **The ticket table, as the owner wants it** (owner, 2026-12-23; done 2026-12-23): `offline_compare format=markdown` (no `brief` needed any more)
  gives the owner's form: PLC and dates in the heading (folders too when the dates are the same), the number of changes with one short safety
  line, then *What / Block / Change* in plain words, and "Not compared: N DBs" at the end. A changed safety program or an incomplete
  export stands first and in full. The tool's description tells Claude to call it for every table or ticket; the answer tells it to show the
  table as it is, not in a code block, and to add *Meaning* only from a comment in the export. Whether Claude Desktop now does both is
  to be seen with the next build (*Needs the owner*).
- [x] **Two hours of mixed calls** (reviewer, 2026-12-21, batch 2; done 2026-12-22): 20 kinds of read calls in random order on Project A, one
  bridge and a freshly started TIA Portal V20: 2,251 calls, no error, none slower in the second hour. **Nothing grows without bound.** Private memory:

  | Minute | 0 | 10 | 20 | 30 | 40 | 50 | 60 | 70 | 80 | 90 | 100 | 110 | 120 |
  |---|---|---|---|---|---|---|---|---|---|---|---|---|---|
  | Bridge, MB | 44 | 199 | 201 | 213 | 208 | 198 | 208 | 191 | 206 | 314 | 209 | 218 | 189 |
  | TIA Portal, GB | 2.49 | 2.80 | 3.03 | 3.08 | 3.26 | 3.29 | 3.27 | 3.25 | 3.25 | 3.26 | 3.28 | 3.27 | 3.29 |

  Handles and threads without a trend: bridge 508 to 548 and 17 to 21, TIA Portal 2,536 to 2,971 and 38 to 52.
  Found and fixed: 52 of 112 lists of a single tag table took about 30 s instead of 1 to 2, because the walk through 117 devices that marks
  fail-safe I/O was kept for one minute only. Listing keeps it for 15 minutes now, and says when it was read if that is over a minute ago;
  a change is checked as before (test: an F module added in between still refuses the write). Afterwards, 230 such lists in 7 minutes:
  the walk once, median 1.1 s. Two new items: arguments a tool does not have, and the sizes of data types.
- [x] **Two bridges on one project at once** (reviewer, 2026-12-21, batch 2; done 2026-12-22): on the Line1 copy (V20), one bridge
  staged, applied and discarded changes of six `ZZ_` blocks in review mode while the other read, listed and searched at random. The last
  run, build b60fc5f, two halves of 8 minutes: 49 applies, 5 discards, 424 reader calls without an error; 129 block reads and 45 searches
  compared with what was in the project at that moment, none wrong. No damaged staging file, log line or cross-reference cache.
  Found and fixed on the way, each with a test:
  - 2 of 9 searches ended in "The bridge made an error of its own": a block being replaced has no name for a moment. Listed again now, and
    said if it still has none.
  - A block between its creation and the move to its folder was left out of a search without a word (7 of 46 searches, and 1 of 62 after the
    first fix). Looked for again, then asked for by name up to three times; still not there counts as deleted. **What remains:** a block away
    for all of that would still be missing without a word; not seen in the last run.
  - The reader was not told. An answer says once now, in `changed_meanwhile`, which blocks another bridge or the app changed since the last
    call. Changes made in TIA Portal itself are not in the bridge's change log, so they are not told.
  - Closing without saving offered 103 changes again, all versions of the same six blocks. Only the newest of each waits again (6).
  One earlier 15-minute run was stopped after 9 minutes because the VM was low on memory; hence the two halves.
- [x] **The restart may close its own idle window after a usage limit** (the owner's decision, 2026-12-22; done 2026-12-22):
  `tools\Rungwise-Loop.ps1` closes one session and starts a new one in the same check, under the four conditions asked for. "Its own"
  has two proofs: the session's process id and start time as in Claude Code's list, and its parent, the window the script noted in
  `starts.json` when it opened it, also by id and start time. A reset time it cannot read, or anything typed after the limit, closes nothing.
  17 dry runs, all right: the owner's session, busy, no status, idle for 5 minutes, not reset, a time that cannot be read, someone typed
  or it went on after the limit, no transcript, the session's or the window's process id used again, two sessions, one not in the list,
  OFF, off `main`, started 40 minutes ago with the limit after that, all true; and the 21 of this morning again. Then for real with a
  stand-in `claude.exe` that only sleeps, started by the script itself: it and its window ended, a new one started, the start and the
  close are in the log; a second stand-in started by hand, 11 Claude processes, the bridges and TIA Portal were untouched. Not tried: a real
  session. Header and DEVELOPMENT.md say it. Nothing is installed.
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
