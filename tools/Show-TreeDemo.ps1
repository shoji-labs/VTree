<#
.SYNOPSIS
    Interactive demo of the TreeView (PwrZTree.Controls) in the real terminal.

.DESCRIPTION
    Hosts a Screen with a framed TreeView over a directory, the way the
    module's session loop will: a UiThread (this thread), an input reader
    thread that posts every event to it, and one diff render per batch on
    Idle. Keys: arrows, Home/End, PgUp/PgDn, Tab, + * - (log/branch/release),
    Enter, mouse click / double-click / wheel. Esc or q quits.

    A prototype: it reads directories with System.IO. The module reads
    through PowerShell providers. Run it in a child pwsh so the libraries
    are not left loaded:  pwsh -NoProfile -File tools\Show-TreeDemo.ps1 Z:\
#>
[CmdletBinding()]
param(
    [string]$Path = (Get-Location).ProviderPath,
    [string]$Bin = (Join-Path $PSScriptRoot '..\src\PwrZTree.Controls\bin\Debug\net10.0')
)

$shadowDir = Join-Path ([IO.Path]::GetTempPath()) ("PwrZTree.Demo-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $shadowDir | Out-Null
Copy-Item (Join-Path $Bin 'ShojiTty.Terminal.dll'), (Join-Path $Bin 'ShojiTty.Controls.dll'), (Join-Path $Bin 'PwrZTree.Controls.dll') $shadowDir
$terminalDll = Join-Path $shadowDir 'ShojiTty.Terminal.dll'
$widgetsDll = Join-Path $shadowDir 'ShojiTty.Controls.dll'
$controlsDll = Join-Path $shadowDir 'PwrZTree.Controls.dll'
Add-Type -Path $terminalDll, $widgetsDll, $controlsDll

$references = $terminalDll, $widgetsDll, $controlsDll, 'System.Runtime', 'System.Linq', 'System.Collections', 'System.Threading', 'System.Console'
Add-Type -ReferencedAssemblies $references -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShojiTty.Terminal;
using PwrZTree.Controls;
using ShojiTty.Controls;

public sealed class DemoDirectorySource : ITreeSource
{
    public Task<IReadOnlyList<TreeItem>> GetChildrenAsync(TreeItem parent, CancellationToken cancellationToken)
    {
        return Task.Run<IReadOnlyList<TreeItem>>(() => new DirectoryInfo(parent.Path)
            .EnumerateDirectories()
            .Select(d => new TreeItem(d.Name, d.FullName))
            .ToList(), cancellationToken);
    }
}

public sealed class DemoFrame : Element
{
    public string Title = "";
    public override void Render(Canvas c)
    {
        var frame = Style.Colors(Color.BrightCyan, Color.Blue);
        c.Clear(Style.Colors(Color.BrightYellow, Color.Blue));
        c.Write(0, 0, "┌" + new string('─', c.Width - 2) + "┐", frame);
        for (var r = 1; r < c.Height - 1; r++) { c.Write(r, 0, "│", frame); c.Write(r, c.Width - 1, "│", frame); }
        c.Write(c.Height - 1, 0, "└" + new string('─', c.Width - 2) + "┘", frame);
        c.Write(0, 2, " " + Title + " ", frame);
    }
}

public static class TreeDemo
{
    public static void Run(string root)
    {
        using var term = Terminal.ForConsole();
        var ui = new UiThread();
        var size = term.Size;
        var screen = new Screen(size.Height, size.Width, ui);
        var frame = screen.Add(new DemoFrame { Bounds = new Rect(0, 0, size.Height - 1, size.Width) });
        var model = new TreeModel(new DemoDirectorySource(), new TreeItem(root, root));
        var view = frame.Add(new TreeView(model) { Bounds = new Rect(1, 1, size.Height - 3, size.Width - 2) });
        var controller = new TreeController(view);
        screen.Focus.Focus(view);

        var status = "";
        view.CursorMoved += (s, e) => status = view.Cursor.Item.Path;
        controller.Activated += (s, e) => status = "activated " + e.Node.Item.Path;
        screen.Navigate += (s, e) => { if (e.Action == NavigationAction.Back) { ui.Exit(); e.Handled = true; } };
        screen.KeyPressed += (s, e) => { if (e.Key.Key == KeyCode.Character && e.Key.Character == 'q') { ui.Exit(); e.Handled = true; } };

        var surface = new Surface(size.Height, size.Width);
        var renderer = new SurfaceRenderer(term);
        using var alt = term.UseAlternateScreen();
        using var hidden = term.HideCursor();
        using var mouse = term.EnableMouse();
        ui.Idle += (s, e) =>
        {
            frame.Title = view.Cursor.Item.Path;
            surface.Clear();
            screen.Render(surface);
            surface.Canvas.Write(size.Height - 1, 0, (" " + status).PadRight(size.Width), Style.Colors(Color.Black, Color.White));
            renderer.Render(surface);
        };

        _ = model.LogAsync(model.Root);
        using var stop = new CancellationTokenSource();
        var reader = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                var input = await term.ReadInputAsync(stop.Token);
                ui.Post(() => screen.Dispatch(input));
            }
        });
        ui.Post(() => { });
        ui.Run();
        stop.Cancel();
        try { reader.Wait(1000); } catch (AggregateException) { }
    }
}
'@

try {
    [TreeDemo]::Run((Resolve-Path $Path).ProviderPath)
}
finally {
    Remove-Item $shadowDir -Recurse -Force -ErrorAction SilentlyContinue
}
