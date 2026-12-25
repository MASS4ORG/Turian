namespace Turian.Tests;

/// <summary>Opening a source at a position goes to a workspace document first, then the external editor, then the system.</summary>
[Collection(SerialTests.Name)]
public sealed class SourceOpenerTests : IDisposable
{
    readonly DocumentProject project = new();
    readonly ExternalEditorRegistry registry = new(NullLogger.Instance);
    readonly DummyEditor editor = new("chosen");
    readonly List<string> systemOpened = [];
    readonly ExternalEditorLauncher launcher;
    readonly SourceOpener opener;

    /// <summary>Creates an opener over the fake document kind, a stub editor and a stubbed system handler.</summary>
    public SourceOpenerTests()
    {
        var editorPath = Path.Combine(project.Root, "editor");
        File.WriteAllText(editorPath, string.Empty);
        registry.Register(editor);
        launcher = new ExternalEditorLauncher(registry, project.Notifications, NullLogger.Instance)
        {
            Selection = new ExternalEditorSelection("chosen", editorPath),
            OpenWithSystem = path =>
            {
                systemOpened.Add(path);
                return Task.CompletedTask;
            },
        };
        opener = Opener(project.Workspace, project.Settings);
    }

    /// <inheritdoc/>
    public void Dispose() => project.Dispose();

    SourceOpener Opener(AssetWorkspace workspace, SettingsService settings) => new(workspace,
        new CodeOpener(settings, launcher, project.Notifications, NullLogger.Instance), launcher);

    string Script(string name)
    {
        var path = Path.Combine(project.Root, "Assets", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, string.Empty);
        return path;
    }

    /// <summary>A kind that claims the file makes the studio able to open it, and nothing else does.</summary>
    [Fact]
    public void OnlyAClaimedFileCanOpenInTheStudio()
    {
        Assert.True(opener.CanOpenInStudio(project.Source("menu.fake").Path));
        Assert.False(opener.CanOpenInStudio(Script("Player.cs")));
        Assert.Throws<ArgumentException>(() => opener.CanOpenInStudio(" "));
    }

    /// <summary>A claimed file opens in the workspace and the position is revealed; nothing leaves the studio.</summary>
    [Fact]
    public async Task AClaimedFileOpensInTheWorkspaceAtThePosition()
    {
        var (path, asset) = project.Source("menu.fake");

        Assert.True(await opener.OpenAsync(path, 4, 9, TestContext.Current.CancellationToken));

        var document = Assert.Single(project.Kind.Opened);
        Assert.Equal([(4, 9)], document.Revealed);
        Assert.Equal(asset.Id.ToString(), project.Workspace.Active!.Id);
        Assert.Empty(editor.Opened);
        Assert.Empty(systemOpened);
    }

    /// <summary>Without a line nothing is revealed, and a line without a column reveals its first column.</summary>
    [Fact]
    public async Task ThePositionIsOptional()
    {
        var token = TestContext.Current.CancellationToken;
        var (path, _) = project.Source("menu.fake");

        Assert.True(await opener.OpenAsync(path, cancellation: token));
        var document = Assert.Single(project.Kind.Opened);
        Assert.Empty(document.Revealed);

        Assert.True(await opener.OpenAsync(path, 7, cancellation: token));
        Assert.Equal([(7, 1)], document.Revealed);
        Assert.Single(project.Kind.Opened);
    }

    /// <summary>A claimed file without asset metadata opens in the workspace under its path id.</summary>
    [Fact]
    public async Task AFileWithoutMetadataOpensInTheWorkspace()
    {
        var path = Path.Combine(project.Root, "elsewhere.fake");
        File.WriteAllText(path, string.Empty);

        Assert.True(await opener.OpenAsync(path, 2, 3, TestContext.Current.CancellationToken));

        var document = Assert.Single(project.Kind.Opened);
        Assert.Equal(DocumentIds.ForFile(path), document.Context.DocumentId);
        Assert.Equal([(2, 3)], document.Revealed);
    }

    /// <summary>A document that is not navigable is still opened, and nothing is revealed.</summary>
    [Fact]
    public async Task ADocumentThatCannotRevealIsStillOpened()
    {
        var plain = new PlainKind();
        using var workspace = new AssetWorkspace(new AssetManager(), project.Settings, [plain]);
        var path = Path.Combine(project.Root, "plain.simple");
        File.WriteAllText(path, string.Empty);

        Assert.True(await Opener(workspace, project.Settings).OpenAsync(path, 5, 5, TestContext.Current.CancellationToken));

        Assert.Equal(1, plain.Opened);
        Assert.Empty(editor.Opened);
    }

