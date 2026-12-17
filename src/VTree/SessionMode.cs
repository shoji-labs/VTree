using System.Collections;
using System.Globalization;
using System.Management.Automation;
using System.Management.Automation.Language;
using ShojiTty.Hosting;
using ShojiTty.Markdown;
using ShojiTty.Pty;
using ShojiTty.Syntax;
using ShojiTty.Terminal;
using VTree.Controls;
using ShojiTty.Controls;

namespace VTree;

/// <summary>
/// VTree's session mode (CLAUDE.md, "Interaction model"): the whole UI,
/// run on the user's pipeline thread, which becomes the UI thread until the
/// user leaves. It starts at the user's <c>$PWD</c> and leaves the session
/// wherever the UI was, so the prompt that follows is already there.
/// </summary>
/// <remarks>
/// <para>
/// Three threads (CLAUDE.md, "The UI thread never runs commands"): an input
/// thread reads the terminal; this one dispatches and renders; each eXecute
/// console runs its commands on its own. The UI thread never waits for a
/// command: eXecute and Edit are coroutines that await their console.
/// </para>
/// <para>
/// Entered from the hotkey (<see cref="SessionHotKey"/>), or by calling
/// <see cref="Run"/> on the user's pipeline thread (the demo does).
/// </para>
/// </remarks>
public sealed class SessionMode : IDisposable
{
    private const string LoadingProfile = "loading your profile for the console…";

    // Drives shown as a list, not a tree (user: "env: should use a list view;
    // registry can still use a TreeView; variables and functions can use a
    // TreeView"). Data, so it can change.
    private static readonly HashSet<string> ListProviders = new(StringComparer.OrdinalIgnoreCase) { "Environment" };

    private static SessionMode? _running;

    private readonly SessionState _session;
    private readonly SessionModeOptions _options;
    private readonly Application _app; // the terminal, the UI thread, the input thread, frames
    private readonly ShojiTty.Terminal.Terminal _term;
    private readonly UiThread _ui;
    private readonly TagSet _tags;
    // Smaller than this, the windows cannot be laid out: the screen says so instead.
    private static readonly TerminalSize MinimumSize = new(40, 10);

    private TerminalSize _size; // follows the console's window (OnResized)
    private readonly Screen _screen;
    private readonly ProviderSpace _space = new();
    private readonly ProviderTreeSource _source;
    private readonly InfoSections _sections;
    private ConsoleSpace? _configSpace; // where configuration files are read (themes, settings, the menu), off the UI thread
    private IReadOnlyList<Theme> _themes = [];
    private readonly PSItemListModel _itemList;
    private readonly PSItemListView _itemView;
    // A click on Info activates it (focus scopes, as in WinUI). No frame of
    // its own: the window's title bar and the border beside it are its edges.
    private readonly InfoPanel _panel = new() { IsFocusable = true, Framed = false };
    private readonly SplitContainer _treeSlot = new(SplitOrientation.Rows); // holds the active drive's tree view
    private readonly SplitContainer _directory = new(SplitOrientation.Rows); // the Directory window's content: the tree above the item list
    private readonly Window _treeWindow;
    // A grid with a grid inside (user, 2026-10-29): the tiles have two cells,
    // the browser's and the programs' (eXecute consoles, editors), the second
    // beside the first on a wide screen, else below it (ArrangeTiles). The
    // browser's cell holds the Directory window and Info, side by side, and
    // the viewer covers them there, never a console.
    private readonly Grid _browse = new() { ColumnDefinitions = "*,22" }; // the Directory window and Info
    private readonly Grid _tiles = new(); // _browse (and the viewer over it), then the program windows
    private bool? _wide; // how the tiles were last arranged
    private readonly HashSet<Window> _programs = []; // the windows of the programs' cell (consoles, editors)
    private readonly CommandMenu _menu = new();
    private readonly Desktop _desktop;
    private readonly FolderPrompts _prompts;
    private readonly List<LoggedDrive> _drives = [];
    private readonly CancellationTokenSource _stop = new();

    private string _status;
    private bool _expanded;
    private readonly ReadOnlyDrives _readOnly = new();
    private LoggedDrive? _active;

    private ScrollRegion? _region; // the reading console's (opened after the application's scopes, closed before them)

    // E's editor, and x's consoles.
    private PaneSession? _editing;
    private Window? _editWindow;
    private Action? _endEdit; // ends an edit made in the viewer's place (its own console, or its program)
    private bool _lineNumbers; // the text viewer shows line numbers (L), kept for the next file
    private bool _syntaxColors = true; // the text viewer colours source code (U), kept for the next file
    private (string Key, SyntaxCatalog Catalog)? _syntax; // the grammars, for the associations they were made with
    private DriveConsole? _current; // the console whose prompt is open, or was last
    private volatile bool _reading; // a console's prompt is reading (PSReadLine owns the cursor)
    private PromptInput? _promptInput;
    private CancellationTokenSource? _readCancel;
    private DriveConsole? _promptAgain; // its read was interrupted by a resize: read again at once
    private Rect _consoleArea; // the reading console's interior, for the input thread
    private Task _lastRead = Task.CompletedTask; // PSReadLine is one per process: a read starts after the last one has ended

    // V's viewer: one at a time, full screen; for a file with records, the
    // other view of it (raw text, or its tree or grid) waits for R.
    private Element? _viewer; // a ViewerView, DataTreeView or GridView
    private Element? _otherViewer;
    private Window? _viewWindow;
    private readonly List<IDisposable> _viewed = []; // what the views read: their models, record streams
    private ConsoleSpace? _viewerSpace; // where the viewer for a file is chosen (Viewers.psd1 at every level), off the UI thread

    // Pictures (CLAUDE.md, "Images in the viewer"): a file whose viewer
    // shows images has its picture at the Info panel's foot while it has the
    // cursor (a video plays there, a frame a second), and full screen on V.
    private const double PreviewFps = 1;
    private const double ViewFps = 5;
    private static readonly TimeSpan PreviewDelay = TimeSpan.FromMilliseconds(150); // the cursor rests first: holding Down reads nothing
    private readonly ImageView _preview = new() { IsVisible = false };
    private readonly ImageFeed _previewFeed;
    private readonly ThumbnailFeed _thumbnails; // the file window's thumbnails format (Alt+F)
    private ImageFeed? _viewFeed;
    private string? _previewWanted; // the file under the cursor
    private DateTime _previewSince; // since when
    private string? _previewChecked; // the file whose viewer was looked up

    // F11, [ ], Alt+Left/Right: ZTW's bookmarks (spec §1.3.5), the session's
    // last 10 folders, newest first; _bookmarkAt is where [ and ] are in it.
    private const int BookmarkCount = 10;
    private readonly MemoryHistoryStore _bookmarks = new();
    private int? _bookmarkAt;

    // C, M, R: item operations as thread jobs; their progress on the status
    // line, the tree, the drives' menus and the terminal's indicator.
    private readonly List<ItemOperation> _operations = [];
    private readonly ThreadJobs _threadJobs;
    private readonly OperationIndicator _indicator;
    private ItemOperation? _statusOperation; // the operation _status describes, which colours it
    private (string Text, Task Work)? _statusWork; // a read _status describes: its ring turns while the text is still shown
    private PromptBar? _prompt; // an item prompt in the command menu's place
    private bool _consoleHasScreen; // a console prompt of the older kind reads at the bottom (EnterPrompt): no command menu
    private bool _paneMoved; // a pane moved or resized in the last layout (its scroll region follows)

    // The process's own consoles (Windows): the real
    // terminal is reached only through the takeover, and the process is on
    // the backstage console when no eXecute console needs it.
    private readonly ConsoleTakeover? _takeover;
    private readonly HostedConsole? _backstage;

    // F, Alt-S, B / S / G: what the file window lists.
    private readonly ProviderPSItemSource _itemSource;
    private PSItemSpec? _lastSpec; // Ctrl-F switches between it and everything

    // The Jobs entry on the taskbar: the user's Get-Job, read once a second.
    private readonly HashSet<Guid> _acknowledged = [];
    private readonly Dictionary<Guid, ItemOperation> _watched = []; // jobs seen running, for the terminal's indicator
    private List<Job> _jobs = [];
    private long _jobsReadAt;

    private SessionMode(SessionState session, SessionModeOptions options)
    {
        _session = session;
        _options = options;

        // The terminal: on Windows the process takes its console over and the
        // real terminal is reached only through the takeover's streams (the
        // process lives on consoles of its own); elsewhere, until the Unix
        // takeover is in the module, the process's console.
        _takeover = OperatingSystem.IsWindows() ? StartTakeover() : null;
        ITerminalOutput output = _takeover is { } own ? new StreamTerminalOutput(own.Terminal) : new ConsoleTerminalOutput();
        if (Environment.GetEnvironmentVariable("VTREE_OUTPUT_LOG") is { } outputLog)
        {
            output = new TeeTerminalOutput(output, outputLog);
        }

        ITerminalInput input = _takeover is { } ownInput ? new StreamTerminalInput(ownInput.TerminalInput) : new ConsoleTerminalInput();
        _app = new Application(new ApplicationOptions
        {
            Name = "VTree",
            Output = output,
            Input = input,
            WindowSize = WindowSize, // when the process lives on its own consoles, the real one's size comes through the takeover
            Mouse = MouseTracking.Drag, // the borders between windows are dragged with the mouse
            MinimumSize = MinimumSize,
        });
        _term = _app.Terminal;
        _ui = _app.Ui;
        _screen = _app.Screen;
        _size = _app.Size;
        var (columns, rows) = (_size.Width, _size.Height);
        if (_takeover is { } takeover)
        {
            // From now on the process (and whatever it starts) is on a console
            // of its own: the backstage one until a console prompt opens.
            takeover.Switched += (s, e) =>
            {
                if (ConsoleCaches.Refresh() is { } why)
                {
                    _status = why;
                }
            };
            takeover.Interrupted += (s, e) => AllConsoles().FirstOrDefault(c => c.Hosted is not null && c.Hosted == takeover.Attached)?.Prompt?.Stop();
            _backstage = takeover.NewConsole(columns, rows);
            _ = _backstage.Output.CopyToAsync(Stream.Null); // drained: nothing shows what lands here
            takeover.Attach(_backstage);
        }

        // $Tagged: the tags, a live variable of the session; a change made
        // anywhere (the prompt, a script, another thread) redraws.
        _tags = TagSet.Install(session, out var tagWarning);
        _tags.Changed += (s, e) => _ui.Post(() => { });
        _status = tagWarning ?? "";
        _source = new ProviderTreeSource(session, _space);
        _sections = new InfoSections(session, StartProfileSpace) // the item is read there, off the UI thread
        {
            LeafTotalsOf = path => _source.TotalsOf(path), // ZTW's statistics, as the tree counted them
            TaggedTotals = TaggedTotals,
        };

        // The file window: the cursor folder's items, read through the provider.
        _itemSource = new ProviderPSItemSource(session, _space);
        _itemList = new PSItemListModel(_itemSource) { Tags = _tags };
        _itemView = new PSItemListView(_itemList) { ShowCursor = false, Links = entry => ItemInfo.LinkFor(entry.Data) };
        var fileController = new PSItemListController(_itemView);
        _itemList.Changed += (s, e) =>
        {
            foreach (var entry in _itemList.Entries)
            {
                _sections.Invalidate(entry.Path);
            }
        };
        fileController.Activated += (s, e) => Expand(false);

        // The desktop: the taskbar, tiled windows (the Directory window and
        // Info on its right), ZTW's command menu as its footer. Windows cannot
        // be moved; the borders between them can be dragged. The file window
        // is a control inside the Directory window, as in ZTW.
        _directory.Add(_treeSlot, 0);
        _directory.Add(_itemView, Math.Max(4, (_size.Height - 6) * 2 / 5));
        _treeWindow = new Window(_directory, "Directory") { TaskTitle = "Directory" };
        var infoWindow = new Window(_panel, "Info") { TaskTitle = "Info" };
        _panel.Preview = _preview;
        _previewFeed = new ImageFeed(_preview, _ui, PreviewFps);
        _previewFeed.Failed += (s, message) => _status = message;
        _thumbnails = new ThumbnailFeed(_ui, ViewerForAsync);
        _thumbnails.Failed += (s, message) => _status = message;
        _itemView.Thumbnails = _thumbnails;
        _browse.Add(_treeWindow, 0, 0);
        _browse.Add(infoWindow, 0, 1);
        _tiles.Add(_browse, 0, 0);
        _desktop = _screen.Add(new Desktop(_tiles)
        {
            Bounds = new Rect(0, 0, _size.Height, _size.Width),
            Footer = _menu,
            FooterRows = 3,
            BarPosition = options.TaskBar,
            RightBorder = true, // ZTW frames the screen's right edge
        });
        _desktop.Track(_treeWindow);
        _desktop.Track(infoWindow);
        _desktop.MoreEntries = () => DriveEntries().Concat(JobsEntry());
        _desktop.CloseRequested += OnCloseRequested;
        _desktop.Restored += OnRestored;

        // Folder decorations from the user's prompt, for every logged tree,
        // rendered off the UI thread in a space that loaded the user's
        // profiles (their prompt: oh-my-posh's...); a frame follows each.
        _prompts = new FolderPrompts(session, StartProfileSpace);
        _prompts.Failed += (s, e) => _status = $"prompt failed in {e.Path}: {e.Error.Message}";
        _prompts.Rendered += (s, e) => _ui.Post(() => { });

        _screen.Navigate += OnNavigate;
        _screen.SelectionCopied += SayCopied;
        BindCommands();
        _ui.Post(LoadThemeSoon); // read off the UI thread once it runs; the first frames have the built-in theme
        _ui.Post(LoadViewerSettingsSoon);
        _threadJobs = new ThreadJobs(_space);
        _indicator = new OperationIndicator(_term);

        // Each batch of UI work ends with a frame (Application): the windows
        // take what the models say, the layout follows, and a prompt that is
        // reading keeps its cursor.
        _app.InputHandler = HandleInputAsync;
        _app.Rendering += (s, e) => ComposeFrame();
        _app.Arranged += (s, e) => FollowArranged();
        _app.Rendered += (s, e) => FollowRendered();
        _app.PresentScope = PromptFrame;
        _app.Resized += OnResized;
        _app.Repainting += (s, e) => InterruptPromptForRepaint();
        _app.Repainted += (s, e) => RelayoutPanes();
    }

    private TerminalSize WindowSize()
    {
        var (columns, rows) = _takeover?.TerminalSize ?? (Console.WindowWidth, Console.WindowHeight);
        return new TerminalSize(columns, rows);
    }

    /// <summary>Whether the UI is running (the hotkey then leaves it).</summary>
    public static bool IsRunning => _running is not null;

    // The relay is this pwsh again, loading ShojiTty.Pty from where this
    // process loaded it, left on the real console while this one moves off it.
    private static ConsoleTakeover StartTakeover()
    {
        var pty = typeof(ConsoleTakeover).Assembly.Location.Replace("'", "''", StringComparison.Ordinal);
        var pwsh = Environment.ProcessPath ?? "pwsh";
        return ConsoleTakeover.Start(pipe => new PtyStartInfo(pwsh, ["-NoProfile", "-NonInteractive", "-NoLogo", "-Command", $"Add-Type -LiteralPath '{pty}'; [ShojiTty.Pty.ConsoleRelay]::Run('{pipe}')"]));
    }

    /// <summary>
    /// Runs the UI on this thread, the user's pipeline thread, until the user
    /// leaves. The session's location is then the UI's.
    /// </summary>
    public static void Run(SessionState session, SessionModeOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (_running is not null)
        {
            throw new InvalidOperationException("VTree is already running in this process.");
        }

        options ??= new SessionModeOptions();
        var startup = options.ReturnTo ?? session.Path.CurrentLocation.Path;
        string? leaveAt;
        using (var mode = new SessionMode(session, options))
        {
            _running = mode;
            try
            {
                mode.Loop();
            }
            finally
            {
                _running = null;
            }

            leaveAt = mode._quitToStartup ? startup : null;
        }

        if (leaveAt is not null)
        {
            // Quit, as ZTreeWin's: back to the startup location (Alt+Q and the hotkey stay where the UI is).
            session.Path.SetLocation(leaveAt);
        }
    }

    /// <summary>Leaves the running UI, from any thread (the hotkey pressed at an eXecute prompt).</summary>
    public static void Leave() => _running?._ui.Post(() => _running?._ui.Exit());

    /// <summary>Whether this pwsh was started with <c>-NoProfile</c>.</summary>
    public static bool StartedWithoutProfile() =>
        Environment.GetCommandLineArgs().Any(a => a.Equals("-NoProfile", StringComparison.OrdinalIgnoreCase) || a.Equals("-nop", StringComparison.OrdinalIgnoreCase));

    // A runspace on its own thread with the user's profiles loaded (their
    // prompt, their format views), where folder prompts and the Info panel's
    // items are read off the UI thread; each user of one makes its own.
    private ConsoleSpace StartProfileSpace() => ConsoleSpace.Start(_session, tags: null, _options.LoadProfile);

    /// <inheritdoc/>
    public void Dispose()
    {
        _readCancel?.Cancel(); // a prompt still reading ends
        foreach (var closing in AllConsoles().ToList())
        {
            CloseConsole(closing); // a command still running is stopped, as closing a console tab does
        }

        _promptInput?.Dispose();
        _prompts.Dispose();
        _sections.Dispose();
        _thumbnails.Dispose();
        _viewerSpace?.Dispose();
        _configSpace?.Dispose();
        DisposeViewed();
        foreach (var drive in _drives)
        {
            drive.Sync?.Dispose();
            drive.Live.Dispose();
        }

        // Session scopes close in the order they were last opened, newest
        // first: the console's region, then the application's.
        _region?.Dispose();
        _stop.Cancel();
        _itemList.Dispose();
        _space.Dispose();
        _app.Dispose(); // the screen given back, the closing frames in one write
        _takeover?.Dispose(); // after the terminal's last frame: back on the real console
        _stop.Dispose();
        _readCancel?.Dispose();
    }

    internal static StringComparison PathComparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private TreeView View => _active!.View;

    private IEnumerable<DriveConsole> AllConsoles() => _drives.SelectMany(d => d.Consoles);

    private void Loop()
    {
        // The drive of $PWD, its root (or the one asked for) logged and the way down to $PWD.
        var location = _session.Path.CurrentLocation;
        var drive = location.Drive ?? throw new InvalidOperationException($"VTree starts on a drive; '{location.Path}' has none.");
        var started = Log(drive, _options.Root ?? DriveRoot(drive), follow: false);
        _ui.Post(() => Guarded("Start", () => StartAsync(started, location.Path)));

        using var clock = new Timer(_ => _ui.Post(() => { }), null, 1000, 1000); // the clock in the taskbar
        try
        {
            _app.Run(); // the size is polled there (rule 3), the rings turn by their own timers (BusyRing)
        }
        finally
        {
            _stop.Cancel();
        }
    }

    private async Task StartAsync(LoggedDrive drive, string path)
    {
        // What the terminal answered it can do (the application asked before
        // anything ran): synchronized output, so a frame shows only when
        // complete; Sixel, else pictures are half blocks.
        var caps = _app.Capabilities;
        if (!caps.Answered)
        {
            Say("terminal did not answer its capability queries");
        }
        else if (!caps.SynchronizedOutput)
        {
            Say("this terminal has no synchronized output: frames may tear");
        }

        _preview.Sixel = caps.Sixel;
        _preview.CellPixels = caps.CellPixelSize ?? _preview.CellPixels;
        _itemView.Sixel = _preview.Sixel;
        _itemView.CellPixels = _preview.CellPixels;

        var model = drive.Model;
        if (_options.LogBranch)
        {
            await model.LogBranchAsync(model.Root);
        }

        var start = await model.RevealAsync(path, PathComparison);
        await model.LogAsync(start); // the folder VTree starts in is logged, as ZTW logs its own
        drive.View.MoveTo(start);
        Follow(drive); // $PWD follows the cursor from here on, not before (it would have gone to the root)
        await _itemList.LoadAsync(start.Item.Path);
        var patterns = _options.Tag.Select(t => new WildcardPattern(t, WildcardOptions.IgnoreCase)).ToList();
        if (patterns.Count > 0)
        {
            _itemList.SetTagged(_itemList.Entries.Where(f => patterns.Any(p => p.IsMatch(f.Name))), true);
        }

        if (_options.CopyTaggedTo is { Length: > 0 } copyTo && _tags.Count > 0)
        {
            var tagged = _tags.Select(o => o.Properties["PSPath"]?.Value as string).OfType<string>().ToList();
            Guarded("COPY", () => CopyAsync("COPY", tagged, TaggedSubject(tagged.Count), asLine: null, copyTo, move: false));
        }

        if (_options.Expand)
        {
            Expand(true);
        }

        if (_options.View is { Length: > 0 } viewed)
        {
            if (_itemList.Entries.FirstOrDefault(f => f.Name.Equals(viewed, PathComparison)) is { } entry)
            {
                await ViewAsync(entry);
                if (_options.Search is { Length: > 0 } search && _viewer is ViewerView text)
                {
                    await text.Model.SearchAsync(search, forward: true, SearchStart.Edge);
                }
            }
            else
            {
                Say($"no file '{viewed}' here to view");
            }
        }

        if (_options.Play.Count > 0)
        {
            PlayFailure = null;
            var steps = PlayScript.Parse(_options.Play); // a bad line says so before anything plays
            _ = Task.Run(() => PlayAsync(steps));
        }

        if (_options.Execute)
        {
            // Run: each line typed at the prompt of a console of its own on
            // this drive (the first is the drive's console, then as X), a few
            // seconds apart so each is running before the next opens.
            var lines = _options.Run.Count > 0 ? _options.Run : [""];
            for (var i = 0; i < lines.Count; i++)
            {
                var target = i == 0 ? ConsoleFor(drive) : NewConsole(drive);
                target.TypedAhead.AddRange(lines[i].Select(c => new KeyInput(KeyCode.Character, c)));
                if (lines[i].Length > 0)
                {
                    target.TypedAhead.Add(new KeyInput(KeyCode.Enter));
                }

                var delay = TimeSpan.FromSeconds(4 * i);
                _ui.Post(async () =>
                {
                    await Task.Delay(delay);
                    Guarded("eXecute", () => ExecuteAsync(target));
                });
            }
        }
    }

    // Puts a message before the status line's current one.
    private void Say(string message) => _status = _status.Length > 0 ? message + " · " + _status : message;

    /// <summary>
    /// A drive's root as a location: <c>C:\</c>, <c>HKCU:\</c>, <c>Env:\</c>;
    /// on Linux and macOS the file system's drive is named <c>/</c> and is
    /// its root, <c>/</c> (<c>/:/</c> does not exist).
    /// </summary>
    internal static string DriveRoot(PSDriveInfo drive) =>
        IsRootNamed(drive) ? drive.Root : drive.Name + ":" + drive.Provider.ItemSeparator;

    /// <summary>A drive as the UI names it: <c>C:</c>, <c>HKCU:</c>, or <c>/</c> on Linux and macOS.</summary>
    internal static string DriveLabel(PSDriveInfo drive) => IsRootNamed(drive) ? drive.Name : drive.Name + ":";

    // The drive whose name is its root: "/" on Unix.
    private static bool IsRootNamed(PSDriveInfo drive) => drive.Name == drive.Root;

    // Where each input goes, typed (the application's input thread) or played
    // (PlayAsync): off the UI thread, since feeding a prompt and stopping a
    // command cannot wait for it.
    private async Task HandleInputAsync(InputEvent input)
    {
        if (Environment.GetEnvironmentVariable("VTREE_INPUT_LOG") is { } inputLog)
        {
            await File.AppendAllTextAsync(inputLog, $"{DateTime.Now:HH:mm:ss.fff} {(_reading ? "prompt " : string.Empty)}{input}{Environment.NewLine}");
        }

        if (_reading && _promptInput is { } feed && _readCancel is { IsCancellationRequested: false } reading)
        {
            if (input is KeyInput key)
            {
                feed.Feed(key); // the prompt has the keyboard
                return;
            }

            if (input is MouseInput click)
            {
                if (_consoleArea.Contains(click.Row, click.Column) || click.Action is MouseAction.Move or MouseAction.Release)
                {
                    return; // PSReadLine has no mouse; the console's own area keeps the prompt
                }

                await reading.CancelAsync(); // a click elsewhere: the line waits in PSReadLine, the UI gets the click
                feed.ReleaseInterruptedRead();
            }
        }

        if (input is KeyInput { Key: KeyCode.Character, Character: 'c', Modifiers: KeyModifiers.Control } && _current is { Prompt.IsRunning: true, Pane.IsRunning: false } stopping)
        {
            stopping.Prompt.Stop(); // Ctrl-C stops the command of the console last used
            return;
        }

        _app.Dispatch(input);
    }

    /// <summary>Why the last session's played keys stopped (<see cref="PlayScript"/>'s <c>expect</c>), or null.</summary>
    public static string? PlayFailure { get; private set; }

    // Whether the text appears on screen within PlayScript.ExpectTimeout (read on the UI thread).
    private async Task<bool> ShowsAsync(string text)
    {
        var deadline = DateTime.UtcNow + PlayScript.ExpectTimeout;
        while (DateTime.UtcNow < deadline)
        {
            if (await _ui.InvokeAsync(() => text.Split('|').Any(ScreenShows)))
            {
                return true;
            }

            await Task.Delay(100, _stop.Token);
        }

        return false;
    }

    // PlayScript's zoom: the recorder is told which rectangle to magnify
    // ("row column height width screenRows screenColumns", in cells), or "off".
    private async Task<bool> ZoomAsync(string target)
    {
        if (_options.PlaySignals is not { } folder)
        {
            return true; // nobody records: nothing to tell
        }

        string? text = target.Equals("off", StringComparison.OrdinalIgnoreCase)
            ? "off"
            : await _ui.InvokeAsync(() => ZoomRectOf(target) is { } r ? FormattableString.Invariant($"{r.Row} {r.Column} {r.Height} {r.Width} {_size.Height} {_size.Width}") : null);
        if (text is null)
        {
            return false;
        }

        await File.WriteAllTextAsync(Path.Combine(folder, "zoom"), text, _stop.Token);
        return true;
    }

    // A zoom target's rectangle on screen: a window by title (/title its title
    // bar, /status its last two rows, /top N its first N rows), or the footer,
    // taskbar, files, tree; a+b is the rectangle around both (two things that
    // should be seen together: $Tagged.Count at the prompt and the panel's count).
    private Rect? ZoomRectOf(string target)
    {
        Rect? around = null;
        foreach (var one in target.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (ZoomRectOfOne(one) is not { } rect)
            {
                return null;
            }

            around = around is { } sofar ? Around(sofar, rect) : rect;
        }

        return around;
    }

