# 3. Feature Descriptions

> Clean-room functional specification for **PwrZTree**. This section describes the *behaviour* of
> the ZTreeWin 2.x feature set that PwrZTree emulates, in our own words, together with the rules
> needed to implement it and the way each feature generalises to PowerShell providers and to
> pwsh 7 on Windows, Linux and macOS. Examples are original and were constructed for this
> document; option codes and key names are terms of art.
>
> Conventions used below:
>
> * **DW** = Directory Window, **FW** = File Window, **SFW** = Small File Window, **TF** = tagged files.
> * **CO-pX** = configuration option on Alt-F10 page *p*, letter *X* (e.g. CO-4E = page 4, option E).
> * **FS-only** / **Win-only** flags a behaviour that only makes sense on the FileSystem provider
>   or on Windows. Everything not flagged is expected to work on every provider/platform.
> * `TODO(verify)` marks a point where the source material is ambiguous or where we inferred
>   behaviour; these must be checked against a running ZTreeWin before being frozen.

## 3.0 Cross-cutting design constraints

These constraints apply to every feature in this section and override any Windows-specific
detail of the original.

1. **PowerShell-native, provider-agnostic.** PwrZTree browses any PSDrive: `FileSystem` (all
   platforms), `Env:` (all platforms), `Registry` (`HKLM:`, `HKCU:`; Windows only),
   `Variable:`, `Function:`, `Alias:`, `Cert:` (Windows only) and third-party providers.
2. **Capability detection, not provider name checks.** Each operation is enabled per provider
   from the provider's implementing type and capabilities:

   | Capability | Detected from | Enables |
   |---|---|---|
   | Hierarchical tree | provider derives from `NavigationCmdletProvider` | DW tree, branch/Showall views, Alt-Copy path modes, Mirror, Graft |
   | Flat container | derives from `ContainerCmdletProvider` only | single-level "directory" (e.g. `Env:`), Copy/Rename/Delete inside the drive |
   | Item content | implements `IContentCmdletProvider` | internal viewer on raw content, Gather, file compare |
   | Item properties | implements `IPropertyCmdletProvider` | viewer "property sheet" mode, Registry values as leaf items |
   | Filters / wildcards | `ProviderCapabilities` (`Filter`, `ExpandWildcards`) | push filespec down to provider when possible |
   | Credentials / transactions | `ProviderCapabilities` | ignored (not used by PwrZTree) |

   Anything not detected is greyed out on the command menu instead of failing at run time.
3. **Leaf model per provider.** PwrZTree shows *containers* in the DW and *leaves* in the FW:

   | Provider | DW nodes | FW entries | Notes |
   |---|---|---|---|
   | FileSystem | directories | files | full feature set |
   | Registry (Win-only) | keys | **values** of the key (from `Get-ItemProperty`), plus a synthetic `(default)` | values are not provider items; PwrZTree adapts them so Copy/Rename/Delete map to `Copy-ItemProperty`/`Rename-ItemProperty`/`Remove-ItemProperty` |
   | Env, Variable, Function, Alias | single root container | items | flat; no Alt-Copy path modes; no timestamps |
   | Cert (Win-only) | stores / store locations | certificates | read-mostly; Copy/Move between stores via `Move-Item` where supported |
   | Third-party | per capability table | per capability table | |
4. **VT-only rendering.** No Win32 console API is used. Output is ANSI/VT escape sequences
   (`$PSStyle`, SGR colours, alternate screen buffer `CSI ?1049h/l`, SGR mouse `CSI ?1000;1006h`).
   Features of the original that resized or reconfigured the console window are reduced to
   what a terminal emulator permits (see 3.12/3.13).
5. **Cross-platform file locations.** Configuration and data live in per-user directories that
   .NET already maps per OS:

   | Purpose | API | Windows | Linux / macOS |
   |---|---|---|---|
   | Config (options, rename language, colours, menu, no-log list): **levels**, see `CLAUDE.md` "Configuration" (2026-10-26, supersedes `%APPDATA%`) | the module's `Configuration/`, then `Split-Path $PROFILE.AllUsersAllHosts` + `/PwrZTree`, then `Split-Path $PROFILE.CurrentUserAllHosts` + `/PwrZTree` | `…\Documents\PowerShell\PwrZTree` | `~/.config/powershell/PwrZTree` |
   | Data (path/filespec histories, macros, saved volumes, error logs) | `[Environment]::GetFolderPath('LocalApplicationData')` + `/PwrZTree` | `%LOCALAPPDATA%\PwrZTree` | `$XDG_DATA_HOME/PwrZTree` or `~/.local/share/PwrZTree` |
   | Session temp (equivalent of `ZTMP###`) | `[IO.Path]::GetTempPath()` + `PwrZTree-<pid>` | `%TEMP%` | `$TMPDIR` or `/tmp` |
   | Module-shipped defaults | the module's `Configuration/` (the first level above) | | |

   An explicit `-ConfigPath` (equivalent of ZTreeWin's "Start in" alternate configuration
   directory and of `/ZI`, `/ZC`) adds one more level, on top of the others.

---

## 3.1 Copying and moving files

### 3.1.1 Purpose

Duplicate (Copy) or relocate (Move) the current file, or all tagged files, to another
container, optionally renaming them on the way (rename masks, 3.3), controlling attributes of
the result, resolving name clashes interactively or by policy, and optionally recreating the
source directory structure under the destination.

### 3.1.2 General rules (all copy/move variants)

* **Copy** always produces an independent duplicate.
* **Move within the same volume/drive** is a rename of the directory entry (no data copy).
  **Move across volumes** is copy-then-delete: the source is deleted only after its copy
  completed successfully.
* **Timestamps.** Last-write time is always preserved. Creation and last-access times are
  preserved by default; the original's `/API` mode traded this for preserving NTFS extras
  (`/APIT` in 2.4 preserves both). PwrZTree: always copy content with .NET streams and then
  restore `CreationTimeUtc`, `LastAccessTimeUtc`, `LastWriteTimeUtc`; on Linux creation time
  cannot be set and is skipped silently. Alternate data streams (Win-only, NTFS) are copied
  only when the `-PreserveStreams` option is on. Security descriptors / ACLs / POSIX modes:
  ACLs are never copied (as in the original); POSIX mode bits **are** copied on Unix because
  they carry the executable bit. `TODO(verify)` whether users expect ACL preservation as an option.
* **Attributes.** System and Hidden are carried over from the source. Read-only and Archive on
  the target are governed by two tri-state toggles available on the "To:" prompt:

  | Key | Toggle | Values | Default from |
  |---|---|---|---|
  | F5 | target Read-only | `=R` keep source state, `+R` force on, `-R` force off | CO-6C (default `=R`) |
  | F6 | target Archive | `=A`, `+A`, `-A` | CO-6D (default `+A`) |

  Platform mapping: on Unix, "Read-only" = owner write bit cleared; "Hidden" = leading-dot
  name (cannot be toggled without renaming, so it is never changed by copy); System and
  Archive do not exist and the F6 toggle is hidden. Non-FS providers: toggles hidden.
* **Move of a protected source.** Moving a file whose source carries Read-only, System or
  Hidden always raises an error prompt that must be explicitly overridden (Override) or
  cancelled (Esc). Copy does not.
* **Destination syntax.** The destination accepts absolute paths, relative paths, environment
  variable references and (Win-only) 8.3 short names. PwrZTree: accepts any PowerShell path
  (`HKCU:\Software\X`, `~/bak`, `$env:TEMP`-style expansion via
  `$ExecutionContext.InvokeCommand.ExpandString` restricted to variable references), resolved
  with `Resolve-Path`/`GetUnresolvedProviderPathFromPSPath`.
* **Cross-provider copy** (e.g. Env: → FileSystem) is **not** a copy; PwrZTree refuses it with
  "Destination is on a different provider" and suggests the Export command (writes the item's
  content/value to a file). `TODO(verify)` scope of an Export command — not in the original.

### 3.1.3 Single-file Copy / Move (FW, keys `C` / `M`)

Prompt sequence:

1. **As:** — new name. Enter = unchanged. Accepts a literal name, a rename mask (3.3.1), a
   find-and-replace string (3.3.2) or a `|`-chain of them.
2. **To:** — destination container. F5/F6 toggles as above. F2 (browse tree) and F11
   (bookmarks) pick a destination; history Up/Down (3.6).
3. *Only if the destination does not exist:* **"Destination missing – create it?"**
   `Yes` creates the whole path (`New-Item -ItemType Directory -Force` or provider equivalent);
   `No` abandons this file.
4. *Only if the target name already exists:* **Replace prompt.** The prompt shows source and
   target side by side and highlights which of size / timestamp / attributes differ.
   Responses:

   | Response | Effect |
   |---|---|
   | Yes | replace target |
   | No | skip this file |
   | JFC | compare contents first. If identical → ask "identical, replace?"; if different → launch the configured compare tool (3.9), then ask "different, replace?" |
   | Rename **Src** | go back to *As:* to choose another name for the incoming file |
   | Rename **Tgt** | prompt for a new name for the *existing* target, rename it, then complete the copy/move under the original name |

5. **Self-copy.** Copy/Move into the same container with the same name is rejected
   ("cannot copy onto itself"). For **Copy only**, an extra response **Rename Seq** creates
   `name(N).ext` where N is the lowest integer ≥ 2 that does not exist
   (`TODO(verify)` that numbering starts at 2 and how it treats an existing `name(2).ext`).

### 3.1.4 Tagged-file Ctrl-Copy / Ctrl-Move (FW, `Ctrl-C` / `Ctrl-M`)

All tagged files go to **one** destination container.

1. **As:** as above, plus **F4 Confirm** toggle: when on, each file shows its computed new
   name and asks for confirmation even if no clash exists (useful to preview complex masks).
   Default of F4 comes from CO-4E (3.7).
2. **To:** as above.
3. **Create destination?** as above.
4. **Replace policy prompt** ("Replace existing targets automatically?"). This is asked once,
   before processing starts:

   | Key / response | Meaning |
   |---|---|
   | F2 (cycles) | which protected targets (R, S, H combinations) may be replaced without an extra error prompt; default from CO-6A |
   | Yes | replace every clashing target (subject to F2) |
   | No | ask per file (step 6) |
   | Older | replace only when target LastWriteTime < source LastWriteTime |
   | neVer | never replace; copy only names that do not exist yet |
   | Rename Seq | never replace; store clashing files as `name(N).ext` |
   | Esc | cancel the whole operation |

   The prompt is suppressed when the destination is empty and CO-4C = No.
5. **Protected target error** (target is R/S/H and not covered by F2): `F2` widen the policy
   then Enter to retry; `Override` this file only; Enter skip; Esc abort the remaining files.
6. **Per-file replace prompt** (only after answering *No* in step 4): same responses as 3.1.3
   plus `All` (replace all remaining), `Older` (switch to older-only for the remainder),
   `neVer` (switch to never for the remainder).

Untagging: after the run, successfully processed files are untagged; whether files that failed
are untagged too is governed by the Partial-untag rule (CO-4O). On completion the operation may
pause to show elapsed time and throughput (CO-4D).

#### Replace decision algorithm (normative)

```
function Decide(src, tgt, policy, protectMask):
    if not exists(tgt): return COPY
    if policy == NEVER: return SKIP
    if policy == RENAME_SEQ: return COPY_AS(nextSeqName(tgt))
    if policy == OLDER and not (mtime(tgt) < mtime(src) - tolerance): return SKIP
    if policy == ASK: answer = promptPerFile(); (may change policy for the remainder)
    if isProtected(tgt) and (attrs(tgt) ∩ {R,S,H}) ⊄ protectMask:
        answer = promptProtected()     # Override / Skip / widen mask / Abort
    return REPLACE
tolerance = 2 s if CO-7A else 0; plus exactly 3600 s treated as equal if CO-7B
```

Provider generalisation: providers without `LastWriteTime` on their items (Env, Variable,
Function, Alias, Registry values) disable `Older` and the timestamp column of the replace
prompt. "Contents" for JFC on those providers = the item's string value.

### 3.1.5 Alt-Copy / Alt-Move with paths (FW, `Alt-C` / `Alt-M`)

Tagged files are copied/moved so that their **directory structure is recreated** under the
destination; missing directories are created.

Differences from directory Mirror (3.2.1): only tagged files are processed; containers that hold
no tagged file are not created; container attributes and container timestamps are not copied;
the replace prompt is always available; there is no synchronisation mode.

**Path mode.** When the source view is Showall/Global, or the current directory is a drive root,
the full path is always reproduced and the prompts are identical to Ctrl-Copy. Otherwise (Normal
or Branch FW below the root) an extra prompt follows *To:* — **"Source paths: Full / Current /
Relative"** — `P` cycles, `F`/`C`/`R` select. Default `Full`, or CO-5X, or `/PMC|/PMF|/PMR`.
CO-5Y switches the default to Relative right after an Alt-Compare against the same destination.

Worked example. Current directory `D:\Work\Site`, tagged file `D:\Work\Site\img\logo.png`,
destination `E:\Bak`:

| Mode | Resulting file | Rule |
|---|---|---|
| Full | `E:\Bak\Work\Site\img\logo.png` | source path without the drive/root is appended to the destination |
| Current | `E:\Bak\Site\img\logo.png` | name of the current directory plus everything below it |
| Relative | `E:\Bak\img\logo.png` | only the part below the current directory |

Provider generalisation: "root" is the PSDrive root; Full mode strips the drive qualifier
(`HKCU:\Software\Acme\Tool` → `<dest>\Software\Acme\Tool`). On Unix the root is `/`, so Full
reproduces the whole absolute path below the destination. Flat providers have no path modes.

Processing order: files are sorted by path before processing so that each destination container
is created once, unless CO-3D asks to keep the on-screen order.

---

## 3.2 Copying and moving directories (branches)

