using Microsoft.Extensions.DependencyInjection;

namespace Gaya.TextEditor.Lsp;

/// <summary>
/// Contributes the language server client to the text editor: documents whose files a registered
/// <see cref="LanguageServerDefinition"/> serves get its diagnostics, completion, hover and signature help.
/// </summary>
[Plugin("gaya.text-editor.lsp", "Language Servers")]
[PluginDependsOn("gaya.text-editor")]
public sealed class LanguageServerPlugin : IPlugin
{
    static readonly TimeSpan ShutdownWait = TimeSpan.FromSeconds(10);

    ILogger? logger;

    /// <inheritdoc />
    public void Configure(IPluginContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var logger = this.logger = context.Logger;
        var services = context.Services;
        services.AddSingleton<IServerTransportFactory, ProcessTransportFactory>();
        services.AddSingleton(provider => new LanguageServerHost(
            provider.GetRequiredService<ILanguageServerCatalog>(), provider.GetRequiredService<IWorkspaceContext>(),
            logger, provider.GetRequiredService<IServerTransportFactory>())
        {
            Navigation = new NavigationTargets(provider.GetService<ISourceOpener>(),
                provider.GetService<ReferenceResults>(),
                () => provider.GetService<IShellHost>()?.ShowPanel(ReferencesPanel.PanelId)),
            EditApplier = provider.GetService<IWorkspaceEditApplier>(),
        });
        services.AddSingleton<IWorkspaceProblemSource>(provider => new WorkspaceAnalyzer(
            provider.GetRequiredService<ILanguageServerCatalog>(), provider.GetRequiredService<IWorkspaceContext>(),
            logger, provider.GetRequiredService<IServerTransportFactory>()));
        services.AddSingleton<IWorkspaceSymbolSource>(provider =>
            new LspWorkspaceSymbolSource(provider.GetRequiredService<LanguageServerHost>(), logger));
        services.AddSingleton<LanguageServerExtension>();
        services.AddSingleton<ITextDocumentExtension>(static provider =>
            provider.GetRequiredService<LanguageServerExtension>());
    }

    /// <inheritdoc />
    public void Tick(IServiceProvider services, float deltaTime)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.GetService<LanguageServerExtension>()?.Update();
    }

    /// <inheritdoc />
    public void Stop(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.GetService<LanguageServerHost>() is { } host
            && !host.DisposeAsync().AsTask().Wait(ShutdownWait))
        {
            logger?.LogWarning(
                "The language servers did not shut down in {Seconds} s", ShutdownWait.TotalSeconds);
        }
    }
}
