# 02 — Commands

> **Status:** draft, clean-room. Derived from reading ZTreeWin 2.x manual section 2 ("ZTreeWin Commands", 2.1–2.13) and restated in our own words. Nothing here is quoted from the manual. Where the manual is unclear, or where we have to observe the running program to settle a detail, the text says **TODO(verify)**.
>
> **Scope:** keys and commands in the Directory Window and the File Windows (Normal / Ctrl / Alt layers), input-line editing, logging, tagging, launching programs, non-US keyboards and the error log. Feature chapters (copy/move details, rename masks, batch parameters, viewer, configuration, macros, etc.) belong to other spec files; this file links to them by topic name.

---

## 0. How to read this file

### 0.1 Command template

Every command uses the same block, so each one can become one work item:

```
#### <ID> · <Key> — <Name>            [menu | hidden]
Purpose     one line
Applies to  what it acts on (see §0.4 scope codes)
Provider    capabilities it needs (see §0.3); behaviour when missing
Flow        numbered steps: prompts, option keys at each prompt, defaults
Esc         what cancelling does at each stage
After       effect on tags, statistics panel, display, cursor position
Config      related settings (our names; mapped from ZTW's Alt-F10 options)
Notes       edge cases, TODO(verify)
```

Rows that do not apply are omitted. Pure navigation keys (cursor movement, scrolling) are collected in compact tables rather than full blocks; they still each count as one work item.

**IDs:** `DN-` Directory/Normal, `DC-` Directory/Ctrl, `DA-` Directory/Alt, `FN-` File/Normal, `FC-` File/Ctrl, `FA-` File/Alt, `IL-` input line, `NAV-` navigation tables.

**Menu vs hidden:** ZTW shows most commands in a 2-line menu at the bottom of the screen; a minority are "hidden" (work but are not shown). PwrZTree keeps the same split so the menu stays readable. The hot key is the capitalised letter in the menu label (e.g. `sHortcut` → **H**, `eXecute` → **X**, `nuMber` → **M**).

### 0.2 Windows and modes (glossary)

| Term | Meaning |
|---|---|
| **Directory Window** | The tree of containers on the current logged drive, with a small file list ("Small File Window") of the highlighted container underneath. |
| **Normal File Window** | Full-screen item list of the *current container*. |
| **Branch File Window** | Item list of every logged item in the current container **and all its descendants**. |
| **Showall File Window** | Item list of every logged item on the current drive. |
| **Global File Window** | Item list of every logged item on **all** logged drives. |
| **Tags-Only mode** | Any file window restricted to tagged items only. |
| **Split screen** (F8) | Two independent panels side by side; many defaults (destination, compare target) come from the opposite panel. |
| **Matching** | An item passes the current *filespec* filter (see the Filespec spec). Almost every bulk command acts only on matching items. |
| **Logged** | The item/container has been read from the provider into PwrZTree's in-memory model (§8). Unlogged things are invisible to bulk commands. |
| **Tagged** | Persistent selection flag on an item (§10). |
| **Current item** | The item under the highlight bar. |
| **Current container** | Directory Window: highlighted container. Branch/Showall/Global: the container that *holds the current item* (for eXecute, `.`) or the container that was current when the window was entered (for archive/batch defaults) — each command says which. |

### 0.3 Provider capability model

PwrZTree runs on any PSDrive. Each command declares the provider capabilities it needs. At startup and whenever the current drive changes, PwrZTree computes a capability set for the drive's provider; commands whose needs are not met are **greyed in the menu** and, if their key is pressed, show a one-line status message "Not supported on <Provider>" (no prompt, no side effects).

| Cap | Meaning | Detected by |
|---|---|---|
| `NAV` | Can list children | `ContainerCmdletProvider` (always true for a usable drive) |
| `TREE` | Has nested containers | `NavigationCmdletProvider`; Env:/Variable:/Function:/Alias: are flat |
| `READ` | Item content can be read | implements `IContentCmdletProvider` (`Get-Content`) |
| `WRITE` | Content can be written | same + `Set-Content` succeeds |
| `NEW` | `New-Item` (leaf and/or container) | provider method override / `-ItemType` support |
| `COPY` / `MOVE` / `RENAME` / `REMOVE` | the corresponding item cmdlet works | provider overrides; probed lazily, failure recorded as capability loss |
| `PROP` | `Get-/Set-ItemProperty` | `IPropertyCmdletProvider` |
| `FS` | FileSystem provider (attributes/timestamps/free space/archives/launch) | `$drive.Provider.Name -eq 'FileSystem'` |
| `WIN` | Windows-only facility (Recycle Bin, shell context menu, .lnk, 8.3 names, volume label, format) | `$IsWindows` |
| `LEAFPROP` | "Items" in the file list are *properties of a container* (Registry values) | provider-specific adapter |

Reference matrix (default adapters; third-party providers are probed):

| Provider | Tree | File list items | Copy | Move | Rename | Remove | New | Content | Notes |
|---|---|---|---|---|---|---|---|---|---|
| FileSystem | dirs | files | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | full feature set; attributes = Windows attrs or Unix mode |
| Registry (Win) | keys | **values** (LEAFPROP) | keys ✓; values via `Copy-ItemProperty` | keys ✓; values `Move-ItemProperty` | keys `Rename-Item`; values `Rename-ItemProperty` | `Remove-Item` / `Remove-ItemProperty` | `New-Item` key / `New-ItemProperty` | value data shown in viewer | no timestamps except key LastWriteTime (TODO(verify) whether exposed) |
| Env: | none (flat root) | variables | ✓ (copy to new name) TODO(verify) | — | ✓ | ✓ | ✓ | `Get-Content` ✓ | no dates, no attributes |
| Variable: / Function: / Alias: | flat | items | TODO(verify) | — | ✓ | ✓ | ✓ | Function/Variable content ✓ | read-only/constant items fail per item |
| Cert: (Win) | stores | certificates | — | ✓ (between stores) | — | ✓ (`-DeleteKey` optional) | stores only | — | mostly read-only |
| Third-party (SHiPS, AD:, SQLSERVER:) | probed | probed | probed | probed | probed | probed | probed | probed | unknown ops fail gracefully into the error log |

**Platform rules (pwsh 7, CLAUDE.md rule 3):**
- On Linux/macOS there are no drive letters; the FileSystem drive is `/` and additional PSDrives are whatever `Get-PSDrive` returns. "Log disk" therefore means "log a PSDrive or a path", not "a letter".
- Name comparisons follow the provider: case-sensitive on Linux FileSystem, case-insensitive on Windows FileSystem/Registry/Env:. macOS default APFS is case-insensitive-preserving; detect per volume (TODO(verify) detection method: probe by creating a temp name differing in case, or assume insensitive on macOS).
- "Attributes" on Unix = `UnixFileMode` (`rwx` triplets, setuid/setgid/sticky) plus the dot-prefix "hidden" convention. See §11.2.

### 0.4 Scope codes

| Code | Acts on |
|---|---|
| `ITEM` | current item only |
| `CONT` | current container (its matching logged items) |
| `TAG` | tagged matching items in the current file window |
| `BRANCH` | current container + all logged descendants |
| `DRIVE` | everything logged on the current drive |
| `ALL` | everything logged on every logged drive |
| `UI` | display/state only, no provider calls |

A summary cross-reference table is in §14.

---

## 1. Input line and standard operation keys (manual 2.1)

These keys apply at **every** prompt opened by a command. Individual command blocks do not repeat them.

### IL-01 · Command control

| Key | Behaviour |
|---|---|
| Enter | Accept the input line / take the default marked with the "↵" glyph / finish the command. |
| Esc | Abandon the command. No changes are made by a command that has not yet started executing. (Mid-run behaviour of bulk commands: §1.4.) |
| F1 | Context help for the prompt that is open. PwrZTree: show `Get-Help`-style help for the command (our own text). |

### IL-00 · Prompt engine: the input line *is* a pwsh prompt (PwrZTree design rule)

Every input line that takes a **command, path, name, mask or filespec** (eXecute, Alt-Batch, Ctrl-Batch line mask, Copy/Move "as:" and "to:", Graft/Mirror destination, Make, Rename, Filespec, Treespec, Log drive/path, Edit/View name, Compare target) behaves like the PowerShell prompt:

- **Implementation (preferred):** host PSReadLine's `[Microsoft.PowerShell.PSConsoleReadLine]::ReadLine()` positioned on the prompt row of the TUI. PwrZTree installs its own key handlers (`Set-PSReadLineKeyHandler`) for the duration of the prompt only and restores the user's bindings afterwards, so the user's edit mode (Windows/Emacs/Vi), colours, predictions and custom bindings otherwise apply unchanged. Fallback when PSReadLine is not loaded/available: a built-in line editor implementing IL-05 plus completion via `TabExpansion2`. TODO(verify): PSReadLine renders from the current cursor and assumes it may scroll; confirm it can be confined to one row (or a small pop-up region) without corrupting the TUI, and that calling `ReadLine` while PwrZTree runs inside a pipeline of the caller is safe (not re-entrant with the outer prompt).
- **Completion:** Tab / Shift-Tab / Ctrl-Space are PowerShell completion (`TabExpansion2` / `CommandCompletion.CompleteInput`): commands, parameters, provider paths on any PSDrive, variables, registered argument completers. On path prompts the completion is relative to the prompt's base location (current container), achieved by temporarily `Push-Location`-ing to it in the caller's runspace.
- **History:** PowerShell's own history — PSReadLine's history (and its `HistorySavePath` file) plus `Get-History` of the caller's runspace. Commands run from eXecute/Alt-Batch are added to both (they are real pipelines run with `-AddToHistory` semantics in the caller's runspace). See IL-02 for non-command prompts.
- **Execution context:** commands run in the **caller's runspace** (same variables, modules, `$PWD`), with current/tagged items bound as variables (§15.6).

What happens to ZTW's own prompt keys under this rule:

