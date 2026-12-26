namespace Turian.Editor.Core;

/// <summary>Converts editor model sources to glTF 2.0 through the shared Assimp native library.</summary>
public static partial class AssimpModelConverter
{
    // Ultz.Native.Assimp ships libassimp 5 and 6 side by side, under runtimes/<rid>/native.
    // Resolving those by file name alone relies on the host's RID probing, which does not find
    // them in every environment, so the full paths are tried first and version 6 before 5.
    static readonly string[] NativeLibraryNames = BuildNativeLibraryNames();

    internal static string[] BuildNativeLibraryNames(string? baseDirectory = null)
    {
        baseDirectory ??= AppContext.BaseDirectory;
        string[] fileNames = OperatingSystem.IsWindows()
            ? ["Assimp64.dll", "Assimp32.dll"]
            : OperatingSystem.IsMacOS()
                ? ["libassimp.6.dylib", "libassimp.5.dylib"]
                : ["libassimp.so.6", "libassimp.so.5"];

        var runtimes = Path.Combine(baseDirectory, "runtimes");
        List<string> directories =
        [
            baseDirectory,
            Path.Combine(baseDirectory, "lib"),
            Path.Combine(runtimes, RuntimeInformation.RuntimeIdentifier, "native"),
            Path.Combine(runtimes, PortableRuntimeIdentifier(), "native")
        ];

        List<string> candidates =
        [
            .. from directory in directories.Distinct()
            from fileName in fileNames
            let path = Path.Combine(directory, fileName)
            where File.Exists(path)
            select path,

            .. fileNames
        ];

        // Anything installed system-wide, by name, as a last resort.
        return [.. candidates];
    }

    static string PortableRuntimeIdentifier()
    {
        var platform = OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux";
        return PortableRuntimeIdentifier(platform, RuntimeInformation.ProcessArchitecture);
    }

    internal static string PortableRuntimeIdentifier(string platform, Architecture processArchitecture)
    {
        var architecture = processArchitecture switch
        {
            Architecture.X64 => "x64",
            Architecture.X86 => "x86",
            Architecture.Arm64 => "arm64",
            Architecture.Arm => "arm",
            _ => processArchitecture.ToString().ToUpperInvariant(),
        };

        return $"{platform}-{architecture}";
    }

    const uint postProcessFlags = (uint)(
        PostProcessSteps.Triangulate
        | PostProcessSteps.CalculateTangentSpace
        | PostProcessSteps.GenerateSmoothNormals
        | PostProcessSteps.JoinIdenticalVertices
        | PostProcessSteps.LimitBoneWeights
        | PostProcessSteps.GenerateBoundingBoxes);

    static readonly Lazy<AssimpApi> Assimp =
        new(static () => new AssimpApi(AssimpApi.CreateDefaultContext(NativeLibraryNames)), isThreadSafe: true);

    internal static AssimpApi Api => Assimp.Value;
    internal static uint PostProcessFlags => postProcessFlags;

    /// <summary>Exports a triangulated glTF 2.0 binary model while preserving the source coordinate basis.</summary>
    /// <param name="sourcePath">The model source supported by Assimp.</param>
    /// <param name="destinationPath">The GLB file to write.</param>
    public static unsafe void ConvertToGlb(string sourcePath, string destinationPath)
    {
        var api = Api;
        var started = ImportTiming.Begin();
        var scene = api.ImportFile(sourcePath, postProcessFlags);
        ImportTiming.End("glb.assimp_load", started);
        if (scene is null)
        {
            throw new InvalidDataException($"Assimp failed to read '{sourcePath}': {api.GetErrorStringS()}");
        }

        try
        {
            ConvertToGlb(scene, sourcePath, destinationPath);
        }
        finally { api.ReleaseImport(scene); }
    }

    /// <summary>Exports a scene that was already loaded with <see cref="PostProcessFlags"/>, without releasing it.</summary>
    /// <param name="scene">The loaded scene, which the caller keeps ownership of.</param>
    /// <param name="sourcePath">The model source the scene came from, used in error messages.</param>
    /// <param name="destinationPath">The GLB file to write.</param>
    internal static unsafe void ConvertToGlb(AssimpScene* scene, string sourcePath, string destinationPath)
    {
        var api = Api;
        ExportScene(api, scene, sourcePath, destinationPath);
        var started = ImportTiming.Begin();
        RepairExportedTangents(destinationPath, scene);
        ImportTiming.End("glb.tangents", started);
        if (HasMorphTargets(scene))
        {
            started = ImportTiming.Begin();
            WriteMorphTargets(destinationPath, scene);
            ImportTiming.End("glb.morphs", started);
        }
    }

    static unsafe void ExportScene(AssimpApi api, AssimpScene* scene, string sourcePath, string destinationPath)
    {
        AssimpScene* copy = null;
        var started = ImportTiming.Begin();
        api.CopyScene(scene, &copy);
        ImportTiming.End("glb.copy_scene", started);
        if (copy is null)
        {
            throw new InvalidDataException($"Assimp failed to copy '{sourcePath}' for export.");
        }

        // Restored before the copy is freed, which frees the shapes by these counts.
        var shapes = new uint[copy->MNumMeshes];
        for (var i = 0; i < shapes.Length; i++)
        {
            (shapes[i], copy->MMeshes[i]->MNumAnimMeshes) = (copy->MMeshes[i]->MNumAnimMeshes, 0);
        }

        try
        {
            // The native exporter reapplies required indexing to copied scenes without imported processing flags.
            started = ImportTiming.Begin();
            if (api.ExportScene(copy, "glb2", destinationPath, 0) != Silk.NET.Assimp.Return.Success)
            {
                throw new InvalidDataException($"Assimp failed to export '{sourcePath}': {api.GetErrorStringS()}");
            }

            ImportTiming.End("glb.export", started);
        }
        finally
        {
            for (var i = 0; i < shapes.Length; i++)
            {
                copy->MMeshes[i]->MNumAnimMeshes = shapes[i];
            }

            api.FreeScene(copy);
        }
    }
}
