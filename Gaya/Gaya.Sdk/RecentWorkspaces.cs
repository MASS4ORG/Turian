namespace Gaya.Sdk;

/// <summary>
/// The folders the user opened recently, newest first and kept across runs. The host records every folder it opens;
/// an application with its own history registers its own implementation instead.
/// </summary>
public interface IRecentWorkspaces
{
    /// <summary>The absolute paths of the recent folders, newest first.</summary>
    IReadOnlyList<string> Paths { get; }

    /// <summary>Raised after a folder was added or removed.</summary>
    event Action? Changed;

    /// <summary>Puts a folder first, dropping any earlier entry for it and the oldest entry beyond the limit.</summary>
    /// <param name="path">The folder; relative paths resolve against the current directory.</param>
    void Add(string path);

    /// <summary>Forgets a folder.</summary>
    /// <param name="path">The folder, as <see cref="Paths"/> lists it.</param>
    /// <returns>False when the folder was not listed.</returns>
    bool Remove(string path);
}
