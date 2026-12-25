namespace Gaya.Terminal;

/// <summary>The terminal and render functions of libghostty-vt, named as in the headers.</summary>
static unsafe partial class Native
{
    const string Lib = NativeResolver.Ghostty;

    static Native() => NativeResolver.Ensure();

    [LibraryImport(Lib)]
    public static partial int ghostty_terminal_new(IntPtr allocator, out IntPtr terminal, ushort cols, ushort rows);

    [LibraryImport(Lib)]
    public static partial void ghostty_terminal_free(IntPtr terminal);

    [LibraryImport(Lib)]
    public static partial int ghostty_terminal_resize(
        IntPtr terminal, ushort cols, ushort rows, uint cellWidth, uint cellHeight);

    [LibraryImport(Lib)]
    public static partial int ghostty_terminal_set(IntPtr terminal, int option, void* value);

    [LibraryImport(Lib)]
    public static partial void ghostty_terminal_vt_write(IntPtr terminal, byte* data, nuint len);

    [LibraryImport(Lib)]
    public static partial int ghostty_terminal_scroll_viewport(IntPtr terminal, GScrollViewport behavior);

    [LibraryImport(Lib)]
    public static partial int ghostty_terminal_get(IntPtr terminal, int data, void* value);

    [LibraryImport(Lib)]
    public static partial int ghostty_terminal_grid_ref(IntPtr terminal, GPoint point, GGridRef* reference);

    [LibraryImport(Lib)]
    public static partial int ghostty_terminal_grid_ref_track(IntPtr terminal, GPoint point, out IntPtr reference);

    [LibraryImport(Lib)]
    public static partial int ghostty_tracked_grid_ref_snapshot(IntPtr tracked, GGridRef* reference);

    [LibraryImport(Lib)]
    public static partial void ghostty_tracked_grid_ref_free(IntPtr tracked);

    [LibraryImport(Lib)]
    public static partial int ghostty_grid_ref_hyperlink_uri(
        GGridRef* reference, byte* buffer, nuint length, out nuint written);

    [LibraryImport(Lib)]
    public static partial void ghostty_color_palette_default(Rgb* palette);

    [LibraryImport(Lib)]
    public static partial int ghostty_render_state_new(IntPtr allocator, out IntPtr state);

    [LibraryImport(Lib)]
    public static partial void ghostty_render_state_free(IntPtr state);

    [LibraryImport(Lib)]
    public static partial int ghostty_render_state_update(IntPtr state, IntPtr terminal);

    [LibraryImport(Lib)]
    public static partial int ghostty_render_state_get(IntPtr state, int data, void* value);

    [LibraryImport(Lib)]
    public static partial int ghostty_render_state_clean(IntPtr state);

    [LibraryImport(Lib)]
    public static partial int ghostty_render_state_row_iterator_new(IntPtr allocator, out IntPtr iterator);

    [LibraryImport(Lib)]
    public static partial void ghostty_render_state_row_iterator_free(IntPtr iterator);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool ghostty_render_state_row_iterator_next(IntPtr iterator);

    [LibraryImport(Lib)]
    public static partial int ghostty_render_state_row_get(IntPtr iterator, int data, void* value);

    [LibraryImport(Lib)]
    public static partial int ghostty_render_state_row_cells_new(IntPtr allocator, out IntPtr cells);

    [LibraryImport(Lib)]
    public static partial void ghostty_render_state_row_cells_free(IntPtr cells);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool ghostty_render_state_row_cells_next(IntPtr cells);

    [LibraryImport(Lib)]
    public static partial int ghostty_render_state_row_cells_get(IntPtr cells, int data, void* value);

    [LibraryImport(Lib)]
    public static partial int ghostty_cell_get(ulong cell, int data, void* value);

    [LibraryImport(Lib)]
    public static partial int ghostty_row_get(ulong row, int data, void* value);
}
