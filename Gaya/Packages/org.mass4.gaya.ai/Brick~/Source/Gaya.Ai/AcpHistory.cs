using System.Globalization;

namespace Gaya.Ai;

/// <summary>The conversations an ACP agent keeps itself, as far as it can list, load and delete them.</summary>
sealed class AcpHistory(AcpProvider provider) : IAgentHistory
{
    const int MostListed = 200;

    // What OpenCode calls a conversation nobody wrote in yet.
    const string Untitled = "New session - ";

    public async Task<IReadOnlyList<StoredChat>> ListAsync(string folder, CancellationToken cancellation = default)
    {
        await using var peer = provider.Open(folder);
        if (!await CanAsync(peer, "list", cancellation).ConfigureAwait(false))
        {
            return [];
        }

        List<StoredChat> chats = [];
        string? cursor = null;
        do
        {
            var parameters = new JsonObject { ["cwd"] = folder };
            if (cursor is not null)
            {
                parameters["cursor"] = cursor;
            }

            var page = await AcpProvider.CallAsync(peer, "session/list", parameters, cancellation)
                .ConfigureAwait(false);
            chats.AddRange(page.Items("sessions").Select(Describe).Where(static c => c.Title.Length > 0
                && !c.Title.StartsWith(Untitled, StringComparison.Ordinal)));
            cursor = page.Str("nextCursor");
        }
        while (cursor is not null && chats.Count < MostListed);
        return chats;
    }

    public async Task<IReadOnlyList<ChatEntry>> ReadAsync(string folder, string sessionId,
        CancellationToken cancellation = default)
    {
        await using var peer = provider.Open(folder);
        var reader = new HistoryReader();
        var updates = new AcpUpdates(new AcpConfig()) { Emit = reader.Add };
        var said = new StringBuilder();
        var done = false;
        void Say()
        {
            reader.User(said.ToString(), DateTimeOffset.MinValue);
            said.Clear();
        }

        peer.Notified = (method, parameters) =>
        {
            lock (said)
            {
                if (done || method != "session/update" || parameters.Obj("update") is not { } update)
                {
                    return;
                }

                if (update.Str("sessionUpdate") == "user_message_chunk")
                {
                    said.Append(update.Obj("content").Str("text"));
                    return;
                }

                Say();
                updates.Handle(update);
            }
        };
        var hello = await AcpProvider.HandshakeAsync(peer, cancellation).ConfigureAwait(false);
        if (!hello.Obj("agentCapabilities").Flag("loadSession"))
        {
            throw new AgentException($"{provider.Name} cannot show earlier conversations.");
        }

        // The agent says everything again before it answers.
        await AcpProvider.CallAsync(peer, "session/load",
            new JsonObject { ["sessionId"] = sessionId, ["cwd"] = folder, ["mcpServers"] = new JsonArray() },
            cancellation).ConfigureAwait(false);
        lock (said)
        {
            done = true;
            Say();
            return reader.Finish();
        }
    }

    public async Task DeleteAsync(string folder, string sessionId, CancellationToken cancellation = default)
    {
        await using var peer = provider.Open(folder);
        if (!await CanAsync(peer, "delete", cancellation).ConfigureAwait(false))
        {
            throw new AgentException($"{provider.Name} cannot delete conversations.");
        }

        await AcpProvider.CallAsync(peer, "session/delete", new JsonObject { ["sessionId"] = sessionId }, cancellation)
            .ConfigureAwait(false);
    }

    static async Task<bool> CanAsync(RpcPeer peer, string ability, CancellationToken cancellation) =>
        (await AcpProvider.HandshakeAsync(peer, cancellation).ConfigureAwait(false)).Obj("agentCapabilities")
        .Obj("sessionCapabilities").At(ability) is not null;

    static StoredChat Describe(JsonNode session)
    {
        DateTimeOffset.TryParse(session.Str("updatedAt"), CultureInfo.InvariantCulture, out var updated);
        return new(session.Text("sessionId"), HistoryReader.TitleOf(session.Text("title")), updated);
    }
}
