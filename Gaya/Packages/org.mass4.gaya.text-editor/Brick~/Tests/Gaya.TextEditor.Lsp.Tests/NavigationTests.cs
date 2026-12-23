namespace Gaya.TextEditor.Lsp.Tests;

/// <summary>Go to definition, type definition, implementation and references: capability, answer shapes, where the
/// place is shown, stale answers and cancellation.</summary>
public sealed class NavigationTests
{
    static readonly string Other = Path.Combine(Path.GetTempPath(), "gaya-lsp-root", "sub dir", "other.txt");

    static JsonObject Capabilities(params string[] providers)
    {
        var capabilities = new JsonObject { ["textDocumentSync"] = 2 };
        foreach (var provider in providers)
        {
            capabilities[provider] = true;
        }
        return capabilities;
    }

    static JsonObject At(int line, int character) => new() { ["line"] = line, ["character"] = character };

    static JsonObject Range(int line, int start, int end) =>
        new() { ["start"] = At(line, start), ["end"] = At(line, end) };

    static string Place(string path, int line, int start, int end) => new JsonObject
    {
        ["uri"] = new Uri(path).AbsoluteUri,
        ["range"] = Range(line, start, end),
    }.ToJsonString();
    static JsonNode? Answer(string json) => JsonNode.Parse(json);

    sealed class Targets
    {
        public ISourceOpener Opener { get; } = Substitute.For<ISourceOpener>();

        public ReferenceResults Results { get; } = new();

        public int Shown { get; private set; }

        public NavigationTargets Value { get; }

        public Targets()
        {
            Opener.OpenAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
                .Returns(true);
            Value = new NavigationTargets(Opener, Results, () => Shown++);
        }

        public void NothingOpened() => _ = Opener.DidNotReceive()
            .OpenAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    static async Task<(TextEditorState State, LspDocument Document, Targets Targets)> OpenAsync(
        Rig rig, string text = "name here")
    {
        var targets = new Targets();
        var (state, document) = await rig.OpenAsync(text, navigation: targets.Value);
        return (state, document, targets);
    }

    /// <summary>A place in the same document moves the caret to it, counting a surrogate pair as two
    /// characters.</summary>
    [Fact]
    public async Task APlaceInTheSameDocumentMovesTheCaret()
    {
        await using var rig = new Rig(Capabilities("definitionProvider"), static (server, _) =>
            server.Handle(LspMethods.Definition, static _ => Answer(Place(Rig.FilePath, 1, 1, 2))));
        await rig.StartAsync();
        var (state, document, targets) = await OpenAsync(rig, "a😀b\nxy");

        await document.NavigateAsync(new NavigationRequest(NavigationKind.Definition, 3));
        Assert.Equal(0, state.Document.Primary.Caret);
        document.Update();

        var request = Assert.Single(rig.Server.Of(LspMethods.Definition));
        Assert.Equal((0, 3), (request.At("position.line").GetInt32(), request.At("position.character").GetInt32()));
        Assert.Equal(6, state.Document.Primary.Caret);
        targets.NothingOpened();
        Assert.Equal(0, targets.Shown);
    }

    /// <summary>A place in another file opens through the source opener at the 1-based line and column.</summary>
    [Fact]
    public async Task APlaceInAnotherFileOpensItAtAOneBasedPosition()
    {
        await using var rig = new Rig(Capabilities("definitionProvider"), static (server, _) =>
            server.Handle(LspMethods.Definition, static _ => Answer(Place(Other, 4, 7, 9))));
        await rig.StartAsync();
        var (state, document, targets) = await OpenAsync(rig);

        await document.NavigateAsync(new NavigationRequest(NavigationKind.Definition, 2));
        document.Update();

        _ = targets.Opener.Received(1).OpenAsync(Other, 5, 8, Arg.Any<CancellationToken>());
        Assert.Equal(0, state.Document.Primary.Caret);
        Assert.Null(targets.Results.Current);
    }

