# The Terminal layer

Design notes moved out of `CLAUDE.md` (2026-11-25): decisions, measurements and gotchas, with the user's words where they set a rule. Read before working in this area.

## Text width: cells, not characters (2026-10-16)

- **`TextCells.Width` / `Truncate`** (Terminal) measure and cut **plain
  text** in cells. `CellWidth` is generated from Unicode's
  `EastAsianWidth.txt` (W and F wide, A narrow) by
  `tools/Update-CellWidthTable.ps1` into `CellWidthTable.g.cs`; the old hand
  table missed the wide emoji (`⌛ ⏳ ⚡ ⌚`) that ConPTY draws two cells wide.
- **Pitfall (user): text with escape sequences is long in characters and
  short, or empty, on screen** (a prompt's output is mostly SGR, OSC 8
  hyperlinks with full URLs, a window title). Never measure it with
  `TextCells`, string length or bytes.
- **Decorations from the prompt are not measured at all: save and restore
  instead** (user: "better to save the background and restore it"). The
  renderer writes the sanitized raw text at its position with auto-wrap off
  (`CSI ? 7 l`), then repaints the rest of that row, from the clip edge to
  the right border, from its own surface, so whatever ran past the tree's
  border is overwritten by what belongs there; the terminal's own width is
  the one that counts. Sanitize first (Vt layer): keep SGR and text (OSC 8
  maybe later), drop every other CSI/OSC/control (cursor moves, erases,
  titles) and stop at the first newline. Those cells' contents are unknown
  to the diff renderer: mark them so the next frame rewrites them (the same
  mechanism as image cells), and skip the overlay when neither it nor its
  row changed. "Only what differs" between folders: split each prompt at
  its SGR resets and drop the segments that are equal (string comparison,
  no widths) across the visible folders.

**Built (2026-10-16):**
- `ForeignText` (Terminal): `FromVt` sanitizes (text and SGR only; the
  first line with visible text; 8-bit CSI rewritten as 7-bit), `Segments()`
  splits at full resets, equality by content. The parsing is in `Vt`.
- `Canvas.Overlay(row, column, text)` records it to the canvas's right
  clip edge; its cells keep what was drawn under them, and any later write
  into one (a menu above) takes that cell back, cutting the overlay there.
- `SurfaceRenderer`: a row with overlays now or in the last frame is
  rewritten whole when anything on it changed (cells, then each overlay via
  `WriteForeign`: `?7l`, the text, `SGR 0`, `?7h`, cursor marked unknown,
  then the cells from the clip edge on); an unchanged row sends nothing.
  All in one transaction, so the overflow is never seen.
- `TreeView.Decorations` (`Func<TreeNode, ForeignText?>`): drawn one cell
  after the name, up to the badge column; the detail is not drawn on a
  decorated row; **on the cursor's row the bar stops one cell after the
  name** (no padding to 12) so the decoration does not move.
- `FolderPrompts` (module): `Render(path)` (pushd/prompt/popd, hooks
  suspended, `$LASTEXITCODE` restored, `Write-Host` captured with line
  breaks); `DecorationFor(node)` only reads the cache and queues the node and
  its parent; `RenderNext()` starts the next render in the prompts' space,
  off the UI thread (see above); `Invalidate(node)`
  drops it and its ancestors (the demo calls it on `LiveTree.Refreshed`).
- **What differs, decided in the slice:** a folder shows the segments of
  its prompt that are **not in its parent's prompt**, minus the path (the
  segment whose text, without trailing punctuation, ends with the folder's
  name: `PS C:\a\repo>` and `~/a/repo $` too), minus one-character
  segments (powerline arrows) not followed by a kept segment. This one rule
  gives "only where it differs from the parent" and "only the segments that
  vary": the user/host/time segments are the parent's too; inside a repo
  the branch is the parent's. The tree's root has no parent and no
  decoration. pwsh's default prompt decorates nothing.

## Output region: VT scrolling margins (researched 2026-10-14)

