using System.Globalization;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using System.Text;
using PwrZTree.Terminal;
using PwrZTree.Widgets;
using PSPowerShell = System.Management.Automation.PowerShell;

namespace PwrZTree;

/// <summary>
/// A file's records as PowerShell shows them, for the viewer (CLAUDE.md,
/// "The viewer"): <c>Convert-FromJson</c>, <c>Convert-FromXml</c> or
/// <c>Import-Csv</c> streamed through <c>Out-String -Stream</c>, PowerShell's
/// own formatting (a table for a few properties, a list for more), as text
/// that grows while the viewer pages through it.
/// </summary>
/// <remarks>
/// The pipeline runs in a runspace of its own (not the global space, which it
/// would hold for as long as the file lasts) and pauses once it is
/// <see cref="Ahead"/> bytes past what the viewer has read: a file of any size
/// is read only as far as it is looked at.
/// </remarks>
public sealed class RecordSpool : IGrowingByteSource, IDisposable
{
    /// <summary>How far the text runs ahead of what has been read before the pipeline pauses.</summary>
    public const int Ahead = 4 * 1024 * 1024;

    private const int BlockSize = 64 * 1024;

    // The reader per kind; $Count counts the records on their way to the formatter.
    private static readonly Dictionary<string, string> Readers = new(StringComparer.OrdinalIgnoreCase)
    {
        [".json"] = "Convert-FromJson -LiteralPath $Path",
        [".jsonl"] = "Convert-FromJson -LiteralPath $Path",
        [".ndjson"] = "Convert-FromJson -LiteralPath $Path",
        [".geojson"] = "Convert-FromJson -LiteralPath $Path",
        [".xml"] = "Convert-FromXml -LiteralPath $Path",
        [".csv"] = "Import-Csv -LiteralPath $Path",
        [".tsv"] = "Import-Csv -LiteralPath $Path -Delimiter \"`t\"",
    };

    private readonly object _gate = new();
    private readonly List<byte[]> _blocks = [];
    private readonly Runspace _runspace;
    private readonly PSPowerShell _pipeline;
    private readonly Counter _records = new();
    private long _length;
    private long _demand = Ahead;
    private volatile bool _complete;
    private volatile bool _paused;
    private string? _error;
    private bool _disposed;

    private RecordSpool(string reader, string path, int width)
    {
        var state = InitialSessionState.CreateDefault2();
        state.Commands.Add(new SessionStateCmdletEntry("Convert-FromJson", typeof(ConvertFromJsonCommand), null));
        state.Commands.Add(new SessionStateCmdletEntry("Convert-FromXml", typeof(ConvertFromXmlCommand), null));
        _runspace = RunspaceFactory.CreateRunspace(state);
        _runspace.Open();
        _pipeline = PSPowerShell.Create();
        _pipeline.Runspace = _runspace;
        _pipeline.AddScript($"param($Path, $Width, $Count) {reader} | ForEach-Object {{ $Count.Add(); $_ }} | Out-String -Stream -Width $Width")
            .AddArgument(path).AddArgument(width).AddArgument(_records);
        var output = new PSDataCollection<PSObject>();
        output.DataAdded += (s, e) => Append(output);
        _pipeline.Streams.Error.DataAdded += (s, e) => _error ??= _pipeline.Streams.Error[e.Index].Exception.Message;
        _pipeline.BeginInvoke<PSObject, PSObject>(null, output, null, Finished, null);
    }

    /// <summary>The records of <paramref name="file"/>, or null when its kind has no reader (by extension).</summary>
    public static RecordSpool? For(FileInfo file, int width)
    {
        ArgumentNullException.ThrowIfNull(file);
        return Readers.TryGetValue(file.Extension, out var reader) ? new RecordSpool(reader, file.FullName, Math.Max(40, width)) : null;
    }

    /// <summary>Whether <paramref name="file"/> has records to show.</summary>
    public static bool HasRecords(FileInfo file) => Readers.ContainsKey(file?.Extension ?? string.Empty);

