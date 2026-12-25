namespace Gaya.TextEditor;

/// <summary>The files of one workspace edit as they will be after it: each change is checked as it is added, so a
/// plan that was sealed can be carried out without a further reason to refuse.</summary>
/// <param name="documents">The open documents, whose text and versions the edits are checked against.</param>
sealed class EditPlan(OpenTextDocuments documents)
{
    readonly Dictionary<string, FilePlan> byPath = new(StringComparer.FromComparison(SourcePaths.Comparison));
    readonly List<FilePlan> files = [];

    /// <summary>The files the edit touches, in the order it first names them.</summary>
    public IReadOnlyList<FilePlan> Files => files;

    /// <summary>Checks a change and adds it to the plan.</summary>
    /// <returns>Why the change cannot be made, or null when it was added.</returns>
    public string? Add(WorkspaceChange change)
    {
        if (change is UnsupportedChange unsupported)
        {
            return $"{unsupported.Description} is not supported";
        }

        string path;
        try
        {
            path = Path.GetFullPath(change.Path);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return $"'{change.Path}' is not a usable file path";
        }

        return change switch
        {
            CreateFileChange create => Create(create, path),
            FileEditsChange edits => Edit(edits, path),
            _ => $"{change.GetType().Name} is not supported",
        };
    }

    /// <summary>Builds the new content of every file that is not open; call it once, after the last change.</summary>
    /// <returns>Why the content cannot be written, or null.</returns>
    public string? Seal()
    {
        foreach (var file in files.Where(static file => file.Open is null))
        {
            if (file.Build() is { } reason)
            {
                return reason;
            }
        }

        return null;
    }

