using System.Collections;
using System.Collections.Concurrent;
using System.Management.Automation;
using System.Management.Automation.Provider;

namespace VTree.Tests;

/// <summary>An item of a <see cref="ByteDriveProvider"/> drive, with what the file window and a copy read of it.</summary>
public sealed record ByteDriveItem(string Name, long Length, DateTime LastWriteTime);

/// <summary>
/// A drive that is not the file system and reads its items' content as
/// bytes, as an archive's does (PwrArchive): folders and members kept in
/// memory, shared by every runspace of the process so a thread job sees what
/// the test put there. Nothing can be written to it.
/// </summary>
[CmdletProvider(ProviderName, ProviderCapabilities.None)]
public sealed class ByteDriveProvider : NavigationCmdletProvider, IContentCmdletProvider
{
    public const string ProviderName = "VTreeTestBytes";

    private const char Separator = '\\';

    // A member's bytes by its path from the drive's root; a folder has none.
    private static readonly ConcurrentDictionary<string, byte[]?> Items = new(StringComparer.OrdinalIgnoreCase);

    private static readonly ConcurrentDictionary<string, DateTime> Written = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Puts a folder at <paramref name="path"/> (a drive's root is one).</summary>
    public static void AddFolder(string path) => Items[Key(path)] = null;

    /// <summary>Puts a member at <paramref name="path"/>, last written at <paramref name="written"/>.</summary>
    public static void AddMember(string path, byte[] bytes, DateTime written)
    {
        Items[Key(path)] = bytes;
        Written[Key(path)] = written;
    }

    private static string Key(string path) => path.Replace('/', Separator).Trim(Separator);

    protected override bool IsValidPath(string path) => true;

    protected override bool ItemExists(string path) => Items.ContainsKey(Key(path));

    protected override bool IsItemContainer(string path) => Items.TryGetValue(Key(path), out var bytes) && bytes is null;

    protected override void GetItem(string path) => WriteItem(Key(path));

    protected override bool HasChildItems(string path) => ChildrenOf(Key(path)).Any();

    protected override void GetChildItems(string path, bool recurse)
    {
        foreach (var child in ChildrenOf(Key(path)))
        {
            WriteItem(child);
            if (recurse && Items[child] is null)
            {
                GetChildItems(child, recurse);
            }
        }
    }

    protected override void GetChildNames(string path, ReturnContainers returnContainers)
    {
        foreach (var child in ChildrenOf(Key(path)))
        {
            WriteItemObject(NameOf(child), child, Items[child] is null);
        }
    }

    private static IEnumerable<string> ChildrenOf(string folder) =>
        Items.Keys.Where(key => key.Length > folder.Length && IsDirectlyIn(key, folder)).Order(StringComparer.OrdinalIgnoreCase);

    private static bool IsDirectlyIn(string key, string folder) =>
        key.StartsWith(folder + Separator, StringComparison.OrdinalIgnoreCase) && key.IndexOf(Separator, folder.Length + 1) < 0;

    private static string NameOf(string key) => key[(key.LastIndexOf(Separator) + 1)..];

    private void WriteItem(string key)
    {
        var bytes = Items[key];
        var item = new ByteDriveItem(NameOf(key), bytes?.LongLength ?? 0, Written.GetValueOrDefault(key));
        WriteItemObject(item, key, bytes is null);
    }

    public IContentReader GetContentReader(string path) =>
        new WholeMember(Items[Key(path)] ?? [], ((ContentParameters)DynamicParameters).AsByteStream);

    public object GetContentReaderDynamicParameters(string path) => new ContentParameters();

    public IContentWriter GetContentWriter(string path) => throw new NotSupportedException("Nothing is written to this drive.");

    public object? GetContentWriterDynamicParameters(string path) => null;

    public void ClearContent(string path) => throw new NotSupportedException("Nothing is written to this drive.");

    public object? ClearContentDynamicParameters(string path) => null;

    /// <summary>Get-Content's switches on this drive, as the file system and PwrArchive name them.</summary>
    public sealed class ContentParameters
    {
        [Parameter]
        public SwitchParameter Raw { get; set; }

        [Parameter]
        public SwitchParameter AsByteStream { get; set; }
    }

    // As PwrArchive's reader: as bytes, a member comes whole in one read.
    private sealed class WholeMember(byte[] bytes, bool asBytes) : IContentReader
    {
        private bool _read;

        public IList Read(long readCount)
        {
            if (_read || bytes.Length == 0)
            {
                return new List<object>();
            }

            _read = true;
            return new List<object> { asBytes ? bytes : System.Text.Encoding.UTF8.GetString(bytes) };
        }

        public void Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public void Close()
        {
        }

        public void Dispose()
        {
        }
    }
}
