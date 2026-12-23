namespace Gaya.TextEditor.Lsp.Tests;

public sealed class DiagnosticsTests
{
    [Fact]
    public async Task PushedDiagnosticsReachTheEditorThroughUpdate()
    {
        await using var rig = new Rig();
        var server = await rig.StartAsync();
        var (state, document) = await rig.OpenAsync("let x = 1;\nlet y = 2;");
        state.Language = document.Apply(state.Language);
        Run(state);
        Assert.Empty(state.Diagnostics);

        await Publish(
            server,
            document,
            state.Document.Version,
            Diagnostic(1, 4, 1, 5, 2, "unused", "IDE1"),
            Diagnostic(0, 0, 0, 3, null, "bare"),
            Diagnostic(5, 0, 5, 1, 1, "outside the text"));
        document.Update();
        Run(state);

        Assert.Equal(
            [
                new TextDiagnostic(15, 1, EditorSeverity.Warning, "unused (IDE1)") { Code = "IDE1" },
                new TextDiagnostic(0, 3, EditorSeverity.Error, "bare"),
            ],
            state.Diagnostics);
    }

    [Theory]
    [InlineData(1, EditorSeverity.Error)]
    [InlineData(2, EditorSeverity.Warning)]
    [InlineData(3, EditorSeverity.Information)]
    [InlineData(4, EditorSeverity.Hint)]
    public async Task SeveritiesMapToTheEditors(int lspSeverity, EditorSeverity expected)
    {
        await using var rig = new Rig();
        var server = await rig.StartAsync();
        var (state, document) = await rig.OpenAsync("abc");
        var provider = document.Apply(LanguageServices.PlainText).Diagnostics!;

        await Publish(server, document, state.Document.Version, Diagnostic(0, 0, 0, 1, lspSeverity, "m"));
        var result = await provider.GetDiagnosticsAsync(Snapshot(state), CancellationToken.None);
        Assert.Equal(expected, Assert.Single(result).Severity);
    }

    [Fact]
    public async Task PushedDiagnosticsMoveAlongWithEditsAndAStalePublishIsIgnored()
    {
        await using var rig = new Rig();
        var server = await rig.StartAsync();
        var (state, document) = await rig.OpenAsync("abcdef");
        var provider = document.Apply(LanguageServices.PlainText).Diagnostics!;
        var opened = state.Document.Version;
        await Publish(server, document, opened, Diagnostic(0, 3, 0, 5, 1, "late"));

        state.ApplyEdits([new TextEdit(0, 0, "12")]);
        var shifted = await provider.GetDiagnosticsAsync(Snapshot(state), CancellationToken.None);
        Assert.Equal([new TextDiagnostic(5, 2, EditorSeverity.Error, "late")], shifted);

        await Publish(server, document, opened, Diagnostic(0, 0, 0, 1, 1, "stale"));
        Assert.Equal(shifted, await provider.GetDiagnosticsAsync(Snapshot(state), CancellationToken.None));

        await Publish(server, document, state.Document.Version);
        Assert.Empty(await provider.GetDiagnosticsAsync(Snapshot(state), CancellationToken.None));
    }

    [Fact]
    public async Task ADiagnosticThatNoLongerFitsTheTextIsDropped()
    {
        await using var rig = new Rig();
        var server = await rig.StartAsync();
        var (state, document) = await rig.OpenAsync("abcdef");
        var provider = document.Apply(LanguageServices.PlainText).Diagnostics!;
        await Publish(server, document, null, Diagnostic(0, 4, 0, 6, 1, "end"));
        var before = Snapshot(state);

        state.Text = "abc";
        var after = await provider.GetDiagnosticsAsync(Snapshot(state), CancellationToken.None);
        Assert.Empty(after);
        Assert.Single(await provider.GetDiagnosticsAsync(before, CancellationToken.None));
    }

    [Fact]
    public async Task DiagnosticsPublishedForOtherFilesAreIgnored()
    {
        await using var rig = new Rig();
        var server = await rig.StartAsync();
        var (state, document) = await rig.OpenAsync("abc");
        var provider = document.Apply(LanguageServices.PlainText).Diagnostics!;

        await server.NotifyAsync(LspMethods.PublishDiagnostics, new JsonObject
        {
            ["uri"] = "file:///elsewhere.txt",
            ["diagnostics"] = new JsonArray(Diagnostic(0, 0, 0, 1, 1, "other")),
        });
        await server.RequestAsync(LspMethods.WorkDoneProgressCreate, new JsonObject { ["token"] = 1 });
        Assert.Empty(await provider.GetDiagnosticsAsync(Snapshot(state), CancellationToken.None));
    }

