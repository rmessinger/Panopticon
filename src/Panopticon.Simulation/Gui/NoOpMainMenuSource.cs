namespace Panopticon.Gui;

/// <summary>
/// A main menu source that adds nothing to the scene, for hosts that ship no menu.
/// </summary>
public sealed class NoOpMainMenuSource : IMainMenuSource
{
    public static readonly NoOpMainMenuSource Instance = new();

    public void AddToScene(IGame game, Scene2D scene, bool useShellMap)
    {
    }
}
