namespace Turian.Tests;

/// <summary>Precasting never destroys an existing payload on failure and builds bricks that own their projects.</summary>
[Trait("Category", "E2E")]
public sealed class PrecastSafetyTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), $"turian-precast-safety-{Guid.NewGuid():N}");

    /// <summary>Deletes the scratch folder.</summary>
    public void Dispose() => PrecastBrickFixture.DeleteTree(root);

    /// <summary>A brick with nothing to precast fails without touching its previous payload.</summary>
    [Fact]
    public async Task FailedPrecastKeepsExistingPayload()
    {
        var brick = CreateBrick("user.mateo.inventory");
        var sentinel = WriteSentinel(brick);

        var (exitCode, output) = await Pack(brick);

        Assert.NotEqual(0, exitCode);
        Assert.True(output.Contains("existing Precast~ is untouched", StringComparison.Ordinal), output);
        Assert.Equal("previous", File.ReadAllText(sentinel));
    }

    /// <summary>A brick whose project has its own precast target is built, not rejected.</summary>
    [Fact]
    public async Task ProjectBrickIsBuiltThroughItsOwnTarget()
    {
        var brick = CreateProjectBrick("user.mateo.tools", "Mateo.Tools", "class Tool { }");
        _ = WriteSentinel(brick);

        var (exitCode, output) = await Pack(brick);

        Assert.True(exitCode == 0, output);
        Assert.True(File.Exists(Path.Combine(brick, "Brick~", "Precast", "lib", "Mateo.Tools.dll")));
        var built = BrickArchive.ReadManifest(Directory.GetFiles(Path.Combine(root, "out"), "*.brick").Single(), ["turian"]).Precast!;
        Assert.Equal(["Mateo.Tools"], built.Assemblies);
    }

    /// <summary>A project that fails to build leaves no payload, like a brick whose sources do not compile.</summary>
    [Fact]
    public async Task FailedProjectBuildLeavesNoStalePayload()
    {
        var brick = CreateProjectBrick("user.mateo.broken", "Mateo.Broken", "this does not compile");
        _ = WriteSentinel(brick);

        var (exitCode, output) = await Pack(brick);

        Assert.NotEqual(0, exitCode);
        Assert.Contains("failed", output, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(brick, "Brick~", "Precast")));
    }

    /// <summary>A rebuilt payload holds only what the build produced, not assemblies left from an earlier precast.</summary>
    [Fact]
    public async Task ProjectBuildReplacesThePreviousPayload()
    {
        var brick = CreateProjectBrick("user.mateo.fresh", "Mateo.Fresh", "class Tool { }");
        var sentinel = WriteSentinel(brick);

        var (exitCode, output) = await Pack(brick);

        Assert.True(exitCode == 0, output);
        Assert.False(File.Exists(sentinel));
        Assert.True(File.Exists(Path.Combine(brick, "Brick~", "Precast", "lib", "Mateo.Fresh.dll")));
    }

    /// <summary>A brick with an assembly definition compiles from it, even when its project cannot build here.</summary>
    [Fact]
    public async Task DefinitionBrickIgnoresItsProjects()
    {
        Directory.CreateDirectory(root);
        var brick = BrickService.New(root, "user.mateo.audio");
        AddProject(brick, "Mateo.Audio", "this does not compile");

        var (exitCode, output) = await Pack(brick);

        Assert.True(exitCode == 0, output);
        Assert.NotEmpty(Directory.GetFiles(Path.Combine(brick, "Brick~", "Precast", "lib"), "*.dll"));
    }

    Task<(int ExitCode, string Output)> Pack(string brick) =>
        PrecastBrickFixture.RunCli(root, "brick", "pack", brick, "--precast", "--out", Path.Combine(root, "out"));

    static string WriteSentinel(string brick)
    {
        var sentinel = Path.Combine(brick, "Brick~", "Precast", "lib", "Previous.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(sentinel)!);
        File.WriteAllText(sentinel, "previous");
        return sentinel;
    }

    string CreateBrick(string id)
    {
        Directory.CreateDirectory(root);
        var brick = BrickService.New(root, id);
        foreach (var file in Directory.GetFiles(brick, "*.dataasset*", SearchOption.AllDirectories)
                     .Concat(Directory.GetFiles(brick, "*.cs", SearchOption.AllDirectories))
                     .Concat(Directory.GetFiles(brick, "*.cs.meta", SearchOption.AllDirectories)))
        {
            File.Delete(file);
        }

        return brick;
    }

    string CreateProjectBrick(string id, string assembly, string code)
    {
        var brick = CreateBrick(id);
        AddProject(brick, assembly, code);
        return brick;
    }

    static void AddProject(string brick, string assembly, string code)
    {
        var manifest = Path.Combine(brick, "package.json");
        File.WriteAllText(manifest, File.ReadAllText(manifest)
            .Replace("\"precast\"", "\"source\": \"Brick~/Source\",\n    \"precast\"", StringComparison.Ordinal));
        var project = Path.Combine(brick, "Brick~", "Source", assembly);
        Directory.CreateDirectory(project);
        File.WriteAllText(Path.Combine(project, "Tool.cs"), code);
        File.WriteAllText(Path.Combine(project, $"{assembly}.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup>
              <Target Name="PrecastRuntimeAssemblies" AfterTargets="Build">
                <Copy SourceFiles="$(TargetPath)" DestinationFolder="$(MSBuildProjectDirectory)/../../Precast/lib" />
              </Target>
            </Project>
            """);
    }
}
