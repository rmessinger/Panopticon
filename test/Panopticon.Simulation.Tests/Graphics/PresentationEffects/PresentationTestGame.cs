using Panopticon.Logic;

namespace Panopticon.Tests.Graphics.PresentationEffects;

/// <summary>
/// <see cref="MockedGameTest.TestGame"/> that stores <see cref="IGame.PresentationEffectsEnabled"/>.
/// The base test game drops the assignment, so host tests need the stored flag to observe it.
/// </summary>
internal sealed class PresentationTestGame : MockedGameTest.TestGame, IGame
{
    public PresentationTestGame(SageGame game)
        : base(game)
    {
    }

    public bool PresentationEffectsEnabled { get; set; } = true;
}
