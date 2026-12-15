using System.Collections;
using System.Management.Automation;
using VTree.Controls;
using ShojiTty.Controls;

namespace VTree;

/// <summary>
/// The tag set: the value of the global PowerShell variable <c>$Tagged</c>
/// (CLAUDE.md, "Tags are a real PowerShell variable"). The UI's <c>T</c>,
/// <c>U</c>, <c>I</c> and their Ctrl forms edit it; scripts and the prompt
/// edit it too (<c>$Tagged = Get-ChildItem *.log</c>), and the UI follows
/// through <see cref="Changed"/>. <c>$Tagged | Remove-Item</c> pipes the
/// tagged items themselves.
/// </summary>
/// <remarks>
/// <para>
/// Items are keyed by their provider-qualified <c>PSPath</c>, so one set can
/// span drives and providers (files and registry keys together), and a
/// re-read item (a new object for the same path) is still tagged. Paths
/// compare as the platform's providers do (<see cref="LiveTree.PathComparer"/>).
/// Items keep their insertion order.
/// </para>
/// <para>
/// One live object, shared by reference with every runspace that sees it
/// (the user's, the global space, thread jobs), so it is thread-safe:
/// readers enumerate a snapshot. <see cref="Changed"/> is raised on the
/// thread that changed the set; a UI posts it to its own thread.
/// </para>
/// </remarks>
public sealed class TagSet : IReadOnlyList<PSObject>, IList, IPSItemTags
{
    /// <summary>The variable's name: <c>$Tagged</c>.</summary>
    public const string VariableName = "Tagged";

    private const string FileSystemPrefix = @"Microsoft.PowerShell.Core\FileSystem::";

    private readonly Lock _gate = new();
    private OrderedDictionary<string, PSObject> _items = new(LiveTree.PathComparer);

