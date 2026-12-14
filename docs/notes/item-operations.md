# The file window and item operations

Design notes moved out of `CLAUDE.md` (2026-11-25): decisions, measurements and gotchas, with the user's words where they set a rule. Read before working in this area.

## The file window (built 2026-10-16)

ZTW's display modes were observed in the running program and are in the
spec (§1.2.3, "Observed"): Alt-F cycles Name (multi-column, 18-cell name +
extension), Name+size+attributes (multi-column, 23-cell name, 13-cell size
with separators, attributes), Details (one column, + date and time
`2026-09-26  6:00:00 pm`) and Long name (`name.ext`). Multi-column lists
fill **column by column**; Left/Right move a whole column. Also F7
Autoview (list narrows, the file's contents beside it: where thumbnails
will go) and Ctrl-F7 Megaview (one summary line per file), not built yet.

**Thumbnails, a fifth format (built 2026-12-06).** User: "when we are using
the file view and change the view alt+F we now need to support image
thumbnail to quickly view all pictures as thumbnails so I can quickly tag
pictures." Alt+F after Long name; not ZTW's, so it is last in the cycle and
only there when the view has `Thumbnails` (the session always sets it).
- **Tiles row by row** (the other multi-column formats fill column by
  column): a tile is 17 cells wide (the gutter, 16 of picture) and 8 rows of
  picture over the name, 160 by 160 pixels in a 10×20 cell. Left/Right move
  a tile, Up/Down a row (`MoveRow`; from the row before the last, Down goes
  to the last item), the wheel and paging by rows of tiles. A window lower
  than a tile keeps the name row and gives the picture the rest; the file
  window shows one row of tiles until it is made taller.
- **Tagging is the list's own** (T, U, I, Space, then the next tile). A
  picture cannot be tinted, so a tagged tile has the tag mark on every row
  of its gutter and its name in the tag colour; the cursor is the gutter and
  the name in the bar's colours.
- **A tile without a picture says why**: "reading…", "no picture" (a viewer
  took it and made none; the reason goes to the status line), or the item's
  extension when nothing shows it as pictures (other providers' items too).
- The pictures come through `IPSItemThumbnails` (the view has no
  PowerShell): asked for each frame, for the tiles on screen only, at the
  size drawn. See `docs/notes/viewer.md`, "Thumbnails".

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
  node); releasing it (`-`) clears the list. The folder VTree starts in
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
  prefix: neither reaches VTree there.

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
- **Copy takes items out of another provider** (an archive): `Copy-Item`
  refuses a source and a destination on different providers, so
  `Operations`' copy script reads such an item's bytes through its
  provider (`Get-Content -AsByteStream -Raw`) and writes a file, a
  container as a folder with everything below it, with the item's
  `LastWriteTime`. The destination must be the file system. An item is
  read whole into memory (a content reader gives no stream). A provider
  without `-AsByteStream` (`Env:`, the registry) has no bytes: the item is
  reported and the others are still copied.
- **A read-only drive refuses changes before anything is asked**
  (`ReadOnlyDrives`): a viewer entry with `ReadOnly = $true` (the shipped
  `Archive`) marks its provider, and Rename, Move, Delete, Prune, Make,
  Graft, New date, Attributes and a Copy or Move *to* it stop at the
  status line ("Delete: Tools: is read-only (PwrArchive); Copy takes
  items out of it"). The provider's own error came only after the
  prompts and the job.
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
    use `-Recurse`, and `-Confirm:$false` only because VTree's prompts
    are the confirmation.
  - **Deleted items leave `$Tagged`** (user, 2026-12-06: "when $Tagged
    elements are removed from disk using the Delete command, they don't
    remove from the $tagged collection"; before, they stayed until
    untagged). The job collects the `PSPath` of each item it removed (it
    has the item already) and calls `TagSet.Untag` once in a `finally`,
    so a stopped job untags what it did remove: no extra read of the drive
    and one `Changed`, since the delete must not get slower for it. Prune
    does the same.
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
  `ConvertTo-WordCaps` is VTree's (ZTW's Word Caps is not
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
  - `src/VTree/Configuration/Rename.ps1` is the module's level: the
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
  this "is a VTree specific history"; the history spec is §3.6.2). The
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
- Documentation: an `about_VTree_Rename` help topic, from §3.3 and the
  effective operators' `Description` and `Examples` (a user's operator is
  documented by its own entry), read with `Get-Help` at a prompt (below).