    /// <summary>Whether a file to write changed on disk since it was read, or one to create appeared.</summary>
    /// <returns>A description of the first such file, or null when none did.</returns>
    public string? ChangedSinceRead(IEnumerable<FilePlan> writes)
    {
        foreach (var file in writes)
        {
            try
            {
                var stale = file.Created
                    ? File.Exists(file.Path)
                    : !File.ReadAllBytes(file.Path).AsSpan().SequenceEqual(file.OriginalBytes);
                if (stale)
                {
                    return $"{Path.GetFileName(file.Path)} changed on disk while the edit was prepared";
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return $"{Path.GetFileName(file.Path)} could not be checked: {error.Message}";
            }
        }

        return null;
    }

    string? Create(CreateFileChange create, string path)
    {
        var name = Path.GetFileName(path);
        if (byPath.ContainsKey(path))
        {
            return $"{name} is part of the edit already";
        }

        if (documents.FindByPath(path) is not null || File.Exists(path) || Directory.Exists(path))
        {
            return create.IgnoreIfExists ? null
                : create.Overwrite ? $"Overwriting {name} is not supported"
                : $"{name} exists already";
        }

        var file = new FilePlan(path) { Created = true, Text = string.Empty };
        byPath[path] = file;
        files.Add(file);
        return null;
    }

    string? Edit(FileEditsChange change, string path)
    {
        var name = Path.GetFileName(path);
        if (!byPath.TryGetValue(path, out var file))
        {
            var loaded = Load(path, change.Version);
            if (loaded.Error is not null)
            {
                return loaded.Error;
            }

            file = loaded.File!;
            byPath[path] = file;
            files.Add(file);
        }
        else if (file.Edited)
        {
            return $"The edit changes {name} more than once";
        }

        file.Edited = true;
        return file.Convert(change.Edits);
    }

    (FilePlan? File, string? Error) Load(string path, int? version)
    {
        var name = Path.GetFileName(path);
        if (documents.FindByPath(path) is { } open)
        {
            if (open.IsReadOnly)
            {
                return (null, $"{name} is read-only");
            }

            var current = open.State.Document.Version;
            return version is { } expected && expected != current
                ? (null, $"{name} changed after the edit was computed (version {expected}, now {current})")
                : (new FilePlan(path) { Open = open }, null);
        }

        try
        {
            var bytes = File.ReadAllBytes(path);
            var content = TextFile.Decode(bytes);
            return content.ReadOnlyReason is { } unreadable
                ? (null, $"{name} cannot be edited: {unreadable}")
                : (new FilePlan(path)
                {
                    OriginalBytes = bytes,
                    Text = TextBufferText.NormalizeLineBreaks(content.Text),
                    Encoding = content.Encoding,
                    HasBom = content.HasBom,
                    LineBreak = TextBufferText.DetectLineBreak(content.Text),
                }, null);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return (null, $"{name} could not be read: {error.Message}");
        }
    }

    /// <summary>One file of the edit: where its text is, the edits to it and, once sealed, its new bytes.</summary>
    internal sealed class FilePlan(string path)
    {
        readonly StringBuilder raw = new();

        public string Path { get; } = path;

        public TextWorkspaceDocument? Open { get; init; }

        public bool Created { get; init; }

        public bool Edited { get; set; }

        public string Text { get; init; } = string.Empty;

        public byte[]? OriginalBytes { get; init; }

        public Encoding Encoding { get; init; } = new UTF8Encoding(false);

        public bool HasBom { get; init; }

        public string LineBreak { get; init; } = "\n";

        public List<TextEdit> Edits { get; } = [];

        public byte[]? NewBytes { get; private set; }

        /// <summary>Whether carrying out the plan changes this file.</summary>
        public bool Changes => Open is not null
            ? Edits.Count > 0
            : Created || (NewBytes is not null && !NewBytes.AsSpan().SequenceEqual(OriginalBytes));

        /// <summary>Turns the ranges into sorted offsets of the file's text.</summary>
        /// <returns>Why they do not fit the text, or null.</returns>
        public string? Convert(IReadOnlyList<RangeEdit> ranges)
        {
            var buffer = Open?.State.Document.Buffer ?? new StringTextBuffer(Text);
            var converted = new List<TextEdit>(ranges.Count);
            foreach (var range in ranges)
            {
                if (!TryOffset(buffer, range.StartLine, range.StartCharacter, out var start)
                    || !TryOffset(buffer, range.EndLine, range.EndCharacter, out var end))
                {
                    return $"An edit of {System.IO.Path.GetFileName(Path)} lies outside its text";
                }

                if (end < start)
                {
                    return $"An edit of {System.IO.Path.GetFileName(Path)} has its end before its start";
                }

                var text = range.NewText ?? string.Empty;
                raw.Append(text);
                if (end > start || text.Length > 0)
                {
                    converted.Add(new TextEdit(start, end - start, TextBufferText.NormalizeLineBreaks(text)));
                }
            }

            converted = [.. converted.OrderBy(static edit => edit.Start).ThenBy(static edit => edit.Length)];
            for (var i = 1; i < converted.Count; i++)
            {
                if (converted[i].Start < converted[i - 1].End)
                {
                    return $"The edits of {System.IO.Path.GetFileName(Path)} overlap";
                }
            }

            Edits.AddRange(converted);
            return null;
        }

        /// <summary>Applies the edits to the text of a file that is not open and encodes the result.</summary>
        /// <returns>Why the text cannot be written the way the file was read, or null.</returns>
        public string? Build()
        {
            var lineBreak = Created ? TextBufferText.DetectLineBreak(raw.ToString()) : LineBreak;
            if (Edits.Count == 0)
            {
                NewBytes = OriginalBytes ?? [];
                return null;
            }

            var result = new StringBuilder(Text.Length);
            var position = 0;
            foreach (var edit in Edits)
            {
                result.Append(Text, position, edit.Start - position).Append(edit.Text);
                position = edit.End;
            }

            result.Append(Text, position, Text.Length - position);
            var text = lineBreak == "\n" ? result.ToString() : result.Replace("\n", lineBreak).ToString();
            try
            {
                NewBytes = TextFile.Encode(text, Encoding, HasBom);
                return null;
            }
            catch (EncoderFallbackException)
            {
                return $"{System.IO.Path.GetFileName(Path)} cannot hold the new text in its encoding";
            }
        }

        // A character past the end of its line means the end of the line; a line past the text is outside it.
        static bool TryOffset(ITextBuffer buffer, int line, int character, out int offset)
        {
            offset = 0;
            if (line < 0 || line >= buffer.LineCount || character < 0)
            {
                return false;
            }

            offset = buffer.LineStart(line) + Math.Min(character, buffer.LineLength(line));
            return true;
        }
    }
}
