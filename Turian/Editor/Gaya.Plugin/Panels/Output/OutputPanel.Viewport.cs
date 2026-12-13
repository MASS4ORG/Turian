namespace Gaya.Plugin.Turian;

sealed partial class OutputPanel
{
    readonly List<float> rowOffsets = [0f];
    int offsetStart;
    int viewportFirst;
    int viewportEnd;
    int geometryLines;
    float geometryScale;
    float plannedOffset;

    void UpdateProjection(Gui gui)
    {
        var changes = LogBuffer.ReadChanges(cursor, clearVersion);
        dropped = changes.DroppedTotal;
        if (changes.ClearVersion != clearVersion)
        {
            changes = LogBuffer.ReadChanges(cursor, clearVersion);
            ClearSelection();
            followTail = true;
        }

        var options = new LogProjectionOptions(filter, showErrors, showWarnings,
            showLog, collapse, showInformation, settings.ShowEngineLogs, localization.ActiveLocale, translateLog);
        var priorRevision = projection.Revision;
        projection.Update(changes, options);
        if (changes.FirstId > projectionFirst)
        {
            selection.Prune(changes.FirstId);
        }

        rows = projection.Rows;
        var removedRows = projection.RemovedLeadingRows;
        if (removedRows > 0 && selectedIndex >= 0)
        {
            selectedIndex = selectedIndex >= removedRows ? selectedIndex - removedRows : selection.LastIndex(rows);
        }

        cursor = changes.LastId;
        clearVersion = changes.ClearVersion;
        projectionFirst = changes.FirstId;

        counts = projection.Counts;
        var state = gui.GetScrollState(scrollId);
        var removedHeight = removedRows > 0 && rowOffsets.Count > offsetStart + removedRows
            ? Offset(removedRows) : 0f;
        if (projection.Revision != priorRevision)
        {
            UpdateGeometry(removedRows,
                projection.FirstChangedRow < 0 ? rows.Count : projection.FirstChangedRow);
            if (!followTail && state is not null && removedHeight > 0f)
            {
                state.ScrollOffset = new Vector2(state.ScrollOffset.X, MathF.Max(0f, state.ScrollOffset.Y - removedHeight));
                priorTailBottom = MathF.Max(0f, priorTailBottom - removedHeight);
            }
        }
        else if (geometryLines != settings.EntryLines
            || MathF.Abs(geometryScale - Theme.Scale(Theme.Text(settings.TextSize))) > 0.01f)
        {
            UpdateGeometry(0, 0);
        }
    }

    void UpdateGeometry(int removed, int changed)
    {
        var scale = Theme.Scale(Theme.Text(settings.TextSize));
        if (geometryLines != settings.EntryLines || MathF.Abs(scale - geometryScale) > 0.01f)
        {
            removed = 0;
            changed = 0;
            geometryLines = settings.EntryLines;
            geometryScale = scale;
        }

        offsetStart = Math.Min(offsetStart + removed, rowOffsets.Count - 1);
        var keep = Math.Clamp(offsetStart + changed + 1, offsetStart + 1, rowOffsets.Count);
        rowOffsets.RemoveRange(keep, rowOffsets.Count - keep);
        for (var index = changed; index < rows.Count; index++)
        {
            rowOffsets.Add(rowOffsets[^1] + RowHeight(rows[index]));
        }

        if (offsetStart > 4096)
        {
            rowOffsets.RemoveRange(0, offsetStart);
            offsetStart = 0;
            var origin = rowOffsets[0];
            for (var index = 0; index < rowOffsets.Count; index++)
            {
                rowOffsets[index] -= origin;
            }
        }
    }

    float Offset(int index) => rowOffsets[offsetStart + index] - rowOffsets[offsetStart];

    int RowAt(float position)
    {
        var low = 0;
        var high = rows.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (Offset(middle + 1) <= position)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }

    void PlanViewport(Gui gui)
    {
        var state = gui.GetScrollState(scrollId);
        var height = state?.ViewportSize.Y ?? 0f;
        var offset = state?.ScrollOffset.Y ?? 0f;
        var maximum = MathF.Max(0f, Offset(rows.Count) - height);
        if (settings.AutoFollow && followTail && height > 0f && offset >= priorTailBottom - 1f)
        {
            offset = maximum;
        }
        else
        {
            offset = Math.Clamp(offset, 0f, maximum);
        }

        plannedOffset = offset;
        if (state is not null)
        {
            state.ScrollOffset = new Vector2(state.ScrollOffset.X, offset);
        }

        viewportFirst = Math.Max(0, RowAt(offset) - 3);
        viewportEnd = Math.Min(rows.Count, RowAt(offset + MathF.Max(height, Theme.Scale(200f))) + 4);
    }

    void ViewportRows(Gui gui)
    {
        if (viewportFirst > 0)
        {
            using (gui.Node(-1, Offset(viewportFirst)).ExpandWidth().Enter()) { }
        }

        for (var index = viewportFirst; index < viewportEnd; index++)
        {
            Row(gui, rows[index], index);
        }

        var remaining = Offset(rows.Count) - Offset(viewportEnd);
        if (remaining > 0f)
        {
            using (gui.Node(-1, remaining).ExpandWidth().Enter()) { }
        }
    }
}
