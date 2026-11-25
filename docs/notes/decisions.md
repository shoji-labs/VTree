# Decisions, scope and provider mapping

Design notes moved out of `CLAUDE.md` (2026-11-25): decisions, measurements and gotchas, with the user's words where they set a rule. Read before working in this area.

## Decisions

| Decision | Choice | Date |
|---|---|---|
| Implementation | **C# binary module** for pwsh 7 (one assembly, all platforms). Cmdlets, rendering, input and tree scanning in C#; configuration may be `.psd1`. | 2026-10-14 |
| History | Commands: PowerShell's history. PwrZTree's own prompts: ZTreeWin's lists in `ZTW.HST` format at `$PwrZTreeHistoryPath` (rule 5) | 2026-10-14, revised 2026-10-26 |
| Repository | **Private** GitHub repo `HomeOps/PwrZTree` | 2026-10-14 |
| Tag set | Global variable `$Tagged` (live PwrZTree collection) | 2026-10-14 |
| Interaction model | **Session mode** entered by hotkey, with the live pwsh prompt at the bottom; no `Show-`/`Start-` cmdlet | 2026-10-14 |
| v1 scope | Core browser (tree + item list on any PSDrive, navigation, filespec, tagging, copy/move/delete/rename, eXecute with pwsh completion, tagged items to the pipeline, ZTW look) **plus the viewer** (user, 2026-10-24: text and hex at any size, structured JSON/XML through `Convert-FromJson`/`Convert-FromXml`, databases through PwrSqlite). Compare, F9 menu, macros, mirror/graft come later. | 2026-10-14, viewer added 2026-10-24 |
| Archives | **Moved to 1.1** (user, 2026-10-24: "move archives to 1.1"): the provider module below ships after 1.0. | 2026-10-24 |
| Path to 1.0 | 1. session mode in the module (hotkey); 2. hide what does not work; 3. real copy/move/delete/rename/make dir with ZTW's prompts; 4. the viewer; 5. Linux over SSH and macOS; 6. Gallery publishing, tag 1.0. | 2026-10-24 |
| Priorities for 1.0 (user, 2026-10-24) | **The viewer first** ("this is important, do it"). File operations with ZTW's prompts are **low priority** ("low-priority in context"). **1.0 is tested on Windows only**: Linux and macOS (step 5) come after it. **Gallery publishing is delayed.** | 2026-10-24 |
| Platforms verified | **The user verified PwrZTree on macOS and Linux** (2026-10-28: "I have verified in Mac and Linux"), beyond the Windows of 1.0's plan. CI's runs on those platforms have not run since 2026-10-27 (Actions billing), so they are verified by hand, not by the suite. | 2026-10-28 |

### Archives (1.1)

Browsing an archive means treating it as a container in the tree, like a
directory. **Archives are a PowerShell provider** (a `NavigationCmdletProvider`
delivered as a plug-in module, see "Plug-ins"), which is the correct design: `$PWD` can then
point inside an archive like anywhere else (rule 4), and `Set-Location`,
`Get-ChildItem`, `Get-Content` and `Copy-Item` work on archive contents
from the plain prompt, with or without the UI. PwrZTree's UI uses the
provider like any other; it has no archive code of its own.

Open design points for the provider:
- **Addressing:** provider-qualified paths
  (`PwrZTree\Archive::C:\dl\tools.zip\bin`) work with no setup; optionally
  also auto-mounted drives per archive. Pick one before building.
- **Read/write:** v1 read-only plus copy-out; writing into archives
  (`Copy-Item` in, `Remove-Item`, `Rename-Item`) later.
- **Nesting:** an archive inside an archive should open the same way.
- It ships as its own module (e.g. `PwrZTree.Archive`), useful without
  PwrZTree.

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
