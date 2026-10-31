# PwrZTree — Claude Code Directives

A PowerShell-native, XTreeGold-style file manager: a full-screen tree +
item browser with tagging and batch operations, modelled on the look and
behaviour of ZTreeWin, and built on PowerShell's provider model rather than
the file system.

## Design rules (non-negotiable)

These come from the user and override any convenience. A change that breaks
one of them is wrong even if it works.

1. **PowerShell-native.** PwrZTree is cmdlets and objects, not a program that
   happens to be launched from PowerShell. Navigation, operations, and output
   go through PowerShell's own machinery, and results come back to the caller
   as objects on the pipeline.
2. **Provider-agnostic: every PowerShell drive, on every platform.** It must
   browse any `PSDrive` / `PSProvider`, not just the file system:
   - `FileSystem` on Windows, Linux and macOS;
   - `Env:` everywhere;
   - `Registry` (`HKLM:`, `HKCU:`) on Windows;
   - also `Variable:`, `Function:`, `Alias:`, `Cert:`, and third-party
     providers (SHiPS, `AD:`, `SQLSERVER:`, ...).

   So the tree is *provider containers* and the item list is *provider items*
   (`Get-ChildItem`, `Get-Item`, `Test-Path -PathType Container`), and every
   operation goes through the provider cmdlets (`Copy-Item`, `Move-Item`,
   `Rename-Item`, `Remove-Item`, `New-Item`, `Get-ItemProperty`, ...).
   Never call `System.IO` or Win32 directly for something a provider cmdlet
   does. File-system-only features (attributes, timestamps, free space, 8.3
   names, archives) must degrade cleanly on other providers: hidden,
   disabled, or mapped to the provider's equivalent.
3. **Cross-platform pwsh 7 — PowerShell 7 only.** Windows PowerShell 5.1
   (`powershell.exe`, .NET Framework) is not supported, not tested, and not
   a reason to avoid any pwsh 7 / modern .NET feature. The manifest sets
   `PowerShellVersion` and `CompatiblePSEditions = 'Core'` so it refuses to
   load there. Minimum 7.x version (and so the .NET target) is chosen at the
   scaffold. No Win32 console API, no `conhost` assumptions.
   Render with VT escape sequences only; read input with
   `[Console]::ReadKey`. Paths are case-sensitive on Linux; there are no drive
   letters on Unix; Unix permissions replace Windows attributes.
   **Must work over SSH.** In an interactive SSH session (`ssh host`, then
   pwsh with a terminal; Windows' OpenSSH server uses ConPTY), PwrZTree runs
   on the remote machine and draws through the SSH terminal exactly as
   locally. That rules out anything that assumes a local desktop:
   - no local-only APIs: clipboard via **OSC 52** (works across SSH), not the
     Windows clipboard; "open with default app" only when there is a desktop;
   - terminal queries (device attributes for Sixel, cursor position) get a
     **short timeout** and a fallback, since replies cross the network or
     never come;
   - window-size changes are picked up by polling the console size (SSH
     forwards them as SIGWINCH / ConPTY resizes);
   - the mode hotkey and every default binding must be keys that survive
     SSH and common terminals: function keys and plain Ctrl/Alt chords, not
     combinations VT cannot encode (Ctrl+Shift+letter, Win key);
   - redraw efficiently (only changed cells), since every byte crosses the
     link.

   **Open question: PowerShell remoting.** `Enter-PSSession` (WinRM or
   `-HostName` over SSH) gives the remote side no console: no PSReadLine,
   no `ReadKey`, no full-screen control. Session mode cannot run *inside*
   such a session. Possible answers, undecided: refuse with a clear
   message, or run the UI locally and browse the remote machine through the
   PSSession.
   **The one exception: VT input mode on Windows.** Windows Terminal reports
   the mouse wheel as console mouse records, which `Console.ReadKey` drops
   (verified: nothing arrived). With `ENABLE_VIRTUAL_TERMINAL_INPUT` set on
   stdin, the console delivers keys, mouse reports and query answers as VT
   text through `ReadKey` instead (verified: `ESC[<64;45;19M`), the same
   stream Linux and macOS send. `ConsoleTerminalInput` sets it while it reads,
   restores the user's mode while input is lent and on dispose. This is the
   only native call, in `NativeMethods.cs`, enforced by a test.

   **Platform-specific code uses C#'s platform features, not `#if`:**
   `[LibraryImport]` (source-generated P/Invoke) instead of `[DllImport]`,
   `nint` instead of `IntPtr`, `[SupportedOSPlatform("windows")]` on every
   Windows-only member, and `OperatingSystem.IsWindows()` guards at the call
   sites, so the platform compatibility analyzer (CA1416) fails the build on
   an unguarded call. One assembly runs everywhere; the checks are at run
   time and verified at compile time.4. **Plays well with prompt customisations** — oh-my-posh, Starship,
   posh-git, PSReadLine, or a hand-written `prompt` function:
   - Run **in-process** in the caller's runspace, never as a child process,
     so its effects land in the session the prompt reads from.
   - **`$PWD` is always in sync with the UI**, live, not just on exit.
     Whenever the current container changes (cursor moves in the tree, the
     File Window's current item is in another directory, Showall/Branch
     moves between directories, a drive switch), PwrZTree sets the session
     location through the engine (`SessionState.Path.SetLocation`) so
     `$ExecutionContext.InvokeCommand.LocationChangedAction` and other
     location hooks fire as usual. The reverse also holds: a command run
     from eXecute that changes location (`cd`, `Push-Location`) moves the
     UI there. On exit there is nothing to restore, because the prompt is
     already at the right place; there is no "keep original location" mode.
     Containers the UI opens should be real PowerShell locations; where one
     is not (a place no provider can address), `$PWD` is the **nearest
     enclosing real container**. Archives are *not* such a case: they get a
     provider (see "Archives (1.1)").
   - Draw on the **alternate screen buffer** (`CSI ?1049h` / `l`) and restore
     cursor visibility, colours and console state on every exit path,
     including Ctrl-C and exceptions. The prompt, scrollback and anything
     oh-my-posh drew must be untouched afterwards.
   - Never redefine `prompt` or PSReadLine options. The only key handlers
     PwrZTree installs are its mode hotkey (configurable, and never taking a
     chord the user has already bound) and, while the mode is active, its
     navigation keys. The user's handlers for those keys are saved and
     restored when the mode is left.
   - Expose state prompts can show (e.g. tagged count, active filespec)
     through a cmdlet and an environment variable, so an oh-my-posh or
     Starship segment can display it without PwrZTree knowing about either.
5. **The command line is PowerShell's command line.** ZTW's eXecute prompt,
   and every prompt that takes a command, path or name, behaves like the
   pwsh prompt:
   - **Commands use PowerShell's history; PwrZTree's own prompts keep
     ZTreeWin's lists** (revised 2026-10-26). eXecute, and every line that is
     a command, reads and writes the session's `Get-History` plus
     PSReadLine's history file, via
     `[Microsoft.PowerShell.PSConsoleReadLine]::AddToHistory`.
   - The prompts of PwrZTree's own commands have per-prompt lists in
     `ZTW.HST`'s format, at `$PwrZTreeHistoryPath` (spec §3.6.2, built in
     `ZtwHistory`): rename (`ws`, directories `dn`), Copy/Move "as:" (`ws`)
     and "to:" (`dp`), filespec (`fs`).
   - The first rule, PowerShell's history for every prompt, was the user's
     until a rename's Up showed PowerShell commands ("this is a PwrZTree
     specific history", "Yes, this was a mistake"). A rename still goes into
     PowerShell's history as the command it is.
   - **Tab completion is PowerShell's completion** (`TabExpansion2` /
     `[System.Management.Automation.CommandCompletion]::CompleteInput`):
     commands, parameters, paths on any provider, variables, and any
     registered argument completers.
   - Preferred implementation: host PSReadLine itself on the prompt line
     (`[Microsoft.PowerShell.PSConsoleReadLine]::ReadLine`), which brings the
     user's key bindings, predictions and colours for free. Fall back to our
     own line editor on top of `TabExpansion2` and the history file only if
     PSReadLine cannot be hosted inside the full-screen UI.
   - Commands run **in an eXecute console runspace** (`ConsoleSpace`, user,
     2026-10-17), never on the UI thread: created once like a new terminal
     tab, with the user's host, profile, location and the same live
     `, so they behave as if typed at a new prompt. See "The UI
     thread never runs commands".
6. **Clean room.** ZTreeWin is commercial; its license forbids decompiling
   and derivative works. Behaviour is specified from the manual and from
   observing the running program, in our own words. Never commit ZTreeWin's
   text, help, binaries, or raw screen captures: they live in `reference/`,
   which is gitignored.

## Nothing happens silently (design rule, 2026-10-15)

User: "I want the user to always know what is going on." Every piece of
work PwrZTree does, or sees happening, is visible while it happens and
leaves a visible result:

- **Background work is visible.** Every operation is a job in the user's
  `Get-Job`, shown in the jobs strip and in the console's progress
  indicator (OSC 9;4), from start to acknowledged result. A read that takes
  noticeably long (logging a big branch, a slow network share or provider)
  shows its own progress on the node or list it fills, instead of a frozen
  or empty view.
- **Changes are explained.** A list that changes under the cursor shows
  which job (or outside change) is changing it, as in "Live views".
- **Failures are never swallowed.** A failed read marks its node, a failed
  location sync, mirroring or watcher setup says so in the status line,
  and an operation that fails stays red until acknowledged. Errors keep
  their `ErrorRecord`, reachable by drilling in.
- **Waiting is visible.** If something cannot start yet (the job throttle
  is full, the global space is busy with an earlier read), the UI shows it
  as queued, not as nothing.
- **Degraded features say so.** When a provider or terminal lacks
  something (no watcher on this provider, so the view refreshes by
  polling; no OSC 9;4; no mouse), the UI states it once, where it matters,
  rather than silently behaving differently.
## Interaction model: a session mode, not a cmdlet

PwrZTree is **not** a `Verb-Noun` command you run and that returns (no
`Show-PwrZTree` / `Start-PwrZTree`; the spec's mentions of those are
superseded). It is a different way of using the pwsh console.

**`Enter-ZTree`, alias `ztw` (user, 2026-10-24):** besides the hotkey, a
command enters the same mode (like `Enter-PSSession`: it returns nothing,
and leaving puts the prompt at the UI's location); `-Path` moves `$PWD`
first. With no command, nothing autoloaded the module, so the hotkey
needed `Import-Module` in the profile; typing `ztw` autoloads it, which
also binds the hotkey. (The user's profile had `ztw` for ZTreeWin itself:
renamed `ztw_legacy`.)

- Importing the module makes it available in the user's normal `pwsh`. A
  **hotkey** switches the console into PwrZTree mode and back. No command
  has to be typed to enter it.
- In PwrZTree mode the tree, item and statistics windows fill the upper part
  of the screen, and the bottom of the screen is the user's **real pwsh
  prompt**: PSReadLine, tab completion, history, predictions, and the prompt
  as drawn by oh-my-posh, Starship or the user's own `prompt` function.
  Commands are typed and run exactly as in plain pwsh, while browsing.
- `$PWD` is always the UI's current location (rule 4), so every command
  typed at that prompt runs where the UI is.
- The same hotkey leaves PwrZTree mode; the console is plain pwsh again,
  at the location the UI was on.

### How it is built (2026-10-24)

The first proposal (a scroll region under the user's own prompt, navigation
as temporary PSReadLine handlers) was superseded by the eXecute consoles:
the UI takes the alternate screen, and the prompt is the user's real prompt
in a console window (see "eXecute" and "One console per drive").

- **`SessionHotKey`** (module): on import into an interactive console with
  PSReadLine (`ModuleLifetime.OnImport`), binds **`Alt+z`** (free in
  PSReadLine's Windows and Emacs defaults), or `$PwrZTreeHotKey` if set
  before importing (`''`: none). A chord already bound is never taken: a
  warning says so. Unbound on `Remove-Module`.
- **The UI never runs inside the key handler.** That is inside PSReadLine's
  `ReadLine`, and the consoles read lines with PSReadLine too (one per
  process, not re-entrant). The handler puts the half-typed line in history
  (Up brings it back), reverts it, and accepts the empty line; a one-shot
  `PreCommandLookupAction` (chained to the previous one) runs the UI when
  the host next looks up `prompt`, in an ordinary pipeline. When the UI
  ends, the user's prompt is drawn at the UI's location. Verified through
  wmux: a PSReadLine read on a console's thread inside it, the outer prompt
  afterwards, `echo half` back with Up.
- **`SessionMode.Run(session, options)`** is the UI (the demo's former host
  loop): starts on the drive of `$PWD`, logs only the way down to it
  (`TreeModel.RevealAsync`), and `$PWD` follows the cursor from there
  (`LocationSync`, per logged drive; switching drives moves `$PWD` too).
  `q`, Esc in the tree, or the hotkey (even at an eXecute prompt:
  `SessionMode.Leave`) leave. **Where the prompt is afterwards** (user,
  2026-10-28: "Q restores to the startup directory, and Alt+Q does exit to
  the current location", as ZTreeWin's Quit and Alt-Quit): `q` and Esc put
  `$PWD` back where PwrZTree was entered (`SessionModeOptions.ReturnTo`;
  `ztw -Path` remembers it before moving); Alt+Q and the hotkey leave it at
  the UI's location. While the UI runs, `$PWD` still follows the cursor
  (rule 4). This replaces "on exit there is nothing to restore".
  The question is ZTW's, word for word (user: "simpler and identical"):
  `QUIT`, then "Are you sure you wish to exit?" `[No]  Yes/Quit  Esc Cancel`. **`q` and Esc ask first, in ZTW's pattern**
  (user, 2026-10-26: "ZTW asks for confirmation", then "not identical to
  ZtreeWin, see the pattern they use"; observed in ZTW 2.4.217): the title
  `QUIT` alone, an empty line, then the question (ours: "Leave PwrZTree for
  the prompt at …?") with `[No]  Yes/Quit  Esc Cancel` on the right. **No
  is the default** (Enter stays); Y, or Q again, quits (`ConfirmBar.YesLabel`,
  `AgainKey`). The hotkey toggles the mode and does not ask. The option to turn the question off (ZTW's
  4A) waits for `Options.psd1`. The menu lists only the commands that work.
- Verified through wmux in an interactive pwsh: Alt+z, two Downs, Alt+z: the
  prompt at the new folder, `LocationChangedAction` fired twice; `x`, `cd ..`
  in the console, `q`: the prompt there too.
- **eXecute lines are the user's `Get-History` too** (rule 5): each console
  runspace has its own history, so after each command the UI thread adds
  the console's entry to the user's session with `Add-History`
  (`PromptLine.CopyLastHistoryTo`: command line, status, times; the next Id
  there). PSReadLine's history (Up, the file) is one per process and had
  them already. `Add-History` needs a pipeline running in the runspace
  (NullReferenceException otherwise): the UI always runs inside one (the
  host's `prompt` pipeline, or the demo's script). Verified through wmux:
  `echo histcheck` at an eXecute prompt was `Get-History`'s entry 1 at the
  user's prompt afterwards.

### Familiar to ZTreeWin / XTreeGold users (design rule)

Someone who knows ZTreeWin or XTreeGold must feel at home immediately: the
same screen layout, the same window concepts, and the same keys by default
(letters, Ctrl- and Alt- layers, function keys, `*`, `+`, `-`, `\`, F8
split, ...). Departures from ZTW keys need a reason (e.g. Tab is PowerShell
completion in prompts). **Key bindings are user-modifiable**: the keymap is
data, not code, so any key can be rebound.

### Command letters are real PowerShell cmdlets

Each operation letter invokes an actual cmdlet; the UI only gathers the
arguments (ZTW-style prompts: "Copy to:", "Rename to:") and shows the
result. So a letter behaves exactly like the cmdlet typed at the prompt, on
any provider, with its `-WhatIf` / `-Confirm` support and real
`ErrorRecord`s. The keymap binds a key to a cmdlet (plus how its parameters
are filled), so users can also point a letter at a different cmdlet,
function or script of their own.

Draft mapping, for review (Directory Window / File Window differ as in ZTW):

| Key | ZTW name | Cmdlet |
|---|---|---|
| `A` | Avail | `Get-PSDrive` |
| `C` | Copy (file window) / Compare (dir window) | `Copy-Item` / `Compare-Object` |
| `D` | Delete | `Remove-Item` |
| `E` | Edit | the user's editor via `$env:EDITOR` / `Invoke-Item` |
| `L` | Log | `Get-ChildItem` (rescan) |
| `M` | Make dir (dir window) / Move (file window) | `New-Item -ItemType Directory` / `Move-Item` |
| `N` | New date | `Set-ItemProperty` (`LastWriteTime`) |
| `O` | Open | `Invoke-Item` |
| `P` | Print, replaced by the clipboard | `$Tagged` (else the item under the cursor) on the system clipboard as files, so a paste in Explorer or Finder copies them (see "P: the clipboard") |
| `R` | Rename | `Rename-Item` |
| `V` | View | `Get-Content` (through a viewer plug-in) |
| `W` | sWitch | `Set-Location` |
| `X` | eXecute | the pwsh prompt (prompt focus) |
| `B` / `S` / `G` | Branch / Showall / Global | `Get-ChildItem -Recurse` over branch / drive / all drives |

### Tags are a real PowerShell variable: `$Tagged` (decided 2026-10-14)

Tagging is not private UI state: the tag set **is** a global PowerShell
variable, `$Tagged`.

- `T`ag, `U`ntag, `I`nvert and the tag-by-spec commands edit the variable;
  the UI draws tag marks from it.
- Scripts and the prompt edit it too, and the UI follows:
  `$Tagged = Get-ChildItem *.log` tags those items.
- ZTW's Ctrl-layer "act on tagged items" commands are the same cmdlets fed
  from the variable: Ctrl-C ⇒ `$Tagged | Copy-Item -Destination …`,
  Ctrl-D ⇒ `$Tagged | Remove-Item`. No special tagging cmdlets are needed.
- Prompt segments (oh-my-posh, Starship) can show `$Tagged.Count`.

Implementation notes:
- The variable holds a PwrZTree tag-collection object, and carries an
  `ArgumentTransformationAttribute`, so any assignment (`$Tagged = @(...)`,
  `$Tagged = Get-Item x`) is converted into that collection. The UI and the
  prompt therefore always share one live object.
- Items are keyed by `PSPath`, so one tag set can span providers and
  drives (files and registry keys together), as ZTW's Global mode does
  across disks.
- Name: `$Tagged`. If a variable of that name already exists on mode entry
  with a different type, warn rather than overwrite.

**Built (2026-10-16):** `TagSet` (module) is the value: thread-safe,
ordered, keyed by `PSPath` (`LiveTree.PathComparer`; a `FileSystemInfo`
made outside a provider gets the FileSystem one), enumerates a snapshot so
`$Tagged | Remove-Item` pipes the items themselves; `Changed` fires on the
changing thread (the host posts a redraw). `TagSet.Install(session, out
warning)` creates the global variable with `TaggedTransformation`, which
turns any assignment into the set's contents: `$Tagged = Get-ChildItem
*.log`, `$Tagged += Get-Item x`, `$Tagged = $null`, strings as `Get-Item`
paths (wildcards); an item without a `PSPath` (`$Tagged = 42`) or a missing
path fails the assignment and changes nothing. A user's own `$Tagged` is left
alone, with the warning. Widgets sees tags through `IPSItemTags`
(`PSItemListModel.Tags`; `PSItemTags` is a plain one for tests). A registry
value's `PSPath` is its key's plus `\name`.
- Gotcha: `$Tagged` alone in a pipeline enumerates; tests read the object
  with `,$Tagged`.

`F`ilter display and `Q`uit still change only UI state and stay UI actions.

Open: whether the executed cmdlet line (e.g. `Copy-Item -LiteralPath
'Z:\a.txt' -Destination 'Z:\b'`) is echoed in the prompt area and added to
PowerShell history, so it can be seen, repeated and edited.

### Input: browse focus and prompt focus (decided, follows ZTW)

Two focuses, exactly as ZTW's eXecute works (observed through wmux):

- **Browse focus (default).** Single letters are commands (`c` Copy,
  `d` Delete, `t` Tag, ...), arrows and paging move the cursor, as in ZTW.
- **`x` moves focus to the prompt.** The bottom line is the live pwsh prompt
  (PSReadLine), already at the UI's location because `$PWD` follows the UI.
  Like ZTW's eXecute it is **persistent**: after a command runs, the prompt
  returns for the next one. `↑` is PowerShell history (not ZTW's own list
  window), `Tab` is PowerShell completion, and the current and tagged items
  are available as variables.
- **`Esc` on an empty prompt line returns to browse focus**, cursor where it
  was. (In ZTW, Esc leaves eXecute the same way.)

Observed ZTW details and how they translate:
- ZTW's eXecute takes the **whole screen**: a framed header (date, time,
  free memory, disk free) and a framed `Z:\dir>` command line, with output
  below; each command's output replaces the previous one. The header's
  information is the prompt's job in PwrZTree (oh-my-posh and similar
  already show it).
- **Open, deliberately undecided: how screen space is shared between the
  UI and command output in prompt focus.** Do not copy ZTW's whole-screen
  takeover by default, and do not assume a fixed split either; the aim is
  something smarter. Options to explore with the first slice, e.g. the
  output region growing with the output and shrinking back, the UI
  collapsing to a compact strip while a command runs, output shown in place
  of the item list, or the choice depending on the command (a quick `ls`
  versus a long build).
- ZTW starts the command line in the cursor's directory; PwrZTree gets this
  for free from `$PWD`.

Screens: `reference/screens/17-execute-prompt`, `30`–`34` (local only).

## Model–View–Controller (design rule, 2026-10-14)

Every UI part is split three ways:

| Part | Example (tree) | Knows | Never |
|---|---|---|---|
| **Model** | nodes, loaded ("logged") or not, expanded, tags (`$Tagged`); raises change events | a data source (the module's PowerShell provider source) | draws, reads input |
| **View** | `TreeView`: draws visible rows into a `Canvas` (lines, markers, colour roles, highlight bar) | the model (read-only) and its view state (cursor, scroll) | changes data, reads input, calls providers |
| **Controller** | input → actions through the **keymap** (rebindable), wheel/clicks, ZTW letters → **cmdlets**, `$PWD` sync | model, view, keymap, runspace | draws |

Views are pure functions of model + view state, so they are tested by
drawing into a `Surface` and asserting cells, without a terminal. Models are
tested with fake data sources. Model interfaces and views live in
`ShojiTty.Controls` (no PowerShell); controllers and provider-backed models
live in the `PwrZTree` module.

## Input dispatch: hit testing and logical focus (design rule, 2026-10-14)

Views form an **element tree** (`Element`: bounds relative to its parent,
z-order, visible, focusable); the root `Screen` owns the dispatcher and the
focus manager. Events are routed like WPF's routed events:

- **Mouse → hit test.** From the root, children in reverse z-order, clipped
  by their parents: the deepest visible element containing the cell is the
  target. A *preview* pass tunnels root → target (lets an ancestor, e.g. a
  modal dialog, intercept), then a *bubble* pass goes target → root until an
  element marks it **handled**.
- **Capture.** A press captures the mouse for that element until release,
  so a drag that leaves it still reaches it.
- **The wheel goes to the element under the pointer**, not the focused one:
  scrolling the item list does not steal focus from the tree.
- **A click focuses** the nearest focusable element at or above the target.
  **Windows are focus scopes** (`Element.IsFocusScope`, `LastFocused`;
  user, 2026-10-16: "a click in the window bar must move focus to the
  client area", "just like WinUI"): a press on a part of a window that
  cannot take focus (its title bar, a border, a panel) focuses the window's
  client area, which means the element last focused in it, else its first
  focusable one (`LogicalFocus.FocusWithin`). `Desktop.Focus` (restore from the taskbar) does the
  same. The window's lights still act on release, as before.
- **Keyboard → logical focus.** Exactly one focused element. Keys tunnel
  root → focused (preview), then bubble focused → root. Global keys (F1, F9,
  `x` for the prompt) are handled at the root; window keys at the window,
  which matches ZTW's separate Directory/File window command sets.
- **`LogicalFocus`** (`screen.Focus`): `Focus(element)`,
  `FocusNext`/`FocusPrevious` in document order, `GotFocus`/`LostFocus`; if
  the focused element is removed or hidden, focus moves to the next
  focusable element.
- Controllers subscribe to an element's routed events; elements themselves
  only raise them.

### Routed events on `Element` (2026-10-14)

Every one has a `Preview…` tunnel pass, then a bubble pass, stopping at
`Handled`.

| Event | Goes to | Args |
|---|---|---|
| `KeyPressed` | focused element | `Key` (`KeyInput`) |
| `Mouse` | hit element, or the capturing one | raw `Press` / `Release` / `Move`, `Button`, `Row`/`Column`, `Modifiers` |
| `Click` | the pressed element | `Button` (Left / Middle / Right), `ClickCount` (2 = double-click), position |
| `Wheel` | element under the pointer (ignores capture, never moves focus) | `Delta` (+1 away / up, -1 towards / down), `Modifiers` |
| `Navigate` | focused element | `Action` (`NavigationAction`), `Origin` (the key or gamepad input) |

- **Click:** press and release of the same button over the same element
  (or a descendant). A handled release suppresses it. Each click of a
  double-click raises its own event (count 1, then 2, then 3...).
  Double-click = presses within `Dispatcher.DoubleClickTime` (500 ms), same
  cell, element and button. The clock is a `TimeProvider` passed to
  `Screen` (tests use a fake). A new press always resets capture, so a lost
  release cannot wedge it. Any button press focuses.
- **The wheel is its own event**, not a raw `Mouse` action.
- `MouseButton` is a Terminal enum: `None` for the wheel and buttonless motion.

### Choosing text with the mouse (built 2026-10-30)

User: "The normal mouse selection with left click should copy to
clipboard, the alternative control+mouse selection should also copy ...
the later selects a rectangle, the former selects a region of lines, just
like Windows Terminal does." Mouse reporting takes the terminal's own
selection away (Shift+drag still gives it back), so the framework has one:
- **A left drag no element takes** (the dispatcher's press and moves came
  back unhandled: not a border, not a picture being moved) chooses text:
  lines from the press to the pointer, or **with Ctrl or Alt held at the
  press** (Ctrl as asked, Alt as Windows Terminal) the rectangle between
  them (`TextSelection`, Terminal). A press without a move is still a click.
- It is drawn inverted over the frame (`Surface.Highlight`, after
  `Screen.Render`) until the next press, key or wheel.
- **On release it is copied** (`Surface.TextOf`: each row without its
  trailing blanks, joined by the platform's line break): `Screen.SelectionCopied`,
  which the `Application` puts on the clipboard by OSC 52 (over SSH too);
  the session's status line says what was copied.
- Cells others draw (a console's pane, a picture) are not known to the
  surface and copy as blanks: inside a console, Shift+drag uses the
  terminal's own selection.
- Verified through wmux with typed SGR reports (a plain and a Ctrl drag:
  "copied 3 lines to the clipboard"); the clipboard itself by the user in
  Windows Terminal (wmux's conhost does not pass OSC 52).

### Commands: `RoutedCommand` and `CommandBinding` (built 2026-10-28)

User: "build the RoutedCommand concept, key binding are automatic using
&Rename, but optionally we can add more at construction". As WPF's:
- **`RoutedCommand`** (Widgets, `Commands/`) is a label, a description and
  keys, nothing of what it does. `&Rename` runs on `r` and `R`
  (`EitherCase = false`: only `x`); more keys
  are given at construction (`Ctrl+R`, `Del`). **In the tree and the item
  list the upper case never reaches a command** (user, 2026-10-30, a bug:
  "Shift+<Letter> should move the focus to the next item that starts with
  that letter", ZTW's spell search, spec 01 §1.3.4): their controllers take
  Shift with a letter, and the digits, first (`SpellSearch`: the next name
  starting with it, round to the top, in either case), so a command's
  letter runs on its lower case there; the viewer's tree keeps its letters
  in either case (`TreeController.JumpsByName = false`). Play files type
  commands in lower case. A `{F1} Help` label goes on
  the menu's key line; a label with neither mark is F1's list only (Ctrl and
  Alt variants). `Last` keeps Quit at the end.
- **`CommandBinding(command, execute, canExecute)`** on
  `Element.CommandBindings`. A key no element handled goes from the focused
  element to the root, and the first binding of a command that takes it,
  and can run, runs (`Screen.DispatchCommand`, before navigation). One
  command, several bindings: Rename in the tree renames the container, in
  the list the item.
- **The menu and F1 are made from them** (`Element.ReachableCommands`:
  nearest first, one per command, those that can run;
  `CommandLine.MenuOf`: letters by key over two lines, Quit last; the key
  line Enter first, then F1 to F12, then the rest). So they list what works
  where the focus is, and only that.
- The commands are `SessionCommands` (module) and `PSItemListCommands`
  (Widgets); `SessionMode.BindCommands` binds them on the screen (any
  window; not past the viewer, except x, X and F12), the tree's slot and
  the item list. Moving keys stay the controllers' keymaps.

### Navigation: arrows, Tab, Enter, Esc and gamepads (2026-10-14)

Input devices produce **intents** (`NavigationAction`: Up, Down, Left,
Right, Next, Previous, Accept, **Back**), routed as `Navigate`:

- **Keys:** an arrow, Tab, Shift+Tab, Enter or **Esc = Back** that no
  `KeyPressed` handler took becomes a `Navigate`. Modified arrows do not.
- **Gamepads** post `NavigationInput(action)` to the UI thread: D-pad →
  arrows, bumpers → Next/Previous, A → Accept, B → Back. Same routing, same
  defaults, so any view that handles `Navigate` works with both. Not built
  yet: reading a gamepad. It cannot travel over VT or SSH. It needs a
  local, native input source, which conflicts with the one-native-call rule.
  **Undecided.**
- **Controls handle `Navigate`, not arrow keys**: a list handles Up/Down
  to move its cursor, and leaves the event unhandled at its edge.
- **The default action is automatic.** If nobody handles it, focus moves:
  - Next/Previous follow focus order.
  - Up/Down/Left/Right take the element's explicit neighbour
    (`element.Navigation.Down = other`) if set; a neighbour that can't take
    focus blocks that direction.
  - Otherwise the geometry decides (`DirectionalSearch`): candidates beyond
    the focused element in that direction (sharing a border row counts);
    ranked by in line across the axis first, then the smallest gap, the
    smallest offset, and document order.
- Accept and Back have **no default action**. Back means "leave this
  context": close a dialog, prompt → browse, parent container. Whoever
  owns that context handles it, a modal in preview.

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

## The module project (2026-10-15)

- **Build references.** `src/PwrZTree` compiles against
  **System.Management.Automation 7.6.0** with
  `PrivateAssets=all ExcludeAssets=runtime;native`, so it loads on any 7.6.x
  and ships no engine. Without `native`, `libpsl-native` for every RID
  landed in the output. The output holds `PwrZTree.dll`, `.Widgets`,
  `.Terminal`, `.Pty`, SkiaSharp with its native library for every
  platform (`runtimes/`, see "Images in the viewer") and the configuration.
- **Advisories.** The 7.6 SDKs pull in
  `System.Security.Cryptography.Pkcs`/`.Xml` versions with advisories
  (NU1902/NU1903, errors here). They are pinned to patched versions:
  compile-only in the module, real in the tests.
- **Versioning.** release-please bumps `ModuleVersion` in `PwrZTree.psd1`
  (generic updater, `# x-release-please-version`).