| ZTW behaviour | PwrZTree | Notes |
|---|---|---|
| Up/Down history pick list, F3 = last entry | **Replaced** by PSReadLine history (Up/Down, F8/Shift-F8 search, Ctrl-R). F3 additionally bound to "recall previous entry" during PwrZTree prompts. | per-prompt lists: see IL-02 |
| Tab cycles destination candidates (IL-04) | **Replaced** by PowerShell completion. ZTW's candidate list is *kept* by contributing it as completion results: Tab on an empty or untouched-default line offers the candidate sequence first (current container, Desktop, previous target, opposite panel, item's container). | TODO(verify) UX: alternatively bind candidates to Ctrl-T |
| Tab / Ctrl-Tab case cycling on name prompts (IL-03) | **Moved** to Alt-C (whole name / base) and Alt-Shift-C (extension); Tab is completion. | TODO(verify) Alt-C does not collide with the user's Vi/Emacs bindings; make configurable |
| F2 Browse window | **Kept** (PwrZTree overrides PSReadLine's default F2 `SwitchPredictionView` while a PwrZTree prompt is open). | |
| F11 bookmarks, `.` and `..` shortcuts | **Kept**. `.`/`..` are only special when they are the entire line; otherwise they are ordinary path text, which PowerShell resolves the same way. | |
| Alt-. inserts `*.*` | **Replaced**: PSReadLine binds Alt-. to YankLastArg in Emacs mode; PwrZTree binds Alt-* to insert `*` instead. TODO(verify) | |
| F4/F5/F6/F12 prompt toggles (Recycle, attributes, reset...) | **Kept**: bound as temporary key handlers that update the prompt's option state and redraw the option line, without touching the buffer. | |
| Highlighted default replaced by first keystroke | **Kept**: default inserted into the buffer selected (PSReadLine selection), so typing replaces it. | |

### IL-02 · History retrieval

| Key | Behaviour |
|---|---|
| Up / Down | PowerShell history navigation (PSReadLine). |
| F3 | Recall the most recent entry for this prompt onto the line. |
| F8 / Ctrl-R | PSReadLine prefix / incremental history search (user bindings apply). |

ZTW keeps a separate history list per prompt type (filespecs, destinations, commands, ...). PwrZTree policy:
- **Command prompts** (eXecute, Alt-Batch): the real pwsh history, shared with the user's shell, both directions — what the user typed at the pwsh prompt is recallable in eXecute and vice versa.
- **Non-command prompts** (paths, names, filespecs, masks): PwrZTree keeps per-prompt-type lists (persisted in its state file) and, while such a prompt is open, presents that list as the PSReadLine history (swap in with `ClearHistory`/`AddToHistory`, restore afterwards, with an `AddToHistoryHandler` that keeps these entries out of the saved pwsh history). TODO(verify) feasibility of swapping PSReadLine's in-memory history safely; fallback is prefix-filtering the shared history.
- **Operations as commands:** every operation PwrZTree performs (Copy, Move, Rename, Delete, New date ...) may optionally be appended to the pwsh history as the equivalent cmdlet line (e.g. `Copy-Item -LiteralPath 'C:\a\x.txt' -Destination 'D:\b'`), so the user can repeat or script it later. Setting `RecordOperationsInHistory` (default off — TODO(verify) default).

### IL-03 · Name input lines (rename, make, copy "as:")

(ZTW binds this to Tab; PwrZTree moves it to Alt-C / Alt-Shift-C per IL-00 — Tab is PowerShell completion.) The key cycles the *case* of the name part through four states: ALL UPPER → all lower → Word Caps (capital after space or punctuation) → unchanged. `Ctrl-Tab` does the same for the extension part only. A setting decides whether plain Tab affects the whole name or just the base name. In the tagged-rename variant the fourth state instead restores the highlighted item's own name. TODO(verify) exact order of the cycle after the first press.

On case-sensitive providers a case-only rename is a real rename; on case-insensitive ones PwrZTree must do it in two steps (rename to temp, rename to final) if the provider rejects a case-only `Rename-Item` (TODO(verify) for pwsh 7 on Windows FileSystem — it currently works directly).

### IL-04 · Destination input lines (copy/move "to:", graft, mirror, shortcut)

**Default value**
- Not split: blank if no earlier destination this session; otherwise the previous destination. For the sHortcut commands the default is the user's Desktop (FileSystem only; on other providers there is no Desktop default).
- Split: always the container shown in the opposite panel.

**Candidate cycle.** In ZTW, Tab cycles forward through candidate paths, skipping any already offered (except the first press). In PwrZTree these candidates are offered as the first completion results when Tab is pressed on an empty/untouched line (IL-00); once the user has typed path text, Tab is ordinary provider-path completion. Candidate order:
1. the current container (the one that was current when the file window was opened);
2. Desktop (sHortcut only);
3. previous destination;
4. opposite panel's container (split only);
5. container of the current item;
6. back to the original default.

**Shift-Tab** runs the same set in reverse, starting with the container of the current item.

| Key | Behaviour |
|---|---|
| F2 | Open the Browse window (a tree picker) to choose a container; result is placed on the input line. |
| F11 | Pick from the bookmark (recently visited containers) list. |
| `.` | Typed alone: the current item's container. |
| `..` | The parent of the current item's container; in Branch/Showall/Global windows the parent of the window's *base* container instead. |

PwrZTree extension: destinations may be any provider path (`HKCU:\Software\X`, `Env:`, `/tmp`), including on a different provider than the source. Cross-provider copy/move is attempted via the provider cmdlets and fails per item into the error log if the providers cannot interoperate.

### IL-05 · Editing the input line

Under IL-00 these are provided by PSReadLine (user's edit mode wins where it differs); the table records ZTW's set so the fallback editor and the Windows-mode defaults match. When an input line opens with a highlighted default, typing a printable character replaces the default; a navigation key or Backspace keeps it for editing. If the "highlight defaults" setting is off, the line opens empty and Enter on an empty line uses the default. Maximum input length 255 characters in ZTW; PwrZTree: no hard limit, but keep 255 as the default for compatibility (TODO(verify) whether to lift).

| Key | Action |
|---|---|
| Left / Right | cursor one character |
| Home / End | start / end |
| Ctrl-Left / Ctrl-Right | previous / next word; word breaks at space , . _ / \ |
| Shift + any of the above | extend/shrink selection |
| Del / Backspace | delete at / before cursor |
| Ctrl-Backspace | clear the whole line |
| Ctrl-Home | delete everything left of the cursor |
| Ctrl-End, Ctrl-Del | delete everything right of the cursor |
| Ctrl-Ins (or Ctrl-C when not used by the prompt) | copy selection (or the whole line if nothing selected) to clipboard |
| Shift-Del (or Ctrl-X likewise) | cut selection / whole line |
| Shift-Ins (or Ctrl-V likewise) | paste |
| Alt+numpad digits | insert a character by code (Windows console convention; not portable — PwrZTree: accept whatever `[Console]::ReadKey` delivers) |
| Alt-. | insert `*.*` (PwrZTree: insert `*`, plus `*.*` on FileSystem for compatibility — TODO(verify) preferred) |

Clipboard: use `Get-Clipboard`/`Set-Clipboard` (pwsh 7 supports Windows, macOS, and Linux with xclip/wl-clipboard). If unavailable, keep an internal clipboard.

### 1.4 Shared prompt blocks

Many commands reuse the same prompts. They are defined once here and referenced by name.

#### P-ATTR · attribute string prompt
Prompt shows the current attributes and asks for a change string. Syntax: sequence of `+X` / `-X` where X ∈ {R, A, S, H}; letters not mentioned are unchanged. Example `+A-R`. Enter applies; Esc cancels. Directory variant adds **F4 = apply to all logged sub-containers too**.
- *Provider:* `FS`. On Unix FileSystem the prompt becomes a mode prompt: accepts `chmod`-style symbolic (`u+x,go-w`) or octal (`0644`) — set via `Set-ItemProperty -Name UnixFileMode` / `[System.IO.File]::SetUnixFileMode` only if no provider path exists (TODO(verify) whether FileSystem provider exposes a settable property; otherwise this is the one sanctioned exception to "no System.IO"). `H` on Unix = rename to/from leading dot → refuse with a hint to use Rename. Other providers: greyed.

#### P-DATE · new timestamp prompt
1. Shows the item's timestamp. **F2** fills in "now". **Tab** fills in the item's original value (Ctrl variant: the highlighted item's value).
2. **F4** cycles which timestamp is changed: Written → Created → Accessed → ALL.
3. **F5** cycles the mode: *Set* (absolute value) ↔ *Adjust* (relative); the tagged variant adds *Increment*.
4. In Set mode, leaving the date part blank keeps the item's date and changes only the time, and vice-versa.
5. Adjust/Increment syntax: optional date offset then optional time offset then optional rounding flag — `[±N(d|m|y)][±N(h|n|s)][e]`; `d`=days `m`=months `y`=years `h`=hours `n`=minutes `s`=seconds `e`=round up to the next even second. Examples: `+1y-5n`, `-3d+10se`. TODO(verify) whether multiple date units may be chained (e.g. `+1y+2m`).
6. Increment mode (tagged only): the first tagged item gets base+offset, each next item gets the previous item's new value+offset, in display order.
- *Provider:* `FS` (`LastWriteTime`, `CreationTime`, `LastAccessTime` via `Set-ItemProperty`). On Linux, Created is generally not settable → greyed in the F4 cycle. Registry: greyed. Third-party: enabled only if the item exposes settable DateTime properties of those names.

#### P-COPY · copy/move prompt chain
1. **As:** — name or rename mask for the target. Enter keeps the name(s). Tagged variants: **F4** = confirm each item individually.
2. **To:** — destination (IL-04 keys). **F5** cycles Archive-attribute handling, **F6** Read-only handling: keep / set / clear for the new copy (FS only; hidden elsewhere). System and Hidden are always preserved.
3. *(Alt- tree variants, when not in root and in Normal/Branch window)* **Source paths:** Full / Current / Relative; `P` cycles, `F` `C` `R` choose. Showall/Global and root always use Full.
4. *Destination missing:* "create path?" — Yes creates (`New-Item -ItemType Container -Force` equivalent for the provider), No skips this item.
5. *(tagged variants)* **Automatically replace existing items?** — **F2** cycles which protected (Read-only/System/Hidden) targets may be overwritten silently; then **Y** replace all, **N** ask each time, **O** only replace older targets, **V** never replace, **R**/"Rename Seq" give the new copy a numbered name like `name(2).ext`; Esc aborts the whole operation. A setting can skip this prompt when the destination is empty.
6. *Per-item conflict* (single item, or tagged with N): "exists, replace?" with size/date/attribute differences highlighted — **Y**, **N** (skip), **J** compare contents first (then Y/N), **Rename Src** (back to As: for this item), **Tgt** (rename the existing target first); tagged adds **A** all, **O** older, **V** never.
7. *Protected target* error (when F2 did not allow it): **F2** widen and retry, **O**verride this one, Enter skip, Esc abort rest.
8. *Copy onto itself:* error; for copy, offer **Rename Seq**.
9. *Move of a Read-only/System/Hidden source* always asks for an override.
- Same-volume move is a rename of the entry; cross-volume move is copy-then-delete, deleting each source only after its copy succeeded.
- *Provider:* `COPY` / `MOVE` (+ `NEW` for path creation). Registry LEAFPROP items use `Copy-ItemProperty`/`Move-ItemProperty`. Attribute options F5/F6 only with `FS`.

#### P-DEL · delete confirmation
Single item: "Delete <name>? Y/N". **F4** toggles Recycle Bin vs permanent (only for local fixed disks on Windows; elsewhere hidden — on Linux/macOS optionally the freedesktop/macOS Trash, TODO(verify) whether to support). Tagged variant: first asks "confirm each?" Y/N; if Y, each item asks Y/N with **A** = all remaining; **F2** forces deletion of Read-only/System/Hidden items, otherwise each protected item asks for override.
- *Provider:* `REMOVE`. Registry values → `Remove-ItemProperty`. Cert: offers an extra "also delete private key" toggle (`-DeleteKey`).

#### P-SORT · sort menu (one keypress applies immediately)
Sort keys: **N**ame (then ext), **E**xt (then name), **D**ate (then time, name, ext), **T**ime (then date, name, ext), **L**ength of name+ext, **A**lpha (ignore leading digits/punctuation), nu**M**ber (digit runs at the same column compared numerically), **S**ize, **U**nsorted (provider order), **V**alue (first digit run, numerically). Modifiers that may be toggled first: **C**harset (OEM/ANSI — PwrZTree: ordinal vs culture-aware comparison), **O**rder asc/desc (also Up/`>` asc, Down/`<` desc), **P**ath first (Branch/Showall/Global), **X** on-exit keep/lose (file-window variant only), **F8** apply same order to other panel, **F12** reset to defaults. Enter forces a re-sort even if nothing changed. In multi-container windows, drive+path is the final tie-breaker. Current order is shown on the menu.
- *Provider:* `UI`; Date/Time/Size keys greyed when the provider has no such properties.

#### P-RELEASE · release (unlog) menu
**A**ll other drives · **B**ranch · **C**urrent container's items only · **D**rive(s) (pick one, Shift to multi-select) · **F**iles in branch (containers stay) · **N**on-current containers · **O**ther branches · **T**his drive · **F4** OS "disconnect network drive" dialog (Windows only; PwrZTree: `Remove-PSDrive` for non-FileSystem or mapped drives). File-window variant resolves "current" as the container of the current item. TODO(verify) exact hot letters.

#### P-CLIP · copy-to-clipboard menu
Content choices (one key): directory variant — **B**ase, **E**xt, **N**ame, full **P**ath, path **I**nfo (name+attrs+date); file variant — file**N**ame, **B**ase, **E**xt, full **P**ath only (container), path and **F**ile, **I**nfo, **T**agged items list. Toggles first: `\` or `/` separator, **C**ase keep/upper/lower, **L**ong vs **S**hort (8.3, Windows only) names, **U**NC instead of mapped letter (Windows), file variant adds **D**elimiter (CR/LF, space, comma, semicolon, Tab — the delimiter key itself also selects), **W**ith paths / n**O** paths. **F12** reset. Output via `Set-Clipboard`.
- PwrZTree extension: "provider-qualified" toggle (`Microsoft.PowerShell.Core\Registry::HKEY_...` vs `HKCU:\...`).

#### P-PRINT · print options
Options: ASA carriage-control (file contents only), Headers on/off (path, size, attrs, timestamp, page no.), Lines/page (0 = no page breaks), Margin (1 = 8-column left margin), Wrap off/75/80/132, Print to: device, file (append), `CLIP:`, or OS printer dialog; Tab cycles installed printers.
- PwrZTree: printing is not portable. Default target is a file or the clipboard (`Out-File -Append`, `Set-Clipboard`); `Out-Printer` only when available (Windows PowerShell module / Windows). TODO(verify) whether to keep Print at all in v1.

#### P-COMPARE · container compare options
Toggles: **I**dentical (same size and/or date — sub-choice), **U**nique (name absent in target), **N**ewer, **O**lder, **S**ize (smaller/larger/different), **B**inary (contents same/different), **C**ase (names differing only by case count as different). Identical/Unique/Newer/Older/Size combine with OR. Binary combines with AND against Identical/Newer/Older/Size, OR with Unique. Timestamp comparison uses full precision; settings allow ±2 s and ±1 h tolerance. **F12** resets to the configured defaults. Matching items in the *current* side get **tagged**.

---

## 2. Directory Window — Normal layer (manual 2.2)

Active when the highlight is in the tree and no modifier is held. The "current container" is the highlighted tree node.

#### DN-01 · A — Avail  [menu]
Purpose: show free/used/total space for a chosen drive.
Applies to: `UI` (any drive, not only logged ones).
Provider: `FS` drives report `Free`/`Used` from `Get-PSDrive`; other providers show "n/a". On Unix list mount points from `Get-PSDrive -PSProvider FileSystem` (TODO(verify) whether to enumerate real mounts beyond `/`).
Flow: 1. Prompt for drive (default current); Up shows the drive list. 2. Display totals; any key dismisses.
Esc: closes.

#### DN-02 · B — Branch  [menu]
Purpose: open the Branch File Window: all matching logged items in the current container and its descendants.
Applies to: `BRANCH`.  Provider: `NAV`.
Flow: immediate. Esc/Enter in that window returns to the tree.
After: highlight on the first item; stats show branch totals.
Notes: unlogged sub-containers contribute nothing (no implicit logging) — TODO(verify).

#### DN-03 · C — Compare  [menu]
Purpose: compare items of the current container with a second container and tag the ones that meet the chosen criteria.
Applies to: `CONT` (tags only in the current container).  Provider: `NAV`; Size/date criteria need those properties; Binary needs `READ`.
Flow: 1. Prompt for the second container (destination-style input line, IL-04; split-screen default = opposite panel). 2. P-COMPARE options menu; Enter runs. TODO(verify) order of the two prompts.
Esc: cancels with no tag changes.
After: matching items in the current container become tagged (existing tags are kept, not cleared — TODO(verify)); tag stats update. Nothing in the second container is tagged.
Config: compare defaults, ±2 s / ±1 h tolerance.

#### DN-04 · D / Del — Delete directory  [menu]
Purpose: remove the current container if empty.
Applies to: current container.  Provider: `REMOVE` + `TREE`.
Flow: 1. Refuse with a message if the container still has logged children or items (point user to Alt-Prune). 2. Confirm Y/N; **F4** Recycle Bin toggle (Windows local fixed only).
Esc: cancel.  After: node removed from the tree; highlight moves to the next/previous sibling or parent; stats update.
Notes: unlogged containers may hide content — must re-check with the provider before deleting and fail cleanly (provider will error on non-empty without `-Recurse`; never pass `-Recurse` here).

#### DN-05 · E — Edit  [menu]
Purpose: open a file in the configured editor; prompts for the name (new or existing) relative to the current container.
Provider: `FS` (launch an external editor). On other providers with `READ`+`WRITE`: export content to a temp file, edit, then `Set-Content` back on save (TODO(verify) whether to support in v1).
Flow: prompt for file name → launch editor (synchronous for console editors, §11). Esc: cancel.
After: refresh the container if the editor ran synchronously.
Config: `Editor` (default `$env:VISUAL`/`$env:EDITOR`, else `notepad` on Windows / `nano`/`vi` elsewhere).

#### DN-06 · F — Filespec  [menu]
Purpose: set the filter that defines "matching" items.
Applies to: `UI` (affects all windows).  Provider: none.
Flow: prompt prefilled with the current filespec (or empty); **F4** pulls the current filespec onto the line; history keys apply. Enter applies.
Esc: keep old filespec.  After: all file lists and match counts recompute; tags are preserved on non-matching items but those items are hidden and excluded from operations.
Notes: syntax lives in the Filespec spec.

#### DN-07 · G — Global  [menu]
Purpose: open the Global File Window (matching logged items on all logged drives).  Applies to: `ALL`.  Provider: per-drive `NAV`.
Notes: mixing providers in one list is allowed; columns that a provider lacks show blank.

#### DN-08 · H — sHortcut  [menu]
Purpose: create a shortcut to the current container.
Provider: `FS`+`WIN` → `.lnk` via the shell. Unix: offer a symbolic link instead (`New-Item -ItemType SymbolicLink`). Other providers: greyed.
Flow: 1. Name prompt, default = container name; `.lnk` appended automatically. 2. Destination prompt (IL-04; Desktop is the default and is in the Tab cycle).
Esc: cancel at either prompt.

#### DN-09 · I — Invert  [menu]
Purpose: either flip the tag state of all matching items in the current container, or invert the filespec.
Flow: menu: **T** (or **I**) = tags; **F** = filespec (turns "include X" into "exclude X"). TODO(verify) exact option letters in the directory variant.
After: tag stats update / match set recomputed.

#### DN-10 · L — Log  [menu]
Purpose: log an additional drive, keeping existing ones. Full description: §8.
Config: can be swapped with Ctrl-L.

#### DN-11 · M — Make  [menu]
Purpose: create a new sub-container under the current one.
Provider: `NEW` + `TREE` (`New-Item -ItemType Directory` on FS; `New-Item` key on Registry). Flat providers: greyed.
Flow: 1. Name prompt. Backslash (or `/`) separates levels, so `a\b\c` creates three nested containers. Colon pairs insert date/time fields (Rename spec). **F4** toggles "jump to new container after creation"; **F12** resets that toggle to off.
Esc: cancel.  After: new node(s) appear logged and empty; highlight stays (or jumps if F4).

#### DN-12 · N — New date  [hidden]
Purpose: change the current container's timestamps.  Flow: P-DATE (Set/Adjust).  Provider: `FS`.

#### DN-13 · O — Oops!  [menu]
Purpose: open the OS Recycle Bin to restore items, or run a user-supplied "oops" hook instead if one is configured.
Provider: `WIN`. PwrZTree: if a `$PwrZTree.Hooks.Oops` script block is set, run it; else on Windows open the Recycle Bin shell folder; on Unix open the Trash folder if known; else greyed.
After: no automatic refresh (asynchronous window) — user should F3.

#### DN-14 · P — Print  [menu]
Purpose: print directory information. Menu: **C**atalog (tagged items in visible containers of the drive), **P**athnames (all logged containers), **T**ree (indented tree). Then P-PRINT options; Enter prints.

#### DN-15 · Q — Quit  [menu]
Purpose: leave PwrZTree. Confirmation Y or Q (setting can disable). Esc/N stays.
PwrZTree: see §15 for return values and `-PassThru`.

#### DN-16 · R — Rename  [menu]
Purpose: rename the current container.
Provider: `RENAME`.
Flow: name prompt prefilled; Tab case cycling (IL-03); **F5** recalls the *old name from the previous rename* (quick undo, also usable to give another container that name). If "rename protection" is set to confirm and the rename is non-trivial (mask/wildcards), show a before→after preview to confirm.
Esc: cancel.  After: node renamed in place; tree resorted.

#### DN-17 · S — Showall  [menu]
Purpose: open the Showall File Window (all matching logged items on the current drive). Applies to: `DRIVE`.

#### DN-18 · T — Tag  [menu]
Purpose: tag all matching items in the current container, then move the highlight to the next container.
Applies to: `CONT`.  After: tag stats update; highlight +1 (lets the user press T repeatedly down the tree).

#### DN-19 · U — Untag  [menu]
Same as DN-18 but removes tags.

#### DN-20 · V — View  [menu]
Purpose: view a file by name using the internal viewer or the configured external viewer.
Flow: prompt for file name → open viewer. Provider: `READ`.

#### DN-21 · X — eXecute  [menu]
Purpose: open a command-line prompt to run a command.
Flow (ZTW): 1. A shell window opens with a command input line and command history. Working directory = current container (or the current item's container in Branch/Showall/Global). Batch-parameter tokens expand to info about the current container. 2. Enter runs the command and keeps the shell prompt for another; **Ctrl-Enter** runs it and returns straight to the file manager. 3. Esc returns.
Flow (PwrZTree):
1. The TUI is suspended to the normal screen buffer (so output scrolls like a normal console) and a pwsh prompt is shown: `PwrZTree <provider-path>> ` — rendered with the user's `prompt` function if setting `UseUserPrompt` is on (TODO(verify) default).
2. Input is read with PSReadLine (IL-00): pwsh history, completion, predictions, syntax colouring.
3. Before invocation PwrZTree `Push-Location`s the caller's runspace to the current container (**any provider** — e.g. `HKCU:\Software`, `Env:\`), and binds `$_`/`$PSItem`, `$ZtItem`, `$ZtTagged`, `$ZtContainer`, `$ZtPanel`, `$ZtOther` (§15.6).
4. The line is run as a script in the **caller's runspace** (not a child process), added to `Get-History` and PSReadLine history. Output is formatted with `Out-Default`; errors go to `$Error` *and* the PwrZTree error log.
5. Enter → run and show the prompt again; **Ctrl-Enter** → run then return to the TUI immediately after completion (TODO(verify) whether to pause on error output); Esc on an empty line or `exit` → return. `Pop-Location` on return.
6. Legacy `%`-style batch tokens (Batch Parameters spec) are expanded before parsing only when the line starts with `cmd /c` or setting `ExpandBatchTokens` is on.
Provider: none (works everywhere); native executables still need a FileSystem working directory — when the current container is not FileSystem, the process working directory stays at the last FileSystem location (TODO(verify)).
Launch mode: synchronous (§11). Alt-X variant: background (`Start-ThreadJob` / new terminal).
After: on return, refresh logged containers whose provider reports changes; at minimum the current container and the panels' containers are re-read, keeping tags.

#### DN-22 · Y — Assist  [hidden]
Purpose: plug-in hook. ZTW passes a command string plus the highlighted container name to an external helper chosen by the first letter of the string; only active when enabled at startup.
PwrZTree: plug-in registry — `Register-PwrZTreeAssist -Letter q -ScriptBlock {...}`; the block receives the rest of the string and the container item. Disabled unless at least one plug-in is registered.

#### DN-23 · Function keys and symbols (Directory/Normal)

| ID | Key | Name | Menu | Behaviour |
|---|---|---|---|---|
| DN-23a | F1 | Help | menu | Help. |
| DN-23b | F3 | Refresh branch | hidden | Re-read the current container's items and re-scan the whole branch's container structure from the provider. Tags are kept. New sub-containers appear but are **not** logged. Also restores containers hidden with Shift-Numpad-minus. |
| DN-23c | Shift-F3 | Refresh one level | hidden | As F3 but only re-scans the immediate children's structure. |
| DN-23d | F4 | Menu cycle | hidden | Cycles the bottom menu Normal → Ctrl → Alt → Normal without holding modifiers; the next key is interpreted with that modifier. (Important on terminals that cannot report Ctrl/Alt combos.) |
| DN-23e | F5 | Collapse/expand level 2 | hidden | Toggle display of the logged grandchildren of the current container without unlogging them. |
| DN-23f | F6 | Collapse/expand level 1 | hidden | Same for the logged children. |
| DN-23g | F7 | Autoview | menu | Split the screen into item list + live preview of the highlighted item. F7/Esc/Enter leave. Alt-Left/Right resize, Alt-Home resets. Shift+viewer keys drive the preview. Provider: `READ` (preview shows properties when no content). |
| DN-23h | F8 | Split | menu | Toggle split screen. |
| DN-23i | Shift-F8 | Split options | hidden | Menu: statistics panel for None / Current / Both sides; **S**wap left and right panels. |
| DN-23j | F9 | Application menu | menu | User-defined launcher menu (Application Menu spec). |
| DN-23k | Shift-F10 | Context menu | hidden | OS shell context menu for the container (drive menu at root). `WIN`+`FS` only; elsewhere greyed. |
| DN-23l | F11 | Bookmarks | hidden | Show bookmark (recent container) list to jump to. |
| DN-23m | F12 | Run macro | hidden | Play a keyboard macro (Macros spec). |
| DN-23n | `*` | Log branch | hidden | Log everything (containers and items) under the current container. |
| DN-23o | `+` or `=` | Log one level | hidden | Log the current container's items and show (but not log) its immediate sub-containers. |
| DN-23p | `-` or `_` | Unlog branch | hidden | Release all items and sub-containers under the current container (node stays, collapsed). |
| DN-23q | Shift-Numpad-minus | Hide branch | hidden | Unlog the current container and its descendants **and remove it from the tree display**; F3 on the parent or a log command brings it back. |
| DN-23r | `<` `,` / `>` `.` | Prev/next drive | menu | Cycle among logged drives. |
| DN-23s | `\|` | Prompted spell search | hidden | Open a prompt to type a name prefix to jump to. |
| DN-23t | `?` or `/` | Stats | menu | Extended statistics window. |
| DN-23u | `\` or `;` | Treespec | menu | Prompt for a path pattern; jump to the first matching container (Treespec spec). |
| DN-23v | `[` / `]` | Bookmark prev/next | hidden | Move through the bookmark list. |
| DN-23w | Enter | File | menu | Open the Normal File Window for the current container. A setting decides whether Enter instead moves into the Small File Window first. |
| DN-23x | Shift-Esc | Clear spell | hidden | Clear the displayed spell-search string. |
| DN-23y | Shift-A…Z, 1…9 | Spell search | hidden | Jump to the next container whose name starts with that character. On case-sensitive providers the search is still case-insensitive (TODO(verify) desired). |

#### NAV-D1 · Directory navigation keys (Normal)

| Key | Effect |
|---|---|
| Up / Down / Space | previous / next container (Space = Down) |
| Shift-Up / Shift-Down | previous / next *logged* container |
| Shift-PgUp / Shift-PgDn | previous / next *unlogged* container |
| Left | to parent, but never above a first-level container |
| Backspace | to parent, may reach the root |
| Right | next container inside the current first-level branch |
| PgUp / PgDn | to top/bottom of window, then a page at a time (always scrolls when "fixed highlight" is on) |
| Home / End | root / last container |
| Tab | not split: next sibling; split: switch panel (Ctrl-Tab then = next sibling; setting swaps them) |
| Shift-Tab, Ctrl-Shift-Tab | previous sibling |
| Numpad-5 | centre the highlighted line (fixed-highlight mode: jump to middle of list) |
| Shift-Numpad-1…9 | jump to 10 %…90 % of the list (NumLock off) |
| Shift-Left / Shift-Right / Shift-Home | move the name/extension split point in file lists left/right/reset to 3-character extension |

---

## 3. Directory Window — Ctrl layer (manual 2.3)

#### DC-01 · Ctrl-B — Branch, tags only  [menu]
Open Branch File Window in Tags-Only mode (tagged matching items of the branch). Applies to: `BRANCH`+`TAG`.

#### DC-02 · Ctrl-F — Filespec toggle  [menu]
Swap between the two most recent filespecs, ignoring the match-everything spec. No prompt.

#### DC-03 · Ctrl-G — Global, tags only  [menu]
Global File Window in Tags-Only mode. `ALL`+`TAG`.

#### DC-04 · Ctrl-I — Invert (drive)  [menu]
Like DN-09 but tag inversion covers every matching logged item on the current drive. Menu: tags / filespec.

#### DC-05 · Ctrl-L — Log (no relog)  [menu]
Log a drive; if it is already logged just switch to it instead of re-reading. Swappable with L. §8.

#### DC-06 · Ctrl-Q — Quit to new shell  [menu]
Exit and open a new interactive shell positioned at the current container (for when PwrZTree was started from a shortcut, not a shell).
PwrZTree: if hosted in an interactive pwsh session, just `Set-Location` the caller and exit (same as Alt-Q). If launched standalone (`pwsh -c Show-PwrZTree`), start a fresh `pwsh -NoExit -WorkingDirectory <path>` in the same terminal. For non-FileSystem locations the new shell does `Set-Location <provider path>`.

#### DC-07 · Ctrl-S — Showall, tags only  [menu]
Showall in Tags-Only mode. `DRIVE`+`TAG`.

#### DC-08 · Ctrl-T — Tag drive  [menu]
Tag every matching logged item on the current drive. `DRIVE`.

#### DC-09 · Ctrl-U — Untag drive  [menu]
Untag every matching tagged item on the current drive. `DRIVE`.

#### DC-10 · Ctrl-V — Volume label  [menu]
Change the current disk's volume label.
Provider: `FS`+`WIN` (`Set-Volume -NewFileSystemLabel` / `label`); Linux/macOS: greyed (needs root + fs-specific tools) — TODO(verify) whether to shell out. Other providers: greyed.
Flow: prompt prefilled with current label → Enter applies; Esc cancels.

#### DC-11 · Ctrl-Z — Zlist  [menu]
Run a script of log/release/tag/untag actions from a list file (default name `ZLIST.ZLS`; prompt allows another file).
PwrZTree: the list file is a `.ps1` executed against the session API object (`$zt.Log('HKCU:\Software')`, `$zt.Tag('*.tmp')`, `$zt.Release(...)`). Legacy `.zls` import is out of scope (TODO(verify)).

#### DC-12 · Ctrl-F7 / Ctrl-F8 / Ctrl-F9 — Tag / Untag / Invert branch  [menu]
Tag, untag, or invert tags of all matching logged items in the current branch. `BRANCH`.

#### DC-13 · Ctrl-F12 — Record macro  [hidden]
Start/stop recording keystrokes to a macro file (default name, or prompt for another). Macros spec.

#### DC-14 · Ctrl-\ or Ctrl-; — Treespec toggle  [menu]
Swap to the previous treespec target (jump between the two last treespec locations).

#### DC-15 · Ctrl-[ / Ctrl-] — Delete bookmark(s)  [hidden]
Ctrl-[ removes the bookmark for the current container; Ctrl-] clears all bookmarks. TODO(verify) whether either confirms.

#### DC-16 · Ctrl-Enter — Log or tags-only  [menu]
If the current container is not logged, log it (its items). If it is, open its Normal File Window in Tags-Only mode.

#### DC-17 · Ctrl-Ins — Copy info to clipboard  [hidden]
P-CLIP (directory variant) for the current container.

#### DC-18 · Ctrl-Backspace — Unlog items  [hidden]
Release only the current container's items; sub-containers unaffected (same as Alt-R → Current).

#### NAV-D2 · Directory navigation keys (Ctrl)

| Key | Effect |
|---|---|
| Ctrl-Up / Ctrl-Down | scroll one line, keeping the same container highlighted until it reaches an edge |
| Ctrl-PgUp / Ctrl-PgDn | scroll so the highlight goes to the bottom/top of the window, then by pages (inactive with fixed highlight) |
| Ctrl-Left | logged container: unlog it and its branch; unlogged: go to parent |
| Ctrl-Right | unlogged: expand (log one level); logged with children: go down a level; logged without children: log its items |
| Ctrl-Home / Ctrl-End | first / last sibling |
| Ctrl-Tab | next sibling (split: see Tab) |

---

## 4. Directory Window — Alt layer (manual 2.4)

#### DA-01 · Alt-A — Attributes (container)  [menu]
Change the current container's attributes. Flow: P-ATTR with **F4** = also apply to every logged sub-container. Provider: `FS` (Unix: mode prompt). Esc: no change. After: tree redraw (hidden containers may disappear if hidden items are not displayed).

#### DA-02 · Alt-C — Compare branches  [menu]
Like DN-03 but compares every logged item in the current branch with the corresponding relative path in a second branch; tags matches in the current branch. Flow: target branch prompt → P-COMPARE → Enter. Applies to: `BRANCH`. Notes: unlogged parts of either branch are ignored — TODO(verify) whether the *target* side must be logged or is read on demand.

#### DA-03 · Alt-E — Alt-Edit  [hidden]
As DN-05 using the alternate editor setting.

#### DA-04 · Alt-F — File display mode  [menu]
Cycle file-list layouts: (1) names only, multi-column; (2) name+size+attributes, multi-column; (3) name+size+attributes+date+time, single column (time dropped in narrow split panels); (4) long name, single column, extension joined to name. Initial mode is a setting. Applies to: `UI`.
Provider note: columns map to provider properties: Size → `Length` (FS), value byte length (Registry/Env); Attributes → FS attributes / Unix mode / registry value kind; Date → `LastWriteTime` when present.

#### DA-05 · Alt-G — Graft  [menu]
Move the current container (with everything beneath it) to a new parent.
Provider: `MOVE`+`TREE`. Same volume: entries re-pointed (provider `Move-Item`). Cross-volume/cross-provider: copy branch then delete source, deleting only what was copied successfully.
Flow: 1. Destination prompt (IL-04). 2. Create-path confirmation if needed. 3. Details in the Copying and Moving Directories spec. Esc: cancel before start.
After: subtree reattached under the new parent in the in-memory tree (keeps logged state and tags if same-volume; TODO(verify) cross-volume).

#### DA-06 · Alt-H — Hide  [menu]
Toggle the Hidden attribute of the current container. Provider: `FS`+`WIN`; on Unix: greyed (hidden = dot prefix → use Rename). TODO(verify) whether to offer the rename on Unix.

#### DA-07 · Alt-I — Info  [menu]
Show a detail panel for the container: all timestamps, attributes (extended letters: r a s h, c compressed, e encrypted, i not-indexed, j junction/reparse, n normal, o offline, p sparse, t temporary), short (8.3) name, name length, owner. Navigation keys move the highlight and update the panel live; **N** toggles a network-specific owner lookup (Novell — dropped in PwrZTree).
PwrZTree: panel shows `Get-Item | Select-Object *` filtered to interesting properties per provider; owner via `Get-Acl` (FS/Registry, Windows) or `UnixFileMode`+`User`/`Group` (Unix). Esc closes.

#### DA-08 · Alt-K — KByte totals  [menu]
Show a number to the right of each logged tree node. One-key commands: **S**ize (sum of sizes), **C**ount (number of items), **N**one (off). Toggles before choosing: **A**ll items vs **T**agged only; **B**ranch totals vs **D**irectory-only. Bracketing convention: directory-only values in `( )`, branch values in `[ ]`; suffix `k` = size of all, `t` = size of tagged, `#` = count of all, `♦` = count of tagged; a partially logged branch shows a leading `{`; empty containers show no brackets. Size unit kB, configurable as 1024 or 1000.
Provider: Size needs a length property; otherwise only Count is offered.

#### DA-09 · Alt-L — Log options  [menu]
Partial-log menu — see §9.

#### DA-10 · Alt-M — Mirror  [menu]
Make a mirror of the current branch at a destination: all logged sub-containers (including empty ones and container attributes) and logged items.
Default behaviour: only replace destination items that are older than the source; create missing destination containers; never delete extra destination content.
Flow:
1. Destination prompt (IL-04). Toggles: **F4** = ask later for a replace policy other than "older"; **F5**/**F6** Archive/Read-only handling for copies; **F8** sync mode: *off* → *one way* (also delete destination items/containers not present in the source) → *two way* (copy newer/unique each direction, never delete). Enter accepts.
2. If the source is not a drive root: path duplication prompt Full / Current / Relative (Full always from root).
3. If F4 was set: "replace existing automatically?" prompt with **F2** protected-item toggle and Yes / No / Older / neVer (no Rename Seq).
4. Run; progress shown; Esc interrupts (TODO(verify) whether interruption asks for confirmation).
Esc: at any prompt cancels. After: destination logged state updated if logged; error log (§13) offered on errors.
Notes: anything not logged in the source is not mirrored — the user must log the whole branch first. Provider: `COPY`+`NEW` (+`REMOVE` for one-way sync); comparisons need `LastWriteTime` — on providers without dates, "older" degrades to "always replace" with a warning (TODO(verify) policy). Registry: copies keys with their values.

#### DA-11 · Alt-P — Prune  [menu]
Delete all logged sub-containers of the current container with their contents; optionally also the current container's own items and the container itself; or delete only empty sub-containers.
Flow:
1. If the branch is not fully logged, warn that unlogged content cannot be removed and ask whether to continue.
2. Options: **F2** force-delete Read-only/System/Hidden (when such items are displayed); **F4** Recycle Bin on/off (Windows local fixed disks; default from settings); **F3** (recycling only) recycle the branch as one object; **F5** (not single-object) keep the current container's own items; **F6** (not single-object) delete empty containers only, no items.
3. Confirmation by typing a configured word: `prune`, `y`, or the container's name (case-insensitive).
Esc: cancels with nothing deleted. After: subtree removed; stats updated; error log on failures.
Provider: `REMOVE`+`TREE` (`Remove-Item -Recurse` per sub-container — PwrZTree should delete bottom-up per logged item so that unlogged content is never removed implicitly). ShouldProcess impact High.

#### DA-12 · Alt-Q — Quit to current directory  [menu]
Exit and leave the calling shell positioned at the current container (ZTW needs a wrapper batch file for this).
PwrZTree: native — `Show-PwrZTree` runs in the caller's runspace, so it simply `Set-Location`s to the current container (any provider) before returning.

#### DA-13 · Alt-R — Release  [menu]
Unlog from memory. P-RELEASE. After: released items lose their tags (they no longer exist in the model); tree nodes collapse; stats update.

#### DA-14 · Alt-S — Sort  [menu]
P-SORT (without the "on exit" toggle). Affects the order of items in file windows (and Charset affects container order too).

#### DA-15 · Alt-T — Tag by attributes (drive)  [menu]
Prompt for an attribute filter (`+S-H` = has System, lacks Hidden) and tag every matching logged item on the drive that satisfies it. Provider: `FS`; Unix: mode filter (`+x`, `-w`); TODO(verify) Unix syntax.

#### DA-16 · Alt-U — Untag by attributes (drive)  [menu]
Same as DA-15 but untags.

#### DA-17 · Alt-V — Alt-View  [menu]
As DN-20 using the alternate viewer setting.

#### DA-18 · Alt-W — Wash  [menu]
Overwrite a disk's free space to defeat undelete. **F2** chooses pattern: zeros / random / multi-pass government-style sanitise. Esc interrupts; **F3** "keep temp files" lets a later run in the same session continue. Caveat: some recycle-bin tools may capture the temp files.
PwrZTree: `FS` only. Implementation by writing filler files via `Set-Content`/streams in a temp folder, or delegating to `cipher /w` on Windows. TODO(verify) whether to include in v1 (low value on SSDs).

#### DA-19 · Alt-X — Alt-eXecute  [menu]
As DN-21 but always launched asynchronously as a separate task (§11).

#### DA-20 · Alt-Z — ZLog save/load  [hidden]
Save or restore the whole logged state. Commands: **L**oad (replace all logged data from file), **M**erge (load file; drives not in the file keep their current data), save and **Q**uit, save and **R**esume. Each prompts for a file name; holding Alt with the sub-command skips the prompt and uses the default file. Alt-Z at the sub-menu = save-and-quit (so Alt-Z, Alt-Z quits quickly). The default file, if found next to the settings at startup, is loaded automatically and then deleted. Overwriting a non-default existing file asks for confirmation. A startup switch can force a specific file (or suppress autoload by naming a non-existent file); when autoload happens, startup macros are ignored.
PwrZTree: state = `Export-Clixml` of the model (drives, logged containers, tags, filespec, panel state). TODO(verify) whether to snapshot item properties or just paths + re-log on load.

#### DA-21 · Alt-F1 — About  [hidden]
Version information. (Website / build date sub-keys not needed.)

#### DA-22 · Alt-F2 — Format  [menu]
Confirm, then open the OS format dialog for the current disk, or run a user hook instead; refuses for drives it deems unsafe.
PwrZTree: `FS`+`WIN` only, behind a typed confirmation; recommend omit from v1 — TODO(verify).

#### DA-23 · Alt-F3 — Relog  [menu]
Like F3 but **re-reads** the current container's items from scratch, so their tags are lost; tags in sub-containers are kept; new sub-containers appear unlogged; restores hidden branches.

#### DA-24 · Alt-F6 — Colour toggle  [hidden]
Toggle between the colour-rule scheme (reloaded from its file each time) and monochrome.

#### DA-25 · Alt-F7 / Alt-F8 / Alt-F9 — Zoom / width / height  [menu]
ZTW maximises the console and cycles column/row counts.
PwrZTree: terminal size is owned by the terminal; these become no-ops or resize hints (`ESC[8;r;ct`, honoured by some terminals). TODO(verify) keep or drop.

#### DA-26 · Alt-F10 — Configuration  [menu]
Open settings editor (Configuration spec).

#### DA-27 · Alt-F12 — Replay last macro  [hidden]

#### DA-28 · Alt-\ or Alt-; — Jump to ordinal  [hidden]
Prompt for a number: absolute line in the tree, or relative with `+`/`-`.

#### NAV-D3 · Directory keys (Alt)

| Key | Effect |
|---|---|
| Alt-Up / Alt-Down | grow / shrink the Small File Window |
| Alt-Home | restore Small File Window size |
| Alt-Left / Alt-Right | previous / next bookmarked container |

---

## 5. File Windows — Normal layer (manual 2.5)

Applies in Small, Normal, Branch, Showall and Global file windows. "Current item" = highlighted item.

#### FN-01 · A — Attributes  [menu]
P-ATTR for the current item. Provider: `FS` (Unix: mode). Registry values: greyed (value *kind* is changed via Rename/Edit — TODO(verify)).

#### FN-02 · C — Copy  [menu]
Copy the current item. P-COPY (single-item path: As: → To: → create path? → exists, replace?). Provider: `COPY` (Registry value: `Copy-ItemProperty`). After: if the destination is logged, the new item appears there (untagged); source tag unchanged; stats updated.

#### FN-03 · D / Del — Delete  [menu]
Delete the current item. P-DEL single. After: item removed, highlight stays at the same row (next item).

#### FN-04 · E — Edit  [menu]
Open the current item in the configured editor (DN-05 rules). Registry/Env/Variable/Function: open an inline single-line or multi-line value editor that writes back via `Set-ItemProperty` / `Set-Item` / `Set-Content`. TODO(verify) UX for multi-string/binary registry values.

#### FN-05 · F — Filespec  [menu]
As DN-06, plus **Tab** cycles five suggestions built from the current item: exact `name.ext`, `name.*`, `*.ext`, `=s<size>`, `=d<date>` (date in the configured format). Under IL-00 these suggestions are presented as the first completion results on an untouched line. **F4** pulls the current filespec.

#### FN-06 · H — sHortcut  [menu]
Create a shortcut to the current item. Name default = item name with `.lnk` (or `.pif`) replacing the extension; the extension is added automatically; Alt-. (PwrZTree: Alt-*) helps keep the original extension. Then destination prompt with Desktop in the candidates. Provider: as DN-08.

#### FN-07 · I — Invert  [menu]
Menu: **T** or **I** = flip tag of the current item; **F** = invert the filespec.

#### FN-08 · J — JFC compare  [menu]
Compare two files with the configured external diff tool (default a bundled text compare).
Flow: prompt for the other file. Default: not split → `*.BAK`-style backup name; split → same name on the opposite side if it exists, else blank. Candidates (Tab in ZTW; first completion results in PwrZTree): opposite panel's current item → backup pattern (split) → same name → the single other tagged item on this side → original default; reverse order puts the tagged item first.
Provider: `READ` on both. PwrZTree default diff: `Compare-Object (Get-Content a) (Get-Content b)` rendered in the viewer; external tool configurable (`code --diff`, `git diff --no-index`).

#### FN-09 · L — Log  [menu]
As DN-10.

#### FN-10 · M — Move  [menu]
Move the current item. P-COPY (move rules). After: item disappears from this list (unless destination is in the same window, e.g. Branch); tag travels with the item if the destination is logged (TODO(verify)).

#### FN-11 · N — New date  [menu]
P-DATE for the current item (Set/Adjust).

#### FN-12 · O — Open  [menu]
Open the current item, choosing the first rule that applies:
1. a user handler for the item's extension (ZTW: `ext.BAT`; PwrZTree: `$PwrZTree.OpenHandlers['.ext']` script block);
2. a Zlist file → run Ctrl-Z with it;
3. an application-menu file → open it as the F9 menu;
4. a saved-state file → ZLog Load;
5. a database file → bundled viewer (dropped in PwrZTree);
6. an executable → run it;
7. an OS file association → launch associated app.
Launch mode: mostly asynchronous; console programs run by extension handlers are synchronous (§11).
PwrZTree: FS → `Invoke-Item` (Windows: shell association; macOS `open`; Linux `xdg-open`), executables/scripts via `&`. Non-FS: Open = drill in (containers) or View (leaves); Registry value → Edit. TODO(verify).

#### FN-13 · P — Print  [menu]
Print the current item's content. P-PRINT incl. ASA option. Provider: `READ`.

#### FN-14 · Q — Quit  [menu]
As DN-15 (confirmation may be turned off).

#### FN-15 · R — Rename  [menu]
As DN-16 for the current item (F5 recall previous old name; preview confirmation for complex renames). Provider: `RENAME`; Registry value → `Rename-ItemProperty`. After: list resorted; highlight follows the item.

#### FN-16 · T — Tag  [menu]
Tag the current item, move the highlight down one.

#### FN-17 · U — Untag  [menu]
Untag the current item, move down one.

#### FN-18 · V — View  [menu]
View the current item (internal or configured viewer). Non-content providers: show a property sheet (`Format-List *`).

#### FN-19 · X — eXecute  [menu]
As DN-21, plus: if the current item is executable (per `PATHEXT` on Windows, or the executable bit on Unix, or `.ps1`), its name is pre-filled on the command line. Working location: current container, or the item's container in Branch/Showall/Global.

#### FN-20 · Y — Assist  [hidden]
As DN-22 but passes the current item.

#### FN-21 · Function keys and symbols (File/Normal)

| ID | Key | Name | Menu | Behaviour |
|---|---|---|---|---|
| FN-21a | F1 | Help | menu | |
| FN-21b | F3 | Refresh | hidden | Re-read the items of the window's container(s), keep tags; does not add/remove sub-containers; restores items hidden with Shift-Numpad-minus. |
| FN-21c | F4 | Menu cycle | hidden | As DN-23d. |
| FN-21d | F5 | Archive | menu | Add the current item to an archive. Sub-keys: **A**/Shift-A cycle archiver (from the archiver definitions); **P** cycles path mode relative/current/full/none, or **R C F N** select directly; **B** background, **D** display output, **E** encrypt. In Branch/Showall/Global the default archive folder is the container current before entering. The final archiver command line is shown for editing before it runs. PwrZTree: `FS` only; built-in archiver = `Compress-Archive` (zip); others configurable as command templates. |
| FN-21e | F7 | Autoview | menu | As DN-23g. |
| FN-21f | F8 | Split | menu | |
| FN-21g | Shift-F8 | Split options | hidden | As DN-23i. |
| FN-21h | F9 | App menu | menu | |
| FN-21i | Shift-F10 | Context menu | hidden | OS context menu for the item (`WIN`+`FS`). |
| FN-21j | F11 | Bookmarks | hidden | |
| FN-21k | F12 | Run macro | hidden | |
| FN-21l | `<` `,` `>` `.` | Prev/next drive | hidden | |
| FN-21m | `\|` | Prompted spell search | hidden | |
| FN-21n | `?` `/` | Stats | hidden | |
| FN-21o | `\` `;` | Treespec | menu | Normal window: navigate the tree. Branch/Showall/Global: jump to the Normal File Window of the current item's container, with that item highlighted. |
| FN-21p | `[` `]` | Bookmark prev/next | hidden | |
| FN-21q | Enter / Esc | Back to tree | menu | Leave the file window; return to the Directory Window. |
| FN-21r | Shift-Esc | Clear spell | hidden | |
| FN-21s | Shift-A…Z, 1…9 | Spell search | hidden | Jump to next item starting with that character. |
| FN-21t | Space | Down or toggle tag | hidden | Moves down; with setting "space inverts tag" it flips the current item's tag instead. TODO(verify) whether it also moves down in that mode. |
| FN-21u | Backspace | Parent's file window | hidden | From Small/Normal window open the parent container's file window, logging its items if needed; if settings forbid an empty file window, highlight the parent in the tree instead. Inactive in Branch/Showall/Global. |
| FN-21v | Tab | Other panel | hidden | Split only. |

#### NAV-F1 · File navigation keys (Normal)

| Key | Effect |
|---|---|
| Up / Down | previous / next item |
| Left / Right | page up / down keeping the highlight row fixed |
| PgUp / PgDn | bring highlighted item to bottom/top and move highlight to top/bottom, then page (setting: behave like the tree) |
| Home / End | first / last item |
| Numpad-5 | centre highlighted item |
| Shift-Numpad-1…9 | jump to 10 %…90 % |
| Shift-Left / Shift-Right / Shift-Home | move name/extension split / reset |

---

## 6. File Windows — Ctrl layer (manual 2.6): tagged-item commands

General rule: a Ctrl command operates on the **tagged items that are currently listed** (matching the filespec, within this window's scope: container / branch / drive / all drives). If no items are tagged, the command shows "No tagged files" and does nothing (TODO(verify) message/behaviour). After an interrupted tagged operation, items not yet processed stay tagged and Ctrl-F8 can untag the processed ones.

#### FC-01 · Ctrl-A — Attributes (tagged)  [menu]
P-ATTR applied to every tagged item. Provider: `FS`. After: attributes refreshed; tags unchanged.

#### FC-02 · Ctrl-B — Batch file  [menu]
Write a text file containing one generated line per tagged item — either a script to run later or a plain data list.
Flow: 1. File name prompt; may include a path; in Branch/Showall/Global the default folder is the container that was current before entering. 2. Line-mask prompt: literal text mixed with per-item parameters (Batch Parameters spec). **F4** cycles output encoding OEM / ANSI / Unicode (PwrZTree: UTF-8 / UTF-8-BOM / UTF-16LE / system ANSI).
Esc: cancel at either prompt. After: file written (appended or overwritten? TODO(verify)); tags unchanged.
PwrZTree: default output is a `.ps1`; the mask is an expandable string where `$_` is the item (e.g. `Copy-Item -LiteralPath '$($_.PSPath)' -Destination X:\bak`). Classic `%`-tokens supported when the extension is `.bat`/`.cmd`/`.txt`.

#### FC-03 · Ctrl-C — Copy (tagged)  [menu]
P-COPY tagged variant, all into **one** destination container. After: copies untagged in the destination; source tags remain (TODO(verify)). Errors → error log.

#### FC-04 · Ctrl-D / Ctrl-Del — Delete (tagged)  [menu]
P-DEL tagged variant. Warning in Showall/Global: do not accidentally include recycle-bin folders. After: deleted items vanish; stats update.

#### FC-05 · Ctrl-E — Edit (tagged)  [menu]
Open all tagged items in the editor. Ask for confirmation if more than five are tagged in this list. If the "don't edit read-only" setting is on, warn and open only the writable ones. Provider: FS (others: TODO(verify) sequential inline edit).

#### FC-06 · Ctrl-F — Filespec toggle  [hidden]
Toggle between the last two filespecs (as DC-02).

#### FC-07 · Ctrl-H — sHortcut (tagged)  [menu]
Shortcut per tagged item into one destination; naming as FN-06.

#### FC-08 · Ctrl-I — Invert (window)  [menu]
Flip tags of all items in this file window (or invert the filespec). Menu as FN-07.

#### FC-09 · Ctrl-J — JFC (tagged)  [menu]
Compare the two tagged items, or the highlighted item with the single tagged item. Error if the tag count does not allow that (TODO(verify)).

#### FC-10 · Ctrl-L — Log (no relog)  [menu]
As DC-05.

#### FC-11 · Ctrl-M — Move (tagged)  [menu]
P-COPY tagged move variant into one destination.

#### FC-12 · Ctrl-N — New date (tagged)  [menu]
P-DATE with Set / Adjust / **Increment**. Tab pre-fills from the highlighted item.

#### FC-13 · Ctrl-O — Open (tagged)  [menu]
Open each tagged item: extension handler, else OS association, else the OS "open with" chooser. Confirms when more than five tagged. Database files use the bundled viewer (dropped).

#### FC-14 · Ctrl-P — Print (tagged)  [menu]
Print every tagged item's content; P-PRINT (no ASA option). Printing to a file appends each item, producing a concatenation.

#### FC-15 · Ctrl-Q — Quit to new shell  [hidden]
As DC-06.

#### FC-16 · Ctrl-R — Rename (tagged)  [menu]
Rename all tagged items with a mask (Rename spec). **F4** = preview and confirm each; automatic preview for complex masks if "rename protection" is set. Name-case key cycle: 4th state restores the highlighted name.

#### FC-17 · Ctrl-S — Search (tagged)  [menu]
Search the content of every tagged item; **untag** every item that does not contain the string, leaving only hits tagged.
Flow: 1. Search string prompt. `*` inside the string matches any run of characters within one line; a leading/trailing `*` is literal, and a leading `*` makes all `*` literal. **F2** case-sensitive on/off; **F4** text / hex (space-separated byte pairs) / Unicode (UTF-16); **F5** only search the table of contents of zip archives. 2. Run. 3. On a read error: **C**ancel the search, **R**etry, **T**ag / **U**ntag this item and continue, **K**eep / **L**ose = skip all further errors of this type keeping/dropping their tags (up to five error types remembered).
Limitation: matches never span line breaks.
Esc: interrupts; already-searched items keep their result (TODO(verify)).
Provider: `READ`. PwrZTree: text search via `Select-String -SimpleMatch` (with the `*` rule translated to a regex), hex via byte stream; on non-content providers search the item's string representation/`Value` (Env, Variable, Registry value data). Unicode mode = `-Encoding Unicode`.

#### FC-18 · Ctrl-T — Tag all  [menu]
Tag every item in this window's list.

#### FC-19 · Ctrl-U — Untag all  [menu]
Untag every item in this window's list.

#### FC-20 · Ctrl-V — View (tagged)  [menu]
Viewer over all tagged items: **N**ext / **P**revious item, Alt-Home / Alt-End first/last; searches continue across items; status shows "item i of n"; archive listing disabled.

#### FC-21 · Ctrl-Y — Assist (tagged)  [hidden]
Plug-in hook receiving all tagged items.

#### FC-22 · Ctrl-Z — Zlist  [menu]
As DC-11.

#### FC-23 · Function keys and others (File/Ctrl)

| ID | Key | Name | Menu | Behaviour |
|---|---|---|---|---|
| FC-23a | Ctrl-F3 | Auto-refresh | hidden | Toggle a once-per-second refresh of the list. Highlight returns to the top only if the "restore position after refresh" setting is off. PwrZTree: FS uses `FileSystemWatcher`-free polling (portable); other providers poll `Get-ChildItem`. |
| FC-23b | Ctrl-F4 / Ctrl-Enter | Tags-Only toggle | menu | If some (not all) items are tagged → switch to (or narrow) Tags-Only view. If in Tags-Only and all or none are tagged → back to the normal list. |
| FC-23c | Ctrl-F5 | Archive (tagged) | menu | As FN-21d for tagged items; the highlighted item's name is the default archive name, and if it is itself an archive its type selects the archiver. The archive path must remain the last token on the edited command line. |
| FC-23d | Ctrl-F6 | Merge tags | menu | Split only: copy this panel's tags onto same-named items in the same container on the other side (even if not displayed there). The other panel shows them after it is refreshed (Tab to it). |
| FC-23e | Ctrl-F7 | Megaview | menu | Toggle a one-line-per-item description column: version info for executables, URL for internet shortcuts, tag data for audio files, `<title>` for HTML, first text for Word docs, else first printable bytes. PwrZTree: pluggable describers per extension/provider (Registry value → data; Env → value; Function → first line of definition). |
| FC-23f | Ctrl-F8 | Partial untag | menu | After an interrupted tagged operation, untag the items that were processed, leaving the unprocessed ones tagged. Setting: also leave tagged items whose operation failed. |
| FC-23g | Ctrl-F12 | Record macro | hidden | |
| FC-23h | Ctrl-\ Ctrl-; | Recent treespec | hidden | |
| FC-23i | Ctrl-[ / Ctrl-] | Delete bookmark / all | hidden | |
| FC-23j | Ctrl-Ins | Clipboard | hidden | P-CLIP file variant (current item or the tagged list). |
| FC-23k | Ctrl-Space | Toggle tag in place | hidden | With "space inverts tag" on: flip current tag without moving. |

#### NAV-F2 · File navigation keys (Ctrl)

| Key | Effect |
|---|---|
| Ctrl-Up / Ctrl-Down | scroll one line keeping the item highlighted; with setting "Ctrl/Alt-Up/Down tag" on: tag this item and all above / below |
| Ctrl-PgUp / Ctrl-PgDn | as in the tree (NAV-D2) |

---

## 7. File Windows — Alt layer (manual 2.7)

#### FA-01 · Alt-B — Run for current item  [menu]
Run a command line for the current item directly (no intermediate batch file); parameters as in Ctrl-B. PwrZTree: a pwsh line run in the caller's runspace with `$_` = current item (IL-00 prompt).

#### FA-02 · Alt-C — Copy with structure  [menu]
Copy tagged items into the destination re-creating their relative container structure (destination containers created as needed). P-COPY with the Full/Current/Relative step (in Normal/Branch windows outside a root; Showall/Global/root always Full). Differences from Mirror: only tagged items; no empty containers; no container attributes or container timestamps; replace prompt always available; no sync.

#### FA-03 · Alt-E — Alt-Edit  [menu]
Edit current item with the alternate editor.

#### FA-04 · Alt-F — File display mode  [menu]
As DA-04; Shift-Left/Right adjust the extension split.

#### FA-05 · Alt-G — Goto shortcut target  [menu]
On a shortcut item, jump to its target item or container; if the target item is gone, go to its container; if that is gone too, stay put. PwrZTree: `.lnk` (Windows), symlinks/junctions everywhere (`LinkTarget`), `.url` no. Non-FS: greyed.

#### FA-06 · Alt-H — Hide  [menu]
Toggle Hidden on the current item (as DA-06).

#### FA-07 · Alt-I — Info  [menu]
As DA-07 plus version resource, hard-link count; **V** views the item from the panel.

#### FA-08 · Alt-J — Alt-JFC  [menu]
As FN-08 using the alternate compare tool (fallback the default).

#### FA-09 · Alt-L — Log, releasing others  [menu]
Log a drive and unlog every other drive (§8).

#### FA-10 · Alt-M — Move with structure  [menu]
As FA-02 but moves.

#### FA-11 · Alt-O — Open asynchronously  [menu]
As FN-12 but everything (including extension handlers) runs detached (§11).

#### FA-12 · Alt-Q — Quit to current directory  [menu]
As DA-12 (current = current item's container).

#### FA-13 · Alt-R — Release  [menu]
P-RELEASE, "current" resolved from the current item's container.

#### FA-14 · Alt-S — Sort  [menu]
P-SORT including the **X** on-exit keep/lose toggle (default keep).

#### FA-15 · Alt-T — Tag by rule  [menu]
Menu: **A**ttributes filter (tag items having/lacking attributes); **B**ranch (Branch/Showall/Global: tag all items in the current item's branch); **C**urrent dir (same container as current item); **U**/Up (this item and all above); **D**/Down (this and all below); **N**ame (same base name as current item); **E**xtension (same extension); **F**ilespec (prompt; Tab = current item's name). Scope: this window's list.

#### FA-16 · Alt-U — Untag by rule  [menu]
Mirror image of FA-15.

#### FA-17 · Alt-V — Alt-View  [menu]

#### FA-18 · Alt-X — Alt-eXecute  [menu]
As FN-19 but asynchronous.

#### FA-19 · Alt-Z — ZLog  [hidden]
As DA-20.

#### FA-20 · Function keys and others (File/Alt)

| ID | Key | Name | Menu | Behaviour |
|---|---|---|---|---|
| FA-20a | Alt-F1 | About | hidden | |
| FA-20b | Alt-F2 | Format | menu | As DA-22. |
| FA-20c | Alt-F3 | Relog | menu | Re-read the current container's items; tags lost. |
| FA-20d | Alt-F4 | Compare | menu | Normal window: same as Directory Compare (DN-03), tagging matches. Branch/Showall/Global: a *compare filter* that reduces the list to: duplicate names; duplicates with identical / newest / oldest dates; unique names; same si**Z**e; same **C**ontents regardless of name/date (Compare Filter spec). PwrZTree: `Group-Object Name`, `Get-FileHash` for contents (FS) / value equality elsewhere. |
| FA-20e | Alt-F5 / Alt-Shift-F5 | Open archive | menu | Browse an archive as if it were a drive: tree view when the archive has folders, flat file list otherwise; archive path shown at the root/path line. Unknown types open in the viewer. Copy inside the archive acts as Extract. An external archiver may block waiting for a password. PwrZTree: mount zip as a temporary PSDrive via a bundled read-only provider or SHiPS (TODO(verify)), so all browsing commands work through the provider model. |
| FA-20f | Alt-F6 | Colour toggle | hidden | |
| FA-20g | Alt-F7/F8/F9 | Zoom / width / height | menu | As DA-25. |
| FA-20h | Alt-F10 | Config | hidden | |
| FA-20i | Alt-F12 | Replay macro | hidden | |
| FA-20j | Alt-\ Alt-; | Jump to ordinal | hidden | Item number, absolute or ±relative. |
| FA-20k | Alt-Up / Alt-Down | Small window size / untag up/down | hidden | In the Small File Window: resize. With "Ctrl/Alt-Up/Down tag" setting: untag this and all above/below. |
| FA-20l | Alt-Left / Alt-Right | Bookmarks / Autoview width | hidden | Bookmarks prev/next; in Autoview narrow/widen the list. |
| FA-20m | Alt-Home | Reset sizes | hidden | Small File Window or Autoview default sizes. |

---

## 8. Logging model (manual 2.8)

**What logging means.** PwrZTree never lists the provider live on every keystroke. It holds an in-memory model of drives → containers → items. *Logging* reads part of a drive into that model; only logged containers appear in the tree and only logged items take part in file windows, tagging, statistics and bulk commands. *Releasing* (unlogging) drops part of the model; released items lose their tags.

Logging levels for a container:
- **unlogged** — known to exist (appears in the tree as a child of a logged parent) but its children/items have not been read;
- **tree-only** — its sub-containers are known but its items are not;
- **logged** — its items are read;
- a branch is **fully logged** when every container in it is logged; otherwise **partially logged** (marked `{` in the totals display).

An **exclusion list** (ZTW: a settings file) names containers that full-disk and branch logging skip.

#### LOG-01 · Log a drive (L)
Available in every window including the Browse window. Prompt for the drive; Enter reads it and makes it current; statistics are rebuilt.
Prompt options:
- **F2** method: *Full* (all containers and items) → *Root only* (first level containers, fastest) → *Tree only* (all containers, no items, low memory).
- **F3** "all" scope for the `*` key: local / local fixed / all fixed + network / network / all.
- `*` logs every drive in the chosen scope.
- **F4** OS dialog to map a network drive (Windows). PwrZTree: prompt for `New-PSDrive` parameters instead (Name, PSProvider, Root, Credential) — works for any provider.
- **Up** opens a drive list with free space and label/real path (network/SUBST show targets); Enter picks; Insert marks several; a final "all marked" entry logs them all.
- Errors during logging: **S** skip this container; with several drives **N** next drive, **S** skip all further errors.
Other logged drives stay in memory; `<`/`>` cycle between them.
PwrZTree: the prompt accepts any PSDrive name (`HKCU:`, `Env:`, `Cert:`) **or any provider path** (`/var/log`, `HKLM:\SOFTWARE\Microsoft`) — a path logs that container as the root of a "virtual drive". Drive list = `Get-PSDrive` grouped by provider. Root-only/Tree-only map to `Get-ChildItem -Depth 0` / `-Directory`-equivalent (`Where-Object PSIsContainer`). Registry "items" = `Get-ItemProperty` value names; key enumeration of HKLM may hit access-denied → error log, logging continues.

#### LOG-02 · Ctrl-L — Log without relog
Same, but a drive already in memory is just switched to. Setting swaps L and Ctrl-L.

#### LOG-03 · Alt-L (File window) / Log Options → Disk
Log the chosen drive and release all others.

#### LOG-04 · Tree outlining keys (Directory window)
`*` log branch, `+`/`=` log one level, `-`/`_` unlog branch, Shift-Numpad-minus hide branch, F5/F6 collapse/expand without unlogging, Ctrl-Left/Right outline navigation, Ctrl-Backspace unlog items only (see DN-23, NAV-D2).

#### LOG-05 · Refresh vs relog
| Command | Re-reads | Tags | New sub-containers |
|---|---|---|---|
| F3 (tree) | current container items + branch structure | kept | shown, unlogged |
| Shift-F3 (tree) | current items + one level of structure | kept | shown, unlogged |
| Alt-F3 (tree) | current items (fresh) + branch structure | lost in current, kept below | shown, unlogged |
| F3 (file window) | listed items | kept | not added |
| Alt-F3 (file window) | current container's items | lost | — |
| Ctrl-F3 (file window) | listed items every second | kept | — |

## 9. Log Options menu (Directory Alt-L) (manual 2.9)

Useful when drives are logged root-only or tree-only. Only logged items can be worked on.

| Option | Effect |
|---|---|
| **D**isk | Log/relog a drive, release all others (= LOG-03). |
| **B**ranch | Log everything under the current container (= `*`). |
| **R**elog | Re-read the current container's items only (= `+`). |
| **O**ne level | Log the first level (items + immediate sub-containers) and release anything deeper. |
| **1–9** levels | Log N levels down, release anything deeper. |
| **T**ree only | Log the branch's container structure; release all its items. |
| **U**nlogged branches only | Log only containers in the branch not yet logged and whose parent is not collapsed (F5/F6); ignores the exclusion list. |
| *(PwrZTree)* **S**pecial folders | ZTW also offers the user's special directories (Desktop, Documents…). PwrZTree: `[Environment]::GetFolderPath` list on FS plus `$HOME`, `$PSHOME`, `$PROFILE` folders. TODO(verify) exact ZTW list. |

TODO(verify) hot letters for each option.

---

## 10. Tagging model (manual 2.10)

**Definition.** A tag is a boolean flag stored on an item in the in-memory model (displayed as a ♦ before the name). Tags persist across window changes, filespec changes, drive switches and operations until the user untags, or the item is relogged (Alt-F3, relog) or released. Tags may span many containers and many drives (and in PwrZTree, many providers).

**Matching rule.** All bulk tag commands affect only items matching the current filespec; tags on non-matching items are preserved but those items are hidden and excluded from tagged operations.

### 10.1 Tag/untag commands by scope

| Scope | Tag | Untag | Invert |
|---|---|---|---|
| Current item | T (FN-16), moves down | U (FN-17), moves down | I→T (FN-07); Space/Ctrl-Space with setting |
| Range in list | Alt-T U/D (above/below) ; Ctrl-Up/Down with setting | Alt-U U/D ; Alt-Up/Down with setting | — |
| Same name / extension / filespec / attributes in list | Alt-T N / E / F / A | Alt-U N / E / F / A | — |
| Same container / branch as current item (multi-container windows) | Alt-T C / B | Alt-U C / B | — |
| File window list | Ctrl-T | Ctrl-U | Ctrl-I→T |
| Container (from tree) | T (DN-18), moves to next container | U (DN-19) | I→T (DN-09) |
| Branch | Ctrl-F7 | Ctrl-F8 | Ctrl-F9 |
| Drive | Ctrl-T (tree) ; Alt-T attributes (tree) | Ctrl-U (tree) ; Alt-U (tree) | Ctrl-I→T (tree) |
| Other panel | Ctrl-F6 merge tags | — | — |

### 10.2 Commands that tag or untag automatically
- **Compare** (tree C, Alt-C; file window Alt-F4 in Normal window): tags items on the current side that meet the criteria.
- **Ctrl-S Search**: untags tagged items lacking the string.
- **Error log F5**: tags every item that failed in the last operation (§13).
- **Ctrl-F8 Partial untag**: untags processed items after an interrupted operation.
- **Zlist** scripts: tag/untag by rules.

### 10.3 Tagged-item operations
Convention: the plain key acts on the current item; **Ctrl+same key** acts on all tagged items listed in the current window; **Alt+key** variants of Copy/Move preserve directory structure. Tagged commands: Ctrl-A, B, C, D, E, H, J, M, N, O, P, R, S, V, Y, F5; Alt-C, Alt-M; Ctrl-Ins T. The scope of "listed" depends on the window: Normal (one container), Branch, Showall, Global — so Global + Ctrl-C copies tagged items from every logged drive.

### 10.4 Tags-Only mode
Entered by Ctrl-B/Ctrl-S/Ctrl-G/Ctrl-Enter in the tree or Ctrl-F4/Ctrl-Enter in a file window; left by Ctrl-F4/Ctrl-Enter when all or none are tagged (FC-23b).

### 10.5 Statistics
The Statistics panel shows tagged count and size for the current scope; it is drawn in the configured "tag stats" colour whenever any tagged items exist in the current window. Every tag change updates it immediately.

### 10.6 PwrZTree additions
- Tags key on provider path (`PSPath`), so identical names on different providers never collide; on case-sensitive providers, `a.txt` and `A.txt` are distinct.
- Tags survive F3 refresh by path match; when an item is renamed/moved by PwrZTree its tag moves with it.
- Programmatic: `$zt.Tagged` returns tagged items; `Show-PwrZTree -Tag <paths>` pre-tags; on exit tagged items are written to the pipeline (§15.9).

---

## 11. Launching programs (manual 2.11)

**Two program kinds:** console (text) programs and GUI programs. **Two modes:** *synchronous* — the program runs as a child; PwrZTree waits, and can refresh its model when the child ends (console programs take over the screen; a synchronous GUI program makes PwrZTree look frozen); *asynchronous* — the program is started detached; PwrZTree continues immediately but cannot know when to refresh.

**Launch routes:** Open / Alt-Open (and extension handlers); eXecute / Alt-eXecute (tree and file windows); F9 application menu entries; configured editor / viewer / compare tools.

**Default rules (ZTW, Windows):**
| | Rule | Exceptions |
|---|---|---|
| GUI | asynchronous, own window | synchronous when started from an extension handler, an F9 menu entry or the eXecute prompt |
| Console | synchronous, in PwrZTree's terminal | asynchronous (own window) when started directly by Open, by Open via an association, or by Alt-Open / Alt-eXecute |

Users can force a mode in their command: `start` to detach, `start /wait` to block (with the quirk that the first quoted argument of `start` is the window title).

**PwrZTree mapping:**
- *Synchronous* = run in the caller's runspace (pwsh commands) or `& native.exe` / `Start-Process -Wait -NoNewWindow` (native) after suspending the TUI (leave alternate screen buffer, restore cooked mode); resume and refresh afterwards.
- *Asynchronous* = `Start-Process` (GUI / new window, where the platform supports it), or `Start-ThreadJob` for pwsh script blocks (output collected; a status indicator shows running jobs; job completion triggers a refresh of affected containers — improvement over ZTW). On Linux/macOS there may be no "new window": async console programs run as background jobs with output captured, viewable from a jobs list (TODO(verify) UX).
- GUI detection: Windows PE subsystem via `Get-Command` / file header; on Unix treat `xdg-open`/`open` targets as GUI.
- Users force modes in pwsh idioms: `Start-Process` (detach), `Start-Process -Wait` / `&` (block), trailing `&` (pwsh 7 background job).

---

## 12. Non-US keyboards (manual 2.12)

Some commands use an unshifted US punctuation key with Ctrl or Alt (`\` `;` `[` `]`). On layouts where that character needs Shift or AltGr, the combo is hard or impossible. ZTW lists alternative keys for German, French, French-Canadian and Swedish/Finnish layouts and suggests trying Ctrl/Alt/AltGr variants at a prompt for other layouts.

Affected functions: previous-treespec toggle (Ctrl-\ / Ctrl-;), jump to ordinal (Alt-\ / Alt-;), delete bookmark (Ctrl-[), delete all bookmarks (Ctrl-]), filespec group begin/end markers (Alt-[ / Alt-]).

PwrZTree:
- Read keys with `[Console]::ReadKey($true)`. Match commands on `ConsoleKeyInfo.Key` + `Modifiers` for letters/function keys, and on `KeyChar` for punctuation; accept both forms.
- Every binding lives in a key map (`$PwrZTree.KeyMap`) the user can edit; ship layout presets (de, fr, fr-CA, sv/fi) equivalent in purpose to ZTW's table, each command reachable without AltGr.
- Every Ctrl/Alt command is also reachable via the F4 menu-cycle key (DN-23d), which is the universal fallback for terminals that do not deliver a combo (common on Linux/macOS: Alt arrives as ESC prefix; Ctrl-punctuation often arrives as nothing). TODO(verify) per-terminal matrix (Windows Terminal, conhost, iTerm2, GNOME Terminal, tmux).
- AltGr on Windows arrives as Ctrl+Alt: never bind a command to Ctrl+Alt+printable.

---

## 13. Error log (manual 2.13)

Records errors from the last tagged-item operation or Mirror (enable/disable via a setting, "error summary dialog").

Flow: when such an operation finishes with ≥1 error, a dialog shows the error count and offers:
- **V** view the log in the internal viewer;
- **S** save it as a permanent file, default name `YYYYMMDD@HHMMSS.log`;
- **F4** choose whether saving includes all errors of this session or only the last operation;
- **F5** tag every item that failed in the last operation (so the user can retry with the same Ctrl command after fixing the cause);
- Esc closes.

PwrZTree:
- Each failure is a real `System.Management.Automation.ErrorRecord` captured from the provider cmdlet (`-ErrorAction Continue -ErrorVariable`), with `TargetObject` = source item, `CategoryInfo.Activity` = PwrZTree operation, plus an operation id. Stored in `$zt.ErrorLog` (session) and also appended to the caller's `$Error` (setting).
- View = formatted table (`Item`, `Operation`, `Category`, `Message`); Enter on a row shows `Format-List * -Force`.
- Save = `Export-Clixml` (`.clixml`, round-trippable) or text log; default name kept.
- F5 tags by `TargetObject` path.
- Errors from every operation (not just tagged ones) are captured; the dialog only auto-opens for tagged/Mirror operations as in ZTW.

---

## 14. Scope cross-reference

`●` = acts on that scope · `○` = depends on window/option · blank = n/a. "List" = items listed in the current file window (container, branch, drive or all drives depending on the window).

| Command | Item | Tagged in list | Container | Branch | Drive | All drives | Provider needs |
|---|---|---|---|---|---|---|---|
| Copy / Move (C/M) | ● | | | | | | COPY / MOVE |
| Ctrl-C / Ctrl-M | | ● | | | | ○ (Global) | COPY / MOVE |
| Alt-C / Alt-M (file) | | ● (keeps structure) | | | | ○ | COPY/MOVE + NEW |
| Delete (D) | ● | | ● (empty, tree) | | | | REMOVE |
| Ctrl-D | | ● | | | | ○ | REMOVE |
| Alt-P Prune | | | ○ | ● | | | REMOVE + TREE |
| Alt-G Graft | | | | ● | | | MOVE + TREE |
| Alt-M Mirror (tree) | | | | ● | | | COPY + NEW (+REMOVE) |
| Rename (R) | ● | | ● (tree) | | | | RENAME |
| Ctrl-R | | ● | | | | | RENAME |
| Attributes (A) | ● | | ● (Alt-A tree, F4 = branch) | ○ | | | FS |
| Ctrl-A | | ● | | | | | FS |
| New date (N) | ● | | ● (tree N) | | | | FS |
| Ctrl-N | | ● | | | | | FS |
| Edit / View / Print / Open | ● | | | | | | READ (WRITE) |
| Ctrl-E / V / P / O | | ● | | | | | READ |
| Ctrl-S Search | | ● | | | | | READ |
| Ctrl-B / Alt-B | | ● / ● item | | | | | — |
| eXecute / Alt-X | ● (bound as `$_`) | ● (bound `$ZtTagged`) | ● (location) | | | | — |
| Compare (tree C) | | | ● | | | | NAV (+READ binary) |
| Alt-C Compare (tree) | | | | ● | | | NAV |
| Alt-F4 (file) | | | ○ Normal | ○ Branch filter | ○ Showall | ○ Global | NAV |
| Tag / Untag (T/U) | ● (file) | | ● (tree) | | | | — |
| Ctrl-T / Ctrl-U | | | ● list (file) | | ● (tree) | | — |
| Ctrl-F7/F8/F9 (tree) | | | | ● | | | — |
| Alt-T/Alt-U attributes (tree) | | | | | ● | | FS |
| Alt-T/Alt-U (file) | ○ | | ○ C | ○ B | | | — |
| Invert I / Ctrl-I | ● (file) | | ● (tree I) | | ● (tree Ctrl-I) | | — |
| Log L / Ctrl-L / Alt-L | | | | | ● | ○ (`*`) | NAV |
| Release Alt-R | | | ○ | ○ | ○ | ○ | — |
| F3 / Alt-F3 | | | ● | ○ | | | NAV |
| Branch / Showall / Global (B/S/G) | | | | ● | ● | ● | NAV |
| Ctrl-F5 / F5 archive | ● / | ● | | | | | FS |
| Volume / Wash / Format / Avail | | | | | ● | | FS (+WIN) |
| sHortcut / Ctrl-H | ● | ● | ● (tree) | | | | FS (+WIN for .lnk) |
| Ctrl-Ins clipboard | ● | ● (T) | ● (tree) | | | | — |

---

## 15. PowerShell integration notes

### 15.1 Entry point and runspace
- `Show-PwrZTree [-Path <provider path[]>] [-Tag <string[]>] [-Filespec <string>] [-PassThru] [-WhatIf] [-Confirm]` runs **in the caller's runspace** (no child process). All provider work uses the caller's session state, so the caller's PSDrives, modules, credentials and `$PWD` are visible; eXecute commands see and modify the caller's variables.
- A scriptable API object (`$zt` / `Get-PwrZTreeSession`) exposes `Log`, `Release`, `Tag`, `Untag`, `Tagged`, `ErrorLog`, `Current`, used by Zlist scripts, Assist plug-ins and tests.

### 15.2 Provider operation mapping (per command family)

| Family | Cmdlets | Registry (LEAFPROP values) | Flat providers (Env/Variable/Function/Alias) | Cert: | Unix FS |
|---|---|---|---|---|---|
| Enumerate / log | `Get-ChildItem -LiteralPath -Force`, `Get-Item` | keys via GCI; values via `Get-Item` → `.Property` + `Get-ItemProperty` | GCI of root; no tree | stores → certs | same; hidden = dot-files; `-Force` shows them |
| Copy | `Copy-Item -LiteralPath -Destination [-Recurse for containers]` | `Copy-ItemProperty` for values; `Copy-Item -Recurse` for keys | `Copy-Item` to new name in same drive (TODO(verify) support per provider) | greyed | same |
| Move / Graft | `Move-Item` | `Move-ItemProperty`; keys `Move-Item` | greyed | `Move-Item` between stores | same |
| Rename | `Rename-Item -NewName` | `Rename-ItemProperty` | `Rename-Item` | greyed | case-only rename is a plain rename |
| Delete / Prune | `Remove-Item [-Recurse]`; Recycle Bin via `Microsoft.VisualBasic.FileIO.FileSystem` on Windows only (documented exception) | `Remove-ItemProperty` / `Remove-Item` key | `Remove-Item` | `Remove-Item [-DeleteKey]` | Trash: optional, freedesktop spec (TODO(verify)) |
| Make | `New-Item -ItemType Directory` | `New-Item` (key) ; new value = `New-ItemProperty` (extra command in file window, PwrZTree-only, TODO(verify) key) | `New-Item -Name -Value` | greyed | same |
| Attributes | `Set-ItemProperty -Name Attributes` | greyed (show value kind) | greyed | greyed | mode string (`UnixMode`); setting mode: `chmod` or `[IO.File]::SetUnixFileMode` (documented exception) |
| New date | `Set-ItemProperty -Name LastWriteTime/CreationTime/LastAccessTime` | greyed | greyed | greyed | CreationTime not settable on most Linux FS → removed from F4 cycle |
| View / Search / Print / JFC | `Get-Content -Raw`/`-AsByteStream`; `Select-String`; `Compare-Object` | value data rendered as text (REG_BINARY as hex) | `Get-Content` (Env/Function/Variable support it) | properties sheet only | same |
| Edit | external editor (FS) ; inline `Set-Item`/`Set-ItemProperty`/`Set-Content` elsewhere | inline value editor | inline | greyed | `$env:EDITOR` |
| Compare | `Compare-Object` on name; `LastWriteTime`/`Length`; `Get-FileHash` (Binary) | compare value names + data | names + values | thumbprints | case-sensitive names |
| Archive (F5, Alt-F5) | `Compress-Archive` / `Expand-Archive`; browse via zip provider | greyed | greyed | greyed | same |
| Avail / Volume / Wash / Format | `Get-PSDrive` Free/Used ; `Set-Volume` ; `cipher /w` ; `Format-Volume` | n/a | n/a | n/a | Avail from `Get-PSDrive`/`df`; others greyed |
| Shortcut / Goto | WScript.Shell `.lnk` (Windows); `New-Item -ItemType SymbolicLink`; `LinkTarget` | greyed | greyed | greyed | symlinks |
| Context menu (Shift-F10), Oops | Shell.Application COM (Windows) | greyed | greyed | greyed | greyed / Trash folder |

Capability probing: on first use of an operation on a provider, failures with `PSNotSupportedException` / `NotSupported` category mark that capability unavailable for that provider for the session, so the menu greys it from then on.

### 15.3 -WhatIf / -Confirm semantics
- Every mutating operation is executed via the provider cmdlet with `-WhatIf:$WhatIfPreference -Confirm:$false`; PwrZTree's own prompts (P-COPY, P-DEL, Prune word) **are** the confirmation layer, so cmdlet-level confirmation is suppressed to avoid double prompts.
- `Show-PwrZTree -WhatIf`: session-wide dry run. Mutating commands run their full prompt chain, then *report* each would-be action (in the error/activity log view, as `What if: Performing the operation "Copy File" on target ...`) instead of executing; the model is not changed. Menu status line shows "WHATIF".
- `-Confirm`: forces per-item confirmation in every tagged operation (as if F4 "confirm each" were set), and makes all deletes ask even when the user picked "All".
- ConfirmImpact used when PwrZTree's API functions are called from scripts: High for Delete/Prune/Wash/Format/one-way Mirror, Medium for Move/Graft/Rename/Attributes/New date, Low for Copy/Make.
- `$ErrorActionPreference` in the caller is ignored inside the TUI (errors always go to the error log); API calls honour it.

### 15.4 Tagging and the pipeline
- `Show-PwrZTree` accepts pipeline input: `Get-ChildItem *.log -Recurse | Show-PwrZTree` logs the containers of the piped items and pre-tags them; strings are treated as paths.
- On exit (Q/Alt-Q/Ctrl-Q) the tagged items are written to the output pipeline as their provider objects (`FileInfo`, `DirectoryInfo`, `RegistryKey`, `DictionaryEntry`, `X509Certificate2`, ...) with an added `PwrZTreeTagged` note property — enabling `Show-PwrZTree | Remove-Item -WhatIf`. Registry values are emitted as `[pscustomobject]@{PSPath; Name; Value; Kind}`. `-PassThru:$false` / setting suppresses output. Quitting with Esc-confirm `N` emits nothing. TODO(verify) whether Alt-Q should emit the current item when nothing is tagged.

### 15.5 Prompts (IL-00 summary)
PSReadLine-hosted input with PowerShell completion and history in every path/name/command prompt; ZTW's candidate lists exposed as completion results; F2 Browse, F11 bookmarks and option toggles kept as temporary key handlers.

### 15.6 eXecute, Alt-eXecute, Alt-B, Ctrl-B
- Bound variables for every command line:
  - `$_` / `$PSItem` / `$ZtItem` — current item (in the tree: the current container item);
  - `$ZtTagged` — array of tagged listed items (also piped in as pipeline input when the line starts with `|`, e.g. `| Rename-Item -NewName { $_.Name.ToLower() }`, TODO(verify) syntax);
  - `$ZtContainer` — current container item; `$ZtOther` — current container of the opposite panel; `$ZtSession` — API object.
- eXecute = synchronous in the caller's runspace; Alt-eXecute = `Start-ThreadJob` with the same variables passed via `$using:` (or `Start-Process pwsh` with `-EncodedCommand` when the setting "detach to new window" is on).
- Alt-B = `ForEach-Object` over the current item only; a PwrZTree extension "Ctrl-Alt-B" (TODO(verify) key) runs the line once per tagged item.
- Ctrl-B writes a `.ps1` (default) with one expanded line per tagged item.
- Native commands get FileSystem paths (`$_.FullName`/`ProviderPath`); for non-FS items `$_` is still the provider object.
- Legacy `%1`-style batch parameters (Batch Parameters spec) remain available behind a setting for `.cmd` output.

### 15.7 Logging, refresh, ZLog
- Logging = `Get-ChildItem` driven by PwrZTree's own breadth-first walker (not `-Recurse`) so it can honour depth, exclusions, Esc interruption, and per-container error capture.
- Exclusion list = `$PwrZTree.Settings.NoLog` (wildcard provider paths).
- Refresh = re-enumerate and diff by `PSPath`, carrying tags over. Optional auto-refresh (Ctrl-F3) polls; FileSystemWatcher may be used on FS as an optimisation.
- ZLog = `Export-Clixml` / `Import-Clixml` of the model (paths, logged state, tags); Merge replaces per-drive.

### 15.8 Error log
Captured `ErrorRecord`s (§13), exportable with `Export-Clixml`, also appended to `$Error`. `Get-PwrZTreeErrorLog [-LastOperation]` returns them after the TUI exits.

### 15.9 Quit variants
| Key | PwrZTree |
|---|---|
| Q | exit; restore caller location; emit tagged items |
| Alt-Q | exit; `Set-Location` caller to current container (any provider); emit tagged items |
| Ctrl-Q | exit and start a new nested `pwsh -NoExit` at the current container when not hosted interactively; otherwise same as Alt-Q |
| Alt-Z Z | save state (Export-Clixml) then exit |

### 15.10 Platform notes
- No drive letters on Unix: the "drive" prompt and `<`/`>` cycle over `Get-PSDrive` (`/`, `Env`, `Variable`, `Function`, `Alias`, `Temp`, user-defined).
- Case: name comparisons (Compare, Alt-T Name/Extension, spell search, duplicates filter) use the provider's case rule; ZTW's Compare "Case" option becomes the override.
- Attributes ↔ Unix mode (P-ATTR); Hidden ↔ dot-prefix (read-only indication only).
- Recycle Bin, `.lnk`, shell context menu, 8.3 names, UNC, volume label, format: Windows only; hidden elsewhere.
- Line endings and encodings: Search/View/Batch default to UTF-8; Ctrl-B F4 cycles encodings.
- Key input: `[Console]::ReadKey`; VT rendering only; F4 menu cycle as universal modifier fallback (§12).

---

## Appendix A. Open TODO(verify) items

Collected from the text above; each needs observation of ZTreeWin or a design decision.

1. IL-00: PSReadLine `ReadLine` confined to one TUI row / not re-entrant with the outer prompt.
2. IL-00: destination candidates via completion on an empty line vs a dedicated key (Ctrl-T).
3. IL-00: Alt-C / Alt-Shift-C for case cycling conflicts with user edit modes.
4. IL-00: Alt-. → Alt-* replacement for inserting `*`.
5. IL-02: feasibility of swapping PSReadLine in-memory history per prompt type.
6. IL-02: default of `RecordOperationsInHistory`.
7. IL-03: exact order of the Tab case cycle; whether case-only rename needs a two-step rename on Windows.
8. IL-05: lift the 255-character input limit?
9. P-ATTR: Unix mode setting path (provider property vs `SetUnixFileMode` exception).
10. P-DATE: chaining several date units in one adjust string.
11. P-DEL: support freedesktop/macOS Trash.
12. P-RELEASE: exact hot letters.
13. P-PRINT: keep Print in v1?
14. §0.3: Registry key LastWriteTime exposure; Copy-Item support on Env/Variable/Function/Alias; macOS case-sensitivity detection.
15. DN-01: enumerate Unix mount points beyond `/`.
16. DN-02: Branch window never logs implicitly.
17. DN-03: order of target prompt vs options; whether existing tags are kept.
18. DN-05: content editing on non-FS providers in v1.
19. DN-09: Invert menu letters in the tree.
20. DN-21/FN-19: `UseUserPrompt` default; pause on errors after Ctrl-Enter; native exe working dir on non-FS locations.
21. DN-23y: case-insensitive spell search on case-sensitive providers.
22. DC-10: Unix volume label.
23. DC-11: legacy `.zls` import.
24. DC-15: confirmation on bookmark deletion.
25. DA-02: must the compare target branch be logged?
26. DA-05: tags/logged state after cross-volume graft.
27. DA-06: Unix hide-by-rename.
28. DA-10: Mirror interruption confirmation; "older" on dateless providers.
29. DA-15: Unix attribute-filter syntax.
30. DA-18 / DA-22 / DA-25: include Wash, Format, Zoom/Video in v1?
31. DA-20: ZLog snapshot content.
32. FN-01: Registry value kind change.
33. FN-04: multi-string/binary registry value editor.
34. FN-10: tag follows a moved item.
35. FN-12: Open on non-FS providers.
36. FN-21t: Space-inverts-tag also moves down?
37. §6 general: "no tagged items" behaviour; FC-03 source tags after copy.
38. FC-02: Ctrl-B append vs overwrite.
39. FC-05: tagged edit on non-FS.
40. FC-09: Ctrl-J with wrong tag count.
41. FC-17: Esc during search.
42. FA-20e: archive browsing provider (bundled vs SHiPS).
43. §9: Log Options hot letters and special-folder list.
44. §11: async console programs on Unix (jobs UX).
45. §12: per-terminal modifier delivery matrix.
46. §15.2: New-ItemProperty key in file window; Copy-Item on flat providers.
47. §15.4: Alt-Q emitting current item when none tagged.
48. §15.6: leading `|` pipeline syntax; key for "run per tagged item".
