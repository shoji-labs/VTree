# Consoles, panes and pseudo consoles

Design notes moved out of `CLAUDE.md` (2026-11-25): decisions, measurements and gotchas, with the user's words where they set a rule. Read before working in this area.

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
- **PSReadLine draws in the pane** (built 2026-12-06; without the
  takeover, so Linux and macOS). User, macOS, a 32:9 terminal: "the prompt
  window is at the right, but the echo of the commands are to the left,
  and corrupts the console display". PSReadLine drew on the process's
  console: by the console's columns, wrapping at its width, right only for
  a pane as wide as the terminal, and `ArrangeTiles` puts the consoles
  beside the Directory window on a wide screen.
  - `PromptInput.Pane` (an `IPromptPane`, `PromptPane` over the
    console's `PaneSession`): while a prompt reads, the stand-in console
    answers PSReadLine's cursor, buffer and window from the pane, and what
    it writes (`Write`, `WriteLine`, `SetCursorPosition`,
    `BlankRestOfLine`, the cursor's visibility) goes through the pane's
    `ViewportProxy` as a program's output (`PaneSequences`,
    `PaneSession.WriteAndWait`). The prompt's own text too
    (`PromptLine.Output`).
  - The console's thread waits for the UI thread to draw each write (it
    asks for the cursor next), outside `OutputLock`, which the UI thread
    holds around a frame. A frame gives the cursor back at the pane's
    cursor (`PromptCursorKept`), no longer asking `Console` for it.
  - What PSReadLine drew is in the pane's history as it was drawn, so
    `Note` and `Place` are only for a read without `PromptInput`. An
    interrupted read puts the pane's cursor back where the prompt began.
  - **A wrong first fix, reverted**: keeping the consoles below wherever
    there is no takeover. It broke the user's rule (right on 32:9, below on
    16:9): "The rule 32/9 vs 16/9 has been violated. The console must be to
    the right on 32/9".
  - Verified on macOS by running the installed module on a 240×50
    `ShojiTty.Pty` pseudo terminal and replaying its output: the window,
    the prompt, the typed line's second row and the command's output all
    start at the pane's left column (119), nothing on the tree's side. Not
    seen in a real terminal; scrolling a narrow pane still needs the
    terminal's left/right margins (DECLRMM), as a program's output does.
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
