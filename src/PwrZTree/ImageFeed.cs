using PwrZTree.Controls;
using ShojiTty.Controls;

namespace PwrZTree;

/// <summary>
/// Keeps an <see cref="ImageView"/> showing a file's pictures (the Info
/// panel's thumbnail, the full-screen image viewer): started for a file,
/// started again when the view's size or background changes (a border
/// dragged, the window resized, another theme), stopped when the file
/// changes or the feed is disposed. Pictures are made off the UI thread
/// (<see cref="ImageFrames"/>) and put in the view on it. Call on the UI
/// thread.
/// </summary>
public sealed class ImageFeed : IDisposable
{
    private readonly ImageView _view;
    private readonly UiThread _ui;
    private readonly double _fps;
    private (ViewerEntry Viewer, string Path)? _file;
    private ImageFrames? _frames;
    private ImageRequest? _started;

    /// <summary>A feed for <paramref name="view"/>, frames at most <paramref name="fps"/> a second.</summary>
    public ImageFeed(ImageView view, UiThread ui, double fps)
    {
        _view = view ?? throw new ArgumentNullException(nameof(view));
        _ui = ui ?? throw new ArgumentNullException(nameof(ui));
        _fps = fps;
    }

    /// <summary>The file shown, or null.</summary>
    public string? Path => _file?.Path;

    /// <summary>Raised on the UI thread when the viewer fails (its message), for the status line.</summary>
    public event EventHandler<string>? Failed;

    /// <summary>Shows <paramref name="path"/>'s pictures by <paramref name="viewer"/> (from the next <see cref="Follow"/>); null for none.</summary>
    public void Show(ViewerEntry? viewer, string? path)
    {
        Stop();
        _file = viewer is not null && path is not null ? (viewer, path) : null;
        _view.Image = null;
        _view.Message = _file is null ? null : "reading…";
        _view.Reading = null;
    }

    /// <summary>After layout: starts the pictures at the view's size, or again when it changed.</summary>
    public void Follow()
    {
        if (_file is not { } file || !_view.IsVisible)
        {
            return;
        }

        var (width, height) = _view.PixelSize;
        if (width <= 0 || height <= 0)
        {
            return;
        }

        var background = Theme.AsRgb(_view.Theme.Background.Background ?? ShojiTty.Terminal.Color.Black);
        var window = new PictureWindow(_view.Zoom, _view.Center.X, _view.Center.Y);
        var request = new ImageRequest(file.Viewer, file.Path, new PictureSize(width, height, background), _fps, window);
        if (request == _started)
        {
            return;
        }

        // Moved over a still at the same zoom: the new part is made from the
        // picture already decoded, not by reading the file again.
        if (_started is { } started && request with { Window = started.Window } == started && _frames!.Move(window))
        {
            _started = request;
            return;
        }

        Stop();
        _started = request;
        var frames = ImageFrames.Start(
            request,
            (s, picture) => _ui.Post(() => Showed((ImageFrames)s!, picture)),
            (s, e) => _ui.Post(() => Ended((ImageFrames)s!)));
        _frames = frames;
        _view.Reading = frames.FirstPicture; // the ring turns until the first picture comes
    }

    /// <summary>Stops the pictures.</summary>
    public void Dispose() => Stop();

    private void Showed(ImageFrames frames, ShojiTty.Terminal.TerminalImage picture)
    {
        if (frames == _frames)
        {
            _view.Image = picture;
            _view.Message = null;
        }
    }

    private void Ended(ImageFrames frames)
    {
        if (frames != _frames)
        {
            return;
        }

        if (frames.Error is { } error)
        {
            _view.Message = frames.Count == 0 ? "no picture" : _view.Message;
            Failed?.Invoke(this, $"{System.IO.Path.GetFileName(_file?.Path)}: {error}");
        }
        else if (frames.Count == 0)
        {
            _view.Message = "no picture";
        }
    }

    private void Stop()
    {
        _frames?.Dispose();
        _frames = null;
        _started = null;
    }
}
