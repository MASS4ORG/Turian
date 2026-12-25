namespace Turian.Tests;

/// <summary>Tests for <see cref="CameraMath"/>.</summary>
public class CameraMathTests
{
    static readonly Vector2 Viewport = new(960f, 540f);

    /// <summary>The viewport center casts a ray straight down the camera's forward axis.</summary>
    [Fact]
    public void ScreenPointToRay_ViewportCenter_PointsAlongFront()
    {
        var camera = new EditorCamera { Position = new Vector3(1f, 2f, 3f) };
        var center = new Vector2(Viewport.X / 2f, Viewport.Y / 2f);

        var ray = CameraMath.ScreenPointToRay(camera, center, Viewport);

        Assert.NotNull(ray);
        Assert.True(Vector3.Distance(Vector3.Normalize(ray.Value.Direction), camera.Front) < 1e-3f);
    }

    /// <summary>A perspective camera's rays diverge outward from its position toward the corners.</summary>
    [Fact]
    public void ScreenPointToRay_Perspective_RaysDivergeFromTheCameraPosition()
    {
        var camera = new EditorCamera
        {
            Position = new Vector3(0f, 0f, 0f),
            IsOrthographic = false,
            FieldOfView = 60f * MathF.PI / 180f,
        };
        var topLeft = new Vector2(0f, 0f);
        var bottomRight = new Vector2(Viewport.X, Viewport.Y);

        var rayA = CameraMath.ScreenPointToRay(camera, topLeft, Viewport)!.Value;
        var rayB = CameraMath.ScreenPointToRay(camera, bottomRight, Viewport)!.Value;

        // For a perspective camera every ray originates near the camera position — "near" because
        // the ray's origin is the unprojected near plane, offset from the camera by NearPlane.
        Assert.True(Vector3.Distance(rayA.Origin, camera.Position) < camera.NearPlane * 5f);
        Assert.True(Vector3.Distance(rayB.Origin, camera.Position) < camera.NearPlane * 5f);
        Assert.True(Vector3.Distance(rayA.Direction, rayB.Direction) > 0.1f);
    }

    /// <summary>
    /// An orthographic camera's rays are parallel: unprojecting the camera position alone cannot
    /// express this, which is why the two-depth technique exists.
    /// </summary>
    [Fact]
    public void ScreenPointToRay_Orthographic_RaysAreParallel()
    {
        var camera = new EditorCamera { Position = new Vector3(0f, 0f, -10f), IsOrthographic = true };
        var left = new Vector2(100f, 270f);
        var right = new Vector2(860f, 270f);

        var rayA = CameraMath.ScreenPointToRay(camera, left, Viewport)!.Value;
        var rayB = CameraMath.ScreenPointToRay(camera, right, Viewport)!.Value;

        Assert.True(Vector3.Distance(rayA.Direction, rayB.Direction) < 1e-3f);
        Assert.True(Vector3.Distance(rayA.Origin, rayB.Origin) > 1f);
    }

    /// <summary>World up projects above the pivot and upper screen rays point toward world up.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ProjectionAndPicking_UseYUp(bool sceneCamera, bool orthographic)
    {
        ICamera camera = sceneCamera
            ? new CameraComponent { UsePerspective = !orthographic }
            : new EditorCamera { IsOrthographic = orthographic, Position = new Vector3(0, 0, -5) };
        if (camera is CameraComponent component)
        {
            new Node { Position = new Vector3(0, 0, -5) }.AddComponent(component);
            component.Resize(960, 540);
        }
        else
        {
            ((EditorCamera)camera).Resize(960, 540);
        }

        var center = camera.Project(Vector3.Zero);
        var above = camera.Project(Vector3.UnitY);
        Assert.True(above.Y < center.Y);
        Assert.Equal(center.X, above.X, 5);
        var pixel = (above + Vector2.One) * 0.5f * Viewport;
        var ray = CameraMath.ScreenPointToRay(camera, pixel, Viewport)!.Value;
        var point = ray.Origin + ray.Direction * (-ray.Origin.Z / ray.Direction.Z);
        Assert.True(Vector3.Distance(Vector3.UnitY, point) < 1e-4f);
        Assert.True(CameraMath.ScreenPointToRay(camera, new Vector2(480, 100), Viewport)!.Value.Origin.Y > 0f);
    }

    /// <summary>A zero-area viewport has no rays to cast.</summary>
    [Fact]
    public void ScreenPointToRay_EmptyViewport_ReturnsNull()
    {
        var camera = new EditorCamera();

        Assert.Null(CameraMath.ScreenPointToRay(camera, Vector2.Zero, Vector2.Zero));
    }

    static readonly Vector3[] Box =
    [
        new(-3, 0, -1), new(3, 0, -1), new(-3, 0, 1), new(3, 0, 1),
        new(-3, 2, -1), new(3, 2, -1), new(-3, 2, 1), new(3, 2, 1),
    ];

    /// <summary>Framed points project inside the free area and reach both edges of the tighter axis.</summary>
    [Theory]
    [InlineData(0.1f, 0.3f, 0.6f, 0.4f, 0.5f)]
    [InlineData(0.3f, 0.05f, 0.2f, 0.9f, 0.5f)]
    [InlineData(0f, 0.6f, 1f, 0.15f, 1.8f)]
    public void FramePointsFitsTheFreeArea(float x, float y, float width, float height, float aspect)
    {
        var camera = new CameraComponent { FieldOfViewDegrees = 50 };
        var node = new Node { Name = "Camera" };
        node.AddComponent(camera);
        node.Rotation = new Vector3(40, 160, 0);
        camera.Resize((uint)(aspect * 1000), 1000);

        camera.Position = CameraMath.FramePoints(Box, node.GlobalTransform.Orientation, camera.FieldOfView, aspect,
            new SafeAreaRect(x, y, width, height));

        var screen = Box.Select(point => (camera.Project(point) + Vector2.One) / 2f).ToArray();
        var (left, right) = (screen.Min(static p => p.X), screen.Max(static p => p.X));
        var (top, bottom) = (screen.Min(static p => p.Y), screen.Max(static p => p.Y));
        const float slack = 1e-3f;
        Assert.InRange(left, x - slack, x + width);
        Assert.InRange(right, x, x + width + slack);
        Assert.InRange(top, y - slack, y + height);
        Assert.InRange(bottom, y, y + height + slack);
        Assert.True((MathF.Abs(left - x) < slack && MathF.Abs(right - x - width) < slack)
            || (MathF.Abs(top - y) < slack && MathF.Abs(bottom - y - height) < slack));
    }

    /// <summary>Framing nothing, or into nothing, is rejected.</summary>
    [Fact]
    public void FramePointsRejectsInvalidArguments()
    {
        var area = new SafeAreaRect(0, 0, 1, 1);
        Assert.Throws<ArgumentException>(() => CameraMath.FramePoints([], Quaternion.Identity, 1, 1, area));
        Assert.Throws<ArgumentException>(() =>
            CameraMath.FramePoints(Box, Quaternion.Identity, 1, 1, area with { Width = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => CameraMath.FramePoints(Box, Quaternion.Identity, 0, 1, area));
        Assert.Throws<ArgumentOutOfRangeException>(() => CameraMath.FramePoints(Box, Quaternion.Identity, 1, 0, area));
    }
}
