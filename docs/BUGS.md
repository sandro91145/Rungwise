# Bugs

One line per bug, to see whether the project gets better (owner, 2026-12-24). `python tools/bug-count.py` checks the list, counts
it by week and puts the numbers on the progress page.

**What counts:** Rungwise did something wrong, for anyone who could have met it in a build of `main`. Not a bug: a wish, a missing feature, a new
layout, a test or a script that fails, a problem in the project itself. A bug found and fixed before its code was pushed is not listed.

| How serious | Meaning |
|---|---|
| **serious** | A wrong or incomplete answer that looks right, lost work, or a guard (safety, backup, read-only, right project) that lets something through |
| **annoying** | Slow, unclear, awkward, or an error that stops you, but nothing wrong is taken for true |
| **small** | Looks or wording |

- **Found by:** `owner` (add "in use" to the text when it was normal work, not a test), `VM` (its tests) or `reviewer`.
- **Origin:** `new` when the code it is in was less than two weeks old, otherwise `old`.
- **Who writes:** the VM adds the line when it finds a bug, and the day and commit when it is fixed. The reviewer checks every rating within
  about an hour and may change it. Between two levels, take the higher one.
- **Reading it:** more bugs in a week can mean harder tests, not a worse program. Look at serious bugs, at bugs the owner meets in use, and at
  new ones.

**Lines 1 to 106 were filled in afterwards** (reviewer, 2026-12-24) from the changelog, the backlog and the commits since 2026-12-04. Their
ratings, origin and who found them are estimates, "found" is mostly the day of the fix, and smaller ones are surely missing.
Commits before 2026-12-20 are in the older, private repository.

