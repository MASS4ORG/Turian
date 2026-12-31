namespace Turian.Engine.Core;

/// <summary>
/// The models one frame draws: one per <see cref="ModelComponent"/>, or any number for a component that is an
/// <see cref="ISceneModelSource"/>. Each source has one <see cref="ISceneModels"/> per render system.
/// </summary>
public partial class StandardRenderSystem
{
    sealed class SourceView(ISceneModels models)
    {
        public readonly ISceneModels Models = models;
        public readonly List<SceneDraw> Drawn = [];
        public long Stamp;
    }

    // Surface is the source's material and Draw its entry, both null for an ordinary component.
    record struct Drawable(ModelComponent Component, object Key, VulkanModel Model, WorldBoundsCache Bounds,
        MaterialAsset? Surface, SceneDraw? Draw, bool VerticesNeedMaterial);

    // Keyed by component, or by the key of a source's draw.
    readonly ConditionalWeakTable<object, WorldBoundsCache> worldBounds = [];
    readonly List<Drawable> drawables = [];
    readonly Dictionary<ModelComponent, SourceView> sourceViews = [];
    readonly List<ModelComponent> goneSources = [];
    long sourceStamp;
    int loadedSources;

    void GatherDrawables(in FrameInfo frameInfo)
    {
        var count = 0;
        var sources = 0;
        loadedSources = 0;
        sourceStamp++;
        foreach (var component in renderList.Models)
        {
            if (component.Node is null)
            {
                continue;
            }

            if (component is ISceneModelSource source)
            {
                sources++;
                AddSource(in frameInfo, component, source, ref count);
            }
            else if (component.ModelInstance is VulkanModel model)
            {
                AddDrawable(ref count, new Drawable(component, component, model, null!, null, null, false));
            }
        }

        drawables.RemoveRange(count, drawables.Count - count);
        if (sourceViews.Count != sources)
        {
            RetireGoneSources();
        }
    }

    void AddSource(in FrameInfo frameInfo, ModelComponent component, ISceneModelSource source, ref int count)
    {
        if (!sourceViews.TryGetValue(component, out var view))
        {
            sourceViews.Add(component, view = new SourceView(source.CreateView(vulkan)));
        }

        view.Stamp = sourceStamp;
        view.Drawn.Clear();
        view.Models.Prepare(in frameInfo, view.Drawn, retireSourceResource);
        var shared = view.Models.Material;
        var needsMaterial = view.Models.VerticesNeedMaterial;
        foreach (var draw in view.Drawn)
        {
            var surface = draw.Material ?? shared;
            AddDrawable(ref count, new Drawable(component, draw.Key, draw.Model, null!, surface, draw,
                needsMaterial && surface is not null));
        }

        loadedSources += view.Drawn.Count > 0 ? 1 : 0;
    }

    // An entry that holds the same component and key as last frame keeps its cache without looking it up.
    void AddDrawable(ref int count, Drawable drawable)
    {
        if (count == drawables.Count)
        {
            drawables.Add(default);
        }

        ref var entry = ref CollectionsMarshal.AsSpan(drawables)[count++];
        drawable.Bounds = ReferenceEquals(entry.Component, drawable.Component) && ReferenceEquals(entry.Key, drawable.Key)
            ? entry.Bounds
            : worldBounds.GetValue(drawable.Key, static _ => new WorldBoundsCache());
        entry = drawable;
    }

    void RetireGoneSources()
    {
        goneSources.Clear();
        foreach (var (component, view) in sourceViews)
        {
            if (view.Stamp != sourceStamp)
            {
                goneSources.Add(component);
            }
        }

        foreach (var component in goneSources)
        {
            retired.Retire(sourceViews[component].Models);
            _ = sourceViews.Remove(component);
        }

        goneSources.Clear();
    }

    void DisposeSources()
    {
        foreach (var view in sourceViews.Values)
        {
            view.Models.Dispose();
        }

        sourceViews.Clear();
    }
}
