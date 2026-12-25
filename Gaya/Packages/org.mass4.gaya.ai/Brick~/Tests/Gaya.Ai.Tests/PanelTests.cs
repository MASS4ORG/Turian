namespace Gaya.Ai.Tests;

/// <summary>The panel drawn headless over scripted agents, driven by clicks and keys.</summary>
[Collection(SerialTests.Name)]
public sealed partial class PanelTests : IDisposable
{
    const string Panel = ChatPanel.PanelId;

    readonly TempFolder folder = new();
    readonly FakeClock clock = new();
    readonly AiSettings settings = new();
    readonly AiPreferences preferences = new() { SendWith = SendKey.Enter };
    readonly WorkspaceContext workspace = new();
    readonly IEditorSettings stored = Substitute.For<IEditorSettings>();
    readonly WorkbenchFrame frame = new();
    readonly INotifications notifications = Substitute.For<INotifications>();
    readonly ScriptedProvider first = new()
    {
        Status = new(AgentAvailability.Ready, "1.0", "Claude Max"),
        Catalog = new(
            [
                new("big", "Big model with a really very long display name", "The large one")
                {
                    Efforts = ["low", "high"], DefaultEffort = "high",
                },
                new("small", "Small model"),
            ],
            [new("ask", "Ask before edits"), new("plan", "Plan")], "ask"),
        Kept = new(),
        Quota = new([new("5 hours", 42, DateTimeOffset.UnixEpoch), new("Week", 91, null)], DateTimeOffset.UnixEpoch),
    };

    readonly ScriptedProvider second = new()
    {
        Id = "other",
        Name = "Other",
        Catalog = new([new("o1", "Other model")], [], null),
    };

    readonly ScriptedProvider missing = new()
    {
        Id = "gone",
        Name = "Gone",
        Status = new(AgentAvailability.NotInstalled) { InstallUrl = "https://example.invalid/install" },
    };

    readonly ISourceOpener opener = Substitute.For<ISourceOpener>();
    readonly List<string> external = [];
    readonly ChatService service;
    readonly ChatModel model;
    float? dock;
    Action<Gui>? instead;

    /// <summary>Shows the panel over a model of its own.</summary>
    public PanelTests()
    {
        var source = Substitute.For<IAgentProviderSource>();
        source.Providers.Returns([first, second]);
        var services = new ServiceCollection().AddSingleton(source).AddSingleton(notifications)
            .AddSingleton(preferences).AddSingleton(stored).AddSingleton<IWorkspaceContext>(workspace).BuildServiceProvider();
        service = new([first, second, missing], folder.Path, settings, clock);
        model = new(service, settings, services);
        frame.Input.IsMouseButtonUp(Arg.Any<MouseButton>()).Returns(true);
        frame.Panels.Register(new PanelDescriptor(Panel, "Agent", PanelPlacement.Center,
            _ => new Dock(new ChatPanel(model, opener, NullLogger.Instance, target =>
            {
                external.Add(target);
                return true;
            }), () => dock, () => instead)));
    }

    // The panel in a dock as narrow as a test asks for, or another view in its place.
    sealed class Dock(IPanel inner, Func<float?> width, Func<Action<Gui>?> instead) : IPanel
    {
        public void Render(Gui gui)
        {
            if (instead() is { } view)
            {
                view(gui);
                return;
            }

            if (width() is not { } wide)
            {
                inner.Render(gui);
                return;
            }

            using (gui.Node(wide, -1).ExpandHeight().Enter())
            {
                inner.Render(gui);
            }
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        model.Dispose();
        frame.Dispose();
        folder.Dispose();
    }

    LayoutNode? Find(string id) =>
        WorkbenchFrame.Descendants(frame.Gui.RootNode!).FirstOrDefault(node => node.Id == id);

    bool Shows(string id)
    {
        frame.Draw();
        return Find(id) is not null;
    }

    Task Until(Func<bool> condition) => Eventually.Until(() =>
    {
        frame.Draw();
        return condition();
    });

