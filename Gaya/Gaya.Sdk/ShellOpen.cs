using System.ComponentModel;
using System.Diagnostics;

namespace Gaya.Sdk;

/// <summary>Hands web addresses and folders to the operating system's default application.</summary>
public static class ShellOpen
{
    /// <summary>
    /// Opens an http(s) URL or an existing folder. Files are refused, because the system may run them; open those in
    /// an editor instead.
    /// </summary>
    /// <param name="target">The URL or the folder's path.</param>
    /// <returns>Whether the system accepted the target.</returns>
    public static bool TryOpen(string target) => CanOpen(target) && Launch(target);

    static bool CanOpen(string target) => Uri.TryCreate(target, UriKind.Absolute, out var url)
        && (url.Scheme == Uri.UriSchemeHttp || url.Scheme == Uri.UriSchemeHttps)
        || Path.IsPathRooted(target) && Directory.Exists(target);

    static bool Launch(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
            return true;
        }
        catch (Win32Exception)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
    }
}