    /// <summary>A claimed file that fails to open reports it and is not handed to another program.</summary>
    [Fact]
    public async Task AFailedDocumentOpensNothingElse()
    {
        project.Kind.OpenFailure = new FormatException("corrupt");

        Assert.False(await opener.OpenAsync(project.Source("menu.fake").Path, 1, 1, TestContext.Current.CancellationToken));

        Assert.Empty(editor.Opened);
        Assert.Empty(systemOpened);
        Assert.Contains("corrupt", Assert.Single(project.Reported()), StringComparison.Ordinal);
    }

    /// <summary>A script of the open project goes to the external editor, at the line and column.</summary>
    [Fact]
    public async Task AScriptOpensInTheExternalEditor()
    {
        var path = Script("Player.cs");

        Assert.True(await opener.OpenAsync(path, 4, 9, TestContext.Current.CancellationToken));

        var context = Assert.Single(editor.Opened);
        Assert.Equal(path, context.File);
        Assert.Equal((4, 9), (context.Line, context.Column));
        Assert.Empty(systemOpened);
    }

    /// <summary>Without a position the external editor is asked for the file alone.</summary>
    [Fact]
    public async Task AScriptWithoutAPositionHasNone()
    {
        Assert.True(await opener.OpenAsync(Script("Player.cs"), cancellation: TestContext.Current.CancellationToken));

        var context = Assert.Single(editor.Opened);
        Assert.Null(context.Line);
        Assert.Null(context.Column);
    }

    /// <summary>With no project open a script has no solution to open, so the system's program takes it.</summary>
    [Fact]
    public async Task AScriptWithoutAProjectOpensWithTheSystem()
    {
        var path = Script("Player.cs");
        var settings = new SettingsService();
        using var workspace = new AssetWorkspace(new AssetManager(), settings, [project.Kind]);

        Assert.True(await Opener(workspace, settings).OpenAsync(path, 4, 9, TestContext.Current.CancellationToken));

        Assert.Equal([path], systemOpened);
        Assert.Empty(editor.Opened);
    }

    /// <summary>A file that is neither code nor text goes to the program the system associates with it, even with an editor chosen.</summary>
    [Fact]
    public async Task AnotherFileOpensWithTheSystem()
    {
        var path = Script("wall.png");

        Assert.True(await opener.OpenAsync(path, 4, 9, TestContext.Current.CancellationToken));

        Assert.Equal([path], systemOpened);
        Assert.Empty(editor.Opened);
        Assert.Empty(project.Reported());
    }

    /// <summary>A system handler that fails is reported to the user and the open is not a success.</summary>
    [Fact]
    public async Task ASystemFailureIsReported()
    {
        launcher.OpenWithSystem = static _ => throw new IOException("no handler");

        Assert.False(await opener.OpenAsync(Script("wall.png"), cancellation: TestContext.Current.CancellationToken));

        Assert.Contains("wall.png", Assert.Single(project.Reported()), StringComparison.Ordinal);
    }

    /// <summary>A cancelled request opens nothing.</summary>
    [Fact]
    public async Task ACancelledRequestOpensNothing()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => opener.OpenAsync(Script("Player.cs"), cancellation: cancelled.Token));

        Assert.Empty(editor.Opened);
        Assert.Empty(systemOpened);
    }

    /// <summary>A blank path is refused.</summary>
    [Fact]
    public async Task ABlankPathIsRefused() =>
        await Assert.ThrowsAsync<ArgumentException>(
            () => opener.OpenAsync(" ", cancellation: TestContext.Current.CancellationToken));

    /// <summary>The editor's services offer the opener as the host's source opener.</summary>
    [Fact]
    public void TheEditorServicesRegisterTheOpener()
    {
        using var services = new ServiceCollection().AddEditorServices(NullLogger.Instance).BuildServiceProvider();

        Assert.IsType<SourceOpener>(services.GetRequiredService<ISourceOpener>());
        Assert.Same(services.GetRequiredService<ISourceOpener>(), services.GetRequiredService<ISourceOpener>());
    }

    sealed class PlainKind : IWorkspaceDocumentKind
    {
        public int Opened { get; private set; }

        public string Id => "test.plain";

        public string Title => "Plain";

        public bool CanOpen(string sourcePath) => sourcePath.EndsWith(".simple", StringComparison.Ordinal);

        public IWorkspaceDocument Open(DocumentOpenContext context)
        {
            Opened++;
            return new PlainDocument(context);
        }
    }

    sealed class PlainDocument(DocumentOpenContext context) : IWorkspaceDocument
    {
        public string Id => context.DocumentId;

        public string Kind => "test.plain";

        public string Title => "plain";

        public string? SourcePath => context.SourcePath;

        public bool IsDirty => false;

        public bool IsReadOnly => context.IsReadOnly;

        public string? Conflict => null;

        public event Action? Changed
        {
            add { }
            remove { }
        }

        public DocumentSaveResult Save(bool overwrite = false) => DocumentSaveResult.Saved;

        public void Reload()
        {
        }

        public void Dispose()
        {
        }
    }
}