    private static Rect Around(Rect a, Rect b)
    {
        var (row, column) = (Math.Min(a.Row, b.Row), Math.Min(a.Column, b.Column));
        return new Rect(row, column, Math.Max(a.Bottom, b.Bottom) - row, Math.Max(a.Right, b.Right) - column);
    }

    // "View/status/left 100": the area, then each part in turn narrows it.
    private Rect? ZoomRectOfOne(string target)
    {
        var parts = target.Split('/', StringSplitOptions.TrimEntries);
        var name = parts[0];
        var area = name.ToLowerInvariant() switch
        {
            "footer" => _desktop.Footer is { IsVisible: true } footer ? footer.ScreenBounds : (Rect?)null,
            "taskbar" => _desktop.TaskBar.ScreenBounds,
            "files" => _itemView.IsVisible ? _itemView.ScreenBounds : null,
            "tree" => View.IsVisible ? View.ScreenBounds : null,
            _ => DragTarget(name) is Window window ? window.ScreenBounds : null,
        };
        return area is { } at ? parts.Skip(1).Aggregate(at, PartOf) : null;
    }

    // A part of an area: title (its first row), status (its last two rows),
    // top N (its first N rows), left N (its first N columns: where the text
    // of a full-width line is; a full-width area could not be magnified).
    private static Rect PartOf(Rect at, string part)
    {
        if (CountAfter(part, "top ") is { } rows)
        {
            return at with { Height = Math.Min(rows, at.Height) };
        }

        if (CountAfter(part, "left ") is { } columns)
        {
            return at with { Width = Math.Min(columns, at.Width) };
        }

        return part.ToLowerInvariant() switch
        {
            "title" => at with { Height = 1 },
            "status" => at with { Row = at.Row + Math.Max(0, at.Height - 2), Height = Math.Min(2, at.Height) },
            _ => at,
        };
    }

