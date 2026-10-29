using ShojiTty.Controls;
using ShojiTty.Syntax;

namespace PwrZTree.Tests;

/// <summary>Which language colours which file: Languages.psd1's module level, through ShojiTty.Syntax's catalog.</summary>
public sealed class LanguageConfigurationTests : IDisposable
{
    private const string CPlusPlus = "C++";
    private const string MsBuild = "MSBuild";
    private const string Midl = "MIDL";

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

    [Theory]
    [InlineData("viewer.idl")]
    [InlineData("types.odl")]
    [InlineData("viewer.acf")]
    public void Interface_definitions_are_midl(string fileName)
    {
        Assert.Equal(Midl, Catalog().ForFile(fileName)?.Language);
    }

    [Fact]
    public void An_interface_definition_has_its_attributes_keywords_types_and_comments()
    {
        const string guid = "12345678-1234-1234-1234-123456789ABC";
        const string objectAttribute = "object", helpstring = "helpstring", help = "The view";
        const string interfaceKeyword = "interface", name = "IViewer", parent = "IUnknown";
        const string result = "HRESULT", input = "in", retval = "retval", text = "BSTR", comment = "// shows";
        string[] lines =
        [
            $"[{objectAttribute}, uuid({guid}), {helpstring}(\"{help}\")]",
            $"{interfaceKeyword} {name} : {parent}",
            "{",
            $"    {result} Show([{input}] {text} path, [out, {retval}] long* count); {comment}",
            "};",
        ];
        var colorizer = Catalog().ForFile("viewer.idl")!;

        // Each line from the state the line above ended in, as the viewer colours them.
        var runs = new List<List<(string Text, SyntaxRole Role)>>();
        object? state = null;
        foreach (var line in lines)
        {
            var colors = colorizer.Colorize(line, state);
            runs.Add(colors.Spans.Select(s => (line.Substring(s.Start, s.Length), s.Role)).ToList());
            state = colors.EndState;
        }

        Assert.Contains((objectAttribute, SyntaxRole.AttributeName), runs[0]);
        Assert.Contains((guid, SyntaxRole.NumberLiteral), runs[0]);
        Assert.Contains((helpstring, SyntaxRole.AttributeName), runs[0]);
        Assert.Contains(runs[0], r => r.Role == SyntaxRole.StringLiteral && r.Text.Contains(help, StringComparison.Ordinal));
        Assert.Contains((interfaceKeyword, SyntaxRole.Keyword), runs[1]);
        Assert.Contains((name, SyntaxRole.TypeName), runs[1]);
        Assert.Contains((parent, SyntaxRole.TypeName), runs[1]);
        Assert.Contains((result, SyntaxRole.TypeName), runs[3]);
        Assert.Contains((input, SyntaxRole.AttributeName), runs[3]);
        Assert.Contains((retval, SyntaxRole.AttributeName), runs[3]);
        Assert.Contains((text, SyntaxRole.TypeName), runs[3]);
        Assert.Contains(runs[3], r => r.Role == SyntaxRole.Comment && r.Text.Contains(comment, StringComparison.Ordinal));
    }

    [Fact]
    public void A_cpp_project_is_still_msbuild()
    {
        Assert.Equal(MsBuild, Catalog().ForFile("Viewer.vcxproj")?.Language);
    }
}
