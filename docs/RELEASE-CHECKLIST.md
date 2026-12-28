# Release checklist

> Written on 2026-12-10, brought up to date on 2026-12-20, after the move to this repository. The release candidate
> **0.15.0-rc.1** was published on 2026-12-20 and **0.15.0-rc.2** follows on 2026-12-28, both pre-releases on GitHub. This page lists what must be true before 1.0, where
> each is shown, and where it stands today. Nothing here tags or releases anything: the version, the tag and the release
> are the owner's. Commits named before 2026-12-20 are in the owner's private archive, not here.

## What is still missing for 1.0 (2026-12-20)

In plain words, and who it waits on:

1. **About two weeks of daily use** of the release candidate without a serious bug. *(the owner)*
2. **The release candidate on another project**: one of the three real projects needs the owner's log on. *(the owner, then the VM)*
3. **Offline mode on a real VCI export** (*Offline 5*): read fine on 1,556 files exported block by block from a real
   project; only a VCI export made with TIA Portal's menu has the `.vci` and `.liblink` files. *(the owner: a copy of
   their VCI export, or one click session)*
4. **The click tests** under *Needs the owner*, each a few minutes; or the owner decides they can wait. *(the owner)*
5. **Code signing**: which certificate. *(the owner)*
6. **The everything run on the 1.0 build.** *(the VM)*

The plan (`docs/DEVELOPMENT.md`, *Plan to 1.0*): feature freeze after 0.14 → the everything run after each release →
release candidates tested on another TIA Portal version and another project → about two weeks of daily use without a
serious bug → 1.0, code-signed.

## Before the release candidate (done: 0.15.0-rc.1)

The list the release candidate was made with. The same rows hold again for the 1.0 build.

| What must be true | Where it is shown | Today (2026-12-20) |
|---|---|---|
| All tests pass on .NET 8 and on .NET Framework 4.8 | In the VM before each push: `dotnet test` (.NET 8) and, for .NET Framework 4.8, `dotnet test tests/TiaMcpBridge.Tests -p:TestNet48=true -f net48` | **True.** GitHub builds every push to `main` too and runs the .NET 8 tests there (free on a public repository); the .NET Framework 4.8 tests run only in the VM |
| The everything run: V20 with the F-CPU copy and a small project, and V21 | `docs/EVERYTHING-RUN.md`; one *Done* entry "Everything run, …" per run | Done on 2026-12-19, the day before the release candidate (the entry is in the private archive). Again on the 1.0 build |
| No open item in `docs/BACKLOG.md` *Open* that the reviewer marks for the release | `docs/BACKLOG.md`, *Open* | None is marked. Open and part of 1.0 (offline mode): *Offline 5* (the VCI export, the owner) |
| No known serious bug (what counts as serious: `docs/DAILY-USE.md`) | `docs/BACKLOG.md`, *Open* | **True.** None known. Found and fixed since 2026-12-14, among others: an export deeper than 260 characters was "not found" on .NET Framework (`1afa2ab`); a write that never answers now says what it waits on and that the project may be partly changed (`2de1f47`) |
| The checks that need a click are done, or the owner decides they can wait | `docs/BACKLOG.md`, *Needs the owner* | Five wait (see item 4 above). Done on 2026-12-14 with the owner: the app ended while it applies, the app on V21, the pending list with many entries, a block open in TIA Portal's editor |
| Offline mode read on a real export: every block, a search, a compare | `docs/BACKLOG.md`, *Offline 5* (a real export of a project copy, outside the repository; only counts and times written down) | **Partly.** Blocks exported one by one from a real project copy (2026-12-17): every tool and check over 1,556 files, 500 calls in one bridge without growing memory (`f995272`). Exports from V20 and V21 read alike (`f15c5ab`). A VCI export made by TIA Portal itself is still to be tried |
| README matches the tools | `ReadmeToolsTests` (tool list, the review-only list, the `allow_*` table, and every offline tool and check in the README, the offline guide and the release notes, `cc1e342`) | **True.** Passes |
| `CHANGELOG.md` says everything a user notices | `CHANGELOG.md` | **True.** The changes after the first release candidate are under *0.15.0-rc.2* |
| Release notes for users of v0.14.2 | the release 0.15.0-rc.1 on GitHub, from `CHANGELOG.md` | Published with the release candidate |
| The version number and the tag | README, *Releasing* | **Done:** `v0.15.0-rc.1`, and `v0.15.0-rc.2` (the owner asked for it on 2026-12-28). The next ones are the owner's |
| The release build: zip and `.mcpb` attached, `TiaMcpBridge.exe --check` clean on the downloaded zip | the GitHub release; *Everything run*, part 0 | GitHub attaches both at the tag. `--check` on the downloaded zip: part 0 of the next everything run |
| If GitHub cannot build at the tag: the same files from the VM | `.\tools\Build-Review.ps1 -Version X.Y.Z -Commit vX.Y.Z` (after `git fetch --tags`): the workflow's steps in a fresh clone, then `TiaMcpBridge-win-x64.zip` and `TiaMcpBridge.mcpb` in `C:\TIA-MCP-builds\vX.Y.Z`. The owner attaches both to the GitHub release by hand | A spare way only: GitHub builds every push again. Tried on 2026-12-14 with a made-up version and without a tag: tests, manifest and `--check` fine |
| A build of `main` to try before the tag | The VM's `C:\TIA-MCP-builds` (zip and `.mcpb`, made by `tools\Build-Review.ps1`) | **True.** The newest five are kept; the newest name is under *Needs the owner* in the backlog |
| The release exe allowed in TIA Portal on the owner's PC | TIA Portal's *Openness access* window, first attach | The owner's click (the session allows only exes built from the repository) |

## Release candidate → 1.0

| What must be true | Where it is shown | Today (2026-12-20) |
|---|---|---|
| The release candidate tested on another TIA Portal version | `docs/BACKLOG.md`, *Done* (V21 run, 2026-12-05 to 12-07) | V21 done on the upgraded test project; to repeat with the release candidate |
| The release candidate tested on another project | *Open*: *Three more real projects* (the owner's archives, as `_Zap_Test` copies in the VM) | The projects are on the VM since 2026-12-14; one needs the owner's logon (ProjectC). Offline, two real PLCs were read block by block |
| About two weeks of daily use without a serious bug | `docs/DAILY-USE.md` (what to try, what is serious, how to report it) | Can start: the release candidate is published |
| 1.0 is code-signed | *Needs the owner*: *Code signing for 1.0* (a certificate from a CA, or Azure Trusted Signing, and a secret for CI) | Waiting for the owner's choice |
| The everything run on the 1.0 build | `docs/EVERYTHING-RUN.md` | After the two weeks |
| Release notes for 1.0 | from `CHANGELOG.md`, as for the release candidate | After the two weeks |

## Not needed for 1.0

Decided for after 1.0, so they do not hold it up: deleting old backups automatically (*Needs the owner*, *After 1.0*),
refusing tag addresses beyond the CPU's memory, finding the PLCs in the background, and the other items under
*After 1.0* in `docs/BACKLOG.md`. Not tested and named as a known limit: TIA Portal V17–V19 and multiuser projects.
