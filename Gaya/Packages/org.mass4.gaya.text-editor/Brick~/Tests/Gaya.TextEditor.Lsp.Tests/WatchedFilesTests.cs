namespace Gaya.TextEditor.Lsp.Tests;

/// <summary>The files an applied workspace edit writes while no document has them open, and which servers are told
/// of them (<c>workspace/didChangeWatchedFiles</c>).</summary>
public sealed class WatchedFilesTests : RefactoringFixture
{
    JsonObject Rewrite(string name) => DocumentEdit(name, null, Edit(0, 0, 3, "two"));

    JsonObject Create(string name) => new() { ["kind"] = "create", ["uri"] = UriOf(name) };

    static JsonObject Watchers(string id, params (string Glob, int? Kind)[] watchers) => new()
    {
        ["registrations"] = new JsonArray(new JsonObject
        {
            ["id"] = id,
            ["method"] = LspMethods.DidChangeWatchedFiles,
            ["registerOptions"] = new JsonObject
            {
                ["watchers"] = new JsonArray([.. watchers.Select(static watcher => (JsonNode?)new JsonObject
                {
                    ["globPattern"] = watcher.Glob,
                    ["kind"] = watcher.Kind,
                })]),
            },
        }),
    };

    async Task<bool> ApplyAsync(FakeServer server, params JsonObject[] changes)
    {
        var answer = server.RequestAsync(
            LspMethods.ApplyEdit, new JsonObject { ["label"] = "Edit", ["edit"] = WorkspaceEditOf(changes) });
        await PumpAsync(answer);
        return (await answer).GetProperty("applied").GetBoolean();
    }

    static List<(string Uri, int Type)> Events(Message message) =>
    [
        .. message.At("changes").EnumerateArray()
            .Select(static change => (change.GetProperty("uri").GetString()!, change.GetProperty("type").GetInt32())),
    ];

    async Task<(FakeServer Server, LanguageServerHost Host)> StartAsync()
    {
        Folder.Write("b.txt", "one");
        Folder.Write("c.log", "one");
        var (host, factory) = StartHost(Capabilities());
        var (_, _, server) = await AttachAsync(host, factory, "a.txt", "one");
        return (server, host);
    }

    /// <summary>With a sentinel the test knows the first notification of a server that heard nothing before is the
    /// sentinel's: it registers a watcher of <c>.log</c> files and changes one.</summary>
    async Task<List<(string Uri, int Type)>> SentinelEventsAsync(FakeServer server)
    {
        await server.RequestAsync(LspMethods.RegisterCapability, Watchers("sentinel", ("**/*.log", null)));
        Assert.True(await ApplyAsync(server, Rewrite("c.log")));
        var events = Events(await server.WaitFor(LspMethods.DidChangeWatchedFiles));
        Assert.Single(server.Of(LspMethods.DidChangeWatchedFiles));
        return events;
    }

    /// <summary>A server whose watchers match hears of the closed files the edit changed and created, in the order the
    /// edit names them, and not of the open document or of files that match no watcher.</summary>
    [Fact]
    public async Task AMatchingRegistrationHearsOfClosedFilesChangedAndCreated()
    {
        var (server, _) = await StartAsync();
        await server.RequestAsync(LspMethods.RegisterCapability, Watchers("w", ("**/*.txt", null)));

        Assert.True(await ApplyAsync(
            server, Rewrite("a.txt"), Rewrite("c.log"), Rewrite("b.txt"), Create("made.txt"),
            DocumentEdit("made.txt", null, Edit(0, 0, 0, "fresh"))));

        Assert.Equal([(UriOf("b.txt"), 2), (UriOf("made.txt"), 1)],
            Events(await server.WaitFor(LspMethods.DidChangeWatchedFiles)));
        Assert.Single(server.Of(LspMethods.DidChangeWatchedFiles));
    }

