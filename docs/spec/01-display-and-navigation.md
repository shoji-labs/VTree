# PwrZTree Functional Spec, Part 01: Main Display, Navigation, Filespec, and Key Map

> **Clean-room notice.** This document describes the *observable behaviour* of the ZTreeWin 2.x
> main display, written fresh in our own words, so that it can serve as a specification for PwrZTree.
> No manual prose is reproduced here. Terms of art (command names, key names, window names) are kept
> so we stay recognisable to XTree/ZTree users. Where the reference does not settle a detail, the
> spec says **TODO(verify)**; confirm those against the running application.
>
> Scope: reference sections 1 to 1.10 (Main Display) and section 4 (Quick Command Table).
> Other parts of the spec cover individual commands (copy, move, tag, and so on), configuration,
> the viewer, and history.

---

## 0. Terminology

| Term | Meaning in this spec |
|---|---|
| **Logged** | A directory's contents (its files, its immediate subdirectories, or both) have been read into the in-memory model. ZTree operates only on logged data. Nothing touches the disk until a directory is logged. |
| **Unlogged / Released** | The in-memory data for a directory has been discarded. The tree node may still be shown. |
| **Branch** | A directory together with every logged descendant below it. |
| **Current directory / file** | The item under the highlight bar. |
| **Matching file** | A logged file that passes the active filespec. |
| **Tagged file** | A file the user has marked for a group operation. A diamond is drawn next to it. |
| **Filter mode** | Any of three reducers on the file list: filespec, Tags-Only, Compare Filter. |
| **Normal / Ctrl / Alt menu** | The three command layers. The bottom menu shows whichever layer is active. |
| **Side** | One half of a Split Screen. |

### 0.1 Provider-agnostic reading of this spec (design constraint)

PwrZTree is **PowerShell-native and provider-agnostic**. It runs on pwsh 7 on Windows, Linux, and macOS, and can
browse **any PSDrive**: FileSystem (all platforms), Env:, Variable:, Function:, Alias: (all platforms), Registry
(HKLM:, HKCU:) and Cert: (Windows), and third-party providers.

Throughout this document:

