using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using MASS4.Bricks;

namespace Turian.Editor.Core;

public static partial class BrickAssemblies
{
    // Host assembly name -> file. The default context binds these names to these files only, loaded yet or not.
    static readonly Lazy<Dictionary<string, string>> HostFiles = new(static () =>
        ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .DistinctBy(static path => Path.GetFileNameWithoutExtension(path), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(static path => Path.GetFileNameWithoutExtension(path), StringComparer.OrdinalIgnoreCase));

    static void VerifyLoadedDependencies(string path)
    {
        if (NewerThanHost(path) is { } problem)
        {
            throw new FileLoadException(
                $"The brick requires {problem.Library} {problem.Required}, but the host already loaded {problem.Host}. "
                + "Rebuild the brick and host with matching dependencies, then restart the host.", path);
        }
    }

    // The first dependency the assembly needs in a newer version than the host provides; null when none.
    static (string Library, Version Required, Version Host)? NewerThanHost(string path)
    {
        var loaded = AssemblyLoadContext.Default.Assemblies.Where(static assembly => !assembly.IsDynamic)
            .Select(static assembly => assembly.GetName())
            .Where(static name => name.Name is not null)
            .ToDictionary(static name => name.Name!, StringComparer.OrdinalIgnoreCase);
        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        var metadata = pe.GetMetadataReader();
        foreach (var handle in metadata.AssemblyReferences)
        {
            var reference = metadata.GetAssemblyReference(handle);
            var name = metadata.GetString(reference.Name);
            var host = loaded.TryGetValue(name, out var assembly) ? assembly.Version
                : HostFiles.Value.TryGetValue(name, out var file) ? AssemblyName.GetAssemblyName(file).Version
                : null;
            if (host is not null && host < reference.Version)
            {
                return (name, reference.Version, host);
            }
        }

        return null;
    }

    static (string Library, Version Required, Version Host)? NewerThanHost(ResolvedPackage brick)
    {
        foreach (var path in Payload(brick, "lib").Concat(Payload(brick, "editor")))
        {
            try
            {
                if (NewerThanHost(path) is { } problem)
                {
                    return problem;
                }
            }
            catch (Exception ex) when (ex is IOException or BadImageFormatException or InvalidOperationException)
            {
                // Not a readable assembly: loading it reports the failure.
            }
        }

        return null;
    }
}
