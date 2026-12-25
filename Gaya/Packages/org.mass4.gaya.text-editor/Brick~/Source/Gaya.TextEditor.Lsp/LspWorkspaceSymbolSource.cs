namespace Gaya.TextEditor.Lsp;

/// <summary>Searches the symbols of the workspace on every running language server that supports it
/// (<c>workspace/symbol</c>) and merges the matches, in the order the servers ranked them.</summary>
/// <param name="host">The language servers of the workspace.</param>
/// <param name="logger">Where a server's failure to answer is reported.</param>
public sealed class LspWorkspaceSymbolSource(LanguageServerHost host, ILogger logger) : IWorkspaceSymbolSource
{
    const int MaxResults = 200;

    /// <inheritdoc />
    public async Task<IReadOnlyList<WorkspaceSymbolItem>> SearchAsync(string query, CancellationToken cancellation)
    {
        var clients = host.Clients.Values.Where(static client => client.Features is { SupportsWorkspaceSymbols: true });
        var lists = await Task.WhenAll(clients.Select(client => SearchAsync(client, query, cancellation)))
            .ConfigureAwait(false);
        return [.. lists.SelectMany(static list => list).Take(MaxResults)];
    }

    async Task<IReadOnlyList<WorkspaceSymbolItem>> SearchAsync(
        LanguageClient client, string query, CancellationToken cancellation)
    {
        try
        {
            var parameters = JsonSerializer.SerializeToNode(
                new WorkspaceSymbolParams(query), LspJsonContext.Default.WorkspaceSymbolParams);
            var answer = await client.RequestAsync(LspMethods.WorkspaceSymbol, parameters, cancellation)
                .ConfigureAwait(false);
            return answer is { } result
                ? [.. LspShapes.WorkspaceSymbols(result).Select(Map).OfType<WorkspaceSymbolItem>()]
                : [];
        }
        catch (Exception error) when (error is JsonRpcException or InvalidOperationException or JsonException
                                          or IOException)
        {
            logger.LogDebug("{Server} did not answer the symbol search: {Reason}", client.DefinitionId, error.Message);
            return [];
        }
    }

    static WorkspaceSymbolItem? Map(SymbolInformation symbol) => FileUris.ToPath(symbol.Location.Uri) is { } path
        ? new WorkspaceSymbolItem(symbol.Name, symbol.Kind.ToString(), symbol.ContainerName ?? string.Empty, path,
            symbol.Location.Range.Start.Line, symbol.Location.Range.Start.Character)
        : null;
}
