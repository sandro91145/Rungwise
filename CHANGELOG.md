# Unreleased

**Title, comment, author and version of a block:** "Write into the block's comment what we changed and set version 1.3" now sets just that, for every kind of block that can be edited, also SCL and data blocks, and title and comment of a single network. Other languages stay, and the logic is not touched. Claude may offer it after a change but never does it unasked. An author or a version that TIA Portal takes without a word, but with which the block no longer compiles, is refused. The compare in the app names these changes too; until now it said "no differences".

**One step more or less in a GRAPH sequence:** "Put a step for the cylinder after step 7" now adds one step with its transition, and Claude can take one out again. The structures in the block's interface come and go with it; TIA Portal itself leaves old ones behind without a word. The new ones are retentive when the others are. Not at a branch or a jump, not the initial step, and not a step the block's own logic reads: then it says why. The instance DB changes, so the sequence starts anew after the next download.

**Titles and comments in the language TIA Portal shows:** connected, a block in the app, its backup, a waiting change, the networks Claude reads and the titles in a list of uses now come in the project's editing language. Until now the first text of the export was shown, which could be a leftover of a template. Where a text is missing in that language, the first one there is stands in for it. What is written back to TIA Portal is unchanged.

**One condition more or less in LAD and FBD:** "The motor may only start when the guard is closed" now puts one contact (in FBD one input of the AND) in the right place, and "take the door out of that condition" removes one. The bridge builds the wires, evaluates the new network beside the old one, and shows the condition before and after. When it is not clear whether a whole coil or only one parallel branch is meant, it lists the choices and changes nothing.

**Offline: comments in the language somebody maintains.** An export was shown in one language chosen for all of it, even when only a template had filled that one in, so a robot signal could carry a wrong meaning. Now the language with clearly more different texts in the tag tables is shown, and `offline_open` says which one and why ("comments in German: 714 different texts in the tag tables, English 453"). `language` there chooses another. Two exports are compared in one language.

**Shorter words in a sequence:** a signal of a robot or device now reads "Robot_1: in position, take part 1" and no longer begins with the comment of its whole interface. A comment that many signals share says nothing about any of them, so their name stands there instead. The full table keeps everything.

**The conditions in the drawing of a sequence are drawn in FBD:** `&` and `≥1` boxes at the transition with the signals below each other, a small circle for NOT, a group as a box in the box. One signal alone needs no box. At most eight lines are drawn at one transition, then "+ 2 more signals"; what is nested deeper is counted ("one of 3 conditions with 6 signals"). The first page explains the signs.

**One operand in LAD and FBD:** "Use the other sensor in network 7", "make the time 3 seconds" or "make that contact normally closed" now changes exactly that place and leaves every other character of the block as it is. The bridge refuses an operand that does not exist or has another data type, lists the places when there are several, and says when an output is also written elsewhere.

**Fixed: the chart of a GRAPH block in the app** let all paths of a branch meet at one place. Where some meet earlier than others, the meeting point was wrong and the rest of the sequence stood beside it as a separate piece. Now every line leads where the block leads.

**A printed sequence is a drawing.** `offline_sequence_table` with a file name ending in `.html` now draws the GRAPH sequence as in the editor: steps with their actions, transitions with their condition, branches, parallel paths and jumps. A4 upright, split only between steps, every jump with its step and page. Paths that have no room side by side go on as a part of their own, never cut off. Faults are marked with "!". The short table stays in the chat and in the `.csv`; `full=true` stays the full table.

**A map of the network.** *Map of the network* in the *Ports* tab shows controllers, switches and devices with the cables of the topology between them and the ports at both ends. Point at a device: a cross marks what loses its way to the controller when it fails. Press it to open it. There are a search and a zoom; devices without a cable stand apart, by IO system. It shows the project, not the real cabling.

**Modules without an exact drawing stand upright.** In the *Ports* tab a module or field block whose real front is not known here is now tall and narrow, its ports numbered from top to bottom in two columns, not a wide box. Modules with their real front keep their size.

**What changed in the hardware?** Ask Claude to keep the hardware of the project in a file, and later to compare (`tia_hardware_changes`): stations gone, new or renamed, modules replaced, moved or taken out, firmware, I/O addresses, IP addresses and PROFINET names, IO systems, ports and cables, each in one line, fail-safe parts first. A renamed station is recognized by its other data, and what it was recognized by is said. A file from another project is refused. The file stays where you put it.

**A sequence as a table to read or print.** Ask Claude for the table of a GRAPH block, or of all in a folder (`offline_sequence_table`, on an export). It is short: what each step does and when it goes on, one line for each way out, comments in place of tag names, long conditions shortened and marked (*+ 4 more*, *one of 5 conditions*), and a last line that says what is not shown. The full table (`full=true`) has everything: where a step comes from, every condition whole, times, supervision, interlock, the names, and what runs always. Up to 60 lines come in the chat. **Fixed:** the call tree left out calls that SCL inside a LAD or FBD block makes to a member of its own, so a block could look as if fewer blocks, or none, called it.

**The I/O list for Excel.** *I/O list for Excel...* in the *Ports* tab, or Claude (`tia_write_io_list`), writes one CSV file for a PLC or a station: address, tag, comment, station, module, socket, pin, and where the program uses it. A structure says which bytes it covers. Channels without a tag and tags without a module have their own line. A socket that is not known stays empty. Names such as *-KF1* stay text (an apostrophe stands before them), and a file that exists is replaced only when you say so.

**Find a place by words.** "Where is the door of station 3 handled?" needs no tag name any more: `offline_find_references` with `words=true` searches names, titles, steps and comments of an export in every language, the best places first, grouped by block. It says which words nobody wrote, and it calls a comment a comment.

**One housing is drawn as one housing.** In the *Ports* drawing the door modules MGB, the key panel KP32F, the drive 8400 protec and the PN/PN coupler no longer have their data areas (*Keys/Leds*, *PROFIsafe*) beside them like plugged-in modules. A place under the housing, *I/O: 3 slots*, opens all addresses and tags by slot. Field blocks have it too, so that their own inputs and outputs can be pressed.

**Two more field blocks and a laser scanner are drawn after their documents**: Murrelektronik 555280 and 555290, and the Keyence SZ-V32N seen from above. On the two field blocks *I/O* lists every socket and pin with its address and tag.

**Change one step or transition of a GRAPH block.** "Add the sensor to the transition after step 7" no longer needs a new block: `tia_read_networks` lists the steps and transitions of a GRAPH block and reads single ones (`part`: *S7*, *T3*), and `tia_edit_networks` replaces them: conditions, interlock, supervision, actions, times, comments and the name. Everything else in the block stays as it was. When a step or transition is renamed, its structure in the instance DB is renamed with it, and the answer says what that means for the next download. Steps, transitions and branches are still added or removed in TIA Portal.

**Four more kinds of odd code, and small copies too.** `offline_check` with `what='odd_logic'` now also lists an output set and reset by the same condition, an output that holds itself round its stop condition so that nothing switches
it off, a measured value compared with *equal*, and a CASE that goes to a step it has no branch for. `built_alike` compares copies with a single coil too, and the check of tags against hardware names a word that reaches past the end of
its module. **Fixed:** for an output with a self-holding contact in LAD `why_off` said "on when TRUE" or named only part of the condition; and it said "no block calls it, it never runs" of a block that SCL calls through its instance DB; for a timer that SCL calls only inside an IF, the IF was not named.

**Which copy differs?** `offline_check` with `what='built_alike'` finds the blocks of an export that are built from the same pattern, for example 105 valve blocks, and lists where one differs from the others: "T#5S here; the others T#2S", "does not ask for the guard; the others do". It says *differs*, never *wrong*, with the count on both sides, the rarest first. It is part of `what='all'` and of *Worth a look* in the app.

**Tags and hardware that do not fit together.** `tia_list_hardware` with `what='addresses'` compares the tags, the program and the modules of a whole PLC: tags on addresses no module has, addresses the program uses without a module, two names for exactly the same bits, and modules nobody uses. It is a list to check, not a verdict: fail-safe modules, modules reached by their hardware identifier and what could not be read are counted beside it, never called wrong. In the app: right-click the PLC in the project tree, *Do tags and hardware fit together?*; from a line you get to the tag table, to the device in *Ports*, and to each use.

