using System.Globalization;
using System.Text;
using ShojiTty.Controls;

namespace PwrZTree.Controls;

/// <summary>ZTW's viewer modes (spec §3.8.2).</summary>
public enum ViewMode
{
    /// <summary>Text, one line per row, scrolled sideways.</summary>
    Alpha,

    /// <summary>Text, long lines wrapped at the window's width.</summary>
    Wrap,

    /// <summary>Offset, bytes in hex, and the bytes as characters.</summary>
    Hex,

    /// <summary>Offset and the bytes as characters, line ends ignored.</summary>
    Dump,
}

/// <summary>How the bytes are read as text (spec §3.8.3, Charset).</summary>
public enum ViewEncoding
{
    /// <summary>UTF-8 (and ASCII).</summary>
    Utf8,

    /// <summary>UTF-16, little-endian.</summary>
    Utf16LE,

    /// <summary>UTF-16, big-endian.</summary>
    Utf16BE,

    /// <summary>ISO 8859-1: one character per byte.</summary>
    Latin1,
}

/// <summary>Where a search starts (ZTW: F, B, /, \, then + and -).</summary>
public enum SearchStart
{
    /// <summary>Forward from the start of the file, or backward from its end.</summary>
    Edge,

    /// <summary>Forward from the top of the page, or backward from its bottom.</summary>
    Page,

    /// <summary>On from the current hit.</summary>
    Hit,
}

/// <summary>A row's place: its first byte, and in Wrap mode which row of its line.</summary>
/// <param name="Offset">The first byte: a line's (Alpha, Wrap) or a row's (Hex, Dump).</param>
/// <param name="Row">Wrap mode: the row of the line, from 0.</param>
public readonly record struct ViewPosition(long Offset, int Row = 0);

/// <summary>One row of the page.</summary>
/// <param name="Position">Where it is.</param>
/// <param name="Bytes">Its bytes: the line's, without its line end (Alpha, Wrap), or the row's (Hex, Dump).</param>
public sealed record ViewRow(ViewPosition Position, ReadOnlyMemory<byte> Bytes)
{
    /// <summary>The line as text (Alpha, Wrap).</summary>
    public string Text { get; init; } = string.Empty;

    /// <summary>The line in cells (Alpha, Wrap).</summary>
    public LaidOutLine? Layout { get; init; }

    /// <summary>Where <see cref="Text"/> starts in the file (after a byte order mark).</summary>
    public long TextOffset { get; init; }

    /// <summary>The line goes on beyond <see cref="ViewerModel.MaxLineBytes"/>: the rest is not shown.</summary>
    public bool Cut { get; init; }
}

/// <summary>
/// The viewer's Model (MVC): a page of rows of a file of any size, read at
/// any offset and never whole (CLAUDE.md, "The viewer"). There is no line
/// index: a row is found from its neighbours, so moving costs what is on
/// screen, wherever it is in the file. Line numbers are counted from the
/// start, in the background when far.
/// </summary>
/// <remarks>
/// <para>
/// Operations run one at a time in the order called, each resuming on the
/// caller's context (the UI thread), which alone changes the model. Long
/// scans (a line of a gigabyte, a search, counting lines) say what they do
/// and how far they are (<see cref="Activity"/>, <see cref="ActivityPercent"/>)
/// and stop on <see cref="Stop"/>.
/// </para>
/// <para>The model owns its source: disposing it disposes the source.</para>
/// </remarks>
public sealed class ViewerModel : IDisposable
{
    /// <summary>The most of a line read for display; the rest is skipped.</summary>
    public const int MaxLineBytes = 64 * 1024;

    private const int BlockSize = 64 * 1024;
    private const int CachedBlocks = 64;
    private const int ScanChunk = 1024 * 1024;
    private const long ShowScansFrom = 4L * 1024 * 1024; // shorter scans are not worth a word
    private const long CountInPlaceUpTo = 8L * 1024 * 1024; // farther: counted in the background
    private static readonly int[] TabWidths = [2, 3, 4, 6, 8];

    private readonly Dictionary<long, byte[]> _blocks = [];
    private readonly Queue<long> _blockOrder = new();
    private readonly Dictionary<long, Line> _lines = [];
    private CancellationTokenSource _cancel = new();
    private CancellationTokenSource? _count;
    private Task _last = Task.CompletedTask;
    private ViewPosition? _afterPage;
    private ViewMode _previousMode;
    private int _bom;
    private volatile string? _activity;
    private volatile int _permille = -1;
    private volatile int _countPermille = -1;
    private bool _disposed;

    /// <summary>A viewer of <paramref name="source"/>; call <see cref="OpenAsync"/>.</summary>
    public ViewerModel(IByteSource source) => Source = source ?? throw new ArgumentNullException(nameof(source));

    /// <summary>What is viewed.</summary>
    public IByteSource Source { get; }

    /// <summary>Colours the text as source code (a language's grammar), or null: plain text.</summary>
    public ILineColorizer? Colorizer { get; set; }

    /// <summary>A word about the content, shown with it (e.g. "only the first 64 MB").</summary>
    public string? Notice { get; init; }

    /// <summary>The display mode.</summary>
    public ViewMode Mode { get; private set; }

    /// <summary>How the bytes are read as text.</summary>
    public ViewEncoding Encoding { get; private set; }

    /// <summary>Tab stops, in cells.</summary>
    public int TabWidth { get; private set; } = 8;

    /// <summary>Rows on the page.</summary>
    public int Rows { get; private set; } = 1;

    /// <summary>Cells per row.</summary>
    public int Columns { get; private set; } = 80;

    /// <summary>Alpha mode: cells scrolled to the right.</summary>
    public int Left { get; private set; }

