using ShojiTty.Controls;
using ShojiTty.Syntax;

namespace PwrZTree.Tests;

/// <summary>Which language colours which file: Languages.psd1's module level, through ShojiTty.Syntax's catalog.</summary>
public sealed class LanguageConfigurationTests : IDisposable
{
    private const string CPlusPlus = "C++";
    private const string MsBuild = "MSBuild";

    private readonly Engine _engine = new();

    public void Dispose() => _engine.Dispose();

    private SyntaxCatalog Catalog()
    {
        var configuration = new LanguageConfiguration(_engine.Session);
        var associations = configuration.Load();
        Assert.Empty(configuration.Problems);
        return new SyntaxCatalog(associations);
    }

    [Theory]
    [InlineData("main.cpp")]
    [InlineData("parser.cc")]
    [InlineData("view.cxx")]
    [InlineData("view.h")]
    [InlineData("view.hpp")]
    [InlineData("vector.inl")]
    [InlineData("core.ixx")]
    [InlineData("core.cppm")]
    public void Sources_headers_and_modules_are_cpp(string fileName)
    {
        Assert.Equal(CPlusPlus, Catalog().ForFile(fileName)?.Language);
    }

    [Fact]
    public void A_cpp_line_has_its_keywords_type_string_and_comment()
    {
        const string line = "class Viewer { const char* name = \"tree\"; }; // the view";
        const string type = "Viewer", text = "tree", comment = "// the view";
        var colorizer = Catalog().ForFile("viewer.hpp")!;

        var colors = colorizer.Colorize(line, null);
        var runs = colors.Spans.Select(s => (Text: line.Substring(s.Start, s.Length), s.Role)).ToList();

        Assert.Contains(("class", SyntaxRole.Keyword), runs);
        Assert.Contains((type, SyntaxRole.TypeName), runs);
        Assert.Contains(runs, r => r.Role == SyntaxRole.StringLiteral && r.Text.Contains(text, StringComparison.Ordinal));
        Assert.Contains(runs, r => r.Role == SyntaxRole.Comment && r.Text.Contains(comment, StringComparison.Ordinal));
    }

    [Fact]
    public void A_cpp_project_is_still_msbuild()
    {
        Assert.Equal(MsBuild, Catalog().ForFile("Viewer.vcxproj")?.Language);
    }
}
