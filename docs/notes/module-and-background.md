# The module, runspaces and jobs

Design notes moved out of `CLAUDE.md` (2026-11-25): decisions, measurements and gotchas, with the user's words where they set a rule. Read before working in this area.

## The module project (2026-10-15)

- **Build references.** `src/VTree` compiles against
  **System.Management.Automation 7.6.0** with
  `PrivateAssets=all ExcludeAssets=runtime;native`, so it loads on any 7.6.x
  and ships no engine. Without `native`, `libpsl-native` for every RID
  landed in the output. The output holds `VTree.dll`, `.Widgets`,
  `.Terminal`, `.Pty`, SkiaSharp with its native library for every
  platform (`runtimes/`, see "Images in the viewer") and the configuration.
- **Advisories.** The 7.6 SDKs pull in
  `System.Security.Cryptography.Pkcs`/`.Xml` versions with advisories
  (NU1902/NU1903, errors here). They are pinned to patched versions:
  compile-only in the module, real in the tests.
- **Versioning.** release-please bumps `ModuleVersion` in `PwrVTree.psd1`
  (generic updater, `# x-release-please-version`).
- **The module is PwrVTree; the product is VTree** (user, 2026-12-14). The
  module's name, manifest and folder are PwrVTree; the repository, the
  assemblies, the namespaces, `Enter-VTree` and the `VTree` configuration
  folder keep the product's name. It is delivered built, for Windows, Linux
  and macOS, through the PowerShell Gallery (`tools/New-ModulePackage.ps1`,
  the release workflow's `gallery` job); winget is to follow.
- **A clone is the module; it builds on its first import** (2026-10-24,
  the user's pattern, as in PwrSearch and PwrSqlite): the one manifest is
  `PwrVTree.psd1` at the repository root (`RootModule` `PwrVTree.psm1`,
  `ScriptsToProcess` `build.ps1`, `NestedModules` `lib/VTree.dll`).
  `build.ps1` builds into `lib/` (ignored) when it is missing or the clone
  is on another commit than the last build (`lib/.commit`), intermediates
  outside the clone; when another pwsh holds the previous build it warns
  and that build is used. One portable assembly: the same build runs on
  Windows, Linux and macOS. The build output carries no manifest (the demo
  imports `VTree.dll`). The user's profile repo
  (MyPowerShell) holds the built module in `Modules/PwrVTree`; until
  2026-12-14 it was a submodule there.
  **Gotcha (macOS, 2026-12-06): a clone reached through a symbolic link**
  (`~/.config/powershell` linked into OneDrive) built its configuration
  files beside the assembly, not in `lib/Configuration`: MSBuild took the
  globbed files for ones outside the project's folder and dropped their
  folders. The module went on reading a `lib/Configuration` from an older
  build, so new viewers never showed. The items now say their place in the
  output (`Link`); checked by building through a link and directly.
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
   This catches changes made outside VTree (another program, a build,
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
jobs, the UI shows **the session's jobs** (`Get-Job`): VTree's own and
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
  indicator and VTree's always agree. A job that is maximised drives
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
  tests (`tests/VTree.Tests/InstalledPwsh.cs`, a module initializer) have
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