    /// <summary>The first row on the page.</summary>
    public ViewPosition Top { get; private set; }

    /// <summary>The rows on the page, from <see cref="Top"/>.</summary>
    public IReadOnlyList<ViewRow> Page { get; private set; } = [];

    /// <summary>The length when last read (open, reload).</summary>
    public long Length { get; private set; }

    /// <summary>The last row is on the page.</summary>
    public bool AtEnd => _afterPage is null;

    /// <summary>The first byte after the page (the length at the end).</summary>
    public long PageEnd => _afterPage?.Offset ?? Length;

    /// <summary>The line number of the top row, from 1, or null while unknown (being counted).</summary>
    public long? TopLine { get; private set; }

    /// <summary>How far counting the top row's line number is, or null when not counting.</summary>
    public int? CountPercent => _countPermille < 0 ? null : _countPermille / 10;

    /// <summary>What a long scan is doing, or null.</summary>
    public string? Activity => _activity;

    /// <summary>How far that scan is, when known.</summary>
    public int? ActivityPercent => _permille < 0 ? null : _permille / 10;

    /// <summary>An operation is running or waiting (Esc stops it rather than leaving).</summary>
    public bool IsBusy => !_last.IsCompleted;

    /// <summary>The operation running or last run (a long scan says what it does in <see cref="Activity"/>): what a <see cref="BusyRing"/> follows.</summary>
    public Task Work => _last;

    /// <summary>The count of the top row's line number from the start, while it runs, or the last one.</summary>
    public Task? Counting { get; private set; }

    /// <summary>The growing source's production (<see cref="IGrowingByteSource.Reading"/>), or null for a source that does not grow.</summary>
    public Task? Reading => (Source as IGrowingByteSource)?.Reading;

    /// <summary>The outcome of the last command, if it has something to say ("not found").</summary>
    public string? Message { get; private set; }

    /// <summary>The last operation failed: <see cref="Message"/> says why.</summary>
    public bool Failed { get; private set; }

    /// <summary>The current search hit: its first byte and length.</summary>
    public (long Offset, int Length)? Hit { get; private set; }

    /// <summary>The text searched for last.</summary>
    public string? SearchText { get; private set; }

    /// <summary>Whether the last search went forward.</summary>
    public bool SearchForward { get; private set; } = true;

    /// <summary>Search matches case (ZTW F2).</summary>
    public bool CaseSensitive { get; set; }

    /// <summary>Hex digits of the offset column.</summary>
    public int OffsetDigits => Length > 0xFFFF_FFFFL ? 12 : 8;

    /// <summary>Bytes per row in Hex and Dump modes.</summary>
    public int BytesPerRow => Mode == ViewMode.Dump
        ? Math.Max(8, Columns - OffsetDigits - 2)
        : Columns - OffsetDigits - 2 - 2 >= 16 * 4 ? 16 : 8;

    /// <summary>The text encoding of <see cref="Encoding"/>.</summary>
    public Encoding TextEncoding => Encoding switch
    {
        ViewEncoding.Utf16LE => System.Text.Encoding.Unicode,
        ViewEncoding.Utf16BE => System.Text.Encoding.BigEndianUnicode,
        ViewEncoding.Latin1 => System.Text.Encoding.Latin1,
        _ => System.Text.Encoding.UTF8,
    };

    /// <summary>Anything changed (the view redraws). Raised on the caller's context.</summary>
    public event EventHandler? Changed;

    private bool IsText => Mode is ViewMode.Alpha or ViewMode.Wrap;

    private int Unit => Encoding is ViewEncoding.Utf16LE or ViewEncoding.Utf16BE ? 2 : 1;

    /// <summary>Reads the start: the encoding (byte order mark, else a guess), binary files open in Hex mode.</summary>
    public Task OpenAsync() => Enqueue(async token =>
    {
        Length = Source.Length;
        Forget();
        var head = await ReadAsync(0, (int)Math.Min(64 * 1024, Length), token);
        (Encoding, _bom, var binary) = Detect(head);
        Mode = binary ? ViewMode.Hex : ViewMode.Alpha;
        _previousMode = ViewMode.Alpha;
        Top = default;
        TopLine = 1;
        await LoadPageAsync(token);
    }, keepMessage: true);

    /// <summary>The page's size, when the window's changed.</summary>
    public Task ResizeAsync(int rows, int columns)
    {
        if (rows == Rows && columns == Columns)
        {
            return Task.CompletedTask;
        }

        Rows = Math.Max(1, rows);
        Columns = Math.Max(1, columns);
        return Enqueue(async token =>
        {
            Top = await AlignAsync(Top, token);
            await LoadPageAsync(token);
            await ClampAsync(token);
        }, keepMessage: true);
    }

    /// <summary>Another mode; the current one again goes back to the previous one (ZTW).</summary>
    public Task SetModeAsync(ViewMode mode) => Enqueue(async token =>
    {
        var before = Top.Offset;
        (Mode, _previousMode) = mode == Mode ? (_previousMode, Mode) : (mode, Mode);
        Left = 0;
        Top = await AlignAsync(new ViewPosition(Top.Offset), token);
        await LoadPageAsync(token);
        await ClampAsync(token);
        await TrackLineAsync(before, TopLine, token);
    });

    /// <summary>The next encoding: UTF-8, UTF-16LE, UTF-16BE, Latin-1.</summary>
    public Task CycleEncodingAsync() => Enqueue(async token =>
    {
        Encoding = (ViewEncoding)(((int)Encoding + 1) % 4);
        _bom = BomLength(await ReadAsync(0, 3, token), Encoding);
        _lines.Clear();
        Top = await AlignAsync(new ViewPosition(Top.Offset), token);
        await LoadPageAsync(token);
        await TrackLineAsync(-1, null, token);
    });

