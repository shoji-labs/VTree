namespace PwrZTree.Controls.Tests;

/// <summary>
/// PwrZTree's controls, like ShojiTty's own, draw into a Canvas and never
/// write to the terminal: the host does that.
/// </summary>
public class LayeringTests
{
    // Terminal APIs that put bytes on the wire; the host does that, never a control.
    private static readonly string[] TerminalWriteApis =
        ["BeginWrite", "SurfaceRenderer", "ForConsole", "new Terminal(", "UseAlternateScreen", "SetScrollRegion", "EnableMouse", "Console."];

    [Fact]
    public void Controls_never_write_to_the_terminal()
    {
        var offenders = SourceLines("PwrZTree.Controls")
            .Where(l => !l.Text.TrimStart().StartsWith("///", StringComparison.Ordinal))
            .Where(l => TerminalWriteApis.Any(api => l.Text.Contains(api, StringComparison.Ordinal)))
            .ToList();

        Assert.True(offenders.Count == 0,
            "Controls draw into a Canvas; putting frames on the terminal is the host's job:"
            + Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    private static IEnumerable<(string Where, string Text)> SourceLines(string project)
    {
        var dir = Path.Combine(RepoRoot(), "src", project);
        var obj = $"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}";
        return Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(obj, StringComparison.Ordinal))
            .SelectMany(f => File.ReadAllLines(f).Select((text, i) => ($"{Path.GetFileName(f)}:{i + 1}", text)));
    }

    private static string RepoRoot([System.Runtime.CompilerServices.CallerFilePath] string thisFile = "")
    {
        var dir = new DirectoryInfo(Path.GetDirectoryName(thisFile)!);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "PwrZTree.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException($"Repository root (PwrZTree.slnx) not found above {thisFile}.");
    }
}
