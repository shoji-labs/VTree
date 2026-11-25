# The README demo, ZTreeWin and wmux

Design notes moved out of `CLAUDE.md` (2026-11-25): decisions, measurements and gotchas, with the user's words where they set a rule. Read before working in this area.

## The README demo (built 2026-10-26)

User: "an awesome demo with an animated gif of the capabilities", in
XTreeGold's original look, "not my look and feel", in a maximised window,
showing the PSDrives, the registry and the environment.

- **`tools\Record-Demo.ps1`** opens a maximised Windows Terminal running
  `Show-LiveTree -PlayFile tools\demo.play`, captures the window with
  PrintWindow at 8 frames a second (scaled to 1600 px), and makes the GIF
  with ffmpeg (one palette, `diff_mode=rectangle`); about 3 MB for two
  minutes. Re-run it after a UI change.
- **Keys are played inside PwrZTree** (`SessionModeOptions.Play`,
  `PlayScript`: keys, `type`, `wait`, `say` captions, `expect`): nothing is
  sent to the desktop.
- **`expect <text>` before every `type`** (lesson, 2026-10-26): the first
  recording sent `Ctrl+C` as upper case, no prompt opened, and the text
  meant for it ran as tree commands; `O` opened a sandbox file in VS Code
  on the user's desktop. Chords are now sent in lower case, as a terminal
  sends them, and a failed `expect` stops the play and ends the session.
- **Nothing of the user's is filmed:** no profile; the sandbox and a demo
  home under `C:\Users\Public\PwrZTreeDemo` (no user name in a path); a
  made-up environment (Env: is shown) in a child pwsh; a registry key of its
  own (`HKCU:\Software\PwrZTreeDemo`, mounted as `Reg:`, deleted after);
  the demo's own history files. pwsh puts the personal module folder (the
  user's Documents) back into `PSModulePath` whenever a runspace opens, so
  a timer in the demo process keeps taking it out.
- Menus have type-ahead (`ContextMenu`: a letter selects the next item
  starting with it), which also makes `L`'s drive list scriptable.
- **The console part** (user: "more impactful"): Claude Code (`/rename`,
  which retitles the window; "what is 2 + 2?"; `/exit`), vim on the
  200,000-line log, `Get-Job` (it lists the copy: **each console now gets
  the session's jobs**, `SessionMode.ShareJob`, since a console is a
  runspace with a job list of its own). Claude runs through a `claude.ps1`
  on the demo's PATH that gives only its process the recorder's profile
  folders (its sign-in), and puts the demo's environment back after.
  Claude asks to trust a folder it has not seen: `expect trust|Claude Code v`
  then Enter covers both cases.
- **`expect` also reads the console panes** (`PaneSession.RecentText`,
  `ForeignText.ScreenWords`): ConPTY writes runs of spaces as cursor-forward
  (`CSI n C`), so stripping escapes joined words ("Claude Codev2"); they
  become spaces, and moves become line breaks.
- **Resizing means the borders between windows** (user: "re-size the
  internal borders, not the window, that will mess up the full screen and
  the video"): `drag Info -24` presses on the border before a window (by
  title; `Files` is the file list), moves it in steps and releases, through
  the real mouse path (`SessionMode.DragAsync`, `BorderOf`). The recorder
  can still resize the terminal's window (`signal resize`), but the demo
  does not.
