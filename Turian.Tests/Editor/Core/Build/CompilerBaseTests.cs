namespace Turian.Tests;

/// <summary>Checks generated-project restore targeting and failure propagation.</summary>
[Trait("Category", "E2E")]
public sealed class CompilerBaseTests : IDisposable
{
    readonly string directory = Directory.CreateTempSubdirectory("turian-restore-").FullName;

    /// <inheritdoc />
    public void Dispose() => Directory.Delete(directory, recursive: true);

    /// <summary>Restore uses the requested project even when obsolete projects share its folder.</summary>
    [Fact]
    public async Task RestoreTargetsOneProject()
    {
        var project = Path.Combine(directory, "Current.csproj");
        File.WriteAllText(project, """
            <Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>
              <TargetFramework>net11.0</TargetFramework><NuGetAudit>false</NuGetAudit>
            </PropertyGroup></Project>
            """);
        File.WriteAllText(Path.Combine(directory, "Obsolete.csproj"), "not a valid project");
        File.WriteAllText(Path.Combine(directory, "NuGet.Config"),
            "<configuration><packageSources><clear /></packageSources></configuration>");

        Assert.Equal(project, await Compiler().Setup(project));

        Assert.True(File.Exists(Path.Combine(directory, "obj", "project.assets.json")));
    }

    /// <summary>A script that asks for its own path does not put the builder's folders in an exported assembly.</summary>
    /// <param name="linked">Whether the project is opened through a link, as every temporary folder on macOS is.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExportArgumentsHideSourceFolders(bool linked)
    {
        Assert.SkipWhen(linked && OperatingSystem.IsWindows(), "Links need extra rights on Windows.");
        var folder = Directory.CreateDirectory(Path.Combine(directory, "My, Game=1")).FullName;
        if (linked)
        {
            var link = Directory.CreateSymbolicLink(Path.Combine(directory, "link"), directory).FullName;
            folder = Path.Combine(link, "My, Game=1");
        }
        var project = Path.Combine(folder, "Paths.csproj");
        File.WriteAllText(project, """
            <Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>
              <TargetFramework>net11.0</TargetFramework><NuGetAudit>false</NuGetAudit>
            </PropertyGroup></Project>
            """);
        File.WriteAllText(Path.Combine(folder, "NuGet.Config"),
            "<configuration><packageSources><clear /></packageSources></configuration>");
        File.WriteAllText(Path.Combine(folder, "Script.cs"), """
            public static class Script
            {
                public static readonly string Path = Of();
                static string Of([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;
            }
            """);
        await Compiler().Setup(project);

        var start = new ProcessStartInfo(DotnetLocator.Find()) { RedirectStandardOutput = true };
        foreach (var argument in new[] { "build", project, "--no-restore", ExportUserCode.PathMapArgument(folder, []) })
        {
            start.ArgumentList.Add(argument);
        }
        using var build = Process.Start(start)!;
        var output = await build.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        await build.WaitForExitAsync(TestContext.Current.CancellationToken);
        Assert.True(build.ExitCode == 0, output);

        var assembly = File.ReadAllBytes(
            Directory.GetFiles(Path.Combine(folder, "bin"), "Paths.dll", SearchOption.AllDirectories).Single());
        Assert.True(assembly.AsSpan().IndexOf(Encoding.Unicode.GetBytes("/_/Script.cs")) >= 0);
        Assert.Equal(-1, assembly.AsSpan().IndexOf(Encoding.Unicode.GetBytes(folder)));
    }

    /// <summary>A deleted assets file forces a restore even though the stamp says the inputs are unchanged.</summary>
    [Fact]
    public async Task MissingAssetsFileForcesRestore()
    {
        var project = Path.Combine(directory, "Fresh.csproj");
        File.WriteAllText(project, """
            <Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>
              <TargetFramework>net11.0</TargetFramework><NuGetAudit>false</NuGetAudit>
            </PropertyGroup></Project>
            """);
        File.WriteAllText(Path.Combine(directory, "NuGet.Config"),
            "<configuration><packageSources><clear /></packageSources></configuration>");

        var compiler = Compiler();
        Assert.Equal(project, await compiler.Setup(project));

        var assets = Path.Combine(directory, "obj", "project.assets.json");
        Assert.True(File.Exists(assets));
        File.Delete(assets);

        Assert.Equal(project, await compiler.Setup(project));
        Assert.True(File.Exists(assets));
    }

    /// <summary>A failed restore prevents setup from returning projects for compilation or cache reuse.</summary>
    [Fact]
    public async Task SetupPropagatesRestoreFailure()
    {
        var project = Path.Combine(directory, "Broken.csproj");
        File.WriteAllText(project, "not a valid project");

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => Compiler().Setup(project));
        Assert.Equal("Package restore failed.", exception.Message);
        Assert.False(File.Exists(Path.Combine(directory, "restore.stamp")));
    }

    /// <summary>Cancelling a build stops the processes the build started, not only the one started here.</summary>
    [Fact]
    public async Task CancellingStopsTheWholeProcessTree()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Uses a POSIX shell.");
        var childFile = Path.Combine(directory, "child");
        var start = new ProcessStartInfo("sh") { RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add($"sleep 300 & echo $! > '{childFile}.tmp'; mv '{childFile}.tmp' '{childFile}'; wait");
        using var cancellation = new CancellationTokenSource();

        var run = CompilerBase.RunAsync(start, cancellation.Token);
        for (var i = 0; i < 100 && !File.Exists(childFile); i++)
        {
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        using var child = Process.GetProcessById(int.Parse(await File.ReadAllTextAsync(childFile,
            TestContext.Current.CancellationToken), CultureInfo.InvariantCulture));
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.True(child.WaitForExit(TimeSpan.FromSeconds(5)));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CompilerBase.RunAsync(start, cancellation.Token));
    }

    TestCompiler Compiler()
    {
        var settings = new BuildAppSettings { ProjectAbsoluteDir = directory };
        Directory.CreateDirectory(settings.AssetsAbsoluteDir);
        settings.Loaded.Use(new PlayerSettings { StartupScene = new AssetReference<Prefab>(Guid.NewGuid()) });
        return new TestCompiler(settings);
    }

    sealed class TestCompiler(IAppSettings settings) : CompilerBase(settings, NullLogger.Instance)
    {
        public Task<string> Setup(string project) => SetupAsync(() => project);
    }
}
