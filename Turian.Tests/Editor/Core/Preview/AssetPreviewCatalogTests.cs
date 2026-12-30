using System.Reflection.Emit;

namespace Turian.Tests;

/// <summary>Checks provider discovery across assemblies that are replaced at run time.</summary>
[Collection(SerialTests.Name)]
public sealed class AssetPreviewCatalogTests
{
    /// <summary>Two assemblies with one name, as after a recompile, do not rebuild the providers on every lookup.</summary>
    [Fact]
    public void SameNamedAssembliesKeepOneProviderInstance()
    {
        using var build = new BuildManager(new AppSettings(), NullLogger.Instance);
        var first = Define("PreviewTwin", typeof(FirstAsset));
        var second = Define("PreviewTwin", typeof(SecondAsset));
        var catalog = new AssetPreviewCatalog(build);

        var provider = catalog.GetProvider(typeof(FirstAsset));

        Assert.NotNull(provider);
        Assert.Same(provider, catalog.GetProvider(typeof(FirstAsset)));
        GC.KeepAlive(first);
        GC.KeepAlive(second);
    }

    /// <summary>A provider from an unloaded assembly is dropped even while the assembly is still listed.</summary>
    [Fact]
    public void ReleasedAssemblyProvidersAreDropped()
    {
        using var build = new BuildManager(new AppSettings(), NullLogger.Instance);
        var assembly = Define("PreviewReleased", typeof(ReleasedAsset));
        var catalog = new AssetPreviewCatalog(build);
        Assert.NotNull(catalog.GetProvider(typeof(ReleasedAsset)));

        CollectibleAssemblies.Release([assembly]);

        Assert.Null(catalog.GetProvider(typeof(ReleasedAsset)));
        GC.KeepAlive(assembly);
    }

    /// <summary>A change of user assemblies makes asset listings reload their metadata and thumbnails.</summary>
    [Fact]
    public void ReplacingUserAssembliesAnnouncesTheAssets()
    {
        var root = Directory.CreateTempSubdirectory("turian-preview-reload-");
        try
        {
            using var build = new BuildManager(new AppSettings { ProjectAbsoluteDir = root.FullName },
                NullLogger.Instance);
            using var importer = new AssetImporter(NullLogger.Instance, new AssetDatabase(), new SettingsService(),
                build);
            var announced = 0;
            importer.AssetsChanged += () => announced++;

            build.UpdateSettings(new AppSettings { ProjectAbsoluteDir = Path.Combine(root.FullName, "next") });

            Assert.Equal(1, announced);
        }
        finally { root.Delete(recursive: true); }
    }

    // A provider type in an assembly of its own, the way a compiled script or brick brings one.
    static Assembly Define(string name, Type assetType)
    {
        var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName(name), AssemblyBuilderAccess.RunAndCollect);
        var type = assembly.DefineDynamicModule(name).DefineType("Provider",
            TypeAttributes.Public | TypeAttributes.Sealed, typeof(object), [typeof(IAssetPreviewProvider)]);
        type.SetCustomAttribute(new CustomAttributeBuilder(
            typeof(AssetPreviewAttribute).GetConstructor([typeof(Type)])!, [assetType]));
        // The listed assembly is the created type's, not the builder.
        return type.CreateType().Assembly;
    }

    /// <summary>Previewed by the first twin assembly.</summary>
    public sealed class FirstAsset : Asset;

    /// <summary>Previewed by the second twin assembly.</summary>
    public sealed class SecondAsset : Asset;

    /// <summary>Previewed by an assembly that gets unloaded.</summary>
    public sealed class ReleasedAsset : Asset;
}
