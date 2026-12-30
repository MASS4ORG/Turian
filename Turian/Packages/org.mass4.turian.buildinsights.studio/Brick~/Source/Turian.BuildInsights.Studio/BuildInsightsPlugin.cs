using Gaya.Sdk;
using Microsoft.Extensions.DependencyInjection;
using Turian.Editor.Core;
using Turian.Engine.Core;

namespace Turian.BuildInsights.Studio;

/// <summary>Registers the build report and asset navigation in Turian Studio.</summary>
[Plugin("gaya.turian.buildInsights", "Build Insights")]
[PluginDependsOn("gaya.turian")]
public sealed class BuildInsightsPlugin : IPlugin
{
    const string PanelId = "gaya.turian.buildInsights";
    const string AssetsPanelId = "gaya.turian.assets";
    const string AssetPackagesPanelId = "gaya.turian.assetPackages";
    const string ExportCommandId = "gaya.turian.export";

    /// <inheritdoc />
    public void Configure(IPluginContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.Panels.Register(new PanelDescriptor(PanelId, "Build Insights", PanelPlacement.Center,
            static sp => new BuildInsightsPanel(sp.GetRequiredService<SettingsService>(),
                sp.GetRequiredService<IFileDialogService>(), sp.GetRequiredService<BuildDeliverySession>(),
                id => RevealAsset(sp, id),
                () => sp.GetRequiredService<ICommandCatalog>().Find(ExportCommandId)?.Execute(sp),
                () => sp.GetRequiredService<IShellHost>().ShowPanel(AssetPackagesPanelId)))
        { OpenByDefault = false, ViewMenuPath = ["Game Development", "Build"] });
        context.Commands.Register(new CommandDescriptor(PanelId, "View: Build Insights",
            static sp => sp.GetRequiredService<IShellHost>().ShowPanel(PanelId))
        { MenuLabel = "Build Insights" });
    }

    static void RevealAsset(IServiceProvider services, Guid id)
    {
        var database = services.GetRequiredService<AssetDatabase>();
        var visited = new HashSet<Guid>();
        while (id != Guid.Empty && visited.Add(id) && database.TryGetAsset(id, out var record) && record is not null)
        {
            if (record.ParentAssetId == Guid.Empty)
            {
                _ = services.GetRequiredService<IPanelAccessor>().Panel(AssetsPanelId);
                services.GetRequiredService<IShellHost>().ShowPanel(AssetsPanelId);
                services.GetRequiredService<AssetRevealService>().Reveal(id);
                return;
            }

            id = record.ParentAssetId;
        }
    }
}
