# Offline mode: reading an export folder without TIA Portal

Claude can read a folder of files that TIA Portal exported, with **no TIA Portal running, no project open and no
Openness**: list what is in it, read a block, find where something is used, and compare two exports or two PLCs. It
is meant for looking at a PLC on a PC without TIA Portal, for comparing two versions of a PLC or two mirror lines, and
for questions about a project that is not at hand.

Offline mode only reads. It never writes into the folder and never imports anything into TIA Portal. The seven tools
are offered in [read-only mode](../README.md#review-only-claude-reads-never-changes) too. Every name below is made up.

## Making the export

In TIA Portal, export the PLC for source control with the **Version Control Interface** (VCI): add a workspace in a
folder of your choice and export the PLC's program blocks, PLC data types and PLC tags into it. TIA Portal then writes:

```
<export>\
  .vci\workspace.vci.config                  the export's language (e.g. en-US)
  .vci\workspace.vci.exportFormats.config    which kind is written as .scl and which as .xml
  PLC_Line_A\
    Program blocks\<the project's folders>\*.xml, *.scl, *.liblink
    PLC data types\<folders>\*.xml, *.liblink
    PLC tags\*.xml
```

- `.xml` is SimaticML (blocks, data types, tag tables), the format `tia_export_xml` gives.
- `.scl` is SCL source.
- `.liblink` is a link to a library block or type: its `TypeGuid` and `VersionGuid`, nothing else. The file name is
  the block's name.

A folder that holds several PLC folders is read as several PLCs. A folder of single SimaticML files (for example blocks
exported one by one) is read too: give the folder that holds them, or the folder above `Program blocks`.

Offline mode never opens a project: given a project folder (`.ap20`, `.ap21` …) or an archive (`.zap…`) it says so
and what to do (retrieve, open in TIA Portal, export). A file it cannot read is listed under `unreadable` with the
reason and what to do (still being written: wait; damaged: export it again).

Then tell Claude: *"Open the export in C:\Exports\Line A and list its blocks."* Step by step for someone at the machine, from the export to the
ticket: [DAILY-USE.md](DAILY-USE.md#at-the-machine-without-tia-portal-what-changed-since-last-week).

## The tools

| Tool | Like | Answers |
|---|---|---|
| `offline_open` | `tia_project_info` | the folder's PLCs, the export's language and TIA Portal version, counts per kind (blocks by type, networks by language, data types, tag tables and tags, library links), the files it could not read and why |
| `offline_list_blocks` | `tia_list_blocks` | blocks, data types, tag tables and library links with folder, type, number, language, networks (GRAPH: steps and transitions; SCL files: lines), the instance DB's block, and the file |
| `offline_read_networks` | `tia_read_networks` | a block's interface and an overview of its networks (calls, operands), then with `from`/`to` the networks themselves: SCL and STL as numbered code lines, LAD and FBD as SimaticML; GRAPH steps and transitions as `tia_read_block` lists them; SCL files as numbered lines; DB and data type members; tags; for a library link its GUIDs and instance DBs |
| `offline_find_references` | `tia_find_references` | every use of a tag, DB member, local, address, block or data type: block, network / line / GRAPH step or transition, read or written, instruction; counts by block when the list is cut; with `other_plc` or `other_export`: two lines side by side, per block the uses on both and each use only one side has |
| `offline_compare` | the app's *Compare with before* | two exports, or two PLCs of one: same, changed (a one-line summary each), only comments or titles changed, only on one side; with `name`, one object's differences; `rename='L1_=L2_'` (several with `;`) for mirror lines whose names differ only by a part: the left side's names are read with that part replaced, in object names and inside the files, so mirror objects, tags and operands pair up and only real differences show |
| `offline_instances` | (none) | every instance DB of one FB or library block, per DB the start values that differ from the most common value: the odd one out first |
| `offline_sequence_table` | (none) | a GRAPH sequence, or all of a folder, as a table to read or print: [A sequence as a table](#a-sequence-as-a-table) |
| `offline_file_export` | (none) | keeps a checked copy of one PLC's export in the history folder, by PLC and date: [The change history](#the-change-history) |
| `offline_history` | (none) | the filed exports with what changed in each; `export='latest'` or a date: the report against the one before; `block`: when it changed, `'*'` the last change of each |
| `offline_check` | (none) | `what='written_twice'`: outputs, memory and global data written in more than one place (set/reset pairs, IF/ELSE in one SCL block, one GRAPH block and locals left out; word moves, GRAPH `:=` copies and elements written through a variable index counted, `include_values=true` lists them; a bit cleared first (`CLR`, `= x`, `:= FALSE`), a bit each place ORs into (`A x`, `O …`, `= x`) and a FILL or MOVE_BLK over an array are counted too, and single bits of one word (`"DB".flags.3`) are told apart); `what='never_used'`: tags, blocks (OBs apart), DBs and data types the program does not use, counted, safety ones apart (the HMI and hardware are not in an export); `what='timers_and_limits'`: every timer preset, GRAPH step time someone set and constant a value is compared against (`< 1000`, `>= T#5S`) per block, with the comment of the compared tag or member after `//` (often its unit, for a person to compare), state checks (`= 2`, `<> 0`) counted apart, a line found in 5 or more blocks said once with its count; with `other_plc` or `other_export` the same values of a second PLC side by side; `what='graph'`: GRAPH steps no transition leads to, steps with no way out, transitions always true, always false or empty, steps with no actions (supervision messages are not in an export); `what='why_off'` with `operand`: for a GRAPH step (`Sequence_A#S12`) what it waits for, transition by transition; else the networks that write an output or memory bit, their conditions in words (LAD/FBD, SCL with the IF around it, STL logic before the `=`), and where each condition is written in turn, 3 levels deep; an FB output names its instance and the tags on its inputs, and a condition no block writes says what it is: an input (also part of a structured input tag), a value set inside an FB (its instance DB), a memory bit perhaps the CPU's system or clock memory, or a DB not in the export; an input is named as from the plant; no live values; `what='call_tree'`: which OB calls which FB or FC down to the last block, with instance DBs (multi-instances by their type), library and safety blocks, the safety program from its main block and GRAPH extension blocks; cycles, blocks called from more than one OB and blocks not reached; paged with `from`; `what='safety'`: the safety program at a glance, for review only: safety blocks and F-DBs, what the safety OB and main block call, the ESTOP1, FDBACK, ACK, muting, two-hand and 1oo2 boxes with the tags on their pins, and where each acknowledgement comes from (an input, a block, or nowhere in the program); `what='interlocks'`: each call whose Bool input looks like an interlock, release, enable or bypass (by its name or comment, English or German) and is always TRUE or FALSE, also through a bit such as `AlwaysTRUE` or inverted at the input, safety blocks first; a bypass that is always FALSE is switched off and only counted, inputs left open are counted per block and input, with the start value they keep, and `what='all'` names those that most calls of the block wire or that keep TRUE; `what='odd_logic'`: ten kinds of code worth a look, each of which can be on purpose: a timer whose time is the constant 0; an output (`%Q`) that is set and that nothing in the export resets (memory bits, DB members, and outputs written as part of a word or handed to a call are only counted: the export cannot tell); a coil that asks one bit both on and off in series; an output assigned twice in one SCL block where both lines always run and nothing reads the first; on and off limits that overlap; one timer or counter instance called in two places; an output set and reset by the very same condition (LAD/FBD); an output whose holding contact goes round everything that could switch it off, and that nothing else writes; a value compared for *equal* with a number like `100.0`; a CASE that gives its own variable a number it has no branch for, without an ELSE and not asked for elsewhere in the block; `what='built_alike'`: finds the LAD and FBD blocks that are copies of one pattern (three or more, whatever they are called) and lists where one differs from its sisters: another constant, a negated or missing condition, an input wired to something else, an output only it has or lacks. What follows from the block's own name is left out; blocks that nearly fit, and other variants, are named; GRAPH, SCL, STL and library types are not compared; `what='all'`: written twice, interlocks, GRAPH, odd logic, built alike, never used, timers and limits in one answer of at most about 40 lines, most important first, each with "and N more" |

`offline_open` takes the folder. The other tools take `export` (the folder's name or path; only needed when several
are open), `plc` (only needed when the export holds several PLCs), and the same `name`, `folder` and `name_contains`
as the online tools. A new export into the same folder is read anew by the next question, and the answer says so in one line.

### Comparing

`offline_compare` pairs objects by folder and name; `match='name'` pairs them by name only, for two lines with the
same blocks in different folders. It compares:

- **Blocks:** networks (each one changed, added or removed); a changed LAD/FBD network in words: the box, the pin, and
  what is wired to it before and after (`AND in2: "Door_Closed" → "Door_Locked"`, `OR: negation added on in1`,
  `TON PT: T#2S → T#3S`), a box swapped in one line (`AND → OR (inputs unchanged)`); safety boxes (ESTOP1, ACK_GL, TWO_HAND, F-timers …) the same way, each line of a
  safety block starting "safety block, ", the interface member by member, and attributes such as the number.
  GRAPH blocks step by step and transition by transition (by number): renamed, actions, times, next steps, only on one
  side, and a changed condition, interlock or supervision in words like any network (`transition 1 Start_Fill:
  condition: contact "Start" → "Start_Button"`); the step structures TIA Portal adds to the interface are left
  out. STL blocks, and SCL exported as XML, line by line in each network (`network 2, line 2: O "A" → O "B"`).
- **SCL files:** line by line, with the line numbers.
- **Tags:** tag by tag across all tag tables, in `tag_changes` grouped by table: only on one side, moved to another
  table, type (`Bool → Int`), address (`%I4.0 → %I5.0`), constant value, comment.
- **Data types:** member by member in `data_type_changes` (`member speed: Int := 100 → DInt := 120`).
- **Without Claude, in the app:** the folder button next to *Open XML* opens an export as a tree (PLCs, folders, blocks), with
  the findings of `offline_check what='all'` beside it; a double-click opens the block. The button after it compares two
  export folders. Read only, without TIA Portal.
- **To paste into a ticket or an email:** `format=markdown`, here or with `offline_check what='all'`, gives
  the same lines as a table, under the export's name and the date of its newest file. The bridge adds no folder path or
  user name; the table does hold the block and tag names of the export, so send it only where those may go.
- **Did the safety program change?** `safety_program` comes first in the answer: "not changed", or "CHANGED" with the safety
  blocks that differ, were added or removed. An export holds no safety signature or checksum (checked on V20 exports and on
  the V20 and V21 export formats), so the blocks are compared by content; the collective F-signature is in TIA Portal's
  Safety Administration. `offline_check what='safety'` lists every F-block and F-DB of one export.
- **For the shift:** `brief=true` gives at most 30 lines, most important first: safety, then logic (networks, outputs,
  interlocks, objects added or removed, tag addresses), then timers and start values, then structure, comments last;
  "and N more" says how to see all. With more changes than that, one object gets three lines and "and N more changes", so a
  much changed block does not hide the others. Two exports that have few objects in common are named as two different PLCs.
- **Files that cannot be read** (a cut copy, for example) are not counted as changed or removed. `not_compared` lists them, and
  `safety_program` begins with INCOMPLETE when a safety block is, or may be, among them. A file that is missing altogether
  looks like a removed block.
- **Is the export complete?** When files could not be read, when there are no program blocks, or when the code names blocks or data
  types that are not there, every answer that relies on them begins with `incomplete`: where used, all checks, *why is it off*,
  instances and the compare, and the same line heads the app's export views and the report for a ticket. A block deleted in the
  project but still called leaves the same trace, so the line says both. TIA Portal's own instructions are not counted.
- **Several languages:** comments and titles count in the export's language only. An object where only another language's text
  differs is the same, and is named under `same_but_another_language`. The language
  shown is the one with clearly more different texts in the tag tables (a language left over from a template repeats the same few);
  when none stands out, the one the `.vci` folder names, and without that the first text of each object. `offline_open` says which
  one and why, and takes another with `language`. Two exports that would show different languages are compared in one.
- **Comments apart:** `code_only=true` leaves out changes to comments and blank lines of SCL (`.scl`) and STL code;
  such objects count as texts_only, and a line says when comments differ too. Logic changes first.
- **DB start values:** in `start_value_changes`, grouped by DB, each member whose start value differs
  (`Speed: 100 → 120`, "(its type's default)" when a side has none of its own), also of instance DBs.
- **Library links:** by `VersionGuid` only: the same version or not. `library_versions` lists, in one short part,
  each library block or type whose version differs or that is on one side only, with how many objects use it.

A big compare stays short: `summary_by_type` counts same, changed, texts only and one-side objects per type, and
`changed_objects` lists 200 at a time; `next` gives the `from` of the next page. The lists of names, tags, data types
and library versions come with the first page. On 1,400 made-up objects a side with 1,000 changed, the first page
took 3.6 s.

In the app, *Open XML* opens one exported file; *Compare with another file…* above it shows it next to the same
block of another export, with the changes marked (the compare of *Compare with before*). The button next to *Open XML*,
*Compare two export folders*, asks for two folders and lists the objects changed, only on one side, or with only
comments or titles changed (the same as `offline_compare`); a double-click shows one side by side. The same folder twice
compares its two PLCs. Read only.

Exporting the same block again does not count as a change (the export time and the element IDs are left out). Comments
and titles are compared separately, so a translation alone shows as *texts only*, not as a code change.

### A sequence as a table

`offline_sequence_table` with `name` (a GRAPH block, or a folder for all its GRAPH blocks) makes a table to read or print. It is short, with three columns:

- **Step**, **Does** and **Goes on when**, one line for each way out of a step. The next step is named only when it is not simply the next line (`→ S8`); a jump, parallel paths and the end always are.
- The comment of a tag stands in “ ” in place of its name; the name stands beside it only when two tags have the same comment.
- At most three signals of a condition and three actions of a step are shown, then *+ 4 more*. Where a part would change the sense, only the number is given: *one of 5 conditions*, *NOT (one of 4 conditions)*. An action that needs the interlock says *with interlock*.
- A step nobody can leave, a step no transition leads to and a transition that is never true are always named.
- The last line says what is not shown (supervision, interlock, permanent instructions, step times, what is shortened), with counts.

Up to 60 lines come in the answer. More needs `file`: `.html` is the sequence as a drawing, to read and print, `.csv` is this table for Excel. A file that exists is replaced only with `overwrite=true`.

The drawing (`.html`, one file, nothing from the internet) looks like the GRAPH editor, with the same words as the table (a condition with one signal in a line, AND, OR or NOT in front, at most four):

- Steps with their first three actions beside them, transitions with their condition. A double line: all paths at the same time.
- Pages are A4 upright and split only between steps: *continues on page 2*, *from page 1*. A jump names its step and the page; on the screen it is a link.
- Up to three paths stand side by side. More, or longer ones than a page, are listed one below the other with their condition (*to step 9 ..., page 4*), and each goes on as a part of its own that says where it comes from.
- What is wrong is marked with a black "!": a step nobody can leave or no transition leads to, a transition that is never true.
- The last lines say what is not shown.

`full=true` gives everything, in every format as a table:

- One line for each way out of a step, from left to right as drawn: what the step does, what this way waits for, where it goes. A second way out is marked *other way out*, a jump *(jump)*. Parallel paths are named at the step where they begin and at the steps where they end.
- The conditions are in the words of `why_off`. Where a tag, a DB member or a local has a comment, the comment stands in “ ” and the column *Names* gives the name and the address. Two tags with the same comment keep their name beside it.
- Supervision, interlock, longest step time and warning time have their own column. Permanent instructions before and after the sequence, and the inputs that switch it from outside, are listed around the table. Of a call or a box there you see its name and what it writes, not its inputs: read those in the block.
- Up to 30 lines come in the answer, with long conditions cut and the place of the whole one named. Nothing is cut in a file; the page is A4 across.

It shows the program as it was exported, not which step is active.

### Exports from TIA Portal V20 and V21

The same made-up blocks (SCL, LAD, FBD, STL, GRAPH, a DB, a data type, a tag table), written into a V20 and a V21 project and
exported from both (2026-12-19), are read alike by every offline tool. What differs in the files, and is left out of a compare:

| In the file | V20 | V21 |
|---|---|---|
| SCL: a line's indentation | dropped | kept |
| SCL: a long call | broken over two lines | stays on one line |
| GRAPH: format version | `Graph/v5` | `Graph/v6` |
| Author, family and version of some blocks | written | all three missing (named in `same_but_author_missing`) |
| Flags for the pins of a call: hidden, prefilled, shown when different | a few | many more, and empty lists |
| Header (`Engineering`, installed options), indentation of the file, element numbers (`UId`) | its own | its own |

Because of the broken calls, the same SCL line can have another line number in the two exports. A block number that differs is
a difference of the projects, so it is listed. FBD, STL, DBs, data types and tag tables came out the same.

A real PLC of 936 objects, exported from V20 and from its copy upgraded to V21 (2026-12-20), compares as 936 the same. 101 of its
122 code blocks with an author, family or version had none in the V21 export; the files do not say why.

## The change history

For an office PC, away from the plant network. The way of the files: export the PLC with TIA Portal's own menu, bring the export out as project
backups are brought out, open it on the office PC and ask Claude to file it. Nothing of the bridge is needed on the plant.

`offline_file_export` copies the export into `<history>/<PLC>/<date>_<time>`, compares every file with the export (SHA-256), and writes a small record
next to it (`<date>_<time>.json`: dates, number of files, what changed, the names of the objects). The record comes last: a copy without one was cut
off, does not count, and is named as not finished. The export itself is only read. `offline_history` answers from these copies.

- **The history is a folder of its own:** new, empty, or a history already. Not inside the export, and not a folder with other files in it.
- **The date** is that of the PLC's newest file, so the day of the export and not of the filing. Some ways of copying change the files' dates: then say
  the day (`date`). An export filed later than a newer one goes to its place by its date.
- **"Between 5 and 12 December":** the history sees the exports, not the moment of a change, so it names the two exports a change lies between.
- **The same export twice** is filed once. When the PLC was put back to an older state, its files are those of that older export again: that is filed, and the
  answer says which export it equals.
- **Not complete:** files that cannot be read, no blocks, or more than a quarter of the objects gone (it looks like a part of the PLC). What is not in such
  an export is missing, not deleted, and so is a block that the code still names. When it is there again, it is compared with where it was seen last.
  If those objects really were deleted, say so (`complete=true`).
- **Another PLC of the same name:** when fewer than a quarter of the objects are the same, nothing is filed and Claude asks. `as` gives a PLC its own name.
- **Two people at once:** the second waits up to 30 seconds for the first. A network drive works too; filing reads each file about three times, so it
  takes longer there.
- **A moved block** did not change: the history goes by the name. The report pairs by name too, so it does not list the move (`offline_compare` by folder shows it as removed and added).
- To take an export out of the history, delete its folder and its `.json` file. The bridge never deletes one.

## What it cannot see

Every answer that touches one of these says so:

- **Inside a library block:** its code, interface and the uses inside it. Its callers and its instance DBs are in the
  export; an instance DB shows the block's interface as it was when the instance was made.
- **Which blocks come from a library,** in an export made block by block (`tia_export_xml`): it saves them like any other block,
  without a library link. Only a VCI export has the `.liblink` files; online, `tia_list_blocks` gives `library_type`.
- **What is not exported:** the hardware configuration, F-parameters, the safety program's signatures and F-runtime
  groups, the blocks TIA Portal keeps under *System blocks* (the F-I/O DBs and the instance DBs of F-instructions such as F_TON or
  ACK_GL; `offline_check what=safety` names those the safety blocks use), and the online state of a PLC. Safety (F) blocks, F-DBs and the safety OB show their code. Every answer about one says it is a safety block that
  the bridge never changes; uses found inside one are marked `safety`, and a compare names the safety blocks that differ.
- **What is not the PLC program:** HMI screens and tags, watch and force tables, technology objects, text lists,
  alarms and AutomationML hardware files in the folder are skipped and named once by `offline_open` under `not_read`,
  with a count; a folder holding only such objects (an HMI device) is not taken for a PLC. `offline_open` says under
  `not_in_export` what an export never holds, and `offline_find_references` and `offline_check` say that a use by the
  HMI or by another PLC does not show.
- **Whether it compiles:** offline mode reads what was exported; it does not compile it.
- **A file it could not read** is listed by `offline_open` under `unreadable`, with the reason (cut or damaged, held
  open by another program, a link to another folder). The rest is answered. Links to other folders (junctions,
  symbolic links) are not followed.

## Limits

- The `.vci` files are read for the language only. The made-up export the tests use imitates them; checking against
  a real VCI export is still open.
- An offline call waits for a TIA Portal call that is still running in the same bridge (one call at a time).
- The first `offline_find_references` of a PLC reads all its files; later searches use what it read.
- Measured on a real PLC of 1,556 exported objects (83 MB): opening 1.7 s, the first search 2.4 s, every object read
  in 19 s altogether, a compare of two exports 2.4 to 4.6 s.
- `offline_check`, measured 2026-12-18 on that PLC and on a made-up one twice its size (2,842 objects, 169 MB),
  three rounds each, in seconds (first call / later calls):

  | Check | Real PLC | Twice the size |
  |---|---|---|
  | open | 1.5 | 2.6 |
  | `written_twice` (reads the cross-reference) | 2.6 / 0.1 | 4.7 / 0.1 |
  | `never_used` | 0.1 / 0.0 | 0.1 / 0.1 |
  | `timers_and_limits` (reads every block once) | 3.3 / 0.0 | 6.4 / 0.0 |
  | `graph` | 0.2 / 0.2 | 0.3 / 0.3 |
  | `why_off` | 0.3 / 0.3 | 0.6 / 0.6 |
  | `call_tree` | 0.4 / 0.4 | 0.8 / 0.8 |
  | `safety` | 0.6 / 0.5 | 1.0 / 1.1 |
  | `all` (after the others) | 0.3 | 0.5 |

  The bridge's memory stays flat from call to call: about 85 MB on the real PLC, 135 MB on the bigger one. What a check
  reads is kept until the folder is opened again, so a check answers from the export as it was opened.
- A long day, measured 2026-12-18: 500 calls of every offline tool and check kind in one bridge, on the real PLC
  with the bigger export open beside it for the compares: 143 s altogether, no error, the slowest call 3.5 s (the first
  `timers_and_limits` and `all`). Memory went up and down between 95 and 194 MB as .NET freed it, with no upward trend
  (115 MB at the end, also after the folder was opened again halfway); handles and threads stayed the same.
- `offline_find_references` with `words=true` finds a place without knowing a name: `operand` = *door station 3*. It searches block, tag and
  member names, block and network titles, steps, transitions and comments, in every language of the export. Capitals, ä/ae, accents, `_` and
  spaces do not matter; 3 finds *ST03*, not *ST30*. Places with all words come first, then blocks with some of them (`words_here`); the hits are
  grouped by block, and `left_out` counts the rest. `words_nowhere` names words nobody wrote. Words are not translated, and a comment may be out of date.
- Where an answer names PLC tags (`offline_find_references`, `written_twice`, `never_used`, `why_off`), `tag_notes`
  gives each tag's address and comment from its tag table once (in the export's language; at most 40 tags, comments
  cut at 80 characters), so the lines themselves stay short.
- With a project open in TIA Portal and an export open offline in the same bridge, each offline answer says which
  export folder it was read from (`answer_from`), each `tia_` answer says it comes from the project in TIA Portal, and
  `tia_status` lists the open export folders.
- PLC constants (user constants in the tag tables, such as `MAX_SPEED`) count as limits when a value is compared
  with one or a timer is preset with one; `timers_and_limits` shows the value next to the name (`"MAX_SPEED" (=1500)`),
  an array sized by one shows it too (`Array[1.."MAX_LEN" (=10)]`), and `offline_compare` lists a constant whose value
  changed under the tag changes (`value 1500 → 1800`).
- An export deep in a shared folder (a path of 260 characters or more) is read like any other, also with Windows' own
  long-path setting off (the default), and names with umlauts, accents or other alphabets (`Förderband`, `Válvula`,
  `Подача`) are shown as written.
- Opening a folder again replaces what was read of it; it stays one open export, however often it is opened.
