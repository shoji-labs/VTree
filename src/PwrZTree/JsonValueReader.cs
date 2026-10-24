using System.Text;
using System.Text.Json;

namespace PwrZTree;

/// <summary>
/// Splits JSON text, given in pieces, into its values as soon as each is
/// complete: the elements of a top-level array (unless told not to
/// enumerate), or each top-level value of a sequence (JSON Lines,
/// concatenated documents). Only the value being read is kept in memory, so
/// a huge array streams; one huge object is still read whole.
/// </summary>
internal sealed class JsonValueReader
{
    /// <summary>As deep as <c>ConvertFrom-Json</c> goes by default.</summary>
    public const int MaxDepth = 1024;

    private static readonly JsonReaderOptions Options = new()
    {
        AllowMultipleValues = true,
        CommentHandling = JsonCommentHandling.Skip,
        MaxDepth = MaxDepth,
    };

    private readonly bool _enumerate;
    private byte[] _buffer = new byte[64 * 1024];
    private int _length;      // bytes in the buffer
    private int _scan;        // where the reader goes on from
    private int _start = -1;  // where the value being read starts, if any
    private bool _inArray;    // inside a top-level array being enumerated
    private JsonReaderState _state = new(Options);

    /// <param name="enumerate">Whether a top-level array gives its elements (true) or itself.</param>
    public JsonValueReader(bool enumerate) => _enumerate = enumerate;

    /// <summary>Appends text.</summary>
    public void Write(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        Reserve(Encoding.UTF8.GetMaxByteCount(text.Length));
        _length += Encoding.UTF8.GetBytes(text, _buffer.AsSpan(_length));
    }

    private void Reserve(int more)
    {
        if (_length + more > _buffer.Length)
        {
            Array.Resize(ref _buffer, Math.Max(_length + more, _buffer.Length * 2));
        }
    }

    /// <summary>
    /// Gives each value completed so far to <paramref name="value"/> (its
    /// UTF-8 text, valid only during the call). <paramref name="final"/>: no
    /// more text comes, so an incomplete value throws.
    /// </summary>
    public void Read(bool final, Action<ReadOnlyMemory<byte>> value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (final && _start < 0 && !_inArray && IsBlank(_buffer.AsSpan(_scan, _length - _scan)))
        {
            return; // nothing (more) in the input
        }

        var reader = new Utf8JsonReader(_buffer.AsSpan(_scan, _length - _scan), final, _state);
        while (reader.Read())
        {
            var depth = reader.CurrentDepth;
            var token = reader.TokenType;
            if (depth == 0 && token == JsonTokenType.StartArray && _enumerate && !_inArray)
            {
                _inArray = true;
                continue;
            }

            if (depth == 0 && token == JsonTokenType.EndArray && _inArray)
            {
                _inArray = false;
                continue;
            }

            if (depth != (_inArray ? 1 : 0))
            {
                continue;
            }

            var end = _scan + (int)reader.BytesConsumed;
            switch (token)
            {
                case JsonTokenType.StartObject or JsonTokenType.StartArray:
                    _start = _scan + (int)reader.TokenStartIndex;
                    break;
                case JsonTokenType.EndObject or JsonTokenType.EndArray:
                    value(_buffer.AsMemory(_start, end - _start));
                    _start = -1;
                    break;
                default: // a string, number, true, false or null on its own
                    var at = _scan + (int)reader.TokenStartIndex;
                    value(_buffer.AsMemory(at, end - at));
                    break;
            }
        }

        _scan += (int)reader.BytesConsumed;
        _state = reader.CurrentState;

        // Keep only what is still needed: the value being read, or what the reader has not taken yet.
        var keep = _start >= 0 ? _start : _scan;
        Buffer.BlockCopy(_buffer, keep, _buffer, 0, _length - keep);
        _length -= keep;
        _scan -= keep;
        if (_start >= 0)
        {
            _start -= keep;
        }
    }

    private static bool IsBlank(ReadOnlySpan<byte> text)
    {
        foreach (var b in text)
        {
            if (b is not ((byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n'))
            {
                return false;
            }
        }

        return true;
    }
}
