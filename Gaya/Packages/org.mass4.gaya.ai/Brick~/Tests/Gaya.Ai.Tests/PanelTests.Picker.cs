namespace Gaya.Ai.Tests;

/// <summary>The model picker by keyboard, where the keyboard goes afterwards, and a narrow dock.</summary>
public sealed partial class PanelTests
{
    const string Box = $"{Panel}/composer/text";

    bool Typing
    {
        get
        {
            frame.Draw();
            frame.Draw();
            frame.Draw();
            return frame.Gui.HasFocus(Box);
        }
    }

    bool PickerOpen => Shows($"{Panel}/picker/search");

    async Task OpenPicker()
    {
        await Until(() => model.Agent?.Catalog is not null && service.Provider("other")!.Catalog is not null);
        Click($"{Panel}/picker");
        frame.Draw();
        Assert.True(frame.Gui.HasFocus($"{Panel}/picker/search"));
    }

    void Type(string text)
    {
        frame.Input.GetTypedCharacters().Returns(text);
        frame.Draw();
        frame.Input.GetTypedCharacters().Returns(string.Empty);
        frame.Draw();
    }

    /// <summary>Enter takes the first match, the arrows move from it, and Escape only closes.</summary>
    [Fact]
    public async Task PicksModelsByKeyboard()
    {
        await OpenPicker();
        Type("small");
        Press(KeyboardKey.Enter);
        Assert.Equal("small", model.Model!.Id);
        Assert.False(PickerOpen);
        Assert.True(Typing);

        await OpenPicker();
        Press(KeyboardKey.Down);
        Press(KeyboardKey.Down);
        Press(KeyboardKey.Up);
        Press(KeyboardKey.Enter);
        Assert.Equal("small", model.Model.Id);

        await OpenPicker();
        Press(KeyboardKey.Down);
        Type("o");
        Press(KeyboardKey.Enter);
        Assert.Equal("big", model.Model.Id);

        await OpenPicker();
        Press(KeyboardKey.Escape);
        Assert.False(PickerOpen);
        Assert.True(Typing);
        Assert.Equal("big", model.Model.Id);
    }

    /// <summary>A highlight moved past the edge of the list is scrolled into view.</summary>
    [Fact]
    public async Task ScrollsTheHighlightIntoView()
    {
        var many = new ScriptedProvider
        {
            Catalog = new(
                [.. Enumerable.Range(0, 40).Select(static i => new AgentModel($"m{i}", $"Model {i}"))], [], null),
        };
        service.SetProviders([many, second]);
        await OpenPicker();

        for (var i = 0; i < 30; i++)
        {
            Press(KeyboardKey.Down);
        }

        frame.Draw();
        var list = Find($"{Panel}/picker/list")!.Rect;
        var row = Find($"{Panel}/picker/model/fake/m30")!.Rect;
        Assert.InRange(row.Y, list.Y, list.Y + list.H - row.H + 0.5f);

        for (var i = 0; i < 30; i++)
        {
            Press(KeyboardKey.Up);
        }

        frame.Draw();
        Assert.Equal(list.Y, Find($"{Panel}/picker/agent/fake")!.Rect.Y, 1f);
    }

    /// <summary>After a mode or an effort, chosen or cancelled, the message box has the keyboard.</summary>
    [Fact]
    public async Task ReturnsToTheMessageBox()
    {
        await Until(() => model.Agent?.Catalog is not null);
        Click($"{Panel}/mode");
        Press(KeyboardKey.Escape);
        Assert.True(Typing);

        Click($"{Panel}/mode");
        Click($"/menubar/{Panel}/modeMenu/v0/i1");
        Assert.Equal("plan", model.Mode!.Id);
        Assert.True(Typing);

        Click($"{Panel}/picker");
        Click($"{Panel}/picker/effort/low");
        Assert.Equal("low", model.Effort);
        Assert.True(Typing);

        await OpenPicker();
        Press(KeyboardKey.Escape);
        frame.Gui.ClearFocus();
        frame.Draw();
        Click($"{Panel}/toolbar");
        frame.Gui.ClearFocus();
        Click(Box);
        Assert.True(frame.Gui.HasFocus(Box));
    }

    /// <summary>A narrow dock gives the model a row and keeps mode and send inside the next.</summary>
    [Fact]
    public async Task FitsANarrowDock()
    {
        dock = 290f;
        await Until(() => model.Agent?.Catalog is not null);
        model.SetMode("ask");
        frame.Draw();
        frame.Draw();
        frame.Draw();

        var bar = Find($"{Panel}/bar")!.Rect;
        var chosen = Find($"{Panel}/picker")!.Rect;
        var mode = Find($"{Panel}/mode")!.Rect;
        var send = Find($"{Panel}/send")!.Rect;
        Assert.True(chosen.Y < bar.Y);
        Assert.True(chosen.X + chosen.W <= bar.X + bar.W + 0.5f);
        Assert.InRange(mode.Y, bar.Y, bar.Y + bar.H);
        Assert.True(mode.X + mode.W <= send.X);
        Assert.True(Shows($"{Panel}/picker/tip"));

        dock = 420f;
        frame.Draw();
        frame.Draw();
        frame.Draw();
        mode = Find($"{Panel}/mode")!.Rect;
        Assert.True(mode.X + mode.W <= Find($"{Panel}/send")!.Rect.X);

        dock = 600f;
        frame.Draw();
        frame.Draw();
        frame.Draw();
        Assert.Equal(Find($"{Panel}/bar")!.Rect.Y, Find($"{Panel}/picker")!.Rect.Y, 4f);
    }
}