**What does this step wait for?** Ask about a step of a GRAPH sequence, for example *Station_10#S12*: you read the transitions after it, what each needs in words, and where every condition comes from, down to the input of the plant. Its supervision, its interlock and what switches the sequence from outside are named too. `offline_check` with `what='why_off'` does it, on an export, so it says what must be true and never what is. A block's own input is now followed to what its call wires there, for outputs too.

**Press a socket of an input module.** In the *Ports* drawing the Festo module CPX-M-16DE-D (*16DI-D* in TIA Portal) has its real front with the eight sockets X1 to X8. Press one: the card shows for each pin the address, the tag with its comment or *No tag*, and a button to where
it is used. On every other I/O module of a station with separate modules you can press *I*, *Q* or *I/Q*: its addresses, and the way to its tags. That its sockets are not known here is said; nothing is guessed. The Festo IO-Link master CPX-CTEL-2 has its real front too: its ports are now called *X1* and *X2*, as on the device, instead of *4.2* and *4.3*.

**A short message after a wrong password.** After a refused log on the window says in one line that the user name or password is wrong or the user is switched off; TIA Portal's own ten lines are behind *Details*. Any other reason, such as a UMC server that does not answer, keeps TIA Portal's text.

**From the port to the program.** In the *Ports* tab, *Tags and addresses* on a port's card lists what hangs on it: the addresses of the partner device or of the IO-Link port, the tag on each with type and comment, and the networks where it is used; press one to open it. A word over two inputs, a bit in a word
and a PLC data type over a whole telegram are found too, and with two PLCs only the tags of the one the device belongs to. Without a partner in the topology, or when it is a PLC or has no addresses, the card says so.

**Fewer false alarms about open inputs.** An interlock or release input that nobody wired is named under *Worth a look* only when the other calls can really behave differently. A call that passes just its own instance DB's value, or a constant equal to
the start value, counts as open. How many were left out, and why, stays in the answer; a safety block's input is never left out. The comment on the input stands beside the finding.

**A button that cleans up old backups.** *Clean up old backups...* in the dashboard's *Backups* tab shows how many backups and how much space would go and stay, and deletes only after you say yes; the default is *No*. Everything of the
last 30 days stays, of the older ones the newest 20 of each block, and always the newest one. Nothing is ever deleted by itself, and Claude cannot do it.

**The hardware list says which addresses are fail-safe.** A valve terminal with a safety part was marked fail-safe as a whole, its ordinary coils too. Now `tia_list_hardware` names the fail-safe addresses of such a
module beside all its addresses, and the *Ports* drawing marks it *F part*. What could not be read is marked *F ?*, not left out.

**A cable is named only where there is one.** A fibre port without a partner was listed with a cable that TIA Portal does not show: every untouched fibre port answers with one. Now it says *not available*.

**A tag beyond the CPU's memory is refused.** `%M20000.0` on a CPU with 16,384 bytes of bit memory was stored, and only failed later, where it was used. Now it is refused at once, with the CPU's last byte; for a CPU whose memory
is not known to the bridge the answer carries a note instead.

**IO-Link ports.** `tia_list_ports` and the *Ports* tab now show the IO-Link ports, of Siemens ET 200eco PN masters and of devices with a GSD file: by master, what each is set to (IO-Link with its size, digital input, off) and its addresses. In the drawing they are round sockets on the
device itself: on their own module, all modules side by side by slot, or on the front of a field block, which is drawn as one housing. Of an ET 200SP master (CM 4xIO-Link) TIA Portal gives only all ports together: it is named, with its addresses. In the hardware list such a port no longer has slot 0 or 1, but that of its master, as in *4.2*.

**The first drawings of real devices in *Ports*.** A Festo CPX terminal with bus node 8110370 is drawn after its manual, with its two sockets where they are on the device; so is the Siemens RFID reader RF685R, with the connectors of its lower side, the Euchner door safety systems 123011 and 123012, on which PN2 is left of PN1, the switches SCALANCE XF204, XC216,
XC224 and XM416-4C, the Euchner bus module 123759, the Phoenix Contact power distribution CAPAROC (PM PN with E2 and E4, and the power supplies QUINT4 with IO-Link), the ET 200SP head 6ES7 155-6AU01-0CN0 and the PN/PN coupler 6ES7 158-3AD10-0XA0 with their RJ45 adapters, the Lenze drive 8400 protec, the Lenze drive i950, the valve interface VTSA-CB-IS of a CPX terminal, the ET 200SP modules F-PM-E, DI 8x24VDC HF, DQ 8x24VDC/0.5A HF, RQ 4x120VDC-230VAC/5A NO ST and AI Energy Meter 480VAC/RC HF with their terminals, the Murrelektronik field blocks 55510, 55516, 55562 and 55563, the code readers MV500, the gateway EU5C-SWD-PROFINET with its module EU5E-SWD-4D4D-R, the gateway NT 100-RE/PNS and the key panel KP32F, seen from behind. A combo port of the XM416-4C is drawn where the project has it, as RJ45 socket or as SFP slot. The line under the picture says whether you see
the device itself or a general shape.

**Finding the PLC is faster.** Before the first change, and for `tia_list_plcs`, only the parts that TIA Portal calls a CPU are asked for a PLC program. When none has one, every part is asked as before.

# 0.15.0-rc.3 (release candidate, 2026-12-29)

The third release candidate. The most important part is safety: Claude can no longer change a tag or constant that the safety program uses, and reading never compiles a
safety block. New are lists of the hardware and the PROFINET ports, adding a standard module, changing a few lines of an SCL block, and a change history of your exports.
Update as before: install the new `.mcpb` (or run the new exe → *Install / Update*) and restart Claude Desktop; TIA Portal asks once more for Openness access.

**TIA Portal's *Openness access* window no longer hides.** It can open behind Claude Desktop, and nobody saw it. As soon as it is there, TIA Portal's button in
the taskbar flashes, and `tia_connect` answers within seconds with what to click, instead of after 40 s; the connection goes on by itself after *Yes*. The
bridge never brings that window to the front and never answers it: that stays with you.

**The block list of a big PLC comes sooner and adds up for you.** Only the blocks that are sent are described, and whether blocks are compiled is read for a short
list (up to 25) or when asked (`check_compiled`). A folder also says its total with all folders below it.
To answer a question, the PLC is looked for first in the devices that can hold one, not in every GSD station and switch; the answer says so. Before anything is
written or compiled, and for `tia_list_plcs`, all devices are looked at as before.

**A folder is only that folder.** `tia_list_blocks` with the folder `Line 1` also gave the blocks of `Line 10`.

**A failed change says why, first.** In *Pending changes* a failed line began with "Error when calling method 'Import' of type ..." and the reason was cut off. Now the
reason comes first and in plain words, then what became of the project, TIA Portal's own text last. With no TIA Portal running, the app no longer names a version you may not use.

**Why is it off, through a timer in SCL.** The trace now goes from a timer, counter or edge called in SCL to what starts it, as it did in LAD and FBD; before, it sent you to "a library block" in TIA Portal.

**Why is it off, with an inversion.** A coil with an inverted input read "on when X" where the network says "on when NOT X"; so did an inversion at a box's output, a timer's start, a jump
or a call's EN. Now every inversion is said, and the FBD drawing shows the circle at an inverted output too. The GRAPH check no longer calls a transition "always true" when its inverted input is on the power rail: it is never true.

**Why is it off, for a block's own names.** `Counter#fault` traces `#fault` inside the block *Counter*; before, the answer was "set by its caller" also when the block writes it itself. If
several blocks write that name, the answer lists them. A bit wired to an in/out parameter now says so, and where to look next.

**A project that is not compiled, for example just upgraded.** The first search compiles each block it could not read otherwise; every later search then compiled and read some of them again (26 blocks, 90 s each time, on a real
project in V21). Now a block is read again only when it changed, and the progress text says how many had to be compiled.

**The hardware as a list, read only.** `tia_list_hardware` answers "which modules are in this station, with which order number, firmware and address?": the stations of the project, the modules of one or all of them
with their I/O addresses and whether they are fail-safe, and the network: IP addresses, PROFINET names, IO systems, and IP addresses used twice.

