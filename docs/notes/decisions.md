# Decisions, scope and provider mapping

Design notes moved out of `CLAUDE.md` (2026-11-25): decisions, measurements and gotchas, with the user's words where they set a rule. Read before working in this area.

## Decisions

| Decision | Choice | Date |
|---|---|---|
| Implementation | **C# binary module** for pwsh 7 (one assembly, all platforms). Cmdlets, rendering, input and tree scanning in C#; configuration may be `.psd1`. | 2026-10-14 |
| History | Commands: PowerShell's history. VTree's own prompts: ZTreeWin's lists in `ZTW.HST` format at `$VTreeHistoryPath` (rule 5) | 2026-10-14, revised 2026-10-26 |
| Repository | Public GitHub repo `shoji-labs/VTree` | 2026-10-14, revised 2026-12-14 |
| Tag set | Global variable `$Tagged` (live VTree collection) | 2026-10-14 |
| Interaction model | **Session mode** entered by hotkey, with the live pwsh prompt at the bottom; no `Show-`/`Start-` cmdlet | 2026-10-14 |
| v1 scope | Core browser (tree + item list on any PSDrive, navigation, filespec, tagging, copy/move/delete/rename, eXecute with pwsh completion, tagged items to the pipeline, ZTW look) **plus the viewer** (user, 2026-10-24: text and hex at any size, structured JSON/XML through `Convert-FromJson`/`Convert-FromXml`, databases through PwrSqlite). Compare, F9 menu, macros, mirror/graft come later. | 2026-10-14, viewer added 2026-10-24 |
| Archives | **Moved to 1.1** (user, 2026-10-24: "move archives to 1.1"): the provider module below ships after 1.0. | 2026-10-24 |
| Path to 1.0 | 1. session mode in the module (hotkey); 2. hide what does not work; 3. real copy/move/delete/rename/make dir with ZTW's prompts; 4. the viewer; 5. Linux over SSH and macOS; 6. Gallery publishing, tag 1.0. | 2026-10-24 |
| Priorities for 1.0 (user, 2026-10-24) | **The viewer first** ("this is important, do it"). File operations with ZTW's prompts are **low priority** ("low-priority in context"). **1.0 is tested on Windows only**: Linux and macOS (step 5) come after it. **Gallery publishing is delayed.** | 2026-10-24 |
| Platforms verified | **The user verified VTree on macOS and Linux** (2026-10-28: "I have verified in Mac and Linux"), beyond the Windows of 1.0's plan. CI's runs on those platforms have not run since 2026-10-27 (Actions billing), so they are verified by hand, not by the suite. | 2026-10-28 |

### Archives (1.1)

Browsing an archive means treating it as a container in the tree, like a
directory. **Archives are a PowerShell provider** (a `NavigationCmdletProvider`
delivered as a plug-in module, see "Plug-ins"), which is the correct design: `$PWD` can then
point inside an archive like anywhere else (rule 4), and `Set-Location`,
`Get-ChildItem`, `Get-Content` and `Copy-Item` work on archive contents
from the plain prompt, with or without the UI. VTree's UI uses the
provider like any other; it has no archive code of its own.

Resolved when PwrArchive shipped (2026-11-25),
mounted from `Viewers.psd1`'s `Archive` entry:
- **Addressing:** a mounted PSDrive per archive (`Mount-Archive` names it
  after the file); VTree works on any PSDrive, so the tree, `L` and
  eXecute all take it unchanged. Provider-qualified paths were not needed.
- **In the tree, not a viewer** (user, 2026-11-25, on the first version,
  which opened a viewer with the drive as its own tree: "the idea is not to
  open another viewer ... convert the archive into another root file as
  part of the current tree, and not to open an entire new root tree").
  The entry is `Show = 'Container'`: `V` mounts the file and
  `SessionMode.OpenInTreeAsync` grafts the drive's root under the file's
  own container, named after the file (`ProviderTreeSource.AddGraft`:
  the source adds it to that container's children, so re-reads keep it).
  Its node's path is the drive's (`gamma:\`), so reads, the item list and
  `$PWD` need nothing special; `$PWD` inside is the mounted drive's path,
  the only real location there. `TreeModel.RevealAsync` starts from the
  deepest node on the way when the path is not under the root, so a `cd`
  into the archive finds it. Only on demand: archives are not probed while
  the tree is read. `-` on the node takes it out of the tree; the drive
  stays mounted. It has no prompt decoration. **A database opens the same
  way** (user, same day: "this is the same for sqllite"): the `Sqlite`
  entry is `Container` too, its tables containers and their rows the item
  list's items. `Show = 'Drive'` (the mounted drive as a viewer's tree)
  remains for a user's own entries; nothing shipped uses it.
- **Read/write:** read-only, and copy-out is `Save-ArchiveMember` (or
  `Get-Content -AsByteStream | Set-Content -AsByteStream`) because the
  **engine itself refuses cross-provider `Copy-Item`** (the guard in
  `SessionStateContainer`, verified against source): not a provider
  limitation to fix. VTree's Copy does that reading and writing itself
  (item-operations.md, "Copy takes items out of another provider").
  Writing into archives stays a v2 design.
- **Engines:** the BCL's only (user decision): zip, tar, tar-over-gzip,
  bare gz; `.7z/.rar/.xz/.bz2` stay closed. Detection is by magic bytes.
- **Nesting:** an archive inside an archive is a follow-up (`Mount()` is
  `FileInfo`-gated); a bundle lists its members as plain entries.
- It ships as its own module, named **PwrArchive** (not `VTree.Archive`):
  the `Pwr<Domain>` convention, useful without VTree.

## Provider mapping notes

| Concept (ZTW) | FileSystem | Registry | Env / Variable / Function / Alias |
|---|---|---|---|
| Directory tree | directories | keys | flat: the drive root only |
| File list | files | **values** (properties of a key, via `Get-ItemProperty`) — not child items | the items themselves (`Name`, `Value`) |
| Size / date / attributes | `Length`, `LastWriteTime`, attributes or Unix mode | value kind and data | value length; no dates |

Plug-in providers follow the same shape. SQLite (a plug-in module): the
`.db` file and its tables/views are containers, rows are the items (keyed by
rowid or primary key), and the table's columns are the item list's columns,
so `Set-Location .\app.db\Customers` works and `$PWD` follows the UI there.