    void Click(string id)
    {
        frame.Draw();
        frame.Draw();
        Reveal(id);
        var ids = WorkbenchFrame.Descendants(frame.Gui.RootNode!).Select(static node => node.Id).ToList();
        Assert.True(ids.Contains(id), $"{id} is not in: {string.Join('\n', ids)}");
        frame.Input.MousePosition.Returns(Find(id)!.Rect.Center);
        frame.Draw();
        frame.Input.IsMouseButtonPressed(MouseButton.Left).Returns(true);
        frame.Input.IsMouseButtonDown(MouseButton.Left).Returns(true);
        frame.Input.IsMouseButtonUp(MouseButton.Left).Returns(false);
        frame.Draw();
        frame.Input.IsMouseButtonPressed(MouseButton.Left).Returns(false);
        frame.Input.IsMouseButtonDown(MouseButton.Left).Returns(false);
        frame.Input.IsMouseButtonUp(MouseButton.Left).Returns(true);
        frame.Draw();
        frame.Draw();
    }

    void Press(KeyboardKey key)
    {
        frame.Input.IsKeyPressed(key).Returns(true);
        frame.Draw();
        frame.Input.IsKeyPressed(key).Returns(false);
        frame.Draw();
    }

    async Task<ScriptedSession> Send(string text)
    {
        await Until(() => model.Agent?.Catalog is not null);
        model.Draft.Text = text;
        model.FocusComposer = true;
        frame.Draw();
        frame.Draw();
        var sessions = first.Sessions.Count;
        Press(KeyboardKey.Enter);
        await Until(() => first.Sessions.Count > sessions || first.Sessions is [.., { Sent.Count: > 0 }]);
        await Until(() => first.Sessions[^1].Sent.Count > 0);
        return first.Sessions[^1];
    }

    /// <summary>Sends with Enter, shows the answer, queues while working and stops.</summary>
    [Fact]
    public async Task SendsShowsQueuesAndStops()
    {
        var session = await Send("hello");
        session.Emit(new TextAdded("m", "Hi **there**\n\n```cs\nvar a = 1;\n```"));
        await Until(() => model.Current!.Entries.OfType<AnswerEntry>().Any());
        Assert.True(Shows($"{Panel}/entry/1"));

        model.Draft.Text = "next";
        Click($"{Panel}/send");
        Assert.Single(model.Current!.Queued);
        Assert.True(Shows($"{Panel}/queued/0"));
        Click($"{Panel}/unqueue/0");
        Assert.Empty(model.Current.Queued);

        Click($"{Panel}/stop");
        await Until(() => model.Current.State == ChatState.Idle);
        Assert.False(Shows($"{Panel}/stop"));
        Press(KeyboardKey.Up);
    }

    /// <summary>Answers an approval only when its button is clicked.</summary>
    [Fact]
    public async Task ApprovalNeedsAClick()
    {
        var answers = new List<string?>();
        var session = await Send("edit it");
        session.Emit(
            new ToolChanged(new("t", "Edit a.cs", ToolKind.Edit, ToolStatus.Running)
            {
                Edits = [new("/w/a.cs", "a\n", "b\n")],
            }),
            new ApprovalRequested("r", "t", "Edit a.cs", "/w/a.cs", [new("yes", "Allow", ApprovalAnswer.Allow)],
                id =>
                {
                    answers.Add(id);
                    return Task.CompletedTask;
                }));
        await Until(() => model.Current!.Approvals.Count == 1);

        model.FocusComposer = true;
        frame.Draw();
        frame.Draw();
        model.Draft.Text = "typed";
        Press(KeyboardKey.Enter);
        Assert.Empty(answers);

        Click($"{Panel}/approval/r/option/yes");
        await Until(() => answers.Count == 1);
        Assert.Equal("yes", answers[0]);
    }

    /// <summary>Unfolds a tool call into its change and output.</summary>
    [Fact]
    public async Task UnfoldsTools()
    {
        var session = await Send("run");
        session.Emit(
            new ToolChanged(new("t", "dotnet test", ToolKind.Execute, ToolStatus.Failed)
            {
                Output = "\u001b[31mred\u001b[0m\nsecond",
                Edits = [new("/w/a.cs", "a\n", "b\n")],
                Files = ["/w/other.cs"],
            }),
            new ThoughtAdded("th", "hmm"),
            new PlanChanged([new("one", PlanStatus.Done), new("two", PlanStatus.Active)]),
            new NoticeAdded("careful", true),
            new TurnEnded(TurnOutcome.Failed, "broke"));
        await Until(() => model.Current!.State == ChatState.Failed);

        Click($"{Panel}/entry/1/fold");
        Assert.True(Shows($"{Panel}/entry/1/output"));
        Assert.True(Shows($"{Panel}/entry/1/edit0/diff"));
        Click($"{Panel}/entry/2/fold");
        Assert.True(Shows($"{Panel}/entry/1/output"));
    }

