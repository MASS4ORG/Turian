namespace Gaya.Tests;

/// <summary>The language server catalog keeps one definition per id, finds them by extension and tells who changed it.</summary>
public sealed class LanguageServerCatalogTests
{
    readonly LanguageServerCatalog catalog = new();

    /// <summary>Definitions are listed in the order they were registered.</summary>
    [Fact]
    public void RegisteredDefinitionsAreListedInOrder()
    {
        var first = new StubServer("one", ".cs");
        var second = new StubServer("two", ".json");

        catalog.Register(first);
        catalog.Register(second);

        Assert.Equal([first, second], catalog.All);
    }

    /// <summary>Registering an id again replaces the definition where it was, and the earlier registration lets go.</summary>
    [Fact]
    public void ReregisteringAnIdReplacesTheDefinitionInPlace()
    {
        var original = new StubServer("one", ".cs");
        var other = new StubServer("two", ".json");
        var replacement = new StubServer("one", ".cs");
        var firstRegistration = catalog.Register(original);
        catalog.Register(other);

        var secondRegistration = catalog.Register(replacement);
        firstRegistration.Dispose();

        Assert.Equal([replacement, other], catalog.All);

        secondRegistration.Dispose();
        Assert.Equal([other], catalog.All);
    }

    /// <summary>Disposing a registration removes only its own definition, and only once.</summary>
    [Fact]
    public void DisposingARegistrationRemovesOnlyItsDefinition()
    {
        var keep = new StubServer("keep", ".json");
        var drop = new StubServer("drop", ".cs");
        catalog.Register(keep);
        var registration = catalog.Register(drop);

        registration.Dispose();
        registration.Dispose();

        Assert.Equal([keep], catalog.All);
        Assert.Null(catalog.ForExtension(".cs"));
    }

    /// <summary>An extension finds the earliest definition that lists it, with or without the dot and in any case.</summary>
    [Theory]
    [InlineData(".cs")]
    [InlineData("cs")]
    [InlineData(".CS")]
    public void ForExtensionIgnoresTheDotAndTheCase(string extension)
    {
        var first = new StubServer("one", ".cs");
        catalog.Register(new StubServer("none", ".json"));
        catalog.Register(first);
        catalog.Register(new StubServer("two", ".cs"));

        Assert.Same(first, catalog.ForExtension(extension));
    }

    /// <summary>A missing or empty extension finds nothing.</summary>
    [Theory]
    [InlineData(".xyz")]
    [InlineData("")]
    [InlineData(".")]
    public void ForExtensionFindsNothingForAnUnservedExtension(string extension)
    {
        catalog.Register(new StubServer("one", ".cs"));

        Assert.Null(catalog.ForExtension(extension));
    }

    /// <summary>Adding, replacing and removing raise the change event; an ignored second disposal does not.</summary>
    [Fact]
    public void ChangedIsRaisedForEveryChange()
    {
        var raised = 0;
        catalog.Changed += () => raised++;

        var registration = catalog.Register(new StubServer("one", ".cs"));
        Assert.Equal(1, raised);

        catalog.Register(new StubServer("one", ".cs"));
        Assert.Equal(2, raised);

        registration.Dispose();
        Assert.Equal(2, raised);
    }

    /// <summary>The raised event sees the new state.</summary>
    [Fact]
    public void ChangedHandlersSeeTheNewList()
    {
        var seen = -1;
        catalog.Changed += () => seen = catalog.All.Count;

        var registration = catalog.Register(new StubServer("one", ".cs"));
        Assert.Equal(1, seen);

        registration.Dispose();
        Assert.Equal(0, seen);
    }

    /// <summary>A definition needs an id.</summary>
    [Fact]
    public void ADefinitionWithoutAnIdIsRejected()
    {
        Assert.Throws<ArgumentNullException>(() => catalog.Register(null!));
        Assert.Throws<ArgumentException>(() => catalog.Register(new StubServer(" ", ".cs")));
    }

    /// <summary>A definition that overrides nothing configures nothing and does nothing when told of changes.</summary>
    [Fact]
    public async Task DefaultsAnswerNothing()
    {
        var definition = new StubServer("one", ".cs");
        var context = new LanguageServerContext(new WorkspaceContext(), NullLogger.Instance);
        var connection = Substitute.For<ILanguageServerConnection>();
        var token = TestContext.Current.CancellationToken;

        Assert.Null(definition.InitializationOptions(context));
        Assert.Null(definition.Configuration("section", context));
        await definition.OnInitializedAsync(connection, context, token);
        await definition.OnWorkspaceChangedAsync(connection, context, token);
        Assert.Empty(connection.ReceivedCalls());
    }

    sealed class StubServer(string id, params string[] extensions) : LanguageServerDefinition
    {
        public override string Id => id;

        public override string DisplayName => id;

        public override IReadOnlyList<string> LanguageIds => ["any"];

        public override IReadOnlyList<string> FileExtensions => extensions;

        public override Task<ProcessLaunch?> ResolveAsync(LanguageServerContext context, CancellationToken cancellation) =>
            Task.FromResult<ProcessLaunch?>(null);
    }
}
