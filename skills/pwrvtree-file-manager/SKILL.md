---
name: pwrvtree-file-manager
description: "Read when the user mentions VTree, vtree, xtree, ztw, Enter-VTree or the PwrVTree module; when renaming items by a mask (New-ItemName); when reading JSON, JSON Lines or XML as a stream of records (Convert-FromJson, Convert-FromXml); or when making a module's drive or file type open in VTree (Viewers.psd1). Covers that VTree is an interactive console mode an agent must not start, $Tagged as the bridge between the UI and the prompt, the three pipeline cmdlets an agent can use, how New-ItemName output binds to Rename-Item, viewer entries and their constants-only rule, and the install and build requirements. Not for changing VTree's own source: read the repository's CLAUDE.md for that."
---

# PwrVTree - VTree, the file manager inside the pwsh console

VTree is an XTreeGold / ZTreeWin-style file manager for every PowerShell drive:
the file system, the registry, `Env:`, certificates and any third-party
provider. It ships as the PwrVTree module and needs PowerShell 7.6 or later.

```powershell
Install-PSResource PwrVTree
```

A clone builds `lib/` on its first import (`build.ps1` runs as
`ScriptsToProcess`) and needs the .NET 10 SDK for that; a Gallery install
carries `lib/` already built.

## Entering is for people, not agents

`Enter-VTree [-Path <path>]` (aliases `vtree`, `xtree`, `ztw`) or the hotkey
(`Alt+z`, bound on import; set `$VTreeHotKey` before importing to choose
another chord, or `''` for none) switches the console into a full-screen
mode; `q` leaves it, and `$PWD` is wherever the cursor was. It returns
nothing, like `Enter-PSSession`.

**Never run it from an agent's shell.** It takes over the console and waits
for keys. When the user should look at something in VTree, give them the
command to type.

## `$Tagged` joins the UI and the prompt

Tags in the UI are the global `$Tagged`, and the prompt can set it too:

```powershell
$Tagged = Get-ChildItem *.log    # these show as tagged in VTree
$Tagged | Remove-Item -WhatIf    # acts on what was tagged in the UI
```

## Cmdlets an agent can use

All three are plain pipeline cmdlets; they need no console.

| Cmdlet | What it does |
|---|---|
| `Convert-FromJson` (`-InputObject`, `-Path`, `-LiteralPath`) | JSON as records: one object per array element or per JSON Lines line; `-NoEnumerate` keeps a top-level array whole; `-AsHashtable` as in `ConvertFrom-Json` |
| `Convert-FromXml` (`-InputObject`, `-Path`, `-LiteralPath`) | The root's child elements as `XmlElement` records (`$_.id` reads an attribute, `$_.t` a child); `-Element book` keeps only elements of that name |
| `New-ItemName [-Mask] <mask>` | Items in, one `RenamedItem` (`PSPath`, `Name`, `NewName`, `Expression`) out per item, ready for `Rename-Item` |

```powershell
Get-ChildItem *.jpg | New-ItemName '*<_>:001:.*' | Rename-Item -WhatIf
New-ItemName '*<_>:001:.*' -Translate    # the PowerShell a mask stands for
```

The mask language is ZTreeWin's (`*` the base name, `:001:` a counter);
`-Translate` prints its PowerShell equivalent, which is the quickest way to
check a mask. `RenamedItem.ToString()` is the item's path with wildcards
escaped, so it binds to `Rename-Item -Path`, and `NewName` binds by
property name: pipe it straight in, without `ForEach-Object`.

## Opening a module's files or drive in VTree

Which viewer opens a file is configuration, never code: `Viewers.psd1`, at
the module level (`lib/Configuration`), AllUsers and CurrentUser. An entry
names `Extensions` (wildcards allowed), `Requires` (commands that must
exist, else the entry is skipped), an optional quick `Test` with `$Path`,
`Show` (`Tree`, `Grid`, `Drive` or `Image`) and the matching
`Records`, `Mount` (with `$Path` and `$Name`) or `Image` script, plus
`ReadOnly` when the drive cannot be changed.

A module that exposes a PSDrive becomes browsable with a `Show = 'Drive'`
entry and no VTree code; PwrArchive and PwrSqlite work that way. The file
must hold only constants, arrays and hashtables: code such as `(Get-Date)`
or `$Path` inside a double-quoted string fails the parser check, and that
file is skipped with a message in the status line.

The YAML viewer needs the powershell-yaml module and is skipped when it is
missing.
