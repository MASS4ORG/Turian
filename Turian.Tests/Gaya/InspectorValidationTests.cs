namespace Turian.Tests;

/// <summary>A component whose members break their own validation rules until a test fixes them.</summary>
public sealed class ValidatedComponent : Component
{
    /// <summary>Required, so an empty value shows an error.</summary>
    [Required("Pick a name")] public string Named { get; set; } = "";

    /// <summary>Required at warning severity.</summary>
    [Required(InfoBoxType.Warning)] public string Warned { get; set; } = "";

    /// <summary>Invalid while not above zero.</summary>
    [ValidateInput(nameof(IsPositive), "Must be above zero")] public int Count { get; set; } = -1;

    /// <summary>Valid from the start.</summary>
    [ValidateInput(nameof(IsPositive), "Must be above zero")] public int Fine { get; set; } = 5;

    bool IsPositive(int value) => value > 0;
}

/// <summary>Required and validation messages reach the Studio inspector and clear when the value is fixed.</summary>
public sealed class InspectorValidationTests
{
    /// <summary>Each broken rule shows one message row under its field; fixing the values removes them.</summary>
    [Fact]
    public void ValidationMessagesShowUntilTheValueIsFixed()
    {
        var assets = new AssetManager();
        var selection = new NodeInspectorController(assets);
        var input = Substitute.For<IInputHandler>();
        input.MousePosition.Returns(new Vector2(-1, -1));
        var gui = new Gui { Input = input };
        var component = new ValidatedComponent();
        var node = new Node { Name = "probe" };
        node.Components.Add(component);
        selection.Select(node);
        using var panel = new InspectorPanel(selection, assets, new ReferencePicker(null!, null!, null!), null!, null!,
            new InspectorSettings(), null!, null!, null!, null!, null!, null!, null!);
        using var surface = SKSurface.Create(new SKImageInfo(460, 500));
        var font = Font.FromFamilyName("sans-serif", 14);

        InspectorFormsRenderingTests.Frame(gui, surface, font, panel.Render);
        InspectorFormsRenderingTests.Frame(gui, surface, font, panel.Render);
        Assert.Equal(2, Ids().Count(static id => id.EndsWith("/required/error", StringComparison.Ordinal)));
        Assert.Equal(1, Ids().Count(static id => id.EndsWith("/validate-input/error/0", StringComparison.Ordinal)));

        component.Named = "name";
        component.Warned = "warned";
        component.Count = 1;
        InspectorFormsRenderingTests.Frame(gui, surface, font, panel.Render);
        InspectorFormsRenderingTests.Frame(gui, surface, font, panel.Render);
        Assert.DoesNotContain(Ids(), static id => id.Contains("/error", StringComparison.Ordinal));

        List<string> Ids()
        {
            var found = new List<string>();
            void Walk(LayoutNode current)
            {
                found.Add(current.Id);
                foreach (var child in current.Children)
                {
                    Walk(child);
                }
            }

            Walk(gui.RootNode!);
            return found;
        }
    }
}
