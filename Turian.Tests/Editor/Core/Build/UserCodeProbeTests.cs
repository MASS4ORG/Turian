namespace Turian.Tests;

/// <summary>Release gate: the load check runs project scripts in a helper process, so a fatal error ends only the helper.</summary>
[Collection(SerialTests.Name)]
[Trait("Category", "E2E")]
public sealed class UserCodeProbeTests
{
    const string HealthySource = """
        namespace Usercode;
        public sealed class Healthy : Component
        {
        }
        """;

    const string FatalSource = """
        namespace Usercode;
        public sealed class FatalOnLoad : Component
        {
            public FatalOnLoad() => Environment.FailFast("Probe fatal from constructor");
        }
        """;

    const string SpinSource = """
        namespace Usercode;
        public sealed class SpinOnLoad : Component
        {
            public SpinOnLoad()
            {
                while (true)
                {
                }
            }
        }
        """;

    /// <summary>A constructor that fails fast is rejected, and the scripts Studio already loaded stay loaded.</summary>
    [Fact]
    public async Task FatalConstructorIsRejectedAndThePreviousScriptsStayLoaded()
    {
        var appHost = StudioPlayE2E.AppHost()!;
        var root = Path.Combine(Path.GetTempPath(), $"turian-probe-fatal-{Guid.NewGuid():N}");
        try
        {
            var project = await StudioPlayE2E.CreateProjectAsync(root);
            StudioPlayE2E.WriteScript(project, "Healthy.cs", Guid.NewGuid(), HealthySource);
            using var build = CreateBuild(project, appHost, TimeSpan.FromSeconds(60));
            Assert.Equal(BuildTaskState.Succeeded, (await build.CompileAndLoadAssemblyAsync()).State);
            var previous = build.ActiveUserAssembly;
            Assert.NotNull(previous);

            StudioPlayE2E.WriteScript(project, "FatalOnLoad.cs", Guid.NewGuid(), FatalSource);
            var status = await build.CompileAndLoadAssemblyAsync();

            Assert.NotEqual(BuildTaskState.Succeeded, status.State);
            Assert.Same(previous, build.ActiveUserAssembly);
            var error = Assert.Single(LogBuffer.Snapshot(), static line => line.Text.Contains(
                "Studio keeps the previous scripts", StringComparison.Ordinal)).Text;
            Assert.Contains("PROBE type Usercode.FatalOnLoad", error, StringComparison.Ordinal);
            Assert.Contains("Probe fatal from constructor", error, StringComparison.Ordinal);
            Assert.Contains("Studio keeps the previous scripts", error, StringComparison.Ordinal);
        }
        finally
        {
            LogBuffer.Clear();
            DeleteTree(root);
        }
    }

    /// <summary>Healthy scripts pass the load check, load, and are remembered so an unchanged project skips the check.</summary>
    [Fact]
    public async Task HealthyScriptsPassTheLoadCheckAndLoad()
    {
        var appHost = StudioPlayE2E.AppHost()!;
        var root = Path.Combine(Path.GetTempPath(), $"turian-probe-healthy-{Guid.NewGuid():N}");
        try
        {
            var project = await StudioPlayE2E.CreateProjectAsync(root);
            StudioPlayE2E.WriteScript(project, "Healthy.cs", Guid.NewGuid(), HealthySource);
            using var build = CreateBuild(project, appHost, TimeSpan.FromSeconds(60));

            Assert.Equal(BuildTaskState.Succeeded, (await build.CompileAndLoadAssemblyAsync()).State);

            Assert.NotNull(build.ActiveUserAssembly);
            Assert.True(File.Exists(Path.Combine(project, ".Cache", "probe-accepted.txt")));
        }
        finally
        {
            LogBuffer.Clear();
            DeleteTree(root);
        }
    }

    /// <summary>A constructor that never returns is stopped by the silence timeout and rejected.</summary>
    [Fact]
    public async Task EndlessConstructorIsRejectedByTheTimeout()
    {
        var appHost = StudioPlayE2E.AppHost()!;
        var root = Path.Combine(Path.GetTempPath(), $"turian-probe-spin-{Guid.NewGuid():N}");
        try
        {
            var project = await StudioPlayE2E.CreateProjectAsync(root);
            StudioPlayE2E.WriteScript(project, "SpinOnLoad.cs", Guid.NewGuid(), SpinSource);
            using var build = CreateBuild(project, appHost, TimeSpan.FromSeconds(20));

            var status = await build.CompileAndLoadAssemblyAsync();

            Assert.NotEqual(BuildTaskState.Succeeded, status.State);
            Assert.Null(build.ActiveUserAssembly);
            var error = Assert.Single(LogBuffer.Snapshot(), static line => line.Text.Contains(
                "Studio keeps the previous scripts", StringComparison.Ordinal)).Text;
            Assert.Contains("PROBE type Usercode.SpinOnLoad", error, StringComparison.Ordinal);
            Assert.Contains("stopped after 20 s without output", error, StringComparison.Ordinal);
        }
        finally
        {
            LogBuffer.Clear();
            DeleteTree(root);
        }
    }

    /// <summary>A retry of the same rejected code is checked again, but its report is not logged a second time.</summary>
    [Fact]
    public async Task RepeatedRejectionOfTheSameCodeLogsTheReportOnce()
    {
        var appHost = StudioPlayE2E.AppHost()!;
        var root = Path.Combine(Path.GetTempPath(), $"turian-probe-repeat-{Guid.NewGuid():N}");
        try
        {
            var project = await StudioPlayE2E.CreateProjectAsync(root);
            StudioPlayE2E.WriteScript(project, "Healthy.cs", Guid.NewGuid(), HealthySource);
            using var build = CreateBuild(project, appHost, TimeSpan.FromSeconds(60));
            Assert.Equal(BuildTaskState.Succeeded, (await build.CompileAndLoadAssemblyAsync()).State);

            StudioPlayE2E.WriteScript(project, "FatalOnLoad.cs", Guid.NewGuid(), FatalSource);
            Assert.NotEqual(BuildTaskState.Succeeded, (await build.CompileAndLoadAssemblyAsync()).State);
            LogBuffer.Clear();

            var retry = await build.CompileAndLoadAssemblyAsync();

            Assert.NotEqual(BuildTaskState.Succeeded, retry.State);
            Assert.DoesNotContain(LogBuffer.Snapshot(), static line => line.Text.Contains(
                "Studio keeps the previous scripts", StringComparison.Ordinal));
        }
        finally
        {
            LogBuffer.Clear();
            DeleteTree(root);
        }
    }

    static BuildManager CreateBuild(string project, string appHost, TimeSpan timeout)
    {
        var logger = LogBuffer.Provider.CreateLogger("Project.Build");
        var loaded = SettingsService.Load(project)
            ?? throw new InvalidOperationException("The test project settings could not be loaded.");
        ProjectSettingsLoader.LoadFromSources(loaded);
        return new BuildManager(loaded, logger)
        {
            Probe = new UserCodeProbe(appHost, logger) { Timeout = timeout }.ProbeAsync,
        };
    }

    static void DeleteTree(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