**The PROFINET ports as a list, read only.** `tia_list_ports` shows which ports are off, their speed and their partner in the topology, and what is worth a look: a port that is off but connected, speeds that
differ, a station left out of the topology, monitoring on for only some ports. One station by name gives every setting of its ports. It reads the project, not the real cables.

**The ports of a device, to press on.** The app has a *Ports* button: pick a device, press a port on its drawing, and a small card beside it shows what matters and what is worth a look (press the port again and it closes); *Connected to* follows the
cable. The drawings are general shapes, not pictures of the product. It reads the devices one after the other in the background, can be stopped, and changes nothing.

**What is still used is no longer deleted by mistake.** `tia_delete_block` and `tia_delete_tag_table` refuse and name the users, unless you want it anyway (`allow_in_use=true`; the review page then says so).
A user that itself waits to be deleted or replaced does not count. When something cannot be read, the answer says "could not look everywhere" instead of "no known uses". The first delete in a project builds the cross-reference index (about a minute for 1000 objects).

**Claude can add a standard module to a station** (`tia_add_module`): by order number, into the first free slot or the one you name. The hardware catalogue must have it, otherwise the nearest ones are named.
It waits for review like any change, with the station's modules before and after. Nothing in the station is replaced; should an address of another module move, the new one is taken out again. Fail-safe modules stay yours.
A standard one may also go into a station with a fail-safe CPU or fail-safe modules: the station's fail-safe values and addresses are read before and after, and if one differs or cannot be read the new module is taken out again.
The review page says so, and that you check the collective F-signature in TIA Portal after compiling. In an ET 200SP that ends with a server module, the server module moves one slot on to make room; you see that in the review, and both are put back if anything else changed. Nothing goes behind it, and Claude says so when a slot would leave a gap in the rack. Nothing reaches the PLC before you compile and download.

**Claude can set a station's IP address, subnet mask and PROFINET device name** (`tia_set_network`), in the project only. TIA Portal itself takes nearly everything, so the bridge refuses what is taken in the same subnet, wrong or
outside the controller's network, and a new network for a controller, because all its devices would follow. It waits for review with old and new values; every other interface of the project is read before and after, and if one changed too the old values are put back.
Stations with a safety side stay yours.

**Claude can put a device into a controller's IO system** (`tia_set_io_system`), move it to another controller or take it out, in the project only. It waits for review with what will change: subnet, IP address, device number, and which I/O bytes
the old controller loses. TIA Portal accepts a device number that another device has; the bridge refuses it. All other stations are read before and after, their I/O addresses too, and if one changed the device goes back where it was, with its device number and settings.
The controller must have an IO system already. Devices with fail-safe modules stay yours. A standard device may also go into or out of the IO system of a fail-safe PLC, but always as a change to review, also while *Review first* is off:
the fail-safe values of all stations are read before and after, and if one differs or cannot be read the device goes back. Compile in TIA Portal afterwards and check the collective F-signature there.

**Claude can change a PROFINET port** (`tia_set_port`), in the project only: on or off, speed, monitoring, the boundaries, and its partner in the topology. One setting at a time, with old and new value in the review.
TIA Portal changes speed and monitoring at the partner's port too, and can switch monitoring on with a fixed speed; Claude says so. All ports of the stations concerned are read before and after, and if anything else changed the old values are written back.
Cables, signal delay and alternative partners are not changed. Stations with a safety side stay yours.
You can do the same in the *Ports* tab, with the switches and lists on the port's card: the change opens as a review with old and new value, and the card marks it until you apply or discard it. It is written when you press *Apply* there, also while *Review first* is off.

**Ports worth a look: two IO systems of the same name are no longer counted as one.** Stations could be named as left out of the topology although nobody had drawn one for their IO system.

**A few lines of an SCL block are changed without writing the whole block again** (`tia_edit_source`). The old lines must be there exactly once, if needed within one `REGION`; everything
else stays the same to the letter, and the compare shows only those lines. Several changes to a block wait for review together. If someone changes the block in TIA Portal before you apply, the
change is refused instead of undoing that work.

**The tags and constants of the safety program are left alone.** A tag that a safety block uses is not moved, given another data type, renamed or removed, on any way a tag table is written, imported, restored or deleted;
before, only tags on fail-safe I/O were safe. New tags, comments and tags that no safety block uses stay free.
The bytes with which a PN/PN coupler hands PROFIsafe data from one F-CPU to another now count as fail-safe I/O too: no tag is written, moved or removed there.

**A tag or data block whose name looks like an address (`M10`, `DB5`) or has a dot in it** is found by the check before deleting.

**Comments in other languages survive when a source replaces a block.** `tia_write_source` puts comments and titles back where the member or network and its text in the editing language stayed the same.
The answer says what came back and what did not; the backup has all of them.

**A user constant used in LAD, FBD or STL is found.** Searches, the check before deleting and the safety guard saw it only in SCL and declarations.

**User constants, and comments in every language.** `tia_write_tags` creates and changes a tag table's user constants (`constants`), and a comment can be one text per language.
A value that does not fit its data type is refused (TIA Portal stores it without a word); a changed value names the blocks that use it; a constant that the safety program uses is never changed or removed.
Replacing a table that has constants says which ones change or go. `tia_list_tags` lists a tag table's user constants with their values, and with `languages=true` every comment in all project languages.
`tia_delete_tag_table` looks for uses of the constants too, not only of the tags.

**Opening a project archive.** `tia_open_project` also takes a `.zap17` to `.zap21` file, with `retrieve_to`: a new or empty folder that you name. The archive itself is not changed. Every file in it is checked first: TIA Portal itself opens a damaged archive without a word.
Before TIA Portal starts to unpack, the bridge checks that the folder is empty, that the archive is whole, that there is room, and that no path gets too long. An older version's archive is only upgraded when you ask for it.

**Folders with a slash in their name.** TIA Portal takes `Pumps/Valves` as one folder's name; the bridge read it as `Valves` inside `Pumps` and could not reach it.
In a path such a slash is now written `%2F` (`Pumps%2FValves`), a backslash `%5C`: the same in every tool, list and answer, so a copied path works. Other paths stay as they were.

**The tag list no longer waits for the hardware.** Which tags are fail-safe is read from every device; the first list waits 3 seconds for that at most, then answers and marks the open ones `not checked yet`.
The bridge reads on between the calls, so a later list has the whole mark. A change of an I/O tag still waits for the whole check.

**Pending changes: what waits comes first.** The app's list and `tia_pending_changes` show the waiting changes, then the failed ones and the last 10 finished ones; `since` or `all=true` lists the older ones.
Finished changes move to `staging\done`, so the list no longer reads every change ever made (300 finished ones: 74 ms before, 2 ms now). Nothing else is deleted than before: a finished change 30 days after it finished.

**Open interlock inputs and units, offline.** `offline_check what='all'` also names interlock, release and enable inputs nobody wired, when most other calls of the block wire them or they keep TRUE; the start value stands next to each.
`what='timers_and_limits'` shows the comment of the compared tag or member beside the limit, so a limit in the wrong unit can be seen.

**A change history on the office PC, offline.** `offline_file_export` keeps a checked copy of each export in a folder you name, by PLC and date; `offline_history` says what changed since the one before,
since when a block is as it is, and gives the report for a ticket. Nothing runs on the plant, the export is only read, and what an incomplete export lacks counts as missing, not as deleted.

**Six more things worth a look, offline.** `offline_check` with `what='odd_logic'`, and `what='all'` and *Worth a look* with it, name a timer with time 0, an output that is set and nowhere reset, an output that can never be
on because one bit is asked both on and off, an output assigned twice in one SCL block, on and off limits that overlap, and one timer called in two places. It is a list to check: each can be on purpose.

**One bridge in Claude Desktop, not two.** With the extension installed, *Install / Update* added a second bridge to Claude Desktop, perhaps of another version. Now it leaves Claude Desktop to the extension, takes its own old entry out and says how to
update the extension. *Add as Claude Desktop extension* uses the newer of the installed and the running program and names the version (it always took the installed one), and *Uninstall* says that the extension stays.

