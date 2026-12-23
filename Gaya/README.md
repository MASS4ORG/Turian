# Gaya

Gaya is a plugin-driven desktop workbench built on [Guinevere](https://github.com/MASS4ORG/Guinevere).
The shell knows nothing about what it is editing: panels, commands, menus, key bindings and chrome all
arrive from plugins, so the same host can be a game studio, a code editor or a 3D modeller depending on
which plugins are loaded.

| Assembly | NuGet package | Referenced by |
| --- | --- | --- |
| `Gaya.Attributes` | `MASS4.Gaya.Attributes` | settings metadata without a UI dependency; included transitively by the SDK |
| `Gaya.Sdk` | `MASS4.Gaya.Sdk` | plugins — the contract, and the only Gaya assembly a plugin needs |
| `MASS4.Bricks` | `MASS4.Bricks` | hosts, engines and stores — brick manifests, sources, resolution, the shared store and registries |
| `Gaya.Host` | — | the application shell — plugin activation, workbench, docking, layout persistence |
| `Gaya.App` | — | the `gaya` executable — the window, launch arguments and headless render modes around `Gaya.Host` |

The workbench and Bricks panel assemblies are distributed as DLLs with the application.

`Packages/` holds the built-in bricks, Git and the text editor. A publish puts them in `gaya-packages/` beside the application; a local build loads them from this folder. They are on by default, and the Bricks panel turns them off.

A plugin is a class carrying `[Plugin(id, displayName)]` and implementing `IPlugin`:

```csharp
[Plugin("com.example.notes", "Notes")]
public sealed class NotesPlugin : IPlugin
{
    public void Configure(IPluginContext ctx)
    {
        ctx.Services.AddSingleton<NoteStore>();
        ctx.Panels.Register(new PanelDescriptor("notes.list", "Notes", PanelPlacement.Right,
            services => new NotesPanel(services.GetRequiredService<NoteStore>())));
        ctx.Commands.Register(new CommandDescriptor("notes.new", "Notes: New Note",
            services => services.GetRequiredService<NoteStore>().Add()));
        ctx.Menus.Add(new MenuItemDescriptor(MenuIds.File, "notes.new"));
    }
}
```

`Gaya.Plugin.Turian` in the [Turian](https://github.com/MASS4ORG/Turian) repository is the reference
implementation. The full contract — lifecycle, every registry, versioning policy and the boundary rules —
is documented in [`docs/decisions/Gaya-Platform.md`](https://github.com/MASS4ORG/Turian/blob/main/docs/decisions/Gaya-Platform.md).

Gaya lives in the Turian repository for now and ships on Turian's version (also for now). It does not reference
Turian in any direction; that boundary is enforced by a test.

## Building

This folder builds on its own: `Directory.Build.props`, `Directory.Build.targets`, `.editorconfig`, `global.json` and `CodeCoverage.runsettings` here are the only build configuration it reads, and `Gaya.slnx` lists every project. `dotnet build Gaya.slnx -p:NoLocalPackages=true` builds against the published Guinevere packages (`GuinevereVersion` in `Directory.Build.props`, floating `7.*`), and `dotnet test` in `Gaya.Tests` runs the tests. To build against a local Guinevere checkout, copy `Directory.Build.local.props.sample` to `Directory.Build.local.props` (ignored by git) and adjust the path; packing or publishing against a local checkout is refused or warned about. The published-package build needs a Guinevere release that contains every API the sources use, so it fails until that release exists.

Run the application with `dotnet run --project Gaya.App -- <folder>`; editing needs an editor brick installed in the studio manifest.

## Settings

`Gaya.EditorSettingAttribute` is the sole configuration source for built-in and user-defined settings pages. The class declares its category, stable storage id, description, order, scope, workspace flag and hidden state; member attributes declare option labels and descriptions. Registration supplies the live instance and restores its persisted values.

```csharp
[Gaya.EditorSetting("General/Performance", Id = "example.performance")]
public sealed class PerformanceSettings
{
    [Gaya.EditorSetting("Cap FPS")]
    public int CapFps { get; set; } = 60;
}

// During plugin configuration:
var preferences = new PerformanceSettings();
ctx.Services.AddSingleton(preferences);
ctx.Settings.Register(preferences);
```

An omitted `Id` derives the storage key from the type's full name. Keep an explicit id stable when renaming a settings type; changing its category does not change that key. `Workspace = true` sets the default scope for direct edits, and `Hidden = true` persists a page without listing it in Settings. Turian discovers annotated user classes with public parameterless constructors after compilation and registers them through this same API.

### Scopes

Every visible setting is available in Global, Workspace and Personal Workspace. Each member resolves independently from the highest scope that holds it; otherwise it inherits from the next lower scope, ending at the default declared by the class. Pages that explicitly declare the legacy Studio scope also read it below Global.

| Scope (low → high) | File | Shared |
| --- | --- | --- |
| Studio (`SettingsScope.Studio`, legacy) | `~/.gaya/studio.json` | Defaults for every project of this user on this machine |
| Global (`SettingsScope.User`) | `~/.gaya/settings.json` | Follows the user across projects |
| Workspace (`SettingsScope.Workspace`) | `<project>/.gaya/settings.json` | Committed with the project |
| Personal Workspace (`SettingsScope.Personal`) | `~/.gaya/projects/<project id>/settings.json` | This user's values for one project; never inside the project, so never committed and unaffected by `git clean` |

`~` is the user's profile folder on every OS (`%USERPROFILE%` on Windows), and `GAYA_CONFIG_HOME` relocates `~/.gaya`. The personal files are keyed by the project's identity, a GUID the host is given through `IEditorSettings.BindPersonal`, not by its path, so renaming or moving the project folder keeps them. Turian passes the `Id` of `Assets/Project.dataasset`; a project without one has no personal scope, and `HasPersonal` is false. A copied or template-made project keeps the original's identity, and so its personal values, until `turian-cli new-identity <project>` gives it its own; nothing detects a copy by itself, because a git worktree or second clone of the same repository is legitimately the same project. Only a GUID is accepted as an identity, so it cannot name a directory outside the personal root. A missing file in any scope simply holds nothing.

Every visible page appears at each level. The selected level displays its own override or the value inherited from the levels below it. Editing writes an override at the selected level; reverting removes only that override. The live settings instance uses the highest available override.

`Scope` sets the home scope for direct changes to the live instance when no scope already holds the changed member. `Scopes` can additionally enable the legacy Studio layer. Hidden pages keep their declared scopes and do not appear in Settings. For explicit control, `IEditorSettings` offers `Write`, `Copy`, `Move` and `Reset`, each taking a scope and returning a `SettingsChange` that reports whether it worked and which scope the member now resolves from. `ScopesHolding` and `TryRead` expose the layers beneath the winner.

A running host notices when another process, such as a command-line tool, changes a scope's file: `EditorSettings.Flush`, called once a frame, checks the files about once a second (`ExternalChangeInterval`), writes pending edits first, and then applies the new values with no restart. Headless tools use the same file engine through `Gaya.Storage.SettingsFile` and `SettingsPaths`, a neutral assembly with no dependencies beyond the framework, which carry the atomic write, backup, case-insensitive members and delete-when-empty rules, so a scope's file behaves the same whoever writes it.

A plugin can draw one member itself when no form control fits its value: implement `ISettingsFieldEditor` and register it with `ISettingsFieldEditors.Register(pageId, member, editor)`. The panel still draws the title, the scope controls and the description, and hands the editor a `SettingsFieldContext` to read the member and store a new value. A value that must always come from one scope, such as an editor with its executable and options, should be one member holding an immutable record so it never mixes scopes.

Brick scopes are a separate concept: a Studio-only Brick can never become a project dependency, and the resolver refuses one that a project, or a project Brick, asks for.

## Panel headers

A panel implements `Render` for its body and optionally `RenderHeader` for widgets in its dock group's remaining tab-strip space. Gaya invokes both on the same panel instance in both Guinevere passes. The header can contain menus, lock buttons, multiple controls or custom widgets; ordinary child layout uses the available area automatically.

```csharp
public sealed class NotesPanel : IPanel
{
    public void Render(Gui gui) => gui.DrawText("Notes");

    public void RenderHeader(Gui gui, PanelHeaderContext context)
    {
        using (gui.Node().Expand().Direction(Axis.Horizontal).Enter())
            gui.DrawText("Header widgets");
    }
}
```

`PanelHeaderContext` supplies the panel instance id, translated title, available screen-space rectangle, focus state and host services. The build pass's rectangle comes from the preceding layout; use normal layout nodes for measuring widgets and handle input only during `Pass2Render`. Header clicks focus the panel for scoped shortcuts. Inactive tabs do not render their headers, and panel disposal also releases header-owned state. An annotated Turian user panel implementing `IPanel` uses these rendering methods; reference Gaya.Sdk and Guinevere from an editor-only assembly for custom rendering. Plain annotated objects continue to use reflected forms.

A panel keeps its own options behind the menu button of its header: draw it with `TabMenu.Button`. A settings page that only applies to some workspaces passes a condition to `ISettingsRegistry.Register`; the settings panel lists the page while the condition holds.

## Editor services

Bricks that edit text or talk to language tools meet only through `Gaya.Sdk`, never through each other's assemblies.

- Documents: a brick contributes `IWorkspaceDocumentKind` through dependency injection and opens an `IWorkspaceDocument` per source, recording its edits in the `IDocumentHistory` of its `DocumentOpenContext`. A document that shows text also implements `INavigableDocument` so a caller can reveal a 1-based line and column.
- `ISourceOpener` opens a file at a position, in a document kind that claims it or elsewhere otherwise; panels that link to code use it instead of deciding where code opens.
- `IWorkspaceContext` holds the open folder and well-known properties such as `WorkspaceProperties.DotnetSolution`, and raises `Changed` when either differs. The host registers a default and the code that knows what is open sets it through `IWorkspaceContextWriter`.
- `IOpenFiles` names the open files. The host closes them when another folder opens and restores the files that folder had; an application whose workspace kind sets `ReplacesDocuments` remembers its own documents instead.
- `ILanguageServerCatalog` and `IDebugAdapterCatalog` collect the `LanguageServerDefinition` and `DebugAdapterDefinition` objects bricks register, by id, so the brick that runs a server or adapter finds what another brick offers. Registering an id again replaces it, and disposing a registration removes only what it added.

## API migration

- Replace `IWorkspaceDocument`, `IWorkspaceDocumentKind`, `DocumentOpenContext`, `IDocumentHistory` and `DocumentSaveResult` from `Turian.Editor.Core` with the types of the same names in `Gaya.Sdk`. `DocumentOpenContext.AssetId` (a `Guid`) is now the string `DocumentId`; a Turian asset passes its GUID in the default `D` format.
- Register color themes as `.pss` sheets with `IThemeService.Register(ThemeSource)`, and read their compiled colors and metrics from `IThemeService.Current`. The C# theme record and its registration overload have been removed.
- Replace `MASS4.Attributes.EditorSettingAttribute` with `Gaya.EditorSettingAttribute` from `MASS4.Gaya.Attributes`. Use `[Gaya.EditorSetting(...)]` when importing both namespaces; regenerated Turian user projects provide an alias for `[EditorSetting]`.
- Move settings page ids, paths, descriptions, order, scope and visibility into the class attribute. Replace `settings.Register(new SettingsPageDescriptor(...))` with `settings.Register(instance)`; descriptors expose read-only metadata derived from that instance. Preserve each existing id to retain preferences.
- Move `TabStripChromeDescriptor` contributions into the panel's `RenderHeader` method. The tab-strip registry and `IPluginContext.TabStripChrome` have been removed. Keep application-wide chrome contributions on `IPluginContext.Chrome`.
- Replace `Gaya.Packages` with `MASS4.Bricks`: the namespace, the assembly (`MASS4.Bricks.dll`) and the NuGet package. Rebuild precast bricks compiled against `Gaya.Packages.dll`.
- Recompile plugins and user scripts against the updated Gaya assemblies. These changes require a major release under the release policy.