    /// <summary>Settles and reopens from the list, asking first when the agent still works.</summary>
    [Fact]
    public async Task SettlesAndReopens()
    {
        var session = await Send("work");
        var thread = model.Current!;
        Click($"{Panel}/chats");
        var row = $"{Panel}/thread/{thread.Id:N}";

        Click($"{row}/settle");
        Assert.False(thread.Settled);
        Click($"{Panel}/settleConfirm");
        Assert.True(thread.Settled);
        Assert.NotNull(session);

        model.View = ChatView.Chats;
        Assert.False(Shows(row));
        model.Service.Reopen(thread);
        Assert.True(Shows(row));
        Click(row);
        Assert.Equal(ChatView.Conversation, model.View);
    }

    /// <summary>A chat only the agent keeps is under History, and its bin deletes it for good after asking.</summary>
    [Fact]
    public async Task DeletesAChatOfTheAgent()
    {
        first.Kept!.Chats.Add(new("s", "Elsewhere", clock.GetUtcNow()));
        workspace.Set(folder.Path, new Dictionary<string, string>());
        await Until(() => service.History(model.Workspace).Count == 1);
        model.View = ChatView.Chats;
        var row = $"{Panel}/thread/{service.History(model.Workspace)[0].Id:N}";
        Assert.False(Shows(row));

        Click(WorkbenchFrame.Descendants(Find($"{Panel}/tabs")!)
            .First(static node => node.Id.EndsWith(" 2", StringComparison.Ordinal)).Id);
        Assert.True(Shows(row));
        Click($"{row}/delete");
        Assert.Empty(first.Kept.Deleted);
        Click($"{Panel}/deleteConfirm");
        await Until(() => first.Kept.Deleted is ["s"]);
        Assert.False(Shows(row));
    }

    /// <summary>The empty message box is three lines high.</summary>
    [Fact]
    public void TheMessageBoxHasThreeLines()
    {
        float Height(string text)
        {
            model.Draft.Text = text;
            frame.Draw();
            Assert.True(Shows($"{Panel}/composer"));
            return Find($"{Panel}/composer")!.Rect.H;
        }

        var empty = Height(string.Empty);
        Assert.InRange(Height("1\n2"), empty - 0.5f, empty + 0.5f);
        Assert.InRange(Height("1\n2\n3\n4\n5"), empty * 1.2f, empty * 2f);
    }

    /// <summary>Offers models with favorites first, and another agent's model starts a new chat.</summary>
    [Fact]
    public async Task PicksModels()
    {
        await Send("hello");
        var thread = model.Current!;
        await Until(() => service.Provider("other")!.Catalog is not null);

        Click($"{Panel}/picker");
        Click($"{Panel}/picker/star/fake/small");
        Assert.Equal(["fake/small"], settings.FavoriteModels);
        frame.Draw();
        Assert.True(Find($"{Panel}/picker/model/fake/small")!.Rect.Y < Find($"{Panel}/picker/model/fake/big")!.Rect.Y);
        Click($"{Panel}/picker/star/other");
        Assert.Equal(["other"], settings.FavoriteProviders);
        Click($"{Panel}/picker/pick/other/o1");

        Assert.Null(model.Current);
        Assert.Equal("other", model.ProviderId);
        Assert.Equal("fake", thread.ProviderId);
    }

    /// <summary>Counts tokens and cost and lists limits.</summary>
    [Fact]
    public async Task ShowsUsage()
    {
        var session = await Send("count");
        session.Emit(new UsageAdded("big", new(1000, 200, 300, 0.5m)), new TurnEnded(TurnOutcome.Completed));
        await Until(() => model.Current!.State == ChatState.Idle);
        Assert.Equal(1000, model.Current!.Entries.OfType<TurnEntry>().Single().Usage!.Input);

        Click($"{Panel}/usage");

        Assert.True(Shows($"{Panel}/usagePage/limits/fake/Week"));
        Assert.True(Shows($"{Panel}/usagePage/row0"));
        var sum = Assert.Single(service.Usage.Query(UsageRange.Today, UsageGroup.Model));
        Assert.Equal(("fake/big", 300L), (sum.Key, sum.Usage.Output));
    }