**No room on the disk.** When a backup does not fit, nothing is changed, the message says which disk is full and what to do, and going on without a backup is no longer offered for that. No half backup, half waiting change or half
settings file is left behind. A waiting change is applied only when there is room to note that it was. If only its backup does not
fit, it goes on waiting and can be applied once there is room. A search that could not read blocks because the disk is full now says that uses are missing, instead of "count 0" and "complete", and the next search reads
them at once.

**Read-only no longer offers `tia_compile`.** A compile changes no code, but TIA Portal then marks the project as changed, and read-only promises that nothing is. Claude says to compile in TIA Portal instead; the app's
*Compile* button says the same.

**Reading never compiles a safety block, and with read-only on it compiles nothing.** TIA Portal gives out only compiled LAD, FBD and GRAPH blocks, so the bridge compiled a block before it read it. The first search on a project just upgraded did that to 250
blocks, safety blocks among them, also in read-only mode. Now those blocks stay unread, and the answer says how many and what to compile in TIA Portal.

**TIA Portal waiting at its *Log on* window** is no longer "no TIA Portal is running. Start TIA Portal": the answer names the window and says not to start another one. The same when you start TIA Portal with another
project after one was closed: it no longer says to open the old one again.

# 0.15.0-rc.2 (release candidate, 2026-12-28)

The second release candidate gathers what testing on real projects with read-only mode on, and a check of the safety
program against TIA Portal, found after 0.15.0-rc.1. No tool is new but one offline check (`what=interlocks`); most changes
make an answer right where it was wrong or incomplete. Update as before: install the new `.mcpb` (or run the new exe →
*Install / Update*) and restart Claude Desktop; TIA Portal asks once more for Openness access.

## What you will notice

### Offline, with an export folder

**A compare to paste into a ticket.** Ask for a table and `offline_compare format=markdown` gives a heading with the PLC and both dates,
the number of changes with one short line on the safety program, and a table in plain words: what changed, in which block and network,
before → after. A changed safety program or an incomplete export stands first and in full; a changed F-DB start value counts as a
safety change. What a value means is only said where a comment in the export says it.

**"Worth a look" in the app as a short list.** An opened export folder shows one closed line per kind of finding with its number: safety
blocks with a fixed interlock first, what is never used last. Opened, a line says why it matters and lists every finding (it stopped at
"and 3 more"); a finding opens its block at the network it names. `offline_check what=all` has the same order.

**The compare of two export folders is easier to read.** One short line on the safety program instead of a paragraph (all of it when it changed or an
export is incomplete), the change itself in the list ("network 2: fct at the call of FC_Alarm: 1 → 3"), and *Before* and *After* when the dates of the two
exports tell which is older. Both export folder windows, and the one for a single block, start at the last folder used.

**The app with the keyboard.** After Enter opened a block the focus stays in the tree, Down in the search box goes to the first hit, and Escape closes *Open
project*. Tabs of the same name say which folder they are from, or that they are from TIA Portal; a block that waits says what for.

**The app at 125 %, 150 % and 200 % Windows scaling.** Only the texts grew before: columns, tabs, bars and icons kept their size, the texts in LAD, FBD and GRAPH
drawings were cut off at the bottom, and on a laptop at 150 % the three buttons for files and export folders were hidden behind *Review*. Now everything grows
together. In a narrow window, at any scaling, buttons shrink to their icons instead of disappearing. Setup scrolls on a low screen, and while a big project is
still being read the header says so instead of "no project".

**A few changes in a very long block are shown as those few.** The compare of two texts of more than about 5,000 lines (a DB with 10,000 members) marked nearly every line as changed,
equal ones too. This also goes for the compare of two exports.

**A first tag list that takes long says why.** On a project with much hardware it looks through all of it for fail-safe I/O; the progress text and the answer say so.

**An XML import says which languages' texts are lost.** When the new XML of a block or data type has no comments or titles in a language the old one had, the answer and the
pending change name that language. The backup still has the texts.

**Refusals say what to do next.** 26 messages that only said what was wrong now also say how to go on.

**Lost changes are no longer marked in the app.** When a project was closed without saving, the blocks Claude had changed there lose their mark; the change itself waits
again under *Pending changes*.

**A wrong argument is no longer passed over.** When Claude calls a tool with an argument it does not have (a filter, say), the answer now says so first and names
the right ones; a tool that changes the project refuses such a call.

**Two wrong notes gone from the compare.** TIA Portal's own types such as `IEC_TIMER` are no longer called missing, and a library block that is only a link in
one of the exports is no longer said to have another version.

**Names as the project writes them.** A search typed in another letter case (`vanne ouverte/ç` for `Vanne ouverte/Ç`) always found the
uses, but `tag_notes` and the first line of `why_off` repeated the name as typed. They now name the tag as written. A test reads names with
spaces, `/`, `ç`, `é` and umlauts, comments with quotes, and folders with spaces through every offline tool and the compare.

**The safety program offline: what an export leaves out.** TIA Portal keeps the F-I/O DBs and the instance DBs of F-instructions
(F_TON, ACK_GL, F_RCVDP) under *System blocks*, and an export made block by block holds none of them. `offline_check what=safety` now
names those the safety blocks use (`used_but_not_exported`), and its count of F-DBs says "in the export". A change to them does not show
in `offline_compare`; its "not changed" now says it covers the safety blocks and F-DBs in the exports. Checked on a real F-CPU project:
all 67 names it gives are under *System blocks* in TIA Portal.

**A badly copied export says so.** Exports leave a plant on a USB stick, and copies go wrong:
- A file that is cut or cannot be read no longer counts as a removed block in `offline_compare`. It is listed under
  `not_compared`, and `safety_program` begins with INCOMPLETE when a safety block is, or may be, among them.
- A folder with the export several levels down is no longer opened as a PLC; the answer names the right folder.
- An SCL file cut off in the middle is named as damaged; it was read as a whole block.
- Every offline answer that relies on missing files begins with the same line, `incomplete`: how many files could not be read, and
  which blocks and data types the code names that are not in the export. So "no uses", "not written" or "only on the left" is not
  taken for a fact when the file is just not there. The app's two export views and the report for a ticket show the line too.
- An export without any program block says so, and so does a compare with one.

**Exports from before and after an upgrade.** One real PLC exported from V20 and, upgraded, from V21 showed 102 changed blocks and
"safety program CHANGED", although nothing had changed. `offline_compare` now shows no change there:
- V21 leaves out the author, family and version of some blocks. Such a block counts as the same and is named under
  `same_but_author_missing`. Another value, or only one of the three missing, is still a change.
- V21 writes more flags for how a call shows and prefills its pins. They are left out between versions; HMI access flags still count.
- The answer says when the two exports come from different versions (`tia_portal_note`).

**Where is this address used?** A search for an address (`%I5862.2`, `E 5862.2`) also finds the uses of the tag that has it, with and
without TIA Portal and in the app. Before, it said "0 uses" unless a block used the address itself, so an input in use looked unused. The answer
names the tag, and other tags on the same bits. The first search after the update reads the tag tables once more.

**A bypass left in the code.** New offline check, `offline_check what=interlocks`: every call whose interlock, release,
enable or bypass input is wired to TRUE or FALSE, or left open, safety blocks first. `what=all` lists the first eight.

**Why is it off, offline.** Five things `offline_check what=why_off` got wrong or left out, found on ten real outputs:
- The output of a timer or counter box says what starts it, and the trace goes on from there. Before, it said the timer
  was not in the export.
- An input that a simulation or test block writes too is still named as an input from the plant.
- A network that a jump passes over says when it is skipped: the bit then keeps its last value.
- A condition with a fixed FALSE wired in says that it is never true, and a bit the program only resets says so.
- `called` names where the writing block is called, and under what condition. A block nothing calls never runs.

**Comments in more than one language, offline.** The offline tools show comments and titles in the export's own language; in
an English project with German texts beside them they showed the German ones. `offline_open` and `offline_read_networks`
name the other languages. `offline_compare` no longer reports an object as changed when only another language's text
differs; it lists such objects under `same_but_another_language`. Files the app opens from an export follow the same rule.

### With TIA Portal

