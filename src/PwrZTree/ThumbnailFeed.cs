using PwrZTree.Controls;
using ShojiTty.Controls;
using ShojiTty.Terminal;

namespace PwrZTree;

/// <summary>
/// The pictures of the file window's thumbnails format
/// (docs/notes/viewer.md, "Thumbnails"): for each file on screen, the viewer
/// that takes it is chosen and, when it shows pictures, its first picture is
/// made at the tile's size by <see cref="ImageFrames"/>, off the UI thread, a
/// few files at a time. A picture made is kept (by path, length, last write
/// and size), so scrolling back or tagging draws it at once; a file that left
/// the screen before its turn is given up. Call on the UI thread.
/// </summary>
public sealed class ThumbnailFeed : IPSItemThumbnails, IDisposable
{
    /// <summary>
    /// Files read at once. Each has a runspace of its own while it is read
    /// (<see cref="ImageFrames"/>), and a cold read is bound by the disk, not
    /// the decoder (docs/notes/viewer.md: 400-800 ms a file from OneDrive), so
    /// a few in parallel fill a screen sooner and more would only queue there.
    /// </summary>
    public const int MaxReading = 4;

    /// <summary>
    /// Pictures kept: several screens of tiles to scroll back through. At 160
    /// by 160 pixels a picture is about 26 KB, and as much again once encoded
    /// for the terminal.
    /// </summary>
    public const int MaxKept = 256;

    // A video's or an animation's rate while its first picture is awaited: only that one is shown.
    private const double FirstPictureOnly = 1;

    private readonly UiThread _ui;
    private readonly Func<string, Task<ViewerEntry?>> _viewerFor;
    private readonly Dictionary<Key, Thumbnail> _thumbnails = [];
    private readonly List<Thumbnail> _unfinished = []; // reading or waiting, in the order asked for
    private readonly Dictionary<string, ViewerEntry> _viewers = new(StringComparer.Ordinal); // by extension: viewers that take a file by its extension alone
    private long _frame; // the count of Show calls: what was asked for in the last one is on screen
    private int _reading;
    private bool _disposed;

    /// <summary>A feed whose viewers are chosen by <paramref name="viewerFor"/> (a file's path to the viewer that takes it, called on the UI thread).</summary>
    public ThumbnailFeed(UiThread ui, Func<string, Task<ViewerEntry?>> viewerFor)
    {
        _ui = ui ?? throw new ArgumentNullException(nameof(ui));
        _viewerFor = viewerFor ?? throw new ArgumentNullException(nameof(viewerFor));
    }

    /// <summary>Raised on the UI thread when a viewer fails on a file (the file and why), for the status line.</summary>
    public event EventHandler<string>? Failed;

    /// <summary>Files whose picture is being made or waits its turn.</summary>
    public int Pending => _unfinished.Count;

    /// <inheritdoc/>
    public IReadOnlyList<PSItemThumbnail> Show(IReadOnlyList<PSItemEntry> entries, PSItemThumbnailSize size)
    {
        ArgumentNullException.ThrowIfNull(entries);
        _frame++;
        var drawn = size with { Background = Theme.AsRgb(size.Background) };
        var shown = new PSItemThumbnail[entries.Count];
        for (var i = 0; i < entries.Count && !_disposed; i++)
        {
            if (FileOf(entries[i]) is { } file)
            {
                var thumbnail = Wanted(new Key(file, entries[i].Length ?? 0, entries[i].Modified ?? default, drawn));
                shown[i] = new PSItemThumbnail(thumbnail.State, thumbnail.Image);
            }
        }

        foreach (var left in _unfinished.Where(t => t.Asked != _frame).ToList())
        {
            GiveUp(left); // scrolled away before its picture came
        }

        StartNext();
        Trim();
        return shown;
    }

    /// <summary>Stops every read and lets the pictures go.</summary>
    public void Dispose()
    {
        _disposed = true;
        foreach (var thumbnail in _unfinished.ToList())
        {
            GiveUp(thumbnail);
        }

        _thumbnails.Clear();
    }

    // Only FileSystem files have pictures; the path is the one the item was read with (no I/O here).
    private static string? FileOf(PSItemEntry entry) =>
        entry.Data is System.Management.Automation.PSObject { BaseObject: FileInfo file } ? file.FullName : null;

    private Thumbnail Wanted(Key key)
    {
        if (!_thumbnails.TryGetValue(key, out var thumbnail))
        {
            thumbnail = new Thumbnail(key);
            _thumbnails.Add(key, thumbnail);
            _unfinished.Add(thumbnail);
        }

        thumbnail.Asked = _frame;
        return thumbnail;
    }