    // "top 4" → 4 after "top ", else null.
    private static int? CountAfter(string part, string word) =>
        part.StartsWith(word, StringComparison.OrdinalIgnoreCase) && int.TryParse(part.AsSpan(word.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var count)
            ? count
            : null;

    // PlayScript's select: the file window's cursor to the item of that name.
    private bool SelectItem(string name)
    {
        var index = _itemList.Entries.ToList().FindIndex(e => e.Name.Equals(name, PathComparison));
        if (index >= 0)
        {
            _itemView.MoveTo(index);
        }

        return index >= 0;
    }

    // PlayScript's drag: press on the border before the target, move it cells
    // along the split, a few cells at a time, release: the user's own gesture.
    private async Task<bool> DragAsync(string target, int cells)
    {
        const int steps = 8;
        if (await _ui.InvokeAsync(() => BorderOf(target)) is not { } border)
        {
            return false;
        }

        var (row, column, rows) = border;
        await HandleInputAsync(new MouseInput(MouseAction.Press, MouseButton.Left, row, column));
        for (var step = 1; step <= steps; step++)
        {
            var moved = cells * step / steps;
            await HandleInputAsync(new MouseInput(MouseAction.Move, MouseButton.Left, rows ? row + moved : row, rows ? column : column + moved));
            await Task.Delay(40, _stop.Token);
        }

        await HandleInputAsync(new MouseInput(MouseAction.Release, MouseButton.Left, rows ? row + cells : row, rows ? column : column + cells));
        return true;
    }

    // Where the border before an element is on screen, and whether it moves
    // by rows (a stacked split) or columns. The nearest split in which the
    // element (or its window) is not the first child decides.
    private (int Row, int Column, bool Rows)? BorderOf(string target)
    {
        for (var child = DragTarget(target); child?.Parent is { } parent; child = parent)
        {
            if (parent is SplitContainer split && IsAfterTheFirst(split, child))
            {
                return BorderBefore(split, child);
            }

            if (parent is Grid grid && BorderBefore(grid, child) is { } border)
            {
                return border;
            }
        }

        return null;
    }

    // In a grid: the column before it, else the row above it (a window's title bar).
    private static (int Row, int Column, bool Rows)? BorderBefore(Grid grid, Element child)
    {
        var at = child.ScreenBounds;
        if (!child.IsVisible)
        {
            return null;
        }

        if (grid.ColumnSizes.Take(Grid.GetColumn(child)).Any(size => size > 0))
        {
            return (at.Row + (at.Height / 2), at.Column - 1, false);
        }

        if (grid.RowSizes.Take(Grid.GetRow(child)).Any(size => size > 0))
        {
            return (child is Window ? at.Row : at.Row - 1, at.Column + (at.Width / 2), true);
        }

        return null;
    }

    // "Files" is the file list under the tree; anything else a window, by its title.
    private Element? DragTarget(string target)
    {
        if (target.Equals("Files", StringComparison.OrdinalIgnoreCase))
        {
            return _itemView;
        }

        return _desktop.Windows.FirstOrDefault(w => w.IsVisible && (w.TaskTitle ?? w.Title).StartsWith(target, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsAfterTheFirst(SplitContainer split, Element child) =>
        child.IsVisible && split.Children.Count > 0 && split.Children[0] != child;

    // Side by side: the column before it. Stacked: a window's title bar, else the row above it.
    private static (int Row, int Column, bool Rows) BorderBefore(SplitContainer split, Element child)
    {
        var at = child.ScreenBounds;
        if (split.Orientation == SplitOrientation.Columns)
        {
            return (at.Row + (at.Height / 2), at.Column - 1, false);
        }

        var row = child is Window ? at.Row : at.Row - 1;
        return (row, at.Column + (at.Width / 2), true);
    }

    // Whether the text is on screen: on a row of the last frame, or in what a
    // console's program drew lately (its pane is the program's, not the frame's).
    private bool ScreenShows(string text) =>
        Enumerable.Range(0, _app.Frame.Height).Any(row => _app.Frame.RowText(row).Contains(text, StringComparison.Ordinal))
        || ConsolePanes().Any(pane => pane.RecentText().Contains(text, StringComparison.Ordinal));

    private IEnumerable<PaneSession> ConsolePanes() =>
        _drives.SelectMany(d => d.Consoles).Select(c => c.Pane).OfType<PaneSession>();

    // SessionModeOptions.Play: the keys of a recorded demo, as if typed.
    private async Task PlayAsync(List<PlayStep> steps)
    {
        foreach (var step in steps)
        {
            if (step.Caption is { } caption)
            {
                _ui.Post(() => _status = caption);
            }

            if (step.Signal is { } signal && _options.PlaySignals is { } folder)
            {
                await File.WriteAllTextAsync(Path.Combine(folder, signal.Name), signal.Text, _stop.Token);
            }

            if (step.Zoom is { } zoom && !await ZoomAsync(zoom))
            {
                PlayFailure = $"play stopped: nothing on screen is '{zoom}' to zoom on";
                _ui.Post(_ui.Exit);
                return;
            }

            if (step.Select is { } name && !await _ui.InvokeAsync(() => SelectItem(name)))
            {
                PlayFailure = $"play stopped: no item '{name}' in the item list";
                _ui.Post(_ui.Exit);
                return;
            }

            if (step.Drag is { } drag && !await DragAsync(drag.Target, drag.Cells))
            {
                PlayFailure = $"play stopped: no window '{drag.Target}' with a border to drag";
                _ui.Post(_ui.Exit);
                return;
            }

            if (step.Expect is { } expected && !await ShowsAsync(expected))
            {
                PlayFailure = $"play stopped: '{expected}' never appeared on screen";
                _ui.Post(_ui.Exit); // nothing more is typed: it would run as commands
                return;
            }

            foreach (var key in step.Keys)
            {
                await HandleInputAsync(key);
                await Task.Delay(PlayScript.TypePace, _stop.Token);
            }

            await Task.Delay(step.Pause, _stop.Token);
        }
    }

    // Log (ZTW L): a drive's tree. The active one is in the Directory window,
    // and $PWD follows its cursor (rule 4), unless told not to yet. Without
    // `show` (the Browse window logging a drive) it is logged and on the
    // taskbar, and the Directory window stays where it is.
    private LoggedDrive Log(PSDriveInfo drive, string rootPath, bool follow = true, bool show = true)
    {
        if (_drives.FirstOrDefault(d => d.Drive.Name == drive.Name) is { } known)
        {
            if (show)
            {
                Show(known);
            }

            return known;
        }

        // A tree rooted below its drive (Get-Item foo | Enter-VTree) names its top by its whole path, as a drive's root is named.
        var top = rootPath == DriveRoot(drive) ? _source.UnreadItemFor(rootPath) : new TreeItem(rootPath, rootPath);
        var model = new TreeModel(_source, top); // its object is read off the UI thread
        _ui.Post(new RootRead(this, model).Start); // posted: Log may run before the UI does
        var treeView = new TreeView(model) { Decorations = DecorationFor, Links = node => ItemInfo.LinkFor(node.Item.Data) };
        var controller = new TreeController(treeView);
        controller.Keymap.Remove(new KeyInput(KeyCode.Character, ' ')); // Space tags here, not ZTW's Down
        var logged = new LoggedDrive(drive, model, treeView, new LiveTree(model, _ui));
        logged.Entry = new TaskBarEntry(DriveLabel(drive)) { Tag = logged, Menu = () => JobMenu(logged) };
        controller.Activated += (s, e) => Expand(true);
        treeView.CursorMoved += (s, e) =>
        {
            FollowItems(logged);
            logged.Live.Seen(treeView.Cursor);
        };
        model.Changed += (s, e) =>
        {
            CloseReleasedGraft(logged, e);
            if (e.Node == treeView.Cursor)
            {
                FollowItems(logged); // the cursor's folder was logged (Enter, +) or released (-)
            }
        };
        logged.Live.Refreshed += (s, e) =>
        {
            foreach (var node in e.Nodes)
            {
                _prompts.Invalidate(node);
                _sections.Invalidate(node);
                if (node == treeView.Cursor)
                {
                    FollowItems(logged, reread: true); // a job changed the folder shown
                }
            }
        };
        controller.ContextRequested += (s, e) => new ContextMenu(controller.MenuFor(e.Node).ToList()).Show(_screen, e.Row, e.Column);
        _drives.Add(logged);
        if (show)
        {
            Show(logged);
            if (follow)
            {
                Follow(logged);
            }
        }

        _ui.Post(async () =>
        {
            await model.LogAsync(model.Root);
            logged.Entry.State = ProgressState.Hidden;
        });
        return logged;
    }

    // $PWD follows the drive's tree cursor (rule 4), from now and on every move.
    private void Follow(LoggedDrive drive)
    {
        if (drive.Sync is null)
        {
            drive.Sync = new LocationSync(_session, drive.View); // moves $PWD to the cursor now
            drive.Sync.Failed += (s, e) => _status = $"could not go to {e.Path}: {e.Error.Message}";
            return;
        }

        try
        {
            _session.Path.SetLocation(drive.View.Cursor.Item.Path); // back on a drive logged before
        }
        catch (Exception ex) when (ex is RuntimeException or ArgumentException)
        {
            _status = $"could not go to {drive.View.Cursor.Item.Path}: {ex.Message}";
        }
    }

    private void Show(LoggedDrive drive)
    {
        if (_active != drive && drive.Sync is not null)
        {
            Follow(drive);
        }

        _active = drive;
        foreach (var shown in _treeSlot.Children.ToList())
        {
            _treeSlot.Remove(shown);
        }

        _treeSlot.Add(drive.View, 0);
        FollowItems(drive);
        if (IsList(drive))
        {
            Expand(true); // its items, full height; no tree
        }
        else
        {
            if (_expanded)
            {
                Expand(false);
            }

            _screen.Focus.Focus(drive.View);
        }
    }

    private static bool IsList(LoggedDrive drive) => ListProviders.Contains(drive.Drive.Provider.Name);

    // Enter on a folder: the expanded file window (ZTW Normal): the tree
    // steps aside; Enter or Esc brings it back.
    private void Expand(bool on)
    {
        if (!on && _active is not null && IsList(_active))
        {
            return; // a list drive has no tree to go back to
        }

        // ZTW's bookmarks: a folder is remembered on entering or leaving its Normal or Branch file window.
        if (_active is not null && _itemList.Scope is PSItemScope.Container or PSItemScope.Branch)
        {
            Bookmark(View.Cursor.Item.Path);
        }

        _expanded = on;
        _treeSlot.IsVisible = !on; // the files take the whole Directory window
        _itemView.ShowCursor = on;
        _screen.Focus.Focus(on ? _itemView : View);
        if (!on && _itemList.Scope != PSItemScope.Container)
        {
            _itemList.Clear(); // back from Branch, Showall or Global: the folder again
            FollowItems(_active!);
        }
    }

    // What the file list shows follows the active drive's tree cursor, as in
    // ZTW (user, 2026-10-28): a folder not logged (+) lists nothing until it
    // is logged (Enter, +), and releasing it (-) empties the list again. Only
    // the active drive's cursor counts: another drive's cursor moving (a cd
    // in its console) or its live tree refreshing never takes the one list
    // (both did, and the list lost its folder). `reread`: the folder changed.
    private void FollowItems(LoggedDrive drive, bool reread = false)
    {
        if (drive != _active || _itemList.Scope != PSItemScope.Container)
        {
            return;
        }

        var node = drive.View.Cursor;
        if (node.State == NodeState.Unlogged)
        {
            if (_itemList.State != PSItemListState.None || _itemList.Container is not null)
            {
                _itemList.Clear();
            }

            return;
        }

        if (reread || _itemList.Container != node.Item.Path || _itemList.State == PSItemListState.None)
        {
            _ = _itemList.LoadAsync(node.Item.Path);
        }
    }

    // A drive's taskbar menu: its tree first, then every job working on it,
    // each with its state light and progress; a failed build is red.
    private List<MenuItem> JobMenu(LoggedDrive drive)
    {
        var items = new List<MenuItem> { new($"Tree of {DriveLabel(drive.Drive)} ({drive.Drive.Root})", () => Show(drive)) { Key = 't' } };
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
                : percent is not null ? null
                : "running";
            var light = _desktop.TaskBar.LightOf(new TaskBarEntry(job.Name) { State = state, IsFinished = finished });
            items.Add(new MenuItem($"[{job.Id}] {job.Name}", () => _status = $"[{job.Id}] {job.Name}: {job.JobStateInfo.State}{(job.Error.Count > 0 ? " · " + job.Error[0] : "")}") { Light = light, Detail = detail, Progress = finished || state != ProgressState.Normal ? null : percent });
        }

        return items;
    }

    private static (ProgressState State, int? Percent, bool Finished) StateOf(Job job)
    {
        var percent = job.Progress.Count > 0 && job.Progress[^1].PercentComplete is var p and >= 0 ? p : (int?)null;
        return job.JobStateInfo.State switch
        {
            JobState.Failed or JobState.Stopped => (ProgressState.Error, percent, true),
            JobState.Completed when job.Error.Count > 0 => (ProgressState.Warning, percent, true),
            JobState.Completed => (ProgressState.Normal, 100, true),
            _ => (percent is null ? ProgressState.Indeterminate : ProgressState.Normal, percent, false),
        };
    }

    // The drive entries on the taskbar, each lit by its most severe job.
    private IEnumerable<TaskBarEntry> DriveEntries() => _drives.Select(d =>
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

    // The Jobs entry: every job in the user's Get-Job (VTree's and their
    // own), lit by the most severe; finished ones stay, in their result's
    // colour, until acknowledged (CLAUDE.md, "Jobs in the UI"). None: no entry.
    private IEnumerable<TaskBarEntry> JobsEntry()
    {
        var shown = _jobs.Where(j => !_acknowledged.Contains(j.InstanceId)).ToList();
        if (shown.Count == 0)
        {
            yield break;
        }

        var states = shown.Select(StateOf).ToList();
        var running = states.Where(s => !s.Finished).ToList();
        _jobsEntry.Title = running.Count > 0 ? $"Jobs {running.Count}/{shown.Count}" : $"Jobs {shown.Count}";
        _jobsEntry.IsFinished = running.Count == 0;
        _jobsEntry.State = states.Any(s => s.State == ProgressState.Error) ? ProgressState.Error
            : states.Any(s => s.State == ProgressState.Warning) ? ProgressState.Warning
            : running.Count > 0 && running.All(s => s.Percent is null) ? ProgressState.Indeterminate
            : ProgressState.Normal;
        _jobsEntry.Percent = running.Count > 0 && running.All(s => s.Percent is not null) ? (int)running.Average(s => s.Percent!.Value) : null;
        _jobsEntry.Menu = () => JobsMenu(shown);
        yield return _jobsEntry;
    }

    private readonly TaskBarEntry _jobsEntry = new("Jobs");

    // Each job with its light and progress; choosing one says how it went
    // and, once it has ended, acknowledges it (it leaves the list).
    private List<MenuItem> JobsMenu(List<Job> jobs)
    {
        var items = jobs.Select(job =>
        {
            var (state, percent, finished) = StateOf(job);
            var detail = state == ProgressState.Error ? "failed"
                : state == ProgressState.Warning ? "errors"
                : finished ? "done"
                : percent is not null ? null
                : "running";
            var light = _desktop.TaskBar.LightOf(new TaskBarEntry(job.Name) { State = state, IsFinished = finished });
            return new MenuItem($"[{job.Id}] {job.Name}", () =>
            {
                _status = $"[{job.Id}] {job.Name}: {job.JobStateInfo.State}{(job.Error.Count > 0 ? " · " + job.Error[0] : "")}";
                if (finished)
                {
                    _acknowledged.Add(job.InstanceId);
                }
            })
            { Light = light, Detail = detail, Progress = finished || state != ProgressState.Normal ? null : percent };
        }).ToList();
        if (jobs.Any(j => StateOf(j).Finished))
        {
            items.Add(MenuItem.Separator);
            items.Add(new MenuItem("Acknowledge the finished jobs", () => _acknowledged.UnionWith(jobs.Where(j => StateOf(j).Finished).Select(j => j.InstanceId))) { Key = 'a' });
        }

        return items;
    }

    // Get-Job, at most once a second (on the UI thread: the user's runspace).
    // A job seen running is watched, so the terminal's indicator shows it too.
    private void ReadJobs()
    {
        var now = Environment.TickCount64;
        if (now - _jobsReadAt < 1000)
        {
            return;
        }

        _jobsReadAt = now;
        _jobs = _session.InvokeCommand.InvokeScript("Get-Job").Select(o => o.BaseObject).OfType<Job>().ToList();
        var operations = _operations.Select(o => o.Job.InstanceId).ToHashSet();
        foreach (var job in _jobs.Where(j => !StateOf(j).Finished && !operations.Contains(j.InstanceId)))
        {
            _watched.TryAdd(job.InstanceId, new ItemOperation(job, job.PSJobTypeName ?? "Job", job.Name, string.Empty));
        }
    }

    // L: the session's drives (Get-PSDrive), each item's view model the
    // PSDriveInfo itself; choosing one logs it.
    private void ChooseDrive()
    {
        // Get-PSDrive's objects: the PSDriveInfo, with its Free (an ETS property) where the provider has one.
        var found = _session.InvokeCommand.InvokeScript("Get-PSDrive").Where(o => o.BaseObject is PSDriveInfo).ToList();
        var items = found.Select(o =>
        {
            var d = (PSDriveInfo)o.BaseObject;
            var item = new MenuItem($"{DriveLabel(d),-10} {d.Provider.Name,-12} {d.Root}", () => Log(d, DriveRoot(d)))
            {
                // ZTW's Log takes the drive's letter: L then S logs S: at once, no Enter.
                // Longer names (Env, HKCU) are reached by typing their first letter.
                Key = d.Name.Length == 1 ? char.ToLowerInvariant(d.Name[0]) : null,
                Light = _drives.Any(l => l.Drive.Name == d.Name) ? _desktop.TaskBar.IdleLight : null,
            };
            if (d.Provider.Name == "FileSystem")
            {
                Guarded("Log", () => FillFreeAsync(item, d));
            }

            return item;
        }).ToList();
        var at = View.ScreenBounds;
        new ContextMenu(items).Show(_screen, at.Row, at.Column + 2);
    }

    // A drive's free space asks the volume (a disconnected network share
    // answers late or never): read in the global space, off the UI thread,
    // and shown in the open menu when it comes ("…" until then).
    private async Task FillFreeAsync(MenuItem item, PSDriveInfo drive)
    {
        item.Detail = "…";
        var free = await _space.InvokeAsync("param([string] $Name) (Get-PSDrive -Name $Name).Free",
            new Dictionary<string, object?> { ["Name"] = drive.Name }, DriveSpec.Of(_session, DriveRoot(drive)), CancellationToken.None);
        item.Detail = free.Count > 0 && free[0]?.BaseObject is { } value and IConvertible
            ? $"{Convert.ToInt64(value, CultureInfo.InvariantCulture) / (1024L * 1024 * 1024):N0} GB free"
            : null;
    }

    private void OnNavigate(object? sender, NavigateEventArgs e)
    {
        if (e.Action == NavigationAction.Back)
        {
            if (_expanded && !IsList(_active!))
            {
                Expand(false);
            }
            else
            {
                Guarded("Quit", () => QuitAsync(toStartup: true));
            }

            e.Handled = true;
        }
    }

    // ZTW asks before quitting, in its pattern (spec DN-15; observed 2026-10-26):
    // the title alone, an empty line, the question with [No] Yes/Quit Esc Cancel.
    // No is the default (Enter stays); Y, or Q again, quits.
    // Q, Esc in the tree (toStartup: back to the startup location, as
    // ZTreeWin's Quit) and Alt+Q (ZTW's Alt-Quit: stay at the UI's location).
    // ZTW's question, word for word (user, 2026-10-28: "simpler and identical").
    private async Task QuitAsync(bool toStartup)
    {
        var bar = new ConfirmBar("QUIT", string.Empty, string.Empty, string.Empty, "Are you sure you wish to exit?", offerAll: false)
        {
            Default = ConfirmChoice.No,
            AgainKey = 'q',
            YesLabel = "&Yes/&Quit",
        };
        if (await ConfirmAsync(bar) == ConfirmChoice.Yes)
        {
            _quitToStartup = toStartup;
            _ui.Exit();
        }
    }

    private bool _quitToStartup; // Q: Run puts the session back at its startup location

    // The commands (SessionCommands), bound where they work: on the screen
    // (any window), on the tree's slot (the tree has the focus) or on the item
    // list. A key no element handled runs the nearest binding that takes it;
    // the command menu and F1's list are made from the bindings within reach
    // of the focus (RoutedCommand), so they show what works and only that.
    private void BindCommands()
    {
        // The viewer's keys are its own: past it only x, X and F12 reach the windows.
        var anywhere = _screen.CommandBindings;
        void Anywhere(RoutedCommand command, Action execute, Func<bool>? can = null) =>
            anywhere.Add(new CommandBinding(command, execute, () => !IsViewing && (can?.Invoke() ?? true)));

        Anywhere(SessionCommands.Quit, () => Guarded("Quit", () => QuitAsync(toStartup: true)));
        Anywhere(SessionCommands.QuitHere, () => Guarded("Quit", () => QuitAsync(toStartup: false)));
        if (_options.LeaveKey is { } leave)
        {
            anywhere.Add(new CommandBinding(new RoutedCommand("Leave VTree", "Leave VTree, the prompt at the UI's location (the hotkey)", leave), _ui.Exit));
        }

        Anywhere(SessionCommands.Log, ChooseDrive);
        Anywhere(SessionCommands.Open, OpenCurrent);
        Anywhere(SessionCommands.Clipboard, PutCurrentOnClipboard);
        Anywhere(SessionCommands.Filter, AskSpec);
        Anywhere(SessionCommands.FilterToggle, ToggleSpec);
        foreach (var (command, scope, tagged) in new[]
        {
            (SessionCommands.Branch, PSItemScope.Branch, false), (SessionCommands.BranchTagged, PSItemScope.Branch, true),
            (SessionCommands.Showall, PSItemScope.Showall, false), (SessionCommands.ShowallTagged, PSItemScope.Showall, true),
            (SessionCommands.Global, PSItemScope.Global, false), (SessionCommands.GlobalTagged, PSItemScope.Global, true),
        })
        {
            Anywhere(command, () => Guarded(scope.ToString(), () => ListScopeAsync(scope, tagsOnly: tagged)));
        }

        Anywhere(SessionCommands.Sort, ShowSortMenu);
        Anywhere(PSItemListCommands.Format, _itemView.CycleFormat); // from the tree too, as in ZTW
        Anywhere(SessionCommands.Help, ShowHelp);
        Anywhere(SessionCommands.Refresh, () => Refresh(oneLevel: false, relog: false));
        Anywhere(SessionCommands.RefreshOneLevel, () => Refresh(oneLevel: true, relog: false));
        Anywhere(SessionCommands.Relog, () => Refresh(oneLevel: false, relog: true));
        Anywhere(SessionCommands.Menu, () => Guarded("Menu", ShowMenuAsync));
        Anywhere(SessionCommands.Bookmarks, () => Guarded("Bookmarks", async () =>
        {
            if (await PickBookmarkAsync(string.Empty) is { } path)
            {
                await GoToFolderAsync(path);
            }
        }));
        Anywhere(SessionCommands.OlderBookmark, () => Guarded("Bookmarks", () => StepBookmarkAsync(older: true)));
        Anywhere(SessionCommands.NewerBookmark, () => Guarded("Bookmarks", () => StepBookmarkAsync(older: false)));
        Anywhere(SessionCommands.Theme, ShowThemes);
        Anywhere(SessionCommands.CopyTagged, () => OnTagged("copies", (subject, tagged) => AskCopy("COPY", subject, tagged, AllNames, move: false)));
        Anywhere(SessionCommands.RenameTagged, () => OnTagged("renames", (subject, tagged) => AskRename("RENAME", subject, tagged, AllNames, ZtwHistory.FileRename, "$Tagged")));
        Anywhere(SessionCommands.MoveTagged, () => OnTagged("moves", (subject, tagged) => AskCopy("MOVE", subject, tagged, AllNames, move: true)));
        Anywhere(SessionCommands.DeleteTagged, () => Guarded("Delete", DeleteTaggedAsync));
        Anywhere(SessionCommands.NewDateTagged, () => NewDateOrAttributes(tagged: true, container: false, dates: true));
        Anywhere(SessionCommands.AttributesTagged, () => NewDateOrAttributes(tagged: true, container: false, dates: false));

        // x, X and F12 reach past the viewer (ZTW's viewer runs commands too).
        anywhere.Add(new CommandBinding(SessionCommands.Execute, () => Guarded("eXecute", () => ExecuteAsync(ConsoleFor(_active!)))));
        anywhere.Add(new CommandBinding(SessionCommands.AnotherConsole, () => Guarded("eXecute", () => ExecuteAsync(NewConsole(_active!)))));
        anywhere.Add(new CommandBinding(SessionCommands.Window, () => _desktop.Restore((_editWindow ?? _current?.Window)!), () => (_editWindow ?? _current?.Window) is not null));

        // The tree's: its container (the tree view in the slot has the focus).
        var tree = _treeSlot.CommandBindings;
        tree.Add(new CommandBinding(SessionCommands.Delete, () => Guarded("Delete", () => DeleteFolderAsync(View.Cursor))));
        tree.Add(new CommandBinding(SessionCommands.Make, () => AskMakeFolder(View.Cursor)));
        tree.Add(new CommandBinding(SessionCommands.Rename, RenameContainer, () => View.Cursor != _active?.Model.Root)); // a drive's root has no name to change
        tree.Add(new CommandBinding(SessionCommands.NewDate, () => NewDateOrAttributes(tagged: false, container: true, dates: true)));
        tree.Add(new CommandBinding(SessionCommands.AttributesContainer, () => NewDateOrAttributes(tagged: false, container: true, dates: false)));
        tree.Add(new CommandBinding(SessionCommands.Prune, () => Guarded("Prune", () => PruneAsync(View.Cursor))));
        tree.Add(new CommandBinding(SessionCommands.Graft, AskGraft, CanGraft));
        tree.Add(new CommandBinding(PSItemListCommands.Tag, () => Guarded("Tag", () => TagContainerAsync('t'))));
        tree.Add(new CommandBinding(PSItemListCommands.Untag, () => Guarded("Tag", () => TagContainerAsync('u'))));
        tree.Add(new CommandBinding(PSItemListCommands.Flip, () => Guarded("Tag", () => TagContainerAsync(' '))));
        tree.Add(new CommandBinding(PSItemListCommands.Invert, () =>
        {
            _itemList.InvertTags(_itemList.Entries); // the container's listed items, then the next container (as T and U)
            View.MoveBy(1);
        }));
        tree.Add(new CommandBinding(SessionCommands.TagDrive, () => Guarded("Tag", () => TagContainersAsync(LoggedBelow(_active!.Model.Root), TagAction.Tag, "the drive"))));
        tree.Add(new CommandBinding(SessionCommands.UntagDrive, () => Guarded("Tag", () => TagContainersAsync(LoggedBelow(_active!.Model.Root), TagAction.Untag, "the drive"))));
        tree.Add(new CommandBinding(SessionCommands.TagBranch, () => Guarded("Tag", () => TagContainersAsync(LoggedBelow(View.Cursor), TagAction.Tag, "the branch"))));
        tree.Add(new CommandBinding(SessionCommands.UntagBranch, () => Guarded("Tag", () => TagContainersAsync(LoggedBelow(View.Cursor), TagAction.Untag, "the branch"))));
        tree.Add(new CommandBinding(SessionCommands.InvertBranch, () => Guarded("Tag", () => TagContainersAsync(LoggedBelow(View.Cursor), TagAction.Invert, "the branch"))));
        tree.Add(new CommandBinding(SessionCommands.ToItems, () => { })); // Enter: the tree's own (TreeController); here for the menu and F1
        tree.Add(new CommandBinding(SessionCommands.LogKeys, () => { }));
        tree.Add(new CommandBinding(SessionCommands.Sibling, () => { }));

        // The item list's: the item under its cursor (Tag, Untag, Invert and
        // Format are the list's own, bound by PSItemListController).
        var items = _itemView.CommandBindings;
        bool HasItem() => _itemView.Current is not null;
        items.Add(new CommandBinding(SessionCommands.Copy, () => AskCopy("COPY item", _itemView.Current!.Name, [_itemView.Current.Path], _itemView.Current.Name, move: false), HasItem));
        items.Add(new CommandBinding(SessionCommands.Move, () => AskCopy("MOVE item", _itemView.Current!.Name, [_itemView.Current.Path], _itemView.Current.Name, move: true), HasItem));
        items.Add(new CommandBinding(SessionCommands.Delete, () => Guarded("Delete", () => DeleteItemAsync(_itemView.Current!.Path, _itemView.Current.Name, _itemView.Current.Data)), HasItem));
        items.Add(new CommandBinding(SessionCommands.Rename, () => AskRename("RENAME item", _itemView.Current!.Name, [_itemView.Current.Path], _itemView.Current.Name, ZtwHistory.FileRename, $"Get-Item -LiteralPath {Quoted(_itemView.Current.Path)}"), HasItem));
        items.Add(new CommandBinding(SessionCommands.Edit, () => Guarded("Edit", () => EditAsync(_itemView.Current!)), HasItem));
        items.Add(new CommandBinding(SessionCommands.View, () => Guarded("View", () => ViewAsync(_itemView.Current!)), HasItem));
        items.Add(new CommandBinding(SessionCommands.NewDate, () => NewDateOrAttributes(tagged: false, container: false, dates: true), HasItem));
        items.Add(new CommandBinding(SessionCommands.Attributes, () => NewDateOrAttributes(tagged: false, container: false, dates: false), HasItem));
        items.Add(new CommandBinding(SessionCommands.ToTree, () => { })); // Enter and Esc: the list's own; here for the menu and F1
    }

    // O: the item under the list's cursor, else the tree's container.
    private void OpenCurrent()
    {
        var (name, data) = _expanded && _itemView.Current is { } entry
            ? (entry.Name, entry.Data)
            : (View.Cursor.Item.Name, View.Cursor.Item.Data);
        Guarded("Open", () => OpenAsync(name, data));
    }

    // P (ZTW's Print, replaced): the tagged items, else the item under the
    // cursor, on the clipboard, so a paste in Explorer or Finder copies them.
    private void PutCurrentOnClipboard()
    {
        var items = ClipboardItems();
        if (items.Count > 0)
        {
            Guarded("Clipboard", () => PutOnClipboardAsync(items, tagged: _tags.Count > 0));
        }
    }

    // A command on the tagged items, with how many as its subject; says so when none are.
    private void OnTagged(string verb, Action<string, List<string>> ask)
    {
        var tagged = _tags.Select(o => o.Properties["PSPath"]?.Value as string).OfType<string>().ToList();
        if (tagged.Count == 0)
        {
            _status = $"it {verb} the tagged items: none are tagged";
            return;
        }

        ask(TaggedSubject(tagged.Count), tagged);
    }

    // R in the tree: the container's name (ZTW keeps a directory's renames in their own list).
    private void RenameContainer()
    {
        var (path, name) = (View.Cursor.Item.Path, View.Cursor.Item.Name);
        AskRename("RENAME item", name, [path], name, ZtwHistory.DirectoryRename, $"Get-Item -LiteralPath {Quoted(path)}");
    }

    // N and A: of the tagged items, the tree's container (Alt+A there), or the list's item.
    private void NewDateOrAttributes(bool tagged, bool container, bool dates)
    {
        var targets = DateOrAttributeTargets(control: tagged, alt: container && !dates, dates);
        if (targets is null)
        {
            return;
        }

        if (RefusedReadOnly(dates ? "New date" : "Attributes", targets.Select(t => t.Path)))
        {
            return;
        }

        if (dates)
        {
            AskNewDate(targets, tagged);
        }
        else
        {
            AskAttributes(targets, tagged, folder: container && !tagged ? View.Cursor : null);
        }
    }

    // F3: what has the focus is read again (Shift: one level; Alt: re-logged, its tags go).
    private void Refresh(bool oneLevel, bool relog) =>
        Guarded("Refresh", () => RefreshAsync(inFiles: _screen.Focus.Focused == _itemView, oneLevel, relog));

    // F: the filespec, with ZTW's list of them.
    private void AskSpec() => Ask(new ItemPrompt("FILESPEC", _itemList.Spec.IsAll ? "everything" : _itemList.Spec.Text, "list:", line =>
    {
        SetSpec(line.Length == 0 ? PSItemSpec.All : PSItemSpec.Parse(line)); // empty: everything again (ZTW)
        return Task.CompletedTask;
    })
    {
        Initial = _itemList.Spec.IsAll ? string.Empty : _itemList.Spec.Text,
        AcceptEmpty = true,
        List = ZtwHistory.PSItemSpec,
    });

    // Ctrl+F: everything, or the last filespec.
    private void ToggleSpec()
    {
        var spec = _itemList.Spec.IsAll ? _lastSpec : PSItemSpec.All;
        if (spec is null)
        {
            _status = "Ctrl+F switches to the last filespec: there is none yet (F sets one)";
            return;
        }

        SetSpec(spec);
    }

    // In the tree, T / U / Space act on the folder's files, then move to the
    // next folder, so the key can be held down the tree (ZTW). Space flips:
    // tags them unless all are tagged already.
    // $Tagged's items and the bytes of those with a Length, for the Info panel's statistics.
    private LeafTotals TaggedTotals()
    {
        var (count, bytes) = (0L, 0L);
        foreach (var item in _tags)
        {
            count++;
            if (item.Properties["Length"]?.Value is long length)
            {
                bytes += length;
            }
        }

        return new LeafTotals(count, bytes);
    }

    // The container's items are listed a viewport at a time: the rest are read
    // first, then tagged, and only then does the cursor move on (moving
    // lists the next container).
    private async Task TagContainerAsync(char key)
    {
        var path = View.Cursor.Item.Path;
        if (_itemList.State != PSItemListState.Loaded || _itemList.Container != path)
        {
            if (_itemList.Read is { } read)
            {
                _ = Reading("the container's items are still being read", read); // said, with its ring; nothing waits for it
            }
            else
            {
                _status = View.Cursor.State == NodeState.Unlogged
                    ? "not logged: + or Enter logs it, then its items can be tagged"
                    : "the container's items are still being read";
            }

            return;
        }

        if (!_itemList.IsComplete)
        {
            await Reading($"reading the rest of {View.Cursor.Item.Name} to tag…", _itemList.CompleteAsync());
            if (_itemList.Container != path || View.Cursor.Item.Path != path)
            {
                return; // the cursor moved on meanwhile
            }

            _status = string.Empty;
        }

        var tagIt = key == ' ' ? _itemList.TaggedCount < _itemList.Entries.Count : char.ToLowerInvariant(key) == 't';
        _itemList.SetTagged(_itemList.Entries, tagIt);
        View.MoveBy(1);
    }

    // A program's window (E's editor, x's consoles): a terminal pane in a
    // window in the programs' cell, below the browser or beside it.
    private (TerminalPane Pane, TerminalPaneController Controller, Window Window) NewPaneWindow(string title)
    {
        var pane = new TerminalPane { Chrome = PaneChrome.None, Title = title }; // the window around it is its chrome
        pane.LayoutUpdated += (s, e) => _paneMoved = true;
        var window = new Window(pane, title) { TaskTitle = title };
        PlaceProgram(window);
        _tiles.Add(window);
        _desktop.Track(window);
        var controller = new TerminalPaneController(pane);
        controller.PrefixChanged += (s, e) => _status = controller.IsPrefixPending ? "F12: Esc leave · m minimise · z/f full screen · k kill · F12 send F12" : "";
        return (pane, controller, window);
    }

    private void PaneCommand(PaneSession paneSession, Window window, PaneCommand command)
    {
        switch (command)
        {
            case ShojiTty.Controls.PaneCommand.Leave:
                _screen.Focus.Focus(_expanded ? _itemView : View);
                break;
            case ShojiTty.Controls.PaneCommand.Minimise:
                _desktop.Minimise(window);
                break;
            case ShojiTty.Controls.PaneCommand.Maximise or ShojiTty.Controls.PaneCommand.FullScreen:
                _desktop.ToggleFullScreen(window);
                break;
            case ShojiTty.Controls.PaneCommand.Kill:
                paneSession.Kill();
                break;
        }
    }

    // Red light: a program's window ends its program; the core windows hide (macOS keeps the app in the Dock).
    private void OnCloseRequested(object? sender, EventArgs e)
    {
        var window = (Window)sender!;
        if (window == _editWindow)
        {
            if (_endEdit is { } end)
            {
                end(); // an edit in the viewer's place
            }
            else
            {
                _editing?.Kill();
            }
        }
        else if (window == _viewWindow)
        {
            CloseViewer();
        }
        else if (AllConsoles().FirstOrDefault(c => c.Window == window) is { } closing)
        {
            if (closing.Prompting)
            {
                _status = $"eXecute {closing.Name}: leave its prompt first (Esc on an empty line, or exit)";
            }
            else
            {
                CloseConsole(closing);
            }
        }
        else
        {
            _desktop.Minimise(window);
        }
    }

    // One console window shows at a time, however it comes back (x, the
    // taskbar): the others go to the taskbar, still running.
    private void OnRestored(object? sender, EventArgs e)
    {
        if (AllConsoles().FirstOrDefault(c => c.Window == sender) is { } shown)
        {
            if (!_reading)
            {
                _current = shown; // the console in view: Ctrl-C stops its command
            }

            foreach (var other in AllConsoles().Where(c => c != shown && c.Window is { IsMinimised: false }))
            {
                _desktop.Minimise(other.Window!);
            }
        }
    }

    // A console closed (its red light): its window and its runspace go, like a terminal tab.
    private void CloseConsole(DriveConsole closing)
    {
        closing.Drive.Consoles.Remove(closing);
        if (closing.Window is { } window)
        {
            _desktop.Forget(window);
            window.Parent?.Remove(window); // first: the pane loses the focus while its console is still there
        }

        closing.Pane?.Dispose();
        if (closing.Hosted is { } hosted)
        {
            if (_takeover!.Attached == hosted)
            {
                _takeover.Attach(_backstage!); // never on a console that is going away
            }

            hosted.Dispose(); // its programs get a hang-up, as when a terminal tab closes
        }

        closing.Space.Dispose();
        if (_current == closing)
        {
            _current = null;
        }
    }

    // The consoles (CLAUDE.md, "One console per drive"): each logged drive has
    // its own, like a terminal tab each. A console is a runspace on its own
    // thread with the user's profile and $Tagged; the UI thread only awaits it.
    private DriveConsole NewConsole(LoggedDrive drive)
    {
        var number = drive.Consoles.Count == 0 ? 1 : drive.Consoles.Max(c => c.Number) + 1;
        DriveConsole? created = null;
        var space = ConsoleSpace.Start(_session, _tags, _options.LoadProfile, text => _ui.Post(() =>
        {
            if (created!.Pane is { } pane && created.Hosted is null)
            {
                pane.Write(text);
            }
            else
            {
                created.ProfileText.Append(text);
            }
        }), _size.Width);
        created = new DriveConsole(drive, number, space)
        {
            Loading = true,
            Hosted = _takeover?.NewConsole(_size.Width, Math.Max(3, _size.Height / 2)), // the pane sets its real size
        };
        created.Ready = LoadedAsync(created);
        drive.Consoles.Add(created);
        foreach (var job in UserJobs())
        {
            ShareJob(created, job); // Get-Job at its prompt lists the session's jobs, as at the user's own
        }

        return created;
    }

    // The jobs of the user's session (their Get-Job: VTree's operations and their own).
    private List<Job> UserJobs() =>
        _session.InvokeCommand.InvokeScript("Get-Job").Select(o => o.BaseObject).OfType<Job>().ToList();

    // A console is a runspace of its own, with a job list of its own: the job goes in it too.
    private static void ShareJob(DriveConsole console, Job job) => console.Space.Post(s => ThreadJobs.Register(s, job));

    // VTree keeps the keyboard and the mouse while a prompt is open:
    // PSReadLine (imported in the console if the profile did not) gets its
    // keys from PromptInput, installed once.
    private async Task LoadedAsync(DriveConsole created)
    {
        try
        {
            await created.Space.InvokeAsync(s => s.InvokeCommand.InvokeScript("Import-Module PSReadLine -ErrorAction Ignore"));
            // Once, here on the UI thread: two consoles loading together each
            // installed one, the second wrapping the first, and PSReadLine then
            // read from a queue nothing fed. Not when the process has consoles
            // of its own: PSReadLine then reads the console it is on.
            if (_takeover is null)
            {
                _promptInput ??= PromptInput.Install();
            }
        }
#pragma warning disable CA1031 // Any failure is shown; the console then reads without PromptInput.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _status = $"eXecute {created.Name} could not load PSReadLine: {ex.GetBaseException().Message}";
        }
        finally
        {
            created.Loading = false;
            if (_status == LoadingProfile)
            {
                _status = "";
            }
        }
    }

    // x: the drive's console (the last one used there), or a new one.
    private DriveConsole ConsoleFor(LoggedDrive drive) =>
        (_current?.Drive == drive ? _current : null) ?? drive.Consoles.LastOrDefault() ?? NewConsole(drive);

    // E: a console of the drive with nothing running, or a new one, so an
    // edit never waits behind a build.
    private DriveConsole IdleConsoleFor(LoggedDrive drive) =>
        drive.Consoles.FirstOrDefault(c => !c.Prompting && !c.Space.IsBusy) ?? NewConsole(drive);

    // A console's window, made the first time its prompt opens. One console
    // window shows at a time: the others step aside to the taskbar.
    private void ShowConsole(DriveConsole shown)
    {
        if (shown.Pane is null)
        {
            var title = "eXecute " + shown.Name;
            var (pane, paneController, window) = NewPaneWindow(title);
            shown.Window = window;
            var paneSession = shown.Pane = new PaneSession(_term, _ui, paneController);
            pane.Click += (s, e) =>
            {
                if (!shown.Prompting && !paneSession.IsRunning && _editing is null)
                {
                    _ui.Post(() => Guarded("eXecute", () => ExecuteAsync(shown))); // back to its prompt
                }
            };
            // Typing into a console while nothing runs there is typing at its
            // prompt. A console of the process's own already has the keys (the
            // pane types them into it): its prompt only needs to open.
            paneController.ProgramInput += (s, e) =>
            {
                if (e.Input is KeyInput key && !shown.Prompting && !paneSession.IsRunning && _editing is null)
                {
                    if (shown.Hosted is null)
                    {
                        shown.TypedAhead.Add(key);
                    }

                    if (shown.Hosted is not null || shown.TypedAhead.Count == 1)
                    {
                        _ui.Post(() => Guarded("eXecute", () => ExecuteAsync(shown)));
                    }
                }
            };
            paneController.Command += (s, e) =>
            {
                PaneCommand(paneSession, window, e.Command);
                Region();
            };
            DrawFrame();
            paneSession.Clear(); // the console starts empty (the UI drew there before)
            if (shown.Hosted is { } hosted)
            {
                paneSession.Host(hosted); // what is written on it shows here; the profile's words are written there by its first prompt
            }
            else if (shown.ProfileText.Length > 0)
            {
                paneSession.Write(shown.ProfileText.ToString()); // what the profile said while loading
                shown.ProfileText.Clear();
            }
        }

        _desktop.Restore(shown.Window!); // the others step aside (OnRestored)
    }

    private bool IsViewing => _viewWindow is { } window && window.IsFocusWithin;

    // The pane whose window has the keyboard: a console's, or E's editor.
    private PaneSession? FocusedPane() =>
        AllConsoles().FirstOrDefault(c => c.Window?.IsFocusWithin is true)?.Pane ?? (_editWindow?.IsFocusWithin is true ? _editing : null);

    // Whether a console window (eXecute's, or E's editor) has the keyboard.
    private bool ConsoleHasFocus() =>
        _drives.SelectMany(d => d.Consoles).Any(c => c.Window?.IsFocusWithin is true) || _editWindow?.IsFocusWithin is true;

    // V: the viewer (CLAUDE.md, "The viewer"), full screen: any size, any
    // provider. Its search and go-to prompts use PowerShell's history (rule 5).
    // Esc, Q or its red light close it; viewing another file replaces it.
    // Which viewer opens a file is configuration (Viewers.psd1 at every level,
    // and plug-in modules' manifests: ViewerConfiguration), not code (user,
    // 2026-10-26: "the integration with PwrSqlite needs to be via
    // configuration"). Structured data is a tree ("all viewers of structured
    // data like json, xml, sqlite need to use a treeview"): records
    // (RecordTreeSource), or a mounted drive's items (ItemTreeSource). A
    // table is a grid ("like Excel", the column names fixed in the top row).
    // The raw view (text, Hex, Dump) is always there: shown, or one key away
    // ("dont loose the other binary viewers"): R, or A W H D.
    private async Task ViewAsync(PSItemEntry entry)
    {
        CloseViewer();
        var file = (entry.Data as PSObject)?.BaseObject as FileInfo;
        var viewer = file is null ? null : await Reading($"choosing a viewer for {entry.Name}", ViewerForAsync(file.FullName));
        if (viewer?.Show == ViewerShow.Container && await OpenInTreeAsync(entry, file!, viewer))
        {
            return; // no viewer: the file is a container of the tree now
        }

        var (bytes, notice) = await Reading($"opening {entry.Name}", ViewerSources.OpenAsync(_session, _space, entry, _size.Width));
        var raw = NewViewer(new ViewerModel(bytes) { Notice = notice, Colorizer = await ColorizerForAsync(entry.Name) });
        _viewed.Add(raw.Model);
        if (viewer?.Show == ViewerShow.Image)
        {
            ShowPictures(raw, entry, viewer, file!);
            await raw.Model.OpenAsync();
            return;
        }

        // Mounting makes a drive in the user's session, which only this thread
        // may touch, and the provider opens the file there: it is read off the
        // UI thread first (a OneDrive placeholder is downloaded then), so the
        // mount itself only touches a local file.
        if (viewer?.Show == ViewerShow.Drive)
        {
            await Reading($"opening {entry.Name}", ItemContent.WarmAsync(file!.FullName));
        }

        if (viewer?.Show == ViewerShow.Drive && Mount(file!, viewer) is { } drive)
        {
            var database = NewDataTree(new ItemTreeSource(_session, _space), ItemTreeSource.RootFor(DriveRoot(drive), file!.Name), status: null);
            raw.CanSwitch = true;
            ShowViewer(database, entry, other: raw);
            _ = raw.Model.OpenAsync();
            await database.Tree.Model.LogAsync(database.Tree.Model.Root);
            return;
        }

        if (viewer is not { Records: { } read } || viewer.Show is ViewerShow.Drive or ViewerShow.Container)
        {
            ShowViewer(raw, entry, other: null);
            await raw.Model.OpenAsync();
            return;
        }

        raw.CanSwitch = true;
        if (viewer.Show == ViewerShow.Markdown)
        {
            ShowViewer(NewDocument(file!, read, await CatalogAsync()), entry, other: raw);
            await raw.Model.OpenAsync();
            return;
        }

        var records = RecordReader.Start(read, file!.FullName, viewer.Show == ViewerShow.Grid ? RecordKind.Table : RecordKind.Document);
        if (records.Kind == RecordKind.Table)
        {
            var grid = new RecordGrid(records);
            _viewed.Add(grid);
            ShowViewer(NewGrid(grid), entry, other: raw);
            await raw.Model.OpenAsync();
            return;
        }

        var document = new RecordTreeSource(records, entry.Name);
        _viewed.Add(document);
        var shown = NewDataTree(document, document.Root, () => document.Records.Status);
        ShowViewer(shown, entry, other: raw);
        _ = raw.Model.OpenAsync();
        await shown.Tree.Model.LogAsync(shown.Tree.Model.Root);
    }

    // A Container viewer (an archive; user, 2026-11-25: "the idea is not to
    // open another viewer ... convert the archive into another root file as
    // part of the current tree, and not to open an entire new root tree"):
    // the file is mounted as a drive, and that drive's root becomes a
    // container of the active tree under the file's own container, named
    // after the file (ProviderTreeSource.AddGraft). The cursor goes there, so
    // the item list shows its items and $PWD is the mounted drive's path
    // (the only real PowerShell location inside it). Release (-) on it takes
    // it out of the tree again; the drive stays mounted. False when it could
    // not be done (the status line says why): the raw viewer opens instead.
    private async Task<bool> OpenInTreeAsync(PSItemEntry entry, FileInfo file, ViewerEntry viewer)
    {
        if (_active is not { } drive || IsList(drive))
        {
            return false;
        }

        // The mount opens the file on this thread: read it off the thread first (ViewAsync's Drive case).
        await Reading($"opening {entry.Name}", ItemContent.WarmAsync(file.FullName));
        if (Mount(file, viewer) is not { } mounted)
        {
            return false;
        }

        if (viewer.ReadOnly)
        {
            _readOnly.Add(mounted.Provider);
        }

        var root = DriveRoot(mounted);
        var parentPath = _session.Path.ParseParent(entry.Path, string.Empty);
        var parent = await drive.Model.RevealAsync(parentPath, PathComparison);
        if (!IsSamePath(parent.Item.Path, parentPath))
        {
            _status = $"{entry.Name}: its container {parentPath} is not in the tree of {DriveLabel(drive.Drive)}";
            return false;
        }

        _source.AddGraft(parent.Item.Path, new TreeItem(entry.Name, root) { Data = await Reading($"opening {entry.Name}", _source.ReadDataAsync(root)) });
        await Reading($"opening {entry.Name}", drive.Model.LogAsync(parent)); // read again: the file is among its containers now
        if (drive.Model.Find(root) is not { } node)
        {
            _source.RemoveGraft(root);
            _status = $"{entry.Name}: could not be put in the tree under {parentPath}";
            return false;
        }

        drive.Model.SetCollapsed(parent, false);
        if (_expanded)
        {
            Expand(false); // the tree again, where the file is a container now
        }

        drive.View.MoveTo(node);
        _screen.Focus.Focus(drive.View);
        await Reading($"reading {entry.Name}", drive.Model.LogAsync(node));
        _status = node.Error is { } error
            ? $"{entry.Name}: {error.Message}"
            : $"{entry.Name}: in the tree as {mounted.Name}: (viewer {viewer.Name}); - takes it out again";
        return true;
    }

    // A folder's prompt decoration; none for a file opened in the tree: its
    // prompt differs from its container's only by the drive's path.
    private ForeignText? DecorationFor(TreeNode node) => _source.IsGraft(node.Item.Path) ? null : _prompts.DecorationFor(node);

    // What would change a read-only drive is refused before anything is
    // asked, with the reason on the status line. True when it was refused.
    private bool RefusedReadOnly(string what, IEnumerable<string> paths, string hint = "")
    {
        if (_readOnly.Refusal(_session, what, paths, hint) is not { } refusal)
        {
            return false;
        }

        _status = refusal;
        return true;
    }

    private const string CopyOutHint = "; Copy takes items out of it";

    private static bool IsSamePath(string a, string b) =>
        string.Equals(a.TrimEnd('\\', '/'), b.TrimEnd('\\', '/'), PathComparison);

    // Release (-) on a file opened in the tree (OpenInTreeAsync) takes it out
    // of the tree: its container is read again without it, and the cursor
    // goes there.
    private void CloseReleasedGraft(LoggedDrive drive, TreeChangedEventArgs e)
    {
        if (e.Change == TreeChange.Released && e.Node.Parent is { } parent && _source.RemoveGraft(e.Node.Item.Path))
        {
            _ui.Post(new GraftClose(this, drive, parent, e.Node.Item.Name).Start);
        }
    }

    private sealed class GraftClose(SessionMode owner, LoggedDrive drive, TreeNode parent, string name)
    {
        public void Start() => owner.Guarded("Release", CloseAsync);

        private async Task CloseAsync()
        {
            drive.View.MoveTo(parent);
            await drive.Model.RefreshAsync(parent);
            owner._status = $"{name}: out of the tree (its drive stays mounted)";
        }
    }

    // The viewer's window, full screen, with the view shown and the other view of the item (for R).
    private void ShowViewer(Element shown, PSItemEntry entry, ViewerView? other)
    {
        var window = new Window(shown, entry.Path) { TaskTitle = "View " + entry.Name };
        // E edits what is viewed as text (the text itself, its records' tree or
        // grid; user, 2026-10-28), not a picture; the VIEW line shows it.
        window.CommandBindings.Add(new CommandBinding(SessionCommands.Edit, () => Guarded("Edit", () => EditFromViewerAsync(entry)), () => _viewer is not ImageView && _editing is null));
        _viewer = shown;
        _otherViewer = other;
        _viewWindow = window;
        _tiles.Add(window, 0, 0); // over the Directory window and Info
        _desktop.Track(window);
        PlaceViewer();
        _screen.Focus.Focus(FocusOf(shown));
        DrawFrame(); // the view sizes its page as it draws: before the first read, so a search at once has its rows of context
    }

    private static Element FocusOf(Element view) => view is DataTreeView tree ? tree.Tree : view;

    // E in the viewer: the editor opens where the file is shown, in its place
    // (user, 2026-10-28: "it should open in the same place that shows the
    // file, and replace it", not in an eXecute console), and the viewer comes
    // back when it ends, reading the file again (it may have changed).
    private async Task EditFromViewerAsync(PSItemEntry entry)
    {
        if (_viewWindow is not { } window || _editing is not null)
        {
            return;
        }

        await EditInWindowAsync(window, entry);
        await ViewAsync(entry); // the file again, as it is now
    }

    // E in the file window while a program's window is in view (user,
    // 2026-10-29: as the viewer, the editor must not cover an eXecute
    // console): the editor takes the Directory window's place, beside it.
    private async Task EditBesideProgramsAsync(PSItemEntry entry)
    {
        var window = new Window(new CommandMenu(), "ef " + entry.Name) { TaskTitle = "Edit " + entry.Name };
        _tiles.Add(window, 0, 0); // over the Directory window and Info
        _desktop.Track(window);
        try
        {
            await EditInWindowAsync(window, entry);
        }
        finally
        {
            _desktop.Forget(window);
            window.Parent?.Remove(window);
            _screen.Focus.Focus(_expanded ? _itemView : View);
            if (_itemList.Container is { } container)
            {
                _ = _itemList.LoadAsync(container); // the file may have changed
            }
        }
    }

    // Whether a program's window (an eXecute console, an editor) is in view in the programs' cell.
    private bool ProgramInView() =>
        _tiles.Children.Any(c => c is Window { IsVisible: true } window && _programs.Contains(window));

    // The programs' cell: beside the browser on a wide screen, else below it.
    private void PlaceProgram(Window window)
    {
        _programs.Add(window);
        Grid.SetRow(window, _wide == true ? 0 : 1);
        Grid.SetColumn(window, _wide == true ? 1 : 0);
    }

    // A program's window in view (an eXecute console, an editor) stays in
    // view (user, 2026-10-29: the viewer "occludes the execute window, it
    // should not"): the viewer covers the browser's cell beside it. Alone,
    // it takes the whole screen, its own VIEW lines in place of the menu.
    private void PlaceViewer()
    {
        if (_viewWindow is { } window && window.IsFullScreen == ProgramInView())
        {
            _desktop.ToggleFullScreen(window);
        }
    }

    // `ef` on the item in `window`, in place of what it shows, with the EDIT
    // menu under it; what it showed comes back when the editor ends.
    private async Task EditInWindowAsync(Window window, PSItemEntry entry)
    {
        var pane = new TerminalPane { Chrome = PaneChrome.None, Title = "ef " + entry.Name }; // the viewer's window is its chrome
        var controller = new TerminalPaneController(pane);
        controller.PrefixChanged += (s, e) => _status = controller.IsPrefixPending ? "F12: Esc leave · m minimise · z/f full screen · k kill · F12 send F12" : "";
        var paneSession = new PaneSession(_app, controller);
        HostedConsole? hosted = null;
        // Kill (F12 k, the red light): a console of the process's own is closed,
        // which hangs its editor up; else the pane's program ends.
        _endEdit = () =>
        {
            if (hosted is null)
            {
                paneSession.Kill();
                return;
            }

            _takeover!.Attach(_backstage!); // never on a console that is going away
            hosted.Dispose();
        };
        controller.Command += (s, e) =>
        {
            if (e.Command == ShojiTty.Controls.PaneCommand.Kill)
            {
                _endEdit?.Invoke();
                return;
            }

            PaneCommand(paneSession, window, e.Command);
        };
        var shown = window.Content;
        // The viewer covers the desktop's command menu: the edit has its own,
        // under the editor, saying how to leave or end it (user, 2026-10-28).
        const int menuRows = 1;
        var menu = new CommandMenu { Lines = [new CommandLine("EDIT", controller.MenuLabels())] }; // from the pane's keymap
        var editing = new SplitContainer(SplitOrientation.Rows);
        editing.Add(pane, 0); // the rest
        editing.Add(menu, menuRows);
        window.Content = editing;
        window.TaskTitle = "Edit " + entry.Name;
        _editing = paneSession;
        _editWindow = window;
        _screen.Focus.Focus(pane);
        DrawFrame(); // the pane has its place before the editor takes its size
        paneSession.Clear();
        // A console made for this edit, shown in the pane: the editor ef starts, however it starts it, draws there.
        hosted = _takeover?.NewConsole(Math.Max(1, pane.ScreenInterior.Width), Math.Max(1, pane.ScreenInterior.Height));
        if (hosted is not null)
        {
            paneSession.Host(hosted);
        }

        try
        {
            _status = await EditInPaneAsync(entry, paneSession, hosted);
        }
        finally
        {
            if (hosted is not null)
            {
                _takeover!.Attach(_backstage!); // never on a console that is going away
                hosted.Dispose();
            }

            paneSession.Dispose();
            _endEdit = null;
            _editing = null;
            _editWindow = null;
            window.Content = shown;
            _app.Invalidate();
        }
    }

    // `ef <file>` in an idle console runspace of the drive, its editor in
    // `paneSession`: on `hosted` (the process on it while ef runs), else routed there.
    private async Task<string> EditInPaneAsync(PSItemEntry entry, PaneSession paneSession, HostedConsole? hosted)
    {
        var dc = IdleConsoleFor(_active!);
        // A file as the system names it: ef hands it to a program (vim), which knows no PowerShell drives.
        var fileInfo = (entry.Data as PSObject)?.BaseObject as FileInfo;
        var file = fileInfo?.FullName ?? entry.Path;
        var drive = DriveSpec.Of(_session, entry.Path);
        if (dc.Loading)
        {
            _status = LoadingProfile;
        }

        dc.Prompting = true;
        try
        {
            await dc.Ready;
            if (hosted is not null)
            {
                await TakePromptAsync();
                _takeover!.Attach(hosted);
                var ok = await dc.Space.InvokeAsync(s =>
                {
                    ConsoleSpace.Mirror(s, drive);
                    return (dc.Prompt ??= new PromptLine(s)).Run($"ef '{file.Replace("'", "''", StringComparison.Ordinal)}'", addToHistory: false);
                });
                return ok ? $"edited {entry.Name}" : $"ef {entry.Name}: it reported errors";
            }

            var directory = fileInfo?.DirectoryName;
            return await dc.Space.InvokeAsync(s =>
            {
                ConsoleSpace.Mirror(s, drive);
                var exitCode = 0;
                using var route = NativeCommandRoute.Into(s, (program, arguments) => exitCode = paneSession.Run(program, arguments, directory ?? s.Path.CurrentFileSystemLocation.ProviderPath));
                s.InvokeCommand.InvokeScript(s, ScriptBlock.Create("& { param($file) ef $file } @args"), file); // a scope of its own: InvokeScript dot-sources
                return route.Launches == 0 ? $"ef opened {entry.Name} without a console program"
                    : exitCode == 0 ? $"edited {entry.Name}"
                    : $"the editor ended with exit code {exitCode} ({entry.Name})";
            });
        }
        finally
        {
            dc.Prompting = false;
        }
    }

    // An image viewer's pictures, full screen (a video at ViewFps frames a
    // second), the file's name under them. No option of its own (user,
    // 2026-10-27: "don't create a new option, just add the image as default
    // when viewing a file if a plug in exist"): the viewer's mode letters
    // (A W H D) show the file in that mode, as for any file.
    private void ShowPictures(ViewerView raw, PSItemEntry entry, ViewerEntry viewer, FileInfo file)
    {
        var view = new ImageView { IsFocusable = true, Sixel = _preview.Sixel, CellPixels = _preview.CellPixels, Caption = file.Name };
        var controller = new ImageController(view);
        controller.Closed += (s, e) => CloseViewer();
        controller.RawRequested += (s, e) => SwitchViewer(e.Mode);
        controller.OpenRequested += (s, e) => Guarded("Open", () => OpenFromViewerAsync(view, entry));
        // In the text view, the letter of the mode it is in goes back to the
        // picture, as a mode's letter again goes back to the mode before it.
        raw.PreviewKeyPressed += (s, e) =>
        {
            if (_otherViewer == view && IsModeLetter(e.Key, raw.Model.Mode))
            {
                SwitchViewer();
                e.Handled = true;
            }
        };
        var feed = new ImageFeed(view, _ui, ViewFps);
        feed.Failed += (s, message) => _status = message;
        feed.Show(viewer, file.FullName);
        _viewFeed = feed;
        _viewed.Add(feed);
        ShowViewer(view, entry, other: raw);
    }

    // The viewer's letter for that mode (A W H D), typed alone.
    private static bool IsModeLetter(KeyInput key, ViewMode mode) =>
        key.Key == KeyCode.Character && (key.Modifiers & (KeyModifiers.Control | KeyModifiers.Alt)) == 0 && ViewModeEventArgs.ModeOf(key.Character) == mode;

    // The thumbnail follows the file under the file window's cursor, once
    // the cursor rests there; moving on clears it at once.
    private void FollowPreview()
    {
        var path = PreviewFile()?.FullName;
        if (!string.Equals(path, _previewWanted, PathComparison))
        {
            _previewWanted = path;
            _previewSince = DateTime.UtcNow;
            _previewFeed.Show(null, null);
            return;
        }

        if (IsLookedUp(path) || IsStillMoving())
        {
            return;
        }

        _previewChecked = path;
        if (path is null)
        {
            ShowPreview(null, null);
            return;
        }

        Guarded("Preview", ChoosePreviewAsync);
    }

    // The viewer for the file the cursor rests on is chosen off the UI
    // thread; a choice that comes after the cursor moved on is dropped.
    private async Task ChoosePreviewAsync()
    {
        var path = _previewChecked!;
        var viewer = await ViewerForAsync(path);
        if (string.Equals(path, _previewWanted, PathComparison))
        {
            ShowPreview(viewer?.Show == ViewerShow.Image ? viewer : null, path);
        }
    }

    private void ShowPreview(ViewerEntry? pictures, string? path)
    {
        _previewFeed.Show(pictures, pictures is null ? null : path);
        _preview.IsVisible = pictures is not null;
    }

    private bool IsLookedUp(string? path) => string.Equals(path, _previewChecked, PathComparison);

    // The cursor has not rested on its file long enough (holding Down reads nothing).
    private bool IsStillMoving() => DateTime.UtcNow - _previewSince < PreviewDelay;

    // The file the file window's cursor is on, while it has the keyboard.
    private FileInfo? PreviewFile() =>
        _itemView.IsFocusWithin && _itemView.Current is { Data: PSObject { BaseObject: FileInfo file } } ? file : null;

    private DataTreeView NewDataTree(IPagedTreeSource source, TreeItem root, Func<string?>? status)
    {
        var view = new DataTreeView(new TreeModel(source, root, TreeModel.SourceOrder)) { Status = status, CanSwitch = true };
        var controller = new DataTreeController(view);
        controller.Closed += (s, e) => CloseViewer();
        controller.SwitchRequested += (s, e) => SwitchViewer();
        controller.TextRequested += (s, e) => SwitchViewer(TextMode());
        controller.RawRequested += (s, e) => SwitchViewer(e.Mode);
        view.Tree.CursorMoved += (s, e) => ReadMore(view.Tree, source);
        return view;
    }

    // The cursor on a container's "…" node: its next page, the cursor on the first of it.
    private void ReadMore(TreeView tree, IPagedTreeSource source)
    {
        var more = tree.Cursor;
        if (more.Item.Data is not MoreEntries || more.Parent is not { } parent || parent.State == NodeState.Loading)
        {
            return;
        }

        var first = parent.Children.Count - 1;
        source.More(parent.Item);
        Guarded("View", async () =>
        {
            await tree.Model.RefreshAsync(parent);
            if (tree.Cursor == more && first < parent.Children.Count)
            {
                tree.MoveTo(parent.Children[first]);
            }
        });
    }

    // A Markdown document (CLAUDE.md, "Markdown in the viewer"): its text as
    // the viewer's Records write it (read in a runspace of its own), parsed
    // off the UI thread with its code blocks coloured, laid out to the window.
    private DocumentView NewDocument(FileInfo file, string read, SyntaxCatalog catalog)
    {
        var records = RecordReader.Start(read, file.FullName, RecordKind.Document);
        records.Demand(int.MaxValue); // a document is read whole: its layout needs all of it
        _viewed.Add(records);
        NativeLibraries.Register(); // the grammars' regular expressions are Oniguruma's
        string? failed = null;
        var source = new MarkdownSource(TextOf(records), name =>
        {
            try
            {
                return catalog.ForName(name);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or DllNotFoundException or ArgumentException)
            {
                failed ??= $"no source colours for {name} code in {file.Name}: {ex.GetBaseException().Message}"; // said once it is read, the code shown plain
                return null;
            }
        });
        _ = source.Reading.ContinueWith(_ => _ui.Post(() => { if (failed is { } said) { Say(said); } }), TaskScheduler.Default);
        var view = new DocumentView(source) { CanSwitch = true, BaseFolder = file.DirectoryName };
        var controller = new DocumentController(view) { History = () => PromptHistory.Recent(_session), Remember = RememberPrompt };
        controller.Closed += (s, e) => CloseViewer();
        controller.SwitchRequested += (s, e) => SwitchViewer();
        controller.TextRequested += (s, e) => SwitchViewer(TextMode());
        controller.RawRequested += (s, e) => SwitchViewer(e.Mode);
        return view;

        static async Task<string> TextOf(RecordReader records)
        {
            await records.Reading.ConfigureAwait(false);
            return string.Join("\n", Enumerable.Range(0, records.Count).Select(i => records[i].BaseObject?.ToString()));
        }
    }

    private GridView NewGrid(IGridSource source)
    {
        var view = new GridView(source) { CanSwitch = true };
        var controller = new GridController(view);
        controller.Closed += (s, e) => CloseViewer();
        controller.SwitchRequested += (s, e) => SwitchViewer();
        controller.TextRequested += (s, e) => SwitchViewer(TextMode());
        controller.RawRequested += (s, e) => SwitchViewer(e.Mode);
        return view;
    }

    // The colours of a file's source (CLAUDE.md, "Syntax colours"): the
    // language Languages.psd1 or the bundled grammars give its name, or none.
    // The configuration is read again each time (a file edited meanwhile
    // counts), the grammars kept while it stays the same; a grammar is read
    // off the UI thread, the first time its language is shown.
    private async Task<ILineColorizer?> ColorizerForAsync(string name)
    {
        var catalog = await CatalogAsync();
        try
        {
            NativeLibraries.Register(); // the grammars' regular expressions are Oniguruma's
            return await Task.Run(() => catalog.ForFile(name)); // reading a grammar loads the native library: a failure is said here, not in a frame
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or DllNotFoundException or ArgumentException)
        {
            Say($"no source colours for {name}: {ex.GetBaseException().Message}"); // a grammar that fails is said, the text shown plain
            return null;
        }
    }

    // The languages of Languages.psd1 and the bundled grammars, read again
    // each time (a file edited meanwhile counts), the grammars kept while it
    // stays the same. The files are read off the UI thread, in the space
    // viewers are chosen in.
    private async Task<SyntaxCatalog> CatalogAsync()
    {
        _viewerSpace ??= StartProfileSpace();
        var load = new LanguageLoad();
        await _viewerSpace.InvokeAsync(load.Read);
        if (load.Problems.Count > 0)
        {
            Say("Languages.psd1: " + string.Join(" · ", load.Problems));
        }

        var associations = load.Associations;
        var key = string.Join("\n", associations.Select(a => $"{a.Name}|{a.Grammar}|{string.Join(',', a.Extensions)}|{string.Join(',', a.FileNames ?? [])}"));
        if (_syntax is not { } syntax || syntax.Key != key)
        {
            syntax = (key, new SyntaxCatalog(associations));
            _syntax = syntax;
        }

        return syntax.Catalog;
    }

    // Languages.psd1 at every level, read on a space's thread.
    private sealed class LanguageLoad
    {
        public IReadOnlyList<SyntaxAssociation> Associations { get; private set; } = [];

        public IReadOnlyList<string> Problems { get; private set; } = [];

        public void Read(SessionState space)
        {
            var languages = new LanguageConfiguration(space);
            Associations = languages.Load();
            Problems = [.. languages.Problems];
        }
    }

    // A search or go-to line accepted in a viewer: into PowerShell's history (rule 5).
    private void RememberPrompt(string line)
    {
        if (PromptHistory.Add(_session, line) is { } failed)
        {
            _status = "could not add to the history: " + failed;
        }
    }

    private ViewerView NewViewer(ViewerModel model)
    {
        var view = new ViewerView(model) { LineNumbers = _lineNumbers, SyntaxColors = _syntaxColors }; // as the last file was shown
        view.LineNumbersChanged += OnLineNumbersChanged;
        view.SyntaxColorsChanged += OnSyntaxColorsChanged;
        var controller = new ViewerController(view)
        {
            History = () => PromptHistory.Recent(_session),
            Remember = RememberPrompt,
        };
        controller.Closed += (s, e) => CloseViewer();
        controller.SwitchRequested += (s, e) => SwitchViewer();
        return view;
    }

    // L and U in the text viewer: for the next file, and for the next session
    // (Settings.psd1, written off the UI thread).
    private void OnLineNumbersChanged(object? sender, EventArgs e)
    {
        _lineNumbers = ((ViewerView)sender!).LineNumbers;
        Guarded("Line numbers", KeepLineNumbersAsync);
    }

    private Task KeepLineNumbersAsync() =>
        KeepSettingAsync(_lineNumbers ? "line numbers on" : "line numbers off", ViewerSettings.LineNumbersSetting, _lineNumbers.ToString());

    private void OnSyntaxColorsChanged(object? sender, EventArgs e)
    {
        _syntaxColors = ((ViewerView)sender!).SyntaxColors;
        Guarded("Colours", KeepSyntaxColorsAsync);
    }

    private Task KeepSyntaxColorsAsync() =>
        KeepSettingAsync(_syntaxColors ? "source colours on" : "source colours off", ViewerSettings.SyntaxColorsSetting, _syntaxColors.ToString());

    // The viewer's toggles kept from an earlier session, read off the UI thread;
    // a viewer opened before they arrive starts with the defaults.
    private void LoadViewerSettingsSoon() => Guarded("Settings", LoadViewerSettingsAsync);

    private async Task LoadViewerSettingsAsync()
    {
        var read = new ViewerSettings();
        await ConfigSpace().InvokeAsync(read.Read);
        _lineNumbers = read.LineNumbers;
        _syntaxColors = read.SyntaxColors;
        if (read.Problems.Count > 0)
        {
            Say(UserSettings.FileName + ": " + string.Join(" · ", read.Problems));
        }
    }

    // T in a tree or grid: the file's text, the raw view in a text mode (Alpha
    // if it was left in Hex or Dump, else as it was).
    private ViewMode? TextMode() => _otherViewer is ViewerView { Model.Mode: ViewMode.Hex or ViewMode.Dump } ? ViewMode.Alpha : null;

    // R: the tree or grid and the raw view of the same file, each where it
    // was left; A, W, H, D in a tree or grid: the raw view in that mode.
    private void SwitchViewer(ViewMode? mode = null)
    {
        if (_viewWindow is not { } window || _otherViewer is not { } other)
        {
            return;
        }

        (_viewer, _otherViewer) = (other, _viewer);
        window.Content = other;
        _screen.Focus.Focus(FocusOf(other));
        if (mode is { } wanted && other is ViewerView raw && raw.Model.Mode != wanted)
        {
            Guarded("View", () => raw.Model.SetModeAsync(wanted));
        }
    }

    // The first viewer of the configuration that takes the file, chosen off
    // the UI thread (reading Viewers.psd1 at every level, finding the
    // required commands and running a test all read the disk; a test reads
    // the file itself): in a space with the user's profiles, so the commands
    // and tests are theirs. Problems are said once it is chosen.
    private async Task<ViewerEntry?> ViewerForAsync(string path)
    {
        _viewerSpace ??= StartProfileSpace();
        var choice = new ViewerChoice(path, DriveSpec.Of(_session, path));
        await _viewerSpace.InvokeAsync(choice.Choose);
        foreach (var problem in choice.Problems)
        {
            Say(problem);
        }

        return choice.Viewer;
    }

    // Which viewer opens one file: by its extension, then its required
    // commands, then its test. Problems reading the configuration, or
    // running a test, are kept; the next entry is tried.
    private sealed class ViewerChoice(string path, DriveSpec? drive)
    {
        // A viewer's test, with $Path; the required commands first (they may autoload).
        private const string Takes = """
            & {
                param([string] $Path, [string[]] $Requires, [string] $Test)
                if (@($Requires | Where-Object { -not (Get-Command $_ -ErrorAction Ignore) }).Count -gt 0) { return $false }
                if (-not $Test) { return $true }
                [bool] (& ([scriptblock]::Create($Test)))
            } @args
            """;

        public ViewerEntry? Viewer { get; private set; }

        public List<string> Problems { get; } = [];

        // On the space's thread.
        public void Choose(SessionState space)
        {
            ConsoleSpace.Mirror(space, drive);
            var viewers = new ViewerConfiguration(space);
            var entries = viewers.Load();
            if (viewers.Problems.Count > 0)
            {
                Problems.Add("Viewers.psd1: " + string.Join(" · ", viewers.Problems));
            }

            var extension = Path.GetExtension(path);
            foreach (var viewer in entries)
            {
                if (!viewer.Takes(extension))
                {
                    continue;
                }

                try
                {
                    if (space.InvokeCommand.InvokeScript(Takes, path, viewer.Requires.ToArray(), viewer.Test ?? string.Empty)
                        .FirstOrDefault()?.BaseObject is true)
                    {
                        Viewer = viewer;
                        return;
                    }
                }
                catch (RuntimeException ex)
                {
                    Problems.Add($"viewer {viewer.Name} ({viewer.Path}): {ex.Message}");
                }
            }
        }
    }

    // The drive a viewer mounts the file as (it stays mounted: L logs it like
    // any drive), or null: the drive already mounted from that file, else the
    // viewer's Mount with a free name after the file.
    private PSDriveInfo? Mount(FileInfo file, ViewerEntry viewer)
    {
        const string MountScript = """
            & {
                param([string] $Path, [string] $Mount)
                $known = Get-PSDrive -ErrorAction Ignore | Where-Object Root -eq $Path | Select-Object -First 1
                if ($known) { return $known }
                $Name = [IO.Path]::GetFileNameWithoutExtension($Path) -replace '\W', '_'
                $base = $Name
                for ($n = 2; Get-PSDrive -Name $Name -ErrorAction Ignore; $n++) { $Name = "$base$n" }
                & ([scriptblock]::Create($Mount))
            } @args
            """;
        try
        {
            if (_session.InvokeCommand.InvokeScript(MountScript, file.FullName, viewer.Mount!).Select(o => o.BaseObject).OfType<PSDriveInfo>().FirstOrDefault() is { } drive)
            {
                _status = $"{file.Name}: mounted as {drive.Name}: (viewer {viewer.Name})";
                return drive;
            }

            _status = $"viewer {viewer.Name}: its Mount wrote no drive for {file.Name}";
        }
        catch (RuntimeException ex)
        {
            _status = $"could not mount {file.Name} (viewer {viewer.Name}): {ex.Message}";
        }

        return null;
    }

    private void DisposeViewed()
    {
        foreach (var viewed in _viewed)
        {
            viewed.Dispose();
        }

        _viewed.Clear();
    }

    private void CloseViewer()
    {
        if (_viewWindow is not { } window)
        {
            return;
        }

        DisposeViewed();
        _viewFeed = null;
        _viewer = null;
        _otherViewer = null;
        _viewWindow = null;
        _desktop.Forget(window);
        window.Parent?.Remove(window);
        _screen.Focus.Focus(_expanded ? _itemView : View);
    }

    // E: edit with `ef`, in a console of the drive, as typed at its prompt.
    // The program it starts (vim) runs in a terminal pane window: a
    // NativeCommandRoute sends it onto the pane's pseudo console. The UI
    // thread awaits the end; the console's thread waits for the program.
    // F: the items that pass `spec` are listed; Total, Matching and Tagged in the panel.
    private void SetSpec(PSItemSpec spec)
    {
        if (!spec.IsAll)
        {
            _lastSpec = spec;
        }

        _itemList.SetSpec(spec);
        _sections.PSItemSpec = spec.IsAll ? "*" : spec.Text;
        _status = spec.IsAll ? "listing every item" : $"listing {_itemList.Entries.Count:N0} of {_itemList.TotalCount:N0} items: {spec.Text}";
    }

    // Alt-S: ZTW's sort letters, then the direction.
    private void ShowSortMenu()
    {
        (char Key, PSItemSort Sort, string Label)[] sorts =
        [
            ('n', PSItemSort.Name, "Name, then extension"), ('e', PSItemSort.Extension, "Extension, then name"),
            ('d', PSItemSort.Date, "Date and time"), ('t', PSItemSort.Time, "Time of day"),
            ('s', PSItemSort.Size, "Size"), ('l', PSItemSort.Length, "Length of the name"),
            ('a', PSItemSort.Alpha, "Alpha: leading digits and punctuation skipped"), ('m', PSItemSort.Number, "nuMber: digits as numbers"),
            ('v', PSItemSort.Value, "Value: the number in the name"), ('u', PSItemSort.Unsorted, "Unsorted: the provider's order"),
        ];
        var items = sorts.Select(s => new MenuItem(s.Label, () => _itemList.SetSort(s.Sort, _itemList.Descending))
        {
            Key = s.Key,
            Detail = s.Sort == _itemList.Sort ? "current" : null, // the menu shows each item's key itself
        }).ToList();
        items.Add(MenuItem.Separator);
        items.Add(new MenuItem(_itemList.Descending ? "Ascending order" : "Descending order", () => _itemList.SetSort(_itemList.Sort, !_itemList.Descending)) { Key = 'o' });
        var at = _itemView.ScreenBounds;
        new ContextMenu(items).Show(_screen, Math.Max(0, at.Row), at.Column + 2);
    }

    // The status line says what is being read, with a BusyRing before it
    // that turns until `work` ends (a later message replaces both).
    private T Reading<T>(string text, T work)
        where T : Task
    {
        _status = text;
        _statusWork = (text, work);
        return work;
    }

    // B, S, G: the items of every logged container of the branch, the drive,
    // or every logged drive, in the expanded file window; Esc goes back to
    // the folder. Ctrl-: only the tagged ones (ZTW's Tags-Only).
    private async Task ListScopeAsync(PSItemScope scope, bool tagsOnly)
    {
        var containers = scope switch
        {
            PSItemScope.Branch => LoggedBelow(View.Cursor),
            PSItemScope.Showall => LoggedBelow(_active!.Model.Root),
            _ => _drives.SelectMany(d => LoggedBelow(d.Model.Root)).ToList(),
        };
        Expand(true);
        var label = scope.ToString().ToUpperInvariant();
        await Reading($"{label}: reading {containers.Count:N0} logged container{(containers.Count == 1 ? "" : "s")}…", _itemList.LoadAsync(containers, scope, tagsOnly));
        _status = tagsOnly && _itemList.Entries.Count == 0 ? $"{label}: no tagged items match {_itemList.Spec.Text}"
            : $"{label}: {_itemList.Entries.Count:N0} items in {containers.Count:N0} containers{(tagsOnly ? ", tagged only" : "")}";
    }

    // F3 (spec LOG-05): read again what is shown, without waiting for the
    // live tree. In the tree, the cursor's folder's items and the branch's
    // structure (Shift-F3: one level): new folders appear unlogged, logged
    // ones keep their subtrees and tags. In the file window, the items
    // listed. Alt-F3 is ZTW's re-log: the current folder's tags go too.
    private async Task RefreshAsync(bool inFiles, bool oneLevel, bool relog)
    {
        if (relog && _itemList.State == PSItemListState.Loaded)
        {
            _itemList.SetTagged(_itemList.Entries, false); // ZTW: a re-logged folder's tags are lost
        }

        if (inFiles)
        {
            await _itemList.ReloadAsync();
            _status = $"{(relog ? "re-logged" : "refreshed")}: {_itemList.Entries.Count:N0} items";
            return;
        }

        var node = View.Cursor;
        var model = _active!.Model;
        var nodes = new List<TreeNode>();
        void Collect(TreeNode n)
        {
            if (n.State == NodeState.Logged)
            {
                nodes.Add(n);
                if (!oneLevel)
                {
                    foreach (var child in n.Children.ToList())
                    {
                        Collect(child);
                    }
                }
            }
        }

        Collect(node);
        async Task ReadAgainAsync()
        {
            var files = _itemList.Scope != PSItemScope.Container ? _itemList.ReloadAsync()
                : node.State == NodeState.Unlogged ? Task.CompletedTask // not logged: no items listed (ZTW)
                : _itemList.LoadAsync(node.Item.Path);
            foreach (var each in nodes)
            {
                await model.RefreshAsync(each); // one after the other: the global space reads one at a time anyway
            }

            await files;
        }

        await Reading($"refreshing {node.Item.Name}: {nodes.Count:N0} container{(nodes.Count == 1 ? "" : "s")}…", ReadAgainAsync());
        _status = $"{(relog ? "re-logged" : "refreshed")} {node.Item.Name}: {nodes.Count:N0} container{(nodes.Count == 1 ? "" : "s")}";
    }

    // The logged containers from `node` down (ZTW lists only what is logged; * logs a branch).
    private static List<string> LoggedBelow(TreeNode node)
    {
        var paths = new List<string>();
        Collect(node);
        return paths;

        void Collect(TreeNode n)
        {
            if (n.State == NodeState.Logged)
            {
                paths.Add(n.Item.Path);
                foreach (var child in n.Children)
                {
                    Collect(child);
                }
            }
        }
    }

    private enum TagAction
    {
        Tag,
        Untag,
        Invert,
    }

    // Ctrl-T / Ctrl-U (the drive), Ctrl-F7 / F8 / F9 (the branch): the items
    // of those logged containers that pass the filespec, read off the UI
    // thread, tagged in $Tagged.
    private async Task TagContainersAsync(List<string> containers, TagAction action, string where)
    {
        async Task<List<PSItemEntry>> ReadAsync()
        {
            var found = new List<PSItemEntry>();
            foreach (var container in containers)
            {
                found.AddRange((await _itemSource.GetPSItemsAsync(container, _stop.Token)).Where(_itemList.Spec.IsMatch));
            }

            return found;
        }

        var items = await Reading($"reading {containers.Count:N0} containers of {where} to tag…", ReadAsync());

        var tags = _itemList.Tags!;
        if (action == TagAction.Invert)
        {
            _itemList.InvertTags(items);
        }
        else
        {
            tags.SetTagged(items, action == TagAction.Tag);
        }

        var verb = action switch { TagAction.Tag => "tagged", TagAction.Untag => "untagged", _ => "inverted the tags of" };
        _status = $"{verb} {items.Count:N0} items in {containers.Count:N0} containers of {where}";
    }

    // Where the commands are looked for: the viewer when it has the focus
    // (beside a console it no longer covers the menu), else the item list
    // when it is expanded, else the tree.
    private Element CommandSource => IsViewing && _screen.Focus.Focused is { } viewing ? viewing : _expanded ? _itemView : View;

    // The command menu: the commands within reach of the window in focus
    // (CommandLine.MenuOf), its key line replaced by a message while there is one.
    private CommandLine[] CommandMenuLines(CommandLine statusLine, bool hasMessage)
    {
        var (letters, more, keys) = CommandLine.MenuOf(IsViewing ? "VIEW" : _expanded ? "FILE" : "TREE", CommandSource.ReachableCommands().Select(b => b.Command));
        return [letters, more, hasMessage ? statusLine : keys];
    }

    // F1: the keys of the window in focus: moving (its controller's own keys),
    // then every command within reach, from its bindings, so the list is
    // always what works here.
    private const string SpellKeys = "Shift+letter, 0-9";

    // Text chosen with the mouse went to the clipboard (the Application put it there): say what.
    private void SayCopied(object? sender, SelectionCopiedEventArgs e)
    {
        const int Shown = 40;
        var lines = e.Text.Split(Environment.NewLine).Length;
        _status = lines == 1 ? $"copied \"{TextCells.Truncate(e.Text.Trim(), Shown)}\" to the clipboard" : $"copied {lines} lines to the clipboard";
    }

    private void ShowHelp()
    {
        (string Key, string What)[] moving = _expanded
            ? [("Arrows, PgUp/PgDn, Home/End", "Move"), (SpellKeys, "The next item starting with it"), ("Enter / Esc", "Back to the tree")]
            :
            [
                ("Arrows, PgUp/PgDn, Home/End", "Move"), (SpellKeys, "The next container starting with it"), ("Tab / Shift+Tab", "Next, previous sibling"),
                ("+ / * / -", "Log, log the branch, release"), ("Enter", "The container's items"),
                ("F5 / F6", "Hide, show the grandchildren / children"), ("Shift+F10", "The node's menu"), ("Esc", "Quit"),
            ];
        var items = moving.Select(k => new MenuItem(k.What) { Detail = k.Key }).ToList();
        items.Add(MenuItem.Separator);
        items.AddRange(CommandSource.ReachableCommands()
            .Select(b => b.Command)
            .Where(c => c.Keys.Count > 0) // the menu's labels for keys moving already covers
            .OrderBy(c => c.Placement switch { CommandPlacement.Letters => 0, CommandPlacement.Keys => 1, _ => 2 })
            .ThenBy(c => c.KeysText, StringComparer.OrdinalIgnoreCase)
            .Select(c => new MenuItem(c.Description) { Detail = c.KeysText }));
        var at = _treeWindow.ScreenBounds;
        new ContextMenu(items).Show(_screen, at.Row + 1, at.Column + 2);
    }

    // The themes of every configuration level, and the one $VTreeTheme names
    // (else the one kept, else XTreeGold), with $VTreeWindowStyle's title
    // bars if it asks. The variables are the user's, read here; the files
    // are read off the UI thread (until then the screen keeps its theme).
    private void LoadThemeSoon() => Guarded("Theme", LoadThemeAsync);

    private async Task LoadThemeAsync()
    {
        var read = new ThemeRead(ThemeConfiguration.UserVariablesOf(_session));
        await ConfigSpace().InvokeAsync(read.Read);
        _themes = read.Themes;
        SetTheme(read.Chosen);
        if (read.Problems.Count > 0)
        {
            Say("Theme.psd1: " + string.Join(" · ", read.Problems));
        }
    }

    // A space for reading configuration files (every level: $PROFILE is set
    // there), without the user's profile, so it opens at once.
    private ConsoleSpace ConfigSpace() => _configSpace ??= ConsoleSpace.Start(_session, tags: null, loadProfile: false);

    // Theme.psd1 at every level and the kept choice, read on a space's thread.
    private sealed class ThemeRead((string? Theme, string? WindowStyle) variables)
    {
        public IReadOnlyList<Theme> Themes { get; private set; } = [Theme.Ansi];

        public Theme Chosen { get; private set; } = Theme.Ansi;

        public List<string> Problems { get; } = [];

        public void Read(SessionState space)
        {
            var configuration = new ThemeConfiguration(space) { UserVariables = variables };
            Themes = configuration.Load();
            Problems.AddRange(configuration.Problems);
            Chosen = configuration.WithWindowStyle(configuration.Chosen(Themes, Problems), Problems);
        }
    }

    // Menu.psd1 at every level, read on a space's thread.
    private sealed class MenuRead
    {
        public IReadOnlyList<ApplicationMenuItem> Items { get; private set; } = [];

        public List<string> Problems { get; } = [];

        public void Read(SessionState space) => Items = ApplicationMenu.Load(space, Problems);
    }

    // A choice kept: in the user's session ($VTreeTheme...), here, and in
    // their Settings.psd1, written off the UI thread; the status line says where.
    private async Task KeepAsync(string chosen, string variable, string setting, string value)
    {
        _session.PSVariable.Set("global:" + variable, value); // the user's, not a script's scope
        await KeepSettingAsync(chosen, setting, value);
    }

    // A choice kept in the user's Settings.psd1 only, written off the UI thread.
    private async Task KeepSettingAsync(string chosen, string setting, string value)
    {
        var keep = new SettingWrite(setting, value);
        await ConfigSpace().InvokeAsync(keep.Write);
        _status = keep.Said(chosen);
    }

    private sealed class SettingWrite(string setting, string value)
    {
        private string? _path;
        private string? _error;

        public void Write(SessionState space)
        {
            try
            {
                _path = UserSettings.Set(space, setting, value);
            }
            catch (RuntimeException ex)
            {
                _error = ex.Message;
            }
        }

        public string Said(string chosen) =>
            _error is not null ? $"{chosen}, for this session: it could not be kept ({_error})"
            : _path is not null ? $"{chosen}, kept in {_path}"
            : $"{chosen}, for this session (no profile folder to keep it in)";
    }

    private void SetTheme(Theme theme)
    {
        _screen.Theme = theme;
        _sections.Colors = TreeViewColors.From(theme);
        _app.Invalidate(); // every cell's colour changes
    }

    // Alt+F6 (ZTW's colour toggle): the themes, each shown as the cursor
    // reaches it; Enter keeps it, Esc goes back. Then the windows' title bars.
    private void ShowThemes() => Guarded("Theme", ShowThemesAsync);

    private async Task ShowThemesAsync()
    {
        await Reading("reading the themes", LoadThemeAsync()); // a Theme.psd1 edited meanwhile counts
        var original = _screen.Theme;
        var keep = original;
        var items = new List<MenuItem>();
        foreach (var theme in _themes)
        {
            var themed = theme with { Chrome = original.Chrome };
            items.Add(new MenuItem(theme.Name, () =>
            {
                keep = themed;
                Guarded("Theme", () => KeepAsync($"theme: {theme.Name}", ThemeConfiguration.Variable, ThemeConfiguration.ThemeSetting, theme.Name));
            }) { Detail = theme.Description });
        }

        items.Add(MenuItem.Separator);
        foreach (var chrome in Enum.GetValues<WindowChrome>())
        {
            items.Add(new MenuItem(chrome == WindowChrome.MacOS ? "macOS windows" : "Windows windows", () =>
            {
                keep = original with { Chrome = chrome };
                Guarded("Theme", () => KeepAsync($"windows: {chrome} style", ThemeConfiguration.WindowStyleVariable, ThemeConfiguration.WindowStyleSetting, chrome.ToString()));
            }) { Detail = chrome == WindowChrome.MacOS ? "lights on the left, the title centred" : "the title on the left, ─ □ × on the right" });
        }

        var menu = new ContextMenu(items);
        menu.Select(Math.Max(0, _themes.ToList().FindIndex(t => t.Name == original.Name)));
        menu.SelectionChanged += (s, e) => SetTheme(PreviewOf(menu.Selected, original));
        menu.Closed += (s, e) => _ui.Post(() => SetTheme(keep)); // after the item ran, if one was chosen
        var at = _treeWindow.ScreenBounds;
        menu.Show(_screen, at.Row + 1, at.Column + 2);
    }

    // N's and A's items: Ctrl the tagged ones; in the file window the item;
    // else the tree's folder (not the drive's root), for N or Alt+A only.
    // Null: not this command here (A in the tree is ZTW's Avail).
    private List<(string Path, PSObject Item)>? DateOrAttributeTargets(bool control, bool alt, bool dates)
    {
        if (control)
        {
            return _tags.Select(o => (o.Properties["PSPath"]?.Value as string ?? string.Empty, o)).ToList();
        }

        if (_expanded && !alt)
        {
            return _itemView.Current is { Data: PSObject entry } current ? [(current.Path, entry)] : [];
        }

        var folder = View.Cursor;
        var isFolderCommand = dates || alt;
        return isFolderCommand && folder.Parent is not null && folder.Item.Data is PSObject item ? [(folder.Item.Path, item)] : null;
    }

    // What the theme picker's item at index looks like: a theme with today's
    // title bars, or today's theme with a window style (after the separator).
    private Theme PreviewOf(int index, Theme original)
    {
        if (index < _themes.Count)
        {
            return _themes[index] with { Chrome = original.Chrome };
        }

        var styles = Enum.GetValues<WindowChrome>();
        var style = index - _themes.Count - 1; // past the separator
        return style >= 0 && style < styles.Length ? original with { Chrome = styles[style] } : original;
    }

    // P's items: the tagged ones, else the file window's item, else the tree's folder.
    private List<PSObject> ClipboardItems()
    {
        if (_tags.Count > 0)
        {
            return [.. _tags];
        }

        if (_expanded)
        {
            return _itemView.Current is { Data: PSObject entry } ? [entry] : [];
        }

        return View.Cursor.Item.Data is PSObject folder ? [folder] : [];
    }

    private async Task PutOnClipboardAsync(List<PSObject> items, bool tagged)
    {
        var what = tagged ? TaggedSubject(items.Count) : items.Count == 1 ? "1 item" : $"{items.Count} items";
        var text = FileClipboard.Text(items);
        var files = FileClipboard.Files(items);
        if (await FileClipboard.PutAsync(files, text) == ClipboardPlace.Files)
        {
            var desktop = OperatingSystem.IsWindows() ? "Explorer" : OperatingSystem.IsMacOS() ? "Finder" : "the file manager";
            var others = items.Count - files.Count;
            _status = $"copied {what} to the clipboard: paste in {desktop} to copy them" + (others > 0 ? $" ({others} not files: left out)" : "");
            return;
        }

        using (var tx = _term.BeginWrite())
        {
            tx.SetClipboard(text);
        }

        _status = $"copied the paths of {what} as text" + (FileClipboard.IsRemote
            ? " (an SSH session: the files are on this machine, not on your desktop)"
            : files.Count == 0 ? " (not files)" : " (no desktop clipboard here)");
    }

    private static string TaggedSubject(int count) =>
        count == 1 ? "1 tagged item" : $"{count.ToString("N0", CultureInfo.CurrentCulture)} tagged items";

    // A rename of several items keeps their names: ZTW's *.*
    private const string AllNames = "*.*";

    // A prompt in the command menu's place (Ask): what it shows and what it does with the line.
    private sealed record ItemPrompt(string Title, string Subject, string Label, Func<string, Task> Run)
    {
        // The line it starts with (a rename: the name).
        public string Initial { get; init; } = string.Empty;

        // Tab completes the line as an argument of this command (Copy-Item -Destination), or none.
        public string? Command { get; init; }

        // An empty line is a line (the filespec: everything); an unchanged one too (Copy's "as:").
        public bool AcceptEmpty { get; init; }

        public bool AcceptUnchanged { get; init; }

        // Its history: a ZTW list's code in VTree's file; "": none; null: PowerShell's.
        public string? List { get; init; }

        // The note under the line as it is typed (a rename's PowerShell).
        public Func<string, Task<(string Note, bool IsError)?>>? Describe { get; init; }

        // A path prompt: F2 Browse and F11 bookmarks.
        public bool Browse { get; init; }
    }

    // ZTW's prompt in the command menu's place: what is acted on, then the
    // line, until Enter or Esc. Its history (Up/Down) is a ZTW list of
    // VTree's own file ($VTreeHistoryPath, ZTW.HST: user, 2026-10-26),
    // or PowerShell's (eXecute-like lines). The prompt bar, or null when one
    // is already open.
    // A logged tree's root object (the drive's root folder, the start
    // folder), read in the pool; the Info panel reads it again once it came.
    private sealed class RootRead(SessionMode owner, TreeModel model)
    {
        public void Start() => owner.Guarded("Log", ReadAsync);

        private async Task ReadAsync()
        {
            var root = model.Root;
            var data = await owner._source.ReadDataAsync(root.Item.Path);
            model.Describe(root, data);
            owner._sections.Invalidate(root);
        }
    }

    // Tab at a prompt: PowerShell's completion of the line as the command's
    // argument, found in the profile space at the user's $PWD (read here,
    // with its drive), off the UI thread.
    private sealed class Completer(SessionMode owner, string command)
    {
        public Task<PromptCompletion?> CompleteAsync(string line, int cursor)
        {
            var location = owner._session.Path.CurrentLocation.Path;
            owner._viewerSpace ??= owner.StartProfileSpace();
            return TypedPath.CompleteAsync(owner._viewerSpace, DriveSpec.Of(owner._session, location), location, command, line, cursor);
        }
    }

    // A prompt's history lists (its own, and a rename's other one), from the
    // file $VTreeHistoryPath names, read and written off the UI thread.
    private ZtwHistoryStore HistoryOf(string list)
    {
        var store = new ZtwHistoryStore(ZtwHistory.PathOf(_session), [.. ZtwHistoryStore.ModesFor(list).Modes.Select(ListOf)], _space);
        store.Failed += OnHistoryFailed;
        return store;
    }

    private static string ListOf(HistoryMode mode) => mode.List;

    // Raised off the UI thread: said on it.
    private void OnHistoryFailed(object? sender, string message)
    {
        _historyProblem = message;
        _ui.Post(SayHistoryProblem);
    }

    private string? _historyProblem;

    private void SayHistoryProblem()
    {
        if (Interlocked.Exchange(ref _historyProblem, null) is { } message)
        {
            Say(message);
        }
    }

    // Once the file is read: Up and Down step through it, and a first
    // read seeded from ZTreeWin's own file says so.
    private async Task FillHistoryAsync(ZtwHistoryStore history, LineEditor editor, string list)
    {
        if (await history.LoadAsync() is { } seededFrom)
        {
            Say($"history: started from {seededFrom}");
        }

        editor.History = history.Recent(list);
    }

    private PromptBar? Ask(ItemPrompt ask)
    {
        if (_prompt is not null)
        {
            return null;
        }

        var (title, subject, label, initial, command, list, describe) = (ask.Title, ask.Subject, ask.Label, ask.Initial, ask.Command, ask.List, ask.Describe);

        // A list's code: VTree's history file; "": no history; null: PowerShell's.
        // The file is read off the UI thread (HistoryOf): Up finds it once read.
        var history = string.IsNullOrEmpty(list) ? null : HistoryOf(list);
        var historyPath = history?.Path;
        var editor = new LineEditor(label.PadRight(CommandMenu.TitleWidth - 1), initial)
        {
            History = history is not null ? history.Recent(list!) : list is null ? PromptHistory.Recent(_session) : [],
            ReplaceOnType = historyPath is not null, // ZTW's prompts: what is proposed goes when typing starts
        };
        var prompt = new PromptBar(title + ":", subject, editor) { Complete = command is null ? null : new Completer(this, command).CompleteAsync };
        if (history is not null)
        {
            _ = FillHistoryAsync(history, editor, list!);

            // ZTW's history window over the prompt's lists (File and Dir for a rename), marks and all.
            (prompt.HistoryModes, prompt.HistoryMode) = ZtwHistoryStore.ModesFor(list!);
            prompt.HistoryStore = history;
            prompt.AppendSeparator = ZtwHistoryStore.SeparatorFor(list!);
            prompt.CopyRequested += (s, e) =>
            {
                using var tx = _term.BeginWrite();
                tx.SetClipboard(e.Text);
            };
        }

        prompt.Keys =
        [
            "{◄─┘} OK", "{Esc} Cancel",
            .. historyPath is null ? (string[])["{↑↓} History"] : ["{↑} History", "{F3} Last"],
            .. ask.Browse ? (string[])["{F2} Browse"] : [],
            .. command is null ? (string[])[] : ["{Tab} Complete"],
        ];
        if (ask.Browse)
        {
            prompt.Browse = BrowseAsync;
            prompt.Bookmarks = PickBookmarkAsync;
            prompt.Keys = [.. prompt.Keys, "{F11} Bookmarks"];
        }

        var back = _screen.Focus.Focused;
        _prompt = prompt;
        _desktop.Footer = prompt;
        _screen.Focus.Focus(prompt);
        void Close()
        {
            _prompt = null;
            _desktop.Footer = _menu;
            if (back is not null)
            {
                _screen.Focus.Focus(back);
            }
        }

        // The note follows the line, off the UI thread; a late answer for an older line is dropped.
        async Task DescribeAsync()
        {
            var text = editor.Text.Trim();
            var note = text.Length == 0 || describe is null ? null : await describe(text);
            if (editor.Text.Trim() == text)
            {
                prompt.Note = note?.Note;
                prompt.NoteIsError = note?.IsError ?? false;
            }
        }

        if (describe is not null)
        {
            prompt.Edited += (s, e) => Guarded(title, DescribeAsync);
            Guarded(title, DescribeAsync);
        }

        prompt.Accepted += (s, e) =>
        {
            Close();
            var line = e.Text.Trim();
            if ((!ask.AcceptEmpty && line.Length == 0) || (!ask.AcceptUnchanged && line == initial))
            {
                _status = $"{title.ToLowerInvariant()}: nothing to do";
                return;
            }

            _status = string.Empty;
            if (history is not null && line != initial)
            {
                history.Add(list!, line); // written off the UI thread
            }
            else if (list is null && line.Length > 0 && PromptHistory.Add(_session, line) is { } why)
            {
                _status = $"not in history: {why}";
            }

            Guarded(title, () => ask.Run(line));
        };
        prompt.Cancelled += (s, e) => Close();
        return prompt;
    }

    // F2 at a path prompt (ZTW's Browse, spec §1.9): a tree picker over the
    // logged drives' own trees, starting at the typed path, else where the
    // last choice on that drive was, else the current directory; F4 goes
    // back to the current directory. The path chosen, or null (Esc).
    private readonly Dictionary<string, string> _browsed = new(StringComparer.OrdinalIgnoreCase); // drive → last choice

    private async Task<string?> BrowseAsync(string typed)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        // Every drive with containers (ZTW: < and > go through the disks), the logged ones too; one not
        // logged yet is logged when the window first shows it, without moving the Directory window.
        var drives = _session.InvokeCommand.InvokeScript("Get-PSDrive").Select(o => o.BaseObject).OfType<PSDriveInfo>()
            .Where(d => typeof(System.Management.Automation.Provider.NavigationCmdletProvider).IsAssignableFrom(d.Provider.ImplementingType)
                || _drives.Any(l => l.Drive.Name == d.Name))
            .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (drives.Count == 0)
        {
            return null;
        }

        var current = View.Cursor.Item.Path;
        var start = typed.Trim().Length > 0 ? TypedPath.Resolve(_session, typed.Trim()) : null;
        int DriveOf(string path) => drives.FindIndex(d => path.StartsWith(DriveRoot(d).TrimEnd('\\', '/'), comparison));
        var drive = start is not null && DriveOf(start) is var typedOn and >= 0 ? typedOn : Math.Max(0, drives.FindIndex(d => d.Name == _active!.Drive.Name));
        start ??= _browsed.TryGetValue(drives[drive].Name, out var last) ? last : current;

        var window = new BrowseWindow(
            drives.Select(d => new BrowseDrive(d.Name + ":", () => Log(d, DriveRoot(d), follow: false, show: false).Model)).ToList(),
            drive);
        var height = Math.Max(8, _size.Height - 6);
        var width = Math.Max(30, Math.Min(_size.Width - 4, 100));
        window.Bounds = new Rect(2, Math.Max(0, (_size.Width - width) / 2), Math.Min(height, _size.Height), Math.Min(width, _size.Width));
        _screen.Add(window);
        _screen.Focus.Focus(window.Tree);

        // The cursor on a path (its nearest logged ancestor when a step cannot be read).
        async Task GoAsync(string path)
        {
            var tree = window.Tree;
            var node = await tree.Model.RevealAsync(path, comparison);
            if (window.Tree == tree)
            {
                tree.MoveTo(node);
            }
        }

        var chosen = new TaskCompletionSource<string?>();
        window.Chosen += (s, path) => chosen.TrySetResult(path);
        window.Cancelled += (s, e) => chosen.TrySetResult(null);
        window.CurrentRequested += (s, e) =>
        {
            if (DriveOf(current) is var on and >= 0 && on == window.Drive)
            {
                Guarded("Browse", () => GoAsync(current));
            }
        };
        window.DriveChanged += (s, e) =>
        {
            _screen.Focus.Focus(window.Tree);
            var shown = drives[window.Drive];
            Guarded("Browse", () => GoAsync(_browsed.TryGetValue(shown.Name, out var there) ? there : DriveRoot(shown)));
        };
        Guarded("Browse", () => GoAsync(start));

        var path = await chosen.Task;
        window.Detach();
        _screen.Remove(window);
        if (path is not null)
        {
            _browsed[drives[window.Drive].Name] = path;
        }

        return path;
    }

    // A folder in the bookmarks: first, the oldest of the last 10 dropped.
    private void Bookmark(string path)
    {
        _bookmarks.Add(string.Empty, path);
        _bookmarks.Trim(BookmarkCount);
        _bookmarkAt = null;
    }

    // [ and ]: the next older or newer bookmark, without reordering them; at
    // either end they stop (ZTW's "bookmarks wrap" option is off by default).
    private async Task StepBookmarkAsync(bool older)
    {
        var items = _bookmarks.Items;
        if (items.Count == 0)
        {
            _status = "no bookmarks yet: a container is one once its items have been shown (Enter)";
            return;
        }

        var at = _bookmarkAt ?? (items[0] == View.Cursor.Item.Path ? 0 : -1);
        var next = at + (older ? 1 : -1);
        if (next < 0 || next >= items.Count)
        {
            _status = older ? "no older bookmark" : "no newer bookmark";
            return;
        }

        _bookmarkAt = next;
        await GoToFolderAsync(items[next]);
        _bookmarkAt = next; // going there is not a visit that reorders them
        _status = $"bookmark {next + 1} of {items.Count}: {items[next]}";
    }

    // F11 (and at a path prompt): the bookmarks, newest at the bottom; Enter
    // picks one, Del forgets it. The folder picked, or null.
    private async Task<string?> PickBookmarkAsync(string typed)
    {
        if (_bookmarks.Items.Count == 0)
        {
            _status = "no bookmarks yet: a container is one once its items have been shown (Enter)";
            return null;
        }

        var window = new HistoryWindow(_bookmarks, [new HistoryMode("Bookmarks", string.Empty)], 0, atNewest: true) { Plain = true, Title = "Bookmarks" };
        var height = Math.Min(HistoryWindow.HeightFor(_bookmarks.Items.Count), Math.Max(HistoryWindow.HeightFor(1), _size.Height - 6));
        var width = Math.Max(30, Math.Min(_size.Width - 8, 90));
        window.Bounds = new Rect(2, Math.Max(0, (_size.Width - width) / 2), height, Math.Min(width, _size.Width));
        var back = _screen.Focus.Focused;
        _screen.Add(window);
        _screen.Focus.Focus(window);
        var chosen = new TaskCompletionSource<string?>();
        window.Retrieved += (s, e) => chosen.TrySetResult(e.Text);
        window.Cancelled += (s, e) => chosen.TrySetResult(null);
        var path = await chosen.Task;
        _screen.Remove(window);
        if (back is not null && back.Screen is not null)
        {
            _screen.Focus.Focus(back);
        }

        return path;
    }

    // The tree's cursor on a folder of a logged drive (its drive shown), as far as it can be read.
    private async Task GoToFolderAsync(string path)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (_drives.FirstOrDefault(d => path.StartsWith(DriveRoot(d.Drive).TrimEnd('\\', '/'), comparison)) is not { } drive)
        {
            _status = $"{path}: its drive is not logged (L)";
            return;
        }

        if (drive != _active)
        {
            Show(drive);
        }

        var node = await drive.Model.RevealAsync(path, comparison);
        drive.View.MoveTo(node);
    }

    // F9: the Application Menu (spec §3.5), Menu.psd1 at every level. A
    // command runs in an idle console of the drive, typed as a line (it is
    // seen, and goes into PowerShell's history), with $Item, $Path and
    // $Directory set there for the item under the cursor.
    private async Task ShowMenuAsync()
    {
        var read = new MenuRead();
        await Reading("reading the menu", ConfigSpace().InvokeAsync(read.Read)); // Menu.psd1 at every level, off the UI thread
        var (items, problems) = (read.Items, read.Problems);
        if (problems.Count > 0)
        {
            Say("Menu.psd1: " + string.Join(" · ", problems));
        }

        if (items.Count == 0)
        {
            _status = "the menu is empty: add commands to Menu.psd1 next to your profile";
            return;
        }

        var model = new TreeModel(new ApplicationMenuSource(items), ApplicationMenuSource.Root("Application Menu"), TreeModel.SourceOrder);
        var window = new MenuTreeWindow(model, "Application Menu");
        var height = Math.Max(8, _size.Height - 6);
        var width = Math.Max(30, Math.Min(_size.Width - 8, 100));
        window.Bounds = new Rect(2, Math.Max(0, (_size.Width - width) / 2), Math.Min(height, _size.Height), Math.Min(width, _size.Width));
        var back = _screen.Focus.Focused;
        _screen.Add(window);
        _screen.Focus.Focus(window.Tree);
        await model.LogAsync(model.Root);
        if (model.Root.Children.Count > 0)
        {
            window.Tree.MoveTo(model.Root.Children[0]);
        }

        var chosen = new TaskCompletionSource<ApplicationMenuItem?>();
        window.Chosen += (s, e) => chosen.TrySetResult(e.Node.Item.Data as ApplicationMenuItem);
        window.Cancelled += (s, e) => chosen.TrySetResult(null);
        var item = await chosen.Task;
        window.Tree.Detach();
        _screen.Remove(window);
        if (back is not null && back.Screen is not null)
        {
            _screen.Focus.Focus(back);
        }

        if (item?.Script is { } script)
        {
            RunMenuItem(item.Name, script);
        }
    }

    private void RunMenuItem(string name, string script)
    {
        // The item under the cursor: the file window's, else the tree's folder.
        var (data, path, directory) = _expanded && _itemView.Current is { } entry
            ? (entry.Data, entry.Path, _session.Path.ParseParent(entry.Path, string.Empty))
            : (View.Cursor.Item.Data, View.Cursor.Item.Path, View.Cursor.Item.Path);
        var console = IdleConsoleFor(_active!);
        console.Space.Post(session =>
        {
            session.PSVariable.Set("Item", data);
            session.PSVariable.Set("Path", path);
            session.PSVariable.Set("Directory", directory);
        });
        var line = script.ReplaceLineEndings("; "); // one line, as typed
        console.TypedAhead.AddRange(line.Select(c => new KeyInput(KeyCode.Character, c)));
        console.TypedAhead.Add(new KeyInput(KeyCode.Enter));
        _status = $"menu: {name}";
        Guarded("Menu", () => ExecuteAsync(console));
    }

    // ZTW's confirmation in the command menu's place, awaited on the UI thread.
    private Task<ConfirmChoice> ConfirmAsync(string title, string subject, string label, string target, string question, bool offerAll) =>
        ConfirmAsync(new ConfirmBar(title, subject, label, target, question, offerAll));

    private Task<ConfirmChoice> ConfirmAsync(ConfirmBar bar)
    {
        var answered = new TaskCompletionSource<ConfirmChoice>();
        var back = _screen.Focus.Focused;
        _desktop.Footer = bar;
        _screen.Focus.Focus(bar);
        bar.Answered += (s, choice) =>
        {
            _desktop.Footer = _menu;
            if (back is not null)
            {
                _screen.Focus.Focus(back);
            }

            answered.TrySetResult(choice);
        };
        return answered.Task;
    }

    private static string Quoted(string text) => "'" + CodeGeneration.EscapeSingleQuotedStringContent(text) + "'";

    // The line's PowerShell, for the note under a rename line: "= …", or why it is not valid.
    private async Task<(string Note, bool IsError)?> TranslateNoteAsync(string line)
    {
        const string Translate = "param([string] $Line) [VTree.RenamePlan]::Translate($ExecutionContext.SessionState, $Line).Expression";
        try
        {
            var result = await _space.InvokeAsync(Translate, new Dictionary<string, object?> { ["Line"] = line }, null, CancellationToken.None);
            // A plain name is itself: nothing to explain.
            return result.Count > 0 && result[0]?.BaseObject is string expression && expression != line && expression != Quoted(line) ? ("= " + expression, false) : null;
        }
        catch (RuntimeException ex)
        {
            return (Innermost(ex).Message, true);
        }
    }

    private static Exception Innermost(Exception ex)
    {
        while (ex.InnerException is { } inner && ex is RuntimeException or System.Reflection.TargetInvocationException)
        {
            ex = inner;
        }

        return ex;
    }

    // The new names a line gives the items, computed in the global space
    // (RenamePlan); a countdown that runs out asks for the number to go on
    // from (spec §3.3.3), then computes again. Null: stopped, said why.
    private async Task<IReadOnlyList<RenamedItem>?> NewNamesAsync(string title, string subject, List<string> paths, string line, Hashtable restarts)
    {
        const string Compute = """
            param([string[]] $Paths, [string] $Line, [hashtable] $Restarts)
            $plan = [VTree.RenamePlan]::new($Line, [System.Management.Automation.PSObject[]] @(Get-Item -LiteralPath $Paths -Force -ErrorAction Stop))
            foreach ($index in $Restarts.Keys) { $plan.Restarts[[int] $index] = [long] $Restarts[$index] }
            , $plan.Compute($ExecutionContext.SessionState)
            """;
        var drive = DriveSpec.Of(_session, paths[0]);
        try
        {
            var result = await _space.InvokeAsync(Compute, new Dictionary<string, object?> { ["Paths"] = paths.ToArray(), ["Line"] = line, ["Restarts"] = restarts }, drive, CancellationToken.None);
            return result.Select(o => o.BaseObject).OfType<IEnumerable<RenamedItem>>().SelectMany(r => r).ToList();
        }
        catch (RuntimeException ex) when (Innermost(ex) is RenameSequenceException sequence)
        {
            var done = new TaskCompletionSource<IReadOnlyList<RenamedItem>?>();
            var asked = Ask(new ItemPrompt(title, subject, "Enter new sequence number:", async number =>
            {
                if (!long.TryParse(number, NumberStyles.Integer, CultureInfo.CurrentCulture, out var value) || value < 0)
                {
                    _status = $"'{number}' is not a sequence number: nothing renamed";
                    done.TrySetResult(null);
                    return;
                }

                restarts[sequence.Index] = value;
                done.TrySetResult(await NewNamesAsync(title, subject, paths, line, restarts));
            })
            {
                AcceptUnchanged = true,
                List = string.Empty,
            });
            if (asked is not null)
            {
                asked.Cancelled += (s, e) => done.TrySetResult(null); // Esc: the rest is cancelled
            }

            return await done.Task;
        }
        catch (RuntimeException ex)
        {
            _status = $"{title.ToLowerInvariant()}: {Innermost(ex).Message}";
            return null;
        }
    }

    // R (one item) and Ctrl-R (the tagged ones): ZTW's rename prompt, in its
    // language or PowerShell (CLAUDE.md, "The rename language"). Its history
    // is ZTW's list for files or directories; the rename goes into
    // PowerShell's history as the command it is (`source` | New-ItemName |
    // Rename-Item), so it can be repeated at a prompt.
    private void AskRename(string title, string subject, List<string> paths, string initial, string list, string source)
    {
        if (!RefusedReadOnly("Rename", paths))
        {
            AskRenameTo(title, subject, paths, initial, list, source);
        }
    }

    private void AskRenameTo(string title, string subject, List<string> paths, string initial, string list, string source) =>
        Ask(new ItemPrompt(title, subject, "to:", line => RenameAsync(title, subject, paths, line, source))
        {
            Initial = initial,
            List = list,
            Describe = TranslateNoteAsync,
        });

    private async Task RenameAsync(string title, string subject, List<string> paths, string line, string source)
    {
        if (await NewNamesAsync(title, subject, paths, line, []) is not { } renamed)
        {
            return;
        }

        // Rename protection "Confirm" (ZTW's default, spec §3.3.1): each of several items, or one whose line was not a plain name.
        var chosen = new List<RenamedItem>();
        var all = false;
        foreach (var one in renamed.Where(r => r.NewName != r.Name))
        {
            var ask = !all && (paths.Count > 1 || one.NewName != line);
            var answer = ask ? await ConfirmAsync("RENAMING:", one.Name, "to:", one.NewName, "Rename this item?", offerAll: paths.Count > 1) : ConfirmChoice.Yes;
            if (answer == ConfirmChoice.Cancel)
            {
                break;
            }

            all |= answer == ConfirmChoice.All;
            if (answer != ConfirmChoice.No)
            {
                chosen.Add(one);
            }
        }

        if (chosen.Count == 0)
        {
            _status = $"{title.ToLowerInvariant()}: nothing renamed";
            return;
        }

        var command = $"{source} | New-ItemName -Mask {Quoted(line)} | Rename-Item";
        if (PromptHistory.Add(_session, command) is { } why)
        {
            Say($"not in history: {why}");
        }

        var drive = _active!;
        var job = await new Operations(_session, _threadJobs, drive.Live).RenameAsync(chosen.Select(c => c.PSPath).ToList(), chosen.Select(c => c.NewName).ToList());
        var target = chosen.Count == 1 ? chosen[0].NewName : $"{chosen.Count} new names";
        Track(new ItemOperation(job, "Rename", chosen.Count == 1 ? chosen[0].Name : subject, target, chosen.Count), drive, destination: null);
    }

    // D, Ctrl+D, Alt+P (spec FN-03, FC-04, DN-04, DA-11). Careful by design
    // (user: "be super careful"): files and folders only (other providers
    // are not built yet); every confirmation's default is No; read-only,
    // hidden and system items need a second yes; links are never deleted or
    // gone through; nothing at a drive's root is pruned; and the job checks
    // everything again on the drive before it removes anything (Operations).
    // The Recycle Bin (F4) is not built: what is deleted is gone.

    // A file system item's read-only, hidden and system attributes, or null when it has none of them.
    private static string? Protection(object? data) =>
        (data as PSObject)?.BaseObject is FileSystemInfo info
        && (info.Attributes & (FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System)) is var flags and not 0
            ? flags.ToString().ToLowerInvariant()
            : null;

    private string ParentOf(string path) => _session.Path.ParseParent(path, string.Empty);

    // D, Del in the file window: the item under the cursor.
    private async Task DeleteItemAsync(string path, string name, object? data)
    {
        if (RefusedReadOnly("Delete", [path], CopyOutHint))
        {
            return;
        }

        if ((data as PSObject)?.BaseObject is not FileSystemInfo info)
        {
            _status = $"D deletes files and folders: {name} is not one (other drives are not built yet)";
            return;
        }

        if (await Reading($"delete: looking at {name}", ItemLinks.TargetAsync(info)) is { } target)
        {
            _status = $"{name} is a link (to {target}): not deleted";
            return;
        }

        if (await ConfirmAsync("DELETE:", name, "in:", ParentOf(path), "Delete this item?", offerAll: false) != ConfirmChoice.Yes)
        {
            _status = "delete: nothing deleted";
            return;
        }

        var force = false;
        if (Protection(data) is { } protection)
        {
            if (await ConfirmAsync("DELETE:", name, "is:", protection, "Delete it anyway?", offerAll: false) != ConfirmChoice.Yes)
            {
                _status = $"delete: {name} kept";
                return;
            }

            force = true;
        }

        await StartDeleteAsync([path], force, name);
    }

    // D, Del in the tree: the folder, when it is empty (ZTW: Alt+P prunes a branch).
    private async Task DeleteFolderAsync(TreeNode node)
    {
        var name = node.Item.Name;
        if (node.Parent is null)
        {
            _status = "D deletes a folder: a drive's root is not one to delete";
            return;
        }
        if (RefusedReadOnly("Delete", [node.Item.Path], CopyOutHint))
        {
            return;
        }

        if ((node.Item.Data as PSObject)?.BaseObject is not DirectoryInfo folder)
        {
            _status = $"D deletes folders: {name} is not one (other drives are not built yet)";
            return;
        }

        if (await Reading($"delete: looking at {name}", ItemLinks.TargetAsync(folder)) is { } target)
        {
            _status = $"{name} is a link (to {target}): not deleted";
            return;
        }

        if (node.State == NodeState.Logged && node.Children.Count > 0)
        {
            _status = $"{name} has folders in it: not deleted (Alt+P prunes the branch)";
            return;
        }

        if (_itemList.Scope == PSItemScope.Container && _itemList.Container == node.Item.Path && _itemList.TotalCount > 0)
        {
            _status = $"{name} holds {_itemList.TotalCount:N0} items: not deleted (Alt+P prunes it)";
            return;
        }

        if (await ConfirmAsync("DELETE folder:", name, "in:", ParentOf(node.Item.Path), "Delete this folder?", offerAll: false) != ConfirmChoice.Yes)
        {
            _status = "delete: nothing deleted";
            return;
        }

        var force = false;
        if (Protection(node.Item.Data) is { } protection)
        {
            if (await ConfirmAsync("DELETE folder:", name, "is:", protection, "Delete it anyway?", offerAll: false) != ConfirmChoice.Yes)
            {
                _status = $"delete: {name} kept";
                return;
            }

            force = true;
        }

        await StartDeleteAsync([node.Item.Path], force, name);
    }

    // Ctrl+D, Ctrl+Del: the tagged items. ZTW asks first whether to ask for
    // each one (Yes by default here); a protected one always asks. Esc at
    // any question deletes nothing at all.
    private async Task DeleteTaggedAsync()
    {
        var tagged = _tags.ToList();
        if (tagged.Count == 0)
        {
            _status = "Ctrl+D deletes the tagged items: none are tagged";
            return;
        }
        if (RefusedReadOnly("Delete", tagged.Select(o => o.Properties["PSPath"]?.Value as string).OfType<string>(), CopyOutHint))
        {
            return;
        }

        var others = tagged.Count(o => o.BaseObject is not FileSystemInfo);
        if (others > 0)
        {
            _status = $"Ctrl+D deletes files and folders: {others:N0} tagged item{(others == 1 ? " is" : "s are")} not (untag {(others == 1 ? "it" : "them")} first)";
            return;
        }

        var subject = TaggedSubject(tagged.Count);
        var each = await ConfirmAsync(new ConfirmBar("DELETE:", subject, "if No:", "all of them are deleted, without asking", "Ask before each item?", offerAll: false) { Default = ConfirmChoice.Yes });
        if (each == ConfirmChoice.Cancel)
        {
            _status = "delete: nothing deleted";
            return;
        }

        var plain = new List<string>();
        var forced = new List<string>();
        var all = each == ConfirmChoice.No;
        var allProtected = false;
        foreach (var item in tagged)
        {
            var info = (FileSystemInfo)item.BaseObject;
            var path = item.Properties["PSPath"]?.Value as string ?? info.FullName;
            if (!all)
            {
                var answer = await ConfirmAsync("DELETING:", info.Name, "in:", info is FileInfo file ? file.DirectoryName ?? string.Empty : (info as DirectoryInfo)?.Parent?.FullName ?? string.Empty, "Delete this item?", offerAll: true);
                if (answer == ConfirmChoice.Cancel)
                {
                    _status = "delete: cancelled, nothing deleted";
                    return;
                }

                all |= answer == ConfirmChoice.All;
                if (answer == ConfirmChoice.No)
                {
                    continue;
                }
            }

            if (Protection(item) is { } protection)
            {
                if (!allProtected)
                {
                    var anyway = await ConfirmAsync("DELETING:", info.Name, "is:", protection, "Delete it anyway?", offerAll: true);
                    if (anyway == ConfirmChoice.Cancel)
                    {
                        _status = "delete: cancelled, nothing deleted";
                        return;
                    }

                    if (anyway == ConfirmChoice.No)
                    {
                        continue;
                    }

                    allProtected |= anyway == ConfirmChoice.All;
                }

                forced.Add(path);
            }
            else
            {
                plain.Add(path);
            }
        }

        if (plain.Count + forced.Count == 0)
        {
            _status = "delete: nothing deleted";
            return;
        }

        if (plain.Count > 0)
        {
            await StartDeleteAsync(plain, force: false, TaggedSubject(plain.Count));
        }

        if (forced.Count > 0)
        {
            await StartDeleteAsync(forced, force: true, TaggedSubject(forced.Count) + " (read-only, hidden or system)");
        }
    }

    private async Task StartDeleteAsync(List<string> paths, bool force, string subject)
    {
        var drive = _active!;
        var job = await new Operations(_session, _threadJobs, drive.Live) { Tags = _tags }.DeleteAsync(paths, force);
        Track(new ItemOperation(job, "Delete", subject, string.Empty, paths.Count), drive, destination: null);
    }

    // The folders of a branch's logged part (the node's children, theirs...), as the tree read them.
    private static List<FileSystemInfo> FoldersBelow(TreeNode node)
    {
        var folders = new List<FileSystemInfo>();
        var pending = new Stack<TreeNode>();
        pending.Push(node);
        while (pending.TryPop(out var at))
        {
            foreach (var child in at.State == NodeState.Logged ? at.Children : [])
            {
                if ((child.Item.Data as PSObject)?.BaseObject is DirectoryInfo folder)
                {
                    folders.Add(folder);
                }

                pending.Push(child);
            }
        }

        return folders;
    }

    // Alt+P (spec DA-11): the cursor's folder's branch, through what is
    // logged: a warning when part of it was never read (that part, and the
    // folders above it, stay), then options (F2 force, F5 keep the folder
    // and its own items, F6 empty folders only) and the word PRUNE typed.
    private async Task PruneAsync(TreeNode node)
    {
        var name = node.Item.Name;
        if (node.Parent is null)
        {
            _status = "Alt+P prunes a folder: not a drive's root";
            return;
        }
        if (RefusedReadOnly("Prune", [node.Item.Path], CopyOutHint))
        {
            return;
        }

        if ((node.Item.Data as PSObject)?.BaseObject is not DirectoryInfo folder)
        {
            _status = $"Alt+P prunes folders: {name} is not one (other drives are not built yet)";
            return;
        }

        if (await Reading($"prune: looking at {name}", ItemLinks.TargetAsync(folder)) is { } target)
        {
            _status = $"{name} is a link (to {target}): not pruned";
            return;
        }

        if (node.State != NodeState.Logged)
        {
            _status = $"{name} was never read: log it first (+, or * for the branch), then Alt+P";
            return;
        }

        // Which of the branch's folders are links, read off the UI thread.
        var linked = await Reading($"prune: looking for links in {name}", ItemLinks.AmongAsync(FoldersBelow(node)));

        // The logged folders of the branch only: a link, or a folder never
        // read, is left out whole (nothing in it is touched, so it and the
        // folders above it stay).
        var containers = new List<TreeNode>();
        var unread = 0;
        var links = 0;
        void Walk(TreeNode at)
        {
            if (at != node && (at.Item.Data as PSObject)?.BaseObject is DirectoryInfo sub && linked.Contains(sub))
            {
                links++;
                return;
            }

            if (at.State != NodeState.Logged)
            {
                unread++;
                return;
            }

            containers.Add(at);
            foreach (var child in at.Children)
            {
                Walk(child);
            }
        }

        Walk(node);
        if (unread + links > 0)
        {
            var left = string.Join(", ", new[] { unread > 0 ? $"{unread:N0} never read" : null, links > 0 ? $"{links:N0} links" : null }.OfType<string>());
            var go = await ConfirmAsync("PRUNE:", name, "note:", $"{left}: what they hold, and the folders above them, stay", "Continue?", offerAll: false);
            if (go != ConfirmChoice.Yes)
            {
                _status = "prune: nothing deleted";
                return;
            }
        }

        var (force, keepTop, emptyOnly) = (false, false, false);
        string Options() =>
            $"{name}   F2 force: {(force ? "yes" : "no")}   F5 keep the folder: {(keepTop ? "yes" : "no")}   F6 empty folders only: {(emptyOnly ? "yes" : "no")}";
        var deepestFirst = containers.OrderByDescending(n => n.Depth).Select(n => n.Item.Path).ToList();
        var prompt = Ask(new ItemPrompt("PRUNE", Options(), "type PRUNE:", async word =>
        {
            if (!string.Equals(word, "PRUNE", StringComparison.OrdinalIgnoreCase))
            {
                _status = "prune: the word typed was not PRUNE, nothing deleted";
                return;
            }

            var drive = _active!;
            var job = await new Operations(_session, _threadJobs, drive.Live) { Tags = _tags }.PruneAsync(node.Item.Path, deepestFirst, keepTop, emptyOnly, force);
            Track(new ItemOperation(job, "Prune", name, string.Empty, deepestFirst.Count), drive, destination: null);
        })
        {
            List = string.Empty, // PRUNE is never kept in a history
        });
        if (prompt is null)
        {
            return;
        }

        prompt.Keys = ["{◄─┘} Prune", "{Esc} Cancel", "{F2} Force (read-only, hidden, system)", "{F5} Keep the folder", "{F6} Empty folders only"];
        prompt.Toggles = new Dictionary<KeyCode, Action>
        {
            [KeyCode.F2] = () => { force = !force; prompt.Subject = Options(); },
            [KeyCode.F5] = () => { keepTop = !keepTop; prompt.Subject = Options(); },
            [KeyCode.F6] = () => { emptyOnly = !emptyOnly; prompt.Subject = Options(); },
        };
    }

    // N, Ctrl+N (spec 02 P-DATE): the line is a date and time (Set), or an
    // offset from each item's own (Adjust; Increment for tagged items: each
    // from the previous one's new value). F2 puts now on the line, Tab the
    // first item's value; F4 changes which timestamp (Written, Created,
    // Accessed, all), F5 the mode. Files and folders only.
    private void AskNewDate(List<(string Path, PSObject Item)> targets, bool tagged)
    {
        if (targets.Count == 0)
        {
            _status = tagged ? "Ctrl+N changes the tagged items' dates: none are tagged" : "N changes an item's date: there is none here";
            return;
        }

        if (targets.FirstOrDefault(t => t.Item.BaseObject is not FileSystemInfo) is { Path: { } other })
        {
            _status = $"N changes the dates of files and folders: {other} is not one";
            return;
        }

        var items = targets.Select(t => (t.Path, Info: (FileSystemInfo)t.Item.BaseObject)).ToList();
        var (kind, mode) = (TimestampKind.Written, TimestampMode.Set);
        var subjectName = tagged ? TaggedSubject(items.Count) : items[0].Info.Name;
        string Original() => ItemTimes.Of(items[0].Info, ItemTimes.Properties(kind) is { Count: > 0 } names ? names[0] : "LastWriteTime").ToString(ItemTimes.Format, CultureInfo.InvariantCulture);
        string Subject() => $"{subjectName}   F4 {kind}   F5 {mode}   now: {Original()}";
        PromptBar? prompt = null;
        prompt = Ask(new ItemPrompt("NEW DATE", Subject(), "date:", line => SetDatesAsync(items, kind, mode, line))
        {
            Initial = Original(),
            List = string.Empty, // not PowerShell's history: ZTW's own list for dates is not known yet
        });
        if (prompt is null)
        {
            return;
        }

        void Put(string text) => prompt.Editor.Replace(0, prompt.Editor.Text.Length, text);
        prompt.Keys = ["{◄─┘} Set", "{Esc} Cancel", "{F2} Now", "{Tab} Original", "{F4} Which", "{F5} Set/Adjust" + (tagged ? "/Increment" : string.Empty), "+1y-5n  -3d+10se"];
        prompt.Toggles = new Dictionary<KeyCode, Action>
        {
            [KeyCode.F2] = () => Put(DateTime.Now.ToString(ItemTimes.Format, CultureInfo.InvariantCulture)),
            [KeyCode.Tab] = () => Put(Original()),
            [KeyCode.F4] = () => { kind = (TimestampKind)(((int)kind + 1) % 4); prompt.Subject = Subject(); },
            [KeyCode.F5] = () =>
            {
                mode = (TimestampMode)(((int)mode + 1) % (tagged ? 3 : 2));
                Put(mode == TimestampMode.Set ? Original() : string.Empty);
                prompt.Subject = Subject();
            },
        };
    }

    private async Task SetDatesAsync(List<(string Path, FileSystemInfo Info)> items, TimestampKind kind, TimestampMode mode, string line)
    {
        var names = ItemTimes.Properties(kind);
        if (names.Count == 0)
        {
            _status = "new date: Linux cannot set the time an item was created";
            return;
        }

        var changes = new List<ItemPropertyChange>();
        if (mode == TimestampMode.Set)
        {
            foreach (var (path, info) in items)
            {
                foreach (var name in names)
                {
                    if (!ItemTimes.TryParseSet(line, ItemTimes.Of(info, name), out var value))
                    {
                        _status = $"new date: '{line}' is not a date and time ({ItemTimes.Format}, a date alone, or a time alone)";
                        return;
                    }

                    changes.Add(new ItemPropertyChange(path, name, value));
                }
            }
        }
        else
        {
            if (!ItemTimes.TryParseOffset(line, out var offset))
            {
                _status = $"new date: '{line}' is not an offset (+1y-5n: d m y days months years, h n s hours minutes seconds, e even second)";
                return;
            }

            foreach (var name in names)
            {
                DateTime? previous = null; // Increment: each item from the one before
                foreach (var (path, info) in items)
                {
                    var from = mode == TimestampMode.Increment && previous is { } before ? before : ItemTimes.Of(info, name);
                    var value = offset(from);
                    changes.Add(new ItemPropertyChange(path, name, value));
                    previous = value;
                }
            }
        }

        var drive = _active!;
        var job = await new Operations(_session, _threadJobs, drive.Live).SetPropertiesAsync(changes);
        Track(new ItemOperation(job, "New date", items.Count == 1 ? items[0].Info.Name : TaggedSubject(items.Count), line, items.Count), drive, destination: null);
    }

    // A, Ctrl+A, Alt+A (spec 02 P-ATTR): Windows' R A S H as a change
    // string (+A-R); Linux's and macOS's mode, octal or chmod's symbols. Alt+A
    // on a folder: F4 also its logged subfolders. Files and folders only.
    private void AskAttributes(List<(string Path, PSObject Item)> targets, bool tagged, TreeNode? folder)
    {
        if (targets.Count == 0)
        {
            _status = tagged ? "Ctrl+A changes the tagged items' attributes: none are tagged" : "A changes an item's attributes: there is none here";
            return;
        }

        if (targets.FirstOrDefault(t => t.Item.BaseObject is not FileSystemInfo) is { Path: { } other })
        {
            _status = $"A changes the attributes of files and folders: {other} is not one";
            return;
        }

        var items = targets.Select(t => (t.Path, Info: (FileSystemInfo)t.Item.BaseObject)).ToList();
        var below = false;
        var name = tagged ? TaggedSubject(items.Count) : items[0].Info.Name;
        string Now() => OperatingSystem.IsWindows() ? ItemAttributes.Show(items[0].Info.Attributes) : ItemAttributes.ShowMode(items[0].Info.UnixFileMode);
        string Subject() => $"{name}   now: {Now()}" + (folder is null ? string.Empty : $"   F4 logged subfolders too: {(below ? "yes" : "no")}");
        var prompt = Ask(new ItemPrompt("ATTRIBUTES", Subject(), OperatingSystem.IsWindows() ? "change:" : "mode:", line => SetAttributesAsync(items, folder is not null && below ? folder : null, line))
        {
            List = string.Empty, // not PowerShell's history: ZTW's own list for attributes is not known yet
        });
        if (prompt is null)
        {
            return;
        }

        prompt.Keys = OperatingSystem.IsWindows()
            ? ["{◄─┘} Change", "{Esc} Cancel", "+R -R read-only", "+A archive", "+S system", "+H hidden", .. folder is null ? (string[])[] : ["{F4} Subfolders too"]]
            : ["{◄─┘} Change", "{Esc} Cancel", "0644  755", "u+x  go-w  a=r", .. folder is null ? (string[])[] : ["{F4} Subfolders too"]];
        if (folder is not null)
        {
            prompt.Toggles = new Dictionary<KeyCode, Action> { [KeyCode.F4] = () => { below = !below; prompt.Subject = Subject(); } };
        }
    }

    private async Task SetAttributesAsync(List<(string Path, FileSystemInfo Info)> items, TreeNode? withSubfolders, string line)
    {
        // Alt+A with F4: the folder's logged subfolders too (links left out, and what is below them).
        if (withSubfolders is not null)
        {
            var linked = await Reading("attributes: looking for links", ItemLinks.AmongAsync(FoldersBelow(withSubfolders))); // read off the UI thread
            void Walk(TreeNode at)
            {
                foreach (var child in at.State == NodeState.Logged ? at.Children : [])
                {
                    if ((child.Item.Data as PSObject)?.BaseObject is DirectoryInfo sub && !linked.Contains(sub))
                    {
                        items.Add((child.Item.Path, sub));
                        Walk(child);
                    }
                }
            }

            Walk(withSubfolders);
        }

        var changes = new List<ItemPropertyChange>();
        if (OperatingSystem.IsWindows())
        {
            if (!ItemAttributes.TryParseChange(line, out var add, out var remove))
            {
                _status = $"attributes: '{line}' is not a change (+R -H: R read-only, A archive, S system, H hidden)";
                return;
            }

            changes.AddRange(items.Select(i => new ItemPropertyChange(i.Path, "Attributes", ItemAttributes.Apply(i.Info.Attributes, add, remove))));
        }
        else
        {
            foreach (var (path, info) in items)
            {
                if (!ItemAttributes.TryParseMode(line, info.UnixFileMode, out var mode, out var why))
                {
                    _status = "attributes: " + why;
                    return;
                }

                changes.Add(new ItemPropertyChange(path, "UnixFileMode", mode));
            }
        }

        var drive = _active!;
        var job = await new Operations(_session, _threadJobs, drive.Live).SetPropertiesAsync(changes);
        Track(new ItemOperation(job, "Attributes", items.Count == 1 ? items[0].Info.Name : $"{items.Count:N0} items", line, items.Count), drive, destination: null);
    }

    // M in the tree (spec DN-11): a folder in the cursor's folder. \ or /
    // make levels (a\b\c); colon pairs give dates as in a rename
    // (Backup :yyyy-mm-dd:); F4 goes to the new folder once it is made. The
    // history is ZTW's directory-name list (dn), as for a folder's rename.
    private void AskMakeFolder(TreeNode node)
    {
        if (IsList(_active!))
        {
            _status = $"M makes a folder: {DriveLabel(_active!.Drive)} has none";
            return;
        }

        if (RefusedReadOnly("Make", [node.Item.Path]))
        {
            return;
        }

        var goThere = false;
        string Subject() => $"{node.Item.Name}   F4 go to it after: {(goThere ? "yes" : "no")}";
        var prompt = Ask(new ItemPrompt("MAKE folder in", Subject(), "name:", name => MakeFolderAsync(node.Item.Path, name, goThere))
        {
            List = ZtwHistory.DirectoryRename,
        });
        if (prompt is null)
        {
            return;
        }

        prompt.Keys = ["{◄─┘} Make", "{Esc} Cancel", "{↑} History", "{\\} A level", "{F4} Go to it after"];
        prompt.Toggles = new Dictionary<KeyCode, Action>
        {
            [KeyCode.F4] = () => { goThere = !goThere; prompt.Subject = Subject(); },
        };
    }

    private async Task MakeFolderAsync(string parent, string line, bool goThere)
    {
        if (await FolderNameAsync(line) is not { } name)
        {
            return;
        }

        var drive = _active!;
        var job = await new Operations(_session, _threadJobs, drive.Live).MakeFolderAsync(parent, name);
        Track(new ItemOperation(job, "Make", name, parent), drive, destination: parent);
        if (goThere)
        {
            var made = _session.Path.Combine(parent, name);
            job.StateChanged += (s, e) =>
            {
                if (e.JobStateInfo.State == JobState.Completed)
                {
                    _ui.Post(() => Guarded("Make", () => GoToFolderAsync(made)));
                }
            };
        }
    }

    // Alt+G in the tree (spec DA-05, §3.2.2): the cursor's container, with
    // everything in it, into another, as ZTW's Graft. One prompt, "to:"
    // (ZTW's destination list, F2 Browse, F11 bookmarks); a destination that
    // does not exist is made after asking. Move-Item does it, as a thread job.
    private bool CanGraft() => _active is { } drive && !IsList(drive) && View.Cursor != drive.Model.Root; // a drive's root has nowhere to go

    private void AskGraft()
    {
        var node = View.Cursor;
        if (RefusedReadOnly("Graft", [node.Item.Path], CopyOutHint))
        {
            return;
        }

        Task To(string typed) => GraftAsync(node, typed);
        Ask(new ItemPrompt("GRAFT", node.Item.Name, "to:", To)
        {
            Command = "Move-Item -Destination",
            List = ZtwHistory.Destination,
            Browse = true,
        });
    }

    private async Task GraftAsync(TreeNode node, string typed)
    {
        var name = node.Item.Name;
        var destination = TypedPath.Resolve(_session, typed);
        if (GraftCheck.Refusal(_session, node.Item.Path, destination) is { } refusal)
        {
            _status = $"graft: {refusal}";
            return;
        }

        var what = await Reading($"graft: looking at {typed}", GraftCheck.DestinationAsync(_space, DriveSpec.Of(_session, destination), destination));
        if (what == GraftDestination.NotContainer)
        {
            _status = $"graft: {destination} is not a container: nothing moved";
            return;
        }

        var make = what == GraftDestination.Missing;
        if (make && await ConfirmAsync("GRAFT:", name, "to:", destination, "It does not exist: make it?", offerAll: false) != ConfirmChoice.Yes)
        {
            _status = "graft: nothing moved";
            return;
        }

        var drive = _active!;
        var job = await new Operations(_session, _threadJobs, drive.Live).GraftAsync(node.Item.Path, destination, make);
        Track(new ItemOperation(job, "Graft", name, typed), drive, destination);
    }

    // A make line's levels, each with its colon pairs worked out as a
    // rename line over an empty name (Backup :yyyy-mm-dd: → Backup 2026-10-26),
    // in the global space; levels without them are as typed. Null: invalid, said.
    private async Task<string?> FolderNameAsync(string line)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(line, @":[^:\\/]+:"))
        {
            return line;
        }

        const string Names = """
            param([string] $Line)
            $blank = [System.Management.Automation.PSObject]::new([pscustomobject]@{ Name = '' })
            $levels = foreach ($level in $Line -split '([\\/])') {
                if ($level -match ':[^:]+:') { [VTree.RenamePlan]::new($level, [System.Management.Automation.PSObject[]] @($blank)).Compute($ExecutionContext.SessionState)[0].NewName }
                else { $level }
            }
            -join $levels
            """;
        try
        {
            var result = await _space.InvokeAsync(Names, new Dictionary<string, object?> { ["Line"] = line }, null, CancellationToken.None);
            return result.Count > 0 && result[0]?.BaseObject is string name && name.Trim().Length > 0 ? name : null;
        }
        catch (RuntimeException ex)
        {
            _status = $"make: {Innermost(ex).Message}";
            return null;
        }
    }