Command output in session mode goes into a **scrollable region** of the
screen that scrolls by itself by default and can be **maximised** or
**restored**. The terminal does the scrolling, via scrolling margins:

| Sequence | Name | Effect |
|---|---|---|
| `ESC [ t ; b r` | DECSTBM | Rows `t`..`b` (1-based, inclusive) become the scrolling region. A newline at row `b`, and RI, IL/DL, SU/SD, scroll only those rows. `ESC [ r` resets to the full screen. |
| `ESC [ ? 69 h` then `ESC [ l ; r s` | DECLRMM + DECSLRM | Left/right margins, so the region can be a rectangle (e.g. beside the statistics panel). Not in Microsoft's VT doc, but **confirmed working in Windows Terminal** by the user. Check other terminals before relying on it; fall back to full-width. |
| `ESC [ y ; x H` | CUP | Absolute, *not* confined by the margins (unless origin mode `?6h`), so the UI outside the region is drawn freely while the region scrolls. |
| `ESC [ ! p` | DECSTR | Soft reset: resets margins **and** cursor visibility, keypad/cursor-key modes, character set and all attributes. Do not use it to reset only the margins; use `ESC [ r`. |

Facts that shape the design:
- **Maximise / restore** is just re-issuing DECSTBM with a different top
  row and redrawing the UI around it. Setting margins homes the cursor, so
  reposition it afterwards.
- **Margins are per buffer**: the alternate screen's margins never affect
  the main screen's (Microsoft's doc says so explicitly).
- **The terminal keeps no scrollback for the region**, especially on the
  alternate screen, which has none at all. Lines scrolled off the top of the
  region are gone. So PwrZTree keeps its own output buffer, and scrolling
  *back* (PgUp, search) redraws the region from that buffer. The region is a
  window onto PwrZTree's buffer, not the terminal's memory.
- **Always reset** (`ESC [ r`) on every exit path, including Ctrl-C and
  crashes: margins left behind break the user's console (a known Claude Code
  statusline bug on Windows Terminal is exactly this).
- **Re-apply after every resize**; the region's bottom is tied to the window
  height.
- DECSTBM is baseline VT100: it works in conhost, Windows Terminal, every
  Unix terminal, and over SSH.
- To verify with the first slice: PSReadLine running inside a margin region
  (it computes positions from buffer coordinates and may assume the whole
  screen scrolls).

### Cursor discipline (critical: scrolling breaks without it)

The region only scrolls when a newline is written **while the cursor is on
the region's bottom row**. Anywhere else the same newline does something
else: inside the region it just moves down; outside it, it moves the cursor
through the fixed UI or, at the bottom of the screen, scrolls nothing and
the output is lost. So PwrZTree controls the cursor position explicitly at
all times:

- **One owner of the output cursor.** PwrZTree tracks the output position
  (row and column inside the region) itself and moves the cursor there with
  CUP before *every* write of output. It never assumes the cursor is still
  where output left it.
- **Every UI draw restores the cursor.** Drawing the tree, the statistics or
  the clock moves the cursor all over the screen; afterwards, put it back at
  the tracked output position (or at the prompt when the prompt has focus).
  Prefer explicit CUP from PwrZTree's own model over `ESC 7` / `ESC 8`
  (DECSC/DECRC): those slots are shared with PSReadLine and other programs,
  and also save attributes and origin mode.
