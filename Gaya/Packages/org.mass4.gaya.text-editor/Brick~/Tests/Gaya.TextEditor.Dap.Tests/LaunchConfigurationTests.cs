using Microsoft.Extensions.Logging.Abstractions;

namespace Gaya.TextEditor.Dap.Tests;

/// <summary>Launch configurations: reading templates, building the adapter's properties and offering what to pick.</summary>
public sealed class LaunchConfigurationTests
{
    [Fact]
    public void ATemplateBecomesAConfigurationWithTheExtrasKept()
    {
        var template = new DebugConfigurationTemplate("Template name", "launch", new JsonObject
        {
            ["type"] = "coreclr",
            ["program"] = "${workspaceFolder}/bin/App.dll",
            ["args"] = new JsonArray("a", 3),
            ["cwd"] = "${workspaceFolder}",
            ["env"] = new JsonObject { ["A"] = "1", ["N"] = 2 },
            ["stopAtEntry"] = true,
            ["preLaunchTask"] = "build",
            ["justMyCode"] = false,
        });

        var configuration = LaunchConfiguration.FromTemplate(template, "other");

        Assert.Equal(("Template name", "coreclr", "launch"), (configuration.Name, configuration.Type, configuration.Request));
        Assert.Equal("${workspaceFolder}/bin/App.dll", configuration.Program);
        Assert.Equal(["a", "3"], configuration.Args);
        Assert.Equal("${workspaceFolder}", configuration.Cwd);
        Assert.Equal(new Dictionary<string, string> { ["A"] = "1", ["N"] = "2" }, configuration.Env);
        Assert.True(configuration.StopAtEntry);
        Assert.Equal("build", configuration.PreLaunchTask);
        Assert.False((bool)configuration.Extra!["justMyCode"]!);
        Assert.Single(configuration.Extra);
    }

    [Fact]
    public void ATemplateWithoutNamesTakesTheTemplatesAndTheAdapters()
    {
        var template = new DebugConfigurationTemplate(".NET attach", "attach", new JsonObject { ["processId"] = "${command:pickProcess}" });

        var configuration = LaunchConfiguration.FromTemplate(template, "coreclr");

        Assert.Equal((".NET attach", "coreclr", "attach"), (configuration.Name, configuration.Type, configuration.Request));
        Assert.True(configuration.IsAttach);
        Assert.Equal("${command:pickProcess}", configuration.ProcessId);
        Assert.Null(configuration.Extra);
    }

