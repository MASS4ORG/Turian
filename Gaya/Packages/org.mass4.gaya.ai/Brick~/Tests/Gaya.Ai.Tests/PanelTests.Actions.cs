namespace Gaya.Ai.Tests;

/// <summary>Renaming, the options menu, links and the pointer in the message box.</summary>
public sealed partial class PanelTests
{
    /// <summary>Renames by the title, and the options menu renames, settles and deletes.</summary>
    [Fact]
    public async Task RenamesAndUsesTheOptionsMenu()
    {
        var session = await Send("first");
        session.Emit(new TurnEnded(TurnOutcome.Completed));
        await Until(() => model.Current!.State == ChatState.Idle);
        var thread = model.Current!;

        Click($"{Panel}/title");
        frame.Draw();
        Type("Mine");
        Press(KeyboardKey.Enter);
        Assert.Equal("Mine", thread.Title);

        var menu = $"/menubar/{Panel}/optionsMenu/v0";
        Click($"{Panel}/options");
        Click($"{menu}/i0");
        Assert.True(Shows($"{Panel}/rename"));
        Press(KeyboardKey.Escape);
        Click($"{Panel}/options");
        Click($"{menu}/i1");
        Assert.True(thread.Settled);
        Click($"{Panel}/options");
        Click($"{menu}/i1");
        Assert.False(thread.Settled);
        Click($"{Panel}/options");
        Click($"{menu}/i2");
        Assert.True(Shows($"{Panel}/deleteConfirm"));
    }

    /// <summary>The settings page offers the modes new chats start in.</summary>
    [Fact]
    public async Task ChoosesTheDefaultMode()
    {
        await Until(() => model.Agent?.Catalog is not null);
        ShowSettings();

        Click("field/mode");
        Click("/menubar/field/modeMenu/v0/i2");
        Assert.Equal("Plan", settings.DefaultMode);
        Click("field/mode");
        Click("/menubar/field/modeMenu/v0/i0");
        Assert.Empty(settings.DefaultMode);
    }

    /// <summary>Links in answers open folders and addresses outside and say what cannot be opened.</summary>
    [Fact]
    public async Task OpensLinksOfAnswers()
    {
        var session = await Send("links");
        session.Emit(
            new ToolChanged(new("t", "Read", ToolKind.Read, ToolStatus.Completed)
            {
                Files = [folder.Path, "https://example.invalid/page", "nothing-here"],
            }),
            new TurnEnded(TurnOutcome.Completed));
        await Until(() => model.Current!.State == ChatState.Idle);
        Click($"{Panel}/entry/1/fold");

        Click($"{Panel}/entry/1/path0/open");
        Click($"{Panel}/entry/1/path1/open");
        Click($"{Panel}/entry/1/path2/open");

        Assert.Equal([folder.Path, "https://example.invalid/page"], external);
        notifications.Received().Show(Arg.Any<string>(), StatusKind.Error);
    }

    /// <summary>Dragging in the message box selects, and typing then replaces the selection.</summary>
    [Fact]
    public async Task SelectsInTheMessageBoxWithThePointer()
    {
        await Until(() => model.Agent?.Catalog is not null);
        model.Draft.Text = "hello world";
        frame.Draw();
        frame.Draw();
        var box = Find(Box)!.Rect;

        frame.Input.MousePosition.Returns(new Vector2(box.X + 1, box.Y + 5));
        frame.Draw();
        frame.Input.IsMouseButtonPressed(MouseButton.Left).Returns(true);
        frame.Input.IsMouseButtonDown(MouseButton.Left).Returns(true);
        frame.Draw();
        frame.Input.IsMouseButtonPressed(MouseButton.Left).Returns(false);
        frame.Input.MousePosition.Returns(new Vector2(box.X + box.W - 2, box.Y + 5));
        frame.Draw();
        frame.Draw();
        frame.Input.IsMouseButtonDown(MouseButton.Left).Returns(false);
        frame.Draw();
        frame.Draw();
        Type("x");

        Assert.Equal("x", model.Draft.Text);
    }
}
