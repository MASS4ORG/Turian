namespace Gaya.TextEditor.Dap.Tests;

/// <summary>Starting debugging: the task before launch, the adapter, failures that end it with a message, and stopping.</summary>
public sealed class DebugControllerStartTests
{
    [Fact]
    public async Task AConfigurationStartsTheAdapterWithItsProgramAndTheSessionRuns()
    {
        await using var rig = new ControllerRig();
        var configuration = ControllerRig.Configuration();
        configuration.Args = ["--fast", "a b"];
        configuration.Env["MODE"] = "debug";
        configuration.Cwd = "${workspaceFolder}/run";
        configuration.StopAtEntry = true;

        await rig.StartAsync(configuration);

        Assert.Equal(DebugPhase.Running, rig.Controller.Phase);
        Assert.True(rig.Controller.IsActive);
        Assert.Equal("Debugging App", rig.Controller.Status);
        var launch = rig.Adapter.RequestsOf("launch").Single().Arguments;
        Assert.Equal("app.dll", launch.GetProperty("program").GetString());
        Assert.Equal(["--fast", "a b"], launch.GetProperty("args").EnumerateArray().Select(static arg => arg.GetString()));
        Assert.Equal("debug", launch.GetProperty("env").GetProperty("MODE").GetString());
        Assert.True(launch.GetProperty("stopAtEntry").GetBoolean());
        Assert.Equal($"{rig.Workspace.RootPath}/run", launch.GetProperty("cwd").GetString());
        Assert.Equal(rig.Controller.LastConfiguration, configuration);
        Assert.Contains(DebugPanelIds.Console, PanelsShown(rig));
    }

    [Fact]
    public async Task AnAttachConfigurationSendsTheProcessId()
    {
        await using var rig = new ControllerRig();
        var configuration = new LaunchConfiguration { Name = "Attach", Type = "fake", Request = "attach", ProcessId = "4242" };

        await rig.StartAsync(configuration);

        Assert.Equal(4242, rig.Adapter.RequestsOf("attach").Single().Arguments.GetProperty("processId").GetInt32());
    }

    [Fact]
    public async Task AnAttachWithoutAProcessIdSaysWhatIsMissingAndStaysIdle()
    {
        await using var rig = new ControllerRig();
        var configuration = new LaunchConfiguration { Name = "Attach", Type = "fake", Request = "attach" };

        await rig.StartAsync(configuration);

        Assert.Equal(DebugPhase.Idle, rig.Controller.Phase);
        Assert.Contains(rig.Controller.Console, static line => line.Category == "important" && line.Text.Contains("process id"));
        Assert.Empty(rig.Adapter.Commands);
    }

    [Fact]
    public async Task TheTaskBeforeLaunchRunsFirstAndItsOutputPanelIsShown()
    {
        await using var rig = new ControllerRig();
        rig.Tasks.Tasks.Add(Build());
        var configuration = ControllerRig.Configuration();
        configuration.PreLaunchTask = "build";

        await rig.StartAsync(configuration);

        Assert.Equal(["build"], rig.Tasks.Ran);
        Assert.Equal(DebugPhase.Running, rig.Controller.Phase);
        Assert.Contains(TaskCommands.PanelId, PanelsShown(rig));
    }

    [Fact]
    public async Task AFailingTaskBeforeLaunchEndsTheStartWithAMessage()
    {
        await using var rig = new ControllerRig();
        rig.Tasks.Tasks.Add(Build());
        rig.Tasks.Result = new TaskResult(1, false);
        var configuration = ControllerRig.Configuration();
        configuration.PreLaunchTask = "build";

        await rig.StartAsync(configuration);

        Assert.Equal(DebugPhase.Idle, rig.Controller.Phase);
        Assert.Empty(rig.Adapter.Commands);
        Assert.Contains(rig.Controller.Console, static line => line.Category == "important"
            && line.Text == "Debugging was not started because the task \"dotnet build App\" failed with exit code 1.");
    }

    static WorkspaceTask Build() => new("build", "dotnet build App", WorkspaceTaskGroup.Build,
        new ProcessLaunch("dotnet", ["build"], null, null));

    [Fact]
    public async Task AStoppedTaskAndAnUnknownTaskEndTheStartToo()
    {
        await using var rig = new ControllerRig();
        var configuration = ControllerRig.Configuration();
        configuration.PreLaunchTask = "missing";

        await rig.StartAsync(configuration);
        Assert.Contains(rig.Controller.Console, static line => line.Text.Contains("\"missing\"") && line.Text.Contains("not defined"));

        rig.Tasks.Tasks.Add(new WorkspaceTask("missing", "build", WorkspaceTaskGroup.Build, new ProcessLaunch("x", [], null, null)));
        rig.Tasks.Result = new TaskResult(null, true);
        await rig.StartAsync(configuration);
        Assert.Contains(rig.Controller.Console, static line => line.Text.EndsWith("was stopped.", StringComparison.Ordinal));
        Assert.Equal(DebugPhase.Idle, rig.Controller.Phase);
    }

    [Fact]
    public async Task ATaskCannotRunInAHostWithoutTasks()
    {
        await using var rig = new ControllerRig(tasks: false);
        var configuration = ControllerRig.Configuration();
        configuration.PreLaunchTask = "build";

        await rig.StartAsync(configuration);

        Assert.Contains(rig.Controller.Console, static line => line.Text.Contains("no tasks"));
        Assert.Equal(DebugPhase.Idle, rig.Controller.Phase);
    }