    [Fact]
    public async Task PulledDiagnosticsReplacePushedOnesAndKeepTheResultId()
    {
        var capabilities = Rig.Full();
        capabilities["diagnosticProvider"] = new JsonObject { ["identifier"] = "syntax" };
        var reports = new Queue<JsonNode>(
        [
            new JsonObject
            {
                ["kind"] = "full",
                ["resultId"] = "r1",
                ["items"] = new JsonArray(Diagnostic(0, 0, 0, 2, 1, "pulled")),
            },
            new JsonObject { ["kind"] = "unchanged", ["resultId"] = "r2" },
        ]);
        await using var rig = new Rig(capabilities, (server, _) =>
            server.Handle(LspMethods.DocumentDiagnostic, _ => reports.Dequeue()));
        await rig.StartAsync();
        var (state, document) = await rig.OpenAsync("abc");
        var provider = document.Apply(LanguageServices.PlainText).Diagnostics!;

        var first = await provider.GetDiagnosticsAsync(Snapshot(state), CancellationToken.None);
        var second = await provider.GetDiagnosticsAsync(Snapshot(state), CancellationToken.None);

        Assert.Equal([new TextDiagnostic(0, 2, EditorSeverity.Error, "pulled")], first);
        Assert.Equal(first, second);
        var requests = rig.Server.Of(LspMethods.DocumentDiagnostic);
        Assert.Equal("syntax", requests[0].At("identifier").GetString());
        Assert.False(requests[0].Params.TryGetProperty("previousResultId", out _));
        Assert.Equal("r1", requests[1].At("previousResultId").GetString());
    }

    /// <summary>A push that arrives while a pull is in flight is newer than the pull's answer, which must not replace
    /// it.</summary>
    [Fact]
    public async Task APushReceivedWhileAPullIsInFlightWinsOverThePull()
    {
        var capabilities = Rig.Full();
        capabilities["diagnosticProvider"] = new JsonObject();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var rig = new Rig(capabilities, (server, _) =>
            server.HandleAsync(LspMethods.DocumentDiagnostic, async _ =>
            {
                await release.Task;
                return new JsonObject
                {
                    ["kind"] = "full",
                    ["resultId"] = "old",
                    ["items"] = new JsonArray(Diagnostic(0, 0, 0, 1, 1, "older pull")),
                };
            }));
        var server = await rig.StartAsync();
        var (state, document) = await rig.OpenAsync("abc");
        var provider = document.Apply(LanguageServices.PlainText).Diagnostics!;

        var pulled = provider.GetDiagnosticsAsync(Snapshot(state), CancellationToken.None);
        await server.WaitFor(LspMethods.DocumentDiagnostic);
        await Publish(server, document, state.Document.Version, Diagnostic(0, 1, 0, 2, 2, "newer push"));
        release.SetResult();

        Assert.Equal([new TextDiagnostic(1, 1, EditorSeverity.Warning, "newer push")], await pulled);
    }

    [Fact]
    public async Task ARefreshRequestMakesTheEditorAskAgain()
    {
        var capabilities = Rig.Full();
        capabilities["diagnosticProvider"] = new JsonObject();
        var answers = 0;
        await using var rig = new Rig(capabilities, (server, _) =>
            server.Handle(LspMethods.DocumentDiagnostic, _ => new JsonObject
            {
                ["kind"] = "full",
                ["items"] = new JsonArray(Diagnostic(0, 0, 0, 1, 1, "answer " + Interlocked.Increment(ref answers))),
            }));
        var server = await rig.StartAsync();
        var (state, document) = await rig.OpenAsync("abc");
        state.Language = document.Apply(state.Language);
        await ShowsAsync(state, static numbers => numbers.Count > 0);
        var before = Volatile.Read(ref answers);

        await server.RequestAsync(LspMethods.DiagnosticRefresh, null);
        document.Update();
        await ShowsAsync(state, numbers => numbers.Count > 0 && numbers[0] > before);
    }

    /// <summary>Runs the editor's frames until the numbers of the answers it shows satisfy the condition.</summary>
    static async Task ShowsAsync(TextEditorState state, Func<List<int>, bool> condition)
    {
        var deadline = DateTime.UtcNow + FakeServer.Patience;
        for (var now = 1.0; DateTime.UtcNow < deadline; now += 1)
        {
            state.Update(now);
            var numbers = state.Diagnostics.Select(static diagnostic => int.Parse(diagnostic.Message[7..])).ToList();
            if (condition(numbers))
            {
                return;
            }
            await Task.Yield();
        }
        throw new TimeoutException("The editor never showed the awaited diagnostics");
    }

    static void Run(TextEditorState state)
    {
        state.Update(100);
        state.Update(101);
    }

    static async Task Publish(FakeServer server, LspDocument document, int? version, params JsonObject[] diagnostics)
    {
        await server.NotifyAsync(LspMethods.PublishDiagnostics, new JsonObject
        {
            ["uri"] = document.Uri,
            ["version"] = version,
            ["diagnostics"] = new JsonArray([.. diagnostics.Select(static diagnostic => (JsonNode?)diagnostic)]),
        });
        await server.RequestAsync(LspMethods.WorkDoneProgressCreate, new JsonObject { ["token"] = 1 });
    }

    static JsonObject Diagnostic(int startLine, int startCharacter, int endLine, int endCharacter, int? severity,
        string message, string? code = null) => new()
        {
            ["range"] = new JsonObject
            {
                ["start"] = new JsonObject { ["line"] = startLine, ["character"] = startCharacter },
                ["end"] = new JsonObject { ["line"] = endLine, ["character"] = endCharacter },
            },
            ["severity"] = severity,
            ["message"] = message,
            ["code"] = code,
        };

    static TextSnapshot Snapshot(TextEditorState state) => new(state.Document.Buffer, state.Document.Version);
}
