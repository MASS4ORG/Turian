using System.Reflection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Gaya.TextEditor.Tests;

public sealed class PluginTests
{
    [Fact]
    public void DeclaresItselfToTheHost()
    {
        var attribute = typeof(TextEditorPlugin).GetCustomAttribute<PluginAttribute>();

        Assert.NotNull(attribute);
        Assert.Equal("gaya.text-editor", attribute.Id);
        Assert.Equal("Text Editor", attribute.DisplayName);
    }

    [Fact]
    public void ContributesTheKindThePanelAndTheSettingsPage()
    {
        var context = new RecordingContext();

        new TextEditorPlugin().Configure(context);
        var provider = new MiniProvider(context.Services);

        Assert.Single(context.SettingsPages, static page => page is ProblemsSettings);
        var preferences = Assert.Single(context.SettingsPages.OfType<TextEditorPreferences>());
        Assert.Same(preferences, provider.GetRequiredService<TextEditorPreferences>());
        var kind = Assert.IsType<TextDocumentKind>(provider.GetRequiredService<IWorkspaceDocumentKind>());
        Assert.Same(kind, provider.GetRequiredService<TextDocumentKind>());
        Assert.Same(provider.GetRequiredService<OpenTextDocuments>(), provider.GetRequiredService<OpenTextDocuments>());
        var registered = Assert.Single(context.Kinds);
        Assert.Equal(("gaya.text", "Text"), (registered.Id, registered.Title));

        var panel = context.PanelDescriptors[0];
        Assert.True(panel.IsDocumentBound);
        Assert.Equal("gaya.text.editor", panel.Id);
        Assert.Equal(PanelPlacement.Center, panel.DefaultPlacement);
        Assert.Equal(["gaya.text"], panel.DocumentKinds);
        Assert.IsType<TextEditorPanel>(panel.DocumentFactory!(provider, new DocumentInfo("doc-1", "gaya.text", "a")));
        Assert.IsType<DiffPanel>(panel.DocumentFactory(provider, new DocumentInfo("diff:a", "gaya.text", "a")));
    }

    [Fact]
    public void ContributesTheReferencesPanelAndTheEditorCommands()
    {
        var context = new RecordingContext();
        new TextEditorPlugin().Configure(context);
        var shell = Substitute.For<IShellHost>();
        context.Services.AddSingleton(shell);
        var provider = new MiniProvider(context.Services);

        var panel = Assert.Single(
            context.PanelDescriptors, static descriptor => descriptor.Id == ReferencesPanel.PanelId);
        Assert.Equal(
            (PanelPlacement.Bottom, false, false),
            (panel.DefaultPlacement, panel.OpenByDefault, panel.IsDocumentBound));
        Assert.IsType<ReferencesPanel>(panel.Factory(provider));
        Assert.Same(provider.GetRequiredService<ReferenceResults>(), provider.GetRequiredService<ReferenceResults>());
        Assert.Equal(
            [
                "gaya.text.goToTypeDefinition", "gaya.text.formatDocument", "gaya.text.formatSelection",
                "gaya.text.renameSymbol", "gaya.text.quickFix", "gaya.text.references", "gaya.text.outline",
                "gaya.text.problems", "gaya.text.toggleWrap", "gaya.text.goToWorkspaceSymbol",
                "gaya.text.findInFiles",
            ],
            context.CommandDescriptors.Select(static command => command.Id));

        context.CommandDescriptors.Single(static command => command.Id == ReferencesPanel.PanelId).Execute(provider);
        shell.Received(1).ShowPanel(ReferencesPanel.PanelId);

        var binding = Assert.Single(context.Bindings, static binding => binding.CommandId == TextEditorCommands.ToggleWrap);
        Assert.Equal(("gaya.text.toggleWrap", "Alt+Z", true),
            (binding.CommandId, binding.Display, binding.WorksInTextInput));
        var settings = Substitute.For<IEditorSettings>();
        context.Services.AddSingleton(settings);
        provider = new MiniProvider(context.Services);
        context.CommandDescriptors.Single(static command => command.Id == "gaya.text.toggleWrap").Execute(provider);
        Assert.True(provider.GetRequiredService<TextEditorPreferences>().WrapLines);
        settings.Received(1).NotifyChanged(TextEditorPreferences.PageId);
    }

