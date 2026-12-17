#nullable enable

using System;
using System.Collections.Generic;
using Panopticon.Logic;
using Panopticon.Logic.Object;

namespace Panopticon.Graphics.Rendering;

/// <summary>
/// Rebuilds generated building visibility from logic state. Events are not replayed after a restore: a building is hidden
/// when no live object carries its identity, and a section is hidden when its body reports it collapsed.
/// </summary>
internal static class GeneratedBuildingVisibility
{
    public static void Synchronize(GeneratedBuildingRenderer renderer, IEnumerable<GameObject> objects)
    {
        ArgumentNullException.ThrowIfNull(renderer);
        ArgumentNullException.ThrowIfNull(objects);

        renderer.ShowAll();
        renderer.ClearDamage();

        var live = new HashSet<string>(StringComparer.Ordinal);
        foreach (var gameObject in objects)
        {
            if (gameObject.IsDestroyed || gameObject.BodyModule is not GeneratedBuildingBody body)
            {
                continue;
            }

            live.Add(body.SourceId);
            for (var section = 0; section < body.IntegritySectionCount; section++)
            {
                if (body.GetSectionState(section) == GeneratedSectionState.Collapsed)
                {
                    renderer.HideSection(body.SourceId, section);
                    continue;
                }

                var level = body.GetSectionDamageLevel(section);
                if (level != GeneratedSectionDamageLevel.Intact)
                {
                    renderer.SetSectionDamageLevel(body.SourceId, section, level);
                }
            }
        }

        foreach (var identity in renderer.BuildingIdentities)
        {
            if (!live.Contains(identity))
            {
                renderer.HideBuilding(identity);
            }
        }
    }
}
