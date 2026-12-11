using MASS4.Localization;

namespace Mass4.ShellStrings;

/// <summary>
/// Writes localization tables from every English shell string the code declares:
/// <c>dotnet run --project tools/ShellStrings -- &lt;locale&gt; [output] [--write-embedded]</c>, or
/// <c>dotnet run --project tools/ShellStrings -- --template [output]</c>. Without an output the table goes to stdout;
/// <c>--template</c> emits the English source-only table.
/// </summary>
static class ShellStringsTool
{
    static int Main(string[] args) => Run(args, Console.Error);

    /// <summary>Runs the tool.</summary>
    /// <param name="args">The command line: <c>&lt;locale&gt; [output] [--write-embedded]</c> or <c>--template [output]</c>.</param>
    /// <param name="report">Where the summary, the stale and untranslated keys and the unextractable sites go.</param>
    /// <returns>The process exit code.</returns>
    public static int Run(string[] args, TextWriter report)
    {
        var write = args.Contains("--write-embedded");
        var template = args.Contains("--template");
        var positional = args.Where(static argument => !argument.StartsWith("--", StringComparison.Ordinal)).ToArray();
        if (template && (write || positional.Length > 1))
        {
            report.WriteLine("Usage: ShellStrings --template [output]");
            return 2;
        }

        if (!template && positional.Length is 0 or > 2)
        {
            report.WriteLine("Usage: ShellStrings <locale> [output] [--write-embedded]");
            return 2;
        }

        var root = ShellStringScanner.FindRoot(Directory.GetCurrentDirectory())
                   ?? ShellStringScanner.FindRoot(AppContext.BaseDirectory);
        if (root is null)
        {
            report.WriteLine("Run it inside the Turian checkout.");
            return 2;
        }

        var scan = ShellStringScanner.Scan(root);
        var gaps = FormLabelGaps.Find();
        if (template)
        {
            var tableDirectory = Path.Combine(root, ShellStringExport.TableDirectory);
            var contextTables = Directory.EnumerateFiles(tableDirectory, "*.l10n.json")
                .Order(StringComparer.Ordinal)
                .Select(static path => StringTableJson.Load(File.ReadAllText(path)));
            var sourceTable = ShellStringExport.BuildTemplate(scan.Keys, gaps, contextTables);
            var sourceJson = ShellStringExport.ToTemplateJson(sourceTable);
            if (positional.Length == 1)
            {
                File.WriteAllText(positional[0], sourceJson);
            }
            else
            {
                Console.Out.Write(sourceJson);
            }

            report.WriteLine($"en: {sourceTable.Entries.Count} source entries, source-only template.");
            foreach (var site in scan.Unextractable)
            {
                report.WriteLine($"unextractable {site.File}:{site.Line} {site.Call} ({site.Reason})");
            }

            return 0;
        }

        var locale = positional[0];
        var existingPath = ShellStringExport.TablePath(root, locale);
        var existing = File.Exists(existingPath) ? StringTableJson.Load(File.ReadAllText(existingPath)) : null;
        var table = ShellStringExport.Build(locale, scan.Keys, gaps, existing);
        var json = ShellStringExport.ToJson(table);

        if (write)
        {
            File.WriteAllText(existingPath, json);
        }
        else if (positional.Length == 2)
        {
            File.WriteAllText(positional[1], json);
        }
        else
        {
            Console.Out.Write(json);
        }

        var kept = table.Entries.Select(static entry => entry.Key).ToHashSet(StringComparer.Ordinal);
        var stale = existing?.Entries.Where(entry => !kept.Contains(entry.Key)).ToArray() ?? [];
        report.WriteLine(
            $"{locale}: {table.Entries.Count} entries, {table.Entries.Count(static entry => entry.State == ShellStringExport.Unsupported)} unsupported form labels, {stale.Length} existing entries without a source.");
        foreach (var entry in stale)
        {
            report.WriteLine($"stale {entry.Key}");
        }

        foreach (var entry in table.Entries.Where(entry => entry.State != ShellStringExport.Unsupported && entry.Translation is null))
        {
            report.WriteLine($"untranslated {entry.Key}");
        }

        foreach (var site in scan.Unextractable)
        {
            report.WriteLine($"unextractable {site.File}:{site.Line} {site.Call} ({site.Reason})");
        }

        var logs = scan.Sources.Where(static source => source.Kind == ShellStringKind.Log).ToArray();
        report.WriteLine($"log templates: {logs.Select(static source => source.Text).Distinct(StringComparer.Ordinal).Count()} "
                         + $"from {logs.Length} calls; left out: "
                         + string.Join(", ", scan.Skipped.GroupBy(static site => site.Reason).OrderBy(static group => group.Key, StringComparer.Ordinal)
                             .Select(static group => $"{group.Count()} {group.Key}")));
        foreach (var project in logs.GroupBy(static source => Project(source.File)).OrderBy(static group => group.Key, StringComparer.Ordinal))
        {
            report.WriteLine($"log templates in {project.Key}: {project.Select(static source => source.Text).Distinct(StringComparer.Ordinal).Count()}");
        }

        foreach (var site in scan.Skipped.Where(static site => site.Reason != "debug or trace"))
        {
            report.WriteLine($"left out {site.File}:{site.Line} {site.Call} ({site.Reason})");
        }

        return 0;
    }

    // The project folder of a file: up to three folders deep, which names Engine/Core and Gaya/Gaya.Host alike.
    static string Project(string file) => string.Join('/', file.Split('/')[..^1].Take(3));
}
