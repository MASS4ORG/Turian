using NSubstitute.ClearExtensions;

namespace Gaya.Ai.Tests;

/// <summary>The model dialog, the list of chats and what the AI settings change.</summary>
public sealed partial class PanelTests
{
    const string Picker = $"{Panel}/picker";
    const string Field = "field";
    const string Scroller = "scroller";

    ScriptedSession Session => first.Sessions[^1];

    // The providers' settings in the panel's place, as the settings panel draws them.
    void ShowSettings()
    {
        var services = new ServiceCollection().AddSingleton(settings).AddSingleton(model).BuildServiceProvider();
        var editor = new ProvidersEditor(services);
        var field = new SettingsFieldContext(new SettingsPageDescriptor(new AiPreferences()),
            nameof(AiPreferences.Providers), Field, static () => "", static _ => { });
        instead = gui =>
        {
            using (gui.Node(-1, -1, Scroller).Expand().Enter())
            {
                gui.ScrollY();
                using (gui.Node().ExpandWidth().Direction(Axis.Vertical).Enter())
                {
                    editor.Draw(gui, field);
                }
            }
        };
    }

    // The settings are longer than the window of a test.
    void Reveal(string id)
    {
        if (Find(Scroller) is { } scroller && Find(id) is { } node)
        {
            frame.Gui.ScrollBy(Scroller, new(0, node.Rect.Y - scroller.Rect.Center.Y));
            frame.Draw();
            frame.Draw();
        }
    }

    void Fill(string id, string text)
    {
        Click(id);
        Type(text);
        Press(KeyboardKey.Enter);
        frame.Draw();
    }

    /// <summary>A model with levels keeps the dialog open for one, and the level closes it.</summary>
    [Fact]
    public async Task PicksAModelAndItsEffortInOneDialog()
    {
        settings.Choices["fake"] = new("small");
        await OpenPicker();
        Assert.False(Shows($"{Picker}/effort/low"));

        Click($"{Picker}/pick/fake/big");
        Assert.True(PickerOpen);
        Assert.Equal(("big", "high"), (model.Model!.Id, model.Effort));
        Click($"{Picker}/effort/low");

        Assert.False(PickerOpen);
        Assert.Equal("low", model.Effort);
        Assert.True(Typing);
    }

    /// <summary>Favorites of every provider come first in the user's order; hidden models are left out.</summary>
    [Fact]
    public async Task ListsFavoritesOfEveryProviderFirst()
    {
        settings.FavoriteModels.AddRange(["other/o1", "fake/mine", "fake/gone"]);
        settings.Change("fake", static o => o with { CustomModels = ["mine"], HiddenModels = ["small"] });
        await OpenPicker();

        float Top(string id) => Find($"{Picker}/{id}")!.Rect.Y;
        Assert.True(Top("favorites") < Top("model/other/o1"));
        Assert.True(Top("model/other/o1") < Top("model/fake/mine"));
        Assert.True(Top("model/fake/mine") < Top("agent/fake"));
        Assert.True(Top("agent/fake") < Top("model/fake/big"));
        Assert.Null(Find($"{Picker}/model/fake/small"));
        Assert.Null(Find($"{Picker}/agent/other"));

        Type("other");
        Press(KeyboardKey.Enter);
        Assert.Equal("other", model.ProviderId);
    }

    /// <summary>By default Enter breaks the line and Ctrl+Enter sends, with the text formatted or not.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ControlEnterSends(bool formatted)
    {
        (preferences.SendWith, preferences.FormatMessage) = (new AiPreferences().SendWith, formatted);
        await Until(() => model.Agent?.Catalog is not null);
        model.FocusComposer = true;
        Assert.True(Typing);
        Type("# one **two**");
        Press(KeyboardKey.Enter);
        Type("- `three`");
        Assert.Empty(first.Sessions);

        frame.Input.IsKeyDown(KeyboardKey.LeftControl).Returns(true);
        Press(KeyboardKey.Enter);
        frame.Input.IsKeyDown(KeyboardKey.LeftControl).Returns(false);

        await Until(() => first.Sessions is [{ Sent.Count: 1 }]);
        Assert.Equal("# one **two**\n- `three`", Session.Sent[0]);
    }