    private void StartNext()
    {
        foreach (var thumbnail in _unfinished.Where(t => !t.Started).Take(Math.Max(0, MaxReading - _reading)).ToList())
        {
            thumbnail.Started = true;
            _reading++;
            _ = ReadAsync(thumbnail);
        }
    }

#pragma warning disable CA1031 // A file whose picture cannot be made is said on its tile and in the status line; the others go on.
    private async Task ReadAsync(Thumbnail thumbnail)
    {
        try
        {
            var key = thumbnail.Key;
            var viewer = await ViewerOfAsync(key.Path);
            if (thumbnail.IsFinished)
            {
                return;
            }

            if (viewer?.Show != ViewerShow.Image)
            {
                Finish(thumbnail, PSItemThumbnailState.None);
                return;
            }

            var request = new ImageRequest(viewer, key.Path, new PictureSize(key.Size.Width, key.Size.Height, key.Size.Background), FirstPictureOnly);
            // Off the UI thread: starting opens a runspace.
            var frames = await Task.Run(() => ImageFrames.Start(
                request,
                (s, picture) => _ui.Post(() => Finish(thumbnail, PSItemThumbnailState.Ready, picture)),
                (s, e) => _ui.Post(() => Ended(thumbnail, (ImageFrames)s!))));
            if (thumbnail.IsFinished)
            {
                frames.Dispose(); // its picture came first, or it scrolled away meanwhile
            }
            else
            {
                thumbnail.Frames = frames;
            }
        }
        catch (Exception ex)
        {
            Fail(thumbnail, ex.GetBaseException().Message);
        }
    }
#pragma warning restore CA1031

    // A viewer that takes files by their extension alone takes the next file
    // of that extension too: choosing reads Viewers.psd1 at every level, once
    // a kind of file instead of once a file. One with a Test is asked each file.
    private async Task<ViewerEntry?> ViewerOfAsync(string path)
    {
        var extension = Path.GetExtension(path);
        if (_viewers.TryGetValue(extension, out var known))
        {
            return known;
        }

        var viewer = await _viewerFor(path);
        if (viewer is { Test: null })
        {
            _viewers[extension] = viewer;
        }

        return viewer;
    }

    // The viewer wrote everything: without a picture, the tile says so.
    private void Ended(Thumbnail thumbnail, ImageFrames frames)
    {
        if (thumbnail.IsFinished)
        {
            return;
        }

        if (frames.Error is { } error)
        {
            Fail(thumbnail, error);
        }
        else
        {
            Finish(thumbnail, PSItemThumbnailState.Failed);
        }
    }

    private void Fail(Thumbnail thumbnail, string error)
    {
        if (!thumbnail.IsFinished)
        {
            Finish(thumbnail, PSItemThumbnailState.Failed);
            Failed?.Invoke(this, $"{Path.GetFileName(thumbnail.Key.Path)}: {error}");
        }
    }

    // Its first picture is the thumbnail: the viewer is stopped there (a video is not played).
    private void Finish(Thumbnail thumbnail, PSItemThumbnailState state, TerminalImage? picture = null)
    {
        if (thumbnail.IsFinished)
        {
            return;
        }

        thumbnail.State = state;
        thumbnail.Image = picture;
        thumbnail.Frames?.Dispose();
        thumbnail.Frames = null;
        _unfinished.Remove(thumbnail);
        if (thumbnail.Started)
        {
            _reading--;
        }

        if (!_disposed)
        {
            StartNext();
        }
    }

    // Not kept: asked for again, it is read again.
    private void GiveUp(Thumbnail thumbnail)
    {
        _thumbnails.Remove(thumbnail.Key);
        Finish(thumbnail, PSItemThumbnailState.None);
    }

    // Over MaxKept: those asked for longest ago go, never one on screen.
    private void Trim()
    {
        if (_thumbnails.Count <= MaxKept)
        {
            return;
        }

        foreach (var old in _thumbnails.Values.Where(t => t.Asked != _frame).OrderBy(t => t.Asked).Take(_thumbnails.Count - MaxKept).ToList())
        {
            GiveUp(old);
        }
    }

    // What a picture is made from and for: the file as it was listed (a file
    // written again has another length or time), the size and background drawn.
    private readonly record struct Key(string Path, long Length, DateTime Modified, PSItemThumbnailSize Size);

    private sealed class Thumbnail(Key key)
    {
        public Key Key { get; } = key;

        public PSItemThumbnailState State { get; set; } = PSItemThumbnailState.Reading;

        public TerminalImage? Image { get; set; }

        public ImageFrames? Frames { get; set; }

        public bool Started { get; set; }

        public long Asked { get; set; }

        public bool IsFinished => State != PSItemThumbnailState.Reading;
    }
}
