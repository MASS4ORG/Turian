using System.Runtime.Loader;

namespace Turian.Tests;

/// <summary>Exercises package registration, designer-authored rules, and per-session overrides.</summary>
public class EngineServiceModulesTests
{
    [TypeId("bbec2765-77a6-47e9-8bf0-c4155ad3f000")]
    sealed class BagRule : DataAsset
    {
        public int MaxItems { get; set; }
    }

    /// <summary>Package contract replaced by a test double in a test session.</summary>
    public interface IBagManager
    {
        /// <summary>Checks a capacity rule.</summary>
        Task<bool> CanStoreAsync(Guid ruleId, int count);
    }

    sealed class BagManager(IAssetLoader loader) : IBagManager
    {
        public async Task<bool> CanStoreAsync(Guid ruleId, int count) =>
            count < (await loader.LoadContentAsync<BagRule>(ruleId))!.MaxItems;
    }

    sealed class BagComponent : Component
    {
        [InjectService, JsonIgnore]
        public IBagManager? Manager { get; private set; }
    }

    /// <summary>Simulates a package module discovered in a user assembly.</summary>
    public sealed class BagModule : IEngineServiceModule
    {
        /// <inheritdoc />
        public void ConfigureServices(IServiceCollection services) =>
            services.AddSingleton<IBagManager, BagManager>();
    }

    /// <summary>Separate sessions can load distinct designer rules through independent asset loaders.</summary>
    [Fact]
    public async Task RegisteredPackage_UsesDataAssetsFromItsOwnSession()
    {
        var smallId = Guid.NewGuid();
        var largeId = Guid.NewGuid();
        var smallLoader = Substitute.For<IAssetLoader>();
        var largeLoader = Substitute.For<IAssetLoader>();
        smallLoader.LoadContentAsync<BagRule>(smallId).Returns(Task.FromResult<BagRule?>(new BagRule { MaxItems = 2 }));
        smallLoader.LoadContentAsync<BagRule>(largeId).Returns(Task.FromResult<BagRule?>(new BagRule { MaxItems = 6 }));
        largeLoader.LoadContentAsync<BagRule>(smallId).Returns(Task.FromResult<BagRule?>(new BagRule { MaxItems = 2 }));
        using var small = new ServiceCollection()
            .AddSingleton(smallLoader)
            .AddEngineModules(typeof(BagModule).Assembly)
            .BuildServiceProvider();
        using var large = new ServiceCollection()
            .AddSingleton(largeLoader)
            .AddEngineModules(typeof(BagModule).Assembly)
            .BuildServiceProvider();

        Assert.False(await small.GetRequiredService<IBagManager>().CanStoreAsync(smallId, 3));
        Assert.True(await small.GetRequiredService<IBagManager>().CanStoreAsync(largeId, 3));
        Assert.False(await large.GetRequiredService<IBagManager>().CanStoreAsync(smallId, 3));
        Assert.NotSame(small.GetRequiredService<IBagManager>(), large.GetRequiredService<IBagManager>());
    }

    /// <summary>Tests can replace a package service without changing a global or another scene.</summary>
    [Fact]
    public void TestSession_OverridesPackageRegistrationBeforeSceneAwake()
    {
        var replacement = Substitute.For<IBagManager>();
        using var provider = new ServiceCollection()
            .AddEngineModules(typeof(BagModule).Assembly)
            .AddSingleton(replacement)
            .BuildServiceProvider();
        var component = new BagComponent();
        var root = new Node();
        root.Components.Add(component);

        root.Awake(null, provider);

        Assert.Same(replacement, component.Manager);
    }

    /// <summary>An assembly listed twice in a resolved graph registers its modules only once.</summary>
    [Fact]
    public void GraphRegistration_DeduplicatesAssemblies()
    {
        var assembly = typeof(BagModule).Assembly;
        var services = new ServiceCollection().AddEngineModules(assembly, assembly);

        Assert.Single(services, static descriptor => descriptor.ServiceType == typeof(IBagManager));
    }

    const string ModuleSource = """
        using Microsoft.Extensions.DependencyInjection;
        using Turian.Engine.Core;
        public sealed class Module : IEngineServiceModule
        {
            public void ConfigureServices(IServiceCollection services) => services.AddSingleton("registered by {0}");
        }
        """;

    static Assembly Load(AssemblyLoadContext context, string name, string source)
    {
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Select(static path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create(name, [CSharpSyntaxTree.ParseText(source)], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        var result = compilation.Emit(stream);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        stream.Position = 0;
        return context.LoadFromStream(stream);
    }

    /// <summary>
    /// An editor loads a source brick only into the game's collectible context, and the compiler drops the game's
    /// references to bricks it never names; the brick's services must register anyway, the editor's must not.
    /// </summary>
    [Fact]
    public void Graph_IncludesUnreferencedModulesOfTheCollectibleContextButNotEditorOnes()
    {
        var context = new AssemblyLoadContext("source-bricks", isCollectible: true);
        try
        {
            var brick = Load(context, $"SourceBrick{Guid.NewGuid():N}", ModuleSource.Replace("{0}", "brick"));
            var editor = Load(context, $"EditorBrick{Guid.NewGuid():N}", ModuleSource.Replace("{0}", "editor")
                + "\npublic static class Probe { public static object Type => typeof(Turian.Editor.Core.LocaleSelection); }");
            var game = Load(context, $"Game{Guid.NewGuid():N}", "public sealed class Game { }");

            var graph = EngineServiceModules.Graph(game);

            Assert.Contains(brick, graph);
            Assert.DoesNotContain(editor, graph);
            Assert.Same(game, graph[^1]);
            Assert.Equal(graph.Count, graph.Distinct().Count());
            using var provider = new ServiceCollection().AddEngineModules([.. graph]).BuildServiceProvider();
            Assert.Equal("registered by brick", provider.GetRequiredService<string>());
        }
        finally
        {
            context.Unload();
        }
    }
}