### 3.2.1 Alt-Mirror (DW, `Alt-M`)

**Purpose.** Replicate the current branch (the directory and everything logged below it) under
a destination, including empty directories, directory attributes and directory timestamps,
optionally deleting or back-filling to synchronise.

**Rules.**

* Only *logged* content participates. A branch must be fully logged to be mirrored completely.
  A "structure only" mirror is obtained by logging the tree without files first.
* By default a file is copied when it is absent in the destination or the source is newer;
  equal-or-newer targets are left alone. `F4` on *To:* enables the replace-policy prompt
  (same table as 3.1.4) for other behaviour.
* `F8` on *To:* cycles the **synchronisation mode**:

  | Mode | Copies | Deletes | Direction |
  |---|---|---|---|
  | Synch: No (default) | source → dest (new/newer) | nothing | one way |
  | Synch: One way | source → dest | items in dest that do not exist in source | one way |
  | Synch: Two way | missing/newer items both directions | nothing | both sides are source and destination |

  Selecting a synchronising mode triggers a final caution prompt (Yes / No / Esc) that states
  what will be deleted or back-copied.
* F5/F6 attribute toggles apply to mirrored files and directories.
* The path-mode prompt (Full/Current/Relative) appears unless the source is a drive root.

**Prompt order:** *To:* (F4, F5, F6, F8) → create destination? → path mode → replace policy (if
F4) → caution (if F8 ≠ No).

**Two-way algorithm (normative).**

```
for each relative path p in union(tree(src), tree(dst)):
    a = src/p ; b = dst/p
    if a exists and b missing:  copy a -> b
    elif b exists and a missing: copy b -> a
    elif both files: newer one overwrites older (respecting 2 s / 1 h tolerance)
    # never delete
```

Provider generalisation: Mirror requires a hierarchical provider supporting `Copy-Item
-Recurse` semantics (FileSystem; Registry keys work but values have no timestamps, so only
"missing" is used as the copy criterion). `TODO(verify)` whether Registry mirroring should be
allowed at all in v1 — recommend: FS-only in v1.

### 3.2.2 Alt-Graft (DW, `Alt-G`)

Moves the current branch (directory + subtree + files) to a new parent. Same volume: a single
rename of the directory entry. Other volume: copy whole branch, verify, then delete source.
Timestamps and attributes preserved. No extra confirmation for R/S/H directories (the OS allows
it). Single prompt: *To:*. Provider generalisation: `Move-Item` on any hierarchical provider
that supports it; cross-drive move on non-FS providers is refused.

---

## 3.3 Renaming files and directories

### 3.3.1 Where the rename language is used

The same rename language (mask, find-and-replace, `|` chaining) is accepted by:

* Rename (single item, `R`) and Ctrl-Rename (tagged, `Ctrl-R`);
* the *As:* prompt of every Copy/Move variant;
* the archive-name prompt (Ctrl-F5) and the shortcut-name prompt;
* the date/time colon pairs (3.3.4) also in Make-directory.

**Confirmation.** Controlled by CO-4E "Rename protection":

| Value | F4 Confirm default | F2 "override attributes" offered | Protected (R/S/H) item needs confirmation |
|---|---|---|---|
| None | No | no | no |
| Confirm (default) | Yes | no | no |
| Attributes | No | yes | yes |
| Confirm & Attributes | Yes | yes | yes |

With *Confirm*, a single-item rename that is **complex** shows the computed result and asks for
confirmation. Complex = the input contains any mask metacharacter (`* ? / < > : " |`), except
that a section consisting of exactly one `*` and nothing else is not complex (so `*.txt` and
`abc.*` are complex only through the other section). Single Rename offers **F5** to recall the
previous name of the most recently renamed item (one-level undo helper).

Rename sets the Archive attribute on the renamed file unless CO-6B = No (Win-only).

### 3.3.2 Rename mask — model

A file name is split at its **rightmost period** into a *name section* and an *extension
section*; every other period is an ordinary character. A name without a period has an empty
extension. (`TODO(verify)`: whether a name whose only period is the first character, e.g.
`.profile`, is treated as name `.profile` + no extension as the filespec rules state; we
assume yes, consistent with 1.4.1 of the original and with Unix dotfiles.)

The mask is split the same way, at its rightmost period **that is not inside a `<…>` or `:…:`
pair**. If the mask has no such period, its extension section is empty, which means the
result will have **no extension** (this differs from `cmd.exe` `ren`). Each mask section is
evaluated against the corresponding source section independently. The result is
`name` if the evaluated extension is empty, otherwise `name + "." + ext`.

**Mask alphabet**

| Element | Name | Consumes source chars | Emits |
|---|---|---|---|
| any ordinary char *outside* a pair | substitution | 1 (if any left) | the char itself (overwrites) |
| `?` | keep-one | 1 (if any left) | the consumed char |
| `/` | drop-one | 1 (if any left) | nothing |
| `*` | keep-group | *k* (see below) | the *k* consumed chars |
| `<text>` | insertion pair | per wildcard inside | ordinary chars inserted (no overwrite); `? / *` inside behave as above |
| `:spec:` | colon pair | per wildcard inside | generated digits/date/time + template chars (3.3.4) |
| `"old"new"ops` | find & replace | – | see 3.3.5 (must start the operation) |
| `|` | pipe | – | feeds the result of the left operation into the right one; no spaces around it |

**Evaluation algorithm (normative).** Validated against all of the original's published rule
examples (28 vectors) with a prototype.

```
EvalSection(src: string, maskSection: string) -> string
  tokens = tokenize(maskSection)
     # each token: (char, kind) with kind ∈ {SUBST, INSERT, KEEP1, DROP1, STAR, COLON(spec)}
     # chars inside <...> are INSERT unless they are ? / * (then KEEP1/DROP1/STAR)
  if count(tokens where kind == STAR) > 1: error "Invalid mask"   # also counts * inside pairs
  cur = 0 ; out = ""
  for i, t in tokens:
     rem = len(src) - cur
     switch t.kind:
       INSERT: out += t.char
       SUBST : out += t.char ; if rem > 0: cur += 1
       KEEP1 : if rem > 0: out += src[cur]; cur += 1
       DROP1 : if rem > 0: cur += 1
       STAR  : need = count(tokens[i+1..] where kind ∈ {SUBST, KEEP1, DROP1})
               k = max(0, rem - need)
               out += src[cur : cur+k] ; cur += k
       COLON : out += expandColon(t.spec, src, ref cur)   # wildcards inside consume as above
  # characters of src never consumed are discarded (this is "truncation")
  return out
```