    /// <summary>A link answer goes to its selection range, not to the whole target.</summary>
    [Fact]
    public async Task ALocationLinkGoesToItsSelectionRange()
    {
        var link = new JsonArray(new JsonObject
        {
            ["originSelectionRange"] = Range(0, 0, 4),
            ["targetUri"] = new Uri(Other).AbsoluteUri,
            ["targetRange"] = new JsonObject { ["start"] = At(1, 0), ["end"] = At(9, 0) },
            ["targetSelectionRange"] = Range(3, 4, 9),
        });
        await using var rig = new Rig(Capabilities("typeDefinitionProvider"), (server, _) =>
            server.Handle(LspMethods.TypeDefinition, _ => link.DeepClone()));
        await rig.StartAsync();
        var (_, document, targets) = await OpenAsync(rig);

        await document.NavigateAsync(new NavigationRequest(NavigationKind.TypeDefinition, 0));
        document.Update();

        _ = targets.Opener.Received(1).OpenAsync(Other, 4, 5, Arg.Any<CancellationToken>());
    }

    /// <summary>Several places are listed in the references panel, with the symbol and 1-based positions, and nothing
    /// opens.</summary>
    [Fact]
    public async Task SeveralPlacesAreListedInsteadOfOpened()
    {
        await using var rig = new Rig(Capabilities("implementationProvider"), static (server, _) =>
            server.Handle(LspMethods.Implementation, static _ =>
                Answer($"[{Place(Other, 0, 2, 3)},{Place(Rig.FilePath, 5, 0, 1)},{Place(Other, 0, 2, 3)}]")));
        await rig.StartAsync();
        var (_, document, targets) = await OpenAsync(rig);

        await document.NavigateAsync(new NavigationRequest(NavigationKind.Implementation, 2));
        Assert.Null(targets.Results.Current);
        document.Update();

        var set = targets.Results.Current!;
        Assert.Equal(("Implementations", "name"), (set.Title, set.Symbol));
        Assert.Equal([new ReferenceLocation(Other, 1, 3), new ReferenceLocation(Rig.FilePath, 6, 1)], set.Locations);
        Assert.Equal(1, targets.Shown);
        targets.NothingOpened();
    }

    /// <summary>References always list their places, ask to include the declaration, and an empty list is shown as
    /// such.</summary>
    [Fact]
    public async Task ReferencesAreListedEvenWhenThereIsOneOrNone()
    {
        var places = new Queue<string>(["[" + Place(Other, 2, 1, 2) + "]", "[]"]);
        await using var rig = new Rig(Capabilities("referencesProvider"), (server, _) =>
            server.Handle(LspMethods.References, _ => Answer(places.Dequeue())));
        await rig.StartAsync();
        var (_, document, targets) = await OpenAsync(rig);

        await document.NavigateAsync(new NavigationRequest(NavigationKind.References, 1));
        document.Update();
        Assert.Equal([new ReferenceLocation(Other, 3, 2)], targets.Results.Current!.Locations);
        await document.NavigateAsync(new NavigationRequest(NavigationKind.References, 1));
        document.Update();

        Assert.Empty(targets.Results.Current!.Locations);
        Assert.Equal("References", targets.Results.Current.Title);
        Assert.Equal(2, targets.Shown);
        Assert.All(rig.Server.Of(LspMethods.References),
            static request => Assert.True(request.At("context.includeDeclaration").GetBoolean()));
        targets.NothingOpened();
    }

    /// <summary>Each kind of navigation sends its own request and only when the server announced it.</summary>
    [Theory]
    [InlineData(NavigationKind.Definition, "definitionProvider", "textDocument/definition")]
    [InlineData(NavigationKind.TypeDefinition, "typeDefinitionProvider", "textDocument/typeDefinition")]
    [InlineData(NavigationKind.Implementation, "implementationProvider", "textDocument/implementation")]
    [InlineData(NavigationKind.References, "referencesProvider", "textDocument/references")]
    public async Task EachKindSendsItsRequestOnlyWhenTheServerSupportsIt(
        NavigationKind kind, string provider, string method)
    {
        await using var supported = new Rig(Capabilities(provider));
        await supported.StartAsync();
        var (_, document, targets) = await OpenAsync(supported);
        await using var absent = new Rig(Capabilities());
        await absent.StartAsync();
        var (_, plain, _) = await OpenAsync(absent);

        await document.NavigateAsync(new NavigationRequest(kind, 0));
        await plain.NavigateAsync(new NavigationRequest(kind, 0));
        document.Update();
        plain.Update();

        Assert.Single(supported.Server.Of(method));
        Assert.Empty(absent.Server.Of(method));
        targets.NothingOpened();
    }