    /// <summary>Time, tokens and cost show only when asked for; a stopped answer always says so.</summary>
    [Fact]
    public async Task TurnDetailsAreOptIn()
    {
        await Send("one");
        Session.Emit(new TurnEnded(TurnOutcome.Completed));
        await Until(() => model.Current!.State == ChatState.Idle);

        int Drawn(string entry)
        {
            frame.Draw();
            frame.Draw();
            return WorkbenchFrame.Descendants(Find($"{Panel}/entry/{entry}")!).Count();
        }

        var without = Drawn("1");
        preferences.ShowTurnDetails = true;
        Assert.True(Drawn("1") > without);
        preferences.ShowTurnDetails = false;
        Assert.Equal(without, Drawn("1"));

        Press(KeyboardKey.Escape);
        await Send("two");
        Click($"{Panel}/stop");
        await Until(() => model.Current!.State == ChatState.Idle);
        Assert.True(Drawn("3") > without);
    }

    /// <summary>A new chat lists the others, and a click goes on with one.</summary>
    [Fact]
    public async Task AnEmptyChatListsTheOthers()
    {
        await Send("one");
        var thread = model.Current!;

        Click($"{Panel}/new");
        Assert.Null(model.Current);
        Click($"{Panel}/thread/{thread.Id:N}");

        Assert.Same(thread, model.Current);
    }

    /// <summary>Opening another project leaves the chat of the one before, which stays in the list.</summary>
    [Fact]
    public async Task ChatsBelongToTheirProject()
    {
        var (one, two) = (Path.Combine(folder.Path, "one"), Path.Combine(folder.Path, "two"));
        workspace.Set(one, new Dictionary<string, string>());
        model.Tick();
        await Send("in one");
        var thread = model.Current!;
        Assert.Equal(one, thread.WorkingDirectory);

        workspace.Set(two, new Dictionary<string, string>());
        model.Tick();
        Assert.Null(model.Current);
        Assert.Equal(two, model.Folder);
        await Send("in two");

        Click($"{Panel}/chats");
        Assert.True(Find($"{Panel}/project/{two}")!.Rect.Y < Find($"{Panel}/project/{one}")!.Rect.Y);
        Click($"{Panel}/thread/{thread.Id:N}");
        model.Tick();
        Assert.Same(thread, model.Current);
    }

    /// <summary>Turning AI off ends the agents and leaves a note; a project cannot undo the user's choice.</summary>
    [Fact]
    public async Task DisablingAiStopsEverything()
    {
        await Send("work");
        preferences.DisableAi = true;
        model.Tick();

        Assert.True(Shows($"{Panel}/off"));
        Assert.False(Shows($"{Panel}/toolbar"));
        Assert.Equal(ChatState.Idle, model.Current!.State);
        Assert.Empty(model.Agents);
        await Until(() => Session.Disposed);
        model.Draft.Text = "more";
        model.Send();
        Assert.Empty(model.Current.Queued);

        preferences.DisableAi = false;
        stored.TryRead(AiPreferences.PageId, nameof(AiPreferences.DisableAi), SettingsScope.User,
            out Arg.Any<object?>()).Returns(static call =>
        {
            call[3] = true;
            return true;
        });
        Assert.True(Shows($"{Panel}/off"));
        stored.ClearSubstitute();
        Assert.True(Shows($"{Panel}/toolbar"));
    }