    [Fact]
    public void ContributesTheOutlineAndProblemsPanelsTheStatusItemAndTheSymbolBox()
    {
        var context = new RecordingContext();
        new TextEditorPlugin().Configure(context);
        var shell = Substitute.For<IShellHost>();
        context.Services.AddSingleton(shell);
        var provider = new MiniProvider(context.Services);

        var outline = Assert.Single(context.PanelDescriptors, static panel => panel.Id == OutlinePanel.PanelId);
        var problems = Assert.Single(context.PanelDescriptors, static panel => panel.Id == ProblemsPanel.PanelId);
        Assert.Equal((PanelPlacement.Right, false), (outline.DefaultPlacement, outline.OpenByDefault));
        Assert.Equal((PanelPlacement.Bottom, false), (problems.DefaultPlacement, problems.OpenByDefault));
        Assert.IsType<OutlinePanel>(outline.Factory(provider));
        Assert.IsType<ProblemsPanel>(problems.Factory(provider));

        var status = context.ChromeDescriptors.Where(static chrome => chrome.Slot == ChromeSlot.StatusBar)
            .OrderBy(static chrome => chrome.Order).Select(chrome => chrome.Factory(provider)).ToList();
        Assert.Collection(status, static item => Assert.IsType<ProblemsStatusItem>(item),
            static item => Assert.IsType<CaretStatusItem>(item));
        var overlay = Assert.Single(context.ChromeDescriptors, static chrome => chrome.Slot == ChromeSlot.Overlay);
        Assert.IsType<WorkspaceSymbolPicker>(overlay.Factory(provider));
        Assert.Same(provider.GetRequiredService<WorkspaceEditApplier>(),
            provider.GetRequiredService<IWorkspaceEditApplier>());
    }

    [Fact]
    public void TheSymbolCommandNeedsASourceAndOpensTheBox()
    {
        var context = new RecordingContext();
        new TextEditorPlugin().Configure(context);
        var command = context.CommandDescriptors.Single(
            static item => item.Id == TextEditorCommands.GoToWorkspaceSymbol);
        Assert.False(command.CanExecute!(new MiniProvider(context.Services)));

        context.Services.AddSingleton(Substitute.For<IWorkspaceSymbolSource>());
        var provider = new MiniProvider(context.Services);
        Assert.True(command.CanExecute!(provider));
        command.Execute(provider);

        Assert.True(provider.GetRequiredService<WorkspaceSymbolSearch>().IsOpen);
    }

    [Fact]
    public void FindInFilesOpensOneSearchTabForTheSelectedText()
    {
        using var folder = new TestFolder();
        var registry = new OpenTextDocuments();
        folder.Write("a.txt", "some text");
        folder.Open("a.txt", registry: registry).State.Document.SetSelections([new TextSelection(5, 9)]);
        var context = new RecordingContext();
        new TextEditorPlugin().Configure(context);
        var command = context.CommandDescriptors.Single(static item => item.Id == TextEditorCommands.FindInFiles);
        Assert.False(command.CanExecute!(new MiniProvider(context.Services)));

        var documents = Substitute.For<IDocumentService>();
        documents.Active.Returns(new DocumentInfo("a.txt", TextDocumentKind.KindId, "a"));
        var workspace = Substitute.For<IWorkspaceContext>();
        workspace.RootPath.Returns(folder.Root);
        var tabs = new Tabs();
        context.Services.AddSingleton(registry);
        context.Services.AddSingleton(documents);
        context.Services.AddSingleton(workspace);
        context.Services.AddSingleton<IDocumentTabs>(tabs);
        var provider = new MiniProvider(context.Services);
        Assert.True(command.CanExecute!(provider));

        command.Execute(provider);
        using var search = Assert.IsType<SearchDocument>(tabs.Opened);
        Assert.Equal(new SearchQuery("text"), search.Query);
        Assert.True(search.FocusRequested);

        documents.Active.Returns((IDocument?)null);
        command.Execute(provider);
        Assert.Equal(new SearchQuery("text"), search.Query);
        var editor = context.PanelDescriptors.Single(static panel => panel.Id == TextEditorPanel.PanelId);
        Assert.IsType<SearchPanel>(editor.DocumentFactory!(provider, new DocumentInfo(search.Id, search.Kind, "")));
    }

    sealed class Tabs : IDocumentTabs
    {
        public IWorkspaceDocument? Opened { get; private set; }

        public bool OpenTab(string id, Func<IDocumentHistory, IWorkspaceDocument> create)
        {
            Opened ??= create(new FakeHistory());
            return true;
        }
    }

    [Fact]
    public void TheEditorCommandsActOnTheActiveTextDocument()
    {
        using var folder = new TestFolder();
        var registry = new OpenTextDocuments();
        folder.Write("a.txt", "text");
        var document = folder.Open("a.txt", registry: registry);
        var formatting = Substitute.For<IFormattingProvider>();
        formatting.FormatAsync(default, 0, 0, default, TestContext.Current.CancellationToken).ReturnsForAnyArgs(Task.FromResult<IReadOnlyList<TextEdit>>([]));
        document.State.Language = document.State.Language with { Formatting = formatting };
        var requests = new List<NavigationRequest>();
        document.State.NavigationRequested += requests.Add;
        var documents = Substitute.For<IDocumentService>();
        documents.Active.Returns(new DocumentInfo("a.txt", TextDocumentKind.KindId, "a"));
        var context = new RecordingContext();
        new TextEditorPlugin().Configure(context);
        context.Services.AddSingleton(registry);
        context.Services.AddSingleton(documents);
        var provider = new MiniProvider(context.Services);
        CommandDescriptor Command(string id) => context.CommandDescriptors.Single(command => command.Id == id);

        Command("gaya.text.goToTypeDefinition").Execute(provider);
        Command("gaya.text.formatDocument").Execute(provider);
        Command("gaya.text.formatSelection").Execute(provider);

        Assert.Equal(NavigationKind.TypeDefinition, Assert.Single(requests).Kind);
        _ = formatting.Received(2).FormatAsync(Arg.Any<TextSnapshot>(), Arg.Any<int>(), Arg.Any<int>(),
            Arg.Any<FormattingOptions>(), Arg.Any<CancellationToken>());
        Assert.True(Command("gaya.text.formatDocument").CanExecute!(provider));

        documents.Active.Returns(new DocumentInfo("a.txt", "other.kind", "a"));
        Assert.False(Command("gaya.text.formatDocument").CanExecute!(provider));
        documents.Active.Returns((IDocument?)null);
        Assert.False(Command("gaya.text.goToTypeDefinition").CanExecute!(provider));
        Command("gaya.text.goToTypeDefinition").Execute(provider);
        Assert.Single(requests);
    }

