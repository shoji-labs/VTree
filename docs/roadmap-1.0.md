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
- [x] **Images, the killer feature** (2026-10-27): the picture of the file
      under the cursor at the Info panel's foot, full screen on `V`; Sixel,
      else half blocks; SVG through PwrSvg and video through ffmpeg as
      plug-ins named in `Viewers.psd1`; a video plays at 1 or 5 frames a second.
- [x] A closed terminal window ends PwrZTree (it ran on unseen before).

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
      also a folder in the tree): ZTW's prompts, the cmdlet's own progress
      shown live. Copy and Move ask "as:" (a rename line) then "to:", with
      F2 Browse and F11 bookmarks.
- [x] Ctrl-C: copy the tagged items.
- [x] **Rename's language** (ZTW masks, counters, dates, find and replace,
      or PowerShell), `New-ItemName`, Ctrl-R on the tagged items.
- [x] **Delete** (`D`, Del; a folder only when empty), Ctrl-D on the tagged
      items, **Prune** (Alt-P): tested by the user (2026-10-26). Files and
      folders only; no Recycle Bin.
- [x] PwrZTree's own prompts keep ZTW's history lists (`ZTW.HST`), with
      the history window (marks, filters, Tab between lists).
- [x] **Make dir** (`M` in the tree): levels with `\` or `/`, colon pairs
      for dates, F4 goes to it after.
- [x] The tagged move: **Alt-M** (Ctrl-M is Enter on the wire).
- [x] New date (`N`, Ctrl-N) and attributes (`A`, Ctrl-A, Alt-A): R A S H
      on Windows, the mode (octal or chmod's symbols) on Linux and macOS;
      files and folders.

## Should have

- [x] F3 refresh (Shift-F3 one level, Alt-F3 re-log), F5/F6 hide and
      show tree levels.
- [x] Directory bookmarks (`[` `]`, Alt-Left/Right, F11).
- [x] The F9 Application Menu (`Menu.psd1` by configuration levels).
- [x] Viewers by configuration (`Viewers.psd1`, plug-ins); JSON, XML and
      databases as trees, CSV as a grid.
- [ ] Edit in the tree window (`E` asks for a name), Ctrl-E for the tagged
      files, Alt-E for the alternate editor.
- [ ] Live views beyond our own jobs: a `FileSystemWatcher` on visible
      folders, and re-reading on focus or a timer for other providers.
- [ ] Treespec (`\`), spell search (spec 01 §1.3.3, §1.3.4).
- [ ] Keyboard switching between windows, and resizing borders by keyboard.
- [ ] Avail (`A`): the drives' free space.
- [x] `P` replaces Print: the tagged items on the clipboard as files, to
      paste in Explorer or Finder (paths as text over SSH).
- [x] Themes (`Theme.psd1`, Alt+F6): XTreeGold the default, Dark, Light,
      colour-blind and ANSI variants; macOS or Windows title bars.
- [x] A demo for the README: `docs/design/demo.gif`, recorded by
      `tools\Record-Demo.ps1` from `tools\demo.play`.
- [ ] Help for `Get-Help` at a prompt: cmdlet help and about topics. F1
      stays the window's key list (user, 2026-10-26).

## After 1.0

- [x] Linux and macOS: verified by the user on both (2026-10-28), and Linux
      over SSH too (atlas, Debian 13, the .NET 10 SDK from `dotnet-install.sh`).
      The automated tests on CI (not run since 2026-10-27: Actions billing)
      are still to confirm.
- [ ] PowerShell Gallery publishing, and tagging 1.0.
- [ ] Split screen (F8), compare, macros, mirror and graft.
- [ ] Delete on other providers (registry, Env:), the Recycle Bin.
- [x] Archives as a PowerShell provider (1.1): shipped as the separate
      **PwrArchive** module (2026-11-25, [ocalvo/PwrArchive](https://github.com/ocalvo/PwrArchive));
      `V` on a container mounts its drive through the `Archive` viewer entry
      here, and the item list's columns read any provider's `Length`/
      `LastWriteTime`/`Mode`.
- [ ] Viewer: tail mode, bookmarks, gather, the hex editor; for images, Kitty and iTerm2, HEIC, a thumbnail cache.
- [x] Thumbnails in the file list (Alt+F's fifth format).
- [ ] Autoview (F7), Megaview.
- [ ] Decorators: git status and folder prompts in the tree.
- [ ] PowerShell remoting (`Enter-PSSession`): refuse clearly, or browse
      the remote machine from a local UI.
