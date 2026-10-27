using System.Collections;
using PwrZTree.Widgets;

namespace PwrZTree;

/// <summary>A command of the application menu, or a folder of them.</summary>
/// <param name="Name">What the menu shows; identity across levels for the top items.</param>
public sealed record ApplicationMenuItem(string Name)
{
    /// <summary>The PowerShell line it runs (null: a folder).</summary>
    public string? Script { get; init; }

    /// <summary>What it does, beside its name (default: its script).</summary>
    public string? Description { get; init; }

    /// <summary>A folder's items.</summary>
    public IReadOnlyList<ApplicationMenuItem> Items { get; init; } = [];

    /// <summary>The level it comes from.</summary>
    public string Level { get; init; } = string.Empty;

    /// <summary>The file it comes from.</summary>
    public string Path { get; init; } = string.Empty;
}

/// <summary>
/// ZTW's F9 Application Menu (spec §3.5), as configuration: <c>Menu.psd1</c>
/// at every level (and plug-ins' <c>PrivateData.PwrZTree.Menu</c>), a tree of
/// commands, each a PowerShell line run in the drive's eXecute console as if
/// typed there, with <c>$Item</c>, <c>$Path</c> and <c>$Directory</c> set
/// (and <c>$Tagged</c>, the session's). The top items merge by name across
/// levels (<c>Remove = $true</c> takes one away); a folder's items are its
/// level's.
/// </summary>
public static class ApplicationMenu
{
    /// <summary>The file name at every level.</summary>
    public const string FileName = "Menu.psd1";

    /// <summary>The menu's items; what went wrong goes to <paramref name="problems"/>. Call on the user's pipeline thread.</summary>
    public static IReadOnlyList<ApplicationMenuItem> Load(System.Management.Automation.SessionState session, List<string> problems, string? moduleFolder = null)
    {
        ArgumentNullException.ThrowIfNull(problems);
        var items = new List<ApplicationMenuItem>();
        foreach (var level in ConfigurationFiles.Read(session, FileName, "Items", problems, moduleFolder))
        {
            foreach (var raw in level.Entries)
            {
                if (ConfigurationFiles.Unwrap(raw) is not IDictionary data || ConfigurationFiles.Text(data, "Name") is not { Length: > 0 } name)
                {
                    problems.Add($"{level.Path}: a menu item needs a Name");
                    continue;
                }

                var at = items.FindIndex(i => string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase));
                if (at >= 0)
                {
                    items.RemoveAt(at);
                }

                if (System.Management.Automation.LanguagePrimitives.IsTrue(ConfigurationFiles.Unwrap(data["Remove"])))
                {
                    continue;
                }

                var item = Read(data, level.Level, level.Path, problems);
                if (at >= 0)
                {
                    items.Insert(at, item);
                }
                else
                {
                    items.Add(item);
                }
            }
        }

        return items;
    }

    private static ApplicationMenuItem Read(IDictionary data, string level, string path, List<string> problems)
    {
        var name = ConfigurationFiles.Text(data, "Name") ?? string.Empty;
        var children = new List<ApplicationMenuItem>();
        if (data.Contains("Items") && ConfigurationFiles.Unwrap(data["Items"]) is IEnumerable list and not string)
        {
            foreach (var raw in list)
            {
                if (ConfigurationFiles.Unwrap(raw) is IDictionary child && ConfigurationFiles.Text(child, "Name") is { Length: > 0 })
                {
                    children.Add(Read(child, level, path, problems));
                }
                else
                {
                    problems.Add($"{path}: an item of '{name}' needs a Name");
                }
            }
        }

        var script = ConfigurationFiles.Text(data, "Script");
        if (script is null && children.Count == 0)
        {
            problems.Add($"{path}: '{name}' has neither a Script nor Items");
        }

        return new ApplicationMenuItem(name)
        {
            Script = script,
            Description = ConfigurationFiles.Text(data, "Description"),
            Items = children,
            Level = level,
            Path = path,
        };
    }
}

/// <summary>The application menu as a tree: folders are containers, commands leaves, each with its description or script beside it.</summary>
public sealed class ApplicationMenuSource(IReadOnlyList<ApplicationMenuItem> items) : ITreeSource
{
    /// <summary>The menu's root (its title).</summary>
    public static TreeItem Root(string title) => new(title, "menu:");

    /// <inheritdoc/>
    public Task<IReadOnlyList<TreeItem>> GetChildrenAsync(TreeItem parent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(parent);
        var children = parent.Data is ApplicationMenuItem folder ? folder.Items : items;
        IReadOnlyList<TreeItem> result = children.Select((item, i) => new TreeItem(item.Name, $"{parent.Path}/{i}")
        {
            Data = item,
            Detail = item.Description ?? item.Script,
            IsLeaf = item.Items.Count == 0,
        }).ToList();
        return Task.FromResult(result);
    }
}
