namespace Turian.Tests;

/// <summary>A model component is resolved only once its model is assigned, and while loading only once it is instantiated.</summary>
public sealed class ModelBoundsTests
{
    static (Bounds Bounds, bool Resolved) Compute(ModelComponent component, bool loadModels)
    {
        var args = new object[] { component, loadModels, false };
        var bounds = (Bounds)typeof(ModelBoundsUtility).GetMethod("ModelBounds", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, args)!;
        return (bounds, (bool)args[2]);
    }

    /// <summary>A component with no model has nothing to measure and is not resolved.</summary>
    [Fact]
    public void UnassignedModelIsUnresolved()
    {
        var result = Compute(new ModelComponent(), loadModels: true);

        Assert.False(result.Resolved);
        Assert.True(result.Bounds.IsEmpty);
    }

    /// <summary>When models are not loaded, an assigned model counts as resolved without measuring it.</summary>
    [Fact]
    public void AssignedModelIsResolvedWithoutLoading()
    {
        var result = Compute(new ModelComponent { Model = Guid.NewGuid() }, loadModels: false);

        Assert.True(result.Resolved);
        Assert.True(result.Bounds.IsEmpty);
    }

    /// <summary>When loading, an assigned model is unresolved until its instance exists.</summary>
    [Fact]
    public void AssignedModelWaitsForItsInstanceWhenLoading()
    {
        var result = Compute(new ModelComponent { Model = Guid.NewGuid() }, loadModels: true);

        Assert.False(result.Resolved);
        Assert.True(result.Bounds.IsEmpty);
    }
}
