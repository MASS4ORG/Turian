namespace Turian.Tests;

/// <summary>The state and actions behind the Bricks panel.</summary>
public sealed class BricksControllerTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), $"turian-bricks-controller-{Guid.NewGuid():N}");
    readonly string project;
    readonly IBrickApplier applier = Substitute.For<IBrickApplier>();
    readonly SettingsService settings = new();
    readonly BackgroundTaskManager backgroundTasks = new();
    readonly BricksController controller;

    const string Rules = "user.mateo.rules";

    /// <summary>Opens a scaffolded project, which installs the default built-in bricks.</summary>
    public BricksControllerTests()
    {
        project = new ProjectBootstrapper().CreateAsync(Path.Combine(root, "game")).GetAwaiter().GetResult()!;
        settings.Set(new AppSettings { Title = "Game", ProjectAbsoluteDir = project });
        controller = TestBricks.Controller(settings, new BackgroundTaskRunner(backgroundTasks, NullLogger.Instance),
            applier);
        controller.Store = new PackageStore(Path.Combine(root, "store"));
    }

    /// <summary>Project workspaces accept Studio-only bricks when resolving project packages.</summary>
    [Fact]
    public void ProjectWorkspaceAcceptsStudioOnlyBricks()
    {
        var workspace = new ProjectBrickWorkspace(project);
        var manifest = new PackageManifest { Name = "com.acme.tool", Scopes = [PackageScope.Studio] };

        Assert.True(workspace.Accepts(manifest));
    }

    /// <summary>Makes a source brick beside the project, installed from its folder.</summary>
    string RulesSource()
    {
        var folder = Path.Combine(root, "fixtures", Rules);
        return $"file:{(Directory.Exists(folder) ? folder : BrickService.New(Path.Combine(root, "fixtures"), Rules))}";
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(root, recursive: true);
    }

    /// <summary>Refreshing lists what the project installs, with how each got there.</summary>
    [Fact]
    public void RefreshListsTheInstalledBricks()
    {
        controller.Refresh();

        Assert.Equal(ProjectPackages.DefaultBuiltins.Order(StringComparer.Ordinal), controller.Rows.Select(static r => r.Id).Order(StringComparer.Ordinal));
        Assert.All(controller.Rows, static r =>
        {
            Assert.Equal(PackageOrigin.Builtin, r.Origin);
            Assert.True(r.IsDirect);
        });
        Assert.True(controller.Rows.Single(static r => r.Id == ProjectPackages.RenderBrick).IsPrecast);
        Assert.Null(controller.Error);
    }

    /// <summary>A project that is not open has no bricks, and actions say so instead of failing.</summary>
    [Fact]
    public async Task WithoutAProjectNothingRuns()
    {
        var closed = TestBricks.Controller(new SettingsService(), new BackgroundTaskRunner(new BackgroundTaskManager(), NullLogger.Instance),
            applier);

        closed.Refresh();
        Assert.False(closed.HasProject);
        Assert.Empty(closed.Rows);
        Assert.False(await closed.InstallAsync(Rules, null));
        Assert.NotNull(closed.Error);
        applier.DidNotReceive().ApplyBrickChanges();
    }

    /// <summary>Removing then installing a brick edits the manifest, applies the change and refreshes the rows.</summary>
    [Fact]
    public async Task RemoveAndInstallApplyTheChange()
    {
        controller.Refresh();
        var changes = 0;
        controller.Changed += () => changes++;
        Assert.True(await controller.InstallAsync(Rules, RulesSource()));

        Assert.True(await controller.RemoveAsync(Rules));
        Assert.DoesNotContain(controller.Rows, r => r.Id == Rules);
        Assert.DoesNotContain(Rules, ProjectManifest.Load(project).Manifest.Dependencies.Keys);

        Assert.True(await controller.InstallAsync(Rules, RulesSource()));
        Assert.Contains(controller.Rows, r => r.Id == Rules);

        applier.Received(3).ApplyBrickChanges();
        Assert.True(changes > 0);
        Assert.False(controller.IsBusy);
    }

    /// <summary>A brick that cannot be installed leaves the manifest as it was and reports why.</summary>
    [Fact]
    public async Task FailedInstallsAreReportedAndUndone()
    {
        controller.Refresh();

        Assert.False(await controller.InstallAsync("user.mateo.missing", "file:../nowhere"));

        Assert.NotNull(controller.Error);
        Assert.DoesNotContain("user.mateo.missing", ProjectManifest.Load(project).Manifest.Dependencies.Keys);
        Assert.Equal(ProjectPackages.DefaultBuiltins.Count, controller.Rows.Count);
    }

    /// <summary>Bricks whose sources cannot be reached stay listed as in use, and can each be disabled.</summary>
    [Fact]
    public async Task UnreachableBricksStayListedAndCanBeDisabled()
    {
        var manifest = ProjectManifest.Load(project, includeUserOverride: false).Manifest;
        manifest.Dependencies["user.mateo.first"] = "file:../nowhere-1";
        manifest.Dependencies["user.mateo.second"] = "file:../nowhere-2";
        manifest.Save(project);
        ProjectPackages.Invalidate(project);

        controller.Refresh();

        Assert.NotNull(controller.Error);
        Assert.All(["user.mateo.first", "user.mateo.second"], id =>
            Assert.Equal(BrickState.Enabled, Assert.Single(controller.Catalog, b => b.Id == id).State));

        Assert.True(await controller.DisableAsync("user.mateo.first"), controller.Error);
        Assert.DoesNotContain(controller.Catalog, static b => b.Id == "user.mateo.first" && b.State == BrickState.Enabled);
        Assert.Contains(controller.Catalog, static b => b.Id == "user.mateo.second" && b.State == BrickState.Enabled);
    }

    /// <summary>Details say what a brick needs and what requires it.</summary>
    [Fact]
    public async Task DependenciesShowWhyABrickIsInstalled()
    {
        var rules = BrickService.New(root, "user.mateo.rules");
        var shop = BrickService.New(root, "user.mateo.shop");
        var manifest = PackageManifest.Load(shop, ["turian"]);
        manifest.Dependencies["user.mateo.rules"] = $"file:{rules}";
        manifest.Save(shop);

        Assert.True(await controller.InstallAsync("user.mateo.shop", $"file:{shop}"));

        Assert.Equal(["user.mateo.shop"], controller.RequiredBy("user.mateo.rules"));
        Assert.False(controller.Rows.Single(static r => r.Id == "user.mateo.rules").IsDirect);
        controller.Selected = "user.mateo.shop";
        Assert.Equal("user.mateo.shop", controller.SelectedBrick!.Id);
    }

    /// <summary>Embedding forks the brick into the project.</summary>
    [Fact]
    public async Task EmbedForksTheBrick()
    {
        Assert.True(await controller.InstallAsync(Rules, RulesSource()));
        Assert.True(await controller.EmbedAsync(Rules));

        Assert.True(Directory.Exists(Path.Combine(project, "Bricks", Rules)));
        Assert.Equal(PackageOrigin.Embedded, controller.Rows.Single(static r => r.Id == Rules).Origin);
    }

    /// <summary>Reverting a fork returns the brick to its global version and keeps the fork's files in the trash.</summary>
    [Fact]
    public async Task RevertGoesBackToTheGlobalBrick()
    {
        Assert.True(await controller.InstallAsync(Rules, RulesSource()));
        Assert.True(await controller.EmbedAsync(Rules));
        var fork = Path.Combine(project, "Bricks", Rules);
        File.WriteAllText(Path.Combine(fork, "mine.txt"), "changed");

        Assert.True(await controller.RevertAsync(Rules));

        Assert.False(Directory.Exists(fork));
        Assert.NotEqual(PackageOrigin.Embedded, controller.Rows.Single(static r => r.Id == Rules).Origin);
        Assert.Single(Directory.GetFiles(Path.Combine(project, ".Cache", "Trash"), "mine.txt", SearchOption.AllDirectories));
    }

    /// <summary>A local copy older than its registry's version offers to drop the copy and stage the update in one step.</summary>
    [Fact]
    public async Task OutdatedForksOfferTheUpdate()
    {
        var location = Path.Combine(root, "newer-store");
        Directory.CreateDirectory(location);
        File.WriteAllText(Path.Combine(location, "index.json"), $$"""
            { "format": 1, "claims": { "user.mateo": { "key": "k" } },
              "bricks": { "{{Rules}}": { "versions": { "9.0.0": { "url": "x.brick", "integrity": "sha256-x" } } } } }
            """);
        Assert.True(await controller.InstallAsync(Rules, RulesSource()));
        Assert.True(await controller.EmbedAsync(Rules));
        Assert.True(await controller.SaveRegistryAsync(null, new ScopedRegistry { Name = "local", Url = location, AllowUnsigned = true }));
        controller.Selected = Rules;

        var button = Assert.IsType<FormInspection>(controller.InspectSelection()).Model.Sections[0].Buttons
            .Single(static b => b.Label == "Revert And Update");
        button.Invoke();
        Assert.True(SpinWait.SpinUntil(() => controller.PendingFor(Rules) is not null, TimeSpan.FromSeconds(20)), controller.Error);

        Assert.False(Directory.Exists(Path.Combine(project, "Bricks", Rules)));
        Assert.Equal("9.0.0", controller.PendingFor(Rules)!.To);
    }

    /// <summary>A brick made in the project has no global version, so it cannot be reverted.</summary>
    [Fact]
    public async Task RevertRefusesABrickMadeInTheProject()
    {
        var made = BrickService.New(Path.Combine(project, "Bricks"), "user.mateo.rules");
        controller.Refresh();

        Assert.False(await controller.RevertAsync("user.mateo.rules"));

        Assert.True(Directory.Exists(made));
    }

    /// <summary>Disabling stops the project using a brick; it becomes available again and can be enabled from the catalog.</summary>
    [Fact]
    public async Task DisablingStopsUsingABrickAndItCanBeEnabledAgain()
    {
        controller.Refresh();
        var catalog = controller.Catalog.ToDictionary(static b => b.Id);
        Assert.Equal(BrickState.Enabled, catalog[ProjectPackages.RenderBrick].State);

        Assert.True(await controller.DisableAsync(ProjectPackages.RenderBrick));

        Assert.DoesNotContain(controller.Rows, static r => r.Id == ProjectPackages.RenderBrick);
        catalog = controller.Catalog.ToDictionary(static b => b.Id);
        Assert.Equal(BrickState.Available, catalog[ProjectPackages.RenderBrick].State);

        Assert.True(await controller.EnableAsync(catalog[ProjectPackages.RenderBrick]));
        Assert.Contains(controller.Rows, static r => r.Id == ProjectPackages.RenderBrick);
    }

    /// <summary>A brick in use cannot be uninstalled, and a stored one leaves the store.</summary>
    [Fact]
    public async Task UninstallDeletesOnlyBricksThatAreNotInUse()
    {
        controller.Refresh();
        Assert.False(await controller.UninstallAsync(ProjectPackages.RenderBrick));

        var stored = Path.Combine(controller.Store.Root, "user.mateo.stored@abc");
        Directory.CreateDirectory(controller.Store.Root);
        Directory.Move(BrickService.New(root, "user.mateo.stored"), stored);

        controller.Refresh();
        controller.Selected = "user.mateo.stored";
        var form = controller.InspectSelection()!;
        Assert.Equal("Downloaded, not in use", form.Model.Sections[0].Fields.Single(static f => f.Name == "Status").GetValue());
        Assert.Equal(["Enable", "Uninstall"], form.Model.Sections[0].Buttons.Select(static b => b.Label));
        Assert.True(await controller.UninstallAsync("user.mateo.stored"), controller.Error + "\n"
            + string.Join('\n', backgroundTasks.Snapshot().Select(static task => task.Note)));
        Assert.False(Directory.Exists(stored));
    }

    /// <summary>What the registries offered last time is listed as available without asking them again.</summary>
    [Fact]
    public void CatalogListsRegistryBricksFromTheCache()
    {
        var cache = Path.Combine(controller.Store.Root, ".registry-cache",
            $"{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(project)))[..16]}.listings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
        File.WriteAllText(cache, JsonSerializer.Serialize(new List<RegistryListing>
        {
            new("bricks.example", "user.mateo.remote", [new ListedVersion("1.2.0", Yanked: false), new ListedVersion("1.1.0", Yanked: false)]),
        }, PackageJson.Options));

        controller.Refresh();

        var remote = controller.Catalog.Single(static b => b.Id == "user.mateo.remote");
        Assert.Equal(BrickState.Available, remote.State);
        Assert.Equal("registry:bricks.example", remote.Origin);
        Assert.Equal(["1.2.0", "1.1.0"], remote.Versions.Select(static v => v.Version));
    }

    /// <summary>A stored brick whose origin nobody recorded is refused rather than declared with no source.</summary>
    [Fact]
    public async Task EnablingABrickWithoutAnOriginIsRefused()
    {
        controller.Refresh();
        var stored = Path.Combine(controller.Store.Root, "user.mateo.old@abc");
        Directory.CreateDirectory(stored);
        new PackageManifest { Name = "user.mateo.old", Version = SemanticVersion.Parse("0.1.0") }.Save(stored);
        controller.Refresh();

        Assert.False(await controller.EnableAsync(controller.Catalog.Single(static b => b.Id == "user.mateo.old")));
        Assert.NotNull(controller.Error);
        Assert.DoesNotContain(controller.Rows, static r => r.Id == "user.mateo.old");
    }

    /// <summary>
    /// The brick form holds button labels built in the language of the moment it was made, so the inspector bridge
    /// rebuilds the open form when the language changes.
    /// </summary>
    [Fact]
    public void ShownBrickFormFollowsTheLanguage()
    {
        controller.Refresh();
        controller.Selected = ProjectPackages.RenderBrick;
        var localization = new StudioLocalization();
        var selection = new NodeInspectorController(new AssetManager());
        new TurianBrickInspector(selection, new SettingsService(), localization).ShowSelection(controller);
        string[] Buttons() => [.. Assert.IsType<FormInspection>(selection.SelectedObject).Model.Sections[0].Buttons
            .Select(static button => button.Label)];

        Assert.Equal(["Disable", "Update", "Make Local"], Buttons());
        localization.SetLocale("pt-BR");
        Assert.Equal(["Desativar", "Atualizar", "Tornar local"], Buttons());
        localization.SetLocale("en");
        Assert.Equal(["Disable", "Update", "Make Local"], Buttons());
    }

    /// <summary>The inspector composes manifest fields with actions for the brick's state.</summary>
    [Fact]
    public async Task InspectionFollowsTheBricksState()
    {
        controller.Refresh();
        controller.Selected = ProjectPackages.RenderBrick;
        Assert.Equal(["Disable", "Update", "Make Local"],
            Assert.IsType<FormInspection>(controller.InspectSelection()).Model.Sections[0].Buttons.Select(static b => b.Label));

        Assert.Equal("In use", controller.InspectSelection()!.Model.Sections[0].Fields
            .Single(static f => f.Name == "Status").GetValue());

        Assert.True(await controller.DisableAsync(ProjectPackages.RenderBrick));
        controller.Selected = ProjectPackages.RenderBrick;
        var available = Assert.IsType<FormInspection>(controller.InspectSelection());
        Assert.Equal(ProjectPackages.RenderBrick, Assert.IsType<PackageManifest>(available.Target).Name);
        Assert.Equal("Available", available.Model.Sections[0].Fields.Single(static f => f.Name == "Status").GetValue());
        Assert.Equal("Enable", Assert.Single(available.Model.Sections[0].Buttons).Label);

        var made = BrickService.New(Path.Combine(project, "Bricks"), "user.mateo.rules");
        controller.Refresh();
        controller.Selected = "user.mateo.rules";
        Assert.Equal(["Revert To Global", "Uninstall"],
            Assert.IsType<FormInspection>(controller.InspectSelection()).Model.Sections[0].Buttons.Select(static b => b.Label));
        Assert.Equal("In use, local to the project", controller.InspectSelection()!.Model.Sections[0].Fields
            .Single(static f => f.Name == "Status").GetValue());
        Assert.True(Directory.Exists(made));
    }

    /// <summary>
    /// A brick's form leads with its status, version and actions, then read-only details; packaging internals such as
    /// excluded files are left out.
    /// </summary>
    [Fact]
    public void ManifestsBuildAnInspectorForm()
    {
        controller.Refresh();
        controller.Selected = ProjectPackages.RenderBrick;

        var inspection = Assert.IsType<FormInspection>(controller.InspectSelection());
        Assert.Same(controller.SelectedBrick!.Manifest, inspection.Target);
        var model = inspection.Model;
        Assert.Equal(["Brick 'Vulkan Renderer'", "Presentation", "Details"], model.Sections.Select(static s => s.Title));
        var summary = model.Sections[0];
        Assert.Equal(["Status", "Version", "Id"], summary.BodyFields.Select(static f => f.Label));
        Assert.Equal(controller.SelectedBrick.Version.ToString(), summary.BodyFields[1].GetValue());
        Assert.Equal(["Disable", "Update", "Make Local"], summary.Buttons.Select(static b => b.Label));
        var fields = model.Sections.SelectMany(static s => s.BodyFields).ToList();
        Assert.All(fields, static f => Assert.True(f.IsReadOnly));
        Assert.DoesNotContain(fields, static f => f.Label is "Exclude" or "Nuget" or "Roles" or "Bake");
    }

    /// <summary>A registry saved with only its address takes its name and keys from the registry without a scope filter.</summary>
    [Fact]
    public async Task RegistriesSavedWithOnlyAnAddressAreCompleted()
    {
        const string key = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIETjciFivC4Q7z6o7KhiydqNS1Z5D6+ZZFbGUxQgL7ur test";
        var location = Path.Combine(root, "studio-store");
        Directory.CreateDirectory(location);
        File.WriteAllText(Path.Combine(location, "index.json"), """{ "format": 1, "bricks": {}, "claims": { "com.studio": { "key": "k" } } }""");
        File.WriteAllText(Path.Combine(location, "keys"), $$"""{ "keys": [ { "id": "k", "publicKey": "{{key}}" } ] }""");
        controller.Refresh();

        Assert.True(await controller.SaveRegistryAsync(null, new ScopedRegistry { Url = location }));

        var saved = controller.Registries.Single(static r => r.Name == "studio-store");
        Assert.Equal(location, saved.Url);
        Assert.Empty(saved.Scopes);
        Assert.Equal([key], saved.Keys);
        Assert.False(await controller.SaveRegistryAsync(null, new ScopedRegistry { Url = Path.Combine(root, "nowhere") }));
    }

    /// <summary>A new registry's form asks for the address first, since it is the only field needed.</summary>
    [Fact]
    public void NewRegistryFormsStartWithTheAddress()
    {
        controller.Refresh();
        controller.Tab = BricksTab.Registries;
        controller.SelectedRegistry = string.Empty;

        var sections = Assert.IsType<FormInspection>(controller.InspectSelection()).Model.Sections;

        Assert.Equal(["Url", "Name"], sections[0].Fields.Take(2).Select(static f => f.Name));
        Assert.DoesNotContain(sections[0].Fields, static f => f.Name is "Keys" or "AllowUnsigned");
        Assert.Equal(["AllowUnsigned", "Keys"], sections[1].Fields.Select(static f => f.Name).Order());
        Assert.Equal(BrickInspections.SigningTitle, sections[1].Title);
    }

    /// <summary>
    /// An address typed as the name beside a name typed as the address is swapped, and the catalog then lists the
    /// registry's bricks without a manual refresh; two addresses, or no address, are refused.
    /// </summary>
    [Fact]
    public async Task AddressesTypedAsTheNameAreUnderstood()
    {
        var location = Path.Combine(root, "named-store");
        Directory.CreateDirectory(location);
        File.WriteAllText(Path.Combine(location, "index.json"), """
            { "format": 1, "claims": { "com.named": { "key": "k" } },
              "bricks": { "com.named.rules": { "versions": { "1.2.0": { "url": "x.brick", "integrity": "sha256-x" } } },
                          "com.other.rules": { "versions": { "1.0.0": { "url": "y.brick", "integrity": "sha256-y" } } } } }
            """);
        controller.Refresh();

        Assert.True(await controller.SaveRegistryAsync(null, new ScopedRegistry { Name = location, Url = "local", AllowUnsigned = true }));

        var saved = controller.Registries.Single(static r => r.Name == "local");
        Assert.Equal(location, saved.Url);
        Assert.Empty(saved.Scopes);
        Assert.Contains(controller.Catalog, static b => b.Id == "com.named.rules" && b.LatestVersion == "1.2.0");
        Assert.Contains(controller.Catalog, static b => b.Id == "com.other.rules");

        saved.Scopes = ["com.named"];
        Assert.True(await controller.SaveRegistryAsync("local", saved));
        Assert.DoesNotContain(controller.Catalog, static b => b.Id == "com.other.rules");

        saved.Scopes = [];
        Assert.True(await controller.SaveRegistryAsync("local", saved));
        Assert.Contains(controller.Catalog, static b => b.Id == "com.other.rules");

        Assert.False(await controller.SaveRegistryAsync(null, new ScopedRegistry { Name = "http://store.example:5080", Url = location }));
        Assert.Contains("put it under Url", controller.Error, StringComparison.Ordinal);
        Assert.False(await controller.SaveRegistryAsync(null, new ScopedRegistry { Name = "just a name" }));
        Assert.Contains("Enter the registry's address", controller.Error, StringComparison.Ordinal);
    }

    /// <summary>A registry is added, renamed and removed through the view the inspector shows.</summary>
    [Fact]
    public async Task RegistriesAreSavedAndRemoved()
    {
        controller.Refresh();
        var fresh = new ScopedRegistry { Name = "studio", Url = "https://bricks.example/v1", Scopes = ["com.acme"], AllowUnsigned = true };

        Assert.True(await controller.SaveRegistryAsync(null, fresh));
        Assert.Contains(controller.Registries, static r => r.Name == "studio");

        controller.Tab = BricksTab.Registries;
        controller.SelectedRegistry = "studio";
        var view = Assert.IsType<ScopedRegistry>(Assert.IsType<FormInspection>(controller.InspectSelection()).Target);
        view.Name = "renamed";
        Assert.True(await controller.SaveRegistryAsync("studio", new ScopedRegistry
        {
            Name = view.Name,
            Url = view.Url,
            Scopes = view.Scopes,
            AllowUnsigned = true,
        }));
        Assert.DoesNotContain(controller.Registries, static r => r.Name == "studio");
        Assert.Contains(controller.Registries, static r => r.Name == "renamed");

        Assert.True(await controller.SaveRegistryAsync(null, new ScopedRegistry
        {
            Name = "other",
            Url = "https://other.example/v1",
            Scopes = ["com.other"],
            AllowUnsigned = true,
        }));
        Assert.False(await controller.SaveRegistryAsync("other", new ScopedRegistry
        {
            Name = "renamed",
            Url = "https://x.example/v1",
            Scopes = ["com.x"],
            AllowUnsigned = true,
        }));
        Assert.Equal("https://other.example/v1", controller.Registries.Single(static r => r.Name == "other").Url);
        Assert.True(await controller.RemoveRegistryAsync("other"));
        Assert.False(await controller.SaveRegistryAsync(null, new ScopedRegistry { Name = "bad" }));
        Assert.True(await controller.RemoveRegistryAsync("renamed"));
        Assert.DoesNotContain(controller.Registries, static r => r.Name == "renamed");
        controller.SelectedRegistry = ProjectPackages.PublicRegistry.Name;
        var publicRegistry = Assert.IsType<FormInspection>(controller.InspectSelection());
        Assert.IsType<ScopedRegistry>(publicRegistry.Target);
        Assert.All(publicRegistry.Model.Sections.SelectMany(static s => s.Fields), static f => Assert.True(f.IsReadOnly));
        Assert.Empty(publicRegistry.Model.Sections[0].Buttons);
    }

    /// <summary>Edited brick settings persist through the controller and failed resolution restores the manifest.</summary>
    [Fact]
    public async Task SettingsSaveAndRollback()
    {
        controller.Refresh();
        var form = controller.InspectSettings(settings)!;
        var bricks = Assert.IsType<BricksSettings>(form.Target);
        Assert.Same(settings.Settings!.Bricks, bricks);
        bricks.Dependencies.Remove(ProjectPackages.RenderBrick);
        Assert.True(await controller.SaveSettingsAsync(bricks), controller.Error);
        Assert.DoesNotContain(ProjectPackages.RenderBrick, ProjectManifest.Load(project).Manifest.Dependencies.Keys);
        var path = Path.Combine(project, "Bricks", "manifest.json");
        var before = File.ReadAllText(path);
        bricks.Dependencies["user.mateo.missing"] = "file:../nowhere";
        Assert.False(await controller.SaveSettingsAsync(bricks));
        Assert.Equal(before, File.ReadAllText(path));
        Assert.NotNull(controller.Error);
        bricks.Reload();
        Assert.DoesNotContain("user.mateo.missing", bricks.Dependencies.Keys);
    }

    /// <summary>A catalog refresh preserves unsaved settings edits until an explicit save or reload.</summary>
    [Fact]
    public void RefreshKeepsSettingsDraft()
    {
        var bricks = settings.Settings!.Bricks;
        bricks.Dependencies.Remove(ProjectPackages.RenderBrick);
        controller.Refresh();
        Assert.DoesNotContain(ProjectPackages.RenderBrick, bricks.Dependencies.Keys);
        Assert.Contains(ProjectPackages.RenderBrick, ProjectManifest.Load(project).Manifest.Dependencies.Keys);
    }

    /// <summary>Registry-only catalog entries expose only metadata supplied by the index.</summary>
    [Fact]
    public void PartialCatalogDoesNotInventManifestFields()
    {
        var brick = new CatalogBrick("user.mateo.remote", null, null, null, BrickState.Available,
            null, "1.2.0", "registry:studio", "^1.2.0", false);
        var form = BrickInspections.Brick(controller, brick, null);
        var fields = form.Model.Sections[0].Fields;
        Assert.Contains(fields, static f => f.Name == "Version");
        Assert.DoesNotContain(fields, static f => f.Name is "License" or "Dependencies" or "Nuget");
        Assert.All(fields, static f => Assert.False(f.SetValue("changed")));
    }

    /// <summary>Inspections from a previous project cannot act on the newly opened project.</summary>
    [Fact]
    public void StaleFormsCannotRunActions()
    {
        controller.Refresh();
        controller.Selected = ProjectPackages.RenderBrick;
        var brick = Assert.IsType<FormInspection>(controller.InspectSelection());
        var form = controller.InspectSettings(settings)!;
        settings.Set(new AppSettings { ProjectAbsoluteDir = Path.Combine(root, "other") });
        foreach (var button in brick.Model.Sections.SelectMany(static s => s.Buttons).Concat(form.Model.Sections[0].Buttons))
        {
            Assert.False(button.IsEnabled);
            button.Invoke();
        }
        Assert.False(controller.IsBusy);
        applier.DidNotReceive().ApplyBrickChanges();
    }

    /// <summary>An embedded-only brick is removed without losing the author's source files.</summary>
    [Fact]
    public async Task RemoveEmbeddedOnlyBrickPreservesSourcesInTrash()
    {
        var embedded = BrickService.New(Path.Combine(project, "Bricks"), "user.mateo.rules");
        File.WriteAllText(Path.Combine(embedded, "authored.txt"), "rules");
        controller.Refresh();

        Assert.True(await controller.RemoveAsync("user.mateo.rules"));

        Assert.False(Directory.Exists(embedded));
        Assert.DoesNotContain(controller.Rows, static row => row.Id == "user.mateo.rules");
        var preserved = Directory.GetFiles(Path.Combine(project, ".Cache", "Trash"), "authored.txt",
            SearchOption.AllDirectories);
        Assert.Equal("rules", File.ReadAllText(Assert.Single(preserved)));
    }

    /// <summary>Removing an embedded brick that supplies another brick fails without changing its files.</summary>
    [Fact]
    public async Task RequiredEmbeddedBrickCannotBeRemoved()
    {
        var packages = Path.Combine(project, "Bricks");
        var rules = BrickService.New(packages, "user.mateo.rules");
        var shop = BrickService.New(packages, "user.mateo.shop");
        var manifest = PackageManifest.Load(shop, ["turian"]);
        manifest.Dependencies["user.mateo.rules"] = "^0.1.0";
        manifest.Save(shop);
        controller.Refresh();

        Assert.False(await controller.RemoveAsync("user.mateo.rules"));

        Assert.True(Directory.Exists(rules));
        Assert.Contains(controller.Rows, static row => row.Id == "user.mateo.rules");
    }
}
