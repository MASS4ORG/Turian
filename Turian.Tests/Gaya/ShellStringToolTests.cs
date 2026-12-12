namespace Turian.Tests;

/// <summary>The shell string scanner and export tool read every declaration form and write a stable, lossless template.</summary>
public sealed class ShellStringToolTests
{
    static ShellScan Scan(string code) => ShellStringScanner.ScanText(code, "Sample.cs");

    static string[] Texts(ShellScan scan) => [.. scan.Sources.Select(static source => source.Text)];

    /// <summary>A literal first argument is read with its escapes decoded, for regular and verbatim strings alike.</summary>
    [Fact]
    public void LiteralsAreDecoded()
    {
        var scan = Scan("""
                        class C
                        {
                            void M()
                            {
                                T("Say \"hi\"\tnow");
                                T(@"C:\Temp");
                                Localized("Open…");
                                var x = L("File: Save");
                            }
                        }
                        """);

        Assert.Equal(["Say \"hi\"\tnow", @"C:\Temp", "Open…", "File: Save"], Texts(scan));
        Assert.Equal([ShellStringKind.Translate, ShellStringKind.Translate, ShellStringKind.Localized, ShellStringKind.Marker],
            scan.Sources.Select(static source => source.Kind));
        Assert.Equal([5, 6, 7, 8], scan.Sources.Select(static source => source.Line));
        Assert.Empty(scan.Unextractable);
    }

    /// <summary>A text built at run time cannot be extracted, so it is reported instead of skipped.</summary>
    [Fact]
    public void BuiltTextsAreUnextractable()
    {
        var scan = Scan("""
                        class C
                        {
                            void M(int count, string other)
                            {
                                T($"Count {count}");
                                T("a" + "b");
                                L(string.Format("{0}", count));
                                T(other.Trim());
                            }
                        }
                        """);

        Assert.Empty(scan.Sources);
        Assert.Equal(["interpolated string", "concatenated string", "string.Format", "not a literal"],
            scan.Unextractable.Select(static site => site.Reason));
        Assert.Equal([5, 6, 7, 8], scan.Unextractable.Select(static site => site.Line));
    }

    /// <summary>A helper that passes its own parameter to <c>T</c> is not a declaration: its callers declare the string.</summary>
    [Fact]
    public void ForwardingAParameterIsNotReported()
    {
        var scan = Scan("""
                        class C
                        {
                            string Hint(string text) => T(text);
                            void M(string label) { var local = (string value) => T(value); T(label); }
                            void N(string label) { var other = "x"; T(other); }
                        }
                        """);

        Assert.Equal(["not a literal"], scan.Unextractable.Select(static site => site.Reason));
        Assert.Equal([5], scan.Unextractable.Select(static site => site.Line));
    }

    /// <summary>The attributes of <see cref="ShellStringScanner.Attributes"/> declare text: paths split per segment, descriptions joined.</summary>
    [Fact]
    public void ListedAttributesDeclareText()
    {
        var scan = Scan("""
                        [EditorSetting("Editor/Appearance", Description = "Shown " + "in the panel")]
                        class A;
                        [CreateAssetMenu("Assets/Input Actions")]
                        class B;
                        [ComponentContextMenu("Light/Point")]
                        [Obsolete("not shell text")]
                        class D;
                        enum E { [EnumLabel("Not run")] NotRun }
                        [EditorSetting(Path)]
                        class F;
                        """);

        Assert.Equal(["Editor", "Appearance", "Shown in the panel", "Assets", "Input Actions", "Light", "Point", "Not run"],
            Texts(scan));
        Assert.All(scan.Sources, static source => Assert.Equal(ShellStringKind.Attribute, source.Kind));
        Assert.Equal(["[EditorSetting(path: …)]"], scan.Unextractable.Select(static site => site.Call));
    }

    /// <summary>The repository declares every listed attribute's text as a literal, so the scan has nothing to guess.</summary>
    [Fact]
    public void ListedAttributesAreOnlyLiterals()
    {
        var scan = StudioLocalizationTests.ScanOrNull();
        Assert.SkipWhen(scan is null, "Test binaries are outside the repository.");

        Assert.DoesNotContain(scan.Unextractable, static site => site.Call.StartsWith('['));
        Assert.Equal(ShellStringScanner.Attributes.Select(static attribute => attribute.Attribute).Distinct().Order(),
            ["ComponentContextMenu", "CreateAssetMenu", "EditorSetting", "EnumLabel"]);
    }