    // C, M, Ctrl-C: ZTW's "as:" (a rename line: the items' names in the
    // destination; unchanged, they keep theirs), then "to:" (the destination).
    private void AskCopy(string title, string subject, List<string> paths, string initial, bool move)
    {
        if (move && RefusedReadOnly("Move", paths, CopyOutHint))
        {
            return; // a move would delete its source
        }

        AskCopyTo(title, subject, paths, initial, move);
    }

    private void AskCopyTo(string title, string subject, List<string> paths, string initial, bool move) =>
        Ask(new ItemPrompt(title, subject, "as:", asLine =>
        {
            var renaming = asLine != initial;
            Ask(new ItemPrompt(title, renaming ? $"{subject} as {asLine}" : subject, "to:", to => CopyAsync(title, paths, subject, renaming ? asLine : null, to, move))
            {
                Command = move ? "Move-Item -Destination" : "Copy-Item -Destination",
                List = ZtwHistory.Destination,
                Browse = true,
            });
            return Task.CompletedTask;
        })
        {
            Initial = initial,
            List = ZtwHistory.FileRename,
            AcceptUnchanged = true,
            Describe = TranslateNoteAsync,
        });

    // Copy-Item or Move-Item to what was typed (relative to $PWD, any drive), under the names "as:" gave.
    private async Task CopyAsync(string title, List<string> paths, string subject, string? asLine, string typed, bool move)
    {
        var destination = TypedPath.Resolve(_session, typed);
        if (RefusedReadOnly($"{(move ? "Move" : "Copy")} to {typed}", [destination]))
        {
            return;
        }

        List<string>? names = null;
        if (asLine is not null)
        {
            if (await NewNamesAsync(title, subject, paths, asLine, []) is not { } renamed)
            {
                return;
            }

            names = renamed.Select(r => r.NewName).ToList();
        }

        var drive = _active!;
        var operations = new Operations(_session, _threadJobs, drive.Live);
        var job = move ? await operations.MoveAsync(paths, destination, names) : await operations.CopyAsync(paths, destination, names);
        Track(new ItemOperation(job, move ? "Move" : "Copy", subject, typed, paths.Count), drive, destination);
    }

