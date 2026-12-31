using System.Runtime.Loader;

namespace Turian.Tests;

/// <summary>Gizmo drawers follow a recompiled user assembly.</summary>
[Collection(SerialTests.Name)]
public sealed class GizmoDrawerCatalogTests
{
    /// <summary>A released assembly's drawer gives way to the one from a new assembly of the same name.</summary>
    [Fact]
    public void RecompiledAssemblyReplacesItsDrawers()
    {
        var first = new AssemblyLoadContext("first", isCollectible: true);
        var second = new AssemblyLoadContext("second", isCollectible: true);
        var name = "Drawers" + Guid.NewGuid().ToString("N");
        try
        {
            var old = Load(first, name);
            using var build = new BuildManager(new AppSettings(), NullLogger.Instance);
            var catalog = new GizmoDrawerCatalog(build);
            Assert.Contains(catalog.GetDrawers(typeof(CameraComponent)), drawer => drawer.GetType().Assembly == old);

            CollectibleAssemblies.Release([old]);
            first.Unload();
            var recompiled = Load(second, name);

            var drawer = Assert.Single(catalog.GetDrawers(typeof(CameraComponent)),
                candidate => candidate.GetType().Assembly.GetName().Name == name);
            Assert.Same(recompiled, drawer.GetType().Assembly);
        }
        finally
        {
            second.Unload();
        }
    }

    static Assembly Load(AssemblyLoadContext context, string name)
    {
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Append(typeof(IGizmoDrawer).Assembly.Location)
            .Append(typeof(CustomGizmoAttribute).Assembly.Location)
            .Distinct()
            .Select(static path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create(name,
            [CSharpSyntaxTree.ParseText("""
                [Turian.CustomGizmo(typeof(Drawer), typeof(Turian.Engine.Core.CameraComponent))]
                public class Drawer : Turian.Engine.Core.IGizmoDrawer
                {
                    public void DrawGizmos(Turian.Engine.Core.Gizmos gizmos, Turian.Engine.Core.Component component) { }
                }
                """)],
            references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        var result = compilation.Emit(stream);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        stream.Position = 0;
        return context.LoadFromStream(stream);
    }
}
