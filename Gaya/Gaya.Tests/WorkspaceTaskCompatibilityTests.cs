namespace Gaya.Tests;

/// <summary>Protects the task ABI used by independently built language bricks.</summary>
public sealed class WorkspaceTaskCompatibilityTests
{
    /// <summary>Adding dependency support preserves the constructor already referenced by compiled providers.</summary>
    [Fact]
    public void ExistingTaskConstructorRemainsAvailable()
    {
        var constructor = typeof(WorkspaceTask).GetConstructor(
            [typeof(string), typeof(string), typeof(WorkspaceTaskGroup), typeof(ProcessLaunch), typeof(bool)]);

        Assert.NotNull(constructor);
        var launch = new ProcessLaunch("dotnet", ["build"], null, null);
        var task = Assert.IsType<WorkspaceTask>(constructor.Invoke(
            ["build", "Build", WorkspaceTaskGroup.Build, launch, true]));
        Assert.Equal(launch, task.Launch);
        Assert.True(task.IsDefault);
    }
}
