# Code signing policy

**Status (2026-12-29): not signed yet.** Rungwise is preparing its application to the SignPath Foundation's programme for open source projects. Until it is accepted and set up, the released files are
unsigned, and the release notes say so. Once it is active:

> Free code signing provided by [SignPath.io](https://signpath.io), certificate by [SignPath Foundation](https://signpath.org).

## What is signed

- Only `TiaMcpBridge.exe`, built from this repository. The Claude Desktop extension (`TiaMcpBridge.mcpb`) and the zip then contain the signed program.
- Not signed under this policy: the libraries next to it. They are Microsoft's published .NET packages (`System.Text.Json` and what it needs, MIT licence) and are passed on unchanged.
- No part of TIA Portal is included. The program loads Siemens' Openness library from the TIA Portal installed on the user's PC.

## How a release is made

1. The source, the tests and the build script are in this public repository, under the [MIT licence](../LICENSE).
2. A version tag starts the [GitHub Actions build](../.github/workflows/build.yml) on a GitHub-hosted runner. It runs the tests and builds the files. No file built on somebody's own PC is released.
3. Every signing request is approved by hand, one release at a time.

## Roles

The project has one maintainer.

| Role | Who |
|---|---|
| Committer and reviewer | [sandro91145](https://github.com/sandro91145) |
| Approver of signing requests | [sandro91145](https://github.com/sandro91145) |

Much of the code is written and reviewed with Claude, an AI assistant, on the maintainer's behalf. Only the maintainer decides about a release and approves its signature. Everyone in a role must use multi-factor
authentication for GitHub and SignPath.

## Privacy

See the [privacy policy](PRIVACY.md).

## Something wrong with a signed file?

Open an [issue](https://github.com/sandro91145/Rungwise/issues). If a signed file or an account may be compromised, signing stops until it is cleared up, and SignPath Foundation is told.