    [Fact]
    public async Task AnUnknownAdapterAndAnUnavailableOneAreReported()
    {
        await using var rig = new ControllerRig();
        await rig.StartAsync(new LaunchConfiguration { Name = "Other", Type = "nothing", Program = "x" });
        Assert.Contains(rig.Controller.Console, static line => line.Text == "No debug adapter named \"nothing\" is installed.");

        rig.Definition.Available = false;
        await rig.StartAsync();
        Assert.Contains(rig.Controller.Console, static line => line.Text.StartsWith("Fake debugger could not be started", StringComparison.Ordinal));
        Assert.Equal(DebugPhase.Idle, rig.Controller.Phase);
    }

    [Fact]
    public async Task AnAdapterThatRefusesToLaunchEndsTheStartWithItsMessage()
    {
        var adapter = FakeAdapter.Create();
        adapter.On("launch", static _ => throw new FakeFailure("The program cannot be started"));
        await using var rig = new ControllerRig(adapter);

        await rig.StartAsync();

        Assert.Equal(DebugPhase.Idle, rig.Controller.Phase);
        Assert.Contains(rig.Controller.Console, static line => line.Text.Contains("The program cannot be started"));
    }

    [Fact]
    public async Task StartingWhileASessionRunsDoesNothing()
    {
        await using var rig = new ControllerRig();
        await rig.StartAsync();

        await rig.StartAsync(ControllerRig.Configuration("Second"));

        Assert.Single(rig.Adapter.RequestsOf("launch"));
        Assert.Equal("App", rig.Controller.LastConfiguration!.Name);
    }

    [Fact]
    public async Task StoppingEndsTheSessionAndTheAdapterAndGoesIdle()
    {
        await using var rig = new ControllerRig();
        await rig.StartAsync();

        await rig.Controller.StopAsync().WaitAsync(FakeAdapter.Patience, TestContext.Current.CancellationToken);

        Assert.Equal(DebugPhase.Idle, rig.Controller.Phase);
        Assert.False(rig.Controller.IsActive);
        Assert.Null(rig.Controller.Session);
        Assert.True(rig.Adapter.Disposals >= 1);
        Assert.Empty(rig.Controller.Status);
        Assert.Contains(rig.Controller.Console, static line => line.Text == "Debugging ended.");
    }

    [Fact]
    public async Task TheProgramEndingByItselfGoesIdleAndSaysTheExitCode()
    {
        await using var rig = new ControllerRig();
        await rig.StartAsync();

        await rig.Adapter.SendEventAsync("exited", """{"exitCode":3}""");
        await rig.Adapter.SendEventAsync("terminated");
        await ControllerRig.Until(() => rig.Controller.Phase == DebugPhase.Idle);

        Assert.Contains(rig.Controller.Console, line => line.Text == "The program exited with code 3.");
    }

    [Fact]
    public async Task ACrashedAdapterIsReportedAndGoesIdle()
    {
        await using var rig = new ControllerRig();
        await rig.StartAsync();

        rig.Adapter.Crash();
        await ControllerRig.Until(() => rig.Controller.Phase == DebugPhase.Idle);

        Assert.Contains(rig.Controller.Console, line => line.Category == "important");
    }

    [Fact]
    public async Task RestartingStopsAndStartsTheSameConfiguration()
    {
        var first = FakeAdapter.Create();
        var second = FakeAdapter.Create();
        var adapters = new Queue<FakeAdapter>([first, second]);
        var rig = new ControllerRig(first);
        await using (rig)
        {
            var controller = new DebugController(rig.Catalog, rig.Workspace, rig.Configurations, new BreakpointStore(),
                new ExceptionFilterSelection(), rig.Settings, null, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance)
            {
                StartAdapter = (_, _) => adapters.Dequeue(),
            };
            await controller.StartAsync(ControllerRig.Configuration("Again")).WaitAsync(FakeAdapter.Patience, TestContext.Current.CancellationToken);

            await controller.RestartAsync().WaitAsync(FakeAdapter.Patience, TestContext.Current.CancellationToken);

            Assert.Equal(DebugPhase.Running, controller.Phase);
            Assert.Single(second.RequestsOf("launch"));
            Assert.True(first.Disposals >= 1);
            await controller.StopAsync();
        }
    }

    [Fact]
    public async Task OutputOfTheProgramGoesToTheConsoleByCategory()
    {
        await using var rig = new ControllerRig();
        await rig.StartAsync();

        await rig.Adapter.SendEventAsync("output", """{"category":"stdout","output":"hello\r\nworld\n"}""");
        await rig.Adapter.SendEventAsync("output", """{"category":"telemetry","output":"secret"}""");
        await rig.Adapter.SendEventAsync("output", """{"output":"plain"}""");
        await ControllerRig.Until(() => rig.Controller.Console.Any(static line => line.Text == "plain"));

        var lines = rig.Controller.Console.Where(static line => line.Category != "important").ToList();
        Assert.Contains(new ConsoleLine("stdout", "hello"), lines);
        Assert.Contains(new ConsoleLine("stdout", "world"), lines);
        Assert.DoesNotContain(lines, static line => line.Text == "secret");
        Assert.Contains(new ConsoleLine("console", "plain"), lines);
    }

    static IEnumerable<string> PanelsShown(ControllerRig rig)
    {
        rig.Controller.Update();
        return rig.Shell.ReceivedCalls().Where(static call => call.GetMethodInfo().Name == nameof(IShellHost.ShowPanel))
            .Select(static call => (string)call.GetArguments()[0]!);
    }
}
