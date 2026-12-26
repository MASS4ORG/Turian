namespace Turian.Engine.Core;

/// <summary>
/// Advances every active <see cref="AnimatorComponent"/> once a frame, after <see cref="Component.OnUpdate"/> and
/// before <see cref="Component.OnLateUpdate"/> so late scripts see the posed skeleton.
/// </summary>
public sealed class AnimationSystem(ISceneManager scenes) : IGameLoopSubsystem
{
    readonly List<AnimatorComponent> animators = [];

    /// <inheritdoc />
    public GameLoopPhases Phases => GameLoopPhases.Update;

    /// <inheritdoc />
    public void Start()
    {
    }

    /// <inheritdoc />
    public void Stop() => animators.Clear();

    /// <inheritdoc />
    public void Run(GameLoopPhase phase, in LoopTime time)
    {
        Collect(scenes.PersistentRoot);

        // shortcut: LoadedScenes returns a copy, as in SceneTicker; use an allocation-free view when the scene
        // manager offers one.
        foreach (var scene in scenes.LoadedScenes)
        {
            Collect(scene.RootNode);
        }

        foreach (var animator in animators)
        {
            animator.Advance((float)time.DeltaTime);
        }

        animators.Clear();
    }

    void Collect(Node root)
    {
        if (!root.IsActive)
        {
            return;
        }

        foreach (var node in root.EnsureSceneIndex().Nodes(SceneIndex.For<AnimatorComponent>()))
        {
            if (!node.IsActiveInHierarchy)
            {
                continue;
            }

            var components = node.Components;
            for (var i = 0; i < components.Count; i++)
            {
                if (components[i] is AnimatorComponent { IsActive: true } animator)
                {
                    animators.Add(animator);
                }
            }
        }
    }
}
