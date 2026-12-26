namespace Turian.Tests;

/// <summary>Checks the asset preview's orbit camera.</summary>
public sealed class PreviewOrbitTests
{
    static readonly Bounds Subject = new(new Vector3(-1), new Vector3(1));

    /// <summary>The default view looks at a +Z forward model from the front, to one side and above.</summary>
    [Fact]
    public void DefaultViewFacesTheModel()
    {
        var camera = Camera(new PreviewOrbit());

        Assert.True(camera.Position.Z > 0f);
        Assert.True(camera.Position.Y > 0f);
        Assert.True(MathF.Abs(camera.Position.X) > 0.1f);
        Assert.True(Vector3.Distance(Vector3.Normalize(-camera.Position), camera.Front) < 1e-4f);
    }

    /// <summary>Pitch stops short of the poles.</summary>
    [Fact]
    public void OrbitClampsPitch()
    {
        var orbit = new PreviewOrbit();

        orbit.Orbit(new Vector2(0f, 100000f));
        Assert.Equal(-85f * MathF.PI / 180f, orbit.Pitch, 1e-5f);
        orbit.Orbit(new Vector2(0f, -100000f));
        Assert.Equal(85f * MathF.PI / 180f, orbit.Pitch, 1e-5f);
    }

    /// <summary>The wheel stays within a range around the framed distance.</summary>
    [Fact]
    public void ZoomIsClamped()
    {
        var orbit = new PreviewOrbit();

        orbit.ZoomBy(1000f);
        Assert.Equal(0.2f, orbit.Zoom, 1e-5f);
        orbit.ZoomBy(-1000f);
        Assert.Equal(4f, orbit.Zoom, 1e-5f);
    }

    /// <summary>A pan moves the subject with the pointer, and a reset undoes every gesture.</summary>
    [Fact]
    public void ResetRestoresTheDefaultView()
    {
        var orbit = new PreviewOrbit();
        var start = Camera(orbit);
        orbit.Orbit(new Vector2(40f, 20f));
        orbit.ZoomBy(2f);
        orbit.Pan(new Vector2(30f, 0f), Camera(orbit), 260f);
        Assert.True(Vector3.Dot(orbit.Pivot, Camera(orbit).Right) < 0f);

        orbit.Reset();

        Assert.Equal(start.Position, Camera(orbit).Position);
    }

    /// <summary>Reframing another clip keeps the user's angle and zoom.</summary>
    [Fact]
    public void ReframeKeepsTheView()
    {
        var orbit = new PreviewOrbit();
        orbit.Frame(Subject);
        orbit.Orbit(new Vector2(40f, 0f));
        orbit.ZoomBy(1f);
        var (yaw, zoom) = (orbit.Yaw, orbit.Zoom);

        orbit.Frame(new Bounds(new Vector3(1), new Vector3(3)));

        Assert.Equal(yaw, orbit.Yaw);
        Assert.Equal(zoom, orbit.Zoom);
        Assert.Equal(new Vector3(2), orbit.Pivot);
    }

    static EditorCamera Camera(PreviewOrbit orbit)
    {
        orbit.Frame(Subject);
        var camera = new EditorCamera();
        orbit.Apply(camera, 1.5f);
        return camera;
    }
}
