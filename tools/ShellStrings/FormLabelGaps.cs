using System.Reflection;
using Autoformers;
using Gaya.Host;
using Gaya.Plugin.Turian;
using MASS4.Bricks;
using Turian.Editor.Core;

namespace Mass4.ShellStrings;

/// <summary>A form label the form library derived from a member name.</summary>
/// <param name="Label">The label as the form draws it, such as <c>Field Of View</c>.</param>
/// <param name="Member">The member it labels, as <c>Type.Member</c>.</param>
/// <param name="Translated">
/// Whether the shell translates the label where it draws it: the Settings panel does for a page's own members, while
/// the form library keeps the English label of every other member.
/// </param>
sealed record GapLabel(string Label, string Member, bool Translated);

/// <summary>
/// The shell-owned form labels without an explicit title. The Settings panel translates the ones of a page's own members;
/// the form library derives every other from the member's name and translates only enum labels, so those stay English.
/// </summary>
static class FormLabelGaps
{
    /// <summary>The note an export writes on each label the form library cannot translate.</summary>
    public const string Note =
        "Form label derived from the member name by the form library; not translated at runtime until it supports a translation hook.";

    // The assemblies whose types the studio owns; a label of a user component or a brick's own type is not listed.
    static readonly IReadOnlySet<Assembly> Owned = new HashSet<Assembly>
    {
        typeof(StudioLanguageSettings).Assembly,
        typeof(AppearanceSettings).Assembly,
        typeof(BricksSettings).Assembly,
        typeof(ProjectManifest).Assembly,
        typeof(Gaya.Sdk.IShellLocalization).Assembly,
    };

    // Types the studio draws in a form without a settings or asset-menu attribute: the project's brick manifests.
    static readonly IReadOnlyList<Type> ExtraRoots = [typeof(BricksSettings), typeof(PackageManifest)];

    /// <summary>Finds the labels: the visible members of each visible settings page, asset type and manifest, and of the shell types they hold.</summary>
    /// <returns>One entry per member without an explicit title, sorted by label then member.</returns>
    public static IReadOnlyList<GapLabel> Find()
    {
        var found = new List<GapLabel>();
        var seen = new HashSet<Type>();
        foreach (var root in Roots())
        {
            Collect(root, seen, found, translated: IsSettingsPage(root));
        }

        return [.. found.OrderBy(static gap => gap.Label, StringComparer.Ordinal).ThenBy(static gap => gap.Member, StringComparer.Ordinal)];
    }

    // Core compiles against MSBuild assemblies it does not ship, so a few of its types cannot load here; they hold no forms.
    static IEnumerable<Type> TypesOf(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            return ex.Types.OfType<Type>();
        }
    }

    static IEnumerable<Type> Roots() => Owned.SelectMany(TypesOf)
        .Where(static type => type is { IsClass: true, IsAbstract: false } && IsVisiblePage(type))
        .Concat(ExtraRoots);

    static bool IsSettingsPage(Type type) =>
        type.GetCustomAttribute<Gaya.EditorSettingAttribute>(inherit: false) is { Hidden: false };

    // A settings page the Settings panel lists, or a data asset the Assets menu creates and the Inspector edits.
    static bool IsVisiblePage(Type type) =>
        type.GetCustomAttribute<Gaya.EditorSettingAttribute>(inherit: false) is { } setting
            ? !setting.Hidden
            : type.GetCustomAttributes(inherit: false).Any(static attribute => attribute.GetType().Name == "CreateAssetMenuAttribute");

    static void Collect(Type type, HashSet<Type> seen, List<GapLabel> found, bool translated)
    {
        if (!seen.Add(type))
        {
            return;
        }

        foreach (var metadata in FormBuilder.EditableMetadata(type).Where(static metadata => Owned.Contains(metadata.Member.DeclaringType!.Assembly)))
        {
            if (metadata.GetAttribute<Gaya.EditorSettingAttribute>() is not { Path.Length: > 0 })
            {
                found.Add(new GapLabel(metadata.Label, $"{type.Name}.{metadata.Member.Name}", translated));
            }

            foreach (var held in Held(metadata.ValueType).Where(static held => Owned.Contains(held.Assembly)))
            {
                Collect(held, seen, found, translated: false);
            }
        }
    }

    // The type a member holds, or the element and argument types of a collection of them.
    static IEnumerable<Type> Held(Type type) => type.IsEnum || type.IsPrimitive
        ? []
        : [type, .. type.GetGenericArguments().SelectMany(Held), .. type.HasElementType ? Held(type.GetElementType()!) : []];
}
