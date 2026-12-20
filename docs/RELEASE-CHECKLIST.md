# Release checklist (draft)

> A draft for the owner, written on 2026-12-10, brought up to date on 2026-12-14 and again on 2026-12-18 (main at
> `db48108`, offline mode included). It lists what must be true before the release candidate and before 1.0, where each
> is shown, and where it stands today. Nothing here tags or releases anything: the version, the tag and the release are
> the owner's.

## What is still missing for the release candidate (2026-12-18)

In plain words, and who it waits on:

1. **The owner picks the commit** that becomes the release candidate, and its version number. *(the owner)*
2. **The everything run on that commit**: V20 with the F-CPU copy and a small project, then V21. The last one was on
   2026-12-14; about 150 commits came after it (fixes, offline mode, tests). *(the VM: the session can run it on any
   commit; best on the one the owner picks, or on today's main if the owner wants it first)*
3. **Offline mode on a real VCI export** (*Offline 5*): read fine on 1,556 files exported block by block from a real
   project; only a VCI export made with TIA Portal's menu has the `.vci` and `.liblink` files, and nobody was there to
   click it. *(the owner: a copy of their VCI export, or one click session)*
4. **A second real PLC offline** (*Open*): the same, block by block, on another real project copy. *(the VM)*
5. **Five click tests** under *Needs the owner* (installing a newer build with a change waiting, the two compares in
   the app, three project languages, library type instances on V20), each a few minutes; or the owner decides they
   can wait. *(the owner)*
6. **GitHub must be able to build at the tag** (billing), or the owner attaches the VM-built files by hand. *(the owner)*

Everything else in the first table below is true today.

The plan (`docs/DEVELOPMENT.md`, *Plan to 1.0*): feature freeze after 0.14 → the everything run after each release →
release candidates tested on another TIA Portal version and another project → about two weeks of daily use without a
serious bug → 1.0, code-signed.

## Before the release candidate

| What must be true | Where it is shown | Today (2026-12-18) |
|---|---|---|
| All tests pass on .NET 8 and on .NET Framework 4.8 | In the VM before each push: `dotnet test` (.NET 8) and, for .NET Framework 4.8, `dotnet test tests/TiaMcpBridge.Tests -p:TestNet48=true -f net48` | **True.** 691 (.NET 8) and 696 (4.8) pass in the VM at `db48108`. GitHub runs the .NET 8 tests only for the release tag or a run started by hand |
| The everything run on today's `main`: V20 with the F-CPU copy and a small project, and V21 | `docs/EVERYTHING-RUN.md`; one *Done* entry "Everything run, …" per run (`docs/BACKLOG-DONE.md`) | **Missing on today's main.** Last done on 2026-12-14 (`08c0827` to `1af8812`). Run it again on the commit that becomes the release candidate (the VM) |
| No open item in `docs/BACKLOG.md` *Open* that the reviewer marks for the release candidate | `docs/BACKLOG.md`, *Open* | None is marked for the release candidate. Open and part of 1.0 (offline mode): *Offline 5* (VCI export, the owner), *A second real PLC, offline* (the VM), *Offline in the app: an export at a glance* (the VM, then a click test). The other open items wait for the owner's projects or clicks |
| No known serious bug (what counts as serious: `docs/DAILY-USE.md`) | `docs/BACKLOG.md`, *Open* | **True.** None known. Found and fixed since 2026-12-14, among others: an export deeper than 260 characters was "not found" on .NET Framework (`1afa2ab`); a write that never answers now says what it waits on and that the project may be partly changed (`2de1f47`) |
| The checks that need a click are done, or the owner decides they can wait | `docs/BACKLOG.md`, *Needs the owner* | Five wait (see item 5 above). Done on 2026-12-14 with the owner: the app ended while it applies, the app on V21, the pending list with many entries, a block open in TIA Portal's editor |
| Offline mode read on a real export: every block, a search, a compare | `docs/BACKLOG.md`, *Offline 5* (a real export of a project copy, outside the repository; only counts and times written down) | **Partly.** Blocks exported one by one from a real project copy (2026-12-17): every tool and check over 1,556 files, 500 calls in one bridge without growing memory (`f995272`). Exports from V20 and V21 read alike (`f15c5ab`). A VCI export made by TIA Portal itself is still to be tried |
| README matches the tools | `ReadmeToolsTests` (tool list, the review-only list, the `allow_*` table, and every offline tool and check in the README, the offline guide and the release notes, `cc1e342`) | **True.** Passes |
| `CHANGELOG.md` says everything a user notices since v0.14.2 | `CHANGELOG.md` | **True.** A line for each change up to `db48108` |
| Release notes for users of v0.14.2 | `docs/RELEASE-NOTES-RC.md` (draft) | Draft, brought up to date on 2026-12-18; the owner reads and edits it into the release |
| The version number and the tag | README, *Releasing* | The owner's |
| The release build: zip and `.mcpb` attached, `TiaMcpBridge.exe --check` clean on the downloaded zip | the GitHub release; *Everything run*, part 0 | After the tag |
| If GitHub still cannot build at the tag (no Actions minutes): the same files from the VM | `.\tools\Build-Review.ps1 -Version X.Y.Z -Commit vX.Y.Z` (after `git fetch --tags`): the workflow's steps in a fresh clone, then `TiaMcpBridge-win-x64.zip` and `TiaMcpBridge.mcpb` in `C:\TIA-MCP-builds\vX.Y.Z`. The owner attaches both to the GitHub release by hand | Tried on 2026-12-14 with a made-up version and without a tag: tests, manifest and `--check` fine. The same script builds every pushed commit since (newest: `db48108`) |
| A build of `main` to try before the tag | The VM's `C:\TIA-MCP-builds` (zip and `.mcpb`, made by `tools\Build-Review.ps1`) | **True.** The newest five are kept; the newest name is under *Needs the owner* in the backlog |
| The release exe allowed in TIA Portal on the owner's PC | TIA Portal's *Openness access* window, first attach | The owner's click (the session allows only exes built from the repository) |

## Release candidate → 1.0

| What must be true | Where it is shown | Today (2026-12-18) |
|---|---|---|
| The release candidate tested on another TIA Portal version | `docs/BACKLOG.md`, *Done* (V21 run, 2026-12-05 to 12-07) | V21 done on the upgraded test project; to repeat with the release candidate |
| The release candidate tested on another project | *Open*: *Three more real projects* (the owner's archives, as `_Zap_Test` copies in the VM) | The projects are on the VM since 2026-12-14; one needs the owner's logon (ProjectC). Offline, one real PLC is read (*Offline 5*) and a second is open (the VM) |
| About two weeks of daily use without a serious bug | `docs/DAILY-USE.md` (what to try, what is serious, how to report it) | Starts after the release candidate |
| 1.0 is code-signed | *Needs the owner*: *Code signing for 1.0* (a certificate from a CA, or Azure Trusted Signing, and a secret for CI) | Waiting for the owner's choice |
| The everything run on the 1.0 build | `docs/EVERYTHING-RUN.md` | After the two weeks |
| Release notes for 1.0 | from `CHANGELOG.md`, as for the release candidate | After the two weeks |

## Not needed for 1.0

Decided for after 1.0, so they do not hold it up: deleting old backups automatically (*Needs the owner*, *After 1.0*),
refusing tag addresses beyond the CPU's memory, finding the PLCs in the background, and the other items under
*After 1.0* in `docs/BACKLOG.md`. Not tested and named as a known limit: TIA Portal V17–V19 and multiuser projects.