    /// <summary>Asking an editor for navigation reaches the server, and a document attached without targets does not
    /// listen.</summary>
    [Fact]
    public async Task TheEditorsRequestReachesTheServerOnlyWithTargets()
    {
        await using var rig = new Rig(Capabilities("definitionProvider"));
        await rig.StartAsync();
        var (state, _, _) = await OpenAsync(rig);

        state.RequestNavigation(NavigationKind.Definition, 1);
        await rig.Server.WaitFor(LspMethods.Definition);

        var uri = new Uri(Path.Combine(Path.GetTempPath(), "gaya-lsp-root", "plain.txt")).AbsoluteUri;
        var (silent, _) = await rig.OpenAsync("text", Path.Combine(Path.GetTempPath(), "gaya-lsp-root", "plain.txt"));
        silent.RequestNavigation(NavigationKind.Definition, 1);
        await Task.Delay(100, TestContext.Current.CancellationToken);

        Assert.Single(rig.Server.Of(LspMethods.Definition));
        Assert.DoesNotContain(
            rig.Server.Of(LspMethods.Definition), message => message.At("textDocument.uri").GetString() == uri);
    }

    /// <summary>An answer that arrives after the text changed is dropped.</summary>
    [Fact]
    public async Task AStaleAnswerIsDropped()
    {
        var answer = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var rig = new Rig(Capabilities("definitionProvider"), (server, _) =>
            server.HandleAsync(LspMethods.Definition, _ => answer.Task));
        await rig.StartAsync();
        var (state, document, targets) = await OpenAsync(rig);

        var pending = document.NavigateAsync(new NavigationRequest(NavigationKind.Definition, 1));
        await rig.Server.WaitFor(LspMethods.Definition);
        state.ApplyEdits([new TextEdit(0, 1, "changed")]);
        answer.SetResult(Answer("[" + Place(Other, 0, 0, 1) + "]"));
        await pending;
        document.Update();

        targets.NothingOpened();
        Assert.Null(targets.Results.Current);
    }

    /// <summary>A newer request cancels the one still waiting, and only the newer one's place is shown.</summary>
    [Fact]
    public async Task ANewerRequestCancelsTheOlderOne()
    {
        var first = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        await using var rig = new Rig(Capabilities("definitionProvider"), (server, _) =>
            server.HandleAsync(LspMethods.Definition, _ => Interlocked.Increment(ref calls) == 1
                ? first.Task
                : Task.FromResult(Answer("[" + Place(Other, 8, 0, 1) + "]"))));
        await rig.StartAsync();
        var (_, document, targets) = await OpenAsync(rig);

        var older = document.NavigateAsync(new NavigationRequest(NavigationKind.Definition, 0));
        await rig.Server.WaitFor(LspMethods.Definition);
        await document.NavigateAsync(new NavigationRequest(NavigationKind.Definition, 1));
        await older;
        first.SetResult(Answer("[" + Place(Other, 1, 0, 1) + "]"));
        document.Update();

        await rig.Server.WaitFor(LspMethods.CancelRequest);
        _ = targets.Opener.Received(1).OpenAsync(Other, 9, 1, Arg.Any<CancellationToken>());
        _ = targets.Opener.DidNotReceive().OpenAsync(Other, 2, 1, Arg.Any<CancellationToken>());
    }

    /// <summary>Places that are not local files are skipped, as are answers that name none.</summary>
    [Fact]
    public async Task PlacesThatAreNotFilesAreSkipped()
    {
        await using var rig = new Rig(Capabilities("definitionProvider"), static (server, _) =>
            server.Handle(LspMethods.Definition, static _ => Answer("""
                [{"uri":"untitled:Scratch","range":{"start":{"line":0,"character":0},"end":{"line":0,"character":1}}},
                 {"uri":"https://example.org/a.txt","range":{"start":{"line":0,"character":0},
                  "end":{"line":0,"character":1}}}]
                """)));
        await rig.StartAsync();
        var (_, document, targets) = await OpenAsync(rig);

        await document.NavigateAsync(new NavigationRequest(NavigationKind.Definition, 0));
        document.Update();

        targets.NothingOpened();
        Assert.Null(targets.Results.Current);
    }