    [Fact]
    public void TheAdapterGetsThePropertiesWithTheWorkspaceVariablesFilledIn()
    {
        var configuration = new LaunchConfiguration
        {
            Name = "App",
            Type = "coreclr",
            Program = "${workspaceFolder}/bin/${workspaceFolderBasename}.dll",
            Args = ["--root", "${workspaceFolder}"],
            Cwd = "${workspaceFolder}",
            Env = { ["HOME2"] = "${userHome}", ["PATHSEP"] = "${pathSeparator}", ["KEPT"] = "${unknown}" },
            Extra = new JsonObject { ["options"] = new JsonObject { ["dir"] = "${workspaceFolder}/x" } },
        };
        Environment.SetEnvironmentVariable("GAYA_DEBUG_TEST", "value");
        configuration.Env["FROM_ENV"] = "${env:GAYA_DEBUG_TEST}";

        var sent = configuration.ToAdapterConfiguration("/work/space");

        Assert.Equal("/work/space/bin/space.dll", (string?)sent["program"]);
        Assert.Equal(["--root", "/work/space"], sent["args"]!.AsArray().Select(static node => (string?)node));
        Assert.Equal("/work/space", (string?)sent["cwd"]);
        Assert.Equal("/work/space/x", (string?)sent["options"]!["dir"]);
        Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), (string?)sent["env"]!["HOME2"]);
        Assert.Equal(Path.DirectorySeparatorChar.ToString(), (string?)sent["env"]!["PATHSEP"]);
        Assert.Equal("${unknown}", (string?)sent["env"]!["KEPT"]);
        Assert.Equal("value", (string?)sent["env"]!["FROM_ENV"]);
        Assert.Equal(("App", "coreclr", "launch", false), ((string?)sent["name"], (string?)sent["type"], (string?)sent["request"],
            (bool)sent["stopAtEntry"]!));
        Assert.Equal("${workspaceFolder}/bin/${workspaceFolderBasename}.dll", configuration.Program);
    }

    [Fact]
    public void EmptyPropertiesAreLeftOutAndAnAttachNeedsANumericProcessId()
    {
        var launch = new LaunchConfiguration { Name = "A", Type = "t" }.ToAdapterConfiguration(string.Empty);
        Assert.False(launch.ContainsKey("program"));
        Assert.False(launch.ContainsKey("args"));
        Assert.False(launch.ContainsKey("env"));
        Assert.False(launch.ContainsKey("processId"));

        var attach = new LaunchConfiguration { Name = "B", Type = "t", Request = "Attach", ProcessId = "12" };
        Assert.Equal(12, (int?)attach.ToAdapterConfiguration(string.Empty)["processId"]);
        attach.ProcessId = "${command:pickProcess}";
        Assert.Throws<InvalidOperationException>(() => attach.ToAdapterConfiguration(string.Empty));
    }

    [Fact]
    public void ACloneSharesNothing()
    {
        var original = new LaunchConfiguration
        {
            Name = "A",
            Args = ["x"],
            Env = { ["k"] = "v" },
            Extra = new JsonObject { ["o"] = 1 },
        };

        var copy = original.Clone();
        copy.Args.Add("y");
        copy.Env["k"] = "w";
        copy.Extra!["o"] = 2;

        Assert.Equal(["x"], original.Args);
        Assert.Equal("v", original.Env["k"]);
        Assert.Equal(1, (int?)original.Extra!["o"]);
    }

    [Fact]
    public void TheSettingsPageRoundTripsThroughJsonTheWayTheWorkspaceKeepsIt()
    {
        var settings = new DebugSettings
        {
            Configurations = [new LaunchConfiguration { Name = "A", Type = "t", Args = ["1"], Extra = new JsonObject { ["o"] = 1 } }],
            Selected = "A",
            Breakpoints = [new PersistedBreakpoint("/a/b.cs", 4, Condition: "x > 1")],
            ExceptionFilters = ["all"],
            Watches = ["w"],
        };

        var json = JsonSerializer.Serialize(settings);
        var back = JsonSerializer.Deserialize<DebugSettings>(json)!;

        Assert.Equal("A", back.Configurations[0].Name);
        Assert.Equal(["1"], back.Configurations[0].Args);
        Assert.Equal(1, (int?)back.Configurations[0].Extra!["o"]);
        Assert.Equal(new PersistedBreakpoint("/a/b.cs", 4, Condition: "x > 1"), back.Breakpoints[0]);
        Assert.Equal(["all"], back.ExceptionFilters);
        Assert.Equal(["w"], back.Watches);
        Assert.Equal(DebugSettings.PageId, typeof(DebugSettings).GetCustomAttributes(typeof(EditorSettingAttribute), false)
            .Cast<EditorSettingAttribute>().Single().Id);
    }

    [Theory]
    [InlineData("", new string[0])]
    [InlineData("a b  c", new[] { "a", "b", "c" })]
    [InlineData("\"a b\" c", new[] { "a b", "c" })]
    [InlineData("x \"\" y", new[] { "x", "", "y" })]
    [InlineData("  lead\ttab ", new[] { "lead", "tab" })]
    public void ArgumentsSplitLikeACommandLine(string line, string[] expected) =>
        Assert.Equal(expected, ArgumentText.Split(line));

    [Fact]
    public void ArgumentsJoinIntoALineThatSplitsBack()
    {
        string[] arguments = ["plain", "with space", "", "tab\there"];

        var line = ArgumentText.Join(arguments);

        Assert.Equal("plain \"with space\" \"\" \"tab\there\"", line);
        Assert.Equal(arguments, ArgumentText.Split(line));
    }
}

/// <summary>The configurations the user can pick, from the workspace or from the adapters.</summary>
public sealed class LaunchConfigurationsTests : IDisposable
{
    readonly Catalog catalog = new();
    readonly FakeDefinition definition = new();
    readonly DebugSettings settings = new();
    readonly FakeEditorSettings editor = new();
    readonly Workspace workspace = new();
    readonly LaunchConfigurations configurations;

    public LaunchConfigurationsTests()
    {
        catalog.Register(definition);
        configurations = new LaunchConfigurations(settings, editor, catalog, workspace, NullLogger.Instance);
    }

    public void Dispose() => configurations.Dispose();

    static DebugConfigurationTemplate Template(string name) =>
        new(name, "launch", new JsonObject { ["program"] = name + ".dll" });

    [Fact]
    public async Task WithoutSavedConfigurationsTheAdaptersSuggestTheirsGeneratedOnesFirst()
    {
        definition.Suggestions.Add(Template("Generated"));
        definition.Fixed.Add(Template("Fixed"));
        definition.Fixed.Add(Template("Generated"));

        await configurations.RefreshAsync();

        Assert.Equal(["Generated", "Fixed"], configurations.Suggested.Select(static configuration => configuration.Name));
        Assert.Equal(configurations.Suggested, configurations.Available);
        Assert.All(configurations.Suggested, static configuration => Assert.Equal("fake", configuration.Type));
        Assert.Equal("Generated", configurations.Selected!.Name);
        Assert.False(configurations.IsSaved(configurations.Selected));
    }