    /// <summary>The form library's label for a member named in camel case, which the export lists for each shell form.</summary>
    [Fact]
    public void FormLabelsHumanizeMemberNames()
    {
        var labels = FormBuilder.EditableMetadata(typeof(Camera)).Select(static metadata => metadata.Label).Order().ToArray();

        Assert.Equal(["Field Of View", "Max Resolution", "Near Plane"], labels);
    }

    /// <summary>The gaps list a translated settings label as a source and an untranslated form label as unsupported.</summary>
    [Fact]
    public void FormLabelGapsSeparateTranslatedFromUnsupported()
    {
        var gaps = StudioLocalizationTests.GapLabels();

        Assert.Contains(gaps, static gap => gap is { Label: "Cell Size", Translated: true });
        Assert.Contains(gaps, static gap => gap is { Label: "Allow Unsafe Code", Translated: false });
        Assert.DoesNotContain(gaps, static gap => gap.Label.Contains("  ", StringComparison.Ordinal));
    }

    /// <summary>The export keeps what a table has, adds what it lacks as untranslated, drops what no code declares, and sorts by key.</summary>
    [Fact]
    public void ExportMergesIntoTheExistingTable()
    {
        var existing = new StringTable("pt-BR");
        existing.Add(new StringTableEntry { Key = "Save", Source = "Save", Translation = "Salvar", Note = "Button", State = "reviewed" });
        existing.Add(new StringTableEntry { Key = "Old", Source = "Old", Translation = "Antigo" });
        existing.Add(new StringTableEntry
        {
            Key = "Cell Size",
            Source = "Cell Size",
            Translation = null,
            State = ShellStringExport.Unsupported,
        });

        var table = ShellStringExport.Build("pt-BR", ["Zeta", "Save", "Alpha"],
        [
            new GapLabel("Cell Size", "Grid.CellSize", Translated: true),
            new GapLabel("Field Of View", "Camera.FieldOfView", Translated: false),
            new GapLabel("Save", "Doc.Save", Translated: false),
        ], existing);

        Assert.Equal(["Alpha", "Cell Size", "Field Of View", "Save", "Zeta"], table.Entries.Select(static entry => entry.Key));
        var byKey = table.Entries.ToDictionary(static entry => entry.Key);
        Assert.Equal(("Salvar", "Button", "reviewed"), (byKey["Save"].Translation, byKey["Save"].Note, byKey["Save"].State));
        Assert.Null(byKey["Alpha"].Translation);
        Assert.Equal("new", byKey["Alpha"].State);
        Assert.Null(byKey["Cell Size"].Translation);
        Assert.Equal("new", byKey["Cell Size"].State);
        Assert.Equal((ShellStringExport.Unsupported, FormLabelGaps.Note, null),
            (byKey["Field Of View"].State, byKey["Field Of View"].Note, byKey["Field Of View"].Translation));
    }

    /// <summary>The written template loads back to the same entries, one per line, with <c>state</c> only when it is not the default.</summary>
    [Fact]
    public void ExportedJsonRoundTrips()
    {
        var table = new StringTable("es");
        table.Add(new StringTableEntry { Key = "A \"q\" …", Source = "A \"q\" …", Translation = "Una «q» …", Note = "n" });
        table.Add(new StringTableEntry { Key = "B", Source = "B", State = ShellStringExport.Unsupported });

        var json = ShellStringExport.ToJson(table);
        var loaded = StringTableJson.Load(json);

        Assert.Equal(table.Entries, loaded.Entries);
        Assert.Equal("es", loaded.Locale);
        Assert.Contains("…", json);
        Assert.Equal(1, json.Split('\n').Count(static line => line.Contains("\"state\"", StringComparison.Ordinal)));
        Assert.Contains("\"formatVersion\": 1", json);
    }