    /// <summary>The next tab width: 2, 3, 4, 6, 8.</summary>
    public Task CycleTabWidthAsync() => Enqueue(async token =>
    {
        TabWidth = TabWidths[(Array.IndexOf(TabWidths, TabWidth) + 1) % TabWidths.Length];
        _lines.Clear();
        Top = Top with { Row = 0 };
        await LoadPageAsync(token);
    });

    /// <summary>Alpha mode: scrolls sideways by <paramref name="cells"/> (no further than the widest row allows).</summary>
    public void ScrollSideways(int cells)
    {
        var widest = Page.Select(r => r.Layout?.Cells ?? 0).DefaultIfEmpty().Max();
        Left = Mode == ViewMode.Alpha ? Math.Clamp(Left + cells, 0, Math.Max(0, widest - Columns + 1)) : 0;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Alpha mode: back to the first column (or, with <paramref name="end"/>, to show the end of the widest row).</summary>
    public void ScrollSidewaysTo(bool end) => ScrollSideways(end ? int.MaxValue / 2 : -Left);

    /// <summary>Down by <paramref name="rows"/>, as far as the last row at the bottom.</summary>
    public Task DownAsync(int rows = 1) => Enqueue(async token =>
    {
        var (before, line) = (Top.Offset, TopLine);
        for (var i = 0; i < rows && _afterPage is not null; i++)
        {
            Top = (await NextAsync(Top, token))!.Value;
            await LoadPageAsync(token);
        }

        await TrackLineAsync(before, line, token);
    });

    /// <summary>Up by <paramref name="rows"/>, as far as the first row.</summary>
    public Task UpAsync(int rows = 1) => Enqueue(async token =>
    {
        var (before, line) = (Top.Offset, TopLine);
        for (var i = 0; i < rows && await PreviousAsync(Top, token) is { } previous; i++)
        {
            Top = previous;
        }

        await LoadPageAsync(token);
        await TrackLineAsync(before, line, token);
    });

    /// <summary>The next page: the row after the page at the top, the last page at the end.</summary>
    public Task PageDownAsync() => Enqueue(async token =>
    {
        if (_afterPage is not { } next)
        {
            return;
        }

        var (before, line) = (Top.Offset, TopLine);
        Top = next;
        await LoadPageAsync(token);
        await ClampAsync(token);
        await TrackLineAsync(before, line, token);
    });

    /// <summary>The previous page.</summary>
    public Task PageUpAsync() => UpAsync(Rows);

    /// <summary>The start of the file.</summary>
    public Task HomeAsync() => Enqueue(async token =>
    {
        Top = default;
        await LoadPageAsync(token);
        TopLine = 1;
        StopCounting();
    });

    /// <summary>The end of the file: its last row at the bottom.</summary>
    public Task EndAsync() => Enqueue(async token =>
    {
        var (before, line) = (Top.Offset, TopLine);
        await GoToEndAsync(token);
        await TrackLineAsync(before, line, token);
    });

    /// <summary>
    /// Goes to <paramref name="target"/>: a line number, an offset (<c>0x1F00</c>,
    /// or any number in Hex and Dump modes, in hex), or a percentage (<c>50%</c>).
    /// </summary>
    public Task GoToAsync(string target) => Enqueue(async token =>
    {
        ArgumentNullException.ThrowIfNull(target);
        var text = target.Trim();
        var (before, line) = (Top.Offset, TopLine);
        long? offset = null;
        if (text.EndsWith('%') && double.TryParse(text[..^1], NumberStyles.Float, CultureInfo.CurrentCulture, out var percent))
        {
            offset = (long)(Length * Math.Clamp(percent, 0, 100) / 100);
        }
        else if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) || !IsText)
        {
            var digits = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? text[2..] : text;
            if (!long.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var at))
            {
                Say($"'{target}' is not an offset");
                return;
            }

            offset = Math.Clamp(at, 0, Math.Max(0, Length - 1));
        }
        else if (long.TryParse(text, NumberStyles.Integer, CultureInfo.CurrentCulture, out var number) && number >= 1)
        {
            var from = TopLine is { } known && number >= known ? (Top.Offset, known) : (0L, 1L);
            var start = await FindLineAsync(from.Item1, number - from.Item2, token);
            if (start is null)
            {
                await GoToEndAsync(token);
                Say($"there is no line {number:N0}");
                await TrackLineAsync(before, line, token);
                return;
            }

            Top = new ViewPosition(start.Value);
            await LoadPageAsync(token);
            await ClampAsync(token);
            if (Top.Offset == start.Value)
            {
                TopLine = number;
                StopCounting();
            }
            else
            {
                await TrackLineAsync(before, line, token);
            }

            return;
        }
        else
        {
            Say($"'{target}' is not a line, an offset (0x…) or a percentage (…%)");
            return;
        }

