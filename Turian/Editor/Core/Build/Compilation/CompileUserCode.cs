namespace Turian.Editor.Core;

/// <summary>
/// Compiles the user project as a class-library DLL.
/// The output is written to the caller-supplied <paramref name="outputDirectory"/> so
/// that <see cref="AssemblySlotManager"/> can manage the A/B slot rotation.
/// </summary>
public sealed class CompileUserCode(
    IAppSettings settings,
    ILogger logger,
    string outputDirectory,
    bool forceRecompile = false,
    string? reuseDirectory = null,
    bool editorAssembliesOptional = false)
    : CompilerBase(settings, logger), IUserCodeCompiler
{
    /// <summary>
    /// Compiles the user project and returns the path of the produced DLL.
    /// If the current source/input fingerprint matches a previously successful compilation,
    /// recompilation is skipped and the cached DLL is reused.
    /// Pass <c>forceRecompile: true</c> at construction to bypass the cache unconditionally.
    /// </summary>
    public async Task<string> ExecuteAsync()
    {
        var graph = CsProjectGenerator.DiscoverAssemblies(Settings);
        var csprojFilePaths = await SetupAsync(() => GenerateCsProjFiles(graph)).ConfigureAwait(false);
        var csprojFilePath = csprojFilePaths[^1];

        var assemblyOutputPath = SlotAssemblyOutputPath(outputDirectory);
        EnsureDirectory(assemblyOutputPath);

        var cache = new UserCodeCompileCache(Logger);

        if (CachedAssembly(cache, graph, csprojFilePath) is { } cached)
        {
            Logger.LogInformation("Compilation skipped. Cached assembly is still valid: {Path}", cached);
            GenerateAndSaveTypeManifest(cached, graph);

            return cached;
        }

        // The slot is loaded as a whole, so an assembly whose definition was removed must not linger in it.
        foreach (var stale in Directory.EnumerateFiles(outputDirectory, "*.dll"))
        {
            File.Delete(stale);
        }

        using var workspace = MSBuildWorkspace.Create();
        await OpenProjects(workspace, csprojFilePaths).ConfigureAwait(false);

        var warningCount = 0;
        var solution = workspace.CurrentSolution;
        foreach (var projectId in solution.GetProjectDependencyGraph().GetTopologicallySortedProjects())
        {
            var project = solution.GetProject(projectId)!;
            var compilation = await project.GetCompilationAsync().ConfigureAwait(false)
                ?? throw new InvalidOperationException($"Compilation of {project.AssemblyName} returned null.");

            using var image = new MemoryStream();
            var result = compilation.Emit(image, manifestResources: EmbeddedResources(graph, project.AssemblyName));
            var (errors, warnings) = CompilationDiagnosticsReporter.Report(result.Diagnostics, Logger);
            warningCount += warnings;

            if (!result.Success && editorAssembliesOptional
                && graph.Definitions.Any(a => a.EditorOnly && a.Name == project.AssemblyName))
            {
                // A host without the editor's libraries, such as the command line, cannot build editor assemblies;
                // the runtime code does not depend on them.
                Logger.LogWarning("Editor assembly {Assembly} was not built ({ErrorCount} error(s)); its editor tools are unavailable",
                    project.AssemblyName, errors);
                continue;
            }

            if (result.Success)
            {
                await File.WriteAllBytesAsync(Path.Combine(outputDirectory, $"{project.AssemblyName}.dll"), image.ToArray())
                    .ConfigureAwait(false);
            }
            else
            {
                cache.Invalidate(Settings.ProjectAbsoluteDir, assemblyOutputPath);
                Logger.LogError(
                    "Compilation of {Assembly} failed: {ErrorCount} error(s), {WarningCount} warning(s)",
                    project.AssemblyName,
                    errors,
                    warnings);
                throw new InvalidOperationException("Compilation failed.");
            }
        }

        workspace.CloseSolution();

        GenerateAndSaveTypeManifest(assemblyOutputPath, graph);

        var manifest = cache.CreateManifest(Settings, assemblyOutputPath, csprojFilePath);
        cache.SaveManifest(Settings.ProjectAbsoluteDir, assemblyOutputPath, manifest);

        Logger.LogInformation(
            "Compilation succeeded: {Path} ({WarningCount} warning(s))",
            assemblyOutputPath,
            warningCount);
        return assemblyOutputPath;
    }

    static IEnumerable<ResourceDescription> EmbeddedResources(AssemblyGraph graph, string? name)
    {
        var assembly = graph.Definitions.FirstOrDefault(a => a.Name == name);
        return (assembly?.EmbeddedResources ?? []).Select(relative => new ResourceDescription(
            $"{assembly!.RootNamespace}.{relative.Replace('/', '.').Replace('\\', '.')}",
            () => File.OpenRead(Path.Combine(assembly.Directories[0], relative)), isPublic: true));
    }

    static async Task OpenProjects(MSBuildWorkspace workspace, IReadOnlyList<string> paths)
    {
        foreach (var path in paths.Reverse())
        {
            if (workspace.CurrentSolution.Projects.Any(project => PathsEqual(project.FilePath, path)))
            {
                continue;
            }

            await workspace.OpenProjectAsync(path).ConfigureAwait(false);
        }
    }

    IReadOnlyList<string> GenerateCsProjFiles(AssemblyGraph graph)
    {
        var projects = CsProjectGenerator.GenerateUserCodeProjects(Settings, Logger, graph);
        foreach (var project in projects)
        {
            GeneratedProject.Save(project);
        }

        return [.. projects.Select(static project => project.FullPath)];
    }

    static bool PathsEqual(string? left, string right) =>
        left is not null && string.Equals(Path.GetFullPath(left), Path.GetFullPath(right),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    void GenerateAndSaveTypeManifest(string assemblyOutputPath, AssemblyGraph graph)
    {
        var typeManifest = UserCodeTypeManifestGenerator.Generate(
            Settings.AssetsAbsoluteDir, Logger, Path.GetFileNameWithoutExtension(assemblyOutputPath), graph);
        UserCodeTypeManifest.Save(typeManifest, assemblyOutputPath);
    }

    string? CachedAssembly(UserCodeCompileCache cache, AssemblyGraph graph, string projectPath)
    {
        if (forceRecompile)
        {
            return null;
        }

        foreach (var directory in new[] { outputDirectory, reuseDirectory }.OfType<string>().Distinct())
        {
            var path = SlotAssemblyOutputPath(directory);
            // The slot loads as a whole: a leftover assembly, such as a brick's source build after the brick turned
            // precast, would load beside the real one, so the slot must hold nothing this compile does not produce.
            if (graph.Definitions.All(assembly => File.Exists(Path.Combine(directory, $"{assembly.Name}.dll")))
                && Directory.EnumerateFiles(directory, "*.dll").All(file => graph.All.Any(assembly =>
                    string.Equals(assembly.Name, Path.GetFileNameWithoutExtension(file), StringComparison.Ordinal)))
                && cache.IsAssemblyUpToDate(Settings, path, projectPath))
            {
                return path;
            }
        }
        return null;
    }
}
