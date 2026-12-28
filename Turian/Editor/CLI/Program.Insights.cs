namespace Turian.Editor.CLI;

public static partial class Program
{
    static Command InsightsCommand()
    {
        var cmd = new Command("insights", "Read-only build manifest reports and dependency queries")
        {
            ReportCommand(), WhyCommand(), UnusedCommand(), GraphCommand()
        };
        return cmd;
    }

    static Command ReportCommand()
    {
        var manifest = ManifestOption();
        var format = new Option<string>("--format") { DefaultValueFactory = static _ => "text" };
        var cmd = new Command("report", "Summarize one build manifest") { manifest, format };
        cmd.SetAction(result =>
        {
            var path = Path.GetFullPath(result.GetValue(manifest)!.FullName);
            var data = BuildInsightReport.Create(BuildManifest.Load(path), path);
            var selectedFormat = result.GetValue(format);
            if (selectedFormat == "json")
            {
                Console.WriteLine(JsonSerializer.Serialize(data, InsightJsonOptions));
            }
            else if (selectedFormat == "text")
            {
                PrintReport(data);
            }
            else
            {
                throw new ArgumentException("Format must be text or json");
            }

            return 0;
        });
        return cmd;
    }

    static Command WhyCommand()
    {
        var manifest = ManifestOption();
        var asset = new Argument<string>("asset") { Description = "Asset project relative path or GUID" };
        var cmd = new Command("why", "Explain why an asset is included in the build") { manifest, asset };
        cmd.SetAction(result =>
        {
            var graph = new BuildInsightGraph(BuildManifest.Load(Path.GetFullPath(result.GetValue(manifest)!.FullName)));
            var selected = graph.Find(result.GetValue(asset)!);
            if (selected is null)
            {
                throw new ArgumentException("Asset was not found in the manifest");
            }

            Console.WriteLine($"{selected.Id:D}  {selected.ProjectRelativePath}: {selected.Reason}");
            var witness = selected.WitnessPath;
            if (witness.Count > 0)
            {
                Console.WriteLine(string.Join(" -> ", witness.Select(id => graph.Find(id) is { } item
                    ? $"{item.Id:D} {item.ProjectRelativePath}" : id.ToString("D"))));
            }

            var roots = graph.RootsFor(selected.Id);
            if (roots.Length > 0)
            {
                Console.WriteLine("Roots: " + string.Join(", ", roots.Select(static root => $"{root.Id:D} {root.ProjectRelativePath}")));
            }

            return 0;
        });
        return cmd;
    }

    static Command UnusedCommand()
    {
        var manifest = ManifestOption();
        var format = new Option<string>("--format") { DefaultValueFactory = static _ => "text" };
        var minBytes = new Option<long>("--min-bytes") { DefaultValueFactory = static _ => 0 };
        var cmd = new Command("unused", "List shipped assets marked Untracked") { manifest, format, minBytes };
        cmd.SetAction(result =>
        {
            var graph = new BuildInsightGraph(BuildManifest.Load(Path.GetFullPath(result.GetValue(manifest)!.FullName)));
            var unused = graph.Unused().Where(asset => asset.PackagedBytes >= result.GetValue(minBytes)).ToArray();
            if (result.GetValue(format) == "json")
            {
                Console.WriteLine(JsonSerializer.Serialize(unused.Select(static asset => new
                {
                    asset.Id,
                    asset.ProjectRelativePath,
                    asset.AssetType,
                    asset.RawBytes,
                    asset.PackagedBytes,
                    IncludeReason = asset.Reason.ToString(),
                    Packages = asset.Packages.Order(StringComparer.Ordinal)
                }), InsightJsonOptions));
            }
            else if (result.GetValue(format) == "text")
            {
                foreach (var item in unused)
                {
                    Console.WriteLine($"{item.Id:D}  {item.ProjectRelativePath}  {item.PackagedBytes} B");
                }
            }
            else
            {
                throw new ArgumentException("Format must be text or json");
            }

            return 0;
        });
        return cmd;
    }

