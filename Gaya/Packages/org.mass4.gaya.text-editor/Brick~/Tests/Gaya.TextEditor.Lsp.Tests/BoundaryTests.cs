namespace Gaya.TextEditor.Lsp.Tests;

public sealed class BoundaryTests
{
    /// <summary>The brick runs in any Gaya host, so none of its assemblies may reach one host's own code.</summary>
    [Fact]
    public void NoAssemblyOfTheBrickReferencesAHost()
    {
        var offenders = new[] { typeof(TextEditorPlugin), typeof(LanguageServerPlugin), typeof(JsonRpcConnection) }
            .Select(static type => type.Assembly)
            .SelectMany(static assembly => assembly.GetReferencedAssemblies()
                .Select(reference => $"{assembly.GetName().Name} -> {reference.Name}"))
            .Where(static edge => edge.EndsWith("-> Gaya.Host", StringComparison.Ordinal))
            .ToArray();

        Assert.Empty(offenders);
    }
}