        Top = await AlignAsync(new ViewPosition(offset.Value), token);
        await LoadPageAsync(token);
        await ClampAsync(token);
        await TrackLineAsync(before, line, token);
    });

    /// <summary>
    /// Searches for <paramref name="text"/> (ZTW F, B, /, \): forward or
    /// backward, from the file's edge or the page's. Matches never span a
    /// line end (spec §3.8.5).
    /// </summary>
    public Task SearchAsync(string text, bool forward, SearchStart start)
    {
        ArgumentException.ThrowIfNullOrEmpty(text);
        return Enqueue(async token =>
        {
            SearchText = text;
            SearchForward = forward;
            long from = (forward, start) switch
            {
                (true, SearchStart.Edge) => 0,
                (false, SearchStart.Edge) => Length,
                (true, SearchStart.Page) => Top.Offset,
                (false, SearchStart.Page) => PageEnd,
                (true, _) => Hit is { } h ? h.Offset + 1 : Top.Offset,
                (false, _) => Hit is { } h ? h.Offset + h.Length - Unit : PageEnd,
            };
            await FindAsync(text, forward, from, token);
        });
    }

    /// <summary>The next hit (ZTW +, -, Space): forward, backward, or the last search's way.</summary>
    public Task ContinueSearchAsync(bool? forward = null) =>
        SearchText is { } text ? SearchAsync(text, forward ?? SearchForward, SearchStart.Hit) : Task.CompletedTask;

    /// <summary>Reads the length again and redraws (ZTW F3): a log that grew shows its new lines.</summary>
    public Task ReloadAsync() => Enqueue(async token =>
    {
        Length = Source.Length;
        Forget();
        if (Top.Offset >= Length && Length > 0)
        {
            await GoToEndAsync(token);
        }
        else
        {
            Top = await AlignAsync(Top, token);
            await LoadPageAsync(token);
            await ClampAsync(token);
        }
    }, keepMessage: true);

    /// <summary>What a growing source is doing (records read so far), or null.</summary>
    public string? SourceStatus => (Source as IGrowingByteSource)?.Status;

    /// <summary>A growing source is still producing.</summary>
    public bool IsGrowing => Source is IGrowingByteSource { IsComplete: false };

    /// <summary>
    /// Call often (every frame): when a growing source has more and the page
    /// shows its end, reads it again, so the new rows appear.
    /// </summary>
    public void FollowGrowth()
    {
        if (Source is IGrowingByteSource && !_disposed && _last.IsCompleted && Source.Length != Length && (AtEnd || Page.Count < Rows))
        {
            _ = ReloadAsync();
        }
    }

    /// <summary>Stops the operation running (a long scan); those waiting behind it run.</summary>
    public void Stop()
    {
        var stopping = _cancel;
        _cancel = new CancellationTokenSource();
        stopping.Cancel();
        stopping.Dispose();
        StopCounting();
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _cancel.Cancel();
        _cancel.Dispose();
        StopCounting();
        (Source as IDisposable)?.Dispose();
    }

    // What was read for another length.
    private void Forget()
    {
        _blocks.Clear();
        _blockOrder.Clear();
        _lines.Clear();
    }

    private void Say(string message)
    {
        Message = message;
        Failed = false;
    }

    // One at a time, in order, each on the caller's context.
    private Task Enqueue(Func<CancellationToken, Task> operation, bool keepMessage = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var task = RunAfterAsync(_last, operation, keepMessage);
        _last = task;
        return task;
    }