**A week of use does not fill the disk.** The cross-reference cache of a project not searched for 60 days is deleted (two weeks of tests
left 147 MB of caches for project copies long gone), and an applied or discarded pending change 30 days after it finished; pending
and failed ones stay, and so do backups and the change log. The README says how big each file gets.

**Blocks under System blocks.** TIA Portal keeps the F-I/O DBs, the instance DBs of F-instructions (ACK_GL, F_TON) and the safety
compiler's blocks under *System blocks*, which the bridge does not read. Asking for one answered "no block named … Use tia_list_blocks",
although `tia_list_blocks` lists none of them. The answer now names the folder (`System blocks/STEP 7 Safety/F-I/O data blocks`) and
points to TIA Portal and `tia_find_references`, which already found their uses. A write under such a name is refused.

**Big blocks in one answer.** `tia_read_block` returns a big SCL, DB or data type source in parts of whole lines: `lines`
says which part it is, `next` how to get the following one (`from_line`). Before, one answer could be over 90 KB, more
than Claude Desktop takes. A LAD, FBD or DB block that gets too big once its XML is sent points to
`tia_read_networks` or to the source, as bigger ones already did. `whole=true` still returns everything at once.

**A faster block list.** `tia_list_blocks` goes through the folders once instead of twice: 5.2 s instead of 7.8 on a project with
921 blocks. The answer is the same.

**A project nobody edited.** TIA Portal marks some projects as changed as soon as they are opened. `tia_close_project` now says so, and in
read-only mode it no longer names two options that read-only mode refuses.

**Projects in several languages.** A network replaced with `tia_edit_networks` keeps its title and comment in the languages the new XML
does not name; they were emptied. A source written over an existing block (`tia_write_source`) has only the editing language: the answer
and the pending change now say which other languages' comments and titles go, and the backup still has them.

**Refused access is said again.** When someone answered TIA Portal's *Openness access* window with No, `tia_status` left that out while an
export was open offline.

**A slow TIA Portal or a slow bridge?** `tia_status` times one small read that is always the same (`tia_portal_speed`), and the log gets
a line with it for each opened project, so days can be compared.

**Every build says which one it is.** `tia_status`, `--check`, the app's title, the setup window, the log and the extension's description
show the full version: `0.15.0-rc.1` for a release candidate (it said `0.15.0`, like the final version) and `0.14.2+b1c678b` for a build
of `main`. The extension's own version in Claude Desktop stays three numbers.

**The tool list is smaller.** Claude Desktop sends the descriptions of all tools along with every message: 43.9 KB instead
of 50.6, with read-only mode 26.8 KB instead of 30.6. No tool, argument or rule is gone.

### In the app

**Without a mouse, and at 150%.** Tab reached every button, but neither Enter nor Space pressed one and nothing showed which had the
focus; Tab also stopped at the logo, separators and the status, and went through the window back to front. Now Tab runs from the header
to the search box (**Ctrl+F** from anywhere), the tree, the open blocks and the lists; a focused button shows a ring and presses with Enter or
Space; the arrow keys choose a tab and Ctrl+F4 closes it; icon buttons have names for a screen reader. At 150% Windows scaling the app
opened at 1996 x 1269 pixels and the setup window was taller than a 1080-pixel screen: all three windows now open inside the screen.

**Two PLCs in one project, in the app.** With more than one PLC, the rows under *Cross-references* and the tabs of opened blocks name the
PLC; the same block of two mirror PLCs looked alike, and counted as one block.

**In the app.** A big STL block opens with its code; it came up without it.

## What is refused now

In read-only mode, `tia_close_project` no longer suggests closing with `save=true` or `save=false`, which read-only mode refuses: a
project with unsaved changes stays open for you to close in TIA Portal, and the answer says when TIA Portal itself marked it as changed on
opening. One thing is newly refused:

- Importing a PLC data type (`tia_import_xml kind=type`) over one that is an instance of a library type. TIA Portal V20 accepted such an
  import and silently cut the link to the library; every other way to change one was refused already.

## Before you update

Nothing to do by hand: pending changes, backups and settings stay. The first *where is X used* after the update
reads the project or export again and takes longer once.

# 0.15.0-rc.1 (release candidate, 2026-12-20)

The release candidate after 0.14.2: about a hundred fixes from a week of unattended testing on real TIA Portal V20 and V21
projects, among them a 1000-device project with a safety program. One new part, offline mode: reading a folder TIA
Portal exported, without TIA Portal. The README's *What's new* table lists the older versions.

## What you will notice

**TIA Portal V21.** The bridge finds and loads V21's Openness API, so V20 and V21 can be installed side by side. The
project file decides which version opens it. If the wrong version is running or chosen, the answer says how to
switch. *Every TIA Portal version* in the README explains switching, and why an upgraded project cannot go back.
Opening a project with `upgrade=true` answers with the upgraded copy's path (`upgraded_from` names the original, which
stays as it was).