- **One writer, transactional.** All console output (UI redraws, command
  output, progress, timers like the clock) goes through a single writer,
  and every change to the screen is a transaction (see "Console writes are
  transactions" below), so a UI redraw can never land in the middle of a
  line of output and leave the cursor in the wrong place.
- **Hide the cursor while drawing** (`ESC [ ? 25 l`), show it again
  (`?25 h`) only once it is back at the output or prompt position: no
  visible jumping, and the user never types "into" the UI.
- **Setting margins homes the cursor** (to row 1, or the region's top in
  origin mode). After every DECSTBM (start, maximise, restore, resize),
  move the cursor back explicitly.
- **Mind the last column.** Writing a character in the rightmost column
  leaves a pending wrap; the next character wraps (and at the bottom row,
  scrolls). Track it, or keep output one column narrower, so the tracked
  position matches the terminal's.
- **The prompt must live inside the region.** PSReadLine computes positions
  from where it starts; if its line sits outside the scrolling rows, Enter
  and multi-line input will not scroll correctly. Verify in the first slice.
- **Re-sync after resize**: the terminal may move the cursor and clamp the
  region; recompute the region, redraw, and move the cursor back.

### A high-level rendering API; escape sequences live in one place (design rule)

Application code never writes escape sequences. It works with a high-level
API; only the lowest layer knows VT:

| Layer | Knows about | Examples |
|---|---|---|
| **App** | ZTW windows, commands, keymap, providers | Directory Window, File Window, statistics panel, eXecute |
| **Widgets** | layout and content | `Frame` (box with border labels like `15/57`), `TreeView`, `ItemList` (virtualised), `OutputPane` (the scrolling region, with its own buffer), `StatusLine`, `ProgressIndicator`, `Prompt` |
| **Surface** | rectangles, text, styles | `Rect`, `Style` (independent attributes), styles by **role** (`Frames`, `Directory`, `Bar`, `Tagged`... from the colour scheme), clipping, a cell buffer with diff-based redraw |
| **Terminal** | the terminal as a device | transactions (`BeginWrite`, sent on `Dispose`), scopes, the terminal state model, session scopes (alternate screen, margins, mouse, progress), capability detection |
| **Vt** (internal) | escape sequences | encoding CSI/OSC/SGR, parsing input (keys, mouse reports, replies) |

Rules:
- **Escape sequences exist only in the Vt layer.** No `"\x1b"`, `"\e"`,
  `"\u001b"`, `(char)27` or hand-built CSI strings anywhere else. A test in
  CI fails the build if one appears outside that namespace. (Prototypes in
  `tools/` are exempt.)
- Code above Terminal never moves the cursor to "make scrolling work" or
  resets attributes: those are the Terminal layer's job, which is what makes
  the cursor-discipline and targeted-reset rules enforceable in one place.
- Widgets draw into a surface; the Surface layer turns changes into the
  minimal VT output inside one transaction (render only changed cells,
  which also keeps SSH fast).
- Colours are chosen by role, not by number, so themes and imported ZTW
  colour schemes apply everywhere.

### Console writes are transactions (design rule)

Nothing writes to the console directly. Every screen change goes through
the writer as a transaction:

```csharp
using (var tx = writer.BeginWrite())   // takes the writer: one transaction at a time
{
    using (tx.HideCursor())            // open: ?25l ... dispose: ?25h
    using (tx.PushStyle(frameStyle))   // push: SGR ... dispose: previous style
    {
        tx.MoveTo(row, col);
        tx.Write(text);
    }
    tx.MoveTo(outputRow, outputCol);   // end with the cursor where it belongs
}                                       // Dispose = commit: ONE write; throws if a scope is still open
```

**Disposing the transaction is the commit.** There is no `Commit()`
method: the `using` block is the whole API, so a frame can never be
forgotten. If an exception leaves the block early, what was recorded so far
is sent and the model is updated with exactly that, so it stays consistent
with the screen.

**Every "push" or "open" is a disposable scope.** Any operation that
changes state which must later be undone (hide the cursor, push a
style/colour, clip drawing to a window rectangle, push a cursor position)
returns an `IDisposable`; disposing it emits the closing sequence. Rules:
- **All scopes must be closed before the transaction is disposed.** If any
  is still open, the transaction's `Dispose()` throws
  (`UnclosedScopeException`) and sends nothing, but still releases the
  terminal so the bug cannot also deadlock it. The message names each
  lingering scope and where it was opened (captured with
  `[CallerFilePath]` / `[CallerLineNumber]`), so the bug is obvious.
- Scopes close **LIFO**; disposing one that is not the innermost open scope
  throws as well.
- There are no unpaired "show"/"pop" methods to call by hand: the closing
  half only exists as the scope's `Dispose`.

**Resets must be targeted, never global (pitfall).** Text attributes are
independent, but some sequences reset more than one of them. A scope that
changed only the foreground must restore only the foreground:

| Attribute | Set | Targeted reset | Trap |
|---|---|---|---|
| Foreground | `30–37`, `90–97`, `38;5;n`, `38;2;r;g;b` | `39` | |
| Background | `40–47`, `100–107`, `48;5;n`, `48;2;r;g;b` | `49` | erases (`2J`, `K`) fill with the *current* background, so set it deliberately before clearing |
| Bold / Dim | `1` / `2` | `22` | **`22` clears bold *and* dim together**; restoring one means re-emitting the other |
| Italic | `3` | `23` | |
| Underline | `4` (styles `4:1`–`4:5`) | `24` | |
| Underline colour | `58;…` | `59` | |
| Blink | `5` | `25` | |
| Inverse | `7` | `27` | |
| Hidden | `8` | `28` | |
| Strikethrough | `9` | `29` | |
| Overline | `53` | `55` | |
| **Everything** | — | **`0` / `ESC[m`** | resets all of the above |

Rules:
- A style is a set of **independent attributes**, each either set or
  "inherit". `PushStyle` emits only the attributes it changes; its
  `Dispose` restores **exactly those**, to their previous values, using the
  targeted codes (or re-emitting the previous colour), never `0`.
- The writer tracks the terminal's current value of *each* attribute
  (updated when a frame is sent, like everything else) and emits minimal
  diffs.
- `SGR 0` is used only at session-scope boundaries (entering and leaving
  the mode), where resetting everything is the intent.
- The same trap exists beyond SGR: **DECSTR (`ESC[!p`) and RIS (`ESC c`)
  reset far more than they look like** (cursor visibility, keypad and
  cursor-key modes, character sets, margins, attributes; RIS resets the
  whole terminal). Never use them to undo one thing; reset margins with
  `ESC[r`, the cursor with `?25h`, mouse modes with their own `l` codes.

**Two levels of scope.** Some state is meant to outlive a single frame;
it uses the same pattern one level up, on the session, not the
transaction:

| Level | Lives for | Examples | Closed by |
|---|---|---|---|
| Transaction scope | part of one frame | hidden cursor, pushed style, clip rectangle | `Dispose` before the transaction's `Dispose` (enforced) |
| Session scope | the whole PwrZTree mode | alternate screen, scroll margins, mouse reporting, OSC 9;4 progress | `Dispose` when the mode ends, in `finally`, so every exit path (Esc, Ctrl-C, exception) restores the terminal |

Session scopes are opened and closed through transactions too (entering
the alternate screen is itself a one-frame write), and ending the mode
disposes them in reverse order.

- `BeginWrite()` returns a transaction object that only **records**
  commands in memory (a byte buffer of VT sequences and UTF-8 text). Nothing
  reaches the terminal before it is disposed.
- Disposing it emits the whole buffer with **a single write** to the
  console's output stream. On Windows that is one `WriteConsole` /
  `WriteFile` call; on Linux, macOS and over SSH, one `write()`. Use the
  .NET output stream, not Win32 APIs (rule 3), and **verify that one .NET
  write really is one OS call** (large buffers may be chunked; if so, write
  to the raw stdout stream ourselves).
- There is no rollback: a frame is always sent when its `using` ends.
- Transactions are serialised: `BeginWrite()` holds the writer until the
  transaction is disposed, so timers, output and UI can never interleave.
- The writer's model of the terminal (cursor position, pending wrap, region,
  cursor visibility, mouse modes) is updated **only when the frame is
  sent**, so it always matches what the terminal has actually received.