    // An operation is shown from now on: in its drive's taskbar menu (and the
    // menu of a logged drive it lands on, whose tree follows it too), on the
    // status line while it is the latest, and on the terminal's indicator.
    // Frames come every spinner tick, so its progress shows as it comes.
    private void Track(ItemOperation operation, LoggedDrive drive, string? destination)
    {
        _operations.Add(operation);
        drive.Jobs.Add(operation.Job);
        drive.Live.MeasureBy(operation.Job, () => operation.Percent); // the tree's bar says what the status line says
        foreach (var console in _drives.SelectMany(d => d.Consoles))
        {
            ShareJob(console, operation.Job);
        }
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        foreach (var other in _drives.Where(d => d != drive && destination?.StartsWith(DriveRoot(d.Drive), comparison) is true))
        {
            other.Jobs.Add(operation.Job);
            other.Live.Follow(operation.Job);
            other.Live.MeasureBy(operation.Job, () => operation.Percent);
        }

        _statusOperation = operation;
        _status = operation.Describe();
        operation.Job.StateChanged += (s, e) =>
        {
            if (!operation.IsRunning)
            {
                _ui.Post(() =>
                {
                    if (_statusOperation == operation || _statusOperation?.IsRunning is not true)
                    {
                        _statusOperation = operation; // its result, unless a newer one is still at work
                        _status = operation.Describe();
                    }
                });
            }
        };
    }

