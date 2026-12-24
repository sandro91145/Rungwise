# Backlog: done earlier

The oldest entries of *Done* in [BACKLOG.md](BACKLOG.md), moved here when that list passes 40. Newest first.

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