| ZTW term | PwrZTree generalisation |
|---|---|
| Disk / drive | **PSDrive** (`Get-PSDrive`). "Logged disks" = PSDrives with a cached model. |
| Directory Window (tree) | Tree of **provider containers** (`PSIsContainer = $true`). |
| File Window | List of **leaf items** in the current container(s). See the provider mapping table in §5.1. |
| File | Leaf item. |
| Path | Provider path. Separators follow the provider (`\` on Windows, `/` on Unix FileSystem). Show the drive-qualified form (`HKCU:\Software`, `/home/u`). |

Concepts that are **specific to the filesystem**, and how they degrade on other providers:

| Concept | FileSystem (Windows) | FileSystem (Linux/macOS) | Non-filesystem providers |
|---|---|---|---|
| Name/extension split | yes | yes, but dotfiles are common (the leading-dot rule in §1.4.2 already handles them) | Treat the whole name as the name part with an empty extension. The ext column is hidden. |
| Size | `Length` | `Length` | Provider-specific "size-like" property, or blank. Registry: data length of the value. Env/Variable: string length of the value. Size filespecs then skip the item (TODO(verify) policy: should a non-sized item fail `>s` or be excluded?). |
| Date | `LastWriteTime` | `LastWriteTime` | Cert: `NotAfter` (or `NotBefore`). Registry: key last-write time (P/Invoke only, so blank by default). Others: blank. Date filespecs skip items that have no date. |
| Attributes | `[IO.FileAttributes]` letters (R H S A C E L O) | **Unix mode string** (`UnixMode`, e.g. `-rwxr-xr-x`) plus owner/group | Provider-specific: Registry value **kind** (`REG_SZ`…), Cert `HasPrivateKey`/EKU flags, Alias `Definition`, Function `CommandType`. |
| Free space (DISK box) | `Get-PSDrive` Free/Used | the same (pwsh fills these on Unix) | Show provider name and item count instead. |
| 8.3 short names, SUBST, UNC, NTFS compression/quotas/slack/ADS | Windows only | n/a, hidden | n/a, hidden |
| Case sensitivity | case-insensitive | **case-sensitive paths**, but filespec matching stays case-insensitive by default (option: follow the provider/platform) | Registry, Env (Windows): insensitive. Env (Unix): **sensitive**. |
| Hidden items | Hidden attribute | leading-dot names | n/a |

Any statistic, column, or command that does not apply to the current provider is **hidden, not shown empty**. The
layout re-flows into the space it frees.

---

## 1. Main Display

### 1.0 Screen layout

#### 1.0.1 Unsplit layout

The screen is a character grid. Everything is drawn with box-drawing characters. The schematic below is our
own (the proportions are approximate):

```
 ▒ C:\Users\oscar\Documents                                   2026-10-14 09:41
┌────────────────────────────────────────────────────┬──────────────────────┐
▓ C:\                                                │ FILE  *.*            │
░ ├──Program Files                                   ├──────────────────────┤
░ ├──Users                                           │ DISK  C: SYSTEM      │
░ │  └──oscar                                        │   Available          │
░ │     └──Documents                                 │   123,456,789 K      │
░ └──Windows                                         ├──────────────────────┤
├──────────────────────────────────────────────┤Na├──┤ DISK Statistics      │
▓ budget.xlsx    notes.txt     photo.jpg             │ Total  Files / Bytes │
░ readme.md      todo.txt                            │ Matching ...         │
░                                                    │ Tagged   ...         │
└<doc>────────────────────────────────────┤ 3 4/57├──┴──────────────────────┘
 DIR  Avail Branch Compare Delete Filespec Global ...                       \
 COMMANDS  ◄─┘ file  F1 help  F2 ...
```

Regions, from top to bottom and left to right:

| # | Region | Location | Content |
|---|---|---|---|
| R1 | **Window title** | OS window caption (terminal title in PwrZTree) | The default is the product name and the "current object" (the highlighted path). Command-line switches can override it. |
| R2 | **Filter Indicator** | First column of the path line | One cell that shows whether a filter may be hiding files. See §1.7.3. |
| R3 | **Path Identification** | Path line, after R2 | Full path of the highlighted directory or file. |
| R4 | **Date/Time** | Right end of the path line | System date and time. Shown **only when the screen is not split**. |
| R5 | **Directory Window** | Upper-left framed pane | The directory tree (§1.1). |
| R6 | **Small File Window** | Lower-left framed pane, under R5 and separated from it by a horizontal border | Files of the current directory (§1.2.1). |
| R7 | **FILE Spec Box** | Top of the right column | The active filespec (§1.4). |
| R8 | **DISK Spec Box** | Right column, under R7 | Drive letter, volume label, and free bytes (§1.5). |
| R9 | **Statistics Panel** | Right column, lower part | Total, Matching, and Tagged counters plus details of the current item (§1.6). The panel's title names the scope ("DISK", "DIRECTORY", "BRANCH", "SHOWALL", "GLOBAL"). |
| R10 | **Menu area** | Two or three lines below the frame | Commands for the current window and modifier layer (Normal, Ctrl, or Alt). A default answer is shown inside `[brackets]`. |
| R11 | **Spinner** | Far right of the menu area | A rotating `\|/-` glyph shown while a long operation runs. Keystrokes typed during that time are buffered and run afterwards. |
| R12 | **Scroll bar** | Left border column of R5, R6, and any expanded file window | A thumb (`▓` on a `░` track) that shows where the highlighted item sits in the whole list. Each pane has its own. |

When an Expanded File Window is active (§1.2.2), it takes the place of R5 and R6 together. The right
column (R7 to R9) stays.

#### 1.0.2 Labels embedded in borders

The program draws small labels directly into the frame lines:

| Label | Where | Format and meaning |
|---|---|---|
| **Search** label `<abc>` | Left end of the bottom border | The most recent spell-search string for this window (§1.3.4). Empty or absent when no search has been run. |
| **Sort** label `┤Sp├` | Right end of the border between R5 and R6, or the top border of an expanded file window | Two characters. **Char 1** is the first letter of the active sort key (N=Name, E=Ext, D=Date, T=Time, L=Length, A=Alpha, M=nuMber, S=Size, U=Unsorted, V=Value). Its *case* encodes direction: **lowercase = ascending, uppercase = descending**. **Char 2** is `p` when Path-first sorting is on and blank otherwise. TODO(verify): the exact letter used for each sort key, especially nuMber (M?) and Value (V?), and what char 2 shows when Path is off. |
| **Ordinal** label `┤ord├` | Right end of the bottom border | `[tagged-count ]line/total`. Examples: `15/57` (item 15 of 57) and `3 15/57` (3 tagged, item 15 of 57). The tagged count appears only when at least one file is tagged. Observed: one space between them, no padding (`┤2 34/91├`). |
| **Mode label** `<Mode: spec>` | Top border of each side in Split Screen | The window mode followed by that side's filespec. In split mode this label stands in for the FILE box and the date/time. TODO(verify): the literal mode words (e.g. "Dir", "File", "Branch", "Showall", "Global"). |

#### 1.0.3 Split layout (F8)

```
 ▒ C:\src                          ▒ D:\backup
┌<Dir: *.*>──────────────────┤Na├┐┌<File: *.ps1>─────────────────┐
▓ tree ...                       │▓ expanded file list ...       │
░                                │░                              │
├────────────────────────────────┤░                              │
▓ small file list                │░                              │
└<>───────────────────────┤ 4/20├┘└<ps>────────────────────┤ 2/9├┘
 menu ...                                                       \
```

* Each side has its own path line, filter indicator, frame, sort label, search label, and ordinal label.
* By default the FILE box, DISK box, Statistics Panel, and date/time are all **hidden**.
* Each side can independently show either Directory + Small File Window or an Expanded File Window.
* Statistics panels can be turned back on with Shift-F8 (see §1.8, which also gives the width thresholds).

#### 1.0.4 Sizing rules

| Rule | Detail |
|---|---|
| Default terminal size | **96 columns × 43 rows**. |
| Directory/Small-File split | The divider between R5 and R6 can be moved. **Alt-Up** makes the Small File Window larger (the tree shrinks). **Alt-Down** makes it smaller. **Alt-Home** restores the default. These keys work while the highlight is in the Directory Window or the Small File Window. A configuration option ("Window sizing") selects the method used. TODO(verify): the default proportion and the minimum/maximum heights of each pane, and what the different "Window sizing" methods do (fixed rows vs. percentage?). |
| Right column width | Fixed. TODO(verify): measure it in the running app. The ASCII art suggests about 16 to 22 columns. |
| Extra info at larger sizes | If the terminal has **more than 25 rows**, the Statistics Panel adds extra detail: a file count for the current directory in Directory mode, and attributes plus date/time for the current file in File mode. Wider screens show more menu help and longer file names. |
| Live resize | PwrZTree must re-flow on terminal resize: recompute pane heights, the number of file columns, and name widths. The ordinal and scroll-bar thumb must stay correct. |

### 1.1 Directory Window (tree)

#### 1.1.1 Content and ordering

* The root is always the first line. If the root is a network share or a SUBST drive, its UNC or SUBST target
  is shown to the right of the drive letter.
* Directories are listed top-down in **alphabetical order**, and each child is indented under its parent.
  First-level directories sit at the leftmost indent.
* At start-up the highlight is placed on the directory given on the command line or shortcut. If none was
  given, it goes to the process's current directory.
* When the user moves into the Small File Window (only possible when bypass is off, §1.2.1), a **left-arrow
  marker** is drawn on the tree next to the current directory.
* An optional per-directory annotation from **Alt-KByte** shows either the total size (in K) or the file count.
  The options are All or Tagged files, and Directory-only or Branch totals. The value is drawn at the right end
  of each tree line, and a distinct bracket style shows which variant is active. TODO(verify): the exact bracket
  glyphs for each variant.

#### 1.1.2 Tree drawing

* Connector glyphs use the standard line-drawing style (`├──`, `└──`, `│`). TODO(verify): the indent width per
  level (probably 3 columns) and whether the root line has a connector.
* Long names are truncated at the pane edge. TODO(verify): whether truncation is marked with an ellipsis or an arrow.

#### 1.1.3 Log-state markers (column just left of the name)

Each directory shows a single-character marker that combines two pieces of state: whether *its files* are logged,
and how its *subtree* is being shown.

| Subtree display state ↓ / Files → | Files **not** logged | Files logged |
|---|---|---|
| Normal (nothing hidden) | `+` | *(blank)* |
| Collapsed by F5/F6 (children logged but hidden) | `:` | `·` (middle dot) |
| Some children pruned by Shift-Numpad-minus | `÷` | `-` |

Implement this as an enum computed from `(FilesLogged: bool, SubtreeState: Normal|Collapsed|Pruned)`.

#### 1.1.4 Default logging policy

* By default only the **first level** under the root is logged (directory names only). This keeps start-up fast.
* Configuration can switch to logging the whole tree, with or without files.
* The user can expand to a chosen depth: 1 to 9 levels, or the whole tree, below the root or any branch.
  TODO(verify): which key does this. It is probably Ctrl-Right repeated, or digits after `*`. Section 1 does not say.

#### 1.1.5 Tree outlining keys

| Key | Behaviour |
|---|---|
| `+` or `=` | Log (or re-log) the current directory's files and its first level of subdirectory names. The files appear in the Small File Window and the children appear on the tree. |
| `Enter` | On an unlogged directory, behaves like `+`. (Otherwise it opens the file window, see §1.3.1.) |
| `*` | Recursively log the whole branch, directories and files. On the root this logs the entire disk. |
| `-` (also `_`) | Collapse and **release** the whole branch. Its file and directory data is dropped from memory, and its children disappear from the tree. |
| `Ctrl-Backspace` | Release only the current directory's *files*. The subtree stays as it is. |
| `F5` | Hide or show the already-logged **second-level** subdirectories of the current directory, without releasing them. |
| `F6` | Hide or show the already-logged **first-level** subdirectories of the current directory, without releasing them. |
| `Shift-Numpad-minus` | Release the current directory and remove it from the tree. A refresh or re-log of the parent brings it back. |

### 1.2 File Windows

General rules:

* A File Window lists only **logged** files that **match** the active filespec. Other filter modes (§1.7) can
  reduce the list further.
* The highlight marks the current file, which is the target of single-file commands.
* **Tagging:** `T` tags and `U` untags. A diamond (`♦`) is drawn in the left gutter next to each tagged file.
  Observed: the diamond is bright magenta and the name keeps its own colour; on the highlighted row the bar
  covers the gutter and the diamond takes the bar's colours.
  The full tagging rules are in a separate spec part.
* **Display format** cycles with **Alt-F** ("File display"). See §1.2.3.
* **Sort order** is set with **Alt-S** ("Sort criteria"). See §1.2.4.
* **Shift-Left / Shift-Right** move the column where the extension starts, which trades name width for
  extension width. **Shift-Home** restores the default.

#### 1.2.1 Small File Window

* Sits under the Directory Window and shows the current directory's matching files. It updates live as the
  tree highlight moves.
* By default it **cannot be focused**. Pressing Enter in the tree jumps straight to the expanded (Normal) File
  Window. A configuration option ("Directory - Bypasses Small File Window" = No) changes Enter into a
  three-step cycle: **Tree → Small FW → Expanded FW → Tree**. In either file window, Esc goes back to the tree.
* Alt-Up, Alt-Down, and Alt-Home resize it (see §1.0.4).
* If "Maintain file position in each directory" is on, a highlighted right-arrow marks the file that was last
  current in that directory. If that file is tagged, a highlighted diamond is shown instead.
* Placeholder messages, used in place of a file list:

| Condition | Message (our wording may differ, but the meaning must be the same) |
|---|---|
| Directory is logged and empty | `No files` |
| Files exist but none pass the filespec | `No files match the filespec` |
| Directory not logged | `Directory not logged` (log it with `+`, Enter, or `*`) |
| Permission failure when enumerating | `Access denied!` |

#### 1.2.2 Expanded File Windows

The expanded window takes over both left panes. There are four kinds:

| Mode | Entered by (from tree) | Lists |
|---|---|---|
| **Normal** | `Enter` | Matching files in the current directory |
| **Branch** | `B` | Matching logged files in the current directory and all its logged descendants |
| **Showall** | `S` | Matching logged files on the whole current disk |
| **Global** | `G` | Matching logged files on **every logged disk** |

* In Branch, Showall, and Global mode, the Statistics Panel title changes to name the mode, and the window uses a
  **different colour scheme**. A configuration option can make it the same as Normal.
* Enter or Esc returns to the Directory Window.
* Holding Ctrl with any of these entry keys enters the matching **Tags-Only** variant (§1.7.1).
* In Branch, Showall, and Global mode, files from many directories are mixed together. Sorting can put the path
  first (see `p` in §1.0.2). TODO(verify): how the path appears for each row in these modes (a separate column,
  or only on the path line R3).

#### 1.2.3 File display formats (Alt-F cycles)

| # | Name | Layout | Fields per entry |
|---|---|---|---|
| 1 | **Name** | Multi-column | name and extension |
| 2 | **Name, size, attributes** | Multi-column | name, extension, size, attributes |
| 3 | **Name, size, attributes, date** | Single column | name, extension, size, attributes, date, time. In a narrow split pane the time may be dropped. |
| 4 | **Long name** | Single column | name with the extension attached directly (no separate extension column) |

* In formats 1 to 3 the extension is shown in its own aligned column. Shift-Left and Shift-Right move that
  column.
* **Observed in the running program** (2026-10-16, a 96-column file window, 91 files):

  | # | Row layout (cells) |
  |---|---|
  | 1 | gutter (1), name (18), extension |
  | 2 | gutter (1), name (23), extension (5), size right-aligned with thousands separators (13), a space, attributes (4, e.g. `.a..`, `r...`) |
  | 3 | gutter, name (all spare width), extension, size (13), attributes (4), date `2026-09-26`, time right-aligned `6:00:00 pm` |
  | 4 | gutter, `name.ext` |

  * Multi-column formats fill **column by column** (column-major): the first column holds items 1 to *rows*,
    the next starts at *rows* + 1. Columns are 3 spaces apart. Left and Right move by one column (*rows* items).
  * The ordinal (`┤31/91├`) is on the bottom border; the sort label (`┤n W├`) on the top border of an expanded
    window. TODO(verify): what `W` means.
* **Autoview (F7)**: the file list narrows to one column of name and extension, and the rest of the window
  shows the current file's contents (the viewer); the statistics panel is hidden; the path line shows the
  file's full path. In PwrZTree this is where an image's thumbnail is drawn.
* **Megaview (Ctrl-F7)**: one line per file: name, extension, then a summary of the file by type (an
  executable's version, a `.url` file's address, MP3 tags, an HTML title, a document's first text, otherwise
  the first displayable data). Ctrl-F7 again turns it off.
* The number of columns in multi-column formats = `floor(paneWidth / entryWidth)`. This is shown as
  "Files/page" in the Extended Statistics (§1.6.2).
* There is a start-up default for the format (config "Initial file display mode").
* TODO(verify): the attribute column format (for example `.a.h.s.r` style letters, and their order), the date
  format and whether it follows the locale, and the size format (whether commas are used, and whether K
  abbreviation applies).
* **PwrZTree:** the four formats are *column presets resolved per provider*. "Size" and "attributes" mean
  whatever the provider mapping in §0.1 and §5.1 says: Windows attribute letters, a Unix mode string, a registry
  value kind plus data, and so on. Columns that have no value for the provider are dropped. For example, on Env:
  format 2 becomes "Name = Value" and the extension column is suppressed.

#### 1.2.4 Sort orders (Alt-S, then a letter)

Pressing the letter re-sorts immediately. **Enter** forces a re-sort even when nothing has changed. The current
sort is shown in parentheses in the menu.

| Key | Sort | Tie-breakers |
|---|---|---|
| N | Name | then extension |
| E | Extension | then name |
| D | Date (last-write) | then time, name, extension |
| T | Time of day | then date, name, extension |
| L | Length of name.ext | then name, extension |
| A | Alpha: name with leading digits and punctuation skipped | |
| M | nuMber: numeric runs that start at the same character position are compared as numbers, whatever their length | |
| S | Size | then name, extension |
| U | Unsorted: the order the file system returned (no sort options apply) | |
| V | Value: compare the numeric value after skipping any leading non-digits | |

Modifiers you can set before choosing a sort key:

| Key | Option |
|---|---|
| C | Character set: OEM or ANSI collation. This also affects the order of directories. PwrZTree should offer *Ordinal / CurrentCulture / Invariant* instead. |
| O (or Up/`>` for ascending, Down/`<` for descending) | Direction |
| P | **Path first** (Branch, Showall, and Global only). Normally drive and path are the *last* tie-breaker. With this option they become the *first* key. |
| X | "on eXit": keep or discard the new order when leaving the File Window. The default is keep. |
| F8 | Split sides share one sort order ("same") or each keep their own ("diff") |
| F12 | Reset to the configured defaults |

### 1.3 Directory and File Window control keys

#### 1.3.1 Basic control keys

| Key | Behaviour |
|---|---|
| `Enter` | In the tree, open the Normal File Window. In any Expanded File Window, return to the tree. Configurable per window. |
| `Esc` | In any File Window, return to the Directory Window that was active before. |
| `B` / `S` / `G` | In the tree, open the Branch, Showall, or Global File Window. |
| `Ctrl` (hold) | Show and accept the Ctrl command layer. |
| `Alt` (hold) | Show and accept the Alt command layer. |
| `F4` | Step the menu through Normal → Ctrl → Alt without holding a modifier. Needed because terminals often cannot report a modifier pressed on its own. |
| `F8` | Split or unsplit the screen. |
| `F1` | Context-sensitive help. |
| `Alt-F10` | Configuration pages. |
| `E` | Edit the current file in the configured editor. |
| `V` | View the current file. |
| `X` | Run a shell command. |
| `?` or `/` | Extended Statistics Window. |
| `<` / `>` (also unshifted `,` / `.`) | Switch to the previous or next **already logged** disk without logging it again. |
| `Q` | Quit. |

#### 1.3.2 Basic navigation

There is a global option, "Highlight bar = Scrolling | Fixed". In Fixed mode the tree scrolls so that the highlight
stays on **line 4** of the pane.

**Both window types**

| Key | Behaviour |
|---|---|
| Up / Down | Move one line. The list scrolls when the highlight reaches the edge. |
| Home / End | First or last item. |
| Numpad-5 | Scroll so the highlight is vertically centred, but never leave blank lines at the top. In Fixed-highlight tree mode, move the highlight to the middle of the list. |
| Shift-Numpad-1..9 (NumLock off) | Jump to the item at 10% … 90% of the list. |
| Ctrl-Up / Ctrl-Down | Scroll the list while the highlight stays on the same item, until that item reaches the pane edge. After that, scroll with the highlight pinned to the edge. Disabled in file windows when "Ctrl/Alt-Up/Down to tag/untag" is on. |
| Ctrl-PgUp / Ctrl-PgDn | First scroll the highlighted item to the top or bottom edge, then page. |
| Backspace | Go to the parent directory. In a File Window, this also logs the parent's files if they are not logged. |

**Directory Window only**

| Key | Behaviour |
|---|---|
| Left | Move up one level, toward the first-level ancestor. TODO(verify): the manual phrases this as staying "within the current first-level branch". The Quick table calls it "Parent dir". Assume it moves to the parent. |
| Right | Move down one directory within the current first-level branch. The Quick table calls it "Dir down". TODO(verify): is this the next line, or the first child? |
| PgUp / PgDn | First move the highlight to the top or bottom of the pane, then page. |
| Ctrl-Left / Ctrl-Right | Move up or down the tree, **releasing** directories on the way up and **logging** them on the way down. The Quick table describes Ctrl-Left as "Close branch / parent dir" and Ctrl-Right as "Open dir / child dir". |
| Tab / Shift-Tab | Next or previous sibling (same depth). In split mode, Tab switches sides instead, so **Ctrl-Tab** moves to the next sibling and Ctrl-Shift-Tab to the previous one. A config option swaps Tab and Ctrl-Tab. |
| Ctrl-Home / Ctrl-End | First or last sibling at the current depth inside the current branch. |
| Shift-Up / Shift-Down | Previous or next **logged** directory. |
| Shift-PgUp / Shift-PgDn | Previous or next **unlogged** directory. (The Quick table labels Shift-PgDn "next logged", which looks like a typo. TODO(verify).) |
| Space | Same as Down (Quick table). |

**File Windows only**

| Key | Behaviour |
|---|---|
| Left / Right | Scroll one page up or down. The highlight keeps its row on screen. |
| PgUp / PgDn | Scroll the current file to the top or bottom edge, then page. A config option makes these behave like the tree versions. |
| Space | Down (Quick table). It can be configured to toggle the tag instead. |

#### 1.3.3 Treespec navigation (`\`; `;` is an alias in the Quick table)

This is an interactive path-entry mode. It is available from the Directory Window and the Normal File Window.

1. The input line starts as `<current path>\`.
2. **Auto mode (default).** Each character typed moves the tree highlight live to the first child that matches the prefix.
3. Typing `\` completes the current name, appends `\`, and expands the next level if there is one.
4. `Tab` / `Shift-Tab`: the first press completes the name, and later presses cycle through siblings. A config option makes even the first press cycle.
5. Backspace deletes characters, which moves back up the path. At the root you can backspace over the drive letter and type a new one.
6. **F5 → edit mode.** Navigation stops until Enter. Edit mode allows:
   - wildcards (every matching directory gets logged),
   - environment variables such as `%WINDIR%`, `%TEMP%`, `%USERPROFILE%`,
   - 8.3 short names,
   - Tab and Shift-Tab to cycle through next-level names that match what has been typed (or through all of them if nothing has been typed).
7. **F6 → list of well-known folders** with one-letter shortcuts: A All-users profile, C Cookies, D Desktop, F Favorites, I Temporary Internet Files, L Local Settings, M Documents, N NetHood, O Outlook, P Program Files, Q Quick Launch, R Recent, S Start Menu, T Temp, U User profile, W Windows, Z program home. Alt plus a letter selects the folder and finishes Treespec in one step.
8. **F4** jumps to the most recent Copy or Move destination.
9. **F3** brings back the last Treespec. **Up** opens the history list. Every Treespec is saved to history.
10. Ctrl-Up/Down and Ctrl-PgUp/PgDn scroll the tree while you type.
11. **Enter** finishes and logs the target if it is not logged. **Esc** cancels and returns to where you started. **Shift-Esc** cancels but stays on the current highlight without logging it.
12. On entry, the first level under the current directory is refreshed automatically to pick up outside changes. Config can turn this off ("Automatically refresh directories" = No / After a write). Pressing `\` a second time forces the refresh.
13. **In Branch, Showall, and Global windows** `\` does something different: it jumps to the directory that holds the highlighted file and opens the Normal File Window with that file highlighted.
14. Quick table: **Ctrl-\\** = previous treespec, and **Alt-\\** = "Navigate to ordinal". TODO(verify): what "Navigate to ordinal" means. Presumably it jumps to line number N of the list.

#### 1.3.4 Spell search

There are two modes. The search string is shared between them, but each of the following keeps its own string:
the Directory Window, the File Window, the F2 Browse window, and each side of a split.

**Active mode.** This mode is off by default and turned on by the config "File/directory name spell search".

* When it is *off*, `Shift-A`…`Shift-Z` and `0`…`9` jump to the next logged directory or listed file whose name **starts** with that character.
* When it is *on*, typed characters build up a prefix string (most filename characters are allowed). `:` stands for the `.` that begins the extension. The string is shown in the bottom-left border label. `"` jumps to the next match. Shift-Backspace deletes a character. Any command, Ctrl, or Alt key ends the search. **Shift-Esc** clears the string.

**Prompted mode (`|`).** Always available.

* Opens an input line. You can type without holding Shift, and any valid name character is allowed.
* `*` is a wildcard anywhere in the string, so the match does not have to be a prefix.
* `"` or PgDn = next match. PgUp = previous. Ctrl-Home / Ctrl-End = first or last match.
* Up and Down browse history. F3 brings back the previous string. Enter exits.

#### 1.3.5 Bookmarks (directory MRU)

* The list is a session-only MRU of the **last 10** directories.
* A directory is added, or moved to the newest position, every time you **enter or leave a Normal or Branch** File Window. Showall and Global do not affect the list.
* `[` / Alt-Left move toward older entries, and `]` / Alt-Right toward newer ones. Moving through the list does **not** reorder it. You stay in whichever window type you were in.
* The "Directory bookmarks wrap" option (default No) controls wrapping. When it is No, the keys stop at either end. When it is Yes, `]` can start at the oldest entry and the list wraps around.
* `Ctrl-[` removes the current directory from the list. `Ctrl-]` clears the list.
* `F11` shows the list as a picker, newest at the bottom. Up/Down/Enter navigates and Delete removes an entry. You cannot mark, filter, or sort it.
* Mouse or keyboard Back/Forward buttons that send Alt-Left/Right work too.
* F11 also opens the picker at destination-path prompts (copy, move, compare, graft). Config can enable it on other prompts too.

### 1.4 FILE Specification Box and filespec grammar

The box shows the active filespec. The default is `*.*`. If the text is too long to fit, a right-arrow marks the
overflow. `F` opens the filespec input line. **Enter on an empty line restores `*.*`**. Up shows history and F3
brings back the previous filespec. While the filespec is anything other than `*.*`, the Filter Indicator lights
up (§1.7.3). An optional colour can highlight the filespec and the Matching statistics when a filter is active.
**Ctrl-I then F** inverts the *whole* filespec, and the box text is shown highlighted while the inversion is on.

#### 1.4.1 Grammar (EBNF, our formalisation)

```
filespec     := [ label ":" ] item { sep item }
sep          := "," | ";" | " "            (one or more; trailing separators allowed)
item         := [ "-" ] ( namespec | quoted | datespec | sizespec )
quoted       := '"' any-chars-except-quote '"'   (needed if the namespec contains , ; space
                                                  or begins with - or =)
namespec     := pattern-chars                    (see §1.4.2)
datespec     := relop date
sizespec     := relop "s" integer                (bytes)
relop        := "<" | ">" | "=" | "<=" | "=<" | ">=" | "=>" | "<>"
date         := m sep d sep yy[yy]  | "TODAY" [ "-" days ]
datesep      := "/" | "." | "-"
```

* TODO(verify): the date field order (M-D-Y in every example, but it may follow the locale), and whether `<=` and
  `=<` really are both accepted (the examples use both `=>` and `=<`).
* TODO(verify): how a label is parsed when the whole spec is quoted (the reference example puts the entire
  labelled spec inside quotes). Also, whether a namespec with a colon could be mistaken for a label (Windows
  filenames cannot contain `:`, so in practice this is safe).
* TODO(verify): whether size specs accept K/M suffixes. The Compare Filter tolerance does. The filespec examples
  use plain bytes only.
* Matching is **case-insensitive**. PwrZTree keeps that as the default on every platform and provider. A config
  option, "Filespec case = Insensitive | Provider", makes matching case-sensitive on case-sensitive filesystems
  and on Unix Env:.
* On providers without a size or date property, size and date specs do not apply to those items. Name specs work
  on every provider because every item has a name.

#### 1.4.2 Name-pattern semantics

ZTree treats a filename as a **name part** and an **extension part**, split at the *rightmost* dot that is not the
first character. Patterns are split the same way. Each part is matched on its own, and **wildcards never
cross the dot**.

Normalising a pattern before matching:

| Pattern form | Treated as |
|---|---|
| Has no dot | `pattern.` (the extension must be empty). *Exception:* if config "Treat trailing `*` & no `.` as `*.*`" is on, a pattern that ends in `*` becomes `pattern.*`. |
| Ends with `.` and has another (non-leading) dot | The trailing dot is ignored. |
| Ends with `.` and has no other (non-leading) dot | Matches files **with no extension** only. |
| Starts with `.` and has no other dot | Becomes a name part that starts with `.`, with an empty extension (`.foo` → name `.foo`, ext ``). |
| Leading dot in general | Always a literal character of the name part, never the separator. |

Wildcards:

| Token | Meaning |
|---|---|
| `*` | Zero or more characters within the current part. |
| `.*` (as the extension part) | Any extension, **including none**. |
| `*.xyz*` (leading `*` and only one dot) | The dot is the extension separator, so `*` must match **at least one** character (every file has a non-empty name part). |
| `?` leading or embedded | Exactly one character. |
| `?` trailing in a part | One character **or nothing**: `AB???` matches name parts of 2 to 5 characters that start with AB. |
| Part made only of `?` | 1 to N characters (not zero). For exactly N, add a negated spec for fewer, e.g. `????.JPG,-???.JPG`. |
| `???*` | N or more characters. |
| `*?` | **Invalid** anywhere. The parser must reject it. |
| `◄…►` | Character class. It matches one character from the set, and `a-j` gives a range. Typed with Alt-[ and Alt-]. PwrZTree should also accept `[…]` as an ASCII alternative. TODO(verify): whether negated classes exist. |

#### 1.4.3 Combination logic

Specs are evaluated in three groups (name, date, size). The groups are **AND**ed together. Within each group:

* **Name group:** a file passes if it matches *any* positive spec (OR) *and* matches *no* negative spec (AND NOT).
  If there are no positive name specs, treat it as if `*.*` were present.
* **Date and size groups:**
  * Any spec other than "not equal" counts as positive. `-<` is the same as `>=` (and so on), so the parser
    should rewrite each negated relational spec into its complement. Only `-=` and `<>` are true negatives.
  * Positives are **OR**ed, with one exception: a `>` (or `>=`) spec **immediately followed** by a `<` (or `<=`)
    spec with a **higher** value forms a range and is **AND**ed with it.
  * Negatives (`<>`, `-=`) are AND NOT.
  * TODO(verify): whether the range rule also applies after the rewrite, i.e. whether `-<a,->b` counts as a range
    (the reference example implies it does), and what happens when `<` comes before `>`.
* The **Ctrl-I invert** flips the final boolean for the whole spec.
* A **label** (`Pics: ...`) is only for display. It is shown at the start of the box and in history, and does not change matching.

#### 1.4.4 Worked examples (our own)

| Spec | Selects |
|---|---|
| `*.ps1,*.psm1,*.psd1` | PowerShell script, module, and manifest files |
| `*.log,-debug*.*` | `.log` files whose names do not start with `debug` |
| `-*.tmp;-~*.*` | everything except `.tmp` files and names that start with `~` |
| `report.` | the file named `report` with no extension (not `report.txt`) |
| `.gitignore` | name part `.gitignore`, no extension |
| `IMG_????.*` | name parts of 5 to 8 characters: `IMG_` plus 1 to 4 more |
| `IMG_????.*,-IMG_???.*` | name parts of exactly 8 characters (`IMG_` plus exactly 4) |
| `data◄0-3►.csv` | `data0.csv` to `data3.csv` |
| `"My Doc*.docx"` | names that start with `My Doc` (with the space) |
| `>=1-1-2026,<2-1-2026` | modified in January 2026 (a range, because `>=` is followed by a higher `<`) |
| `<1-1-2020,>12-31-2024` | outside 2020 to 2024 (OR) |
| `>=s1048576` | 1 MiB or larger |
| `*.mp4,>s100000000,>TODAY-30` | `.mp4` files larger than 100 MB that changed in the last 30 days |
| `Big: >s50000000` | the same as `>s50000000`, but the box shows "Big:" |
| `*?.txt` | **rejected** (invalid token) |

### 1.5 DISK Specification Box

* Shows the drive letter, the volume label, and the **available bytes** for the drive that holds the current
  item. With NTFS quotas, the user may not be able to use all of that space.
* Log a further disk with `L` (Log), which keeps other disks in memory. **Alt-L** (Log options) releases other
  disks or logs only part of a disk. `<` and `>` switch between disks that are already logged.
* The volume label is changed with Ctrl-V in the Directory Window.
* TODO(verify): the number format (K vs. bytes, separators) and whether the box ever shows total capacity.
* **PwrZTree:** the box shows the PSDrive name, its provider, and its root (for FileSystem, the volume label where
  one can be found). Free space comes from `Get-PSDrive` `Free`, which is filled on Windows and Unix FileSystem
  drives. For other providers, show "Provider: Registry" and the number of logged items instead.

### 1.6 Statistics

#### 1.6.1 Statistics Panel (always visible when unsplit)

Which totals are shown depends on the active window. The totals only ever count **logged** directories.

| Active window | Panel title / scope |
|---|---|
| Directory Window | DISK: the whole current disk |
| Showall FW | SHOWALL: the whole current disk |
| Small or Normal FW | DIRECTORY: the current directory |
| Branch FW | BRANCH: the current branch |
| Global FW | GLOBAL: all logged disks |

Counters, each shown as **count + bytes**:

* **Total**: all logged files in scope.
* **Matching**: those that pass the filespec.
* **Tagged**: those that are tagged.

Item detail: in the Directory Window, the current directory's name and the size of its contents. In a File
Window, the current file's name and size. When there are more than 25 rows, it also shows the directory's file
count, or the file's attributes and date/time.

Optional highlight colours: Matching is coloured when filespec ≠ `*.*`, and Tagged is coloured when the scope
contains tags.

**Update triggers:** every highlight move (for the item detail), every log, release, or refresh, filespec
changes, tag and untag, and window-mode changes. TODO(verify): whether totals are recomputed incrementally or
recounted in full.

#### 1.6.2 Extended Statistics Window (`?` or `/`)

This is a modal overlay for the drive of the current item. In it, `<` and `>` change drive, F3 refreshes, Ctrl-F3
toggles a refresh every second, and Esc or Enter closes it. It has four columns:

| Column | Fields |
|---|---|
| **Disk** | drive and label · file system · location (UNC/SUBST target) · capacity · available (with quota caveat; may lag on compressed volumes until F3) · used · slack (FAT only; needs every file logged) · compression gain (NTFS only) · other overhead (directories, MFT, ADS, files hidden by permissions; shown only when the whole disk is logged; can go **negative** with hard links and reparse points; for a SUBST or mapped subfolder it includes everything outside that folder) · cluster size · sector size · total sectors · total clusters · sectors/cluster |
| **File** | filespec · total files (count, bytes) · matching · tagged · compressed and sparse (NTFS only; uncompressed size) · directories logged · displayed files (count, bytes) · average size of displayed files |
| **System** | RAM total · RAM free (amount and %) · commit total (and % of RAM) · commit peak since boot (and %) · CPU speed · CPU name |
| **Display** | cols · rows · list height · files per page in the current Alt-F format · largest visible name.ext length · screen resolution |
| **Logon** | computer name · user name · workgroup · domain |

(That is five groups. The reference calls them "columns".)

### 1.7 Filtered displays

#### 1.7.1 Tags-Only mode

Shows only files that are both tagged and matching. The filter indicator shows a diamond.

Ways to enter it:

| From | Key | Effect |
|---|---|---|
| Directory Window | Ctrl-Enter | Normal FW, Tags-Only |
| Directory Window | Ctrl-B | Branch FW, Tags-Only |
| Directory Window | Ctrl-S | Showall FW, Tags-Only |
| Directory Window | Ctrl-G | Global FW, Tags-Only |
| Any File Window | Ctrl-Enter or Ctrl-F4 | State machine below |

It can only be entered when at least one matching file is tagged. Otherwise the key does nothing.

State machine for Ctrl-Enter / Ctrl-F4 inside a File Window (where *D* = the displayed files):

| Current state | Tagged within D | Action |
|---|---|---|
| Not Tags-Only | some but not all | Enter Tags-Only |
| Not Tags-Only | none | Nothing. If the directory has tagged files that do not match, show "No tagged files match the filespec" |
| Not Tags-Only | all | Nothing |
| Tags-Only | some but not all | Stay, and drop the untagged rows |
| Tags-Only | all | Leave, and show all matching files |
| Tags-Only | none | Leave (show the same message as above if it applies) |

Untagging a file while in Tags-Only mode leaves it on screen until the next refresh (automatic or F3).

#### 1.7.2 Compare Filter (Alt-F4)

Available only where duplicate names can occur: Branch, Showall, and Global. It narrows the *current* list. Any
refresh ends it. Several Compare operations in a row narrow the list further each time. "All files" clears it.
The filter indicator shows `#`.

| Option | Keeps |
|---|---|
| **D**uplicate names | files whose name appears more than once |
| si**Z**e | files whose size appears more than once. A sub-menu can ignore 0-byte files and set a **Tolerance** in bytes (K or M suffix allowed) |
| **C**ontent | files whose bytes are identical to another file. Reads the files, so it can be slow. Can ignore 0-byte files |
| **U**nique names | files whose name appears exactly once |
| **I**dentical dates | duplicate names that also have the same timestamp |
| **N**ewest dates | for each non-unique name, the newest copy (all copies if the newest timestamp is tied) |
| **O**ldest dates | the same, for the oldest copy |
| **A**ll files | clear the filter |

In Global mode, Duplicate and Unique take a **scope**: *all* (ignore drive and path) · *across drives* (the copies
must be on different drives) · *matching paths* (different drives, same path).

Side effects: the name filters temporarily sort by name, and size and content temporarily sort by size. The
user's own sort comes back when they leave the window. The manual suggests Ctrl-T on the result so the set can
be recalled later.

#### 1.7.3 Filter Indicator

| State | Indicator cell |
|---|---|
| No filter | blank |
| Filespec ≠ `*.*`, no other mode | highlighted `-` |
| Tags-Only | `♦` / `◊` (highlighted if a filespec is also active) |
| Compare Filter | `#` |

TODO(verify): which glyph wins when Tags-Only and Compare are both active.

### 1.8 Split Screen

* **F8** splits the screen. The right side starts as a copy of the left. F8 again unsplits: the **active** side
  becomes full width, and any tags that existed only on the other side are lost.
* **Tab** switches sides. The inactive side **freezes**: it shows a highlighted right-arrow on its current item, or
  the highlighted log marker or tag diamond. It is redrawn only when you Tab back to it.
* **Shift-F8** opens split options. These include *Swap* (exchange the two sides) and statistics panels:
  *None / Current / Both*. *Current* needs a width of ≥ **102** columns and *Both* needs ≥ **122** columns.
  The initial setting comes from config.
* Copy and Move default their destination to the **other side's current directory**. TODO(verify): the
  reference text breaks off where it describes the default when the other side is in Branch, Showall, or Global
  mode. The likeliest default is the directory of that side's highlighted file (the destination-prompt section
  supports this).