    /// <summary>Offers to install, sign in or look again at the chosen agent that cannot be used.</summary>
    [Fact]
    public async Task HelpsWithUnusableAgents()
    {
        var signedOut = new ScriptedProvider
        {
            Id = "out",
            Status = new(AgentAvailability.SignedOut) { SignIn = new("agent", ["login"], null, null) },
        };
        var broken = new ScriptedProvider { Id = "broken", Status = new(AgentAvailability.Failed, Message: "boom") };
        service.SetProviders([missing, signedOut, broken]);
        frame.Draw();
        await Until(() => service.Providers.All(p => p.Status is not null && !p.Refreshing));

        model.SelectModel("gone", null);
        Click($"{Panel}/agent/install");
        Assert.Equal(["https://example.invalid/install"], external);
        model.SelectModel("out", null);
        Click($"{Panel}/agent/signIn");
        notifications.Received().Show(Arg.Any<string>(), Arg.Any<StatusKind>());
        model.SelectModel("broken", null);
        var reads = broken.StatusReads;
        Click($"{Panel}/agent/refresh");
        await Until(() => broken.StatusReads > reads);

        Click($"{Panel}/picker");
        Click($"{Panel}/picker/action/out");
        Click($"{Panel}/picker/action/broken");
        Click($"{Panel}/picker/action/gone");
        Assert.Equal(2, external.Count);
    }

    /// <summary>Opens attached files in the editor, breaks lines with Shift+Enter and charts the days.</summary>
    [Fact]
    public async Task OpensFilesAndBreaksLines()
    {
        var file = Path.Combine(folder.Path, "a.txt");
        await File.WriteAllTextAsync(file, "x", TestContext.Current.CancellationToken);
        opener.OpenAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(false));
        await Until(() => model.Agent?.Catalog is not null);
        model.Attach(file);
        var session = await Send("look");
        session.Emit(new TextAdded("m", $"see `{file}`"), new UsageAdded("big", new(10, 0, 5, null)),
            new TurnEnded(TurnOutcome.Completed));
        await Until(() => model.Current!.State == ChatState.Idle);

        Click($"{Panel}/entry/0/file0");
        await Until(() => notifications.ReceivedCalls().Any());
        await opener.Received().OpenAsync(file, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>());

        model.Draft.Text = "one";
        model.FocusComposer = true;
        frame.Draw();
        frame.Input.IsKeyDown(KeyboardKey.LeftShift).Returns(true);
        Press(KeyboardKey.Enter);
        frame.Input.IsKeyDown(KeyboardKey.LeftShift).Returns(false);
        Assert.Equal("one\n", model.Draft.Text);
        Press(KeyboardKey.Up);
        Press(KeyboardKey.Down);
        Assert.Equal("one\n", model.Draft.Text);

        Click($"{Panel}/usage");
        Click($"{Panel}/usagePage/group/2");
        Assert.True(Shows($"{Panel}/usagePage/chart"));
        Click($"{Panel}/usagePage/range/3");
        Assert.True(Shows($"{Panel}/usagePage/row0"));
    }

    /// <summary>Attaches, recalls and renames.</summary>
    [Fact]
    public async Task KeepsDraftsAndTitles()
    {
        var session = await Send("first");
        session.Emit(new TurnEnded(TurnOutcome.Completed));
        await Until(() => model.Current!.State == ChatState.Idle);

        model.Recall();
        Assert.Equal("first", model.Draft.Text);
        model.Draft.Text = string.Empty;
        model.Attach("/w/a.cs");
        model.Attach("/w/a.cs");
        Assert.True(Shows($"{Panel}/attachment/0"));
        Click($"{Panel}/attachment/0");
        Assert.Empty(model.Draft.Files);

        Click($"{Panel}/title");
        Assert.True(Shows($"{Panel}/rename"));
        Press(KeyboardKey.Escape);
        model.AttachActiveFile();
        notifications.Received().Show(Arg.Any<string>(), StatusKind.Warning);
        model.BrowseForFile();
    }
}
