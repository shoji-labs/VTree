using System.Management.Automation;

namespace PwrZTree.Tests;

/// <summary>P: what goes on the clipboard (the system clipboard itself is not touched by tests).</summary>
public sealed class FileClipboardTests : IDisposable
{
    private const string FileName = "a b.txt";
    private const string FolderName = "sub";
    private const string KeyPath = @"Microsoft.PowerShell.Core\Registry::HKEY_CURRENT_USER\Software";
    private readonly string _dir = Directory.CreateTempSubdirectory("pwrztree-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Files_and_folders_are_files_and_every_item_is_a_line_of_text()
    {
        var file = Path.Combine(_dir, FileName);
        File.WriteAllText(file, FileName);
        var folder = Directory.CreateDirectory(Path.Combine(_dir, FolderName));
        var key = new PSObject();
        key.Properties.Add(new PSNoteProperty("PSPath", KeyPath));
        PSObject[] items = [PSObject.AsPSObject(new FileInfo(file)), PSObject.AsPSObject(folder), key];

        Assert.Equal([file, folder.FullName], FileClipboard.Files(items));
        Assert.Equal(string.Join(Environment.NewLine, file, folder.FullName, KeyPath), FileClipboard.Text(items));
    }

    [Fact]
    public async Task Nothing_to_paste_as_files_goes_as_text()
    {
        Assert.Equal(ClipboardPlace.Text, await FileClipboard.PutAsync([], KeyPath));
    }
}