    /// <summary>Sets up a provider: program, variables, models and favorites, saved as they are left.</summary>
    [Fact]
    public async Task SetsUpAProvider()
    {
        service.SetProviders([.. AgentProviders.Create(settings, new FakeComputer(static (_, _) => { }).Host).Take(1),
            first, second]);
        settings.SetEnabled("claude", false);
        settings.FavoriteModels.AddRange(["other/o1", "fake/big"]);
        ShowSettings();
        await Until(() =>
        {
            model.Tick();
            return service.Provider("fake")!.Catalog is not null;
        });
        var claude = $"{Field}/agent/claude";
        Assert.False(Shows($"{claude}/path"));
        Click($"{claude}/open");

        Fill($"{claude}/path", "/opt/claude");
        Fill($"{claude}/home", "~/work");
        Fill($"{claude}/arguments", "--verbose");
        Click($"{claude}/newVariable/name");
        Type("PROXY");
        Click($"{claude}/newVariable/value");
        Type("local");
        Click($"{claude}/newVariable/add");
        var options = settings.OptionsFor("claude");
        Assert.Equal(("/opt/claude", "~/work", "--verbose", "local"),
            (options.Program, options.Home, options.Arguments, options.Environment["PROXY"]));
        Click($"{claude}/variable/PROXY/remove");
        Assert.Empty(settings.OptionsFor("claude").Environment);
        Click($"{claude}/open");
        Click($"{claude}/enabled");
        Assert.True(settings.IsEnabled("claude"));

        var fake = $"{Field}/agent/fake";
        Click($"{fake}/open");
        Click($"{fake}/model/small/shown");
        Assert.Equal(["small"], settings.OptionsFor("fake").HiddenModels);
        Click($"{fake}/model/small/shown");
        Assert.Empty(settings.OptionsFor("fake").HiddenModels);
        Click($"{Field}/favorite/1/up");
        Assert.Equal(["fake/big", "other/o1"], settings.FavoriteModels);
        Click($"{Field}/favorite/1/remove");
        Assert.Equal(["fake/big"], settings.FavoriteModels);
        stored.Received().NotifyChanged(AiSettings.PageId);
    }

    /// <summary>Adds a known API, a server and an agent, prices a model, and removes one again.</summary>
    [Fact]
    public void AddsAndRemovesProviders()
    {
        service.SetProviders([]);
        settings.DisabledProviders.AddRange(["claude", "codex", "opencode", "gemini", "copilot", "acp:Mine"]);
        ShowSettings();
        var menu = $"/menubar/{Field}/addMenu/v0";
        Click($"{Field}/add");
        Click($"{menu}/i3");
        Assert.Equal(ApiPreset.All[3].Endpoint, Assert.Single(settings.Endpoints));

        Click($"{Field}/add");
        Click($"{menu}/i7");
        Click($"{Field}/new/name");
        Type("Mine");
        Click($"{Field}/new/target");
        Type("mine --acp");
        Click($"{Field}/new/ok");
        Assert.Equal(new CustomAgent("Mine", "mine --acp"), Assert.Single(settings.CustomAgents));
        Assert.False(Shows($"{Field}/new/name"));

        var mine = $"{Field}/agent/acp:Mine";
        Fill($"{mine}/command", "!");
        Assert.Equal("mine --acp!", settings.CustomAgents[0].Command);
        Fill($"{mine}/newModel", "extra");
        Click($"{mine}/newModel/add");
        Assert.Equal(["extra"], settings.OptionsFor("acp:Mine").CustomModels);
        Click($"{mine}/remove");
        Assert.Empty(settings.CustomAgents);
        Assert.Empty(settings.OptionsFor("acp:Mine").CustomModels);
        Assert.False(Shows(mine));
    }

    /// <summary>Edits the address and prices of an API.</summary>
    [Fact]
    public void EditsAnApi()
    {
        settings.Endpoints.Add(new("Api", "http://localhost:1/v1"));
        service.SetProviders([new ScriptedProvider { Id = "api:Api", Name = "Api", Kind = AgentKind.Api }]);
        ShowSettings();
        var api = $"{Field}/agent/api:Api";
        Click($"{api}/open");
        Fill($"{api}/address", "2");
        Assert.EndsWith("2", settings.Endpoints[0].BaseAddress, StringComparison.Ordinal);

        service.SetProviders([new ScriptedProvider { Id = "api:Api", Name = "Api", Kind = AgentKind.Api }]);
        Click($"{api}/newPrice");
        Type("m");
        Click($"{api}/newPrice/add");
        service.SetProviders([new ScriptedProvider { Id = "api:Api", Name = "Api", Kind = AgentKind.Api }]);
        Fill($"{api}/price/0/cached", "0.5");
        Assert.Equal(new ModelPrice { Model = "m", CachedInput = 0.5m },
            Assert.Single(settings.OptionsFor("api:Api").Prices));
    }
}
