namespace Gaya.TextEditor.Dap.Tests;

/// <summary>Open documents show the breakpoints of their file, take clicks and edits to the store and mark the stopped line.</summary>
public sealed class DebugDocumentTests : IAsyncDisposable
{
    const string Text = "line 1\nline 2\nline 3\nline 4\nline 5\n";

    readonly TestFolder folder = new();
    readonly ControllerRig rig = new();
    readonly BreakpointMenu menu;
    readonly DebugDocumentExtension extension;
    readonly List<IDisposable> attachments = [];

    public DebugDocumentTests()
    {
        menu = new BreakpointMenu(rig.Controller.Breakpoints);
        extension = new DebugDocumentExtension(rig.Controller, menu);
    }

    public async ValueTask DisposeAsync()
    {
        attachments.ForEach(static attachment => attachment.Dispose());
        await rig.DisposeAsync();
        folder.Dispose();
    }

    TextWorkspaceDocument Open(string name = "a.cs")
    {
        folder.Write(name, Text);
        var document = folder.Open(name);
        attachments.Add(extension.Attach(document)!);
        return document;
    }

    BreakpointStore Store => rig.Controller.Breakpoints;

    [Fact]
    public void AnAttachedDocumentHasABreakpointColumnAndShowsTheBreakpointsOfItsFile()
    {
        folder.Write("a.cs", Text);
        Store.Add(folder.PathOf("a.cs"), 2);
        Store.Add(folder.PathOf("other.cs"), 3);

        var document = Open();

        Assert.True(document.HasBreakpointGutter);
        Assert.Equal([1], document.State.Breakpoints.All.Select(static marker => marker.Line));
        Assert.True(document.State.Decorations.TryGet(1, out var decoration));
        Assert.Equal(LineDecorationKinds.Breakpoint, decoration.Kind);
    }

    [Fact]
    public void DetachingRestoresTheGutterAndTheHover()
    {
        var document = Open();
        Store.Add(document.SourcePath, 2);
        extension.Update();
        Assert.IsType<DebugHoverProvider>(document.State.Language.Hover);

        attachments[0].Dispose();

        Assert.False(document.HasBreakpointGutter);
        Assert.Equal(0, document.State.Breakpoints.Count);
        Assert.Equal(0, document.State.Decorations.Count);
        Assert.IsNotType<DebugHoverProvider>(document.State.Language.Hover);
    }

    [Fact]
    public void AClickOnTheGutterAddsAndRemovesABreakpointInTheStore()
    {
        var document = Open();

        document.State.Breakpoints.Toggle(2);

        var breakpoint = Assert.Single(Store.Get(document.SourcePath));
        Assert.Equal(3, breakpoint.Line);

        document.State.Breakpoints.Toggle(2);
        Assert.Empty(Store.Get(document.SourcePath));
    }

    [Fact]
    public void ABreakpointAddedElsewhereAppearsAndOneRemovedElsewhereGoes()
    {
        var document = Open();

        var added = Store.Add(document.SourcePath, 4);
        extension.Update();
        Assert.True(document.State.Breakpoints.Contains(3));
        Assert.True(document.State.Decorations.TryGet(3, out _));

        Store.Remove(added.Id);
        extension.Update();
        Assert.Equal(0, document.State.Breakpoints.Count);
        Assert.Equal(0, document.State.Decorations.Count);
    }

    [Fact]
    public void BreakpointsFollowEditsThatAddOrRemoveLines()
    {
        var document = Open();
        Store.Add(document.SourcePath, 3, condition: "x > 1");

        document.State.Document.Primary.ToString();
        document.State.Execute("cursorTop");
        document.State.Type("new\n");

        var moved = Assert.Single(Store.Get(document.SourcePath));
        Assert.Equal((4, "x > 1"), (moved.Line, moved.Condition));
        Assert.True(document.State.Breakpoints.Contains(3));
        Assert.False(document.State.Breakpoints.Contains(2));
        Assert.True(document.State.Decorations.TryGet(3, out var glyph));
        Assert.Equal(LineDecorationKinds.BreakpointConditional, glyph.Kind);

        document.State.Execute("deleteLines");
        Assert.Equal(3, Assert.Single(Store.Get(document.SourcePath)).Line);
        Assert.True(document.State.Breakpoints.Contains(2));
    }

    [Fact]
    public void DeletingALineMovesTheBreakpointsBelowItUpAndAReloadKeepsThem()
    {
        var document = Open();
        Store.Add(document.SourcePath, 2);
        Store.Add(document.SourcePath, 4);
        extension.Update();

        document.State.Execute("cursorTop");
        document.State.Execute("cursorDown");
        document.State.Execute("deleteLines");
        Assert.Equal([2, 3], Store.Get(document.SourcePath).Select(static breakpoint => breakpoint.Line));

        document.State.Text = Text;
        extension.Update();
        Assert.Equal([2, 3], Store.Get(document.SourcePath).Select(static breakpoint => breakpoint.Line));
        Assert.True(document.State.Breakpoints.Contains(2));
    }

