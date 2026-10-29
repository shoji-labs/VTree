using System.Collections;
using System.Management.Automation;
using ShojiTty.Syntax;

namespace PwrZTree;

/// <summary>
/// Which language colours which file (<c>Languages.psd1</c> at every
/// configuration level, CLAUDE.md "Syntax colours"): associations for
/// ShojiTty.Syntax's catalog, beyond the grammars it bundles. An entry
/// replaces one of the same name from a lower level, <c>Remove = $true</c>
/// takes it away; a grammar file is found next to the file that names it.
/// </summary>
public sealed class LanguageConfiguration(SessionState session)
{
    private const string FileName = "Languages.psd1";
    private const string Key = "Languages";

    /// <summary>What was wrong with the files in the last <see cref="Load"/>.</summary>
    public IReadOnlyList<string> Problems { get; private set; } = [];

    /// <summary>The effective associations, read again from every level. On the user's pipeline thread.</summary>
    public IReadOnlyList<SyntaxAssociation> Load(string? moduleFolder = null)
    {
        var problems = new List<string>();
        var byName = new Dictionary<string, SyntaxAssociation>(StringComparer.OrdinalIgnoreCase);
        var order = new List<string>();
        foreach (var level in ConfigurationFiles.Read(session, FileName, Key, problems, moduleFolder))
        {
            foreach (var entry in level.Entries.Select(ConfigurationFiles.Unwrap).OfType<IDictionary>())
            {
                if (ConfigurationFiles.Text(entry, "Name") is not { Length: > 0 } name)
                {
                    problems.Add($"{level.Path}: an entry has no Name");
                    continue;
                }

                if (entry.Contains("Remove") && LanguagePrimitives.IsTrue(ConfigurationFiles.Unwrap(entry["Remove"])))
                {
                    byName.Remove(name);
                    continue;
                }

                if (ConfigurationFiles.Text(entry, "Grammar") is not { Length: > 0 } grammar)
                {
                    problems.Add($"{level.Path}: {name} has no Grammar");
                    continue;
                }

                // A grammar file is next to the configuration that names it; a bundled language is its id.
                var file = Path.Combine(Path.GetDirectoryName(level.Path)!, grammar);
                if (!byName.ContainsKey(name))
                {
                    order.Add(name);
                }

                byName[name] = new SyntaxAssociation(
                    name,
                    File.Exists(file) ? file : grammar,
                    ConfigurationFiles.Texts(entry, "Extensions"),
                    ConfigurationFiles.Texts(entry, "FileNames"));
            }
        }

        Problems = problems;
        return order.Where(byName.ContainsKey).Select(n => byName[n]).ToList();
    }
}
