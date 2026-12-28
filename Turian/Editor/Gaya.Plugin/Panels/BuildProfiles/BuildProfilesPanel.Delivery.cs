using System.Text.Json;
using System.Text.Json.Serialization;

namespace Gaya.Plugin.Turian;

sealed partial class BuildProfilesPanel
{
    static readonly JsonSerializerOptions DeliveryJson = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
    };

    string? deliveryDraft;
    string? deliveryError;

    void Delivery(Gui gui, BuildProfile profile)
    {
        using (gui.Node().ExpandWidth().Direction(Axis.Vertical).Gap(4f).Enter())
        {
            gui.DrawText(T("Delivery"), Theme.Text(13f), Theme.Ink, centerInRect: false);
            gui.DrawText(profile.Delivery is { LegacyShipUntracked: false }
                    ? T("Ship assets reachable from delivery roots and always-include assets")
                    : T("Include untracked assets"),
                Theme.Text(11f), Theme.InkDim, centerInRect: false);

            if (deliveryDraft is not { } draft)
            {
                if (gui.Button(T("Edit delivery settings"), id: "buildProfiles/delivery/edit").Clicked)
                {
                    pending = () => deliveryDraft = JsonSerializer.Serialize(profile.Delivery ?? new BuildDelivery(),
                        DeliveryJson);
                }

                return;
            }

            gui.TextArea(ref draft, id: "buildProfiles/delivery/json").ExpandWidth().Height(Theme.Scale(250f));
            deliveryDraft = draft;
            if (deliveryError is { } problem)
            {
                gui.DrawText(problem, Theme.Text(11f), Theme.Error, centerInRect: false);
            }

            using (gui.Node().ExpandWidth().Direction(Axis.Horizontal).Gap(6f).Enter())
            {
                if (gui.Button(T("Apply delivery settings"), id: "buildProfiles/delivery/apply").Clicked)
                {
                    pending = () => ApplyDelivery(profile, draft);
                }

                if (gui.Button(T("Cancel"), id: "buildProfiles/delivery/cancel").Clicked)
                {
                    pending = CloseDelivery;
                }

                if (profile.Delivery is not null &&
                    gui.Button(T("Restore defaults"), id: "buildProfiles/delivery/defaults").Clicked)
                {
                    pending = () => ApplyDelivery(profile, "null");
                }
            }
        }
    }

    void ApplyDelivery(BuildProfile profile, string draft)
    {
        try
        {
            profile.Delivery = JsonSerializer.Deserialize<BuildDelivery>(draft, DeliveryJson);
            Edited();
            CloseDelivery();
        }
        catch (JsonException exception)
        {
            deliveryError = text.T("Check the delivery JSON near line {0}.", (exception.LineNumber ?? 0) + 1);
        }
    }

    void CloseDelivery()
    {
        deliveryDraft = null;
        deliveryError = null;
    }
}