- **A clone is the module; it builds on its first import** (2026-10-24,
  the user's pattern, as in PwrSearch and PwrSqlite): the one manifest is
  `PwrZTree.psd1` at the repository root (`RootModule` `PwrZTree.psm1`,
  `ScriptsToProcess` `build.ps1`, `NestedModules` `lib/PwrZTree.dll`).
  `build.ps1` builds into `lib/` (ignored) when it is missing or the clone
  is on another commit than the last build (`lib/.commit`), intermediates
  outside the clone; when another pwsh holds the previous build it warns
  and that build is used. One portable assembly: the same build runs on
  Windows, Linux and macOS. The build output carries no manifest (the demo
  imports `PwrZTree.dll`). The user keeps PwrZTree as a submodule of their
  profile repo (MyPowerShell, `Modules/PwrZTree`).
- **`ProviderTreeSource`** reads containers through provider cmdlets
  (`Get-ChildItem`, never System.IO), in a `ProviderSpace` (below). Its
  items carry
  **drive-qualified** paths (`Z:\build`, `HKCU:\Software`, built with
  `Path.Combine`), not provider-qualified ones, because a provider-qualified
  `$PWD` would show `Microsoft.PowerShell.Core\FileSystem::…` in the prompt.
  `Data` is the provider's PSObject.
  - **Flat providers** (Env:, Variable:, Function:, Alias:) are
    `ContainerCmdletProvider`s with no navigation: `ParseParent` throws
    (`PSNotSupportedException`). The drive is the only container, with no
    children.
  - Read failures (a missing directory, access denied) arrive as
    `RuntimeException` and end up on `node.Error`.
- **`LocationSync`** calls `SessionState.Path.SetLocation` on every
  `CursorMoved`. Verified: `$PWD` and `LocationChangedAction` follow. A
  failure raises `Failed` and leaves `$PWD` where it was.
- **Reads run in a global runspace off the UI thread (decided
  2026-10-15, user: "use powershell spaces and have a global space off
  thread"; to become a pool, see "Background work").** `ProviderSpace.Global` is one runspace for the whole module,
  with its own thread (`PSThreadOptions.ReuseThread`), running one pipeline
  at a time in arrival order; cancelling a read stops its pipeline.
  `ModuleLifetime` (`IModuleAssemblyCleanup`) closes it on `Remove-Module`.
  - **Drives are mirrored on demand.** The space does not see the user's
    session, so each read first snapshots its drive on the user's thread
    (`DriveSpec.Of`: name, provider, root, credential, provider module) and
    the space creates it, or re-creates it if the root changed, importing
    the provider's module when needed. Paths are drive-qualified, so they
    mean the same in both runspaces.
  - **The user's runspace is only touched on its pipeline thread** (the UI
    thread): `ItemFor`, `DriveSpec.Of`, `SetLocation`. Its script blocks
    (e.g. `LocationChangedAction`) need `Runspace.DefaultRunspace`, which is
    per thread: a pool thread fails with "There is no Runspace available".
    Code after an `await` resumes on the UI thread through `UiThread`'s
    `SynchronizationContext`; tests reproduce this with
    `Engine.OnUiThreadAsync`.
  - Still open: state other than drives (variables, functions, `$PWD`) is
    not in the space; provider cmdlets do not need it.

## Background work: PowerShell's own thread pool (decided 2026-10-15)

User: "By default everything runs in the background space, including
tagged groups", and "a proper thread pool native to PowerShell" (thread
jobs, `Start-ThreadJob`).

- **By default, everything runs off the UI thread**: provider reads (tree,
  item list), operations (the command letters, Ctrl- acting on `$Tagged`,
  cmdlets bound to keys), tag-by-spec. The UI thread only draws, dispatches
  input, and touches the user's runspace for the quick things that must
  happen there (`$PWD`, resolving a typed path, snapshotting a drive).
- **Tagged groups too.** `$Tagged` is one live collection object, referenced
  from the user's runspace and from every background runspace (a reference
  to the same object, never a copy). So it must be thread-safe, and it raises
  change events that the UI posts to its own thread.

### Measured: sharing, transferring and forking runspaces (pwsh 7.6.6)

Probes (re-run them on a new pwsh): `tools/Probe-Spaces.ps1`,
`tools/Probe-SpacesCrossThread.ps1`, `tools/Probe-ThreadJobs.ps1`.

| Question | Result |
|---|---|
| Live objects across runspaces | **Shared by reference.** `SessionStateProxy.SetVariable`, `$using:` and `-ArgumentList` hand over the same object (a `List` added to in a thread job was changed in the caller). Same process, so no serialization. |
| Environment variables | Process-wide: shared automatically. |
| `$PWD` | Per runspace. `Start-ThreadJob` copies the caller's location; a plain runspace starts at the process directory. |
| Drives, functions, aliases, modules | Per runspace. A thread job sees none of the caller's (verified: no `New-PSDrive` drive, no global function). |
| Two pipelines in one runspace | Not allowed ("Pipelines cannot be run concurrently"). One runspace = one thing at a time. |
| `SessionStateProxy` while the runspace runs a pipeline | Throws ("Concurrent SessionStateProxy method calls are not allowed"). |
| **Bound script blocks** | **Hazard.** A block created in runspace A and called from B (or from a pool thread) runs against **A's session state on the caller's thread**, concurrently with A's own pipeline, without marshalling and without a lock. A bound block that sets `$global:x` writes the *user's* global. Module functions do the same with their module's state. Never pass a user's script block into the pool: pass text, or `$sb.Ast.GetScriptBlock()` (unbound: binds where it runs). |
| Moving a runspace to another thread | Not possible: with `ReuseThread` every pipeline runs on the runspace's own thread, whoever invokes it. Objects move, runspaces do not. |
| **Forking** (a new runspace seeded from a live one) | No native API. Possible by building an `InitialSessionState` from the live session: global variables (values by reference), functions (by definition), aliases, modules (by path), then drives and location. About 400 ms in a bare session. It is a snapshot: it diverges immediately afterwards. |
| `Start-ThreadJob` (Microsoft.PowerShell.ThreadJob 2.2.0) | A **process-wide queue**, `-ThrottleLimit` (2 → 2 running, 6 `NotStarted`). Each job gets a **new runspace and thread** (about 20 ms each when warm; the first takes ~390 ms because the module loads). Jobs are `Job2`s: visible in `Get-Job`, with `Receive-Job`, `Wait-Job`, `Stop-Job`, and their `Progress` records kept on the job. Has `-InitializationScript`, `-StreamingHost`. |
| `RunspacePool` | Reuses runspaces (8 tasks on a 1–4 pool used 4 runspaces); global state persists between uses of the same runspace. |
| `ForEach-Object -Parallel` | A pool that reuses runspaces (`-UseNewRunspace` turns that off); `-AsJob`. |
| Custom jobs | A cmdlet can add its own `Job2` to the session's repository (`PSCmdlet.JobRepository.Add`), so work that does not use `Start-ThreadJob` can still appear in `Get-Job`. |

### Proposed shape (to be confirmed by the first slice)

- **Operations are thread jobs.** The command letters and keys bound to
  cmdlets start `Start-ThreadJob`, so every operation is a real PowerShell
  job: `Get-Job` lists it, `Stop-Job` cancels it, `Receive-Job` returns its
  objects, and its `Progress` stream feeds the status line and OSC 9;4. The
  throttle is ThreadJob's own process-wide one, shared with the user's own
  thread jobs.
- **Each job is seeded with the shared state**: the drives it needs
  (mirrored, as `DriveSpec` does today), `$Tagged` by reference, and the
  location (ThreadJob copies `$PWD`).
- **Reads stay in the global space** (`ProviderSpace.Global`, one
  runspace, decided by the user over a `RunspacePool`): tree and item-list
  reads are many small calls, where 20 ms of new runspace per thread job
  would dominate. It is also where the shared state lives (mirrored
  drives, `$Tagged`).
- **The user's own functions and script blocks** (a key bound to a
  function in their profile) are not in any background runspace. Open:
  run those in the foreground (prompt focus), or fork per command (~400 ms),
  or ship the function's definition text into the job.
### Live views: the UI follows changes, no manual reload (design, 2026-10-15)

User: a large copy runs in a job while the user looks at the folder it is
changing. ZTW needs a manual re-log there; "we can do better, we can watch
the file system or a pull model". The model is **one global space plus
thread jobs**: the global space holds the shared state (mirrored drives,
`$Tagged`) and does the reads; operations run as thread jobs.

Three change sources, merged into one stream of "container X changed"
(or "item Y added/removed"), from the most precise to the most general:

1. **Our own jobs report what they touch (push, every provider).** The
   operation cmdlets run with `-PassThru`, and their output stream is the
   change feed: verified, `Copy-Item -Recurse -PassThru` in a thread job
   emits each item as it is copied (the first after 42 ms), not at the end.
   `Copy-Item`, `Move-Item`, `Rename-Item`, `New-Item` support `-PassThru`;
   `Remove-Item` does not, so its inputs (known up front) are applied as
   the job's progress advances and confirmed when it ends. The UI subscribes
   to `job.Output.DataAdded`; it never calls `Receive-Job`, so the user's
   own `Receive-Job` still sees everything.
2. **Watching (push, FileSystem only).** A `FileSystemWatcher` on the
   containers the UI shows (logged and visible), which works on Windows,
   Linux (inotify) and macOS, and over SSH since it runs on the remote side.
   This catches changes made outside PwrZTree (another program, a build,
   the user's own `Copy-Item` at the prompt). Watching is not something a
   provider cmdlet does, so it does not break rule 2; it is a FileSystem
   feature that other providers lack. Its overflow event (too many changes)
   falls back to a re-read. Network shares may not deliver events: the
   pull model covers them.
3. **Pulling (every provider).** Re-read what is on screen (the current
   container's items, the visible expanded tree nodes) when a job touching
   it ends, when the window regains focus, and on an idle timer with
   backoff. Only visible containers, compared by name plus a cheap
   signature (`LastWriteTime`, `Length` where the provider has them). Covers
   Registry, Env:, Variable:, third-party providers and unreliable watches.
   A provider plug-in may supply its own change source instead.

Applying changes:
- Events arrive on any thread; they are **coalesced per container** and
  posted to the UI thread at a bounded rate (a few times a second during a
  large copy, not once per file). The re-read runs in the global space.
- The model **merges in place**, matched by path (as `TreeModel` re-logging
  already does): subtrees, expansion and tags (`$Tagged`, keyed by
  `PSPath`) survive. The cursor stays on its item; if that item went away,
  it moves to the nearest neighbour, and `$PWD` follows (rule 4).
- **Show that a container is being changed.** A tree row or item-list
  header whose container is the target or source of a running job carries
  that job's indicator (the same state colours as the jobs strip), so the
  user sees *why* the list is moving. Newly arrived items may be marked
  briefly.
- Statistics (counts, bytes) update with the merges.

Open:
- **Job lists are per runspace** (verified): a thread job started inside
  the global space is not in the user's `Get-Job` (not by name, Id or
  InstanceId). There is no `Get-ThreadJob`; thread jobs are listed by
  `Get-Job` (`PSJobTypeName` = `ThreadJob`). **Resolved:** start jobs in
  the global space and add each job object to the user's repository
  (`$PSCmdlet.JobRepository.Add`, from a cmdlet running in the user's
  runspace); verified that `Get-Job` then shows it and `Receive-Job`
  returns its output.
- Watcher limits (Linux `max_user_watches`) when many containers are
  logged: watch only visible ones, or each logged root recursively.
### Jobs in the UI: indicators, maximise, drill in (requirement, 2026-10-15)

User: "we need a nice way to have indications of running jobs, and a way
to maximize a job and drill into it". Since background work is PowerShell
jobs, the UI shows **the session's jobs** (`Get-Job`): PwrZTree's own and
the user's (`Start-ThreadJob`, `Start-Job`, `-AsJob`), the same list.

- **Indicators, always visible.** A compact jobs strip (in the statistics
  panel or on a status line) shows the running count and, per job, name,
  state, percent from its latest progress record, and elapsed time. It
  updates live from job events (`StateChanged`, `Progress.DataAdded`),
  posted to the UI thread, never by polling the user's runspace. Finished
  jobs stay listed with their **result colour** (green done, orange
  finished with warnings or errors in a non-terminating way, red failed or
  stopped), using the same red/orange/green as OSC 9;4, until acknowledged
  or removed.
- **Tied to the console's progress indication.** Jobs are the single source
  of the OSC 9;4 indicator (see "Progress and result colours"): the tab and
  taskbar show the aggregate of all running jobs, so background work is
  visible even while the user is in another window.
  - running: state `1` at the average percent of the jobs that report one;
    `3` (indeterminate) when none does;
  - any job failed or stopped: `2` (red), kept until acknowledged;
  - any finished with errors or warnings: `4` (orange), kept likewise;
  - all succeeded: green (`1;100`), then cleared (`0`).
  The jobs strip uses the same states and colours, so the console's
  indicator and PwrZTree's always agree. A job that is maximised drives
  the indicator alone while it is maximised.
- **Maximise a job.** Selecting a job and maximising it gives it the
  output region (or the whole UI area), like maximising the output pane:
  its progress records as bars, and its output as it arrives. Restore
  returns to the browsing layout; the job keeps running either way.
- **Drill in.** A job opens to its streams, each its own view:
  output objects, errors (`ErrorRecord`s with their details), warnings,
  verbose, debug, information, progress, and child jobs (a parent job
  drills into its children). Output objects can go straight to the
  pipeline or to `$Tagged`, like items in the item list.
- **Act on it** with the job cmdlets themselves: stop (`Stop-Job`),
  wait, receive (`Receive-Job`, keeping or not), remove (`Remove-Job`).
  Keys are rebindable like every other.
- Reading a job's streams must not consume them: use the job's collections
  (`$job.Output`, `.Error`, `.Progress`), not `Receive-Job`, so the user
  can still `Receive-Job` at the prompt.
- Open: where the strip lives in the ZTW layout, and whether a finished
  job's output is kept after `Remove-Job`.
### Operations as thread jobs, live tree (built 2026-10-16)

The first slice of "Background work" and "Live views":

| Class | Does |
|---|---|
| `Operations` | `CopyAsync` / `MoveAsync` / `RemoveAsync`: the real cmdlet (`Copy-Item -Recurse -PassThru`, `Move-Item -PassThru`, `Remove-Item -Recurse`) as a thread job. Called on the UI thread: snapshots drives and touched containers, starts the job off-thread, registers it, hands it to `LiveTree`. |
| `ThreadJobs` | `StartAsync` runs `Start-ThreadJob` in the `ProviderSpace`; the job's script first re-creates the drives it needs (`DriveSpec` + the mirror script), then runs the work with its arguments by position. `Register` adds the job to the user's `Get-Job`. |
| `LiveTree` | Follows a job: each output item's `PSParentPath` is a changed container (as it happens); containers changed without output (delete/move sources) are refreshed when the job ends. Coalesced per container (250 ms), posted to the UI thread, applied with `TreeModel.RefreshAsync` to logged nodes matched by `PSPath` (case-insensitive on Windows). Reads the job's collections, never `Receive-Job`. |
| `ChangeCoalescer` | Thread-safe batching on a `TimeProvider` timer: the first change waits one interval, then one delivery; `Flush` delivers at once. |
| `TreeModel.RefreshAsync` (Widgets) | Re-reads a logged node; leaves unlogged ones alone; a refresh asked for during a load runs once more after it (shared by further requests), so changes made during the read are not lost. |

Verified by tests against a real engine: the job is a `ThreadJob` in the
user's `Get-Job`, `Receive-Job` still returns all 7 copied items, a copied
folder appears in the tree **while the job is still running**, delete and
move update the tree, and a job on a user-created PSDrive gets that drive.

Gotchas found:
- **`Start-ThreadJob` is not in the Microsoft.PowerShell.SDK package, and
  not on NuGet.** In a real pwsh it autoloads from `$PSHOME/Modules`. The
  tests (`tests/PwrZTree.Tests/InstalledPwsh.cs`, a module initializer) have
  the installed pwsh copy the module into the test output and put that copy
  first on `PSModulePath`; CI runners have pwsh.
- **A Store-installed pwsh lives under `WindowsApps`**, whose assemblies
  only the packaged app may load: from the test host, loading
  `Microsoft.PowerShell.ThreadJob.dll` there failed with "Access is denied".
  pwsh itself can copy them.
- **`pwsh -Command <text> <arg>` joins the extra arguments into the command
  text**: `$args[0]` is not the argument. Embed values in the command.
- **`$PSCmdlet` is null** when a `[CmdletBinding()]` script block is run
  through `InvokeCommand.InvokeScript`; call it with `&` from a plain block.
- **The space now throws on any error record.** A script-terminating error
  (here: the module failing to load) used to come back as an empty result,
  which `Single()` then reported as "Sequence contains no elements": a
  silent failure. `ProviderSpace` raises the first `ErrorRecord` as a
  `RuntimeException`.

**Marks (built 2026-10-16).** `TreeModel.Marks` (`TreeMarks`, keyed by node
path so they survive re-logging) holds each node's `TreeMark`
(`Attention`: `Changed` < `Busy` < `Error`, plus a progress for busy).
`TreeView` draws them: every segment on the path from the root to a mark is
heavy, coloured by the most severe mark beyond it (`TreeViewColors.Changed`
bright white, `Busy` bright yellow, `Error` bright red; the dark scheme's
tree text is cyan, so busy is not cyan; `Classic` uses cyan for busy); junctions pick the light/heavy variant
per arm (`┠ ┡ ┢ ┣ ┗ ┖ ┕ ...`); the node's badge sits in the last column
(`∆`, `!`, braille spinner by `TreeView.Frame`, or eighths for a percent);
a node being read has a dashed run (`├┄┄`). Glyphs are data
(`TreeGlyphs.Default`, `TreeGlyphs.Ascii`). `LiveTree` sets them: busy on
the containers a job works on (destination, move/delete sources, and every
container its output lands in), with the job's latest percent; when the job
ends, `Changed`, or `Error` if it failed or wrote errors; `Seen(node)`
clears changed and error (the host calls it when the cursor visits).
`IsBusy` tells the host to keep advancing `Frame`.

Verified through wmux (with the demo's former sandbox keys, removed when
session mode moved into the module; copy, move and delete come back as ZTW
commands with their prompts): mid-copy the new folder appears under `dst`
with the cyan path and the percent badge, then `∆` when done; visiting a
node clears its mark; delete removes the folder; `Get-Job` lists both jobs.

Try it: `pwsh -File tools\Show-LiveTree.ps1` (after `dotnet build`): a
throwaway sandbox mounted as `Demo:`, then `SessionMode.Run` there.

Not built yet: the jobs strip and OSC 9;4, job errors shown in detail,
the host loop (spinner timer, `Seen` on cursor moves), watchers and
pulling, `$Tagged` in jobs.
## The UI thread (design rule, 2026-10-14)

One real thread owns the element tree: only it changes elements, moves
focus, dispatches input or renders. `UiThread` (in Widgets):

- `CheckAccess()` / `VerifyAccess()`. `Screen` and `Element` call
  `VerifyAccess` on mutation (Add, Remove, IsVisible), dispatch, focus and
  render, so a wrong-thread call fails loudly instead of corrupting the tree.
- `Post(action)` and `InvokeAsync(...)` from any thread. The input reader,
  asynchronous model loads and timers post to it. Input bridge:
  `ReadInputAsync` → `ui.Post(() => screen.Dispatch(e))`.
- `Run()` pumps on the creating thread, with its own
  `SynchronizationContext`, so `await` on the UI thread resumes on it.
  `Idle` fires once after each batch of work: render there, so many events
  produce one frame. An exception in posted work ends `Run` and is rethrown.
- The UI thread is pwsh's pipeline thread, for the short calls into the
  user's runspace (`SetLocation`, `ItemFor`, `DriveSpec.Of`, list views,
  folder prompts). Real thread identity is right here, unlike transaction
  nesting, which follows logical flow (AsyncLocal).

### The UI thread never runs commands (design rule, 2026-10-17)

User: `while ($true) { sleep 1; echo "Hola" }` at the eXecute prompt froze
the UI ("we cannot ever block this thread"), and "the execute command must
use a threadjob or something like that that allows it to have access to
`"; on the options, chose **one console runspace**; and "are we
using co routines and awaitable code in C#, (very important)".

- **Three threads.** The **input thread** reads and parses (and does what
  cannot wait: feeding PSReadLine, interrupting a read, Ctrl-C). The **UI
  thread** dispatches and renders, and never runs user code or waits for
  anything that does. A **console thread** (`ConsoleSpace`, module) runs
  commands: eXecute's lines, `E`'s `ef`, the profile.
- **`ConsoleSpace`**: a runspace on its own thread, created on first `x` or
  `E` and kept, like a terminal tab: the user's `System.Management.Automation.Internal.Host.InternalHost` (profiles and
  prompts that read it work), location, `C:\Users\oscar\OneDrive\Documents\PowerShell\Microsoft.PowerShell_profile.ps1` and profiles (as the
  console host loads them; `-NoConsoleProfile`, or a pwsh started
  `-NoProfile`, skips them), and ` (`TagSet.ShareWith`, the same
  object). Work runs inside one long pipeline (`Pump`), so it can use
  `InvokeScript`, `PowerShell.Create(RunspaceMode.CurrentRunspace)` and
  PSReadLine; `InvokeAsync` returns a task. Its own state (variables, `cd`)
  stays in it; `X:\source\HomeOps\PwrZTree` goes to the tree and the user's session after each
  command.
- **Coroutines, not blocking.** eXecute and `E` are `async Task` methods on
  the UI thread: they `await consoleSpace.InvokeAsync(...)` for reading a
  line and running it, and resume on the UI thread (`UiThread`'s
  `SynchronizationContext`). The UI thread never calls `.Wait()` or
  `.Result`. Only code already inside a running command blocks, on the
  console thread: `PaneSession.Run` waits for its program
  (`RunAside`), and a fast writer waits for the UI every 64 writes, so
  the queue stays short. The console thread may wait for the UI; the UI
  never waits for it.
