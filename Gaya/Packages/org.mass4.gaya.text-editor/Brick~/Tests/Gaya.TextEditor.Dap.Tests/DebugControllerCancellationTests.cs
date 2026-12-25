using Microsoft.Extensions.Logging.Abstractions;

namespace Gaya.TextEditor.Dap.Tests;

/// <summary>Cancelled launches cannot create adapters or change the session that replaced them.</summary>
public sealed class DebugControllerCancellationTests
{
    /// <summary>A late build result belongs to its cancelled launch, including a failure from an uncancellable build.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LateBuildResultDoesNotEndTheReplacementSession(bool fails)
    {
        await using var rig = new ControllerRig();
        var build = new WorkspaceTask("build", "Build", WorkspaceTaskGroup.Build,
            new ProcessLaunch("unused", [], null, null));
        rig.Tasks.Tasks.Add(build);
        var pending = new TaskCompletionSource<TaskResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var executor = Substitute.For<ITaskExecutor>();
        executor.RunAsync(build, Arg.Any<CancellationToken>()).Returns(pending.Task);
        var starts = 0;
        await using var controller = new DebugController(rig.Catalog, rig.Workspace, rig.Configurations,
            new BreakpointStore(), new ExceptionFilterSelection(), rig.Settings, null, NullLogger.Instance)
        {
            Tasks = rig.Tasks,
            Executor = executor,
            StartAdapter = (_, _) =>
            {
                starts++;
                return rig.Adapter;
            },
        };
        var first = ControllerRig.Configuration("Cancelled");
        first.PreLaunchTask = build.Id;
        var starting = controller.StartAsync(first);
        Assert.Equal(DebugPhase.Starting, controller.Phase);

        await controller.StopAsync().WaitAsync(FakeAdapter.Patience, TestContext.Current.CancellationToken);
        await controller.StartAsync(ControllerRig.Configuration("Replacement")).WaitAsync(FakeAdapter.Patience, TestContext.Current.CancellationToken);
        var replacement = controller.Session;
        if (fails)
        {
            pending.SetException(new InvalidOperationException("Late build failure"));
        }
        else
        {
            pending.SetResult(new TaskResult(0, false));
        }

        await starting.WaitAsync(FakeAdapter.Patience, TestContext.Current.CancellationToken);

        Assert.Equal(1, starts);
        Assert.Same(replacement, controller.Session);
        Assert.Equal(DebugPhase.Running, controller.Phase);
        Assert.Equal("Debugging Replacement", controller.Status);
        Assert.Equal(0, rig.Adapter.Disposals);
        Assert.DoesNotContain(controller.Console, static line => line.Text.Contains("Late build failure"));
    }

    /// <summary>Disposed controllers stop observing workspace breakpoints and reject another launch.</summary>
    [Fact]
    public async Task DisposedControllerReleasesSubscriptionsAndRejectsLaunch()
    {
        await using var rig = new ControllerRig();
        await rig.Controller.DisposeAsync();
        var version = rig.Controller.Version;

        rig.Controller.Breakpoints.Add(Path.GetFullPath("source.cs"), 1);
        rig.Controller.ExceptionFilters.Offer([new DapExceptionBreakpointsFilter("all", "All", true)]);

        Assert.Equal(version, rig.Controller.Version);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => rig.Controller.StartAsync(ControllerRig.Configuration()));
    }

    /// <summary>An adapter that reports already-closed streams during shutdown still leaves the controller idle.</summary>
    [Fact]
    public async Task AlreadyClosedAdapterDoesNotLeaveShutdownStuck()
    {
        await using var rig = new ControllerRig();
        var transport = new ClosedTransport(rig.Adapter);
        await using var controller = new DebugController(rig.Catalog, rig.Workspace, rig.Configurations,
            new BreakpointStore(), new ExceptionFilterSelection(), rig.Settings, null, NullLogger.Instance)
        {
            StartAdapter = (_, _) => transport,
        };
        await controller.StartAsync(ControllerRig.Configuration()).WaitAsync(FakeAdapter.Patience, TestContext.Current.CancellationToken);

        await controller.StopAsync().WaitAsync(FakeAdapter.Patience, TestContext.Current.CancellationToken);

        Assert.Equal(DebugPhase.Idle, controller.Phase);
        Assert.Null(controller.Session);
        Assert.True(rig.Adapter.Disposals > 0);
    }

    sealed class ClosedTransport(FakeAdapter adapter) : IDebugAdapterTransport
    {
        /// <inheritdoc />
        public Stream Input => adapter.Input;

        /// <inheritdoc />
        public Stream Output => adapter.Output;

        /// <inheritdoc />
        public Task Exited => adapter.Exited;

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            await adapter.DisposeAsync();
            throw new ObjectDisposedException("adapter");
        }
    }
}
