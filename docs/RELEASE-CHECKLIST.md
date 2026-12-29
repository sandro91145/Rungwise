# Release checklist

What must be true before any new version. There is no 1.0 goal any more (the owner, 2026-12-29): when enough useful work is finished,
the reviewer suggests a version and the owner decides. Nothing here tags or releases anything: the version, the tag and the release
are the owner's. Versions so far: **0.15.0-rc.1** (2026-12-20), **0.15.0-rc.2** (2026-12-28) and **0.15.0-rc.3** (2026-12-29). Commits named before 2026-12-20 are in
the owner's private archive, not here.

## Before a version

The right column shows how it stood for the first release candidate; check every row again for the next version.

| What must be true | Where it is shown | Today (2026-12-20) |
|---|---|---|
| All tests pass on .NET 8 and on .NET Framework 4.8 | In the VM before each push: `dotnet test` (.NET 8) and, for .NET Framework 4.8, `dotnet test tests/TiaMcpBridge.Tests -p:TestNet48=true -f net48` | **True.** GitHub builds every push to `main` too and runs the .NET 8 tests there (free on a public repository); the .NET Framework 4.8 tests run only in the VM |
| The everything run: V20 with the F-CPU copy and a small project, and V21 | `docs/EVERYTHING-RUN.md`; one *Done* entry "Everything run, …" per run | Done on 2026-12-19, the day before the release candidate (the entry is in the private archive). Again on the 1.0 build |
| No open item in `docs/BACKLOG.md` *Open* that the reviewer marks for the release | `docs/BACKLOG.md`, *Open* | None is marked. Open then (offline mode): *Offline 5* (the VCI export, the owner) |
| No known serious bug (what counts as serious: `docs/DAILY-USE.md`) | `docs/BACKLOG.md`, *Open* | **True.** None known. Found and fixed since 2026-12-14, among others: an export deeper than 260 characters was "not found" on .NET Framework (`1afa2ab`); a write that never answers now says what it waits on and that the project may be partly changed (`2de1f47`) |
| The checks that need a click are done, or the owner decides they can wait | `docs/BACKLOG.md`, *Needs the owner* | Five wait (see item 4 above). Done on 2026-12-14 with the owner: the app ended while it applies, the app on V21, the pending list with many entries, a block open in TIA Portal's editor |
| Offline mode read on a real export: every block, a search, a compare | `docs/BACKLOG.md`, *Offline 5* (a real export of a project copy, outside the repository; only counts and times written down) | **Partly.** Blocks exported one by one from a real project copy (2026-12-17): every tool and check over 1,556 files, 500 calls in one bridge without growing memory (`f995272`). Exports from V20 and V21 read alike (`f15c5ab`). A VCI export made by TIA Portal itself is still to be tried |
| README matches the tools | `ReadmeToolsTests` (tool list, the review-only list, the `allow_*` table, and every offline tool and check in the README, the offline guide and the release notes, `cc1e342`) | **True.** Passes |
| `CHANGELOG.md` says everything a user notices | `CHANGELOG.md` | **True.** The changes after the second release candidate are under *0.15.0-rc.3* |
| Release notes for users of v0.14.2 | the release 0.15.0-rc.1 on GitHub, from `CHANGELOG.md` | Published with the release candidate |
| The version number and the tag | README, *Releasing* | **Done:** `v0.15.0-rc.1`, `v0.15.0-rc.2` (the owner asked for it on 2026-12-28) and `v0.15.0-rc.3` (asked for on 2026-12-29; the owner makes the tag). The next ones are the owner's |
| The release build: zip and `.mcpb` attached, `TiaMcpBridge.exe --check` clean on the downloaded zip | the GitHub release; *Everything run*, part 0 | GitHub attaches both at the tag. `--check` on the downloaded zip: part 0 of the next everything run |
| If GitHub cannot build at the tag: the same files from the VM | `.\tools\Build-Review.ps1 -Version X.Y.Z -Commit vX.Y.Z` (after `git fetch --tags`): the workflow's steps in a fresh clone, then `TiaMcpBridge-win-x64.zip` and `TiaMcpBridge.mcpb` in `C:\TIA-MCP-builds\vX.Y.Z`. The owner attaches both to the GitHub release by hand | A spare way only: GitHub builds every push again. Tried on 2026-12-14 with a made-up version and without a tag: tests, manifest and `--check` fine |
| A build of `main` to try before the tag | The VM's `C:\TIA-MCP-builds` (zip and `.mcpb`, made by `tools\Build-Review.ps1`) | **True.** The newest five are kept; the newest name is under *Needs the owner* in the backlog |
| The release exe allowed in TIA Portal on the owner's PC | TIA Portal's *Openness access* window, first attach | The owner's click (the session allows only exes built from the repository) |

**For 0.15.0-rc.3 (2026-12-29):** both test suites pass; the everything run on `dd74d64` found no bug (V20 with the F-CPU, small projects on V20 and V21). Bug 167, a gap in the safety guard, was found after it and fixed in `dcf1453`; with that build one round of changes and all refusals were repeated on V20, and the refusals on V21 with the F-CPU. `src/` has not changed since `dcf1453`;
no bug is open; README, changelog and release notes are written. Waiting for the owner, and not holding it up: a look at the hardware and port lists, and an archive of a protected project.

Also: the release notes say that the files are not code-signed (the owner, 2026-12-29), and that TIA Portal V17 to V19 and multiuser
projects are not tested.