    /// <summary>How many items are tagged.</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _items.Count;
            }
        }
    }

    /// <summary>The <paramref name="index"/>th tagged item, in the order they were tagged.</summary>
    public PSObject this[int index]
    {
        get
        {
            lock (_gate)
            {
                return _items.GetAt(index).Value;
            }
        }
    }

    /// <summary>Raised after the set changed, on the thread that changed it.</summary>
    public event EventHandler? Changed;

    /// <summary>
    /// Makes <c>$Tagged</c> a global variable holding this module's set, and
    /// returns that set (call on the user's pipeline thread). Already
    /// installed: the same set. A <c>$Tagged</c> of the user's with another
    /// value is left alone: the UI gets a set of its own, and
    /// <paramref name="warning"/> says why tags are not in the variable.
    /// </summary>
    public static TagSet Install(SessionState session, out string? warning)
    {
        ArgumentNullException.ThrowIfNull(session);
        warning = null;
        var existing = session.PSVariable.Get("global:" + VariableName);
        if (existing is { Value: TagSet installed } && existing.Attributes.OfType<TaggedTransformation>().Any())
        {
            return installed;
        }

        var set = new TagSet();
        if (existing is { Value: not null })
        {
            warning = $"${VariableName} already holds a {existing.Value.GetType().Name}; it is left alone, so tags stay inside VTree.";
            return set;
        }

        set.ShareWith(session);
        return set;
    }

    /// <summary>
    /// Makes <c>$Tagged</c> in another runspace (an eXecute console) this
    /// same set, by reference: tags made there are the UI's and the user's.
    /// Call on that runspace's pipeline thread.
    /// </summary>
    public void ShareWith(SessionState session)
    {
        ArgumentNullException.ThrowIfNull(session);
        session.InvokeCommand.InvokeScript(
            $"Set-Variable -Name {VariableName} -Scope Global -Value $args[0] -Description 'Tagged items (VTree)'", this);
        session.PSVariable.Get("global:" + VariableName).Attributes.Add(new TaggedTransformation(this));
    }

    /// <summary>
    /// The identity an item is tagged by: its <c>PSPath</c> (every provider
    /// item has one); a <see cref="FileSystemInfo"/> made outside a provider
    /// gets the FileSystem provider's. Null when there is none.
    /// </summary>
    public static string? KeyOf(object? item) => item switch
    {
        PSObject ps when ps.Properties["PSPath"]?.Value is string { Length: > 0 } path => path,
        PSObject ps => ps.BaseObject is PSObject or PSCustomObject ? null : KeyOf(ps.BaseObject),
        FileSystemInfo info => FileSystemPrefix + info.FullName,
        _ => null,
    };

    /// <summary>Whether <paramref name="item"/> (by its path) is tagged.</summary>
    public bool Contains(object? item)
    {
        if (KeyOf(item) is not { } key)
        {
            return false;
        }

        lock (_gate)
        {
            return _items.ContainsKey(key);
        }
    }

    /// <summary>Tags <paramref name="item"/>; an item without a <c>PSPath</c> throws.</summary>
    public void Add(object item) => Change([item], tagged: true);

    /// <summary>Untags <paramref name="item"/>.</summary>
    public void Remove(object item) => Change([item], tagged: false);

    /// <summary>
    /// Untags the items at <paramref name="paths"/> (their <c>PSPath</c>s),
    /// all at once: one <see cref="Changed"/> however many there are. What a
    /// Delete or Prune job calls when it ends, with the items it removed.
    /// </summary>
    public void Untag(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var changed = false;
        lock (_gate)
        {
            foreach (var path in paths)
            {
                changed |= _items.Remove(path);
            }
        }

        if (changed)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Untags everything.</summary>
    public void Clear() => Set([]);

    /// <summary>
    /// Makes <paramref name="items"/> the tagged set (what <c>$Tagged = …</c>
    /// does). All or nothing: an item without a <c>PSPath</c> throws before
    /// anything changes.
    /// </summary>
    public void Set(IEnumerable<object?> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var next = new OrderedDictionary<string, PSObject>(LiveTree.PathComparer);
        foreach (var item in items.Where(i => i is not null))
        {
            next.TryAdd(Key(item!), PSObject.AsPSObject(item!));
        }

        bool changed;
        lock (_gate)
        {
            changed = next.Count != _items.Count || next.Keys.Any(k => !_items.ContainsKey(k));
            _items = next;
        }

        if (changed)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <inheritdoc/>
    public IEnumerator<PSObject> GetEnumerator()
    {
        PSObject[] snapshot;
        lock (_gate)
        {
            snapshot = [.. _items.Values];
        }

        return ((IEnumerable<PSObject>)snapshot).GetEnumerator();
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    // IList is what PowerShell's parameter binder spreads over a collection
    // parameter (dir $Tagged binds -Path one item at a time); any other
    // enumerable is bound as one value, its items joined into one string.
    // Read-only: tags change through the set's own methods and $Tagged.
    bool IList.IsFixedSize => true;

    bool IList.IsReadOnly => true;

    bool ICollection.IsSynchronized => true;

    object ICollection.SyncRoot => this;

    object? IList.this[int index]
    {
        get => this[index];
        set => throw ReadOnly();
    }

    int IList.IndexOf(object? value)
    {
        if (KeyOf(value) is not { } key)
        {
            return -1;
        }

        lock (_gate)
        {
            return _items.IndexOf(key);
        }
    }

    bool IList.Contains(object? value) => Contains(value);

    void ICollection.CopyTo(Array array, int index)
    {
        ArgumentNullException.ThrowIfNull(array);
        PSObject[] snapshot = [.. this];
        snapshot.CopyTo(array, index);
    }

    int IList.Add(object? value) => throw ReadOnly();

    void IList.Clear() => throw ReadOnly();

    void IList.Insert(int index, object? value) => throw ReadOnly();

    void IList.Remove(object? value) => throw ReadOnly();

    void IList.RemoveAt(int index) => throw ReadOnly();

    private static NotSupportedException ReadOnly() =>
        new($"${VariableName} changes by assignment ($Tagged = ...) or the UI, not through IList.");

    /// <summary>"3 tagged": the set's own text, for string contexts.</summary>
    public override string ToString() => $"{Count} tagged";

    bool IPSItemTags.IsTagged(PSItemEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return Contains(entry.Data);
    }

    void IPSItemTags.SetTagged(IEnumerable<PSItemEntry> entries, bool tagged)
    {
        ArgumentNullException.ThrowIfNull(entries);
        Change(entries.Select(e => e.Data).Where(d => KeyOf(d) is not null)!, tagged);
    }

    private static string Key(object item) =>
        KeyOf(item) ?? throw new ArgumentException(
            $"Only provider items can be tagged: a {PSObject.AsPSObject(item).BaseObject.GetType().Name} has no PSPath. Use Get-Item or Get-ChildItem.",
            nameof(item));

    private void Change(IEnumerable<object> items, bool tagged)
    {
        var keyed = items.Select(i => (Key: Key(i), Item: PSObject.AsPSObject(i))).ToList();
        var changed = false;
        lock (_gate)
        {
            foreach (var (key, item) in keyed)
            {
                changed |= tagged ? _items.TryAdd(key, item) : _items.Remove(key);
            }
        }

        if (changed)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}

/// <summary>
/// Keeps <c>$Tagged</c> one live <see cref="TagSet"/>: whatever is assigned
/// (<c>$Tagged = Get-ChildItem *.log</c>, <c>$Tagged += Get-Item x</c>,
/// <c>$Tagged = $null</c>, paths as strings) becomes the set's contents, and
/// the variable keeps the same object, which the UI holds too.
/// </summary>
public sealed class TaggedTransformation : ArgumentTransformationAttribute
{
    /// <summary>A transformation into <paramref name="set"/>.</summary>
    public TaggedTransformation(TagSet set) => Set = set ?? throw new ArgumentNullException(nameof(set));

    /// <summary>The live set every assignment fills.</summary>
    public TagSet Set { get; }

    /// <inheritdoc/>
    public override object Transform(EngineIntrinsics engineIntrinsics, object inputData)
    {
        ArgumentNullException.ThrowIfNull(engineIntrinsics);
        var input = inputData is PSObject ps ? ps.BaseObject : inputData;
        if (ReferenceEquals(input, Set))
        {
            return Set;
        }

        try
        {
            var items = new List<object?>();
            var values = input is null ? [] : LanguagePrimitives.GetEnumerable(input)?.Cast<object?>() ?? [input];
            foreach (var value in values)
            {
                if ((value is PSObject p ? p.BaseObject : value) is string path)
                {
                    items.AddRange(engineIntrinsics.InvokeProvider.Item.Get(path)); // a path, as Get-Item takes it
                }
                else
                {
                    items.Add(value);
                }
            }

            Set.Set(items);
        }
        catch (Exception ex) when (ex is ArgumentException or RuntimeException)
        {
            throw new ArgumentTransformationMetadataException($"${TagSet.VariableName} was not changed: {ex.Message}", ex);
        }

        return Set;
    }
}