- **PSReadLine reads on the console thread** (`[runspace]::DefaultRunspace`,
  not `System.Management.Automation.Internal.Host.InternalHost.Runspace`, which is the user's) while frames keep coming:
  `PromptInput.OutputLock` is held by every call PSReadLine makes to its
  console but reading keys, and by the prompt's own write; a frame drawn
  while it reads takes the lock and puts the cursor back where PSReadLine
  left it.
- **Ctrl-C is a key while PwrZTree reads input** (`Console.TreatControlCAsInput`
  in `ConsoleTerminalInput`). As a signal, pwsh's console host stopped the
  pipeline the UI runs in, not the command in the console runspace (seen:
  the command kept running, the UI stalled).
- Verified through wmux: during the Hola loop the tree moved and loaded
  files; Ctrl-C stopped it; `cd` moved the tree; ` = ...` in the
  console was the user's ` after quitting; `cmd` and vim ran in
  panes; a line typed while a job animated the tree stayed intact; a click
  interrupted a half-typed line and `x` resumed it.

### No item I/O on the UI thread (design rule, 2026-10-30)

User: "I still see the UI hanging while trying to do an i/o operation,
specially in a OneDrive drive. ALL I/O operation on an item must always
happen offthread"; "even getting a file length could take forever, as the
file needs to download. Our ring thing is our friend."
- **Anything that reads an item or a drive runs off the UI thread**, and
  what waits for it shows a `BusyRing` (or "…" in a menu). That includes
  what looks cheap: a property a format view evaluates (`VersionInfo`
  opens the file, so on a OneDrive placeholder it downloads it), a link's
  target, a drive's free space (a disconnected share answers late or
  never), `Test-Path`, `Get-Command` (it scans `PSModulePath`), and reading
  configuration (the user's level is under Documents, on OneDrive).
- Only what `Get-ChildItem` already filled in may be read on the UI thread
  (the entry's name, length, dates, attributes, as the list shows them).
- **Audit, 2026-10-30; everything it found is moved** (user: "move all of
  them, and use a small pool for reads"):
  - the Info panel's item and free space (`InfoSections`: a profile space,
    the ring on the item's line, only the latest item waiting);
  - choosing a viewer (`ViewerForAsync`, for the preview and V) and the
    language associations (`CatalogAsync`), in the viewer space;
  - opening a file for the viewer; L's free space per drive ("…" until read);
  - the prompts' history (`ZtwHistoryStore`: loaded when the prompt opens,
    Up finds it once read; changed in memory, written by one writer in
    order; seeding from ZTreeWin's file through the pool). F4 in the history
    window shows the lists as loaded when the prompt opened;
  - `Theme.psd1`, `Settings.psd1` and `Menu.psd1` in a configuration space
    (`ConfigSpace`: `$PROFILE` set, no profile loaded, so it opens at
    once). **The first frames have the built-in theme** until the files
    are read;
  - what a job changes (`Operations.BusyAsync`, in the pool, every drive
    it touches mirrored: `ProviderSpace.InvokeOnDrivesAsync`); Graft's
    destination (`GraftCheck.DestinationAsync`);
  - Delete's and Prune's link checks, and Alt+A's (`ItemLinks`);
  - Tab at a prompt (`TypedPath.CompleteAsync`, in the profile space at
    the user's `$PWD`, its drive mirrored; `PromptBar.Complete` is a task,
    a ring turns on the keys row, an answer for a changed line is dropped);
  - a logged drive's root object (`ProviderTreeSource.UnreadItemFor`, then
    `ReadDataAsync` and `TreeModel.Describe`);
  - the clipboard command (`FileClipboard.PutAsync` on a pool thread).
- **What stays on the UI thread, and why:**
  - `LocationSync`'s `SetLocation`: it is the user's runspace, which only
    its pipeline thread may touch (rule 4); it reads only the folder's own
    metadata;
  - Mount (V on a database) makes a drive in the user's session, and the
    provider opens the file there: the file is read off the UI thread
    first (`ItemContent.WarmAsync`; a OneDrive placeholder downloads then),
    so the mount touches only a local file.

### Threads (2026-10-30)

User: "are we using a thread pool? if so, how big is it?" At rest about
eight threads:
- the UI thread (pwsh's pipeline thread) and the input thread (two with the
  Windows console takeover);
- **the read pool** (`ProviderSpace`, `DefaultSize` 4): every tree and item
  list read, viewer content, operations' look-ups; a runspace (lane) each,
  on its own thread, opened when a read finds none free, each with its own
  mirrored drives;
- profile spaces (the user's profiles loaded): folder prompts, the Info
  panel, viewer choice and Tab completion; and the configuration space;
- one per eXecute console, and per open viewer (records or pictures);
- operations are PowerShell thread jobs (ThreadJob's own process-wide
  throttle; PwrZTree sets none); short tasks use .NET's thread pool.

### One console per drive (decided 2026-10-17)

User: "what if there are multiple executes from different PSDrives? Will
all of them share the same space?", then chose a console per drive.

- **Each logged drive has its own consoles** (`DriveConsole` in the demo:
  a `ConsoleSpace`, and its window once `x` opened it), like terminal tabs:
  a build on `C:` and a command on `HKCU:` run side by side, each with its
  own variables and location. `$Tagged` is one set for all of them.
- `x`: the drive's console last used (a new one the first time). Alt+X
  (was `X`, now the spell search's):
  another console on the same drive (`eXecute C: 2`). `E`: a console of
  the drive with nothing running, else a new one, so an edit never waits
  behind a build.
- **One console window shows at a time**; the others step aside to the
  taskbar, still running (`Desktop.Restored`, however a window comes back).
  Two were tried tiled: they squeezed the Directory window out.
- **One prompt reads at a time** (one keyboard; PSReadLine is one object per
  process): a read waits for the previous one to unwind (`lastRead`). While
  a command runs, the keyboard goes back to the tree, so `x` on another
  drive opens that drive's console; Ctrl-C stops the command of the console
  in view (`current`: the one `x` or the taskbar brought back).
- **Drives are mirrored into a console** before its prompt or `ef` runs
  (`ConsoleSpace.Mirror`, `ProviderSpace`'s script): a drive made with
  `New-PSDrive` after the console started was missing ("Cannot find drive").
- Session scopes: a frame may reopen the scroll region while a command
  runs, after the hidden cursor; `EnterPrompt` closes the region first.
- **`PromptInput` is installed once, on the UI thread.** Two consoles
  loading their profiles together each installed one from their own thread;
  the second wrapped the first, and PSReadLine read from a queue nothing fed.
- A prompt opening in one console while another's reads interrupts that read
  right before its own (not when `x` is pressed: the other may still be
  loading), and clears and feeds the key queue only after it has unwound.
- `-Execute -Run 'line1', 'line2'` types each line into a console of its own
  (for screenshots without sending keys to the desktop).
## Layers: terminal writes stay separate from the UI (design rule, 2026-10-14)

`ShojiTty.Terminal` is the low-level write component: transactions, scopes,
the terminal model, the `Vt` layer, `Surface`/`Canvas` and the diff
`SurfaceRenderer`. It knows nothing of elements, focus, controllers, the UI
thread or PowerShell, and must stay usable on its own (its own NuGet
package).

`ShojiTty.Controls` is the UI component. It depends on Terminal only
through its value types (`Rect`, `KeyInput`, `MouseInput`, `Style`) and by
drawing into a `Canvas`. Widgets never writes to the terminal: no
`BeginWrite`, no escape sequences. Getting a frame onto the screen
(`SurfaceRenderer` + a transaction) is the host's job (the module's session
loop, on `UiThread.Idle`). The dependency goes one way only, Widgets →
Terminal, and tests enforce both directions.

## ShojiTty: the UI framework (named 2026-10-28)

User: "an awesome name for the UI framework"; "a combo between Shoji and
Teletype as under the hood, all this framework does is input and output
via a teletype"; then `ShojiTty.Widgets` → `ShojiTty.Controls`. Shoji are
paper panels in wooden frames: cells, panes, frames. Free on NuGet and
GitHub when chosen.

| Was | Now | Holds |
|---|---|---|
| `PwrZTree.Terminal` | `ShojiTty.Terminal` | transactions, scopes, VT, surface, renderer, input parsing |
| `PwrZTree.Widgets` | `ShojiTty.Controls` | elements, focus, commands, themes, windows, generic controls, `TerminalPane` |
| `PwrZTree.Hosting` | `ShojiTty.Hosting` | `Application`, `PaneSession` |
| `PwrZTree.Pty` | `ShojiTty.Pty` | pseudo consoles, `ConsoleTakeover` |

PwrZTree's own assemblies keep their names: the module (`PwrZTree`) and
its controls (`PwrZTree.Controls`), both on ShojiTty. **In this file,
"Widgets" means `ShojiTty.Controls`** and "the Terminal layer" means
`ShojiTty.Terminal`; older sections keep those words. Inside namespace
`PwrZTree`, qualified names start with `ShojiTty.` (`ShojiTty.Terminal.Terminal`):
`Terminal.Terminal` no longer finds the namespace. CHANGELOG.md keeps the
old names in its history.

## The Application: a reusable host (built 2026-10-28)

User: a console task manager is to come, "its own little C# app", so the
console UI framework must stand apart from PwrZTree; "we need to setup a
re-usable Application class". **`ShojiTty.Hosting`** (net8.0 + net10.0,
Terminal + Widgets, no PowerShell) holds it, since Widgets never writes
to the terminal.
- **`Application`** owns the `Terminal`, the `UiThread` (the thread that
  makes it and calls `Run`), the `Screen`, the surface and the renderer.
  `Run` takes the screen (frames held, the alternate screen, the cursor
  hidden, the mouse reported), asks the terminal what it can do
  (`Capabilities`, before the input thread reads), starts the input thread,
  polls the window's size (rule 3), and runs the UI until `Exit` or until the
  terminal goes away. `Dispose` gives the screen back.
- **A frame on idle:** `Rendering` (the elements take the models' state),
  layout, `Arranged`, the screen drawn and only changed cells sent (around
  `PresentScope`, for a lock shared with another writer), `Rendered`; then one
  write. Too small a window (`MinimumSize`) says how big it must be. The
  picture-removed repaint is the host's.
- **Input:** `InputHandler` sees each event on the input thread (feeding a
  prompt, stopping a command); otherwise, and for what it leaves,
  `Dispatch` posts it to the screen.
- **Resize:** `Resized` (the terminal, screen and surface have the new size),
  then `Repaint` (`Repainting`, the screen erased and drawn whole,
  `Repainted`), and once more when the size has held.
- **`CursorVisible`** shows the cursor for a prompt without turning the mouse
  off and on (the terminal forgets a held drag), keeping the session scopes
  in order.
- **No real console, no start** (user: "Application does not even start if it
  does not have a real console"): with the process's console as its
  terminal, a redirected output or input fails the constructor with the
  reason (`MissingConsole`). Given streams (the takeover, tests) need none.
- `ApplicationOptions.Name` defaults to the program's own (its entry
  assembly, else its process), not a placeholder (user).
- **`SessionMode` runs on it**: its own parts are the takeover's streams and
  size, `HandleInputAsync`, `ComposeFrame` (Rendering), the pictures'
  feeds (Arranged), a reading prompt's lock and cursor (`PromptFrame`), the
  console's scroll region and panes (Resized, Repainted).
- Tests: `tests/ShojiTty.Hosting.Tests` (a recorded output, typed input,
  a settable window size).
- **Hosting programs and composed apps: `PaneSession` is the framework's**
  (moved from the module, 2026-10-28; user: "not only it can host a
  generic console app, but users could build composed apps using the
  framework itself"). It runs a console program in a `TerminalPane` on a
  pseudo console (`Run`), or shows a console that already exists (`Host`),
  and is made with the `Application` (`new PaneSession(app, controller)`:
  the pane is redrawn when the application repaints). An app built on the
  framework is itself a console program, so apps host apps. Tested with a
  real program (`cmd`/`sh`) through an `Application`.
- **The chrome around a hosted app is the app's choice** (user: "users of
  the framework need options to customize the chrome around the app"):
  `TerminalPane.Chrome` is a `PaneChrome`: `Frame` (a `FrameChrome`:
  `Glyphs` Light, Rounded, DoubleLine, Heavy, Ascii; `Labels` Title, Focus,
  Progress), `TitleBar` (a console's full-width interior), `None` (inside a
  `Window`, whose title bar and lights are the chrome, or full screen), or a
  class of the app's own (`InteriorOf`, `Render`, `RenderMinimised`, with
  `DrawLabels`/`DrawTitle` to reuse). It replaced `IsTitleBarOnly` and the
  pane's `IsFullScreen`.
- Still to do before it is a framework of its own: the `PwrZTree.*` names.

## PwrZTree's controls: their own assembly (2026-10-28)

User: "move PwrZTree's own widgets out of Widgets into another PwrZTree
specific assembly". **`PwrZTree.Controls`** (net8.0 + net10.0, namespace
`PwrZTree.Controls`, on Widgets and Terminal, no PowerShell) holds what is
ZTreeWin's: the tree (`Tree/`: `TreeModel`, `TreeView`, `TreeController`,
`TreeMarks`), the item list (`PSItems/`), `InfoPanel`, `CommandMenu`
(`CommandLine`, `HeaderLine`), `PromptBar`, `ConfirmBar`, `HistoryWindow`,
`BrowseWindow`, `MenuTreeWindow`, `WindowFrame`, `PathText`, the viewer
(`Viewer/`) and `ImageView`. Where this file says one of these is "in
Widgets", it is in Controls now.
- **Widgets is the framework**: elements, the screen, input dispatch,
  focus, navigation, `UiThread`, `UiTimer`, `RoutedCommand` (its label
  parsing is `RoutedCommand.LabelRuns`), themes, windows, the taskbar,
  `SplitContainer`, `Grid`, `ContextMenu`, `LineEditor`, `TerminalPane`,
  `BusyRing`, `ProgressBar`.
- `LayeringTests`: Widgets never depends on Controls; neither writes to
  the terminal.
- Tests: `tests/PwrZTree.Controls.Tests`.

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

## Hosts and pseudo consoles (answered 2026-10-16)

User asked whether PwrZTree should have its own `Write-Host`, its own
`$Host`, or its own pseudo console for child processes.

- **No `Write-Host` replacement.** It writes to the information stream,
  which `6>&1` already captures; a replacement would be a visible
  redefinition in the user's session and would still miss `[Console]::Write`
  and native programs.
- **No `$Host` of our own in the user's runspace.** A runspace's host is
  fixed when it is created; the user's is pwsh's console host, which
  PSReadLine and prompts rely on.
- **Yes, later: a PwrZTree `PSHost` for the runspaces PwrZTree owns** (the
  global space, thread jobs via `Start-ThreadJob -StreamingHost`): job
  `Write-Host`, progress, warnings live for the jobs strip, and `Read-Host`
  or credential prompts from background work surfaced in the UI instead of
  hanging unseen.
- **A pseudo console (ConPTY / openpty) for child processes:** superseded
  on 2026-10-16 by the terminal pane below. The original reasoning: For
  prompt decorations it adds nothing (children's output is already
  redirected; a Unix pty draws nothing, and ConPTY's widths are conhost's,
  not the user's terminal's). For running commands it would make PwrZTree a
  small multiplexer (no lend/verify/repair), but pwsh itself launches
  native commands with the inherited console, it needs a full terminal
  emulator, and native calls beyond the one-native-call rule. Possible later
  as an explicit "run in a pane" command where PwrZTree starts the process.

## Terminal pane: programs running inside a control (requirement, 2026-10-16)

User: "a console mode terminal emulator control so we can launch vim.exe
inside a control when editing a file". Then: "This is a simple control, all
we need to do is a proxy to the real console". And: a key combo to move
focus away or minimise it, which "must not conflict with agents like
Claude Code". This is the "run in a pane" case foreseen above. **Status: a proof of concept is built** (next section).

### A proxy, not an emulator: it only translates the viewport

User (2026-10-16): "our control only needs to deal with cursor position
and view port, just need to translate every thing from the app view port
to the context of the real console".

The real terminal (Windows Terminal, or whatever is at the other end of
SSH) already emulates VT perfectly. PwrZTree does not emulate it again:
- no cell grid of the child's screen;
- no copy of the child's output into the `Surface`;
- no interpretation of what the child draws.

**The child's viewport is the pane.** The child believes it owns a
`cols × rows` screen at (1,1). The proxy's one job is to **map that
viewport onto the pane's rectangle on the real console**:
- **positions**, in both directions: the child's coordinates plus the
  pane's offset on the way out; reports coming back (cursor position,
  mouse) minus the offset;
- **the viewport's extent**: whatever means "the whole screen" to the
  child means "the pane" on the real console.

Everything else passes through unchanged: text, colours, SGR, cursor shape
and visibility, hyperlinks, OSC 52.

| From the child's viewport | Onto the real console |
|---|---|
| cursor positions (CUP, HVP, VPA, CHA, home) | + the pane's offset |
| scrolling, line wrap | the terminal's margins are set to the pane while the output is written (DECSTBM, DECLRMM + DECSLRM, origin mode `?6h`), so the terminal scrolls and wraps the pane itself |
| "the whole screen / line" (ED, EL, which ignore left/right margins) | the same erase limited to the pane |
| switching screens (`?1049`) | the pane is the child's alternate screen too: cleared on entry, redrawn on exit |
| cursor position reports (CPR), mouse reports | − the pane's offset (mouse only if the child turned mouse reporting on) |
| size queries | the pane's size (also the pseudo console's size) |

**Nothing is drawn outside the pane's borders** (user, 2026-10-16). It
follows from the mapping, since every position and every extent is the
pane's. For terminals without left/right margins (checked once with DECRQM
`?69`, and said once, per "Degraded features say so"), text is clipped at
the right border by tracking the column with `TextCells`.
So the pane writes **foreign cells**, the same mechanism as prompt
decorations ("Text width": `WriteForeign`, cells marked unknown to the diff
renderer), inside PwrZTree's own transactions, so UI frames and child
output never interleave.

Consequences, accepted for simplicity:
- PwrZTree does not know what is in the pane. To show it again
  (after restore, a resize, or a menu drawn over it), it **asks the child
  to redraw** by resizing its pseudo console. ConPTY and vim both repaint
  on a resize.
- While anything covers the pane (a context menu, a dialog), the child's
  output is held back. It is written, or a redraw is asked for, when the
  pane is uncovered.
- No scrollback of the child inside PwrZTree. The program itself (vim,
  less) has its own.

| Part | Layer | Does |
|---|---|---|
| `PseudoConsole` | **`ShojiTty.Pty`**, our own portable library (below) | runs a process on a pseudo console: bytes in and out, resize, exit code, kill |
| `PaneProxy` | Terminal (`Vt`) | the tokenizer and the rewriting above, given the pane's rectangle |
| `TerminalPane` | Widgets | the element: frame, title, focus, minimised strip; keys while focused are encoded to VT (`Vt`) and written to the child |

### `ShojiTty.Pty`: a portable pseudo console library in C# (decided 2026-10-16)

User: "We need a portable library in C#". Like `ShojiTty.Terminal`:
- its own assembly (net8.0 + net10.0) and, later, its own NuGet package;
- independent of PwrZTree and PowerShell.

**Portable** means one assembly, pure C#, on Windows, Linux and macOS
(x64 and arm64):
- **no native binaries shipped**: no C shim, no `conpty.dll`, no
  `runtimes/` folder;
- only `[LibraryImport]` calls into what the OS already has (kernel32,
  libc), with `[SupportedOSPlatform]` and CA1416, as in the core. This
  rules out Porta.Pty (native shim, bundled ConPTY) and MiniPty as
  dependencies; they remain references.

| Platform | How |
|---|---|
| Windows 10 1809+ | `CreatePipe` ×2, `CreatePseudoConsole`, `CreateProcessW` with `PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE` (`STARTUPINFOEXW`), `ResizePseudoConsole`, `ClosePseudoConsole`. The inbox ConPTY; Windows Terminal's newer `conpty.dll` is used only if the host already has one, never shipped. |
| Linux, macOS | `posix_openpt` + `grantpt` + `unlockpt` + `ptsname` (all in libc on both). **No `fork()` from .NET**: forking a managed process and running anything before `exec` is unsafe, which is why other libraries ship a C shim. Instead, **`posix_spawn`** with `POSIX_SPAWN_SETSID` (glibc 2.26+, macOS) and file actions that open the pty's secondary side as fds 0, 1 and 2. A session leader opening a terminal acquires it as its controlling terminal. Resize: `ioctl(TIOCSWINSZ)`; the child gets `SIGWINCH`. Exit: `waitpid`. |

API sketch:
```csharp
using var pty = PseudoConsole.Start(new PtyStartInfo("vim", ["README.md"])
    { Columns = 60, Rows = 20, WorkingDirectory = dir, Environment = env });
await pty.Output.ReadAsync(buffer);   // the child's VT output (a Stream)
await pty.Input.WriteAsync(keys);     // keys, already VT-encoded
pty.Resize(80, 24);
int code = await pty.WaitForExitAsync();
pty.Kill();
```

To verify, on all three CI runners (the test starts `sh`/`cmd`, writes,
reads, resizes, and checks the exit code):
- that the child really has a controlling terminal: `tty` prints the pty,
  Ctrl-C reaches it as `SIGINT`, and `stty size` follows a resize;
- the open-acquires-ctty rule on macOS (BSD may need `TIOCSCTTY`, which
  cannot be issued from a `posix_spawn` file action; if it is needed,
  measure the alternatives before deciding);
- Windows: ConPTY's first-frame behaviour (it clears and repaints).

### Focus: in, out, minimise (rebindable, like every key)

While the pane is focused, **every key goes to the child**: vim needs
Esc, Ctrl-letters, Tab and function keys. Another agent may also run in
the pane: Claude Code, Codex, Gemini CLI. So leaving takes a prefix key
that none of them use, and that survives SSH (rule 3). tmux-style: the
prefix, then a second key:

- `Esc` or `Tab`: focus leaves the pane, and the program keeps running;
- `m`: **minimise** to a one-line strip
  (`▸ vim README.md · running · <prefix> to restore`), so a running
  program is never hidden (rule "Nothing happens silently");
- `z`: maximise or restore;
- `k`: kill, after asking;
- the prefix twice: sends the prefix key itself to the program.

**Default prefix: F12.** Reasons:
- Claude Code binds no function key, and neither Ctrl+] nor Ctrl+\
  (checked against its docs, interactive-mode and keybindings,
  2026-10-16);
- vim binds no function key by default, but uses Ctrl+] (tag jump) and
  Ctrl+\ (Ctrl+\ Ctrl+N);
- F12 crosses every terminal and SSH, and Windows Terminal does not take
  it (F11 is full screen).

Rejected:
- Ctrl+B, Ctrl+A: the prefixes of Claude Code (background), tmux and
  screen;
- Ctrl+_: Claude Code's undo;
- Ctrl+X: Claude Code's chords;
- Esc, Tab, Shift+Tab: every agent uses them.

Other ways in and out:
- A click outside the pane focuses what was clicked; a click on the pane or
  its strip focuses or restores it.
- `E`dit opens the pane focused.

### Editing with it

- `E` runs `$env:VISUAL` / `$env:EDITOR`, else `vim` / `nvim` / `nano`
  found on `PATH`, on the current file, in a pane that takes the file
  window's place.
- **The program is a job.** It appears in the jobs strip and `Get-Job`, with
  its exit code. A non-zero exit stays red until acknowledged; exit code 0
  closes the pane and returns focus.
- The child starts in `$PWD`, with the session's environment.
- Without a pseudo console, fall back to lending the whole screen
  ("Running commands: lend, verify, repair").

### To verify in the spike

- vim.exe in a 60x20 pane, through ConPTY:
  - which sequences ConPTY actually emits (it re-renders its own buffer):
    the rewrite table may be shorter;
  - redraw on resize, and Esc latency.
- How DECSLRM behaves on a pane that is not full width.

## Terminal pane: proof of concept (built 2026-10-16)

The design is in "Terminal pane" above. In short:
- a program runs on a pseudo console the size of a pane;
- a proxy maps its viewport onto the pane;
- every byte, in both directions, goes through the proxy.

User: "be super general", "control absolutely all output and all input",
"respond to progress indication coming from the output escape
sequences", "we should be able to host ourselves in this control".

| Part | Where | Does |
|---|---|---|
| `PseudoConsole`, `PtyStartInfo` | `src/ShojiTty.Pty` (net8.0 + net10.0, own NuGet later) | Starts a program on a pseudo console; provides `Output`/`Input` streams, `Resize`, `WaitForExitAsync`, `Kill`. Windows: inbox ConPTY (`CreatePseudoConsole` + `PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE`). Unix: `posix_openpt` + `posix_spawnp` with `POSIX_SPAWN_SETSID`, the secondary side opened as fds 0–2; no `fork()` from .NET, no native binaries. Natives in `Windows/NativeMethods.cs` and `Unix/NativeMethods.cs`. |
| `ViewportProxy` | `src/ShojiTty.Terminal/VtViewportProxy.cs` | No screen copy: it tracks only the program's cursor, margins (top/bottom and left/right, DECLRMM), rendition (replayed after the UI draws), saved cursor, character set and modes. |
| demo | `tools/Show-TerminalPane.ps1` | vim (default) in a framed pane, with a list above it. F12 is the prefix: Esc leave, m minimise, z maximise, k kill, F12 send F12. Clicks move focus. The frame shows the program's title and progress. `$env:PWRZTREE_PANE_LOG` logs every input batch and every byte sent to the program. |

What `ViewportProxy` does with the program's output:
- **positions** are rewritten as absolute moves inside the pane;
- **wrapping, carriage returns, tabs and relative moves** are worked out by the proxy;
- **scrolling** is the terminal's own, inside the translated margins (`Begin`/`End` set and reset them around each chunk);
- **erases** become ECH limited to the pane;
- **the alternate screen** is the pane;
- **queries** (CPR, DA1, DA2, size) are answered from the viewport;
- **OSC 0/2** becomes `Title`; **OSC 9;4** becomes `Progress`/`ProgressPercent`, raising `Changed`; **OSC 8 and 52** pass through;
- **anything else** (DCS, unknown modes, win32-input-mode, focus mode) is dropped.

### Every sequence, decided (2026-10-25)

User: "we need to inspect each escape and decide if it passes through or
needs readjustment or nothing"; "basically this is a mini terminal
emulator". The proxy keeps no copy of the screen, but it **parses as a
terminal does** (the DEC/ANSI state machine Windows Terminal and xterm
follow), malformed input included: if it reads one byte differently, its
cursor drifts from the program's and every later row is misplaced.

