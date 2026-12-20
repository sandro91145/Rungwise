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
dotnet test tests/TiaMcpBridge.Tests -p:TestNet48=true -f net48   # the same tests on .NET Framework 4.8 (Windows; GitHub runs net8.0 only, for a release tag)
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

## Releases

- The version is in `src/TiaMcpBridge/TiaMcpBridge.csproj` (`<Version>`), and each release gets a line in `CHANGELOG.md`.
- A release is published by pushing a tag `vX.Y.Z`. CI (`.github/workflows/build.yml`) runs the tests, builds
  `TiaMcpBridge-win-x64.zip` and `TiaMcpBridge.mcpb` and attaches them to the release. A run can also be started by hand
  (*Actions* → *build* → *Run workflow*).
- `.\tools\Build-Review.ps1` builds the pushed `main` in a fresh clone on Windows and checks the result (the `.mcpb`
  manifest against its schema, `--check` on the unpacked zip); with `-Version` it makes the files of a release.
- `tools\*Probe` are small programs that ask TIA Portal one question the bridge does not ask. Use them only with a test copy
  of a project open; they are not shipped.