- **Zoom on what matters** (user: "magnify the screenshots in the areas of
  interest ... determine the rects of interest"): `zoom <target>` in the
  play; PwrZTree knows where each element is, so it writes the rectangle
  (cells, and the screen's size) as the `zoom` signal, and the recorder
  notes the time. Targets: a window by title, with parts that chain
  (`/title`, `/status`, `/top N`, `/left N`), `footer`, `taskbar`, `files`,
  `tree`, and `a+b` for the rectangle around both. Afterwards the recorder
  redraws those frames from the full-resolution capture: the area widened
  to the screen's shape, at most 2.5x, easing in and out over 0.6 s. A
  full-width area cannot be magnified at that shape, hence `/left N` for
  where a line's text is. The demo zooms on the JSON tree, the log's size,
  the copy's progress and the taskbar, the title bars' lights, `$Tagged.Count`
  with the panel's count, Claude's title, `Get-Job`.
- **Recorded full screen** (user): `wt --fullscreen`, no tabs or title bar;
  the recorder's thread is per-monitor DPI aware (`SetThreadDpiAwarenessContext`),
  or rectangles and PrintWindow come out scaled down and soft. Frames are
  2560 px wide (`-FrameWidth`, the MP4's), the GIF scaled to 1600.
- **The screen's right edge is framed** (user: "no border in the right most
  border and letters cut off"): `Desktop.RightBorder`, a line down the last
  column meeting the footer's line in `┘` (`Canvas.Junction`, a cell with
  only some arms: rules give every cell both, so two rules make `┼`).
- **Linux is a separate recording** (user: "you cannot call linux from the
  windows demo"): `Record-Demo.ps1 -Linux` opens the window on `wsl -u root
  -e pwsh` (root, so no user name shows), running the same build from the
  stage with `tools\demo-linux.play`: `docs/design/demo-linux.gif`.
- `-Mp4` writes a full-colour MP4 from the same frames, for sharing (the
  GIF has 128 colours). Gotcha: a variable named `$bin` is the `-Bin`
  parameter (PowerShell names ignore case); it emptied the build path.

## Observing ZTreeWin

ZTreeWin cannot run under ConPTY ("cannot get window handle"), so it is
driven through **wmux ≥ 0.4** in a `--legacy` session (a hidden real
conhost):

```powershell
wmux new -d -s ztw --legacy -- "$env:OneDrive\Apps\ZtreeWin\ZTW64.EXE" /AUTO <sandbox>
wmux key -t ztw Down F1 Esc
wmux capture -t ztw --format json    # text + per-cell console attributes
wmux capture -t ztw --format ansi | Write-Host   # look at it in colour
```

Always point it at a throwaway sandbox tree, never at real data: the
command keys include Delete, Move, Rename and Prune.

The user's ZTreeWin now uses a dark scheme (`ZCOLORS.INI`, 2026-10-16, at
their request; the original is `ZCOLORS.INI.before-dark-2026-10-16` next to
it; Alt-F6 toggles it), so captures show black backgrounds, not ZTW's blue
defaults. The default colours are in that file's comments.

The user's Windows Terminal now defaults to **CaskaydiaCove NFM**
(`profiles.defaults.font.face`, 2026-10-16, at their request; backup
`settings.json.before-nerd-font-2026-10-16` next to it): oh-my-posh's icons
showed as `�` in Cascadia Mono.

**Driving PwrZTree demos through wmux** (`wmux kill NAME`, not `-t`):
- **`wmux capture` trims trailing blanks and breaks lines only after a
  short row**: full-width rows run together. Split each line into
  screen-width chunks; never re-chunk the joined text (that made correct
  output look like `HolaHolaHola` on one row).
- Debug logs of the demo: `PWRZTREE_INPUT_LOG` (every input as it arrives,
  `prompt` when PSReadLine was reading), `PWRZTREE_OUTPUT_LOG` (every
  frame written), `PWRZTREE_DEBUG` (exceptions of commands).
- `wmux send` **appends Enter** unless given `--no-enter`. In a menu,
  that Enter chose the first item (it looked like a right-click bug).
- Mouse input works by sending SGR reports as text:
  `wmux send --no-enter -t s "$e[<2;39;4M$e[<2;39;4m"` (right press and
  release at 1-based column 39, row 4; button 0 left, 2 right). They go
  through the real input path (VT input, parser, dispatcher).
- `wmux capture --format json` gives per-cell console attributes; prefer
  it to `--format ansi` for screenshots.