    /// <summary>The English template keeps source keys and notes, without translation fields.</summary>
    [Fact]
    public void SourceTemplateOmitsTranslations()
    {
        var context = new StringTable("pt-BR");
        context.Add(new StringTableEntry { Key = "Save", Source = "Save", Translation = "Salvar", Note = "Button." });
        var table = ShellStringExport.BuildTemplate(["Save"],
            [new GapLabel("Field Of View", "Camera.FieldOfView", Translated: false)], [context]);

        using var document = JsonDocument.Parse(ShellStringExport.ToTemplateJson(table));
        var root = document.RootElement;
        Assert.Equal(1, root.GetProperty("formatVersion").GetInt32());
        Assert.Equal("en", root.GetProperty("locale").GetString());
        var entries = root.GetProperty("entries").EnumerateArray().ToArray();
        Assert.Equal(["Field Of View", "Save"], entries.Select(static entry => entry.GetProperty("key").GetString()));
        Assert.All(entries, static entry => Assert.False(entry.TryGetProperty("translation", out _)));
        Assert.Equal(FormLabelGaps.Note, entries[0].GetProperty("note").GetString());
        Assert.Equal("Button.", entries[1].GetProperty("note").GetString());
    }

    /// <summary>The tool writes only where it is told: a template to the given file, the embedded table only with its flag.</summary>
    [Fact]
    public void ToolLeavesTheEmbeddedTableAloneWithoutTheFlag()
    {
        var root = StudioLocalizationTests.RepositoryRoot();
        Assert.SkipWhen(root is null, "Test binaries are outside the repository.");
        var embedded = ShellStringExport.TablePath(root, "pt-BR");
        var before = File.ReadAllText(embedded);
        var output = Path.Combine(Path.GetTempPath(), $"turian-shellstrings-{Guid.NewGuid():N}.l10n.json");
        var templateOutput = Path.Combine(Path.GetTempPath(), $"turian-shellstrings-{Guid.NewGuid():N}.l10n.json");
        try
        {
            using var report = new StringWriter();

            Assert.Equal(0, ShellStringsTool.Run(["pt-BR", output], report));
            Assert.Equal(0, ShellStringsTool.Run(["--template", templateOutput], report));
            Assert.Equal(2, ShellStringsTool.Run([], report));

            Assert.Equal(before, File.ReadAllText(embedded));
            using var template = JsonDocument.Parse(File.ReadAllText(templateOutput));
            Assert.Equal("en", template.RootElement.GetProperty("locale").GetString());
            Assert.All(template.RootElement.GetProperty("entries").EnumerateArray(),
                static entry => Assert.False(entry.TryGetProperty("translation", out _)));
            Assert.Equal("Marks the build profile in use; also the checkbox of an active object.",
                template.RootElement.GetProperty("entries").EnumerateArray()
                    .Single(static entry => entry.GetProperty("key").GetString() == "Active")
                    .GetProperty("note").GetString());
            Assert.Contains("pt-BR:", report.ToString());
        }
        finally
        {
            File.Delete(output);
            File.Delete(templateOutput);
        }
    }

    /// <summary>The generated pt-BR table carries the embedded entries unchanged; checked only with the flag.</summary>
    [Fact]
    public void GeneratedTableMatchesTheEmbeddedEntries()
    {
        Assert.SkipWhen(!StudioStringTableParityTests.RequireCompleteTranslations,
            $"Set {StudioStringTableParityTests.RequireCompleteTranslationsVariable}=1 to require table parity.");
        var root = StudioLocalizationTests.RepositoryRoot();
        Assert.SkipWhen(root is null, "Test binaries are outside the repository.");
        var embedded = ShellStringExport.TablePath(root, "pt-BR");
        var output = Path.Combine(Path.GetTempPath(), $"turian-shellstrings-{Guid.NewGuid():N}.l10n.json");
        try
        {
            using var report = new StringWriter();
            Assert.Equal(0, ShellStringsTool.Run(["pt-BR", output], report));
            Assert.Equal(StringTableJson.Load(File.ReadAllText(embedded)).Entries,
                StringTableJson.Load(File.ReadAllText(output)).Entries);
        }
        finally
        {
            File.Delete(output);
        }
    }

    sealed class Camera
    {
        public float FieldOfView { get; set; }

        public int MaxResolution { get; set; }

        public float NearPlane { get; set; }
    }
}