    /// <summary>Several type definitions are listed under their own title.</summary>
    [Fact]
    public async Task SeveralTypeDefinitionsAreListedUnderTheirTitle()
    {
        await using var rig = new Rig(Capabilities("typeDefinitionProvider"), static (server, _) =>
            server.Handle(LspMethods.TypeDefinition, static _ =>
                Answer($"[{Place(Other, 0, 0, 1)},{Place(Other, 3, 0, 1)}]")));
        await rig.StartAsync();
        var (_, document, targets) = await OpenAsync(rig);

        await document.NavigateAsync(new NavigationRequest(NavigationKind.TypeDefinition, 0));
        document.Update();

        Assert.Equal("Type definitions", targets.Results.Current!.Title);
    }

    /// <summary>A host that fails to show the list is logged and the next frame goes on.</summary>
    [Fact]
    public async Task AFailureWhileShowingTheListIsLogged()
    {
        await using var rig = new Rig(Capabilities("referencesProvider"), static (server, _) =>
            server.Handle(LspMethods.References, static _ => Answer("[" + Place(Other, 0, 0, 1) + "]")));
        await rig.StartAsync();
        var (_, document) = await rig.OpenAsync("name", navigation: new NavigationTargets(
            null, new ReferenceResults(), static () => throw new InvalidOperationException("No panel")));

        await document.NavigateAsync(new NavigationRequest(NavigationKind.References, 0));
        document.Update();
        document.Update();

        Assert.True(rig.Logger.Contains("Showing a navigation result"));
    }

    /// <summary>A server error and an answer of the wrong shape change nothing and do not throw.</summary>
    [Fact]
    public async Task FailuresChangeNothing()
    {
        var answers = new Queue<Func<JsonNode?>>([
            static () => throw new JsonRpcException(JsonRpcErrorCodes.RequestFailed, "No symbol"),
            static () => Answer("""{"unexpected":true}"""),
            static () => Answer("42"),
            static () => Answer("""[{"uri":"file:///x","range":5}]"""),
        ]);
        await using var rig = new Rig(Capabilities("definitionProvider"), (server, _) =>
            server.Handle(LspMethods.Definition, _ => answers.Dequeue()()));
        await rig.StartAsync();
        var (_, document, targets) = await OpenAsync(rig);

        for (var i = 0; i < 4; i++)
        {
            await document.NavigateAsync(new NavigationRequest(NavigationKind.Definition, 0));
        }
        document.Update();

        targets.NothingOpened();
        Assert.Null(targets.Results.Current);
    }

    /// <summary>A source opener that fails or declines is reported in the log without breaking the editor.</summary>
    [Fact]
    public async Task ARefusingOpenerIsLogged()
    {
        await using var rig = new Rig(Capabilities("definitionProvider"), static (server, _) =>
            server.Handle(LspMethods.Definition, static _ => Answer("[" + Place(Other, 0, 0, 1) + "]")));
        await rig.StartAsync();
        var (_, document, targets) = await OpenAsync(rig);
        targets.Opener.OpenAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(false);

        await document.NavigateAsync(new NavigationRequest(NavigationKind.Definition, 0));
        document.Update();

        await rig.Logger.WaitFor("could not be opened");
    }

    /// <summary>Without a source opener the host cannot show another file, which is logged.</summary>
    [Fact]
    public async Task WithoutAnOpenerAnotherFileIsLogged()
    {
        await using var rig = new Rig(Capabilities("definitionProvider"), static (server, _) =>
            server.Handle(LspMethods.Definition, static _ => Answer("[" + Place(Other, 0, 0, 1) + "]")));
        await rig.StartAsync();
        var (_, document) = await rig.OpenAsync("name", navigation: new NavigationTargets(null, null, null));

        await document.NavigateAsync(new NavigationRequest(NavigationKind.Definition, 0));
        document.Update();

        await rig.Logger.WaitFor("no source opener");
    }
}
