namespace Gaya.Tests;

/// <summary>The command line names what to open as a leading path or as <c>--project</c>, and other modes stay recognizable.</summary>
public sealed class LaunchArgumentsTests
{
    /// <summary>A leading argument that is not an option is the target and leaves the options at the front.</summary>
    [Fact]
    public void LeadingPathIsTheTarget()
    {
        var rest = LaunchArguments.Split(["./", "--script", "run.json"], out var target);

        Assert.Equal("./", target);
        Assert.Equal(["--script", "run.json"], rest);
    }

    /// <summary>A command line that starts with an option has no leading target and is returned as it was.</summary>
    [Theory]
    [InlineData("--dump", "out.png")]
    [InlineData("--script", "run.json")]
    [InlineData("--project", "/p")]
    public void OptionFirstMeansNoLeadingTarget(string option, string value)
    {
        var rest = LaunchArguments.Split([option, value], out var target);

        Assert.Null(target);
        Assert.Equal([option, value], rest);
    }

    /// <summary>An empty command line and an empty first argument name nothing.</summary>
    [Fact]
    public void EmptyArgumentsNameNothing()
    {
        Assert.Empty(LaunchArguments.Split([], out var none));
        Assert.Null(none);
        Assert.Equal([""], LaunchArguments.Split([""], out var blank));
        Assert.Null(blank);
        Assert.Throws<ArgumentNullException>(static () => LaunchArguments.Split(null!, out _));
    }

    /// <summary>A leading path and the <c>--project</c> value are the same target.</summary>
    [Fact]
    public void PositionalAndProjectAliasAgree()
    {
        Assert.Equal("/work", LaunchArguments.Target(["/work", "--log-level", "Debug"]));
        Assert.Equal("/work", LaunchArguments.Target(["--log-level", "Debug", "--project", "/work"]));
    }

    /// <summary>The leading path wins over <c>--project</c>, and a dangling <c>--project</c> names nothing.</summary>
    [Fact]
    public void LeadingPathWinsAndDanglingProjectNamesNothing()
    {
        Assert.Equal("/first", LaunchArguments.Target(["/first", "--project", "/second"]));
        Assert.Null(LaunchArguments.Target(["--project"]));
        Assert.Null(LaunchArguments.Target([]));
    }

    /// <summary>The headless modes name no target, so they open nothing on their own.</summary>
    [Fact]
    public void HeadlessModesNameNoTarget()
    {
        Assert.Null(LaunchArguments.Target(["--dump", "out.png", "800x600"]));
        Assert.Null(LaunchArguments.Target(["--script", "run.json"]));
        Assert.Equal("/p", LaunchArguments.Target(["--script", "run.json", "--project", "/p"]));
        Assert.Equal("/p", LaunchArguments.Target(["/p", "--dump", "out.png"]));
    }

    /// <summary>A new window gets the target first, then the options of this process without its own target.</summary>
    [Fact]
    public void NewWindowArgumentsPutTheTargetFirst()
    {
        var arguments = HostProcess.BuildArguments("/app/Studio",
            ["Studio.dll", "/old", "--log-level", "Debug", "--scene", "s", "--guarded"], "/new");

        Assert.Equal(["/new", "--log-level", "Debug", "--guarded"], arguments);
    }

    /// <summary>The options that name a target or a headless task are not carried over, with their values.</summary>
    [Fact]
    public void NewWindowDropsTargetAndHeadlessOptions()
    {
        var arguments = HostProcess.BuildArguments("/app/Studio",
            ["Studio.dll", "--project", "/old", "--dump", "x.png", "--script", "s.json", "--keep"], "/new");

        Assert.Equal(["/new", "--keep"], arguments);
    }

    /// <summary>Under the dotnet host the program path comes first, so the new process finds its program.</summary>
    [Fact]
    public void NewWindowUnderDotnetStartsWithTheProgram()
    {
        var arguments = HostProcess.BuildArguments("/usr/bin/dotnet", ["/app/Studio.dll", "/old"], "/new");

        Assert.Equal(["/app/Studio.dll", "/new"], arguments);
    }
}
