namespace PwrZTree;

/// <summary>
/// Which items are links (symbolic links, junctions), read off the UI
/// thread: <see cref="FileSystemInfo.LinkTarget"/> reads the item's reparse
/// data from the disk each time, and the attributes cannot tell, since a
/// OneDrive placeholder is a reparse point too.
/// </summary>
public static class ItemLinks
{
    /// <summary>Where <paramref name="item"/> leads, or null when it is not a link.</summary>
    public static Task<string?> TargetAsync(FileSystemInfo item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return Task.Run(new Lookup([item]).Target);
    }

    /// <summary>Those of <paramref name="items"/> that are links.</summary>
    public static Task<HashSet<FileSystemInfo>> AmongAsync(IReadOnlyList<FileSystemInfo> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return Task.Run(new Lookup(items).Links);
    }

    private sealed class Lookup(IReadOnlyList<FileSystemInfo> items)
    {
        public string? Target() => items[0].LinkTarget;

        public HashSet<FileSystemInfo> Links()
        {
            var links = new HashSet<FileSystemInfo>();
            foreach (var item in items)
            {
                if (item.LinkTarget is not null)
                {
                    links.Add(item);
                }
            }

            return links;
        }
    }
}
