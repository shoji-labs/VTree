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
          empty line, or exit, goes back to the tree. Each logged drive has
          its own console (a runspace with your profile, like a terminal tab),
          so commands on two drives run side by side; one console window
          shows at a time, the others wait in the taskbar.
      X   another console on the same drive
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
    [switch]$Execute,
    # Where the taskbar sits: Top (macOS, the default), BottomCenter, BottomRight (Windows 7).
    [ValidateSet('Top', 'BottomCenter', 'BottomRight')]
    [string]$TaskBar = 'Top',
    # The eXecute console runs your profile, as a new terminal tab would; not with this switch,
    # nor when this pwsh was started with -NoProfile.
    [switch]$NoConsoleProfile,
    # With -Execute: command lines typed at the first prompt, each further one in another console (for screenshots).
    [string[]]$Run = @()
)

$loadProfile = -not $NoConsoleProfile -and -not ([Environment]::GetCommandLineArgs() | Where-Object { $_ -match '^-nop(rofile)?$' })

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

public sealed class TeeOutput(ITerminalOutput inner, string path) : ITerminalOutput
{
    public void Write(ReadOnlySpan<byte> frame)
    {
        inner.Write(frame);
        System.IO.File.AppendAllText(path, $"--- {DateTime.Now:HH:mm:ss.fff} T{Environment.CurrentManagedThreadId}\n{System.Text.Encoding.UTF8.GetString(frame).Replace("\u001b", "\\e")}\n");
    }
}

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

    // A logged drive (ZTW Log): the PSDriveInfo it is about, and its own
    // tree, live updates, operations and jobs. Its taskbar entry lists the
    // jobs working on it.
    private sealed class LoggedDrive
    {
        public PSDriveInfo Drive;
        public TreeModel Model;
        public TreeView View;
        public TreeController Controller;
        public LiveTree Live;
        public Operations Operations;
        public TaskBarEntry Entry;
        public readonly List<Job> Jobs = new();
        public readonly List<DriveConsole> Consoles = new(); // its eXecute consoles (x, X)
    }

    // An eXecute console: a runspace of its own (CLAUDE.md, "One console per
    // drive"), and its window once x has opened it.
    private sealed class DriveConsole
    {
        public LoggedDrive Drive;
        public int Number;
        public ConsoleSpace Space;
        public Task Ready = Task.CompletedTask; // PSReadLine's input installed (after the profile)
        public bool Loading;
        public readonly System.Text.StringBuilder ProfileText = new(); // the profile's output, until the window exists
        public PaneSession Pane;
        public Window Window;
        public bool Prompting;    // its prompt loop runs: reading a line, or running one
        public PromptLine Prompt; // the line it runs, for Ctrl-C
        public readonly List<KeyInput> TypedAhead = new(); // keys typed into it while idle
        public string Name => Drive.Drive.Name + ":" + (Number > 1 ? " " + Number : "");
    }

    public static void Run(SessionState session, string sandbox, string select, bool expand, string[] tag, bool execute, string bar, bool loadProfile, string[] run)
    {
        using var term = Environment.GetEnvironmentVariable("PWRZTREE_OUTPUT_LOG") is { } outputLog ? new Terminal(new TeeOutput(new ConsoleTerminalOutput(), outputLog), new ConsoleTerminalInput(), new TerminalSize(Console.WindowWidth, Console.WindowHeight)) : Terminal.ForConsole();
        var ui = new UiThread();
        // $Tagged: the tags, a live variable of this session; a change made
        // anywhere (the prompt, a script, another thread) redraws.
        var tags = TagSet.Install(session, out var tagWarning);
        tags.Changed += (s, e) => ui.Post(() => { });
        var size = term.Size;
        var screen = new Screen(size.Height, size.Width, ui);
        using var space = new ProviderSpace();
        var source = new ProviderTreeSource(session, space);
        var sections = new InfoSections(session);
        var status = tagWarning ?? "";

        // The file window: the cursor folder's items, read through the provider.
        using var files = new FileListModel(new ProviderFileSource(session, space)) { Tags = tags };
        var fileView = new FileListView(files) { ShowCursor = false };
        var fileController = new FileListController(fileView);
        fileView.Links = entry => ItemInfo.LinkFor(entry.Data);
        files.Changed += (s, e) => { foreach (var entry in files.Entries) { sections.Invalidate(entry.Path); } };

        // The desktop: the taskbar, tiled windows (the Directory window and
        // Info on its right), ZTW's command menu as its footer. Windows
        // cannot be moved; the borders between them can be dragged.
        // The file window is a control inside the Directory window, as in
        // ZTW: the tree above, the files below, the border between them
        // resizable, and no title bar of its own (it is not closed or
        // minimised by itself).
        var panel = new InfoPanel { IsFocusable = true }; // a click on Info activates it (focus scopes, as in WinUI)
        var treeSlot = new SplitContainer(SplitOrientation.Rows); // holds the active drive's tree view
        var directory = new SplitContainer(SplitOrientation.Rows);
        directory.Add(treeSlot, 0);
        directory.Add(fileView, Math.Max(4, (size.Height - 6) * 2 / 5));
        var treeWindow = new Window(directory, "Directory") { TaskTitle = "Directory" };
        var infoWindow = new Window(panel, "Info") { TaskTitle = "Info" };
        var upper = new SplitContainer(SplitOrientation.Columns);
        upper.Add(treeWindow, 0);
        upper.Add(infoWindow, 22);
        var root = new SplitContainer(SplitOrientation.Rows);
        root.Add(upper, 0);
        var menu = new CommandMenu();
        var desktop = screen.Add(new Desktop(root)
        {
            Bounds = new Rect(0, 0, size.Height, size.Width),
            Footer = menu,
            FooterRows = 3,
            BarPosition = Enum.Parse<TaskBarPosition>(bar, ignoreCase: true),
        });
        desktop.Track(treeWindow);
        desktop.Track(infoWindow);

        // Folder decorations from the user's prompt, for every logged tree.
        var prompts = new FolderPrompts(session);
        prompts.Failed += (s, e) => status = $"prompt failed in {e.Path}: {e.Error.Message}";
        var jobs = new ThreadJobs(space);
        var dst = System.IO.Path.Combine(sandbox, "dst");
        var expanded = false;

        // Log (ZTW L): a drive's tree. The active one is in the Tree window.
        var drives = new List<LoggedDrive>();
        LoggedDrive active = null;
        TreeView view() => active.View;

        // Drives shown as a list, not a tree (user: "env: should use a
        // list view; registry can still use a TreeView; variables and
        // functions can use a TreeView"). Data, so it can change.
        var listProviders = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Environment" };
        bool IsList(LoggedDrive drive) => listProviders.Contains(drive.Drive.Provider.Name);

        void Show(LoggedDrive drive)
        {
            active = drive;
            foreach (var shown in treeSlot.Children.ToList())
            {
                treeSlot.Remove(shown);
            }

            treeSlot.Add(drive.View, 0);
            _ = files.LoadAsync(drive.View.Cursor.Item.Path);
            if (IsList(drive))
            {
                Expand(true); // its items, full height; no tree
            }
            else
            {
                if (expanded)
                {
                    Expand(false);
                }

                screen.Focus.Focus(drive.View);
            }
        }

        LoggedDrive Log(PSDriveInfo drive, string rootPath)
        {
            if (drives.FirstOrDefault(d => d.Drive.Name == drive.Name) is { } known)
            {
                Show(known);
                return known;
            }

            var model = new TreeModel(source, source.ItemFor(rootPath));
            var treeView = new TreeView(model) { Decorations = prompts.DecorationFor, Links = node => ItemInfo.LinkFor(node.Item.Data) };
            var logged = new LoggedDrive { Drive = drive, Model = model, View = treeView, Controller = new TreeController(treeView) };
            logged.Controller.Keymap.Remove(new KeyInput(KeyCode.Character, ' ')); // Space tags here, not ZTW's Down
            logged.Live = new LiveTree(model, ui);
            logged.Operations = new Operations(session, jobs, logged.Live);
            logged.Entry = new TaskBarEntry(drive.Name + ":") { Tag = logged, Menu = () => JobMenu(logged) };
            logged.Controller.Activated += (s, e) => Expand(true);
            treeView.CursorMoved += (s, e) =>
            {
                _ = files.LoadAsync(treeView.Cursor.Item.Path);
                logged.Live.Seen(treeView.Cursor);
            };
            logged.Live.Refreshed += (s, e) =>
            {
                foreach (var node in e.Nodes)
                {
                    prompts.Invalidate(node);
                    sections.Invalidate(node);
                    if (node == treeView.Cursor)
                    {
                        _ = files.LoadAsync(node.Item.Path); // a job changed the folder shown
                    }
                }
            };
            logged.Controller.ContextRequested += (s, e) =>
            {
                var path = e.Node.Item.Path;
                var inside = path.StartsWith(sandbox + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
                var items = logged.Controller.MenuFor(e.Node).ToList();
                items.Add(MenuItem.Separator);
                items.Add(new("Copy to dst", () => Start(logged, () => logged.Operations.CopyAsync([path], dst), $"Copy-Item {path} → dst")) { Key = 'c', IsEnabled = inside });
                items.Add(new("Slow copy to dst", () => SlowCopy(logged, path)) { Key = 's', IsEnabled = inside });
                items.Add(new("Delete", () => Start(logged, () => logged.Operations.RemoveAsync([path]), $"Remove-Item {path}")) { Key = 'd', IsEnabled = inside });
                new ContextMenu(items).Show(screen, e.Row, e.Column);
            };
            drives.Add(logged);
            Show(logged);
            ui.Post(async () =>
            {
                await model.LogAsync(model.Root);
                logged.Entry.State = ProgressState.Hidden;
            });
            return logged;
        }

        // A drive's taskbar menu: its tree first, then every job working on
        // it, each with its state light and progress; a failed build is red.
        IReadOnlyList<MenuItem> JobMenu(LoggedDrive drive)
        {
            var items = new List<MenuItem> { new($"Tree of {drive.Drive.Name}: ({drive.Drive.Root})", () => Show(drive)) { Key = 't' } };
            if (drive.Jobs.Count > 0)
            {
                items.Add(MenuItem.Separator);
            }

            foreach (var job in drive.Jobs)
            {
                var (state, percent, finished) = StateOf(job);
                var detail = state == ProgressState.Error ? "failed"
                    : state == ProgressState.Warning ? "warnings"
                    : finished ? "done"
                    : percent is { } p ? $"{"▁▂▃▄▅▆▇█"[Math.Clamp(p, 0, 100) * 7 / 100]} {p}%"
                    : "running";
                var light = desktop.TaskBar.LightOf(new TaskBarEntry(job.Name) { State = state, IsFinished = finished });
                items.Add(new MenuItem($"[{job.Id}] {job.Name}", () => status = $"[{job.Id}] {job.Name}: {job.JobStateInfo.State}{(job.Error.Count > 0 ? " · " + job.Error[0] : "")}") { Light = light, Detail = detail });
            }

            return items;
        }

        (ProgressState State, int? Percent, bool Finished) StateOf(Job job)
        {
            var percent = job.Progress.Count > 0 && job.Progress[^1].PercentComplete is var p and >= 0 ? p : (int?)null;
            return job.JobStateInfo.State switch
            {
                System.Management.Automation.JobState.Failed or System.Management.Automation.JobState.Stopped => (ProgressState.Error, percent, true),
                System.Management.Automation.JobState.Completed when job.Error.Count > 0 => (ProgressState.Warning, percent, true),
                System.Management.Automation.JobState.Completed => (ProgressState.Normal, 100, true),
                _ => (percent is null ? ProgressState.Indeterminate : ProgressState.Normal, percent, false),
            };
        }

        // The drive entries, each lit by its most severe job.
        desktop.MoreEntries = () => drives.Select(d =>
        {
            var states = d.Jobs.Select(StateOf).ToList();
            var running = states.Where(s => !s.Finished).ToList();
            d.Entry.IsFinished = running.Count == 0 && states.Count > 0;
            d.Entry.State = states.Any(s => s.State == ProgressState.Error) ? ProgressState.Error
                : states.Any(s => s.State == ProgressState.Warning) ? ProgressState.Warning
                : states.Count > 0 ? ProgressState.Normal
                : d.Model.Root.State == NodeState.Loading ? ProgressState.Indeterminate : ProgressState.Hidden;
            d.Entry.Percent = running.Count > 0 && running.All(s => s.Percent is not null) ? (int)running.Average(s => s.Percent!.Value) : null;
            return d.Entry;
        });

        // Enter on a folder: the expanded file window (ZTW Normal): the Tree
        // window steps aside; Enter or Esc brings it back.
        void Expand(bool on)
        {
            if (!on && active is not null && IsList(active))
            {
                return; // a list drive has no tree to go back to
            }

            expanded = on;
            treeSlot.IsVisible = !on; // the files take the whole Directory window
            fileView.ShowCursor = on;
            screen.Focus.Focus(on ? fileView : view());
        }

        fileController.Activated += (s, e) => Expand(false);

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

        async void Start(LoggedDrive drive, Func<Task<Job>> start, string what)
        {
            try
            {
                var job = await start();
                drive.Jobs.Add(job);
                status = $"started job {job.Id}: {what}";
            }
            catch (Exception ex)
            {
                status = "failed: " + ex.Message;
            }
        }

        void SlowCopy(LoggedDrive drive, string path) => Start(drive, async () =>
        {
            var job = await jobs.StartAsync("Slow copy", SlowCopyScript, [path, dst], []);
            ThreadJobs.Register(session, job);
            var target = session.InvokeProvider.Item.Get(dst).Single().Properties["PSPath"].Value as string;
            drive.Live.Follow(job, [target!]);
            return job;
        }, $"slow copy {path} → dst");

        // L: the session's drives (Get-PSDrive), each item's view model the
        // PSDriveInfo itself; choosing one logs it.
        void ChooseDrive()
        {
            // Get-PSDrive's objects: the PSDriveInfo, with its Free (an ETS property) where the provider has one.
            var found = session.InvokeCommand.InvokeScript("Get-PSDrive").Where(o => o.BaseObject is PSDriveInfo).ToList();
            var items = found.Select(o =>
            {
                var d = (PSDriveInfo)o.BaseObject;
                var free = o.Properties["Free"]?.Value is { } value and IConvertible ? $"{Convert.ToInt64(value) / (1024L * 1024 * 1024):N0} GB free" : null;
                return new MenuItem($"{d.Name + ":",-10} {d.Provider.Name,-12} {d.Root}", () => Log(d, d.Name + ":" + d.Provider.ItemSeparator))
                {
                    Detail = free,
                    Light = drives.Any(l => l.Drive.Name == d.Name) ? desktop.TaskBar.IdleLight : null,
                };
            }).ToList();
            var at = view().ScreenBounds;
            new ContextMenu(items).Show(screen, at.Row, at.Column + 2);
        }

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

            var path = view().Cursor.Item.Path;
            var inside = path.StartsWith(sandbox + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            switch (e.Key.Character)
            {
                case 'q':
                    ui.Exit();
                    break;
                case 'l' or 'L':
                    ChooseDrive();
                    break;
                case 'c':
                    Start(active, () => active.Operations.CopyAsync([path], dst), $"Copy-Item {path} → dst");
                    break;
                case 's':
                    SlowCopy(active, path);
                    break;
                case 'd' when inside:
                    Start(active, () => active.Operations.RemoveAsync([path]), $"Remove-Item {path}");
                    break;
                case 'd':
                    status = "delete works only inside the sandbox";
                    break;
                case 't' or 'u' or ' ':
                    // ZTW: the folder's files, then the next folder, so the key can be held down the tree.
                    // Space flips: tags them unless all are tagged already.
                    if (files.State == FileListState.Loaded && files.Container == path)
                    {
                        var tagIt = e.Key.Character == ' ' ? files.TaggedCount < files.Entries.Count : e.Key.Character == 't';
                        files.SetTagged(files.Entries, tagIt);
                        view().MoveBy(1);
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
        // Drag reporting: the borders between windows are dragged with the mouse.
        var hidden = term.HideCursor();
        var mouse = term.EnableMouse(MouseTracking.Drag);
        // Session scopes close in reverse order. After the first prompt the
        // hidden cursor is opened after the mouse, never the other way round:
        // turning mouse reporting off and on while a button is held (the press
        // that interrupted the prompt, starting a border drag) makes the
        // terminal forget the drag, so no motion is reported until release.
        var hiddenNewest = false;

        // A program's window (E's editor, x's consoles): a terminal pane in
        // a window at the bottom of the desktop, full width.
        PaneSession editing = null;   // E: ef's editor
        Window editWindow = null;
        DriveConsole current = null;  // the console whose prompt is open, or was last
        var cursorHidden = true;      // the session's hidden cursor is open (no prompt shows the cursor)
        var reading = false;          // a console's prompt is reading (PSReadLine owns the cursor)
        ScrollRegion region = null;

        // Every console of every logged drive.
        IEnumerable<DriveConsole> AllConsoles() => drives.SelectMany(d => d.Consoles);

        // The console's scroll region follows the console whose prompt is open.
        void Region()
        {
            region?.Dispose();
            region = null;
            if (current is { Prompting: true, Pane: { } pane, Window.IsMinimised: false })
            {
                var inside = pane.Pane.ScreenInterior;
                region = inside.Height >= 2 ? term.SetScrollRegion(inside.Row, inside.Bottom - 1) : null;
            }
        }

        (TerminalPane Pane, TerminalPaneController Controller, Window Window) NewPaneWindow(string title, int rows)
        {
            var pane = new TerminalPane { IsFullScreen = true, Title = title };
            var window = new Window(pane, title) { TaskTitle = title };
            root.Add(window, rows);
            desktop.Track(window);
            var controller = new TerminalPaneController(pane);
            controller.PrefixChanged += (s, e) => status = controller.IsPrefixPending ? "F12: Esc leave · m minimise · z/f full screen · k kill · F12 send F12" : "";
            return (pane, controller, window);
        }

        void PaneCommand(PaneSession paneSession, Window window, PaneCommand command)
        {
            switch (command)
            {
                case PwrZTree.Widgets.PaneCommand.Leave:
                    screen.Focus.Focus(expanded ? fileView : view());
                    break;
                case PwrZTree.Widgets.PaneCommand.Minimise:
                    desktop.Minimise(window);
                    break;
                case PwrZTree.Widgets.PaneCommand.Maximise or PwrZTree.Widgets.PaneCommand.FullScreen:
                    desktop.ToggleFullScreen(window);
                    break;
                case PwrZTree.Widgets.PaneCommand.Kill:
                    paneSession.Kill();
                    break;
            }
        }

        // F12 from anywhere: back to the window that runs something.
        void BackToPane()
        {
            var window = editWindow ?? current?.Window;
            if (window is not null)
            {
                desktop.Restore(window);
            }
        }

        // Red light: a program's window ends its program; the core windows hide (macOS keeps the app in the Dock).
        desktop.CloseRequested += (s, e) =>
        {
            var window = (Window)s;
            if (window == editWindow)
            {
                editing?.Kill();
            }
            else if (AllConsoles().FirstOrDefault(c => c.Window == window) is { } closing)
            {
                if (closing.Prompting)
                {
                    status = $"eXecute {closing.Name}: leave its prompt first (Esc on an empty line, or exit)";
                }
                else
                {
                    CloseConsole(closing);
                }
            }
            else
            {
                desktop.Minimise(window);
            }
        };

        // A console closed (its red light): its window and its runspace go, like a terminal tab.
        void CloseConsole(DriveConsole closing)
        {
            closing.Drive.Consoles.Remove(closing);
            closing.Pane?.Dispose();
            if (closing.Window is { } window)
            {
                desktop.Forget(window);
                window.Parent?.Remove(window);
            }

            closing.Space.Dispose();
            if (current == closing)
            {
                current = null;
            }
        }

        // The consoles (CLAUDE.md, "The UI thread never runs commands" and
        // "One console per drive"): each logged drive has its own, like a
        // terminal tab each, so a build on C: and a command on HKCU: run side
        // by side. A console is a runspace on its own thread with your
        // profile and $Tagged (one set for every console); the UI thread
        // only awaits it.
        const string LoadingProfile = "loading your profile for the console…";
        PromptInput promptInput = null;

        DriveConsole NewConsole(LoggedDrive drive)
        {
            var number = drive.Consoles.Count == 0 ? 1 : drive.Consoles.Max(c => c.Number) + 1;
            var created = new DriveConsole { Drive = drive, Number = number, Loading = true };
            created.Space = ConsoleSpace.Start(session, tags, loadProfile, text => ui.Post(() =>
            {
                if (created.Pane is { } pane) { pane.Write(text); } else { created.ProfileText.Append(text); }
            }), size.Width);
            created.Ready = LoadedAsync();
            drive.Consoles.Add(created);
            return created;

            // PwrZTree keeps the keyboard and the mouse while a prompt is
            // open: PSReadLine (imported in the console if the profile did
            // not) gets its keys from PromptInput, installed once.
            async Task LoadedAsync()
            {
                try
                {
                    await created.Space.InvokeAsync(s => s.InvokeCommand.InvokeScript("Import-Module PSReadLine -ErrorAction Ignore"));
                    // Once, here on the UI thread: two consoles loading together
                    // each installed one, the second wrapping the first, and
                    // PSReadLine then read from a queue nothing fed.
                    promptInput ??= PromptInput.Install();
                }
                catch (Exception ex)
                {
                    status = $"eXecute {created.Name} could not load PSReadLine: {ex.GetBaseException().Message}";
                }
                finally
                {
                    created.Loading = false;
                    if (status == LoadingProfile)
                    {
                        status = "";
                    }
                }
            }
        }

        // x: the drive's console (the last one used there), or a new one.
        DriveConsole ConsoleFor(LoggedDrive drive) =>
            (current?.Drive == drive ? current : null) ?? drive.Consoles.LastOrDefault() ?? NewConsole(drive);

        // E: a console of the drive with nothing running, or a new one, so an
        // edit never waits behind a build.
        DriveConsole IdleConsoleFor(LoggedDrive drive) =>
            drive.Consoles.FirstOrDefault(c => !c.Prompting && !c.Space.IsBusy) ?? NewConsole(drive);

        // A console's window, made the first time its prompt opens. One
        // console window shows at a time: the others step aside to the
        // taskbar, still running, as minimised windows.
        void ShowConsole(DriveConsole shown)
        {
            if (shown.Pane is null)
            {
                var title = "eXecute " + shown.Name;
                var (pane, paneController, window) = NewPaneWindow(title, Math.Max(8, (size.Height - 4) / 2));
                shown.Window = window;
                shown.Pane = new PaneSession(term, ui, paneController);
                pane.Click += (s, e) =>
                {
                    if (!shown.Prompting && shown.Pane is { IsRunning: false } && editing is null)
                    {
                        ui.Post(() => Guarded("eXecute", () => ExecuteAsync(shown))); // back to its prompt
                    }
                };
                // Typing into a console while nothing runs there is typing at its prompt.
                paneController.ProgramInput += (s, e) =>
                {
                    if (e.Input is KeyInput key && !shown.Prompting && shown.Pane is { IsRunning: false } && editing is null)
                    {
                        shown.TypedAhead.Add(key);
                        if (shown.TypedAhead.Count == 1)
                        {
                            ui.Post(() => Guarded("eXecute", () => ExecuteAsync(shown)));
                        }
                    }
                };
                paneController.Command += (s, e) =>
                {
                    PaneCommand(shown.Pane, window, e.Command);
                    Region();
                };
                DrawFrame();
                shown.Pane.Clear(); // the console starts empty (the UI drew there before)
                if (shown.ProfileText.Length > 0)
                {
                    shown.Pane.Write(shown.ProfileText.ToString()); // what the profile said while loading
                    shown.ProfileText.Clear();
                }
            }

            desktop.Restore(shown.Window); // the others step aside (Restored, below)
        }

        // One console window shows at a time, however it comes back (x, the
        // taskbar): the others go to the taskbar, still running.
        desktop.Restored += (s, e) =>
        {
            if (AllConsoles().FirstOrDefault(c => c.Window == s) is { } shown)
            {
                if (!reading)
                {
                    current = shown; // the console in view: Ctrl-C stops its command
                }

                foreach (var other in AllConsoles().Where(c => c != shown && c.Window is { IsMinimised: false }))
                {
                    desktop.Minimise(other.Window);
                }
            }
        };

        // E: edit with `ef`, in a console of the drive, as typed at its
        // prompt. The program it starts (vim) runs in a terminal pane window:
        // a NativeCommandRoute sends it onto the pane's pseudo console. The UI
        // thread awaits the end; the console's thread waits for the program.
        async Task EditAsync(FileEntry entry)
        {
            if (editing is not null)
            {
                status = "an editor is already running: F12 goes back to it";
                return;
            }

            var space = IdleConsoleFor(active);
            var (pane, paneController, window) = NewPaneWindow("ef " + entry.Name, 0);
            editWindow = window;
            var paneSession = new PaneSession(term, ui, paneController);
            editing = paneSession;
            paneController.Command += (s, e) => PaneCommand(paneSession, window, e.Command);
            screen.Focus.Focus(pane);
            DrawFrame();
            paneSession.Clear(); // a fresh pane: nothing of the windows that were there
            var directory = System.IO.Path.GetDirectoryName(entry.Path);
            var drive = DriveSpec.Of(session, entry.Path);
            try
            {
                if (space.Loading)
                {
                    status = LoadingProfile;
                }

                status = await space.Space.InvokeAsync(s =>
                {
                    ConsoleSpace.Mirror(s, drive);
                    var exitCode = 0;
                    using var route = NativeCommandRoute.Into(s, (program, arguments) => exitCode = paneSession.Run(program, arguments, directory));
                    s.InvokeCommand.InvokeScript(s, ScriptBlock.Create("param($file) ef $file"), entry.Path);
                    return route.Launches == 0 ? $"ef opened {entry.Name} without a console program"
                        : exitCode == 0 ? $"edited {entry.Name}"
                        : $"the editor ended with exit code {exitCode} ({entry.Name})";
                });
            }
            catch (Exception ex)
            {
                status = "ef failed: " + ex.GetBaseException().Message;
            }
            finally
            {
                paneSession.Dispose();
                editing = null;
                desktop.Forget(window);
                window.Parent?.Remove(window);
                editWindow = null;
                screen.Focus.Focus(expanded ? fileView : view());
                renderer.Invalidate();
                if (files.Container is { } container)
                {
                    _ = files.LoadAsync(container); // the file may have changed
                }
            }
        }

        // x: eXecute, a console window at the bottom of the desktop, full
        // width. The prompt is drawn there by PSReadLine right after the last
        // output and scrolls with it; a command's output and the programs
        // PowerShell would give the console continue from where the prompt
        // left the cursor. Esc on an empty line, or exit, returns to the
        // tree; the window keeps its transcript until its red light closes it.
        //
        // A coroutine on the UI thread: reading a line and running it are
        // awaited on the console's thread, so a command that runs for ever
        // (while ($true) { sleep 1; echo "Hola" }) never holds the UI. Only
        // one prompt reads at a time (one keyboard); other consoles keep
        // running their commands meanwhile.
        CancellationTokenSource readCancel = null;
        var consoleArea = default(Rect); // the reading console's interior, for the reader thread
        Task lastRead = Task.CompletedTask; // PSReadLine is one per process: a read starts after the last one has ended
        async Task ExecuteAsync(DriveConsole dc)
        {
            if (editing is not null)
            {
                status = "an editor is running: finish it first (F12 goes back to it)";
                return;
            }

            if (dc.Prompting)
            {
                current = dc;    // Ctrl-C now stops its command
                ShowConsole(dc); // its command still runs: show it
                Region();
                status = $"eXecute {dc.Name} is running a command: X opens another console on {dc.Drive.Drive.Name}:";
                return;
            }

            if (expanded)
            {
                Expand(false);
            }

            var here = view().Cursor.Item.Path; // ZTW: the command line starts in the cursor's folder
            try
            {
                session.Path.SetLocation(here);
            }
            catch (Exception ex) when (ex is RuntimeException or ArgumentException)
            {
                status = $"could not go to {here}: {ex.Message}";
            }

            dc.Prompting = true;
            if (dc.Loading)
            {
                status = LoadingProfile;
            }

            EnterPrompt(dc);
            var paneSession = dc.Pane;
            var window = dc.Window;
            IDisposable route = null;
            try
            {
                await dc.Ready; // the first x can come before the profile has loaded
                // On the console's thread: its location is the tree's, and
                // the programs PowerShell would give the console (cmd.exe,
                // vim.exe, also from scripts) run in the pane; captured ones
                // run as usual. Inside a command, the console's thread waits
                // for the UI, never the other way round.
                var drive = DriveSpec.Of(session, here); // read from your session, here on the UI thread
                dc.Prompt = await dc.Space.InvokeAsync(s =>
                {
                    ConsoleSpace.Mirror(s, drive); // a drive made after the console started is there too
                    s.Path.SetLocation(here);
                    route = NativeCommandRoute.Into(s, (program, arguments) =>
                    {
                        ui.InvokeAsync(() => screen.Focus.Focus(paneSession.Pane)).GetAwaiter().GetResult();
                        try
                        {
                            return paneSession.Run(program, arguments, s.Path.CurrentFileSystemLocation.ProviderPath);
                        }
                        finally
                        {
                            ui.InvokeAsync(() =>
                            {
                                if (window.IsMinimised && current == dc)
                                {
                                    desktop.Restore(window); // it finished while minimised: show how it ended
                                    paneSession.Relayout();
                                    Region();
                                }
                            }).GetAwaiter().GetResult();
                        }
                    }, NativeCommandRoute.RouteMode.Uncaptured, () => ui.InvokeAsync(() =>
                    {
                        // cls: the console is the pane, so clearing the screen clears the pane.
                        paneSession.Clear();
                        if (current == dc)
                        {
                            consoleArea = paneSession.Pane.ScreenInterior;
                        }
                    }).GetAwaiter().GetResult());
                    return new PromptLine(s) { OutputLock = promptInput?.OutputLock };
                });

                while (true)
                {
                    // The prompt goes where the output ended, as in a console
                    // (rows an interrupted prompt left there are erased first).
                    EnterPrompt(dc);
                    consoleArea = paneSession.Pane.ScreenInterior;
                    using (var tx = term.BeginWrite())
                    {
                        var (row, column) = paneSession.TerminalCursor;
                        for (var r = row; r < consoleArea.Bottom; r++)
                        {
                            tx.MoveTo(r, consoleArea.Column);
                            tx.EraseToEndOfLine();
                        }

                        tx.MoveTo(row, column);
                    }

                    var prompt = dc.Prompt;
                    var input = promptInput;
                    string line;
                    int cursorRow, cursorColumn;
                    if (input is null)
                    {
                        // Without PromptInput, PSReadLine reads the console itself (the mouse waits).
                        using (term.LendInput())
                        {
                            (line, cursorRow, cursorColumn) = await dc.Space.InvokeAsync(s => (prompt.Read(), Console.CursorTop - Console.WindowTop, Console.CursorLeft));
                        }
                    }
                    else
                    {
                        // One prompt reads at a time (one keyboard, one PSReadLine):
                        // another console's read is interrupted, as by a click
                        // elsewhere (its line waits there), and unwinds first.
                        if (!lastRead.IsCompleted && readCancel is { IsCancellationRequested: false } other)
                        {
                            other.Cancel();
                            input.ReleaseInterruptedRead();
                        }

                        await lastRead.ContinueWith(static _ => { }, TaskScheduler.Default);
                        var cancel = readCancel = new CancellationTokenSource();
                        input.Clear();
                        // An interrupted line needs nothing from here: PSReadLine
                        // keeps it and shows it again when the prompt resumes
                        // (verified with 2.1; typing it back in doubled it).
                        foreach (var key in dc.TypedAhead)
                        {
                            input.Feed(key);
                        }

                        dc.TypedAhead.Clear();
                        var readTask = dc.Space.InvokeAsync(s =>
                        {
                            reading = true;
                            try
                            {
                                var read = prompt.Read(cancel.Token);
                                lock (input.OutputLock)
                                {
                                    return (read, Console.CursorTop - Console.WindowTop, Console.CursorLeft);
                                }
                            }
                            finally
                            {
                                reading = false;
                            }
                        });
                        lastRead = readTask;
                        (line, cursorRow, cursorColumn) = await readTask;
                        if (prompt.Interrupted)
                        {
                            break; // a click elsewhere: the UI takes it; the prompt waits, drawn, until x or a click on the console
                        }
                    }

                    // PSReadLine drew the prompt and the line and moved on:
                    // the pane's output continues where it left the cursor,
                    // and the history keeps what it drew for replays.
                    paneSession.Note(prompt.LastPrompt.Replace("\r\n", "\n").Replace("\n", "\r\n") + (line ?? string.Empty) + "\r\n");
                    paneSession.Place(cursorRow, cursorColumn);
                    if (line is null || line.Trim() == "exit")
                    {
                        break;
                    }

                    window.State = ProgressState.Indeterminate;
                    window.IsFinished = false;
                    // While it runs, the keyboard browses (x on another drive opens
                    // that drive's console); Ctrl-C still stops it, and a program it
                    // starts takes the keyboard.
                    screen.Focus.Focus(expanded ? fileView : view());
                    var columns = paneSession.Columns;
                    var (ok, pwd) = await dc.Space.InvokeAsync(s => (prompt.Run(line, paneSession.Write, columns), s.Path.CurrentLocation.Path));
                    window.State = ok ? ProgressState.Hidden : ProgressState.Error;
                    window.IsFinished = !ok;
                    if (current != dc || reading)
                    {
                        break; // another console's prompt opened meanwhile: this one waits, like an interrupted prompt
                    }


                    // The console's $PWD → the tree and your session (rule 4: both ways).
                    try
                    {
                        session.Path.SetLocation(pwd);
                    }
                    catch (Exception ex) when (ex is RuntimeException or ArgumentException)
                    {
                        status = $"could not follow eXecute {dc.Name} to {pwd}: {ex.Message}";
                    }

                    var trimmed = pwd.TrimEnd('\\', '/');
                    if (dc.Drive.Model.Rows.FirstOrDefault(n => string.Equals(n.Item.Path.TrimEnd('\\', '/'), trimmed, StringComparison.OrdinalIgnoreCase)) is { } there && active == dc.Drive)
                    {
                        view().MoveTo(there);
                    }

                    DrawFrame();
                }
            }
            finally
            {
                if (route is not null)
                {
                    _ = dc.Space.InvokeAsync(_ => route.Dispose()); // the console's own hook, removed on its thread
                }

                dc.Prompting = false;
                if (current == dc && !reading)
                {
                    LeavePrompt();
                }

                renderer.Invalidate();
            }
        }

        // A prompt opens in a console: it is shown and current, the cursor
        // shows (the mouse stays on: PSReadLine never sees it), and the
        // console reaches the last row, as PSReadLine's scrolling assumes
        // (with the taskbar on top). Session scopes close in reverse order,
        // so the mouse is reopened after the cursor is given back, and both
        // before the scroll region opens (a frame may open it).
        void EnterPrompt(DriveConsole dc)
        {
            ShowConsole(dc);
            current = dc;
            region?.Dispose(); // opened after the hidden cursor (a frame while a command ran): closed first
            region = null;
            if (cursorHidden)
            {
                if (hiddenNewest)
                {
                    hidden.Dispose(); // the mouse stays as it is
                }
                else
                {
                    mouse.Dispose();
                    hidden.Dispose();
                    mouse = term.EnableMouse(MouseTracking.Drag);
                }

                cursorHidden = false;
            }

            menu.IsVisible = false;
            DrawFrame();
            Region();
        }

        // When no prompt is open, the UI has the screen again.
        void LeavePrompt()
        {
            region?.Dispose();
            region = null;
            menu.IsVisible = true;
            if (!cursorHidden)
            {
                hidden = term.HideCursor(); // the mouse is not touched: a drag may have just begun
                hiddenNewest = true;
                cursorHidden = true;
            }

            // The keyboard goes back to the Directory window; the click that
            // interrupted the prompt (dispatched next) focuses what it hits.
            screen.Focus.Focus(view());
        }


        screen.KeyPressed += (s, e) =>
        {
            if (e.Handled)
            {
                return;
            }

            if (e.Key.Key == KeyCode.F12 && (editWindow ?? current?.Window) is not null)
            {
                BackToPane();
                e.Handled = true;
            }
            else if (e.Key == new KeyInput(KeyCode.Character, 'e') || e.Key == new KeyInput(KeyCode.Character, 'E'))
            {
                if (expanded && fileView.Current is { } entry)
                {
                    Guarded("Edit", () => EditAsync(entry));
                }
                else
                {
                    status = "E: open the file window (Enter), then E edits the file under the cursor";
                }

                e.Handled = true;
            }
            else if (e.Key == new KeyInput(KeyCode.Character, 'x'))
            {
                e.Handled = true;
                Guarded("eXecute", () => ExecuteAsync(ConsoleFor(active))); // the drive's console
            }
            else if (e.Key == new KeyInput(KeyCode.Character, 'X'))
            {
                e.Handled = true;
                Guarded("eXecute", () => ExecuteAsync(NewConsole(active))); // another console on the same drive
            }
        };

        // A command that fails says so (status line, and the whole exception
        // in $env:PWRZTREE_DEBUG if set) and the UI carries on.
        async void Guarded(string what, Func<Task> action)
        {
            try
            {
                await action();
            }
            catch (Exception ex)
            {
                status = $"{what} failed: {ex.GetBaseException().Message}";
                if (Environment.GetEnvironmentVariable("PWRZTREE_DEBUG") is { } log)
                {
                    System.IO.File.AppendAllText(log, $"{what}: {ex}{Environment.NewLine}");
                }

                region?.Dispose();
                region = null;
            }
        }

        void DrawFrame()
        {
            var current = expanded ? fileView.Current : null;
            var treeView = view();
            panel.Lines = sections.For(treeView.Cursor, active.Model, files, current);
            treeWindow.Title = current?.Path ?? treeView.Cursor.Item.Path;
            // The tree's ordinal, then the files': ZTW's "2 34/91", the tagged
            // count first when there is one, after the sort (n: by name, ascending).
            var taggedHere = files.TaggedCount;
            var sort = files.Descending ? files.Sort.ToString()[..1] : files.Sort.ToString()[..1].ToLowerInvariant();
            var filesStatus = files.Entries.Count > 0 ? $"{sort} {(taggedHere > 0 ? taggedHere + " " : "")}{fileView.Cursor + 1}/{files.Entries.Count}" : sort;
            treeWindow.Status = expanded ? filesStatus : $"{treeView.CursorIndex + 1}/{active.Model.Rows.Count} · {filesStatus}";
            desktop.TaskBar.Right = DateTime.Now.ToString("ddd h:mm tt", System.Globalization.CultureInfo.InvariantCulture);
            foreach (var (paneSession, window) in AllConsoles().Select(c => (c.Pane, c.Window)).Append((editing, editWindow)))
            {
                if (paneSession is not null && window is not null)
                {
                    window.Title = paneSession.Pane.Title;
                    if (paneSession.IsRunning)
                    {
                        window.State = paneSession.Pane.Progress is ProgressState.Hidden ? ProgressState.Indeterminate : paneSession.Pane.Progress;
                        window.Percent = paneSession.Pane.Progress is ProgressState.Normal ? paneSession.Pane.ProgressPercent : null;
                        window.IsFinished = false;
                    }
                }
            }

            var message = (active.Live.IsBusy ? "working · " : "") + status;
            menu.Lines = expanded
                ?
                [
                    new("FILE", ["&Edit", "{Alt+F} Format", "&Invert", "&Jobs", "&Tag", "&Untag", "e&Xecute", "&Quit"]),
                    new("COMMANDS", ["{Ctrl+click} Open", "{F12} Window"]),
                    message.Length > 0 ? new("", [message]) : new("", ["{◄─┘} Tree", "{Esc} Tree"]),
                ]
                :
                [
                    new("TREE", ["&Log", "&Copy to dst", "&Slow copy", "&Delete", "&Jobs", "&Tag", "&Untag", "e&Xecute", "&Quit"]),
                    new("COMMANDS", ["{+} Log", "{*} Branch", "{-} Release", "{Shift+F10} Menu", "{Ctrl+click} Open"]),
                    message.Length > 0 ? new("", [message]) : new("", ["{◄─┘} File", "{Tab} Sibling", "{Esc} Quit"]),
                ];
            surface.Clear();
            screen.Render(surface);
            if (reading && promptInput is { } input)
            {
                // PSReadLine is reading on the console's thread and owns the
                // cursor: the frame waits for whatever it is drawing, then
                // gives the cursor back where it left it.
                lock (input.OutputLock)
                {
                    var (row, column) = (Console.CursorTop - Console.WindowTop, Console.CursorLeft);
                    renderer.Render(surface);
                    using var tx = term.BeginWrite();
                    tx.MoveTo(row, column);
                }
            }
            else
            {
                renderer.Render(surface);
            }

            // A dragged border, a minimised or full-screen window: the panes follow their windows.
            if (editing?.FollowBounds() is true | AllConsoles().Count(c => c.Pane?.FollowBounds() is true) > 0)
            {
                Region();
            }

            // One prompt per idle frame (50-120 ms each), then come back.
            if (prompts.RenderNext())
            {
                ui.Post(() => { });
            }
        }

        ui.Idle += (s, e) => DrawFrame();

        // Spinners turn while a job runs.
        using var spinner = new Timer(_ => ui.Post(() => { if (active?.Live.IsBusy is true) { view().Frame++; } }), null, 120, 120);

        // The sandbox's drive is logged first, rooted at the sandbox.
        var sandboxDrive = session.Path.GetResolvedPSPathFromPSPath(sandbox).First().Drive;
        Log(sandboxDrive, sandbox);
        ui.Post(async () =>
        {
            await active.Model.LogBranchAsync(active.Model.Root);
            if (select.Length > 0 && active.Model.Rows.FirstOrDefault(n => n.Item.Path.Equals(System.IO.Path.Combine(sandbox, select), StringComparison.OrdinalIgnoreCase)) is { } start)
            {
                view().MoveTo(start);
            }

            await files.LoadAsync(view().Cursor.Item.Path);
            var patterns = tag.Select(t => new WildcardPattern(t, WildcardOptions.IgnoreCase)).ToList();
            files.SetTagged(files.Entries.Where(f => patterns.Any(p => p.IsMatch(f.Name))), true);
            if (expand)
            {
                Expand(true);
            }

            if (execute)
            {
                // -Run: each line typed at the prompt of a console of its own
                // on this drive (the first is the drive's console, then as X),
                // a few seconds apart so each is running before the next opens.
                var lines = run.Length > 0 ? run : [""];
                for (var i = 0; i < lines.Length; i++)
                {
                    var target = i == 0 ? ConsoleFor(active) : NewConsole(active);
                    target.TypedAhead.AddRange(lines[i].Select(c => new KeyInput(KeyCode.Character, c)));
                    if (lines[i].Length > 0)
                    {
                        target.TypedAhead.Add(new KeyInput(KeyCode.Enter));
                    }

                    var delay = TimeSpan.FromSeconds(4 * i);
                    ui.Post(async () =>
                    {
                        await Task.Delay(delay);
                        Guarded("eXecute", () => ExecuteAsync(target));
                    });
                }
            }
        });
        // The clock in the taskbar.
        using var clock = new Timer(_ => ui.Post(() => { }), null, 1000, 1000);
        using var stop = new CancellationTokenSource();
        var reader = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                var input = await term.ReadInputAsync(stop.Token);
                if (Environment.GetEnvironmentVariable("PWRZTREE_INPUT_LOG") is { } inputLog)
                {
                    System.IO.File.AppendAllText(inputLog, $"{DateTime.Now:HH:mm:ss.fff} {(reading ? "prompt " : string.Empty)}{input}{Environment.NewLine}");
                }

                if (reading && promptInput is { } feed && readCancel is { IsCancellationRequested: false })
                {
                    if (input is KeyInput key)
                    {
                        feed.Feed(key); // the prompt has the keyboard
                        continue;
                    }

                    if (input is MouseInput click)
                    {
                        if (consoleArea.Contains(click.Row, click.Column) || click.Action is MouseAction.Move or MouseAction.Release)
                        {
                            continue; // PSReadLine has no mouse; the console's own area keeps the prompt
                        }

                        readCancel?.Cancel(); // a click elsewhere: the line waits in PSReadLine, the UI gets the click
                        feed.ReleaseInterruptedRead();
                    }
                }

                if (input is KeyInput { Key: KeyCode.Character, Character: 'c', Modifiers: KeyModifiers.Control } && current is { Prompt.IsRunning: true, Pane.IsRunning: false } stopping)
                {
                    stopping.Prompt.Stop(); // Ctrl-C stops the command of the console last used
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
            readCancel?.Cancel(); // a prompt still reading ends
            foreach (var closing in AllConsoles().ToList())
            {
                CloseConsole(closing); // a command still running is stopped, as closing a console tab does
            }

            promptInput?.Dispose();
            foreach (var drive in drives)
            {
                drive.Live.Dispose();
            }

            if (!cursorHidden)
            {
                mouse.Dispose(); // the hidden cursor was given back to a prompt
            }
            else if (hiddenNewest)
            {
                hidden.Dispose();
                mouse.Dispose();
            }
            else
            {
                mouse.Dispose();
                hidden.Dispose();
            }
        }

        stop.Cancel();
        try { reader.Wait(1000); } catch (AggregateException) { }
    }
}
'@

try {
    [LiveTreeDemo]::Run($ExecutionContext.SessionState, (Resolve-Path $Sandbox).ProviderPath, $Select, $Expand.IsPresent, $Tag, $Execute.IsPresent, $TaskBar, $loadProfile, $Run)
}
finally {
    Get-Job | Remove-Job -Force -ErrorAction SilentlyContinue
    Remove-Item $Sandbox, $shadow -Recurse -Force -ErrorAction SilentlyContinue
}