| What arrives | Decision |
|---|---|
| Printable text | **Pass**, the column tracked with `CellWidth` (wrap at the pane's right edge, pending wrap) |
| C1 controls as UTF-8 (U+0080–U+009F) | **Drop** (not characters; a terminal might take one for CSI) |
| BS, HT, CR, LF/VT/FF | **Translate**: the cursor is moved by the proxy, a line feed at the bottom margin passed on so the terminal scrolls the pane |
| BEL | **Drop**, counted (`Bells`) |
| other C0 | **Drop** |
| A C0 control inside ESC or CSI | **Acts**, and the sequence goes on (as in a terminal; dropping it lost line breaks) |
| ESC 7 / 8, CSI s / u (no DECLRMM) | **Translate**: saved and restored by the proxy |
| ESC D / E / M (IND, NEL, RI) | **Translate** |
| ESC c (RIS) | **Translate**: the proxy's state reset, the pane cleared |
| ESC ( B / 0 / A | **Pass** (G0 character set) |
| Other ESC sequences, ESC followed by a non-ASCII character | **Drop**: the whole character belongs to the escape (Terminal-Icons' text cut with `…` leaves `ESC …`) |
| CUP, HVP, CUU/CUD/CUF/CUB, CNL/CPL, CHA, HPA, VPA | **Translate** to absolute positions in the pane |
| CHT, CBT (`CSI I`, `CSI Z`) | **Translate** (tab stops every 8) |
| REP (`CSI b`) | **Translate**: the last character printed again by the proxy |
| ED, EL | **Translate** to ECH limited to the pane; ED 3 (scrollback) dropped |
| ECH, ICH, DCH | **Pass**, ECH clipped to the pane |
| IL, DL, SU, SD | **Pass** inside the pane's margins |
| DECSTBM, DECSLRM (with DECLRMM) | **Translate** to the pane's rows and columns |
| SGR | **Pass**, and kept so the program's rendition is put back after the UI draws |
| DECSCUSR (`CSI Ps SP q`) | **Translate**: `CursorShape` |
| DECSET/DECRST: 1, 6, 7, 25, 69, mouse (9, 1000, 1002, 1003, 1006), 1004, 2004, 47/1047/1049 | **Translate**: kept by the proxy (keys, origin, wrap, cursor, mouse and focus for input, paste, the pane as the alternate screen) |
| Other modes (win32-input-mode 9001, synchronized output, IRM, LNM...) | **Drop** |
| DSR 5/6, DA1, DA2, `CSI 18 t` | **Answer** from the viewport (`replies`), never passed on |
| A CSI with a non-ASCII character in it (`ESC[…`) | **Drop** up to its final byte |
| Other CSI | **Drop** |
| OSC 0 / 2 | **Translate**: `Title` |
| OSC 8 | **Pass** (the hyperlink is the real terminal's job), reopened after the UI draws |
| OSC 52 | **Pass** (clipboard) |
| OSC 9;4 | **Translate**: `Progress`, `ProgressPercent` |
| An OSC cut short (no BEL/ST before the line end) | **Drop at the line end**, which then acts. Windows Terminal lets it swallow every line after it (seen: `dir` showed one row); dropping it shows the rest |
| Other OSC, DCS, SOS, PM, APC | **Drop** |

Found with a recorded stream (`dir` with Terminal-Icons, its names cut
by PowerShell's table formatter in the middle of their escapes),
replayed directly into Windows Terminal and through the proxy: before,
`ESC …` printed two `�` per row (two columns off).

Input goes through it too (`InputTokens`, `Input`, `Focus`):
- mouse reports are moved into the viewport, or dropped when outside it or not asked for;
- cursor keys follow the program's DECCKM;
- paste brackets and focus reports reach the program only when it asked for them.

Verified:
- **vim:** vim.exe through wmux and in Windows Terminal. Ctrl-F scrolling and `:vsplit` stay inside the frame. The title shows on the frame.
- **Self-hosting:** the demo runs inside its own pane, with vim inside that (`docs/design/terminal-pane-nested.png`).
- **Pty tests:**
  - every platform: output, input, size and resize, exit code, kill, working directory and environment;
  - Unix only: controlling terminal and Ctrl-C → SIGINT.

Gotchas:
- **Draw nothing between `Begin` and `End`.** The pane's margins are set then. A frame redraw from the proxy's `Changed` event, raised mid-output, wrapped into the pane. The host sets a flag and redraws after `End`.
- **ConPTY turns on `?9001h` (win32-input-mode) and `?1004h` (focus) at start.** Passing them on would switch the real terminal's input encoding. The proxy keeps them for the program instead.
- **ConPTY ends its output stream only when the console is closed**, not when the program exits. A disposed `PtyStream` reads as the end of the stream.
- **`cmd /c "set /p X=& echo %X%"` expands `%X%` before `set` runs.** Use `call echo`.
- **The user's vim sources `evim.vim`** (insert mode always on, Esc does nothing). Test with `vim --clean`, and `-n` (no swap file) so a killed run leaves no recovery prompt.
- **macOS forgets a pseudo terminal's size, and drops output not yet
  read, when the last descriptor of its secondary side closes.** Found
  in CI:
  - the size read as `0 0`;
  - a program that exited at once lost its output.

  `UnixPseudoConsole` holds one secondary descriptor of its own, opened
  with `O_NOCTTY`, from before the spawn until the program has exited and
  `FIONREAD` on the main side reads 0. Only then does the main side
  report the end.
- **`ioctl` is variadic.** On macOS arm64 the size pointer is passed after six unused register arguments, so it lands on the stack where the callee reads it.

Not built yet:
- the `TerminalPane` element in Widgets, and the host loop in the module;
- reading a terminal resize (the demo's layout is fixed);
- a non-Windows demo host: the demo reads raw VT through `ReadKey` with VT input mode;
- forwarding the program's progress to the jobs strip and OSC 9;4.

## Item operations: Copy, Move, Rename (built 2026-10-25)

User: "add item operations copy, move and rename, please note that I use
the word item not file, and most ps cmdlets support report of progress,
so design taking this into consideration".

- **Items, not files**: whatever the provider lists, containers included.
  In the file window `C` copies, `M` moves and `R` renames the current
  item; **Ctrl+C copies the tagged items** (`$Tagged`, any folders and
  drives). In the tree `R` renames the folder (not the drive's root); `C`
  and `M` stay ZTW's Compare and Make dir (not built) and say so.
  Ctrl+M cannot be the tagged move: it is Enter on the wire (as Ctrl-I is
  Tab). Ctrl+C stops a console's command only while one runs; otherwise
  it is this command.
- **ZTW's prompt in the command menu's place** (`PromptBar`, Widgets):
  `COPY item: notes.txt` / `to:` / its keys; modal (no key reaches the
  windows). Up/Down are PowerShell's history (`PromptHistory`, rule 5), and
  **Tab is PowerShell's completion** of the line as an argument of the
  cmdlet (`TypedPath.Complete`: `TabExpansion2` on `Copy-Item
  -Destination <line>`), stepped with Tab and Shift+Tab. Rename starts
  with the current name.
- **What is typed is a PowerShell path relative to `$PWD`** (the UI's
  location), on any drive. `TypedPath.Resolve` makes it absolute on the UI
  thread (thread jobs start elsewhere): drive-qualified when a drive holds
  it, else provider-qualified. PowerShell keeps `..` inside a drive's root.
- **The cmdlets run as thread jobs** (`Operations`: `Copy-Item -Recurse
  -PassThru`, `Move-Item -PassThru`, `Rename-Item -PassThru`), in the
  user's `Get-Job`, followed by the live tree (and by another logged
  drive's tree when the destination is on it).
- **Progress is the cmdlet's own** (`ItemOperation`): the latest progress
  record that is not a completion. Measured, pwsh 7.6.8: `Copy-Item
  -Recurse` of a folder puts "Copied 343 of 400 files" in the *activity*
  and "1.340 GB of 1.563 GB (685.3 MB/s)" in the *status*, with a percent;
  all three fields are shown. **`Copy-Item` with many literal paths (the
  tagged items) reports nothing**, so then the items passed through
  (`-PassThru`) out of the items given are the progress ("1,660 of 3,000
  items", never 100% before the end). A single file copies too fast to
  report (3 GB in under a second: block cloning).
- **Shown everywhere at once**: the status line (cyan while running, then
  the result: green done, yellow done with errors, red failed or stopped,
  `CommandLine.Message`, literal so `&` and braces in names stay text); the
  tree's busy and changed marks; the drive's taskbar entry and its job
  menu; and **the terminal's indicator** (OSC 9;4, `OperationIndicator`:
  the average percent of the running operations, busy when one has none; a
  failure red and errors orange, kept until the next operation).
- Demo: `-Bulk 3000 -Tag 'bulk*' -CopyTagged '..\..\dst'` copies 3,000
  one-megabyte items at the start (`docs/design/item-operations-progress.png`).
- **F2 Browse (built 2026-10-26; `BrowseWindow`, Widgets; spec §1.9)**
  at Copy/Move's "to:" prompt (`PromptBar.Browse`).
  - A tree picker in inverted colours over the logged drives' own
    `TreeModel`s, with a `TreeView` of its own, so logging there logs the
    real tree.
  - It starts at the typed path, else the drive's last choice, else the
    current directory; F4 goes back to the current directory.
  - Right logs and expands, Left collapses; `<` `>` change drive; `-`
    (release) is taken out of its keymap.
  - Enter puts the highlighted path on the line; Esc leaves it as it was.
  - Not built: Treespec `\`, spell search, bookmarks, and `L` inside it.
- **Delete and Prune (built 2026-10-26; tested by the user, not by me:
  "be super careful ... I will do the testing myself, you do not test it";
  the user confirmed D and Alt+P work, 2026-10-26. Nothing in the suite
  runs them).**
  - **Keys:** `D` / Del delete the file window's item, or the tree's
    folder when empty; Ctrl+D / Ctrl+Del the tagged items; Alt+P prunes the
    tree's folder.
  - **Confirmations** (`ConfirmBar`; every default is No):
    - Delete asks "Delete this item?".
    - Tagged items: first "Ask before each item?" (default Yes; No deletes
      them all without asking), then each with All / No / Yes; Esc at any
      question deletes nothing at all.
    - Read-only, hidden and system items need a second yes.
    - Prune: a warning when part of the branch was never read, or has
      links (that part, and the folders above it, stay); then the word
      `PRUNE` typed (never kept in a history), with F2 force, F5 keep the
      folder and its own items, F6 empty folders only as option keys
      (`PromptBar.Toggles`).
  - **Limits on purpose:**
    - Files and folders only: another provider's items are refused, in
      the UI and again in the job. A registry key would take its values,
      and Env:/Variable: items would go from the job's runspace.
    - Links (symbolic, junction: `LinkTarget`, `LinkType` in the job) are
      never deleted, entered or pruned.
    - Nothing at a drive's root.
    - Prune needs its folder logged, and works bottom-up only through
      logged folders: a folder never read is left out whole.
    - No Recycle Bin (F4): what is deleted is gone.
  - **The jobs check again on the drive** before removing anything
    (`Operations.DeleteScript`, `PruneScript`): the item is still there
    and is a file or folder, not a link; a folder is still empty (else
    "Alt+P prunes"); every pruned folder is inside the branch. They never
    use `-Recurse`, and `-Confirm:$false` only because PwrZTree's prompts
    are the confirmation.
  - Deleted items stay in `$Tagged` until untagged.
  - `Operations.StartAsync` takes an `OperationJob` record and
    `SessionMode.Ask` an `ItemPrompt` (user: too many parameters is an
    anti-pattern).
- **Make dir and the tagged move (built 2026-10-26):**
  - `M` in the tree asks for a name in the cursor's folder, with ZTW's
    directory-name list (`dn`) as history: `\` or `/` make levels
    (`New-Item -ItemType Directory` makes the missing ones, as a thread job:
    `Operations.MakeFolderAsync`); colon pairs give dates, worked out as a
    rename line over an empty name (`Backup :yyyy-mm-dd:`); F4 goes to the
    new folder once the job ends.
  - Alt+M moves the tagged items (ZTW's Ctrl-M is Enter on the wire),
    through Copy's prompts ("as:", then "to:" with F2 and F11).
  - `ItemOperation` says Made, and nothing after the name for Delete and
    Prune.
- **Graft (built 2026-10-30; spec DA-05, §3.2.2; user: "Implement Alt+G to
  move trees").** Alt+G in the tree moves the cursor's container, with
  everything in it, into another: one prompt, `GRAFT` / `to:` (ZTW's
  destination list `dp`, F2 Browse, F11 bookmarks, Tab completion as
  `Move-Item -Destination`). Not on a drive's root or a list drive.
  - **Refused before anything is asked** (`GraftCheck.Refusal`): into itself
    or below itself, where it already is, onto another provider, off the
    FileSystem onto another drive (the spec's rule), onto an item that is
    not a container.
  - **A destination that does not exist is made after asking** ("It does not
    exist: make it?", default No). Gotcha: `Move-Item` into a path that is
    not a container *renames* the branch to it, so the job
    (`Operations.GraftAsync`) checks the destination is a container on the
    drive, after making it, and moves nothing otherwise.
  - The tree follows the job (the source's parent and the destination are
    read again); the moved branch comes back unlogged, not with its logged
    state and tags as ZTW keeps them on the same volume.
- **New date and Attributes (built 2026-10-26; spec 02 P-DATE, P-ATTR),
  files and folders only.**
  - **Keys:** `N` (the item; in the tree the folder), Ctrl+N (the tagged
    items); `A` (the item), Alt+A (the tree's folder; F4 also its logged
    subfolders, links left out), Ctrl+A (the tagged items).
  - **New date** (`ItemTimes`): the line is a date and time (Set:
    `yyyy-MM-dd HH:mm[:ss]`, a date alone keeps the time, a time alone the
    date), or an offset (Adjust: `+1y-5n`, `-3d+10se`; Increment for
    tagged items, each from the previous one's new value). F2 puts now on
    the line, Tab the original, F4 picks the timestamp (Written, Created,
    Accessed, all), F5 the mode. Linux cannot set Created: left out there.
  - **Attributes** (`ItemAttributes`):
    - Windows: `+X`/`-X` for R A S H (`+A-R`), letters not named unchanged.
    - Linux and macOS: the mode, octal (`0644`) or `chmod`'s symbols
      (`u+x,go-w`, `a=r`). Hidden there is a leading period, so `h` is
      refused, pointing to R.
  - **The job** (`Operations.SetPropertiesAsync`, `ItemPropertyChange`):
    `Set-ItemProperty -Force`; a Unix mode through
    `File.SetUnixFileMode`, the documented exception (no provider cmdlet
    sets it).
  - **Tested:** on Windows, and on Linux in WSL (`ItemTimesAndAttributesTests`,
    `OperationsTests.New_date_and_attributes_are_set_by_a_job`). These
    prompts have no history yet (ZTW's list codes for them are unknown).
- **P: the clipboard (built 2026-10-26; replaces ZTW's Print).** User:
  Print "is a MS-DOS era when screenshots or clipboard did not exist", and
  P should put "all $Tagged in a way that allows a user to paste in
  explorer or in finder".
  - **Which items:** the tagged items, else the file window's item, else
    the tree's folder.
  - **On the clipboard as files** (`FileClipboard`): Windows, a
    `DataObject` with the file list and the paths as text (WinForms through
    a runspace on an STA thread of its own: the module stays one portable
    assembly); macOS, `NSPasteboard` file URLs through `osascript -l
    JavaScript`; Linux, `text/uri-list` through `wl-copy` or `xclip` when
    installed. Paths are the real ones (`FullName`), not `Demo:\…`.
  - **The exception to rule 3's "clipboard via OSC 52":** a list of files
    lives only in the desktop's clipboard, and only a local session has
    that desktop. Over SSH (`SSH_CONNECTION`, `SSH_TTY`), with no desktop
    clipboard, or with no file system items, the paths go as text through
    OSC 52, and the status line says which.
  - **Tested:** Windows, live (14 tagged files pasted as files) and by a
    read-back; `FileClipboardTests` covers what goes on it, never the real
    clipboard. macOS and Linux untested.
- Not built yet: copying a folder from the tree, the tree badge's
  percent for operations that only count items. Rename (R, Ctrl-R) and
  Copy/Move's "as:" are built (2026-10-26): see "The rename language".

## Configuration: levels of PowerShell files (design, 2026-10-26)

User: the rename language "belongs to the configuration section of the
app. This configuration is stored by levels, for example a file in the
install directory of the module, then another in the user profile
directory".

- **Levels, lowest first; a later level overrides an earlier one, entry by
  entry** (not file by file):

  | Level | Folder | Who writes it |
  |---|---|---|
  | Module | `<module>/Configuration/` | PwrZTree: ZTW's behaviour, full fidelity. Never edited by the user (an update replaces it). |
  | AllUsers | `Split-Path $PROFILE.AllUsersAllHosts` + `/PwrZTree/` | an administrator |
  | CurrentUser | `Split-Path $PROFILE.CurrentUserAllHosts` + `/PwrZTree/` (`~\Documents\PowerShell\PwrZTree`, `~/.config/powershell/PwrZTree`) | the user. Next to their profile, so a profile repository (the user's MyPowerShell) versions and syncs it across machines. |
  | Session | `Enter-ZTree -ConfigPath <folder>` | one session (ZTW's alternate configuration directory) |

- **One file per topic, the same name at every level**: `Rename.ps1` (the
  rename language, below), later `Options.psd1` (Alt-F10's options:
  rename protection, Tab case mode...), `Keys.psd1` (the keymap),
  `Theme.psd1`, `Menu.psd1`. **Data is `.psd1`** (`Import-PowerShellDataFile`:
  no code runs). **Logic is `.ps1`**, a script that returns its entries;
  it is the user's own code, as trusted as `$PROFILE`, run under the
  user's execution policy.
- **Merging is by entry name**: an entry with a name an earlier level has
  replaces it; a new name adds one; `@{ Name = 'X'; Remove = $true }`
  takes one away. So a user's file holds only what they change.
- **Nothing silently** (design rule): a file that fails to load (parse
  error, a throwing script, a blocked script) is skipped with its error in
  the status line and on F1's configuration page; the levels under it still
  apply. `Get-ZTreeConfiguration` returns the effective entries, each with
  its `Level` and `Path`, so "where does this behaviour come from" has an
  answer.
- Files are read again when their `LastWriteTime` changes (checked when a
  command that uses the topic starts), so editing `Rename.ps1` needs no
  restart.
- **Built first: `Viewers.psd1` (2026-10-26, `ViewerConfiguration`).** User:
  "the integration with PwrSqlite needs to be via configuration", and the
  image viewer to come "needs to be a plugin model". Which viewer opens a
  file is data; no viewer, reader or module is named in code. The module's
  level is `src/PwrZTree/Configuration/Viewers.psd1`, built next to the
  assembly (`lib/Configuration`). Levels: Module, AllUsers, CurrentUser
  (Session not yet: `-ConfigPath` is not built). An
  entry: `Name`, `Extensions`, `Requires` (commands that must exist, else
  skipped: PwrSqlite not installed means no database viewer), `Test` (with
  `$Path`; it runs on the UI thread, so it must be quick), `Module` (its
  plug-in), `Show` (`Tree`, `Grid`, `Drive`, `Image`), `Records` (with
  `$Path`), `Mount` (with `$Path`, `$Name`) or `Image` (see "Images in the
  viewer"). Read again at every `V`. **A file is
  checked with the parser before `Import-PowerShellDataFile`**, which fails
  a file with code in it (`(Get-Date)`, or `$Path` in a double-quoted
  string) by a terminating error: only constants, arrays and hashtables
  pass; anything else is a problem in the status line, and that file is
  skipped.

## Themes (built 2026-10-26)

User: "move to themes and have xtreegold being a theme, the default, but
also other light and dark modes"; "use claude themes as inspiration"; "a
theme for the Window style MacOs/WindowsOs".

- **`Theme`** (Widgets) is the colours of everything, by role: Frame (frames,
  labels, menu words), Value, Folder, File, Bar, Tag, Error, Warning, Done,
  Running, Changed, Busy, Popup/PopupKey/PopupBar (history, the
  application menu, Browse), Menu/MenuDisabled, Border, Drag, title bars,
  taskbar, PaneTitle, Text, Heading, Hit, OtherHit, Cursor, Background; and
  `Chrome` (`WindowChrome.MacOS`: lights on the left, the title centred;
  `Windows`: the title on the left, `─ □ ×` on the right).
- **Every element has a `Theme`**, its own or its parent's (`Screen.Theme`
  for the session). Each widget's colours come from it unless set
  explicitly (`TreeView.Colors`, `PSItemListView.Colors`... fall back to
  `XColors.From(Theme)`; a tree in a popup uses `TreeView.ThemeColors =
  TreeViewColors.Popup`). Without a theme, the built-in `Theme.Ansi` is
  today's 16-colour scheme, so every widget test draws as before. A screen
  given a theme fills what no element covers with its Background.
- **Themes are data**: `Theme.psd1` at every configuration level
  (`ThemeConfiguration`, key `Themes`),
  merged by name. An entry: `Name`, `Description`, `Base` (an earlier
  theme), `Chrome`, `Roles` (role to a style). **A style is written as
  ZTW's `ZCOLORS.INI` writes colours** (`StyleText`): `'Bright Yellow on
  Blue'`, `'#FFFF55 on #0000AA bold'`, `Default` for the terminal's own.
- **Shipped** (module level): **XTreeGold** (the default: ZTW's default
  colours, which are XTreeGold's, in the VGA palette as RGB, so it looks
  the same in any terminal); **Dark** and **Light** (Claude Code's palette:
  an orange accent, lavender, its success, error and warning colours, each
  on a background of its own, near-black and white. They first used the
  terminal's own background, which made Light dark in a dark terminal;
  user: "the light theme still has a dark background"); **Dark/Light (colour-blind)** (blue for
  success, orange for failure, as Claude Code's daltonized themes);
  **Dark ANSI** (the built-in) and **Light ANSI** (only the 16 colours, so
  they follow the terminal's scheme).
- **Choosing:** `$PwrZTreeTheme` (a name; default XTreeGold) and
  `$PwrZTreeWindowStyle` (`MacOS`, `Windows`; overrides the theme's chrome),
  set in the profile. **Alt+F6** (ZTW's colour toggle) opens the picker:
  each theme is shown as the cursor reaches it (`ContextMenu.SelectionChanged`),
  Enter keeps it, Esc goes back; then the two window styles. A choice sets
  the variable globally for the session. A problem in a file is said in
  the status line, and the theme falls back.
- **The choice is kept** (user, 2026-10-28: "my theme selection is not
  saved"): Alt+F6 writes it to the current user's `Settings.psd1` (next to
  their profile, `UserSettings`; data only, `Theme` and `WindowStyle`), and
  a session starts with it: `$PwrZTreeTheme` if set, else the setting, else
  XTreeGold. The status line says where it was kept, or that it lasts this
  session only (no profile folder, the file not writable).
- **Roles say Container and Item** (user, same day), not Folder and File; a
  theme file still written with the old names applies them under the new
  ones and says so (`Theme.RenamedRoles`). The indexer is `Role`, so it is
  not taken for the `Item` role.
- Screenshots: `docs/design/theme-xtreegold.png`, `docs/design/theme-dark-windows.png`.
- Not built: per-extension file colours (ZTW's filespec colour list),
  ZTW's Global (green) colour for Branch/Showall lists, a light-or-dark
  guess from the terminal's background (OSC 11).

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

## The rename language (design, 2026-10-26)

User: ZTreeGold's rename "has its own mini scripting language, where you
could use 3 double quotes to do find and replace, or colon with 001 to do
counters"; "a PowerShell configuration file with PowerShell logic that
implements these functions, basically a string plus formatter input that
returns another string. By default we will provide full fidelity with
ztree, but the user can add or modify these."

**The language is specified in `docs/spec/03-features.md` §3.3** (from the
manual and from ZTW 2.4.217 itself, 2026-10-26): the mask (`* ? /`,
`<insert>`, overwriting characters, name and extension sections), colon
pairs (counters with step, `i`/`d`, `x`/`0x`; dates and times of the
clock or the item; `%v`, `%6`, `%j6`), find and replace (`"old"new"NEBX
IC1-9S LUW`), `|` chaining, the case cycle, the prompts. Every example
there is a test vector of the shipped file.

**Two syntaxes, one language underneath** (user, 2026-10-26: "both a
PowerShell user is happy but also an XTree expert is happy that barely
knows PowerShell"; "the legacy way should convert to the modern way
first"):

- **Modern: PowerShell itself.** A `to:` line can be
  - an operator applied to the name: `-replace 'v(\d)', 'r$1'`,
    `-creplace`, `-ireplace` (the line is read as `$Name <line>`);
  - an expression: `'{0}_{1:D3}{2}' -f $BaseName, $Counter.Up(1), $Extension`;
  - a script block, as `Rename-Item -NewName` takes:
    `{ $_.BaseName.ToLower() + $_.Extension }`.

  Variables, per item: `$_` (the item), `$Name` (the whole name),
  `$BaseName` and `$Extension` (as `FileInfo` has them: the extension
  with its dot, empty without one), `$Index`, `$Count`, `$Date` (the
  clock when the operation started), `$Counter` (§3.3.3's shared counter:
  `$Counter.Up(start, step)`, `$Counter.Down(start, step)`; going below 0
  asks "Enter new sequence number:", as ZTW does), and `$Context`
  (`Drive`, `Container`, `OtherContainer`).
- **Legacy: ZTW's language (§3.3) is translated into the modern form
  first, then only PowerShell runs.** One engine, so both behave the same,
  and the translation is a lesson: the prompt shows it under the line as
  you type (`= '{0}_{1:D3}{2}' -f $BaseName, $Counter.Up(1), $Extension`),
  F1 explains it, and the preview shows both. Translations stick to
  `-f`, `-replace`/`-ireplace`/`-creplace` and plain methods:

  | ZTW (typed) | PowerShell (runs) |
  |---|---|
  | `*<_old>.*` | `'{0}_old{1}' -f $BaseName, $Extension` |
  | `*.png` | `'{0}.png' -f $BaseName` |
  | `X*.*` | `'X{0}{1}' -f ($BaseName -replace '^.?'), $Extension` |
  | `??/*.*` | `'{0}{1}' -f ($BaseName -replace '^(.?)(.?).?(.*?)$', '$1$2$3'), $Extension` |
  | `*<_>:001:.*` | `'{0}_{1:D3}{2}' -f $BaseName, $Counter.Up(1), $Extension` |
  | `:5i10:<->*.*` | `'{0:D2}-{1}{2}' -f $Counter.Up(10, 5), $BaseName, $Extension` |
  | `*:_01:<_of_>:x:.*` | `'{0}_{1:D2}_of_{2}{3}' -f $BaseName, $Counter.Up(1), $Count, $Extension` |
  | `:yyyy-mm-dd_:*.*` | `'{0:yyyy-MM-dd}_{1}{2}' -f $Date, $BaseName, $Extension` |
  | `*<_>:wyyyymmdd:.*` | `'{0}_{1:yyyyMMdd}{2}' -f $BaseName, $_.LastWriteTime, $Extension` |
  | `"v2"final"` | `'{0}{1}' -f ($BaseName -ireplace 'v2', 'final'), $Extension` |
  | `"."_"X` | `-ireplace '\.', '_'` |
  | `"v"r"C1` | `'{0}{1}' -f ([regex]::new('v').Replace($BaseName, 'r', 1)), $Extension` (`-replace` cannot stop after N) |
  | `"""U` | `'{0}{1}' -f $BaseName.ToUpperInvariant(), $Extension` |
  | `"""BW` | `'{0}{1}' -f (ConvertTo-WordCaps $BaseName), (ConvertTo-WordCaps $Extension)` |
  | `"holiday"trip" \| *<_>:01:.*` | the two translations, `\|` between them: each stage's result is the next one's `$Name` |

  .NET's date format has no day of the year or century: `jjj` becomes
  `{n:D3}` of `$Date.DayOfYear`, `cc` `{n:D2}` of the century. ZTW's
  letters map to .NET's (`mm`→`MM`, `nn`→`mm`, `hh`→`HH`, `t`→`f`,
  `tt`→`ff`); template characters become quoted literals of the format.
  `ConvertTo-WordCaps` is PwrZTree's (ZTW's Word Caps is not
  `TextInfo.ToTitleCase`, which leaves all-caps words alone).
- **Which syntax a line is**: legacy when one of the translators' `Match`
  fits it (three `"`; only mask characters and name characters); modern
  when it starts with `-`, `{` or a quoted string followed by `-f`. A line
  that is both (a mask `-*.*`, which overwrites the first character with
  `-`) is legacy, and the translation line shows what it was taken for; a
  leading `=` forces modern. The `RenameSyntax` option (`Both`, `Legacy`,
  `PowerShell`) turns either off.
- **The configuration holds translators, not renamers**, in `Rename.ps1`:
  each entry translates one legacy operation into modern text, once per
  operation (not per item); the modern code then runs for each item.
  Two tables: `Translators` (a whole operation: `FindReplace`, `Mask`)
  and `ColonElements` (one element of `:…:`, giving a format item and its
  argument: `Counter`, `Date`, `Volume`, `Directory`, `OtherDirectory`).
  A user adds legacy-style syntax (`:%e:` for a photo's EXIF date) as a
  translator too, so their own syntax is shown in PowerShell as well.
  Example files: `docs/design/configuration-example.md`.
- **An error is "Invalid mask: <message>"** (a translator's) or
  PowerShell's own error (the modern code's), in the prompt, and nothing
  is renamed; the `ErrorRecord` stays reachable.
- **Where it runs: the global space**, never the UI thread (rule "The UI
  thread never runs commands"). The files are loaded there as text
  (unbound, per "Bound script blocks" in "Background work"), each as a
  module of its own (its helper functions private to it). New names are
  computed there before anything is renamed, for the preview (F4,
  Confirm) and to find clashes; then `Rename-Item` runs as the thread job
  it is today.
- **A cmdlet, so the prompt has it too** (rule "Command letters are real
  PowerShell cmdlets"): `New-ItemName`, items in, `RenamedItem`s out
  (`PSPath`, `Name`, `NewName`, `Expression`), ready for `Rename-Item`:
  `$Tagged | New-ItemName '*<_>:001:.*' | Rename-Item`. `-Translate`
  returns only the PowerShell (learn it for a mask), `-Restart @{ 2 = 7 }`
  goes on after a countdown ran out.
  - **Gotcha, measured:** `Rename-Item` binds a piped object to `-Path`
    through its text before it tries `-LiteralPath` by property name. A
    custom object with `PSPath` or `LiteralPath` arrived as the text
    `@{PSPath=…}`. So `RenamedItem.ToString()` is the item's path with
    wildcards escaped; `NewName` binds by property name.
- **Built (2026-10-26):**
  - `src/PwrZTree/Configuration/Rename.ps1` is the module's level: the
    translators, built into `lib/Configuration`.
  - `RenameLanguage` loads each level with `New-Module -ReturnResult`
    (its functions private, `ConvertTo-WordCaps` exported for the
    translated code), tells the two syntaxes apart, translates, and runs
    each stage with the variables. `RenameCounter` is `$Counter`;
    `RenamePlan` computes every new name in a session.
  - Every example in spec §3.3 is a test (`RenameLanguageTests`, 64 of
    them, all passing).
  - Translations stay readable: `-f` where the source is kept whole,
    otherwise one `-replace` whose pattern consumes the source as §3.3.2's
    algorithm does (`??/*.*` → `$BaseName -replace '^(.?)(.?).?(.*?)$', '${1}${2}${3}'`).
  - Two readings of the manual were needed: a pair's leading `a`/`c`/`w`
    is a selector only when the rest is date elements and the whole word
    is not (`ccyy` is the century and the year); and only `**` is
    invalid, a later `*` gets nothing (the manual's own `*.*:.001:*`).
- **The prompts** (`SessionMode`):
  - `R` (one item; ZTW's list `ws`, a directory `dn`) and Ctrl-R (the
    tagged items, `*.*` proposed).
  - The line under the input shows the PowerShell as you type
    (`TranslateNoteAsync`, in the global space), or why the line is
    invalid, in red.
  - A proposed line is shown selected, and the first character typed
    replaces it, as in ZTW (`LineEditor.ReplaceOnType`).
  - Names are computed in the global space (`NewNamesAsync`). A countdown
    that runs out asks "Enter new sequence number:", and Esc there
    cancels.
  - Then ZTW's confirmation (`ConfirmBar`: `RENAMING:` / `to:` / `All
    [No] Yes Esc`): for each of several items, or for one item whose line
    was not a plain name.
  - Then one thread job renames them all (`Operations.RenameAsync(paths,
    names)`).
  - The rename goes into PowerShell's history as
    `… | New-ItemName -Mask '…' | Rename-Item`.
  - Copy and Move ask "as:" (a rename line, `ws`; unchanged, the items
    keep their names), then "to:" (`dp`), as ZTW does.
- **Each kind of prompt has its own history list** (user, 2026-10-26:
  this "is a PwrZTree specific history"; the history spec is §3.6.2). The
  lists are ZTreeWin's, in its `ZTW.HST` format (`ZtwHistory`), not views
  of PowerShell's history: the first design here was, until the user
  called that a mistake.
- **ZTW's history window (built 2026-10-26; `HistoryWindow`, Widgets)**
  opens above the prompt: Up opens it on the newest entry, Down on the
  oldest. Oldest is at the top; a mark is `■` (kept, stored `+`) or its
  letter.
  - **Taking an entry:** Enter, or the entry's letter or digit, puts it in
    the line; Alt with the letter also accepts the line. `|` or `+`
    appends the entry (with `|` in a rename, `,` in a filespec) and the
    window stays open.
  - **Changing the list:** Del removes an unmarked entry; Ins keeps or
    unkeeps one; Ctrl with a letter bookmarks the entry, or goes to the
    entry already holding that letter.
  - **Viewing:** Left/Right filter (All, Marked, Bookmarked, Unmarked);
    Alt+Left/Right sort (None, Mark, Text); Tab and Shift+Tab switch lists
    (a rename's File `ws` and Dir `dn`); F4 reads the file again.
  - **Copying:** Ctrl+Ins puts the entry on the clipboard by OSC 52
    (`WriteTransaction.SetClipboard`, new).
  - **At the prompt itself** (`PromptBar.HistoryStore`): F3 recalls the
    newest entry; Ctrl with a letter recalls that entry, Alt with it
    recalls and accepts; Alt+Up keeps the line in the list.
  - **Saving:** every change is written at once (`ZtwHistoryStore` over
    `ZtwHistory.Remove` and `SetMark`), so ZTW's F3 Save has nothing to
    do.
  - **Not built:** ZTW's Alt-F10 maintenance menu.
- Not built yet: F4 (confirm on or off), the Rename protection option,
  Alt-C/Alt-X case cycling, F5 (the previous name), the `Options.psd1`
  `RenameSyntax` switch, the user's `%j6` (no split screen yet), and
  name clashes found before renaming (`Rename-Item` reports them).
- Other places the language is used (§3.3.1): Copy/Move "as:", Make dir's
  colon pairs.
- Documentation: an `about_PwrZTree_Rename` help topic, from §3.3 and the
  effective operators' `Description` and `Examples` (a user's operator is
  documented by its own entry), read with `Get-Help` at a prompt (below).

## Help: F1 lists keys, Get-Help stays at the prompt (decided 2026-10-26)

**Superseded in part (user, 2026-10-26: "leave the F1 experience as is.
Get-Help is still a prompt experience").** F1 stays what it is: the keys
of the window in focus (`SessionMode.ShowHelp`: the controller's moving
keys, then every command within reach, from its bindings; see "Commands").
It does not open help topics or draw `Get-Help` in a window, and the design
below for a help window is not to be built. `Get-Help` is read at a
prompt (an eXecute console, or the user's own), as for any module. What remains
of the design below is the help content itself.

The earlier design, kept for the help content. User: "the F1 of the app
should be a fancy get-help page, same for other cmdlets".

- **PwrZTree's help is PowerShell help.** Every exported cmdlet
  (`Enter-ZTree`, `Convert-FromJson`, `Convert-FromXml`, `New-ItemName`,
  `Get-ZTreeConfiguration`...) has full help, and each window and prompt
  has an `about_PwrZTree_*` topic (`DirectoryWindow`, `FileWindow`,
  `Viewer`, `Rename`, `PSItemSpec`, `Configuration`, `Keys`). Written in
  Markdown under `docs/help/`, built to MAML and `about_*.help.txt`
  (Microsoft.PowerShell.PlatyPS) into the module, so `Get-Help Enter-ZTree
  -Full` and `Get-Help about_PwrZTree_Rename` work at a plain prompt too.
- **F1 shows the topic of where you are**, in a help window (full screen,
  as the viewer): the tree, the file list, the viewer, a rename or filespec
  prompt each open their topic. At an eXecute prompt F1 stays PSReadLine's
  (`ShowCommandHelp`, the user's binding).
- **Fancy means drawn from the help objects, not their text.** `Get-Help`
  returns objects (name, synopsis, syntax, parameters, examples, links);
  the window draws them: headings in the frame colours; the syntax and
  every example's code coloured as PSReadLine colours it (PowerShell's
  tokenizer and the user's `Get-PSReadLineOption` colours); parameters as
  a table (type, required, position, pipeline input, wildcards); related
  links that **navigate inside the window** (a cmdlet or about topic:
  Enter or a click opens it, Backspace goes back) and web addresses as
  OSC 8. The viewer's keys work (search, go to, wrap).
- **Any command's help opens there**, not only PwrZTree's: a related link
  to `Rename-Item`, or the command under the cursor in a prompt.
- **Key tables come from the keymap**, never written by hand: the keymap
  is data and rebindable, so a fixed table would be wrong after a rebind.
  The about topics hold the prose; the window fills in the live keys
  (today's F1 lists hard-coded keys in `SessionMode`).
- `Get-Help` runs in the global space (it is a command), with the
  module's help folder there.

## What the file window lists: filespec, sort, scopes (built 2026-10-25)

User: "implement the must have" (docs/roadmap-1.0.md).
- **`PSItemSpec`** (Widgets) is spec §1.4 in full: names by name part and
  extension (wildcards never cross the dot; trailing `?` is one or none;
  `[a-j]`, `◄a-j►`, `[!…]`; `*?` rejected), dates (M-D-Y, `yyyy-mm-dd`,
  `TODAY-n`) and sizes (`s` bytes, K/M/G), negatives, the range rule,
  labels. **A pattern ending in `*` without a dot takes any extension**
  (ZTW's optional rule, on by default), so `*` alone is everything, as a
  PowerShell user expects; the default spec is shown as `*`.
- `F` asks for it (PowerShell history, no completion; empty: everything),
  Ctrl-F switches between everything and the last one. The panel's `FILE`
  line shows it, and with a filter its statistics become Total (read) and
  Matching (listed); the window status shows `-` (ZTW's filter indicator)
  and `♦` for tagged only.
- **Alt-S**: N E D T S L A M V U (`NaturalOrder` for nuMber and Value),
  O reverses; the path breaks ties, so one name in several folders keeps
  an order.
- **B / S / G** list every *logged* container of the branch, the drive,
  every logged drive (`PSItemListModel.LoadAsync(containers, scope)`, read
  one after the other, "Reading 3 of 40 folders…"), in the expanded file
  window; Esc brings the folder back. Ctrl- lists only tagged items. The
  live tree reloads a folder list only, never a scope.
- **Tree tagging**: Ctrl-T / Ctrl-U the drive, Ctrl-F7 / F8 / F9 the
  branch, `I` the folder: the items the filespec lists, read off the UI
  thread.
- **Jobs entry** on the taskbar: the user's `Get-Job` (read once a second
  on the UI thread: there is no event for a new job), each with its light;
  finished jobs stay until acknowledged (choosing one, or "Acknowledge the
  finished jobs"). Jobs seen running feed the terminal's indicator with
  the item operations.
- F1 lists the keys of the window in focus; Alt+I inverts the list (Ctrl-I
  is Tab on the wire).
- Verified through wmux: `*.log,*.md` (3 of 12), the sort menu, Showall
  (131 items in 60 folders), Ctrl-T on the drive then Ctrl-G (tagged
  only), F1, the Jobs entry and its acknowledgement. **Ctrl-S paused the
  console's output** (XOFF) in a ConPTY session, and Ctrl-B is wmux's
  prefix: neither reaches PwrZTree there.

## Nothing escapes the terminal control (requirement and probe, 2026-10-25)

User: Claude Code with its full-screen TUI, started at an eXecute prompt,
"escapes the terminal, and re-draws on top of us, we cannot allow this,
every command must go via a proxy pseudo-tty"; "nothing can escape our
terminal control"; commands must still run in PwrZTree's own runspace
("the pty should send commands to the same runspace as pwrztree"; "it can
be its own process in pwsh", like the Pwsh MCP server).

- **Why it escaped**: `claude` is PwrClaude's `Invoke-Claude`, which starts
  claude with `[Diagnostics.Process]::Start` and inherited handles.
  `NativeCommandRoute` only catches programs PowerShell's command lookup
  runs; a child started any other way inherits the **process's console**,
  the real terminal.
- **Windows: a child lives in a pseudo console only if its process is
  attached to one** (or its creator passes the ConPTY attribute). So the
  whole PwrZTree process must sit on a pseudo console of its own while
  commands run, and the UI must reach the real terminal another way.
- **Probe (`tools/Probe-OwnConsole.ps1`, Windows Terminal, measured):**
  a relay pwsh is started on the real console and copies a named pipe to
  it; a ConPTY is made around a placeholder (`cmd /k`); the process calls
  `FreeConsole`, `AttachConsole(placeholder)`, and **points its standard
  handles at the new console** (`CONOUT$`/`CONIN$` opened with
  `CreateFileW`, made **inheritable** with `SetHandleInformation`,
  `SetStdHandle`). Then `Process.Start` with inherited handles, a child
  pwsh and `Start-Process -NoNewWindow` all wrote into the ConPTY (the
  child pwsh saw its 80x25), and nothing reached the real terminal except
  the relay's lines. Back: `FreeConsole`, `AttachConsole(relay)`, standard
  handles again: the host's `Write-Host`, a native command and
  `[Console]::Out` all worked.
- Gotchas found: without repointing the standard handles, children wrote
  nowhere (stale handles of the old console); without the inherit flag,
  likewise. pwsh's console host caches the old console's handles, so its
  own `& native` path fails *while* switched (PwrZTree routes those
  anyway); after switching back it works. A script block cannot read the
  ConPTY on a pool thread (no runspace): .NET's `CopyToAsync` does.
- **The design (user, 2026-10-25)**: "detach the current pwsh process from
  the real console, install a new pseudoconsole in place, and control
  everything that is sent to the real console ... kind of how wmux works";
  a layer for Windows and one for Linux/macOS, native code allowed.
- **Windows needs a relay process on the real console** (probe
  `tools/Probe-TakeOverConsole.ps1`): handles to the real console kept
  before `FreeConsole` are dead afterwards (error 6, for writing and for
  input), and the parent (Windows Terminal) is not attached to the console,
  so it cannot be reattached through. The relay carries frames out and
  input in, and is the console to attach back to.
- **pwsh's console host caches two handles** (`ConsoleControl._outputHandle`
  and `_keyboardInputHandle`, `static readonly Lazy<SafeFileHandle>`): its
  own `& native` failed with "handle is invalid" after a switch. The fields
  cannot be set (initonly), but a created `Lazy` takes a new value through
  its `_value` field: after each switch the output one gets the new
  console's `CONOUT$`. Measured: `& native` from the host then lands in
  the pseudo console, and after switching back the host works.
- **Linux (and macOS by the same calls)** (probe `tools/Probe-UnixConsole.ps1`,
  WSL Ubuntu, pwsh 7.6.8): a pty from `posix_openpt`, the real terminal
  kept by `dup(0)`/`dup(1)` (those stay valid), 0-2 onto the pty with
  `dup2`. **pwsh started by a terminal leads its session**, and letting go
  of the controlling terminal (`TIOCNOTTY`) then sends the session SIGHUP:
  it killed the probe until SIGHUP was ignored around it. As the leader it
  then takes the pty as its controlling terminal (`TIOCSCTTY`, `tcsetpgrp`),
  so even a child writing to `/dev/tty` lands in the pty; back, the same in
  reverse. A process that does not lead its session can only drop the
  controlling terminal, leaving children with no `/dev/tty`.
- Several eXecute consoles (user): "as long as all prompts execute
  powershell code, there is no problem, and anything that is a new process
  inherits the pseudo-console": the process is on one console at a time,
  attached before a console reads or runs; a program stays where it started.

### Built (2026-10-25): `ConsoleTakeover`, and eXecute on it

- **`ShojiTty.Pty.ConsoleTakeover`**: `Start(relay)`, `NewConsole` (a
  `HostedConsole`: `Output`, `Input`, `Resize`), `Attach`, `Terminal`,
  `TerminalInput`, `TerminalSize`, `Switched`, `Interrupted`; `Dispose`
  puts the process back. Windows (`WindowsConsoleTakeover`): each hosted
  console is a ConPTY anchored by `waitfor.exe` (reads nothing; its own
  process group, so Ctrl-C does not end it); `AttachConsole` retried a
  moment (a console just made has no attached program yet: it failed at
  once without); `ConsoleRelay.Run` is the relay, here this same pwsh
  loading ShojiTty.Pty (`-Command Add-Type ...; [ConsoleRelay]::Run(pipe)`,
  about 235 ms): two named pipes, frames out, input and sizes back (kind,
  16-bit length, payload). A Ctrl-C handler of the process's own takes
  Ctrl-C typed on a hosted console (`Interrupted`); programs, not
  inheriting it, still stop. Linux/macOS (`UnixConsoleTakeover`): the
  probe's calls, real terminal in raw mode; no relay.
- **Gotcha: the handles opened last are the process's standard handles
  on the real console after `Dispose`**: closing them on dispose left
  native programs and `Console.Out` writing nowhere (only `Write-Host`
  showed). The test now checks `BACK-NATIVE` and `BACK-CONSOLE` on the
  terminal afterwards.
- **Test**: `ConsoleTakeoverTests` runs `tools/Test-ConsoleTakeover.ps1`
  under pwsh on a pseudo console (its terminal); passes on Windows and on
  Linux (WSL; `PWRZTREE_ROOT` for a build with `--artifacts-path`).
- **Module (the only way on Windows, user: "make this the default", then
  "no envvars that fork the logic": no option, no environment variable;
  other platforms keep the process's console until the Unix takeover is
  in the module)**: the terminal is `StreamTerminalOutput` / `StreamTerminalInput`
  over the takeover (Terminal layer); the process sits on a backstage
  console (drained) until a console needs it; each `DriveConsole` has a
  `HostedConsole` its pane shows (`PaneSession.Host`); `x` attaches and
  reads with PSReadLine on that console (no `PromptInput`), runs the line
  with `Out-Default` (no `NativeCommandRoute`, no `Out-PwrZTreePane`);
  clicking elsewhere leaves the prompt reading; `E` runs `ef` the same way
  in an idle console. After each switch `ConsoleCaches.Refresh` clears
  `Console`'s writers and swaps pwsh's two cached host handles.
- **Verified** in Windows Terminal: `whoami.exe` at the prompt, and vim
  started by a script with `[Diagnostics.Process]::Start` and inherited
  handles (as `Invoke-Claude` starts claude) stayed in its pane
  (`docs/design/own-console-tui.png`); through wmux: `x`, a native
  command, Esc, `q`, then at the user's prompt a native program,
  `Write-Host` and `Console.Out` all printed.
- **The wheel over a console pane** (user: "the mouse scroll event does
  not travel to the prompt window/execute window"): `ViewportProxy.Wheel`
  passes it on as a terminal does: a report when the program asked for
  mouse reports; on its alternate screen without them, Up/Down (xterm's
  alternate scroll, which Windows Terminal does too); nothing at a prompt
  on the main screen (scrolling back through a console's output is not
  built).
- **A program's title and progress show on its window** (user: claude's
  `/rename Foo` "must show in the window title, and also any progress
  indication and status text from any process like red/green/warning"):
  ConPTY passes both through (measured: a title set with the console API
  and OSC 9;4 reached the pane). `ShowPaneState`: the title (OSC 0/2) is
  the window's; the reported progress, else a running program, else the
  console's last command (`DriveConsole.CommandState`), is its taskbar
  light and bar, and the title bar's right side says it in its colour
  (`Window.StatusStyle`): `62%` cyan, `working`, `done` green at 100,
  `failed` red, `warning` yellow. `docs/design/console-title-progress.png`.
- **The command menu always shows, with the commands of what has the
  focus** (user, 2026-10-26: "the commandbar disappears when eXecute runs",
  a bug). It first collapsed when the Directory window lacked the focus
  (user, earlier: a menu of tree commands there "does nothing but steal
  precious real state"); now a console's focus shows the console's own
  keys (F12 and its letters, Esc on an empty line, `exit`, Alt+z), so it is
  never wasted and the screen keeps its bottom line. Only the console
  host's own screen (no takeover) hides it. An item prompt (`PromptBar`)
  uses the footer whatever has the focus.
- Not yet: Unix in the module (.NET's `Console` on Unix reads a duplicate
  of fd 0 made at first use, so PSReadLine would read the real terminal:
  needs its own refresh), Ctrl-C on Unix (no controlling terminal, so no
  SIGINT), PowerShell output of a command still running in one console
  while another is attached goes to the attached one, making it the
  default.

## Linux, tested in WSL Ubuntu (2026-10-25)

User: "use my wsl Ubuntu and test it in wsl". All tests pass there
(`PWRZTREE_ROOT=<repo> dotnet test PwrZTree.slnx --artifacts-path ~/…`:
`PWRZTREE_ROOT` is the **repository** root, where `tools/` is, not the
artifacts folder). The demo through wmux (`wsl -d Ubuntu -- bash <script>`
running `Show-LiveTree.ps1 -Bin <artifacts>/bin/PwrZTree/debug`):
- worked as on Windows:
  - the tree, the file window, the Info panel and the viewer;
  - at an eXecute prompt: PowerShell and native output, `cls`, vim in the
    pane with the transcript given back after it, and `exit`, which closes
    the console;
  - the terminal back in cooked mode after `q`.
- **Fixed, found there:**
  - **Emacs mode (Linux's default) binds Escape as a chord prefix**
    (`ChordFirstKey`), which `Set-PSReadLineKeyHandler -Function` cannot
    set again: eXecute failed. `PromptLine` saves the Escape and F24 entries
    of PSReadLine's `_dispatchTable` and puts them back exactly.
  - **`InvokeScript(SessionState, ScriptBlock, args)` dot-sources**: a
    script's variables landed in the caller's scope. The demo's
    `[string] $View` turned the list view the lookup assigned to `$view`
    into text, so every item showed raw properties (on Windows too). Every
    such script now runs as `& { param(...) ... } @args`.
  - On Unix, `exit` left the console window open; it closes now, as on
    Windows.
- **Environment, not PwrZTree:**
  - under `wsl -- …`, `/run/user/<uid>` (`XDG_RUNTIME_DIR`) does not exist,
    and every .NET named mutex fails, PSReadLine's history mutex included.
    For tests, point `XDG_RUNTIME_DIR` at a private temp folder.
  - the user's login shell in WSL is pwsh, so `wsl -- <command>` runs
    through it with the profile loaded (its "commits behind" lines appear
    before the demo).
  - quoting through `wsl -- bash -c '…'` from PowerShell breaks on `|` and
    `$`: write a script file and run `wsl -d Ubuntu -- bash <file>`.

## Edit (`E`): `ef` in the session, the editor in a pane (built 2026-10-16)

User: "implement the E command, use `ef` as the cmdlet command for edit that
I like", then "use the new terminal control", then "ef is an alias for a
func that eventually runs vim.exe, so when vim.exe is launched, it must get
the new pseudoconsole inside our control", and "why? ... no need to create
another process for pwsh".

ZTW, from the manual:
- **Directory window `E`:** edit a new or existing file; it prompts for the
  name.
- **File window `E`:** edit the highlighted file.
- **`Ctrl-E`:** edit the tagged files, confirming above five; read-only
  files are skipped when configured.
- **`Alt-E`:** the alternate editor.
- **Configuration:** an editor started with `START` runs separately.

How PwrZTree does it:
- **`ef <file>` runs in the eXecute console runspace** (`ConsoleSpace`,
  where the user's profile defines `ef`), awaited by the UI thread, as if
  typed at its prompt. No second pwsh is started.
- **`NativeCommandRoute` (module)** sends the native programs the command
  starts into the pane:
  - While the route lives, the engine's `PostCommandLookupAction`
    replaces any `ApplicationInfo` with a script block that calls
    `NativeCommandRoute.Launch(id, path, $args)`, which runs the program
    through `PaneSession.Run` and sets `$LASTEXITCODE`.
  - Arguments are passed as a native program gets them: values as text,
    arrays spread out.
  - Other lookups reach the previous hook, which is restored on dispose.
  - Verified: `& $exe` (`ef` does `& $vimExe $FilePath`), a bare name,
    and calls inside functions are all routed; `Get-Command` is not.
  - `Start-Process` and `Process.Start` are not routed. `ef`'s
    redirected-stdin branch uses `Start-Process`, which does not apply
    inside the UI.
- **`PaneSession` (module)** runs the program:
  - on a `PseudoConsole` the size of the pane's `ScreenInterior`, with the
    working directory from `$PWD`;
  - its output is posted to the UI thread and written with
    `WriteTransaction.WritePane`, so it never interleaves with frames;
  - keys and mouse events go through `ViewportProxy.Key`/`Mouse`
    (re-encoded as VT for the program's modes);
  - called from the console thread, `Run` waits there for the program
    while the UI thread draws it; called on the UI thread (tests),
    **`UiThread.RunUntil(exit)`** pumps the UI meanwhile (like WPF's
    `PushFrame`).
- **`TerminalPane` + `TerminalPaneController` (Widgets)**: the frame shows
  the program's title, focus and progress, and the interior is
  `Canvas.Reserve`d, so the `SurfaceRenderer` never draws or diffs those
  cells. They are repainted the first frame after they stop being
  reserved. Every key goes to the program, except F12, the prefix:
  - Esc or Tab: leave the pane (F12 from elsewhere goes back);
  - `m`: minimise to a one-line strip;
  - `z`: maximise over the tree and the panel;
  - **`f`: full screen**, the whole terminal with no frame;
  - `k`: kill the program;
  - F12: send F12 itself.

  The keymap is data.
- **Demo:** `tools\Show-LiveTree.ps1`, run **with** your profile so `ef`
  exists. Enter opens the file window, `e` edits. Verified through wmux:
  - vim drew inside the frame;
  - typing reached it;
  - Ctrl-O `:wq` saved the file, and the pane closed and the list was
    re-read;
  - full screen and restore redrew;
  - F12 k killed vim.

  Screenshot: `docs/design/edit-in-pane.png`.
- Status after the edit: "edited X", or the editor's exit code, or "ef
  opened X without a console program" (for example, Visual Studio through
  DTE).

Not built yet:
- `E` in the tree window (it needs the prompt line for the file name);
- `Ctrl-E` (edit the tagged files);
- `Alt-E` (the alternate editor);
- the read-only option;
- a session-level setting for the edit command (`ef` is fixed in the demo).

## eXecute (`x`): a console in a terminal pane (built 2026-10-16)

User, in order:
- "we need to execute the eXecute command, this should bring us to a
  prompt ... users may potentially launch new programs like cmd.exe or
  vim.exe";
- on a first version that lent the raw console: "we need to use a terminal
  control in the middle of this, why we are not?";
- "if my scripts execute vim.exe, I want that vim.exe to work inside the
  terminal control";
- "I should be able to start a very long cmake build, and minimize it, and
  then come back to it";
- on a version with a fixed prompt line under an output pane: "the prompt
  behaves more like ZtreeWin and less like a normal prompt, we want the
  eXecute to behave more like a traditional console app. ZtreeWin had this
  design because of the limitations of that time, we don't".

**Lessons:**
- **The terminal control owns the middle of the screen.** Lending a raw
  region of the real console lost output to repairs, and programs drew
  over the UI.
- **eXecute is a console, not ZTW's command line.** The prompt is inside the
  same scrolling area as the output, right after the last line, and
  scrolls up with it. No fixed prompt row, and no echo of the command line.

**The layout.**
- The eXecute pane (`PaneChrome.TitleBar`; now `None` inside its window) has a title bar and a
  full-width interior. It runs from a third of the way down the tree to
  the last row; `F12 z` maximises it.
- Its interior is also the console's scrolling region
  (`Terminal.SetScrollRegion`, re-set whenever the pane moves). The pane's
  proxy and the console therefore scroll the same rows, which run to the
  last row, as PSReadLine's own scrolling assumes. It is full width because
  PSReadLine wraps at the console's width.

**A turn of the console:**
1. The real cursor goes to where the pane's output ended
   (`PaneSession.TerminalCursor`).
2. PSReadLine draws the user's prompt there and reads the line, with input
   lent (`PromptLine.Read`).
3. The cursor PSReadLine left is handed back to the pane
   (`Console.CursorTop - WindowTop`, `PaneSession.Place` →
   `ViewportProxy.Place`), and what it drew is kept in the pane's history
   without being drawn again (`PaneSession.Note`), for replays.
4. The command runs, its output and programs continuing from there.
5. Esc on an empty line, or `exit`, returns to the tree.

**PowerShell's output goes into the pane (`OutPaneCommand`,
`Out-PwrZTreePane`).** `PromptLine.Run(line, pane, width)` puts it where the
console host puts `Out-Default`:
- objects are formatted by `Out-String -Stream` at the pane's width, so
  tables fit it, with every stream merged;
- `$PSStyle.OutputRendering` is `Ansi` during the run, so colours reach the
  pane;
- each line is written through the pane's proxy, as a program's output
  would be.

**Programs PowerShell would give the console run in the pane, wherever
they are called (`NativeCommandRoute.RouteMode.Uncaptured`).** The route
is installed for the whole prompt session. For each native call, the
replacement script block asks the engine whether this call's output goes
to the host:
- the rule is that the command downstream of the current command's output
  pipe is `Out-Default` or `Out-PwrZTreePane`;
- it is read by reflection: `EngineIntrinsics._context.CurrentCommandProcessor.CommandRuntime.OutputPipe.DownstreamCmdlet.Command`;
- that is PowerShell's own decision to give a program the console;
- if the answer cannot be read, the program is routed.

Verified at the prompt, in functions and in script blocks:

| Call | Downstream | Result |
|---|---|---|
| standalone, or in a function or script block | `Out-Default` | routed: `cmd.exe` interactive, `vim.exe` in the pane |
| piped | `Select-Object`, `Out-Null` | runs as usual |
| assigned, or in `"$(…)"` | none | runs as usual, captured |

- A program that is not routed runs itself, with no new lookup: its
  `ApplicationInfo` is invoked, with `$input` when it expects input.
- **The replacement is a plain script block taking `$args`.** With
  `[CmdletBinding()]`, a native argument such as `-d` or `-v` would bind to
  `-Debug` or `-Verbose`.

**Programs continue the console.**
- Text written to the pane never retitles it; only a program's own OSC
  title does.
- **Programs continue below the transcript**: `PtyStartInfo.InheritCursor`
  sets ConPTY's `PSEUDOCONSOLE_INHERIT_CURSOR`. ConPTY then asks for the
  cursor position (`CSI 6n`, answered by the proxy from the pane) instead
  of clearing its screen. So `cmd`, a build or `git log` simply add to the
  transcript.
- **A full-screen program gives the transcript back when it ends.** Seen
  in ConPTY's raw stream for vim:
  - it enters `?1049h`;
  - on quitting it sends `?1049l`, then repaints its own (blank) main
    screen line by line over the whole viewport.

  So `PaneSession` marks the history when the program enters the alternate
  screen. When the program ends, it cuts the history back to that mark,
  clears the pane, and replays it. Verified: `Get-Date`, an interactive
  `cmd`, then `ef $profile` and `:q!` leave exactly the transcript of the
  three commands.
- **Replays start from a fresh state** (`ViewportProxy.ResetState`: cursor
  home, margins, rendition, modes). Without it, a replay starting at the
  bottom scrolled, and ConPTY's absolute positions landed in the wrong rows.
- **A program's last output is drawn before `Run` returns.** ConPTY sends
  its last frame just after the exit and ends its output only when closed.
  So `Run` waits briefly, closes, and pumps the queued output; otherwise
  "exit" showed as "e", with "xit" after the next prompt.
- `ef $profile` at the prompt opens vim in the pane: `Edit-File`'s
  `& $vimExe` has the pane's output downstream.
- **`cls` clears the pane, not the screen.** PowerShell's `Clear-Host` writes
  to the whole console buffer (`$Host.UI.RawUI.SetBufferContents`). While
  the route lives, `NativeCommandRoute`'s `clearHost` replaces any
  `Clear-Host` not from a module (the built-in one, or a profile's) with
  `PaneSession.Clear`, which also drops the pane's history and homes its
  cursor. The lookup reports `cls` as the alias itself, so aliases are
  resolved first. `[Console]::Clear()` and native `clear` are not caught.

**Long work stays usable: the build scenario.**
- Commands run on the console thread (see "The UI thread never runs
  commands"): the UI is never held, and a command's output is posted to it.
- `F12 m` minimises the pane to its strip and gives focus to the tree;
  `F12` from anywhere comes back (`backToPane`).
- **The pane keeps a bounded history of its VT stream (256 KB)**, replayed
  on restore, since the proxy keeps no copy of the screen. ConPTY also
  repaints a running program on resize.
- A program that ends while minimised brings its pane back.
- Ctrl-C during a PowerShell command (no program in the pane) stops it:
  Ctrl-C arrives as a key, and the input thread calls `PromptLine.Stop`.

Verified through wmux:
- `dir` and a `Select-Object` table appear in the pane;
- a 25-step `cmd /c for … ping` build ran in the pane; `F12 m` minimised
  it, the tree cursor moved meanwhile, and `F12` brought it back at step 13
  and still running.

Gotchas:
- type-ahead right after `x` can still be lost to PwrZTree's input reader;
- `SendKeys` from the screenshot tool sometimes misses the window; the
  demo's `-Execute` opens the prompt at the start for screenshots.

Not built yet:
- the taskbar and windows (next section);
- mouse reports for a program in this pane (mouse reporting is off while
  the prompt shows);
- scrolling back through the pane's history with the wheel;
- the current item as a variable.

## Windows and the taskbar (built 2026-10-16)

User:
- "We need a full windowing system, and a 'MacOS' style BAR of active
  'jobs/apps' by default shows in the top, but we should configure this for
  bottom-center, or bottom-right (like Windows 7)";
- "windows must have small buttons to close and minimize, and the borders
  inside the terminal must be resizable, but windows cannot be moved, only
  the internal borders can be resized"; "Use MacOS style"; "And a button for
  'fullscreen' for each window";
- "every Log PSDrive must have a context pop up menu of the running jobs,
  each menu item represents a job and each menu item has a progress and
  state indication ... if my build is red the menu item must represent the
  failed build";
- "The Log command should display the Get-PSDrive results. ViewModel must
  point to the psdrive object";
- "The env: should use listview, but registry can still use a TreeView.
  variables and functions can use a TreeView".

The Widgets parts (`src/ShojiTty.Controls/Windows`):

| Part | Does |
|---|---|
| `Window` | **macOS title bar:** three lights on the left (red close, yellow minimise, green full screen); coloured on the active window (`IsFocusWithin`), grey otherwise; the title centred, a `Status` on the right. The content fills the rest. A click on a light raises `Command`; the window only asks. `TaskTitle` is its short name on the taskbar. `State`, `Percent` and `IsFinished` feed its taskbar entry. |
| `SplitContainer` | **Tiling.** Children side by side (`Columns`) or stacked (`Rows`), a one-cell border between neighbours. **A `Window` stacked below another child uses its title bar as that border** (user: the extra `───` row was wasted space): no row is spent on a line, and the title bar is dragged anywhere except on its lights, which stay buttons. **Windows cannot be moved; the borders are dragged with the mouse:** a press on a border captures it, moves resize the two neighbours, never below `MinimumSize`. A child sized 0 takes what is left; when every child is sized, sizes scale to the space. A hidden child gives its space away. `Insert` and `PreferredSize` let a window return to its exact tile. |
| `TaskBar` | **One row.** `Position`: `Top` (the default, macOS: entries on the left, the clock on the right), `BottomCenter` (Dock), `BottomRight` (Windows 7). Each entry has a light in the OSC 9;4 colours (running cyan, failed red, warnings yellow, done green, idle white), its title, an eighths bar for a known percent (`…` when unknown), and `▾` when it has a `Menu`. Clicking an entry raises `Activated`, or opens its menu. |
| `Desktop` | The screen: the taskbar (top or bottom row), `Root` (the tiles) and a `Footer` (ZTW's command menu). It carries out the lights: **minimise** (hidden, entry dimmed, focus moves on), **restore** from the taskbar, **full screen** (the window leaves its tile for the whole screen and goes back to the same index and size, focus kept), **close** (asked of the host with `CloseRequested`; unhandled, it minimises, as on macOS). Its entries are its windows' plus `MoreEntries` (the logged drives). |
| `MenuItem.Light` / `Detail` | A state light before the label and text on the right: a job's state and progress in a drive's menu. |
| `Element.Insert` | A child at an index (for a window coming back from full screen). |

**The demo** (`tools\Show-LiveTree.ps1`, `-TaskBar Top|BottomCenter|BottomRight`):
- **The layout:** the taskbar; the **Directory window** and Info on its
  right; the command menu in the footer. Mouse reporting is `Drag`, so
  borders can be dragged.
- **The file window is a control inside the Directory window, not a window
  of its own** (user: "it must be a control inside the directory window,
  it can be resized, but not closed"). The Directory window's content is a
  `SplitContainer`: the active drive's tree above, the file list below. The
  border between them is dragged like any other, but the file list has no
  title bar, lights or taskbar entry. Expanding (Enter on a folder) hides
  the tree half. The window's status shows both ordinals
  (`4/15 · n 1/9`).
- **Log (`L`) takes a drive's letter as ZTW's does** (user, 2026-10-28): a
  one-letter drive's letter is its menu key, so `L` then `S` logs `S:` with
  no Enter; longer names (`Env:`, `HKCU:`) are reached by typing their
  first letter. `Alt+F` (the list's format) works from the tree too.
- **Log (`L`):** the session's drives, `Get-PSDrive`, in a menu. Each item's
  view model is the `PSDriveInfo` itself, with its `Free` (an ETS property
  of the PSObject) as detail. Choosing one logs it: a `LoggedDrive`
  (`PSDriveInfo`, its own `TreeModel`, `TreeView`, `TreeController`,
  `LiveTree`, `Operations` and jobs). The Tree window shows the active one.
- **Every logged drive is a taskbar entry (`C: ▾`):**
  - it is lit by its most severe job (failed > warnings > running > done);
  - its menu is "Tree of C:" (switch to it), then one item per job with a
    light and its progress or state (`▅ 62%`, `failed`, `warnings`,
    `done`), so a failed build is red;
  - choosing a job shows its state (and first error) in the status line.
- **Drives shown as a list:** `Env:` (a `listProviders` set, data). Its
  items fill the Files window and there is no tree. Registry, `Variable:`
  and `Function:` keep the tree.
- **E and x are windows** at the bottom of the desktop, full width (a
  frameless `TerminalPane` inside a `Window`):
  - their F12 commands map to the window: minimise, full screen (z or f);
  - the red light kills the editor, or closes the console (not while its
    prompt is open);
  - the eXecute console stays after Esc, keeping its transcript, until its
    red light;
  - the command menu (the footer) is hidden while the prompt is open, so
    the console reaches the last row.
- **The panes follow their windows:** after each frame,
  `PaneSession.FollowBounds` notices a resized, moved or full-screen window
  and gives the program the new size; the console's scroll region follows.
- `Guarded` catches a failing command: status line, and the full exception
  in `$env:PWRZTREE_DEBUG`.

Gotchas:
- **Session scopes close in reverse order.** A frame drawn just before the
  prompt opened the scroll region (the console was resized), and closing
  the mouse scope after it threw; then the alternate screen failed to
  close, hiding the first error. Give the mouse and hidden-cursor scopes
  back *before* drawing.
- **A `PaneSession` created before the first layout has a 0-row pane**: the
  proxy starts at one cell, and `FollowBounds` or `Run` set the real size.
- `Env:` lists the user's environment (including secret names): no
  screenshots of it in PRs.
- **The mouse works while the eXecute prompt is open** (fixed 2026-10-16;
  see "PwrZTree owns the input while the prompt is open" below).
- **Never test with the user's real mouse.** A probe that moved the cursor
  and clicked (`SetCursorPos`, `mouse_event`) hit another application
  because the Windows Terminal window had not come to the front, and its
  screenshot captured that application. Test through wmux, typing SGR
  mouse reports as text, and ask the user to confirm in their terminal,
  with `$env:PWRZTREE_INPUT_LOG` set if needed.

### The terminal's window is resized (built 2026-10-24)

User: "We need to implement window re-size".
- **Polled**, as rule 3 says (SSH forwards a resize, and there is no
  portable event): the UI's 120 ms timer reads `Console.WindowWidth` /
  `WindowHeight` (`SessionMode.FollowWindowSize`). On a change the
  terminal's model (`Terminal.Resize`), the screen, the desktop and the
  surface take the new size, the next frame is drawn whole
  (`SurfaceRenderer.Invalidate`: the terminal may have reflowed or cleared
  the screen), and the panes and the console's scroll region follow their
  windows as for a dragged border.
- **Tiles give way in proportion** (`SplitContainer`): in a smaller
  window the children with a size (the file window, Info, a console)
  shrink so the others keep `MinimumSize`; their sizes come back when it
  grows. Before, the tree could be squeezed to nothing.
- **A prompt that is reading is read again.** What PSReadLine draws is not
  in the pane's history, so the pane's redraw for the new size erased the
  prompt: the read is interrupted as by a click elsewhere and started again
  at once where the output ends (`_promptAgain`); PSReadLine shows the
  half-typed line again by itself.
- Smaller than 40x10, the screen says how big it must be instead of laying
  out windows that cannot fit.
- Verified in a real Windows Terminal (`Save-TerminalScreenshot.ps1
  -Resize w,h` resizes only the window it opened): grown and shrunk, with
  the tree, with an eXecute prompt open (prompt back after the resize), and
  in the viewer. wmux cannot resize a session.
- **`$PSStyle` is one for the process** (found by a flaky test): an eXecute
  command sets `OutputRendering = 'Ansi'` while it runs, so anything
  formatted meanwhile in another runspace (the viewer's records, a registry
  value's properties) came with colour codes, shown as `·[32;1m`. Formatted
  lines are now reduced to plain text (`ForeignText.WithoutEscapes`,
  spacing kept); a test forces Ansi and checks.

### Layout: Measure and Arrange, WinUI's names (built 2026-10-25)

User: "please have a proper measure and arrange", "Use WinUI names".
- `Element.Measure(Size)` → `MeasureOverride` sets `DesiredSize`;
  `Element.Arrange(Rect)` → `ArrangeOverride(Size)` places the children.
  `Screen.UpdateLayout()` runs both from the root, before every render;
  `Render` only draws. `Desktop` arranges the taskbar, `Root`, the footer
  (its measured height, at most `FooterRows`) and full-screen windows;
  `SplitContainer` its tiles; `Window` its content under the title bar.
- **`LayoutUpdated`** fires when an element's screen rectangle changes.
  A pane follows its window there (`PaneSession.FollowBounds`: the
  program's new size, the console's scroll region), never by checking
  after a frame was drawn: a pane drawn at its old place after a resize
  wrote past the terminal's edge.
- **The console's place follows the window's shape** (user: on 32:9 the
  right half, on 16:9 the bottom half, "dynamic if the size changes"):
  `SessionMode.ArrangeTiles` puts the consoles beside the Directory window
  when the window is wider than 2.2:1 in pixels (`CellPixelSize`, else
  10×20), else under it, half the screen.
- **The tiles are a `Grid` with a grid inside** (built 2026-10-29; user:
  the viewer "occludes the execute window, it should not", "use Grid like
  in winui", "use Xaml rules like * char", "don't break the layout rules
  for 32/9 and 16/9").
  - **`Grid`** (Widgets): WinUI's names (`RowDefinitions`,
    `ColumnDefinitions`, `GridLength`, `GridUnitType` Auto/Pixel/Star,
    `Grid.SetRow`/`SetColumn`), lengths written as XAML writes them (`*`,
    `2*`, `Auto`, `22` cells; a list as `"*,22"`).
  - **Children in one cell overlay; the topmost visible one covers the
    rest**: not drawn, not hit, not focusable (`Element.IsShown`,
    `Grid.Covers`), laid out anew when uncovered.
  - Unlike WinUI: a track with nothing visible takes no space; tracks in
    use have a one-cell border the mouse drags (a fixed track takes the new
    size, a `*` one the rest), or a row of windows' title bars as the
    border; with no `*` track the last takes what is left.
  - **The session**: `_tiles` has the browser's cell (`_browse`: the
    Directory window `*` and Info `22`) and the programs' cell (consoles,
    editors: `PlaceProgram`), beside it on 32:9 (`"*,half"` columns),
    below on 16:9 (rows). `ArrangeTiles` only swaps the definitions;
    nothing is taken out of the tiles.
  - **The viewer, and `E` while a program is in view, go in the browser's
    cell**, over the Directory window and Info, never over a console
    (`PlaceViewer`, `EditBesideProgramsAsync`). With no program in view the
    viewer fills the screen as before. Beside a console the footer lists
    the viewer's commands (`VIEW`).
  - `docs/design/grid-viewer-beside-console.png` (32:9),
    `docs/design/grid-viewer-above-console.png` (16:9).
- **Shown again is laid out anew**: hiding an element forgets where its
  subtree was arranged, so a minimised window restored to the same tiles
  still raises `LayoutUpdated`, and its pane clears and replays itself
  (before, the rows kept what was drawn there while it was minimised).
- **`exit` at an eXecute prompt closes the console** (user: "when you exit,
  the prompt/terminal window should also close"), as a terminal tab does;
  Esc on an empty line still leaves it open with its transcript.
- **`dir` with Terminal-Icons garbles in a narrow console** (measured,
  2026-10-25, ConPTY's raw stream): its `Format-TerminalIcons` wraps each
  name in an OSC 8 link and appends a cursor-left by the path's length,
  since PowerShell counts the URL as width. When the table is cut to the
  console's width, PowerShell cuts inside those sequences (`ESC[…`,
  `ESC]8;;C:\…`), and the screen is wrecked before PwrZTree sees it. Any
  console that narrow does the same; a pane is just narrower than a
  full window.
- A pane writes nothing while it is not `Drawable` (hidden, or bigger than
  the terminal), and a frame to a terminal that went away (the relay's
  pipe broke when its window closed) is dropped
  (`StreamTerminalOutput.IsClosed`), so shutting down still closes
  everything.
- **A closed window ends PwrZTree** (fixed 2026-10-27; found when a
  recording's window was closed: the process ran on unseen, holding its
  hidden consoles and `waitfor` anchors, and later runs collided with it).
  The relay's input pipe ends; `StreamTerminalInput` tells its sink
  (`ITerminalInputSink.OnEnded`), the terminal's input completes, and
  `Terminal.WaitForInputAsync` returns false, on which the session leaves.
- **One write to the real console per frame** (user, 2026-10-25; "this
  applies only to the real console": bytes to a program's pseudo console
  are separate). There is no render thread: frames are drawn on the UI
  thread at `UiThread.Idle`, which ends every batch of work (`Run`, `Pump`,
  `RunUntil`). The session holds the terminal (`Terminal.HoldFrames`):
  every transaction (the renderer, a pane's output, the indicator, the
  scroll region) is recorded, the model updated as usual, and `DrawFrame`
  ends with `Terminal.Flush`, one write (wrapped in synchronized output when
  the terminal has it). Queries flush by themselves (their answers depend on
  it); the older prompt path flushes before PSReadLine draws on the console
  itself; disposing the terminal sends what is held with its closing frame.
  The renderer sends nothing for an unchanged surface (it used to send a
  hidden-and-shown cursor). Measured through wmux with
  `PWRZTREE_OUTPUT_LOG`: every write from the UI thread, none cursor-only.
  Two frames can still come 1 ms apart (two batches back to back).

### PwrZTree owns the input while the prompt is open (built 2026-10-16)

The problem: PSReadLine read the console itself, and the UI thread was
blocked inside `ReadLine`. So the mouse had to be off (its reports would
have been typed into the line), and nothing reached the windows until Esc.

**PSReadLine gets its keys from PwrZTree (`PromptInput`, module):**
- PSReadLine reads through its own console abstraction: the
  `_console` field of `PSConsoleReadLine._singleton`, of type
  `Microsoft.PowerShell.Internal.IConsole`, public in 2.1. `PromptInput`
  puts a `DispatchProxy` (`PromptConsole`) there, built at run time with
  nothing compiled against PSReadLine. It forwards every member to the real
  console, except `ReadKey` and `KeyAvailable`, which come from a queue
  PwrZTree feeds.
- PwrZTree's input reader keeps reading (VT input mode, mouse reporting on)
  for the whole prompt. While PSReadLine reads, it sends keys to PSReadLine
  (`Feed`, converted to the `ConsoleKeyInfo` a Windows console reports:
  `ToConsoleKey`).
- **A mouse press or wheel outside the console interrupts the read**
  (`PromptLine.Read(token)` uses PSReadLine's `ReadLine` overload with a
  `CancellationToken`; `Interrupted` says so). The event goes to the UI: a
  window's lights and border drags work while the prompt is open. Moves and
  releases inside the console are ignored, since PSReadLine has no mouse.
- **Resuming:** `x`, a click on the console, or keys typed into the idle
  console (kept and fed after the prompt). The rows the interrupted prompt
  left are erased, and the prompt is drawn again.
- **PSReadLine (2.1) keeps an interrupted line and shows it again by
  itself.** Typing it back in doubled it ("echo halfecho half"), so
  PwrZTree restores nothing.
- **The first key after an interruption was lost.** PSReadLine's key thread
  is still waiting in the proxy for the cancelled read, and drops what it
  gets. `ReleaseInterruptedRead` hands it F24, bound to an empty handler
  while the prompt is open (PSReadLine 2.1 has no `Ignore` function).
- **Never turn mouse reporting off and on while a button may be held.** The
  press that interrupts the prompt is often the start of a border drag. The
  demo re-enabled mouse reporting when the prompt ended, and Windows
  Terminal then reported no motion for that press: the border did not move
  until the prompt was out of the way (user: "drag does not work, if it
  loses focus, then it works"). Mouse reporting now stays on through the
  prompt; only the hidden cursor is reopened, so the session scopes are
  closed in the order they were opened (`hiddenNewest`).
- After an interruption the keyboard goes back to the Directory window, so
  `x` is the command again, not a letter typed into the console.
- `PromptInput` stays installed while the demo runs. Taken out (`Dispose`),
  a read still waiting in it carries on from the real console, so the
  user's own prompt neither loses nor gains a key.
- Without PSReadLine, or if it looks different, `Install` returns null and
  the prompt borrows the console as before (the mouse waits).

Verified through wmux:
- typing reached PSReadLine;
- with `echo half` typed, a click on Info's yellow light minimised Info;
  `x` resumed with one `echo half`, and one Enter printed "half";
- a click in the tree interrupted an empty prompt and moved the cursor;
- the console's border was dragged with the prompt open.

Not built yet:
- **jobs as their own taskbar entries** (each with a window that drills
  into its streams);
- keyboard resizing of borders, and keyboard switching between windows;
- the clock's format, a setting.

### One line between windows, joined where lines meet (built 2026-10-25)

User: "the borders between windows should only be one line, not 2 lines,
either vertically or horizontally", "make sure corners are drawn
correctly", and the missing line above the command bar (ZTW's
`└──┴──┘`).
- **A control inside a window draws no frame of its own**: the window's
  title bar and the split border beside it are its edges
  (`InfoPanel.Framed = false`; its rules span the window).
- **Rules know their arms** (`Canvas.HorizontalRule`/`VerticalRule`,
  `LineArms` on the cell). After the elements are drawn,
  `Surface.JoinRules` (called by `Screen.Render`) gives a rule cell an arm
  towards each neighbouring rule that reaches it and draws the junction:
  Info's rules and the tree/files divider meet the vertical border in `├`
  and `┤`, the border ends on the footer's line in `┴`, crossings are `┼`.
  Lines from different elements join without knowing of each other; any
  other write into a cell makes it plain text again.
- **The footer sits under a line** (`Desktop`, one row: the windows'
  bottom border).
- Gotcha: the grey (`BrightBlack`) rules are thin and faint in a
  full-size screenshot; zoom in before deciding a line is missing.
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

## Images in the viewer (built 2026-10-27)

User: "the killer feature ... this will be very flashy and will make
people turn their head and see this is just not a clone". A file whose
viewer shows pictures has its **thumbnail at the Info panel's foot** while
the file window's cursor rests on it (user: "less wasted real estate"),
and **`V` shows it full screen**: the picture is what the viewer shows by
default when a plug-in takes the extension, not an option of its own (user:
"there should not be Raw option, don't create a new option"). The viewer's
own lines are always there (user: the hex and ASCII views, "those always
present"): under the picture its status line (the file, the zoom) and its
VIEW command line (Alpha, Dump, Hex, Wrap, the zoom keys, Open, Quit;
`O` is the file window's Open, `Start-Process` on the file: user,
2026-10-28, "the image viewer needs the &Open command"; what it did is
on the viewer's status line after the zoom, red when it failed, since the
viewer covers the session's status line: `ImageView.Notice`); a mode's
letter shows the file in that mode, and in the text view the letter of the
mode it is in goes back to the picture, as a mode's letter again goes back
to the mode before it. A video plays in both: a frame a second in the
thumbnail, five full screen (user: "decode frames at 1 or 5 fps").
`docs/design/image-thumbnail-video.png`, `docs/design/image-viewer-svg.png`,
`docs/design/image-viewer-picture.png`, `docs/design/image-viewer-hex.png`, `docs/design/image-viewer-zoom.png`.

- **The library: SkiaSharp** (MIT; user, 2026-10-28, "SkiaSharp is fine"),
  the 2.88 line PwrSvg uses. Its assembly version is 2.88.0.0 for every
  patch, so whichever of the two modules loads first serves both.
  - **Not ImageSharp:** it was first (managed only), but 4.x checks for a
    Six Labors license key when it builds (an error in Release, which
    `build.ps1` builds; only a warning in Debug, so the tests passed), and
    the free key is for public open-source repositories; this one is
    private. 3.1 needs no key but has open high-severity advisories.
  - **Its native library ships per platform** under `lib/runtimes/<rid>/native`
    (about 70 MB for all of them; Linux takes `NativeAssets.Linux.NoDependencies`,
    no fontconfig, since no text is drawn). A module has no .deps.json, so
    pwsh does not look there: `NativeLibraries` answers the load context's
    `ResolvingUnmanagedDll` (only after its own probing fails, so a library
    PwrSvg already loaded is used). Verified on Windows and in WSL.
  - SkiaSharp has no quantizer: `PictureQuantizer` keeps the exact colours
    when there are at most 256, else a median cut of a 5-bit histogram with
    Floyd–Steinberg dithering.
  - PwrZTree has its own Sixel encoder, not trackd's **Sixel** module's
    terminal code, which writes queries to `Console` and reads the answers
    with `Console.ReadKey` (it would race PwrZTree's input reader) and
    returns escape sequences as strings (only the Vt layer has them).
- **Terminal:** `TerminalImage` (at most 256 colours, made once, so the
  renderer tells a new picture by reference and encodes it once:
  `VtSixel`); `Canvas.Image(area, image)` places it over cells, which are
  reserved; `SurfaceRenderer` sends it only when it is new in its place
  (`WriteTransaction.DrawImage`). A picture partly covered (a menu over it)
  cannot be cut: it is not drawn, and its cells become blanks that erase
  it. A Sixel image must end above the screen's last row (it would scroll).
- **Widgets:** `ImageView` draws Sixel where the terminal says it can (DA1
  has `4`), else half blocks (`▀`, two pixels a cell, 24-bit colour; seen
  through wmux, whose conhost has no Sixel). `PixelSize` is the size to
  make the picture at (`CSI 16 t`'s cell size, else 10×20); `Caption`
  gives the full-screen picture the viewer's status and command lines,
  which also keep it off the last row. `InfoPanel.Preview`:
  square in pixels, in what the lines leave or half the panel, whichever
  is more (a file's own list view can fill any panel), none below 4 rows.
- **Module:** a viewer with `Show = 'Image'` has an `Image` script, run with
  `$Path`, `$Width`, `$Height`, `$Fps`, that writes pictures: a path, a
  stream or bytes of an image file (each frame of an animation), or
  `@{ Width; Height; Rgba }`. `ImageFrames` runs it in a runspace of its
  own (never the UI thread), with the entry's `Module` imported there;
  `PictureDecoder` decodes (a JPEG scaled while read), turns it by its
  EXIF, fits it on the theme's background and quantizes it; frames are
  paced (the pipeline waits, so a video is decoded only as fast as it is
  shown). `ImageFeed` keeps an `ImageView` fed and starts again when its
  size or background changes (a border dragged, another theme). The
  thumbnail waits for the cursor to rest 150 ms: holding Down reads nothing.
- **Shipped viewers** (`Viewers.psd1`): `Image` (SkiaSharp's formats, read
  by PwrZTree), `Svg` (plug-in `PwrZTree.Svg.psm1`: PwrSvg's
  `ConvertTo-Png` at the width shown, sharp at any size), `Video` (plug-in
  `PwrZTree.Video.psm1`: ffmpeg decodes `fps=$Fps`, scaled
  and padded, as raw RGBA). ffplay plays in a window of its own and cannot
  draw in a terminal.
- The demo's sandbox has a `media` folder made up on the spot (an SVG,
  and with ffmpeg a test pattern, a Mandelbrot set, a video zooming into it).
- **Windows Terminal showed the first frame after a picture only once more
  output came** (measured 2026-10-27: after `h` the hex view stayed hidden
  until a key scrolled it; the frame was sent, and written straight to
  Windows Terminal, by any route tried, the same sequence showed at once).
  `SurfaceRenderer.PictureRemoved` says a render took a picture off the
  screen, and the session draws everything again 200 ms later.
- Gotchas: **PwrSvg's manifest computes its root module and exports `*`**,
  so `Get-Command ConvertTo-Png` finds nothing until it is imported, and
  `Get-Module -ListAvailable` takes seconds (a viewer's `Test` runs on the
  UI thread): the entry tests for a `PwrSvg` folder on `PSModulePath`.
  `ConvertTo-Png` hands its stream over at its end: it is rewound. A
  plug-in's path is written as its parts, joined for the platform: a
  written separator broke it on Linux.
- Not built: the Kitty and iTerm2 protocols, a thumbnail cache and the
  operating systems' caches, EXIF previews, HEIC (SkiaSharp reads it only
  where the platform's codec is built in), ffplay to play with sound.
- **Zoom and move** (user, 2026-10-27: "+ - show zoom in and zoom out and
  arrow keys should move around the image"): in the full-screen view `+`
  (or `=`) and `-` step through 100% to 800% (`ImageView.ZoomSteps`), the
  arrows move a quarter of the view at a time and stop at the picture's
  edges, Home shows it whole; the status line says the zoom, the command
  line the keys. The mouse too (user: "does mouse wheel zoom and move click
  move work?"): the wheel zooms a step keeping the point under the pointer
  in place (`ImageView.ZoomAt`), a left-button drag moves the picture with
  the pointer (`Drag`). The wheel was verified through wmux; the drag only
  by tests, since a wmux capture is text.
  The part in view is made, not enlarged: the viewer is asked for the
  picture at the view's size times the zoom (`PictureDecoder.Enlarged`, at
  most 8192 px a side), so an SVG is drawn wider and a JPEG decoded at more
  pixels, and `PictureWindow` cuts the view out. A video starts again from
  its beginning when the view changes.
- **Moving does not read the file again** (user, 2026-10-28: the arrows
  seemed to block the UI thread). They did not block it, but each press
  started the viewer again (read, decode at the zoomed size, reduce the
  colours: 180–600 ms), and each press cancelled the one before, so held
  arrows showed nothing until they stopped. Now `ImageFrames` keeps a
  still's decoded frame (`PictureFrame`) and `ImageFeed` asks it for the
  moved view (`ImageFrames.Move`, off the UI thread, only the latest
  window asked for is made next); another zoom, a video or an animation
  still starts the viewer again. The quantizer lost its per-pixel
  allocations and the median cut's rescans (2–3x faster). A picture
  replaced in the same place is no longer a `PictureRemoved` (it sent
  every new picture twice, 200 ms apart). Measured in Windows Terminal,
  debug build: four quick Rights, the last picture 44 ms after the last
  key; the UI thread's part of a full-screen picture is the Sixel
  encoding (~27 ms) and the write (~28 ms for 1.4 MB).
- **Open: a thumbnail sometimes stays unseen in Windows Terminal**
  (measured 2026-10-28, with ImageSharp and with SkiaSharp alike, 1 run in
  3): the output log has the frame with the Sixel, sent 100 ms after
  "reading…", but 18 s later the window still showed the frame before
  "reading…", until the next output. The same logged frames replayed
  through `ConsoleRelay` at their pace showed at once, so the bytes and the
  relay are right; what differs in a live session is not found yet.

## The file window (built 2026-10-16)

ZTW's display modes were observed in the running program and are in the
spec (§1.2.3, "Observed"): Alt-F cycles Name (multi-column, 18-cell name +
extension), Name+size+attributes (multi-column, 23-cell name, 13-cell size
with separators, attributes), Details (one column, + date and time
`2026-09-26  6:00:00 pm`) and Long name (`name.ext`). Multi-column lists
fill **column by column**; Left/Right move a whole column. Also F7
Autoview (list narrows, the file's contents beside it: where thumbnails
will go) and Ctrl-F7 Megaview (one summary line per file), not built yet.

MVC, like the tree:
- **Model** (`PSItemListModel`, Widgets): a container's `PSItemEntry`s from an
  `IPSItemSource`, sorted (`PSItemSort`: name, extension, date, size,
  unsorted; descending). A new `LoadAsync` cancels the read in progress, so
  a list that arrives late for a folder already left is dropped. States
  None / Loading / Loaded / Failed, shown as "Not logged", "Reading…",
  "No files", the error in red.
- **View** (`PSItemListView`): the four formats; column 0 the gutter (tag marks), names from column 1; the cursor bar; names are
  hyperlinks (`Links`). A provider with values and no sizes (Env:,
  registry values) shows the value instead of size and attributes, in one
  column.
- **Controller** (`PSItemListController`): Navigate Up/Down by item,
  Left/Right by column; Home/End/PgUp/PgDn (ZTW: first to the screen's
  edge); Alt+F format; wheel scrolls (by columns when multi-column); click
  selects; Enter or double-click raises `Activated`.
- **Source** (`ProviderPSItemSource`, module): `Get-ChildItem` leaf items in
  the `ProviderSpace` (off the UI thread), with PowerShell's `Mode` read
  there (an ETS member); for a **registry key, its values** (spec §5.1),
  `(default)` included, with their kind as attributes.
- **Layout** (demo): the small file window under the tree, sharing the
  frame (`WindowFrame.JoinedAbove`, the panel's `LeftJoins`), the sort
  label (`n`) on the divider and the ordinal (`1/9`) on the bottom border
  (`BottomLabel`); it follows the tree's cursor. Enter opens the expanded
  window (the tree hidden), Enter or Esc returns. The panel then shows the
  folder's statistics and the current file through its list view.
- **Tagging** (observed in ZTW): the gutter holds a bright magenta `♦`;
  the name keeps its colour (ZTW's yellow names there are its per-extension
  colours, not tags); the cursor bar covers the gutter, the diamond taking
  the bar's colours; the ordinal reads `┤2 34/91├` (tagged count, a space,
  the ordinal) once anything in the list is tagged; the panel adds
  `Tagged` Files/Bytes. Keys (`PSItemListController`): `T`/`U` tag/untag
  and move down, `I` flips the current tag and moves down (ZTW first asks
  tags or filespec; no filespec yet), **Space flips the current tag and
  moves down** (user, 2026-10-16: a departure from ZTW, where Space only
  moves down; in the demo's tree Space tags the folder's files unless all
  are tagged, then untags them), Ctrl-T/Ctrl-U the whole list,
  Ctrl-I inverts it. **Open: Ctrl-I is Tab on the wire** (VT sends both as
  `0x09`); it only works in terminals that encode modified keys. Pick
  another default or wait for a keyboard protocol. In the tree (demo
  only), `T`/`U` tag the folder's files and move to the next folder.
- **Only a logged folder lists its items** (user, 2026-10-28: "in the
  original ztw, when an item container has not been loaded (it has the +)
  then the file list does not load until the user hits the enter key or +
  key ... If the user hits the - key then the files/items are unloaded").
  `SessionMode.FollowFiles` is the one place that decides: the active
  drive's cursor on a folder not logged shows "Not logged"; logging it
  (Enter, `+`) lists its items (the model's `Changed` for the cursor's
  node); releasing it (`-`) clears the list. The folder PwrZTree starts in
  is logged at start, as ZTW's is.
- **A container is read a viewport at a time** (user, 2026-10-28: "a ship
  blocker for v1.0"; "it must be general: `Get-ChildItem | Select-Object
  -Skip $IndexStart -First $Size`"). `PSItemListModel` keeps `IndexStart`
  and `Size` (the view's viewport, `SetViewport` as it draws); the first
  viewport is read at once (`FirstViewport`, 200), and the next one when the
  viewport nears the end of what is read, one viewport ahead.
  `ProviderPSItemSource` runs that one query on every provider, in the
  global space; `-First` stops `Get-ChildItem` once it has the viewport. The
  script writes the items only; their paths, names and Mode text are worked
  out in C# (it wrote three objects an item before, and returned nothing
  until the whole container was read). What needs every item reads the
  rest first (`CompleteAsync`): End (the cursor follows the end as items
  come), a sort by anything but the name, Ctrl-T/U, Alt-I, the tree's
  T/U/Space; counts read so far carry a `+` (the Info panel, `200+` on the
  window's ordinal). Measured in Windows Terminal on 30,000 items: the first
  200 shown 250 ms after `+`, End at once, all of them 1.3 s later.
- **The list's names are PowerShell's** (user: "DO NOT USE
  File/Directory/Folder, instead use the proper PowerShell abstractions";
  "Window is a confusing term, ViewPort is a better name"): the folder
  `Widgets/PSItems`, `PSItemListModel`, `PSItemEntry`, `IPSItemSource`
  (`GetPSItemsAsync`), `PSItemListView`, `PSItemScope.Container`... and on
  screen "Items", "Containers", "No items". `FileInfo`, `DirectoryInfo` and
  `FileSystemInfo` stay where the code handles the FileSystem provider
  itself (its size, date and Mode). Not renamed yet: the theme roles
  `Folder` and `File` (data in `Theme.psd1` at every level).
- **ZTW's statistics, counted by the tree's own read** (user, 2026-10-28):
  `ProviderTreeSource` counts a container's leaf items and adds up their
  `Length` in the pass that finds its containers (a registry key: its
  `ValueCount`), kept per container (`TotalsOf`). The panel shows `{KIND}
  Statistics` (user: "for a disk the correct word is volume"; the kind is
  `InfoSections.KindOf`: VOLUME, HIVE, STORE, else CONTAINER, also on the
  drive's line): Logged (every logged container of the drive), Matching,
  Tagged (`$Tagged`'s items and bytes), Current Container; and the list's
  ordinal shows the container's real total (`1/24,877`) while only a
  viewport of it is read. A logged container not counted yet adds a `+`.
- **The sort label is on the border above the list** (user, 2026-10-28:
  `---|n W|-`): `SplitContainer.SetBorderLabel` joins `┤n├` into the
  border's far end, as ZTW's `┤n W├`; with the tree hidden (Enter) it is on
  the title bar with the ordinal. The manual's second letter is `p` in Path
  mode; ZTW's `W` is not described there, so nothing stands for it yet.
  The ordinal shows the counted total at once (`1/30,000`, verified with
  only the first viewport read). General messages say container and item
  list; Delete, Prune and the clipboard keep the FileSystem's words.
- **The command menu lists every command that works, and only those**
  (user, 2026-10-28): the letters alphabetically over two lines, the keys
  (Enter, F1, F3, F9, F11, `+ * -`, Alt+F, Alt+S, Alt+Q...) on the third, as
  ZTW's; the Ctrl and Alt variants are on F1's list (ZTW shows them while
  the key is held, which a terminal cannot report).
- **Details is laid out as ZTW's** (user: "all file parts after basename are
  shift to the right"): the name on the left, the extension, size,
  attributes, date and time a block against the right edge; the name column
  takes what is left (it used to be the longest name's width, which moved
  the fields as longer names were read). And **the size column widens** to the widest size listed (ZTW's 13
  cells at least; 40,216,813,568 ran into the extension).
- **Fixed with it: the list lost its folder.** Every logged drive's
  `CursorMoved` and live-tree `Refreshed` loaded *its* cursor's folder into
  the one shared list, so another drive's cursor moving (a `cd` in its
  console) or a job refreshing another drive's folder replaced what the
  active drive showed. Now only the active drive's cursor counts.
- Not built yet: filespec, sort keys (Alt-S), Branch/Showall/
  Global, Autoview, Megaview, Shift-Left/Right for the extension column,
  resizing the small window, live updates of the list from jobs (it is
  re-read when a job changes the cursor's folder).

## Streaming converters: `Convert-FromJson`, `Convert-FromXml` (built 2026-10-24)

User: the viewer must handle files of any size, "Get-Content has -tail and
-first, we should be able to use that to stream a large file, and same for
xml and json", then "provide two new cmdlets Convert-FromXml and
Convert-FromJson that stream automatically". Measured first (pwsh 7.6.8):

| Read | Time |
|---|---|
| `Get-Content -TotalCount 50` / `-Tail 50`, 500 MB text | 17 ms / 8 ms |
| line 2,500,000 via `-TotalCount ΓÇª \| Select -Last 50` | 6.5 s (0.76 s with `-ReadCount`) |
| the provider's content reader, `Seek` to 50% (`InvokeProvider.Content.GetReader`) | 16 ms |
| `ConvertFrom-Json`, 33 MB array, first object | 3.3 s: it **buffers all input**, even JSON Lines |
| `Select-Xml -Path`, 99 MB, first item | 1.7 s and +778 MB: it loads the whole document; there is **no `ConvertFrom-Xml`** |
| `XmlReader` / `JsonSerializer.DeserializeAsyncEnumerable`, first item | 3 ms / 10 ms, flat memory |

So the viewer pages text with the provider's seekable reader, and the module
has two cmdlets (`TextStreamCommand` base, exported):
- **`Convert-FromJson`**: `ConvertFrom-Json`'s objects (`PSCustomObject` or
  `-AsHashtable`, `Int64`/`BigInteger`/`Double`, ISO date-times with a time as
  `DateTime`, `-NoEnumerate`, keys differing only in case fail), each element
  of a top-level array and each value of JSON Lines written as soon as it is
  complete (`JsonValueReader`: `Utf8JsonReader` over a buffer holding only the
  value being read; each value then parsed by `JsonDocument`).
- **`Convert-FromXml`**: `XmlElement`s, as `[xml]` gives them: the document
  element's children, or `-Element name` at any depth (`XmlElementReader`).
  `XmlReader` pulls text and the cmdlet pushes it, so the reader runs on its
  own thread **as a coroutine**: it runs only while the pipeline thread waits
  for it, and hands over batches, so no element is touched by two threads.
  DTDs ignored, no external entities.
- Input: the pipeline (all input one document; `-ReadCount` batches bind as
  arrays) or `-Path`/`-LiteralPath`/piped items (each file a document, read
  through the provider's content reader 1000 lines at a time, so any content
  provider works, `Env:` too). A parse error fails a pipeline document; a bad
  file is reported and the next is read. 99 MB XML, 2M elements: 3.1 s,
  +29 MB peak; `ConvertFrom-Json` on the 33 MB file peaked at 1.9 GB.
- **Lines, not bytes:** `Get-Content -AsByteStream -ReadCount` gives boxed
  bytes, 6.4 s per 100 MB against 0.19 s by lines. The price: a file that is
  one huge line (minified JSON) is held whole (33 MB file: 462 MB peak), and
  XML is decoded as `Get-Content` decodes it (BOM, else UTF-8), not by its
  declaration.
- Gotchas found: `_batch.Add(Read())` evaluates `_batch` before the call, and
  reading may hand the batch over: one element per chunk was lost. And
  `XmlDocument.ReadNode(reader)` reads on to the next node, so the last
  element of a chunk waited for the next chunk; read a `ReadSubtree()` instead.

Viewer notes (2026-10-24):
- A database file opens through the user's **PwrSqlite** provider
  (`Mount-SqliteDatabase`, then logged like any drive). PwrZTree may depend
  on PwrSqlite (user).
- **Detection:** PwrSqlite's `Test-IsSqlite` (being written by another
  agent), not PwrZTree's own check of the file's header.
- One big JSON or XML document is browsed through these cmdlets.

## The viewer (built 2026-10-24)

User: "This is important, do it" (the viewer, for 1.0). ZTW's internal
viewer (spec §3.8), on any provider and any size.

- **Model** (`ViewerModel`, Widgets) over an `IByteSource` (`Length`,
  `ReadAsync(offset)`): a page of rows, never the whole file. **No line
  index:** a row is found from its neighbours (the next line end forward,
  the previous one backward), so a move costs what is on screen wherever it
  is. A 64 KB block cache serves the page; scans (1 MB chunks) go to the
  source. A line longer than `MaxLineBytes` (64 KB) shows its start, then
  `…`; moving past it scans to its end, saying so after 4 MB
  (`Activity`, percent; Esc stops).
- **Line numbers** are counted from the last known one when the move is
  within 8 MB, else from the start in the background ("Line … (counting,
  34%)"); a 14 MB log counts in a fraction of a second.
- **Modes** (spec §3.8.2): Alpha (sideways scrolling), Wrap (rows that
  never split a character), Hex (16 or 8 bytes a row), Dump; the same
  letter again goes back to the previous mode. Encoding from the byte order
  mark, else UTF-16 by its zeros, else binary (opens in Hex) on any NUL,
  else UTF-8 if valid, else Latin-1; `c` cycles it. Tab width cycles 2, 3,
  4, 6, 8.
- **Search** (spec §3.8.5): `f` from the start, `b` from the end, `/` `s`
  down from the page, `\` up, `+` `n` next, `-` `N` previous, Space the
  same way (pages down before any search); F2 matches case. Chunks are cut
  at a line end (matches never span one), else at a character with an
  overlap. The hit is shown three rows down (VHITC colours), other matches
  on the page in VHITO.
- **Go to** (`g`, `o`, or a digit): a line number, `0x…` an offset (any
  number in Hex and Dump), or `n%`.
- **Nothing in a file reaches the terminal as a command:** C0, DEL, C1 and
  Unicode format characters (bidi overrides, zero-width) are drawn as `·`
  (`LaidOutLine`).
- **Prompts** (`LineEditor`, Widgets): the search and go-to lines are drawn
  on the viewer's status row; Up/Down recall **PowerShell's history**
  (PSReadLine's `GetHistoryItems`), and an accepted line goes to PSReadLine's
  history and `Get-History` (`PromptHistory`; rule 5's fallback, since
  PSReadLine cannot read inside the viewer's row).
- **Sources** (`ViewerSources`, module): a FileSystem file is read in place
  (`FileByteSource`: positional reads on a handle shared for read, write
  and delete, so a growing log reloads with F3). **This is a FileSystem
  feature outside the provider cmdlets** (like the watcher): no provider
  cmdlet reads bytes at an offset, and the spec asks for no size cap. Every
  other provider: its content reader (`InvokeProvider.Content.GetReader`)
  in the global space, up to 64 MB ("only the first 64 MB"); objects as
  `Out-String` shows them; without content (a registry value), the item as
  `Format-List *` shows it, with the reason in the status line.
- **Session mode:** `v` in the file window opens it full screen (a window,
  so its red light closes it); Esc or `q` close it, `x` still opens a
  console. `-View` and `-Search` in the demo open it at the start for
  screenshots: `docs/design/viewer.png`.
- Gotcha: **`Get-ChildItem -LiteralPath Env:\` gives items with an empty
  `PSChildName`** in a plain runspace: the file list gave every `Env:` item
  the drive's path. The name is now taken from `Name` when that happens.
- **Structured data is a tree, a table is a grid (reworked 2026-10-26).**
  User: "all viewers of structured data like json, xml, sqlite need to use
  a treeview and not a listview. CSV should use a listview ... display like
  Excel and fix the name of columns in the top row, and use | _ to display
  the text, use underline". The first version (2026-10-24) showed records
  as `Out-String` text (PowerShell's table or list format); it is gone.
  - **Records are objects** (`RecordReader`): `.json`, `.jsonl`, `.ndjson`,
    `.geojson` (`Convert-FromJson`), `.xml`, `.nuspec`, `.resx` and MSBuild's `.*proj`,
    `.props`, `.targets` (`Convert-FromXml`; user, 2026-10-29: "msbuild
    files, but also xml files"; an entry's `Extensions` take wildcards,
    `ViewerEntry.Takes`), `.yaml`/`.yml` (user, same day: "is not xml.
    but it is structured": the **powershell-yaml** module's
    `ConvertFrom-Yaml -Ordered -AllDocuments`, each document, a list's
    elements; skipped by `Requires` where it is not installed; it reads
    the whole file), `.csv`,
    `.tsv` (`Import-Csv`); `.md` is a document (see "Markdown in the
    viewer"); each in a runspace of its own that **pauses once it
    has the records asked for** (`Demand`, 1,000 at first), so a file of any
    size is read only as far as it is looked at. The status line counts them
    ("500 records", "… so far (more as you go)", or the parse error after
    the last good one).
  - **JSON and XML: `DataTreeView`** (Widgets), a `TreeView` over
    `RecordTreeSource`, in the file's order (`TreeModel.SourceOrder`). A
    record, object, list or element opens to its members (`DataValues`):
    properties, `[i]` elements, XML `@attributes`, child elements and
    `#text`; an element of text alone is its text. **The value is beside the
    name** (`TreeItem.Detail`, also on the cursor's row now): scalars as JSON
    writes them (strings quoted, controls escaped), containers by their first
    members (`{ Id: 1, Name: "Ada", Tags: [2] }`). Values are leaves
    (`TreeItem.IsLeaf`: no marker, never read). A file of one object shows
    its members under the file, but one XML element keeps its node (a
    project of one `PropertyGroup` shows the group); XML records are named by their element
    (`book[0]`). Right expands then goes in, Left collapses then goes out;
    the status line has the place as PowerShell reaches it (`[0].Tags[1]`).
  - **Paging:** a container with more children than shown ends in a `…`
    node (`MoreEntries`); the cursor reaching it reads the next 1,000
    (`IPagedTreeSource.More`, then `TreeModel.RefreshAsync`, which keeps
    what was shown), and the cursor moves to the first new one.
  - **Databases: the same tree over the drive** (`ItemTreeSource`, any
    provider): a `Drive` viewer (the shipped `Sqlite` entry: PwrSqlite's
    `Test-SqliteDatabase`, then `Mount-SqliteDatabase`, global, named after
    the file; a drive already mounted from that file is reused; it stays
    mounted, `L` logs it) shows Tables / Views / Indexes, a table's rows
    (1,000 at a time: `Get-ChildItem | Select-Object -First`), a row's
    columns, without the provider's `PS*` properties.
  - **The raw viewer is always there** (user: "dont loose the other binary
    viewers, those should always be available"): every tree and grid has it
    one key away, `R`, or `A` `W` `H` `D` for that mode at once
    (`RawRequested`), a database's file too.
  - **CSV and TSV: `GridView`** (Widgets) over `RecordGrid`, a spreadsheet:
    the column names (the first record's properties) in the top row and the
    row numbers on the left **stay while the cells scroll**; columns are
    divided by `│` and **every row is underlined**, so the grid's lines cost
    no rows; one cell of padding each side; numbers aligned right; widths
    from the header and the first 200 rows, at most 30 (then `…`), so they
    do not change while scrolling. A cell's line breaks show as `↵`. The
    status line is a formula bar: the row, the column's name and the
    current cell's whole text. Arrows move the cell, PgUp/PgDn a page,
    Home/End the row, Ctrl+Home/Ctrl+End the sheet, Tab/Shift+Tab a
    column; a click picks a cell. `docs/design/viewer-grid.png`,
    `docs/design/viewer-tree.png`.
  - `r` switches to the raw text and back (each keeps its place); `q` or
    Esc close.
- **`E` edits what the viewer shows** (2026-10-28; user: "we need to have
  the command &Edit available", then "it should open in the same place
  that shows the file, and replace it", "not put a chrome", and a command
  line "to show the user how to exit from or close this edit session"):
  - Edit is a `RoutedCommand` bound on the viewer's window, for the text,
    tree and grid views, not a picture. The VIEW lines add the host's letter
    commands within reach before Quit (`ViewerCommands.With`), so `Edit` and
    `eXecute` show there.
  - The editor takes the viewer's place: the window's content becomes a
    `TerminalPane` with no chrome, above a one-line EDIT menu built from the
    pane's keymap (`TerminalPaneController.MenuLabels`, which the CONSOLE
    line uses too).
  - `ef` runs in an idle console runspace of the drive. With the console
    takeover, the process is attached to a console made for this edit,
    shown in the pane; no eXecute window opens. Without it, programs are
    routed into the pane.
  - Quitting the editor, or F12 `k` or the red light (which close the
    edit's console), brings the viewer back, reading the file again.
  - Verified by the user in Windows Terminal.
- **`&Text` and line numbers** (2026-10-28; user: "a view as &Text option
  is missing", "the text viewer does not display line numbers (make this a
  toggle option)", then "lines number do not have , comma"):
  - In the tree and the grid, `&Text` (`T`; it replaced `&Raw` on the
    line, `R` still switches) shows the file's text: the raw view, in
    Alpha if it was left in Hex or Dump (`TextRequested`).
  - The text view's way back to the tree or grid is `St&ructured` (`R`;
    user: "&Records is a bad name", and S is ZTW's search).
  - In the text viewer, `L` toggles a gutter of line numbers (`ViewerView.LineNumbers`):
    digits alone, as wide as the page's largest number, a wrapped line
    numbered on its first row, blank while the lines are being counted;
    none in Hex or Dump (they show offsets). The choice carries to the next
    file. Verified by the user. **It is kept for the next session** (user,
    2026-10-31, a bug: "the &Line numbers setting must be remembered"):
    `LineNumbers` in the user's `Settings.psd1`, as the theme is, read and
    written in the configuration space (`ViewerSettings`); `U`'s choice too
    (`SyntaxColors`).
  - Not built: searching in the tree or the grid, sorting or filtering the
    grid.
- (The user first called PwrSqlite's test `Test-IsSqlite`; PwrSqlite ships
  it as `Test-SqliteDatabase`.)
- **`Save-TerminalScreenshot.ps1` sends keys only with `-Keys`** (they go
  to whichever window is in front). Without them the command must end by
  itself: run the demo from a wrapper that stops it after the capture.
- Not built yet: Junk mode, Line mode, bookmarks, Gather, the hex editor, tail mode
  (Ctrl-F3), Ctrl-View of the tagged files, Autoview (F7), images.

## Syntax colours in the viewer (built 2026-10-29)

User: "line colorizers for most programming languages and msbuild and
gradle", then "Start with TextMate, and test it" (phase 1 of the plan;
Markdown and Mermaid come later).

- **`ShojiTty.Syntax`**: TextMate grammars through **TextMateSharp 2.0.4**
  and its bundled grammars (MIT; about 50 languages, Kotlin not among
  them). Its regular expressions are Oniguruma's (`Onigwrap`, a native
  library per RID under `runtimes/`): `NativeLibraries` resolves
  `libonigwrap` as it does SkiaSharp, registered before the first grammar
  (it was registered only by pictures, and the first frame threw
  "Unable to load DLL 'libonigwrap'").
  - `SyntaxCatalog.ForFile(name)`: a configured association by whole
    name (`Directory.Build.props`), then by the longest ending, then the
    bundled grammar for the extension, else none.
  - `TextMateColorizer` maps scopes to `SyntaxRole`s (innermost scope
    first, a prefix up to a `.`): Comment, Keyword, StringLiteral,
    NumberLiteral, Constant, TypeName, FunctionName, VariableName, TagName,
    AttributeName, Heading. 50 ms a line at most.
- **Controls**: `ILineColorizer` (a line and the state it starts in, the
  spans and the state it ends in). `LineColoring` colours a page a line at
  a time, each from the state the line above ended in, cached by offset.
  The viewer keeps no line index, so a page reached by a jump starts
  afresh (a guess, wrong only inside a comment or string) and is coloured
  again once the lines above it are. Lines over 4,096 characters, or cut,
  stay plain.
- **The viewer**: Alpha and Wrap only. Search hits are drawn over the
  colours. The status line names the language. `U` (`Colo&urs`, listed only
  when there is a grammar) turns them off and on, and the choice carries to
  the next file and session (`Settings.psd1`, `SyntaxColors`).
- **Themes**: the roles are foreground-only (`Theme.Syntax(role)` puts them
  on Text's background). `Theme.psd1` gives them to XTreeGold, Dark (VS
  Code's Dark+), Light (Light+) and Light ANSI; the others inherit them.
- **`Languages.psd1`** (every configuration level, merged by `Name`):
  `Grammar` (a bundled language id or a `.tmLanguage.json` next to the
  file), `Extensions`, `FileNames`. The module's level adds MSBuild
  (`.csproj`, `.props`, `.targets`, `.slnx`... on the XML grammar), Gradle
  (`.gradle`, `Jenkinsfile`, on Groovy), PowerShell XML, and **C++** (user,
  2026-10-29: "I need C++"; the bundled `cpp` grammar for sources, headers
  including `.h`, `.inl`/`.ipp`/`.tpp`, and modules `.ixx`/`.cppm`), and
  **MIDL** (user, same day: "Microsoft idl files"; `.idl`, `.odl`, `.acf`).
  No grammar ships for MIDL, so the module has its own,
  `Configuration/midl.tmLanguage.json`: MIDL's keywords, declared type
  names, COM/WinRT types and `[attributes]` (names, GUIDs, strings), and
  inside braces the same again, over the bundled C++ grammar.
  Read again each time a file is viewed.
- **A grammar is warmed up when read** (`SyntaxCatalog`, a line through
  it with no time limit): cold, C++'s first line ran past the 50 ms limit
  and came back half coloured. Found by `LanguageConfigurationTests`.
- Verified in Windows Terminal: people.json in Text, keys, strings and
  numbers coloured, `JSON` on the status line. Not yet run on Linux or
  macOS (the native library). Not built: the background pass that
  colours a jumped-to page correctly without scrolling, Kotlin.

## Markdown in the viewer (built 2026-10-29)

User: "the next phase for a mark down viewer" (phase 3 of the plan that
started with "Syntax colours"; images in Markdown and Mermaid come next).

- **`ShojiTty.Markdown`** (net8.0 + net10.0): **Markdig 1.5.1** (BSD-2)
  parses CommonMark with pipe and grid tables, task lists, strikethrough,
  autolinks, GitHub's heading anchors, footnotes and YAML front matter.
  `MarkdownSource` (an `IDocumentSource`) parses off the UI thread, colouring
  each code block then (a fence's language, front matter as YAML, raw HTML as
  HTML, through any `Func<string, ILineColorizer?>`), and lays the document
  out to a width (`MarkdownLayout`), kept for the last width. The whole file
  is parsed at once (no paging, unlike the raw viewer).
- **`ShojiTty.Controls`** has the model, with no parser: `DocumentLine`s of
  `DocumentRun`s (text, `DocumentRole`, `DocumentEmphasis`, a code run's
  `SyntaxRole`, a link target), `DocumentHeading`s, `DocumentLayout.LineOf`
  for a `#anchor`.
- **The layout:** paragraphs wrapped at words (a word too long is cut);
  headings bold in the heading colour, `═` under level 1 and `─` under 2;
  bullets `•` `◦` `-` by depth, numbers from the list's start, `☐`/`☒` in the
  bullet's place for tasks, the text hanging under its mark; quotes behind
  `┃`, blank rows too; code behind `│`, cut into the next row when too wide;
  tables as the grid draws them (`│` between columns, every row underlined,
  the header bold, columns aligned as the table says, the widest giving way
  first and cut with `…`); `─` for a rule; footnotes as `[n]`;
  images as `[image: alt]` for now. Control and format characters become `·`.
- **`DocumentView` / `DocumentController`** (Controls, `Viewer/`): the
  viewer's status line (the line, the section the top row is in, a notice)
  and VIEW line. Keys as the raw viewer's where they mean the same: arrows,
  PgUp/PgDn, Home/End, Space, the wheel; `F` `/` `S` `\` search the text as
  shown (`N` `+` next, `-` previous, F2 case; PowerShell's history on the
  prompt); `G` lists the headings (a `ContextMenu`) and goes to one; Tab and
  Shift+Tab choose a link, Enter follows it; `T`, `R`, `A W H D` show the
  raw text, `R` there comes back; `E` edits; `Q`/Esc close.
- **Links are the terminal's** (OSC 8): web and mail addresses as they are,
  a relative path as a `file:` link from the document's folder (as the rest
  of PwrZTree, nothing is opened by PwrZTree itself); a `#heading` link
  goes there in the view, by click or Tab and Enter.
- **Module:** `Show = 'Markdown'` in `Viewers.psd1` (`.md`, `.markdown`,
  `.mdown`, `.mkd`, `.mdx`); its `Records` writes the text
  (`Get-Content -Raw`), read whole (`RecordReader.Demand(int.MaxValue)`). A
  fence's grammar is found by `SyntaxCatalog.ForName` (an association's
  name, a bundled language's id or alias, else an extension: `cs`, `C#`,
  `ps1`, `sh`); one that fails to load is said once the document is read.
- **Found with it:** `PromptHistory.Recent` called PSReadLine's
  `GetHistoryItems`, which throws until PSReadLine has read a line (its
  `_history` is made then): in a `pwsh -File` session the first search
  prompt in any viewer ended PwrZTree. It now reads the history only when
  `_singleton._history` is there.
- Verified in Windows Terminal: `docs/design/viewer-markdown.png`,
  `docs/design/viewer-markdown-contents.png` (the headings list).
- Not built: images in the document (phase 4), Mermaid (phase 5), paging a
  huge document while it parses, HTML beyond `<br>`.

## Thumbnails (measured and decided 2026-10-16)

User: "a multi platform way of getting a thumbnail image of a file", fast.
**Decoder: SkiaSharp** (briefly replaced by ImageSharp on 2026-10-27, back
on 2026-10-28 over ImageSharp's license key; see "Images in the viewer").

**Measured** (`tools/Measure-Thumbnails.ps1`, 80 of the user's photos,
160 px target, Windows x64, medians, files already in the OS cache):

| Format | Full decode + resize | Scaled decode (SKCodec) | EXIF preview |
|---|---|---|---|
| JPEG, 4.5 MB | 60 ms | 22 ms (decoded at 256×175) | **1.1 ms** (37 of 39 have one, 256×174) |
| PNG, 208 KB | 8.4 ms | 8.4 ms (no shortcut) | none |

The first, cold read of each file (OneDrive) took 400–800 ms: disk, not
decoding, dominates, so **caching thumbnails matters most**.

**The operating systems' own caches:**
- Windows: `%LOCALAPPDATA%\Microsoft\Windows\Explorer\thumbcache_*.db`
  (`CMMM` records; readable with a shared open while Explorer holds it), but
  the key (thumbnail cache ID) is undocumented: the supported way in is COM
  (`IShellItemImageFactory` / `IThumbnailCache`).
- Linux: freedesktop spec, `~/.cache/thumbnails/{normal,large,x-large,
  xx-large}/<md5 of the file URI>.png`, with `Thumb::URI` and
  `Thumb::MTime` to detect stale entries; documented, plain file reads.
  Thumbnailers for other formats are declared in
  `/usr/share/thumbnailers/*.thumbnailer`.
- macOS: QuickLook's cache (`com.apple.QuickLook.thumbnailcache` under
  `getconf DARWIN_USER_CACHE_DIR`), undocumented; the supported way in is
  `QLThumbnailGenerator` (or the `qlmanage -t` process).
- They matter for what SkiaSharp cannot decode (video, PDF, Office, design
  files): the OS's own handlers made those.

**Native calls are allowed in the images plug-in** (user, 2026-10-16: "as
long as we have all 3 platforms covered with a common api"): one
cross-platform interface, an implementation per platform
(`[SupportedOSPlatform]`, `OperatingSystem.Is…()` guards, CA1416), and no
feature that only one platform has. The core keeps its one-native-call rule.

**Order, cheapest first, first hit wins:** our own cache (keyed by path,
length, last-write time) → the OS cache through its supported interface →
EXIF preview → scaled decode → full decode. Only visible items, as
background jobs, cancelled when they scroll away; decode to the size drawn
(a cell is 10×20 px in Windows Terminal). Output: RGBA pixels, drawn by the
Terminal layer (Sixel where supported, half blocks otherwise).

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

## Decisions

| Decision | Choice | Date |
|---|---|---|
| Implementation | **C# binary module** for pwsh 7 (one assembly, all platforms). Cmdlets, rendering, input and tree scanning in C#; configuration may be `.psd1`. | 2026-10-14 |
| History | Commands: PowerShell's history. PwrZTree's own prompts: ZTreeWin's lists in `ZTW.HST` format at `$PwrZTreeHistoryPath` (rule 5) | 2026-10-14, revised 2026-10-26 |
| Repository | **Private** GitHub repo `HomeOps/PwrZTree` | 2026-10-14 |
| Tag set | Global variable `$Tagged` (live PwrZTree collection) | 2026-10-14 |
| Interaction model | **Session mode** entered by hotkey, with the live pwsh prompt at the bottom; no `Show-`/`Start-` cmdlet | 2026-10-14 |
| v1 scope | Core browser (tree + item list on any PSDrive, navigation, filespec, tagging, copy/move/delete/rename, eXecute with pwsh completion, tagged items to the pipeline, ZTW look) **plus the viewer** (user, 2026-10-24: text and hex at any size, structured JSON/XML through `Convert-FromJson`/`Convert-FromXml`, databases through PwrSqlite). Compare, F9 menu, macros, mirror/graft come later. | 2026-10-14, viewer added 2026-10-24 |
| Archives | **Moved to 1.1** (user, 2026-10-24: "move archives to 1.1"): the provider module below ships after 1.0. | 2026-10-24 |
| Path to 1.0 | 1. session mode in the module (hotkey); 2. hide what does not work; 3. real copy/move/delete/rename/make dir with ZTW's prompts; 4. the viewer; 5. Linux over SSH and macOS; 6. Gallery publishing, tag 1.0. | 2026-10-24 |
| Priorities for 1.0 (user, 2026-10-24) | **The viewer first** ("this is important, do it"). File operations with ZTW's prompts are **low priority** ("low-priority in context"). **1.0 is tested on Windows only**: Linux and macOS (step 5) come after it. **Gallery publishing is delayed.** | 2026-10-24 |
| Platforms verified | **The user verified PwrZTree on macOS and Linux** (2026-10-28: "I have verified in Mac and Linux"), beyond the Windows of 1.0's plan. CI's runs on those platforms have not run since 2026-10-27 (Actions billing), so they are verified by hand, not by the suite. | 2026-10-28 |

### Archives (1.1)

Browsing an archive means treating it as a container in the tree, like a
directory. **Archives are a PowerShell provider** (a `NavigationCmdletProvider`
delivered as a plug-in module, see "Plug-ins"), which is the correct design: `$PWD` can then
point inside an archive like anywhere else (rule 4), and `Set-Location`,
`Get-ChildItem`, `Get-Content` and `Copy-Item` work on archive contents
from the plain prompt, with or without the UI. PwrZTree's UI uses the
provider like any other; it has no archive code of its own.

Open design points for the provider:
- **Addressing:** provider-qualified paths
  (`PwrZTree\Archive::C:\dl\tools.zip\bin`) work with no setup; optionally
  also auto-mounted drives per archive. Pick one before building.
- **Read/write:** v1 read-only plus copy-out; writing into archives
  (`Copy-Item` in, `Remove-Item`, `Rename-Item`) later.
- **Nesting:** an archive inside an archive should open the same way.
- It ships as its own module (e.g. `PwrZTree.Archive`), useful without
  PwrZTree.

## Plug-ins

PwrZTree is a small core plus plug-ins, and plug-ins are ordinary
PowerShell modules. The core knows no file formats; everything
format-specific arrives as a plug-in. Archives are the first one.

| Extension point | What a plug-in provides | Examples |
|---|---|---|
| **Providers** | A PSProvider. Nothing PwrZTree-specific: importing the module makes its drives and provider paths browsable, because the UI works on any provider. | archives (zip, tar), later 7z/rar, cloud storage, SQLite |
| **Viewers** | A renderer for an item: given the item and a viewport (rows, columns, cell pixel size, terminal graphics capabilities), it returns what to draw. Chosen by extension, content type or provider. | text/hex (built in), images, SVG, Markdown, PDF pages |
| **Commands** | Extra keys or menu entries that act on the current or tagged items. | later |
| **Decorators** | Per-item and per-container state shown as badges, name colours and heavy paths (see "Status marks"), computed in the background and refreshed on change. | git (status letters and colours, branch and ahead/behind), later e.g. sync status of cloud folders |

Rules:
- **Plug-ins are configured statically** (user, 2026-10-27: "plug ins are
  configured statically via config files. Psm1 files"): a configuration
  entry names its plug-in (`Module`: a module's name, or the parts of its
  `.psm1`/`.psd1` path from the configuration file's folder, joined by
  `Path.Combine`; user: "use join path and don't hard code / or \"), and
  PwrZTree imports it where the
  entry's PowerShell runs. Nothing is discovered: no module manifest is
  read for declarations (the earlier `PrivateData.PwrZTree` level is gone).
  Providers need no registration at all.
- **Image viewers are the first** (see "Images in the viewer"): `Svg` and
  `Video` are modules of their own (`src/PwrZTree/Configuration/Plugins/`,
  built to `lib/Configuration/Plugins/`), each a function that writes pictures for `$Path` at
  `$Width` x `$Height`, `$Fps` a second.
- Plug-ins are cross-platform pwsh 7 modules like the core, and degrade
  cleanly: a viewer that needs graphics falls back to text when the
  terminal cannot draw images.

### Terminal graphics (for image viewers)

Detect what the terminal supports instead of assuming one: **Sixel**
(Windows Terminal 1.22+, xterm, foot, WezTerm, ...; advertised in the
`CSI c` device-attributes reply), the **Kitty graphics protocol** (Kitty,
WezTerm, Ghostty) and **iTerm2 inline images** (iTerm2, WezTerm). No terminal
draws SVG directly, so an SVG viewer rasterises to a bitmap and sends it in
whichever protocol the terminal supports. Without graphics, fall back to a
character-cell rendering (half-block characters with 24-bit colour), then to
metadata only. Cross-platform with the .NET base library alone: `.zip`
(`System.IO.Compression`), `.tar`, `.tar.gz`/`.tgz` (`System.Formats.Tar` +
`GZipStream`). Formats the BCL cannot read (`.7z`, `.rar`, `.tar.xz`) need a
managed library such as SharpCompress (MIT); decide before adding a
dependency. Extracting a `.zip` goes through `Expand-Archive` so it behaves
exactly like the cmdlet; other formats use the same library that browses
them.

## Provider mapping notes

| Concept (ZTW) | FileSystem | Registry | Env / Variable / Function / Alias |
|---|---|---|---|
| Directory tree | directories | keys | flat: the drive root only |
| File list | files | **values** (properties of a key, via `Get-ItemProperty`) — not child items | the items themselves (`Name`, `Value`) |
| Size / date / attributes | `Length`, `LastWriteTime`, attributes or Unix mode | value kind and data | value length; no dates |

Plug-in providers follow the same shape. SQLite (a plug-in module): the
`.db` file and its tables/views are containers, rows are the items (keyed by
rowid or primary key), and the table's columns are the item list's columns,
so `Set-Location .\app.db\Customers` works and `$PWD` follows the UI there.

## Repository layout

| Path | Contents |
|---|---|
| `src/ShojiTty.Terminal/` | The Terminal library (net8.0 + net10.0): transactions, scopes, terminal model, Vt layer. Independent of PwrZTree and PowerShell; meant to become its own NuGet package. |
| `src/ShojiTty.Pty/` | Portable pseudo console library (net8.0 + net10.0): ConPTY on Windows, `posix_openpt` + `posix_spawn` on Unix, no native binaries. Independent of PwrZTree and PowerShell. |
| `tests/ShojiTty.Pty.Tests/` | Real programs on real pseudo consoles, on every CI platform. |
| `tests/ShojiTty.Terminal.Tests/` | xUnit tests: one per design rule, plus the architecture check (no escape sequences outside `Vt.cs`). |
| `src/ShojiTty.Controls/` | The UI framework (net8.0 + net10.0): element tree, input dispatch, `LogicalFocus`, `UiThread`, commands, themes, windows, generic controls. No PowerShell, never writes to the terminal. |
| `src/PwrZTree.Controls/` | PwrZTree's own controls on it (net8.0 + net10.0): ZTW's tree, item list, panel, menu, prompts, viewer. |
| `tests/PwrZTree.Controls.Tests/` | Tests of those controls, drawn into a `Surface`. |
| `tests/ShojiTty.Controls.Tests/` | xUnit tests for the element tree, routing, focus and the UI thread, plus the layering check. |
| `src/ShojiTty.Hosting/` | The `Application` host (net8.0 + net10.0): terminal, UI thread, input thread, frames, resize. No PowerShell; PwrZTree's session mode and future console apps run on it. |
| `tests/ShojiTty.Hosting.Tests/` | The host on a recorded output and typed input. |
| `src/ShojiTty.Syntax/` | Source colours from TextMate grammars (TextMateSharp, net8.0 + net10.0): `SyntaxCatalog`, `TextMateColorizer`. No PowerShell. |
| `tests/ShojiTty.Syntax.Tests/` | Real grammars on real lines: C#, PowerShell, MSBuild, Gradle, state across lines. |
| `src/ShojiTty.Markdown/` | Markdown documents (Markdig, net8.0 + net10.0): `MarkdownSource`, laid out to a width as Controls' `DocumentLayout`. No PowerShell. |
| `tests/ShojiTty.Markdown.Tests/` | Markdown laid out: headings, wrapping, lists, quotes, tables, coloured fences, links. |
| `src/PwrZTree/` | The PowerShell module (net10.0, pwsh 7.6+): `PwrZTree.psd1`, provider-backed models (`ProviderTreeSource`), `$PWD` sync (`LocationSync`), later the session mode and cmdlet-running controllers. |
| `tests/PwrZTree.Tests/` | Module tests against a real engine (`Microsoft.PowerShell.SDK`): FileSystem, PSDrives, Env:, Registry, `$PWD` and `LocationChangedAction`, thread-job operations and the live tree. |
| `docs/spec/` | The functional spec, in our words. Source of truth for behaviour. |
| `tools/` | Helper scripts and prototypes (driving ZTreeWin through wmux, scroll-region and library smoke tests, runspace and thread-job probes, status-glyph measurements). Exempt from the Vt rule. |
| `reference/` | **Gitignored.** Manual extract and screen captures of ZTreeWin. |

## Commands

```powershell
dotnet build                      # warnings are errors; analyzers at latest-recommended
dotnet test                       # all rules, including the Vt-only escape check
.\tools\Test-TerminalLibrary.ps1  # smoke test in a real terminal (build first)
```

CI (`.github/workflows/ci.yml`) builds and tests on Windows and Ubuntu for
pull requests, and also on macOS for pushes to `main` (user, 2026-10-16).
**Why:** the repo is private, so Actions minutes come from the plan's
2,000-minute quota, and a macOS minute counts as ten (Windows as two).
PwrZTree's macOS runs used most of October's quota, and GitHub then
refused to start any job ("payments have failed or your spending limit
needs to be increased"). A macOS failure therefore shows up after merge,
on `main`: fix it on a new branch.

## Branch and PR policy (release-please)

**The repository is private and stays private.** **Never commit directly to
`main`**: branch (`<type>/<slug>`), open a PR, squash-merge. Branches are
deleted automatically on merge (repo setting `delete_branch_on_merge`).

**Every PR has an image** (user, 2026-10-16: "every pr from now on have
an image"). Commit it under `docs/design/` on the branch and embed it at the
top of the PR body (`![...](https://github.com/HomeOps/PwrZTree/blob/<branch>/docs/design/<file>.png?raw=true)`),
and send it to the user too. Prefer a capture of PwrZTree itself running
(wmux `capture --format json`, rendered to PNG); for docs or research PRs, a
mockup or diagram. Never a ZTreeWin capture (rule 6): those stay in
`reference/`. Take captures in a **real Windows Terminal** with
`tools/Save-TerminalScreenshot.ps1` (PrintWindow; true colours, the user's
font): a wmux capture goes through conhost (16 colours) and the scratchpad
renderers garbled the first row; the user called those images bad.

PR titles follow [Conventional Commits](https://www.conventionalcommits.org/)
(`feat:`, `fix:`, `docs:`, `chore:`, `ci:`, `test:`, `refactor:`); release-please
reads them from `main`. Pre-1.0, `feat` bumps the minor version
(`bump-minor-pre-major`). The version lives in `Directory.Build.props`
(`<Version>` with the `x-release-please-version` marker) and
`.release-please-manifest.json`.

**Release PRs merge themselves** (`.github/workflows/release.yml`), using only
`GITHUB_TOKEN`, because this repo is private:
- a `public_repo` PAT (as wmux uses) cannot reach a private repository, and
  protected branches (which GitHub auto-merge needs) require a paid plan on
  private repos;
- events made with `GITHUB_TOKEN` trigger no other workflow, so a release PR
  it opens gets no CI, and merging it would not start the tagging run.

So one run does it all: release-please opens/updates the
`chore(main): release x.y.z` PR, the same run builds and tests that branch on
all three platforms, squash-merges it on success (deleting the branch), and
runs release-please again to create the tag and GitHub release. Requires
"Allow GitHub Actions to create and approve pull requests" and write workflow
permissions (both set).

### Terminal library: API at a glance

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

---
*Last garbage-collected: 2026-10-14*
