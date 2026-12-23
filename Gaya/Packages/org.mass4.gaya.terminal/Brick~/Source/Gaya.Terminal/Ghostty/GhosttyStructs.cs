namespace Gaya.Terminal;

// Layouts mirror include/ghostty/vt/*.h; C bool is one byte, enums are int32.

/// <summary>GhosttyString: borrowed bytes.</summary>
[StructLayout(LayoutKind.Sequential)]
unsafe struct GString
{
    public byte* Ptr;
    public nuint Len;
}

/// <summary>GhosttyBuffer: caller-owned bytes the library fills.</summary>
[StructLayout(LayoutKind.Sequential)]
unsafe struct GBuffer
{
    public byte* Ptr;
    public nuint Cap;
    public nuint Len;
}

/// <summary>GhosttyPoint: a tag and a coordinate inside a 16 byte union.</summary>
[StructLayout(LayoutKind.Explicit, Size = 24)]
struct GPoint
{
    [FieldOffset(0)] public int Tag;
    [FieldOffset(8)] public ushort X;
    [FieldOffset(12)] public uint Y;
}

/// <summary>GhosttyGridRef: a cell address valid until the next terminal change.</summary>
[StructLayout(LayoutKind.Sequential)]
struct GGridRef
{
    public IntPtr Node;
    public ushort X;
    public ushort Y;
}

/// <summary>GhosttySelection.</summary>
[StructLayout(LayoutKind.Sequential)]
struct GSelection
{
    public GGridRef Start;
    public GGridRef End;
    public byte Rectangle;
}

/// <summary>GhosttyTerminalSelectWordOptions.</summary>
[StructLayout(LayoutKind.Sequential)]
struct GSelectWord
{
    public nuint Size;
    public GGridRef Ref;
    public IntPtr Boundaries;
    public nuint BoundariesLen;
}

/// <summary>GhosttyTerminalSelectLineOptions.</summary>
[StructLayout(LayoutKind.Sequential)]
struct GSelectLine
{
    public nuint Size;
    public GGridRef Ref;
    public IntPtr Whitespace;
    public nuint WhitespaceLen;
    public byte SemanticPromptBoundary;
}

/// <summary>GhosttyTerminalScrollViewport: a tag and a 16 byte union.</summary>
[StructLayout(LayoutKind.Explicit, Size = 24)]
struct GScrollViewport
{
    [FieldOffset(0)] public int Tag;
    [FieldOffset(8)] public nint Delta;
}

/// <summary>GhosttyTerminalScrollbar.</summary>
[StructLayout(LayoutKind.Sequential)]
struct GScrollbar
{
    public ulong Total;
    public ulong Offset;
    public ulong Len;
}

/// <summary>GhosttyTerminalModeConfig.</summary>
[StructLayout(LayoutKind.Sequential)]
struct GMode
{
    public ushort Mode;
    public byte Value;
}

/// <summary>GhosttyStyle; colors are resolved by the render state, so only the flags are read.</summary>
[StructLayout(LayoutKind.Explicit, Size = 16)]
struct GStyle
{
    [FieldOffset(12)] public ushort Flags;
}

/// <summary>GhosttyRenderStateCursor.</summary>
[StructLayout(LayoutKind.Sequential)]
struct GCursor
{
    public nuint Size;
    public byte ViewportHasValue;
    public ushort ViewportX;
    public ushort ViewportY;
    public byte WideTail;
    public byte Visible;
    public byte Blinking;
    public byte PasswordInput;
    public int VisualStyle;
}

/// <summary>GhosttyRenderStateRowSelection.</summary>
[StructLayout(LayoutKind.Sequential)]
struct GRowSelection
{
    public nuint Size;
    public ushort StartX;
    public ushort EndX;
}

/// <summary>GhosttyMouseEncoderSize.</summary>
[StructLayout(LayoutKind.Sequential)]
struct GMouseSize
{
    public nuint Size;
    public uint ScreenWidth;
    public uint ScreenHeight;
    public uint CellWidth;
    public uint CellHeight;
    public uint PaddingTop;
    public uint PaddingBottom;
    public uint PaddingRight;
    public uint PaddingLeft;
}

/// <summary>GhosttyMousePosition.</summary>
[StructLayout(LayoutKind.Sequential)]
struct GMousePosition
{
    public float X;
    public float Y;
}

/// <summary>GhosttyClipboardContent.</summary>
[StructLayout(LayoutKind.Sequential)]
struct GClipboardContent
{
    public GString Mime;
    public GString Data;
}

/// <summary>The leading fields of GhosttyClipboardWrite; the rest is only needed to answer it.</summary>
[StructLayout(LayoutKind.Sequential)]
unsafe struct GClipboardWrite
{
    public int Location;
    public GClipboardContent* Contents;
    public nuint ContentsLen;
}
