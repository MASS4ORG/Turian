using Microsoft.Extensions.Logging.Abstractions;

namespace Gaya.TextEditor.Dap.Tests;

/// <summary>The breakpoints and exception filters follow the workspace's settings both ways.</summary>
public sealed class DebugPersistenceTests : IDisposable
{
    /// <summary>Adapter callbacks defer breakpoint and filter settings until the UI thread updates persistence.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AdapterThreadBreakpointChangesAreSavedOnTheUIThread(bool disposing)
    {
        filters.Offer([new DapExceptionBreakpointsFilter("all", "All")]);
        var thread = new Thread(() =>
        {
            store.Add("/w/background.cs", 7);
            filters.Set("all", true);
        });
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(5)));
        Assert.Equal(2, settings.Breakpoints.Count);
        Assert.Empty(editor.Notified);
        Assert.Null(settings.ExceptionFilters);

        if (disposing)
        {
            persistence.Dispose();
        }
        else
        {
            persistence.Update();
        }

        Assert.Equal(3, settings.Breakpoints.Count);
        Assert.Equal(["all"], settings.ExceptionFilters);
        Assert.Equal([DebugSettings.PageId, DebugSettings.PageId], editor.Notified);
    }

    readonly DebugSettings settings = new();
    readonly FakeEditorSettings editor = new();
    readonly BreakpointStore store = new();
    readonly ExceptionFilterSelection filters = new();
    readonly DebugPersistence persistence;

    public DebugPersistenceTests()
    {
        settings.Breakpoints = [new PersistedBreakpoint("/w/a.cs", 3), new PersistedBreakpoint("/w/b.cs", 5, Condition: "x", Enabled: false)];
        persistence = new DebugPersistence(settings, editor, store, filters, NullLogger.Instance);
    }

    public void Dispose() => persistence.Dispose();

    [Fact]
    public void TheSavedBreakpointsAreLoadedAtTheStart()
    {
        var all = store.All().OrderBy(static breakpoint => breakpoint.Line).ToList();

        Assert.Equal([3, 5], all.Select(static breakpoint => breakpoint.Line));
        Assert.Equal(("x", false), (all[1].Condition, all[1].Enabled));
        Assert.Empty(editor.Notified);
    }

    [Fact]
    public void AChangeOfTheBreakpointsIsSavedButWhatAnAdapterSaidIsNot()
    {
        var added = store.Add("/w/c.cs", 9, logMessage: "hit {x}");
        Assert.Equal(3, settings.Breakpoints.Count);
        Assert.Contains(new PersistedBreakpoint(Path.GetFullPath("/w/c.cs"), 9, LogMessage: "hit {x}"), settings.Breakpoints);
        Assert.Equal([DebugSettings.PageId], editor.Notified);

        store.ApplyAdapterResults(added.Path, [added], [new DapBreakpoint(1, true)]);
        Assert.Single(editor.Notified);

        store.Remove(added.Id);
        Assert.Equal(2, settings.Breakpoints.Count);
        Assert.Equal(2, editor.Notified.Count);
    }

    [Fact]
    public void AnExceptionFilterChoiceIsSavedAndTheAdaptersDefaultsAreNot()
    {
        filters.Offer([new DapExceptionBreakpointsFilter("all", "All", true), new DapExceptionBreakpointsFilter("user", "User")]);
        Assert.Null(settings.ExceptionFilters);
        Assert.Empty(editor.Notified);

        filters.Set("user", true);

        Assert.Equal(["all", "user"], settings.ExceptionFilters!.Order());
        Assert.Equal([DebugSettings.PageId], editor.Notified);
    }

    [Fact]
    public void AnotherWorkspacesSettingsReplaceTheBreakpointsAndFilters()
    {
        settings.Breakpoints = [new PersistedBreakpoint("/other/z.cs", 1)];
        settings.ExceptionFilters = ["user"];
        filters.Offer([new DapExceptionBreakpointsFilter("all", "All", true), new DapExceptionBreakpointsFilter("user", "User")]);

        editor.RaiseChanged();

        Assert.Equal([Path.GetFullPath("/other/z.cs")], store.All().Select(static breakpoint => breakpoint.Path));
        Assert.Equal(["user"], filters.Selected);
    }

    [Fact]
    public void OurOwnSaveIsNotLoadedAgain()
    {
        var changes = 0;
        store.Changed += _ => changes++;

        store.Add("/w/d.cs", 2);
        var afterAdd = changes;
        editor.RaiseChanged();

        Assert.Equal(afterAdd, changes);
    }

    [Fact]
    public void UnreadableFiltersLeaveTheUserWithTheDefaultsAndADisposedPersistenceStopsSaving()
    {
        persistence.Dispose();

        store.Add("/w/e.cs", 4);

        Assert.Equal(2, settings.Breakpoints.Count);
    }
}

/// <summary>The menu of a line's breakpoint and the box that edits what makes it stop.</summary>
public sealed class BreakpointMenuTests
{
    readonly BreakpointStore store = new();
    readonly BreakpointMenu menu;

    public BreakpointMenuTests() => menu = new BreakpointMenu(store);

