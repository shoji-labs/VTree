using System.Management.Automation;
using System.Xml;

namespace VTree;

/// <summary>
/// <c>Convert-FromXml</c>: the records of an XML document, written as the XML
/// arrives. pwsh has no <c>ConvertFrom-Xml</c>, and <c>[xml]</c> and
/// <c>Select-Xml</c> load the whole document (measured: 1.7 s and 778 MB for
/// the first item of a 99 MB file); this writes each element as soon as its
/// end tag is read, keeping only that element in memory.
/// </summary>
/// <remarks>
/// The elements are <see cref="XmlElement"/>s, as <c>[xml]</c> gives them, so
/// <c>$_.name</c> and <c>$_.id</c> read child elements and attributes. By
/// default they are the children of the document element; <c>-Element</c>
/// picks elements by name at any depth. DTDs are ignored (no external
/// entities).
/// </remarks>
/// <example>
/// <code>Convert-FromXml -Path big.xml | Select-Object -First 10</code>
/// <code>Get-Content feed.xml -ReadCount 1000 | Convert-FromXml -Element item | ForEach-Object title</code>
/// </example>
[Cmdlet(VerbsData.Convert, "FromXml", DefaultParameterSetName = "Text", HelpUri = "https://shoji-labs.github.io/docs/vtree/convert-fromxml")]
[OutputType(typeof(XmlElement))]
public sealed class ConvertFromXmlCommand : TextStreamCommand, IDisposable
{
    private XmlElementReader? _reader;

    /// <summary>The name of the elements to write, wherever they are (default: the document element's children).</summary>
    [Parameter]
    [ValidateNotNullOrEmpty]
    public string? Element { get; set; }

    /// <inheritdoc/>
    public void Dispose() => _reader?.Dispose();

    /// <inheritdoc/>
    protected override void BeginDocument()
    {
        _reader?.Dispose();
        _reader = new XmlElementReader(Element);
    }

    /// <inheritdoc/>
    protected override void Feed(IReadOnlyList<string> lines) =>
        _reader!.Write(string.Join('\n', lines) + "\n", e => WriteObject(e));

    /// <inheritdoc/>
    protected override void EndDocument() => _reader!.Complete(e => WriteObject(e));

    /// <inheritdoc/>
    protected override ErrorRecord? ParseError(Exception failure, object? target) => failure is XmlException xml
        ? new ErrorRecord(new FormatException($"Conversion from XML failed: {xml.Message}", xml), "XmlParseFailed", ErrorCategory.ParserError, target)
        : null;
}