    // O: Start-Process on the item, which opens it with its program (the
    // system's association, a folder in the file browser). Only file system
    // items have one; the cmdlet runs in the global space, off the UI thread.
    // False when the item has no program; a failure of the cmdlet throws.
    private async Task<bool> OpenAsync(string name, object? data)
    {
        if ((data as PSObject)?.BaseObject is not FileSystemInfo item)
        {
            _status = $"O opens files and folders: {name} has no program to open it";
            return false;
        }

        await Reading($"opening {name}", _space.InvokeAsync(
            "param($path, $folder) Start-Process -FilePath $path -WorkingDirectory $folder -ErrorAction Stop",
            new Dictionary<string, object?>
            {
                ["path"] = item.FullName, // as the system names it: programs know no PowerShell drives
                ["folder"] = item is FileInfo file ? file.DirectoryName : item.FullName,
            },
            drive: null,
            CancellationToken.None));
        _status = $"opened {name}";
        return true;
    }

    // O in the image viewer: as in the file window, and what it did said on
    // the viewer's own status line, which covers the session's (red if it failed).
    private async Task OpenFromViewerAsync(ImageView view, PSItemEntry entry)
    {
        (view.Notice, view.NoticeFailed) = ($"opening {entry.Name}", false);
        try
        {
            var opened = await OpenAsync(entry.Name, entry.Data);
            (view.Notice, view.NoticeFailed) = (_status, !opened);
        }
        catch (Exception ex)
        {
            (view.Notice, view.NoticeFailed) = ($"Open failed: {ex.GetBaseException().Message}", true);
            throw; // Guarded puts it on the session's status line too, and in VTREE_DEBUG's log
        }
    }

