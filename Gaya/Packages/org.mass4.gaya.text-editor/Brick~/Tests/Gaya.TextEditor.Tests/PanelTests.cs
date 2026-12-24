namespace Gaya.TextEditor.Tests;

public sealed class PanelTests : IDisposable
{
    readonly TestFolder folder = new();
    readonly OpenTextDocuments registry = new();
    readonly HeadlessGui gui = new();

    public void Dispose()
    {
        gui.Dispose();
        folder.Dispose();
    }

    readonly FakeNotifications notifications = new();

    TextEditorPanel Panel(string id) => new(registry, folder.Preferences, id, notifications: notifications);

    void Frames(TextEditorPanel panel, int count = 1)
    {
        for (var i = 0; i < count; i++)
        {
            gui.Frame(panel.Render);
        }
    }

    TextWorkspaceDocument Open(string name, string text, bool readOnly = false)
    {
        folder.Write(name, text);
        return folder.Open(name, readOnly, registry: registry);
    }

    [Fact]
    public void DrawsTheEditorOfItsDocument()
    {
        var document = Open("a.txt", "hello");
        var panel = Panel("a.txt");

        Frames(panel, 2);

        Assert.NotNull(gui.Find("gaya.text/a.txt"));
        Assert.Null(gui.Find("gaya.text.banner/conflict"));
        Assert.Null(gui.Find("gaya.text.goto"));
        Assert.Equal("hello", document.State.Text);
    }

    [Fact]
    public void TheKeyboardFollowsTheTabSwitchedToUnlessAnotherControlHasIt()
    {
        Open("a.txt", "a");
        Open("b.txt", "b");
        var (first, second) = (Panel("a.txt"), Panel("b.txt"));

        Frames(first, 3);
        Assert.Equal("gaya.text/a.txt", gui.Gui.Focus.CurrentFocusedId);
        Frames(second, 3);
        Assert.Equal("gaya.text/b.txt", gui.Gui.Focus.CurrentFocusedId);

        var text = string.Empty;
        void With(TextEditorPanel panel)
        {
            for (var i = 0; i < 3; i++)
            {
                gui.Frame(drawn =>
                {
                    drawn.TextInput(ref text, id: "other");
                    panel.Render(drawn);
                });
            }
        }

        With(second);
        gui.Gui.Focus.RequestFocus("other");
        With(second);
        With(first);
        Assert.Equal("other", gui.Gui.Focus.CurrentFocusedId);
    }

    [Fact]
    public void SaysSoWhenItsDocumentIsClosed()
    {
        var document = Open("a.txt", "hello");
        var panel = Panel("a.txt");
        Frames(panel);

        document.Dispose();
        Frames(panel);

        Assert.Null(gui.Find("gaya.text/a.txt"));
    }

    [Fact]
    public void FollowsTheFontSizeSetting()
    {
        Open("a.txt", "hello");
        var panel = Panel("a.txt");
        Frames(panel);

        folder.Preferences.FontSize = 24f;
        Frames(panel, 2);

        Assert.NotNull(gui.Find("gaya.text/a.txt"));
    }

    [Fact]
    public void HasNoBreakpointColumnUntilAnExtensionAsksForItAndAClickOnItSetsABreakpoint()
    {
        var document = Open("a.txt", "one\ntwo\nthree");
        var panel = Panel("a.txt");
        Frames(panel, 2);
        Assert.False(document.HasBreakpointGutter);
        var editor = gui.Find("gaya.text/a.txt")!.Rect;

        document.ShowBreakpointGutter(true);
        Frames(panel, 2);
        Assert.True(document.HasBreakpointGutter);
        gui.Input.MoveTo(new System.Numerics.Vector2(editor.X + 8f, editor.Y + 8f));
        gui.Input.Press(MouseButton.Left);
        Frames(panel);
        gui.Input.Release(MouseButton.Left);
        Frames(panel);

        Assert.True(document.State.Breakpoints.Contains(0));

        document.ShowBreakpointGutter(false);
        Frames(panel, 2);
        Assert.False(document.HasBreakpointGutter);
    }

    [Fact]
    public void ShowsWhyADocumentIsReadOnly()
    {
        Open("a.txt", "hello", readOnly: true);

        Frames(Panel("a.txt"), 2);

        Assert.NotNull(gui.Find("gaya.text.banner/readonly"));
        Assert.Null(gui.Find("gaya.text.banner/readonly/0"));
    }

