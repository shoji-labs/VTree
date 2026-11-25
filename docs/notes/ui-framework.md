# ShojiTty: the UI framework

Design notes moved out of `CLAUDE.md` (2026-11-25): decisions, measurements and gotchas, with the user's words where they set a rule. Read before working in this area.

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
$Tagged"; on the options, chose **one console runspace**; and "are we
using co routines and awaitable code in C#, (very important)".

- **Three threads.** The **input thread** reads and parses (and does what
  cannot wait: feeding PSReadLine, interrupting a read, Ctrl-C). The **UI
  thread** dispatches and renders, and never runs user code or waits for
  anything that does. A **console thread** (`ConsoleSpace`, module) runs
  commands: eXecute's lines, `E`'s `ef`, the profile.
- **`ConsoleSpace`**: a runspace on its own thread, created on first `x` or
  `E` and kept, like a terminal tab: the user's `$Host` (profiles and
  prompts that read it work), location, `$PROFILE` and profiles (as the
  console host loads them; `-NoConsoleProfile`, or a pwsh started
  `-NoProfile`, skips them), and `$Tagged` (`TagSet.ShareWith`, the same
  object). Work runs inside one long pipeline (`Pump`), so it can use
  `InvokeScript`, `PowerShell.Create(RunspaceMode.CurrentRunspace)` and
  PSReadLine; `InvokeAsync` returns a task. Its own state (variables, `cd`)
  stays in it; `$PWD` goes to the tree and the user's session after each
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
  not `$Host.Runspace`, which is the user's) while frames keep coming:
  `PromptInput.OutputLock` is held by every call PSReadLine makes to its
  console but reading keys, and by the prompt's own write; a frame drawn
  while it reads takes the lock and puts the cursor back where PSReadLine
  left it.
- **Ctrl-C is a key while PwrZTree reads input** (`Console.TreatControlCAsInput`
  in `ConsoleTerminalInput`). As a signal, pwsh's console host stopped the
  pipeline the UI runs in, not the command in the console runspace (seen:
  the command kept running, the UI stalled).
- Verified through wmux: during the Hola loop the tree moved and loaded
  files; Ctrl-C stopped it; `cd` moved the tree; `$Tagged = ...` in the
  console was the user's `$Tagged` after quitting; `cmd` and vim ran in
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
