namespace Gaya.TextEditor.Lsp;

/// <summary>Where the places a go-to request finds end up: another file opens through the host's source opener, and
/// several places are listed in the References panel.</summary>
/// <param name="Opener">Opens a file at a 1-based line and column, or null when the host has no opener.</param>
/// <param name="References">Where a list of places is published, or null for none.</param>
/// <param name="ShowReferences">Brings the panel that lists them forward, or null for none.</param>
public sealed record NavigationTargets(ISourceOpener? Opener, ReferenceResults? References, Action? ShowReferences);
