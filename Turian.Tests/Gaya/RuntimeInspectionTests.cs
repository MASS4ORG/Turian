using System.Threading.Channels;
using Turian.Editor.Core.Play;

namespace Turian.Tests;

/// <summary>Exercises runtime hierarchy and Inspector widgets using copied worker data.</summary>
public sealed class RuntimeInspectionTests
{
    sealed class ProbeComponent : Component
    {
        public int Count { get; set; } = 5;
        public bool ShowHud { get; set; } = true;
        public AssetReference<Prefab> Document { get; set; } = new();
        public List<int> Entries { get; set; } = [1, 2];
    }

    sealed class Harness : IDisposable
    {
        readonly SKSurface surface = SKSurface.Create(new SKImageInfo(640, 800));
        readonly Font font = Font.FromFamilyName("sans-serif", 14);
        readonly IInputHandler input = Substitute.For<IInputHandler>();
        readonly Type messageType;
        readonly object channel;
        internal readonly Gui Gui;
        internal readonly StudioPlayProcessSession Session;
        internal readonly RuntimeInspection Inspection;
        internal readonly Node Root;
        internal readonly ProbeComponent Component;
        internal readonly Guid SessionId = Guid.NewGuid();

        internal Harness()
        {
            input.MousePosition.Returns(new Vector2(-1));
            input.GetTypedCharacters().Returns("");
            Gui = new Gui { Input = input };
            Session = new StudioPlayProcessSession(null, NullLogger<StudioPlayProcessSession>.Instance);
            Root = new Node { Name = "Runtime root" };
            Component = new ProbeComponent();
            Root.AddComponent(Component);
            var child = new Node { Name = "Runtime child", Parent = Root };
            Root.Children.Add(child);
            SetSessionField("sessionId", SessionId);
            SetSessionField("<PlayingDocumentId>k__BackingField", "runtime-doc");
            SetSessionField("<IsReady>k__BackingField", false);

            var fakeProcess = (PlayProcessSupervisor)RuntimeHelpers.GetUninitializedObject(typeof(PlayProcessSupervisor));
            typeof(PlayProcessSupervisor).GetField("completion", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(fakeProcess, new TaskCompletionSource<PlayProcessExit>().Task);
            // Uninitialized objects skip field initializers, so the running flag must be set explicitly.
            typeof(PlayProcessSupervisor).GetField("running", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(fakeProcess, true);
            SetSessionField("process", fakeProcess);
            SetSessionField("playing", true);

            var controlsField = typeof(StudioPlayProcessSession).GetField("controls", BindingFlags.Instance |
                BindingFlags.NonPublic)!;
            messageType = controlsField.FieldType.GenericTypeArguments[0];
            channel = typeof(Channel).GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Single(static method => method.Name == nameof(Channel.CreateUnbounded) && method.IsGenericMethodDefinition &&
                    method.GetParameters() is [{ ParameterType: var parameterType }] &&
                    parameterType == typeof(UnboundedChannelOptions))
                .MakeGenericMethod(messageType).Invoke(null, [new UnboundedChannelOptions()])!;
            controlsField.SetValue(Session, channel);
            Inspection = new RuntimeInspection(Session);
            UpdateResult(PlayRuntimeState.Capture(Root, 8));
        }

        internal void UpdateResult(PlayRuntimeSnapshot snapshot, bool accepted = true)
        {
            UpdateResult(new PlayRuntimeResult(accepted, accepted ? null : "Stale runtime edit.", snapshot));
        }

        internal void UpdateResult(PlayRuntimeResult result)
        {
            SetSessionField("runtimeResult", result);
            SetSessionField("runtimeError", result.Accepted ? null : result.Error);
        }

        internal void Frame(Action<Gui> draw)
        {
            InspectorFormsRenderingTests.Frame(Gui, surface, font, draw);
        }

        internal void ClickTree(LayoutNode node)
        {
            input.MousePosition.Returns(new Vector2(node.Rect.X + 150, node.Rect.Y + node.Rect.H / 2));
            input.IsMouseButtonPressed(GMouseButton.Left).Returns(true);
            input.IsMouseButtonDown(GMouseButton.Left).Returns(true);
            Frame(gui => Inspection.RenderTree(gui, "runtime-doc"));
            input.IsMouseButtonPressed(GMouseButton.Left).Returns(false);
            input.IsMouseButtonDown(GMouseButton.Left).Returns(false);
            Frame(gui => Inspection.RenderTree(gui, "runtime-doc"));
        }

        internal void ClickInspector(LayoutNode node)
        {
            input.MousePosition.Returns(new Vector2(node.Rect.X + node.Rect.W / 2, node.Rect.Y + node.Rect.H / 2));
            input.IsMouseButtonPressed(GMouseButton.Left).Returns(true);
            input.IsMouseButtonDown(GMouseButton.Left).Returns(true);
            Frame(gui => Inspection.RenderInspector(gui, "runtime-doc"));
            input.IsMouseButtonPressed(GMouseButton.Left).Returns(false);
            input.IsMouseButtonDown(GMouseButton.Left).Returns(false);
            Frame(gui => Inspection.RenderInspector(gui, "runtime-doc"));
        }

        internal object ReadControl()
        {
            var reader = typeof(Channel<>).MakeGenericType(messageType).GetProperty("Reader")!.GetValue(channel)!;
            var tryRead = reader.GetType().GetMethod("TryRead")!;
            var arguments = new object?[] { null };
            Assert.True((bool)tryRead.Invoke(reader, arguments)!);
            return arguments[0]!;
        }

        void SetSessionField(string name, object? value) =>
            typeof(StudioPlayProcessSession).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(Session, value);

        public void Dispose()
        {
            surface.Dispose();
        }
    }

    /// <summary>The runtime Inspector draws typed fields whose edits carry the observed worker revision.</summary>
    [Fact]
    public void RuntimeWidgetsRefreshAndSendRevisionCheckedEdit()
    {
        using var host = new Harness();
        host.Frame(gui => host.Inspection.RenderTree(gui, "runtime-doc"));
        var rootRow = FindTreeRow(host.Gui.RootNode!, host.Root.Id, 0);
        host.ClickTree(rootRow);
        host.Frame(gui => host.Inspection.RenderInspector(gui, "runtime-doc"));
        var form = $"runtime/inspector/{host.Root.Id:N}";
        var component = $"{form}/{host.Component.Id:N}/s0";
        var nodes = Descendants(host.Gui.RootNode!).ToArray();
        Assert.Contains(nodes, node => node.Id == $"{form}/body/f0/a0");
        Assert.Contains(nodes, node => node.Id == $"{component}/f0/num");
        Assert.Contains(nodes, node => node.Id == $"{component}/f2/editor");
        Assert.Contains(nodes, node => node.Id == $"{component}/f3/editor");
        var showHud = nodes.Single(node => node.Id == $"{component}/f1/editor");
        host.ClickInspector(showHud.Children[0]);

        var message = host.ReadControl();
        Assert.Equal("runtime-edit", messageTypeValue(message, "Kind"));
        Assert.Equal(8L, messageTypeValue(message, "ExpectedSceneRevision"));
        Assert.Equal(host.Root.Id, messageTypeValue(message, "ObjectId"));
        Assert.Equal(host.Component.Id, messageTypeValue(message, "ComponentId"));
        Assert.Equal(nameof(ProbeComponent.ShowHud), messageTypeValue(message, "Member"));
        Assert.Equal("false", messageTypeValue(message, "JsonValue"));

        var stale = new PlayRuntimeCommand(host.SessionId, 0, 1,
            (long)messageTypeValue(message, "ExpectedSceneRevision")!,
            (long)messageTypeValue(message, "Sequence")!, host.Root.Id, host.Component.Id,
            nameof(ProbeComponent.ShowHud), (string)messageTypeValue(message, "JsonValue")!);
        var staleResult = PlayRuntimeState.Apply(host.Root, 10, stale, out var currentRevision);
        Assert.False(staleResult.Accepted);
        Assert.Equal(10, currentRevision);
        Assert.True(host.Component.ShowHud);
        host.UpdateResult(staleResult);
        host.Frame(gui => host.Inspection.RenderInspector(gui, "runtime-doc"));
        Assert.Contains(Descendants(host.Gui.RootNode!), node => node.Id == "runtime/inspector/error");
        Assert.Equal(10, typeof(RuntimeInspection).GetField("frameResult", BindingFlags.Instance |
            BindingFlags.NonPublic)!.GetValue(host.Inspection) is PlayRuntimeResult result
            ? result.Snapshot.SceneRevision : -1);

        static object? messageTypeValue(object value, string name) =>
            value.GetType().GetProperty(name)!.GetValue(value);
    }

    /// <summary>The Inspector shows a runtime node only once one is picked; an editor selection takes it back.</summary>
    [Fact]
    public void InspectorFollowsTheEditorUntilARuntimeNodeIsPicked()
    {
        using var host = new Harness();
        var beforePick = true;
        host.Frame(gui => beforePick = host.Inspection.RenderInspector(gui, "runtime-doc"));
        Assert.False(beforePick);

        host.Frame(gui => host.Inspection.RenderTree(gui, "runtime-doc"));
        host.ClickTree(FindTreeRow(host.Gui.RootNode!, host.Root.Id, 0));
        var picked = false;
        host.Frame(gui => picked = host.Inspection.RenderInspector(gui, "runtime-doc"));
        Assert.True(picked);

        host.Inspection.ClearSelection();
        var afterEditorSelection = true;
        host.Frame(gui => afterEditorSelection = host.Inspection.RenderInspector(gui, "runtime-doc"));
        Assert.False(afterEditorSelection);
    }

    static IEnumerable<LayoutNode> Descendants(LayoutNode node) =>
        new[] { node }.Concat(node.Children.SelectMany(Descendants));

    static LayoutNode FindTreeRow(LayoutNode root, Guid nodeId, int row)
    {
        var nodes = Descendants(root).ToArray();
        return nodes.FirstOrDefault(node => node.Id.Contains(nodeId.ToString("N"), StringComparison.OrdinalIgnoreCase))
            ?? nodes.FirstOrDefault(node => node.Id == $"treeview/row{row}")
            ?? throw new Xunit.Sdk.XunitException($"Could not find tree row for {nodeId}; layout IDs: " +
                string.Join(", ", nodes.Select(static node => node.Id)));
    }
}