**Offline mode.** `offline_open` reads a folder that TIA Portal exported for source control (VCI export),
with no TIA Portal, project or connection, and never writes into it: its PLCs, language, TIA Portal version, counts, and
the files it could not read. `offline_list_blocks` lists its blocks, data types, tag tables and library links with
folder, type, number, language and networks. `offline_read_networks` reads one of them as `tia_read_networks` does
(interface, network overview, then networks by number; GRAPH steps and transitions; SCL lines; DB and data type
members; tags; what a library link can tell). `offline_find_references` answers "where is it used" as
`tia_find_references` does; library blocks are found through their callers and instance DBs. `offline_compare` compares
two exports, or two PLCs of one: same, changed (with a one-line summary each), only comments or titles, only on one side;
with `name`, one object's differences in the words of the app's compare. All five are offered in read-only mode too.
Links to other folders (junctions) are not followed, files another program has open are still read, and a folder
that holds no export says so. In the app, a file opened with *Open XML* has *Compare with another file…*: the
same block from two exports side by side. Safety blocks, F-DBs and the safety OB are read and compared like the rest;
every answer about one, and every use found inside one, says it is a safety block the bridge never changes. A compare lists the
tags added, removed, moved to another table or changed (`%I4.0 → %I5.0`), grouped by table, and the members changed in
each data type. Library links whose version differs are listed together, with how many objects use each. A
big compare gives counts per type first and the changed objects 200 at a time (`from`, `to`), each answer under the
size limit. Two GRAPH blocks are compared step by step and transition by transition, two STL blocks line
by line in each network. Read on a real project both ways, every block gives the same networks online and offline. DB start values that differ are listed by DB, with the value on each side. A changed FBD network is named in
words (the box, the pin, the operand before and after), offline and in the answer of an online edit. `code_only=true` compares SCL and STL code without its comments and blank lines. `offline_find_references` with `other_plc` or `other_export` shows two lines side by side, so a use one line misses stands out. In the app, *Compare two export folders* lists what differs between two exports; a double-click shows one object side by side. Safety boxes (ESTOP1, ACK_GL, TWO_HAND …) are named in words too, and each line about a safety block says so. `offline_instances` lists every instance DB of one block with the start values that differ from the most common ones. Every offline refusal says what was found and what to do; a project folder or archive given instead of an export says so. A box swapped for another (AND for OR) is one line, also when TIA Portal gives it a new element ID. `offline_check what=written_twice` lists outputs, memory and global data written in more than one place (on a real PLC 44 to check). `what=never_used` lists the tags, blocks, DBs and data types the PLC program does not use. `offline_compare brief=true` sums up two versions for the shift in at most 30 lines, safety first and comments last. An export named with forward slashes (`C:/Exports/Line_A`) is found once opened. HMI screens, watch tables and hardware files in an export folder are skipped and named under `not_read`, not listed as unreadable. `written_twice` no longer lists step-action copies (`"A".x := "B".y`) or array elements chosen by a variable (`FG[#idx]`): they are counted, and `include_values=true` lists them. `offline_check what=timers_and_limits` lists every timer preset and limit per block (a line found in 5 or more blocks once, with its count), and with `other_plc` or `other_export` shows two lines side by side. `what=graph` checks GRAPH sequences for steps that never become active or never end and transitions that are always true or false. `what=why_off` traces an output back through the networks that write it, 3 levels deep, in words. `what=call_tree` shows which OB calls which block, with instance DBs, cycles and blocks called from more than one OB. `what=safety` sums up the safety program for review: what it calls, its ESTOP, ACK and muting boxes and where acknowledgement comes from. `what=all` runs every check and answers in about 40 lines, most important first. `written_twice` tells single bits of one word apart (`"DB".flags.3`, `.4`) and no longer lists a bit cleared at the start of the cycle and set elsewhere, a bit several blocks OR their fault into, or an array cleared by FILL next to its own writes: on a real PLC 13 rows left, all worth a look. `why_off` no longer stops at "(open)": an FB output names its instance and the tags on its inputs, an SR box reads "set when …; reset when …", and a condition no block writes says whether it is an input, a value inside an FB, the CPU's system memory or a DB not in the export. `timers_and_limits` reads an export once, so later calls and `what=all` answer in under a second. Each offline tool's description says first what it answers and when another tool fits better. The README, `docs/OFFLINE-MODE.md` and the release notes name every offline tool and every `offline_check` kind, and a test keeps them so. Answers that name PLC tags (where used, `written_twice`, `never_used`, `why_off`) add each tag's address and comment once, under `tag_notes`. With a project open in TIA Portal and an export open offline, every answer says which one it comes from (`answer_from`) and `tia_status` lists the open export folders. The six steps of *Reviewing an export* in `docs/DAILY-USE.md` are run end to end by a test, in read-only mode. PLC constants compared with or used as a timer preset are limits too, shown with their value (`"MAX_SPEED" (=1500)`), also in array sizes. `offline_compare rename='L1_=L2_'` pairs mirror lines whose names differ only by a prefix, so only real differences show. An export whose path is longer than 260 characters is read (it was "does not exist" before), and names in other alphabets are shown as written. A changed LAD network is named by its contacts and coils, offline and in an online edit's answer: `contact "Reset" → "Start"`, `normally open → normally closed`, `contact "Door_Closed" added, after contact "Reset"`, `parallel branch added: joins …`. A changed GRAPH transition, interlock or supervision is said in words in an offline compare (`transition 4 Empty: condition: contact "Level_Low": normally closed → normally open`), not only by its tags or as "drawn differently". The app's compare view lists the changes in words above the two drawings (the lines Claude gets); selecting a line shows its network, step or transition. `offline_check what='all'` and `offline_compare brief=true` take `format=markdown`: a short table to paste into a ticket or an email, with the export's name and the date of its files. The app opens an export folder (the folder button next to *Open XML*): its PLCs, folders and blocks as a tree, and what `offline_check what='all'` found next to it; a double-click on either opens the block. Offline answers and the app's compare say why a file cannot be read in plain words ("the file is cut or damaged (line 12)"), not with the program's own error text. `offline_open` on a folder with several dated exports names them and says how to compare two; before, each was read as a PLC and their blocks were mixed. A brief compare with many changes shows at most three lines per object and every kind of change, and says when the two exports look like two different PLCs. STL networks in exported files show every instruction with its STL mnemonic (FP, FN, NOT, INVI, RND+, TAR1 …), and an edge memory or a TAR1 target counts as written; offline, SCL and STL networks are read as numbered code lines. A compare says first whether the safety program changed and in which blocks (by content: an export holds no safety signature), and the safety check lists every F-block and F-DB. The app's compare of two exports shows the safety line too, and DAILY-USE.md has a step-by-step guide for a technician without TIA Portal. An SCL block's calls are found offline (the name of the called FC or instance was lost, so the FC could be listed as never used). Exports from TIA Portal V20 and V21 compare without differences that come only from the version. Errors and notes of the online tools and the app are in a technician's words, and an error of the bridge itself says so. In the app, an export's findings and both sides of a compare have room to be read, a changed tag table opens with its tags side by side, and changed safety blocks come first in the list. The log and the activity list no longer name who logged on to a protected project, and the guide says what to send when something goes wrong and what to leave out. A search online marks uses inside safety blocks, as it did offline; offline, a big GRAPH sequence keeps its conditions, a DB names its retentive members, and a tag has data_type. 500 offline calls of every kind in one bridge keep its memory flat, and an export opened again after a change on disk is read again by every tool (a test). Exports from TIA Portal V20 and V21 read alike, and comparing a V20 export with a V21 export of the same blocks no longer reports their different SCL layout (indentation, line breaks, element numbers) as changes. How to make the export and what each tool answers: `docs/OFFLINE-MODE.md`.

**Refusals that say what to do next.** A tool's likely wrong input gets a clear refusal that names the next step, for
example:
- A project archive (`.zap*`): retrieve it in TIA Portal first. A file that is not a project file is named as such,
  and TIA Portal is not started for it.
- A project that needs device descriptions (GSD files) that are not installed: which ones are missing.
- A missing right in a protected project: which right, and what to do.
- TIA Portal is running in another version than the bridge uses: which one, and how to switch. Before, it said to start TIA Portal.
- Read-only mode: every place where it can be switched off, also when setup switched it on.
- A dialog that TIA Portal is waiting on: `tia_status` names it, and so does a call that waits on it. Before, only the
  *Openness access* window was named.

The README lists each `allow_*` parameter that lets Claude go past a refusal, on which tools, and when it applies.

**Reading big, safety and library blocks.**
- The overview of a big block names the blocks each network calls.
- A big fail-safe block (F_FBD, F_LAD, F_STL) is read network by network like any other. Before, the whole block came in
  one answer (700 KB in one project).
- The answer says plainly when a block belongs to the safety program or comes from a library, and no longer offers to
  change it. A search for the uses of such a block says so too, and names the F-OB that calls the main safety block.
- The blocks TIA Portal makes itself for the safety program (F-OB, information DB) are named as such when they cannot be read.
- Asking for more networks than fit in one answer says how to read on.
- A big GRAPH sequence shows each step's actions, what its interlock and supervision use, and which transitions and steps
  follow, through branches and jumps. Before, only the names of the steps and transitions.
- The overview of a block with very many networks comes in pages that fit one answer, and says how to get the next one.
- Reading networks (from/to) gives only as many as fit one answer, and says where to go on: three networks of a long STL block came back as 104 KB.
- Claude's answer to a network edit says what changed, in the words of the app's compare ("network 8: 020 → 021"), at most 10 lines.
- An I/O tag that is an array with bounds from a PLC constant (`Array[0.."MAX_X"]`) is measured with the constant's value.
  Before, its size was unknown, and so it was refused whenever fail-safe I/O followed it.
- "Where is it used" on something used very often counts all uses by block (`used_in`), also when the list itself is cut, and
  says when names only contain the searched text ("Main" found `maint_switch`).
- A tag of an array type with more than one dimension of Bool, just in front of fail-safe I/O, could reach into it and was
  still accepted: TIA Portal starts every row on a new byte, the bridge counted the bits as one run. Tags whose data type
  holds an array of Structs are no longer refused when they end before the fail-safe I/O.
- The first "where is it used" in a project counts the objects it has read while you wait.
- Reading an instance DB says which FB it belongs to, whether that FB comes from a library, and whether the DB sets start
  values of its own.

**Deleting something that is still used.** The answer, and in review mode the pending change, lists the known uses
of the block or tag table. They come from the cross-reference index if it has been built; if not, the answer says
the uses were not checked. Blocks changed since the index was built are read again first, so a call added a minute
before the delete is named too.

