using System.Management.Automation;
using System.Management.Automation.Runspaces;
using ShojiTty.Terminal;
using PSPowerShell = System.Management.Automation.PowerShell;

namespace PwrZTree;

/// <summary>What to show of a file: whose pictures, how big, how often.</summary>
/// <param name="Viewer">The image viewer (<see cref="ViewerEntry.Image"/>, and its <see cref="ViewerEntry.Module"/>).</param>
/// <param name="Path">The file.</param>
/// <param name="Size">The pictures' size in pixels, and the background around them.</param>
/// <param name="Fps">Frames a second, for a viewer that writes several (a video, an animation).</param>
/// <param name="Window">The part shown: the whole picture (the default), or a zoomed part (the viewer is asked for the picture at its enlarged size).</param>
public sealed record ImageRequest(ViewerEntry Viewer, string Path, PictureSize Size, double Fps, PictureWindow Window = default);

/// <summary>
/// The pictures of a file, for the image viewer and the Info panel's
/// thumbnail (CLAUDE.md, "Images in the viewer"): a viewer's
/// <see cref="ViewerEntry.Image"/> runs in a runspace of its own, off the UI
/// thread, with its plug-in module imported there, and each object it writes
/// becomes a picture (<see cref="PictureDecoder"/>). A still is one picture;
/// frames come one after another, at most <see cref="ImageRequest.Fps"/> a
/// second: the pipeline waits between them, so a video is read only as fast
/// as it is shown. <see cref="Dispose"/> stops it (the cursor moved on).
/// </summary>
public sealed class ImageFrames : IDisposable
{
    private readonly ImageRequest _request;
    private readonly Runspace _runspace;
    private readonly PSPowerShell _pipeline;
    private readonly object _gate = new();
    private volatile bool _stopped;
    private DateTime _shown = DateTime.MinValue;
    private int _closing;
    private readonly TaskCompletionSource _first = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private PictureFrame? _kept; // the last frame decoded: a still's, to make moved views from
    private PictureWindow? _pending; // the latest window asked for while a view is being made
    private bool _moving;

    private ImageFrames(ImageRequest request, EventHandler<TerminalImage>? frame, EventHandler? completed)
    {
        _request = request;
        Frame += frame;
        Completed += completed;
        _runspace = RunspaceFactory.CreateRunspace(InitialSessionState.CreateDefault2());
        _runspace.Open();
        _pipeline = PSPowerShell.Create();
        _pipeline.Runspace = _runspace;
        _pipeline.AddScript(Script(request.Viewer))
            .AddArgument(request.Path).AddArgument(Enlarged(request).Width).AddArgument(Enlarged(request).Height).AddArgument(request.Fps)
            .AddArgument(request.Viewer.Module ?? string.Empty);
        var output = new PSDataCollection<PSObject>();
        output.DataAdded += (s, e) => Show(output);
        _pipeline.Streams.Error.DataAdded += (s, e) => Error ??= _pipeline.Streams.Error[e.Index].Exception.Message;
        _pipeline.BeginInvoke<PSObject, PSObject>(null, output, null, Finished, null);
    }

    /// <summary>
    /// Starts making the pictures of <paramref name="request"/>. The handlers
    /// are subscribed before the viewer runs: one subscribed after Start can
    /// miss a fast viewer's frames and its <see cref="Completed"/>.
    /// </summary>
    public static ImageFrames Start(ImageRequest request, EventHandler<TerminalImage>? frame = null, EventHandler? completed = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new ImageFrames(request, frame, completed);
    }

    /// <summary>A picture, as soon as it is made (on the pipeline's thread: post it to the UI).</summary>
    public event EventHandler<TerminalImage>? Frame;

    /// <summary>The viewer wrote everything, or failed (<see cref="Error"/>); on the pipeline's thread.</summary>
    public event EventHandler? Completed;

    /// <summary>
    /// Reading up to the first picture: completes when it is made (or the
    /// viewer ended without one), faults when the viewer failed first, is
    /// cancelled when stopped first. What a <see cref="ShojiTty.Controls.BusyRing"/> follows.
    /// </summary>
    public Task FirstPicture => _first.Task;

    /// <summary>Why there are no more pictures, or null.</summary>
    public string? Error { get; private set; }

    /// <summary>Pictures made so far.</summary>
    public int Count { get; private set; }

    /// <summary>
    /// Shows the still picture at another <paramref name="window"/> of the
    /// same zoom (the arrows, a drag), made from the frame already decoded,
    /// off the UI thread; while one is being made, only the latest window
    /// asked for is made next. False when that cannot be done (still
    /// reading, several frames, another zoom): start the pictures again.
    /// </summary>
    public bool Move(PictureWindow window)
    {
        if (PictureDecoder.Enlarged(_request.Size, window) != Enlarged(_request) || !HasEnded() || Count != 1)
        {
            return false;
        }

        lock (_gate)
        {
            if (_stopped || _kept is null)
            {
                return false;
            }

            _pending = window;
            if (!_moving)
            {
                _moving = true;
                _ = Task.Run(MakeMoved);
            }
        }

        return true;
    }

