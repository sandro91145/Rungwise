# Developing TIA MCP Bridge

How to build, test and release the bridge, and how to test it against a real TIA Portal on Windows.
Written for whoever continues the work, including a Claude Code session running on the developer's PC.

## Layout

| Path | What |
|---|---|
| `src/TiaMcpBridge/Mcp/` | MCP stdio server: protocol, background calls (`CallTimeout`, `tia_status wait_seconds`), call titles |
| `src/TiaMcpBridge/Tools/ToolCatalog.cs` | All tools: names, descriptions, schemas, handlers, and the instructions sent to Claude |
| `src/TiaMcpBridge/Tia/` | Everything that talks to TIA Portal through Openness (late-bound, V17 and later) |
| `Tia/PlcOps.cs` | Blocks: list, read, write source, import/export XML, move, delete, backups, restore, compile |
| `Tia/NetworkEdit.cs` | Read and change single networks of big LAD/FBD/STL blocks |
| `Tia/CallNetwork.cs` | `tia_add_call`: call networks built from the called block's interface |
| `Tia/NewBlock.cs` | `tia_create_block`: new LAD/FBD FC/FB in the project's own export format |
| `Tia/Staging.cs` | Review mode: pending changes, apply order, dependencies |
| `Tia/Backups.cs`, `Tia/ChangeLog.cs` | Backups before every change (XML, or SCL source for broken blocks), change log |
| `src/TiaMcpBridge/App/`, `Viewer/`, `Setup/` | The WinForms app: tree, LAD/FBD/GRAPH viewer, compare view, pending changes, dashboard, setup |
| `tests/FakeOpenness/` | A simulated `Siemens.Engineering.dll`, so the tests run without TIA Portal (also on Linux) |
| `tests/TiaMcpBridge.Tests/` | xUnit tests; `Fixtures/SimaticML/` holds real TIA Portal exports (V20/V21) |

## Build and test

Requirements: .NET 8 SDK (tests) and the .NET Framework 4.8 targeting pack (the bridge itself). TIA Portal is not needed for the tests.

```
dotnet test tests/TiaMcpBridge.Tests
dotnet test tests/TiaMcpBridge.Tests -p:TestNet48=true -f net48   # the same tests on .NET Framework 4.8 (Windows; GitHub runs net8.0 only, on every push)
.\build.ps1                      # tests + dist\TiaMcpBridge\TiaMcpBridge.exe + zip
dist\TiaMcpBridge\TiaMcpBridge.exe --check
```

Always build the Windows target on its own and look at its exit code. A `net8.0` build that succeeds says nothing about `net48`
(e.g. `ConditionalWeakTable.AddOrUpdate` exists only in .NET 8):

```
dotnet build src/TiaMcpBridge -f net48 -c Release
```

