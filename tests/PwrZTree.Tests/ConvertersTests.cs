using System.Collections;
using System.Collections.ObjectModel;
using System.Management.Automation;
using System.Numerics;
using System.Xml;

namespace PwrZTree.Tests;

/// <summary>
/// Convert-FromJson and Convert-FromXml: ConvertFrom-Json's and [xml]'s
/// objects, each written as soon as it is complete.
/// </summary>
public sealed class ConvertersTests : IDisposable
{
    private readonly Engine _engine = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("pwrztree-convert-").FullName;

    public ConvertersTests() =>
        _engine.Run("Import-Module -Assembly ([PwrZTree.ConvertFromJsonCommand].Assembly)");

    public void Dispose()
    {
        _engine.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    private Collection<PSObject> Run(string script, out Collection<ErrorRecord> errors)
    {
        using var ps = PowerShell.Create();
        ps.Runspace = _engine.Runspace;
        var result = ps.AddScript(script).Invoke();
        errors = [.. ps.Streams.Error];
        return result;
    }

    private Collection<PSObject> Run(string script)
    {
        var result = Run(script, out var errors);
        Assert.Empty(errors);
        return result;
    }

    [Theory]
    [InlineData("""& { '[{"a":1},'; $global:fed = 1; '{"a":2}]' } | Convert-FromJson""")]
    [InlineData("""& { '<root><i a="1"/>'; $global:fed = 1; '<i a="2"/></root>' } | Convert-FromXml""")]
    public void The_first_record_is_written_before_the_next_line_arrives(string pipeline)
    {
        // $fed is set by the producer after its first line: the record seen with
        // $fed still unset came out before the second line was produced.
        var seen = Run($"$global:fed = 0; {pipeline} | ForEach-Object {{ \"$($_.a):$global:fed\" }}");

        Assert.Equal(["1:0", "2:1"], seen.Select(s => s.ToString()));
    }

    [Fact]
    public void Json_gives_the_objects_ConvertFrom_Json_gives()
    {
        const string Json = """[{"i":1,"d":1.5,"big":12345678901234567890123,"t":"2026-10-24T10:00:00Z","day":"2026-10-24","n":null,"arr":[1,[2]],"o":{"k":true}}]""";

        var ours = Run($"'{Json}' | Convert-FromJson").Single();
        var theirs = Run($"'{Json}' | ConvertFrom-Json").Single();

        foreach (var name in new[] { "i", "d", "big", "t", "day", "n", "arr", "o" })
        {
            Assert.Equal(theirs.Properties[name].Value?.GetType(), ours.Properties[name].Value?.GetType());
        }

        Assert.Equal(1L, ours.Properties["i"].Value);
        Assert.Equal(BigInteger.Parse("12345678901234567890123", System.Globalization.CultureInfo.InvariantCulture), ours.Properties["big"].Value);
        Assert.Equal(new DateTime(2026, 10, 24, 10, 0, 0, DateTimeKind.Utc), ours.Properties["t"].Value);
        Assert.Equal("2026-10-24", ours.Properties["day"].Value);
        Assert.True((bool)((PSObject)ours.Properties["o"].Value).Properties["k"].Value);
    }

    [Fact]
    public void Json_lines_and_other_value_sequences_give_each_value()
    {
        var values = Run("""& { '{"a":1}'; '{"a":2} 3'; '"x"' } | Convert-FromJson""");

        Assert.Equal(4, values.Count);
        Assert.Equal(2L, values[1].Properties["a"].Value);
        Assert.Equal(3L, values[2].BaseObject);
        Assert.Equal("x", values[3].BaseObject);
    }

    [Fact]
    public void An_array_inside_a_record_stays_an_array_and_NoEnumerate_keeps_the_top_one_whole()
    {
        Assert.IsType<object[]>(Run("'[[1,2],[3]]' | Convert-FromJson")[0].BaseObject);
        var whole = Assert.IsType<object[]>(Run("'[1,2,3]' | Convert-FromJson -NoEnumerate").Single().BaseObject);
        Assert.Equal(3, whole.Length);
    }

    [Fact]
    public void Keys_that_differ_only_in_case_fail_unless_AsHashtable()
    {
        var table = Assert.IsAssignableFrom<IDictionary>(Run("""'{"a":1,"A":2}' | Convert-FromJson -AsHashtable""").Single().BaseObject);
        Assert.Equal(2, table.Count);

        Run("""'{"a":1,"A":2}' | Convert-FromJson""", out var errors);
        Assert.Contains("differ only in case", Assert.Single(errors).Exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Incomplete_json_from_the_pipeline_fails_the_command_after_the_complete_records()
    {
        var output = Run("""'[{"a":1},{"a":' | Convert-FromJson | ForEach-Object a""", out var errors);

        Assert.Equal([1L], output.Select(o => o.BaseObject));
        Assert.Equal("JsonParseFailed,PwrZTree.ConvertFromJsonCommand", Assert.Single(errors).FullyQualifiedErrorId);
    }

    [Fact]
    public void Xml_gives_elements_that_read_like_xml_ones_and_Element_picks_them_at_any_depth()
    {
        var item = Run("""'<r><item id="7"><name>seven</name></item></r>' | Convert-FromXml""").Single();
        Assert.IsType<XmlElement>(item.BaseObject);
        Assert.Equal("7", item.Properties["id"].Value);
        Assert.Equal("seven", item.Properties["name"].Value);

        var named = Run("""'<r><g><item>x</item></g><item>y</item><other/></r>' | Convert-FromXml -Element item | ForEach-Object '#text'""");
        Assert.Equal(["x", "y"], named.Select(n => n.ToString()));
    }

    [Fact]
    public void Malformed_xml_fails_the_command()
    {
        Run("'<a><b></a>' | Convert-FromXml", out var errors);
        Assert.Equal("XmlParseFailed,PwrZTree.ConvertFromXmlCommand", Assert.Single(errors).FullyQualifiedErrorId);
    }

    [Fact]
    public void Files_are_read_in_many_chunks_and_every_record_arrives()
    {
        // 10,000 lines: ten of the content reader's 1000-line chunks. A record
        // ending at a chunk boundary was once lost.
        const int Count = 10_000;
        File.WriteAllLines(Path.Combine(_dir, "big.xml"), ["<root>", .. Enumerable.Range(0, Count).Select(i => $"<item id=\"{i}\"/>"), "</root>"]);
        File.WriteAllLines(Path.Combine(_dir, "big.json"), ["[", .. Enumerable.Range(0, Count).Select(i => $"{{\"id\":{i}}}{(i < Count - 1 ? "," : "")}"), "]"]);

        var xml = Run($"Convert-FromXml -LiteralPath '{_dir}/big.xml' | ForEach-Object id");
        var json = Run($"Convert-FromJson -LiteralPath '{_dir}/big.json' | ForEach-Object id");

        Assert.Equal(Enumerable.Range(0, Count).Select(i => i.ToString(System.Globalization.CultureInfo.InvariantCulture)), xml.Select(x => x.ToString()));
        Assert.Equal(Enumerable.Range(0, Count).Select(i => (long)i), json.Select(j => (long)j.BaseObject));
    }

    [Fact]
    public void A_bad_file_is_reported_and_the_next_one_is_still_read()
    {
        File.WriteAllText(Path.Combine(_dir, "a-bad.json"), """[{"a":1},{"a":""");
        File.WriteAllText(Path.Combine(_dir, "b-good.json"), """[{"a":7}]""");

        var values = Run($"Convert-FromJson -Path '{_dir}/*.json' | ForEach-Object a", out var errors);

        Assert.Equal([1L, 7L], values.Select(v => (long)v.BaseObject)); // the bad file's complete record, then the good file
        Assert.Equal("JsonParseFailed,PwrZTree.ConvertFromJsonCommand", Assert.Single(errors).FullyQualifiedErrorId);
    }

    [Fact]
    public void A_file_is_decoded_as_Get_Content_decodes_it()
    {
        File.WriteAllText(Path.Combine(_dir, "u16.xml"), "<?xml version=\"1.0\" encoding=\"utf-16\"?><r><i n=\"ü\"/></r>", System.Text.Encoding.Unicode);

        Assert.Equal("ü", Run($"(Convert-FromXml -LiteralPath '{_dir}/u16.xml').n").Single().BaseObject);
    }

    [Fact]
    public void Items_piped_in_are_read_by_path_and_providers_without_files_work_too()
    {
        File.WriteAllText(Path.Combine(_dir, "one.json"), """{"a":7}""");
        Assert.Equal(7L, Run($"(Get-Item -LiteralPath '{_dir}/one.json' | Convert-FromJson).a").Single().BaseObject);

        Assert.Equal([1L, 2L], Run("""$env:PWRZTREE_CONVERT_TEST = '[1,2]'; Convert-FromJson -LiteralPath Env:\PWRZTREE_CONVERT_TEST; Remove-Item Env:\PWRZTREE_CONVERT_TEST""").Select(v => (long)v.BaseObject));
    }

    [Fact]
    public void A_missing_file_is_an_error_and_not_a_crash()
    {
        Run($"Convert-FromJson -Path '{_dir}/nope*.json'", out var none); // a wildcard matching nothing: nothing
        Assert.Empty(none);

        Run($"Convert-FromXml -Path '{_dir}/nope.xml'", out var errors);
        Assert.Equal("PathNotFound,PwrZTree.ConvertFromXmlCommand", Assert.Single(errors).FullyQualifiedErrorId);
    }
}
