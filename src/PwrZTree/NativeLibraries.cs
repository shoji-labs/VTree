using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using SkiaSharp;

namespace PwrZTree;

/// <summary>
/// Finds SkiaSharp's native library in the module's <c>runtimes/&lt;rid&gt;/native</c>
/// folder. An application's .deps.json tells .NET where it is; a module loaded
/// by pwsh has none, so the load context asks here when its own probing
/// fails. Only then: when PwrSvg (or anyone) loaded SkiaSharp first, its
/// library is the one used.
/// </summary>
internal static class NativeLibraries
{
    private const string Skia = "libSkiaSharp";
    private static int s_registered;

    /// <summary>Hooks the resolver in, once.</summary>
    public static void Register()
    {
        if (Interlocked.Exchange(ref s_registered, 1) == 0)
        {
            var skia = typeof(SKCodec).Assembly;
            AssemblyLoadContext.GetLoadContext(skia)!.ResolvingUnmanagedDll += Resolve;
        }
    }

    private static nint Resolve(Assembly assembly, string name)
    {
        if (!name.StartsWith(Skia, StringComparison.Ordinal))
        {
            return 0;
        }

        var path = Candidates().FirstOrDefault(File.Exists);
        return path is null ? 0 : NativeLibrary.Load(path);
    }

    // runtimes/<rid>/native/<file>, the most specific folder first (osx is one folder for both architectures).
    private static IEnumerable<string> Candidates()
    {
        var root = Path.GetDirectoryName(typeof(NativeLibraries).Assembly.Location)!;
        var file = OperatingSystem.IsWindows() ? Skia + ".dll" : OperatingSystem.IsMacOS() ? Skia + ".dylib" : Skia + ".so";
        var architecture = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
        var os = OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux";
        string[] folders = [RuntimeInformation.RuntimeIdentifier, $"{os}-{architecture}", os];
        return folders.Select(folder => Path.Combine(root, "runtimes", folder, "native", file));
    }
}