    /// <summary>A watcher that matches no changed file sends nothing.</summary>
    [Fact]
    public async Task ARegistrationThatMatchesNoChangedFileHearsNothing()
    {
        var (server, _) = await StartAsync();
        await server.RequestAsync(LspMethods.RegisterCapability, Watchers("w", ("**/*.cs", null)));

        Assert.True(await ApplyAsync(server, Rewrite("b.txt")));

        Assert.Equal([(UriOf("c.log"), 2)], await SentinelEventsAsync(server));
    }

    /// <summary>A server that registered no watchers is not told anything, as the client announced it supports
    /// dynamic registration.</summary>
    [Fact]
    public async Task AServerWithoutARegistrationHearsNothing()
    {
        var (server, _) = await StartAsync();

        Assert.True(await ApplyAsync(server, Rewrite("b.txt"), Create("made.txt")));

        Assert.Equal([(UriOf("c.log"), 2)], await SentinelEventsAsync(server));
    }

    /// <summary>A watcher hears only the kinds of change it asked for.</summary>
    [Fact]
    public async Task AWatcherHearsOnlyTheKindsItAskedFor()
    {
        var (server, _) = await StartAsync();
        await server.RequestAsync(LspMethods.RegisterCapability, Watchers("w", ("**/*.txt", 1)));

        Assert.True(await ApplyAsync(server, Rewrite("b.txt"), Create("made.txt")));

        Assert.Equal([(UriOf("made.txt"), 1)], Events(await server.WaitFor(LspMethods.DidChangeWatchedFiles)));
    }

    /// <summary>A registration that was withdrawn is no longer heard.</summary>
    [Fact]
    public async Task AnUnregisteredWatcherHearsNothing()
    {
        var (server, _) = await StartAsync();
        await server.RequestAsync(LspMethods.RegisterCapability, Watchers("w", ("**/*.txt", null)));
        await server.RequestAsync(LspMethods.UnregisterCapability, new JsonObject
        {
            ["unregisterations"] = new JsonArray(
                new JsonObject { ["id"] = "w", ["method"] = LspMethods.DidChangeWatchedFiles }),
        });

        Assert.True(await ApplyAsync(server, Rewrite("b.txt")));

        Assert.Equal([(UriOf("c.log"), 2)], await SentinelEventsAsync(server));
    }

    /// <summary>An edit that was refused wrote nothing and tells nobody.</summary>
    [Fact]
    public async Task ARefusedEditTellsNoServer()
    {
        var (server, _) = await StartAsync();
        await server.RequestAsync(LspMethods.RegisterCapability, Watchers("w", ("**/*.txt", null)));

        Assert.False(await ApplyAsync(server, Rewrite("b.txt"), DocumentEdit("a.txt", 99, Edit(0, 0, 3, "two"))));

        Assert.Equal([(UriOf("c.log"), 2)], await SentinelEventsAsync(server));
    }

    /// <summary>Every running server whose watchers match is told, not only the one that asked for the edit.</summary>
    [Fact]
    public async Task EveryRunningServerWithMatchingWatchersIsTold()
    {
        Folder.Write("b.txt", "one");
        Folder.Write("n.md", "one");
        var (host, factory) = StartHost(Capabilities(), more: [("md", ".md")]);
        var (_, _, texts) = await AttachAsync(host, factory, "a.txt", "one");
        host.Attach(Folder.Open("n.md", registry: Registry).State, Folder.PathOf("n.md"), "markdown");
        await factory.WaitForLaunchAsync(2);
        var notes = factory.Started[1].Server;
        await notes.WaitFor(LspMethods.DidOpen);
        await texts.RequestAsync(LspMethods.RegisterCapability, Watchers("w", ("**/*.txt", null)));
        await notes.RequestAsync(LspMethods.RegisterCapability, Watchers("w", ("**/*.cs", null)));

        Assert.True(await ApplyAsync(notes, Rewrite("b.txt")));

        Assert.Equal([(UriOf("b.txt"), 2)], Events(await texts.WaitFor(LspMethods.DidChangeWatchedFiles)));
        Assert.Empty(notes.Of(LspMethods.DidChangeWatchedFiles));
    }
}
