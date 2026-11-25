# The tree, status marks and the Info panel

Design notes moved out of `CLAUDE.md` (2026-11-25): decisions, measurements and gotchas, with the user's words where they set a rule. Read before working in this area.

## TreeView (MVC, built 2026-10-15)

- **Model:** `TreeModel` over an `ITreeSource`, which returns child
  `TreeItem`s (Name, Path = identity, Detail, Data).
  - `LogAsync` logs a node; a second call during a load shares it.
    Re-logging keeps the subtrees of children that still exist, matched by path.
  - `LogBranchAsync` is ZTW `*`; `Release` is `-` and cancels loads inside
    the branch; `SetCollapsed` is F5/F6.
  - Failures go to `node.Error`, never thrown.
  - `Rows` is the flattened list of visible nodes.
  - Loads resume on the caller's context, so the UI thread mutates.
- **View:** `TreeView`, measured against ZTW captures:
  - Line layout: column 0 = log marker (`+` unlogged, `·` collapsed,
    `:`, `-`, `÷`), the root name at column 1, then 3 columns per level
    (`│  `, `├──`, `└──`).
  - The highlight bar starts on the last connector cell and covers
    max(name, 12) + 2 cells. On the root it spans the line.
  - Colours by role (`TreeViewColors`). **Dark by default** (user,
    2026-10-16), matching the user's dark ZTW scheme: cyan on black, black
    on bright-cyan bar, red errors; `TreeViewColors.Classic` (and
    `InfoPanelColors.Classic`) keep ZTW's yellow-on-blue. Virtualised.
  - View state: `Cursor`, `Top`. PgUp/PgDn move to the edge first, then
    page; the wheel scrolls without moving the cursor.
  - `CursorMoved` is where the host syncs `$PWD`.
