namespace Turian.Tests;

/// <summary>How the catalog offers a viewport click to the pickers editor bricks contribute.</summary>
public sealed class ViewportPickerCatalogTests
{
    readonly ViewportPickerCatalog catalog = new();

    static ViewportPick Click() => new(new Node(), new Vector2(3, 4), new Vector2(100, 50),
        ViewportPickSource.Game, Additive: false, Toggle: true, Presenter: null);

    /// <summary>The first picker that handles the click wins, and the pickers after it are not asked.</summary>
    [Fact]
    public void TheFirstHandlerWinsInRegistrationOrder()
    {
        var declining = new StubPicker(false);
        var handling = new StubPicker(true);
        var later = new StubPicker(true);
        catalog.Add(declining);
        catalog.Add(handling);
        catalog.Add(later);
        var click = Click();

        Assert.True(catalog.TryPick(click));

        Assert.Equal(1, declining.Asked);
        Assert.Equal(1, handling.Asked);
        Assert.Equal(0, later.Asked);
        Assert.Equal(click, handling.Last);
    }

    /// <summary>Without a picker, or when every picker declines, the host's own pick proceeds.</summary>
    [Fact]
    public void WithNoHandlerTheClickIsUnhandled()
    {
        Assert.False(catalog.TryPick(Click()));
        catalog.Add(new StubPicker(false));

        Assert.False(catalog.TryPick(Click()));
    }

    /// <summary>Disposing a registration removes only that picker, and does so once.</summary>
    [Fact]
    public void DisposingTheRegistrationRemovesThePicker()
    {
        var picker = new StubPicker(true);
        var registration = catalog.Add(picker);

        registration.Dispose();
        registration.Dispose();

        Assert.False(catalog.TryPick(Click()));
        Assert.Equal(0, picker.Asked);
    }

    /// <summary>A picker that throws counts as not handling the click and does not stop the pickers after it.</summary>
    [Fact]
    public void AThrowingPickerIsSkipped()
    {
        var later = new StubPicker(true);
        catalog.Add(new ThrowingPicker());
        catalog.Add(later);

        Assert.True(catalog.TryPick(Click()));
        Assert.Equal(1, later.Asked);

        var alone = new ViewportPickerCatalog();
        alone.Add(new ThrowingPicker());
        Assert.False(alone.TryPick(Click()));
    }

    /// <summary>A picker may remove itself while handling a click.</summary>
    [Fact]
    public void APickerMayRemoveItselfWhileHandlingAClick()
    {
        var registration = new StrongBox<IDisposable?>();
        var picker = new StubPicker(false) { OnAsked = () => registration.Value!.Dispose() };
        registration.Value = catalog.Add(picker);
        var later = new StubPicker(true);
        catalog.Add(later);

        Assert.True(catalog.TryPick(Click()));
        Assert.Equal(1, later.Asked);
    }

    /// <summary>Hits and bounds come from every picker; one that throws or knows nothing adds nothing.</summary>
    [Fact]
    public void GeometryIsGatheredFromEveryPicker()
    {
        var node = new Node();
        catalog.Add(new StubPicker(false));
        catalog.Add(new ThrowingPicker());
        Assert.Empty(catalog.Raycast(node, new Ray(Vector3.Zero, Vector3.UnitZ)));
        Assert.True(catalog.BoundsOf(node).IsEmpty);

        catalog.Add(new ShapePicker(node));

        Assert.Equal([(node, 4f)], catalog.Raycast(node, new Ray(Vector3.Zero, Vector3.UnitZ)));
        Assert.Equal(new Bounds(-Vector3.One, Vector3.One), catalog.BoundsOf(node));
    }

    sealed class ShapePicker(Node node) : IViewportPicker
    {
        public bool TryPick(ViewportPick pick) => false;

        public IEnumerable<(Node Node, float Distance)> Raycast(Node root, Ray ray) => [(node, 4f)];

        public Bounds BoundsOf(Node of) => new(-Vector3.One, Vector3.One);
    }

    sealed class StubPicker(bool handles) : IViewportPicker
    {
        public int Asked { get; private set; }

        public ViewportPick Last { get; private set; }

        public Action? OnAsked { get; init; }

        public bool TryPick(ViewportPick pick)
        {
            Asked++;
            Last = pick;
            OnAsked?.Invoke();
            return handles;
        }
    }

    sealed class ThrowingPicker : IViewportPicker
    {
        public bool TryPick(ViewportPick pick) => throw new InvalidOperationException("broken picker");

        public IEnumerable<(Node Node, float Distance)> Raycast(Node root, Ray ray) =>
            throw new InvalidOperationException("broken picker");
    }
}
