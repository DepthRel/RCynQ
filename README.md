<p align="center"><img src="Docs/images/banner.svg" alt="RCynQ: Remote Code sYNchronization, Quick" width="100%"></p>

# RCynQ

**Remote Code sYNchronization, Quick: ship your code to a remote machine without a commit.**

<p>
  <a href="https://github.com/RCynQ/RCynQ/actions/workflows/ci.yml"><img alt="CI" src="https://github.com/RCynQ/RCynQ/actions/workflows/ci.yml/badge.svg?branch=main"></a>
  <img alt="License: GPL-3.0-or-later" src="https://img.shields.io/badge/license-GPL--3.0--or--later-9333EA">
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-512BD4">
  <img alt="Platforms" src="https://img.shields.io/badge/platforms-Windows%20%7C%20Linux%20%7C%20macOS-2563EB">
</p>

[Project page](https://rcynq.github.io/) · [Documentation](Docs/README.md)

The repository sits in a closed network. Your computer is somewhere else, and the two cannot connect to each other. RCynQ links them, directly or through a Relay that both can reach, and from then on you edit files where you are and press one button to deliver them — or to get the latest version.

```
 Workstation                 Relay                    Origin
 you work here  ─────────▶  passes traffic  ───────▶  the repositories
                ◀─────────  it cannot read  ◀───────  live here
```

## What you get

- **Pull.** One button brings the current branch from the Origin, even into an empty folder.
- **Send changes.** Uncommitted edits travel as a patch in either direction. Conflicts are shown file by file and can be merged with Git or in your own merge tool (VS Code, Visual Studio, JetBrains, KDiff3, Meld…).
- **Patch files.** Save the changes you pick to an ordinary `.patch` file, then apply it whole or file by file. Nothing is staged or committed.
- **Unpushed commits, too.** Building a branch or preparing a release? Commits reach the Origin as they are, with the same hashes and authors. The rules are strict: only if the Origin allows it, only to its checked out branch, only as a fast-forward. RCynQ itself never pushes.
- **Through Relays.** Put one or more Relays on the way: a cloud VM, a bastion host, an office gateway. Each only forwards the connection to the next node.
- **Several repositories.** Register as many as you need on the Origin and switch between them from either side, without a restart. A repository the Workstation does not have yet is downloaded into the folder you choose.
- **The Origin stays in your hands.** RCynQ writes no remotes, refs or settings into its repository and creates no commits. Only the files you sent or applied change there, and the branch moves forward only if you allowed commits.
- **A Relay never sees your code.** Traffic is encrypted end to end, so a Relay passes it on but cannot read it. Patches are signed, protected against replay and applied all-or-nothing.
- **Works where an SSH server is not allowed.** An end node accepts connections either through its SSH server or on its own TLS port.
- **Quick to connect.** An invitation, one line of text, joins a node to the chain; node files do the same where an invitation cannot be used.
- **Window or terminal.** Windows, Linux and macOS; a desktop application and a command line (`rcynq`). A portable package keeps settings, keys and data in its own folder.

## Install

| System | Package |
|---|---|
| Windows | `RCynQ-<version>-setup.exe` (for you only without administrator rights, or for all users) or the portable `RCynQ-<version>-win-x64.zip` |
| Debian, Ubuntu | `RCynQ-<version>-linux-x64.deb` (`sudo apt install ./RCynQ-<version>-linux-x64.deb`) or the portable `.tar.gz` |
| macOS | `RCynQ-<version>-osx-arm64.tar.gz` (Apple silicon) or `osx-x64` (Intel) |

## RCynQ and the alternatives

RCynQ is made for one job: a Git workflow through a chain of machines. When the job is simpler, one of these may be enough.

| Tool | What it does | Through other machines | What it knows about Git | Choose it when |
|---|---|---|---|---|
| **RCynQ** | Sends uncommitted edits as a patch, brings branches back, can deliver commits | Yes, through one or more Relays that cannot read the traffic | Branches, commits, conflicts file by file, your own merge tool | The repository is in a closed network reachable only through other machines, and you want a normal Git workflow without throwaway commits |
| rsync / scp | Copies files over SSH in one direction | Yes, through SSH jump hosts | Nothing: it overwrites files and sees no branches or conflicts | You need a one-off copy of files and nothing but SSH can be installed |
| Syncthing | Keeps folders in sync between devices all the time | Yes, through relay servers that pass on encrypted data | Nothing: syncing a `.git` folder is risky, and a conflict leaves extra copies of files | You want ongoing sync of ordinary folders rather than a Git repository |
| VS Code Remote-SSH | Edits files right on the remote machine | Yes, through ProxyJump | Works with Git on the remote machine as usual | You have SSH to the machine with the code and may install VS Code Server there; the code then never leaves it |
| git format-patch / bundle | Packs changes or commits into a file | You carry the file yourself | All of Git, by hand | Changes are rare and you already have a convenient way to move files |

Where RCynQ falls short: it has to be installed on every node of the chain, and it is a young project without a long track record.

## Questions and answers

### How do I get uncommitted code to a computer I cannot reach directly?

Install RCynQ on your computer (the Workstation), on the computer with the repository (the Origin) and, if the two cannot see each other, on a machine both can reach (a Relay): a cloud VM, a bastion host, an office gateway. Send changes then delivers your edits as a patch, and Pull brings the current branch back, even into an empty folder. No commit or push is needed.

### Who is RCynQ for?

For developers whose repository lives in a closed network while they would rather work somewhere else, on their own laptop and in their usual editor. For example, when code may not go to an outside Git server and the machine with the repository is reachable only through a chain of RDP, VPN or jump hosts.

### Can a Relay read my code?

No. Traffic is encrypted end to end, so a Relay passes it on but cannot read it. A Relay holds no repository, and the keys of the nodes in its `authorized_keys` may only forward to the next node, not run commands.

### Do I need access to a Git server or rights to push?

No. Branches come from the Origin as an incremental Git bundle along the chain itself. On the Origin RCynQ never pushes, creates no commits and writes no remotes, refs or settings into the repository: only the files you sent change. You push from there yourself, when you choose.

### What happens if a file was changed on both sides?

RCynQ shows the conflict file by file. Keep your changes, take the incoming ones (the replaced files are backed up), merge with Git, or resolve it in your own tool: VS Code, Visual Studio, JetBrains, KDiff3, Meld or any other. Nothing is written until every file is merged.

### Can I send finished commits instead of edits?

Yes, once the Origin allows it in its settings; it is off by default. Commits arrive as they are, with the same hashes, authors and order, and only as a fast-forward of the branch checked out on the Origin.

### How are the changes protected?

The manifest of a patch is signed with ECDSA P-256 together with the repository name. Each patch is accepted once and applied whole or not at all, and its paths cannot leave the working tree or reach `.git`.

### Are there limits on repository size, binary files, Git LFS or submodules?

No, RCynQ sets no such limits.

### What do I install, and which ports must be open?

RCynQ on every node and Git on the Workstation and the Origin. Keep the versions on the nodes up to date. A node accepts connections through its SSH server (port 22) or, where an SSH server is not allowed, on its own TLS port (18444 by default). A Relay always uses SSH. On Windows no administrator rights are needed, and there is a portable version.

### Which systems does it run on, and what does it cost?

Windows, Linux and macOS (Apple silicon and Intel), as a desktop application and as the `rcynq` command line. It is free and open source under GPL-3.0-or-later.

## Documentation

- [Setup guide](Docs/En/SetupGuide.md) — from three bare computers to the first Pull.
- [Architecture](Docs/En/Architecture.md) — how the nodes talk and what protects the exchange.
- [Development](Docs/En/Development.md) — build, tests, localization, packaging.

The same documents are translated into [Deutsch](Docs/De/SetupGuide.md), [Español](Docs/Es/SetupGuide.md),
[Français](Docs/Fr/SetupGuide.md), [Português](Docs/Pt/SetupGuide.md) and [Русский](Docs/Ru/SetupGuide.md); the full
list by language is in [Docs](Docs/README.md).

## Build

Requires the .NET SDK named in `global.json` and Git.

```
dotnet build RCynQ.slnx
dotnet test RCynQ.slnx
```

## License

RCynQ is free software: you may use, study, share and change it under the terms of the GNU General Public License,
version 3 or (at your option) any later version ([LICENSE.txt](LICENSE.txt)). It comes without any warranty. The
components of other authors and their licenses are listed in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).

## Packages

Packages and installers are made by the scripts in `Scripts/`: `Scripts/build-release.ps1` builds every package of a release at once (Windows, Linux, macOS, then the Windows installer); the single steps are in `Scripts/App`. See [Scripts/README.md](Scripts/README.md).
