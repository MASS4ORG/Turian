namespace Gaya.TextEditor.Tests;

/// <summary>Built-in language features work without a separately installed server.</summary>
public sealed class LocalLanguageTests
{
    static TextSnapshot Snapshot(string text) => new(new TextEditorState(text).Document.Buffer, 0);

    /// <summary>Invalid syntax and external entity declarations are diagnosed locally.</summary>
    [Theory]
    [InlineData("json", "{\"name\": }")]
    [InlineData("xml", "<root><child></root>")]
    [InlineData("xml", "<!DOCTYPE x [<!ENTITY e SYSTEM 'file:///secret'>]><x>&e;</x>")]
    public async Task InvalidDocumentsReportADiagnostic(string language, string text)
    {
        var provider = LocalLanguageServices.ForLanguage(language).Diagnostics!;
        var diagnostics = await provider.GetDiagnosticsAsync(Snapshot(text), CancellationToken.None);
        Assert.Single(diagnostics);
        Assert.Equal(DiagnosticSeverity.Error, diagnostics[0].Severity);
        Assert.InRange(diagnostics[0].Start, 0, text.Length);
    }

    /// <summary>Valid JSON and XML have no parse diagnostics.</summary>
    [Theory]
    [InlineData("json", "{\"name\": 1}")]
    [InlineData("json", "// Tasks\n[{\"hide\": \"never\", /* keep */},]")]
    [InlineData("xml", "<root><child /></root>")]
    [InlineData("xml", "<!DOCTYPE plist PUBLIC '-//Apple//DTD PLIST 1.0//EN' 'http://x/p.dtd'><plist />")]
    [InlineData("jsonc", "{\n  // options\n  \"strict\": true,\n}")]
    public async Task ValidDocumentsHaveNoDiagnostics(string language, string text)
    {
        var provider = LocalLanguageServices.ForLanguage(language).Diagnostics!;
        Assert.Empty(await provider.GetDiagnosticsAsync(Snapshot(text), CancellationToken.None));
    }

    /// <summary>Completion offers symbols from the document being edited.</summary>
    [Theory]
    [InlineData("json", "{\"name\": 1, \"na", "name")]
    [InlineData("xml", "<root><child /></root>\n<ch", "child")]
    [InlineData("markdown", "# Hello World\n[link](#hel", "hello-world")]
    public async Task CompletesSymbolsFromTheDocument(string language, string text, string expected)
    {
        var provider = LocalLanguageServices.ForLanguage(language).Completion!;
        var result = await provider.GetCompletionsAsync(Snapshot(text), text.Length, CancellationToken.None);
        Assert.NotNull(result);
        Assert.Contains(result.Items, item => item.Label == expected);
    }

    /// <summary>Hover explains document symbols and Markdown heading links.</summary>
    [Theory]
    [InlineData("json", "{\"name\": 1}", "name")]
    [InlineData("xml", "<root />", "root")]
    [InlineData("markdown", "# Hello World\n[link](#hello-world)", "Hello World")]
    public async Task HoverDescribesDocumentSymbols(string language, string text, string expected)
    {
        var offset = language == "markdown" ? text.IndexOf("hello-world", StringComparison.Ordinal) : 2;
        var hover = await LocalLanguageServices.ForLanguage(language).Hover!
            .GetHoverAsync(Snapshot(text), offset, CancellationToken.None);
        Assert.NotNull(hover);
        Assert.Contains(expected, hover.Text);
    }

    /// <summary>Structural folding respects each provider's closing-line convention.</summary>
    [Theory]
    [InlineData("json", "{\n  \"x\": 1\n}", 1)]
    [InlineData("xml", "<root>\n<child />\n</root>", 2)]
    [InlineData("markdown", "# Title\ntext\n## Child\nmore", 3)]
    public async Task FindsStructuralFolds(string language, string text, int endLine)
    {
        var folds = await LocalLanguageServices.ForLanguage(language).Folding!
            .GetFoldingRangesAsync(Snapshot(text), CancellationToken.None);
        Assert.Contains(folds, fold => fold.StartLine == 0 && fold.EndLine == endLine);
    }

