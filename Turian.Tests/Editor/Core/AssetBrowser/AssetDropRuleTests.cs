namespace Turian.Tests.Editor;

/// <summary>Rules pair any asset type with any document type, so the same asset can become a different item in each.</summary>
public sealed class AssetDropRuleTests
{
    const string canvas = "canvas";
    const string outline = "outline";

    static readonly AssetDropRule<Widget> image = new("Add Image", static entry => entry.AssetMetadata is TextureAsset,
        static (asset, _) => new Widget("image:" + asset.DisplayName));

    readonly AssetTypeCatalog types = new();
    Guid? open = Guid.NewGuid();

    static AssetEntry Entry(Asset asset, string path = "picture.png")
    {
        asset.RelativePath = path;
        return new AssetEntry(path, false, asset, null);
    }

    AssetDrops<Widget> Drops(string panelId) => new(types, panelId, () => new AssetDropContext(new AssetDatabase(), null, open));

    /// <summary>A rule for one document type says nothing about another, whichever asset it takes.</summary>
    [Fact]
    public void RulesBelongToTheirDocumentType()
    {
        types.Add(image);
        var texture = Entry(new TextureAsset());
        var model = Entry(new ModelImportAsset(), "chair.glb");

        Assert.Equal(new Widget("image:picture"), Drops(canvas).Create(Assert.Single(Drops(canvas).In([texture, model]))));
        Assert.Null(types.DropRuleFor<Node>(texture, canvas));
        Assert.Same(SceneDropRules.Model, types.DropRuleFor<Node>(model, canvas));

        types.Add(new AssetDropRule<Widget>("Add 3D View", static entry => entry.AssetMetadata is ModelAsset,
            static (asset, _) => new Widget("view:" + asset.DisplayName)));

        var both = Drops(canvas).In([texture, model]);
        Assert.Equal(["Add Image", "Add 3D View"], both.Select(static item => item.Rule.Label));
        Assert.Equal("Place Assets", AssetDrops<Widget>.Label(both));
        Assert.Equal("Add Image", AssetDrops<Widget>.Label([both[0], both[0]]));
        Assert.Same(SceneDropRules.Model, types.DropRuleFor<Node>(model, canvas));
    }

    /// <summary>In its panel a panel rule beats a later general one; otherwise the latest rule wins, until it is disposed.</summary>
    [Fact]
    public void PanelRuleThenLatestRuleWins()
    {
        var texture = Entry(new TextureAsset());
        types.Add(image with { Label = "Canvas", PanelId = canvas });
        types.Add(image);

        Assert.Equal("Canvas", types.DropRuleFor<Widget>(texture, canvas)!.Label);
        Assert.Equal("Add Image", types.DropRuleFor<Widget>(texture, outline)!.Label);

        using (types.Add(image with { Label = "Newer" }))
        {
            Assert.Equal("Newer", types.DropRuleFor<Widget>(texture, outline)!.Label);
        }

        Assert.Equal("Add Image", types.DropRuleFor<Widget>(texture, outline)!.Label);
    }

    /// <summary>A refusal sees the open document and is asked once a drag, until the panel forgets it.</summary>
    [Fact]
    public void RefusalIsAskedOncePerDrag()
    {
        var asked = 0;
        var document = Entry(new TextureAsset { Id = open!.Value });
        types.Add(image with { Allows = (asset, context) => ++asked > 0 && asset.Id != context.OpenAsset });
        var drops = Drops(canvas);

        Assert.Empty(drops.In([document]));
        Assert.Empty(drops.In([document]));
        Assert.Equal(1, asked);

        open = null;
        drops.Forget();
        Assert.Single(drops.In([document]));
    }

    /// <summary>A rule that throws gives no answer: it matches nothing, allows nothing and creates nothing.</summary>
    [Fact]
    public void ThrowingRulesGiveNoAnswer()
    {
        var texture = Entry(new TextureAsset());
        types.Add(image);
        using (types.Add(image with { Matches = static _ => throw new InvalidOperationException("broken brick") }))
        {
            Assert.Same(image, types.DropRuleFor<Widget>(texture, canvas));
        }

        using (types.Add(image with { Allows = static (_, _) => throw new InvalidOperationException("broken brick") }))
        {
            Assert.Empty(Drops(canvas).In([texture]));
        }

        types.Add(image with { Create = static (_, _) => throw new InvalidOperationException("broken brick") });
        var drops = Drops(canvas);
        Assert.Null(drops.Create(Assert.Single(drops.In([texture]))));
    }

    /// <summary>Folders, assets without an id, types without a rule and an empty payload give nothing.</summary>
    [Fact]
    public void EntriesWithoutARuleGiveNothing()
    {
        Assert.Null(types.DropRuleFor<Node>(new AssetEntry("Assets", true, null, null), canvas));
        Assert.Null(types.DropRuleFor<Node>(Entry(new Prefab { Id = Guid.Empty }, "a.prefab"), canvas));
        Assert.Null(types.DropRuleFor<Widget>(Entry(new TextureAsset()), canvas));
        Assert.Empty(Drops(canvas).In(null));
    }

    sealed record Widget(string Source);
}