* **Ctrl-F6** (Merge tags) copies the tags on this side to the same files on the other side, whether or not those
  files are currently shown there.

State that each side keeps separately: tags · filespec · spell-search strings · window mode (per disk) · current
directory and file (per disk) · sort order when Alt-S F8 = diff.

State the two sides share: disk and directory logging · F5/F6 collapse state · sort (when F8 = same) · column
(display) mode · KByte mode · bookmarks · history · most recent destination and browse directories. If a
directory with tagged files is released, its tags are lost on both sides.

### 1.9 Browse Window (F2 at a path prompt)

* A tree picker drawn in **inverted colours**, used to choose a destination directory (copy, move, compare,
  graft, and any prompt where config enables it).
* Where it starts: the path already on the prompt, if any. Otherwise, on the first use, the current directory. On
  later uses, the last selection made on that disk. **F4** jumps back to the current directory.
* It supports most tree keys: outlining (`+`, Ctrl-Right, F5, F6), navigation (Ctrl/Shift-Tab), Treespec `\`,
  bookmarks (Alt-Left/Right), spell search (with its own string), `<`/`>` to change drive, and `L` to log a drive.
* Logging done here changes the real tree. Unlog and release are **disabled**.
* Enter puts the highlighted path on the prompt. Esc returns without changing the prompt.

### 1.10 Video control

| Key | Behaviour |
|---|---|
| Alt-F7 | Zoom: toggle between maximum size and the previous size (or the configured size, or 96×43) |
| Alt-F8 | Step the **width** through a list (`/COLS` values or built-in steps) up to the maximum |
| Alt-F9 | Step the **height** through a list (`/ROWS` values or built-in steps) up to the maximum |
| Alt-F6 | Video colour (Quick table) / colour cycle in File Windows. TODO(verify) |

The initial size comes from config ("Number of characters wide / rows high", where `MAX` is allowed) or from
command-line switches, which take precedence. Legacy notes in the reference (16-bit DOS programs, bright
backgrounds causing blinking, Alt-Enter full screen) do not apply to PwrZTree.

**PwrZTree adaptation:** we do not own the terminal size, and **no Win32 console APIs** may be used. Treat
Alt-F7, Alt-F8, and Alt-F9 as *requests*: send the xterm VT sequence `CSI 8;rows;cols t`, which many terminals
ignore, and otherwise only change the *logical* layout, for example by using a sub-rectangle of the screen.
Detect resizes by polling `[Console]::WindowWidth/WindowHeight` between key reads, then re-flow. Draw on the
alternate screen buffer (`CSI ?1049h` / `CSI ?1049l`).

---

## 4. Consolidated key map (Quick Command Table, rewritten)

Legend: **TF** = acts on tagged files · **\*** = only when config has changed the default · **XT** = alternate
meaning in XTreePro-compatibility mode · **(W)** = reserved by Windows or the terminal · **FW** = File Window ·
**SFW** = Small File Window · **NTW** = new terminal window. A dash means the key is not assigned.

### 4.1 Letter keys

| Key | Dir Normal | Dir Ctrl | Dir Alt | File Normal | File Ctrl | File Alt |
|---|---|---|---|---|---|---|
| A | Available space | – | Attributes (branch/dir) | Attributes | Attributes TF | – |
| B | Branch FW | Branch FW, Tags-Only | – | – | Batch file from TF | Batch |
| C | Compare dirs | – | Compare branch | Copy | Copy TF | Copy TF with paths |
| D | Delete dir | – | – | Delete | Delete TF | – |
| E | Edit file | – | Edit (alt editor) | Edit | Edit TF | Edit (alt editor) |
| F | Filespec | Previous filespec | File display format | Filespec | Previous filespec | File display format |
| G | Global FW | Global FW, Tags-Only | Graft | – | – | Goto (jump to file's dir) |
| H | sHortcut (make .lnk) | – | Hide/unhide | sHortcut | sHortcut TF | Hide/unhide |
| I | Invert tags (or filespec, via Ctrl-I F) | same | Info | Invert tag / filespec | Invert tags / filespec | Info |
| J | – | – | – | JFC file compare | JFC compare 2 TF | JFC (alt) |
| K | – | – | KByte tree annotation | – | – | – |
| L | Log drive (\* switch) | Switch drive (\* log) | Log options | Log drive | Switch drive | Log options |
| M | Make dir | – | Mirror branch | Move | Move TF | Move TF with paths |
| N | New date | – | – | New date | New date TF | – |
| O | Oops! (undelete) | – | – | Open (shell assoc.) | Open TF | Open in NTW |
| P | Print | – | Prune branch | Print | Print TF | – |
| Q | Quit | Quit to shell | Quit and cd to current dir | Quit | Quit to shell | Quit and cd |
| R | Rename dir | – | Release options | Rename | Rename TF | Release options |
| S | Showall FW | Showall FW, Tags-Only | Sort criteria | – | Search TF (content) | Sort criteria |
| T | Tag all in dir | Tag all on disk | Tag by attribute | Tag file | Tag all in FW | Tag by attribute / up / down |
| U | Untag all in dir | Untag all on disk | Untag by attribute | Untag file | Untag all in FW | Untag by attribute / up / down |
| V | View | Volume label | View (alt viewer) | View | View TF | View (alt viewer) |
| W | – | – | Wash (wipe free space) | – | – | – |
| X | eXecute | – | eXecute in NTW | eXecute | – | eXecute in NTW |
| Y | ZAAP (delete branch) | – | – | ZAAP | ZAAP TF | – |
| Z | – | Load Zlist | Save/Load logged volumes | – | Load Zlist | Save/Load logged volumes |

### 4.2 Character and numeric keys

| Key | Dir Normal | Dir Ctrl | Dir Alt | File Normal | File Ctrl | File Alt |
|---|---|---|---|---|---|---|
| Shift-A…Z | Jump to name start (\* spell search) | – | – | same | – | – |
| 0…9 | Jump to name start (\* spell search) | – | – | same | – | – |
| `*` | Log whole branch | – | – | – | – | – |
| `+` / `=` | Log dir (XT: next drive) | – | – | (XT: next drive) | – | – |
| `-` / `_` | Release branch (XT: prev drive) | – | – | (XT: prev drive) | – | – |
| `<` / `,` | Previous logged drive | – | – | same | – | – |
| `>` / `.` | Next logged drive | – | – | same | – | – |
| `\|` | Prompted spell search | – | – | same | – | – |
| `/` / `?` | Extended statistics | – | – | same | – | – |
| `\` / `;` | Treespec | Previous treespec | Go to ordinal | Treespec | Previous treespec | Go to ordinal |
| `[` | Older bookmark | Delete bookmark | – | same | Delete bookmark | – |
| `]` | Newer bookmark | Clear bookmarks | – | same | Clear bookmarks | – |
| Alt-[ / Alt-] (in filespec) | insert ◄ / ► | | | | | |

### 4.3 Function keys

| Key | Dir Normal | Dir Ctrl | Dir Alt | File Normal | File Ctrl | File Alt |
|---|---|---|---|---|---|---|
| F1 | Help | – | About | Help | – | About |
| F2 | – | – | Format disk | – | – | Format disk |
| F3 | Refresh tree | – | Re-log tree | Refresh list | Toggle continuous refresh | Re-log files in list |
| Shift-F3 | Refresh directory | – | – | – | – | – |
| F4 | Cycle menu layer | – | – | Cycle menu layer | Tags-Only toggle | Compare Filter |
| F5 | Hide/show 2nd-level subdirs | – | – | Archive (create) | Archive TF | Open archive |
| Shift-F5 | – | – | – | – | – | Open archive |
| F6 | Hide/show 1st-level subdirs | – | Video colour | – | Merge tags to other side | Colour cycle |
| F7 | Autoview | Tag branch | Zoom | Autoview | Megaview | Zoom |
| F8 | Split/unsplit | Untag branch | Width step | Split/unsplit | Partial untag | Width step |
| Shift-F8 | Split options | – | – | Split options | – | – |
| F9 | Application menu | Invert branch tags | Height step | Application menu | – | Height step |
| F10 | – | – | Configuration | – | – | Configuration |
| Shift-F10 | Windows context menu | – | – | same | – | – |
| F11 | Bookmark list | – | – | same | – | – |
| F12 | Run macro | Record macro | Replay macro | same | same | same |

### 4.4 Cursor and editing keys

| Key | Dir Normal | Dir Ctrl | Dir Alt | File Normal | File Ctrl | File Alt |
|---|---|---|---|---|---|---|
| Enter | Open expanded FW (\* SFW) | Log dir / open FW Tags-Only | (W) | Back to tree (\* view file) | Tags-Only toggle | (W) |
| Esc | – | (W) | (W) | Back to tree | (W) | (W) |
| Shift-Esc | Clear spell search | (W) | (W) | same | (W) | (W) |
| Insert | – (XT: log dir) | Copy path to clipboard | – | – | Copy to clipboard | – |
| Delete | Delete dir (XT: release) | – | – | Delete file | Delete TF | – |
| Up | Up one | Scroll up (\* up one) | SFW larger | Up one | Scroll up (\* tag and up) | SFW larger (\* untag and up) |
| Down | Down one | Scroll down (\* down one) | SFW smaller | Down one | Scroll down (\* tag and down) | SFW smaller (\* untag and down) |
| Shift-Up / Down | Previous / next logged dir | – | – | – | – | – |
| Left | Parent | Close branch / go to parent | Older bookmark | Page up | – | Older bookmark / Autoview pane left |
| Right | Down | Open dir / go to child | Newer bookmark | Page down | – | Newer bookmark / Autoview pane right |
| Shift-Left / Right | Extension column left / right | – | – | same | – | – |
| Shift-Home | Extension column default | – | – | same | – | – |
| PgUp / PgDn | Page | Scroll page | – | Page | Scroll page | – |
| Shift-PgUp / PgDn | Previous / next unlogged dir | – | – | – | – | – |
| Home | First dir | First sibling | SFW default size | First file | – | SFW / Autoview default size |
| End | Last dir | Last sibling | – | Last file | – | – |
| Space | Down | – | (W) | Down (\* invert tag) | \* invert tag | (W) |
| Backspace | Parent | Release dir's files | – | Parent | – | – |
| Tab | Next sibling / switch side when split | Next sibling | (W) | Switch side | – | (W) |
| Shift-Tab | Previous sibling | – | (W) | – | – | (W) |
| Numpad-5 | Centre | – | – | same | – | – |
| Shift-Numpad-1..9 | Jump to 10–90 % | – | – | same | – | – |
| Shift-Numpad-minus | Hide/release this dir | – | – | – | – | – |
| Right-Alt + Ctrl | About | – | – | same | – | – |

TODO(verify): several Alt-letter rows (A in the tree, H, W) are given only names in the table. Their full
behaviour is in a separate part of the spec. **Alt-Up/Down in the File Window**: the reference says "SFW
larger/smaller". It is unclear what that does when the Small File Window is not visible.

---

## 5. PowerShell integration notes

Ideas for making PwrZTree a native part of pwsh rather than a copy that only happens to be written in PowerShell.

### 5.1 Tree over any PSProvider (core architecture)

The model is provider-agnostic. A node is
`{ PSDrive; PSPath; Name; IsContainer; FilesLogged; SubtreeState; Children; Leaves }`. Every provider call goes
through the generic cmdlets with `-LiteralPath`, so we never need provider-specific APIs:

* **Log one level:** `Get-ChildItem -LiteralPath $p -Force`. Split the result on `PSIsContainer`: containers go
  to the tree, and leaves go to the file list.
* **Drive list (`<`, `>`, `L`):** `Get-PSDrive` (all providers), grouped by provider in the picker.
* **Refresh:** re-enumerate. Use `FileSystemWatcher` for FileSystem (it works cross-platform in .NET). For other
  providers, re-enumerate on F3 or on Treespec entry.
* **Errors:** run with `-ErrorAction SilentlyContinue -ErrorVariable e` for each container. If
  `UnauthorizedAccessException` or `SecurityException` is in `$e`, show the "Access denied!" placeholder.

How items map onto the Directory Window and File Window, per provider:

| Provider | Tree (containers) | Leaf list ("files") | Columns ("size / attr / date") |
|---|---|---|---|
| FileSystem (Windows) | directories | files | Length · FileAttributes letters · LastWriteTime |
| FileSystem (Linux/macOS) | directories | files | Length · `UnixMode` + `User`/`Group` · LastWriteTime. Paths are case-sensitive. Hidden = dotfiles. |
| Registry | keys | **values** of the current key, from `Get-Item $key` → `.GetValueNames()` / `Get-ItemProperty`. The `(default)` value is listed first. | data length · value kind (`RegistryValueKind`) · data preview. A key's own children come from `Get-ChildItem`. Note that registry values are *not* returned by Get-ChildItem, so the File Window needs a provider adapter for them. |
| Env: | root only (flat) | each variable | value length · – · value preview. Case-sensitive on Unix. |
| Variable:, Function:, Alias: | root only (flat) | each item | Variable: type name, value preview. Function: CommandType, definition line count. Alias: Definition. |
| Cert: | store locations → stores | certificates | – · HasPrivateKey / EKU flags · NotAfter. Name = Subject or FriendlyName. Thumbprint is the stable key. |
| Third-party (SHiPS, AD:, SQLSERVER:, WSMan:) | `PSIsContainer` items | other items | Default display properties (from `Get-FormatData` or `DefaultDisplayPropertySet`) |

Implement this as a small **provider adapter** interface:
`GetChildren(container) → (containers, leaves)` and `Describe(item) → @{Size; Attr; Date; Ext}`. There is a
generic fallback adapter, and FileSystem, Registry, and Cert get specialised adapters.

Further rules:

* **Flat providers** (Env:, Variable:, Function:, Alias:) show a one-line tree (the root). The Small File Window
  is replaced by the leaf list right away, so pressing Enter is not needed.
* **Disk-wide modes:** Showall = all logged leaves on the PSDrive. Global = all logged leaves on *all* logged
  PSDrives, mixing providers. In Global mode, columns fall back to the generic adapter wherever providers differ.
* **Cycle safety:** FileSystem reparse points, junctions, and symlinks (`LinkType` / `Target`) get their own
  marker and are **not followed** by `*` (log branch) by default. Some third-party providers can have cycles too,
  so cap the recursion depth.
* **Paths:** show the drive-qualified provider path. Accept both separators on input, and render with the
  native one (`[IO.Path]::DirectorySeparatorChar` for FileSystem, `\` for other providers).
* **Write commands** (copy, move, rename, delete, new-date) go through `Copy-Item`, `Move-Item`, `Rename-Item`,
  `Remove-Item`, and `Set-ItemProperty`. Hide or disable each one where the provider lacks that capability
  (check `(Get-PSProvider).Capabilities`, and catch `PSNotSupportedException`).

### 5.2 Filespec ↔ PowerShell

* Write `ConvertFrom-ZFilespec` that parses the §1.4 grammar into an AST object
  (`[pscustomobject]@{ Label; Invert; Names=@(); Dates=@(); Sizes=@() }`).
* Compile the AST into a **scriptblock predicate** for `Where-Object`, and also into the fastest pushdown form
  available:
  * One positive simple name spec, and nothing else → `-Filter` (handled by the provider, so it is fast).
  * Several positive name specs → `-Include`. Negative specs → `-Exclude`. But ZTree's name/extension
    separation does not match Win32 wildcard behaviour exactly (`*` does not cross the dot, trailing `?` is
    optional), so **always re-check with our own matcher** and use pushdown only to narrow the candidates first.
  * Date and size specs → `LastWriteTime` / `Length` comparisons. `TODAY-n` → `(Get-Date).Date.AddDays(-n)`.
* Also offer an "expert" filespec prefix, for example `?{ $_.Length -gt 1MB -and $_.Extension -eq '.log' }`,
  where the rest of the line is a PowerShell predicate. Mark such a spec with a distinct label in the FILE box.
* Export `Test-ZFilespec -Spec '*.ps1,-*.Tests.ps1' -Path x` so other scripts can reuse the filter.
* Filespec history is PowerShell's history (decision: one history, invent nothing new; see 03 §3.6.2).

### 5.3 File window columns and sorting

* Define columns as `[ordered]@{ Header; Width; Expression }`, similar to `Format-Table` calculated properties.
  The four Alt-F formats are presets, and users can add their own (Owner, Company, VersionInfo, hash, and so on).
* On Windows FileSystem, show attributes from `[IO.FileAttributes]`, using letters for **R H S A C E L(reparse)
  O(offline)**. On Unix, show the `UnixMode` string. On other providers, use the adapter's `Attr` (see §5.1).
* Extension handling (§1.4.2, Shift-Left/Right) applies only to adapters that report a meaningful `Ext`. That means
  FileSystem; on other providers the extension column is suppressed.
* Sort with `Sort-Object` and an ordered array of properties, including the tie-breakers in §1.2.4. "Path first"
  just puts `DirectoryName` at the front. nuMber and Value sorts use a natural-sort comparer (a regex that pads
  digit runs). The Charset option becomes a `StringComparer` choice.
* KByte annotation: use `Measure-Object -Sum Length` per directory, cached while logging.

### 5.4 Tagging and the pipeline

* PwrZTree should be able to run as a **pipeline function**:
  `$files = Show-PwrZTree C:\src` returns the **tagged** items as real `FileSystemInfo` objects (or provider item
  objects) when the user quits with a "return tags" key (for example `Alt-Q` or a new key `Ctrl-Enter at quit`).
  `-PassThru` returns the current item if nothing is tagged.
* Accept items **from** the pipeline:
  `Get-ChildItem -Recurse *.log | Show-PwrZTree` opens a "Global-like" virtual File Window that contains exactly
  those items (a pseudo-disk named `Pipeline:`).
* Accept `-Filespec`, `-Path`, `-Mode Branch|Showall|Global`, and `-Split <path>` parameters to mirror the
  start-up options.
* A Zlist (Ctrl-Z) maps naturally to `Export-Clixml` / `Import-Clixml` of tagged paths, or to plain text with one path per line.

### 5.5 Statistics as objects

* `Get-PwrZTreeStatistics` (and the `?` window) return
  `[pscustomobject]@{ Scope; Total=@{Count;Bytes}; Matching=@{...}; Tagged=@{...}; DirectoriesLogged; ... }`.
* Each column of the Extended Statistics is a set of **optional fields**. A field that cannot be computed on the
  current provider or OS is omitted.
* Disk column, portable core: `Get-PSDrive` (Used, Free, Root, Provider) and `[IO.DriveInfo]` (DriveFormat,
  TotalSize, AvailableFreeSpace, VolumeLabel), which works on Windows, Linux, and macOS. Windows-only extras
  (cluster and sector size, NTFS compression gain, slack, ADS overhead, SUBST/UNC location) are
  **optional and omitted elsewhere**, and must not use Win32 console APIs. If we add them at all, they come from
  CIM (`Win32_Volume.BlockSize`), and only when `$IsWindows`. On Unix, block size could come from `stat -f`
  (TODO(verify) whether that is worth doing).
* Non-filesystem drives: the Disk column becomes **Provider** (name, capabilities, drive root, logged container and
  leaf counts).
* System column: `[Environment]::ProcessorCount`, `[Runtime.InteropServices.RuntimeInformation]::OSDescription`
  and `ProcessArchitecture`, plus `[GC]::GetGCMemoryInfo().TotalAvailableMemoryBytes` for RAM. CPU name and
  commit charge only where they are cheap to get (CIM on Windows, `/proc/cpuinfo` and `/proc/meminfo` on
  Linux, `sysctl` on macOS). Otherwise omit them.
* Display column: `[Console]::WindowWidth/WindowHeight`, list height, files per page, and name length. No screen
  resolution (a terminal cannot know it).
* Logon column: `[Environment]::MachineName`, `[Environment]::UserName`, and `[Environment]::UserDomainName`. Show
  workgroup or domain only on Windows.
* Provide a `-Watch` switch (the Ctrl-F3 equivalent) that emits a new object every second, so the output can be
  piped into a chart.

### 5.6 Navigation integrations

* **Treespec** should accept full PowerShell paths. That includes any drive (`HKCU:\Software`, `Env:\`,
  `Cert:\CurrentUser\My`), provider-qualified paths (`Registry::HKEY_CURRENT_USER\Software`), `~`, and
  `$env:TEMP`-style expansion. `%TEMP%` is also accepted on Windows. `Resolve-Path` wildcards work too. Typing
  a new drive name (`HKLM:`, `Env:`) switches drives, which replaces ZTW's "backspace over the drive letter".
  Live completion matches names case-insensitively, except on case-sensitive providers, where an exact-case match
  is preferred.
* The **F6 well-known list** is built portably from `[Environment]::GetFolderPath()` (where an entry is empty on
  this OS, it is omitted), `$HOME`, `$PROFILE`, `$PSHOME`, `[IO.Path]::GetTempPath()`, and the PSModulePath
  entries, plus provider roots (HKCU:, HKLM:, Env:, Cert:) on the platforms that have them. ZTW's legacy entries
  (NetHood, Cookies, Quick Launch, Temporary Internet Files) are dropped. 8.3 short names are Windows-only and
  are accepted only there.
* **Bookmarks:** seed them from `Get-Location -Stack` and offer to push them there. Quit-and-cd (Alt-Q) should
  call `Set-Location` in the *calling* session. That works because the tool runs in-process.
* `Alt-\` (go to ordinal) and an extra `:` command could take a provider path *or* a PowerShell expression that
  evaluates to an item.
* Spell search: use `-like` semantics for the prompted mode, so `*` and `?` behave as PowerShell users expect.

### 5.7 Execution and editing hooks

* `X` (eXecute) runs the command line in the **current runspace** by default, with `$_` bound to the current item
  and `$Tagged` bound to the tagged set. Alt-X runs it in a new `pwsh` window. Because this is a pipeline, the
  user could type `$Tagged | Rename-Item -NewName { $_.Name -replace 'old','new' }`.
* `E` uses `$env:VISUAL` / `$env:EDITOR`, and falls back to `code`, then `notepad` on Windows or `nano`/`vi` on
  Unix. `O` (Open) uses `Invoke-Item`, which uses the shell association on Windows and `xdg-open`/`open` on Unix.
  On non-filesystem providers, `E` edits the value (Registry value, Env variable) in an input line through
  `Set-ItemProperty` / `Set-Item`.
* Alt-X (new window) is platform-dependent: `Start-Process pwsh` opens a new console on Windows, but on Unix
  there is no portable way to open a new terminal window. There, fall back to a nested pwsh in the same terminal,
  run after leaving the alternate screen buffer.

### 5.8 Rendering and UX

* **Rendering uses VT sequences only.** Use no Win32 console APIs (no `SetConsoleCursorPosition`,
  `WriteConsoleOutput`, `SetWindowSize`, or `$Host.UI.RawUI.SetBufferContents`). Compose each frame as a string
  of cursor-addressing (`CSI row;col H`), SGR colour from `$PSStyle`, and box-drawing characters, and write it
  with a single `[Console]::Out.Write`. Keep a back buffer and diff it against the previous frame so only changed
  cells are redrawn, which avoids flicker over SSH. Use the alternate screen (`?1049h`) and hide the cursor
  (`?25l`) while running, and restore both on exit and on Ctrl-C.
* Use a theme file that maps ZTree colour roles (normal, Branch, Showall, Global, browse-inverted, FSSTATS,
  TAGSTATS) to `$PSStyle` colours. Honour `$PSStyle.OutputRendering` / `NO_COLOR`, falling back to plain
  text with reverse video for the highlight.
* Glyphs: box drawing and `♦ · ÷ ◄ ►` need a UTF-8 terminal. Set `[Console]::OutputEncoding = UTF8` and provide an
  ASCII fallback set (`+ - |`, `*` for tags, `[ ]` for character classes).
* **Input uses `[Console]::ReadKey($true)` only.** Map `ConsoleKeyInfo` (Key + Modifiers) to command identifiers.
  On Unix, .NET decodes the escape sequences, and modifier combinations on function keys are often lost or vary
  between terminals. Terminals never report a modifier pressed on its own, so the **F4 menu-layer cycle is
  essential** and must reach every Ctrl and Alt command. Also consider showing the Ctrl or Alt menu briefly after
  a held modifier plus key when the key is unassigned.
* Detect resizes by checking `[Console]::WindowWidth/Height` before each frame (there is no SIGWINCH hook), and use
  `[Console]::KeyAvailable` polling with a short wait so that resizes and watcher events get handled while idle.
* Many terminals intercept Alt-F7, Alt-F8, Alt-F9, Alt-Enter, Ctrl-Tab, Shift-F10, and Shift-Numpad keys (macOS
  keyboards have no numpad or Insert key). Provide configurable rebindings in a keymap JSON file (a *keymap* layer
  separate from command identifiers), with a portable default profile.
* Do long logging work (`*` on a root) in a background runspace or ThreadJob, with the spinner (R11) and a
  type-ahead queue, as ZTree does.
* Detect changes with `System.IO.FileSystemWatcher`, which supports the "Automatically refresh directories" option
  without polling.

---

## Appendix A: TODO(verify) index

1. Sort-label letters for each sort key, and what the second character shows when Path is off (§1.0.2).
2. ~~Ordinal-label format when there are tags (separator and padding) (§1.0.2).~~ Observed: `2 34/91`.
3. Literal mode words in the split `<Mode: spec>` label (§1.0.2).
4. Default Directory/Small-File height ratio, min/max heights, and the "Window sizing" methods (§1.0.4).
5. Width of the right column (FILE, DISK, and Statistics) (§1.0.4).
6. Alt-KByte bracket glyphs for each variant (§1.1.1).
7. Tree indent width, connector glyphs, and how names are truncated (§1.1.2).
8. The key that expands to N levels (1–9) (§1.1.4).
9. How the path is shown per row in Branch, Showall, and Global windows (§1.2.2).
10. Attribute-column letters and order, and the date, time, and size formats in File display modes (§1.2.3).
11. Exact behaviour of Left and Right in the tree (parent vs. first-level branch; next line vs. child) (§1.3.2).
12. Shift-PgDn: next *unlogged* vs. next *logged* (the manual's sections disagree) (§1.3.2).
13. What "Navigate to ordinal" (Alt-\\) does (§1.3.3).
14. Filespec date field order (M-D-Y or locale), and whether both `<=` and `=<` are accepted (§1.4.1).
15. How a label works in quoted specs (§1.4.1).
16. Whether size specs accept K/M suffixes (§1.4.1).
17. Negated character classes in `◄…►` (§1.4.2).
18. Range rule for rewritten negated specs, and for `<` before `>` (§1.4.3).
19. DISK box number format, and whether it shows capacity (§1.5).
20. Whether statistics are updated incrementally or recomputed in full (§1.6.1).
21. Which indicator glyph wins when Tags-Only and Compare Filter are both active (§1.7.3).
22. Default copy/move destination when the opposite side is in Branch, Showall, or Global mode (the reference text is cut off) (§1.8).
23. Alt-F6 meaning in the Directory vs. File Window (video colour vs. colour cycle) (§1.10).
24. Alt-Up/Down in the File Window when the Small File Window is not shown, and full meaning of the Alt-A, Alt-H, and Alt-W tree commands (§4.4).
25. (PwrZTree design) Whether size and date filespecs should exclude or ignore items that have no size or date on non-filesystem providers (§0.1).
26. (PwrZTree design) Whether to collect Unix block size and other disk extras for the Extended Statistics (§5.5).
