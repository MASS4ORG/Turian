namespace Gaya.TextEditor.Protocol.Tests;

public sealed class LspShapesTests
{
    static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement;

    const string RangeJson = """{"start":{"line":1,"character":2},"end":{"line":1,"character":6}}""";

    [Fact]
    public void ACompletionAnswerMayBeABareArray()
    {
        var list = LspShapes.CompletionList(Json("""[{"label":"Foo","kind":2},{"label":"Bar"}]"""));
        Assert.False(list.IsIncomplete);
        Assert.Equal(["Foo", "Bar"], list.Items.Select(static item => item.Label));
        Assert.Equal(CompletionItemKind.Method, list.Items[0].Kind);
    }

    [Fact]
    public void ACompletionAnswerMayBeAListWithDefaults()
    {
        var list = LspShapes.CompletionList(Json($$$"""
            {"isIncomplete":true,"itemDefaults":{"editRange":{{{RangeJson}}},"commitCharacters":["."]},"items":[{"label":"Foo","textEditText":"Foo()"}]}
            """));
        Assert.True(list.IsIncomplete);
        var edit = LspShapes.EditOf(list.Items[0], list.ItemDefaults)!;
        Assert.Equal("Foo()", edit.NewText);
        Assert.Equal(6, edit.Replace.End.Character);
        Assert.Equal(["."], list.ItemDefaults!.CommitCharacters);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("3")]
    [InlineData("\"x\"")]
    public void ACompletionAnswerOfAnotherShapeIsAnEmptyList(string json)
    {
        Assert.Empty(LspShapes.CompletionList(Json(json)).Items);
    }

    [Fact]
    public void ACompletionItemEditIsAPlainOrAnInsertReplaceEdit()
    {
        var plain = new CompletionItem("a", TextEdit: Json($$$"""{"range":{{{RangeJson}}},"newText":"abc"}"""));
        var plainEdit = LspShapes.EditOf(plain, null)!;
        Assert.Equal("abc", plainEdit.NewText);
        Assert.Equal(plainEdit.Insert, plainEdit.Replace);

        var both = new CompletionItem("b", TextEdit: Json($$$"""{"newText":"bcd","insert":{{{RangeJson}}},"replace":{"start":{"line":1,"character":2},"end":{"line":1,"character":9} } }"""));
        var bothEdit = LspShapes.EditOf(both, null)!;
        Assert.Equal(6, bothEdit.Insert.End.Character);
        Assert.Equal(9, bothEdit.Replace.End.Character);

        Assert.Null(LspShapes.EditOf(new CompletionItem("c"), null));
        Assert.Null(LspShapes.EditOf(new CompletionItem("d", TextEdit: Json("""{"newText":"x"}""")), null));
        var insertReplaceDefault = new CompletionItemDefaults(EditRange: Json($$$"""{"insert":{{{RangeJson}}},"replace":{{{RangeJson}}}}"""));
        Assert.Equal("e", LspShapes.EditOf(new CompletionItem("e"), insertReplaceDefault)!.NewText);
    }

    [Fact]
    public void ACompletionItemSurvivesARoundTripWithItsRawFields()
    {
        var json = """{"label":"x","documentation":{"kind":"markdown","value":"**d**"},"data":{"id":7},"textEdit":{"range":{"start":{"line":0,"character":0},"end":{"line":0,"character":1}},"newText":"y"}}""";
        var item = JsonSerializer.Deserialize(json, LspJsonContext.Default.CompletionItem)!;
        Assert.Equal("**d**", LspShapes.MarkupText(item.Documentation));
        var again = JsonSerializer.Serialize(item, LspJsonContext.Default.CompletionItem);
        Assert.Equal(7, Json(again).GetProperty("data").GetProperty("id").GetInt32());
        Assert.Equal("y", Json(again).GetProperty("textEdit").GetProperty("newText").GetString());
    }

    [Theory]
    [InlineData("\"plain\"", "plain")]
    [InlineData("""{"kind":"markdown","value":"# Title"}""", "# Title")]
    [InlineData("""{"language":"csharp","value":"int x;"}""", "int x;")]
    [InlineData("""["one",{"language":"cs","value":"two"},{"kind":"plaintext","value":"three"}]""", "one\n\ntwo\n\nthree")]
    [InlineData("null", "")]
    [InlineData("5", "")]
    [InlineData("{}", "")]
    public void HoverContentsTakeEveryShape(string contents, string expected)
    {
        var hover = JsonSerializer.Deserialize($$$"""{"contents":{{{contents}}},"range":{{{RangeJson}}}}""", LspJsonContext.Default.Hover)!;
        Assert.Equal(expected, LspShapes.MarkupText(hover.Contents));
        Assert.Equal(1, hover.Range!.Start.Line);
    }

    [Fact]
    public void MarkupTextOfNothingIsEmpty()
    {
        Assert.Equal(string.Empty, LspShapes.MarkupText(null));
    }

