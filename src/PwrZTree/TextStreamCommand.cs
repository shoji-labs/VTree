using System.Collections;
using System.Management.Automation;
using System.Management.Automation.Provider;

namespace PwrZTree;

/// <summary>
/// A cmdlet that parses a document as it arrives, from the pipeline
/// (<c>Get-Content x -ReadCount 1000 | …</c>: all the input is one document)
/// or from <c>-Path</c> / <c>-LiteralPath</c> (each file its own document).
/// Whatever is complete is written at once, so the first objects come out
/// before the rest of the input has been read.
/// </summary>
/// <remarks>
/// Files are read through their provider's content reader, as
/// <c>Get-Content</c> reads them: 1000 lines at a time, with its encoding
/// detection. Lines, not bytes: <c>-AsByteStream</c> boxes every byte (6.4 s
/// per 100 MB, against 0.19 s by lines). A file that is one long line
/// (minified JSON) is therefore held whole.
/// </remarks>
public abstract class TextStreamCommand : PSCmdlet
{
    private const int ChunkLines = 1000;

    private bool _started;

    /// <summary>The text, as lines or chunks (a <c>-ReadCount</c> batch binds as one array).</summary>
    [Parameter(Mandatory = true, Position = 0, ValueFromPipeline = true, ParameterSetName = "Text")]
    [AllowEmptyString]
    [AllowEmptyCollection]
    public string[]? InputObject { get; set; }

    /// <summary>Files to read, with wildcards, on any provider that has content.</summary>
    [Parameter(Mandatory = true, ParameterSetName = "Path")]
    [SupportsWildcards]
    public string[]? Path { get; set; }

    /// <summary>Files to read, exactly as typed.</summary>
    [Parameter(Mandatory = true, ParameterSetName = "LiteralPath", ValueFromPipelineByPropertyName = true)]
    [Alias("PSPath", "LP")]
    public string[]? LiteralPath { get; set; }

    /// <summary>Starts a document.</summary>
    protected abstract void BeginDocument();

    /// <summary>Parses more of the document, writing what it completes.</summary>
    protected abstract void Feed(IReadOnlyList<string> lines);

    /// <summary>Ends the document: writes the rest, or fails if it is incomplete.</summary>
    protected abstract void EndDocument();

    /// <summary>The error to report for <paramref name="failure"/> if the parser raised it, else null.</summary>
    protected abstract ErrorRecord? ParseError(Exception failure, object? target);

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        if (ParameterSetName == "Text")
        {
            if (!_started)
            {
                BeginDocument();
                _started = true;
            }

            Parse(() => Feed(InputObject!), "the input");
            return;
        }

        var literal = ParameterSetName == "LiteralPath";
        foreach (var path in (literal ? LiteralPath : Path)!)
        {
            foreach (var file in Resolve(path, literal))
            {
                if (Parse(() => ReadLines(file), file))
                {
                    Parse(() => { EndDocument(); return true; }, file);
                }
            }
        }
    }

    /// <inheritdoc/>
    protected override void EndProcessing()
    {
        if (_started)
        {
            Parse(() => { EndDocument(); return true; }, "the input");
        }
    }

    private List<string> Resolve(string path, bool literal)
    {
        if (literal)
        {
            return [path];
        }

        try
        {
            return [.. SessionState.Path.GetResolvedPSPathFromPSPath(path).Select(p => p.Path)];
        }
        catch (RuntimeException ex)
        {
            WriteError(new ErrorRecord(ex, "PathNotFound", ErrorCategory.ObjectNotFound, path));
            return [];
        }
    }

    private bool ReadLines(string path)
    {
        BeginDocument();
        foreach (var reader in InvokeProvider.Content.GetReader([path], force: false, literalPath: true))
        {
            try
            {
                while (reader.Read(ChunkLines) is { Count: > 0 } chunk)
                {
                    Feed(Lines(chunk));
                }
            }
            finally
            {
                reader.Close();
            }
        }

        return true;
    }

    // A content reader gives back lines (strings), or whatever its provider holds.
    private static string[] Lines(IList chunk)
    {
        var lines = new string[chunk.Count];
        for (var i = 0; i < chunk.Count; i++)
        {
            lines[i] = chunk[i] is PSObject ps ? ps.BaseObject.ToString() ?? "" : chunk[i]?.ToString() ?? "";
        }

        return lines;
    }

    private bool Parse(Action parse, string target) => Parse(() => { parse(); return true; }, target);

    // Pipeline input fails the command, as ConvertFrom-Json does; a file fails
    // alone, and the next one is still read. Only the parser's own failures
    // and read errors are reported here: what a downstream command throws
    // goes on as it is.
    private bool Parse(Func<bool> parse, string target)
    {
        ErrorRecord? error = null;
        try
        {
            return parse();
        }
        catch (Exception ex) when ((error = Reported(ex, target)) is not null)
        {
            if (ParameterSetName == "Text")
            {
                ThrowTerminatingError(error);
            }

            WriteError(error);
            return false;
        }
    }

    // An exception and what it wraps: inner exceptions, and the exception of
    // the ErrorRecord PowerShell wraps a failure in.
    private static IEnumerable<Exception> Causes(Exception failure)
    {
        var seen = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
        var next = new Stack<Exception>([failure]);
        while (next.TryPop(out var e))
        {
            if (!seen.Add(e))
            {
                continue;
            }

            yield return e;
            if (e.InnerException is { } inner)
            {
                next.Push(inner);
            }

            if ((e as IContainsErrorRecord)?.ErrorRecord?.Exception is { } recorded)
            {
                next.Push(recorded);
            }
        }
    }

    // The parser's error, wherever it is wrapped, or a read error.
    private ErrorRecord? Reported(Exception failure, string target)
    {
        foreach (var cause in Causes(failure))
        {
            if (ParseError(cause, target) is { } record)
            {
                return record;
            }
        }

        return failure switch
        {
            ActionPreferenceStopException stop => stop.ErrorRecord,
            ItemNotFoundException or ProviderInvocationException or PSNotSupportedException or UnauthorizedAccessException or IOException =>
                new ErrorRecord(failure, "ContentReadFailed", ErrorCategory.ReadError, target),
            _ => null,
        };
    }
}
