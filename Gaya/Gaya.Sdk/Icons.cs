namespace Gaya.Sdk;

/// <summary>
/// The ids of the icons the studio draws, resolved through the active icon theme with <c>gui.StyledIcon</c>. A theme
/// defines an id with an <c>icon#id</c> rule (escape the dots, as in <c>icon#scene\.move</c>); one that leaves an id
/// out falls back to the built-in mono theme. Plugins add their own ids the same way, prefixed with their name.
/// </summary>
public static class Icons
{
    /// <summary>Select an object.</summary>
    public const string SceneSelect = "scene.select";

    /// <summary>Move along any axis.</summary>
    public const string SceneMove = "scene.move";

    /// <summary>Rotate a transform.</summary>
    public const string SceneRotate = "scene.rotate";

    /// <summary>Scale a transform.</summary>
    public const string SceneScale = "scene.scale";

    /// <summary>Use all transform operations.</summary>
    public const string SceneTransform = "scene.transform";

    /// <summary>Frame the selected object.</summary>
    public const string SceneFrame = "scene.frame";

    /// <summary>Snap transform edits.</summary>
    public const string SceneSnap = "scene.snap";

    /// <summary>Switch between perspective and orthographic projection.</summary>
    public const string SceneProjection = "scene.projection";

    /// <summary>A node in a scene.</summary>
    public const string SceneNode = "scene.node";

    /// <summary>Start playing.</summary>
    public const string PlayStart = "play.start";

    /// <summary>Pause playing.</summary>
    public const string PlayPause = "play.pause";

    /// <summary>Stop playing.</summary>
    public const string PlayStop = "play.stop";

    /// <summary>Play from the startup scene.</summary>
    public const string PlayRestart = "play.restart";

    /// <summary>Advance one frame.</summary>
    public const string PlayStep = "play.step";

    /// <summary>A closed fold arrow.</summary>
    public const string CaretRight = "ui.caret-right";

    /// <summary>An open fold arrow.</summary>
    public const string CaretDown = "ui.caret-down";

    /// <summary>Close or remove.</summary>
    public const string Close = "ui.close";

    /// <summary>Make a panel fill the dock space.</summary>
    public const string Maximize = "ui.maximize";

    /// <summary>Return a maximized panel to its place in the layout.</summary>
    public const string Restore = "ui.restore";

    /// <summary>Turn something a quarter turn, such as a device preview's orientation.</summary>
    public const string Orientation = "ui.orientation";

    /// <summary>Open elsewhere, such as in a new window.</summary>
    public const string External = "ui.external";

    /// <summary>Put a setting back to its default.</summary>
    public const string Revert = "ui.revert";

    /// <summary>Locked.</summary>
    public const string Lock = "ui.lock";

    /// <summary>Unlocked.</summary>
    public const string Unlock = "ui.unlock";

    /// <summary>Visible.</summary>
    public const string Visible = "ui.visible";

    /// <summary>Hidden.</summary>
    public const string Hidden = "ui.hidden";

    /// <summary>A favorite item.</summary>
    public const string Favorite = "ui.favorite";

    /// <summary>The current one of a list.</summary>
    public const string Check = "ui.check";

    /// <summary>Choose how something is shown.</summary>
    public const string Options = "ui.options";

    /// <summary>A file that is new since the last commit.</summary>
    public const string GitAdded = "git.added";

    /// <summary>A file that changed since the last commit.</summary>
    public const string GitModified = "git.modified";

    /// <summary>A file that was removed since the last commit.</summary>
    public const string GitDeleted = "git.deleted";

    /// <summary>A file that was renamed since the last commit.</summary>
    public const string GitRenamed = "git.renamed";

    /// <summary>Search, and the tab that shows its results.</summary>
    public const string Search = "ui.search";

    /// <summary>Shows or hides the filters of a list.</summary>
    public const string Filter = "ui.filter";

    /// <summary>Replaces found text.</summary>
    public const string Replace = "ui.replace";

    /// <summary>Unfolds every row of a tree.</summary>
    public const string ExpandAll = "ui.expand-all";

    /// <summary>Folds every row of a tree.</summary>
    public const string CollapseAll = "ui.collapse-all";

    /// <summary>Shows or hides the pane with the details of the selection.</summary>
    public const string Details = "ui.details";

    /// <summary>A file with an unresolved merge conflict.</summary>
    public const string GitConflict = "git.conflict";

    /// <summary>A Git branch.</summary>
    public const string GitBranch = "git.branch";

    /// <summary>A Git worktree.</summary>
    public const string GitWorktree = "git.worktree";

    /// <summary>A document that compares two versions of a file.</summary>
    public const string Diff = "document.diff";

    /// <summary>A folder.</summary>
    public const string AssetFolder = "asset.folder";

    /// <summary>An asset of no known kind.</summary>
    public const string AssetFile = "asset.file";

    /// <summary>A scene.</summary>
    public const string AssetScene = "asset.scene";

    /// <summary>A material.</summary>
    public const string AssetMaterial = "asset.material";

    /// <summary>A data asset.</summary>
    public const string AssetData = "asset.data";

