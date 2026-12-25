using System.Reflection;
using Gaya.TextEditor.Tests;
using Microsoft.Extensions.Logging.Abstractions;

namespace Gaya.TextEditor.Lsp.Tests;

public sealed class LanguageServerPluginTests
{
    [Fact]
    public void RunsAfterTheTextEditor()
    {
        var plugin = typeof(LanguageServerPlugin);

        Assert.Equal("gaya.text-editor.lsp", plugin.GetCustomAttribute<PluginAttribute>()!.Id);
        Assert.Equal("gaya.text-editor", plugin.GetCustomAttribute<PluginDependsOnAttribute>()!.PluginId);
    }

    [Fact]
    public void ServesTextDocumentsThroughTheHostsCatalogAndShutsItsServersDown()
    {
        var context = new ServicesOnlyContext();
        var plugin = new LanguageServerPlugin();
        plugin.Configure(context);
        context.Services.AddSingleton<ILanguageServerCatalog, TestCatalog>();
        context.Services.AddSingleton<IWorkspaceContext, TestWorkspace>();
        var provider = new MiniProvider(context.Services);

        var extension = Assert.IsType<LanguageServerExtension>(
            Assert.Single(provider.GetServices<ITextDocumentExtension>()));
        Assert.Same(extension, provider.GetRequiredService<LanguageServerExtension>());
        Assert.IsType<ProcessTransportFactory>(provider.GetRequiredService<IServerTransportFactory>());

        plugin.Tick(provider, 0.016f);
        plugin.Stop(provider);

        Assert.Empty(provider.GetRequiredService<LanguageServerHost>().Clients);
    }

    [Fact]
    public void SendsThePlacesOfGoToRequestsToTheHostsOpenerAndTheReferencesPanel()
    {
        var context = new ServicesOnlyContext();
        new LanguageServerPlugin().Configure(context);
        var opener = Substitute.For<ISourceOpener>();
        var shell = Substitute.For<IShellHost>();
        var results = new ReferenceResults();
        context.Services.AddSingleton<ILanguageServerCatalog, TestCatalog>();
        context.Services.AddSingleton<IWorkspaceContext, TestWorkspace>();
        context.Services.AddSingleton(opener);
        context.Services.AddSingleton(shell);
        context.Services.AddSingleton(results);
        var provider = new MiniProvider(context.Services);

        var targets = provider.GetRequiredService<LanguageServerHost>().Navigation!;
        targets.ShowReferences!();

        Assert.Same(opener, targets.Opener);
        Assert.Same(results, targets.References);
        shell.Received(1).ShowPanel(ReferencesPanel.PanelId);
    }

    [Fact]
    public void RunsWithoutASourceOpenerOrReferencesPanel()
    {
        var context = new ServicesOnlyContext();
        new LanguageServerPlugin().Configure(context);
        context.Services.AddSingleton<ILanguageServerCatalog, TestCatalog>();
        context.Services.AddSingleton<IWorkspaceContext, TestWorkspace>();
        var provider = new MiniProvider(context.Services);

        var targets = provider.GetRequiredService<LanguageServerHost>().Navigation!;

        Assert.Null(targets.Opener);
        Assert.Null(targets.References);
        targets.ShowReferences!();
    }

    [Fact]
    public void HandsTheEditApplierToTheHostAndServesTheWorkspaceSymbolSearch()
    {
        var context = new ServicesOnlyContext();
        new LanguageServerPlugin().Configure(context);
        var applier = Substitute.For<IWorkspaceEditApplier>();
        context.Services.AddSingleton<ILanguageServerCatalog, TestCatalog>();
        context.Services.AddSingleton<IWorkspaceContext, TestWorkspace>();
        context.Services.AddSingleton(applier);
        var provider = new MiniProvider(context.Services);

        Assert.Same(applier, provider.GetRequiredService<LanguageServerHost>().EditApplier);
        Assert.IsType<LspWorkspaceSymbolSource>(provider.GetRequiredService<IWorkspaceSymbolSource>());
    }

    [Fact]
    public void RunsWithoutAnEditApplier()
    {
        var context = new ServicesOnlyContext();
        new LanguageServerPlugin().Configure(context);
        context.Services.AddSingleton<ILanguageServerCatalog, TestCatalog>();
        context.Services.AddSingleton<IWorkspaceContext, TestWorkspace>();

        Assert.Null(new MiniProvider(context.Services).GetRequiredService<LanguageServerHost>().EditApplier);
    }

    sealed class ServicesOnlyContext : IPluginContext
    {
        public IServiceCollection Services { get; } = new ServiceCollection();

        public IPanelRegistry Panels => throw new NotSupportedException();

        public IDocumentKindRegistry DocumentKinds => throw new NotSupportedException();

        public ICommandRegistry Commands => throw new NotSupportedException();

        public IMenuRegistry Menus => throw new NotSupportedException();

        public IShortcutRegistry Shortcuts => throw new NotSupportedException();

        public IChromeRegistry Chrome => throw new NotSupportedException();

        public ISettingsRegistry Settings => throw new NotSupportedException();

        public IThemeTokenRegistry Themes => throw new NotSupportedException();

        public ILogger Logger => NullLogger.Instance;

        public IReadOnlyList<string> CommandLineArgs => [];
    }
}
