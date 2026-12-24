namespace Turian.Tests;

/// <summary>
/// Code and text files follow the user's editor preference in both entry points, the asset browser's open service and
/// the source opener: the built-in editor, the chosen IDE, or a studio document when nothing is chosen.
/// </summary>
public sealed class CodeFileRoutingTests : IDisposable
{
    readonly AssetBrowserHarness harness = new();
    readonly DummyEditor ide = new("ide");
    readonly List<IDisposable> registrations = [];
    readonly List<string> system = [];
    readonly List<string> launched = [];
    readonly SourceOpener source;

    /// <summary>Opens over the browser harness with every program start recorded instead of performed.</summary>
    public CodeFileRoutingTests()
    {
        harness.Launcher.OpenWithSystem = path =>
        {
            lock (system)
            {
                system.Add(path);
            }

            return Task.CompletedTask;
        };
        harness.Opener.Launch = start =>
        {
            lock (launched)
            {
                launched.Add(start.FileName);
            }
        };
        source = new SourceOpener(harness.Workspace,
            new CodeOpener(harness.Settings, harness.Launcher, harness.Notifications, NullLogger.Instance),
            harness.Launcher);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        registrations.ForEach(static registration => registration.Dispose());
        harness.Dispose();
    }

    FakeDocumentKind Claim(string extension)
    {
        var kind = new FakeDocumentKind { Extension = extension, Id = $"test.{extension.TrimStart('.')}" };
        registrations.Add(harness.Kinds.Add(kind));
        return kind;
    }

    void ChooseIde()
    {
        var program = Path.Combine(harness.Project, "ide-program");
        File.WriteAllText(program, string.Empty);
        harness.Registry.Register(ide);
        harness.Launcher.Selection = new ExternalEditorSelection(ide.Id, program);
    }

    void ChooseBuiltIn() => harness.Launcher.PrefersBuiltInEditor = true;

    string Write(string name)
    {
        var path = Path.Combine(harness.Root, name);
        File.WriteAllText(path, string.Empty);
        return path;
    }

