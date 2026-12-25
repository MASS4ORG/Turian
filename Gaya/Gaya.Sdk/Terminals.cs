namespace Gaya.Sdk;

/// <summary>
/// Opens terminals in the studio, for work that needs a person at the keyboard,
/// such as signing in to a command-line tool.
/// Absent when no brick provides terminals.
/// </summary>
public interface ITerminals
{
    /// <summary>Opens a terminal tab and shows the terminal panel.</summary>
    /// <param name="launch">The program to run in it, or null for the user's shell.</param>
    /// <param name="title">What the tab is called until the program sets a title; the program's name when null.</param>
    /// <param name="folder">Where the user's shell starts; the open folder when null.</param>
    void Open(ProcessLaunch? launch = null, string? title = null, string? folder = null);
}
