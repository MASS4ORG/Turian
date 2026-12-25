namespace Gaya.Ai;

/// <summary>Codex' own conversations, through its app server.</summary>
/// <param name="open">Starts an app server in a folder.</param>
sealed class CodexHistory(Func<string, RpcPeer> open) : IAgentHistory
{
    const int MostListed = 200;
    static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    public Task<IReadOnlyList<StoredChat>> ListAsync(string folder, CancellationToken cancellation = default) =>
        AskAsync<IReadOnlyList<StoredChat>>(folder, async (peer, token) =>
        {
            List<StoredChat> chats = [];
            string? cursor = null;
            do
            {
                var page = await peer.CallAsync("thread/list", new JsonObject
                {
                    ["cwd"] = folder,
                    ["limit"] = 100,
                    ["cursor"] = cursor,
                    ["sourceKinds"] = new JsonArray("cli", "vscode", "exec", "appServer"),
                }, token).ConfigureAwait(false);
                chats.AddRange(page.Items("data").Select(Describe).Where(static c => c.Title.Length > 0));
                cursor = page.Str("nextCursor");
            }
            while (cursor is not null && chats.Count < MostListed);
            return chats;
        }, cancellation);

    public Task<IReadOnlyList<ChatEntry>> ReadAsync(string folder, string sessionId,
        CancellationToken cancellation = default) => AskAsync(folder, async (peer, token) =>
        {
            var reply = await peer.CallAsync("thread/read",
                new JsonObject { ["threadId"] = sessionId, ["includeTurns"] = true }, token).ConfigureAwait(false);
            var reader = new HistoryReader();
            var events = new CodexEvents { Emit = reader.Add };
            foreach (var turn in reply.Obj("thread").Items("turns").OfType<JsonObject>())
            {
                Take(turn, events, reader);
            }

            return reader.Finish();
        }, cancellation);

    public Task DeleteAsync(string folder, string sessionId, CancellationToken cancellation = default) =>
        AskAsync(folder, (peer, token) =>
            peer.CallAsync("thread/delete", new JsonObject { ["threadId"] = sessionId }, token), cancellation);

    static StoredChat Describe(JsonNode thread) => new(thread.Text("id"),
        HistoryReader.TitleOf(thread.Str("name") is { Length: > 0 } name ? name : thread.Text("preview")),
        DateTimeOffset.FromUnixTimeSeconds(thread.Long("updatedAt")));

    static void Take(JsonObject turn, CodexEvents events, HistoryReader reader)
    {
        var started = DateTimeOffset.FromUnixTimeSeconds(turn.Long("startedAt"));
        foreach (var item in turn.Items("items").OfType<JsonObject>())
        {
            if (item.Str("type") == "userMessage")
            {
                reader.User(string.Join('\n', item.Items("content").Select(static c => c.Str("text"))
                    .OfType<string>()), started);
            }
            else
            {
                events.Handle("item/completed", new JsonObject { ["item"] = item.DeepClone() });
            }
        }

        events.Handle("turn/completed", new JsonObject { ["turn"] = turn.DeepClone() });
    }

    async Task<T> AskAsync<T>(string folder, Func<RpcPeer, CancellationToken, Task<T>> ask,
        CancellationToken cancellation)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(Limit);
        await using var peer = open(folder);
        peer.Start();
        try
        {
            await CodexProvider.HandshakeAsync(peer, limit.Token).ConfigureAwait(false);
            return await ask(peer, limit.Token).ConfigureAwait(false);
        }
        catch (RpcError ex)
        {
            throw new AgentException(ex.Message, ex);
        }
        catch (OperationCanceledException ex) when (!cancellation.IsCancellationRequested)
        {
            throw new AgentException("Codex did not answer.", ex);
        }
    }
}