    /// <inheritdoc/>
    public long Length
    {
        get
        {
            lock (_gate)
            {
                return _length;
            }
        }
    }

    /// <inheritdoc/>
    public bool IsComplete => _complete;

    /// <summary>Records read so far.</summary>
    public long Records => _records.Value;

    /// <inheritdoc/>
    public string? Status
    {
        get
        {
            var records = _records.Value.ToString("N0", CultureInfo.CurrentCulture);
            return _error is { } error ? $"{records} records, then: {error}"
                : _complete ? $"{records} records"
                : _paused ? $"{records} records so far (more as you go)"
                : $"reading records… {records}";
        }
    }

    /// <inheritdoc/>
    public ValueTask<int> ReadAsync(long offset, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            // Reading near the end asks for more.
            if (offset + buffer.Length + Ahead > _demand)
            {
                _demand = offset + buffer.Length + Ahead;
                Monitor.PulseAll(_gate);
            }

            var done = 0;
            while (done < buffer.Length && offset + done < _length)
            {
                var at = offset + done;
                var block = _blocks[(int)(at / BlockSize)];
                var within = (int)(at % BlockSize);
                var n = (int)Math.Min(Math.Min(buffer.Length - done, BlockSize - within), _length - at);
                block.AsSpan(within, n).CopyTo(buffer.Span[done..]);
                done += n;
            }

            return ValueTask.FromResult(done);
        }
    }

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

    /// <summary>Completes when the pipeline has ended and the runspace is closed (after <see cref="Dispose"/>, or at the end).</summary>
    public Task Closed => _closed.Task;

    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _closing;

    private void Close()
    {
        if (Interlocked.Exchange(ref _closing, 1) == 0)
        {
            _pipeline.Dispose();
            _runspace.Dispose();
            _closed.TrySetResult();
        }
    }

    // On the pipeline's thread: each line formatted, then a pause while far enough ahead.
    private void Append(PSDataCollection<PSObject> output)
    {
        foreach (var line in output.ReadAll())
        {
            // Plain: $PSStyle is one for the process, and an eXecute command
            // sets its OutputRendering to Ansi while it runs, so lines
            // formatted meanwhile came with colours.
            var text = ForeignText.WithoutEscapes(line?.BaseObject as string ?? line?.ToString() ?? string.Empty);
            var bytes = Encoding.UTF8.GetBytes(text + "\n");
            lock (_gate)
            {
                Write(bytes);
                while (_length > _demand && !_disposed)
                {
                    _paused = true;
                    Monitor.Wait(_gate);
                }

                _paused = false;
            }
        }
    }

    private void Write(ReadOnlySpan<byte> bytes)
    {
        while (!bytes.IsEmpty)
        {
            var within = (int)(_length % BlockSize);
            if (within == 0 && _length / BlockSize == _blocks.Count)
            {
                _blocks.Add(new byte[BlockSize]);
            }

            var n = Math.Min(bytes.Length, BlockSize - within);
            bytes[..n].CopyTo(_blocks[(int)(_length / BlockSize)].AsSpan(within));
            _length += n;
            bytes = bytes[n..];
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
            // Closed: Dispose stopped it.
        }
        catch (Exception ex)
        {
            _error ??= ex is RuntimeException runtime ? runtime.ErrorRecord.Exception.Message : ex.Message;
        }
        finally
        {
            _complete = true;
            bool disposed;
            lock (_gate)
            {
                disposed = _disposed;
            }

            if (disposed)
            {
                Close();
            }
        }
    }
#pragma warning restore CA1031

    /// <summary>Counts records from the pipeline (<c>$Count.Add()</c>).</summary>
    public sealed class Counter
    {
        private long _value;

        /// <summary>The count.</summary>
        public long Value => Interlocked.Read(ref _value);

        /// <summary>One more.</summary>
        public void Add() => Interlocked.Increment(ref _value);
    }
}
