using System.Diagnostics;

namespace Gaya.TextEditor.Dap.Tests;

/// <summary>Debugs a real program under a real netcoredbg when the environment variable <c>GAYA_NETCOREDBG</c> names its
/// executable and a .NET SDK builds the program.</summary>
public sealed class NetcoredbgIntegrationTests : IDisposable
{
    const string Source = """
        var a = 2;
        var b = a * 3;
        var c = a + b;
        Console.WriteLine($"c is {c}");
        return 7;
        """;

    readonly string folder = Path.Combine(Path.GetTempPath(), $"gaya-netcoredbg-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try
        {
            Directory.Delete(folder, true);
        }
        catch (IOException)
        {
            // A process that has not released its folder yet leaves it to the temp cleanup.
        }
    }

    [Fact]
    public async Task AProgramStopsAtABreakpointIsInspectedAndSteppedAndExitsUnderNetcoredbg()
    {
        var debugger = Environment.GetEnvironmentVariable("GAYA_NETCOREDBG");
        Assert.SkipWhen(string.IsNullOrEmpty(debugger) || !File.Exists(debugger), "GAYA_NETCOREDBG does not name netcoredbg.");
        var (dll, source) = await BuildAsync();
        var breakpoints = new BreakpointStore();
        var line = breakpoints.Add(source, 2);
        var stops = new List<DapStoppedEvent>();
        var output = new List<string>();
        var changed = new List<IReadOnlyList<string>>();
        await using var session = new DebugSession(
            DebugAdapterProcess.Start(new DebugAdapterLaunch(debugger!, ["--interpreter=vscode"])),
            new DebugSessionOptions
            {
                AdapterId = "coreclr",
                Configuration = new JsonObject
                {
                    ["program"] = dll,
                    ["cwd"] = Path.GetDirectoryName(dll),
                    ["stopAtEntry"] = false,
                },
            },
            breakpoints);
        session.Stopped += stops.Add;
        session.Output += text => output.Add(text.Text);
        session.BreakpointsChanged += changed.Add;

        try
        {
            await session.StartAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        }
        catch (Exception e)
        {
            throw new InvalidOperationException(string.Join('\n', output) + "\n" + e.Message, e);
        }

        await StopsAsync(stops, 1);

        Assert.Equal("breakpoint", stops[0].Reason);
        Assert.Equal(DebugSessionState.Stopped, session.State);
        Assert.True(breakpoints.Find(line.Id)!.Verified);
        var frame = await TopFrameAsync(session);
        Assert.Equal(2, frame.Line);
        Assert.Equal(Path.GetFullPath(source), Path.GetFullPath(frame.Source!.Path!), StringComparer.OrdinalIgnoreCase);

        var scopes = await session.GetScopesAsync(frame.Id, TestContext.Current.CancellationToken);
        var locals = await session.GetVariablesAsync(scopes[0].VariablesReference, TestContext.Current.CancellationToken);
        Assert.Equal("2", locals.Single(variable => variable.Name == "a").Value);
        Assert.Contains(locals, variable => variable.Name == "b");
        Assert.Equal("10", (await session.EvaluateAsync("a * 5", frame.Id, cancellation: TestContext.Current.CancellationToken)).Result);

        await session.NextAsync(cancellation: TestContext.Current.CancellationToken);
        await StopsAsync(stops, 2);
        Assert.Equal("step", stops[1].Reason);
        var next = await TopFrameAsync(session);
        Assert.Equal(3, next.Line);
        Assert.Equal("6", (await session.EvaluateAsync("b", next.Id, EvaluateContext.Watch, TestContext.Current.CancellationToken)).Result);

        await session.ContinueAsync(cancellation: TestContext.Current.CancellationToken);
        await session.Ended.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        Assert.Equal(7, session.ExitCode);
        Assert.Contains(output, text => text.Contains("c is 8", StringComparison.Ordinal));
        Assert.Equal(DebugSessionState.Terminated, session.State);
        Assert.Null(session.TerminationReason);
    }