    /// <summary>Cancellation prevents parsing a superseded document.</summary>
    [Fact]
    public async Task CancelledRequestsStopBeforeParsing()
    {
        using var source = new CancellationTokenSource();
        source.Cancel();
        var provider = LocalLanguageServices.ForLanguage("json").Diagnostics!;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await provider.GetDiagnosticsAsync(Snapshot("{}"), source.Token));
    }

    /// <summary>The bundled font is registered once without changing the UI face.</summary>
    [Fact]
    public void RegistersTheFontOnceAndPreservesTheUiFont()
    {
        using var fonts = new FontRegistry();
        var ui = BundledFont(fonts, "Test UI");
        fonts.SetRole(FontRole.Ui, ui);
        CodeFont.Apply(fonts, "");
        var version = fonts.Version;
        CodeFont.Apply(fonts, "");
        Assert.Equal(version, fonts.Version);
        Assert.Same(ui, fonts.ResolveRole(FontRole.Ui));
        Assert.NotNull(fonts.ResolveRole(FontRole.Code));
    }

    /// <summary>Comment and CDATA contents never become XML folding elements.</summary>
    [Fact]
    public async Task XmlFoldingIgnoresTagLikeTextAndQuotedDelimiters()
    {
        const string text = "<root>\n<!-- <fake>\n</fake> -->\n<![CDATA[<other>\n</other>]]>\n"
            + "<child value=\">\">\ntext\n</child>\n</root>";
        var folds = await LocalLanguageServices.ForLanguage("xml").Folding!
            .GetFoldingRangesAsync(Snapshot(text), TestContext.Current.CancellationToken);
        Assert.Equal(new[] { new FoldingRange(5, 7), new FoldingRange(0, 8) }, folds);
    }

    /// <summary>Headings inside fenced code neither complete nor create document sections.</summary>
    [Fact]
    public async Task MarkdownFeaturesIgnoreHeadingsInsideCodeFences()
    {
        const string text = "# Real\n```md\n# Pretend\n```\n[link](#pre";
        var services = LocalLanguageServices.ForLanguage("markdown");
        var snapshot = Snapshot(text);
        var result = await services.Completion!.GetCompletionsAsync(snapshot, text.Length,
            TestContext.Current.CancellationToken);
        Assert.Null(result);
        Assert.Equal(new FoldingRange(0, 4), Assert.Single(await services.Folding!
            .GetFoldingRangesAsync(snapshot, TestContext.Current.CancellationToken)));
    }

    /// <summary>Indented headings support links and folds while four-space code is excluded.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task MarkdownFeaturesRecognizeUpToThreeLeadingSpaces(int indent)
    {
        var text = new string(' ', indent) + "# Real Heading\nbody\n    # Pretend\n"
            + "[link](#real-heading)\n[link](#pretend)\n# Next\nbody";
        var services = LocalLanguageServices.ForLanguage("markdown");
        var snapshot = Snapshot(text);
        var cancellation = TestContext.Current.CancellationToken;
        var target = text.IndexOf("real-heading", StringComparison.Ordinal);
        var completion = await services.Completion!.GetCompletionsAsync(snapshot, target + 4, cancellation);
        Assert.NotNull(completion);
        Assert.Equal(target, completion.ReplaceStart);
        Assert.Contains(completion.Items, static item => item.Label == "real-heading");
        var pretend = text.IndexOf("pretend", StringComparison.Ordinal);
        Assert.Null(await services.Completion.GetCompletionsAsync(snapshot, pretend + 3, cancellation));
        var headingStart = text.IndexOf("Real Heading", StringComparison.Ordinal);
        var heading = await services.Hover!.GetHoverAsync(snapshot, headingStart, cancellation);
        Assert.NotNull(heading);
        Assert.Equal(headingStart, heading.Start);
        Assert.Equal("Real Heading".Length, heading.Length);
        var link = await services.Hover.GetHoverAsync(snapshot, target, cancellation);
        Assert.NotNull(link);
        Assert.Equal(target, link.Start);
        Assert.Equal("real-heading".Length, link.Length);
        Assert.Equal("Heading: Real Heading", link.Text);
        var missing = await services.Hover.GetHoverAsync(snapshot, pretend, cancellation);
        Assert.NotNull(missing);
        Assert.Equal("Heading not found", missing.Text);
        Assert.Null(await services.Hover.GetHoverAsync(snapshot,
            text.IndexOf("Pretend", StringComparison.Ordinal), cancellation));
        var folds = await services.Folding!.GetFoldingRangesAsync(snapshot, cancellation);
        Assert.Equal(new[] { new FoldingRange(0, 4), new FoldingRange(5, 6) }, folds);
    }

    /// <summary>JSON accepts one complete value and reports empty, truncated or multiple root values.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("{\"x\":")]
    [InlineData("{} {}")]
    public async Task JsonRequiresOneCompleteRootValue(string text)
    {
        Assert.Single(await LocalLanguageServices.ForLanguage("json").Diagnostics!
            .GetDiagnosticsAsync(Snapshot(text), TestContext.Current.CancellationToken));
    }

    /// <summary>JSON byte positions map to character offsets after non-ASCII text on later lines.</summary>
    [Fact]
    public async Task JsonDiagnosticPointsToInvalidValueAfterUnicode()
    {
        const string text = "{\n  \"é\": }";
        var diagnostic = Assert.Single(await LocalLanguageServices.ForLanguage("json").Diagnostics!
            .GetDiagnosticsAsync(Snapshot(text), TestContext.Current.CancellationToken));
        Assert.Equal(text.IndexOf('}'), diagnostic.Start);
    }

    /// <summary>XML diagnostics locate errors on the line containing malformed markup.</summary>
    [Fact]
    public async Task XmlDiagnosticPointsIntoTheFailingLine()
    {
        const string text = "<root>\n<é></root>";
        var diagnostic = Assert.Single(await LocalLanguageServices.ForLanguage("xml").Diagnostics!
            .GetDiagnosticsAsync(Snapshot(text), TestContext.Current.CancellationToken));
        Assert.InRange(diagnostic.Start, text.IndexOf('\n') + 1, text.Length);
    }

    /// <summary>Hover ignores positions outside symbols and reports unresolved heading links.</summary>
    [Fact]
    public async Task HoverHandlesMissingTargetsAndPositionsWithoutSymbols()
    {
        const string text = "# Present\n[link](#missing)\n\n";
        var provider = LocalLanguageServices.ForLanguage("markdown").Hover!;
        var snapshot = Snapshot(text);
        var cancellation = TestContext.Current.CancellationToken;
        Assert.Null(await provider.GetHoverAsync(snapshot, -1, cancellation));
        Assert.Null(await provider.GetHoverAsync(snapshot, text.Length, cancellation));
        Assert.Null(await provider.GetHoverAsync(snapshot, text.Length - 1, cancellation));
        var missing = await provider.GetHoverAsync(snapshot, text.IndexOf("missing", StringComparison.Ordinal),
            cancellation);
        Assert.NotNull(missing);
        Assert.Equal("Heading not found", missing.Text);
        var heading = await provider.GetHoverAsync(snapshot, text.IndexOf("Present", StringComparison.Ordinal),
            cancellation);
        Assert.NotNull(heading);
        Assert.Contains("#present", heading.Text);
    }

    /// <summary>Completed XML elements retain folds while a later element is incomplete.</summary>
    [Fact]
    public async Task XmlFoldingKeepsCompletedElementsInIncompleteDocuments()
    {
        const string text = "<root>\n<child>\ntext\n</child>\n<unfinished";
        var folds = await LocalLanguageServices.ForLanguage("xml").Folding!
            .GetFoldingRangesAsync(Snapshot(text), TestContext.Current.CancellationToken);
        Assert.Equal(new FoldingRange(1, 3), Assert.Single(folds));
    }

    /// <summary>Sibling headings close the preceding section and single-line sections do not fold.</summary>
    [Fact]
    public async Task MarkdownFoldingClosesSiblingSections()
    {
        const string text = "# First\nbody\n# Empty\n# Last\nbody";
        var folds = await LocalLanguageServices.ForLanguage("markdown").Folding!
            .GetFoldingRangesAsync(Snapshot(text), TestContext.Current.CancellationToken);
        Assert.Equal(new[] { new FoldingRange(0, 1), new FoldingRange(3, 4) }, folds);
    }

    /// <summary>Whitespace and punctuation do not produce symbol hover results.</summary>
    [Theory]
    [InlineData("json", "{\"name\": 1}", 0)]
    [InlineData("xml", "<root />", 0)]
    [InlineData("markdown", "   ", 1)]
    public async Task HoverIgnoresTextOutsideSymbols(string language, string text, int offset)
    {
        var hover = await LocalLanguageServices.ForLanguage(language).Hover!
            .GetHoverAsync(Snapshot(text), offset, TestContext.Current.CancellationToken);
        Assert.Null(hover);
    }

    /// <summary>Resetting a custom font restores the code role active when the choice was made.</summary>
    [Fact]
    public void ResetRestoresAFontPackActivatedAfterInitialRender()
    {
        using var fonts = new FontRegistry();
        var ui = BundledFont(fonts, "Test UI");
        var pack = BundledFont(fonts, "Test Pack");
        fonts.SetRole(FontRole.Ui, ui);
        CodeFont.Apply(fonts, "");
        fonts.SetRole(FontRole.Code, pack);
        CodeFont.Apply(fonts, "monospace");
        Assert.NotSame(pack, fonts.ResolveRole(FontRole.Code));
        CodeFont.Apply(fonts, "sans-serif");
        CodeFont.Apply(fonts, "  ");
        Assert.Same(pack, fonts.ResolveRole(FontRole.Code));
        Assert.Same(ui, fonts.ResolveRole(FontRole.Ui));
    }

    // Generic family names such as "monospace" resolve on some platforms only; the bundled font exists everywhere.
    static Font BundledFont(FontRegistry fonts, string name)
    {
        using var stream = typeof(CodeFont).Assembly
            .GetManifestResourceStream("Gaya.TextEditor.Fonts.JetBrainsMono-Regular.ttf")
            ?? throw new InvalidOperationException("The bundled code font is missing.");
        fonts.RegisterStream(name, stream);
        return fonts.Resolve(name)!;
    }
}
