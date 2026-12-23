namespace Gaya.Ai.Tests;

/// <summary>Tests of program.</summary>
public sealed class ProgramTests
{
    /// <summary>Splits command lines and removes claude variables.</summary>
    [Fact]
    public void SplitsCommandLinesAndRemovesClaudeVariables()
    {
        Assert.Equal(["a", "b c", "", "d"], ProgramLocator.Split(" a \"b c\" ''  d "));
        var environment = new Dictionary<string, string?>
        {
            ["CLAUDECODE"] = "1",
            ["CLAUDE_CODE_X"] = "1",
            ["ANTHROPIC_API_KEY"] = "k",
        };

        ProcessLines.RemoveClaudeVariables(environment);

        Assert.Equal(["ANTHROPIC_API_KEY"], environment.Keys);
    }

    /// <summary>Talks to a real process and kills it.</summary>
    [Fact]
    public async Task TalksToARealProcessAndKillsIt()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Uses cat.");
        var cancel = TestContext.Current.CancellationToken;
        await using var lines = new ProcessLines(new ProcessLaunch(ProgramLocator.Find("cat", null)!, [], null, null));

        await lines.WriteLineAsync("{\"a\":\"é\"}", cancel);

        Assert.Equal("{\"a\":\"é\"}", await lines.ReadLineAsync(cancel));
    }

    /// <summary>What the user set for an agent reaches its program, and no other one.</summary>
    [Fact]
    public async Task OptionsReachTheProgram()
    {
        var program = ProgramLocator.Find(OperatingSystem.IsWindows() ? "cmd" : "sh", null)!;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var settings = new AiSettings();
        settings.Change("claude", o => o with
        {
            Program = program,
            Home = "~/work-claude",
            Arguments = "--verbose --name \"a b\"",
            Environment = new Dictionary<string, string> { ["PROXY"] = "local" },
        });
        var computer = new FakeComputer(static (lines, _) => lines.End());
        var providers = AgentProviders.Create(settings, computer.Host);

        foreach (var provider in providers.Take(2))
        {
            await provider.GetStatusAsync(TestContext.Current.CancellationToken);
        }

        var (claude, codex) = (computer.Started[0].Launch, computer.Started[1].Launch);
        Assert.Equal(program, claude.FileName);
        Assert.Equal(["--verbose", "--name", "a b"], claude.Arguments.TakeLast(3));
        Assert.Equal((home + "/work-claude", "local"),
            (claude.Environment!["CLAUDE_CONFIG_DIR"], claude.Environment["PROXY"]));
        Assert.Equal(("/fake/codex", null), (codex.FileName, codex.Environment));
    }

    /// <summary>A sign-out is offered where a sign-in is a login command.</summary>
    [Fact]
    public void SignOutFollowsFromSignIn()
    {
        var status = new AgentStatus(AgentAvailability.Ready) { SignIn = new("claude", ["auth", "login"], null, null) };

        Assert.Equal(["auth", "logout"], status.SignOut!.Arguments);
        Assert.Null(new AgentStatus(AgentAvailability.Ready).SignOut);
    }

    /// <summary>Markdown marks are found where they are typed, code first.</summary>
    [Theory]
    [InlineData("a **b** c", "bold 2 5")]
    [InlineData("`**x**` *y*", "code 0 7|italic 8 3")]
    [InlineData("# T\n> q\n- i", "heading 0 3|quote 4 3|mark 8 1")]
    [InlineData("```cs\n*a*\n```\n~~s~~", "code 0 13|struck 14 5")]
    [InlineData("snake_case_name 2 * 3 * 4", "")]
    public void FindsMarkdown(string text, string expected) => Assert.Equal(expected,
        string.Join('|', MessageFormat.Find(text).Select(static m => $"{m.Kind} {m.Start} {m.Length}")));

    /// <summary>Custom agents become providers.</summary>
    [Fact]
    public void CustomAgentsBecomeProviders()
    {
        var settings = new AiSettings { CustomAgents = [new("Mine", "my-agent --acp"), new("Empty", " ")] };

        var ids = AgentProviders.Create(settings).Select(static p => p.Id);

        Assert.Equal(["claude", "codex", "opencode", "gemini", "copilot", "acp:Mine"], ids);
    }
}