    [Fact]
    public void OffersToReloadADocumentWhoseFileChanged()
    {
        var document = Open("a.txt", "one");
        var panel = Panel("a.txt");
        TestFolder.TypeAtEnd(document, "!");
        File.WriteAllText(folder.PathOf("a.txt"), "changed elsewhere");
        Frames(panel, 2);
        Assert.NotNull(gui.Find("gaya.text.banner/conflict"));

        gui.Click(panel.Render, "gaya.text.banner/conflict/0");
        Frames(panel);

        Assert.Equal("changed elsewhere", document.State.Text);
        Assert.Null(document.Conflict);
        Assert.Null(gui.Find("gaya.text.banner/conflict"));
    }

    [Fact]
    public void OffersToOverwriteAFileThatChangedOrWasDeleted()
    {
        var document = Open("a.txt", "keep me");
        var panel = Panel("a.txt");
        File.Delete(folder.PathOf("a.txt"));
        Frames(panel, 2);
        Assert.NotNull(gui.Find("gaya.text.banner/conflict"));

        gui.Click(panel.Render, "gaya.text.banner/conflict/1");
        Frames(panel);

        Assert.Equal("keep me", File.ReadAllText(folder.PathOf("a.txt")));
        Assert.Null(document.Conflict);
        Assert.Null(gui.Find("gaya.text.banner/conflict"));
    }

    [Fact]
    public void TellsWhyAnOverwriteFailed()
    {
        Directory.CreateDirectory(folder.PathOf("sub"));
        var document = Open("sub/a.txt", "keep me");
        var panel = Panel("sub/a.txt");
        Directory.Delete(folder.PathOf("sub"), recursive: true);
        Frames(panel, 2);
        Assert.NotNull(document.Conflict);

        gui.Click(panel.Render, "gaya.text.banner/conflict/1");
        Frames(panel);
        Assert.NotEmpty(Assert.Single(notifications.Shown));
    }

    [Fact]
    public void TellsOfASilentReloadOnce()
    {
        var document = Open("a.txt", "one");
        var panel = Panel("a.txt");
        File.WriteAllText(folder.PathOf("a.txt"), "rewritten elsewhere");
        Frames(panel, 3);

        Assert.Equal("The file changed on disk and was reloaded.", Assert.Single(notifications.Shown));
        Assert.Null(document.Notice);
    }

    [Fact]
    public void GoesToTheTypedLineAndColumn()
    {
        var document = Open("a.txt", "ab\ncd\nef");
        var panel = Panel("a.txt");
        Frames(panel);

        document.State.Execute(TextWorkspaceDocument.GoToLineCommand);
        Frames(panel, 3);
        Assert.NotNull(gui.Find("gaya.text.goto"));

        gui.Input.Type("2:2");
        Frames(panel);
        gui.Input.PressKey(KeyboardKey.Enter);
        Frames(panel, 3);

        Assert.Equal(4, document.State.Document.Primary.Caret);
        Assert.Null(gui.Find("gaya.text.goto"));
    }

    [Fact]
    public void ClosesTheGoToLineBoxWithEscape()
    {
        var document = Open("a.txt", "ab\ncd\nef");
        var panel = Panel("a.txt");
        document.State.Execute(TextWorkspaceDocument.GoToLineCommand);
        Frames(panel, 3);
        Assert.NotNull(gui.Find("gaya.text.goto"));

        gui.Input.PressKey(KeyboardKey.Escape);
        Frames(panel, 2);

        Assert.Null(gui.Find("gaya.text.goto"));
        Assert.Equal(0, document.State.Document.Primary.Caret);
    }

    [Fact]
    public void KeepsTheGoToLineBoxOpenForTextThatIsNotAPosition()
    {
        var document = Open("a.txt", "ab\ncd\nef");
        var panel = Panel("a.txt");
        document.State.Execute(TextWorkspaceDocument.GoToLineCommand);
        Frames(panel, 3);

        gui.Input.Type("nonsense");
        Frames(panel);
        gui.Input.PressKey(KeyboardKey.Enter);
        Frames(panel, 2);

        Assert.NotNull(gui.Find("gaya.text.goto"));
    }
}
