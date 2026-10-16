<#
.SYNOPSIS
    Interactive demo of the live tree: operations as thread jobs, the tree
    following them, and the marks showing what they do.

.DESCRIPTION
    Builds a throwaway sandbox (never your data), then hosts the module the
    way session mode will: this pwsh's pipeline thread is the UI thread, the
    tree reads through PowerShell providers in the global space, and every
    operation is a real Start-ThreadJob job in this session's Get-Job.

    The panel on the right is laid out like ZTW's statistics panel; the
    current folder is shown through PowerShell's own list view for its type
    (what Format-List shows). Every file and folder (tree names, the path,
    Parent, Root...) is a terminal hyperlink (OSC 8) that the terminal opens.

    Keys:
      arrows, Home/End, PgUp/PgDn, + * -   move, log, log branch, release
      double-click / click on + or ·       expand or collapse
      right click / Shift+F10              context menu (tree commands + c s d)
      c   Copy-Item the cursor's folder into dst (fast: real Copy-Item -Recurse)
      s   slow copy of the cursor's folder into dst (item by item, with
          Write-Progress, so the busy marks and percent are visible)
      d   Remove-Item the cursor's folder (only inside the sandbox)
      j   show the jobs of this session in the status line
      x   eXecute: your real pwsh prompt (PSReadLine, your prompt function,
          history, Tab) in the lower part of the screen, starting in the
          cursor's folder; commands run in this session, and programs
          (cmd.exe, vim.exe) get the console. A cd moves the tree. Esc on an
          empty line, or exit, goes back to the tree.
      Enter     the expanded file window (the folder's items); Enter or Esc: back
      Alt+F     file display format: name, name+size, details, long name
      t / u     tag / untag: in the file window the current file (then down),
                in the tree every file of the folder (then the next folder)
      Space     flip the tag the same way (tree: tags the folder's files
                unless all are tagged, then untags them)
      i         file window: flip the current file's tag
      Ctrl+T / Ctrl+U   file window: tag / untag every file listed
      e         file window: edit the file with `ef` (your Edit-File), in this
                session; the program it starts (vim) runs in a terminal pane
                over the file window. While it runs, F12 is the pane's prefix:
                F12 Esc leave (F12 again goes back), F12 m minimise,
                F12 z maximise, F12 f full screen (the whole terminal, no
                frame), F12 k kill, F12 F12 sends F12.

    Tags are the global variable $Tagged, shared with this session: after
    quitting, $Tagged still holds them (the sandbox is gone by then).
      q / Esc   quit (the sandbox is deleted)

    Folders are decorated by your own prompt (oh-my-posh, Starship,
    posh-git...): a folder whose prompt differs from its parent's (in the
    sandbox, the git repositories src\alpha and src\beta) shows the
    difference next to its name. So run it with your profile.

    Build first (dotnet build), then run it in a child pwsh so the
    libraries are not left loaded:
      pwsh -File tools\Show-LiveTree.ps1
#>
[CmdletBinding()]
param(
    [string]$Bin = (Join-Path $PSScriptRoot '..\src\PwrZTree\bin\Debug\net10.0'),
    [string]$Sandbox = (Join-Path ([IO.Path]::GetTempPath()) 'PwrZTree.LiveDemo'),
    # Start with the cursor on this folder (relative to the sandbox), e.g. src\alpha.
    [string]$Select = '',
    # Start in the expanded file window (for screenshots).
    [switch]$Expand,
    # Tag these files of the selected folder at the start (wildcards, e.g. *.md).
    [string[]]$Tag = @(),
    # Open the eXecute prompt at the start (for screenshots).
    [switch]$Execute
)

