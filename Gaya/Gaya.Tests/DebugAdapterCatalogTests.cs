namespace Gaya.Tests;

/// <summary>The debug adapter catalog keeps one definition per type and finds them by type and by language.</summary>
public sealed class DebugAdapterCatalogTests
{
    readonly DebugAdapterCatalog catalog = new();

    /// <summary>A type finds its definition whatever the case, and an unknown type finds none.</summary>
    [Fact]
    public void ForTypeFindsTheDefinitionIgnoringCase()
    {
        var adapter = new StubAdapter("coreclr", "csharp");
        catalog.Register(adapter);
        catalog.Register(new StubAdapter("node", "javascript"));

        Assert.Same(adapter, catalog.ForType("CoreCLR"));
        Assert.Null(catalog.ForType("python"));
    }

    /// <summary>A language finds the earliest definition that debugs it.</summary>
    [Fact]
    public void ForLanguageFindsTheEarliestDefinition()
    {
        var first = new StubAdapter("coreclr", "csharp", "fsharp");
        catalog.Register(new StubAdapter("node", "javascript"));
        catalog.Register(first);
        catalog.Register(new StubAdapter("clrdbg", "csharp"));

        Assert.Same(first, catalog.ForLanguage("CSharp"));
        Assert.Null(catalog.ForLanguage("rust"));
    }

    /// <summary>Registering a type again replaces its definition, and the earlier registration cannot remove the new one.</summary>
    [Fact]
    public void ReregisteringATypeReplacesItAndDisposingTheOldRegistrationKeepsTheNew()
    {
        var original = new StubAdapter("coreclr", "csharp");
        var replacement = new StubAdapter("coreclr", "csharp");
        var oldRegistration = catalog.Register(original);
        var newRegistration = catalog.Register(replacement);

        oldRegistration.Dispose();

        Assert.Equal([replacement], catalog.All);

        newRegistration.Dispose();
        Assert.Empty(catalog.All);
        Assert.Null(catalog.ForType("coreclr"));
    }

    /// <summary>Every change raises the event once.</summary>
    [Fact]
    public void ChangedIsRaisedForEveryChange()
    {
        var raised = 0;
        catalog.Changed += () => raised++;

        var registration = catalog.Register(new StubAdapter("coreclr", "csharp"));
        catalog.Register(new StubAdapter("coreclr", "csharp"));
        registration.Dispose();
        Assert.Equal(2, raised);
    }

    /// <summary>A definition needs an id.</summary>
    [Fact]
    public void ADefinitionWithoutATypeIsRejected()
    {
        Assert.Throws<ArgumentNullException>(() => catalog.Register(null!));
        Assert.Throws<ArgumentException>(() => catalog.Register(new StubAdapter("", "csharp")));
    }

    /// <summary>A definition that overrides nothing offers no templates and leaves a configuration as it is.</summary>
    [Fact]
    public void DefaultsOfferNoTemplatesAndKeepTheConfiguration()
    {
        var adapter = new StubAdapter("coreclr", "csharp");
        var configuration = new JsonObject { ["program"] = "${workspaceFolder}/app.dll" };

        var resolved = adapter.ResolveConfiguration(configuration,
            new DebugAdapterContext(new WorkspaceContext(), NullLogger.Instance));

        Assert.Empty(adapter.Templates);
        Assert.Same(configuration, resolved);
    }

    sealed class StubAdapter(string type, params string[] languages) : DebugAdapterDefinition
    {
        public override string Id => type;

        public override string DisplayName => type;

        public override IReadOnlyList<string> LanguageIds => languages;

        public override Task<ProcessLaunch?> ResolveAsync(DebugAdapterContext context, CancellationToken cancellation) =>
            Task.FromResult<ProcessLaunch?>(null);
    }
}
