# Configuration, themes, help and plug-ins

Design notes moved out of `CLAUDE.md` (2026-11-25): decisions, measurements and gotchas, with the user's words where they set a rule. Read before working in this area.

## Configuration: levels of PowerShell files (design, 2026-10-26)

User: the rename language "belongs to the configuration section of the
app. This configuration is stored by levels, for example a file in the
install directory of the module, then another in the user profile
directory".

- **Levels, lowest first; a later level overrides an earlier one, entry by
  entry** (not file by file):

  | Level | Folder | Who writes it |
  |---|---|---|
  | Module | `<module>/Configuration/` | VTree: ZTW's behaviour, full fidelity. Never edited by the user (an update replaces it). |
  | AllUsers | `Split-Path $PROFILE.AllUsersAllHosts` + `/VTree/` | an administrator |
  | CurrentUser | `Split-Path $PROFILE.CurrentUserAllHosts` + `/VTree/` (`~\Documents\PowerShell\VTree`, `~/.config/powershell/VTree`) | the user. Next to their profile, so a profile repository (the user's MyPowerShell) versions and syncs it across machines. |
  | Session | `Enter-VTree -ConfigPath <folder>` | one session (ZTW's alternate configuration directory) |

- **One file per topic, the same name at every level**: `Rename.ps1` (the
  rename language, below), later `Options.psd1` (Alt-F10's options:
  rename protection, Tab case mode...), `Keys.psd1` (the keymap),
  `Theme.psd1`, `Menu.psd1`. **Data is `.psd1`** (`Import-PowerShellDataFile`:
  no code runs). **Logic is `.ps1`**, a script that returns its entries;
  it is the user's own code, as trusted as `$PROFILE`, run under the
  user's execution policy.
- **Merging is by entry name**: an entry with a name an earlier level has
  replaces it; a new name adds one; `@{ Name = 'X'; Remove = $true }`
  takes one away. So a user's file holds only what they change.
- **Nothing silently** (design rule): a file that fails to load (parse
  error, a throwing script, a blocked script) is skipped with its error in
  the status line and on F1's configuration page; the levels under it still
  apply. `Get-VTreeConfiguration` returns the effective entries, each with
  its `Level` and `Path`, so "where does this behaviour come from" has an
  answer.
- Files are read again when their `LastWriteTime` changes (checked when a
  command that uses the topic starts), so editing `Rename.ps1` needs no
  restart.
- **Built first: `Viewers.psd1` (2026-10-26, `ViewerConfiguration`).** User:
  "the integration with PwrSqlite needs to be via configuration", and the
  image viewer to come "needs to be a plugin model". Which viewer opens a
  file is data; no viewer, reader or module is named in code. The module's
  level is `src/VTree/Configuration/Viewers.psd1`, built next to the
  assembly (`lib/Configuration`). Levels: Module, AllUsers, CurrentUser
  (Session not yet: `-ConfigPath` is not built). An
  entry: `Name`, `Extensions`, `Requires` (commands that must exist, else
  skipped: PwrSqlite not installed means no database viewer), `Test` (with
  `$Path`; it runs on the UI thread, so it must be quick), `Module` (its
  plug-in), `Show` (`Tree`, `Grid`, `Drive`, `Image`), `Records` (with
  `$Path`), `Mount` (with `$Path`, `$Name`) or `Image` (see "Images in the
  viewer"), `ReadOnly` (nothing can be changed on the drive `Mount`
  makes: changes are refused before they are asked). Read again at every `V`. **A file is
  checked with the parser before `Import-PowerShellDataFile`**, which fails
  a file with code in it (`(Get-Date)`, or `$Path` in a double-quoted
  string) by a terminating error: only constants, arrays and hashtables
  pass; anything else is a problem in the status line, and that file is
  skipped.

## Themes (built 2026-10-26)

User: "move to themes and have xtreegold being a theme, the default, but
also other light and dark modes"; "use claude themes as inspiration"; "a
theme for the Window style MacOs/WindowsOs".

- **`Theme`** (Widgets) is the colours of everything, by role: Frame (frames,
  labels, menu words), Value, Folder, File, Bar, Tag, Error, Warning, Done,
  Running, Changed, Busy, Popup/PopupKey/PopupBar (history, the
  application menu, Browse), Menu/MenuDisabled, Border, Drag, title bars,
  taskbar, PaneTitle, Text, Heading, Hit, OtherHit, Cursor, Background; and
  `Chrome` (`WindowChrome.MacOS`: lights on the left, the title centred;
  `Windows`: the title on the left, `─ □ ×` on the right).
- **Every element has a `Theme`**, its own or its parent's (`Screen.Theme`
  for the session). Each widget's colours come from it unless set
  explicitly (`TreeView.Colors`, `PSItemListView.Colors`... fall back to
  `XColors.From(Theme)`; a tree in a popup uses `TreeView.ThemeColors =
  TreeViewColors.Popup`). Without a theme, the built-in `Theme.Ansi` is
  today's 16-colour scheme, so every widget test draws as before. A screen
  given a theme fills what no element covers with its Background.
- **Themes are data**: `Theme.psd1` at every configuration level
  (`ThemeConfiguration`, key `Themes`),
  merged by name. An entry: `Name`, `Description`, `Base` (an earlier
  theme), `Chrome`, `Roles` (role to a style). **A style is written as
  ZTW's `ZCOLORS.INI` writes colours** (`StyleText`): `'Bright Yellow on
  Blue'`, `'#FFFF55 on #0000AA bold'`, `Default` for the terminal's own.
- **Shipped** (module level): **XTreeGold** (the default: ZTW's default
  colours, which are XTreeGold's, in the VGA palette as RGB, so it looks
  the same in any terminal); **Dark** and **Light** (Claude Code's palette:
  an orange accent, lavender, its success, error and warning colours, each
  on a background of its own, near-black and white. They first used the
  terminal's own background, which made Light dark in a dark terminal;
  user: "the light theme still has a dark background"); **Dark/Light (colour-blind)** (blue for
  success, orange for failure, as Claude Code's daltonized themes);
  **Dark ANSI** (the built-in) and **Light ANSI** (only the 16 colours, so
  they follow the terminal's scheme).
- **Choosing:** `$VTreeTheme` (a name; default XTreeGold) and
  `$VTreeWindowStyle` (`MacOS`, `Windows`; overrides the theme's chrome),
  set in the profile. **Alt+F6** (ZTW's colour toggle) opens the picker:
  each theme is shown as the cursor reaches it (`ContextMenu.SelectionChanged`),
  Enter keeps it, Esc goes back; then the two window styles. A choice sets
  the variable globally for the session. A problem in a file is said in
  the status line, and the theme falls back.
- **The choice is kept** (user, 2026-10-28: "my theme selection is not
  saved"): Alt+F6 writes it to the current user's `Settings.psd1` (next to
  their profile, `UserSettings`; data only, `Theme` and `WindowStyle`), and
  a session starts with it: `$VTreeTheme` if set, else the setting, else
  XTreeGold. The status line says where it was kept, or that it lasts this
  session only (no profile folder, the file not writable).
- **Roles say Container and Item** (user, same day), not Folder and File; a
  theme file still written with the old names applies them under the new
  ones and says so (`Theme.RenamedRoles`). The indexer is `Role`, so it is
  not taken for the `Item` role.
- Screenshots: `docs/design/theme-xtreegold.png`, `docs/design/theme-dark-windows.png`.
- Not built: per-extension file colours (ZTW's filespec colour list),
  ZTW's Global (green) colour for Branch/Showall lists, a light-or-dark
  guess from the terminal's background (OSC 11).

## Help: F1 lists keys, Get-Help stays at the prompt (decided 2026-10-26)

**Superseded in part (user, 2026-10-26: "leave the F1 experience as is.
Get-Help is still a prompt experience").** F1 stays what it is: the keys
of the window in focus (`SessionMode.ShowHelp`: the controller's moving
keys, then every command within reach, from its bindings; see "Commands").
It does not open help topics or draw `Get-Help` in a window, and the design
below for a help window is not to be built. `Get-Help` is read at a
prompt (an eXecute console, or the user's own), as for any module. What remains
of the design below is the help content itself.

The earlier design, kept for the help content. User: "the F1 of the app
should be a fancy get-help page, same for other cmdlets".

- **VTree's help is PowerShell help.** Every exported cmdlet
  (`Enter-VTree`, `Convert-FromJson`, `Convert-FromXml`, `New-ItemName`,
  `Get-VTreeConfiguration`...) has full help, and each window and prompt
  has an `about_VTree_*` topic (`DirectoryWindow`, `FileWindow`,
  `Viewer`, `Rename`, `PSItemSpec`, `Configuration`, `Keys`). Written in
  Markdown under `docs/help/`, built to MAML and `about_*.help.txt`
  (Microsoft.PowerShell.PlatyPS) into the module, so `Get-Help Enter-VTree
  -Full` and `Get-Help about_VTree_Rename` work at a plain prompt too.
- **F1 shows the topic of where you are**, in a help window (full screen,
  as the viewer): the tree, the file list, the viewer, a rename or filespec
  prompt each open their topic. At an eXecute prompt F1 stays PSReadLine's
  (`ShowCommandHelp`, the user's binding).
- **Fancy means drawn from the help objects, not their text.** `Get-Help`
  returns objects (name, synopsis, syntax, parameters, examples, links);
  the window draws them: headings in the frame colours; the syntax and
  every example's code coloured as PSReadLine colours it (PowerShell's
  tokenizer and the user's `Get-PSReadLineOption` colours); parameters as
  a table (type, required, position, pipeline input, wildcards); related
  links that **navigate inside the window** (a cmdlet or about topic:
  Enter or a click opens it, Backspace goes back) and web addresses as
  OSC 8. The viewer's keys work (search, go to, wrap).
- **Any command's help opens there**, not only VTree's: a related link
  to `Rename-Item`, or the command under the cursor in a prompt.
- **Key tables come from the keymap**, never written by hand: the keymap
  is data and rebindable, so a fixed table would be wrong after a rebind.
  The about topics hold the prose; the window fills in the live keys
  (today's F1 lists hard-coded keys in `SessionMode`).
- `Get-Help` runs in the global space (it is a command), with the
  module's help folder there.

## Plug-ins

VTree is a small core plus plug-ins, and plug-ins are ordinary
PowerShell modules. The core knows no file formats; everything
format-specific arrives as a plug-in. Archives are the first one.

| Extension point | What a plug-in provides | Examples |
|---|---|---|
| **Providers** | A PSProvider. Nothing VTree-specific: importing the module makes its drives and provider paths browsable, because the UI works on any provider. | archives (zip, tar), later 7z/rar, cloud storage, SQLite |
| **Viewers** | A renderer for an item: given the item and a viewport (rows, columns, cell pixel size, terminal graphics capabilities), it returns what to draw. Chosen by extension, content type or provider. | text/hex (built in), images, SVG, Markdown, PDF pages |
| **Commands** | Extra keys or menu entries that act on the current or tagged items. | later |
| **Decorators** | Per-item and per-container state shown as badges, name colours and heavy paths (see "Status marks"), computed in the background and refreshed on change. | git (status letters and colours, branch and ahead/behind), later e.g. sync status of cloud folders |

Rules:
- **Plug-ins are configured statically** (user, 2026-10-27: "plug ins are
  configured statically via config files. Psm1 files"): a configuration
  entry names its plug-in (`Module`: a module's name, or the parts of its
  `.psm1`/`.psd1` path from the configuration file's folder, joined by
  `Path.Combine`; user: "use join path and don't hard code / or \"), and
  VTree imports it where the
  entry's PowerShell runs. Nothing is discovered: no module manifest is
  read for declarations (the earlier `PrivateData.VTree` level is gone).
  Providers need no registration at all.
- **Image viewers are the first** (see "Images in the viewer"): `Svg` and
  `Video` are modules of their own (`src/VTree/Configuration/Plugins/`,
  built to `lib/Configuration/Plugins/`), each a function that writes pictures for `$Path` at
  `$Width` x `$Height`, `$Fps` a second.
- Plug-ins are cross-platform pwsh 7 modules like the core, and degrade
  cleanly: a viewer that needs graphics falls back to text when the
  terminal cannot draw images.

### Terminal graphics (for image viewers)

Detect what the terminal supports instead of assuming one: **Sixel**
(Windows Terminal 1.22+, xterm, foot, WezTerm, ...; advertised in the
`CSI c` device-attributes reply), the **Kitty graphics protocol** (Kitty,
WezTerm, Ghostty) and **iTerm2 inline images** (iTerm2, WezTerm). No terminal
draws SVG directly, so an SVG viewer rasterises to a bitmap and sends it in
whichever protocol the terminal supports. Without graphics, fall back to a
character-cell rendering (half-block characters with 24-bit colour), then to
metadata only. Cross-platform with the .NET base library alone: `.zip`
(`System.IO.Compression`), `.tar`, `.tar.gz`/`.tgz` (`System.Formats.Tar` +
`GZipStream`). Formats the BCL cannot read (`.7z`, `.rar`, `.tar.xz`) need a
managed library such as SharpCompress (MIT); decide before adding a
dependency. Extracting a `.zip` goes through `Expand-Archive` so it behaves
exactly like the cmdlet; other formats use the same library that browses
them.