Write-Verbose "Creating the sandbox at '$Sandbox'."
if (Test-Path $Sandbox) { Remove-Item $Sandbox -Recurse -Force }
foreach ($project in 'alpha', 'beta', 'gamma') {
    foreach ($part in 'docs', 'src', 'tests') {
        $dir = New-Item -ItemType Directory -Force (Join-Path $Sandbox "src\$project\$part")
        1..6 | ForEach-Object { Set-Content -Path (Join-Path $dir "file$_.txt") -Value ("x" * 1000) }
    }
}
New-Item -ItemType Directory (Join-Path $Sandbox 'dst') | Out-Null
# Files of every kind for the file window.
$alpha = Join-Path $Sandbox 'src\alpha'
foreach ($name in 'README.md', 'build.ps1', 'settings.json', 'notes.log', 'LICENSE', '.gitignore', 'app.config', 'a-rather-long-file-name-for-the-columns.txt') {
    Set-Content -Path (Join-Path $alpha $name) -Value ("line`n" * (Get-Random -Minimum 5 -Maximum 400))
}

# Two repositories, so the prompt has something to show: alpha with changes, beta clean.
if (Get-Command git -CommandType Application -ErrorAction SilentlyContinue) {
    foreach ($repo in @{ Path = 'src\alpha'; Branch = 'main'; Dirty = $true }, @{ Path = 'src\beta'; Branch = 'feature/live'; Dirty = $false }) {
        $dir = Join-Path $Sandbox $repo.Path
        Write-Verbose "git init '$dir' on $($repo.Branch)."
        git -C $dir init -q -b $repo.Branch
        git -C $dir add -A
        git -C $dir -c user.name=demo -c user.email=demo@example.invalid commit -q -m initial
        if ($repo.Dirty) {
            Add-Content (Join-Path $dir 'src\file1.txt') 'changed'
            Set-Content (Join-Path $dir 'notes.txt') 'new'
        }
    }
}
else {
    Write-Warning 'git is not on PATH: the sandbox has no repositories, so prompts will not differ between folders.'
}