Consequences (each is one of the original's rules, restated):

1. Ordinary characters **overwrite** position by position; they do not insert.
2. `*` takes "whatever is left over" after reserving one source char for every consuming token
   to its right. `**` is invalid; a later `*` in the same section (after a colon pair, as in
   the manual's `*.*:.001:*`) finds nothing left and adds nothing.
3. More ordinary characters than source characters → the surplus is **appended**.
4. Fewer mask tokens than source chars and **no** `*` → trailing source chars are **dropped**.
5. Surplus `?` / `/` / `*` (nothing left to consume) are silently ignored.
6. `?` and `/` win over `*`: the star only gets what remains after them.
7. A period emitted by an insertion (or kept by a wildcard) is just a character; it becomes the
   extension separator of the *result* only by virtue of being the rightmost period in the
   final string.
8. Unbalanced `<`/`>` or `:` is "Invalid mask"; pairs may be nested (`<…:…:…>` and `:…<…>…:`).

**Original examples** (source `holiday.v2.jpeg`: name section `holiday.v2` (10 chars),
extension `jpeg`):

| Mask | Result | Why |
|---|---|---|
| `X*.*` | `Xoliday.v2.jpeg` | X overwrites `h`, star keeps the rest |
| `*.png` | `holiday.v2.png` | `png` overwrites `jpe`, no star in ext → `g` dropped |
| `*_old.*` | `holida_old.jpeg` | the 4 chars `_old` overwrite the last 4 (`y.v2`) — the classic trap |
| `*<_old>.*` | `holiday.v2_old.jpeg` | insertion instead of substitution |
| `??/*.*` | `hoiday.v2.jpeg` | keep 2, drop 1, keep rest |
| `*.` and `*` | `holiday.v2` | empty extension section removes the extension |
| `abc.*` | `abc.jpeg` | 3 substitutions, no star → rest of name dropped |
| `???????.*` | `holiday.jpeg` | keep exactly 7 |
| `*///.*` | `holiday.jpeg` | star yields 7, then drop 3 |
| `?????????????.*` | `holiday.v2.jpeg` | surplus `?` ignored |
| `<IMG_>*.*` | `IMG_holiday.v2.jpeg` | prefix insertion |
| `*.*<.bak>` | `holiday.v2.jpeg.bak` | inserted period creates a new extension |
| `h*0123456789.*` | `h0123456789.jpeg` | star gets 0; 9 digits overwrite, 1 appended |
| `<x>.*` | `x.jpeg` | insertion only, no star → whole old name dropped |
| `**.*` | *Invalid mask* | two stars in one section |
| `*<_v.*` | *Invalid mask* | unclosed insertion |

Source without extension, `README`: `*.txt` → `README.txt`; `x*` → `xEADME`.

### 3.3.3 Sequence numbers in colon pairs

A colon pair whose content contains digits produces a counter that advances for each item of a
tagged-file operation (single-item rename uses the start value).

Content grammar (inside `:` … `:`):

```
colon      := ( template | seq | date | wildcard | insertion )+
template   := any non-alphabetic char that is not a digit, wildcard, '<', '>' or ':'
               (e.g. - _ [ ] ( ) . = space ; , #)
seq        := [step] ('i' | 'd') start | start
step       := digits                      # default 1
start      := digits | 'x' | '0x'         # x = number of items in the operation, 0x = that number - 1
wildcard   := '?' | '/' | '*'            # consume source chars of the current section
insertion  := '<' text '>'               # literal text, may contain letters
date       := see 3.3.4
```

Rules:

* The **digit count** of `start` is the minimum width (zero-padded). If the counter overflows
  that width, the width grows (no wrap-around).
* `i` = increment (default), `d` = decrement, by `step`.
* `x` / `0x` let a counter be expressed relative to the item count, e.g. "n of N" labelling or
  counting down to 1 (or 0).
* If several counter pairs appear, they share **one** counter whose start value is the value
  of the **last** counter pair in the mask.
* **A pair that is only `x` or `0x` is a constant** (the item count, or one less), not a
  counter: the manual's `*:_01:<_of_>:x:.*` gives `ABC.DEF_01_of_42.XYZ` for the first of 42.
  With `i`/`d` in front, `x` is a counter's start: `*:_dx:<_of_>:x:.*` gives
  `…_42_of_42…` first and counts down; `*:_1d0x:<_of_>:0x:.*` gives `…_41_of_41…`.
* **A countdown never goes below 0.** Observed (ZTreeWin 2.4.217, `*:d1:.*` on five tagged
  files): `a1`, `b0`, then for the third file the rename stops and asks **"Enter new sequence
  number:"**; typing `7` gave `c7`, `d6`, `e5`. Esc there cancels the rest of the operation
  (files already renamed stay renamed).
* Letters that are not date elements and not `i`/`d`/`x` are invalid (`*:00X:.*`), a wildcard
  directly after counter digits is invalid (`*:00?:.*`), and so is an unclosed pair
  (`*:001.*`): all three are the manual's "Invalid mask" examples. Wildcards after template
  characters or date elements are fine (`:mmddyy-*-001:.*`, `*:(001)????:.*`).

Examples (12 tagged files, first is `holiday.v2.jpeg`):

| Mask | First result | Last result |
|---|---|---|
| `*<_>:001:.*` | `holiday.v2_001.jpeg` | `…_012.jpeg` |
| `:5i10:<->*.*` | `10-holiday.v2.jpeg` | `65-…` |
| `*:-d9:.*` | `holiday.v2-9.jpeg` | the 10th file is `-0`; the 11th asks for a new sequence number |
| `*<[>:01:<->:x:<]>.*` | `holiday.v2[01-12].jpeg` | `…[12-12].jpeg` |
| `*<.part=:1:>.*` | `holiday.v2.part=1.jpeg` | `….part=12.jpeg` |

Manual examples, source `ABC.DEF.XYZ` (name section `ABC.DEF`), first of 42 tagged files:
`*:001:.*` → `ABC.DEF001.XYZ`; `:01:*.*` → `01ABC.DEF.XYZ`; `*.:500:` → `ABC.DEF.500`;
`*.*:d99:` → `ABC.DEF.XYZ99`; `*<.>:d100:.*` → `ABC.DEF.100.XYZ`; `*:2i002:.*` →
`ABC.DEF002.XYZ`; `*:-001:.*` → `ABC.DEF-001.XYZ`; `*:[001]:.*` → `ABC.DEF[001].XYZ`;
`*.*:.001:*` → `ABC.DEF.XYZ.001`; `*:(001)????:.*` → `ABC(001).DEF.XYZ`;
`*<.Seq=:001:>.*` and `*:<.Seq>=001:.*` → `ABC.DEF.Seq=001.XYZ`.

### 3.3.4 Date and time in colon pairs

Inside a colon pair, the following case-insensitive elements are replaced by a date/time value.
By default the **system clock at the start of the operation** is used. A single leading selector
letter switches to one of the item's own timestamps:

| Leading selector | Timestamp used |
|---|---|
| (none) | current system time |
| `w` | last-write (modified) time |
| `c` | creation time (on Linux: birth time if available, else last-write — **FS-only**) |
| `a` | last-access time |

| Element | Value | Example (2024-06-30 21:07:05.38) |
|---|---|---|
| `dd` | day, 2 digits | `30` |
| `mm` | month, 2 digits | `06` |
| `yy` | year, 2 digits | `24` |
| `yyyy` | year, 4 digits | `2024` |
| `cc` | century (legacy; `ccyy` == `yyyy`) | `20` |
| `jjj` | day of year | `182` |
| `hh` | hour, 24 h | `21` |
| `nn` | minute | `07` |
| `ss` | second | `05` |
| `t` | tenths of a second | `3` |
| `tt` | hundredths of a second | `38` |

**Place elements** (2.4 additions; syntax observed in ZTreeWin 2.4.217, renaming `a1.txt` in
`…\ztw-rename-sandbox` on drive `C:` labelled `SystemDisk`):

| Element | Value | `*<_>:…:.*` gave |
|---|---|---|
| `%v` | the volume label of the item's drive | `a1_SystemDisk.txt` |
| `%6` | the name (not the path) of the item's directory | `a1_ztw-rename-sandbox.txt` |
| `%j6` | the name of the directory in the other pane of a split screen | `a1_ztw-rename-sandbox.txt` (both panes there) |

`:%j6:` with the screen **not** split closed ZTreeWin (twice, reproducible). PwrZTree makes it
an "Invalid mask: no other pane" error instead. Provider generalisation: `%v` is the drive's
`Description` on a provider without volume labels (empty if it has none); `%6` is the
container's leaf name on any provider.

Manual examples (system time 2005-12-31 23:59:59.99): `*:[mm-dd-yy]:.*` →
`ABC.DEF[12-31-05].XYZ`; `:ccyyjjj.:*.*` → `2005365.ABC.DEF.XYZ`;
`*:.(mm-dd-ccyy)-[hh;nn;ss.tt]:.*` → `ABC.DEF.(12-31-2005)-[23;59;59.99].XYZ`;
`*<.mm=:mm: dd=:dd: yy=:yy:>.*` → `ABC.DEF.mm=12 dd=31 yy=05.XYZ`;
`*:<.mm>=mm<.dd>=dd<.yy>=yy:.*` → `ABC.DEF.mm=12.dd=31.yy=05.XYZ`;
`:mmddyy-*-001:.*` → `123105-ABC.DEF-001.XYZ`.

Examples: `:yyyy-mm-dd_:*.*` → `2024-06-30_holiday.v2.jpeg`; `*<_>:wyyyymmdd:.*` →
`holiday.v2_20240115.jpeg` (file's own mtime); `:yymm-??:*.*` → `2406-holiday.v2.jpeg`
(`??` inside the pair keeps `ho`, the star keeps the rest).

Provider generalisation: providers without timestamps make `w`/`c`/`a` selectors an error
("item has no timestamp"); system-time elements always work.

### 3.3.5 Find-and-replace operations

Syntax: `"old"new"OPS` — the operation must begin with `"`, contain exactly three `"`, and may
end with option letters (any order, case-insensitive). `new` may be empty (deletes `old`); both
may be empty (`"""U`) to only change case. No wildcards. Matching is left to right and
non-overlapping; replaced text is not re-scanned.

| Group | Letter | Meaning | Default |
|---|---|---|---|
| Target (one of) | `N` | name section only; `.` in `old` never matches the extension separator | ✔ |
| | `E` | extension only | |
| | `B` | name and extension, each separately | |
| | `X` | whole file name as one string (the separator period can be matched) | |
| Match | `I` | case-insensitive | ✔ |
| | `C` | case-sensitive | |
| | `1`–`9` | replace at most this many occurrences (per section) | unlimited |
| | `S` | whole-word: occurrence must be bounded by non-letters or the section ends | |
| Case (one of, applied after replacing, to the targeted sections) | `L` | lower case | |
| | `U` | upper case | |
| | `W` | Word Caps: the first letter of the section and every letter after a space or symbol upper, the rest lower (the manual: "the first letter of any word which follows a space or symbol"); digits are not symbols | |

Examples on `holiday.v2.jpeg`:

| Operation | Result |
|---|---|
| `"v2"final"` | `holiday.final.jpeg` |
| `"jpeg"jpg"E` | `holiday.v2.jpg` |
| `"."_"` | `holiday_v2.jpeg` (N: the internal period is in the name section) |
| `"."_"X` | `holiday_v2_jpeg` |
| `"day"night"S` | unchanged (`day` is not a separate word in `holiday`) |
| `"""U` | `HOLIDAY.V2.jpeg` |
| `"""BW` | `Holiday.V2.Jpeg` |
| `"holiday"trip"|*<_>:01:.*` | `trip.v2_01.jpeg` (pipe chaining) |

### 3.3.6 Changing case interactively

On rename-style prompts, `Tab` cycles the case of the name (or name+extension, per CO-4U) and
`Ctrl-Tab` cycles the case of the extension. The manual's order, from the name as typed:
**ALL UPPER → all lower → Word Caps → `*`** (the section left as it is; in Ctrl-Rename the
fourth state puts back the highlighted file's name). In PwrZTree, Tab is PowerShell's
completion (rule 5), so the case cycle moves to **Alt-C** for the name and **Alt-X** for the
extension (both survive SSH; rebindable). The prompt's key line says so.

### 3.3.8 The prompt (observed, ZTreeWin 2.4.217)

* Ctrl-R in the file window, with tagged items: `RENAME 3 tagged files` and `F4 Confirm (yes)`
  on the first line, `to:` and the mask below, and the key line `Enter filename mask  Tab
  Change case  F3 Last  ↑ History  Enter OK  Esc Cancel`. F3 recalls the last mask.
* With Confirm on (the default, or F4), each item shows `RENAMING: a.txt` / `to: a1.txt` and
  asks `Rename this file?` with **All**, **No** (the default), **Yes**, Esc to cancel the rest.
* R on one item: `RENAME file: a1.txt` / `to:`; a complex mask shows the same preview with No,
  Yes, Esc.
* A countdown below 0 stops with `Enter new sequence number:` (3.3.3).

### 3.3.9 PwrZTree: the language is PowerShell functions

The language above is the **legacy syntax**. PwrZTree also takes PowerShell itself on the
same line (`-replace`, `-f`, a script block), and translates every legacy line into that
PowerShell before running it, showing the translation as it is typed. The translators are a
PowerShell configuration file shipped with the module, and every part of them can be changed
or extended by the user's own files. The design (levels, the translators, the variables, where
the code runs, the cmdlet) is in `CLAUDE.md`, "The rename language". The examples in
3.3.2–3.3.5 are its tests: the translated PowerShell must give exactly these results.

### 3.3.7 Platform / provider notes for renaming

* **Case-only renames** on case-insensitive file systems (NTFS, APFS default) need a two-step
  rename via a temporary name; on Linux they are ordinary renames.
* Invalid characters: FileSystem uses `[IO.Path]::GetInvalidFileNameChars()` of the running OS
  (much smaller set on Unix, where `<>:"|?*` are legal in names — PwrZTree still treats them as
  mask metacharacters, so such names can only be produced via find-and-replace or a quoted
  literal `TODO(verify)` escaping scheme). Registry key names may not contain `\`; Env names may
  not contain `=`.
* The name/extension split is applied to every provider's leaf name (e.g. `HKCU:\…\Foo.Bar`
  key, `$env:PSModulePath`), which is harmless and keeps behaviour uniform.
* Rename of Registry *values* uses `Rename-ItemProperty`; of Env/Variable/Function/Alias items
  `Rename-Item`.

---

## 3.4 Batch parameters and environment variables

### 3.4.1 Purpose

Pass information about the current item, the opposite pane's item and the tagged set to
external commands. Three substitution mechanisms exist in the original:

1. **Batch parameters** (`%1`, `%a`, …) — expanded by ZTreeWin itself.
2. **Environment variables** (`%#ZTHome%`, …) — set in the child process environment.
3. **Tokens** (`#ZTTemp`, …) — only in F9 menu scripts (3.5.4).

Where batch parameters are accepted: Ctrl-Batch (write a file, one line per tagged item),
Alt-Batch (run one command line for the current item), `ext.BAT` handlers for Open/Alt-Open,
eXecute / Alt-eXecute command lines, configured Editor/Viewer commands (CO-1A..1D), F9 scripts,
Gather/Print target names in the viewer.

### 3.4.2 Batch parameter table

Example context (Windows FS): current pane item `C:\Data\Photos 2024\holiday.v2.jpeg`
(Read-only, Archive), opposite pane item `E:\Bak\notes.txt`. In the DW, name/extension
parameters are blank and `%1` is the directory.

| Param | Opposite pane | Meaning | Example value |
|---|---|---|---|
| `%1` | `%j1` | full path + name | `"C:\Data\Photos 2024\holiday.v2.jpeg"` |
| `%2` | `%j2` | drive letter (no colon) | `C` |
| `%3` | `%j3` | directory path without drive | `"\Data\Photos 2024"` |
| `%4` | `%j4` | name section | `holiday.v2` |
| `%5` | `%j5` | extension section (no period) | `jpeg` |
| `%6` | `%j6` | name of the containing directory | `"Photos 2024"` |
| `%7` | `%j7` | full 8.3 short path (**Win-only**) | `C:\Data\PHOTOS~1\HOLIDA~1.JPE` |
| `%8` | `%j8` | 8.3 short name (**Win-only**) | `HOLIDA~1.JPE` |
| `%a` | `%ja` | attribute flags, one position each, `.` when clear | `ra..` `TODO(verify)` position order (R A S H assumed) |
| `%d` | `%jd` | last-write timestamp in configured date/time format | `06-30-24 21:07:05` |
| `%s` | `%js` | size in configured number format, right-aligned | `   2,345,678` |
| `%dm` `%dc` `%da` | `%jdm` `%jdc` `%jda` | modified / created / accessed timestamp (2.4) | |
| `%r` | `%jr` | root of the current Branch view (2.4; blank in Showall/Global) | |
| `%p` | `%jp` | parent of the current directory (2.4) | |
| `%n` `%e` | `%jn` `%je` | name / extension section of the current *directory* (2.4) | |
| `%v` | `%jv` | volume label of the drive (2.4) | |
| `%%` | | literal `%` (lets `%%PATH%%` reach the shell as `%PATH%`) | |
| `!!` | | line break (Ctrl-/Alt-Batch line masks only) | |
| `%+` | | 4DOS/4NT compatibility marker — PwrZTree: ignored | |

The letter parameters (`a d s j …`) must be lower case. Rows marked 2.4 come from the vendor
release notes of later versions, not the 2.2 manual; formats are `TODO(verify)`.

### 3.4.3 Automatic quoting rule (normative)

After substitution, the value is wrapped in double quotes when **all** of these hold:

1. the value contains a space or one of `, ; & =` (Windows argument separators);
2. the character immediately before the `%` is a space, or the parameter is at the start of
   the line;
3. the user did not already put a `"` immediately before it.

Therefore `C:%3\%4.%5` is never quoted (preceded by `:`/`\`/`.`), which lets users assemble
paths themselves.

### 3.4.4 Session environment variables

Set in the environment of every child process started by the session:

| Variable | Meaning |
|---|---|
| `%#ZTHome%` | install directory of the running executable |
| `%#ZTDrive%` | drive letter of that directory |
| `%#ZTExe%`, `%#ZTVersion%` | executable file name / version (2.4) |
| `%#ZTTemp%` | the session's private temp directory |
| `%#ZTMenu%` | path of the F9 menu file in use (short form) |
| `%#ZTTools%` | CO-1G tools directory (default = home) |
| `%#ZTDesktop%`, `%#ZTFavorites%`, `%#ZTMyDocuments%`, `%#ZTStartMenu%` | Windows shell folders (**Win-only**) |
| `%#ZTArgs%`, `%#ZTIniPath%` | command-line arguments / active config file (2.4) |
| `%#ZTLine%`, `%#ZTSearch%` | viewer's current line number / last search string (2.4) |

### 3.4.5 PwrZTree generalisation

PwrZTree keeps `%`-parameter expansion **only** for imported legacy command lines (Windows `cmd`
commands, `ext.BAT` handlers, imported F9 items marked `Shell = 'cmd'`). The native mechanism is a
context object bound as variables in every script block it runs (see §3.15):

| Legacy | PwrZTree variable | Generalisation |
|---|---|---|
| `%1` | `$Path` (provider-qualified `PSPath` also in `$Item.PSPath`) | any provider |
| `%2` | `$Drive` (PSDrive name: `C`, `HKCU`, `Env`, `/` on Unix) | |
| `%3` | `$Directory` (path inside the drive) | |
| `%4` / `%5` | `$BaseName` / `$Extension` | |
| `%6` | `$DirectoryName` | |
| `%7` / `%8` | `$ShortPath` / `$ShortName` | **Win-only**, otherwise equal to long form |
| `%a` | `$Attributes` (`[IO.FileAttributes]` on FS, `$null` elsewhere) | |
| `%d` `%dm` `%dc` `%da` | `$Item.LastWriteTime` … (`[datetime]`, unformatted) | `$null` where unsupported |
| `%s` | `$Item.Length` (`[long]`) | FS; content length for content providers |
| `%j…` | `$Opposite.*` (same shape) | split screen only |
| Ctrl-Batch tagged loop | `$Tagged` (array of items), `$TaggedPaths` | |
| `%r` `%p` `%v` | `$BranchRoot`, `$Parent`, `$Volume` | |
| env vars | `$PwrZTree.Home`, `.Temp`, `.MenuPath`, `.ToolsPath`, `.Version`, `.ConfigPath` | also exported as `$env:PWRZTREE_*` for child processes |

Because values are passed as typed PowerShell objects, **no quoting rule is needed**; legacy
`%` expansion applies the 3.4.3 quoting rule using the target shell's rules (`cmd` on Windows,
POSIX single-quote escaping for `sh`).

---

## 3.5 F9 Application Menu

### 3.5.1 Purpose and execution model (original)

A user-maintained, tree-structured menu of scripts. Each item has a display **name** and an
optional **script** (up to 999 lines × 400 chars; up to 2048 items). Executing an item:

1. Expands batch parameters (3.4.2) against the item that was current *before* F9 was opened,
   applies directives and tokens (3.5.4), writes the result to `ZTW_MENU.BAT` in the session
   temp directory.
2. Runs it with the containing directory of the current file as working directory.
3. Console programs run synchronously in the session window; GUI programs may run
   synchronously or not, depending on the OS (Launching Programs rules).
4. Afterwards the tree is refreshed (first-level directories in the DW).

An item with children and no script acts as a folder (Enter expands it).

### 3.5.2 Menu keys

Navigation: Up/Down/PgUp/PgDn/Home/End; Right = Down; Left = parent (not heading); Backspace =
parent including heading; Ctrl-Up/Down scroll without moving; Ctrl-PgUp/PgDn put current item at
top/bottom then page; Ctrl-Right expand-or-enter sublevel; Ctrl-Left collapse-or-go-to-parent;
Ctrl-Home/End first/last at same level; Tab/Shift-Tab next/previous sibling; typing a character
jumps to the next item starting with it; `+ - *` expand/collapse like the DW.

Commands:

| Key | Action |
|---|---|
| Enter | run item, close menu (folder: expand) |
| Ctrl-Enter | run item, stay in menu (CO-3S swaps Enter / Ctrl-Enter) |
| F2 | load another menu file |
| F3 | save menu now (also autosaved on close; `*` after the file name = modified) |
| F4 | sticky Alt (use Alt commands without holding Alt) |
| F5 | show/hide tree graphics |
| Esc | close |
| Alt-A | add child item |
| Alt-C | duplicate item below |
| Alt-D | delete item |
| Alt-E | edit script (script editor, below) |
| Alt-M | move item: Up/Down within branch, Left/Right change level, Enter commit, Esc revert |
| Alt-R | rename item |
| Alt-U | undo last change |
| Alt-V | expand without running and show the generated script in the viewer (env vars not expanded) |
| Alt-X | run asynchronously (`START`), using a uniquely named temp script; `#ZTStart` supplies START options |

**Script editor** (Alt-E): line-oriented. Copy line, Delete line, Edit line (Enter), Insert line,
Load (replace script from a text file; a first line starting with `::` becomes the item name),
Move line, cOpy scrap / Paste scrap (in-memory clipboard of whole scripts, cleared on exit),
Rename, Undo (leave without saving), Write (save script to file or clipboard, name written as
`::Name` first line; F4 copy / F5 append to clipboard, F6 gap lines; existing file → Overwrite /
Append), Quit / Esc (leave, saving), Tab / Shift-Tab (next/previous item without leaving the
editor), Ctrl-C/V and Ctrl-Ins/Shift-Ins clipboard. **Line editing** keys: cursor, word jumps,
Home/End, Del/Backspace, Ctrl-Del (to end of line), Ctrl-Backspace (whole line), Enter accept,
Esc discard.

### 3.5.3 File formats

* **`ZTW.ZAM`** — binary. Observed header of an empty menu (83 bytes, user's install):

  ```
  00  02                         format/version byte (TODO(verify))
  01  " ZTreeMenu (tm)" 1A        signature text + Ctrl-Z
  11  00 × 14                     reserved
  1F  02 00                       TODO(verify) – item count or level of title row
  21  FF 00 00                    TODO(verify) – flags
  24  " Z T R E E  A P P L I C A T I O N  M E N U " 00   title row (NUL-terminated)
  ```

  Item record layout is **unknown** (no populated sample available) — `TODO(verify)` by
  creating a menu with known items and diffing. `ZTW.ZA$` is the backup.
* **Script text exchange format** (Alt-E Write / Load) — the recommended import path:

  ```
  file      := header? line*
  header    := "::" item-name NEWLINE
  line      := any text NEWLINE               # one script line, ≤ 400 chars
  ```

### 3.5.4 Directives and tokens

Directives are comment lines (`REM` or `::` followed by the directive), so the generated batch
ignores them; ZTreeWin acts on them before writing the batch. Case-insensitive.

| Directive | Behaviour |
|---|---|
| `#ZTExit` | close the menu after this item runs |
| `#ZTIfDir <text>` | emit `<text>` as a script line only when invoked from the DW |
| `#ZTIfTagged <text>` | emit `<text>` only when the FW has tagged files |
| `#ZTInclude <text>` | emit `<text>` (lets a script double as a standalone .BAT whose include lines are comments) |
| `#ZTSet VAR "prompt"` | ask the user before running; store answer in env var `VAR` (answer may contain env refs; has its own history in 2.4) |
| `#ZTSetQ VAR "prompt"` | same, input masked |
| `#ZTStart <opts>` | options for `START` when launched with Alt-X; ignored for Enter |
| `#ZTTag file [-a] [-s] [-uq] [-CA\|-CO] [-f<mask>]` | write the tagged set to `file` (relative → current dir): one line per file using `%1` or the `-f` mask (must be last), `-a` append, `-s` space-separated instead of lines, `-uq` no auto quotes, `-CA`/`-CO` ANSI/OEM encoding |
| `#ZTView` | show the generated script in the viewer instead of running it |

Tokens (replaced anywhere in the script, short-path form): `#ZTDrive`, `#ZTExe`, `#ZTHome`,
`#ZTMenu`, `#ZTTemp`, `#ZTTools`, `#ZTVersion`.

`%%` survives as `%` so that loop variables and real env vars reach `cmd`.

### 3.5.5 PwrZTree menu model

* File: `menu.psd1` in the config dir. Because `Import-PowerShellDataFile` forbids script
  blocks, scripts are stored as **strings** and compiled with `[scriptblock]::Create()` at run
  time (in a child scope with the §3.15 variables bound).

  ```powershell
  @{
      Title = 'Application Menu'
      Items = @(
          @{ Name = 'Git'; Items = @(
              @{ Name = 'Status here'; Script = 'git -C $Directory status; Pause' }
              @{ Name = 'Log for file'; Script = 'git log --oneline -- $Path | Out-PwrZTreeViewer' }
          )}
          @{ Name = 'Hash tagged files'; RequiresTagged = $true; CloseMenu = $true
             Script = '$Tagged | Get-FileHash | Format-Table -AutoSize; Pause' }
          @{ Name = 'Legacy: zip with 7z'; Shell = 'cmd'; Script = "7z a %4.7z %1`r`npause" }
      )
  }
  ```

* `Shell` = `pwsh` (default, in-process runspace), `pwsh-child` (new `pwsh -NoProfile`
  process), `cmd` (**Win-only**, legacy %-expansion + temp `.cmd`), `sh` (Unix, legacy
  %-expansion with POSIX quoting).
* Directive mapping: `#ZTExit` → `CloseMenu = $true`; `#ZTIfDir` / `#ZTIfTagged` →
  `$IsDirectory` / `$Tagged.Count` tests in script; `#ZTSet` → `Prompt = @{ Name = 'Var'; Text =
  '…'; Secure = $false }` (value bound as `$Var`; `Secure` → `[securestring]`); `#ZTTag` →
  `$Tagged`; `#ZTView` → `Output = 'Viewer'` (pipeline output captured and shown in the
  internal viewer); `#ZTStart`/Alt-X → `Start-ThreadJob` (in-process) or `Start-Process pwsh`
  (detached). Tokens → `$PwrZTree.*` properties.
* Synchronous vs asynchronous: synchronous items leave the alternate screen, run with the
  normal terminal, then restore the UI and refresh; asynchronous items run as jobs, and the
  status line shows a job indicator; refresh happens when the job completes (an improvement on
  the original, which could not refresh after async runs).
* Import: (1) text exchange files (`::Name` + lines) → `Shell='cmd'` items; (2) `.ZAM` binary
  once the record layout is verified. `TODO(verify)`.
* Provider generalisation: scripts receive provider-neutral variables; `$Directory` is the
  working location only when it is on the FileSystem provider (other providers: working
  directory left unchanged and `Set-Location` to the PS path inside the runspace instead).

---

## 3.6 History lists

### 3.6.1 Original behaviour

* Almost every input prompt has a **history list**. Lists are **per prompt type** — separate
  lists exist for destination paths, filespecs, rename masks/"as" names, eXecute command lines,
  batch line masks, archive names, viewer search strings, Treespec, F12 macros, `#ZTSet`
  answers, etc. (2.4 additionally separates DW-mode and FW-mode lists, toggled with Tab).
* Each list keeps **64 unmarked** entries (oldest unmarked entry drops off) plus **any number of
  marked** entries. Two kinds of mark: an anonymous "keep" mark (Ins) and a **bookmark letter**
  `A–Z`/`0–9` (unique within the list).
* Entries shorter than 2 chars are not stored unless CO-5Q. With CO-5P, batch/execute/archive
  inputs prefixed with `@` are not stored (privacy).
* Persisted to `ZTW.HST` on exit (and on demand); read at start.

Keys at a prompt: Up = open list at newest; Down = open at oldest; F3 = recall newest;
`Ctrl-<mark>` = recall bookmarked entry for editing; `Alt-<mark>` = recall and execute;
Alt-Up = save current input to history without executing.

Keys in an open list: Up/Down/Home/End/PgUp/PgDn; Enter = recall; letter/digit = recall that
bookmark; Alt-letter = recall and execute; `|` or `+` = append highlighted item to the input
(with `|` separator in rename prompts, `,` in filespec prompts, nothing elsewhere; Esc then
returns to editing); Del = remove (unless marked); Ins = toggle keep-mark; Ctrl-letter = set /
clear bookmark (jumps to the holder if already used); Left/Right = filter (all / marked /
bookmarked / unmarked); Alt-Left/Right = sort by mark or text; Ctrl-Ins = copy to clipboard;
F3 = save all; Alt-F10 = maintenance (Delete unmarked, Read file, Sort by Mark/Text
Asc/Desc, Write file — scope Current list or All lists). CO-5N wraps scrolling; CO-5R lets
bookmarks `C`, `V`, `X` override clipboard keys.

**`ZTW.HST` format (observed in ZTreeWin 2.4.217, 2026-10-26).** UTF-16 LE with a byte order
mark; lines separated by CRLF, none after the last:

```
hst        := BOM line (CRLF line)*
line       := code "=" text          an unmarked entry: the code in lower case
            | CODE mark text         a marked entry: the code in upper case, then its mark
code       := two letters
mark       := "+" (Ins) | a letter or digit (Ctrl-letter)
```

A list's entries are newest first; the lists are grouped by code. Codes seen:

| Code | List |
|---|---|
| `ws` | rename of files, single and tagged (the history window's "File" mode); also Copy/Move's "as:" |
| `dn` | rename of directories (the "Dir" mode) |
| `dp` | Copy/Move's destination ("to:") |
| `fs` | filespec |
| `xq` | eXecute's commands |
| `pn`, `PN` | paths (not decoded) |
| `zt` | a settings string the file carries between sessions |

The rename prompt's history window has a Tab mode that switches between the File (`ws`) and Dir
(`dn`) lists. An "as:" left unchanged is not added.

### 3.6.2 PwrZTree mapping (design decision, revised 2026-10-26)

**Decision (product owner, 2026-10-26): PwrZTree's own prompts keep their own lists, in
`ZTW.HST`'s format.** The first decision (2026-10-14: one history for every prompt, PowerShell's)
was "a mistake": a rename's Up showed PowerShell commands. Now:

| Prompt | History |
|---|---|
| Rename of an item (`R` in the file window, Ctrl-R) | `ws` |
| Rename of a directory (`R` in the tree) | `dn` |
| Copy/Move "as:" | `ws` |
| Copy/Move "to:" | `dp` |
| Filespec (`F`) | `fs` |
| eXecute, and every PowerShell prompt | PowerShell's own history, unchanged |

* The file is `$PwrZTreeHistoryPath`, by default `PwrZTree\ZTW.HST` in the user's application
  data (Windows) or `$XDG_DATA_HOME/PwrZTree` (`~/.local/share`), never next to the module.
  The user may point the variable anywhere, for example at ZTreeWin's own file to share it.
* The first time it is missing, PwrZTree copies ZTreeWin's: from its install folder
  (`Program Files\ZTree`), else next to the ZTreeWin or XTree Gold program `Get-Command` finds on
  PATH (`ZTW64.EXE`, `ZTW.EXE`, `XTG.EXE`, `XTGOLD.COM`).
* Each accepted line goes first in its list (an unmarked copy of it moves; a marked one stays),
  64 unmarked entries are kept, and the file is read again and written whole at each one, so
  two sessions do not lose each other's entries. Lines PwrZTree does not use are written back as
  they were.
* A rename also goes into PowerShell's history as the command it is
  (`… | New-ItemName -Mask '…' | Rename-Item`), so it can be repeated at a prompt.
* The history window is built with the keys of 3.6.1. Every change is written at once, so
  F3 (save) has nothing to do; F4 reads the file again. Ctrl-Ins copies through the terminal
  (OSC 52, so it works over SSH). The Alt-F10 maintenance menu is not built.

---

## 3.7 Configuration options (Alt-F10)

### 3.7.1 Behaviour

* Seven pages of options plus a colour screen. Keys: PgDn/PgUp pages, `1`–`7` jump to a page,
  Up/Down select, a letter cycles that option on the current page, Enter/Space cycles or opens an
  input dialog, F3 save & exit, Esc exit (confirm if changed), F4 colour screen, F1 help.
* Changes take effect immediately, except options that only set the **initial** state of
  something a command can change at run time (sort order, file display mode) — those apply at
  next start.
* Command-line switches override configuration for the session (3.13).
* Original storage: binary `ZTW.INI` (user's copy is 294 bytes, header `ZT?\0`; colour bytes at
  offset 0x20, an editor string `vim.exe` near the end). Layout is not documented — import
  through the colour export (`zcolors.txt`) and a manual option mapping instead of parsing.
  `TODO(verify)` if a binary importer is wanted.

### 3.7.2 Option table

Default = value when no configuration file exists. "PwrZTree key" is the proposed `.psd1` key.

**Page 1 — Support programs, international, logging & refreshing**

| Code | Option | Values | Default | PwrZTree key / notes |
|---|---|---|---|---|
| 1A | Editor | command line (batch params allowed; `%1` assumed if none) | `NOTEPAD.EXE` | `Editor` — default `$env:VISUAL`/`$env:EDITOR`, else `code`/`nano`/`notepad` per OS |
| 1B | Alt-Editor | command line | `START NOTEPAD.EXE` | `AltEditor` |
| 1C | Viewer | command line or empty = internal | (Internal) | `Viewer` |
| 1D | Alt-Viewer | as 1C | (Internal) | `AltViewer` |
| 1E | JFC compare | command line | `TFC.BAT` | `CompareTool` — default internal diff |
| 1F | Alt-JFC compare | command line | `TFC.BAT` | `AltCompareTool` |
| 1G | #ZTTools path | path (env vars allowed) | install dir | `ToolsPath` |
| 1J | Numeric format | `1,234,567` / `1.234.567` / … (2.4 adds `1 234 567`) | `1,234,567` | `NumberFormat` — default from `[cultureinfo]::CurrentCulture` |
| 1K | Date format | `mm-dd-yy`, … | `mm-dd-yy` | `DateFormat` — .NET format string, default culture short date |
| 1L | Time format | 24 h / 12 h | 24 h (`23:14`) | `TimeFormat` |
| 1P | Disk logging method | Root only / Tree only / Full disk | Root only | `LogMethod` |
| 1Q | Log files in disk root | Yes / No | Yes | `LogRootFiles` |
| 1R | Automatically refresh directories | Always / After a write / No | Always | `AutoRefresh` (+ optional `FileSystemWatcher`, FS-only) |
| 1S | Refresh dir when FW entered | No / Current / Branch | No | `RefreshOnEnterFW` |
| 1T | Refresh dir when FW exited | No / Current / Branch | No | `RefreshOnExitFW` |
| 1U | Refresh FW on split-screen Tab | No / Current / Branch | No | `RefreshOnSplitTab` |
| 1V | Swap Log and Ctrl-Log keys | Yes / No | No | `SwapLogKeys` |

**Page 2 — Display format, DW and FW format**

| Code | Option | Values | Default | PwrZTree notes |
|---|---|---|---|---|
| 2A | Characters wide | 80–400 (even) / MAX / AUTO | 96 | VT: `AUTO` only (terminal size); others ignored with warning |
| 2B | Rows high | 25–200 / MAX / AUTO | 43 | as 2A |
| 2C | Scroll bar style | boxes `░` / lines | boxes | `ScrollBarStyle` |
| 2D | Disable ZCOLORS file colouring at start | Yes / No | No | `DisableColorRules` (Ctrl-Z toggles at run time) |
| 2E | K/M multiple | 1024 / 1000 | 1024 | `SizeBase` |
| 2H | Condensed tree (indent 2 instead of 3) | Yes / No | No | `CondensedTree` |
| 2I | DW highlight bar | Scrolling / Fixed (row 4) | Scrolling | `HighlightBar` |
| 2J | Hide dirs | None / +SH / +J / +SHJ | None | `HideDirectories` — Unix: H = dot-dirs, J = symlinks |
| 2K | Treespec Tab moves immediately | Yes / No | No | |
| 2L | Window sizing (DW/SFW split) | Proportional / DW Fixed / SFW Fixed | Proportional | |
| 2N | Initial file display mode | Name / Name,Size,Attr / Name,Size,Attr,Date / Long name | Name | `FileDisplayMode` |
| 2O | Lines between file columns | Yes / No | No | |
| 2P | FW paging like DW | Yes / No | No | |
| 2Q | Enter FW with no filespec matches | No / Remain / Enter and Remain | No | |
| 2R | Enter empty FW | No / Remain / Enter and Remain (cannot exceed 2Q) | No | |
| 2U | Brief eXecute headings (3 lines) | Yes / No | No | |

**Page 3 — Sorting, restoration, Enter key**

| Code | Option | Values | Default |
|---|---|---|---|
| 3A | Initial sort | Name, Extension, Date, Size, Unsorted, Length, Time, nuMber, Alpha | Name |
| 3B | Initial sort order | Ascending / Descending | Ascending |
| 3C | Sort character set | OEM / ANSI | OEM — PwrZTree: `Ordinal` / `Culture` / `Natural` |
| 3D | Skip path sort for Alt-Copy/Move | Yes / No | No |
| 3E | Split-screen sort | Same / Different | Same |
| 3H | Remember file position per directory | Yes / No | No |
| 3I | Remember last FW per drive | Yes / No | No |
| 3J | Keep file position on Alt-Sort | Yes / No | No |
| 3K | Keep file position after Ctrl-function | Yes / No | No |
| 3L | Keep file position after F3 refresh | Yes / No | No |
| 3P | DW Enter bypasses SFW | Yes / No | Yes |
| 3Q | FW Enter = View | Yes / No | No |
| 3R | eXecute window closes after run | Yes / No | No |
| 3S | F9 menu closes after run (swaps Enter/Ctrl-Enter) | Yes / No | No |

**Page 4 — Confirmations, filespec, tagging, input**

| Code | Option | Values | Default |
|---|---|---|---|
| 4A | Quit confirmation | Yes / No | Yes |
| 4B | Prune confirmation | type `PRUNE` / type directory name / `Y` | PRUNE |
| 4C | Replace-policy prompt when target empty | Yes / No | Yes |
| 4D | Pause at end of Ctrl/Alt-Copy/Move and binary compare | Yes / No | No |
| 4E | Rename protection | None / Confirm / Attributes / Confirm & Attributes | Confirm |
| 4H | Leading `.` means `*.` in filespecs/masks | Yes / No | No — PwrZTree default **No** and strongly recommended on Unix |
| 4I | Trailing `*` with no `.` means `*.*` | Yes / No | No |
| 4J | `<` and `>` are inclusive for dates/sizes | Yes / No | No |
| 4N | Space toggles tag (Ctrl-Space without moving) | Yes / No | No |
| 4O | Partial untag only successes | Yes / No | No |
| 4P | FW Ctrl/Alt-Up/Down tag/untag | Yes / No | No |
| 4T | Pre-fill and highlight default input | Yes / No | Yes |
| 4U | Tab case mode in Rename | Name & extension / Name only | Name & extension |
| 4V | F2 / F11 on non-destination prompts | Yes / No | No |

**Page 5 — Viewer, editor, history, Alt-Copy**

| Code | Option | Values | Default |
|---|---|---|---|
| 5A | Viewer search moves by | Page / Hit | Page |
| 5B | Disable display-mode auto detection | Yes / No | No |
| 5C | Ctrl-View starts at current file | Yes / No | No |
| 5D | Show archive listing for | any of View, Alt-View, Autoview / None | View |
| 5E | EBCDIC charset available | Yes / No | No |
| 5F | Search hit offset | 0 %… | 0 % `TODO(verify)` allowed steps |
| 5H | Show Edit prompt (edit name first) | Yes / No | No |
| 5I | Refuse Edit on read-only file | Yes / No | No |
| 5N | History lists wrap | Yes / No | No |
| 5O | Bookmarks wrap | Yes / No | No |
| 5P | Leading `@` keeps batch/execute/archive input out of history | Yes / No | No |
| 5Q | Save one-character entries | Yes / No | No |
| 5R | History bookmarks C/V/X override clipboard keys | Yes / No | No |
| 5X | Alt-Copy/Move/Mirror default path mode | Full / Current / Relative | Full |
| 5Y | Relative after Alt-Compare to same target | Yes / No | No |

**Page 6 — Attributes, spell search, printing, recycle bin, errors**

| Code | Option | Values | Default |
|---|---|---|---|
| 6A | Override attributes (F2 default) | No / combinations of R, S, H `TODO(verify)` exact cycle | No |
| 6B | Rename / New-date sets +A | Yes / No | Yes (Win-only) |
| 6C | Target R attribute (F5 default) | `=R` / `-R` / `+R` | `=R` |
| 6D | Target A attribute (F6 default) | `=A` / `-A` / `+A` | `+A` (Win-only) |
| 6H | Active spell search | Yes / No | No |
| 6I | `+ - *` go to spell search | Yes / No | No |
| 6J | `< > ?` go to spell search | Yes / No | No |
| 6K | `[ ]` go to spell search | Yes / No | No |
| 6P | Print headers by default | On / Off | Off |
| 6R | Recycle bin default for | None / Delete / Prune / Delete & Prune | Delete & Prune — PwrZTree: Windows Recycle Bin via `Microsoft.VisualBasic.FileIO`; Linux freedesktop Trash (`~/.local/share/Trash`); macOS `~/.Trash`; non-FS providers: no recycle |
| 6T | Auto-answer timeout for errors | None, 1s, 3s, 10s, 30s, 1m, 3m, 10m, 30m | None |
| 6U | Auto-answer for tagged-file errors | Cancel / Retry / Next / Skip | Cancel |
| 6V | Auto-answer for Ctrl-Search errors | Cancel / Retry / Keep tags / Lose tags | Cancel |
| 6W | Error log / summary dialog | Yes / No | No |
| 6X | Log retry attempts | Yes / No | No |

**Page 7 — Compare, split screen**

| Code | Option | Values | Default |
|---|---|---|---|
| 7A | Ignore 2 s timestamp difference | Yes / No | No |
| 7B | Ignore exactly 1 h difference | Yes / No | No |
| 7C | Remember compare settings | None / Compare / Alt-Compare / Both (same) / Both (separate) | Compare |
| 7G | Compare default: Identical | Yes / No | No |
| 7H | Compare default: Unique | Yes / No | Yes |
| 7I | Compare default: Newer | Yes / No | Yes |
| 7J | Compare default: Older | Yes / No | No |
| 7K | Compare default: Size | Yes / No | No |
| 7L | Compare default: Binary | Yes / No | No |
| 7M | Compare default: Case sensitive | Yes / No | No |
| 7P | Statistics panels in split screen | None / Current / Both | None |
| 7Q | Swap Tab / Ctrl-Tab in split | Yes / No | No |

### 3.7.3 Colour configuration screen (F4 inside Alt-F10)

Select an element, F5/Shift-F5 cycle foreground, F6/Shift-F6 cycle background. Elements:
**Window** (choice: directory / normal file / global file / browse — file colours also apply to
command menu, statistics panel, spec boxes and input lines; normal-file colours also to the
viewer), **Frames** (borders, background, general text), **Bar** (highlight bar; also browse
window, input highlight, file pointers, filter indicator, inverted filespec), **Tags** (normal
or global; normal tag colour is also used by the busy spinner), **Long tags** (tag colour only
on the marker vs the whole line), **History**, **Menu** (F9), **View hits** (current / other).
Alt-F3 restores defaults; Alt-Export writes `zcolors.txt` in ZCOLORS format next to the active
config.

### 3.7.4 Colour scheme and the ZCOLORS.INI format

**Purpose.** A text file that (a) overrides the Alt-F10 base colours per screen region,
(b) colours directories and files by attribute, (c) colours files by filespec rules, and (d)
highlights a few status elements. Toggled at run time with Alt-F6 / Ctrl-Z (per manual: Ctrl-Z;
file header: Alt-F6 `TODO(verify)` which key), disabled at start by CO-2D, alternate file via
`/ZC`. PwrZTree must import this file.

**Grammar**

```
file        := line*
line        := blank | comment | entry
comment     := ws* ";" any*
entry       := ws* lhs ws* ":" ws* colour ws* (";" any*)?        # trailing ; starts a comment
lhs         := keyword | specList
keyword     := "BAR" | "FRAMES" | "DIRECTORY" | "BROWSE" | "NORMAL" | "GLOBAL"
             | "HISTORY" | "MENU" | "TAGN" | "TAGG" | "VHITC" | "VHITO"
             | "DMNORMAL" | "DMGLOBAL"                              # 2.4: directory-mode windows
             | "DATTR-J" | "DATTR-H" | "DATTR-S" | "DATTR-R"
             | "ATTR-J" | "ATTR-H" | "ATTR-S" | "ATTR-R" | "ATTR-A" # ATTR-J (symlinks) 2.4
             | "CURRPATH" | "FSSTATS" | "TAGSTATS"
specList    := filespec ( (ws+ | ",") filespec )*                  # full filespec syntax, incl. -neg, dates, sizes
colour      := fgSpec ( ws+ "ON" ws+ bgSpec )?
             | "DEF" ws+ "ON" ws+ bgSpec                            # background only
fgSpec      := ( "BRI" ws+ )? colourName
bgSpec      := ( "BRI" ws+ )? colourName                           # TODO(verify) bright backgrounds accepted
colourName  := BLA | BLU | GRE | CYA | RED | MAG | YEL | BRO | WHI  # any prefix ≥ 3 letters of
                                                                    # BLACK BLUE GREEN CYAN RED MAGENTA YELLOW BROWN WHITE
```

All tokens are case-insensitive; `BRI`/`BRIGHT`, `DEF`/`DEFAULT`; `YELLOW` and `BROWN` are the
same base colour (brown = dark yellow, bright yellow = "Bri Yellow"). The separator colon is the
**last** `:` on the line before any `;` comment (filespecs may contain a `label:`) `TODO(verify)`.

**Filespec rule semantics**

* A spec without any `.` is a list of **extensions**: `TXT LOG` ≡ `*.TXT *.LOG`.
* Specs use the full filespec language: wildcards `* ?`, character groups, negation `-`,
  dates (`=TODAY`, `>TODAY-7`, `<12-31-23`), sizes (`>s1000000`); several specs on one line are
  combined with the filespec combination logic (positive names OR'ed, negatives AND-NOT, types
  AND'ed).
* **Priority: first matching line wins** (top to bottom).
* A final `*.*:<colour>` sets the default file colour, overriding Alt-F10; it must be the last
  rule.
* `TODAY` is re-evaluated after midnight (2.4 behaviour).

**Attribute rules**

* `DATTR-*` colour directories: J = junction/reparse point, H hidden, S system, R read-only. If a
  directory has several, priority is **J > H > S > R** regardless of line order.
* `ATTR-*` colour files: J symlink (2.4), H, S, R, A. `TODO(verify)` relative priority among
  `ATTR-*` lines and between `ATTR-*` and filespec rules — proposed: attribute rules first
  (J > H > S > R > A), then filespec rules, then the base window colour.
* `CURRPATH`: colour of the branch-base part of the path line in Branch view.
* `FSSTATS`: colour of the Filespec/Matching labels when the filespec is not `*.*`.
* `TAGSTATS`: colour of the tagged-ordinal/Tagged labels when anything is tagged.

**Colour encoding (attribute byte).** Each colour is a byte `0xBF` with background in the high
nibble and foreground in the low nibble, using the 16-colour console palette:

| Nibble | Colour | Bright (+8) |
|---|---|---|
| 0 | black | 8 dark grey ("Bri Black") |
| 1 | blue | 9 bright blue |
| 2 | green | A bright green |
| 3 | cyan | B bright cyan |
| 4 | red | C bright red |
| 5 | magenta | D bright magenta |
| 6 | brown / dark yellow | E yellow ("Bri Yellow") |
| 7 | white (light grey) | F bright white |

So `Bri Yellow On Blue` = `0x1E`, `Black On White` = `0x70`.

**Default palette** (from the commented defaults in the shipped ZCOLORS.INI; cross-checked with
the byte run `1E 1B 70 2C 1A 18 1F 1F 00 3E 3E … 1E 70 3F` at offset 0x20 of the user's
`ZTW.INI`; exact byte→role mapping is `TODO(verify)`):

| Role | Default | Byte |
|---|---|---|
| BAR (highlight bar) | Black on White | `70` |
| FRAMES | Bright Cyan on Blue | `1B` |
| DIRECTORY | Bright Yellow on Blue | `1E` |
| BROWSE | Black on White | `70` |
| NORMAL (file window) | Bright Yellow on Blue | `1E` |
| GLOBAL (branch/showall/global) | Bright Green on Blue | `1A` |
| HISTORY | Bright Yellow on Cyan | `3E` |
| MENU (F9) | Bright Yellow on Cyan | `3E` |
| TAGN | Bright White on Blue | `1F` |
| TAGG | Bright White on Blue | `1F` |
| VHITC (viewer current hit) | Bright White on Cyan | `3F` |
| VHITO (viewer other hits) | Black on White | `70` |
| DMNORMAL / DMGLOBAL | as NORMAL / GLOBAL | `1E` / `1A` |
| unknown roles in ZTW.INI | | `2C`, `18` `TODO(verify)` |

**User's active rules (observed)** — useful as an import test case: `DATTR-J` dark grey,
`DATTR-S` bright red, `DATTR-R` white, `CURRPATH` bright green, `FSSTATS`/`TAGSTATS` bright white,
executables/scripts bright cyan, libraries/drivers green, source code bright magenta, text/docs
bright white, archives white, config files brown, temp/backup files red.

**PwrZTree generalisation**

* Theme stored as `theme.psd1`: role → colour, where a colour is a ZCOLORS phrase
  (`'Bri Yellow On Blue'`), an attribute byte (`0x1E`), or `$PSStyle`-compatible VT strings /
  24-bit hex (`'#FFFF55 on #0000AA'`). Rules: ordered array of `@{ Match = '*.ps1 *.psm1'; Color
  = '…' }` plus `@{ Attribute = 'Hidden'; Color = '…' }`.
* Rendering: nibble → SGR `30–37`/`90–97` (fg) and `40–47`/`100–107` (bg); terminals render
  "bright background" fine, unlike the classic console. Honour `$PSStyle.OutputRendering`
  (`PlainText` → monochrome with reverse-video bar) and `NO_COLOR`.
* Attribute rules by provider/platform: `DATTR-J`/`ATTR-J` → `LinkType` (`SymbolicLink`,
  `Junction`) on all OSes; `H` → Windows Hidden attribute, or leading dot on Unix; `R` →
  ReadOnly attribute, or no owner write permission on Unix; `S` and `A` → **Win-only**, ignored
  elsewhere. Non-FS providers: filespec rules apply to leaf names; attribute rules do not apply;
  optional provider-specific roles (`REGVALUE`, `ENVVAR`) `TODO(verify)` whether wanted.
* `Import-PwrZTreeColors -Path ZCOLORS.INI` converts to `theme.psd1`; `Export-PwrZTreeColors`
  writes ZCOLORS syntax (when all colours are within the 16-colour palette).

---

## 3.8 Internal viewer

### 3.8.1 Entry points and limits

View, Alt-View (internal unless CO-1C/1D configure an external program), Ctrl-View (all tagged
files; starts at first tagged unless CO-5C), Autoview (F7: file list + live preview; viewer keys
via Shift), and F1 help. The original loaded the whole file into memory (practical cap ~0.5–2
GB, with a "showing only first N MB" notice). PwrZTree: memory-mapped / streamed paging
(`FileStream` + line index built lazily), so there is no hard cap; content providers without
seek are read fully up to a configurable cap (default 64 MB) with the same notice.

### 3.8.2 Display modes (letter keys; pressing again returns to the previous mode)

| Mode | Shows |
|---|---|
| Alpha | text, honouring CR/LF line ends |
| Dump | all bytes as characters, ignoring line ends, offset column on the left |
| Hex | 16 bytes per line: offset, hex, character column |
| Junk | only printable ASCII 0x20–0x7E (string extraction) |
| Wrap | Alpha with soft-wrap at window width |

Auto-detection picks Alpha/Hex and the encoding from content unless CO-5B.

### 3.8.3 Display controls

* **Charset**: OEM (code page, `/CP:nnn` sets which), ANSI, EBCDIC (if CO-5E), and in Alpha/Wrap
  the detected UTF-8 / UTF-16LE / UTF-16BE; Shift reverses the cycle. PwrZTree: the cycle is
  UTF-8 → UTF-16LE → UTF-16BE → Latin-1 → OEM (Win: `[Console]::OutputEncoding` legacy code page;
  Unix: configurable code page, default 437) → EBCDIC (cp037, opt-in). Requires
  `System.Text.Encoding.CodePages` registration on pwsh 7.
* **Line**: highlight current line and show its number (Alpha/Wrap).
* **Mask**: Alpha/Wrap: strip high bit of 0xA0–0xFF, NUL-out < 0x20, blank 0x80–0x9F; Hex/Dump:
  non-printables → `.`.
* **Ruler** on top border; **Tab** width cycle 2/3/4/6/8.
* Alt-F5/Alt-F6 viewer fg/bg colour; Alt-F7/F8/F9 window size (VT: not available, see 3.13).
* Top line shows the full path; a bar on the bottom border shows position and visible fraction.

### 3.8.4 Navigation

Up/Down line; Left/Right 2 cols; Ctrl-Left/Right 20 cols; PgUp/PgDn page; Home/End file start/
end; Ctrl-Home/End leftmost/rightmost of page; with Line active: Ctrl-Up/Down and Ctrl-PgUp/PgDn
keep the line highlighted while scrolling; Numpad-5 centre the line / jump to middle;
Shift-Numpad-1..9 jump to 10–90 %; `O` or digits = go to line/offset; Ctrl-0..9 set bookmark,
Alt-0..9 go to bookmark; Shift-F2..F6 auto-scroll speeds, Shift-F7 loop; F3 reload; Ctrl-F3
reload every second (tail mode); X / Alt-X run a command (sync / async); Esc or Q quit. Ctrl-View
extras: Next/Prev tagged file, Alt-Home/End first/last, Untag current. Autoview: Alt-Left/Right
resize panes, Alt-Home reset.

### 3.8.5 Search

Forward from top (`F`), backward from end (`B`), forward from page top (`/`, `S`, F9), backward
from page bottom (`\`), Ctrl-S toggles last two strings, `+`/`-`/Space continue
forward/backward/same direction, F8 stop-at-each-hit vs page-of-hits (default CO-5A). Prompt
options: F2 case sensitivity, F4 text / hex (`4F 6B`) / Unicode, F3 / Up/Down history, Enter on
empty input clears search. Strings ≤ 255 chars; an embedded `*` (with characters on both sides)
matches any run **within one line**; a leading/trailing `*` makes all stars literal. Matches
never span line breaks. Hit offset: CO-5F. Current hit colour VHITC, others VHITO.

### 3.8.6 Copy/edit

Edit / Alt-Edit launch the configured editors (not in Hex mode). **Gather**: choose start line
(Up/Down/Home/End, Enter), choose end line, then target: file name (appended, created if
needed; batch params allowed), printer device, or `CLIP:`; F2 clear clipboard, F4 copy, F5
append, F6 blank-line gap; Ctrl-C/Ctrl-Ins = F4. With Line mode on, F4/F5 copy/append the current
line directly. PwrZTree: clipboard via `Set-Clipboard` (needs `xclip`/`wl-copy` on Linux; fall
back to OSC 52 escape sequence), printers **Win-only** (`Out-Printer`), `CLIP:` keeps its meaning.

### 3.8.7 Hex editor

In Hex mode, `E` edits the visible page in place (overwrite only, no insert/delete). Tab switches
hex/text column; arrows/Home/End move; Enter saves page; PgUp/PgDn save and move page (with
confirmation); F8 undo unsaved; Esc cancel. Status shows offset and hex/char/decimal of the byte.
**FS-only** (requires seekable writable stream).

### 3.8.8 Archives

If enabled for the view command (CO-5D) and the file is an archive, the viewer shows the
archiver's listing; switching mode shows the raw bytes. PwrZTree: ZIP via
`System.IO.Compression`, tar/tgz via `System.Formats.Tar` (.NET 7+), others via optional
external tools (see ARCHIVER.BB2, 3.14).

### 3.8.9 Provider generalisation

| Provider | What the viewer shows |
|---|---|
| FileSystem | file bytes (all modes) |
| Env / Variable | value as text (`Get-Content Env:\X` / variable value; non-string variables rendered with `Out-String -Width` of window, or `ConvertTo-Json -Depth 4` in a "Data" mode) |
| Function / Alias | function definition (`$item.ScriptBlock.ToString()`), alias → definition |
| Registry key | property sheet: Name / Kind / Data, one row per value (`Get-Item` + `GetValueKind`); a single REG_BINARY value opens in Hex mode |
| Cert | `Format-List *` rendering; DER bytes (`RawData`) in Hex mode |
| Third-party | `Get-Content` if content provider, else `Format-List` of the item |

Hex edit, Gather-to-file and reload apply where the provider supports writing content.

---

## 3.9 File compare (JFC)

### 3.9.1 Original behaviour

JFC compares the current file with another (single: prompt for second file; tagged: the two
tagged files; split screen: the opposite pane's file) using an external program, by default TFC
(a console diff viewer, side-by-side or stacked). It is also invoked by the "JFC" response of the
replace prompt (3.1.3). The compare command line (CO-1E/1F) receives special parameters — note:
**different meanings from 3.4**:

| Param | Meaning |
|---|---|
| `%1` | `-z` (tells the tool it was launched by the file manager) |
| `%2` / `%3` | first / second file, 8.3 short form (Win-only) |
| `%4` / `%5` | first / second file, long form |
| `%6` | `-aRR,CC` current window rows/cols |

If a `.BAT/.CMD` is configured without any parameter, all six are appended; if an `.EXE`, only
`%4 %5` (or `%2 %3` with `[SFN]`). The shipped batch is
`%#ZTHome%\TFC.EXE -o %1 %6 %4 %5`.

TFC run-time keys (summary): Esc/Enter/Q exit; arrows scroll; Space/+ next difference, - previous;
toggles C case, D intra-line differences, E ignore empty lines, H hex, L line numbers, M menu,
O OEM/ANSI, S vertical/horizontal split, T tall, W whitespace compression; 1–9 tab width; Alt-1..9
resync block size (default 4); Alt-S sync scan range. TFC switches: `-aRR[:CC]`, `-b` batch, `-c`
ignore case, `-d` intra-line, `-e` empty lines, `-h` hex, `-l`/`-n` no line numbers, `-o` ANSI,
`-s` / `-s+` longer resync scan, `-v` vertical split, `-w` whitespace, `-z` caller is the file
manager, `-1..-9` block size.

Directory Compare (DW `C`, Alt-C branch, FW Alt-F4) is separate: it **tags** files in the current
directory/branch that meet criteria relative to a second directory — Identical, Unique, Newer,
Older, Size-different, Binary-different, Case-sensitive names — defaults on page 7 and
optionally remembered (CO-7C), with 2 s / 1 h tolerances (CO-7A/B).

### 3.9.2 PwrZTree

* **Built-in diff viewer** (default `CompareTool = 'internal'`): Myers/LCS line diff with
  resynchronisation, side-by-side or stacked, the TFC toggles above as keys, hex mode for
  binaries, intra-line highlighting. Works on any two items whose content can be read (3.8.9),
  so it can compare e.g. `Env:\PATH` against a text file, two registry values, or two function
  definitions.
* **External tool**: `CompareTool = @{ Command = 'code'; Arguments = '--diff', '{Left}', '{Right}' }`
  (or `delta`, `vimdiff`, `meld`). Named placeholders `{Left} {Right} {Rows} {Cols}`; legacy
  `%1..%6` accepted for imported settings. Non-file items are materialised into temp files first.
* Directory compare: provider-agnostic on names; timestamp/size criteria only where the provider
  exposes them; binary compare = content hash (`Get-FileHash`) or byte stream compare (FS).

---

## 3.10 Keyboard macros (F12, `.ZTM`)

### 3.10.1 Behaviour

* **Run**: F12 then type a macro string; or F12 `@file.ztm`; or F12 on a highlighted `.ztm`
  (or F12 then Tab to insert its name); Open on a `.ztm` file; command line `/K<keys>` or
  `/K@file.ztm`. F4 at the F12 prompt sets a repeat count. Alt-F12 replays the last macro.
* **Record**: Ctrl-F12 starts (flashing `R` indicator), Ctrl-F12 stops and offers to save
  (default `ZSAVE.ZTM` in the install dir; 2.4 records the name in the F12 history).
* **Playback**: flashing `P` indicator (2.4: repeat counter); F12 then Esc aborts. A macro that
  calls another macro does not return (tail call). Max 3 072 steps; max 255 chars when typed at
  the prompt.
* **Search order** for a bare `@name`: current directory → install dir → tools dir.

### 3.10.2 Macro language

```
macro      := (line NEWLINE)*                 # file form; prompt form is a single line
line       := ws* ";" any*                    # comment (whitespace before ; allowed, 2.4)
            | item ( ","? item )*
item       := CODE | MNEMONIC | DIRECTIVE | text
text       := run of characters typed literally; lower-case letters are plain command keys,
              UPPER-case letters are Shift+letter
```

Commas are **required** around codes/mnemonics/directives so they are not read as text, and are
optional between plain keys: `ESC,eNOTES.TXT,RET` and `ESC,e,NOTES.TXT,RET` are equivalent…
except that in the second form the upper-case file name is still typed as Shift-letters, which in
an input line is just upper-case text. `TODO(verify)` the tokenizer rule when an upper-case run
happens to equal a code name (e.g. typing `END` as a file name) — assume codes win, so literal
text must be written with lower case or `SH_` codes.

Special key codes (upper case):

| Group | Codes |
|---|---|
| Plain | `F1`…`F12`, `BKSP`, `BTAB`, `COMMA`, `DEL`, `DOWN`, `END`, `ENTER`, `ESC`, `HOME`, `INS`, `LEFT`, `NUM5`, `NUM+` (2.4), `PGDN`, `PGUP`, `QUOTE`, `RET`, `RIGHT`, `SEMI`, `SPACE`, `TAB`, `UP` |
| `ALT_x` | x ∈ `0-9 A-Z F1-F12 BKSL DOWN HOME LEFT RIGHT UP [ ]` |
| `CTRL_x` | x ∈ `0-9 A-Z F1-F12 BKSL BKSP BTAB DOWN END ENTER HOME INS LEFT PGDN PGUP RET RIGHT SH_LEFT SH_RIGHT SPACE TAB UP [ ]`; 2.4 adds `CTRL_SH_Q` |
| `SH_x` | x ∈ `F1-F12 BKSP DEL DOWN END ESC HOME INS LEFT NUM- NUM1-NUM9 NUM_INS PGDN PGUP RIGHT TAB UP`; 2.4 adds `SH_RET`/`SH_ENTER` |

Meanings needing a note: `BKSL` = `\`, `BTAB` = Shift-Tab, `QUOTE` = `"`, `SEMI` = `;`,
`COMMA` = `,`, `RET` = `ENTER`, `NUM-`/`NUM+`/`NUM1..9` = numeric keypad.

State mnemonics: `ANSI`, `OEM` (sort charset), `ASCEND`, `DESCEND` (sort order), `SPLIT`,
`UNSPLIT`; 2.4: `DMODE`, `FMODE` (directory / file mode).

Flow directives:

| Directive | When evaluated | Effect |
|---|---|---|
| `WHILE_NOT_ERROR` | loop | repeat the remainder of the macro until an error occurs |
| `WHILE_NOT_END` | loop | repeat the remainder until a move past the last item is attempted |
| `WHILE_NOT_HOME` | loop | repeat the remainder until a move before the first item is attempted |
| `STOP_ON_ERROR` / `STOP_ON_HOME` / `STOP_ON_END` | continuously from that point | abort when the condition arises |
| `STOP` | immediately | abort (rest of line is effectively a comment) |
| `STOP_IF_DW` / `STOP_IF_FW` | at that point | abort if in DW / FW |
| `STOP_IF_MATCH` / `STOP_IF_NOMATCH` | at that point | abort if the FW has / has no files |
| `STOP_IF_TAGS` / `STOP_IF_NOTAGS` | at that point | abort if some / no files tagged |
| `STOP_IF_SPLIT` / `STOP_IF_UNSPLIT` | at that point | abort if split / not split |
| `STOP_IF_DMODE` / `STOP_IF_FMODE` / `STOP_IF_NOT_VIEWER` | at that point | 2.4 additions |
| `PAUSE` | at that point | ask continue / abort |
| `SLEEP` | at that point | wait 1 s |
| `BEEP` | at that point | audible bell |

Example (constructed for this spec, illustrative — the exact prompt sequence must be checked):
from the DW, set filespec `*.log`, enter the FW, stop if nothing matches, tag all, Ctrl-Copy
keeping names to `\bak\logs`, answer "Yes" to automatic replacement:

```
; archive logs
ESC,f*.log,RET,RET,STOP_IF_NOMATCH,CTRL_T,CTRL_C,RET,\bak\logs,RET,y
```

### 3.10.3 PwrZTree

* Keep `.ztm` syntax as an import/run format; native macros are stored as `.ztm` text too (it is
  already a key-sequence language), plus an object form for programmatic use:
  `Invoke-PwrZTreeMacro -Keys 'ESC','f','*.log','RET'`.
* Key codes map to `[ConsoleKeyInfo]`; recording captures the decoded key events (not raw VT
  bytes). Terminal limitation: some combinations are indistinguishable on Unix terminals
  (`Ctrl-I`=Tab, `Ctrl-M`=Enter, `Ctrl-H`=Backspace, `Ctrl-[`=Esc, many `Ctrl-Shift-x`), and
  Alt is often intercepted by the terminal/OS (macOS Option). PwrZTree provides an alternate
  binding (e.g. `Esc` prefix as Alt) and macros recorded on one platform replay by **code**,
  not by byte sequence. Flag: `CTRL_[`/`CTRL_]`/`CTRL_BKSL` not reliably available on Unix.
* Search order for `@name`: current FileSystem directory → config dir `macros/` → module dir.
* Directives evaluate against PwrZTree state; `BEEP` → BEL (`` `a ``).

---

## 3.11 Mouse functions

Original: mouse needs the console's QuickEdit mode off (Win-only concern; `/M` disables the
mouse — in 2.4 `/M` is needed to *keep* QuickEdit `TODO(verify)` semantics).

| Target | Click | Double-click | Other |
|---|---|---|---|
| Command menu | execute that key/option | | click the "COMMANDS/CTRL/ALT" label to switch command set; click the Enter label to switch DW/FW |
| DW | select | unlogged → log; logged → enter FW | click in SFW enters FW |
| FW | select | Open | Shift-click: invert tags from current to clicked; right-click: invert tag of clicked file without moving; double-right-click: View |
| Filespec box | Filespec command | | |
| Statistics panel | extended statistics | | click again to return |
| Input line | | accept (= Enter) | |
| Scroll bar | drag to scroll | | |
| Wheel | scroll; Shift = page; Ctrl = scroll keeping highlight row | | wheel click ≈ Enter |
| Back/Forward buttons | bookmark navigation | | |
| History list | select | put into input line | wheel scrolls |
| Browse window | put directory on input line | log & expand / close if logged | |
| Viewer | click above/below centre scrolls | | wheel |
| F9 menu | select | run or expand | |

PwrZTree: VT mouse tracking (`CSI ?1000h` button events, `?1002h` drag, `?1006h` SGR extended
coordinates) on all platforms; double-click synthesised by timing (default 400 ms, configurable);
buttons 8/9 (back/forward) when the terminal reports them; Shift/Ctrl modifiers from the SGR
modifier bits — note many terminals reserve Shift-click for their own text selection, so the
Shift-click tag range has an alternate (`Alt`-click). `-NoMouse` disables tracking so the
terminal's native selection works (replaces both `/M` and the QuickEdit discussion).

---

## 3.12 Shortcut setup

Original guidance (Windows console): start the executable directly from a `.LNK` rather than a
batch file; fix window position so it is on-screen; make the shortcut's window size equal the
configured size for a fast start; use a monospace font with good Unicode coverage; the "Start
in" directory becomes the initial directory and also selects an alternate configuration set
(3.14); disable QuickEdit to use the mouse; to let Alt-Quit change the caller's directory, start
via the generated `ZTWIN.BAT`; Ctrl-Quit opens a shell in the current directory.

PwrZTree equivalents:

* It runs **inside** pwsh: `Start-PwrZTree` returns to the same session, so **Alt-Quit is just
  `Set-Location`** to the last current location (any provider) — no wrapper batch file.
  Ctrl-Quit = quit and leave the user at the prompt in that location (same thing), or
  `-NewShell` to spawn a nested `pwsh`.
* Launchers: profile function/alias (`Set-Alias zt Start-PwrZTree`), Windows Terminal profile
  (`pwsh -NoExit -Command Start-PwrZTree`), `.desktop` file on Linux, Terminal/iTerm profile on
  macOS, Explorer context menu via registry (Win-only, replacement for `ZTREE.INF`), Finder
  Quick Action / Nautilus script (optional).
* Font/size/position are the terminal's business; PwrZTree only needs a font with box-drawing
  glyphs and falls back to ASCII frames (`-Ascii`) when the terminal lacks them.

---

## 3.13 Command-line options

### 3.13.1 Original syntax

`ZTW [/video] [/progs] [/options] [A..Z] [paths] [filespecs] [/K[macro]]` — switches upper case,
any order except `/K…` which must be last. Command line overrides configuration.

| Switch | Meaning | PwrZTree parameter of `Start-PwrZTree` | Portability |
|---|---|---|---|
| `/2 /3 /4 /5 /6 /8` | 25/34/43/50/60/28 rows | — (terminal size) | n/a under VT |
| `/Eeditor` `/Vviewer` | editor / viewer | `-Editor`, `-Viewer` | |
| `/?` | usage | `Get-Help Start-PwrZTree` | |
| `/API`, `/APIT` | OS copy API, preserve ADS (APIT also timestamps) | `-PreserveStreams` | ADS Win-only |
| `/B` | no beeps | `-Quiet` | |
| `/CP:nnn` | OEM code page for viewer | `-CodePage` | |
| `/DEB` | show external tool output | `-Debug` / `$DebugPreference` | |
| `/KBR` | log keystrokes | `-KeyLog <path>` | |
| `/L1` `/L2`–`/L9` `/LF` `/LT` | log root / N levels / full / tree only | `-LogDepth <int>`, `-LogMethod Root\|Tree\|Full` | |
| `/LQ` | suppress logging errors | `-ErrorAction SilentlyContinue` semantics via `-QuietLogging` | |
| `/M` | mouse off | `-NoMouse` | |
| `/NC` | no new console | — (always runs in current terminal; alternate screen) | |
| `/OA` `/OD` | sort ascending / descending | `-SortOrder Ascending\|Descending` | |
| `/ODA` `/ODD` | directory sort order (2.4) | `-DirectorySortOrder` | |
| `/PMC /PMF /PMR` | Alt-Copy path mode | `-PathMode Current\|Full\|Relative` | |
| `/SA /SD /SE /SL /SM /SN /SS /ST /SU /SV`, `/SF` | file sort key (Alpha, Date, Ext, Length, nuMber, Name, Size, Time, Unsorted, Value, Full-path length) | `-Sort <key>` | |
| `/SDx` (A D E L M N S T U V F) | directory sort key (2.4) | `-DirectorySort <key>` | |
| `/SCA /SCO`, `/STM /STN` | ANSI/OEM order (deprecated) / tree by number or name | `-Collation Ordinal\|Culture\|Natural` | |
| `/SSD /SSS` | split sort different / same | `-SplitSort Same\|Different` | |
| `/T"text"` (×2) | add text to title | `-Title` (`OSC 0` window title) | |
| `/TO /TP /TV /TZ` | title shows object / path / version / product name | `-TitleMode Object\|Path\|Version\|Product` | |
| `/XT` | XTreePro key compatibility | `-KeyMap XTreePro` | |
| `/Y` | don't restore screen on exit | `-NoRestore` (skip leaving alt screen) | |
| `/ZB /ZB1` | ZAAP external-bar interface | — not planned `TODO(verify)` | Win-only |
| `/ZC file` | alternate colour file | `-Theme <path>` | |
| `/ZF` | start with most recent filespec | `-RestoreFilespec` | |
| `/ZI file` | alternate configuration file | `-ConfigPath <path>` | |
| `/ZN` | ignore ZNOLOG.INI | `-NoExclusions` | |
| `/ZP` | show time & rate in progress bar | `-ShowTransferRate` | |
| `/ZT` | run most recent Treespec | `-RestoreTreespec` | |
| `/ZV file` | load saved volume log (Alt-Z) | `-VolumeFile <path>` | |
| `/AUTO`, `/MAX[...]`, `/MAX=…`, `/NOMAX`, `/COLS:…`, `/ROWS:…` | window sizing presets | — (`-Size` may emit `CSI 8;r;c t` where supported, best-effort) | VT limits |
| `A..Z` | log these drives; first one ends current | `-Path` accepts drive roots incl. `HKCU:`, `Env:` | |
| paths | log these paths; first one ends current; overrides Tree/Full logging | `-Path <string[]>` (positional 0, pipeline by `PSPath`) | any provider |
| filespecs (must contain `*` or `?`) | initial filespec | `-Filespec <string[]>` | |
| `/K<keys>` `/K@file` | startup macro (ignored when a volume file loads) | `-Macro <string>` / `-MacroPath <path>` | |

### 3.13.2 PwrZTree command surface

* `Start-PwrZTree [[-Path] <string[]>] [-Filespec …] [options above]` — full-screen interactive
  session; on exit sets location (Alt-Quit semantics) when `-PassThru:$false`.
* `Show-PwrZTree [[-Path] …] [-PassThru] [-Multiple]` — same UI used as a **picker**: on Enter
  returns the highlighted item (or tagged items with `-Multiple`) to the pipeline, like
  `Out-GridView -PassThru`. Useful as `Show-PwrZTree ~/src -Multiple | Copy-Item -Destination …`.
* Precedence: parameter > `$PSDefaultParameterValues` > config `.psd1` > built-in default.

---

## 3.14 Auxiliary files

### 3.14.1 Original inventory

| File | Location | Purpose | Format |
|---|---|---|---|
| `ZTW.INI` | config dir | Alt-F10 options + base colours | binary |
| `ZCOLORS.INI` | config dir | colour overrides & rules | text (3.7.4) |
| `ARCHIVER.BB2` | config dir | archiver command table | text (below) |
| `ZTW.HST` | config dir | histories + some session state | UTF-16LE `key=value` (3.6.1) |
| `ZTW.KEY` | config dir | licence | text (two lines) — not applicable |
| `ZTW.ZAM` / `ZTW.ZA$` | config dir | F9 menu / backup | binary (3.5.3) |
| `ZLIST.ZLS` | config dir | batch of log/release/tag/untag actions (Ctrl-Z) | text (below) |
| `TEMP.ZLOG` | config dir | saved logged volume (Alt-Z); auto-loaded then deleted | binary `TODO(verify)` |
| `ZNOLOG.INI` | config dir | paths excluded from branch/full logging | text (below) |
| `ZTWIN.BAT` | install dir | Alt-Quit directory handoff, rewritten each exit | batch |
| `ZFORMAT.BAT`, `ZOOPS.BAT` | install dir | optional overrides for format / Oops! (undelete) | batch |
| `ZTREE.INF`, `ZTW.INF` | anywhere | Explorer context menu / App Paths registration | Windows INF |
| `TFC.BAT`, `TFC.INI` | install dir | compare launcher / compare settings | |
| `ext.BAT` | install or tools dir | per-extension Open handler overriding OS association; batch params allowed; Open = sync, Alt-Open = async | batch |
| `ZTMP###\` | `%ZTEMP%` or `%TEMP%` | per-instance temp dir with `ZTW.PID` lock, `ZTW_MENU.BAT`, `ZSAVE.ZTM` while recording, `ZKEYS.LOG`, `ZTWERR.LOG` | |

"Config dir" is the install directory by default; any of the ten relocatable files placed in the
shortcut's start-in directory take precedence (alternate configuration sets). 2.4 moves user
files to `%APPDATA%\ZTreeWin` when installed under Program Files and searches there first.

### 3.14.2 ZNOLOG.INI

```
file    := (blank | comment | pattern)*
comment := ";" any*
pattern := drive? path                 # one per line
drive   := letter ":" | "*:"           # "*:" = any drive; no drive = current drive TODO(verify) (or any)
path    := ("\" segment)+
segment := chars with * and ? wildcards (do not cross "\") | "**"   # ** spans zero or more levels
```

Matched directories (and their subtrees) are skipped by branch and full-disk logging, not by
explicit single-directory logging; Alt-Log "unlogged branches only" forces them. Reloaded at
start and after Alt-F10 F3; `/ZN` disables. PwrZTree: `exclude.txt` (same syntax, `/` or `\`
accepted, case-insensitive on Windows/macOS, case-sensitive on Linux), patterns may be
provider-qualified (`HKLM:\SOFTWARE\Classes\**`, `/proc`, `/sys`, `**/node_modules`,
`**/.git`). Default list per OS (Windows: `*:\$Recycle.Bin`, `*:\System Volume Information`;
Linux: `/proc`, `/sys`, `/dev`, `/run`; macOS: `/System/Volumes`, `/private/var/vm`).

### 3.14.3 ZLIST.ZLS (batch log/tag list)

```
line   := blank | ";" any* | action "=" path
action := "L" digit? ("," refresh)?    # log (optional depth 2..9; refresh F3|ALT_F3|SH_F3)
        | "C"                          # set current dir for relative paths, don't log
        | "R"                          # release (DW only)
        | "T" | "U"                    # tag / untag files
path   := quoted or unquoted path; * ? wildcards; **\ spans levels; trailing \* = whole branch;
          env vars allowed; driveless = current drive; relative = relative to last C=
```

A single `L=` or `T=` leaves that directory current at the end. PwrZTree: same syntax as
`.zls`, plus provider-qualified paths; also exposed as `Invoke-PwrZTreeList`.

### 3.14.4 ARCHIVER.BB2 (Win-oriented)

```
file     := count NEWLINE (comment | entry)*
count    := integer                     # active lines per entry; must be 21
comment  := ";" any* NEWLINE            # only BETWEEN entries
entry    := 21 consecutive lines (empty lines count as fields):
   1  name [flags]                      # flags: [LFN] long names, [LFNQ] quote names in list,
                                        #        [LFNW] list in UTF-16, [LFNU] list in UTF-8,
                                        #        [NAP] no absolute (drive) paths in list
   2  default extension (no dot)
   3  signature offset (negative = from end of file)
   4  list cmd        5 extract cmd     6 extract-with-dirs cmd   7 test cmd (unused)
   8  add cmd         9 add-with-paths  10 add-recursive (unused)  11 move (unused)
   12 move-with-paths (unused)          13 delete cmd
   14 signature: literal text, case-sensitive, leading spaces significant;
       "\x" starts hex pairs (e.g. \x504B0304), a "\" ends hex mode
   15 list-start line (the column-header dashes; also define field boundaries)
   16 list-end line
   17 unpacked-size field index (0-based, -1 = none)
   18 packed-size field index
   19 date field index
   20 number of space-separated tokens in the date
   21 file-name field index (required)
```

Entries are tried in file order; the first whose signature matches wins (several entries per
format allowed). In add/delete commands the word `list` is replaced by a temp file holding the
selected names (`@list`, `-@<list`). Sizes may contain spaces/commas. Env vars allowed in
commands. Loaded once at start. The entry for a format is also used for "extract" from the
viewer and Alt-F5.

PwrZTree: built-in ZIP and TAR(.gz) support on all platforms; `archivers.psd1` describes
external tools in a structured way (`List`, `Extract`, `Add`, `Delete` as argument arrays,
`Signature` as byte array + offset, `Parser` as a script block or regex instead of column
indices). A BB2 importer is optional (`TODO(verify)` value): most listed archivers are obsolete
DOS/Windows tools; 7-Zip (`7z`/`7zz`) is the only one broadly cross-platform.

### 3.14.5 PwrZTree file set

| PwrZTree file | Dir | Replaces |
|---|---|---|
| `PwrZTree.psd1` | config | `ZTW.INI` |
| `theme.psd1` | config | colour part of `ZTW.INI` + `ZCOLORS.INI` |
| `menu.psd1` | config | `ZTW.ZAM` (+ `.bak` copy for `ZTW.ZA$`) |
| `exclude.txt` | config | `ZNOLOG.INI` |
| `archivers.psd1` | config | `ARCHIVER.BB2` |
| `open.psd1` (extension → script block string) | config | `ext.BAT` handlers |
| `ZTW.HST` | `$PwrZTreeHistoryPath` (user data) | PwrZTree's own prompts' lists, ZTreeWin's format (3.6.2); commands → PSReadLine history |
| `macros\*.ztm`, `last.ztm` | data | `ZSAVE.ZTM` |
| `lists\*.zls` | data | `ZLIST.ZLS` |
| `volumes\*.json` | data | `TEMP.ZLOG` |
| `logs\errors-YYYYMMDD@HHMMSS.log`, `keys.log` | data | `ZTWERR.LOG`, `ZKEYS.LOG` |
| `PwrZTree-<pid>\` with `lock` file | temp | `ZTMP###` + `ZTW.PID` |

Multiple concurrent sessions: unlike the original (last writer wins for INI/HST/ZAM), PwrZTree
writes config/history atomically (write temp + `Move-Item -Force`) and merges history on save
(append-only list + marks) so concurrent sessions do not clobber each other.

---

## 3.15 PowerShell integration notes

1. **Execution context variables.** Every user script (F9 item, Open handler, eXecute line,
   Alt-Batch, editor/viewer command built from a script block) runs in a child scope with:
   `$Item` (current provider item object), `$Path`, `$PSPath`, `$Drive`, `$Directory`,
   `$DirectoryName`, `$BaseName`, `$Extension`, `$IsDirectory`, `$Tagged` (items),
   `$TaggedPaths`, `$Opposite` (same shape, split screen), `$BranchRoot`, `$Parent`,
   `$Provider`, `$PwrZTree` (session: `Home`, `ConfigPath`, `DataPath`, `Temp`, `MenuPath`,
   `ToolsPath`, `Version`, `Viewer` (`Line`, `Search`)). Child processes additionally get
   `$env:PWRZTREE_*`. This replaces `%`-parameters, `%#ZT…%` variables and `#ZT…` tokens.
2. **Script storage.** `.psd1` files cannot hold script blocks; store script text and compile
   with `[scriptblock]::Create()`. Executing user scripts from config is by design; document
   that the config dir must be user-owned (`TODO(verify)` whether to refuse group/world-writable
   config on Unix).
3. **Legacy compatibility layer.** `Shell = 'cmd'` items and `ext.BAT` handlers keep `%`
   expansion with the 3.4.3 quoting rule and run through `cmd.exe /c` (**Win-only**); `Shell =
   'sh'` uses POSIX quoting and `/bin/sh -c`. Imported legacy items are flagged in the menu.
4. **History.** Commands → PowerShell/PSReadLine history (`AddToHistory`, `HistorySavePath`);
   PwrZTree's own prompts (rename, Copy/Move's "as:" and "to:", filespec) → their lists in
   `$PwrZTreeHistoryPath`, `ZTW.HST`'s format (3.6.2).
5. **Configuration.** `PwrZTree.psd1` read with `Import-PowerShellDataFile`, keys named as in
   3.7.2, unknown keys warned about; `Set-PwrZTreeOption -Name -Value` / `Get-PwrZTreeOption`
   for scripting; option codes (`'CO-4E'`) accepted as aliases for familiarity. Locations per
   §3.0.5; `-ConfigPath` for alternate sets.
6. **Colours.** `theme.psd1` rendered through `$PSStyle` / raw SGR; respect
   `$PSStyle.OutputRendering` and `NO_COLOR`; ZCOLORS import/export (3.7.4); attribute rules map
   to `LinkType`, `Attributes`, `UnixFileMode` per platform.
7. **Rendering.** VT only: alternate screen buffer, absolute cursor positioning, SGR colours,
   synchronized output (`CSI ?2026h/l`) where supported to avoid flicker; `[Console]::KeyAvailable`
   / `[Console]::ReadKey($true)` for input plus a VT input parser for mouse sequences;
   `[Console]::WindowWidth/Height` polled for resize (and `SIGWINCH` via `PosixSignalRegistration`
   on Unix). No `SetConsoleScreenBufferSize`, no `ReadConsoleOutput`; window-size switches
   become no-ops.
8. **Macros.** `.ztm` key-sequence files; `Invoke-PwrZTreeMacro` takes a string or a `[string[]]`
   of codes; recording to `macros/last.ztm`; key codes resolved to `[ConsoleKeyInfo]`, with
   documented terminal limitations (3.10.3).
9. **Command-line → cmdlets.** `Start-PwrZTree` (interactive, Alt-Quit = `Set-Location`) and
   `Show-PwrZTree -PassThru` (picker) with the parameter mapping in 3.13.1; positional `-Path`
   accepts any PSDrive path and pipeline input by `PSPath`.
10. **Launching programs.** Synchronous: leave alternate screen, run in the same terminal
    (`& $exe @args` or `Start-Process -Wait -NoNewWindow`), restore and refresh. Asynchronous:
    `Start-Process` (GUI / new window) or `Start-ThreadJob` (in-process), with refresh on job
    completion. Opening by association: Windows `Invoke-Item`; macOS `open`; Linux `xdg-open`;
    overridden by `open.psd1`.
11. **Provider capability matrix** (summary of this section):

    | Feature | FileSystem | Registry (Win) | Env / Variable / Function / Alias | Cert (Win) |
    |---|---|---|---|---|
    | Copy / Move / Rename | ✔ | keys ✔, values via `*-ItemProperty` | ✔ (flat; Function/Alias copy within drive) | Move between stores; no rename |
    | Alt-Copy path modes, Mirror, Graft | ✔ | keys: v2 `TODO(verify)` | ✖ | ✖ |
    | Rename masks, find & replace | ✔ | ✔ | ✔ | ✖ |
    | Timestamp masks, Older policy | ✔ | ✖ | ✖ | ✖ (NotBefore/NotAfter shown only) |
    | Attributes / attribute colours | ✔ (S/A Win-only) | ✖ | ✖ | ✖ |
    | 8.3 names (`%7`, `%8`, `[SFN]`) | Win-only | ✖ | ✖ | ✖ |
    | Viewer | bytes | property sheet / hex for binary | value / definition text | `Format-List` / DER hex |
    | Hex edit | ✔ | ✖ | ✖ | ✖ |
    | Compare (diff) | ✔ | ✔ (value text) | ✔ | ✔ (text form) |
    | Archives | ✔ | ✖ | ✖ | ✖ |
    | Recycle bin | Win / freedesktop / macOS Trash | ✖ | ✖ | ✖ |
