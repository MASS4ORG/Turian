namespace Gaya.TextEditor.Dap.Tests;

public sealed class ExceptionFilterSelectionTests
{
    static readonly DapExceptionBreakpointsFilter[] Offered =
    [
        new("uncaught", "Uncaught", Default: true),
        new("all", "All"),
        new("user", "User", Default: true),
    ];

    [Fact]
    public void UntilTheUserChoosesTheAdaptersDefaultsApply()
    {
        var selection = new ExceptionFilterSelection();
        selection.Offer(Offered);
        Assert.Equal(["uncaught", "user"], selection.Selected);
        Assert.Equal(3, selection.Available.Count);
    }

    [Fact]
    public void AChoiceOverridesTheDefaultsAndIsRaised()
    {
        var selection = new ExceptionFilterSelection();
        selection.Offer(Offered);
        var raised = 0;
        selection.Changed += () => raised++;
        Assert.True(selection.Set("all", true));
        Assert.True(selection.Set("uncaught", false));
        Assert.True(selection.Set("uncaught", false));
        Assert.Equal(["all", "user"], selection.Selected);
        Assert.Equal(2, raised);
    }

    [Fact]
    public void AFilterThatIsNotOfferedCannotBeChosen()
    {
        var selection = new ExceptionFilterSelection();
        selection.Offer(Offered);
        Assert.False(selection.Set("nope", true));
        Assert.Equal(["uncaught", "user"], selection.Selected);
    }

    [Fact]
    public void AChoiceSurvivesAChangeOfAdapterAndOnlyOfferedFiltersCount()
    {
        var selection = new ExceptionFilterSelection();
        selection.Offer(Offered);
        selection.Set("all", true);
        selection.Offer([new DapExceptionBreakpointsFilter("all", "All"), new DapExceptionBreakpointsFilter("other", "Other", true)]);
        Assert.Equal(["all"], selection.Selected);
        selection.Offer(null);
        Assert.Empty(selection.Selected);
        Assert.Empty(selection.Available);
    }

    [Fact]
    public void TheChoiceRoundTripsAndNoChoiceSerializesToNothing()
    {
        var selection = new ExceptionFilterSelection();
        selection.Offer(Offered);
        Assert.Null(selection.Serialize());
        selection.Set("all", true);
        var json = selection.Serialize();
        Assert.NotNull(json);

        var restored = new ExceptionFilterSelection();
        restored.Offer(Offered);
        restored.Load(json);
        Assert.Equal(["uncaught", "all", "user"], restored.Selected);
        restored.Load(null);
        Assert.Equal(["uncaught", "user"], restored.Selected);
    }

    [Fact]
    public void ABadDocumentIsRefused()
    {
        var selection = new ExceptionFilterSelection();
        Assert.ThrowsAny<JsonException>(() => selection.Load("nonsense"));
        Assert.ThrowsAny<JsonException>(() => selection.Load("null"));
    }
}
