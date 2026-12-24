namespace Gaya.Ai.Tests;

/// <summary>Registration, approval notices and file completion.</summary>
[Collection(SerialTests.Name)]
public sealed class PluginTests : IDisposable
{
    readonly TempFolder folder = new();

    /// <inheritdoc />
    public void Dispose() => folder.Dispose();

    /// <summary>Registers the panel closed and the commands, and asks no agent anything until it shows.</summary>
    [Fact]
    public void RegistersWithoutStartingAnything()
    {
        var provider = new ScriptedProvider();
        var source = Substitute.For<IAgentProviderSource>();
        source.Providers.Returns([provider]);
        var files = Substitute.For<IEditorSettings>();
        files.PathFor(SettingsScope.User).Returns(Path.Combine(folder.Path, "settings.json"));
        var shell = Substitute.For<IShellHost>();
        var commands = new List<CommandDescriptor>();
        PanelDescriptor? panel = null;
        var services = new ServiceCollection().AddSingleton(files).AddSingleton(source).AddSingleton(shell)
            .AddSingleton<ILogger>(NullLogger.Instance);
        var context = Substitute.For<IPluginContext>();
        context.Services.Returns(services);
        context.Commands.When(c => c.Register(Arg.Any<CommandDescriptor>()))
            .Do(call => commands.Add(call.Arg<CommandDescriptor>()));
        context.Panels.When(p => p.Register(Arg.Any<PanelDescriptor>()))
            .Do(call => panel = call.Arg<PanelDescriptor>());
        var plugin = new AiPlugin();

        plugin.Configure(context);
        using var built = services.BuildServiceProvider();
        plugin.Start(built);
        built.GetRequiredService<AiSettings>().DisabledProviders.AddRange(
            ["claude", "codex", "opencode", "gemini", "copilot"]);
        plugin.Tick(built, 0.016f);

        Assert.Equal((ChatPanel.PanelId, false), (panel!.Id, panel.OpenByDefault));
        Assert.Equal(6, commands.Count);
        Assert.IsType<ChatPanel>(panel.Factory(built));
        Assert.Equal(0, provider.StatusReads);
        Assert.Empty(provider.Sessions);
        foreach (var command in commands)
        {
            command.Execute(built);
        }

        shell.Received().ShowPanel(ChatPanel.PanelId);
        Assert.False(commands.Single(c => c.Id == AiPlugin.StopAnswer).CanExecute!(built));
        Assert.True(commands.Single(c => c.Id == AiPlugin.NewChat).CanExecute!(built));
        built.GetRequiredService<AiPreferences>().DisableAi = true;
        plugin.Tick(built, 0.016f);
        Assert.All(commands, c => Assert.False(c.CanExecute!(built)));
        plugin.Stop(built);
    }

    /// <summary>Tells about an approval in a chat that is not shown, and completes a file name.</summary>
    [Fact]
    public async Task NotifiesAndCompletes()
    {
        var provider = new ScriptedProvider();
        var notifications = Substitute.For<INotifications>();
        var listed = Substitute.For<IWorkspaceFiles>();
        listed.ListAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<string>?>(
                [Path.Combine(folder.Path, "Greeter.cs"), Path.Combine(folder.Path, "Green.cs")]));
        var workspace = Substitute.For<IWorkspaceContext>();
        workspace.RootPath.Returns(folder.Path);
        using var services = new ServiceCollection().AddSingleton(notifications).AddSingleton(listed)
            .AddSingleton(workspace).BuildServiceProvider();
        var settings = new AiSettings();
        using var model = new ChatModel(new([provider], folder.Path, settings, new FakeClock()), settings, services);
        using var frame = new WorkbenchFrame();
        frame.Input.IsMouseButtonUp(Arg.Any<MouseButton>()).Returns(true);
        frame.Panels.Register(new PanelDescriptor(ChatPanel.PanelId, "Agent", PanelPlacement.Center,
            _ => new ChatPanel(model, null, NullLogger.Instance)));
        frame.Draw();

        model.Draft.Text = "look at @gre";
        model.FocusComposer = true;
        frame.Draw();
        await Eventually.Until(() =>
        {
            frame.Draw();
            return WorkbenchFrame.Descendants(frame.Gui.RootNode!)
                .Any(node => node.Id == $"{ChatPanel.PanelId}/suggestion/0");
        });
        void Press(KeyboardKey key)
        {
            frame.Input.IsKeyPressed(key).Returns(true);
            frame.Draw();
            frame.Input.IsKeyPressed(key).Returns(false);
            frame.Draw();
        }

        // Ctrl+Tab switches document tabs and takes no suggestion.
        frame.Input.IsKeyDown(KeyboardKey.LeftControl).Returns(true);
        Press(KeyboardKey.Tab);
        frame.Input.IsKeyDown(KeyboardKey.LeftControl).Returns(false);
        Assert.Equal("look at @gre", model.Draft.Text);

        Press(KeyboardKey.Down);
        Press(KeyboardKey.Up);
        Press(KeyboardKey.Up);
        Press(KeyboardKey.Enter);
        Assert.Equal("look at ", model.Draft.Text);
        Assert.Single(model.Draft.Files);

        model.Draft.Text = "look at @gre";
        frame.Draw();
        frame.Draw();
        Press(KeyboardKey.Escape);
        Assert.Equal("look at @gre", model.Draft.Text);

        model.Send();
        await Eventually.Until(() =>
        {
            model.Service.Update();
            return provider.Sessions is [{ Sent.Count: > 0 }];
        });
        provider.Sessions[0].Emit(new ApprovalRequested("r", null, "Run", "ls", [], _ => Task.CompletedTask));
        model.NewChat();
        await Eventually.Until(() =>
        {
            model.Tick();
            return notifications.ReceivedCalls().Any();
        });
    }
}
