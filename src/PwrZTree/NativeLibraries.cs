using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using SkiaSharp;

namespace PwrZTree;

/// <summary>
/// Finds the native libraries the module's packages ship, in its
/// <c>runtimes/&lt;rid&gt;/native</c> folder: SkiaSharp's (pictures) and
/// Onigwrap's (the regular expressions of TextMate grammars, for syntax
/// colours). An application's .deps.json tells .NET where they are; a module
/// loaded by pwsh has none, so the load context asks here when its own
/// probing fails. Only then: when PwrSvg (or anyone) loaded SkiaSharp
/// first, its library is the one used.
/// </summary>
internal static class NativeLibraries
{
    private static readonly string[] Libraries = ["libSkiaSharp", "libonigwrap"];
    private static int s_registered;

    /// <summary>Hooks the resolver in, once, on every load context the module's packages are in.</summary>
    public static void Register()
    {
        if (Interlocked.Exchange(ref s_registered, 1) == 0)
        {
            Assembly[] users = [typeof(SKCodec).Assembly, typeof(TextMateSharp.Grammars.IGrammar).Assembly];
            foreach (var context in users.Select(AssemblyLoadContext.GetLoadContext).OfType<AssemblyLoadContext>().Distinct())
            {
                context.ResolvingUnmanagedDll += Resolve;
            }
        }
    }

    private static nint Resolve(Assembly assembly, string name)
    {
        if (Libraries.FirstOrDefault(library => name.StartsWith(library, StringComparison.Ordinal)) is not { } library)
        {
            return 0;
        }

        var path = Candidates(library).FirstOrDefault(File.Exists);
        return path is null ? 0 : NativeLibrary.Load(path);
    }

    // runtimes/<rid>/native/<file>, the most specific folder first (osx is one folder for both architectures).
    private static IEnumerable<string> Candidates(string library)
    {
        var root = Path.GetDirectoryName(typeof(NativeLibraries).Assembly.Location)!;
        var file = OperatingSystem.IsWindows() ? library + ".dll" : OperatingSystem.IsMacOS() ? library + ".dylib" : library + ".so";
        var architecture = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
        var os = OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux";
        string[] folders = [RuntimeInformation.RuntimeIdentifier, $"{os}-{architecture}", os];
        return folders.Select(folder => Path.Combine(root, "runtimes", folder, "native", file));
    }
}