    // Off the UI thread: the views asked for, the latest first, until none is waiting.
    private void MakeMoved()
    {
        while (true)
        {
            PictureWindow window;
            lock (_gate)
            {
                if (_stopped || _pending is not { } next)
                {
                    _moving = false;
                    if (_stopped)
                    {
                        LetKeptGo();
                    }

                    return;
                }

                window = next;
                _pending = null;
            }

            TerminalImage picture;
            try
            {
                picture = _kept!.View(_request.Size, window);
            }
#pragma warning disable CA1031 // Said in the status line, never thrown on a pool thread.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                Error ??= ex.Message;
                continue;
            }

            Frame?.Invoke(this, picture);
        }
    }

    // Under the gate: the kept frame goes, unless a view is being made from it (that one lets it go).
    private void LetKeptGo()
    {
        if (!_moving)
        {
            _kept?.Dispose();
            _kept = null;
        }
    }

    /// <summary>Stops the viewer's pipeline and lets the runspace go.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_stopped)
            {
                return;
            }

            _stopped = true;
            Monitor.PulseAll(_gate); // a pipeline waiting for its next frame's time goes on, and stops
            LetKeptGo();
        }

        _first.TrySetCanceled();

        if (HasEnded())
        {
            Close();
        }
        else
        {
            _pipeline.BeginStop(_ => Close(), null);
        }
    }

    // The size the viewer makes the whole picture at: the view's, times the zoom.
    private static (int Width, int Height) Enlarged(ImageRequest request) => PictureDecoder.Enlarged(request.Size, request.Window);

    private bool HasEnded() => _pipeline.InvocationStateInfo.State is PSInvocationState.Completed or PSInvocationState.Failed or PSInvocationState.Stopped;

    // The plug-in imported (a module of its own), then the viewer's PowerShell with its variables.
    private static string Script(ViewerEntry viewer) => $$"""
        param([string] $Path, [int] $Width, [int] $Height, [double] $Fps, [string] $Module)
        if ($Module) { Import-Module $Module -ErrorAction Stop }
        {{viewer.Image}}
        """;

    // On the pipeline's thread: each object made into pictures, each shown at its time.
    private void Show(PSDataCollection<PSObject> output)
    {
        foreach (var written in output.ReadAll())
        {
            foreach (var picture in Pictures(written))
            {
                if (!WaitForItsTime())
                {
                    return;
                }

                Count++;
                _shown = DateTime.UtcNow;
                Frame?.Invoke(this, picture);
                _first.TrySetResult();
            }
        }
    }

    private List<TerminalImage> Pictures(PSObject written)
    {
        try
        {
            var pictures = new List<TerminalImage>();
            foreach (var frame in PictureDecoder.Frames(written, _request.Size, _request.Window))
            {
                try
                {
                    pictures.Add(frame.View(_request.Size, _request.Window));
                }
                catch
                {
                    frame.Dispose();
                    throw;
                }

                Keep(frame);
            }

            return pictures;
        }
#pragma warning disable CA1031 // An unreadable picture is said in the status line, never thrown on the pipeline's thread.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Error ??= ex.Message;
            return [];
        }
    }

    // The frame just decoded is kept, the one before it let go: if it was the
    // only one (a still), moving over the picture starts from it.
    private void Keep(PictureFrame frame)
    {
        lock (_gate)
        {
            var before = _kept;
            _kept = _stopped ? null : frame;
            before?.Dispose();
            if (_stopped)
            {
                frame.Dispose();
            }
        }
    }

    // The first picture at once; each next one a frame's time after the last (false: stopped meanwhile).
    private bool WaitForItsTime()
    {
        var due = _shown + TimeSpan.FromSeconds(1 / Math.Max(_request.Fps, double.Epsilon));
        lock (_gate)
        {
            while (!_stopped && DateTime.UtcNow < due)
            {
                Monitor.Wait(_gate, due - DateTime.UtcNow);
            }

            return !_stopped;
        }
    }

#pragma warning disable CA1031 // The failure is shown in the status line, never thrown on the pipeline's thread.
    private void Finished(IAsyncResult result)
    {
        try
        {
            _pipeline.EndInvoke(result);
        }
        catch (PipelineStoppedException)
        {
            // Dispose stopped it.
        }
        catch (Exception ex)
        {
            Error ??= ex is RuntimeException runtime ? runtime.ErrorRecord.Exception.Message : ex.Message;
        }

        if (Error is { } error && Count == 0)
        {
            _first.TrySetException(new InvalidOperationException(error));
        }
        else
        {
            _first.TrySetResult();
        }

        if (_stopped)
        {
            Close();
        }
        else
        {
            Completed?.Invoke(this, EventArgs.Empty);
        }
    }
#pragma warning restore CA1031

    private void Close()
    {
        if (Interlocked.Exchange(ref _closing, 1) == 0)
        {
            _pipeline.Dispose();
            _runspace.Dispose();
        }
    }
}
