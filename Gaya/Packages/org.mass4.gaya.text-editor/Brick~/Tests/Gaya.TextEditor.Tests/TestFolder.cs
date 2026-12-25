namespace Gaya.TextEditor.Tests;

/// <summary>A temporary folder of text files with the documents opened from them, all removed on disposal.</summary>
public sealed class TestFolder : IDisposable
{
    readonly List<TextWorkspaceDocument> opened = [];

    public string Root { get; } = Directory.CreateTempSubdirectory("gaya-text-").FullName;

    public FakeHistory History { get; } = new();

    public TextEditorPreferences Preferences { get; } = new();

    public string PathOf(string name) => Path.Combine(Root, name);

    public string Write(string name, string text)
    {
        File.WriteAllText(PathOf(name), text, new UTF8Encoding(false));
        return PathOf(name);
    }

    public string Write(string name, byte[] bytes)
    {
        File.WriteAllBytes(PathOf(name), bytes);
        return PathOf(name);
    }

    public TextWorkspaceDocument Open(string name, bool readOnly = false, string? id = null,
        OpenTextDocuments? registry = null)
    {
        var context = new DocumentOpenContext(PathOf(name), id ?? name, readOnly, History);
        var document = new TextWorkspaceDocument(context, Preferences, registry)
        {
            ExternalCheckInterval = TimeSpan.Zero,
        };
        opened.Add(document);
        return document;
    }

    public void Dispose()
    {
        foreach (var document in opened)
        {
            document.Dispose();
        }

        Directory.Delete(Root, recursive: true);
    }

    /// <summary>Types at the end of the text, as the user does after pressing Ctrl+End.</summary>
    public static void TypeAtEnd(TextWorkspaceDocument document, string text)
    {
        document.State.Execute("cursorBottom");
        document.State.Type(text);
    }
}
