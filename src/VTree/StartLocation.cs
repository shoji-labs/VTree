using System.Management.Automation;

namespace VTree;

/// <summary>
/// Where <c>Enter-VTree</c> starts for an object piped to it: a drive
/// (<c>Get-PSDrive Temp | ztw</c>) starts at its root, an item
/// (<c>Get-Item foo | ztw</c>) at itself, or at its parent when it is not a
/// container, and a string or <c>PathInfo</c> at that path. The result is a
/// drive-qualified location (<c>HKCU:\Software</c>, not the item's
/// provider-qualified <c>PSPath</c>), so <c>$PWD</c> and the tree name it as
/// they name every other location.
/// </summary>
internal static class StartLocation
{
    /// <summary>
    /// The location <paramref name="input"/> stands for, escaped for
    /// <c>SessionState.Path.SetLocation</c>; null for an object that names
    /// none (no drive, path or <c>PSPath</c>).
    /// </summary>
    public static string? Of(SessionState session, PSObject input)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(input);
        return input.BaseObject switch
        {
            PSDriveInfo drive => WildcardPattern.Escape(SessionMode.DriveRoot(drive)),
            PathInfo path => WildcardPattern.Escape(path.Path),
            string path => path, // typed, as -Path takes it: wildcards allowed
            _ => ItemLocation(session, input),
        };
    }

    // An item from a provider cmdlet: its PSPath (or its parent's, for a leaf), on its drive.
    private static string? ItemLocation(SessionState session, PSObject item)
    {
        if (item.Properties["PSPath"]?.Value is not string { Length: > 0 } psPath)
        {
            return null;
        }

        var drive = item.Properties["PSDrive"]?.Value as PSDriveInfo;
        var isContainer = item.Properties["PSIsContainer"]?.Value is not false;
        if (!isContainer)
        {
            if (item.Properties["PSParentPath"]?.Value is string { Length: > 0 } parent)
            {
                psPath = parent;
            }
            else if (drive is not null)
            {
                return WildcardPattern.Escape(SessionMode.DriveRoot(drive)); // a leaf of a flat drive (Env:\PATH)
            }
        }

        var location = drive is null ? psPath : OnDrive(drive, session.Path.GetUnresolvedProviderPathFromPSPath(psPath)) ?? psPath;
        return WildcardPattern.Escape(location);
    }

    // A provider path as a path on the drive (HKEY_CURRENT_USER\Software on
    // HKCU: is HKCU:\Software); null when the drive does not contain it.
    private static string? OnDrive(PSDriveInfo drive, string providerPath)
    {
        char[] separators = ['\\', '/'];
        var driveRoot = drive.Root.TrimEnd(separators);
        if (!providerPath.StartsWith(driveRoot, SessionMode.PathComparison))
        {
            return null;
        }

        var rest = providerPath[driveRoot.Length..];
        if (rest.Length > 0 && driveRoot.Length > 0 && !separators.Contains(rest[0]))
        {
            return null; // C:\Temp2 is not on a drive rooted at C:\Temp
        }

        return SessionMode.DriveRoot(drive) + rest.TrimStart(separators);
    }
}
