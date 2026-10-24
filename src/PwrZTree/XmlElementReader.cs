using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using System.Xml;

namespace PwrZTree;

/// <summary>
/// Reads the elements of an XML document, given in pieces, as soon as each
/// is complete (<see cref="XmlReader"/>: only the element being read is in
/// memory). <see cref="XmlReader"/> pulls its text, and the text is pushed
/// here, so it runs on a thread of its own as a coroutine: it runs only while
/// the caller waits in <see cref="Write"/> or <see cref="Complete"/>, so the
/// elements it hands over are never touched by two threads at once.
/// </summary>
internal sealed class XmlElementReader : IDisposable
{
    private const int Batch = 256;
    private static readonly object Hungry = new(); // it read everything given and wants more
    private static readonly object Done = new();

    private readonly BlockingCollection<object> _out = [];
    private readonly SemaphoreSlim _resume = new(0);
    private readonly Feed _feed;
    private readonly string? _element;
    private List<XmlElement> _batch = [];  // read, not handed over yet (parser's thread)

    /// <param name="element">
    /// The name of the elements to give, wherever they are; null: the
    /// children of the document element (the records of most files).
    /// </param>
    public XmlElementReader(string? element)
    {
        _element = element;
        _feed = new Feed(this);
        _ = Task.Factory.StartNew(Parse, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        Pump(_ => { }, until: Hungry); // it starts by asking for text
    }

    /// <summary>Gives it more text; each element it completes goes to <paramref name="element"/>.</summary>
    public void Write(string text, Action<XmlElement> element)
    {
        _feed.Add(text);
        Pump(element, until: Hungry);
    }

    /// <summary>No more text: the rest of the elements, or the error of an incomplete document.</summary>
    public void Complete(Action<XmlElement> element)
    {
        _feed.Complete();
        Pump(element, until: Done);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _feed.Complete(); // a parse still waiting for text ends
        _resume.Release();
    }

    private void Pump(Action<XmlElement> element, object until)
    {
        foreach (var item in _out.GetConsumingEnumerable())
        {
            switch (item)
            {
                case List<XmlElement> batch:
                    try
                    {
                        batch.ForEach(element);
                    }
                    finally
                    {
                        _resume.Release();
                    }

                    break;
                case ExceptionDispatchInfo error:
                    error.Throw();
                    break;
                default:
                    if (item == until || item == Done)
                    {
                        return;
                    }

                    break;
            }
        }
    }

    private void Parse()
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Ignore, // no DTD, no external entities
            XmlResolver = null,
            IgnoreWhitespace = true, // as [xml] loads it
        };
        try
        {
            using var reader = XmlReader.Create(_feed, settings);
            var document = new XmlDocument();
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.Element && (_element is null ? reader.Depth == 1 : reader.Name == _element || reader.LocalName == _element))
                {
                    // A subtree ends at the element's end tag (the reader is left there):
                    // ReadNode on the reader itself would read on to the next node,
                    // holding this element until more text came.
                    XmlElement read;
                    using (var subtree = reader.ReadSubtree())
                    {
                        subtree.Read();
                        read = (XmlElement)document.ReadNode(subtree)!;
                    }

                    _batch.Add(read); // only now: reading may have handed the batch over
                    if (_batch.Count == Batch)
                    {
                        HandOver();
                    }
                }
            }

            HandOver();
            _out.Add(Done);
        }
        catch (Exception ex)
        {
            _out.Add(ExceptionDispatchInfo.Capture(ex));
        }
        finally
        {
            _out.CompleteAdding();
        }
    }

    // Gives the caller what is read so far and waits until it is done with it.
    private void HandOver()
    {
        if (_batch.Count > 0)
        {
            _out.Add(_batch);
            _batch = [];
            _resume.Wait();
        }
    }

    /// <summary>The text the reader pulls: blocks (asking for more) when it has read all that was given.</summary>
    private sealed class Feed(XmlElementReader owner) : TextReader
    {
        private readonly ConcurrentQueue<string> _chunks = new();
        private readonly SemaphoreSlim _given = new(0);
        private string _current = "";
        private int _at;
        private volatile bool _complete;

        public void Add(string text)
        {
            _chunks.Enqueue(text);
            _given.Release();
        }

        public void Complete()
        {
            _complete = true;
            _given.Release();
        }

        public override int Read(char[] buffer, int index, int count) => Read(buffer.AsSpan(index, count));

        public override int Read(Span<char> buffer)
        {
            while (_at == _current.Length)
            {
                if (_chunks.TryDequeue(out var next))
                {
                    (_current, _at) = (next, 0);
                    continue;
                }

                if (_complete)
                {
                    return 0;
                }

                owner.HandOver(); // what this text completed, before asking for more
                owner._out.Add(Hungry);
                _given.Wait();
            }

            var n = Math.Min(buffer.Length, _current.Length - _at);
            _current.AsSpan(_at, n).CopyTo(buffer);
            _at += n;
            return n;
        }

        public override int Read()
        {
            Span<char> one = stackalloc char[1];
            return Read(one) == 1 ? one[0] : -1;
        }

        public override int Peek() => _at < _current.Length ? _current[_at] : -1;
    }
}