| No. | Found | Fixed | How serious | Found by | Origin | What was wrong | Commit |
|---|---|---|---|---|---|---|---|
| 1 | 2026-12-06 | 2026-12-06 | serious | VM | old | Where used: a data type or FB used only in a declaration showed 0 uses | 7ddd4ec |
| 2 | 2026-12-06 | 2026-12-06 | serious | VM | old | Where used: Array DBs of a data type were missing | 350a8e3 |
| 3 | 2026-12-06 | 2026-12-06 | serious | VM | old | Where used: operands in GRAPH step actions were missing | bb9f57c |
| 4 | 2026-12-06 | 2026-12-06 | serious | VM | old | Read-only mode still allowed upgrading a project and closing it with save | 12ed626 |
| 5 | 2026-12-06 | 2026-12-06 | serious | VM | old | Pending changes used by the app and Claude at once: a saved status could be lost, a change applied twice | d7042f0 |
| 6 | 2026-12-06 | 2026-12-06 | annoying | VM | old | tia_create_block and tia_add_call copied one text into every project language | 5cec322 |
| 7 | 2026-12-06 | 2026-12-06 | annoying | VM | old | An object that cannot be read was tried again on every search | 1871d8d |
| 8 | 2026-12-06 | 2026-12-06 | annoying | VM | old | tia_status left out a running TIA Portal V20 | 7cebeac |
| 9 | 2026-12-06 | 2026-12-06 | annoying | VM | old | Lists, searches, backups and pending changes could give answers too big to use | 3c28caa |
| 10 | 2026-12-06 | 2026-12-06 | annoying | VM | old | tia_write_tags stored tags that TIA Portal rejects where they are used | cd586cf |
| 11 | 2026-12-07 | 2026-12-07 | serious | VM | old | A tag TIA Portal refused was counted as written | 6e6a251 |
| 12 | 2026-12-07 | 2026-12-07 | serious | reviewer | new | The faster check could take a fail-safe module without a parameter value for a normal one | 64f867e |
| 13 | 2026-12-07 | 2026-12-07 | serious | VM | old | Safety guards let a change through when TIA Portal did not answer their question | b571daa |
| 14 | 2026-12-07 | 2026-12-07 | serious | VM | old | A pending change could be applied to another project of the same name | 2106dbc |
| 15 | 2026-12-07 | 2026-12-07 | serious | VM | old | Backups of a project copy with the same name were listed and restored as its own | 144a0f6 |
| 16 | 2026-12-07 | 2026-12-07 | serious | VM | old | A tag table was changed without a backup | d91842e |
| 17 | 2026-12-07 | 2026-12-07 | serious | VM | old | An import or a restore replaced a know-how protected block | 8432213 |
| 18 | 2026-12-07 | 2026-12-07 | serious | VM | old | A block no backup can be made of was replaced without asking | 2765493 |
| 19 | 2026-12-07 | 2026-12-07 | serious | VM | old | A tag of a data type counted as one byte, so its overlap with fail-safe I/O was not seen | 2765493 |
| 20 | 2026-12-07 | 2026-12-07 | annoying | VM | old | An apply cut off by a crash still showed as pending, as if nothing had happened | 65ec932 |
| 21 | 2026-12-07 | 2026-12-07 | annoying | VM | old | Two bridges lost each other's log lines and activity entries | dc22c79 |
| 22 | 2026-12-07 | 2026-12-07 | annoying | VM | old | One project opened under two spellings of its path counted as two | 484c37d |
| 23 | 2026-12-07 | 2026-12-07 | annoying | VM | old | A cancelled logon did not end the wait | 6e835bc |
| 24 | 2026-12-07 | 2026-12-07 | annoying | VM | old | Setup's Fix ended in an error without administrator rights | a53a721 |
| 25 | 2026-12-08 | 2026-12-08 | serious | VM | old | Deleting a block did not name a use added just before | b82dd38 |
| 26 | 2026-12-08 | 2026-12-08 | annoying | VM | old | Saved logons could be lost when two bridges saved at once | cbc97df |
| 27 | 2026-12-08 | 2026-12-08 | annoying | VM | old | A bridge updated while it ran still connected, and TIA Portal asked about the old program | 4f28471 |
| 28 | 2026-12-08 | 2026-12-08 | small | VM | old | A failed write left the folder it had made | e049fcc |
| 29 | 2026-12-10 | 2026-12-10 | serious | VM | old | Read-only did not hold in the app: it could still apply and restore | 9478696 |
| 30 | 2026-12-10 | 2026-12-10 | annoying | VM | old | A written data type stayed "not compiled" | ef6d4d4 |
| 31 | 2026-12-10 | 2026-12-10 | annoying | VM | old | Two bridges lost entries of the change log and the remembered folders | e9f0dc3 |
| 32 | 2026-12-10 | 2026-12-10 | annoying | VM | old | A refused Openness access was reported as "nobody answered" | 4b2aa0d |
| 33 | 2026-12-10 | 2026-12-10 | annoying | VM | old | With read-only and review mode both on, the app and Claude were told the wrong one | c3f4b78 |
| 34 | 2026-12-10 | 2026-12-10 | small | VM | old | Read-only answered "Unknown tool" for a tool it leaves out | 1b7760a |
| 35 | 2026-12-10 | 2026-12-10 | small | VM | old | A killed bridge left temporary files behind | 7433597 |
| 36 | 2026-12-10 | 2026-12-13 | serious | reviewer | new | A data type's size was kept between calls, so the fail-safe I/O check could use an old one | afa72a6 |
| 37 | 2026-12-14 | 2026-12-14 | serious | VM | old | A failed write could say "Nothing was changed" after a real change | c953e11 |
| 38 | 2026-12-14 | 2026-12-14 | serious | VM | old | Tags TIA Portal refused, or a source it did nothing for, still counted as a success | 0ce53ec |
| 39 | 2026-12-14 | 2026-12-14 | serious | VM | old | An import or a restore replaced a tag table without a backup | c901522 |
| 40 | 2026-12-14 | 2026-12-14 | serious | VM | old | Bool arrays with more dimensions were measured too short in front of fail-safe I/O | a7f5106 |
| 41 | 2026-12-14 | 2026-12-14 | annoying | VM | old | Arguments in the wrong shape gave an unclear error | 9884567 |
| 42 | 2026-12-14 | 2026-12-14 | annoying | VM | old | A pending change read while another program rewrites it could look empty | 4dbfff3 |
| 43 | 2026-12-14 | 2026-12-14 | annoying | VM | old | tia_add_call left an instance DB behind when the call was wrong | a903a1e |
| 44 | 2026-12-14 | 2026-12-14 | annoying | VM | old | tia_write_source had made the blocks before it refused the number | 552d60c |
| 45 | 2026-12-14 | 2026-12-14 | annoying | VM | old | A big fail-safe block came in one answer of up to 700 KB | 5b97cfd |
| 46 | 2026-12-14 | 2026-12-14 | annoying | VM | old | A big GRAPH sequence showed only the names of its steps | 1af8812 |
| 47 | 2026-12-14 | 2026-12-14 | small | owner | old | Cut-off text in the app's lists could not be read | b0e54ff |
| 48 | 2026-12-14 | 2026-12-14 | small | VM | old | A block only compiled to be read was reported as a change | 7a8aa4f |
| 49 | 2026-12-17 | 2026-12-17 | annoying | VM | old | Three networks of a long STL block came back as 104 KB | dc6b647 |
| 50 | 2026-12-17 | 2026-12-17 | annoying | VM | old | A tag array with a constant as its bound was refused near fail-safe I/O | 99a59ce |
| 51 | 2026-12-18 | 2026-12-18 | annoying | VM | new | The offline compare reported changes that were only layout in SCL | f15c5ab |
| 52 | 2026-12-18 | 2026-12-18 | annoying | VM | new | Offline: files deeper than 260 characters were not read in the app | 1afa2ab |
| 53 | 2026-12-20 | 2026-12-20 | serious | VM | new | why_off: a trace ended at a timer, "not in the export" | 74cc2ff |
| 54 | 2026-12-20 | 2026-12-20 | serious | VM | new | why_off: a network that a jump passes over was not said to be skipped | 74cc2ff |
| 55 | 2026-12-20 | 2026-12-20 | serious | VM | new | why_off: a condition fixed to FALSE was not said to be never true | 74cc2ff |
| 56 | 2026-12-20 | 2026-12-20 | annoying | VM | new | why_off: a plant input that a test block also writes was not named as an input | 74cc2ff |
| 57 | 2026-12-20 | 2026-12-20 | annoying | VM | new | why_off: it did not say where the writing block is called | 74cc2ff |
| 58 | 2026-12-20 | 2026-12-20 | annoying | VM | old | A big SCL, DB or data type source came in one answer of over 90 KB | 74cc2ff |
| 59 | 2026-12-20 | 2026-12-20 | annoying | VM | old | A big STL block opened without its code in the app | 74cc2ff |
| 60 | 2026-12-20 | 2026-12-20 | annoying | VM | new | Offline showed comments in the wrong language, and called another language's text a change | 16a2e4a |
| 61 | 2026-12-20 | 2026-12-20 | serious | VM | new | Offline compare: a damaged file counted as a removed block, also a safety block | 56ec576 |
| 62 | 2026-12-20 | 2026-12-20 | serious | VM | new | Offline: an export some folders deeper opened as a PLC, and its safety program showed as changed | 56ec576 |
| 63 | 2026-12-20 | 2026-12-20 | serious | VM | new | Offline: half an SCL file was read as a whole block | 56ec576 |
| 64 | 2026-12-20 | 2026-12-20 | serious | VM | new | Offline: "no uses" or "not written" did not say that files were missing | b1c678b |
| 65 | 2026-12-20 | 2026-12-20 | serious | VM | new | Offline compare: a V20 to V21 upgrade showed 102 changed blocks and a changed safety program | c1a0c5e |
| 66 | 2026-12-20 | 2026-12-20 | small | VM | new | The release candidate called itself 0.15.0, like the final version | c1a0c5e |
| 67 | 2026-12-20 | 2026-12-20 | annoying | VM | old | tia_status left out a refused access while an export was open | b7fdca5 |
| 68 | 2026-12-20 | 2026-12-20 | annoying | VM | old | With two PLCs, the app showed the same block of both as one | 90bdfec |
| 69 | 2026-12-20 | 2026-12-20 | serious | VM | old | Where used: an address showed 0 uses when the program uses its tag | 9de7562 |
| 70 | 2026-12-21 | 2026-12-21 | serious | VM | new | The offline safety check and compare did not say that DBs under System blocks are missing | 9162c0d |
| 71 | 2026-12-21 | 2026-12-21 | annoying | VM | old | A block under System blocks was "not found", with advice that does not help | 04a3006 |
| 72 | 2026-12-21 | 2026-12-21 | small | VM | new | Offline answers repeated a tag name as typed, not as the project writes it | 05e5f0c |
| 73 | 2026-12-21 | 2026-12-21 | annoying | VM | old | Old caches and finished changes were never deleted | aadb02a |
| 74 | 2026-12-21 | 2026-12-21 | annoying | VM | old | The app's buttons did not work with the keyboard | c66a6c6 |
| 75 | 2026-12-21 | 2026-12-21 | annoying | VM | old | At 150% scaling the app and setup were bigger than the screen | c66a6c6 |
| 76 | 2026-12-21 | 2026-12-21 | annoying | VM | new | A changed F-DB start value was listed under values, not under safety | 3153753 |
| 77 | 2026-12-21 | 2026-12-21 | annoying | VM | old | With another program's access window open, the bridge asked to allow itself again | 76e8cb6 |
| 78 | 2026-12-21 | 2026-12-21 | serious | VM | new | Offline answers came from the old files after a new export into the same folder | 7d4239c |
| 79 | 2026-12-21 | 2026-12-21 | annoying | VM | old | A damaged search cache made every search fail | b5a2a77 |
| 80 | 2026-12-21 | 2026-12-21 | small | VM | old | An error named the wrong setting for the Openness path | 6325efb |
| 81 | 2026-12-22 | 2026-12-22 | annoying | VM | old | Reading an SCL block by network gave 907 KB | 592403e |
| 82 | 2026-12-22 | 2026-12-22 | annoying | VM | new | With the smaller limit, a compare listed 1 of 235 changed objects on its first page | e52365e |
| 83 | 2026-12-22 | 2026-12-22 | serious | VM | old | A bit or byte of an operand lost its address: #mask.%X0 read as #mask | cc4fa17 |
| 84 | 2026-12-22 | 2026-12-22 | serious | VM | old | STL left out what a call compares: greater than and less than read the same | cc5a46b |
| 85 | 2026-12-22 | 2026-12-22 | serious | VM | new | A safety acknowledgement was "not written by the PLC", though a call wires it | 034fa09 |
| 86 | 2026-12-22 | 2026-12-22 | annoying | VM | new | Half of the fixed interlocks listed were message blocks, not interlocks | 034fa09 |
| 87 | 2026-12-22 | 2026-12-22 | annoying | VM | old | When TIA Portal closed during a call, the answer told you to fix correct code | 2419501 |
| 88 | 2026-12-22 | 2026-12-22 | serious | reviewer | old | Changes applied but never saved still showed as applied after a crash | d3e557f |
| 89 | 2026-12-22 | 2026-12-22 | serious | VM | old | The --read-only option did not reach the app: it could still apply and restore | e5ac84a |
| 90 | 2026-12-22 | 2026-12-22 | serious | reviewer | new | With TIA Portal run as administrator, applied changes could go back to waiting | 4f1382e |
| 91 | 2026-12-22 | 2026-12-22 | annoying | reviewer | new | A project on a server that is off could freeze the app again and again | 4f1382e |
| 92 | 2026-12-22 | 2026-12-22 | annoying | VM | new | Closing without saving offered 103 old versions of six blocks again | 478577b |
| 93 | 2026-12-22 | 2026-12-22 | serious | VM | old | A block replaced during a search was left out of the answer without a word | b60fc5f |
| 94 | 2026-12-22 | 2026-12-22 | annoying | VM | old | Listing one tag table took 30 s every few minutes | 8cac1a2 |
| 95 | 2026-12-22 | 2026-12-22 | small | reviewer | old | The Change column in Pending changes was cut off | 21fd626 |
| 96 | 2026-12-22 | 2026-12-24 | serious | VM | old | An argument a tool does not have is ignored without a word, so a list looks filtered | 4a9b5f4 |
| 97 | 2026-12-22 | 2026-12-24 | annoying | VM | old | A lost change is still marked as changed in the app | 2a80a84 |
| 98 | 2026-12-22 | 2026-12-24 | annoying | VM | old | A tag table with many data types takes 21 s to list | a6658b0 |
| 99 | 2026-12-22 | 2026-12-24 | small | VM | old | A write on a big project looks for a free block number twice, about 3 s | bb8c2b7 |
| 100 | 2026-12-23 | 2026-12-24 | annoying | owner | new | Worth a look: a finding opens its block at network 1, not at the network it names | 846ecfd |
| 101 | 2026-12-23 | 2026-12-24 | annoying | owner | new | Worth a look: the list ends at "and 3 more" with no way to see the rest | 846ecfd |
| 102 | 2026-12-23 | 2026-12-24 | annoying | owner | old | After Enter opens a block, you cannot see where the keyboard focus is | 6975a93 |
| 103 | 2026-12-23 | 2026-12-24 | annoying | owner | old | Opening a block showed only "Loading" for more than 9 seconds | 6975a93 |
| 104 | 2026-12-23 | 2026-12-24 | small | owner | old | Escape does not close Open project | 6975a93 |
| 105 | 2026-12-23 | 2026-12-24 | small | owner | old | White areas in the lists of the dark theme | 6975a93 |
| 106 | 2026-12-23 | 2026-12-24 | small | owner | old | Several tabs carry the same name | 6975a93 |
| 107 | 2026-12-23 | 2026-12-24 | small | VM | new | The ticket table still said "only on the left" in some rows, and one row was named just "tags" | 846ecfd |
| 108 | 2026-12-23 | 2026-12-24 | annoying | VM | old | Compare of exports: a system data type (`IEC_TIMER`) was named as missing, so a complete export could be called incomplete | 6975a93 |
| 109 | 2026-12-23 | 2026-12-24 | annoying | VM | old | Compare of exports: "library blocks have another version" although one export only has links instead of the blocks | 6975a93 |
| 110 | 2026-12-24 | 2026-12-24 | serious | reviewer | new | App, compare of exports: with the newer export picked first, the sides said Before and After but the changes read backwards (3 → 1) | e076886 |
| 111 | 2026-12-24 | 2026-12-24 | annoying | reviewer | new | App: a last used folder on a server that is off froze the window when opening an export | e076886 |
| 112 | 2026-12-24 | 2026-12-24 | serious | VM | old | Importing a PLC data type over a library type instance was not refused; TIA Portal then silently cuts its link to the library | 40104f5 |
| 113 | 2026-12-24 | 2026-12-24 | serious | VM | old | tia_edit_networks: a network replaced with XML in one language lost its title and comment in the project's other languages | aebc01a |
| 114 | 2026-12-24 | 2026-12-24 | serious | VM | old | tia_write_source over an existing block dropped its comments and titles in the project's other languages without a word | aebc01a |
| 115 | 2026-12-24 | 2026-12-24 | small | VM | old | tia_list_tags could show a comment in another language than the editing language | aebc01a |
| 116 | 2026-12-24 | 2026-12-24 | small | VM | old | Compare in a narrow window: a single changed interface member was half hidden behind the scroll bar | 6975a93 |
| 117 | 2026-12-24 | 2026-12-24 | small | VM | old | Offline: an export that lacks only safety blocks of a library was told to be exported again, which may change nothing | 4a9b5f4 |
| 118 | 2026-12-24 | 2026-12-24 | serious | reviewer | old | tia_import_xml over a block or data type dropped its comments and titles in the languages the new XML does not have, without a word | bb8c2b7 |
| 119 | 2026-12-24 | 2026-12-24 | serious | VM | old | The compare of two very long texts (over about 5,000 lines each) called nearly every line changed, equal ones too: 50 new start values in a big DB read "10648 lines changed" | a6658b0 |
| 120 | 2026-12-28 | 2026-12-28 | annoying | VM | old | At 125 % to 200 % Windows scaling only the texts of the app grew: texts in the drawings were cut off, columns, tabs and icons stayed small, and on a laptop at 150 % three buttons were hidden | fd080c6 |
| 121 | 2026-12-28 | 2026-12-28 | annoying | VM | old | In a narrow window of the app the buttons for files and export folders were hidden behind Review, at any scaling | fd080c6 |
| 122 | 2026-12-28 | 2026-12-28 | annoying | VM | old | Setup on a screen too low for it (a laptop at 150 % scaling): the box with what the install says was below the edge of the window and could not be reached | 8a30be3 |
| 123 | 2026-12-28 | 2026-12-28 | small | VM | old | The side by side compare of code had white scroll bars in the dark theme | 4067903 |
| 124 | 2026-12-28 | 2026-12-28 | annoying | VM | old | After connecting, the header of the app said "no project" for as long as a big project was being read, 10 s and more | 142ef41 |
| 125 | 2026-12-28 | 2026-12-28 | annoying | owner | old | TIA Portal's Openness access window opened behind Claude Desktop, and nothing but Claude's text, up to 40 s later, told the user to look for it | 5f25d01 |
| 126 | 2026-12-28 | 2026-12-28 | small | owner | old | With no TIA Portal running, the status line of the app said "No TIA Portal V21 is running" to someone who uses V20 | b4dc4a5 |
| 127 | 2026-12-28 | 2026-12-28 | annoying | owner | old | A failed change in the list began with the technical "Error when calling method…", and the real reason was cut off | b4dc4a5 |
| 128 | 2026-12-28 | 2026-12-28 | annoying | owner | old | The block list described 500 rows and sent the 155 that fit, and checked 100 blocks for "compiled" without being asked: part of a first answer that took 4 minutes | 27aa1c5 |
| 129 | 2026-12-28 | 2026-12-28 | serious | VM | old | tia_list_blocks with a folder also listed and counted folders whose name only starts the same: `Line 1` gave the blocks of `Line 10` too | 915049f |
| 130 | 2026-12-28 | 2026-12-28 | annoying | VM | old | *Why is it off* offline: the output of a timer called in SCL was "a library block, look inside it in TIA Portal", though its call stood two lines above | 9827440 |
| 131 | 2026-12-28 | 2026-12-28 | small | VM | old | *Why is it off* offline: a number at `%MD104` was called "a memory bit" and perhaps clock memory | 9827440 |
| 132 | 2026-12-29 | 2026-12-29 | annoying | VM | old | *Why is it off* offline: a block's own name (`#fault`) was "set by its caller", though the block writes it itself; the count above it mixed every block that has such a name | 0cc0a39 |
| 133 | 2026-12-29 | 2026-12-29 | serious | VM | old | *Why is it off* offline: an inverted input of a coil, timer, jump or call, and an inverted box output, were not said: "on when X" where it is "on when NOT X" (80 such coils in two real exports); the GRAPH check could call a transition "always true" that is never true | 0cc0a39 |
| 134 | 2026-12-29 | 2026-12-29 | annoying | VM | old | FBD drawing: the circle at an inverted output of a box was missing | 0cc0a39 |
| 135 | 2026-12-29 | 2026-12-29 | small | VM | old | *Why is it off* offline: a bit wired to an in/out parameter of a call got no condition and no hint where to look | 0cc0a39 |
| 136 | 2026-12-29 | 2026-12-29 | annoying | VM | old | With TIA Portal waiting at its own *Log on* window, every tool said "no TIA Portal is running. Start TIA Portal": that would have started a second one | 3423d79 |
| 137 | 2026-12-29 | 2026-12-29 | annoying | VM | old | On a project that is not compiled (just upgraded) every search for references compiled and read the same 26 blocks again, about 90 s each time | 3423d79 |
| 138 | 2026-12-29 | 2026-12-29 | small | VM | old | After TIA Portal closed, while the user was starting it with another project, every tool said to open the old project again | ab90747 |
| 139 | 2026-12-29 | 2026-12-29 | serious | VM | old | Reading a LAD, FBD or GRAPH block that is not compiled compiled it first, safety blocks too and also with `--read-only`: one search on a project just upgraded compiled 250 blocks | ddebf72 |
| 140 | 2026-12-29 | 2026-12-29 | serious | VM | old | With the disk full, a block that could not be backed up was refused, but Claude was told to go on without a backup if the user agrees; a change staged with that consent was then applied without one | 1eae219 |
| 141 | 2026-12-29 | 2026-12-29 | serious | VM | old | Setup wrote Claude Desktop's settings file in place: with the disk full it could be left cut or empty (its .bak stayed) | 1eae219 |
| 142 | 2026-12-29 | 2026-12-29 | annoying | VM | old | With the disk full, half a backup file stayed in the backups folder (never listed, but it looks like one), and half a line in the change log swallowed the next one | 1eae219 |
| 143 | 2026-12-29 | 2026-12-29 | annoying | VM | old | A change that was applied while the disk filled up was reported as failed, though it was in TIA Portal | 1eae219 |
| 144 | 2026-12-29 | 2026-12-29 | annoying | reviewer | old | *Install / Update* gave Claude Desktop a second bridge, perhaps of another version, when the extension was already installed | 7793f75 |
| 145 | 2026-12-29 | 2026-12-29 | annoying | reviewer | old | *Add as Claude Desktop extension*, started from a newer build, made an extension of the older installed version and did not name the version | 7793f75 |
| 146 | 2026-12-29 | 2026-12-29 | annoying | owner | old | After *Uninstall* with the extension still there, setup said that Claude Desktop loses the TIA Portal tools, and its advice was *Install / Update*, which brings the second bridge back | 7793f75 |
| 147 | 2026-12-29 | 2026-12-29 | annoying | VM | new | A waiting change whose backup did not fit on a full disk said "try again" but was marked failed, so it had to be staged again | cbac021 |
| 148 | 2026-12-29 | 2026-12-29 | serious | VM | old | A search with the disk full answered "count 0" for a block that is used, with "This answer is complete" next to it: the unread blocks were only named further down | cbac021 |
| 149 | 2026-12-29 | 2026-12-29 | annoying | VM | old | A block a search could not read because the disk was full was left out of every search for 10 minutes, also with room again | cbac021 |
| 150 | 2026-12-29 | 2026-12-29 | serious | reviewer | new | The new check for a tag assigned twice in one SCL block said "the first has no effect" also when a block called in between can read the tag | 25c7bf1 |
| 151 | 2026-12-29 | 2026-12-29 | annoying | reviewer | new | Bug 147 was fixed for blocks only: a waiting tag change whose backup did not fit on a full disk was still marked failed | 25c7bf1 |
| 152 | 2026-12-29 | 2026-12-29 | annoying | reviewer | new | A port's partner in a station whose name has a slash (TIA Portal's own "S71500/ET200MP station_1") was named only "S71500", and *Go to the partner* stayed grey | 820c636 |
| 153 | 2026-12-29 | 2026-12-29 | serious | reviewer | new | The change history's report for a ticket said "Removed" for a block that was only moved to another folder | 820c636 |
| 154 | 2026-12-29 | 2026-12-29 | serious | VM | new | A damaged project archive (400 changed bytes in the project's data) was opened as if it were good: TIA Portal does not check it, and the bridge did not either | 33b49e2 |
| 155 | 2026-12-29 | 2026-12-29 | annoying | VM | new | After a cancelled log on to a protected project from an archive, the answer called the completely unpacked project incomplete and said to delete it | 33b49e2 |
| 156 | 2026-12-29 | 2026-12-29 | small | VM | new | An archive made without compression is a folder, and the answer was only "Project file not found" | 33b49e2 |
| 157 | 2026-12-29 | 2026-12-29 | serious | VM | new | Deleting a tag table whose user constants are still used was not refused and said "no known uses": only its tags were looked for | 8bba6cb |
| 158 | 2026-12-29 | 2026-12-29 | serious | VM | old | Importing or restoring a tag table can change or remove a constant that the safety program uses: the safety guard only looks at tags on fail-safe I/O | 1454ce6 |
| 159 | 2026-12-29 | 2026-12-29 | annoying | reviewer | new | The list of all tag tables had no limit for constants: many tables with constants made one very long answer | a9318a1 |
| 160 | 2026-12-29 | 2026-12-29 | serious | VM | old | A user constant used in a LAD, FBD or STL network was not found: a search said no uses, and a tag table with it was deleted with "no known uses" | 1454ce6 |
| 161 | 2026-12-29 | 2026-12-29 | serious | reviewer | old | A tag table with & in its name was not recognised when it was imported: its constants and fail-safe tags could be changed or removed past the safety guard | 8f76073 |
| 162 | 2026-12-29 | 2026-12-29 | serious | reviewer | new | A constant's name given with a space in front or behind was changed past the safety guard, without naming its uses and without a backup | 8f76073 |
| 163 | 2026-12-29 | 2026-12-29 | serious | reviewer | old | A tag that a safety block uses can get another address or data type, or be removed: the safety guard only looks at tags on fail-safe I/O | 888b464 |
| 164 | 2026-12-29 | 2026-12-29 | serious | VM | old | A tag whose name looks like an address (M10) or has a dot in it was not found by the check before deleting: its tag table was deleted with "no known uses" | 888b464 |
| 165 | 2026-12-29 | 2026-12-29 | annoying | reviewer | new | A new module stayed in the station when the check after plugging it stopped with an error of the bridge itself | 402795e |
| 166 | 2026-12-29 | 2026-12-29 | annoying | VM | new | A module added to an ET 200SP without a slot went behind the server module, where the real station cannot have one; and nothing was said when a slot left a gap in the rack, with which TIA Portal does not compile the hardware | dd74d64 |
| 167 | 2026-12-29 | 2026-12-29 | serious | VM | old | The PROFIsafe modules of a PN/PN coupler have no F-address, so the safety guard took their addresses for standard I/O: a tag on them could be written | dcf1453 |
| 168 | 2026-12-29 | 2026-12-29 | annoying | VM | new | The first fix for 167 also took the normal transfer modules of a PN/PN coupler for fail-safe, so ordinary tags on them were refused | dcf1453 |
| 169 | 2026-12-29 | 2026-12-29 | annoying | owner | new | Archive of a protected project: after a wrong password the project was unpacked but not opened, with "The argument 'path' cannot be a relative path"; it had to be opened in a second call (in rc.3) | 1c12d5a |
| 170 | 2026-12-29 | 2026-12-29 | serious | owner | new | The module list marks a module as fail-safe as a whole when only one part of it is: a valve terminal's ordinary coil outputs look fail-safe too (the safety guard goes by part and is not affected) | 2669367 |
| 171 | 2026-12-29 | 2026-12-29 | serious | owner | new | The port list gives an unconnected fibre port the cable "FO_Standard_Cable_9", while TIA Portal shows no cable name there | 2a9c5a8 |
| 172 | 2026-12-29 | 2026-12-29 | annoying | owner | new | The ports of plug-in modules came last, out of order (P4, P3, P1, P2 after P16) and without their interface's name, in the Ports drawing and in the port list | 290104f |
| 173 | 2026-12-29 | 2026-12-29 | small | owner | new | The Ports drawing showed the plug-in ports of a switch twice: as ports, and as modules 1 to 4 beside it | cc35fe3 |
| 174 | 2026-12-29 | 2026-12-29 | annoying | reviewer | new | Worth a look named open inputs though the calls that wire them pass only their own instance DB's value, which nothing writes: three of five on real projects were false alarms | 9d8ee64 |
| 175 | 2026-12-29 | 2026-12-29 | annoying | VM | new | A plugged submodule of a GSD device (an IO-Link port) was listed with slot 0 or 1 as if it were a module of the station, and drawn as a module beside it: two different masters' ports had the same slot | b8cc54b |
| 176 | 2026-12-29 | 2026-12-29 | serious | reviewer | new | tia_set_network knew an IO system by its name only: with two controllers whose IO systems have the same name, an address was checked against the wrong controller, so a right one was refused or a wrong one let through | 3449a73 |
| 177 | 2026-12-30 | 2026-12-30 | serious | reviewer | new | The list of ports counted two IO systems of the same name as one: stations of a system without a drawn topology were named as left out of the other one, or a station really left out was not named | f27338d |
| 178 | 2026-12-30 | 2026-12-30 | annoying | VM | new | After a network setting or a device in an IO system was put back completely, the answer still warned that TIA Portal may have changed part of it and to restore a backup | caf912e |
| 179 | 2026-12-30 | 2026-12-30 | small | VM | new | The line under a drawing in the Ports tab was cut off at the edge, also when it said that the ports of an IO-Link master cannot be shown one by one | 25844b1 |
| 180 | 2026-12-30 | 2026-12-30 | small | VM | new | The Ports drawing kept two scroll bars although it fitted, once the window had been smaller | e5767e2 |
| 181 | 2026-12-30 | 2026-12-30 | small | VM | new | The new drawing of the ET 200SP head was never used in the app: it looked for the adapter among the drawn modules, where a real project does not have it | 1678cbc |
| 182 | 2026-12-30 | 2026-12-30 | serious | VM | new | The new comparison of tags and hardware called modules unused that the program reaches by the hardware identifier of a part inside them (8 of 20 on a real project) | b8977f8 |
| 183 | 2026-12-30 | 2026-12-30 | small | VM | new | The terminals of the F-PM-E were drawn too small in a station's second row, their names cut off | 7c6839f |
| 184 | 2026-12-30 | 2026-12-30 | serious | VM | new | "Why is it off" described a self-holding contact in LAD instead of the coil: a motor that holds itself was "on when TRUE" | d91c63a |
| 185 | 2026-12-30 | 2026-12-30 | serious | VM | new | "Why is it off" said of a block that SCL calls through its instance DB that no block calls it and it never runs | d91c63a |
| 186 | 2026-12-30 | 2026-12-30 | serious | VM | new | "Why is it off" left out the IF round a timer called in SCL, so a condition was missing from the answer | d1459ad |
| 187 | 2026-12-30 | 2026-12-30 | serious | VM | new | The call tree left out calls that SCL inside a LAD or FBD block makes to a member of its own: of 333 function blocks in three exports 6 had too few callers, 2 of them none | c6ce3ef |
| 188 | 2026-12-30 | 2026-12-30 | annoying | VM | new | "Why is it off" said of a stored value of a sequence that nobody writes "written by the HMI, another PLC, or online" instead of what it is | c6ce3ef |
| 189 | 2026-12-30 | 2026-12-30 | serious | VM | old | The chart of a GRAPH block in the app let all paths of a branch meet at one place. Where they meet one after the other (17 of 83 sequences in four exports) it showed a wrong meeting point, and what follows as a separate piece | 370cf0a |
| 190 | 2026-12-30 | 2026-12-30 | serious | owner | new | Offline: comments came in one language chosen for the whole export, also where that one was never maintained: robot signals of a sequence had the template's English text ("finished Gluing 2") in place of what the German comment says ("in position, take part 1") | 9167052 |
| 191 | 2026-12-30 | 2026-12-30 | annoying | VM | new | Turning a signal into its opposite was offered in LAD at the input of a called block too, where TIA Portal does not take it: the change failed when it was applied, the block stayed as it was | 7e1a34a |
| 192 | 2026-12-30 | 2026-12-30 | serious | reviewer | old | Connected to TIA Portal: titles and comments of a block came in the first language of its export and not in the project's editing language, so texts left over from a template could be shown (app and `tia_read_networks`) | ea3fd9c |
| 193 | 2026-12-30 | 2026-12-30 | annoying | VM | new | A new contact in front of one of several coils on the same line (tia_edit_networks, add) stood at the end of the parts list, which TIA Portal does not take: the change failed when it was applied, the block stayed as it was | 5cc18b7 |
| 194 | 2026-12-30 | open | annoying | VM | new | `tia_read_networks` on a data block answers "has only 0 networks" and not its title, comment, author and version, which `tia_edit_networks` can set there |  |
| 195 | 2027-01-02 | open | annoying | reviewer | old | The compare of a GRAPH block marks unchanged actions, arrows and steps as changed when a step was put in above them: the pieces are compared by their place in the drawing (seen on the owner's picture of a pending change; the list in words is right) |  |
| 196 | 2027-01-02 | 2027-01-02 | annoying | owner | new | A step put into a GRAPH block whose steps are retentive was refused when it was applied ("different retentivity settings"): the new step and transition were not made retentive like the others. The block stayed as it was | e32f82e |
| 197 | 2027-01-02 | open | serious | reviewer | old | After two changes of a GRAPH block one after the other, *Compare with before* in the app listed only the first, while the bar above it counted both (seen on the owner's picture; cause not known, the compare itself names both) |  |
| 198 | 2027-01-02 | 2027-01-02 | small | reviewer | new | The window *Tags and addresses* called a socket of an ordinary digital input module an "IO-Link port" (seen on the owner's picture; the addresses, tags and pins were right) | b7591fd |
| 199 | 2027-01-02 | 2027-01-02 | small | owner | new | The names of the ports on the cables of the network map were too small to read well: a big network is drawn at 60 %, which left them about 6 pixels | b7591fd |
| 200 | 2027-01-02 | 2027-01-02 | annoying | owner | new | Asked to draw a sequence to print, Claude wrote a long page of text itself instead of using Rungwise's drawing: the tool's text spoke only of a table | e630ec9 |
| 201 | 2027-01-02 | 2027-01-02 | serious | owner | new | Claude Desktop did not load `offline_sequence_table` and `tia_write_source` at all, without a word to the user: a yes/no argument without a description was sent as an empty value, which a client refuses | d49557d |
