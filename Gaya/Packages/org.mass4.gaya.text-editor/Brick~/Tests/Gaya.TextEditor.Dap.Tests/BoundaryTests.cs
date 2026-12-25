namespace Gaya.TextEditor.Dap.Tests;

public sealed class BoundaryTests
{
    /// <summary>The debugger runs in any Gaya host, so its assembly may not reach one host's own code.</summary>
    [Fact]
    public void TheDebuggerAssemblyReferencesNoHost()
    {
        var assembly = typeof(DebugPlugin).Assembly;

        var offenders = assembly.GetReferencedAssemblies()
            .Select(static reference => reference.Name)
            .Where(static name => name == "Gaya.Host")
            .ToArray();

        Assert.Empty(offenders);
    }
}