    [Fact]
    public async Task SavedConfigurationsReplaceTheSuggestions()
    {
        definition.Suggestions.Add(Template("Generated"));
        await configurations.RefreshAsync();
        var mine = new LaunchConfiguration { Name = "Mine", Type = "fake" };
        settings.Configurations.Add(mine);

        Assert.Equal([mine], configurations.Available);
        Assert.Same(mine, configurations.Selected);
        Assert.True(configurations.IsSaved(mine));
    }

    [Fact]
    public async Task SelectingKeepsTheNameAndPersistsIt()
    {
        definition.Suggestions.AddRange([Template("A"), Template("B")]);
        await configurations.RefreshAsync();
        var changes = 0;
        configurations.Changed += () => changes++;

        configurations.Select(configurations.Suggested[1]);
        configurations.Select(configurations.Suggested[1]);

        Assert.Equal("B", settings.Selected);
        Assert.Equal("B", configurations.Selected!.Name);
        Assert.Equal(1, changes);
        Assert.Equal([DebugSettings.PageId], editor.Notified);
    }

    [Fact]
    public async Task KeepingASuggestionSavesACopyThatCanBeEditedAndRemoved()
    {
        definition.Suggestions.Add(Template("A"));
        await configurations.RefreshAsync();
        var suggestion = configurations.Suggested[0];

        var kept = configurations.Keep(suggestion);

        Assert.NotSame(suggestion, kept);
        Assert.Equal([kept], settings.Configurations);
        Assert.Equal("A", settings.Selected);
        Assert.Same(kept, configurations.Keep(kept));
        kept.Program = "edited";
        editor.Notified.Clear();
        configurations.Edited(kept);
        Assert.Equal([DebugSettings.PageId], editor.Notified);

        configurations.Remove(kept);
        Assert.Empty(settings.Configurations);
        Assert.Equal(suggestion.Name, configurations.Selected!.Name);
    }

    [Fact]
    public void AddingMakesAUniquelyNamedConfigurationForAnAdapterAndSelectsIt()
    {
        var first = configurations.Add("fake");
        var second = configurations.Add("fake");

        Assert.Equal(["New configuration", "New configuration 2"], settings.Configurations.Select(static item => item.Name));
        Assert.Equal("fake", first.Type);
        Assert.Same(second, configurations.Selected);
    }

    [Fact]
    public async Task EditingASuggestionDoesNothingAndRenamingTheSelectedOneKeepsItSelected()
    {
        definition.Suggestions.Add(Template("A"));
        await configurations.RefreshAsync();
        configurations.Edited(configurations.Suggested[0]);
        Assert.Empty(editor.Notified);

        var mine = configurations.Add("fake");
        mine.Name = "Renamed";
        configurations.Edited(mine);

        Assert.Equal("Renamed", settings.Selected);
    }

    [Fact]
    public async Task ANewAdapterOrANewFolderLooksTheSuggestionsUpAgain()
    {
        await configurations.RefreshAsync();
        Assert.Empty(configurations.Suggested);

        definition.Suggestions.Add(Template("Late"));
        workspace.Raise();
        await ControllerRig.Until(() => configurations.Suggested.Count == 1);

        definition.Suggestions.Add(Template("Later"));
        catalog.Register(new FakeDefinition("other"));
        await ControllerRig.Until(() => configurations.Suggested.Count == 2);
    }

    [Fact]
    public async Task ADefinitionThatFailsToSuggestIsSkipped()
    {
        catalog.Register(new FailingDefinition());
        definition.Fixed.Add(Template("Fixed"));

        await configurations.RefreshAsync();

        Assert.Equal(["Fixed"], configurations.Suggested.Select(static configuration => configuration.Name));
    }

    sealed class FailingDefinition : DebugAdapterDefinition, IDebugConfigurationSource
    {
        public override string Id => "failing";

        public override string DisplayName => "Failing";

        public override IReadOnlyList<string> LanguageIds => [];

        public override Task<ProcessLaunch?> ResolveAsync(DebugAdapterContext context, CancellationToken cancellation) =>
            Task.FromResult<ProcessLaunch?>(null);

        public Task<IReadOnlyList<DebugConfigurationTemplate>> GetConfigurationsAsync(
            DebugAdapterContext context, CancellationToken cancellation) => throw new InvalidOperationException("boom");
    }
}
