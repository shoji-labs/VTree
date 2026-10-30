using System.Globalization;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using PSPowerShell = System.Management.Automation.PowerShell;

namespace PwrZTree;

/// <summary>
/// A file's records as objects, for the viewer (CLAUDE.md, "The viewer"):
/// <c>Convert-FromJson</c>, <c>Convert-FromXml</c> or <c>Import-Csv</c>,
/// streamed, and read only as far as they are looked at.
/// </summary>
/// <remarks>
/// The pipeline runs in a runspace of its own (not the global space, which it
/// would hold for as long as the file lasts) and pauses once it has
/// <see cref="Demand"/>ed records: a file of any size is read only as far as
/// the viewer goes. Records are handed over whole and never changed again, so
/// the UI thread reads them while the pipeline goes on.
/// </remarks>
public sealed class RecordReader : IDisposable
{
    /// <summary>Records read before anyone asks for more.</summary>
    public const int FirstDemand = 1000;

    private readonly object _gate = new();
    private readonly List<PSObject> _records = [];
    private readonly Runspace _runspace;
    private readonly PSPowerShell _pipeline;
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _reading = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TaskCompletionSource _grew = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _demand = FirstDemand;
    private volatile bool _complete;
    private volatile bool _paused;
    private string? _error;
    private bool _disposed;
    private int _closing;

    private RecordReader(string reader, string path, RecordKind kind)
    {
        Kind = kind;
        var state = InitialSessionState.CreateDefault2();
        state.Commands.Add(new SessionStateCmdletEntry("Convert-FromJson", typeof(ConvertFromJsonCommand), null));
        state.Commands.Add(new SessionStateCmdletEntry("Convert-FromXml", typeof(ConvertFromXmlCommand), null));
        _runspace = RunspaceFactory.CreateRunspace(state);
        _runspace.Open();
        _pipeline = PSPowerShell.Create();
        _pipeline.Runspace = _runspace;
        _pipeline.AddScript($"param($Path) {reader}").AddArgument(path);
        var output = new PSDataCollection<PSObject>();
        output.DataAdded += (s, e) => Append(output);
        _pipeline.Streams.Error.DataAdded += (s, e) => _error ??= _pipeline.Streams.Error[e.Index].Exception.Message;
        _pipeline.BeginInvoke<PSObject, PSObject>(null, output, null, Finished, null);
    }

    /// <summary>
    /// Starts reading the records of <paramref name="path"/> with
    /// <paramref name="records"/>, PowerShell that writes them given
    /// <c>$Path</c> (a viewer's <see cref="ViewerEntry.Records"/>).
    /// </summary>
    public static RecordReader Start(string records, string path, RecordKind kind)
    {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(path);
        return new RecordReader(records, path, kind);
    }

    /// <summary>A document (a tree of objects) or a table (rows of the same columns).</summary>
    public RecordKind Kind { get; }

    /// <summary>Records read so far.</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _records.Count;
            }
        }
    }

    /// <summary>A record read.</summary>
    public PSObject this[int index]
    {
        get
        {
            lock (_gate)
            {
                return _records[index];
            }
        }
    }

    /// <summary>Every record has been read, or reading stopped (<see cref="Error"/>).</summary>
    public bool IsComplete => _complete;

    /// <summary>Why reading stopped before the end, or null.</summary>
    public string? Error => _error;

    /// <summary>What it has done, for the status line.</summary>
    public string Status
    {
        get
        {
            var count = Count;
            var records = count.ToString("N0", CultureInfo.CurrentCulture) + (count == 1 ? " record" : " records");
            return _error is { } error ? $"{records}, then: {error}"
                : _complete ? records
                : _paused ? $"{records} so far (more as you go)"
                : $"reading records… {records}";
        }
    }

    /// <summary>Asks for at least <paramref name="records"/> records (the pipeline goes on until it has them, or the end).</summary>
    public void Demand(int records)
    {
        lock (_gate)
        {
            if (records > _demand)
            {
                _demand = records;
                Monitor.PulseAll(_gate);
            }
        }
    }

    /// <summary>
    /// Completes once <paramref name="records"/> records are read, or the
    /// stream ended or paused short of them; asks for them first.
    /// </summary>
    public async Task WaitForAsync(int records, CancellationToken cancellationToken)
    {
        Demand(records);
        while (true)
        {
            Task grew;
            lock (_gate)
            {
                if (_records.Count >= records || _complete || (_paused && _records.Count >= _demand))
                {
                    return;
                }

                grew = _grew.Task;
            }

            await grew.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Completes when the pipeline has ended and the runspace is closed (after <see cref="Dispose"/>, or at the end).</summary>
    public Task Closed => _closed.Task;

    /// <summary>The reading: completes when every record has been read (or reading was stopped), faults when it stopped on an error (<see cref="Error"/>).</summary>
    public Task Reading => _reading.Task;

    /// <summary>Stops the pipeline and lets the runspace go.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            Monitor.PulseAll(_gate); // a paused pipeline goes on, and stops
        }

        if (_complete)
        {
            Close();
        }
        else
        {
            _pipeline.BeginStop(null, null); // Finished closes
        }
    }

    private void Close()
    {
        if (Interlocked.Exchange(ref _closing, 1) == 0)
        {
            _pipeline.Dispose();
            _runspace.Dispose();
            _closed.TrySetResult();
        }
    }

    // On the pipeline's thread: each record kept, then a pause once enough are.
    private void Append(PSDataCollection<PSObject> output)
    {
        foreach (var record in output.ReadAll())
        {
            lock (_gate)
            {
                _records.Add(record);
                Grew();
                while (_records.Count >= _demand && !_disposed)
                {
                    _paused = true;
                    Grew();
                    Monitor.Wait(_gate);
                }

                _paused = false;
            }
        }
    }

    // Under the gate: wakes whoever waits for records.
    private void Grew()
    {
        var grew = _grew;
        _grew = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        grew.TrySetResult();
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
            // Closed: Dispose stopped it.
        }
        catch (Exception ex)
        {
            _error ??= ex is RuntimeException runtime ? runtime.ErrorRecord.Exception.Message : ex.Message;
        }
        finally
        {
            _complete = true;
            if (_error is { } error)
            {
                _reading.TrySetException(new InvalidOperationException(error));
            }
            else
            {
                _reading.TrySetResult();
            }

            bool disposed;
            lock (_gate)
            {
                disposed = _disposed;
                Grew();
            }

            if (disposed)
            {
                Close();
            }
        }
    }
#pragma warning restore CA1031
}

/// <summary>How a file's records are shown.</summary>
public enum RecordKind
{
    /// <summary>Objects with members, elements with children: a tree (JSON, XML).</summary>
    Document,

    /// <summary>Rows of the same columns: a grid (CSV, TSV).</summary>
    Table,
}
