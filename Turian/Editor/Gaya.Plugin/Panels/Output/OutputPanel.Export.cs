using System.Text;
using System.Text.Json;

namespace Gaya.Plugin.Turian;

sealed partial class OutputPanel
{
    void ExportText()
    {
        var droppedSnapshot = dropped;
        Export("txt", "Studio Output.txt", logRows => string.Join(Environment.NewLine,
            [$"Dropped log events: {droppedSnapshot}", .. logRows.Select(row =>
                $"{row.Line.Timestamp:O} [{row.Line.Level}] {row.Line.Category}: {row.Line.Text}")]));
    }

    void ExportStructured()
    {
        var droppedSnapshot = dropped;
        Export("json", "Studio Output.json", logRows => JsonSerializer.Serialize(new
        {
            DroppedLogEvents = droppedSnapshot,
            Entries = logRows.Select(row => new
            {
                row.Line.Timestamp,
                Level = row.Line.Level.ToString(),
                row.Line.Category,
                row.Line.IsInternal,
                row.Line.EventId,
                row.Line.SourceFile,
                row.Line.SourceLine,
                Properties = row.Line.Properties.Select(property => new { property.Name, property.Value }),
                row.Line.ExceptionType,
                row.Line.ExceptionMessage,
                ExceptionFrames = row.Line.ExceptionFrames.Select(frame => new
                {
                    frame.Method,
                    frame.File,
                    frame.Line,
                    frame.Column,
                }),
                row.Line.Text,
                row.Count,
            }),
        }, new JsonSerializerOptions { WriteIndented = true }));
    }

    void Export(string extension, string suggestedName, Func<IReadOnlyList<LogRow>, string> serialize)
    {
        if (fileDialogs is null)
        {
            log.LogWarning("Output export is unavailable because the save dialog is not registered");
            return;
        }

        var selected = selection.Count > 0 ? rows.Where(selection.Contains).ToArray() : [];
        var snapshot = selected.Length > 0 ? selected : [.. rows];
        fileDialogs.Show(new FileDialogRequest
        {
            Mode = FileDialogMode.SaveFile,
            Title = localization.T("Export Output"),
            StartPath = settingsService.Settings?.ProjectAbsoluteDir,
            InitialName = suggestedName,
            Filters = [FileDialogFilter.Of(extension.ToUpperInvariant(), $".{extension}")],
            OnComplete = path =>
            {
                if (path is not null)
                {
                    _ = WriteExportAsync(path, snapshot, serialize);
                }
            },
        });
    }

    async Task WriteExportAsync(string path, IReadOnlyList<LogRow> snapshot,
        Func<IReadOnlyList<LogRow>, string> serialize)
    {
        string? temporary = null;
        try
        {
            var content = await Task.Run(() => serialize(snapshot)).ConfigureAwait(false);
            var fullPath = Path.GetFullPath(path);
            temporary = Path.Combine(Path.GetDirectoryName(fullPath)!,
                $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
            await File.WriteAllTextAsync(temporary, content, Encoding.UTF8).ConfigureAwait(false);
            File.Move(temporary, fullPath, overwrite: true);
        }
        catch (Exception exception)
        {
            log.LogError(exception, "Output: could not export to {File}", path);
        }
        finally
        {
            if (temporary is not null)
            {
                try
                {
                    File.Delete(temporary);
                }
                catch (IOException exception)
                {
                    log.LogWarning(exception, "Output: could not remove temporary export {File}", temporary);
                }
                catch (UnauthorizedAccessException exception)
                {
                    log.LogWarning(exception, "Output: could not remove temporary export {File}", temporary);
                }
            }
        }
    }
}