    static Command GraphCommand()
    {
        var manifest = ManifestOption();
        var asset = new Option<string>("--asset") { Required = true, Description = "Asset project relative path or GUID" };
        var up = new Option<bool>("--up") { Description = "Return transitive dependents (callers)" };
        var down = new Option<bool>("--down") { Description = "Return transitive dependencies (callees)" };
        var depth = new Option<int?>("--depth") { Description = "Maximum edge distance" };
        var format = new Option<string>("--format") { DefaultValueFactory = static _ => "text" };
        var cmd = new Command("graph", "Query or export manifest dependency edges") { manifest, asset, up, down, depth, format };
        cmd.SetAction(result =>
        {
            var graph = new BuildInsightGraph(BuildManifest.Load(Path.GetFullPath(result.GetValue(manifest)!.FullName)));
            var selected = graph.Find(result.GetValue(asset)!);
            if (selected is null)
            {
                throw new ArgumentException("Asset was not found in the manifest");
            }

            if (result.GetValue(up) && result.GetValue(down))
            {
                throw new ArgumentException("Choose either --up or --down");
            }

            var isUp = result.GetValue(up);
            var closure = graph.Closure(selected.Id, isUp, result.GetValue(depth) ?? int.MaxValue);
            var selectedFormat = result.GetValue(format);
            if (selectedFormat == "json")
            {
                Console.WriteLine(JsonSerializer.Serialize(closure.Select(id => graph.Find(id)!), InsightJsonOptions));
            }
            else if (selectedFormat == "dot")
            {
                Console.WriteLine("digraph dependencies {");
                var included = closure.Prepend(selected.Id).ToHashSet();
                foreach (var id in included.Order())
                {
                    var node = graph.Find(id)!;
                    Console.WriteLine($"  \"{id:D}\" [label=\"{DotEscape(node.ProjectRelativePath)}\"];");
                    foreach (var dependency in node.DirectDependencies.Where(included.Contains).Order())
                    {
                        Console.WriteLine($"  \"{id:D}\" -> \"{dependency:D}\";");
                    }
                }

                Console.WriteLine("}");
            }
            else if (selectedFormat == "text")
            {
                foreach (var id in closure)
                {
                    var item = graph.Find(id)!;
                    Console.WriteLine($"{item.Id:D}  {item.ProjectRelativePath}");
                }
            }
            else
            {
                throw new ArgumentException("Format must be text, json or dot");
            }

            return 0;
        });
        return cmd;
    }

    static Option<FileInfo> ManifestOption() => new("--manifest")
    {
        Required = true,
        Description = "Build manifest file to query"
    };

    static JsonSerializerOptions InsightJsonOptions { get; } = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    static void PrintReport(BuildInsightReportData report)
    {
        var summary = report.Summary;
        Console.WriteLine($"Assets: {summary.AssetCount}; packages: {summary.PackageCount}");
        Console.WriteLine($"Raw asset bytes: {summary.RawBytes}; packaged asset bytes: {summary.AssetPackagedBytes}");
        Console.WriteLine($"Package file bytes: {summary.PackageFileBytes}; engine: {summary.EngineVersion}; profile: {summary.ProfileId}");
        Console.WriteLine($"Source revision: {summary.SourceRevision ?? "unknown"}");
        Console.WriteLine("Categories:");
        foreach (var category in report.Categories)
        {
            Console.WriteLine($"  {category.AssetType,-20} {category.AssetCount,6} assets  {category.RawBytes,12} raw B  {category.PackagedBytes,12} packaged B");
        }

        Console.WriteLine("Packages:");
        foreach (var package in report.PackageRollups)
        {
            Console.WriteLine($"  {package.PackageId,-20} {package.MatchedAssetCount,6} assets  {package.PackageFileBytes,12} B  {package.FileName}");
        }

        Console.WriteLine("Top assets:");
        foreach (var item in report.TopOffenders)
        {
            Console.WriteLine($"  {item.Id:D}  {item.PackagedBytes,12} B  {item.IncludeReason,-16} {item.ProjectRelativePath}");
        }

        Console.WriteLine("Include reasons:");
        foreach (var item in report.IncludeReasons)
        {
            Console.WriteLine($"  {item.Reason,-16} {item.AssetCount,6} assets  {item.PackagedBytes,12} B");
        }

        Console.WriteLine($"Duplicated assets: {report.Duplicates.Count}");
        foreach (var item in report.Duplicates)
        {
            Console.WriteLine($"  {item.Id:D}  {item.ProjectRelativePath}  {string.Join(", ", item.Packages)}  ~{item.EstimatedDuplicateBytes} B duplicate estimate");
        }

        Console.WriteLine($"Findings: {report.Findings.Count}");
        foreach (var finding in report.Findings)
        {
            Console.WriteLine($"  {finding.RuleId} {finding.Code}");
        }
    }

    static string DotEscape(string value) => value.Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("\"", "\\\"", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal);
}
