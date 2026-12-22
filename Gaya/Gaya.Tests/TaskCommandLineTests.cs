namespace Gaya.Tests;

/// <summary>Task file variables are replaced or refused, and shell command lines keep arguments as data.</summary>
[Collection(SerialTests.Name)]
public sealed class TaskCommandLineTests
{
    static readonly string Root = Path.Combine(Path.GetTempPath(), "gaya work space");

    /// <summary>The braced variables name the workspace, its folder name, the separator and the environment.</summary>
    [Fact]
    public void BracedVariablesAreReplaced()
    {
        Environment.SetEnvironmentVariable("GAYA_TASK_VARIABLE", "from-env");

        var text = TaskVariables.Expand("${workspaceFolder}|${workspaceFolderBasename}|${pathSeparator}${/}|"
                                        + "${env:GAYA_TASK_VARIABLE}|${env:GAYA_TASK_NO_SUCH}|$plain",
            Root, TaskVariableDialect.Braced, out var error);

        Assert.Null(error);
        var separator = Path.DirectorySeparatorChar;
        Assert.Equal($"{Root}|gaya work space|{separator}{separator}|from-env||$plain", text);
    }

    /// <summary>A variable that needs an open editor, a prompt or a command is an error, never an empty string.</summary>
    [Theory]
    [InlineData("${file}")]
    [InlineData("${input:version}")]
    [InlineData("${command:pick}")]
    [InlineData("${workspaceFolder:other}")]
    [InlineData("${env:}")]
    [InlineData("--out ${workspaceFolder")]
    public void UnsupportedBracedVariablesAreErrors(string text)
    {
        var result = TaskVariables.Expand(text, Root, TaskVariableDialect.Braced, out var error);

        Assert.NotNull(error);
        Assert.Equal(text, result);
    }

    /// <summary>Zed's worktree root is replaced in both spellings; shell variables stay for the shell.</summary>
    [Fact]
    public void ZedWorktreeRootIsReplacedAndShellVariablesAreKept()
    {
        var text = TaskVariables.Expand("$ZED_WORKTREE_ROOT/a ${ZED_WORKTREE_ROOT}/b $HOME ${PATH}", Root,
            TaskVariableDialect.Zed, out var error);

        Assert.Null(error);
        Assert.Equal($"{Root}/a {Root}/b $HOME ${{PATH}}", text);
    }

    /// <summary>The other Zed variables describe an open file or custom values, which tasks here cannot supply.</summary>
    [Theory]
    [InlineData("$ZED_FILE")]
    [InlineData("${ZED_SELECTED_TEXT:none}")]
    [InlineData("$ZED_CUSTOM_thing")]
    public void OtherZedVariablesAreErrors(string text)
    {
        TaskVariables.Expand(text, Root, TaskVariableDialect.Zed, out var error);

        Assert.NotNull(error);
    }

    /// <summary>Shell arguments are quoted so that spaces, quotes and operators cannot become syntax.</summary>
    [Fact]
    public void ShellQuotingKeepsArgumentsAsData()
    {
        Assert.Equal("plain-1.0/x", TaskShellLine.QuoteSh("plain-1.0/x"));
        Assert.Equal("'a b'", TaskShellLine.QuoteSh("a b"));
        Assert.Equal("'it'\\''s'", TaskShellLine.QuoteSh("it's"));
        Assert.Equal("'; rm -rf /'", TaskShellLine.QuoteSh("; rm -rf /"));
        Assert.Equal("''", TaskShellLine.QuoteSh(string.Empty));
        Assert.Equal("plain\\path", TaskShellLine.QuotePowerShell("plain\\path"));
        Assert.Equal("'a b'", TaskShellLine.QuotePowerShell("a b"));
        Assert.Equal("'it''s'", TaskShellLine.QuotePowerShell("it's"));
        Assert.Equal("'\u2018\u2018 & calc'", TaskShellLine.QuotePowerShell("\u2018 & calc"));
        Assert.Equal("'$(calc)'", TaskShellLine.QuotePowerShell("$(calc)"));
        Assert.Equal("'a,b'", TaskShellLine.QuotePowerShell("a,b"));
        Assert.Equal("''", TaskShellLine.QuotePowerShell(string.Empty));
    }

    /// <summary>The command is the user's text; a quoted PowerShell program is called, not printed.</summary>
    [Fact]
    public void TheCommandStaysAsWrittenAndAQuotedProgramIsCalled()
    {
        Assert.Equal("echo hi && dotnet 'a b'", TaskShellLine.Line("echo hi && dotnet", ["a b"], windows: true));
        Assert.Equal("& \"C:\\Program Files\\x.exe\" y",
            TaskShellLine.Line("\"C:\\Program Files\\x.exe\"", ["y"], windows: true));
        Assert.Equal("\"/opt/x y/run\" z", TaskShellLine.Line("\"/opt/x y/run\"", ["z"], windows: false));
    }

    /// <summary>The launch names the shell, passes the folder and the environment and keeps the line one argument.</summary>
    [Fact]
    public void TheShellLaunchIsOneProcessWithOneLine()
    {
        var environment = new Dictionary<string, string> { ["A"] = "b" };

        var windows = TaskShellLine.Create("tool", ["x y"], Root, environment, windows: true);
        var posix = TaskShellLine.Create("tool", ["x y"], Root, environment, windows: false);

        Assert.Equal("powershell.exe", windows.FileName);
        Assert.Equal(["-NoProfile", "-NonInteractive", "-Command"], windows.Arguments.Take(3));
        Assert.EndsWith("tool 'x y'", windows.Arguments[3], StringComparison.Ordinal);
        Assert.Equal("sh", posix.FileName);
        Assert.Equal(["-c", "tool 'x y'"], posix.Arguments);
        Assert.Equal(Root, posix.WorkingDirectory);
        Assert.Same(environment, posix.Environment);
    }

    /// <summary>Arguments with spaces, quotes, operators and expansions reach a real shell as separate plain values.</summary>
    [Fact]
    public async Task ArgumentsReachARealShellUnchanged()
    {
        string[] arguments =
        [
            "a b", "it's", "say \"hi\"", "$HOME", "$(echo injected)", "; echo injected", "&& echo injected",
            "`echo injected`", "\u2018smart\u2019", "*", "back\\slash",
        ];
        var command = OperatingSystem.IsWindows() ? "& { foreach ($a in $args) { \"[$a]\" } }"
            : "printf '[%s]\\n'";
        var launch = TaskShellLine.Create(command, arguments, null, null);
        var runner = new TaskRunner(NullLogger.Instance);
        try
        {
            var run = runner.Start(TaskTestProcesses.Define("shell", launch));
            await TaskTestProcesses.Finished(run);

            Assert.Equal(0, run.ExitCode);
            Assert.Equal(arguments.Select(static argument => $"[{argument}]"),
                run.Lines().Select(static line => line.Text.TrimEnd('\r', '\n')));
        }
        finally
        {
            runner.Dispose();
        }
    }
}
