using System.Reflection;

namespace Turian.Editor.CLI;

public static partial class Program
{
    static Command ProbeCodeCommand(Argument<FileSystemInfo> projectArg)
    {
        var assemblyOption = new Option<string>("--assembly") { Required = true };
        var command = new Command("probecode",
            "Run one compiled user-code assembly with every component, asset and scene of the project, "
            + "for Studio's load check; Studio runs it in a process of its own")
        {
            projectArg, assemblyOption,
        };

        command.SetAction(async (result, cancellationToken) =>
        {
            ProjectPackages.Offline = true;
            var directory = SettingsService.ResolveProjectDirectory(result.GetValue(projectArg)!.FullName)
                            ?? throw new DirectoryNotFoundException("The probe needs a project folder.");
            var settings = ReadSettings(directory);
            var profile = BuildProfiles.Active(settings)?.Profile;
            ProjectSettingsLoader.LoadFromSources(settings, profile);
            var assemblyPath = Path.GetFullPath(result.GetValue(assemblyOption)!);

            try
            {
                BrickAssemblies.Load(ProjectPackages.ResolveOrEmpty(settings.ProjectAbsoluteDir), Log.Logger,
                    settings.ProjectAbsoluteDir);
            }
            catch (MASS4.Bricks.PackageException error)
            {
                Log.Logger.LogWarning("The bricks did not resolve for the load check: {Message}", error.Message);
            }

            // Printed before the first user code runs, so Studio can tell a helper that never got that far from one
            // that stopped inside user code.
            Console.WriteLine("PROBE begin");

            // The helper's own slots, under the cache: the project's active slot and assets are never touched.
            var slots = new AssemblySlotManager(Path.Combine(settings.CacheAbsoluteDir, "probe"), Log.Logger);
            if (!slots.TrySwapAndLoad(assemblyPath))
            {
                Log.Logger.LogError("{Assembly} could not be loaded", assemblyPath);
                return 1;
            }

            using var project = OpenProbeProject(settings, profile);
            foreach (var type in ProbeTypes(slots.UserAssemblies))
            {
                Console.WriteLine($"PROBE type {type.FullName}");
                try
                {
                    var instance = Activator.CreateInstance(type)!;
                    _ = instance is Component component
                        ? Serializer.Serialize(component)
                        : Serializer.Serialize((Asset)instance);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    Log.Logger.LogWarning(error, "The load check could not run {Type}", type.FullName);
                }
            }

            if (project is not null)
            {
                foreach (var record in project.Database.Assets.Values
                             .Where(static record => record.AssetTypeName == typeof(Prefab).FullName).ToArray())
                {
                    Console.WriteLine($"PROBE scene {record.SourceRelativePath}");
                    try
                    {
                        // Loading deserializes the scene the way Studio opens one, and awakes its root.
                        _ = await project.SceneManager.LoadNodeAsync(record.AssetId).ConfigureAwait(false);
                    }
                    catch (Exception error) when (error is not OperationCanceledException)
                    {
                        Log.Logger.LogWarning(error, "The load check could not load {Scene}", record.SourceRelativePath);
                    }
                }
            }

            Console.WriteLine("PROBE end");
            return 0;
        });
        return command;
    }

    // Without the project's catalog the scenes cannot be checked; the components and assets still are.
    static HeadlessProject? OpenProbeProject(BuildAppSettings settings, ProjectSettingsCollection? profile)
    {
        try
        {
            return HeadlessProject.Open(settings, Log.Logger, withGraphics: false, overrides: profile);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            Log.Logger.LogWarning("The load check skips the scenes: the project did not open: {Message}", error.Message);
            return null;
        }
    }

    static IEnumerable<Type> ProbeTypes(IEnumerable<Assembly> assemblies)
    {
        foreach (var assembly in assemblies)
        {
            Type?[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException error)
            {
                types = error.Types;
            }

            foreach (var type in types.OfType<Type>().Where(static type =>
                         type is { IsAbstract: false, IsInterface: false, IsGenericTypeDefinition: false }
                         && (typeof(Component).IsAssignableFrom(type) || typeof(Asset).IsAssignableFrom(type))))
            {
                yield return type;
            }
        }
    }
}
