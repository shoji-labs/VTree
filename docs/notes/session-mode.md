# Session mode, commands and `$Tagged`

Design notes moved out of `CLAUDE.md` (2026-11-25): decisions, measurements and gotchas, with the user's words where they set a rule. Read before working in this area.

## Interaction model: a session mode, not a cmdlet

VTree is **not** a `Verb-Noun` command you run and that returns (no
`Show-VTree` / `Start-VTree`; the spec's mentions of those are
superseded). It is a different way of using the pwsh console.

**`Enter-VTree`, alias `ztw` (user, 2026-10-24):** besides the hotkey, a
command enters the same mode (like `Enter-PSSession`: it returns nothing,
and leaving puts the prompt at the UI's location); `-Path` moves `$PWD`
first. With no command, nothing autoloaded the module, so the hotkey
needed `Import-Module` in the profile; typing `ztw` autoloads it, which
also binds the hotkey. (The user's profile had `ztw` for ZTreeWin itself:
renamed `ztw_legacy`.)

**Piped input (user, 2026-12-16):** each object piped to `Enter-VTree`
is the **top of the tree** for one session: `Get-Item foo | Enter-VTree`
shows only `foo`'s subtree ("useful when a drive is just too large and you
want to make sure you only work in a subtree"), `Get-PSDrive X | Enter-VTree`
the drive from its root (meant for provider drives such as Kubernetes). It is
a pipeline: `($drive1, $drive2) | Enter-VTree` runs the UI once per object,
in order, the next when the user leaves the one before (`ProcessRecord`); Q
in any of them returns `$PWD` to where `Enter-VTree` was typed.
`StartLocation` turns the object into a drive-qualified location
(`HKCU:\Software`, never the item's provider-qualified `PSPath`, which would
make `$PWD` read `Microsoft.PowerShell.Core\Registry::...`), escaped for
wildcards; a leaf gives its container (a leaf of a flat drive such as `Env:`
the drive's root), a string or `PathInfo` that path.
`SessionModeOptions.Root` carries it to `Log`, which names a top below the
drive's root by its whole path. An object that names no location, or one that
does not exist, is a non-terminating error and the pipeline goes on. `-Path`
is unchanged: the tree stays rooted at the drive, the cursor on the path.
Verified through wmux (2026-12-16): `(Get-Item one), (Get-Item two) |
Enter-VTree` showed `one` with only its children, then `two` after Q.

- Importing the module makes it available in the user's normal `pwsh`. A
  **hotkey** switches the console into VTree mode and back. No command
  has to be typed to enter it.
- In VTree mode the tree, item and statistics windows fill the upper part
  of the screen, and the bottom of the screen is the user's **real pwsh
  prompt**: PSReadLine, tab completion, history, predictions, and the prompt
  as drawn by oh-my-posh, Starship or the user's own `prompt` function.
  Commands are typed and run exactly as in plain pwsh, while browsing.
- `$PWD` is always the UI's current location (rule 4), so every command
  typed at that prompt runs where the UI is.
- The same hotkey leaves VTree mode; the console is plain pwsh again,
  at the location the UI was on.

### How it is built (2026-10-24)

The first proposal (a scroll region under the user's own prompt, navigation
as temporary PSReadLine handlers) was superseded by the eXecute consoles:
the UI takes the alternate screen, and the prompt is the user's real prompt
in a console window (see "eXecute" and "One console per drive").

- **`SessionHotKey`** (module): on import into an interactive console with
  PSReadLine (`ModuleLifetime.OnImport`), binds **`Alt+z`** (free in
  PSReadLine's Windows and Emacs defaults), or `$VTreeHotKey` if set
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
  `$PWD` back where VTree was entered (`SessionModeOptions.ReturnTo`;
  `ztw -Path` remembers it before moving); Alt+Q and the hotkey leave it at
  the UI's location. While the UI runs, `$PWD` still follows the cursor
  (rule 4). This replaces "on exit there is nothing to restore".
  The question is ZTW's, word for word (user: "simpler and identical"):
  `QUIT`, then "Are you sure you wish to exit?" `[No]  Yes/Quit  Esc Cancel`. **`q` and Esc ask first, in ZTW's pattern**
  (user, 2026-10-26: "ZTW asks for confirmation", then "not identical to
  ZtreeWin, see the pattern they use"; observed in ZTW 2.4.217): the title
  `QUIT` alone, an empty line, then the question (ours: "Leave VTree for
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
- The variable holds a VTree tag-collection object, and carries an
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
  information is the prompt's job in VTree (oh-my-posh and similar
  already show it).
- **Open, deliberately undecided: how screen space is shared between the
  UI and command output in prompt focus.** Do not copy ZTW's whole-screen
  takeover by default, and do not assume a fixed split either; the aim is
  something smarter. Options to explore with the first slice, e.g. the
  output region growing with the output and shrinking back, the UI
  collapsing to a compact strip while a command runs, output shown in place
  of the item list, or the choice depending on the command (a quick `ls`
  versus a long build).
- ZTW starts the command line in the cursor's directory; VTree gets this
  for free from `$PWD`.

Screens: `reference/screens/17-execute-prompt`, `30`–`34` (local only).
