#nullable enable

namespace Panopticon.Logic.Object;

/// <summary>Body module data for generated buildings. Replacing this data and body is the WP1166 seam.</summary>
public sealed class GeneratedBuildingBodyModuleData : BodyModuleData
{
    internal override BehaviorModule CreateModule(GameObject gameObject, IGameEngine gameEngine)
    {
        return new GeneratedBuildingBody(gameObject, gameEngine);
    }
}
