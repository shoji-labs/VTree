# Roadmap to 1.0

What is left before PwrZTree's first release. Scope and priorities are the
user's (CLAUDE.md, "Decisions", 2026-10-24): the core browser plus the
viewer; file operations are low priority; **1.0 is tested on Windows
only**; Gallery publishing is delayed. Spec references are to
[docs/spec](spec).

## Done

- [x] Session mode: `Alt+z` and `Enter-ZTree` (`ztw`), `$PWD` following the
      cursor, the user's prompt on leaving.
- [x] Tree and file window on any PSDrive; Log (`L`) of `Get-PSDrive`;
      `+` `*` `-` logging; the statistics panel.
- [x] File window formats (Alt-F); tagging (`T`, `U`, `I`, Space,
      Ctrl-T/U); `$Tagged` as a live variable.
- [x] eXecute (`x`, `X`): consoles per drive, PSReadLine, programs in a
      pane.
- [x] Edit (`E`) in the file window, the editor in a pane.
- [x] Viewer (`V`): text, wrap, hex, dump at any size; search and go-to;
      JSON, XML and CSV as records; SQLite databases through PwrSqlite.
- [x] Window resize; file links (OSC 8); build on first import.

## Must have for 1.0

- [x] **Filespec** (`F`, Ctrl-F toggle): the grammar in spec 01 §1.4, shown
      in the panel's `FILE` line and applied to the file window and the
      statistics (Total and Matching).
- [x] **Branch, Showall, Global** (`B`, `S`, `G`, and Ctrl- for tags
      only): the items of a branch, a drive, all logged drives in one list.
- [x] **Sort** (Alt-S): the ten sort keys of spec 01 §1.2.4, and the
      direction.
- [x] **Tag commands in the tree**: Ctrl-T/Ctrl-U (drive), Ctrl-F7/F8/F9
      (branch), `I` invert; only the items the filespec lists.
- [x] **Jobs are visible**: the Jobs entry on the taskbar (every job in
      `Get-Job`, finished ones until acknowledged) and the terminal's
      indicator (OSC 9;4) for them.
- [x] **Help** (F1): the keys of the window in focus.
- [x] **Ctrl-I is Tab on the wire**: Alt+I inverts the list too.
- [x] **A clean first run** on Windows: no SDK and an old SDK say what to
      install (`winget install Microsoft.DotNet.SDK.10`); a clone on
      `PSModulePath` builds and imports by name.

Known limits of these:
- Jobs started at an eXecute prompt run in that console's runspace, so
  they are not in the user's `Get-Job` and not on the Jobs entry.
- Ctrl-S (Showall, tagged only) is flow control in some consoles (XOFF):
  it can pause output instead. Ctrl-B is tmux's and wmux's prefix.

## File operations (in 1.0 scope, low priority)

Each runs the real cmdlet as a thread job (`Operations`), followed by the
live tree, with its progress on the status line, the taskbar and the
terminal's indicator.

- [x] **Copy** (`C`), **Move** (`M` in the file window), **Rename** (`R`,
      also a folder in the tree): ZTW's prompt with PowerShell's history
      and completion, the cmdlet's own progress shown live.
- [x] Ctrl-C: copy the tagged items.
- [ ] **Delete** (`D`), **Make dir** (`M` in the tree), with ZTW's
      prompts (spec 02 P-DEL, IL-03).
- [ ] The rest of the Ctrl- layer on `$Tagged`: Ctrl-D, Ctrl-R (rename
      masks), and a key for the tagged move (Ctrl-M is Enter on the wire).
- [ ] New date (`N`), attributes, where the provider has them.

## Should have

- [ ] Edit in the tree window (`E` asks for a name), Ctrl-E for the tagged
      files, Alt-E for the alternate editor.
- [ ] Live views beyond our own jobs: a `FileSystemWatcher` on visible
      folders, and re-reading on focus or a timer for other providers.
- [ ] Treespec (`\`), spell search, directory bookmarks (spec 01 §1.3.3 to
      §1.3.5).
- [ ] Keyboard switching between windows, and resizing borders by keyboard.
- [ ] Avail (`A`): the drives' free space.
- [ ] Decide `P` (Print): `Out-Printer` does not exist in pwsh 7.

## After 1.0

- [ ] Linux and macOS tested, also over SSH (in progress: entering at `/`,
      the editor and building on import already work on Linux).
- [ ] PowerShell Gallery publishing, and tagging 1.0.
- [ ] Split screen (F8), compare, the F9 menu, macros, mirror and graft.
- [ ] Archives as a PowerShell provider (1.1).
- [ ] Viewer: tail mode, bookmarks, gather, the hex editor, images.
- [ ] Autoview (F7), Megaview, thumbnails.
- [ ] Decorators: git status and folder prompts in the tree.
- [ ] PowerShell remoting (`Enter-PSSession`): refuse clearly, or browse
      the remote machine from a local UI.
