# Changelog

## [0.24.0](https://github.com/shoji-labs/VTree/compare/v0.23.0...v0.24.0) (2026-12-20)


### Features

* ship a Claude Code skill that teaches PwrVTree ([#20](https://github.com/shoji-labs/VTree/issues/20)) ([c384877](https://github.com/shoji-labs/VTree/commit/c38487783fc0ca664fd919fb4ff2bdd54e2073f2))


### Bug Fixes

* open each command's docs page from Get-Help -Online ([#25](https://github.com/shoji-labs/VTree/issues/25)) ([9104ad0](https://github.com/shoji-labs/VTree/commit/9104ad03e67d7cf394af215a7148a9a5294c6ab5))

## [0.23.0](https://github.com/shoji-labs/VTree/compare/v0.22.3...v0.23.0) (2026-12-18)


### Features

* pipe a drive or item to Enter-VTree to browse only that subtree ([#21](https://github.com/shoji-labs/VTree/issues/21)) ([f31da34](https://github.com/shoji-labs/VTree/commit/f31da34849924c939842f2efdbe9e2ef0bc94657))

## [0.22.3](https://github.com/shoji-labs/VTree/compare/v0.22.2...v0.22.3) (2026-12-17)


### Bug Fixes

* VTree on ShojiTty 0.16.0, with its menu, burst and input fixes ([2b99385](https://github.com/shoji-labs/VTree/commit/2b99385ad419d697b31a3a47e7fdedab4a0e995b))

## [0.22.2](https://github.com/shoji-labs/VTree/compare/v0.22.1...v0.22.2) (2026-12-17)


### Bug Fixes

* dir $Tagged lists the tagged items instead of failing ([#16](https://github.com/shoji-labs/VTree/issues/16)) ([c461004](https://github.com/shoji-labs/VTree/commit/c4610049fedabe3c4b5fd2e5c6e38e57f26cb2d8))

## [0.22.1](https://github.com/shoji-labs/VTree/compare/v0.22.0...v0.22.1) (2026-12-14)


### Bug Fixes

* the built module does not try to rebuild itself when it is kept inside another git repository ([#13](https://github.com/shoji-labs/VTree/issues/13)) ([042d5b6](https://github.com/shoji-labs/VTree/commit/042d5b6138e4fa47a74886a2622f9a7f7fd544d4))

## [0.22.0](https://github.com/shoji-labs/VTree/compare/v0.21.0...v0.22.0) (2026-12-14)


### Features

* copy takes items out of an archive, and a read-only drive refuses changes up front ([#11](https://github.com/shoji-labs/VTree/issues/11)) ([132ad84](https://github.com/shoji-labs/VTree/commit/132ad847804d3346f91f0b7e497885577b7d398c))

## [0.21.0](https://github.com/shoji-labs/VTree/compare/v0.20.0...v0.21.0) (2026-12-14)


### Features

* xtree enters VTree, as vtree and ztw do ([#8](https://github.com/shoji-labs/VTree/issues/8)) ([d76d925](https://github.com/shoji-labs/VTree/commit/d76d925e39bfa7d9835fc208f2c4d8bd8e336e6d))

## [0.20.0](https://github.com/shoji-labs/VTree/compare/v0.19.0...v0.20.0) (2026-12-14)


### Features

* PwrVTree installs from the PowerShell Gallery, already built ([#6](https://github.com/shoji-labs/VTree/issues/6)) ([155c191](https://github.com/shoji-labs/VTree/commit/155c191fc8ff330ef669a816100414f89b318ed5))

## [0.19.0](https://github.com/shoji-labs/VTree/compare/v0.18.0...v0.19.0) (2026-12-14)


### ⚠ BREAKING CHANGES

* the module is imported as PwrVTree, and its folder under a module path is PwrVTree.

### Features

* the PowerShell module is PwrVTree ([#4](https://github.com/shoji-labs/VTree/issues/4)) ([f76ec94](https://github.com/shoji-labs/VTree/commit/f76ec9435a8340f7c416c6a8a4dddcc5a6d2ecaf))

## [0.18.0](https://github.com/shoji-labs/VTree/compare/v0.17.0...v0.18.0) (2026-12-14)


### ⚠ BREAKING CHANGES

* the module is imported as VTree. Enter-ZTree is Enter-VTree, $PwrZTree* variables are $VTree*, PWRZTREE_* environment variables are VTREE_*, and a PwrZTree folder beside the profile or under the application data folder is read as VTree.

### Features

* PwrZTree is now VTree ([#1](https://github.com/shoji-labs/VTree/issues/1)) ([d1216b5](https://github.com/shoji-labs/VTree/commit/d1216b50a3e72deb5f71df3dd43c83c1d705894e))

## [0.17.0](https://github.com/shoji-labs/VTree/compare/v0.16.0...v0.17.0) (2026-12-12)


### Features

* show HEIC pictures, converted by sips on macOS or by ffmpeg ([#65](https://github.com/shoji-labs/VTree/issues/65)) ([b44b4a4](https://github.com/shoji-labs/VTree/commit/b44b4a45022e0d1a81c54009834924c5a59b5297))
* thumbnails in the file window, as Alt+F's fifth format ([#63](https://github.com/shoji-labs/VTree/issues/63)) ([48b8f87](https://github.com/shoji-labs/VTree/commit/48b8f877309d97d2d01d4114fed747b7f241bfd0))


### Bug Fixes

* build the configuration into lib/Configuration when the clone is behind a symbolic link ([#66](https://github.com/shoji-labs/VTree/issues/66)) ([d1afbc7](https://github.com/shoji-labs/VTree/commit/d1afbc76f3754859b7c96bb3c300e1fabe0d5ad4))
* delete and prune files that have hard links ([#61](https://github.com/shoji-labs/VTree/issues/61)) ([817cc25](https://github.com/shoji-labs/VTree/commit/817cc25ddeaa5a4f0e4b58e1f063db3a76d5080a))
* get the build green again after a new advisory and a failing HEIC test ([#68](https://github.com/shoji-labs/VTree/issues/68)) ([9637d71](https://github.com/shoji-labs/VTree/commit/9637d718a2615247238f4c7a94fc0e7cac7d09e9))
* keep the prompt's echo inside a console beside the tree on macOS and Linux ([#62](https://github.com/shoji-labs/VTree/issues/62)) ([04025ac](https://github.com/shoji-labs/VTree/commit/04025ac174c167c1a9e6888e17130d3fdeac319f))
* untag items once Delete or Prune has removed them ([#64](https://github.com/shoji-labs/VTree/issues/64)) ([812554a](https://github.com/shoji-labs/VTree/commit/812554a47ba9001687a3808001dd888ea243fcff))

## [0.16.0](https://github.com/shoji-labs/VTree/compare/v0.15.0...v0.16.0) (2026-11-25)


### Features

* open archives and databases in place, as containers of the current tree ([#59](https://github.com/shoji-labs/VTree/issues/59)) ([fc4f227](https://github.com/shoji-labs/VTree/commit/fc4f2279c574f0188ff32a465aebf5214b08268c))

## [0.15.0](https://github.com/shoji-labs/VTree/compare/v0.14.0...v0.15.0) (2026-11-25)


### Features

* open compressed containers as drives with PwrArchive ([#57](https://github.com/shoji-labs/VTree/issues/57)) ([41f1532](https://github.com/shoji-labs/VTree/commit/41f15322a3f01cf574420e5bd02b95cbd50e7259))

## [0.14.0](https://github.com/shoji-labs/VTree/compare/v0.13.0...v0.14.0) (2026-11-25)


### Features

* .nuspec and .resx open in the Structured view ([fc8095f](https://github.com/shoji-labs/VTree/commit/fc8095f6d80c6298183b06e60735b9a6e3895ffd))
* a job's percent is a progress bar at the start of the line ([7402ac7](https://github.com/shoji-labs/VTree/commit/7402ac7c41188ea5e86736658b7328c39fcffc40))
* a mouse drag chooses text and copies it, Ctrl or Alt for a rectangle ([fad1ba0](https://github.com/shoji-labs/VTree/commit/fad1ba0dbbe845d94c0adf500e822b5bd0a6e948))
* a program's title and progress show on its console window ([a42c0dd](https://github.com/shoji-labs/VTree/commit/a42c0dd20764bb621130130ad5bedf14c309411d))
* a reusable Application host, and PwrZTree's session mode on it ([99f82fe](https://github.com/shoji-labs/VTree/commit/99f82fe7861a83b0e8423c5ecd2780f4c4a95c08))
* a richer demo (Claude Code, vim, resizing), a Linux demo, Get-Job in consoles ([dcbe997](https://github.com/shoji-labs/VTree/commit/dcbe997035f48aeb21806062df614af0d00a8e87))
* a turning ring while a folder, a file or a picture is read ([d09d418](https://github.com/shoji-labs/VTree/commit/d09d4182179688593aa6f8c4ada3d8b6ecef4f37))
* add Convert-FromJson and Convert-FromXml, which stream ([#40](https://github.com/shoji-labs/VTree/issues/40)) ([480e7ac](https://github.com/shoji-labs/VTree/commit/480e7ac050c8598e8fdf7e2b4440a3cbeb9c6b65))
* add the viewer (V): any file, any size, any provider ([#42](https://github.com/shoji-labs/VTree/issues/42)) ([afb2e8a](https://github.com/shoji-labs/VTree/commit/afb2e8a988c1341a35d2081fb72e81beb440128c))
* Alt+G grafts a container, with everything in it, into another ([53af689](https://github.com/shoji-labs/VTree/commit/53af6892fd49db8b73559fe348bb679831ac2783))
* build the module on its first import ([cb11d7a](https://github.com/shoji-labs/VTree/commit/cb11d7a878ed730c4c960a2f18d552a260744335))
* C++ source colours (sources, headers, modules) ([899edcc](https://github.com/shoji-labs/VTree/commit/899edcc8a5695e44279be69a3e028614ec9f4e2c))
* commands with access keys (RoutedCommand), the menu and F1 made from them ([b4f343b](https://github.com/shoji-labs/VTree/commit/b4f343bbe8ed80d9270a116271549e52386afe5d))
* copy, move and rename items, with the cmdlets' own progress ([#49](https://github.com/shoji-labs/VTree/issues/49)) ([df0610e](https://github.com/shoji-labs/VTree/commit/df0610e8ff4298a90ea11fa1ef62ddf9c4b6c65c))
* Delete (D, Ctrl+D) and Prune (Alt+P), careful by design ([e9595f3](https://github.com/shoji-labs/VTree/commit/e9595f3780ead0ae89378760021274f8c968d889))
* E edits what the viewer shows, in its place, with the pane's keys on a command line ([4d69554](https://github.com/shoji-labs/VTree/commit/4d69554a964f275f117cf6270726c434c84e448b))
* enter PwrZTree from the prompt with a hotkey (session mode) ([#41](https://github.com/shoji-labs/VTree/issues/41)) ([109979d](https://github.com/shoji-labs/VTree/commit/109979d0315a1d77ca8366a0df9e9af7b8d3e57f))
* Enter-ZTree (alias ztw) enters PwrZTree from the prompt ([#44](https://github.com/shoji-labs/VTree/issues/44)) ([3dcd6ca](https://github.com/shoji-labs/VTree/commit/3dcd6ca82813500b36200c638467b15004969af8))
* eXecute on the process's own consoles: nothing escapes its pane ([4902455](https://github.com/shoji-labs/VTree/commit/4902455e4779a39b93d562a22760b683adcb4d74))
* F11 bookmarks and the F9 Application Menu ([4044f12](https://github.com/shoji-labs/VTree/commit/4044f1268eb315bb16bc29d3fe1b5d0f07e181ad))
* F2 Browse at Copy/Move's "to:" prompt ([c8df202](https://github.com/shoji-labs/VTree/commit/c8df202a324e6606e5cceee13aa8a503af176b98))
* F3 refresh, Shift-F3, Alt-F3 re-log; F5/F6 hide and show tree levels ([ec314f7](https://github.com/shoji-labs/VTree/commit/ec314f7d717e25f616b921aa22054c4a9e53d29d))
* filespec, sort, Branch/Showall/Global, tree tagging, jobs, help ([1c740f4](https://github.com/shoji-labs/VTree/commit/1c740f4cfa023cd9df1d73c8709e6f417ac1a6e1))
* follow the terminal window's size ([#46](https://github.com/shoji-labs/VTree/issues/46)) ([a164932](https://github.com/shoji-labs/VTree/commit/a16493284776c958a97afe421c6b98dd9b512839))
* give every logged drive its own eXecute consoles ([#39](https://github.com/shoji-labs/VTree/issues/39)) ([8e8325d](https://github.com/shoji-labs/VTree/commit/8e8325d1c060a03c1381dedcb43c0b83542bf67f))
* Make dir (M in the tree) and the tagged move (Alt+M) ([6981c8a](https://github.com/shoji-labs/VTree/commit/6981c8ac2a2dbbbb837264b9febe34b125ea1abf))
* Markdown opens as a document in the viewer ([8a59fe9](https://github.com/shoji-labs/VTree/commit/8a59fe9208f0fab5740b3b36292fb4447d116493))
* measure and arrange layout; the console's place follows the window's shape ([6c1ac73](https://github.com/shoji-labs/VTree/commit/6c1ac73c2f27ff7a8c40747d933186f9e6846eaa))
* MIDL source colours (.idl, .odl, .acf) ([4464a9e](https://github.com/shoji-labs/VTree/commit/4464a9e36f56481f62f7206686b8ad8afb56bdcd))
* MSBuild files open in the Structured view, as XML ([f6a7b5f](https://github.com/shoji-labs/VTree/commit/f6a7b5f64fb18749ae2dca1d9ef087f4c8819f82))
* New date (N) and Attributes (A), on Windows and Linux ([1a4cd68](https://github.com/shoji-labs/VTree/commit/1a4cd68458d7774eebdc196f7875438ad2de9e63))
* O opens the picture with its program from the image viewer ([ba2c54e](https://github.com/shoji-labs/VTree/commit/ba2c54edf61c1e9b3891e0fe89ec9d595dcd4c32))
* one line between windows, joined at corners; O opens the item ([#48](https://github.com/shoji-labs/VTree/issues/48)) ([7e822e7](https://github.com/shoji-labs/VTree/commit/7e822e78f102ff3e9b5289ef3eeed292824e17bd))
* one write to the real console per frame; the takeover is the only way on Windows ([b02415e](https://github.com/shoji-labs/VTree/commit/b02415e986a6f336e0c837b51ad7668073cd98b2))
* P puts the tagged items on the clipboard, to paste in Explorer or Finder ([bbc0156](https://github.com/shoji-labs/VTree/commit/bbc015601946ac8795129de0518f84999f286710))
* PaneSession in the framework, and a chrome of the app's choice around a hosted app ([1781625](https://github.com/shoji-labs/VTree/commit/17816253b1528c84efecd8218b77b198d0fb19d2))
* pictures in the terminal, the thumbnail and full screen ([1d42728](https://github.com/shoji-labs/VTree/commit/1d427288b51842d9bde1c0d51b2130f1d5b9f68a))
* progress bars on console title bars and on the tree's busy folders ([71d2fe1](https://github.com/shoji-labs/VTree/commit/71d2fe1ad5969bcef02f8fbfefef28165c24b0ce))
* **pty:** take over the console: the process lives on pseudo consoles of its own ([66ecb6a](https://github.com/shoji-labs/VTree/commit/66ecb6a79a91d005be4f33af9754efeb6e3ae808))
* Quit asks first, as ZTW does ([5f1380f](https://github.com/shoji-labs/VTree/commit/5f1380f5d83a27f4f052cde670d829a51d1f0eca))
* rename with ZTreeWin's language and PowerShell; ZTW.HST history lists ([c5b8b16](https://github.com/shoji-labs/VTree/commit/c5b8b169d0af99fe0fd3d7bc1bdaf898cfeb6878))
* run eXecute commands in a console runspace, never on the UI thread ([#38](https://github.com/shoji-labs/VTree/issues/38)) ([6456bcf](https://github.com/shoji-labs/VTree/commit/6456bcfd80d1502badb89d7b9632d777a97bc6f6))
* source colours in the viewer, from TextMate grammars (ShojiTty.Syntax) ([d197186](https://github.com/shoji-labs/VTree/commit/d197186580eccb330bef16b7d4368ba957972fcd))
* Text in the tree and grid views, and line numbers in the text viewer ([38b5b09](https://github.com/shoji-labs/VTree/commit/38b5b09b06afb9175e8bc02f63a841bfd84d4267))
* the demo zooms on what matters ([9c53293](https://github.com/shoji-labs/VTree/commit/9c53293810863db253856922e1b52b88afb3d296))
* the image viewer says on its status line what Open did ([b1fe23d](https://github.com/shoji-labs/VTree/commit/b1fe23d30ed95830ab76d1342a0281c1534d399a))
* the process's own consoles are the default ([6339068](https://github.com/shoji-labs/VTree/commit/6339068e01e32b6e754b6acfd47715ecb4a90767))
* the README demo GIF, recorded by a script, and type-ahead in menus ([dd2820f](https://github.com/shoji-labs/VTree/commit/dd2820f7f1a1c836db2dfe1cf07f1313c85b6931))
* the status line turns the ring while what it says is read ([1ff49ad](https://github.com/shoji-labs/VTree/commit/1ff49ad45661f755ee57119d20a0f1c3f32cab31))
* the viewer shows JSON, XML and databases as trees, CSV as a grid ([097f74d](https://github.com/shoji-labs/VTree/commit/097f74d31d440cfa0045802b9e148b442cfcd000))
* the wheel zooms at the pointer and a drag moves the picture ([c5c5038](https://github.com/shoji-labs/VTree/commit/c5c5038856c681d6f35fe9766feb42434fcea5b5))
* themes, XTreeGold's look the default, with dark, light and Windows title bars ([8bbb541](https://github.com/shoji-labs/VTree/commit/8bbb541510b14b70d165f27db6f14fb457080fa3))
* view JSON, XML and CSV as records, and open databases ([#43](https://github.com/shoji-labs/VTree/issues/43)) ([40112ef](https://github.com/shoji-labs/VTree/commit/40112efa026c3bdff43c43d5b05dcbe395217c0e))
* which viewer opens a file is configuration (Viewers.psd1, plug-ins) ([ee676b2](https://github.com/shoji-labs/VTree/commit/ee676b2b3c4652d4bc91b12e70eaa7ee800fe866))
* WinUI-style Grid for the tiles; the viewer no longer covers a console ([2503b29](https://github.com/shoji-labs/VTree/commit/2503b2907731894566ba040ee0991f2ef8fd709b))
* YAML opens in the Structured view, through powershell-yaml ([01ef1ca](https://github.com/shoji-labs/VTree/commit/01ef1ca9de10a20d2e08881f7c27bb1da2060f76))
* zoom and move around a picture with + - and the arrows ([4796931](https://github.com/shoji-labs/VTree/commit/4796931d307cfdb4a19481cf40225064014d6e3f))
* ZTreeWin's history window, with marks, filters, sorts and Tab lists ([b3a8419](https://github.com/shoji-labs/VTree/commit/b3a84197e2ccd7857fa3aee29c99cbdaff384020))


### Bug Fixes

* a failed build on import says why ([33c2cd9](https://github.com/shoji-labs/VTree/commit/33c2cd9a14e2b1bc582d00009ed974c794e8ecd5))
* a picture no longer scrolls a console's rows ([828e5df](https://github.com/shoji-labs/VTree/commit/828e5dfeb079583ee42d4913ccd62169ee3960e6))
* a restored console redraws itself; exit closes the console ([a7d54ab](https://github.com/shoji-labs/VTree/commit/a7d54abc9f93a84bf93d01e6d1830a00e39b3433))
* a viewer's search prompt no longer ends PwrZTree before PSReadLine has read a line ([5330fba](https://github.com/shoji-labs/VTree/commit/5330fbaad9597c1bb1f89a4bb39ce92c37f438ea))
* Browse switches to any drive, and keeps its keys to itself ([e76bd7a](https://github.com/shoji-labs/VTree/commit/e76bd7a1cbdeb0d5d3943378e4824a45fca75826))
* bugs seen in the demo: Unix modes, the command bar, Details, the Info panel ([7a7f694](https://github.com/shoji-labs/VTree/commit/7a7f694d4966af8f735c6a5e2689a2bb44b184f9))
* **build:** declare TextMateSharp directly (ztw import build CS0246) ([#54](https://github.com/shoji-labs/VTree/issues/54)) ([203a87a](https://github.com/shoji-labs/VTree/commit/203a87a5184483df11744c9b3aade5be6567ba14))
* **build:** take the Six Labors license from the repository's root ([eac6af3](https://github.com/shoji-labs/VTree/commit/eac6af35d522264d948f96e95f37a84740637d9d))
* cls, drags during the prompt, title bar borders, window focus ([#36](https://github.com/shoji-labs/VTree/issues/36)) ([48818b7](https://github.com/shoji-labs/VTree/commit/48818b78ebaa465dfdc857311eb9207799343d80))
* decode pictures with SkiaSharp, which needs no license key ([8e31c5f](https://github.com/shoji-labs/VTree/commit/8e31c5fefcdb6741ff4c24f149d0afbc29f541d9))
* E hands ef the file as the system names it ([67263d4](https://github.com/shoji-labs/VTree/commit/67263d45bdcb5dfd198a417be4a6ad7aa2cd7884))
* enter at / on Linux and macOS, and find a user-mode .NET ([1cdf8b3](https://github.com/shoji-labs/VTree/commit/1cdf8b3245035b7eea650d3d8173a3ad6add3204))
* every remaining item and file read the audit found runs off the UI thread ([978931e](https://github.com/shoji-labs/VTree/commit/978931e73374ac67fdf2dfa2ad7123344dd0b75b))
* eXecute and the Info panel work on Linux; scripts run in their own scope ([b833948](https://github.com/shoji-labs/VTree/commit/b833948f6724399cf9c8649c69d00a14ccdf314e))
* file links are file:/// and the full path ([#45](https://github.com/shoji-labs/VTree/issues/45)) ([911da4e](https://github.com/shoji-labs/VTree/commit/911da4e11b763a5e9a25151e797322628b008344))
* folder prompts (oh-my-posh) render off the UI thread ([0af5e93](https://github.com/shoji-labs/VTree/commit/0af5e931532854c4bd04d00a8b42b9c7b38bd845))
* idle lights take the bar's text colour, so they show on light themes ([6246c76](https://github.com/shoji-labs/VTree/commit/6246c769c7bf5a33e9b8f005c27d762131103423))
* Info names the / drive apart from its description ([0c407b8](https://github.com/shoji-labs/VTree/commit/0c407b806ab67f0fba2ceb6d08249efcadc2e7e6))
* keep the theme chosen, L takes a drive letter, Alt+F from the tree ([99e416d](https://github.com/shoji-labs/VTree/commit/99e416dae2c889d464ce011055ab155dd8b92c74))
* Light themes are white in any terminal, Dark ones near-black ([94caae9](https://github.com/shoji-labs/VTree/commit/94caae9a8a812539f008fd8258a70bc3eabaf032))
* only a logged folder lists its items, and only the active drive's ([e7266fb](https://github.com/shoji-labs/VTree/commit/e7266fbb6042b205f49188330c64754425cee171))
* Quit in ZTW's pattern, a right border, border drags in a full-screen demo ([51bee87](https://github.com/shoji-labs/VTree/commit/51bee87f11fd503e8a62fa3b350fb5e86f40e8c9))
* read a container a viewport at a time, with PowerShell's names ([d95cc08](https://github.com/shoji-labs/VTree/commit/d95cc08c8a32db3da34ae16934e8668e4af5b373))
* reads run in a small pool, and the prompts' history file is read and written off the UI thread ([d5a7ee2](https://github.com/shoji-labs/VTree/commit/d5a7ee24793a1e9a75e727e7addeeef83c023e00))
* Shift+letter (and a digit) goes to the next name starting with it ([1f17386](https://github.com/shoji-labs/VTree/commit/1f1738685145dcdd4178254e56cfd5536517e2f3))
* **TerminalQueries:** stop the query timeout timer when the answer wins ([#53](https://github.com/shoji-labs/VTree/issues/53)) ([5798069](https://github.com/shoji-labs/VTree/commit/5798069fbb2230d4f5925414a0cc73e3aac0b0d6))
* the editor starts in the file's real folder ([a8de9b0](https://github.com/shoji-labs/VTree/commit/a8de9b05bc5841b6735c76edfd8a6591b64e9c6e))
* the Info panel and choosing a viewer read items off the UI thread ([9e86209](https://github.com/shoji-labs/VTree/commit/9e86209262fa0acd7f44e3c347941f5787fdd419))
* the mouse works while the eXecute prompt is open ([#35](https://github.com/shoji-labs/VTree/issues/35)) ([3d7d6ba](https://github.com/shoji-labs/VTree/commit/3d7d6ba95e3cec6d0dcb440c2cb4768b69b26f50))
* the pane proxy reads malformed sequences as a terminal does ([d47f385](https://github.com/shoji-labs/VTree/commit/d47f3851badf573444184c24c643015576d8d74e))
* the picture is the viewer's default, not an option of its own ([1763495](https://github.com/shoji-labs/VTree/commit/1763495d684379cb00d69a373e022ec9c79dd6bb))
* the repaint after a picture leaves sends the cells, not the pictures again ([716d025](https://github.com/shoji-labs/VTree/commit/716d0253bf265cf68d414d203c51333ca26f1e0e))
* the ring of a folder being read sits just before its name ([601c786](https://github.com/shoji-labs/VTree/commit/601c7867d1f9e962816ef14fda2ba5ad2bc4e730))
* the root of / is a root on Linux and macOS; test, never catch ([ecd373e](https://github.com/shoji-labs/VTree/commit/ecd373e69ad09066678a774b96667be17b7461ea))
* the sort label on the border above the item list ([fee7eda](https://github.com/shoji-labs/VTree/commit/fee7eda85ceca7ad347bb9f62f1866955039f397))
* the text view's way back to the tree or grid is called Structured ([81824db](https://github.com/shoji-labs/VTree/commit/81824db2fcdaf274de8acbe558394c895f8121ac))
* the text viewer's line numbers and source colours are kept for the next session ([77e7236](https://github.com/shoji-labs/VTree/commit/77e7236267eea8bbf6a111c66b6dd4724a3471c0))
* the viewer's modes are always there under a picture ([21fc7dd](https://github.com/shoji-labs/VTree/commit/21fc7dda3443ee751ac61d1882a8cd52cd9fa07e))
* the viewer's status line shows the line number without separators ([6dc6322](https://github.com/shoji-labs/VTree/commit/6dc6322f4164656664bbf5cd3fb662f10d445771))
* the wheel reaches console panes; the command bar collapses away from the tree ([a9a5b93](https://github.com/shoji-labs/VTree/commit/a9a5b932de5d31533ef82f1eaf248e586f027cc2))
* zoom and move over the picture, not over the border around it ([013284e](https://github.com/shoji-labs/VTree/commit/013284edab192eb781b38d441992488f82dbae04))
* ZTW's Quit and Alt-Quit, every working command on the menu, Details at the right ([7a2ac78](https://github.com/shoji-labs/VTree/commit/7a2ac781baef2c2b89cf1c8039ae23a255eb005e))
* ZTW's statistics and totals, an extension column, wide sizes ([bf768e4](https://github.com/shoji-labs/VTree/commit/bf768e42cbf8ecf3e150310991baa1721ed8b6cd))


### Performance Improvements

* move over a zoomed picture without reading the file again ([4ab06fe](https://github.com/shoji-labs/VTree/commit/4ab06fef6de84a1bca970641d6b7ecbede256263))

## [0.13.0](https://github.com/HomeOps/PwrZTree/compare/v0.12.0...v0.13.0) (2026-10-17)


### Features

* windows and a taskbar, macOS style ([#33](https://github.com/HomeOps/PwrZTree/issues/33)) ([cbc6fc6](https://github.com/HomeOps/PwrZTree/commit/cbc6fc6a3232084402f42ed405779378adf95827))

## [0.12.0](https://github.com/HomeOps/PwrZTree/compare/v0.11.0...v0.12.0) (2026-10-16)


### Features

* E edits with ef, and the editor runs in a terminal pane ([#30](https://github.com/HomeOps/PwrZTree/issues/30)) ([01905dc](https://github.com/HomeOps/PwrZTree/commit/01905dcbada57aceb3dd0c4646682a1b69b99b09))
* eXecute is a console in a terminal pane; programs run inside it ([#32](https://github.com/HomeOps/PwrZTree/issues/32)) ([978bd49](https://github.com/HomeOps/PwrZTree/commit/978bd4987cb788788c8a6f2148db978283b1858d))

## [0.11.0](https://github.com/HomeOps/PwrZTree/compare/v0.10.0...v0.11.0) (2026-10-16)


### Features

* terminal pane proof of concept: PwrZTree.Pty and ViewportProxy ([#27](https://github.com/HomeOps/PwrZTree/issues/27)) ([bb8a96d](https://github.com/HomeOps/PwrZTree/commit/bb8a96d6abd915ed0b83a3f0b03b95ba888e8cd6))

## [0.10.0](https://github.com/HomeOps/PwrZTree/compare/v0.9.0...v0.10.0) (2026-10-16)


### Features

* Space tags or untags the current file ([#25](https://github.com/HomeOps/PwrZTree/issues/25)) ([4c9e9a1](https://github.com/HomeOps/PwrZTree/commit/4c9e9a1922d44b0416589acaeefb510efb8b34b4))

## [0.9.0](https://github.com/HomeOps/PwrZTree/compare/v0.8.0...v0.9.0) (2026-10-16)


### Features

* tag files into $Tagged, a live PowerShell variable ([#23](https://github.com/HomeOps/PwrZTree/issues/23)) ([ba7c678](https://github.com/HomeOps/PwrZTree/commit/ba7c678193bc9a67a54dd8cf7c695b026507a213))

## [0.8.0](https://github.com/HomeOps/PwrZTree/compare/v0.7.0...v0.8.0) (2026-10-16)


### Features

* file window with ZTreeWin's display formats ([#21](https://github.com/HomeOps/PwrZTree/issues/21)) ([ce057ce](https://github.com/HomeOps/PwrZTree/commit/ce057ce512c2accebb900bffc8b161c69c394877))

## [0.7.0](https://github.com/HomeOps/PwrZTree/compare/v0.6.0...v0.7.0) (2026-10-16)


### Features

* ZTreeWin's screen and an information panel from PowerShell's list views ([#19](https://github.com/HomeOps/PwrZTree/issues/19)) ([0d6e8e0](https://github.com/HomeOps/PwrZTree/commit/0d6e8e0cc0ea7ae4eca9807ee9ec2b27d148b881))

## [0.6.0](https://github.com/HomeOps/PwrZTree/compare/v0.5.0...v0.6.0) (2026-10-16)


### Features

* decorate folders with what their prompt adds ([#17](https://github.com/HomeOps/PwrZTree/issues/17)) ([1045f46](https://github.com/HomeOps/PwrZTree/commit/1045f4618fc3342684ea2747d462271dd0822911))

## [0.5.0](https://github.com/HomeOps/PwrZTree/compare/v0.4.0...v0.5.0) (2026-10-16)


### Features

* tree marks, context menu, info panel and a live demo ([#15](https://github.com/HomeOps/PwrZTree/issues/15)) ([e03c84f](https://github.com/HomeOps/PwrZTree/commit/e03c84f17aea69fe55c19d5b263cf8a4953b669b))

## [0.4.0](https://github.com/HomeOps/PwrZTree/compare/v0.3.0...v0.4.0) (2026-10-16)


### Features

* run operations as thread jobs and keep the tree live while they run ([#13](https://github.com/HomeOps/PwrZTree/issues/13)) ([918f401](https://github.com/HomeOps/PwrZTree/commit/918f401246ada8431df5f8360a8e5938e21328d7))

## [0.3.0](https://github.com/HomeOps/PwrZTree/compare/v0.2.0...v0.3.0) (2026-10-16)


### Features

* add the PwrZTree module with provider-backed tree and PWD sync ([#7](https://github.com/HomeOps/PwrZTree/issues/7)) ([f305488](https://github.com/HomeOps/PwrZTree/commit/f30548815bea5c84af26ab8035ca9e5dc438cd46))

## [0.2.0](https://github.com/HomeOps/PwrZTree/compare/v0.1.0...v0.2.0) (2026-10-15)


### Features

* **widgets:** add element tree, input routing and the TreeView ([#5](https://github.com/HomeOps/PwrZTree/issues/5)) ([f529b14](https://github.com/HomeOps/PwrZTree/commit/f529b143024bed662d7ca2a8e8209a040989625a))

## 0.1.0 (2026-10-15)


### Features

* add the PwrZTree.Terminal transactional output library ([#1](https://github.com/HomeOps/PwrZTree/issues/1)) ([c0cdd83](https://github.com/HomeOps/PwrZTree/commit/c0cdd837f564fda8a054706bb3ca0ac1696a14dd))
