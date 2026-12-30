using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace Turian.Editor.Bootstrap;

/// <summary>Runs the selected version under the launcher's existing process ID.</summary>
static partial class UnixLauncher
{
    [DoesNotReturn]
    internal static unsafe void Replace(string executable, string[] arguments)
    {
        var argv = new nint[arguments.Length + 2];
        int error;
        try
        {
            argv[0] = Marshal.StringToCoTaskMemUTF8(executable);
            for (var i = 0; i < arguments.Length; i++)
            {
                argv[i + 1] = Marshal.StringToCoTaskMemUTF8(arguments[i]);
            }

            fixed (nint* vector = argv)
            {
                Execv(executable, vector);
                error = Marshal.GetLastPInvokeError();
            }
        }
        finally
        {
            foreach (var argument in argv)
            {
                Marshal.FreeCoTaskMem(argument);
            }
        }

        throw new IOException($"Could not launch {executable}.", new Win32Exception(error));
    }

    [LibraryImport("libc", EntryPoint = "execv", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static unsafe partial int Execv(string executable, nint* argv);
}