    [Fact]
    public void ServesTheExtensionsRegisteredByOtherPlugins()
    {
        var context = new RecordingContext();
        new TextEditorPlugin().Configure(context);
        context.Services.AddSingleton<ITextDocumentExtension, NoExtension>();
        var provider = new MiniProvider(context.Services);

        Assert.IsType<NoExtension>(Assert.Single(provider.GetServices<ITextDocumentExtension>()));
        Assert.NotNull(provider.GetRequiredService<TextDocumentKind>());
    }

    /// <summary>Kind discovery leaves extensions unresolved until the workspace can supply its source opener.</summary>
    [Fact]
    public void KindDiscoveryDefersExtensionsThatNeedTheWorkspace()
    {
        using var folder = new TestFolder();
        var path = folder.Write("a.txt", "text");
        var context = new RecordingContext();
        new TextEditorPlugin().Configure(context);
        var workspaceReady = false;
        var extension = Substitute.For<ITextDocumentExtension>();
        context.Services.AddSingleton(_ =>
        {
            Assert.True(workspaceReady);
            return extension;
        });
        var provider = new MiniProvider(context.Services);

        var kind = provider.GetRequiredService<IWorkspaceDocumentKind>();
        Assert.True(kind.CanOpen(path));
        workspaceReady = true;
        using var document = kind.Open(new DocumentOpenContext(path, "a", false, folder.History));

        extension.Received(1).Attach(Assert.IsType<TextWorkspaceDocument>(document));
    }

    sealed class NoExtension : ITextDocumentExtension
    {
        public IDisposable? Attach(ITextDocumentHost document) => null;
    }

    sealed class RecordingContext : IPluginContext, IPanelRegistry, IDocumentKindRegistry, ISettingsRegistry,
        ICommandRegistry, IChromeRegistry, IShortcutRegistry
    {
        public IServiceCollection Services { get; } = new ServiceCollection();

        public List<PanelDescriptor> PanelDescriptors { get; } = [];

        public List<DocumentKind> Kinds { get; } = [];

        public List<object> SettingsPages { get; } = [];

        public IPanelRegistry Panels => this;

        public IDocumentKindRegistry DocumentKinds => this;

        public ISettingsRegistry Settings => this;

        public List<CommandDescriptor> CommandDescriptors { get; } = [];

        public ICommandRegistry Commands => this;

        public IMenuRegistry Menus { get; } = Substitute.For<IMenuRegistry>();

        public List<KeyBinding> Bindings { get; } = [];

        public IShortcutRegistry Shortcuts => this;

        void IShortcutRegistry.Add(KeyBinding binding) => Bindings.Add(binding);

        void IShortcutRegistry.Remove(string commandId) => throw new NotSupportedException();

        public List<ChromeDescriptor> ChromeDescriptors { get; } = [];

        public IChromeRegistry Chrome => this;

        public IThemeTokenRegistry Themes => throw new NotSupportedException();

        public ILogger Logger => NullLogger.Instance;

        public IReadOnlyList<string> CommandLineArgs => [];

        void IPanelRegistry.Register(PanelDescriptor descriptor) => PanelDescriptors.Add(descriptor);

        void IPanelRegistry.Remove(string panelId) => throw new NotSupportedException();

        void IChromeRegistry.Register(ChromeDescriptor descriptor) => ChromeDescriptors.Add(descriptor);

        void IChromeRegistry.Replace(ChromeDescriptor descriptor) => throw new NotSupportedException();

        void IChromeRegistry.Remove(string chromeId) => throw new NotSupportedException();

        void ICommandRegistry.Register(CommandDescriptor descriptor) => CommandDescriptors.Add(descriptor);

        void ICommandRegistry.Remove(string commandId) => throw new NotSupportedException();

        void IDocumentKindRegistry.Register(DocumentKind kind) => Kinds.Add(kind);

        void IDocumentKindRegistry.Remove(string kindId) => throw new NotSupportedException();

        void ISettingsRegistry.Register(object target) => SettingsPages.Add(target);

        void ISettingsRegistry.Remove(string pageId) => throw new NotSupportedException();
    }
}