    /// <summary>An image.</summary>
    public const string AssetImage = "asset.image";

    /// <summary>A 3D model or prefab.</summary>
    public const string AssetModel = "asset.model";

    /// <summary>A source script.</summary>
    public const string AssetScript = "asset.script";

    /// <summary>A text file.</summary>
    public const string AssetText = "asset.text";

    /// <summary>A UI document.</summary>
    public const string AssetUiDocument = "asset.ui-document";

    /// <summary>A UI style sheet.</summary>
    public const string AssetStyleSheet = "asset.style-sheet";

    /// <summary>An instance of a prefab.</summary>
    public const string PrefabInstance = "prefab.instance";

    /// <summary>An instance nested inside another prefab.</summary>
    public const string PrefabNested = "prefab.nested";

    /// <summary>A prefab variant.</summary>
    public const string PrefabVariant = "prefab.variant";

    /// <summary>An instance whose prefab is missing.</summary>
    public const string PrefabMissing = "prefab.missing";

    /// <summary>A logged error.</summary>
    public const string LogError = "log.error";

    /// <summary>A logged warning.</summary>
    public const string LogWarning = "log.warning";

    /// <summary>A logged information message.</summary>
    public const string LogInfo = "log.info";

    /// <summary>A logged debug or trace message.</summary>
    public const string LogDebug = "log.debug";

    /// <summary>A suggested improvement.</summary>
    public const string LogSuggestion = "log.suggestion";

    /// <summary>Add or create.</summary>
    public const string Add = "ui.add";

    /// <summary>Delete for good.</summary>
    public const string Delete = "ui.delete";

    /// <summary>Copy to the clipboard.</summary>
    public const string Copy = "ui.copy";

    /// <summary>An item that is a favorite.</summary>
    public const string Favorited = "ui.favorited";

    /// <summary>Read again.</summary>
    public const string Refresh = "ui.refresh";

    /// <summary>Move an item up.</summary>
    public const string MoveUp = "ui.move-up";

    /// <summary>Move an item down.</summary>
    public const string MoveDown = "ui.move-down";

    /// <summary>Attach a file.</summary>
    public const string Attach = "ui.attach";

    /// <summary>Clear the output.</summary>
    public const string Clear = "ui.clear";

    /// <summary>A terminal.</summary>
    public const string Terminal = "ui.terminal";

    /// <summary>A chat with an AI agent.</summary>
    public const string Chat = "ai.chat";

    /// <summary>Send a message.</summary>
    public const string Send = "ai.send";

    /// <summary>Usage and limits.</summary>
    public const string Usage = "ai.usage";

    /// <summary>Put finished work away.</summary>
    public const string Settle = "ai.settle";

    /// <summary>The logo of Claude Code.</summary>
    public const string AiClaude = "ai.claude";

    /// <summary>The logo of Codex.</summary>
    public const string AiCodex = "ai.codex";

    /// <summary>The logo of OpenCode.</summary>
    public const string AiOpenCode = "ai.opencode";

    /// <summary>The logo of Gemini CLI.</summary>
    public const string AiGemini = "ai.gemini";

    /// <summary>The logo of GitHub Copilot.</summary>
    public const string AiCopilot = "ai.copilot";

    /// <summary>The logo of Anthropic, the company behind Claude.</summary>
    public const string AiAnthropic = "ai.anthropic";

    /// <summary>The logo of OpenAI.</summary>
    public const string AiOpenAi = "ai.openai";

    /// <summary>The logo of OpenRouter.</summary>
    public const string AiOpenRouter = "ai.openrouter";

    /// <summary>The logo of Ollama.</summary>
    public const string AiOllama = "ai.ollama";

    /// <summary>The logo of LM Studio.</summary>
    public const string AiLmStudio = "ai.lmstudio";

    /// <summary>Every id above, which each built-in icon theme defines.</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        SceneSelect, SceneMove, SceneRotate, SceneScale, SceneTransform, SceneFrame, SceneSnap, SceneProjection,
        SceneNode, PlayStart, PlayPause, PlayStop, PlayRestart, PlayStep, CaretRight, CaretDown, Close, Orientation, External,
        Revert, Lock, Unlock, Visible, Hidden, Favorite, Check, Options, Search, Filter, Replace,
        GitAdded, GitModified, GitDeleted, GitRenamed,
        GitConflict, GitBranch, GitWorktree, Diff, AssetFolder, AssetFile, AssetScene, AssetMaterial, AssetData,
        AssetImage,
        AssetModel, AssetScript, AssetText, AssetUiDocument, AssetStyleSheet, PrefabInstance, PrefabNested,
        PrefabVariant, PrefabMissing, LogError, LogWarning, LogInfo, LogDebug, LogSuggestion, ExpandAll, CollapseAll,
        Details, Add, Delete, Copy, Favorited, Refresh, MoveUp, MoveDown, Attach, Clear, Terminal,
        Chat, Send, Usage, Settle,
        AiClaude, AiCodex, AiOpenCode, AiGemini, AiCopilot, AiAnthropic, AiOpenAi,
        AiOpenRouter, AiOllama, AiLmStudio,
    ];
}
