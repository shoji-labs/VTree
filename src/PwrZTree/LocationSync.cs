using System.Management.Automation;
using PwrZTree.Controls;
using ShojiTty.Controls;

namespace PwrZTree;

/// <summary>
/// Keeps <c>$PWD</c> on the tree cursor (design rule 4): every cursor move
/// sets the session location through the engine, so
/// <c>LocationChangedAction</c> and prompt hooks (oh-my-posh, posh-git) see
/// it exactly as a <c>Set-Location</c>.
/// </summary>
/// <remarks>
/// Call it on the runspace's pipeline thread (the UI thread). A location
/// that cannot be set (removed meanwhile, access denied) is reported through
/// <see cref="Failed"/> and leaves <c>$PWD</c> where it was.
/// </remarks>
public sealed class LocationSync : IDisposable
{
    private readonly SessionState _session;
    private readonly TreeView _view;

    /// <summary>Follows <paramref name="view"/>'s cursor, and moves <c>$PWD</c> there now.</summary>
    public LocationSync(SessionState session, TreeView view)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _view = view ?? throw new ArgumentNullException(nameof(view));
        view.CursorMoved += OnCursorMoved;
        Apply();
    }

    /// <summary>Setting the location failed; <c>$PWD</c> is unchanged.</summary>
    public event EventHandler<LocationSyncFailedEventArgs>? Failed;

    /// <summary>Stops following the cursor.</summary>
    public void Dispose() => _view.CursorMoved -= OnCursorMoved;

    private void OnCursorMoved(object? sender, EventArgs e) => Apply();

    private void Apply()
    {
        var path = _view.Cursor.Item.Path;
        if (string.Equals(_session.Path.CurrentLocation.Path, path, StringComparison.Ordinal))
        {
            return;
        }

        try
        {
            _session.Path.SetLocation(path);
        }
        catch (RuntimeException ex)
        {
            Failed?.Invoke(this, new LocationSyncFailedEventArgs(path, ex));
        }
    }
}

/// <summary>A location could not be set.</summary>
public sealed class LocationSyncFailedEventArgs(string path, Exception error) : EventArgs
{
    /// <summary>The path the cursor is on.</summary>
    public string Path { get; } = path;

    /// <summary>Why it failed.</summary>
    public Exception Error { get; } = error;
}
