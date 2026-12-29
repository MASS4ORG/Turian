namespace Turian.Editor.Core;

/// <summary>The role of a package in a mounted set.</summary>
public enum BuildPackageRole
{
    /// <summary>The base game.</summary>
    Base,
    /// <summary>An entitlement-gated addition.</summary>
    Expansion,
    /// <summary>An overlay for a mounted package set.</summary>
    Patch,
    /// <summary>A third-party addition or overlay.</summary>
    Mod,
}

/// <summary>The action taken when validation finds a violation.</summary>
public enum BuildValidationGate
{
    /// <summary>Report violations without failing the build.</summary>
    Warn,
    /// <summary>Fail the build on violations.</summary>
    Fail,
}

/// <summary>Authored delivery policy for a build profile.</summary>
[PublicAPI]
public sealed class BuildDelivery
{
    /// <summary>Keep observed untracked assets during the transition to allow-list delivery.</summary>
    public bool LegacyShipUntracked { get; set; } = true;
    /// <summary>Package definitions; an empty list uses an implicit base package.</summary>
    public List<BuildPackageDefinition> Packages { get; set; } = [];
    /// <summary>
    /// Package that receives startup assets, settings and everything not assigned elsewhere; the first base package
    /// when empty.
    /// </summary>
    public string? DefaultPackage { get; set; }
    /// <summary>Assets that must be included in the base package.</summary>
    public List<Guid> AlwaysInclude { get; set; } = [];
    /// <summary>Assets explicitly excluded when no selected closure needs them.</summary>
    public List<Guid> Exclude { get; set; } = [];
    /// <summary>Size budgets for validation.</summary>
    public BuildDeliveryBudgets Budgets { get; set; } = new();
    /// <summary>Whether validation violations warn or fail.</summary>
    public BuildValidationGate Gate { get; set; } = BuildValidationGate.Warn;
    /// <summary>Enabled validation rule IDs; an empty list enables all rules.</summary>
    public List<string> Rules { get; set; } = [];
    /// <summary>Minimum duplicated bytes for an advisory shared-package recommendation.</summary>
    public long SharedPackageThresholdBytes { get; set; }
}

/// <summary>Selection and mount dependencies for a package.</summary>
[PublicAPI]
public sealed class BuildPackageDefinition
{
    /// <summary>Stable, path-safe package identifier.</summary>
    public string Id { get; set; } = string.Empty;
    /// <summary>The package's delivery role.</summary>
    public BuildPackageRole Role { get; set; }
    /// <summary>Explicit asset roots.</summary>
    public List<Guid> Roots { get; set; } = [];
    /// <summary>Project-relative folders whose assets are roots.</summary>
    public List<string> Folders { get; set; } = [];
    /// <summary>Asset labels whose assets are roots.</summary>
    public List<string> Labels { get; set; } = [];
    /// <summary>Target platforms; empty selects every platform.</summary>
    public List<string> Platforms { get; set; } = [];
    /// <summary>Package IDs that must be mounted first.</summary>
    public List<string> Requires { get; set; } = [];
    /// <summary>Asset IDs intentionally shadowed by this package.</summary>
    public List<Guid> Overrides { get; set; } = [];
}

/// <summary>Optional byte budgets and warning threshold for build validation.</summary>
[PublicAPI]
public sealed class BuildDeliveryBudgets
{
    /// <summary>Maximum total package bytes.</summary>
    public long? TotalBytes { get; set; }
    /// <summary>Maximum bytes for an individual asset.</summary>
    public long? PerAssetBytes { get; set; }
    /// <summary>Maximum bytes by asset category.</summary>
    public Dictionary<string, long> Categories { get; set; } = [];
    /// <summary>Maximum bytes by package ID.</summary>
    public Dictionary<string, long> Packages { get; set; } = [];
    /// <summary>Fraction of a budget at which to warn, when set.</summary>
    public double? WarningThreshold { get; set; }
}