    [Fact]
    public async Task TheControllerDebugsAProgramTheWayThePanelsDoUnderNetcoredbg()
    {
        var debugger = Environment.GetEnvironmentVariable("GAYA_NETCOREDBG");
        Assert.SkipWhen(string.IsNullOrEmpty(debugger) || !File.Exists(debugger), "GAYA_NETCOREDBG does not name netcoredbg.");
        var (dll, source) = await BuildAsync();
        var definition = new NetcoredbgDefinition(debugger!);
        var catalog = new Catalog();
        catalog.Register(definition);
        var workspace = new Workspace { RootPath = folder };
        var settings = new DebugSettings();
        var configurations = new LaunchConfigurations(settings, null, catalog, workspace, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
        var tasks = new FakeTasks();
        tasks.Tasks.Add(new WorkspaceTask("build", "build", WorkspaceTaskGroup.Build, new ProcessLaunch("dotnet", ["build"], null, null)));
        await using var controller = new DebugController(catalog, workspace, configurations, new BreakpointStore(),
            new ExceptionFilterSelection(), settings, null, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance)
        {
            Tasks = tasks,
            Executor = tasks,
        };
        controller.Breakpoints.Add(source, 2);
        controller.AddWatch("a + 100");

        await controller.StartAsync(new LaunchConfiguration
        {
            Name = "App",
            Type = "coreclr",
            Program = dll,
            Cwd = folder,
            PreLaunchTask = "build",
        }).WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        await Until(() => controller.IsStopped && controller.Scopes.Count > 0, "the stop at the breakpoint");

        Assert.Equal(["build"], tasks.Ran);
        Assert.Equal(new ExecutionLocation(Path.GetFullPath(source), 2, controller.Execution!.Value.Column), controller.Execution);
        Assert.True(controller.Breakpoints.All().Single().Verified);
        var locals = controller.Scopes[0];
        controller.LoadChildren(locals);
        await Until(() => locals.Children is not null, "the locals");
        Assert.Equal("2", locals.Children!.Single(variable => variable.Name == "a").Value);
        await Until(() => controller.Watches[0].Value is not null, "the watch");
        Assert.Equal("102", controller.Watches[0].Value);
        await controller.EvaluateInConsoleAsync("a * 7");
        Assert.Equal(new ConsoleLine("result", "14"), controller.Console[^1]);

        await controller.StepOverAsync();
        await Until(() => controller.IsStopped && controller.Execution?.Line == 3, "the step to line 3");
        Assert.Equal("step", controller.StopSummary);
        await Until(() => controller.Watches[0].Value is not null && controller.Scopes.Count > 0, "the watches again");

        await controller.ContinueAsync();
        await Until(() => !controller.IsActive, "the program to end");
        Assert.Contains(controller.Console, line => line.Text.Contains("c is 8", StringComparison.Ordinal));
        Assert.Contains(controller.Console, line => line.Text == "The program exited with code 7.");
        Assert.Contains(controller.Console, line => line.Text == "Debugging ended.");
    }

    static async Task Until(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(60);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"Never happened: {what}.");
            await Task.Delay(10);
        }
    }

    sealed class NetcoredbgDefinition(string executable) : DebugAdapterDefinition
    {
        public override string Id => "coreclr";

        public override string DisplayName => "netcoredbg";

        public override IReadOnlyList<string> LanguageIds => ["csharp"];

        public override Task<ProcessLaunch?> ResolveAsync(DebugAdapterContext context, CancellationToken cancellation) =>
            Task.FromResult<ProcessLaunch?>(new ProcessLaunch(executable, ["--interpreter=vscode"], null, null));
    }

    static async Task StopsAsync(List<DapStoppedEvent> stops, int count)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(60);
        while (stops.Count < count)
        {
            Assert.True(DateTime.UtcNow < deadline, "The program never stopped.");
            await Task.Delay(10);
        }
    }

    static async Task<DapStackFrame> TopFrameAsync(DebugSession session)
    {
        var threads = await session.GetThreadsAsync();
        var thread = session.StoppedThreadId ?? threads[0].Id;
        return (await session.GetStackTraceAsync(thread)).StackFrames[0];
    }

    async Task<(string Dll, string Source)> BuildAsync()
    {
        Directory.CreateDirectory(folder);
        var source = Path.Combine(folder, "Program.cs");
        await File.WriteAllTextAsync(Path.Combine(folder, "App.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
                <Optimize>false</Optimize>
              </PropertyGroup>
            </Project>
            """);
        await File.WriteAllTextAsync(source, Source);
        using var build = Process.Start(new ProcessStartInfo("dotnet", ["build", folder, "--nologo", "-v:q", "-o", Path.Combine(folder, "out")])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        })!;
        var text = await build.StandardOutput.ReadToEndAsync();
        await build.WaitForExitAsync();
        Assert.True(build.ExitCode == 0, text);
        return (Path.Combine(folder, "out", "App.dll"), source);
    }
}
