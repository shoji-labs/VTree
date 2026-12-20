using System.Globalization;
using System.Management.Automation;
using System.Numerics;
using System.Text.Json;

namespace VTree;

/// <summary>
/// <c>Convert-FromJson</c>: <c>ConvertFrom-Json</c>'s objects, written as the
/// JSON arrives. <c>ConvertFrom-Json</c> waits for all of its input (measured:
/// 3.3 s before the first object of a 33 MB array); this writes each element
/// of a top-level array, and each value of JSON Lines, as soon as it is
/// complete, keeping only that value in memory.
/// </summary>
/// <remarks>
/// The objects are <c>ConvertFrom-Json</c>'s: <c>PSCustomObject</c>s (or
/// ordered hashtables with <c>-AsHashtable</c>), <c>Int64</c>, <c>BigInteger</c>
/// or <c>Double</c> numbers, ISO 8601 date-times as <c>DateTime</c>, arrays as
/// <c>object[]</c>. Comments are allowed.
/// </remarks>
/// <example>
/// <code>Convert-FromJson -Path big.json | Select-Object -First 10</code>
/// <code>Get-Content log.jsonl -ReadCount 1000 | Convert-FromJson | Where-Object level -eq error</code>
/// </example>
[Cmdlet(VerbsData.Convert, "FromJson", DefaultParameterSetName = "Text", HelpUri = "https://shoji-labs.github.io/docs/vtree/convert-fromjson")]
[OutputType(typeof(PSObject))]
public sealed class ConvertFromJsonCommand : TextStreamCommand
{
    private JsonValueReader? _reader;

    /// <summary>Objects become ordered hashtables (keys may then differ only in case).</summary>
    [Parameter]
    public SwitchParameter AsHashtable { get; set; }

    /// <summary>A top-level array is written as one array, not element by element (no streaming then).</summary>
    [Parameter]
    public SwitchParameter NoEnumerate { get; set; }

    /// <inheritdoc/>
    protected override void BeginDocument() => _reader = new JsonValueReader(enumerate: !NoEnumerate);

    /// <inheritdoc/>
    protected override void Feed(IReadOnlyList<string> lines)
    {
        foreach (var line in lines)
        {
            _reader!.Write(line);
            _reader.Write("\n"); // lines lost their breaks; JSON never needs them inside a token
        }

        _reader!.Read(final: false, Write);
    }

    /// <inheritdoc/>
    protected override void EndDocument() => _reader!.Read(final: true, Write);

    /// <inheritdoc/>
    protected override ErrorRecord? ParseError(Exception failure, object? target) => failure switch
    {
        JsonException json => new ErrorRecord(
            new FormatException($"Conversion from JSON failed: {json.Message}", json), "JsonParseFailed", ErrorCategory.ParserError, target),
        InvalidDataException duplicate => new ErrorRecord(duplicate, "JsonDuplicateKey", ErrorCategory.InvalidData, target),
        _ => null,
    };

    private void Write(ReadOnlyMemory<byte> json)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            MaxDepth = JsonValueReader.MaxDepth,
        });
        WriteObject(Convert(document.RootElement, AsHashtable), enumerateCollection: false);
    }

    /// <summary>A JSON value as <c>ConvertFrom-Json</c> gives it.</summary>
    internal static object? Convert(JsonElement value, bool asHashtable) => value.ValueKind switch
    {
        JsonValueKind.Object when asHashtable => Hashtable(value),
        JsonValueKind.Object => CustomObject(value),
        JsonValueKind.Array => value.EnumerateArray().Select(e => Convert(e, asHashtable)).ToArray(),
        JsonValueKind.String => String(value),
        JsonValueKind.Number => Number(value),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => null,
    };

    private static OrderedHashtable Hashtable(JsonElement value)
    {
        var table = new OrderedHashtable();
        foreach (var property in value.EnumerateObject())
        {
            table[property.Name] = Convert(property.Value, asHashtable: true); // a repeated key: the last wins
        }

        return table;
    }

    private static PSObject CustomObject(JsonElement value)
    {
        var result = new PSObject();
        foreach (var property in value.EnumerateObject())
        {
            var converted = Convert(property.Value, asHashtable: false);
            if (result.Properties[property.Name] is { } existing)
            {
                if (!string.Equals(existing.Name, property.Name, StringComparison.Ordinal))
                {
                    throw new InvalidDataException(
                        $"The JSON has keys that differ only in case ('{existing.Name}', '{property.Name}'); use -AsHashtable.");
                }

                existing.Value = converted; // the same key again: the last wins, as in ConvertFrom-Json
                continue;
            }

            result.Properties.Add(new PSNoteProperty(property.Name, converted));
        }

        return result;
    }

    // ConvertFrom-Json makes a date-time of an ISO 8601 string with a time ("2026-10-24T10:00:00Z"), not of a date alone.
    private static object? String(JsonElement value) =>
        value.GetString() is { Length: >= 16 } text && text[10] is 'T' or 't' && value.TryGetDateTime(out var date)
            ? date
            : value.GetString();

    private static object Number(JsonElement value)
    {
        if (value.TryGetInt64(out var integer))
        {
            return integer;
        }

        var text = value.GetRawText();
        return text.AsSpan().IndexOfAny(".eE") < 0
            ? BigInteger.Parse(text, CultureInfo.InvariantCulture)
            : value.GetDouble();
    }
}