    private async Task EditAsync(PSItemEntry entry)
    {
        if (ProgramInView() && _editing is null)
        {
            await EditBesideProgramsAsync(entry);
            return;
        }

        if (_takeover is not null)
        {
            await EditHostedAsync(entry);
            return;
        }

        if (_editing is not null)
        {
            _status = "an editor is already running: F12 goes back to it";
            return;
        }

        var console = IdleConsoleFor(_active!);
        var (pane, paneController, window) = NewPaneWindow("ef " + entry.Name);
        _editWindow = window;
        var paneSession = new PaneSession(_term, _ui, paneController);
        _editing = paneSession;
        paneController.Command += (s, e) => PaneCommand(paneSession, window, e.Command);
        _screen.Focus.Focus(pane);
        DrawFrame();
        paneSession.Clear(); // a fresh pane: nothing of the windows that were there
        // The editor starts in the file's folder as the system names it
        // (C:\…\src, not a PowerShell drive's Demo:\src, which no program can use).
        var fileInfo = (entry.Data as PSObject)?.BaseObject as FileInfo;
        var file = fileInfo?.FullName;
        var folder = fileInfo?.DirectoryName;
        var drive = DriveSpec.Of(_session, entry.Path);
        try
        {
            if (console.Loading)
            {
                _status = LoadingProfile;
            }

            _status = await console.Space.InvokeAsync(s =>
            {
                ConsoleSpace.Mirror(s, drive);
                var exitCode = 0;
                var directory = folder ?? s.Path.CurrentFileSystemLocation.ProviderPath; // not a file: where the console is, as eXecute
                using var route = NativeCommandRoute.Into(s, (program, arguments) => exitCode = paneSession.Run(program, arguments, directory));
                // A file as the system names it: ef hands it to a program (vim), which knows no PowerShell drives.
                // In a scope of its own: InvokeScript with a session state dot-sources.
                s.InvokeCommand.InvokeScript(s, ScriptBlock.Create("& { param($file) ef $file } @args"), file ?? entry.Path);
                return route.Launches == 0 ? $"ef opened {entry.Name} without a console program"
                    : exitCode == 0 ? $"edited {entry.Name}"
                    : $"the editor ended with exit code {exitCode} ({entry.Name})";
            });
        }
        catch (Exception ex) when (ex is RuntimeException or InvalidOperationException)
        {
            _status = "ef failed: " + ex.GetBaseException().Message;
        }
        finally
        {
            paneSession.Dispose();
            _editing = null;
            _desktop.Forget(window);
            window.Parent?.Remove(window);
            _editWindow = null;
            _screen.Focus.Focus(_expanded ? _itemView : View);
            _app.Invalidate();
            if (_itemList.Container is { } container)
            {
                _ = _itemList.LoadAsync(container); // the file may have changed
            }
        }
    }

    // E when the process has consoles of its own: `ef` runs in an idle console
    // of the drive, as if typed at its prompt, with the process on that
    // console, so the editor it starts (however) is in the console's pane.
    private async Task EditHostedAsync(PSItemEntry entry)
    {
        var dc = IdleConsoleFor(_active!);
        ShowConsole(dc);
        _current = dc;
        _screen.Focus.Focus(dc.Pane!.Pane);
        // A file as the system names it: ef hands it to a program (vim), which knows no PowerShell drives.
        var fileInfo = (entry.Data as PSObject)?.BaseObject as FileInfo;
        var file = (fileInfo?.FullName ?? entry.Path).Replace("'", "''", StringComparison.Ordinal);
        var drive = DriveSpec.Of(_session, entry.Path);
        dc.Prompting = true;
        try
        {
            if (dc.Loading)
            {
                _status = LoadingProfile;
            }

            await dc.Ready;
            await TakePromptAsync();
            _takeover!.Attach(dc.Hosted!);
            var ok = await dc.Space.InvokeAsync(s =>
            {
                ConsoleSpace.Mirror(s, drive);
                return (dc.Prompt ??= new PromptLine(s)).Run($"ef '{file}'", addToHistory: false);
            });
            _status = ok ? $"edited {entry.Name}" : $"ef {entry.Name}: it reported errors (in eXecute {dc.Name})";
        }
        finally
        {
            dc.Prompting = false;
            _desktop.Minimise(dc.Window!); // the console steps aside, keeping what the edit printed
            _screen.Focus.Focus(_expanded ? _itemView : View);
            if (_itemList.Container is { } container)
            {
                _ = _itemList.LoadAsync(container); // the file may have changed
            }
        }
    }

