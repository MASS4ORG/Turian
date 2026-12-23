using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text;

namespace Gaya.Terminal;

/// <summary>What the running program asks of the host: replies, title, folder, bell and clipboard.</summary>
sealed unsafe partial class TerminalScreen
{
    const int OptUserData = 1;
    const int OptWritePty = 2;
    const int OptBell = 3;
    const int OptTitleChanged = 6;
    const int OptPwdChanged = 26;
    const int OptClipboardWrite = 27;
    const int DataTitle = 12;
    const int DataPwd = 13;

    readonly ArrayBufferWriter<byte> _reply = new();
    GCHandle _self;
    bool _titleChanged;
    bool _pwdChanged;
    bool _bell;
    string? _clipboard;

    /// <summary>Bytes the program must receive as input, such as query answers.</summary>
    public event Action<byte[]>? Output;

    public event Action<string>? TitleChanged;

    /// <summary>The shell reported its folder (OSC 7), as a local path.</summary>
    public event Action<string>? WorkingDirectoryChanged;

    public event Action? Bell;

    /// <summary>The program asked to put text on the clipboard (OSC 52); reading it is never answered.</summary>
    public event Action<string>? ClipboardWriteRequested;

    void InstallCallbacks()
    {
        _self = GCHandle.Alloc(this);
        _ = Native.ghostty_terminal_set(_terminal, OptUserData, (void*)GCHandle.ToIntPtr(_self));
        _ = Native.ghostty_terminal_set(_terminal, OptWritePty,
            (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, byte*, nuint, void>)&OnWritePty);
        _ = Native.ghostty_terminal_set(_terminal, OptBell,
            (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>)&OnBell);
        _ = Native.ghostty_terminal_set(_terminal, OptTitleChanged,
            (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>)&OnTitle);
        _ = Native.ghostty_terminal_set(_terminal, OptPwdChanged,
            (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>)&OnPwd);
        _ = Native.ghostty_terminal_set(_terminal, OptClipboardWrite,
            (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, GClipboardWrite*, void>)&OnClipboardWrite);
    }

    static TerminalScreen? Owner(IntPtr userData) => GCHandle.FromIntPtr(userData).Target as TerminalScreen;

    // The callbacks run inside a write or resize, so the lock is already held. Nothing may escape into native code.

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void OnWritePty(IntPtr terminal, IntPtr userData, byte* data, nuint length)
    {
        try
        {
            Owner(userData)?._reply.Write(new ReadOnlySpan<byte>(data, (int)length));
        }
        catch (Exception exception)
        {
            System.Diagnostics.Trace.TraceError(exception.ToString());
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void OnBell(IntPtr terminal, IntPtr userData)
    {
        if (Owner(userData) is { } screen)
        {
            screen._bell = true;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void OnTitle(IntPtr terminal, IntPtr userData)
    {
        if (Owner(userData) is { } screen)
        {
            screen._titleChanged = true;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void OnPwd(IntPtr terminal, IntPtr userData)
    {
        if (Owner(userData) is { } screen)
        {
            screen._pwdChanged = true;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void OnClipboardWrite(IntPtr terminal, IntPtr userData, GClipboardWrite* write)
    {
        try
        {
            if (Owner(userData) is not { } screen)
            {
                return;
            }

            for (nuint i = 0; i < write->ContentsLen; i++)
            {
                var content = write->Contents[i];
                if (!Decode(content.Mime).StartsWith("text/", StringComparison.Ordinal))
                {
                    continue;
                }

                screen._clipboard = Decode(content.Data);
                return;
            }
        }
        catch (Exception exception)
        {
            System.Diagnostics.Trace.TraceError(exception.ToString());
        }
    }

    static string Decode(GString text) =>
        text.Len == 0 ? "" : Encoding.UTF8.GetString(text.Ptr, (int)text.Len);

    static string LocalPath(string reported) =>
        Uri.TryCreate(reported, UriKind.Absolute, out var uri) && uri.IsFile
            ? Uri.UnescapeDataString(uri.AbsolutePath)
            : reported;

    string ReadString(int data)
    {
        GString text = default;
        _ = Native.ghostty_terminal_get(_terminal, data, &text);
        return Decode(text);
    }

    Effects TakeEffects()
    {
        var effects = new Effects(
            _reply.WrittenCount == 0 ? null : _reply.WrittenSpan.ToArray(),
            _titleChanged ? ReadString(DataTitle) : null,
            _pwdChanged ? LocalPath(ReadString(DataPwd)) : null,
            _bell,
            _clipboard);
        _reply.ResetWrittenCount();
        _titleChanged = _pwdChanged = _bell = false;
        _clipboard = null;
        return effects;
    }

    void Raise(Effects effects)
    {
        if (effects.Reply is { } reply)
        {
            Output?.Invoke(reply);
        }

        RaiseDescription(effects.Title, effects.WorkingDirectory);
        if (effects.Bell)
        {
            Bell?.Invoke();
        }

        if (effects.Clipboard is { } text)
        {
            ClipboardWriteRequested?.Invoke(text);
        }
    }

    void RaiseDescription(string? title, string? folder)
    {
        if (title is not null)
        {
            TitleChanged?.Invoke(title);
        }

        if (folder is { Length: > 0 })
        {
            WorkingDirectoryChanged?.Invoke(folder);
        }
    }

    readonly record struct Effects(
        byte[]? Reply, string? Title, string? WorkingDirectory, bool Bell, string? Clipboard);
}
