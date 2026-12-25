namespace Gaya.TextEditor.Lsp.Tests;

/// <summary>The paths and capabilities the navigation features rest on.</summary>
public sealed class FileUrisTests
{
    /// <summary>A path survives the trip through a URI, with spaces and non-ASCII characters.</summary>
    [Fact]
    public void APathRoundTripsThroughItsUri()
    {
        var path = Path.Combine(Path.GetTempPath(), "gaya lsp", "caf\u00e9 #1", "a+b.txt");

        Assert.Equal(path, FileUris.ToPath(FileUris.FromPath(path)));
    }

    /// <summary>Servers that escape the drive colon, or name a network share, still map to a local path on
    /// Windows.</summary>
    [Fact]
    public void WindowsFormsOfFileUrisMapToPaths()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Drive and share paths exist on Windows only.");

        Assert.Equal(@"c:\src\a b.cs", FileUris.ToPath("file:///c%3A/src/a%20b.cs"));
        Assert.Equal(@"C:\src\a.cs", FileUris.ToPath("file:///C:/src/a.cs"));
        Assert.Equal(@"\\server\share\a.cs", FileUris.ToPath("file://server/share/a.cs"));
    }

    /// <summary>Only <c>file:</c> URIs name local files.</summary>
    [Theory]
    [InlineData("untitled:Scratch")]
    [InlineData("https://example.org/a.cs")]
    [InlineData("not a uri")]
    [InlineData("")]
    public void OtherUrisHaveNoPath(string uri) => Assert.Null(FileUris.ToPath(uri));

    /// <summary>On other systems an absolute file URI is its path.</summary>
    [Fact]
    public void PosixFileUrisMapToPaths()
    {
        Assert.SkipUnless(!OperatingSystem.IsWindows(), "Rooted POSIX paths exist off Windows only.");

        Assert.Equal("/tmp/a b/c.cs", FileUris.ToPath("file:///tmp/a%20b/c.cs"));
    }

    /// <summary>The client declares what it serves, and not what it does not.</summary>
    [Fact]
    public void CapabilitiesDeclareOnlyTheImplementedFeatures()
    {
        var text = ClientCapabilities.Create()["textDocument"]!.AsObject();
        var workspace = ClientCapabilities.Create()["workspace"]!.AsObject();

        foreach (var served in new[]
                 {
                     "definition", "typeDefinition", "implementation", "references", "formatting", "rangeFormatting",
                     "semanticTokens", "hover", "foldingRange", "documentHighlight", "inlayHint", "rename",
                     "codeAction", "documentSymbol",
                 })
        {
            Assert.True(text.ContainsKey(served), served);
        }
        Assert.False(text.ContainsKey("onTypeFormatting"));
        Assert.True(workspace["semanticTokens"]!["refreshSupport"]!.GetValue<bool>());
        Assert.True(text["definition"]!["linkSupport"]!.GetValue<bool>());
        Assert.False(text["semanticTokens"]!["multilineTokenSupport"]!.GetValue<bool>());
    }

    /// <summary>Edits, symbols, rename and code actions are declared the way the client handles them: only creating
    /// files, resolving the edit, nested symbols.</summary>
    [Fact]
    public void CapabilitiesDeclareTheEditAndRefactoringFeaturesAsImplemented()
    {
        var capabilities = ClientCapabilities.Create();
        var workspace = capabilities["workspace"]!;
        var text = capabilities["textDocument"]!;

        Assert.True(workspace["applyEdit"]!.GetValue<bool>());
        Assert.True(workspace["workspaceEdit"]!["documentChanges"]!.GetValue<bool>());
        Assert.Equal(["create"],
            workspace["workspaceEdit"]!["resourceOperations"]!.AsArray().Select(static kind => (string)kind!));
        Assert.Equal("textOnlyTransactional", (string)workspace["workspaceEdit"]!["failureHandling"]!);
        Assert.True(workspace["didChangeWatchedFiles"]!["dynamicRegistration"]!.GetValue<bool>());
        Assert.False(workspace["didChangeWatchedFiles"]!["relativePatternSupport"]!.GetValue<bool>());
        Assert.NotNull(workspace["symbol"]);
        Assert.True(text["documentSymbol"]!["hierarchicalDocumentSymbolSupport"]!.GetValue<bool>());
        Assert.True(text["rename"]!["prepareSupport"]!.GetValue<bool>());
        Assert.Equal(["edit"],
            text["codeAction"]!["resolveSupport"]!["properties"]!.AsArray().Select(static name => (string)name!));
        Assert.NotNull(text["codeAction"]!["codeActionLiteralSupport"]!["codeActionKind"]!["valueSet"]);
        Assert.True(text["publishDiagnostics"]!["dataSupport"]!.GetValue<bool>());
    }
}