    [Theory]
    [InlineData(false, null, null, null, true, LineDecorationKinds.BreakpointDisabled)]
    [InlineData(true, null, null, "msg", true, LineDecorationKinds.BreakpointLogpoint)]
    [InlineData(true, "x", null, null, true, LineDecorationKinds.BreakpointConditional)]
    [InlineData(true, null, "3", null, true, LineDecorationKinds.BreakpointConditional)]
    [InlineData(true, null, null, null, true, LineDecorationKinds.Breakpoint)]
    public void EachKindOfBreakpointGetsItsGlyph(bool enabled, string? condition, string? hits, string? log, bool verified,
        string expected)
    {
        var breakpoint = new SourceBreakpoint(1, "/a.cs", 1, Condition: condition, HitCondition: hits, LogMessage: log,
            Enabled: enabled, Verified: verified);

        Assert.Equal(expected, DebugDocument.KindOf(breakpoint, sessionActive: true));
    }

    [Fact]
    public void ABreakpointTheAdapterHasNotVerifiedIsHollowOnlyWhileDebugging()
    {
        var unverified = new SourceBreakpoint(1, "/a.cs", 1);

        Assert.Equal(LineDecorationKinds.BreakpointUnverified, DebugDocument.KindOf(unverified, sessionActive: true));
        Assert.Equal(LineDecorationKinds.Breakpoint, DebugDocument.KindOf(unverified, sessionActive: false));
        Assert.Equal(LineDecorationKinds.Breakpoint, DebugDocument.KindOf(unverified with { Verified = true }, sessionActive: true));
    }

    [Fact]
    public async Task TheLineTheProgramStoppedOnIsMarkedAndClearedWhenItRunsAgain()
    {
        var document = Open();
        await rig.StopAtAsync(document.SourcePath, 3);
        extension.Update();

        Assert.Equal(2, document.State.ExecutionLine);

        await rig.Controller.ContinueAsync();
        await ControllerRig.Until(() => rig.Controller.Phase == DebugPhase.Running);
        extension.Update();

        Assert.Null(document.State.ExecutionLine);
    }

    [Fact]
    public async Task AnotherFilesStopMarksNothingHere()
    {
        var document = Open();
        folder.Write("b.cs", Text);
        await rig.StopAtAsync(folder.PathOf("b.cs"), 2);
        extension.Update();

        Assert.Null(document.State.ExecutionLine);
    }

    [Fact]
    public void ASecondaryPressOnTheGutterOpensTheMenuOfThatLine()
    {
        var document = Open();

        document.State.GetType().GetMethod("RequestGutterMenu", System.Reflection.BindingFlags.NonPublic
            | System.Reflection.BindingFlags.Instance)!.Invoke(document.State, [2]);

        Assert.True(menu.IsMenuOpen);
        Assert.Equal((document.SourcePath, 3), menu.Target);
    }

    [Fact]
    public async Task HoverShowsTheValueWhileStoppedAndTheLanguagesTextOtherwise()
    {
        var document = Open();
        var language = Substitute.For<IHoverProvider>();
        language.GetHoverAsync(Arg.Any<TextSnapshot>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new HoverInfo(0, 4, "language says"));
        document.State.Language = document.State.Language with { Hover = language };
        extension.Update();
        var hover = document.State.Language.Hover!;
        var snapshot = new TextSnapshot(document.State.Document.Buffer, document.State.Document.Version);

        var idle = await hover.GetHoverAsync(snapshot, 2, CancellationToken.None);
        Assert.Equal("language says", idle!.Text);

        await rig.StopAtAsync(document.SourcePath);
        var stopped = await hover.GetHoverAsync(snapshot, 2, CancellationToken.None);
        Assert.StartsWith("`line` = `<line>`  (string)", stopped!.Text, StringComparison.Ordinal);
        Assert.EndsWith("language says", stopped.Text, StringComparison.Ordinal);
        Assert.Equal((0, 4), (stopped.Start, stopped.Length));
    }

    [Fact]
    public async Task AFailingEvaluationGivesTheLanguagesText()
    {
        var document = Open();
        await rig.StopAtAsync(document.SourcePath);
        extension.Update();
        var hover = document.State.Language.Hover!;
        var snapshot = new TextSnapshot(document.State.Document.Buffer, document.State.Document.Version);

        rig.Adapter.On("evaluate", static _ => throw new FakeFailure("no"));
        Assert.Null(await hover.GetHoverAsync(snapshot, 2, CancellationToken.None));
    }

    [Fact]
    public void ExpressionsUnderThePointerIncludeTheMemberChainBeforeThem()
    {
        var buffer = new TextEditorState("order.Total + a.b.c;").Document.Buffer;

        Assert.Equal((0, 11), DebugHoverProvider.ExpressionAt(buffer, 8));
        Assert.Equal((14, 19), DebugHoverProvider.ExpressionAt(buffer, 18));
        Assert.Equal((0, 5), DebugHoverProvider.ExpressionAt(buffer, 2));
        var spaces = DebugHoverProvider.ExpressionAt(buffer, 12);
        Assert.Equal(spaces.Start, spaces.End);
    }

    [Fact]
    public void ALanguageServiceThatReplacesTheProvidersGetsTheDebuggersHoverInFrontAgain()
    {
        var document = Open();
        extension.Update();
        var language = Substitute.For<IHoverProvider>();

        document.State.Language = document.State.Language with { Hover = language };
        extension.Update();

        Assert.IsType<DebugHoverProvider>(document.State.Language.Hover);
        Assert.Same(language, ((DebugHoverProvider)document.State.Language.Hover).Inner);
    }
}
