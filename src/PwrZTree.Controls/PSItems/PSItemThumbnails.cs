using ShojiTty.Terminal;

namespace PwrZTree.Controls;

/// <summary>Where an item's thumbnail is.</summary>
public enum PSItemThumbnailState
{
    /// <summary>The item has no picture (not a file, or no viewer shows it as one).</summary>
    None,

    /// <summary>Its picture is being made, or waits its turn.</summary>
    Reading,

    /// <summary>Its picture is made.</summary>
    Ready,

    /// <summary>A viewer takes it, and made no picture.</summary>
    Failed,
}

/// <summary>An item's thumbnail: its <paramref name="State"/>, and the <paramref name="Image"/> once made.</summary>
public readonly record struct PSItemThumbnail(PSItemThumbnailState State, TerminalImage? Image = null);

/// <summary>The size thumbnails are made at, in pixels, and the colour around a picture that does not fill it.</summary>
public readonly record struct PSItemThumbnailSize(int Width, int Height, Color Background);

/// <summary>
/// Who makes the pictures of <see cref="PSItemListFormat.Thumbnails"/>
/// (docs/notes/viewer.md, "Thumbnails"): the view asks for the items on
/// screen each time it draws, on the UI thread, and is answered at once with
/// what is made so far; the rest is made off the UI thread, and those no
/// longer asked for are given up.
/// </summary>
public interface IPSItemThumbnails
{
    /// <summary>The thumbnails of <paramref name="entries"/>, one each in their order, at <paramref name="size"/>. Never reads an item itself.</summary>
    IReadOnlyList<PSItemThumbnail> Show(IReadOnlyList<PSItemEntry> entries, PSItemThumbnailSize size);
}