$shadow = Join-Path ([IO.Path]::GetTempPath()) ("PwrZTree.LiveDemo-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $shadow | Out-Null
Copy-Item (Join-Path $Bin 'PwrZTree*.dll') $shadow
$dlls = 'PwrZTree.Terminal.dll', 'PwrZTree.Widgets.dll', 'PwrZTree.Pty.dll', 'PwrZTree.dll' | ForEach-Object { Join-Path $shadow $_ }
Add-Type -Path $dlls

$references = $dlls + @([psobject].Assembly.Location, 'System.Runtime', 'System.Linq', 'System.Collections',
    'System.Collections.Concurrent', 'System.Threading', 'System.Console', 'System.Linq.Expressions')
Add-Type -ReferencedAssemblies $references -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Linq;
using System.Management.Automation;
using System.Threading;
using System.Threading.Tasks;
using PwrZTree;
using PwrZTree.Terminal;
using PwrZTree.Widgets;

public static class LiveTreeDemo
{
    // A real Copy-Item per item, slowed down so the demo can be watched.
    private const string SlowCopyScript = """
        param($Source, $Destination)
        $target = Join-Path $Destination (Split-Path $Source -Leaf)
        $items = @(Get-ChildItem -LiteralPath $Source -Recurse)
        Copy-Item -LiteralPath $Source -Destination $target -PassThru
        $i = 0
        foreach ($item in $items) {
            $relative = $item.FullName.Substring($Source.Length).TrimStart('\', '/')
            Copy-Item -LiteralPath $item.FullName -Destination (Join-Path $target $relative) -PassThru
            $i++
            Write-Progress -Activity 'Slow copy' -PercentComplete ($i * 100 / $items.Count)
            Start-Sleep -Milliseconds 60
        }
        """;

    public static void Run(SessionState session, string sandbox, string select, bool expand, string[] tag, bool execute)
    {
        using var term = Terminal.ForConsole();
        var ui = new UiThread();
        // $Tagged: the tags, a live variable of this session; a change made
        // anywhere (the prompt, a script, another thread) redraws.
        var tags = TagSet.Install(session, out var tagWarning);
        tags.Changed += (s, e) => ui.Post(() => { });
        var size = term.Size;
        var screen = new Screen(size.Height, size.Width, ui);
        using var space = new ProviderSpace();
        var source = new ProviderTreeSource(session, space);
        var model = new TreeModel(source, source.ItemFor(sandbox));
        // ZTW's screen: the header line; the tree window's frame (its left
        // side is the scroll bar) and the statistics panel sharing one side;
        // the command menu in the last three lines.
        const int panelWidth = 22; // ZTW's: 20 cells inside the frame
        const int menuRows = 3;
        var frameHeight = size.Height - 1 - menuRows;
        var frameWidth = size.Width - panelWidth + 1;
        var innerWidth = frameWidth - 2;
        // The tree above, the small file window below it (ZTW's default), sharing a divider.
        var fileRows = Math.Max(3, (frameHeight - 3) * 2 / 5);
        var divider = frameHeight - fileRows - 1;   // frame-relative row of the divider
        var header = screen.Add(new HeaderLine { Bounds = new Rect(0, 0, 1, size.Width) });
        var frame = screen.Add(new WindowFrame { Bounds = new Rect(1, 0, divider + 1, frameWidth) });
        var fileFrame = screen.Add(new WindowFrame { JoinedAbove = true, Bounds = new Rect(1 + divider, 0, frameHeight - divider, frameWidth) });
        var panel = screen.Add(new InfoPanel { Joined = true, LeftJoins = [divider], Bounds = new Rect(1, size.Width - panelWidth, frameHeight, panelWidth) });

        var menu = screen.Add(new CommandMenu { Bounds = new Rect(size.Height - menuRows, 0, menuRows, size.Width) });
        var sections = new InfoSections(session);
        var view = screen.Add(new TreeView(model) { Bounds = new Rect(2, 1, divider - 1, innerWidth) });
        var controller = new TreeController(view);
        controller.Keymap.Remove(new KeyInput(KeyCode.Character, ' ')); // Space tags here, not ZTW's Down

        // The file window: the cursor folder's items, read through the provider.
        using var files = new FileListModel(new ProviderFileSource(session, space)) { Tags = tags };
        var fileView = screen.Add(new FileListView(files) { ShowCursor = false, Bounds = new Rect(2 + divider, 1, fileRows - 1, innerWidth) });
        var fileController = new FileListController(fileView);
        fileView.Links = entry => ItemInfo.LinkFor(entry.Data);
        files.Changed += (s, e) => { foreach (var entry in files.Entries) { sections.Invalidate(entry.Path); } };
        var expanded = false;

        // Enter on a folder: the expanded file window (ZTW Normal); Enter or Esc: back to the tree.
        void Expand(bool on)
        {
            expanded = on;
            frame.IsVisible = view.IsVisible = !on;
            fileFrame.JoinedAbove = !on;
            fileFrame.Bounds = on ? new Rect(1, 0, frameHeight, frameWidth) : new Rect(1 + divider, 0, frameHeight - divider, frameWidth);
            fileView.Bounds = on ? new Rect(2, 1, frameHeight - 2, innerWidth) : new Rect(2 + divider, 1, fileRows - 1, innerWidth);
            panel.LeftJoins = on ? [] : [divider];
            fileView.ShowCursor = on;
            screen.Focus.Focus(on ? fileView : view);
        }

        controller.Activated += (s, e) => Expand(true);
        fileController.Activated += (s, e) => Expand(false);
        view.CursorMoved += (s, e) => _ = files.LoadAsync(view.Cursor.Item.Path);
        using var live = new LiveTree(model, ui);
        var jobs = new ThreadJobs(space);
        var operations = new Operations(session, jobs, live);
        screen.Focus.Focus(view);

        var status = tagWarning ?? "";

        // Folder decorations from the user's prompt: rendered one per idle
        // frame on this (the pipeline) thread, re-rendered when a job changes
        // a folder.
        var prompts = new FolderPrompts(session);
        prompts.Failed += (s, e) => status = $"prompt failed in {e.Path}: {e.Error.Message}";
        view.Decorations = prompts.DecorationFor;
        // Every file and folder is a link the terminal opens (file://).
        view.Links = node => ItemInfo.LinkFor(node.Item.Data);
        live.Refreshed += (s, e) =>
        {
            foreach (var node in e.Nodes)
            {
                prompts.Invalidate(node);
                sections.Invalidate(node);
                if (node == view.Cursor)
                {
                    _ = files.LoadAsync(node.Item.Path); // a job changed the folder shown
                }
            }
        };

        // Synchronized output, so a frame (and a decoration's overflow and
        // its repair) shows only when complete.
        try
        {
            var caps = term.DetectCapabilitiesAsync(TimeSpan.FromMilliseconds(500)).GetAwaiter().GetResult();
            if (!caps.SynchronizedOutput)
            {
                status = "this terminal has no synchronized output: frames may tear · " + status;
            }
        }
        catch (Exception ex) when (ex is TimeoutException or InvalidOperationException)
        {
            status = "terminal did not answer its capability queries · " + status;
        }
        var dst = System.IO.Path.Combine(sandbox, "dst");
        view.CursorMoved += (s, e) => live.Seen(view.Cursor);

        async void Start(Func<Task<Job>> start, string what)
        {
            try
            {
                var job = await start();
                status = $"started job {job.Id}: {what}";
            }
            catch (Exception ex)
            {
                status = "failed: " + ex.Message;
            }
        }

        // Right click / Shift+F10: the tree's own commands, then the operations.
        controller.ContextRequested += (s, e) =>
        {
            var path = e.Node.Item.Path;
            var inside = path.StartsWith(sandbox + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            var items = controller.MenuFor(e.Node).ToList();
            items.Add(MenuItem.Separator);
            items.Add(new("Copy to dst", () => Start(() => operations.CopyAsync([path], dst), $"Copy-Item {path} → dst")) { Key = 'c', IsEnabled = inside });
            items.Add(new("Slow copy to dst", () => SlowCopy(path)) { Key = 's', IsEnabled = inside });
            items.Add(new("Delete", () => Start(() => operations.RemoveAsync([path]), $"Remove-Item {path}")) { Key = 'd', IsEnabled = inside });
            new ContextMenu(items).Show(screen, e.Row, e.Column);
        };

        void SlowCopy(string path) => Start(async () =>
        {
            var job = await jobs.StartAsync("Slow copy", SlowCopyScript, [path, dst], []);
            ThreadJobs.Register(session, job);
            var target = session.InvokeProvider.Item.Get(dst).Single().Properties["PSPath"].Value as string;
            live.Follow(job, [target!]);
            return job;
        }, $"slow copy {path} → dst");

        screen.Navigate += (s, e) =>
        {
            if (e.Action == NavigationAction.Back)
            {
                if (expanded) { Expand(false); } else { ui.Exit(); }
                e.Handled = true;
            }
        };
        screen.KeyPressed += (s, e) =>
        {
            if (e.Key.Key != KeyCode.Character || (e.Key.Modifiers & (KeyModifiers.Control | KeyModifiers.Alt)) != 0)
            {
                return;
            }

            var path = view.Cursor.Item.Path;
            var inside = path.StartsWith(sandbox + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            switch (e.Key.Character)
            {
                case 'q':
                    ui.Exit();
                    break;
                case 'c':
                    Start(() => operations.CopyAsync([path], dst), $"Copy-Item {path} → dst");
                    break;
                case 's':
                    SlowCopy(path);
                    break;
                case 'd' when inside:
                    Start(() => operations.RemoveAsync([path]), $"Remove-Item {path}");
                    break;
                case 'd':
                    status = "delete works only inside the sandbox";
                    break;
                case 't' or 'u' or ' ':
                    // ZTW: the folder's files, then the next folder, so the key can be held down the tree.
                    // Space flips: tags them unless all are tagged already.
                    if (files.State == FileListState.Loaded && files.Container == path)
                    {
                        var tag = e.Key.Character == ' ' ? files.TaggedCount < files.Entries.Count : e.Key.Character == 't';
                        files.SetTagged(files.Entries, tag);
                        view.MoveBy(1);
                    }
                    else
                    {
                        status = "the folder's files are still being read";
                    }
                    break;
                case 'j':
                    status = string.Join("  ", session.InvokeCommand.InvokeScript("Get-Job")
                        .Select(j => j.BaseObject).OfType<Job>()
                        .Select(j => $"[{j.Id}] {j.Name}: {j.JobStateInfo.State}"));
                    break;
                default:
                    return;
            }

            e.Handled = true;
        };

        var surface = new Surface(size.Height, size.Width);
        var renderer = new SurfaceRenderer(term);
        using var alt = term.UseAlternateScreen();
        // Session scopes the prompt gives back while it runs (closed LIFO, reopened after).
        var hidden = term.HideCursor();
        var mouse = term.EnableMouse();

        // E: edit with `ef`, run in this session as typed at the prompt. The
        // program it starts (vim) runs in a terminal pane over the file
        // window: a NativeCommandRoute sends it onto the pane's pseudo
        // console, and the UI keeps running until it exits.
        PaneSession editing = null;   // the pane E runs ef's editor in
        PaneSession executing = null; // the output pane of x
        var maximised = false;
        // F12 from anywhere: back to the pane that runs something (restored if minimised).
        Action backToPane = null;
        Rect PaneBounds(TerminalPane pane) =>
            pane.IsFullScreen ? new Rect(0, 0, size.Height, size.Width)
            : pane.IsMinimised ? new Rect(frameHeight, 0, 1, frameWidth)
            : maximised ? new Rect(1, 0, frameHeight, size.Width)
            : expanded ? new Rect(1, 0, frameHeight, frameWidth)
            : new Rect(1 + divider, 0, frameHeight - divider, frameWidth);

        void Edit(FileEntry entry)
        {
            if (editing is not null)
            {
                status = "an editor is already running: F12 goes back to it";
                return;
            }

            var pane = screen.Add(new TerminalPane { ZIndex = 10, Title = "ef " + entry.Name });
            pane.Bounds = PaneBounds(pane);
            var paneController = new TerminalPaneController(pane);
            using var paneSession = new PaneSession(term, ui, paneController);
            editing = paneSession;
            backToPane = () =>
            {
                if (pane.IsMinimised)
                {
                    pane.IsMinimised = false;
                    pane.Bounds = PaneBounds(pane);
                    paneSession.Relayout();
                }

                screen.Focus.Focus(pane);
            };
            paneController.PrefixChanged += (s, e) => status = paneController.IsPrefixPending ? "F12: Esc leave · m minimise · z maximise · f full screen · k kill · F12 send F12" : "";
            paneController.Command += (s, e) =>
            {
                switch (e.Command)
                {
                    case PaneCommand.Leave:
                        screen.Focus.Focus(expanded ? fileView : view);
                        break;
                    case PaneCommand.Minimise:
                        pane.IsMinimised = !pane.IsMinimised;
                        pane.Bounds = PaneBounds(pane);
                        paneSession.Relayout();
                        screen.Focus.Focus(pane.IsMinimised ? (expanded ? fileView : view) : pane);
                        break;
                    case PaneCommand.Maximise:
                        maximised = !maximised;
                        pane.IsMinimised = false;
                        pane.Bounds = PaneBounds(pane);
                        paneSession.Relayout();
                        break;
                    case PaneCommand.FullScreen:
                        pane.IsFullScreen = !pane.IsFullScreen;
                        pane.IsMinimised = false;
                        pane.ZIndex = pane.IsFullScreen ? 1000 : 10; // above the header and menu too
                        pane.Bounds = PaneBounds(pane);
                        paneSession.Relayout();
                        break;
                    case PaneCommand.Kill:
                        paneSession.Kill();
                        break;
                }
            };
            screen.Focus.Focus(pane);
            paneSession.Clear(); // a fresh pane: nothing of the file window under it
            try
            {
                var directory = session.Path.CurrentFileSystemLocation.ProviderPath;
                var exitCode = 0;
                using var route = NativeCommandRoute.Into(session, (program, arguments) => exitCode = paneSession.Run(program, arguments, directory));
                session.InvokeCommand.InvokeScript(session, ScriptBlock.Create("param($file) ef $file"), entry.Path);
                status = route.Launches == 0 ? $"ef opened {entry.Name} without a console program"
                    : exitCode == 0 ? $"edited {entry.Name}"
                    : $"the editor ended with exit code {exitCode} ({entry.Name})";
            }
            catch (Exception ex)
            {
                status = "ef failed: " + ex.Message;
            }
            finally
            {
                editing = null;
                backToPane = null;
                maximised = false;
                screen.Remove(pane);
                screen.Focus.Focus(expanded ? fileView : view);
                if (files.Container is { } container)
                {
                    _ = files.LoadAsync(container); // the file may have changed
                }
            }
        }

        screen.KeyPressed += (s, e) =>
        {
            if (e.Handled)
            {
                return;
            }

            if (e.Key.Key == KeyCode.F12 && backToPane is { } back)
            {
                back();
                e.Handled = true;
            }
            else if (e.Key == new KeyInput(KeyCode.Character, 'e') || e.Key == new KeyInput(KeyCode.Character, 'E'))
            {
                if (executing is not null)
                {
                    status = "a command is running: F12 goes to its pane";
                }
                else if (expanded && fileView.Current is { } entry)
                {
                    Edit(entry);
                }
                else
                {
                    status = "E: open the file window (Enter), then E edits the file under the cursor";
                }

                e.Handled = true;
            }
        };

        // x: eXecute. The lower part of the screen becomes the user's real
        // prompt (PSReadLine, their prompt function), in a scrolling region
        // that runs to the last row; the tree stays visible above. Commands
        // run in this session as the console host runs them, so programs
        // (cmd.exe, vim.exe) get the real console. Esc on an empty line, or
        // exit, comes back. ZTW's eXecute is persistent the same way.
        var promptLine = new PromptLine(session);
        void Execute()
        {
            if (editing is not null)
            {
                status = "an editor is running in a pane: finish it first (F12 goes back to it)";
                return;
            }

            if (expanded)
            {
                Expand(false);
            }

            try
            {
                session.Path.SetLocation(view.Cursor.Item.Path); // ZTW: the command line starts in the cursor's folder
            }
            catch (Exception ex) when (ex is RuntimeException or ArgumentException)
            {
                status = $"could not go to {view.Cursor.Item.Path}: {ex.Message}";
            }

            // A console in the lower two thirds: one scrolling area, full
            // width, under a title bar. The prompt is drawn there by
            // PSReadLine, right after the last output, and scrolls up with
            // it; a command's output and any program it starts continue
            // from where the prompt left the cursor.
            var top = 1 + Math.Max(4, divider / 3);
            var pane = screen.Add(new TerminalPane { ZIndex = 10, Title = "eXecute", IsTitleBarOnly = true, Bounds = new Rect(top, 0, size.Height - top, size.Width) });
            var paneController = new TerminalPaneController(pane);
            using var paneSession = new PaneSession(term, ui, paneController);
            executing = paneSession;
            var maximisedOutput = false;
            Rect OutputBounds() =>
                pane.IsFullScreen ? new Rect(0, 0, size.Height, size.Width)
                : pane.IsMinimised ? new Rect(size.Height - 1, 0, 1, size.Width)
                : maximisedOutput ? new Rect(1, 0, size.Height - 1, size.Width)
                : new Rect(top, 0, size.Height - top, size.Width);
            ScrollRegion region = null;
            // The console's scrolling rows are the pane's interior, wherever it is.
            void Region()
            {
                region?.Dispose();
                var inside = pane.ScreenInterior;
                region = inside.Height >= 2 ? term.SetScrollRegion(inside.Row, inside.Bottom - 1) : null;
            }

            paneController.PrefixChanged += (s, e) => status = paneController.IsPrefixPending ? "F12: Esc leave · m minimise · z maximise · f full screen · k kill · F12 send F12" : "";
            paneController.Command += (s, e) =>
            {
                switch (e.Command)
                {
                    case PaneCommand.Leave:
                        screen.Focus.Focus(view);
                        break;
                    case PaneCommand.Minimise:
                        pane.IsMinimised = !pane.IsMinimised;
                        screen.Focus.Focus(pane.IsMinimised ? view : pane); // browse while it runs; F12 comes back
                        break;
                    case PaneCommand.Maximise:
                        maximisedOutput = !maximisedOutput;
                        pane.IsMinimised = false;
                        break;
                    case PaneCommand.FullScreen:
                        pane.IsFullScreen = !pane.IsFullScreen;
                        pane.IsMinimised = false;
                        pane.ZIndex = pane.IsFullScreen ? 1000 : 10;
                        break;
                    case PaneCommand.Kill:
                        paneSession.Kill();
                        return;
                }

                pane.Bounds = OutputBounds();
                Region();
                paneSession.Relayout();
            };
            backToPane = () =>
            {
                if (pane.IsMinimised)
                {
                    pane.IsMinimised = false;
                    pane.Bounds = OutputBounds();
                    Region();
                    paneSession.Relayout();
                }

                screen.Focus.Focus(pane);
            };
            DrawFrame();
            paneSession.Clear(); // the console starts empty (the UI drew there before)
            mouse.Dispose();
            hidden.Dispose();
            Region();
            // Programs PowerShell would give the console (cmd.exe, vim.exe,
            // also from scripts) run in the pane; captured ones run as usual.
            using var route = NativeCommandRoute.Into(session, (program, arguments) =>
            {
                screen.Focus.Focus(pane);
                try
                {
                    return paneSession.Run(program, arguments, session.Path.CurrentFileSystemLocation.ProviderPath);
                }
                finally
                {
                    if (pane.IsMinimised)
                    {
                        backToPane(); // it finished while minimised: show how it ended
                    }

                    DrawFrame();
                }
            }, NativeCommandRoute.RouteMode.Uncaptured);
            try
            {
                while (true)
                {
                    // The prompt goes where the output ended, as in a console.
                    using (var tx = term.BeginWrite())
                    {
                        var (row, column) = paneSession.TerminalCursor;
                        tx.MoveTo(row, column);
                    }

                    string line;
                    using (term.LendInput())
                    {
                        line = promptLine.Read();
                    }

                    // PSReadLine drew the prompt and the line and moved on:
                    // the pane's output continues where it left the cursor,
                    // and the history keeps what it drew for replays.
                    paneSession.Note(promptLine.LastPrompt.Replace("\r\n", "\n").Replace("\n", "\r\n") + (line ?? string.Empty) + "\r\n");
                    paneSession.Place(Console.CursorTop - Console.WindowTop, Console.CursorLeft);
                    if (line is null || line.Trim() == "exit")
                    {
                        break;
                    }

                    promptLine.Run(line, paneSession.Write, paneSession.Columns);

                    // $PWD → the tree (rule 4: both ways).
                    var pwd = session.Path.CurrentLocation.Path.TrimEnd('\\', '/');
                    if (model.Rows.FirstOrDefault(n => string.Equals(n.Item.Path.TrimEnd('\\', '/'), pwd, StringComparison.OrdinalIgnoreCase)) is { } here)
                    {
                        view.MoveTo(here);
                    }

                    DrawFrame();
                }
            }
            finally
            {
                executing = null;
                backToPane = null;
                region?.Dispose();
                screen.Remove(pane);
                hidden = term.HideCursor();
                mouse = term.EnableMouse();
                screen.Focus.Focus(view);
                renderer.Invalidate();
            }
        }
        screen.KeyPressed += (s, e) =>
        {
            if (!e.Handled && (e.Key == new KeyInput(KeyCode.Character, 'x') || e.Key == new KeyInput(KeyCode.Character, 'X')))
            {
                e.Handled = true;
                if (executing is not null)
                {
                    status = "a command is running: F12 goes to its pane";
                }
                else
                {
                    Execute();
                }
            }
        };

        void DrawFrame()
        {
            var current = expanded ? fileView.Current : null;
            panel.Lines = sections.For(view.Cursor, model, files, current);
            header.Path = current?.Path ?? view.Cursor.Item.Path;
            header.Right = DateTime.Now.ToString("yyyy-MM-dd h:mm:sstt", System.Globalization.CultureInfo.InvariantCulture).ToLowerInvariant();
            frame.Counter = $"{view.CursorIndex + 1}/{model.Rows.Count}";
            frame.Cursor = view.CursorIndex;
            frame.Top = view.Top;
            frame.Total = model.Rows.Count;
            // The sort label (n: by name, ascending) on the divider, the ordinal on the bottom border.
            fileFrame.Counter = files.Descending ? files.Sort.ToString()[..1] : files.Sort.ToString()[..1].ToLowerInvariant();
            // ZTW: "2 34/91", the tagged count first when there is one.
            var taggedHere = files.TaggedCount;
            fileFrame.BottomLabel = files.Entries.Count > 0 ? $"{(taggedHere > 0 ? taggedHere + " " : "")}{fileView.Cursor + 1}/{files.Entries.Count}" : "";
            fileFrame.Cursor = fileView.Cursor;
            fileFrame.Top = fileView.Top;
            fileFrame.Total = expanded ? files.Entries.Count : 0;
            var message = (live.IsBusy ? "working · " : "") + status;
            menu.Lines = expanded
                ?
                [
                    new("FILE", ["&Edit", "{Alt+F} Format", "&Invert", "&Jobs", "&Tag", "&Untag", "e&Xecute", "&Quit"]),
                    new("COMMANDS", ["{Ctrl+click} Open"]),
                    message.Length > 0 ? new("", [message]) : new("", ["{◄─┘} Tree", "{Esc} Tree"]),
                ]
                :
                [
                    new("TREE", ["&Copy to dst", "&Slow copy", "&Delete", "&Jobs", "&Tag", "&Untag", "e&Xecute", "&Quit"]),
                    new("COMMANDS", ["{+} Log", "{*} Branch", "{-} Release", "{Shift+F10} Menu", "{Ctrl+click} Open"]),
                    message.Length > 0 ? new("", [message]) : new("", ["{◄─┘} File", "{Tab} Sibling", "{Esc} Quit"]),
                ];
            surface.Clear();
            screen.Render(surface);
            renderer.Render(surface);

            // One prompt per idle frame (50-120 ms each), then come back.
            if (prompts.RenderNext())
            {
                ui.Post(() => { });
            }
        }

        ui.Idle += (s, e) => DrawFrame();

        // Spinners turn while a job runs.
        using var spinner = new Timer(_ => ui.Post(() => { if (live.IsBusy) { view.Frame++; } }), null, 120, 120);

        ui.Post(async () =>
        {
            await model.LogBranchAsync(model.Root);
            if (select.Length > 0 && model.Rows.FirstOrDefault(n => n.Item.Path.Equals(System.IO.Path.Combine(sandbox, select), StringComparison.OrdinalIgnoreCase)) is { } start)
            {
                view.MoveTo(start);
            }

            await files.LoadAsync(view.Cursor.Item.Path);
            var patterns = tag.Select(t => new WildcardPattern(t, WildcardOptions.IgnoreCase)).ToList();
            files.SetTagged(files.Entries.Where(f => patterns.Any(p => p.IsMatch(f.Name))), true);
            if (expand)
            {
                Expand(true);
            }

            if (execute)
            {
                ui.Post(Execute);
            }
        });
        // The clock in the header.
        using var clock = new Timer(_ => ui.Post(() => { }), null, 1000, 1000);
        using var stop = new CancellationTokenSource();
        var reader = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                var input = await term.ReadInputAsync(stop.Token);
                if (input is KeyInput { Key: KeyCode.Character, Character: 'c', Modifiers: KeyModifiers.Control } && promptLine.IsRunning && executing is { IsRunning: false })
                {
                    promptLine.Stop(); // Ctrl-C stops the command; the UI thread is busy running it
                    continue;
                }

                ui.Post(() => screen.Dispatch(input));
            }
        });
        ui.Post(() => { });
        try
        {
            ui.Run();
        }
        finally
        {
            mouse.Dispose();
            hidden.Dispose();
        }

        stop.Cancel();
        try { reader.Wait(1000); } catch (AggregateException) { }
    }
}
'@

try {
    [LiveTreeDemo]::Run($ExecutionContext.SessionState, (Resolve-Path $Sandbox).ProviderPath, $Select, $Expand.IsPresent, $Tag, $Execute.IsPresent)
}
finally {
    Get-Job | Remove-Job -Force -ErrorAction SilentlyContinue
    Remove-Item $Sandbox, $shadow -Recurse -Force -ErrorAction SilentlyContinue
}
