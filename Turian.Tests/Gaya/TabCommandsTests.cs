namespace Turian.Tests;

/// <summary>The keys that step through the studio's tabs and close them.</summary>
[Collection(SerialTests.Name)]
public sealed class TabCommandsTests : IDisposable
{
    readonly DocumentProject project = new();

    /// <inheritdoc />
    public void Dispose() => project.Dispose();

    /// <summary>
    /// Both commands go around the strip, from text fields and terminals too, once there are two tabs.
    /// </summary>
    [Fact]
    public void TheTabCommandsStepAroundTheStrip()
    {
        var (commands, bindings) = Registered();
        var next = commands[ShellCommands.NextDocument];
        var previous = commands[ShellCommands.PreviousDocument];
        using var services = new ServiceCollection().AddSingleton(project.Workspace).BuildServiceProvider();
        var first = project.OpenFake("first").Tab;
        Assert.False(next.CanExecute!(services));

        var last = project.OpenFake("last").Tab;
        Assert.True(next.CanExecute!(services));
        next.Execute(services);
        Assert.Same(first, project.Workspace.Active);
        previous.Execute(services);
        Assert.Same(last, project.Workspace.Active);

        var steps = bindings.Where(static binding => binding.Stroke.Key == GKey.Tab).ToList();
        Assert.Equal(2, steps.Count);
        Assert.All(steps,
            static binding => Assert.True(binding is { WorksInTextInput: true, WorksInRawInput: true }));
    }

    /// <summary>Ctrl+W closes a tab from a text field too, Ctrl+X stays a cut there; unsaved edits are asked about.</summary>
    [Theory]
    [InlineData(GKey.W, true)]
    [InlineData(GKey.X, false)]
    public void AKeyClosesTheActiveTab(GKey key, bool inTextInput)
    {
        var (commands, bindings) = Registered();
        var binding = Assert.Single(bindings, binding => binding.Stroke == new KeyStroke(key, KeyModifiers.Ctrl));
        Assert.Equal(inTextInput, binding.WorksInTextInput);
        var close = commands[binding.CommandId];
        var localization = new StudioLocalization();
        using var services = new ServiceCollection().AddSingleton(project.Workspace).AddSingleton(localization)
            .AddSingleton(new UnsavedChangesDialogChrome(localization)).BuildServiceProvider();
        Assert.False(close.CanExecute!(services));

        var (dirty, document) = project.OpenFake("dirty");
        document.Edit();
        project.OpenFake("clean");
        close.Execute(services);
        Assert.Same(dirty, Assert.Single(project.Workspace.Documents));

        close.Execute(services);
        Assert.Same(dirty, Assert.Single(project.Workspace.Documents));
    }

    static (Dictionary<string, CommandDescriptor> Commands, List<KeyBinding> Bindings) Registered()
    {
        var context = Substitute.For<IPluginContext>();
        TabCommands.Register(context);
        return (context.Commands.ReceivedCalls().Select(static call => (CommandDescriptor)call.GetArguments()[0]!)
                .ToDictionary(static command => command.Id),
            [.. context.Shortcuts.ReceivedCalls().Select(static call => (KeyBinding)call.GetArguments()[0]!)]);
    }
}
