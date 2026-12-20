# VTree

An XTreeGold / ZTreeWin-style file manager for every PowerShell drive,
built into the pwsh console.

**Documentation:** [shoji-labs.github.io/docs/vtree](https://shoji-labs.github.io/docs/vtree/). `Get-Help <command> -Online` opens a command's page.

![VTree: the tree, the viewer, a copy job, a prompt inside, the registry, Env: and themes](docs/design/demo.gif)

The same build on Linux (WSL):

![VTree on Linux: the tree, the file window, Unix modes, the viewer and themes](docs/design/demo-linux.gif)

The demos are recorded by `tools\Record-Demo.ps1` (`-Linux` for the second),
which plays `tools\demo.play` or `tools\demo-linux.play` into VTree (no
keys are sent to the desktop), so they can be made again after any change.

VTree is not a program you start from PowerShell. It is a way of using
the PowerShell prompt itself: press a hotkey, or type `vtree` (`xtree` and `ztw` work too), and the
console shows the directory tree, the file window and the statistics panel
of XTree and ZTreeWin. The prompt follows the cursor, so leaving puts you
where you were looking.

## What it does differently

- **Every PowerShell drive.** The file system on Windows, Linux and macOS,
  the registry, `Env:`, variables, functions, certificates and any
  third-party provider are browsed the same way: a SQLite database mounted
  through PwrSqlite becomes a tree of tables, with rows as files.
- **Tags are a variable.** `$Tagged = Get-ChildItem *.log` tags those
  files in the UI; `$Tagged | Remove-Item` at the prompt acts on what you
  tagged in the UI.
- **Commands are cmdlets.** A command letter runs the PowerShell cmdlet it
  stands for, on any provider, with its `-WhatIf`, `-Confirm` and real
  errors.
- **It runs in your session.** `$PWD` follows the cursor live, so your
  prompt (oh-my-posh, Starship, posh-git or your own) always shows the
  folder you are on. There is nothing to restore when you leave.
- **eXecute is your real prompt.** `x` opens a console with PSReadLine,
  your history, completion and profile. Several consoles per drive can run
  side by side: minimise a long build and keep browsing. vim, cmd and
  other console programs run inside the pane.
- **Background work is PowerShell jobs.** Copies, moves and deletes run as
  thread jobs listed by `Get-Job`, and the tree changes while they run.
- **A viewer for any size.** Text, hex and dump views of files of any size
  on any provider. JSON, XML and CSV can be read as records, formatted as
  PowerShell formats them, streamed as you scroll.
- **Works over SSH.** Rendering is VT only; the clipboard is OSC 52; the
  window size is polled.

## Getting started

VTree comes as a PowerShell module, PwrVTree, for Windows, Linux and
macOS. It needs PowerShell 7.6 or later.

```powershell
Install-PSResource PwrVTree
vtree                                    # Enter-VTree; q leaves
```

From a clone it builds itself on its first import, which needs the
.NET 10 SDK:

```powershell
git clone git@github.com:shoji-labs/VTree.git
Import-Module ./VTree/PwrVTree.psd1   # builds lib/ the first time
ztw                                      # Enter-VTree; q leaves
```

Importing the module binds `Alt+z` to enter and leave (set
`$VTreeHotKey` before importing to choose another chord, or `''` for
none).

Status: pre-1.0. What is still missing for the first release is in
[docs/roadmap-1.0.md](docs/roadmap-1.0.md).

## History: XTree, XTreeGold and ZTreeWin

XTree was a DOS file manager written by Jeffrey C. Johnson at Executive
Systems, Inc. It went on sale on April 1, 1985 at the West Coast Computer
Faire. Its ideas are the ones VTree keeps:

- **logging** a disk into a directory tree;
- a **file window** under the tree, and a **statistics panel** beside it;
- **tagging** files, then acting on all of them at once;
- one-letter commands, listed at the foot of the screen.

XTreePro (1987) added logging several disks and the Global view; XTreePro
Gold (1989) added split windows, file viewers and archives; XTreeGold 2
and 3 (1990–1993) added pull-down menus, ZIP support and file compare.
By 1991 it had sold more than three million copies. Central Point Software
bought the XTree Company in 1993, Symantec bought Central Point in 1994,
and the product line ended in the mid-1990s, as Windows took over.

Kim Henkel, an XTreeGold user on OS/2, wrote ZTree Bold to replace it, then
ported it to Windows as **ZTreeWin**, which keeps XTreeGold's layout and
keys and is still sold. VTree follows ZTreeWin's screen and keys, so
anyone who knows either program should feel at home.

The name follows the family's: XTree, ytree, ZTreeWin. The V is for the VT
terminal it draws on, where its ancestors drew on the DOS and Windows
consoles.

VTree is a clean-room implementation: its behaviour is specified in our
own words from the manual and from watching the running program. It
contains no code, text or images from XTree or ZTreeWin.

Further reading:

- [The XTree Fan Page](https://www.xtreefanpage.org/), Mathias Winkler's
  archive of XTree's history since 1997, with a
  [list of every version](https://www.xtreefanpage.org/x30vers.htm) and
  screenshots of each, and [XTree's clones](https://www.xtreefanpage.org/x63clone.htm).
- [XTree](https://en.wikipedia.org/wiki/XTree) and
  [ZTreeWin](https://en.wikipedia.org/wiki/ZTreeWin) on Wikipedia.
- [ZTreeWin](https://www.ztree.com/), its current home.

XTree and XTreeGold are trademarks of their owners. ZTreeWin is a
product of Zedtek Inc. VTree is not affiliated with either.

## License

[MIT](LICENSE), © 2026 Shoji Labs: use, copy, modify and distribute
freely, as long as the copyright notice goes with it. The repository
itself is private.

## Documentation

- [docs/spec](docs/spec): the functional specification.
- [CLAUDE.md](CLAUDE.md): design rules and decisions, with what was
  measured and why.
- [docs/roadmap-1.0.md](docs/roadmap-1.0.md): the work left for 1.0.