    static async Task<bool> Eventually(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return true;
            }

            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        return false;
    }

    string[] Systems()
    {
        lock (system)
        {
            return [.. system];
        }
    }

    string[] Launches()
    {
        lock (launched)
        {
            return [.. launched];
        }
    }

    void AssertBuiltInMissingNotice()
    {
        Assert.True(harness.Notifications.TryTake(out var notice));
        Assert.False(notice.IsError);
        Assert.Contains("built-in editor brick", notice.Message, StringComparison.Ordinal);
    }

    /// <summary>Built-in chosen, the browser opens a claimed file as a studio document and nothing else.</summary>
    [Theory]
    [InlineData("Player.cs")]
    [InlineData("notes.md")]
    public void BrowserOpensAClaimedFileInTheBuiltInEditor(string name)
    {
        var kind = Claim(Path.GetExtension(name));
        ChooseBuiltIn();
        var path = Write(name);

        Assert.Equal(AssetActivation.Edit, harness.Opener.Open(path, null));

        Assert.Single(kind.Opened);
        Assert.Empty(ide.Opened);
        Assert.Empty(Launches());
        Assert.False(harness.Notifications.TryTake(out _));
    }

    /// <summary>Built-in chosen without a kind for the file, the browser uses the system program and says why.</summary>
    [Theory]
    [InlineData("Player.cs")]
    [InlineData("notes.md")]
    public void BrowserFallsBackToTheSystemWhenTheBrickIsMissing(string name)
    {
        ChooseBuiltIn();
        var path = Write(name);

        Assert.Equal(AssetActivation.ExternalProgram, harness.Opener.Open(path, null));

        Assert.Equal([path], Launches());
        AssertBuiltInMissingNotice();
    }

    /// <summary>A chosen IDE takes a code or text file even when a studio kind claims it.</summary>
    [Theory]
    [InlineData("Player.cs")]
    [InlineData("notes.md")]
    public async Task BrowserOpensInTheChosenIdeEvenWhenAKindClaimsTheFile(string name)
    {
        var kind = Claim(Path.GetExtension(name));
        ChooseIde();
        var path = Write(name);

        Assert.Equal(AssetActivation.ExternalProgram, harness.Opener.Open(path, null));

        Assert.True(await Eventually(() => ide.Opened.Count == 1));
        Assert.Equal(path, ide.Opened[0].File);
        Assert.Empty(kind.Opened);
    }

    /// <summary>A file of no known type that only a fallback kind claims follows the same preference.</summary>
    [Theory]
    [InlineData("Config.yaml")]
    [InlineData("Dockerfile")]
    public async Task AFileOnlyTheFallbackClaimsFollowsTheEditorPreference(string name)
    {
        var kind = new FakeDocumentKind { Extension = "", IsFallback = true };
        registrations.Add(harness.Kinds.Add(kind));
        var path = Write(name);
        ChooseIde();

        Assert.Equal(AssetActivation.ExternalProgram, harness.Opener.Open(path, null));
        Assert.True(await Eventually(() => ide.Opened.Count == 1));
        Assert.Empty(kind.Opened);

        ChooseBuiltIn();

        Assert.Equal(AssetActivation.Edit, harness.Opener.Open(path, null));
        Assert.Single(kind.Opened);
    }

    /// <summary>A read-only file is never handed to an IDE that could write it; it opens read-only in the studio.</summary>
    [Fact]
    public void BrowserShowsAReadOnlyFileInTheStudioNotTheIde()
    {
        var kind = Claim(".cs");
        ChooseIde();
        var path = Write("Locked.cs");

        Assert.Equal(AssetActivation.Edit, harness.Opener.Open(new AssetEntry(path, false, null, null, true)));

        Assert.Single(kind.Opened);
        Assert.True(harness.Workspace.Active!.IsReadOnly);
        Assert.Empty(ide.Opened);
    }

    /// <summary>Nothing chosen, the browser opens a claimed file as a studio document.</summary>
    [Theory]
    [InlineData("Player.cs")]
    [InlineData("notes.md")]
    public void BrowserOpensAClaimedFileInTheStudioWhenNothingIsChosen(string name)
    {
        var kind = Claim(Path.GetExtension(name));

        Assert.Equal(AssetActivation.Edit, harness.Opener.Open(Write(name), null));

        Assert.Single(kind.Opened);
        Assert.Empty(Launches());
        Assert.Empty(Systems());
    }

    /// <summary>Nothing chosen and no kind: a script goes through the code opener, other text to the system program.</summary>
    [Fact]
    public async Task BrowserKeepsItsUsualBehaviourWhenNothingIsChosenAndNothingClaims()
    {
        var script = Write("Player.cs");
        var text = Write("notes.md");

        Assert.Equal(AssetActivation.ExternalProgram, harness.Opener.Open(script, null));
        Assert.Equal(AssetActivation.ExternalProgram, harness.Opener.Open(text, null));

        Assert.True(await Eventually(() => Systems().Contains(script)));
        Assert.Equal([text], Launches());
        Assert.Empty(ide.Opened);
    }

    /// <summary>Files that are neither scripts nor text keep their kind whatever editor is chosen.</summary>
    [Fact]
    public void BrowserLeavesOtherFilesAlone()
    {
        var kind = Claim(".ui");
        ChooseIde();
        ChooseBuiltIn();
        var texture = Write("wall.png");

        Assert.Equal(AssetActivation.Edit, harness.Opener.Open(Write("menu.ui"), null));
        Assert.Equal(AssetActivation.ExternalProgram, harness.Opener.Open(texture, null));

        Assert.Single(kind.Opened);
        Assert.Equal([texture], Launches());
        Assert.Empty(ide.Opened);
        Assert.False(harness.Notifications.TryTake(out _));
    }

    /// <summary>Built-in chosen, the source opener opens a claimed file as a document and reveals the position.</summary>
    [Theory]
    [InlineData("Player.cs")]
    [InlineData("notes.md")]
    public async Task SourceOpensAClaimedFileInTheBuiltInEditor(string name)
    {
        var kind = Claim(Path.GetExtension(name));
        ChooseBuiltIn();

        Assert.True(await source.OpenAsync(Write(name), 3, 5, TestContext.Current.CancellationToken));

        Assert.Equal([(3, 5)], Assert.Single(kind.Opened).Revealed);
        Assert.Empty(Systems());
        Assert.False(harness.Notifications.TryTake(out _));
    }

    /// <summary>Built-in chosen without a kind for the file, the source opener uses the system program and says why.</summary>
    [Theory]
    [InlineData("Player.cs")]
    [InlineData("notes.md")]
    public async Task SourceFallsBackToTheSystemWhenTheBrickIsMissing(string name)
    {
        ChooseBuiltIn();
        var path = Write(name);

        Assert.True(await source.OpenAsync(path, 3, 5, TestContext.Current.CancellationToken));

        Assert.Equal([path], Systems());
        AssertBuiltInMissingNotice();
    }

    /// <summary>A chosen IDE takes a code or text file at its position even when a studio kind claims it.</summary>
    [Theory]
    [InlineData("Player.cs")]
    [InlineData("notes.md")]
    public async Task SourceOpensInTheChosenIdeEvenWhenAKindClaimsTheFile(string name)
    {
        var kind = Claim(Path.GetExtension(name));
        ChooseIde();
        var path = Write(name);

        Assert.True(await source.OpenAsync(path, 3, 5, TestContext.Current.CancellationToken));

        var context = Assert.Single(ide.Opened);
        Assert.Equal(path, context.File);
        Assert.Equal((3, 5), (context.Line, context.Column));
        Assert.Empty(kind.Opened);
        Assert.Empty(Systems());
    }

    /// <summary>Nothing chosen, the source opener opens a claimed file as a studio document.</summary>
    [Theory]
    [InlineData("Player.cs")]
    [InlineData("notes.md")]
    public async Task SourceOpensAClaimedFileInTheStudioWhenNothingIsChosen(string name)
    {
        var kind = Claim(Path.GetExtension(name));

        Assert.True(await source.OpenAsync(Write(name), 2, 1, TestContext.Current.CancellationToken));

        Assert.Equal([(2, 1)], Assert.Single(kind.Opened).Revealed);
        Assert.Empty(Systems());
    }

    /// <summary>Nothing chosen and no kind: a script of the project goes through the code opener, text to the system.</summary>
    [Fact]
    public async Task SourceKeepsItsUsualBehaviourWhenNothingIsChosenAndNothingClaims()
    {
        var script = Write("Player.cs");
        var text = Write("notes.md");
        var token = TestContext.Current.CancellationToken;

        Assert.True(await source.OpenAsync(script, 1, 1, token));
        Assert.True(await source.OpenAsync(text, 1, 1, token));

        Assert.Equal([script, text], Systems());
        Assert.Empty(ide.Opened);
    }

    /// <summary>Files that are neither scripts nor text keep their kind whatever editor is chosen.</summary>
    [Fact]
    public async Task SourceLeavesOtherFilesAlone()
    {
        var kind = Claim(".ui");
        ChooseIde();
        ChooseBuiltIn();
        var texture = Write("wall.png");
        var token = TestContext.Current.CancellationToken;

        Assert.True(await source.OpenAsync(Write("menu.ui"), 1, 1, token));
        Assert.True(await source.OpenAsync(texture, 1, 1, token));

        Assert.Single(kind.Opened);
        Assert.Equal([texture], Systems());
        Assert.Empty(ide.Opened);
        Assert.False(harness.Notifications.TryTake(out _));
    }

    /// <summary>The missing-brick notice is posted once, however many files fall back.</summary>
    [Fact]
    public async Task TheMissingBrickNoticeIsPostedOnce()
    {
        ChooseBuiltIn();
        var token = TestContext.Current.CancellationToken;

        await source.OpenAsync(Write("a.cs"), cancellation: token);
        await source.OpenAsync(Write("b.cs"), cancellation: token);

        AssertBuiltInMissingNotice();
        Assert.False(harness.Notifications.TryTake(out _));
    }
}
