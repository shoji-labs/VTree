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
   time and verified at compile time.
4. **Plays well with prompt customisations** — oh-my-posh, Starship,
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
     `$Tagged`, so they behave as if typed at a new prompt. See "The UI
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

## Standing rules (digest; the notes have the detail)

- **Session mode, not a cmdlet.** No `Show-`/`Start-` command: the hotkey
  (Alt+z) or `Enter-ZTree` / `ztw` enters; `q` and Esc ask, then return
  `$PWD` to where PwrZTree was entered; Alt+Q and the hotkey leave it at the
  UI's location.
- **Familiar to ZTreeWin users**: same layout and default keys; a departure
  needs a reason. The keymap, glyph sets, themes and viewers are data.
- **Command letters run real cmdlets** as thread jobs in the user's
  `Get-Job`; tags are the global `$Tagged`.
- **Items and containers**, not files and folders, in names and on screen;
  FileSystem words only where the code handles that provider itself.
- **MVC.** Models and views have no PowerShell and are tested by drawing into
  a `Surface`; controllers and provider-backed models live in the module.
- **Layers, enforced by tests.** Escape sequences only in the Vt layer;
  `ShojiTty.Controls` never writes to the terminal; Terminal knows nothing of
  the UI. In the notes "Widgets" means `ShojiTty.Controls`.
- **One UI thread** owns the element tree. It never runs a command, never
  calls `.Wait()` or `.Result`, and does no item or drive I/O (not even a
  length or `Test-Path`): that work is awaited off-thread behind a
  `BusyRing`.
- **The user's runspace is touched only on its pipeline thread**, and a bound
  script block is never passed to another runspace (pass text).
- **Console writes are transactions**: scopes are `IDisposable` and closed
  LIFO, resets are targeted (never `SGR 0`, DECSTR or RIS to undo one thing),
  one write to the real console per frame.
- **Native code** only with `[LibraryImport]`, `[SupportedOSPlatform]` and
  `OperatingSystem.Is…()` guards; never `#if`.
- **Testing.** Drive PwrZTree through wmux or play files, on a throwaway
  sandbox; never with the user's real mouse or keys sent to the desktop.
  Delete and Prune are tested by the user only: no test or probe runs them.
- **Too many parameters is an anti-pattern**: pass a record
  (`OperationJob`, `ItemPrompt`).

## Working with the user's machines

- **Their installed copy** is a submodule of their profile repo
  (ocalvo/MyPowerShell): `~\OneDrive\Documents\PowerShell\Modules\PwrZTree`,
  tracking `main`. It rebuilds itself on the next import (`build.ps1`
  compares `lib/.commit` with HEAD). After a change merges: pull that clone,
  commit the submodule pointer in MyPowerShell on `main`, push. Leave every
  repo committed, pushed and on `main`, with no side branches.
- "Commit and push straight to main" from the user overrides the PR policy
  for that change; while they test a fix, keep doing that and updating the
  submodule until they say it works.
- A pwsh that imported PwrZTree locks its DLLs (the build warns and keeps
  the old one). Never close the user's pwsh windows.
- **The Mac is reachable**: `ssh mac-studio` (user, 2026-11-25), for
  diagnosing macOS failures there.
- Deleting a remote branch is blocked here: ask the user. A worktree or
  submodule folder that will not delete has read-only pack files: clear the
  attribute first.

## Design notes: read the one for the area you touch

The design history (what was built, measured, decided, and every gotcha)
lives in `docs/notes/`. Read the matching file before changing that area,
and record new decisions and gotchas there, not here. A source comment
citing `CLAUDE.md, "Some section"` means the section of that name in these
notes.

| File | Covers |
|---|---|
| `docs/notes/session-mode.md` | The hotkey and `Enter-ZTree`, how the UI is entered and left, ZTW familiarity, command letters as cmdlets, `$Tagged`, browse and prompt focus |
| `docs/notes/ui-framework.md` | MVC, element tree, routed events, focus, navigation, `RoutedCommand`, mouse text selection, the UI thread and its three-thread rule, no item I/O on the UI thread, layers, `Application`, `PwrZTree.Controls`, windows, taskbar, `Grid`, Measure/Arrange, resize, one write per frame, `PromptInput` |
| `docs/notes/tree-and-marks.md` | `TreeModel`/`TreeView`/`TreeController`, bookmarks, F3/F5/F6/F9, glyph safety research, marks and heavy paths, git and prompt decorations, `BusyRing`, `ProgressBar`, the Info panel, links (OSC 8) |
| `docs/notes/module-and-background.md` | Build references, build-on-import, `ProviderTreeSource`, `LocationSync`, `ProviderSpace`, measured runspace sharing hazards, thread jobs, live views, jobs in the UI, `LiveTree` |
| `docs/notes/terminal.md` | Cell widths and `ForeignText`, scroll margins, cursor discipline, transactions and scopes, targeted SGR resets, OSC 9;4 progress, mouse reporting, lend/verify/repair, terminal queries, Windows Terminal measurements, API at a glance and its gotchas |
| `docs/notes/consoles.md` | `ShojiTty.Pty`, `ViewportProxy` and its per-sequence table, F12 prefix, `ConsoleTakeover` (nothing escapes the terminal), Edit (`ef`), eXecute, `NativeCommandRoute`, Linux/WSL findings |
| `docs/notes/item-operations.md` | Item list MVC, viewport reads, tagging keys, statistics, filespec, sort, B/S/G scopes, Copy/Move/Rename/Delete/Prune/Graft/Make dir, New date, Attributes, the clipboard, the rename language, history lists |
| `docs/notes/configuration.md` | Configuration levels and merging, `Viewers.psd1`, themes and roles, F1 and help topics, plug-in rules, terminal graphics |
| `docs/notes/viewer.md` | Text/hex viewer, structured tree and grid, `Convert-FromJson`/`Convert-FromXml`, images (SkiaSharp, Sixel), syntax colours (TextMate), Markdown, thumbnails |
| `docs/notes/decisions.md` | The decisions table, 1.0 scope and priorities, platforms verified, archives (1.1), provider mapping |
| `docs/notes/demo-and-observing.md` | Recording the demo (`Record-Demo.ps1`, play files), driving ZTreeWin in a legacy wmux session, driving PwrZTree demos through wmux, debug logs |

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
| `docs/notes/` | Design notes by area (table above). |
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
top of the PR body (`![...](https://github.com/shoji-labs/PwrZTree/blob/<branch>/docs/design/<file>.png?raw=true)`),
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

---
*Last garbage-collected: 2026-11-25*
