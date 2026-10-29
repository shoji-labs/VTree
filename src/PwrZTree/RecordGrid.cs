using System.Management.Automation;
using PwrZTree.Controls;
using ShojiTty.Controls;

namespace PwrZTree;

/// <summary>
/// A table's records (<c>Import-Csv</c>'s objects) as the viewer's grid
/// shows them: the first record's properties are the columns.
/// </summary>
public sealed class RecordGrid(RecordReader records) : IGridSource, IDisposable
{
    private List<string> _columns = [];

    /// <summary>The records shown.</summary>
    public RecordReader Records { get; } = records ?? throw new ArgumentNullException(nameof(records));

    /// <inheritdoc/>
    public IReadOnlyList<string> Columns
    {
        get
        {
            if (_columns.Count == 0 && Records.Count > 0)
            {
                _columns = Records[0].Properties.Select(p => p.Name).ToList();
            }

            return _columns;
        }
    }

    /// <inheritdoc/>
    public int Count => Records.Count;

    /// <inheritdoc/>
    public bool IsComplete => Records.IsComplete;

    /// <inheritdoc/>
    public Task Reading => Records.Reading;

    /// <inheritdoc/>
    public string? Status => Records.Status;

    /// <inheritdoc/>
    public string Cell(int row, int column)
    {
        var columns = Columns;
        if (row < 0 || row >= Records.Count || column < 0 || column >= columns.Count)
        {
            return string.Empty;
        }

        return Records[row].Properties[columns[column]]?.Value is { } value
            ? LanguagePrimitives.ConvertTo<string>(value) ?? string.Empty
            : string.Empty;
    }

    /// <inheritdoc/>
    public void Demand(int rows) => Records.Demand(rows);

    /// <inheritdoc/>
    public void Dispose() => Records.Dispose();
}