    // x: eXecute, a console window at the bottom of the desktop, full width.
    // The prompt is drawn there by PSReadLine right after the last output and
    // scrolls with it; a command's output and the programs PowerShell would
    // give the console continue from where the prompt left the cursor. Esc on
    // an empty line, or exit, returns to the tree; the window keeps its
    // transcript until its red light closes it.
    //
    // A coroutine on the UI thread: reading a line and running it are awaited
    // on the console's thread, so a command that runs for ever never holds the
    // UI. Only one prompt reads at a time (one keyboard); other consoles keep
    // running their commands meanwhile.
    private async Task ExecuteAsync(DriveConsole dc)
    {
        if (dc.Hosted is not null)
        {
            await ExecuteHostedAsync(dc);
            return;
        }

        if (_editing is not null)
        {
            _status = "an editor is running: finish it first (F12 goes back to it)";
            return;
        }

        if (dc.Prompting)
        {
            _current = dc;    // Ctrl-C now stops its command
            ShowConsole(dc); // its command still runs: show it
            Region();
            _status = $"eXecute {dc.Name} is running a command: X opens another console on {DriveLabel(dc.Drive.Drive)}";
            return;
        }

        if (_expanded)
        {
            Expand(false);
        }

        var here = View.Cursor.Item.Path; // ZTW: the command line starts in the cursor's folder
        try
        {
            _session.Path.SetLocation(here);
        }
        catch (Exception ex) when (ex is RuntimeException or ArgumentException)
        {
            _status = $"could not go to {here}: {ex.Message}";
        }

        dc.Prompting = true;
        if (dc.Loading)
        {
            _status = LoadingProfile;
        }

        EnterPrompt(dc);
        var paneSession = dc.Pane!;
        var window = dc.Window!;
        NativeCommandRoute? route = null;
        try
        {
            await dc.Ready; // the first x can come before the profile has loaded
            // On the console's thread: its location is the tree's, and the
            // programs PowerShell would give the console (cmd.exe, vim.exe,
            // also from scripts) run in the pane; captured ones run as usual.
            // Inside a command, the console's thread waits for the UI, never
            // the other way round.
            var drive = DriveSpec.Of(_session, here); // read from the user's session, here on the UI thread
            dc.Prompt = await dc.Space.InvokeAsync(s =>
            {
                ConsoleSpace.Mirror(s, drive); // a drive made after the console started is there too
                s.Path.SetLocation(here);
                route = NativeCommandRoute.Into(s, (program, arguments) => RunProgram(dc, s, program, arguments), NativeCommandRoute.RouteMode.Uncaptured, () => _ui.InvokeAsync(() =>
                {
                    // cls: the console is the pane, so clearing the screen clears the pane.
                    paneSession.Clear();
                    if (_current == dc)
                    {
                        _consoleArea = paneSession.Pane.ScreenInterior;
                    }
                }).GetAwaiter().GetResult());
                return new PromptLine(s) { OutputLock = _promptInput?.OutputLock };
            });

            while (await ReadAndRunAsync(dc))
            {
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
            if (_current == dc && !_reading)
            {
                LeavePrompt();
            }

            _app.Invalidate();
            if (dc.Exited)
            {
                CloseConsole(dc);
            }
        }
    }

    // x when the process has consoles of its own (Windows):
    // the console's pane shows its pseudo console, and the process moves onto
    // it to read a line (PSReadLine reads that console: the pane's keys) and
    // to run it (Out-Default, and every program it starts, however started,
    // write there). Clicking elsewhere leaves the prompt reading: x or a click
    // on the pane comes back to it. One PSReadLine per process: another
    // console's read is cut short first (its line waits in PSReadLine).
    private async Task ExecuteHostedAsync(DriveConsole dc)
    {
        var takeover = _takeover!;
        var hosted = dc.Hosted!;
        if (dc.Prompting)
        {
            ShowConsole(dc); // its prompt reads, or its command runs: back to it
            _current = dc;
            _screen.Focus.Focus(dc.Pane!.Pane);
            return;
        }

        if (_expanded)
        {
            Expand(false);
        }

        var here = View.Cursor.Item.Path; // ZTW: the command line starts in the cursor's folder
        try
        {
            _session.Path.SetLocation(here);
        }
        catch (Exception ex) when (ex is RuntimeException or ArgumentException)
        {
            _status = $"could not go to {here}: {ex.Message}";
        }

        dc.Prompting = true;
        if (dc.Loading)
        {
            _status = LoadingProfile;
        }

        ShowConsole(dc);
        _current = dc;
        _screen.Focus.Focus(dc.Pane!.Pane);
        var window = dc.Window!;
        var exited = false;
        try
        {
            await dc.Ready;
            var drive = DriveSpec.Of(_session, here); // read from the user's session, here on the UI thread
            var profileText = dc.ProfileText.ToString();
            dc.ProfileText.Clear();
            await TakePromptAsync();
            takeover.Attach(hosted);
            var title = "eXecute " + dc.Name;
            dc.Prompt ??= await dc.Space.InvokeAsync(s =>
            {
                ConsoleSpace.Mirror(s, drive); // a drive made after the console started is there too
                Console.Title = title; // the console's own title was its anchor's path
                if (profileText.Length > 0)
                {
                    Console.Write(profileText); // what the profile said while loading, on the console now
                }

                return new PromptLine(s);
            });
            await dc.Space.InvokeAsync(s => s.Path.SetLocation(here));
            if (dc.TypedAhead.Count > 0)
            {
                // Lines given to type (the demo's -Run): into the console's
                // input, where PSReadLine finds them when it reads.
                var typed = string.Concat(dc.TypedAhead.Select(k => k.Key == KeyCode.Enter ? "\r" : k.Character.ToString()));
                dc.TypedAhead.Clear();
                var bytes = System.Text.Encoding.UTF8.GetBytes(typed);
                hosted.Input.Write(bytes, 0, bytes.Length);
            }

            while (true)
            {
                await TakePromptAsync();
                takeover.Attach(hosted); // back on it: another console may have been used meanwhile
                var cancel = _readCancel = new CancellationTokenSource();
                var prompt = dc.Prompt;
                var read = dc.Space.InvokeAsync(s => prompt.Read(cancel.Token));
                _lastRead = read;
                var line = await read;
                if (prompt.Interrupted || line is null)
                {
                    return; // another console took the prompt, or Esc on an empty line: the console stays
                }

                if (line.Trim() == "exit")
                {
                    exited = true; // the console closes, as a terminal tab does (user)
                    return;
                }

                dc.CommandState = ProgressState.Indeterminate; // shown unless what runs reports its own (ShowPaneState)
                takeover.Attach(hosted);
                var (ok, pwd) = await dc.Space.InvokeAsync(s => (prompt.Run(line), s.Path.CurrentLocation.Path));
                prompt.CopyLastHistoryTo(_session); // the user's Get-History has it too (rule 5)
                dc.CommandState = ok ? ProgressState.Hidden : ProgressState.Error;

                // The console's $PWD → the tree and the user's session (rule 4: both ways).
                try
                {
                    _session.Path.SetLocation(pwd);
                }
                catch (Exception ex) when (ex is RuntimeException or ArgumentException)
                {
                    _status = $"could not follow eXecute {dc.Name} to {pwd}: {ex.Message}";
                }

                if (_active == dc.Drive)
                {
                    View.MoveTo(await dc.Drive.Model.RevealAsync(pwd, PathComparison));
                }
            }
        }
        finally
        {
            dc.Prompting = false;
            if (_screen.Focus.Focused == dc.Pane?.Pane)
            {
                _screen.Focus.Focus(_expanded ? _itemView : View);
            }

            if (exited)
            {
                CloseConsole(dc);
            }
        }
    }

    // One PSReadLine per process: a read still open in another console is cut
    // short (its line waits in PSReadLine) and unwinds before the next starts.
    private async Task TakePromptAsync()
    {
        if (!_lastRead.IsCompleted && _readCancel is { IsCancellationRequested: false } other)
        {
            await other.CancelAsync();
        }

        await _lastRead.ContinueWith(static _ => { }, TaskScheduler.Default);
        _readCancel?.Dispose();
        _readCancel = null;
    }

    // A program a command starts, in the console's pane; on the console's thread.
    private int RunProgram(DriveConsole dc, SessionState console, string program, IReadOnlyList<string> arguments)
    {
        var paneSession = dc.Pane!;
        _ui.InvokeAsync(() => _screen.Focus.Focus(paneSession.Pane)).GetAwaiter().GetResult();
        try
        {
            return paneSession.Run(program, arguments, console.Path.CurrentFileSystemLocation.ProviderPath);
        }
        finally
        {
            _ui.InvokeAsync(() =>
            {
                if (dc.Window!.IsMinimised && _current == dc)
                {
                    _desktop.Restore(dc.Window); // it finished while minimised: show how it ended
                    paneSession.Relayout();
                    Region();
                }
            }).GetAwaiter().GetResult();
        }
    }

    // One turn of a console: read a line and run it. False when the prompt
    // ends (Esc, exit, an interruption, another console's prompt opening).
    private async Task<bool> ReadAndRunAsync(DriveConsole dc)
    {
        var paneSession = dc.Pane!;
        var window = dc.Window!;

        // The prompt goes where the output ended, as in a console (rows an
        // interrupted prompt left there are erased first).
        EnterPrompt(dc);
        _consoleArea = paneSession.Pane.ScreenInterior;
        using (var tx = _term.BeginWrite())
        {
            var (row, column) = paneSession.TerminalCursor;
            for (var r = row; r < _consoleArea.Bottom; r++)
            {
                tx.MoveTo(r, _consoleArea.Column);
                tx.EraseToEndOfLine();
            }

            tx.MoveTo(row, column);
        }

        _term.Flush(); // PSReadLine draws on the console next: what the UI held goes first
        var prompt = dc.Prompt!;
        string? line;
        int cursorRow = 0, cursorColumn = 0;
        var drawnInPane = false;
        if (_promptInput is not { } input)
        {
            // Without PromptInput, PSReadLine reads the console itself (the mouse waits).
            using (_term.LendInput())
            {
                (line, cursorRow, cursorColumn) = await dc.Space.InvokeAsync(s => (prompt.Read(), Console.CursorTop - Console.WindowTop, Console.CursorLeft));
            }
        }
        else
        {
            // One prompt reads at a time (one keyboard, one PSReadLine):
            // another console's read is interrupted, as by a click elsewhere
            // (its line waits there), and unwinds first.
            if (!_lastRead.IsCompleted && _readCancel is { IsCancellationRequested: false } other)
            {
                await other.CancelAsync();
                input.ReleaseInterruptedRead();
            }

            await _lastRead.ContinueWith(static _ => { }, TaskScheduler.Default);
            _readCancel?.Dispose();
            var cancel = _readCancel = new CancellationTokenSource();
            input.Clear();
            // An interrupted line needs nothing from here: PSReadLine keeps it
            // and shows it again when the prompt resumes (typing it back in
            // doubled it).
            foreach (var key in dc.TypedAhead)
            {
                input.Feed(key);
            }

            dc.TypedAhead.Clear();
            // PSReadLine draws in the pane, not on the console: the prompt and
            // the line are placed, wrapped and scrolled at the pane's edges,
            // wherever the pane is (beside the Directory window on 32:9), and
            // the pane's history has them (docs/notes/consoles.md, "PSReadLine
            // draws in the pane").
            drawnInPane = true;
            var promptPane = new PromptPane(paneSession);
            var promptStart = paneSession.Cursor;
            var readTask = dc.Space.InvokeAsync(s =>
            {
                _reading = true;
                input.Pane = promptPane;
                prompt.Output = promptPane.Write;
                try
                {
                    return prompt.Read(cancel.Token);
                }
                finally
                {
                    prompt.Output = null;
                    input.Pane = null;
                    _reading = false;
                }
            });
            _lastRead = readTask;
            line = await readTask;
            if (prompt.Interrupted)
            {
                // The prompt is read again from where it began (PSReadLine
                // shows the line it kept): not after what it left there.
                paneSession.WriteAndWait(PaneSequences.MoveTo(promptStart.Row, promptStart.Column));
                if (_promptAgain == dc)
                {
                    _promptAgain = null;
                    return true; // the window was resized: the same prompt, read again at once
                }

                return false; // a click elsewhere: the UI takes it; the prompt waits, drawn, until x or a click on the console
            }
        }

        // PSReadLine drew the prompt and the line and moved on: the pane's
        // output continues where it left the cursor, and the history keeps
        // what it drew for replays. Drawn in the pane, both are so already.
        if (!drawnInPane)
        {
            paneSession.Note(prompt.LastPrompt.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", "\r\n", StringComparison.Ordinal) + (line ?? string.Empty) + "\r\n");
            paneSession.Place(cursorRow, cursorColumn);
        }
        if (line is null || line.Trim() == "exit")
        {
            dc.Exited = line is not null;
            return false;
        }

        window.State = ProgressState.Indeterminate;
        window.IsFinished = false;
        // While it runs, the keyboard browses (x on another drive opens that
        // drive's console); Ctrl-C still stops it, and a program it starts
        // takes the keyboard.
        _screen.Focus.Focus(_expanded ? _itemView : View);
        var columns = paneSession.Columns;
        var (ok, pwd) = await dc.Space.InvokeAsync(s => (prompt.Run(line, paneSession.Write, columns), s.Path.CurrentLocation.Path));
        prompt.CopyLastHistoryTo(_session); // the user's Get-History has it too (rule 5), whichever console ran it
        window.State = ok ? ProgressState.Hidden : ProgressState.Error;
        window.IsFinished = !ok;
        if (_current != dc || _reading)
        {
            return false; // another console's prompt opened meanwhile: this one waits, like an interrupted prompt
        }

        // The console's $PWD → the tree and the user's session (rule 4: both ways).
        try
        {
            _session.Path.SetLocation(pwd);
        }
        catch (Exception ex) when (ex is RuntimeException or ArgumentException)
        {
            _status = $"could not follow eXecute {dc.Name} to {pwd}: {ex.Message}";
        }

        if (_active == dc.Drive)
        {
            View.MoveTo(await dc.Drive.Model.RevealAsync(pwd, PathComparison));
        }

        return true;
    }

    // A prompt opens in a console: it is shown and current, the cursor shows
    // (the mouse stays on: PSReadLine never sees it), and the console reaches
    // the last row, as PSReadLine's scrolling assumes. Session scopes close
    // in reverse order, so the mouse is reopened after the cursor is given
    // back, and both before the scroll region opens (a frame may open it).
    private void EnterPrompt(DriveConsole dc)
    {
        ShowConsole(dc);
        _current = dc;
        _region?.Dispose(); // opened after the hidden cursor (a frame while a command ran): closed first
        _region = null;
        _app.CursorVisible = true; // the mouse stays on (Application keeps the scopes' order)
        _consoleHasScreen = true; // the command menu steps aside (DrawFrame)
        DrawFrame();
        Region();
    }

    // When no prompt is open, the UI has the screen again.
    private void LeavePrompt()
    {
        _region?.Dispose();
        _region = null;
        _consoleHasScreen = false;
        _app.CursorVisible = false; // the mouse is not touched: a drag may have just begun

        // The keyboard goes back to the Directory window; the click that
        // interrupted the prompt (dispatched next) focuses what it hits.
        _screen.Focus.Focus(View);
    }

    // The console's scroll region follows the console whose prompt is open.
    private void Region()
    {
        _region?.Dispose();
        _region = null;
        if (_current is { Prompting: true, Pane: { } pane, Window.IsMinimised: false })
        {
            var inside = pane.Pane.ScreenInterior;
            _region = inside.Height >= 2 ? _term.SetScrollRegion(inside.Row, inside.Bottom - 1) : null;
        }
    }

    // A command that fails says so (status line, and the whole exception in
    // $env:VTREE_DEBUG if set) and the UI carries on.
#pragma warning disable CA1031 // Whatever a command throws is shown; the UI goes on.
    private async void Guarded(string what, Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            _status = $"{what} failed: {ex.GetBaseException().Message}";
            if (Environment.GetEnvironmentVariable("VTREE_DEBUG") is { } log)
            {
                await File.AppendAllTextAsync(log, $"{what}: {ex}{Environment.NewLine}");
            }

            _region?.Dispose();
            _region = null;
        }
    }
#pragma warning restore CA1031

    // The console's window changed size (the application polls it, rule 3):
    // the desktop takes it too, and the whole screen is drawn again
    // (Repainted: the panes follow their windows, and the console's scroll
    // region with them).
    private void OnResized(object? sender, TerminalSize now)
    {
        _size = now;
        _region?.Dispose(); // set again for the new size once repainted, if a prompt is open
        _region = null;
        _desktop.Bounds = new Rect(0, 0, now.Height, now.Width);
    }

    // Before the whole screen is drawn again.
    private void InterruptPromptForRepaint()
    {
        if (_reading && _current is { } reading && _promptInput is { } input && _readCancel is { IsCancellationRequested: false } cancel)
        {
            // What PSReadLine drew is not in the pane's history, so the
            // redraw erases it: the read is interrupted (as by a click
            // elsewhere) and starts again where the output ends; PSReadLine
            // shows the half-typed line again by itself.
            _promptAgain = reading;
            cancel.Cancel();
            input.ReleaseInterruptedRead();
        }
    }

    // After the whole screen was drawn again: every pane shown is redrawn
    // (their programs draw them, not the renderer: the transcript is
    // replayed and a running program nudged), and the console's region set.
    private void RelayoutPanes()
    {
        foreach (var pane in AllConsoles().Select(c => c.Pane).Append(_editing))
        {
            if (pane is { Pane.IsEffectivelyVisible: true })
            {
                pane.Relayout();
            }
        }

        Region();
    }

    // A pane's window says what runs in it (user: a program's "/rename Foo"
    // must show in the window's title, "and also any progress indication and
    // status text from any process like red/green/warning"): the title the
    // program set (OSC 0/2), and the progress it reports (OSC 9;4: busy, a
    // percent, red, orange) on the title bar's right, in its colour, and on
    // its taskbar entry. When the program reports nothing: whether a
    // program VTree started still runs, or how the console's last command
    // ended.
    private void ShowPaneState(PaneSession? pane, Window? window, DriveConsole? console)
    {
        if (pane is null || window is null)
        {
            return;
        }

        window.Title = pane.Pane.Title;
        var reported = pane.Pane.Progress;
        if (reported != ProgressState.Hidden)
        {
            window.State = reported;
            window.Percent = reported is ProgressState.Normal or ProgressState.Error or ProgressState.Warning ? pane.Pane.ProgressPercent : null;
            window.IsFinished = false;
        }
        else if (pane.IsRunning)
        {
            (window.State, window.Percent, window.IsFinished) = (ProgressState.Indeterminate, null, false);
        }
        else if (console is not null)
        {
            (window.State, window.Percent, window.IsFinished) = (console.CommandState, null, console.CommandState == ProgressState.Error);
        }

        // A running percent is a progress bar on the title bar; the other states are words.
        window.StatusProgress = window.State == ProgressState.Normal && window.Percent is { } running and < 100 ? running : null;
        (window.Status, window.StatusStyle) = window.State switch
        {
            ProgressState.Normal when window.Percent is 100 => ("done", _screen.Theme.Done),
            ProgressState.Normal when window.Percent is not null => (string.Empty, _screen.Theme.Running),
            ProgressState.Indeterminate => ("working", _screen.Theme.Running),
            ProgressState.Error => (window.Percent is { } p ? $"failed · {p}%" : "failed", _screen.Theme.Error),
            ProgressState.Warning => (window.Percent is { } p ? $"warning · {p}%" : "warning", _screen.Theme.Warning),
            _ => (string.Empty, (Style?)null),
        };
    }

    // Wider than this (in pixels, width over height), the program windows go
    // beside the others, else below (user: on a 32:9 monitor "it should
    // display to the right side and have a size of 16/9 (half the screen),
    // but if the size is 16/9 then display in the bottom half at 8/9, and
    // this should be dynamic if the size changes"). 16:9 is 1.78, 21:9 is
    // 2.33, 32:9 is 3.56.
    private const double WideAspect = 2.2;

    // Cells are taller than wide: the terminal says how much (CSI 16 t); a
    // terminal that does not, 1:2, as most fonts are.
    private bool IsWide()
    {
        var (cellWidth, cellHeight) = _term.Capabilities.CellPixelSize ?? (1, 2);
        return (double)_size.Width * cellWidth / Math.Max(1, _size.Height * cellHeight) >= WideAspect;
    }

    // Each frame: the programs' cell goes beside the browser's on a wide
    // screen (32:9), below it otherwise (16:9), half the screen; decided again
    // whenever the shape changes, by the grid's definitions alone (nothing is
    // taken out of the tiles, so the focus and a full-screen window's way
    // back stay). The viewer's place follows the programs in view.
    private void ArrangeTiles()
    {
        var wide = IsWide();
        if (wide != _wide)
        {
            _wide = wide;
            var half = wide ? _size.Width / 2 : Math.Max(8, (_size.Height - 4) / 2);
            if (wide)
            {
                _tiles.ColumnDefinitions = $"*,{half}";
                _tiles.RowDefinitions = "*";
            }
            else
            {
                _tiles.ColumnDefinitions = "*";
                _tiles.RowDefinitions = $"*,{half}";
            }

            _programs.RemoveWhere(w => !_desktop.Windows.Contains(w)); // closed
            foreach (var program in _programs.ToList())
            {
                PlaceProgram(program);
            }
        }

        PlaceViewer();
    }


    // An operation's line in the colours of its state, as OSC 9;4 and the taskbar show it.
    private Style StatusStyle(ItemOperation operation) => Theme.On(operation.State switch
    {
        ProgressState.Error => _screen.Theme.Error,
        ProgressState.Warning => _screen.Theme.Warning,
        _ when operation.IsRunning => _screen.Theme.Running,
        _ => _screen.Theme.Done,
    }, _screen.Theme.Frame);

    // A frame now, rather than when the current work ends.
    private void DrawFrame() => _app.DrawFrame();

    // Before each frame's layout (Application.Rendering): the windows take
    // what the models say now. Too small a window never gets here: the
    // application says how big it must be.
    private void ComposeFrame()
    {
        var active = _active!;
        var current = _expanded ? _itemView.Current : null;
        var treeView = View;
        _panel.Lines = _sections.For(treeView.Cursor, active.Model, _itemList, current);
        FollowPreview();
        _treeWindow.Title = current?.Path ?? treeView.Cursor.Item.Path;
        // The tree's ordinal, then the files': ZTW's "2 34/91", the tagged
        // count first when there is one, after the sort (n: by name, ascending).
        var taggedHere = _itemList.TaggedCount;
        var sort = _itemList.Descending ? _itemList.Sort.ToString()[..1] : _itemList.Sort.ToString()[..1].ToLowerInvariant();
        // Then what is listed: the scope (BRANCH, SHOWALL, GLOBAL), a filter (- as ZTW's indicator, ♦ tagged only).
        var scope = _itemList.Scope == PSItemScope.Container ? "" : _itemList.Scope.ToString().ToUpperInvariant() + " ";
        var filter = (_itemList.TagsOnly ? "♦" : "") + (_itemList.Spec.IsAll ? "" : "-");
        // Of how many: all of them, when read or when the tree counted the container's items; else so far, with a +.
        var listed = _itemList.IsComplete ? $"{_itemList.Entries.Count:N0}"
            : _itemList is { Scope: PSItemScope.Container, Spec.IsAll: true, TagsOnly: false, Container: { } container } && _source.TotalsOf(container) is { } counted ? $"{counted.Items:N0}"
            : $"{_itemList.Entries.Count:N0}+";
        // ZTW's sort label (n: by name, ascending) is on the border above the
        // list (──┤n├─); with the tree hidden there is no such border, so it
        // goes on the title bar with the ordinal, as on ZTW's window top.
        _directory.SetBorderLabel(_itemView, sort);
        var ordinal = _itemList.Entries.Count > 0 ? $"{(taggedHere > 0 ? taggedHere + " " : "")}{_itemView.Cursor + 1:N0}/{listed}" : string.Empty;
        var filesStatus = string.Join(" ", new[] { filter, scope.Trim(), _expanded ? sort : string.Empty, ordinal }.Where(part => part.Length > 0));
        _treeWindow.Status = _expanded ? filesStatus : $"{treeView.CursorIndex + 1}/{active.Model.Rows.Count}{(filesStatus.Length > 0 ? " · " + filesStatus : "")}";
        _desktop.TaskBar.Right = DateTime.Now.ToString("ddd h:mm tt", CultureInfo.InvariantCulture);
        foreach (var console in AllConsoles())
        {
            ShowPaneState(console.Pane, console.Window, console);
        }

        ShowPaneState(_editing, _editWindow, null);

        // The menu lists the commands that work, and nothing else.
        // The latest item operation speaks on the status line: the cmdlet's
        // own progress while it runs, then its result, in its state's colour.
        if (_statusOperation is { IsRunning: true } working)
        {
            _status = working.Describe();
        }

        ReadJobs();
        var shownJobs = _operations.Concat(_watched.Values).ToList(); // item operations, and the user's own jobs seen running
        var ended = shownJobs.Where(o => !o.IsRunning).ToList();
        _indicator.Update(shownJobs); // the terminal's ring and taskbar button
        _operations.RemoveAll(ended.Contains); // seen ended by the indicator: done with
        foreach (var done in ended)
        {
            _watched.Remove(done.Job.InstanceId);
        }
        Style? statusStyle = _statusOperation is { } described && _status == described.Describe() ? StatusStyle(described) : null;
        var message = (active.Live.IsBusy && statusStyle is null ? "working · " : "") + _status;
        // The running operation's percent goes first, as a bar of a fixed width (ProgressBar).
        var statusLine = CommandLine.Message(message, statusStyle) with
        {
            Progress = statusStyle is not null && _statusOperation is { IsRunning: true } running ? running.Percent : null,
            Work = _statusWork is { } reading && reading.Text == _status ? reading.Work : null, // a read still described turns its ring
        };
        _menu.Lines = ConsoleHasFocus()
            ?
            [
                new("CONSOLE", FocusedPane()?.Controller.MenuLabels() ?? []), // from the pane's keymap
                new("COMMANDS", ["{Esc} Tree (on an empty line)", "{exit} Close", "{Alt+z} Leave VTree"]),
                message.Length > 0 ? statusLine : new("", ["{↑↓} History", "{Tab} Complete"]),
            ]
            : CommandMenuLines(statusLine, message.Length > 0);
        (_viewer as ViewerView)?.Model.FollowGrowth(); // text still growing shows as it comes

        // The command menu stays, as ZTW's does, and shows the commands of what
        // has the focus: a console's own keys while one has it (user,
        // 2026-10-26: "the commandbar disappears when eXecute runs", a bug;
        // it had collapsed there since a menu of tree commands "does nothing
        // but steal precious real state"). Only a console that needs the
        // bottom rows for itself (the console host's own screen, without the
        // pseudo console takeover) hides it. An item prompt uses its place.
        _menu.IsVisible = !_consoleHasScreen;
        // Layout, then rendering: the tiles are decided (a console below, or
        // beside on a wide screen), the tree is measured and arranged (a pane
        // whose window moved or resized follows it there, its program resized
        // and redrawn: PaneSession on LayoutUpdated), and only then drawn.
        ArrangeTiles();
    }

    // After the layout (Application.Arranged): the pictures at the size the views now have.
    private void FollowArranged()
    {
        _previewFeed.Follow();
        _viewFeed?.Follow();
    }

    // Around sending a frame (Application.PresentScope): while PSReadLine is
    // reading on a console's thread it owns the cursor, so the frame waits for
    // whatever it is drawing, then gives the cursor back where it left it:
    // the pane's cursor, since PSReadLine draws in the pane.
    private PromptCursorKept? PromptFrame() =>
        _reading && _promptInput is { } input && _current?.Pane is { } pane ? new PromptCursorKept(input.OutputLock, _term, pane.TerminalCursor) : null;

    private sealed class PromptCursorKept : IDisposable
    {
        private readonly object _lock;
        private readonly ShojiTty.Terminal.Terminal _term;
        private readonly int _row;
        private readonly int _column;

        public PromptCursorKept(object outputLock, ShojiTty.Terminal.Terminal term, (int Row, int Column) cursor)
        {
            (_lock, _term) = (outputLock, term);
            Monitor.Enter(_lock);
            (_row, _column) = cursor;
        }

        public void Dispose()
        {
            using (var tx = _term.BeginWrite())
            {
                tx.MoveTo(_row, _column);
            }

            _term.Flush(); // while PSReadLine waits for the lock, not after it may draw again
            Monitor.Exit(_lock);
        }
    }

    // After a frame is sent (Application.Rendered).
    private void FollowRendered()
    {
        // A pane moved in the layout: the older prompt's scroll region follows it.
        if (_paneMoved)
        {
            _paneMoved = false;
            Region();
        }

        // The next folder's prompt, off this thread (Rendered draws again).
        _prompts.RenderNext();
    }

    // A logged drive (ZTW Log): the PSDriveInfo it is about, and its own
    // tree, live updates and jobs. Its taskbar entry lists the jobs working on it.
    private sealed class LoggedDrive(PSDriveInfo drive, TreeModel model, TreeView view, LiveTree live)
    {
        public PSDriveInfo Drive { get; } = drive;

        public TreeModel Model { get; } = model;

        public TreeView View { get; } = view;

        public LiveTree Live { get; } = live;

        public LocationSync? Sync { get; set; } // $PWD on its cursor, once it has a start position

        public TaskBarEntry Entry { get; set; } = null!; // set right after construction (its menu needs the drive)

        public List<Job> Jobs { get; } = [];

        public List<DriveConsole> Consoles { get; } = []; // its eXecute consoles (x, X)
    }

    // An eXecute console: a runspace of its own (CLAUDE.md, "One console per
    // drive"), and its window once x has opened it.
    private sealed class DriveConsole(LoggedDrive drive, int number, ConsoleSpace space)
    {
        public LoggedDrive Drive { get; } = drive;

        public int Number { get; } = number;

        public ConsoleSpace Space { get; } = space;

        public Task Ready { get; set; } = Task.CompletedTask; // PSReadLine's input installed (after the profile)

        public bool Loading { get; set; }

        public System.Text.StringBuilder ProfileText { get; } = new(); // the profile's output, until the window exists

        public PaneSession? Pane { get; set; }

        public Window? Window { get; set; }

        public bool Prompting { get; set; } // its prompt loop runs: reading a line, or running one

        public bool Exited { get; set; } // `exit` was typed at its prompt: it closes, as a terminal tab does

        public PromptLine? Prompt { get; set; } // the line it runs, for Ctrl-C

        public HostedConsole? Hosted { get; set; } // its own pseudo console, when the process takes its console over

        public ProgressState CommandState { get; set; } // its command: running (busy), failed (red), or nothing

        public List<KeyInput> TypedAhead { get; } = []; // keys typed into it while idle

        public string Name => DriveLabel(Drive.Drive) + (Number > 1 ? " " + Number : "");
    }

    // Every frame also goes to a file ($env:VTREE_OUTPUT_LOG), control characters shown as ^[ and so on.
    private sealed class TeeTerminalOutput(ITerminalOutput inner, string path) : ITerminalOutput
    {
        public void Write(ReadOnlySpan<byte> frame)
        {
            inner.Write(frame);
            File.AppendAllText(path, $"--- {DateTime.Now:HH:mm:ss.fff} T{Environment.CurrentManagedThreadId}\n{Visible(System.Text.Encoding.UTF8.GetString(frame))}\n");
        }

        private static string Visible(string text) =>
            string.Concat(text.Select(c => c < ' ' && c != '\n' ? "^" + (char)(c + '@') : c.ToString()));
    }
}