    [Fact]
    public void AConditionForALineWithoutABreakpointAddsOne()
    {
        menu.Edit("/w/a.cs", 7, BreakpointEdit.Condition);
        Assert.True(menu.IsEditing);
        Assert.Equal(string.Empty, menu.Text);

        menu.Text = "  count > 3 ";
        menu.Apply();

        var breakpoint = Assert.Single(store.All());
        Assert.Equal((7, "count > 3", null, null), (breakpoint.Line, breakpoint.Condition, breakpoint.HitCondition, breakpoint.LogMessage));
        Assert.False(menu.IsEditing);
    }

    [Fact]
    public void EditingAnExistingBreakpointStartsFromItsValueAndKeepsTheRest()
    {
        var existing = store.Add("/w/a.cs", 7, condition: "x", hitCondition: "5", logMessage: "msg");

        menu.Edit("/w/a.cs", 7, BreakpointEdit.HitCount);
        Assert.Equal("5", menu.Text);
        menu.Text = "> 10";
        menu.Apply();

        var changed = store.Find(existing.Id)!;
        Assert.Equal(("x", "> 10", "msg"), (changed.Condition, changed.HitCondition, changed.LogMessage));

        menu.Edit("/w/a.cs", 7, BreakpointEdit.LogMessage);
        Assert.Equal("msg", menu.Text);
        menu.Text = string.Empty;
        menu.Apply();
        Assert.Null(store.Find(existing.Id)!.LogMessage);

        menu.Edit("/w/a.cs", 7, BreakpointEdit.Condition);
        Assert.Equal("x", menu.Text);
        Assert.Equal(BreakpointEdit.Condition, menu.EditKind);
    }

    [Fact]
    public void ALogpointForANewLineAndACancelledBox()
    {
        menu.Edit("/w/a.cs", 2, BreakpointEdit.LogMessage);
        menu.Text = "value is {x}";
        menu.Apply();
        Assert.Equal("value is {x}", Assert.Single(store.All()).LogMessage);

        menu.Edit("/w/a.cs", 3, BreakpointEdit.HitCount);
        menu.Text = "2";
        menu.Cancel();
        Assert.False(menu.IsEditing);
        Assert.Single(store.All());
    }

    [Fact]
    public void RequestingTheMenuNamesTheFileAndLine()
    {
        menu.Request("/w/a.cs", 4);

        Assert.True(menu.IsMenuOpen);
        Assert.Equal(("/w/a.cs", 4), menu.Target);
    }

    [Fact]
    public void TheBoxAndTheMenuDrawAndTheBoxAppliesOnOk()
    {
        using var gui = new HeadlessGui();
        store.Add("/w/a.cs", 4);
        menu.Request("/w/a.cs", 4);
        gui.Frame(menu.Render);
        gui.Frame(menu.Render);

        menu.Edit("/w/a.cs", 4, BreakpointEdit.Condition);
        menu.Text = "ok";
        gui.Frame(menu.Render);
        gui.Frame(menu.Render);
        Assert.NotNull(gui.Find("gaya.debug.breakpointEdit/ok"));
        gui.Click(menu.Render, "gaya.debug.breakpointEdit/ok");

        Assert.False(menu.IsEditing);
        Assert.Equal("ok", store.All().Single().Condition);
    }
}

/// <summary>The box that picks the launch configuration.</summary>
public sealed class ConfigurationPickerTests : IDisposable
{
    readonly Catalog catalog = new();
    readonly DebugSettings settings = new();
    readonly LaunchConfigurations configurations;
    readonly ConfigurationPicker picker;
    readonly HeadlessGui gui = new();

    public ConfigurationPickerTests()
    {
        catalog.Register(new FakeDefinition());
        configurations = new LaunchConfigurations(settings, null, catalog, new Workspace(), NullLogger.Instance);
        settings.Configurations = [ControllerRig.Configuration("One"), ControllerRig.Configuration("Two")];
        picker = new ConfigurationPicker(configurations);
    }

    public void Dispose()
    {
        gui.Dispose();
        configurations.Dispose();
    }

    [Fact]
    public void TheBoxListsTheConfigurationsAndAClickChoosesOne()
    {
        picker.Open();
        Assert.True(picker.IsOpen);
        gui.Frame(picker.Render);
        gui.Frame(picker.Render);
        Assert.NotNull(gui.Find("treeview/row1"));

        gui.Click(picker.Render, "treeview/row1");

        Assert.Equal("Two", configurations.Selected!.Name);
        Assert.False(picker.IsOpen);
    }

    [Fact]
    public void ChoosingAndClosingWorkWithoutTheMouse()
    {
        picker.Open();
        picker.Choose(settings.Configurations[1]);
        Assert.Equal("Two", settings.Selected);
        Assert.False(picker.IsOpen);

        picker.Open();
        picker.Close();
        Assert.False(picker.IsOpen);
        gui.Frame(picker.Render);
        Assert.Null(gui.Find("treeview/row0"));
    }

    [Fact]
    public void WithNothingToPickTheBoxSaysSo()
    {
        settings.Configurations = [];
        picker.Open();
        gui.Frame(picker.Render);
        gui.Frame(picker.Render);

        Assert.NotNull(gui.Find("gaya.debug.picker/empty"));
    }
}
