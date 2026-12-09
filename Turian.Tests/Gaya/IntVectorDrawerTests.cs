namespace Turian.Tests;

/// <summary>Tests the integer vector drawer's component split, clamped compose, and rendered axis rows.</summary>
public sealed class IntVectorDrawerTests
{
    /// <summary>Components round to the nearest integer, and out-of-range or NaN edits clamp instead of wrapping.</summary>
    [Theory]
    [InlineData(2.6, -3.4, 3, -3)]
    [InlineData(1e12, -1e12, int.MaxValue, int.MinValue)]
    [InlineData(double.NaN, 1.5, 0, 2)]
    public void IntComponentsRoundAndClamp(double x, double y, int expectedX, int expectedY)
    {
        var value = Assert.IsType<Vector2Int>(IntVectorDrawer.Compose(typeof(Vector2Int), [x, y]));

        Assert.Equal(new Vector2Int(expectedX, expectedY), value);
    }

    /// <summary>Short components clamp to the 16-bit range, so scrubbing past it never wraps around.</summary>
    [Theory]
    [InlineData(40000.0, -40000.0, short.MaxValue, short.MinValue)]
    [InlineData(-2.5, 7.4, -2, 7)]
    public void ShortComponentsRoundAndClamp(double x, double y, short expectedX, short expectedY)
    {
        var value = Assert.IsType<Vector2Short>(IntVectorDrawer.Compose(typeof(Vector2Short), [x, y]));

        Assert.Equal(new Vector2Short(expectedX, expectedY), value);
    }

    /// <summary>Three-component int components round to the nearest integer and clamp to the 32-bit range.</summary>
    [Theory]
    [InlineData(2.6, -3.4, 0.5, 3, -3, 0)]
    [InlineData(1e12, -1e12, double.NaN, int.MaxValue, int.MinValue, 0)]
    [InlineData(-7.5, 8.5, 1.4, -8, 8, 1)]
    public void IntVector3ComponentsRoundAndClamp(double x, double y, double z, int ex, int ey, int ez)
    {
        var value = Assert.IsType<Vector3Int>(IntVectorDrawer.Compose(typeof(Vector3Int), [x, y, z]));

        Assert.Equal(new Vector3Int(ex, ey, ez), value);
    }

    /// <summary>Three-component short components clamp to the 16-bit range, so scrubbing past it never wraps.</summary>
    [Theory]
    [InlineData(40000.0, -40000.0, 12.2, short.MaxValue, short.MinValue, 12)]
    [InlineData(-2.5, 7.4, -0.6, -2, 7, -1)]
    public void ShortVector3ComponentsRoundAndClamp(double x, double y, double z, short ex, short ey, short ez)
    {
        var value = Assert.IsType<Vector3Short>(IntVectorDrawer.Compose(typeof(Vector3Short), [x, y, z]));

        Assert.Equal(new Vector3Short(ex, ey, ez), value);
    }

    /// <summary>All four supported vectors split into their components, and any other value has none.</summary>
    [Fact]
    public void SplitReadsSupportedVectorsOnly()
    {
        Assert.Equal(new[] { 3.0, -4.0 }, IntVectorDrawer.Split(new Vector2Int(3, -4)));
        Assert.Equal(new[] { 3.0, -4.0 }, IntVectorDrawer.Split(new Vector2Short(3, -4)));
        Assert.Equal(new[] { 3.0, -4.0, 5.0 }, IntVectorDrawer.Split(new Vector3Int(3, -4, 5)));
        Assert.Equal(new[] { 3.0, -4.0, 5.0 }, IntVectorDrawer.Split(new Vector3Short(3, -4, 5)));
        Assert.Empty(IntVectorDrawer.Split(null));
        Assert.Empty(IntVectorDrawer.Split("text"));
    }

    /// <summary>An integer vector member renders as one row with an X and a Y axis field and no Z.</summary>
    [Fact]
    public void IntVectorRowRendersOneFieldPerAxis()
    {
        var ids = RenderedIds(new CellProbe());

        Assert.Contains(ids, static id => id.EndsWith("/a0", StringComparison.Ordinal));
        Assert.Contains(ids, static id => id.EndsWith("/a1", StringComparison.Ordinal));
        Assert.DoesNotContain(ids, static id => id.EndsWith("/a2", StringComparison.Ordinal));
    }

    /// <summary>A three-component integer vector member renders X, Y and Z axis fields and no fourth.</summary>
    [Fact]
    public void Vector3IntRowRendersThreeFieldsPerAxis()
    {
        var ids = RenderedIds(new Cell3Probe());

        Assert.Contains(ids, static id => id.EndsWith("/a0", StringComparison.Ordinal));
        Assert.Contains(ids, static id => id.EndsWith("/a1", StringComparison.Ordinal));
        Assert.Contains(ids, static id => id.EndsWith("/a2", StringComparison.Ordinal));
        Assert.DoesNotContain(ids, static id => id.EndsWith("/a3", StringComparison.Ordinal));
    }

    /// <summary>Renders the target's inspector headlessly and returns the ids of every laid-out node.</summary>
    /// <param name="target">The object to inspect.</param>
    /// <returns>The node ids in the rendered tree.</returns>
    static List<string> RenderedIds(object target)
    {
        var assets = new AssetManager();
        var selection = new NodeInspectorController(assets);
        var input = Substitute.For<IInputHandler>();
        input.MousePosition.Returns(new Vector2(-1, -1));
        var gui = new Gui { Input = input };
        selection.Select(new FormInspection(target, InspectorForms.Build(target), "probe"));
        using var panel = new InspectorPanel(selection, assets, new ReferencePicker(null!, null!, null!), null!, null!,
            new InspectorSettings(), null!, null!, null!, null!, null!, null!, null!);
        using var surface = SKSurface.Create(new SKImageInfo(640, 800));
        var font = Font.FromFamilyName("sans-serif", 14);

        InspectorFormsRenderingTests.Frame(gui, surface, font, panel.Render);
        InspectorFormsRenderingTests.Frame(gui, surface, font, panel.Render);

        return [.. Descendants(gui.RootNode!).Select(static node => node.Id)];
    }

    static IEnumerable<LayoutNode> Descendants(LayoutNode node) =>
        [node, .. node.Children.SelectMany(Descendants)];

    /// <summary>A probe object whose only member is an integer vector.</summary>
    public sealed class CellProbe
    {
        /// <summary>The grid cell under test.</summary>
        public Vector2Int Cell { get; set; } = new(2, 3);
    }

    /// <summary>A probe object whose only member is a three-component integer vector.</summary>
    public sealed class Cell3Probe
    {
        /// <summary>The voxel cell under test.</summary>
        public Vector3Int Cell { get; set; } = new(2, 3, 4);
    }
}
