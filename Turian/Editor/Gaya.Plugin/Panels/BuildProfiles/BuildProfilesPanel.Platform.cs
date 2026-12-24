namespace Gaya.Plugin.Turian;

sealed partial class BuildProfilesPanel
{
    string? checkedPlatform;
    Task<BuildPlatformStatus>? toolchainCheck;

    // The fields whose choices depend on the selected platform pick from dropdowns.
    void OfferChoices(FormModel form)
    {
        foreach (var field in form.Sections.SelectMany(static section => section.BodyFields))
        {
            _ = field.Name switch
            {
                nameof(BuildProfile.Platform) => field.ValueDropdown((BuildProfile p) => PlatformChoices(p)),
                nameof(BuildProfile.Target) => field.ValueDropdown((BuildProfile p) => TargetChoices(p)),
                nameof(BuildProfile.RuntimeIdentifier) => field.ValueDropdown((BuildProfile p) => RuntimeChoices(p)),
                _ => field,
            };
        }
    }

    IEnumerable<ValueOption<string>> PlatformChoices(BuildProfile profile)
    {
        var installed = false;
        foreach (var platform in BuildPlatforms.All())
        {
            var current = string.Equals(platform.Id, profile.Platform, StringComparison.OrdinalIgnoreCase);
            installed |= current;
            yield return new(T(platform.DisplayName), current ? profile.Platform : platform.Id);
        }

        if (!installed)
        {
            yield return new(text.T("{0} (not installed)", profile.Platform), profile.Platform);
        }
    }

    IEnumerable<ValueOption<BuildTarget>> TargetChoices(BuildProfile profile)
    {
        var targets = FindPlatform(profile.Platform)?.Targets ?? [];
        return (targets.Contains(profile.Target) ? targets : [profile.Target, .. targets])
            .Select(target => new ValueOption<BuildTarget>(T(StudioEnumText.Name(target)), target));
    }

    IEnumerable<ValueOption<string>> RuntimeChoices(BuildProfile profile)
    {
        var selected = profile.RuntimeIdentifier;
        var automatic = string.IsNullOrWhiteSpace(selected);
        var ids = FindPlatform(profile.Platform)?.RuntimeIdentifiers ?? [];
        yield return new(T("Automatic"), automatic ? selected! : null!);
        foreach (var id in automatic || ids.Contains(selected!) ? ids : [.. ids, selected!])
        {
            yield return new(id, id);
        }
    }

    static IBuildPlatform? FindPlatform(string id) => BuildPlatforms.All()
        .FirstOrDefault(platform => string.Equals(platform.Id, id, StringComparison.OrdinalIgnoreCase));

    void Toolchain(Gui gui)
    {
        if (inspection?.Target is not BuildProfile profile)
        {
            return;
        }
        if (checkedPlatform != profile.Platform)
        {
            checkedPlatform = profile.Platform;
            toolchainCheck = CheckPlatformToolchain(profile.Platform);
        }
        var status = CompletedToolchainStatus(toolchainCheck);
        using (gui.Node(-1, Theme.Scale(56), "buildProfiles/toolchain").ExpandWidth().Direction(Axis.Vertical)
                   .Padding(6, 4).Enter())
        {
            using (gui.Node(-1, Theme.Scale(24), "buildProfiles/toolchain-status").ExpandWidth().Enter())
            {
                gui.DrawText(ToolchainLabel(status),
                    Theme.Text(11), status is { IsReady: false } ? Theme.Error : Theme.InkDim, clip: true);
            }
            if (StudioControls.SmallTextButton(gui, T("Check Again"), "buildProfiles/check-tools", Theme.Scale(100)))
            {
                checkedPlatform = null;
            }
        }
    }

    Task<BuildPlatformStatus> CheckPlatformToolchain(string id) => FindPlatform(id) is { } platform
        ? Task.Run(platform.CheckToolchain)
        : Task.FromResult(new BuildPlatformStatus(false, text.T("Install the {0} platform brick.", id)));

    internal static BuildPlatformStatus? CompletedToolchainStatus(Task<BuildPlatformStatus>? check) => check switch
    {
        { IsCompletedSuccessfully: true } completed => completed.Result,
        { IsFaulted: true } failed => new(false, failed.Exception.GetBaseException().Message),
        _ => null,
    };

    string ToolchainLabel(BuildPlatformStatus? status) => status is null ? T("Checking toolchain…")
        : text.T("{0}: {1}", status.IsReady ? T("Ready") : T("Missing tools"), status.Message);
}
