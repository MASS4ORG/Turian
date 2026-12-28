namespace Turian.Editor.CLI;

public static partial class Program
{
    static Command InsightsCommand()
    {
        var cmd = new Command("insights", "Inspect, compare and validate asset builds")
        {
            ReportCommand(), WhyCommand(), UnusedCommand(), GraphCommand(),
            PackagesCommand(), ValidateInsightsCommand(), CompareInsightsCommand(), PatchInsightsCommand()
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

    static Command PackagesCommand()
    {
        var action = new Argument<string>("action") { Description = "Package operation: plan or dupes" };
        var manifest = new Option<FileInfo?>("--manifest") { Description = "Plan from a manifest instead of the import cache" };
        var project = new Option<DirectoryInfo>("--project")
        {
            Description = "Project folder used to load the selected build profile",
            DefaultValueFactory = static _ => new DirectoryInfo("./")
        };
        var profile = new Option<string?>("--profile") { Description = "Build profile name; defaults to the active profile" };
        var proposal = new Option<FileInfo?>("--proposal") { Description = "Optional BuildDelivery JSON proposal" };
        var platform = new Option<string?>("--platform") { Description = "Package platform filter" };
        var format = new Option<string>("--format") { DefaultValueFactory = static _ => "json" };
        var cmd = new Command("packages", "Preview package membership or cross-package duplicates")
            { action, manifest, project, profile, proposal, platform, format };
        cmd.SetAction(result =>
        {
            var operation = result.GetValue(action);
            if (operation is not ("plan" or "dupes"))
            {
                throw new ArgumentException("Package operation must be plan or dupes");
            }

            var projectDir = result.GetValue(project)!;
            var settings = InsightsProject(projectDir);
            var selected = InsightsProfile(settings, result.GetValue(profile));
            var delivery = LoadDelivery(selected, result.GetValue(proposal));
            var explicitManifest = result.GetValue(manifest);
            var fromCache = explicitManifest is null && settings is not null &&
                File.Exists(Path.Combine(settings.CacheAbsoluteDir, "assetCatalog.json"));
            var buildManifest = fromCache
                ? ReadDeliveryInventory(settings!, selected)
                : BuildManifest.Load(ResolveInsightsManifest(explicitManifest, projectDir.FullName));
            var defaultPackage = settings?.TitleToPathFriendly ?? buildManifest.Packages
                .FirstOrDefault(static package => package.Role == BuildPackageRole.Base)?.PackageId ?? "base";
            var plan = BuildPackagePlanner.Plan(buildManifest, delivery, defaultPackage,
                result.GetValue(platform) ?? selected?.Platform);
            object output = operation == "plan" ? plan : new { duplicates = plan.DuplicateRecommendations };
            if (result.GetValue(format) == "json")
            {
                Console.WriteLine(JsonSerializer.Serialize(output, InsightJsonOptions));
            }
            else if (result.GetValue(format) == "text")
            {
                if (operation == "plan")
                {
                    foreach (var item in plan.Packages)
                    {
                        Console.WriteLine($"{item.PackageId} [{item.Role}]: {item.AssetIds.Count} assets; requires {string.Join(",", item.Requires)}");
                    }

                    Console.WriteLine($"Excluded assets: {plan.ExcludedAssetIds.Count}");
                }
                else
                {
                    foreach (var item in plan.DuplicateRecommendations)
                    {
                        Console.WriteLine($"{string.Join(", ", item.AssetIds)} [{string.Join(", ", item.PackageIds)}] {item.DuplicatedBytes} B");
                    }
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

    static Command ValidateInsightsCommand()
    {
        var manifest = new Option<FileInfo?>("--manifest") { Description = "Build manifest; defaults to a manifest in the project" };
        var project = new Option<DirectoryInfo>("--project")
        {
            Description = "Project folder used to load the selected build profile",
            DefaultValueFactory = static _ => new DirectoryInfo("./")
        };
        var profile = new Option<string?>("--profile") { Description = "Build profile name; defaults to the active profile" };
        var proposal = new Option<FileInfo?>("--proposal") { Description = "Optional BuildDelivery JSON proposal" };
        var gate = new Option<string?>("--gate") { Description = "Override the profile gate: warn or fail" };
        var rules = new Option<string?>("--rules") { Description = "Comma-separated rule IDs; defaults to the profile rule set" };
        var format = new Option<string>("--format") { DefaultValueFactory = static _ => "json" };
        var cmd = new Command("validate", "Run read-only delivery validation rules")
            { manifest, project, profile, proposal, gate, rules, format };
        cmd.SetAction(result =>
        {
            var projectDir = result.GetValue(project)!;
            var projectRoot = Path.GetFullPath(projectDir.FullName);
            var manifestPath = ResolveInsightsManifest(result.GetValue(manifest), projectRoot);
            var buildManifest = BuildManifest.Load(manifestPath);
            var selected = InsightsProfile(InsightsProject(projectDir), result.GetValue(profile));
            var delivery = LoadDelivery(selected, result.GetValue(proposal));
            if (result.GetValue(gate) is { } gateValue)
            {
                delivery.Gate = gateValue switch
                {
                    "warn" => BuildValidationGate.Warn,
                    "fail" => BuildValidationGate.Fail,
                    _ => throw new ArgumentException("Gate must be warn or fail")
                };
            }

            if (result.GetValue(rules) is { } ruleValue)
            {
                delivery.Rules = [.. ruleValue.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
            }

            var validation = BuildDeliveryValidator.Validate(buildManifest, delivery, manifestPath);
            if (result.GetValue(format) == "json")
            {
                Console.WriteLine(JsonSerializer.Serialize(validation, InsightJsonOptions));
            }
            else if (result.GetValue(format) == "text")
            {
                foreach (var finding in validation.Findings)
                {
                    Console.WriteLine($"{finding.RuleId} {finding.Severity} {finding.Code} {finding.ProjectRelativePath}");
                }

                foreach (var budget in validation.BudgetUsage)
                {
                    Console.WriteLine($"{budget.RuleId} {budget.Subject} {budget.ActualBytes} B / {budget.LimitBytes} B");
                }
            }
            else
            {
                throw new ArgumentException("Format must be text or json");
            }

            return validation.Failed ? 1 : 0;
        });
        return cmd;
    }

    static BuildDelivery LoadDelivery(BuildProfile? selected, FileInfo? proposal)
    {
        if (proposal is not null)
        {
            using var stream = proposal.OpenRead();
            return JsonSerializer.Deserialize<BuildDelivery>(stream, DeliveryProposalJson)
                ?? throw new InvalidDataException("Delivery proposal is empty.");
        }

        return selected?.Delivery ?? new BuildDelivery();
    }

    static JsonSerializerOptions DeliveryProposalJson { get; } = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    static BuildAppSettings? InsightsProject(DirectoryInfo directory) =>
        SettingsService.Load(directory.FullName) is { } project
            ? new BuildAppSettings { ProjectAbsoluteDir = project.ProjectAbsoluteDir, Title = project.Title }
            : null;

    static BuildProfile? InsightsProfile(BuildAppSettings? settings, string? profileName)
    {
        if (settings is not null)
        {
            return (profileName is null ? BuildProfiles.Active(settings) : BuildProfiles.Find(settings, profileName))?.Profile;
        }

        return profileName is null ? null : throw new ArgumentException("Pass --project to select a build profile.");
    }

    static BuildManifest ReadDeliveryInventory(BuildAppSettings settings, BuildProfile? profile)
    {
        ProjectSettingsLoader.LoadFromSources(settings, profile);
        var options = new OapPackOptions { Target = BuildPlatforms.For(profile).TextureTarget };
        foreach (var source in ProjectSettingsLoader.EffectiveSources(settings.AssetsAbsoluteDir, profile))
        {
            options.StartupRoots.Add(source.AssetId);
        }

        if (settings.Get<PlayerSettings>().StartupScene is { IsEmpty: false } startup)
        {
            options.StartupRoots.Add(startup.AssetId);
        }

        return new OapArchiveBuilder(Log.Logger).Inventory(settings.ProjectAbsoluteDir, options);
    }

    static string ResolveInsightsManifest(FileInfo? explicitManifest, string projectRoot)
    {
        if (explicitManifest is not null)
        {
            return Path.GetFullPath(explicitManifest.FullName);
        }

        var candidates = new[] { Path.Combine(projectRoot, "build-manifest.json") }
            .Concat(Directory.Exists(Path.Combine(projectRoot, "Output"))
                ? Directory.EnumerateFiles(Path.Combine(projectRoot, "Output"), "*.build-manifest.json", SearchOption.AllDirectories)
                : [])
            .Where(File.Exists).Order(StringComparer.Ordinal).ToArray();
        return candidates.Length switch
        {
            1 => candidates[0],
            0 => throw new FileNotFoundException("No build manifest found; pass --manifest."),
            _ => throw new InvalidOperationException("More than one build manifest found; pass --manifest to select one.")
        };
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