#pragma warning disable CA1031 // A failed read is shown (Message, Failed), never thrown at the UI.
    private async Task RunAfterAsync(Task previous, Func<CancellationToken, Task> operation, bool keepMessage)
    {
        await previous; // never faults: failures end here
        if (_disposed)
        {
            return;
        }

        var token = _cancel.Token;
        if (!keepMessage)
        {
            Message = null;
            Failed = false;
        }

        try
        {
            try
            {
                await operation(token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                Say("stopped");
                await LoadPageAsync(CancellationToken.None); // the page the stop left
            }
        }
        catch (Exception ex)
        {
            Message = ex.Message;
            Failed = true;
        }
        finally
        {
            _activity = null;
            _permille = -1;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
#pragma warning restore CA1031

    private async Task LoadPageAsync(CancellationToken token)
    {
        var rows = new List<ViewRow>(Rows);
        ViewPosition? at = Top;
        while (at is { } position && rows.Count < Rows)
        {
            rows.Add(await RowAtAsync(position, token));
            at = await NextAsync(position, token);
        }

        Page = rows;
        _afterPage = at;
    }

    // A page that does not reach the bottom (after a jump near the end) becomes the last page.
    private async Task ClampAsync(CancellationToken token)
    {
        if (Page.Count < Rows && Top != default)
        {
            await GoToEndAsync(token);
        }
    }

    private async Task GoToEndAsync(CancellationToken token)
    {
        var top = await LastAsync(token);
        for (var i = 1; i < Rows && await PreviousAsync(top, token) is { } previous; i++)
        {
            top = previous;
        }

        Top = top;
        await LoadPageAsync(token);
    }

    // A position of the current mode at or before `position`.
    private async Task<ViewPosition> AlignAsync(ViewPosition position, CancellationToken token)
    {
        var offset = Math.Clamp(position.Offset, 0, Math.Max(0, Length - 1));
        if (!IsText)
        {
            return new ViewPosition(offset - (offset % BytesPerRow));
        }

        var start = await LineStartAtAsync(offset, token);
        if (Mode == ViewMode.Wrap && start == position.Offset)
        {
            var rows = (await LineAsync(start, token)).Layout(TabWidth).WrapStarts(Columns).Count;
            return new ViewPosition(start, Math.Min(position.Row, rows - 1));
        }

        return new ViewPosition(start);
    }

    private async Task<ViewRow> RowAtAsync(ViewPosition position, CancellationToken token)
    {
        if (!IsText)
        {
            var count = (int)Math.Clamp(Length - position.Offset, 0, BytesPerRow);
            return new ViewRow(position, await ReadAsync(position.Offset, count, token));
        }

        var line = await LineAsync(position.Offset, token);
        return new ViewRow(position, line.Bytes)
        {
            Text = line.Text,
            Layout = line.Layout(TabWidth),
            TextOffset = line.Start + line.TextStart,
            Cut = line.Cut,
        };
    }

    private async Task<ViewPosition?> NextAsync(ViewPosition position, CancellationToken token)
    {
        if (!IsText)
        {
            var next = position.Offset + BytesPerRow;
            return next < Length ? new ViewPosition(next) : null;
        }

        var line = await LineAsync(position.Offset, token);
        if (Mode == ViewMode.Wrap && position.Row + 1 < line.Layout(TabWidth).WrapStarts(Columns).Count)
        {
            return position with { Row = position.Row + 1 };
        }

        return line.Next < Length ? new ViewPosition(line.Next) : null;
    }

    private async Task<ViewPosition?> PreviousAsync(ViewPosition position, CancellationToken token)
    {
        if (!IsText)
        {
            return position.Offset == 0 ? null : new ViewPosition(Math.Max(0, position.Offset - BytesPerRow));
        }

        if (Mode == ViewMode.Wrap && position.Row > 0)
        {
            return position with { Row = position.Row - 1 };
        }

        if (position.Offset == 0)
        {
            return null;
        }

        var start = await LineStartAtAsync(position.Offset - Unit, token);
        var rows = Mode == ViewMode.Wrap ? (await LineAsync(start, token)).Layout(TabWidth).WrapStarts(Columns).Count : 1;
        return new ViewPosition(start, rows - 1);
    }

    private async Task<ViewPosition> LastAsync(CancellationToken token)
    {
        if (Length == 0)
        {
            return default;
        }

        if (!IsText)
        {
            return new ViewPosition((Length - 1) / BytesPerRow * BytesPerRow);
        }

        // A file ending with a line end has no empty line after it.
        var tail = await ReadAsync(Math.Max(0, Length - Unit), Unit, token);
        var end = tail.Length == Unit && IsNewlineAt(tail, 0) ? Length - Unit : Length;
        var start = await LineStartAtAsync(end, token);
        var rows = Mode == ViewMode.Wrap ? (await LineAsync(start, token)).Layout(TabWidth).WrapStarts(Columns).Count : 1;
        return new ViewPosition(start, rows - 1);
    }

    // The line starting at `start`: its bytes (up to MaxLineBytes), its text, and where the next one starts.
    private async Task<Line> LineAsync(long start, CancellationToken token)
    {
        if (_lines.TryGetValue(start, out var known))
        {
            return known;
        }

        var count = (int)Math.Clamp(Length - start, 0, MaxLineBytes);
        var bytes = await ReadAsync(start, count, token);
        var newline = FindNewline(bytes);
        long next;
        var cut = false;
        var end = bytes.Length;
        if (newline >= 0)
        {
            end = newline;
            next = start + newline + Unit;
        }
        else if (start + bytes.Length >= Length)
        {
            next = Length;
        }
        else
        {
            cut = true;
            next = await NextLineStartAsync(start + bytes.Length, token);
        }

        var textStart = start == 0 ? Math.Min(_bom, end) : 0;
        if (!cut && end - textStart >= Unit && IsCarriageReturnAt(bytes, end - Unit))
        {
            end -= Unit; // CR LF
        }

        var line = new Line(start, bytes.AsMemory(0, end), textStart, TextEncoding.GetString(bytes, textStart, end - textStart), next, cut);
        if (_lines.Count > 4096)
        {
            _lines.Clear();
        }

        _lines[start] = line;
        return line;
    }

    // The line after the one that goes on at `from`: past its line end, or the length.
    private async Task<long> NextLineStartAsync(long from, CancellationToken token)
    {
        var buffer = new byte[ScanChunk];
        var position = from;
        while (position < Length)
        {
            token.ThrowIfCancellationRequested();
            var read = await ReadFullyAsync(position, buffer.AsMemory(0, (int)Math.Min(ScanChunk, Length - position)), token).ConfigureAwait(false);
            var whole = read - (read % Unit);
            if (whole <= 0)
            {
                break;
            }

            var newline = FindNewline(buffer.AsSpan(0, whole));
            if (newline >= 0)
            {
                return position + newline + Unit;
            }

            position += whole;
            Report("looking for the end of a long line", position - from, Length - from);
        }

        return Length;
    }

    // The start of the line holding the byte at `offset`.
    private async Task<long> LineStartAtAsync(long offset, CancellationToken token)
    {
        var buffer = new byte[ScanChunk];
        var end = offset - (offset % Unit);
        while (end > 0)
        {
            token.ThrowIfCancellationRequested();
            var start = Math.Max(0, end - ScanChunk);
            start -= start % Unit;
            var read = await ReadFullyAsync(start, buffer.AsMemory(0, (int)(end - start)), token).ConfigureAwait(false);
            var newline = FindLastNewline(buffer.AsSpan(0, read - (read % Unit)));
            if (newline >= 0)
            {
                return start + newline + Unit;
            }

            end = start;
            Report("looking for the start of a long line", offset - end, offset);
        }

        return 0;
    }

    // The start of the line `lines` line ends after `from`, or null when the file has fewer.
    private async Task<long?> FindLineAsync(long from, long lines, CancellationToken token)
    {
        if (lines == 0)
        {
            return from;
        }

        var buffer = new byte[ScanChunk];
        var position = from;
        var left = lines;
        while (position < Length)
        {
            token.ThrowIfCancellationRequested();
            var read = await ReadFullyAsync(position, buffer.AsMemory(0, (int)Math.Min(ScanChunk, Length - position)), token).ConfigureAwait(false);
            var span = buffer.AsSpan(0, read - (read % Unit));
            if (span.IsEmpty)
            {
                break;
            }

            var count = CountNewlines(span);
            if (count >= left)
            {
                var at = 0;
                for (; left > 0; left--)
                {
                    at += FindNewline(span[at..]) + Unit;
                }

                var start = position + at;
                return start < Length ? start : null;
            }

            left -= count;
            position += span.Length;
            Report("looking for the line", position - from, Length - from);
        }

        return null;
    }

    private async Task FindAsync(string text, bool forward, long from, CancellationToken token)
    {
        var found = forward ? await FindForwardAsync(text, from, token) : await FindBackwardAsync(text, from, token);
        while (forward && found is null && Source is IGrowingByteSource { IsComplete: false } growing)
        {
            // Records still being read: the search goes on into them as they come.
            var searched = Length;
            _activity = $"searching for '{text}' in the records being read";
            while (growing.Length == searched && !growing.IsComplete)
            {
                await Task.Delay(20, token);
            }

            Length = growing.Length;
            Forget();
            found = await FindForwardAsync(text, Math.Max(from, searched - (TextEncoding.GetMaxByteCount(text.Length) + Unit)), token);
        }

        if (found is not { } hit)
        {
            Say($"'{text}' not found {(forward ? "after" : "before")} here");
            return;
        }

        var (before, line) = (Top.Offset, TopLine);
        Hit = hit;
        var top = await AlignAsync(new ViewPosition(hit.Offset), token);
        if (Mode == ViewMode.Wrap)
        {
            var row = await RowAtAsync(top, token);
            var cell = row.Layout!.CellOf(TextEncoding.GetCharCount(row.Bytes.Span[(int)(row.TextOffset - top.Offset)..(int)Math.Min(row.Bytes.Length, hit.Offset - top.Offset)]));
            var starts = row.Layout.WrapStarts(Columns);
            top = top with { Row = Math.Max(0, starts.Count(s => s <= cell) - 1) };
        }

        // A few rows above the hit, so it is seen in its context.
        for (var i = 0; i < Math.Min(3, Rows / 3) && await PreviousAsync(top, token) is { } previous; i++)
        {
            top = previous;
        }

        Top = top;
        await LoadPageAsync(token);
        await ClampAsync(token);
        if (Mode == ViewMode.Alpha && Page.FirstOrDefault(r => r.Position.Offset <= hit.Offset && hit.Offset < r.Position.Offset + r.Bytes.Length + Unit) is { Layout: { } layout } hitRow)
        {
            // Sideways, so the hit is in view.
            var cell = layout.CellOf(TextEncoding.GetCharCount(hitRow.Bytes.Span[(int)(hitRow.TextOffset - hitRow.Position.Offset)..(int)Math.Min(hitRow.Bytes.Length, hit.Offset - hitRow.Position.Offset)]));
            if (cell < Left || cell >= Left + Columns)
            {
                Left = Math.Max(0, cell - (Columns / 3));
            }
        }

        await TrackLineAsync(before, line, token);
    }

    private async Task<(long Offset, int Length)?> FindForwardAsync(string text, long from, CancellationToken token)
    {
        var encoding = TextEncoding;
        var comparison = CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var overlap = encoding.GetMaxByteCount(text.Length) + Unit;
        var buffer = new byte[ScanChunk];
        var position = await CharStartAtOrAfterAsync(Math.Max(from, 0), token);
        var origin = position;
        while (position < Length)
        {
            token.ThrowIfCancellationRequested();
            var read = await ReadFullyAsync(position, buffer.AsMemory(0, (int)Math.Min(ScanChunk, Length - position)), token).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            var span = buffer.AsSpan(0, read);
            var last = position + read >= Length;
            var newline = last ? -1 : FindLastNewline(span[..(read - (read % Unit))]);
            var usable = last ? read : newline >= 0 ? newline + Unit : CharBoundaryBefore(span);
            var skip = position < _bom ? (int)(_bom - position) : 0;
            var decoded = encoding.GetString(span[skip..Math.Max(skip, usable)]);
            var index = decoded.IndexOf(text, comparison);
            if (index >= 0)
            {
                return (position + skip + encoding.GetByteCount(decoded.AsSpan(0, index)), encoding.GetByteCount(decoded.AsSpan(index, text.Length)));
            }

            // Matches never span a line end; a chunk cut elsewhere overlaps the next one.
            position += last || newline >= 0 || usable <= overlap ? Math.Max(usable, Unit) : usable - overlap;
            position = await CharStartAtOrAfterAsync(position, token);
            Report($"searching for '{text}'", position - origin, Length - origin);
        }

        return null;
    }

    private async Task<(long Offset, int Length)?> FindBackwardAsync(string text, long before, CancellationToken token)
    {
        var encoding = TextEncoding;
        var comparison = CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var overlap = encoding.GetMaxByteCount(text.Length) + Unit;
        var buffer = new byte[ScanChunk];
        var end = Math.Clamp(before, 0, Length);
        end -= end % Unit;
        var origin = end;
        while (end > 0)
        {
            token.ThrowIfCancellationRequested();
            var start = Math.Max(0, end - ScanChunk);
            start -= start % Unit;
            var read = await ReadFullyAsync(start, buffer.AsMemory(0, (int)(end - start)), token).ConfigureAwait(false);
            var span = buffer.AsSpan(0, read);
            var newline = start == 0 ? -1 : FindNewline(span[..(read - (read % Unit))]);
            var first = start == 0 ? 0 : newline >= 0 ? newline + Unit : CharBoundaryAfter(span);
            var skip = start + first < _bom ? (int)(_bom - start) : first;
            var decoded = encoding.GetString(span[Math.Min(skip, read)..]);
            var index = decoded.LastIndexOf(text, comparison);
            if (index >= 0)
            {
                return (start + skip + encoding.GetByteCount(decoded.AsSpan(0, index)), encoding.GetByteCount(decoded.AsSpan(index, text.Length)));
            }

            if (start == 0)
            {
                break;
            }

            var next = start + first + (newline >= 0 ? 0 : overlap);
            end = Math.Min(end - Unit, next);
            end -= end % Unit;
            Report($"searching back for '{text}'", origin - end, origin);
        }

        return null;
    }

    // The top's line number: counted from the last known one when near, else from the start in the background.
    private async Task TrackLineAsync(long before, long? beforeLine, CancellationToken token)
    {
        var after = Top.Offset;
        if (after == before && beforeLine is not null)
        {
            return;
        }

        StopCounting();
        if (after == 0)
        {
            TopLine = 1;
            return;
        }

        if (beforeLine is { } known && before >= 0 && Math.Abs(after - before) <= CountInPlaceUpTo)
        {
            var between = await CountNewlinesAsync(Math.Min(before, after), Math.Max(before, after), report: false, token);
            TopLine = after > before ? known + between : known - between;
            return;
        }

        TopLine = null;
        var counting = _count = new CancellationTokenSource();
        _countPermille = 0;
        Counting = CountFromStartAsync(after, counting);
    }

    private async Task CountFromStartAsync(long target, CancellationTokenSource counting)
    {
        try
        {
            var lines = await CountNewlinesAsync(0, target, report: true, counting.Token);
            if (!counting.IsCancellationRequested && Top.Offset == target)
            {
                TopLine = lines + 1;
            }
        }
        catch (OperationCanceledException)
        {
            // Moved again: a new count started.
        }
#pragma warning disable CA1031 // A count that fails leaves the number unknown; the view still works.
        catch (Exception)
        {
        }
#pragma warning restore CA1031
        finally
        {
            if (_count == counting)
            {
                _count = null;
                _countPermille = -1;
                counting.Dispose();
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    private void StopCounting()
    {
        if (_count is { } counting)
        {
            _count = null;
            _countPermille = -1;
            counting.Cancel();
        }
    }

    // Line ends in [from, to), read straight from the source (counting runs beside other reads).
    private async Task<long> CountNewlinesAsync(long from, long to, bool report, CancellationToken token)
    {
        var buffer = new byte[ScanChunk];
        var position = from - (from % Unit);
        long lines = 0;
        while (position < to)
        {
            token.ThrowIfCancellationRequested();
            var read = await ReadFullyAsync(position, buffer.AsMemory(0, (int)Math.Min(ScanChunk, to - position)), token).ConfigureAwait(false);
            var whole = read - (read % Unit);
            if (whole <= 0)
            {
                break;
            }

            lines += CountNewlines(buffer.AsSpan(0, whole));
            position += whole;
            if (report && to > 0)
            {
                _countPermille = (int)(position * 1000 / to);
            }
        }

        return lines;
    }

    private void Report(string activity, long done, long total)
    {
        if (done < ShowScansFrom)
        {
            return;
        }

        _activity = activity;
        _permille = total > 0 ? (int)Math.Clamp(done * 1000 / total, 0, 1000) : -1;
    }

    // Through the block cache: what the page shows is read once.
    private async Task<byte[]> ReadAsync(long offset, int count, CancellationToken token)
    {
        var result = new byte[count];
        var done = 0;
        while (done < count)
        {
            var at = offset + done;
            var block = at / BlockSize;
            var data = await BlockAsync(block, token);
            var within = (int)(at - (block * BlockSize));
            var n = Math.Min(count - done, data.Length - within);
            if (n <= 0)
            {
                break;
            }

            data.AsSpan(within, n).CopyTo(result.AsSpan(done));
            done += n;
        }

        return done == count ? result : result[..done];
    }

    private async Task<byte[]> BlockAsync(long block, CancellationToken token)
    {
        if (_blocks.TryGetValue(block, out var cached))
        {
            return cached;
        }

        var size = (int)Math.Clamp(Length - (block * BlockSize), 0, BlockSize);
        var data = new byte[size];
        var read = await ReadFullyAsync(block * BlockSize, data, token);
        if (read < size)
        {
            data = data[..read];
        }

        if (_blockOrder.Count >= CachedBlocks)
        {
            _blocks.Remove(_blockOrder.Dequeue());
        }

        _blocks[block] = data;
        _blockOrder.Enqueue(block);
        return data;
    }

    private async Task<int> ReadFullyAsync(long offset, Memory<byte> buffer, CancellationToken token)
    {
        var done = 0;
        while (done < buffer.Length)
        {
            var read = await Source.ReadAsync(offset + done, buffer[done..], token).ConfigureAwait(false);
            if (read <= 0)
            {
                break;
            }

            done += read;
        }

        return done;
    }

    // Forward to the first byte of a character (a search continuing after a hit).
    private async Task<long> CharStartAtOrAfterAsync(long offset, CancellationToken token)
    {
        if (Unit == 2)
        {
            return offset + (offset % 2);
        }

        if (Encoding != ViewEncoding.Utf8 || offset >= Length)
        {
            return offset;
        }

        var bytes = await ReadAsync(offset, (int)Math.Min(4, Length - offset), token);
        var skip = 0;
        while (skip < bytes.Length && (bytes[skip] & 0xC0) == 0x80)
        {
            skip++;
        }

        return offset + skip;
    }

    // Where the last whole character of `span` ends (a chunk is never decoded through half a character).
    private int CharBoundaryBefore(ReadOnlySpan<byte> span)
    {
        if (Unit == 2)
        {
            return span.Length - (span.Length % 2);
        }

        if (Encoding != ViewEncoding.Utf8)
        {
            return span.Length;
        }

        var lead = span.Length - 1;
        while (lead > 0 && (span[lead] & 0xC0) == 0x80)
        {
            lead--;
        }

        return lead > 0 ? lead : span.Length;
    }

    // Where the first whole character of `span` starts.
    private int CharBoundaryAfter(ReadOnlySpan<byte> span)
    {
        if (Encoding != ViewEncoding.Utf8)
        {
            return 0;
        }

        var first = 0;
        while (first < span.Length && first < 4 && (span[first] & 0xC0) == 0x80)
        {
            first++;
        }

        return first;
    }

    // The first line end in `span` (which starts on a character unit), or -1.
    private int FindNewline(ReadOnlySpan<byte> span)
    {
        if (Unit == 1)
        {
            return span.IndexOf((byte)'\n');
        }

        for (var from = 0; ;)
        {
            var i = span[from..].IndexOf((byte)'\n');
            if (i < 0)
            {
                return -1;
            }

            i += from;
            var unit = Encoding == ViewEncoding.Utf16LE ? i : i - 1;
            if (unit >= 0 && unit % 2 == 0 && IsNewlineAt(span, unit))
            {
                return unit;
            }

            from = i + 1;
        }
    }

    private int FindLastNewline(ReadOnlySpan<byte> span)
    {
        if (Unit == 1)
        {
            return span.LastIndexOf((byte)'\n');
        }

        for (var end = span.Length; ;)
        {
            var i = span[..end].LastIndexOf((byte)'\n');
            if (i < 0)
            {
                return -1;
            }

            var unit = Encoding == ViewEncoding.Utf16LE ? i : i - 1;
            if (unit >= 0 && unit % 2 == 0 && IsNewlineAt(span, unit))
            {
                return unit;
            }

            end = i;
        }
    }

    private long CountNewlines(ReadOnlySpan<byte> span)
    {
        if (Unit == 1)
        {
            return span.Count((byte)'\n');
        }

        long count = 0;
        for (var at = 0; at < span.Length && FindNewline(span[at..]) is var i and >= 0; at += i + 2)
        {
            count++;
        }

        return count;
    }

    private bool IsNewlineAt(ReadOnlySpan<byte> span, int unit) => IsCodeUnit(span, unit, '\n');

    private bool IsCarriageReturnAt(ReadOnlySpan<byte> span, int unit) => IsCodeUnit(span, unit, '\r');

    private bool IsCodeUnit(ReadOnlySpan<byte> span, int unit, char c) => Encoding switch
    {
        ViewEncoding.Utf16LE => unit + 1 < span.Length && span[unit] == c && span[unit + 1] == 0,
        ViewEncoding.Utf16BE => unit + 1 < span.Length && span[unit] == 0 && span[unit + 1] == c,
        _ => unit < span.Length && span[unit] == c,
    };

    // The encoding: a byte order mark says; else UTF-16 when half the bytes are
    // zeros on one side; else binary with any zero byte; else UTF-8 if valid, Latin-1 if not.
    private static (ViewEncoding Encoding, int Bom, bool Binary) Detect(ReadOnlySpan<byte> head)
    {
        foreach (var encoding in new[] { ViewEncoding.Utf8, ViewEncoding.Utf16LE, ViewEncoding.Utf16BE })
        {
            if (BomLength(head, encoding) is var bom and > 0)
            {
                return (encoding, bom, false);
            }
        }

        var sample = head[..Math.Min(head.Length, 4096)];
        int evenZeros = 0, oddZeros = 0;
        for (var i = 0; i < sample.Length; i++)
        {
            if (sample[i] == 0)
            {
                _ = i % 2 == 0 ? evenZeros++ : oddZeros++;
            }
        }

        var pairs = sample.Length / 2;
        if (pairs >= 2 && oddZeros > pairs * 2 / 5 && evenZeros < pairs / 20)
        {
            return (ViewEncoding.Utf16LE, 0, false);
        }

        if (pairs >= 2 && evenZeros > pairs * 2 / 5 && oddZeros < pairs / 20)
        {
            return (ViewEncoding.Utf16BE, 0, false);
        }

        if (evenZeros + oddZeros > 0)
        {
            return (ViewEncoding.Utf8, 0, true);
        }

        // A sample cut inside a character is still UTF-8.
        var whole = head.Length;
        for (var back = 0; back < 3 && whole > 0 && (head[whole - 1] & 0x80) != 0; back++)
        {
            whole--;
        }

        return (System.Text.Unicode.Utf8.IsValid(head[..whole]) ? ViewEncoding.Utf8 : ViewEncoding.Latin1, 0, false);
    }

    private static int BomLength(ReadOnlySpan<byte> head, ViewEncoding encoding) => encoding switch
    {
        ViewEncoding.Utf8 when head.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) => 3,
        ViewEncoding.Utf16LE when head.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]) => 2,
        ViewEncoding.Utf16BE when head.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]) => 2,
        _ => 0,
    };

    // A line of the file: Bytes is what is shown (without the line end, at most MaxLineBytes).
    private sealed class Line(long start, ReadOnlyMemory<byte> bytes, int textStart, string text, long next, bool cut)
    {
        private LaidOutLine? _layout;
        private int _tab;

        public long Start { get; } = start;

        public ReadOnlyMemory<byte> Bytes { get; } = bytes;

        public int TextStart { get; } = textStart;

        public string Text { get; } = text;

        public long Next { get; } = next;

        public bool Cut { get; } = cut;

        public LaidOutLine Layout(int tab)
        {
            if (_layout is null || _tab != tab)
            {
                _layout = LaidOutLine.Of(Text, tab);
                _tab = tab;
            }

            return _layout;
        }
    }
}