**Uninstall says what it leaves.** Besides the backups and settings, it now names the saved project logons, the
Claude Desktop extension (which is Claude Desktop's to remove) and TIA Portal's own *Openness access* answers. A new
install finds the backups, logons and settings again. *Install / Update* says when a bridge of the previous version is
still running, so restart Claude Desktop, reconnect Claude Code sessions with `/mcp` and close the app. A bridge that was updated while it ran
no longer connects to TIA Portal: before each attach it compares its program file with the one it was started from,
and every call that would attach says to restart instead (`tia_status` answers, with `updated_while_running`, and the
app's header says so too). Before, TIA Portal asked for *Openness access* for the old program.

**Without administrator rights.** Installing needs none; joining `Siemens TIA Openness` is the one step that does. If
Windows refuses the setup's *Fix*, it now says whom to ask and gives the command instead of failing with an error. A
user outside that group is told so when TIA Portal refuses access, instead of being sent to look for the *Openness
access* window. The bridge reads that from TIA Portal's own message, so it also says so right after the user was added
but has not logged off and on yet. The README lists what needs an administrator.

**Nothing is replaced without a backup.** `tia_import_xml`, `tia_write_source` and `tia_restore_backup` refuse to
replace a block no backup can be made of (XML export, source and the bridge's last import all fail), as
`tia_delete_block` already did. With the user's explicit agreement, `allow_without_backup=true` replaces it anyway. In
review mode the refusal comes when the change is staged, not at *Apply*. The README's *Safety* section lists the three
safety parameters (`allow_language_change`, `allow_without_backup`, `allow_other_project`), and each one's description
now says Claude may use it only after the user agreed; a test keeps the README's tool list and that table in step with
the tools.

**A write that does not answer.** A write still running after 40 s says that the project may be partly changed until it
ends (the backups in `tia_list_backups` show what it was). After 5 minutes `tia_status` says the call looks stuck, the
last step it reached, and to look in TIA Portal for a window waiting for an answer.

**Safety checks.** Every write tool was tested against every kind of safety object, with and without review mode.
- The checks now refuse whenever they cannot tell. A fail-safe module counts as fail-safe whatever its F-parameter
  values. On V21, if a type the check needs is missing, every change it would check is refused.
- On an F-CPU without fail-safe modules, changes to `%I`/`%Q` tags are refused and `%M` tags are allowed.
- A tag of a PLC data type or an array is measured: arrays from their bounds, data types from their members (nested
  ones too), as laid out in standard memory. Before, it counted as one byte, so a data type at `%I4008.0` reaching
  fail-safe I/O at `%I4010` was not seen. A tag whose size cannot be worked out is refused if fail-safe I/O follows it
  in the same area; `tia_list_tags` marks it `safety_io_possible`.

**Tag tables are backed up.** Before `tia_write_tags` changes an existing tag, the table is backed up, the same way a
deleted table already was. The answer names the backup, and `tia_restore_backup` brings the table back. A write cut
off halfway still shows in the app's *Changes by Claude*, with the backup.

**Protected projects with no TIA Portal running.** `tia_open_project` uses a saved logon if there is one. Otherwise
TIA Portal starts with the project and shows its own *Log on* window. The bridge waits for it for up to 20 minutes
and says that a logon is needed. Cancelling the logon ends the wait at once.

**Cross-references** (`tia_find_references` and the app's panel):
- They now list declarations: a data type or FB used in an interface, a DB or another type, multi-instances,
  instance DBs and Array DBs, and tags. A data type used only in a DB no longer shows 0 uses.
- They find operands in GRAPH step actions, and read STL networks inside LAD/FBD blocks as STL.
- The results match TIA Portal's own cross-reference list for the objects compared.
- The index is kept in memory and saved only when it changed. Objects that cannot be read are grouped by reason
  instead of being listed one by one, and are not retried on every search.

**Speed.** On the 1000-device F-CPU test project:

| | Before | Now |
|---|---|---|
| Tag list with I/O addresses | 39 s | 21.6 s |
| Block list | 18.9 s | 5.1 s |
| First write in a new session | 10–14 s | 8.2 s |
| Writing only a PLC data type | 137 s (the whole PLC was compiled) | 34 s (only the type) |

A tag list again in the same session takes about 0.4 s on that project, although it now also measures data types
next to fail-safe I/O. Listing backups and restoring one stay fast with thousands of backups. *Apply all* was tested with 39 pending changes.

**Answers stay readable.** Long answers are cut at about 50 KB (XML at 60 KB) and say how to ask for the rest. This applies to
`tia_list_blocks`, `tia_list_tags`, `tia_find_references`, `tia_list_backups`, `tia_pending_changes` and
`tia_export_xml`.

**Review mode.**
- The app and Claude can both apply pending changes: they share one list, and only one apply runs at a time.
- An apply cut off by a closed or crashed bridge or app shows as *failed: interrupted* with what to check, instead
  of staying *pending* as if nothing had happened. It can be applied again or discarded.

**Install and update.**
- Installing over a running bridge works: the files in use are renamed and the new ones copied. The running bridge keeps
  the old version until it restarts.
- Going back to an older version keeps your data usable (README, *Install*).
- `--check` and `tia_status` report Openness types the bridge cannot find (`api_names`).
- TIA Portal's *Openness access* window: the README says what its answers are. Answer it, *Yes* or *No*; its X refuses too.
- A program allowed there by mistake: the README's *A program allowed by mistake* shows how to list the programs TIA
  Portal allows and remove one. A copied, renamed or rebuilt program is asked about again; TIA Portal never allows
  it by itself.
- Updating from 0.14.2 keeps pending changes, backups, remembered folders, the change log, saved logons and the
  activity list; there is nothing to do by hand. The cross-reference index is built once more.

**The app.** Pointing at a cut-off text in a list of the app or the dashboard shows all of it. When Setup names another TIA Portal version than the one running, *Connect* says to
change it there. The dashboard shows how much space the backups take. STL networks inside LAD/FBD blocks are shown as real
STL, with labels, comments and CALL parameters.

**Logs.** `bridge.log` starts a new file at 5 MB and keeps one old file (`bridge.log.1`). Several bridges writing at
once (Claude Desktop starts more than one) no longer lose lines in the log, entries in the activity list or the change log behind the app's
*Changes by Claude* marks, or the folder a restored block goes back to. A write's timing
line names its compile step.

**Fixes.**
- A PLC data type written with `tia_write_source` is compiled too, so it no longer shows as not compiled (red in
  the app) until the next compile of the whole PLC.
- TIA Portal's *Openness access* window: the bridge's answers, `tia_status`, the app and setup now say how to answer it:
  *Yes* allows, *No* or the window's X refuses. Before, they only said to click *Yes*.
- After *No* or the X in TIA Portal's *Openness access* window, the bridge, `tia_status` and the app say that access was
  refused there, that nothing was changed, and how to be asked again (restart the bridge, then click *Yes*). Before,
  they said nobody had answered in time.
- The first call on a project with much hardware says it is finding the PLCs (`tia_status` shows it, with "device N
  of M") instead of nothing for several seconds.
- With TIA Portals of two versions running, `tia_status` lists both (the other one marked not attachable) and says
  why the version in use was chosen; in read-only mode a project of the older version is refused without suggesting
  `upgrade=true`.
- A temporary `~<name>.<id>.tmp` file left by a bridge killed while saving a shared file (the remembered folders, the
  cross-reference cache, settings) is removed by the next save of that file, and a save that fails no longer leaves a
  half-written one. The uninstall message also names the activity list and the folders remembered for restored blocks.
- Read-only and review mode both on: read-only wins and is said once. `tia_status` adds `review_mode_effect`, the
  app's *Review* button reads *Read-only* (and its pending list no longer offers *Apply*), and the instructions Claude
  gets from a read-only bridge start with READ-ONLY. Before, the app showed *Review: on* and Claude was given the
  write workflow.
  In the app, *Apply* and *Apply all* then say read-only once instead of once per change, and the review banner of a
  pending change has no *Apply to TIA Portal* button.
- Every refusal says whether anything was changed and what to do next: also an update in progress, a bridge updated
  while it ran, a pending change or backup from another project, and TIA Portal's access window not answered or the
  user outside the Openness group.
- Read-only: a direct call to a tool read-only leaves out (`tia_write_source`, …) now says the bridge is read-only and why,
  instead of only "Unknown tool".
- Read-only (the extension's setting or `--read-only`) also holds for the app and the dashboard opened by that bridge:
  they no longer apply pending changes or restore backups. Before, the app could still apply what was staged earlier.
- A bridge whose program file is being replaced by an install at that moment refuses to connect and says to try again
  in a moment. Before, it connected, so TIA Portal could ask for Openness access for the half-installed program.
- `tia_status` lists a TIA Portal whose starter's process id Windows had given to another program. Before, it went
  missing from the list.
- The first tag list on a project with much hardware says when it is checking which I/O is fail-safe, with the device it
  is at; before, nothing showed for 10 to 20 s.
- `tia_add_call` checks the parameters and the network number before it makes the instance DB. A wrong one used to leave an
  instance DB that nothing calls.
- A refused change no longer says "TIA Portal may have changed part of it" when the bridge only had TIA Portal compile a block to
  read it. It says which block was compiled.
- More is checked before TIA Portal changes anything. `tia_write_source` refuses a `number` that cannot be given (taken, or not
  exactly one new block) before it generates; before, the blocks were there already. `tia_write_tags` refuses a value that is no
  text before it makes the table. An import TIA Portal refuses leaves no new, empty folder behind.
- `tia_import_xml` and `tia_restore_backup` back up the tag table they replace, and refuse when that is not possible; they replaced it
  without a backup. A waiting import says "replaces the existing one", and the table stays in its folder.
- Restoring a tag table's backup puts it back as it was, also with an address no block can use.
- When TIA Portal had to compile a block so that a refused call could read it, the answer says that this can have updated the calls
  in the block, unless its change time shows it did not.
- A tag TIA Portal refused is no longer counted as written. A tag change's result in *Pending changes* and
  *Activity* names the table and any refused tag; it said only "1 backup".
- Restores in a project with several PLCs go to the backup's PLC.

## What used to work and is now refused or different

- `tia_write_tags` refuses tags TIA Portal stores but rejects where they are used. These are String, WString, DTL and
  Date_And_Time tags, `:P` addresses, `%MX…`, a timer or counter address with the wrong type, byte addresses above
  65535, bit numbers above 7, and anything that is not an input, output, bit memory, timer or counter address (such as
  `%DB1.DBX0.0`). Declare String and DTL values in a DB instead.
- `tia_write_tags` refuses the whole call when a tag has no name, or a new tag has no `data_type` or no address (also
  one of a PLC data type). Before, review mode staged such a tag, and directly it was an error row while the other
  tags were written.
- Names over 128 characters (tags, interface members, folders) are refused before anything is written. TIA Portal used
  to take them and fail later.
- Changing, restoring or deleting an instance of a library type is refused, and so is deleting a folder that holds
  one. Edit the type in the project library and release a version. Copying and reading stay allowed.
- In read-only mode, opening a project with `upgrade=true` and closing a project with `save` (saving or discarding its
  changes) are refused.
- A number or true/false argument that is neither (for example `wait_seconds="abc"`) is refused by every tool; before,
  it counted as not given. `tia_connect` with an unknown `mode` is refused instead of attaching.
- An object argument given as a list, a number or other text is refused, naming the expected form, and so is a list
  argument (`tags`, `edits`) given as an object or a value, or a tag in `tags` that is no object (it was staged as it
  was). Before, `tia_create_block` with `interface` as a list created the block with no interface and said nothing.
- A tool call whose arguments are a list or a plain value, or a request whose `params` is not an object, gets one
  clear error saying nothing was changed. Before, a list of arguments was taken as no arguments.
- A project with no PLC is said plainly: the listing tools (`tia_list_plcs`, `tia_list_blocks`, `tia_list_tags`,
  `tia_compile`, `tia_find_references`) answer a count of 0 with a note, and `tia_list_backups` lists the project's
  backups. Before, most of them failed and `tia_find_references` answered "0 uses".
- Every refusal or failure of a tool that changes the project now says whether it changed anything: "Nothing was
  changed." when TIA Portal was asked to change nothing and nothing was staged, "'X' was not changed" when the bridge
  looked after the failure, otherwise which blocks to check. The app's *Apply* and *Apply all* and the dashboard's
  *Restore* say it in the same words. The log, the activity list and the pending change keep that text together with
  TIA Portal's own error; before, the log and the activity list held only the error. The README's *When a change fails*
  says what to do for each answer.
- `tia_write_tags`: when TIA Portal refuses a tag the checks let through, the answer says which tags were written,
  which not and why. When none was written the call fails (it answered as a success, and a pending change counted as
  applied), and the table gets no change mark. A comment that was set before the error counts as a change.
- A source or an XML from which TIA Portal makes nothing, without giving an error, is now a failure instead of a
  success; when only some blocks of a source are missing, the answer and the applied change name them.
- A pending change whose file is gone is listed as broken ("discard it") and refused by *Apply*, without waiting:
  reading it waits only while its file is being written.
- `tia_add_call` refuses to call a block as a multi-instance of itself.
- Titles and comments that `tia_create_block` and `tia_add_call` write go into the editing language only, as TIA
  Portal itself does. Before, the same text went into every project language, so it looked translated when it was not.
- `tia_list_blocks` checks whether blocks are consistent for the first 100 rows only. A longer list says so: filter
  with `folder` or `name_contains`, or run `tia_compile`.
- `tia_find_references` counts declarations too, so its numbers are higher than before.
- New backups appear for tag tables (see above).
- When TIA Portal does not answer a safety check (a block's language, an F-runtime group's block names, a folder's
  blocks, a library type, an F module's parameters or addresses), the write is refused and the answer says what
  could not be read. Before, an unanswered read counted as "not a safety block" or "no fail-safe I/O" and the write
  went ahead; a folder holding a fail-safe block could be deleted that way.
- Replacing a know-how protected block is refused by `tia_import_xml` and `tia_restore_backup` too (`tia_write_source`
  already refused it): TIA Portal does not export its code, so it could never be brought back.
- Read-only and review mode (`TIA_MCP_READ_ONLY`, `TIA_MCP_REVIEW`, set by the Claude Desktop extension) are off only
  when empty or `0`, `false`, `no`, `off`. Any other value, including one nobody filled in, switches them on; before,
  only a few spellings switched them on and anything else left them off.
- New blocks written with `folder` are generated straight into it, also when they do not compile: before, each was
  generated into the root and moved (export, delete, import), which took most of a 26 s write of three blocks on a
  big F-CPU project, and a block with errors stayed in the root. A restored block that does not compile goes back into
  its folder too. Data types next to new blocks are still moved, as before. When generating fails, a folder the write
  created is removed again while it is empty.
- `tia_status` says whether the bridge is read-only and in review mode, and why (an extension setting, `--read-only`, the
  app's switch, or a value nobody filled in, which it also lists as a problem); the app's *Review* button explains it too.
- Pending changes, backups, the change log, the app's *Changes by Claude* marks and the known uses before a delete go
  by the project file, not only by its name. A copy of a project (same name, another folder) no longer lists or marks
  the other copy's pending changes, backups and changes. Applying a pending change in another project than the one it
  was made for is refused, and restoring one of the other copy's backups needs `allow_other_project`; both refusals
  name the files. Entries from before this version have no file recorded and still go by the name. Different spellings of one
  file count as that file: an 8.3 short name (`C:\PROGRA~1\...`), a mapped network drive or a SUBST drive and the
  path it points to. A logon saved under an older spelling is still found.

## Known limits

- Tested on TIA Portal V20 and V21. Not tested: V17–V19 and multiuser projects. Projects with several PLCs and library
  types are tested only against the bridge's simulation of TIA Portal.
- The first cross-reference search in a project builds its index: about a minute on a large project. After an update,
  or after switching between bridge versions, it is built once more.
- Deleting a block or tag table that is still used is not refused, only reported, and only if the index was built
  before. Ask Claude to call `tia_find_references` first when unsure.
- Tag addresses beyond the CPU's own memory (for example `%M20000.0` on a CPU with less) are not refused; TIA Portal
  reports them where the tag is used.
- On an F-CPU without fail-safe modules, every `%I`/`%Q` tag change is refused, because the bridge cannot yet tell
  "none" from "one it does not recognise".
- A folder with `/` or `\` in its name cannot be named in any tool.
- A project archive (`.zap*`) is not opened; retrieve it in TIA Portal first.
- GRAPH blocks are read (steps, transitions, actions) but their steps, transitions and actions are not changed.
- A block with unsaved changes open in TIA Portal's editor has not been tested yet.
- Backups and finished pending changes (about 50 KB each) are never deleted automatically. The README says how to delete
  old ones by hand.
- In a new session, the first write to a project with very large hardware spends about 8 s finding the PLCs.
