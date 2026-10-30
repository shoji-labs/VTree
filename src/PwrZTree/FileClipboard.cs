using System.Diagnostics;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using System.Runtime.Versioning;
using System.Text;

namespace PwrZTree;

/// <summary>Where <see cref="FileClipboard.PutAsync"/> put the items.</summary>
public enum ClipboardPlace
{
    /// <summary>On the system clipboard as files: a paste in Explorer, Finder or a file manager copies them.</summary>
    Files,

    /// <summary>Not done here: the caller sends the paths as text (OSC 52), the only clipboard across SSH.</summary>
    Text,
}

/// <summary>
/// P (user, 2026-10-26: Print's modern replacement): the items on the
/// system clipboard as files, so pasting in Explorer or Finder copies them,
/// with their paths as text too where the clipboard holds both.
/// The documented exception to "clipboard via OSC 52" (rule 3): a list of
/// files is something only the desktop's own clipboard holds, and only a
/// local session has that desktop. Over SSH, or without a desktop clipboard,
/// the caller sends the paths as text through OSC 52 instead, and says so.
/// <list type="bullet">
/// <item>Windows: a <c>DataObject</c> with the file drop list and the text, set from an STA thread.</item>
/// <item>macOS: <c>NSPasteboard</c> file URLs, through <c>osascript</c> (JavaScript for Automation).</item>
/// <item>Linux: <c>text/uri-list</c> through <c>wl-copy</c> (Wayland) or <c>xclip</c> (X11), when installed.</item>
/// </list>
/// </summary>
public static class FileClipboard
{
    private const string WindowsScript = """
        param([string[]] $Files, [string] $Text)
        Add-Type -AssemblyName System.Windows.Forms
        $list = [System.Collections.Specialized.StringCollection]::new()
        $list.AddRange($Files)
        $data = [System.Windows.Forms.DataObject]::new()
        $data.SetFileDropList($list)
        $data.SetText($Text)
        [System.Windows.Forms.Clipboard]::SetDataObject($data, $true)
        """;

    private const string MacScript = """
        function run(argv) {
            ObjC.import('AppKit');
            var board = $.NSPasteboard.generalPasteboard;
            board.clearContents;
            board.writeObjects($(argv.map(function (path) { return $.NSURL.fileURLWithPath(path); })));
        }
        """;

    /// <summary>Whether this is an SSH session: the desktop, if any, is on the other machine.</summary>
    public static bool IsRemote =>
        Environment.GetEnvironmentVariable("SSH_CONNECTION") is { Length: > 0 } || Environment.GetEnvironmentVariable("SSH_TTY") is { Length: > 0 };

    /// <summary>
    /// Puts <paramref name="files"/> (full file system paths) on the system
    /// clipboard, with <paramref name="text"/> where it can hold both. Text
    /// when there is nothing to paste as files, or no desktop clipboard here.
    /// </summary>
    public static Task<ClipboardPlace> PutAsync(IReadOnlyList<string> files, string text)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(text);
        return Task.Run(new Put(files, text).RunAsync); // finding the clipboard's program searches PATH: never on the UI thread
    }

    private sealed class Put(IReadOnlyList<string> files, string text)
    {
        public Task<ClipboardPlace> RunAsync() => PutHereAsync(files, text);
    }

    private static async Task<ClipboardPlace> PutHereAsync(IReadOnlyList<string> files, string text)
    {
        if (files.Count == 0 || IsRemote)
        {
            return ClipboardPlace.Text;
        }

        if (OperatingSystem.IsWindows())
        {
            await PutOnWindowsAsync(files, text).ConfigureAwait(false);
            return ClipboardPlace.Files;
        }

        if (OperatingSystem.IsMacOS())
        {
            await RunAsync("osascript", ["-l", "JavaScript", "-e", MacScript, .. files], input: null).ConfigureAwait(false);
            return ClipboardPlace.Files;
        }

        var uris = string.Concat(files.Select(f => new Uri(f).AbsoluteUri + "\r\n"));
        if (Environment.GetEnvironmentVariable("WAYLAND_DISPLAY") is { Length: > 0 } && OnPath("wl-copy"))
        {
            await RunAsync("wl-copy", ["--type", "text/uri-list"], uris).ConfigureAwait(false);
            return ClipboardPlace.Files;
        }

        if (Environment.GetEnvironmentVariable("DISPLAY") is { Length: > 0 } && OnPath("xclip"))
        {
            await RunAsync("xclip", ["-selection", "clipboard", "-t", "text/uri-list"], uris).ConfigureAwait(false);
            return ClipboardPlace.Files;
        }

        return ClipboardPlace.Text;
    }

    // The Windows clipboard wants a single-threaded apartment, which no runspace
    // of PwrZTree's is: a runspace of its own on a thread of its own, once per P.
    [SupportedOSPlatform("windows")]
    private static Task PutOnWindowsAsync(IReadOnlyList<string> files, string text)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                using var runspace = RunspaceFactory.CreateRunspace(InitialSessionState.CreateDefault2());
                runspace.ThreadOptions = PSThreadOptions.UseCurrentThread;
                runspace.Open();
                using var shell = PowerShell.Create();
                shell.Runspace = runspace;
                shell.AddScript(WindowsScript).AddArgument(files.ToArray()).AddArgument(text).Invoke();
                if (shell.Streams.Error.Count > 0)
                {
                    throw new RuntimeException(shell.Streams.Error[0].ToString(), shell.Streams.Error[0].Exception);
                }

                done.SetResult();
            }
            catch (Exception ex) when (ex is RuntimeException or InvalidOperationException or System.Runtime.InteropServices.ExternalException)
            {
                done.SetException(ex);
            }
        })
        { IsBackground = true, Name = "PwrZTree clipboard" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    private static async Task RunAsync(string program, IReadOnlyList<string> arguments, string? input)
    {
        var start = new ProcessStartInfo(program) { RedirectStandardInput = input is not null, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException($"{program} did not start");
        if (input is not null)
        {
            await process.StandardInput.WriteAsync(input).ConfigureAwait(false);
            process.StandardInput.Close();
        }

        var errors = await process.StandardError.ReadToEndAsync().ConfigureAwait(false);
        await process.WaitForExitAsync().ConfigureAwait(false);
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"{program} failed ({process.ExitCode}): {errors.Trim()}");
        }
    }

    private static bool OnPath(string program) =>
        (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Any(folder => File.Exists(Path.Combine(folder, program)));

    /// <summary>The paths of <paramref name="items"/> as text, one a line: a file system item's full path, else its PowerShell path.</summary>
    public static string Text(IEnumerable<PSObject> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var text = new StringBuilder();
        foreach (var item in items)
        {
            text.Append(PathOf(item)).Append(Environment.NewLine);
        }

        return text.ToString().TrimEnd();
    }

    /// <summary>The full file system paths among <paramref name="items"/> (what Explorer and Finder can paste).</summary>
    public static List<string> Files(IEnumerable<PSObject> items) =>
        items.Select(i => i.BaseObject).OfType<FileSystemInfo>().Select(f => f.FullName).ToList();

    private static string PathOf(PSObject item) =>
        item.BaseObject is FileSystemInfo file ? file.FullName : item.Properties["PSPath"]?.Value as string ?? item.ToString();
}
