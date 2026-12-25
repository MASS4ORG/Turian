using Slangc.NET;

namespace Build;

/// <summary>
/// This is the main build file for the project.
/// This partial is responsible for the compiling shaders.
/// </summary>
sealed partial class Build
{
    [Parameter("skip-shaders (default: false)")]
    readonly bool SkipShaders;

    // The renderer creates a Vulkan 1.2 device, which consumes SPIR-V up to 1.5.
    [Parameter("spirv-version (default: spv1.5)")]
    readonly string SpirVVersion = "spv1.5";
    readonly AbsolutePath EngineProjectDirectory = RootDirectory / ShaderSourceDirectoryName;

    // Each `[shader("stage")]` entry point of a Slang source writes `<name>.<suffix>.spv`, the names the renderer loads.
    static readonly Dictionary<string, string> StageSuffixes = new()
    {
        ["vertex"] = "vert",
        ["fragment"] = "frag",
        ["mesh"] = "mesh",
        ["amplification"] = "task",
        ["compute"] = "comp",
    };

    // Captures the stage and the entry point name of each `[shader("stage")] ... name(` declaration.
    static readonly Regex EntryPointPattern = new(@"\[shader\(""(\w+)""\)\](?:\s*\[[^\]]*\])*\s*\w+\s+(\w+)\s*\(");

    public Target CompileShaders => td =>
        td
            .OnlyWhenStatic(() => !SkipShaders)
            .Executes(() =>
            {
                // Deleting existing .spv files
                var existingSpvFiles = EngineProjectDirectory.GlobFiles("**/*.spv");
                foreach (var file in existingSpvFiles)
                {
                    file.DeleteFile();
                }

                var slangProfile = "spirv_" + SpirVVersion.Replace("spv", string.Empty).Replace('.', '_');
                var compiled = 0;
                foreach (var shader in EngineProjectDirectory.GlobFiles("**/*.slang"))
                {
                    compiled++;
                    foreach (Match entry in EntryPointPattern.Matches(File.ReadAllText(shader)))
                    {
                        var stage = entry.Groups[1].Value;
                        var output = shader.Parent / $"{shader.NameWithoutExtension}.{StageSuffixes[stage]}.spv";
                        // Slangc.NET is the pinned compiler; it throws on a compile error, which fails the build.
                        var spirv = SlangCompiler.Compile(
                        [
                            shader.ToString(), "-target", "spirv", "-profile", slangProfile,
                            "-entry", entry.Groups[2].Value, "-stage", stage
                        ]);
                        File.WriteAllBytes(output, spirv);
                    }
                }

                if (compiled == 0)
                {
                    throw new InvalidOperationException(
                        $"No shader sources found under {EngineProjectDirectory}.");
                }
            });
}
