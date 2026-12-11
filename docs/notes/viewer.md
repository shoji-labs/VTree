# The viewer

Design notes moved out of `CLAUDE.md` (2026-11-25): decisions, measurements and gotchas, with the user's words where they set a rule. Read before working in this area.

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
- Not built: the Kitty and iTerm2 protocols, a thumbnail cache on disk and the
  operating systems' caches, EXIF previews, ffplay to play with sound.
- **HEIC (built 2026-12-06; user: "why we cannot preview .heic images?",
  "But SkiaSharp is supported in macOS?").** SkiaSharp runs on macOS, but
  its 2.88 build has no HEIC decoder there: measured on a file `sips`
  made, `SKCodec.Create` and `SKImage.FromEncodedData` both gave
  nothing, and `PictureDecoder` said "Not an image SkiaSharp can read".
  So a converter stands in front (`PwrZTree.Heic.psm1`,
  `Get-ZTreeHeicPicture`): a PNG no bigger than the size asked, read back
  as bytes, the temporary file removed. Two entries in `Viewers.psd1`, by
  `Requires` and without a `Test`: `Heic` (`sips`, macOS's own, reads a
  phone's tiled pictures) first, then `HeicFfmpeg` (`ffmpeg`, which needs
  7.0 or later for tiled pictures). A converter's own output is kept from
  the pipeline: a path printed there would be taken for a picture. A
  machine with neither shows HEIC as any file without a viewer.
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

**In the file list (built 2026-12-06):** `ThumbnailFeed` feeds the item
list's thumbnails format (`docs/notes/item-operations.md`, "Thumbnails, a
fifth format").
- **What makes a picture is the viewer**, as for the Info panel: the file's
  `Show = 'Image'` viewer runs through `ImageFrames` at the tile's size
  and its first picture is the thumbnail (the viewer is stopped there: a
  video is one frame, not played). So SVG and video files have thumbnails
  too, and a user's own viewer gets them for free.
- **Only the tiles on screen**, at most 4 files at once (each read has a
  runspace of its own, opened off the UI thread); a file that scrolled away
  before its picture came is given up and read again when shown again.
- **Kept in memory** once made, by path, length, last write, size and
  background (256 pictures, the longest unseen dropped first), so scrolling
  back and tagging redraw nothing: the renderer tells a picture by
  reference and sends it once in its place.
- **The viewer is chosen once an extension** when it has no `Test`
  (choosing reads `Viewers.psd1` at every level); a changed
  `Viewers.psd1` is seen by the next session.
- Still not built from the order above: a cache on disk, the operating
  systems' caches, EXIF previews. Every thumbnail is a scaled or full decode.
- Not yet seen in a real terminal: tests draw it into a `Surface`, and
  the feed's run real viewers on real PNG files.