**The tests also run on Linux.** A test that starts a program, reads the registry or calls a Windows
DLL returns early there (`WindowsOnlyTests` fails when one does not). A Windows path in a test (`C:\Projects\x.ap20`) is one file name
there: `Path.GetFileName` and `Directory.CreateDirectory` do not split it. Build such paths with `Path.Combine`, or replace `\`
with `Path.DirectorySeparatorChar`, or guard Windows-only checks with `OperatingSystem.IsWindows()`.

**The simulation is not TIA Portal.** It does not check SimaticML against TIA Portal's schema, its exports have no interface,
and a block moved into a folder loses its source there. Every change to generated XML (networks, blocks, attributes) must be
compared with a real export in `Fixtures/SimaticML` in a test, and then tried on a real TIA Portal.

## Testing against a real TIA Portal

1. Open a **copy** of a project (Save as) and check the path in TIA Portal's title bar. Never test on the original.
2. Use only blocks starting with `ZZ_` and the folder `ZZ_Claude_Test`. Never touch safety (F) blocks.
3. Turn **Review first** on in the app, so every change waits under *Pending changes* until it is applied there.
   (The unit tests stage into a temp folder, `TestIsolation.cs`; before that, running them with Review first on filled the
   real *Pending changes* with test blocks.)
4. The first time, TIA Portal asks to allow Openness access: click **Allow** (yes to all).
5. Close the copy without saving at the end.

### From a Claude Code session on this PC

Register the locally built bridge as an MCP server of that session (a separate name, so it does not clash with the
Claude Desktop extension):

```
claude mcp add tia-dev -- "<repository>\dist\TiaMcpBridge\TiaMcpBridge.exe" --log "%LOCALAPPDATA%\TiaMcpBridge\bridge.log"
```

`build.ps1` also works while the server and the app run: it publishes into `dist\TiaMcpBridge.staging` and swaps the files
in, moving a file in use aside as `*.old-<time>` (a later build deletes those once nothing holds them; the `.pdb` of a
running bridge cannot even be moved and is kept). The running bridges keep the old build until they restart: reconnect the
server (`/mcp` in Claude Code) and start the app again (it applies staged changes, so it needs the new build as well).
TIA Portal then asks again for Openness access for the new `.exe`. A failed staged change shows TIA Portal's own error under *Pending changes*.
Only with `--log` (or *Write a log* in the setup) does the bridge write a log: `%LOCALAPPDATA%\TiaMcpBridge\bridge.log`, or with the Microsoft Store Claude Desktop under
`%LOCALAPPDATA%\Packages\Claude_pzs8sxrjxfjjc\LocalCache\Local\TiaMcpBridge\`.

Then work in a loop: run the tools against the copy, read the answers and the log, fix the code, add a test that reproduces
the problem (against a real export where XML is involved), rebuild, try again.

### Unattended in a virtual machine

The owner runs a Windows VM (VMware) with TIA Portal V20 and Claude Code, so a Claude Code session can test and improve the
bridge on its own. In that VM, these rules replace the ones above where they differ:

- **The VM is yours.** Inside it, do what the work needs without asking: install or update tools, change Windows and TIA Portal
  settings, start, stop and restart TIA Portal, the app and Claude Code's MCP server, kill hung processes, copy and delete files
  and test projects, create more projects or PLCs to test with. The owner keeps VMware snapshots to go back to.
  The limits below protect what is **outside** the VM: the owner's PC (`Z:\`) and the GitHub repository.

- **Projects:** a pristine copy lives in `C:\Projects\Line1.S7TIA` and is never opened. Work only on a copy whose path
  contains `_Test` under `C:\Projects`. To start over, close TIA Portal and copy the pristine project again (Save as `_Test`).
  **Never open or write anything under `Z:\`**: that is the VMware shared folder, i.e. the owner's real projects on the host.
- **One TIA Portal** at a time (V20 or V21, both are installed). Before attaching, check with `tia_status` that the project
  path contains `_Test`. The V21 copy is an upgraded copy of the pristine project under `C:\Projects\V21\`.
- **Review mode** stays on, and the owner allows this session to apply its own pending changes with
  `tia_apply_pending_change` after reading them with `tia_pending_changes`. That way the review path is tested too.
  The owner also allows switching *Review first* off for a round that tests the direct write path (in the app, or by removing
  `staging\review-mode.on`); switch it on again at the end of that round.
- **Work list:** `docs/BACKLOG.md`. Take the first open item, test it on the copy, fix what fails with a test that reproduces it
  (against a real export where XML is involved), run `dotnet test`, build the net48 target on its own and check the exit code,
  then commit and push to `main` (`git pull --rebase` first). GitHub builds every push too, but both suites (.NET 8 and 4.8) still run here
  before every one. After an item that changed `src`, make the owner's review build (*Releases*). Mark the item done in the backlog with a one-line result, and add
  any new finding as a new item. Then take the next one.
- **A stop can come at any time** (a usage limit, a restart, the VM short of memory): leave work so that the next session can go on.
  Commit and push each finished step of a long item, with a *Progress:* line under the item that says what is done and what is next;
  a step is only pushed when both suites pass, like any push. Never leave a test project open with unsaved changes between steps: close
  it without saving. Long exports and runs skip what is already there, so they can be started again. **On start:** look at `git status`,
  the *Progress:* lines and whether a TIA Portal is still open with a `_Test` copy, before taking a new item.
- **Every bug gets a line in `docs/BUGS.md`** (owner, 2026-12-24), in the same push as the finding or the fix: what was wrong in plain words,
  found, fixed (or `open`), how serious, who found it, old or new code, commit. The meanings stand at the top of that file; between two levels take
  the higher. Then run `python tools/bug-count.py`: it checks the list and updates the road page. Do not change older lines but for the fix.
  The reviewer checks the ratings. A bug that waits also needs its backlog item. No real names there either: it is public.
- **Real exports as fixtures:** blocks of the copy may be exported into `tests/TiaMcpBridge.Tests/Fixtures/SimaticML/` for tests,
  but anonymised (no customer, plant or person names, no IP addresses).
- **No 1.0 goal, no feature freeze** (the owner, 2026-12-29: "drop 1.0, keep building"): work through *Open* in order, features and fixes alike. A new idea goes to the end of *Open*, with its label and the six points every item has there
  (what it gives, today, what to build, what can go wrong, done when, not in it); the reviewer and the owner set the order. One feature at a time, finished (tests on both targets, a `_Test` copy, README, CHANGELOG) before the next, so that `main` can become a
  version at any time. A bug rated serious comes before any feature.
- **This repository is public.** No real project, PLC, library, company or person name, no real path from the
  owner's projects, no e-mail address, in any commit (code, tests, docs, commit messages). The local guard
  (`.git\hooks`, with the words in `C:\dev\rungwise-local\private-words.txt`) refuses such a commit; never bypass it
  (`--no-verify`). Two local hooks run it: `pre-commit` checks the added lines, the file names and the author, and refuses leftovers of an edit (`*.new`, `*.orig`, `*.bak`, `*.tmp`) and empty source files;
  `commit-msg` the message. Neither is in the repository, and a new clone has none: copy them before the first commit there.
  Temporary files of a script go to the scratchpad, never next to the file they change.
- **Never:** change the version, tag, create releases (unless a backlog item names the version and says the owner
  approved it), change CI, touch safety (F) blocks, or delete anything outside `ZZ_`.
- **When stuck** (a TIA Portal dialog that needs a person, a licence prompt, the same failure three times), or when an item
  needs something an unattended session cannot do (a restart of Claude Code, a click): write it under *Needs the owner* in
  the backlog, push, and go on with the next item. Do not skip an item silently.
- **Openness allow-list:** the owner allows this session to add and refresh TIA Portal's Openness whitelist entries in the
  VM, only for exes built from code committed to this repository, each one logged under *Openness allow-list log* in the
  backlog. Never for other programs, never outside the VM. `tools\Allow-Openness.ps1 <exe>` does it and writes the log line;
  it refuses an exe whose product version does not name a commit on `origin/main`, or whose sources have uncommitted
  changes. After each `build.ps1`, run it again for `dist\TiaMcpBridge\TiaMcpBridge.exe` (a new build is a new hash).
  `-Remove` takes an exe's entries away again (also ones TIA Portal wrote itself, and when the file is gone), logged too.
  A prompt provoked on purpose (an exe not on the list): close it with WM_CLOSE or stop the exe within minutes, then
  remove what TIA Portal wrote with `-Remove`. Before a test that opens that window on purpose, say so under
  *Needs the owner* with the time window in UTC, so the owner does not answer it. Left unanswered, V20 and V21 wrote no entry
  (V20 15 minutes, V21 60 minutes; the one V20 entry thought to come from that was the owner's click, 2026-12-10).
- **Start every program that may use Openness through `tools\Start-Openness.ps1`, and no other way** (the owner,
  2026-12-21, after an unlisted test build opened TIA Portal's window unannounced at 05:30): the bridge (`dist`, a scratchpad
  build, the app), the probes, a review build. `tools\Call-Bridge.ps1` and `tools\Build-Review.ps1` go through it. It
  starts an exe only when TIA Portal's list (read only) names it with this file's hash, or when the *pushed* backlog holds,
  under *Needs the owner*, `- **Do not answer an Openness prompt on the VM, yyyy-MM-dd HH:mm to HH:mm UTC**` covering now (times in UTC, an
  hour at most); then it logs the start under *Openness allow-list log*. Otherwise it refuses and nothing starts. The one
  exception, `TiaMcpBridge.exe --check` and `--build-mcpb`, never attaches. Never start such an exe with `Start-Process`,
  `ProcessStartInfo`, from Bash or by double-click; never load its Openness code another way. `tools\Allow-Openness.ps1`
  stays the only way to add an entry, logged as before.
- **What may connect to TIA Portal:** the bridge built here (`dist`, or a `dotnet publish` of a pushed commit into the session's
  scratchpad, which leaves a `dist` in use alone) and the probes under `tools\` (`ArchiveProbe`, `CompileProbe`, `ExportProbe`, `GenProbe`, `HwProbe`, `LanguageProbe`,
  `NameProbe`, `SettingsProbe`, `SizeProbe`, `UmacProbe`, `XrefProbe`): small programs that ask TIA Portal one question the bridge does
  not ask, with a `_Test` project open only (all but `ExportProbe` and `XrefProbe` refuse any other themselves), not shipped. A new probe is committed and pushed before it runs, like every allow-listed exe. When a
  scratchpad build is no longer used, take its entry away with `-Remove`. Review builds in `C:\TIA-MCP-builds` are for the owner; the
  session runs them only as `--check` or `--build-mcpb`, or in a test install that is put back afterwards.
- **What may be written outside the checkout:** test projects under `C:\Projects` (paths with `_Test`), `C:\TIA-MCP-builds` (only by
  `tools\Build-Review.ps1`), `C:\Rel` (a downloaded release under test), the session's scratchpad and temp folder, the bridge's own data
  (`%LOCALAPPDATA%\TiaMcpBridge` and the Store Claude's copy; *Review first* stays on), and the allow-list entries above. An installed
  bridge and Claude's settings only in a test that takes a snapshot first and puts it back exactly, logged in the backlog.
- **Questions:** technical questions go under *Questions for the reviewer* in the backlog: a reviewing Claude Code session
  answers them within about an hour. Read that section before each item.
- After rebuilding, the running `tia-dev` server still holds the old `.exe`: restart Claude Code (the tools load only at start)
  or ask the owner to reconnect it with `/mcp`.

## Releases

- The version is in `src/TiaMcpBridge/TiaMcpBridge.csproj` (`<Version>`), and each release gets a line in `CHANGELOG.md`.
- A release is published by pushing a tag `vX.Y.Z` (a suffix such as `-rc.1` makes it a pre-release). CI (`.github/workflows/build.yml`) runs the tests, builds
  `TiaMcpBridge-win-x64.zip` and `TiaMcpBridge.mcpb` and attaches them to the release. A run can also be started by hand
  (*Actions* → *build* → *Run workflow*).
- `.\tools\Build-Review.ps1` builds the pushed `main` in a fresh clone on Windows and checks the result (the `.mcpb`
  manifest against its schema, `--check` on the unpacked zip); with `-Version` it makes the files of a release.
- `tools\*Probe` are small programs that ask TIA Portal one question the bridge does not ask. Use them only with a test copy
  of a project open; they are not shipped.

## Starting the VM's loop again by itself

`tools\Rungwise-Loop.ps1` starts Claude Code with the `/loop` line when the last session ended. The switch is OFF until the
owner turns it ON. Only the owner installs it: `.\tools\Rungwise-Loop.ps1 -Do install` (a scheduled task of the logged-on
user, every 5 minutes and at once when switched ON, not elevated, and two desktop shortcuts, *Rungwise loop ON* and *Rungwise loop OFF*);
`-Do uninstall` takes it away. The session it starts asks for no permission (`--dangerously-skip-permissions`, as the owner
starts it by hand) and has Remote Control. `Start-Openness.ps1` guards it like any other session.

- It starts nothing while a Claude Code session is open for this folder, within an hour of the last start, before a usage
  limit resets, off `main`, or when the loop stopped by itself and `docs/BACKLOG.md` has no newer commit on `origin/main`.
  What it cannot find out counts as no. Three starts in a row that end within 5 minutes turn it OFF.
- After a usage limit the window stays open. The check may close that session and start a new one (the owner's decision,
  2026-12-22), only when the script opened it itself (told by the window's and the session's process id **and** start time), Claude
  Code lists it as idle for at least 10 minutes, its transcript ends at a limit whose reset time could be read and has passed, and it
  is the only one open for the folder. It looks again right before. A session you started is never closed: after a limit close it
  yourself, or nothing starts. OFF closes nothing; it says whether a session is open and how to stop it.
- `-Do check -DryRun` says what a check would do now, and why. Every real check writes that line to
  `%LOCALAPPDATA%\RungwiseLoop\log.txt`.
- Install copies the script there, so a later change in the repository does nothing until the owner reads it and installs again.