    [Fact]
    public void ADefinitionAnswerMayBeOneLocationSeveralOrLinks()
    {
        var one = LspShapes.Locations(Json($$$"""{"uri":"file:///a.cs","range":{{{RangeJson}}}}"""));
        Assert.Equal("file:///a.cs", Assert.Single(one).Uri);

        var several = LspShapes.Locations(Json($$$"""[{"uri":"file:///a.cs","range":{{{RangeJson}}}},{"uri":"file:///b.cs","range":{{{RangeJson}}}}]"""));
        Assert.Equal(["file:///a.cs", "file:///b.cs"], several.Select(static location => location.Uri));

        var links = $$$"""[{"originSelectionRange":{{{RangeJson}}},"targetUri":"file:///c.cs","targetRange":{"start":{"line":0,"character":0},"end":{"line":9,"character":0}},"targetSelectionRange":{{{RangeJson}}}}]""";
        var asLocation = Assert.Single(LspShapes.Locations(Json(links)));
        Assert.Equal("file:///c.cs", asLocation.Uri);
        Assert.Equal(1, asLocation.Range.Start.Line);
        var asLink = Assert.Single(LspShapes.LocationLinks(Json(links)));
        Assert.Equal(9, asLink.TargetRange.End.Line);
        Assert.NotNull(asLink.OriginSelectionRange);

        var promoted = Assert.Single(LspShapes.LocationLinks(Json($$$"""{"uri":"file:///d.cs","range":{{{RangeJson}}}}""")));
        Assert.Equal(promoted.TargetRange, promoted.TargetSelectionRange);

        Assert.Empty(LspShapes.Locations(Json("null")));
        Assert.Empty(LspShapes.LocationLinks(Json("[1,\"x\"]")));
        Assert.Empty(LspShapes.Locations(Json("""[{"targetUri":"file:///e.cs"}]""")));
    }

    [Fact]
    public void DocumentSymbolsMayBeHierarchicalOrFlat()
    {
        var tree = LspShapes.DocumentSymbols(Json($$$"""
            [{"name":"C","kind":5,"range":{{{RangeJson}}},"selectionRange":{{{RangeJson}}},"children":[{"name":"M","kind":6,"range":{{{RangeJson}}},"selectionRange":{{{RangeJson}}}}]}]
            """));
        var root = Assert.Single(tree);
        Assert.Equal(SymbolKind.Class, root.Kind);
        Assert.Equal("M", Assert.Single(root.Children!).Name);

        var flat = LspShapes.DocumentSymbols(Json($$$"""[{"name":"F","kind":12,"containerName":"C","location":{"uri":"file:///a.cs","range":{{{RangeJson}}}}}]"""));
        var symbol = Assert.Single(flat);
        Assert.Equal("C", symbol.Detail);
        Assert.Equal(symbol.Range, symbol.SelectionRange);
        Assert.Empty(LspShapes.DocumentSymbols(Json("null")));
    }

    [Fact]
    public void WorkspaceSymbolsWithoutARangeGetAnEmptyOne()
    {
        var symbols = LspShapes.WorkspaceSymbols(Json($$$"""
            [{"name":"A","kind":5,"location":{"uri":"file:///a.cs"}},{"name":"B","kind":6,"containerName":"A","location":{"uri":"file:///b.cs","range":{{{RangeJson}}}}},{"name":"C","kind":6,"location":{}}]
            """));
        Assert.Equal(2, symbols.Count);
        Assert.Equal(0, symbols[0].Location.Range.End.Line);
        Assert.Equal("A", symbols[1].ContainerName);
        Assert.Equal(6, symbols[1].Location.Range.End.Character);
    }

    [Fact]
    public void ACodeActionAnswerMayMixCommandsAndActions()
    {
        var actions = LspShapes.CodeActions(Json($$$"""
            [{"title":"Run","command":"app.run","arguments":[1]},
             {"title":"Fix it","kind":"quickfix","isPreferred":true,"edit":{"changes":{"file:///a.cs":[{"range":{{{RangeJson}}},"newText":"x"}]}},"command":{"title":"After","command":"app.after"}}]
            """));
        Assert.Equal(2, actions.Count);
        Assert.Equal("app.run", actions[0].Command!.Command);
        Assert.Null(actions[0].Edit);
        Assert.Equal("quickfix", actions[1].Kind);
        Assert.Equal("app.after", actions[1].Command!.Command);
        Assert.Single(actions[1].Edit!.Ordered());
        Assert.Empty(LspShapes.CodeActions(Json("null")));
    }

    [Fact]
    public void APrepareRenameAnswerMayBeARangeARangeWithPlaceholderOrTheDefault()
    {
        Assert.Equal(6, LspShapes.PrepareRename(Json(RangeJson))!.Range.End.Character);
        var placeholder = LspShapes.PrepareRename(Json($$$"""{"range":{{{RangeJson}}},"placeholder":"name"}"""))!;
        Assert.Equal("name", placeholder.Placeholder);
        Assert.Null(LspShapes.PrepareRename(Json("""{"defaultBehavior":true}""")));
        Assert.Null(LspShapes.PrepareRename(Json("null")));
    }

    [Fact]
    public void InlayHintLabelsAndSignatureParameterLabelsTakeBothShapes()
    {
        var whole = JsonSerializer.Deserialize("""{"position":{"line":0,"character":3},"label":": int","kind":1,"paddingLeft":true}""", LspJsonContext.Default.InlayHint)!;
        var parts = JsonSerializer.Deserialize("""{"position":{"line":0,"character":3},"label":[{"value":"a"},{"value":"b"}]}""", LspJsonContext.Default.InlayHint)!;
        var odd = JsonSerializer.Deserialize("""{"position":{"line":0,"character":3},"label":5}""", LspJsonContext.Default.InlayHint)!;
        Assert.Equal(": int", LspShapes.LabelText(whole));
        Assert.Equal("ab", LspShapes.LabelText(parts));
        Assert.Equal(string.Empty, LspShapes.LabelText(odd));
        Assert.Equal(InlayHintKind.Type, whole.Kind);

        var signature = JsonSerializer.Deserialize("""{"signatures":[{"label":"Add(int a, int b)","parameters":[{"label":"int a"},{"label":[11,16]},{"label":[3,99]},{"label":7}]}],"activeSignature":0,"activeParameter":1}""", LspJsonContext.Default.SignatureHelp)!;
        var info = signature.Signatures[0];
        Assert.Equal(["int a", "int b", "(int a, int b)", string.Empty], info.Parameters!.Select(parameter => LspShapes.ParameterLabel(info, parameter)));
    }
}
