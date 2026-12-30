namespace Turian.Editor.Core;

/// <summary>
/// The edits a delivery policy takes, keeping packages, assignments, the default package and budgets consistent. With
/// no package yet, naming one in an edit creates it as the default.
/// </summary>
[PublicAPI]
public static class BuildDeliveryEditing
{
    /// <summary>Why a package cannot be called <paramref name="id"/>, or null when it can.</summary>
    /// <param name="delivery">The policy.</param>
    /// <param name="id">The wanted name.</param>
    /// <param name="renaming">The package being renamed, whose own name does not count as taken.</param>
    public static string? PackageNameError(this BuildDelivery delivery, string id, string? renaming = null)
    {
        if (!BuildPackagePlanner.IsValidPackageId(id))
        {
            return "Use letters, digits, dots, underscores or hyphens.";
        }

        return delivery.Packages.Any(p => p.Id != renaming &&
                string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase))
            ? "A package with that name already exists."
            : null;
    }

    /// <summary>Adds a base package, creating the default one first when the policy has no packages yet.</summary>
    /// <param name="delivery">The policy.</param>
    /// <param name="id">The new package.</param>
    /// <param name="defaultPackageId">The name of the implicit default package, usually the project's.</param>
    /// <exception cref="ArgumentException">The name is invalid or taken.</exception>
    public static void AddPackage(this BuildDelivery delivery, string id, string? defaultPackageId = null)
    {
        Check(delivery, id);
        if (delivery.Packages.Count == 0 && defaultPackageId is not null)
        {
            var implicitId = BuildPackagePlanner.IsValidPackageId(defaultPackageId) ? defaultPackageId : "base";
            delivery.Packages.Add(new BuildPackageDefinition { Id = implicitId });
            delivery.DefaultPackage = implicitId;
            if (string.Equals(implicitId, id, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }

        delivery.Packages.Add(new BuildPackageDefinition { Id = id });
    }

    /// <summary>Renames a package everywhere the policy names it.</summary>
    /// <exception cref="ArgumentException">The new name is invalid or taken, or no package has the old one.</exception>
    public static void RenamePackage(this BuildDelivery delivery, string oldId, string newId)
    {
        Check(delivery, newId, oldId);
        if (delivery.Packages.Count == 0)
        {
            delivery.Packages.Add(new BuildPackageDefinition { Id = newId });
            delivery.DefaultPackage = newId;
        }
        else
        {
            Find(delivery, oldId).Id = newId;
        }

        if (delivery.DefaultPackage == oldId)
        {
            delivery.DefaultPackage = newId;
        }

        foreach (var package in delivery.Packages)
        {
            package.Requires = [.. package.Requires.Select(required => required == oldId ? newId : required)];
        }

        if (delivery.Budgets.Packages.Remove(oldId, out var budget))
        {
            delivery.Budgets.Packages[newId] = budget;
        }
    }

    /// <summary>Removes a package; what only it assigned becomes automatic again.</summary>
    public static void RemovePackage(this BuildDelivery delivery, string id)
    {
        delivery.Packages.RemoveAll(p => p.Id == id);
        foreach (var package in delivery.Packages)
        {
            package.Requires.Remove(id);
        }

        delivery.Budgets.Packages.Remove(id);
        if (delivery.DefaultPackage == id || delivery.Packages.Count == 0)
        {
            delivery.DefaultPackage = null;
        }
    }

    /// <summary>Makes a base package the default one.</summary>
    /// <exception cref="ArgumentException">No base package has that name.</exception>
    public static void SetDefault(this BuildDelivery delivery, string id)
    {
        if (Target(delivery, id).Role != BuildPackageRole.Base)
        {
            throw new ArgumentException("Only a base package can be the default.", nameof(id));
        }

        delivery.DefaultPackage = id;
    }

    /// <summary>Makes the assets roots of exactly this package.</summary>
    /// <exception cref="ArgumentException">No package has that name.</exception>
    public static void Assign(this BuildDelivery delivery, IEnumerable<Guid> ids, string packageId)
    {
        var target = Target(delivery, packageId);
        var assets = ids.Distinct().ToList();
        delivery.MakeAutomatic(assets);
        target.Roots.AddRange(assets);
    }

    /// <summary>Makes a project folder a rule of exactly this package.</summary>
    /// <exception cref="ArgumentException">No package has that name.</exception>
    public static void AssignFolder(this BuildDelivery delivery, string path, string packageId)
    {
        var target = Target(delivery, packageId);
        var folder = Folder(path);
        delivery.RemoveFolder(folder);
        target.Folders.Add(folder);
    }

    /// <summary>Removes a folder rule from every package.</summary>
    public static void RemoveFolder(this BuildDelivery delivery, string path)
    {
        var folder = Folder(path);
        foreach (var package in delivery.Packages)
        {
            package.Folders.Remove(folder);
        }
    }

    /// <summary>Drops every per-asset choice, so dependencies and package rules decide where the assets go.</summary>
    public static void MakeAutomatic(this BuildDelivery delivery, IEnumerable<Guid> ids)
    {
        var assets = ids.ToHashSet();
        foreach (var package in delivery.Packages)
        {
            package.Roots.RemoveAll(assets.Contains);
        }

        delivery.AlwaysInclude.RemoveAll(assets.Contains);
        delivery.Exclude.RemoveAll(assets.Contains);
    }

    /// <summary>Leaves the assets out of the build.</summary>
    public static void LeaveOut(this BuildDelivery delivery, IEnumerable<Guid> ids)
    {
        var assets = ids.Distinct().ToList();
        delivery.MakeAutomatic(assets);
        delivery.Exclude.AddRange(assets);
    }

    /// <summary>Always ships the assets, in the default package unless another one assigns them.</summary>
    public static void Keep(this BuildDelivery delivery, IEnumerable<Guid> ids)
    {
        var assets = ids.Distinct().ToList();
        delivery.Exclude.RemoveAll(assets.Contains);
        delivery.AlwaysInclude.AddRange(assets.Except(delivery.AlwaysInclude).ToList());
    }

    static string Folder(string path) => path.Replace('\\', '/').Trim('/');

    static void Check(BuildDelivery delivery, string id, string? renaming = null)
    {
        if (delivery.PackageNameError(id, renaming) is { } error)
        {
            throw new ArgumentException(error, nameof(id));
        }
    }

    static BuildPackageDefinition Find(BuildDelivery delivery, string id) =>
        delivery.Packages.FirstOrDefault(p => p.Id == id)
        ?? throw new ArgumentException($"There is no package named '{id}'.", nameof(id));

    static BuildPackageDefinition Target(BuildDelivery delivery, string id)
    {
        if (delivery.Packages.Count == 0)
        {
            delivery.AddPackage(id, id);
            return delivery.Packages[0];
        }

        return Find(delivery, id);
    }
}
