namespace Gaya.TextEditor.Lsp;

/// <summary>Turns the protocol's workspace edits into the editor's, and the editor's answers back.</summary>
static class WorkspaceEditMapper
{
    /// <summary>The changes of a workspace edit in order. A change the editor cannot make (renaming or deleting a file,
    /// a document that is not a local file) stays in the list as an unsupported one, which fails the edit.</summary>
    public static WorkspaceEditRequest ToRequest(WorkspaceEdit edit, string label)
    {
        var changes = new List<WorkspaceChange>();
        foreach (var change in edit.Ordered())
        {
            changes.Add(change switch
            {
                TextDocumentEdit text => Edits(text),
                CreateFile create => FileUris.ToPath(create.Uri) is { } path
                    ? new CreateFileChange(
                        path, Flag(create.Options, "overwrite"), Flag(create.Options, "ignoreIfExists"))
                    : new UnsupportedChange(create.Uri, "Creating a file that is not local"),
                RenameFile rename => new UnsupportedChange(rename.OldUri, "Renaming a file"),
                DeleteFile delete => new UnsupportedChange(delete.Uri, "Deleting a file"),
                _ => new UnsupportedChange(string.Empty, "An unknown change"),
            });
        }

        return new WorkspaceEditRequest(changes, label);
    }

    /// <summary>Applies a server's <c>workspace/applyEdit</c> request and says what became of it.</summary>
    public static async Task<ApplyWorkspaceEditResult> AnswerAsync(
        IWorkspaceEditApplier applier, ApplyWorkspaceEditParams request, CancellationToken cancellation)
    {
        var result = await applier.ApplyAsync(ToRequest(request.Edit, request.Label ?? "Edit"), cancellation)
            .ConfigureAwait(false);
        return new ApplyWorkspaceEditResult(result.Applied, result.FailureReason, result.FailedChange);
    }

    static WorkspaceChange Edits(TextDocumentEdit text)
    {
        if (FileUris.ToPath(text.TextDocument.Uri) is not { } path)
        {
            return new UnsupportedChange(text.TextDocument.Uri, "Editing a document that is not a local file");
        }

        return new FileEditsChange(path, text.TextDocument.Version, [.. text.Edits.Select(static edit => new RangeEdit(
            edit.Range.Start.Line, edit.Range.Start.Character, edit.Range.End.Line, edit.Range.End.Character,
            edit.NewText))]);
    }

    static bool Flag(JsonElement? options, string name) =>
        options is { ValueKind: JsonValueKind.Object } found && found.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.True;
}
