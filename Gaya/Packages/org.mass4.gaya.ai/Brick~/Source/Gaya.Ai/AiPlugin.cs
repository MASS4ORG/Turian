using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Gaya.Ai;

/// <summary>The Agent panel: conversations with the coding agents, its commands and settings.</summary>
[Plugin("gaya.ai", "Agent")]
public sealed class AiPlugin : IPlugin
{
    /// <summary>Opens the chat.</summary>
    public const string ShowChat = "gaya.ai.show";

    /// <summary>Lists every conversation.</summary>
    public const string ShowChats = "gaya.ai.chats";

    /// <summary>Starts an empty conversation.</summary>
    public const string NewChat = "gaya.ai.newChat";

    /// <summary>Shows limits, tokens and cost.</summary>
    public const string ShowUsage = "gaya.ai.usage";

    /// <summary>Stops the shown conversation's answer.</summary>
    public const string StopAnswer = "gaya.ai.stop";

    /// <summary>Attaches the active document's file.</summary>
    public const string AttachFile = "gaya.ai.attachFile";

    /// <inheritdoc />
    public void Configure(IPluginContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        Services(context);
        Commands(context.Commands);
    }

    static void Services(IPluginContext context)
    {
        var services = context.Services;
        var settings = new AiSettings();
        context.Settings.Register(settings);
        services.TryAddSingleton(settings);
        var preferences = new AiPreferences();
        context.Settings.Register(preferences);
        services.TryAddSingleton(preferences);
        services.TryAddSingleton(static sp => new ChatService(
            ChatModel.Providers(sp.GetRequiredService<AiSettings>(), sp), StorageFolder(sp),
            sp.GetRequiredService<AiSettings>()));
        services.TryAddSingleton(static sp => new ChatModel(sp.GetRequiredService<ChatService>(),
            sp.GetRequiredService<AiSettings>(), sp));

        context.Panels.Register(new PanelDescriptor(ChatPanel.PanelId, L("Agent"), PanelPlacement.Right, static sp =>
            new ChatPanel(sp.GetRequiredService<ChatModel>(), sp.GetService<ISourceOpener>(),
                sp.GetRequiredService<ILogger>()))
        { OpenByDefault = false, ViewMenuPath = ["Workspace"] });
    }

    static void Commands(ICommandRegistry commands)
    {
        commands.Register(new CommandDescriptor(ShowChat, L("Agent: Show Chat"), static sp => Show(sp,
            static model => model.View = ChatView.Conversation), On));
        commands.Register(new CommandDescriptor(ShowChats, L("Agent: Show All Chats"), static sp => Show(sp,
            static model => model.View = ChatView.Chats), On));
        commands.Register(new CommandDescriptor(NewChat, L("Agent: New Chat"), static sp => Show(sp,
            static model => model.NewChat()), On));
        commands.Register(new CommandDescriptor(ShowUsage, L("Agent: Show Usage"), static sp => Show(sp,
            static model => model.View = ChatView.Usage), On));
        commands.Register(new CommandDescriptor(StopAnswer, L("Agent: Stop"),
            static sp => sp.GetRequiredService<ChatModel>().Stop(),
            static sp => sp.GetRequiredService<ChatModel>().Current?.State
                is ChatState.Working or ChatState.NeedsApproval));
        commands.Register(new CommandDescriptor(AttachFile, L("Agent: Attach Current File"), static sp => Show(sp,
            static model => model.AttachActiveFile()), On));
    }

    static bool On(IServiceProvider services) => !services.GetRequiredService<ChatModel>().Off;

    /// <inheritdoc />
    public void Start(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.GetService<ISettingsFieldEditors>()?.Register(AiPreferences.PageId,
            nameof(AiPreferences.Providers), new ProvidersEditor(services));
    }

    /// <inheritdoc />
    public void Tick(IServiceProvider services, float deltaTime) => services.GetService<ChatModel>()?.Tick();

    /// <inheritdoc />
    public void Stop(IServiceProvider services) => services.GetService<ChatModel>()?.Dispose();

    /// <summary>Conversations are kept beside the user's settings.</summary>
    static string StorageFolder(IServiceProvider services)
    {
        var file = services.GetService<IEditorSettings>()?.PathFor(SettingsScope.User);
        var folder = string.IsNullOrEmpty(file)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gaya")
            : Path.GetDirectoryName(file)!;
        return Path.Combine(folder, "ai");
    }

    static void Show(IServiceProvider services, Action<ChatModel> act)
    {
        act(services.GetRequiredService<ChatModel>());
        services.GetRequiredService<IShellHost>().ShowPanel(ChatPanel.PanelId);
    }
}