- **Controller:** `TreeController`.
  - `Keymap` is data, KeyInput → `TreeCommand`, rebindable; it can
    override arrows too.
  - Default keys:
    - Home/End/PgUp/PgDn;
    - Backspace = parent;
    - Tab / Shift+Tab = sibling (ZTW);
    - Space = down;
    - `+`/`=` log, `*` branch, `-`/`_` release.
  - `Navigate` intents:
    - Up/Down move the cursor;
    - Left = parent, Right = first child;
    - Accept logs an unlogged node, otherwise raises `Activated`;
    - any move with nowhere to go stays unhandled, so focus moves on.
  - Clicks (user, 2026-10-16): a click selects; a **double-click expands
    or collapses** (`TreeCommand.Toggle`: an unlogged node is read, a logged
    one shows or hides its children); one click on the marker (`+`, `·`)
    toggles too, and the second click of a double-click there does not undo
    it. Enter still raises `Activated`.
  - **Right click and Shift+F10 raise `ContextRequested`** (node + screen
    position: the click, or the cursor's name). The host shows a
    `ContextMenu`, usually `MenuFor(node)` (Expand/Collapse, Log branch `*`,
    Re-log `+`, Release `-`) plus its operations.
- **`ContextMenu`** (Widgets): framed list above everything (`ZIndex` max)
  with the focus; Up/Down skip separators and disabled items, Enter or an
  item's key chooses, Esc closes, a click chooses, a press or wheel outside
  closes (the click still goes where aimed); placed at the point, moved up
  or left to fit; focus returns where it was.
- **`InfoPanel`** (Widgets): ZTW's statistics panel, right of the tree
  (user, 2026-10-16: "the pane is the other side"). See "The information
  panel and ZTW's screen" below.
- **Nothing is drawn beyond an element's border** (user, 2026-10-16):
  every element renders into a canvas clipped to its bounds (tested with
  neighbours on both sides), and inside the tree the last column is
  reserved for the badge (`TreeView.BadgeColumns`): names, details and the
  bar stop before it, names cut with `…` by `TextCells.Truncate`.
- **Bookmarks (built 2026-10-26; spec §1.3.5):**
  - The session's last 10 folders (`MemoryHistoryStore`, newest first). A
    folder is added on entering or leaving its Normal or Branch file window
    (`Expand`).
  - `[` or Alt+Left goes to an older one, `]` or Alt+Right to a newer one,
    without reordering them; they stop at either end (ZTW's wrap option is
    off by default). The drive is shown if it is another.
  - F11 shows them (`HistoryWindow` with `Plain`: Up/Down, Enter, Del;
    newest at the bottom), in the windows and at Copy/Move's "to:"
    (`PromptBar.Bookmarks`), where the folder goes on the line.
  - Not built: Ctrl-[ (it is Esc on the wire) and Ctrl-] (clear the list).
- **F9 Application Menu (built 2026-10-26; spec §3.5):**
  - `Menu.psd1` at every configuration level (`ApplicationMenu`, through
    `ConfigurationFiles`, which `Viewers.psd1` now uses too). The top items
    merge by name.
  - It is a tree of folders (`Items`) and commands (`Script`: one
    PowerShell line; `Description` is shown beside it, else the script),
    in `MenuTreeWindow`: Enter runs or opens, Right/Left open/close, a
    letter goes to the next item starting with it, Esc closes.
  - **A command runs in an idle console of the drive, typed as a line**
    (seen, and in PowerShell's history), with `$Item`, `$Path`,
    `$Directory` set there for the item under the cursor, and `$Tagged`.
  - The module's level is a starter menu: open in the file browser, Git
    status/log/diff, list or hash the tagged items, size of the folder.
  - Not built: ZTW's in-menu editing (Alt-A/C/D/E/M/R/U: edit `Menu.psd1`
    instead), ZTW's `#ZT…` directives (PowerShell does those), Alt-X
    (detached), importing ZTW.ZAM.
- **F5 / F6 (built 2026-10-26, `TreeCommand.ToggleGrandchildren` /
  `ToggleChildren`):** hide or show the cursor's logged grandchildren /
  children without releasing them (`·` marks a hidden level). F5 turns
  them all one way: hidden while any is shown. In the Browse window too.
- **F3 (built 2026-10-26, `SessionMode.RefreshAsync`; spec LOG-05):**
  - **In the tree,** the cursor's folder's items and the branch's logged
    structure are read again (`TreeModel.RefreshAsync` per logged node):
    new folders appear unlogged; subtrees and tags stay. Shift-F3 reads
    one level only.
  - **In the file window,** what is listed is read again
    (`PSItemListModel.ReloadAsync`: the same folder or scope).
  - **Alt-F3** re-logs: the listed items' tags go first.
  - Ctrl-F3 (continuous refresh) is not built: the live tree covers
    PwrZTree's own jobs, and changes from outside wait for F3.
- Not built yet:
  - fixed highlight mode (line 4);
  - Ctrl-arrows, Shift-arrows, Ctrl-Backspace;
  - the scrollbar column;
  - inactive-highlight colours;
  - which ZTW key logs to a chosen depth (TODO(verify)).
- Demo: `pwsh -NoProfile -File tools\Show-TreeDemo.ps1 Z:\` (a
  prototype host: UiThread, input reader thread → `Post`, render on `Idle`).

## Status marks: every cell counts (research, 2026-10-15)

User: screen space is precious; find Unicode characters for a changed
folder, a changed file, a changed subfolder, an active job, an error in one
file, ..., "ideally integrate with the arrows of the treeview"; and in a
git repository, show how each file and folder changed, "kind of like VS
Code and oh-my-posh". Measured with `tools/Measure-StatusGlyphs.ps1`
(Unicode 18.0 data, installed fonts) and by printing each glyph in a
ConPTY session through wmux.

### What makes a glyph safe

| Check | Finding |
|---|---|
| Width in ConPTY | 219 of 223 candidates take one cell; exactly the four East-Asian-Wide emoji (`⚡ ⌛ ⏳ ⌚`) take two. |
| Emoji property | Avoid any character with the Emoji property (`▶ ◀ ▪ ▫ ◼ ◻ ✔ ✳ ‼ ⁉ ⚠ ⏱`): terminals may draw them as two-cell colour emoji (always so with VS16). |
| Ambiguous width (EAW `A`) | Box drawing, `● ○ ■ □ ▲ ▼ • · ← ↑ → ↓ ×` are ambiguous: one cell in Western setups, two in CJK-configured terminals. The tree already depends on box drawing, so this adds no new risk. |
| Box drawing, block elements | **Windows Terminal draws them itself** (`font.builtinGlyphs`, on by default), pixel-perfect and joined across cells, whatever the font; so do Kitty, WezTerm, Ghostty, foot. Heavy, double, dashed and mixed light/heavy junctions are in Cascadia and Consolas; Lucida Console and Courier New lack heavy and dashed. |
| Font coverage | In all of Cascadia Mono, Consolas, Lucida Console, Courier New: `○ • ∙ · ■ ▲ ▼ ► ◄ † ‡ § ¶ × ! ¡ ← ↑ → ↓ ∆ ± ≠ ≈ ▄ ▌ █ ░ ▒ ▓`, light and double box lines. Cascadia (and Nerd Fonts) also: `◐◑◒◓ ◴◵◶◷`, braille `⠋⠙⠹⠸⠼⠴⠦⠧⠇⠏`, eighth blocks `▁▂▃▄▅▆▇`, `✓ ⨯ ⇡ ⇣`. Missing nearly everywhere: `✗ ✘ ↻ ⟳ ⧖ ★ ※ ⊗`. |

### Proposed scheme (mockups sent 2026-10-15; to be confirmed)

**1. The tree's connectors carry the path.** A node needing attention
(changed, error, job, git change) is reached by a **heavy** line from the
root: every rail and junction on the way is heavy (`┃ ┠ ┣ ┗ ━`), coloured
by the most severe state below (red error > cyan job > yellow change >
git colour). Zero extra columns, and it is drawn by the terminal itself.
Light connectors (`│ ├ └ ─`) mean nothing to see. **Dashed** (`┄ ┆`)
means not known yet: still reading, queued, or stale (pull pending).

**2. One badge cell at the window's right edge** (next to the scrollbar),
as VS Code does, says *what*. A mark right before the name was tried and
rejected in the mockup: it reads as part of the name (`Msrc`, `!core`).

| Badge | Meaning | Colour |
|---|---|---|
| `∆` | changed since the user last looked (live) | yellow |
| `+` | new (live) | yellow |
| `-` | removed (live; the row fades, then goes) | grey |
| `!` | error here (failed read or operation); also git conflict | red |
| spinner `⠋⠙⠹⠸⠼⠴⠦⠧⠇⠏` | a job is working here, no percent known | cyan |
| `▁▂▃▄▅▆▇█` | a job is working here, percent known: one cell, eighths | cyan |
| `┄` | queued / still reading | grey |
| git letter | as below | git colour |

The item list has no connectors, so its badge cell is the first column
(before the name), one cell.

**3. Git state, like VS Code, with oh-my-posh's summary.**
- Per item: VS Code's letters and colour roles (from its git extension:
  `M` modified, `A` added, `D` deleted, `R` renamed, `C` copied, `T` type
  changed, `U` untracked, `I` ignored, `!` conflict), and the **name** in
  that colour, as VS Code's explorer does. Staged and unstaged use
  different colours (VS Code's `stageModified` vs `modified`). Folders take
  the colour of the most significant change inside, with the heavy path.
- Per repository (the root of the repo in the tree, or a status line):
  oh-my-posh's form, branch then `↑ahead ↓behind` (`≡` in sync, `≢` no
  upstream), and counts `+added ~modified -deleted ?untracked xunmerged`,
  working and staged.
- Source: the `git` CLI (`git status --porcelain=v2 -z --branch`), as
  oh-my-posh and posh-git do, in the background (a job, rule "Nothing
  happens silently"), refreshed when the index or a watched file changes.
  No libgit2 dependency.
- It is a **plug-in** ("Decorators" below), not core: git is a FileSystem
  concept, and other providers get nothing.

**Priority when one cell must show several states:** error > job >
live change > git. The name colour keeps the git state visible meanwhile.
Colour is never the only signal: each state has its own shape.

**Fallbacks.** A glyph set is data (like the keymap): Unicode (default),
and ASCII for fonts or terminals without it (`=` heavy, `.` dashed, `|/-\`
spinner, `%` digits). Nerd Font icons may be an optional set, never the
default (not installed everywhere, and private-use code points).

**Two-cell characters are allowed when the fit is clearly better** (user,
2026-10-15), with rules:
- Only characters that are wide **everywhere**: East Asian Width `W`
  with `Emoji_Presentation` (e.g. `⏳`). Never a text-default emoji
  (`⚠`, `✔`, `▶`): terminals disagree on whether those take one cell or
  two, which breaks alignment.
- The Surface already places wide characters (right half = `""`), but
  `CellWidth` is a small hand table (its TODO). Before any wide mark ships,
  generate it from `EastAsianWidth.txt` + `emoji-data.txt` so PwrZTree's
  idea of a width matches the terminal's.
- A wide mark makes the badge two cells, so it is a per-glyph-set choice
  (the ASCII and narrow sets stay one cell).

**Running jobs are the mark the user likes** (2026-10-15): keep the
spinner (no percent) and the eighth-block percent in one cell, on the
heavy cyan path from the root; consider `⏳` in a wide set.

### Folders decorated by oh-my-posh (measured 2026-10-15)

The user asked whether a folder's presentation can come from oh-my-posh or
the prompt function. **oh-my-posh: yes.** `oh-my-posh print primary
--pwd <folder> --config <cfg> --shell pwsh --escape=false` renders a
prompt for any folder without changing location (oh-my-posh 29.2.0):

| Folder | Time | Output (a git-only config) |
|---|---|---|
| a repo, clean | 84 ms | `docs/status-glyphs ≡` (truecolor SGR) |
| a repo, one untracked file | 66 ms | `fix/legacy-hidden-desktop ≡ ~?1` |
| not a repo | 36 ms | empty |

- **`POSH_SESSION_ID` must be unset for the call**: while it is set (it is,
  in a session where oh-my-posh is initialised), oh-my-posh ignores
  `--config` and renders the session's cached theme.
- PwrZTree would ship a small **folder config** (git segment, and any
  segment that makes sense per folder: node/.NET project version,
  terraform workspace, ...). Better still, build it from the user's own
  theme (`oh-my-posh config export`), taking their segment templates,
  icons and colours, so the tree looks like their prompt.
- Cost: a process per folder, so it runs in the background (a job),
  only for visible folders, cached per folder, invalidated by the same
  change sources as "Live views". Shown as the folder's right-side
  decoration, truncated to the space available.
- Its output has truecolor SGR, OSC 8 hyperlinks and an OSC 0 title, and
  Nerd Font private-use icons. Needs an **SGR text parser in the Vt layer**
  (styled runs into the Surface; OSC dropped, hyperlinks maybe later).
  PUA icons are East Asian Width `A`; acceptable because the user's prompt
  already relies on their font having them.
- Optional and degrades cleanly: no oh-my-posh, no decoration (the
  built-in git decorator still works).

**The user's own `prompt` function, per folder: `Push-Location`, call
`prompt`, `Pop-Location`** (user, 2026-10-15: "simpler, just pushd then
change pwd and finally popd"). Works with any prompt (oh-my-posh,
Starship, posh-git, hand-written). Measured with the real profile
(oh-my-posh's `prompt`), `tools/Probe-PromptPerFolder.ps1`:

| Folder | Time |
|---|---|
| a repo | 117 ms (first), 89 ms |
| another repo, untracked file | 77 ms |
| not a repo | 53 ms |

- **Nothing leaks:** afterwards `$PWD`, `$LASTEXITCODE` and the location
  stack are unchanged (verified).
- **Suspend `LocationChangedAction` during the render**: it fired twice
  per folder (in and out), 8 times for 4 folders; set it to `$null` and
  restore it in `finally` (verified: 0 calls). Otherwise hooks that record
  visits (zoxide and similar) would log every row PwrZTree decorates.
- `Push-Location -LiteralPath`, and `Pop-Location` in `finally`, so a
  throwing prompt cannot leave the session elsewhere.
- **It runs off the UI thread** (fixed 2026-10-26; user: "the integration
  with ohmyposh is happening in the main/ui thread and is blocking it, this
  needs to move off thread"). The first design ran the user's own `prompt`
  on the UI thread, since the function is bound to the user's session, and
  each folder froze the UI for 50–120 ms. Now `FolderPrompts` renders in a
  `ConsoleSpace` of its own: a runspace on its own thread that loads the
  user's profiles, as an eXecute console does, so its `prompt` is theirs
  (measured: profile and first prompt 575 ms, then about 116 ms a folder).
  Before each render the folder's drive is mirrored into it
  (`ConsoleSpace.Mirror`). Without that, a `New-PSDrive` drive such as the
  demo's `Demo:` failed with no decoration. The UI thread only queues
  folders and keeps the cache; one render runs at a time, and `Rendered`
  draws again. Only visible rows are rendered, cached per folder and
  invalidated by "Live views" changes. A `prompt` defined at the prompt
  rather than in a profile is not seen; with `-NoProfile` the space has
  pwsh's own prompt, which decorates nothing.
- **Capture everything it emits.** A prompt returns a string, but
  hand-written ones often `Write-Host` (the information stream): call it
  with `6>&1` so nothing reaches the screen, and collect both.
- It is the **whole** prompt: user, host, path, git, time. For per-row
  decoration that repeats the same parts on every row; showing only what
  differs between folders, or the oh-my-posh folder config above, is
  tighter. The cursor's own folder needs none of this: `$PWD` already
  follows the cursor, so the real prompt at the bottom is already that
  folder's.

### Folder decorations: placement and content (decided 2026-10-15)

Mockup (real oh-my-posh output per folder, tree and marks mocked):
`docs/design/folder-prompt-decorations.png`.

- **Next to the name** (user: "show it next to the name of the
  directory"): the decoration starts one cell after the folder name, so
  name and repository state read as one unit, the way the prompt shows
  them. The prompt's own leading separator becomes an arrow from the name
  into the pill.
- **Only where it differs from the parent.** A folder whose decoration
  equals its parent's shows nothing; in practice only repository roots
  (and folders whose state really differs, e.g. a submodule) carry one.
  Without this, every folder inside a repo repeated the same `main` pill.
- **Only the segments that vary per folder.** Drop what every rendered
  folder shares (user, host, execution time: 11 cells in the mockup) and
  the path, which the tree already shows. Computed by comparing the
  rendered prompts of the visible folders, so it works with any prompt
  without knowing its segments.
- **The right edge stays for the one-cell badges** (spinner, eighths,
  `∆`, `!`), which must line up down the window; decorations never cover
  that column or the scrollbar.
- **Width:** truncate the decoration from the right when the row runs out
  (deep folders, long branch names), never the folder name.
- **Highlight bar:** the bar is `max(name, 12) + 2` cells (ZTW); on a row
  with a decoration the decoration starts after the bar, or the bar
  shrinks to the name. Decide in the slice.
Open: whether "changed since you looked" clears when the cursor visits
the node or after a time; how many columns the right-edge badge may grow
to when two states matter (e.g. git `M` plus a running job).
### BusyRing: work going on, tied to its action (built 2026-10-28)

User: a big folder being read showed an indication "that is not
animated, please animate the work with dots moving or a ring moving",
"a re-usable control" the viewer may use too; "tied to an async action
and only be active when that action is not completed"; "a timer control
that dispatches in the ui thread"; "no external use of a clock"; and
"visible when task is active and become invisible when task is completed
or faulted".

- **`BusyRing`** (Widgets) follows a `Task`: visible and turning only
  while it runs, hidden once it completes, faults or is cancelled. A fault
  is kept (`Error`) and raised (`Failed`, on the UI thread) for whoever
  shows errors there; the ring itself only ever means "working". Braille
  frames (`BusyRing.Ring`), `AsciiRing` for fonts without them.
- **It turns by its own `UiTimer`** (Widgets: `Tick` posted through
  `UiThread.Post`, so a frame is drawn after each), every 100 ms, and only
  while an action it follows runs; the end of the action is posted too,
  so the frame after it no longer shows the ring. No clock is passed in.
- **Two uses:** an element (`Work`, `Text`; its screen's UI thread), or
  drawn inline by a view that keeps one ring with itself as the owner
  (`new BusyRing(view)`, `DrawAt(canvas, row, column, work, text)`); the
  ring follows every action it is asked to draw.
- **Where:** a tree node being read (`TreeNode.Reading`, the source's read;
  just before its name, in the last cell of the dashed run, `├┄⠋name`, the
  marker column for the root; user: "it should show just before name of
  the item that is getting logged", not in the badge column); the file list's "Reading…"
  (`PSItemListModel.Read`); the viewer's "Reading…", line count and long
  scans (`ViewerModel.Reading`, `Counting`, `Work`); the grid's
  "Reading…" (`IGridSource.Reading`, `RecordReader.Reading`); a picture's
  "reading…" (`ImageFrames.FirstPicture`). Failures stay where they were
  shown: the node's red name, the list's error line, the status lines.
- Verified in Windows Terminal (output log): a folder of 30,001 folders,
  the badge `⠋ ⠙ ⠹ ⠸` 100 ms apart, gone when the 30,018 rows came.
- **A job without a percent turns the ring too** (user, same day): its
  busy mark carries the job as a task (`TreeMark.Work`, from `LiveTree`'s
  `Followed.Running`, ended with the job, faulted when it failed); the
  session's `TreeView.Frame` counter is gone.
- **The status line's reading messages turn it too** (user, same day):
  `SessionMode.Reading(text, task)` sets the message with the read it
  describes (`CommandLine.Work`; `CommandMenu` draws the ring before the
  text while it runs, and only while that text is still the message):
  B/S/G "reading N logged folders…", F3 "refreshing …", tagging a drive
  or branch "reading N folders of … to tag…", "the folder's files are
  still being read", O's "opening …".

### ProgressBar: a job's percent, first and fixed (built 2026-10-28)

User: "some jobs do have progress ... currently the progress is moved back
and forth because the text layout changes ... move the progress to first
position and use a proper progress bar with text, like [XXX 25%     ]";
"text must blend correctly"; "when the progress is 50% the background and
foreground should switch".

- **`ProgressBar`** (Widgets): 14 cells, `[`, 12 inside, `]`. The fill is
  the style inverted (the bar's colour as the background), its last cell
  an eighth block; the percent is right-aligned in the four middle cells,
  and each of its characters is drawn inverted where the fill covers that
  cell, so the text blends: at 50% the `5` is on the fill and `0%` is not.
  Drawn with styles only (`ProgressBar.Draw`; an element with `Percent`):
  there is no plain-text form, so nothing shows an unblended bar.
- **First on the line:** the status line (`CommandLine.Progress`, drawn by
  `CommandMenu` before the words; `ItemOperation.Describe` no longer holds
  the percent), the job menus (`MenuItem.Progress` in place of the
  detail), the viewer's long scans (before the words; the ring when there
  is no percent). Verified in Windows Terminal: a copy of 3,000 items, the
  bar at 10% and 19% with the words after it unmoved.
- **Console windows and running jobs too** (user, same day): a program's
  OSC 9;4 percent is the bar on its window's title bar (`Window.StatusProgress`,
  in the state's colour on the bar; done/failed/warning stay words) and
  on a framed pane's label; a folder a copy or move works on shows the bar
  at its tree row's right end (names stop before it; narrower than 8 name
  cells, the one-cell eighths badge). The tree takes the operation's own
  percent (`LiveTree.MeasureBy`: `ItemOperation.Percent`, which counts the
  items passed through when `Copy-Item` reports nothing), so it says what
  the status line says. Verified in Windows Terminal: `dst` at 11% beside
  the status line's 11%; a console looping OSC 9;4 at 50%.

## The information panel and ZTW's screen (built 2026-10-16)

User: the panel was "all wrong"; match ZTreeWin's, use PowerShell's own
list views, shorten long paths smartly, make links openable.

**ZTW's screen, observed (120x35, through wmux):** a header line (path on
the left, `2026-10-15 11:44:57pm` on the right); one frame for the tree
window whose **left side is the scroll bar** (`░`, `▓` at the cursor) and
whose top border carries `┤1/8├` (cursor/rows); the statistics panel,
20 cells inside its frame, sharing the tree frame's right side (`┬`, `┴`);
three menu lines (`TREE      Avail  Branch ...`, keys in the key colour).
The panel: `FILE *.*`, a rule, `DISK Z:SystemDisk` / `Available` / bytes, a
rule, `DISK Statistics` with centred `Logged` / `Matching` / `Tagged`
(Files, Bytes), then `Current Directory` or `Current File` (name, Bytes,
Attributes, Date, Time), the version at the foot (left out: noise, user).
Colours in the user's
dark scheme: frames, labels and menu words bright blue; values and keys
bright yellow; folders bright cyan.

Built (Widgets): `WindowFrame` (scroll bar + counter), `InfoPanel`
(`InfoLineKind` Item / Heading / Text / Separator, `Joined`),
`HeaderLine`, `CommandMenu` (`&x` or `{F1}` marks a key), `PathText`.
Module: `InfoSections` composes the panel for the cursor.

**What the current item shows (`ItemInfo.For`), in this order:**
1. **PowerShell's own list view for the type takes precedence** (user):
   the `ListControl` from `Get-FormatData` in the user's session, entry by
   `EntrySelectedBy`, labels, property or script-block values, format
   strings (`FormatListInfo`, `ListViews` caches per type name). The user's
   format data counts: with Terminal-Icons, a folder shows its `Name` and
   the `🖼` icon field.
2. A view model of ours only where PowerShell has no list view
   (`RegistryKeyInfo`: subkey and value counts, then the values).
3. Plain properties only for a truly unknown type (`ObjectInfo`), the
   default display set when there is one, without the provider's `PS*`.
- **No noise** (user): no heading names the type ("DirectoryInfo is also
  noise"), no version line, no "(terminal link)" hints; space goes to
  real state.
- Items are re-wrapped (`PSObject.AsPSObject(BaseObject)`) on the UI
  thread so type members come from the user's runspace, not the space.
- Values from the user's format views may be **styled for a terminal**
  (colours, icons, OSC 8): reduced to plain text by `ForeignText.Plain`,
  keeping the hyperlink's target.
- **A date and time takes one line, always** (user): `InfoLine.Shorter`
  holds shorter forms (`2026-10-15 23:50:35`, `… 23:50`, the date alone);
  the panel uses the longest that fits beside the label or below it, and
  never wraps it. Other long values wrap at words (at most 3 rows).
- **Bugs found by watching the demo** (2026-10-26, user: "please watch the
  videos or screenshots"):
  - On Linux and macOS a file's `Mode` keeps Windows' flags (`-----`):
    the file list's attributes and the panel's Mode show `UnixMode`
    (`-rw-r--r--`) there, with User and Group after it, as pwsh's own
    table view does.
  - The drive line names a disk by its volume label (its Description), any
    other drive by its provider (`Env:Environment`, not "Drive that
    contains…"); "Available" only when the drive has free space (a number).
  - A wrapped value counts its padding as one space and breaks after a
    path's separator, not inside a name.
  - Details' name column is as wide as the longest name listed, so the
    fields stay beside the names in a wide window.
  - A window's state on its title bar is a label (`Theme.Label`: the
    state's colour behind black or white text); a narrow window drops its
    status before its title.
- **Long paths** (`PathText.Compact`): keep the name, then its nearest
  parents, then the root (`X:\`, `HKCU:\`, `/`, `\\server\share\`), then
  the first folders; one `…` for the rest; a name too long alone is cut in
  the middle keeping its extension.

**Links: only an OSC 8 escape sequence; the terminal opens it** (user:
"all you need is a hyperlink escape sequence, the terminal will handle the
URL"). PwrZTree opens no link itself: no Ctrl+Enter, no `Invoke-Item` for
links. **The `O` command is a different thing** (user, 2026-10-25: "the open
command and the left-click operation are different things"):
`Start-Process` on the current item (the file in the file window, else the
tree's folder), in the global space, so the system's association opens it;
items outside the file system say they have none. Ctrl+click is not
listed in the command menu. **Every file system object is a link** (user): every folder name in
the tree (`TreeView.Links`), the current item's path, and any panel value
that is a `FileSystemInfo` (Parent, Root, Directory) or a full path on a
FileSystem item (a link's `Target`); web addresses too. Linked values are
underlined. Windows Terminal shows them with a dotted underline even while
mouse reporting is on (verified in a screenshot); whether its Ctrl+click
still opens them while PwrZTree reports the mouse is TODO(verify).
**A file link is `file:///` and the full path, no host** (user,
2026-10-24: "it should only be file:// and then fullpath"): with the
machine's name as the host (`file://HOST/C:/…`, as OSC 8's spec suggests),
Windows Terminal's menu showed it as an invalid link, since Windows reads
it as a share. Windows Terminal Preview 1.26.2734 crashed when its link
menu was used (event log: `Windows.UI.Xaml.dll`, stowed exception
`0x800401D0` CLIPBRD_E_CANT_OPEN, an unhandled clipboard failure):
Terminal's own bug, not something a link PwrZTree writes can cause.
