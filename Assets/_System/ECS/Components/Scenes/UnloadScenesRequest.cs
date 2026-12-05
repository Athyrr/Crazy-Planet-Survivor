using Unity.Entities;

/// <summary>
/// One-shot request to unload the planet scene currently on screen and fall back to the main menu, with no loading
/// screen. Emitted by <c>GameManager.ReturnToMainMenu</c> and consumed by <c>SceneLoadingSystem</c>.
/// </summary>
public struct UnloadScenesRequest : IComponentData { }