- Every transaction ends with the cursor where it belongs (output position
  or prompt), which enforces the cursor discipline above.
- **Synchronized output:** where the terminal supports it, each frame is wrapped
  the buffer in `ESC [ ? 2026 h` … `ESC [ ? 2026 l` so the terminal shows
  the frame only when it is complete (no tearing, even over a slow SSH
  link). Detect support (`ESC [ ? 2026 $ p` → DECRPM reply) with a timeout;
  terminals that do not know it ignore it. Verify Windows Terminal support.
- Fewer, larger writes are also what keeps redraws fast over SSH (rule 3).

Demo: `tools/Test-ScrollRegion.ps1` (fixed UI, streaming region, `M`
maximise, `R` restore, `Q` quit, mouse wheel scrolls back). It follows these
rules: every output line is written after a CUP to the region's bottom row,
and the UI redraw is followed by a CUP back.

### Progress and result colours for long operations (requirement)

Long-running operations PwrZTree performs (copy/move/delete of many items,
logging a large tree, extracting an archive, a cmdlet bound to a key)
report progress through the terminal's own progress indicator, and end with
a **red / orange / green** result.

The sequence is **OSC 9;4** (ConEmu's progress sequence), which Windows
Terminal (1.6+) shows as a ring on the tab and as progress on the taskbar
button:

`ESC ] 9 ; 4 ; <state> ; <progress> BEL` — `<progress>` is 0–100.

| State | Meaning | PwrZTree use |
|---|---|---|
| `0` | hidden | clear when idle |
| `1` | normal, at `<progress>` | running; **green** success at 100 |
| `2` | error, at `<progress>` | **red**: the operation failed or had errors |
| `3` | indeterminate (ignores `<progress>`) | running, total unknown (e.g. still counting files) |
| `4` | warning, at `<progress>` | **orange**: finished with warnings / partial success (skipped, cancelled) |

Rules:
- Inside PwrZTree's own UI, the same three colours mark the final result in
  its status line (SGR colours), so the result is visible even in terminals
  that ignore OSC 9;4. Terminals that do not understand OSC 9;4 ignore it
  harmlessly.
- Success clears the indicator (`9;4;0`) shortly after showing green; red
  and orange stay until the next operation starts or the user acknowledges,
  so a failure is not missed.
- Report with **`Write-Progress`** semantics, not a private API, so it stays
  PowerShell-native. pwsh 7 can emit OSC 9;4 itself
  (`$PSStyle.Progress.UseOSCIndicator = $true`); respect the user's setting
  and `$ProgressPreference`.
- **Progress from cmdlets a key runs** (e.g. `Copy-Item` with many files):
  the pwsh console host would draw `Write-Progress` bars at the top of the
  window, over PwrZTree's UI. PwrZTree runs those cmdlets in a pipeline whose
  progress stream it reads (`PowerShell.Streams.Progress`), and renders the
  records in its own status area plus OSC 9;4 instead.
- Reset to `0` on every exit path, like margins and mouse mode.
- **The indicator is driven by jobs.** Every long operation is a job (see
  "Background work"), and the indicator shows the aggregate of the running
  jobs, as described in "Jobs in the UI".

Sources: [Windows Terminal: progress bar sequences](https://learn.microsoft.com/en-us/windows/terminal/tutorials/progress-bar-sequences),
[about_ANSI_Terminals (`UseOSCIndicator`)](https://learn.microsoft.com/en-us/powershell/module/microsoft.powershell.core/about/about_ANSI_Terminals).

### Mouse: the scroll wheel must work (requirement)

The wheel scrolls whatever is under the pointer: the output region (through
PwrZTree's own buffer, see above), the tree, the item list, the viewer.

| Sequence | Effect |
|---|---|
| `ESC [ ? 1000 h` | Report button presses, including the wheel |
| `ESC [ ? 1006 h` | SGR encoding: reports arrive as `ESC [ < b ; x ; y M` (press) / `m` (release). Wheel up is `b = 64`, wheel down `b = 65`; modifiers add 4 (Shift), 8 (Alt), 16 (Ctrl). Use this, not the legacy X10 encoding, which breaks past column 223. |
| `ESC [ ? 1002 h` / `?1003 h` | Also report drag / all motion (later: click-to-select, resizing panes) |
| `ESC [ ? 1007 h` | Alternate scroll mode: on the alternate screen the wheel sends Up/Down arrow keys instead. A fallback for terminals without mouse reporting, not the main path. |
| `ESC [ ? 1000 l`, `?1006 l`, ... | Turn reporting off again |

Gotchas:
- **Turn mouse reporting off whenever PSReadLine has the keyboard**, or
  wheel reports get typed into the prompt as garbage (`[<65;40;12M`).
  PSReadLine knows nothing about mouse input. Enable it in browse focus
  and on PwrZTree's own windows; disable it on entering prompt focus.
  Alternatively, intercept and strip the reports before PSReadLine reads
  them; decide in the first slice.
- **Always disable on exit**, on every path, together with the margins: a
  console left in mouse-reporting mode turns every click into text.
- **Reading reports needs a VT input parser.** `[Console]::ReadKey` hands
  the report over as individual characters (ESC, `[`, `<`, digits...) and
  may mangle unknown sequences on Unix. PwrZTree must assemble them itself
  (read while `KeyAvailable` after an ESC, then match
  `^\[<(\d+);(\d+);(\d+)([Mm])$`). Verify on Windows, Linux and macOS that
  ReadKey delivers them intact; if not, read stdin directly on Unix.
- **Mouse reporting takes over the terminal's own text selection.** In
  Windows Terminal and most others, Shift+drag still selects; document it.
- Works over SSH: the reports are ordinary input bytes.

Sources: [Microsoft, Console Virtual Terminal Sequences](https://learn.microsoft.com/en-us/windows/console/console-virtual-terminal-sequences)
(scrolling margins, SU/SD, IL/DL, alternate buffer, DECSTR);
[vt100.net DECSLRM](https://vt100.net/docs/vt510-rm/DECSLRM.html),
[DECLRMM](https://vt100.net/docs/vt510-rm/DECLRMM.html);
[Ghostty DECSTBM](https://ghostty.org/docs/vt/csi/decstbm).

## Running commands: lend, verify, repair (design, 2026-10-14)

PwrZTree runs pipelines, and any of them may take over the screen (`vim`,
`less`, `ssh`, a cmdlet wrapping a TUI). There is no way to know in advance,
so nothing is predicted and nothing is suspended up front:

1. **Lend.** Before running a command line, put the cursor on the bottom
   row of the output region, turn mouse reporting off, pause PwrZTree's own
   input reader (`using (term.LendInput())`), and stop writing. Output is
   **not captured**: pwsh's console host writes it straight to the console,
   and the scroll margins make the terminal itself scroll it inside the
   small window, with formatting, colours and native programs behaving
   exactly as at a normal prompt.
2. **Verify.** When the command ends, query the terminal's actual state in
   one round trip (`await term.VerifyAsync()`): alternate screen, mouse
   modes, cursor visibility, margins, cursor position. The cursor position
   is always re-read, because foreign output moved it.
3. **Repair** only if something differs (`term.Repair()`): re-apply every
   open session scope in order and raise a full-redraw signal. A `vim`
   that cleared the screen and exited to the main screen is fixed here.

Open, to test in the first slice:
- UI on the **main** screen instead of the alternate one: a child's
  `?1049h`…`l` would then return to our screen and the terminal would
  restore it, with no repaint.
- Output region at the **top** (top margin = row 1): most terminals then
  push scrolled-off lines into their own scrollback, so scrolling back
  works natively. A region in the middle of the screen discards them.

## Querying the terminal (design, 2026-10-14)

Every answer arrives on the input stream, so queries live with the input
reader:

| API | Sends | Answer |
|---|---|---|
| `QueryModeAsync(mode)` | `CSI ? n $ p` (DECRQM) | `CSI ? n ; s $ y`: 1 set, 2 reset, 3/4 permanent, 0 unknown |
| `QueryScrollRegionAsync()` | `DCS $ q r ST` (DECRQSS) | `DCS 1 $ r t;b r ST` |
| `QueryCursorAsync()` | `CSI 6 n` (CPR) | `CSI row ; col R` |
| `QueryStatusAsync()` | all of the above, one write | `TerminalStatus` |
| `VerifyAsync()` / `Repair()` | status vs model | `TerminalDrift` / re-apply + redraw signal |
| `DetectCapabilitiesAsync()` | DA1, XTVERSION (`CSI > q`), DECRQM ?2026, `CSI 16 t` | `TerminalCapabilities` |

- **DA1 (`CSI c`) is the fence**: every terminal answers it, so it is sent
  last; when its answer arrives, every query still unanswered is
  unsupported. A timeout remains only for terminals that answer nothing.
- **The reader separates answers from keystrokes**: answer sequences go to
  the waiting query, everything else becomes key and mouse events. A CPR
  answer (`CSI r;c R`) is indistinguishable from modified F3, so it is
  only treated as an answer while a cursor query is pending.
- `NoReply` is its own result, never guessed, so "unsupported" and "off"
  stay distinct.

## Measured: Windows Terminal (2026-10-14, Test-TerminalQueries.ps1)

| Query | Answer |
|---|---|
| DA1 (fence) | answered; includes `4` → **Sixel supported** |
| DECRQM `?1049` `?1000` `?1006` `?25` `?2026` | all answered (2026 reported set: synchronized output supported) |
| DECRQSS margins | answered (`0..38` on a 39-row window) |
| CPR | answered |
| `CSI 16 t` cell size | answered: **10x20 px** |
| XTVERSION (`CSI > q`) | **not answered**: no terminal name from Windows Terminal |
| Verify | 0 drift |
| Mouse wheel via plain `ReadKey` | **nothing**; via ReadKey with VT input mode: works |

## Terminal library: API at a glance

```csharp
var term = Terminal.ForConsole();                 // or new Terminal(output, size, caps)
using var alt    = term.UseAlternateScreen();     // session scopes: live across frames,
using var region = term.SetScrollRegion(3, h-1);  // closed LIFO, all closed by term.Dispose()
using var mouse  = term.EnableMouse();
using (var tx = term.BeginWrite())                // one frame
{
    using (tx.HideCursor())
    using (tx.PushStyle(new Style { Foreground = Color.BrightYellow }))
    {
        tx.MoveTo(0, 0); tx.Write("text"); tx.NewLine();
    }
}                                                 // Dispose = one write; throws if a scope is open
```

Gotchas found while building it:
- **Frames are UTF-8; the Windows console may not be.** With the console's
  output code page at 437 (OEM), raw UTF-8 bytes became mojibake (`┌` showed
  as `Γöî`, and three glyphs per character made lines wrap). The ASCII-only
  smoke test missed it. `ConsoleTerminalOutput` switches
  `Console.OutputEncoding` to UTF-8 while in use and restores it on dispose
  (verified on CP437 through wmux). Any smoke test must include non-ASCII.
- **`Add-Type` locks the DLL for the life of the pwsh session**, which then
  blocks `dotnet build` ("file is locked by PowerShell 7"). Probe scripts load
  a temporary copy, and should be run in a child pwsh:
  `pwsh -NoProfile -File tools\Test-TerminalQueries.ps1`. To build while a
  session holds a lock, use `dotnet test --artifacts-path $env:TEMP\pwrztree-artifacts`.
- **Disposing the console `Terminal` is safe and is the right way to end a
  session**: it closes the session scopes, restores the encoding, and does
  *not* close the process's stdout (verified; an earlier note here claimed
  it did, untested).
- Analyzer rule CA1707 (underscores) is disabled for the test project only:
  test names are sentences.
- **Never detect "same caller" by thread id.** Nesting of `BeginWrite` is
  detected by logical flow (`AsyncLocal`), not `CurrentManagedThreadId`:
  after an `await`, a pool thread can run unrelated work while a transaction
  is open, and a thread check rejected that as nesting. It passed locally and
  on macOS and failed on Ubuntu and Windows CI (pool timing). Consequence of
  the flow rule: work started *from inside* an open transaction (`Task.Run`)
  belongs to it and throws rather than deadlocking; independent writers
  (timers, input) must start outside it or with
  `ExecutionContext.SuppressFlow()`.

