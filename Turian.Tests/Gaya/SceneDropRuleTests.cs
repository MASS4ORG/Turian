using Harness = Turian.Tests.SceneViewportAssetDropTests.Harness;

namespace Turian.Tests;

/// <summary>An asset type a brick adds a rule for drops into scenes like the built-in ones, with no code of its own in the Studio.</summary>
[Collection(SerialTests.Name)]
public sealed class SceneDropRuleTests(VulkanFixture fixture) : IClassFixture<VulkanFixture>
{
    static readonly Vector2 center = new(480f, 270f);

    static AssetDropRule<Node> Sprite { get; } = SceneDropRules.Component("Place Sprite",
        static entry => entry.AssetMetadata is TextureAsset, static id => new SpriteStandIn { Texture = id });

    static void DropOnFloorRow(Harness h, Func<List<TreeItem>> rows) =>
        typeof(SceneTreePanel).GetMethod("Drop", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(h.TreePanel,
            [rows().Single(row => ReferenceEquals(row.Tag, h.Floor)), Harness.Payload(h.TextureEntry), 0.5f]);

    /// <summary>A drop in the view places one named, selected node with the component, as one undo step of its own name.</summary>
    [Fact]
    public void AddedTypeDropsInTheView()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var h = new Harness(fixture);
        using var registration = h.Types.Add(Sprite);

        h.DragOnto(h.TextureEntry, center);

        var node = Assert.Single(h.Floor.Children);
        Assert.Equal("picture", node.Name);
        Assert.Equal(h.TextureEntry.AssetMetadata!.Id, node.GetComponent<SpriteStandIn>()!.Texture);
        Assert.Same(node, h.Inspector.SelectedNode);
        Assert.Equal("Place Sprite", h.Undo.UndoLabel);

        h.Undo.Undo();

        Assert.Empty(h.Floor.Children);
    }

    /// <summary>The preview leaves out a component the Studio does not draw, unless the rule builds its own preview.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PreviewIsStrippedUnlessTheRuleBuildsIt(bool own)
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var h = new Harness(fixture);
        using var registration = h.Types.Add(own ? Sprite with { CreatePreview = Sprite.Create } : Sprite);

        h.BeginDrag(h.TextureEntry);
        h.Move(center);

        var preview = Assert.Single(h.Viewer.PreviewRoot!.Children);
        Assert.Equal(own, preview.GetComponent<SpriteStandIn>() is not null);
    }

    /// <summary>One rule covers the view and the Scene Tree, until it is disposed.</summary>
    [Fact]
    public void RuleCoversBothPanelsUntilItIsDisposed()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var h = new Harness(fixture);
        var rows = h.OpenSceneTree();
        Assert.False(h.CanAccept(Harness.Payload(h.TextureEntry)));

        using (h.Types.Add(Sprite))
        {
            Assert.True(h.CanAccept(Harness.Payload(h.TextureEntry)));
            DropOnFloorRow(h, rows);
            Assert.NotNull(Assert.Single(h.Floor.Children).GetComponent<SpriteStandIn>());
        }

        Assert.False(h.CanAccept(Harness.Payload(h.TextureEntry)));
    }

    /// <summary>A rule of one panel leaves the general rule to the other.</summary>
    [Fact]
    public void PanelRuleAppliesInItsPanelOnly()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var h = new Harness(fixture);
        var rows = h.OpenSceneTree();
        h.Types.Add(Sprite with { PanelId = GayaPlugin.SceneTreePanelId, Create = static (_, _) => new Node { Tags = ["tree"] } });
        h.Types.Add(Sprite);

        DropOnFloorRow(h, rows);
        h.DragOnto(h.TextureEntry, center);

        Assert.Equal([true, false], h.Floor.Children.Select(static node => node.Tags.Contains("tree")));
    }

    /// <summary>A rule that throws leaves the scene unchanged.</summary>
    [Fact]
    public void FailingRuleIsContained()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var h = new Harness(fixture);
        h.Types.Add(Sprite with { Create = static (_, _) => throw new InvalidOperationException("broken brick") });

        h.DragOnto(h.TextureEntry, center);

        Assert.Empty(h.Floor.Children);
        Assert.False(h.Scene.IsModified);
    }

    [TypeId("c1b0f2a0-0000-4000-8000-0000000000a7")]
    sealed class SpriteStandIn : Component
    {
        public Guid Texture { get; set; }
    }
}
