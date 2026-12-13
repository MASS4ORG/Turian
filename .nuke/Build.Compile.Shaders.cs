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

    // Compiling shaders
    static readonly string[] ShaderPatterns =
    [
        "**/*.vert",
        "**/*.frag",
        "**/*.comp",
        "**/*.task",
        "**/*.mesh"
    ];

    // Slang sources hold several entry points; each writes `<name>.<suffix>.spv`, the names the renderer loads.
    static readonly (string Entry, string Stage, string Suffix)[] SlangEntryPoints =
    [
        ("vsMain", "vertex", "vert"),
        ("psMain", "fragment", "frag"),
    ];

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
                var compiled = 0;
                foreach (var pattern in ShaderPatterns)
                {
                    var shaders = EngineProjectDirectory.GlobFiles(pattern);

                    foreach (var shader in shaders)
                    {
                        compiled++;
                        var output = $"{shader}.spv";
                        var process = ProcessTasks.StartProcess(
                            "glslc",
                            $"\"{shader}\" -o \"{output}\" --target-env=vulkan1.2 --target-spv={SpirVVersion}"
                        );
                        _ = process.AssertZeroExitCode();
                    }
                }

                var slangProfile = "spirv_" + SpirVVersion.Replace("spv", string.Empty).Replace('.', '_');
                foreach (var shader in EngineProjectDirectory.GlobFiles("**/*.slang"))
                {
                    compiled++;
                    foreach (var (entry, stage, suffix) in SlangEntryPoints)
                    {
                        var output = shader.Parent / $"{shader.NameWithoutExtension}.{suffix}.spv";
                        // Slangc.NET is the pinned compiler; it throws on a compile error, which fails the build.
                        var spirv = SlangCompiler.Compile(
                        [
                            shader.ToString(), "-target", "spirv", "-profile", slangProfile,
                            "-entry", entry, "-stage", stage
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
