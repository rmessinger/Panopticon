using System;
using System.Collections.Generic;
using System.Linq;
using Panopticon.Content.Importing.MapSources;
using Panopticon.Content.Loaders;
using Panopticon.Data.Map;
using Panopticon.Graphics.Rendering;
using Panopticon.Mathematics;

namespace Panopticon.Terrain;

public sealed class WaterAreaCollection : DisposableBase
{
    private readonly List<WaterArea> _waterAreas;

    public WaterAreaCollection()
    {
        _waterAreas = new List<WaterArea>();
        WaterSets = Array.Empty<WaterSet>();
    }

    internal WaterAreaCollection(PolygonTriggers polygonTriggers, StandingWaterAreas standingWaterAreas,
                                StandingWaveAreas standingWaveAreas, AssetLoadContext loadContext,
                                ResolvedMapContent mapContent)
        : this()
    {
        WaterSets = mapContent.WaterSets;
        WaterTransparency = mapContent.WaterTransparency;


        if (polygonTriggers != null)
        {
            // TODO: Handle rivers differently. Water texture should be animated "downstream".
            foreach (var polygonTrigger in polygonTriggers.Triggers.Where(t => t.IsWater || t.IsRiver))
            {
                if (WaterArea.TryCreate(loadContext, polygonTrigger, out var waterArea))
                {
                    _waterAreas.Add(AddDisposable(waterArea));
                }
            }
        }

        if (standingWaterAreas != null)
        {
            foreach (var standingWaterArea in standingWaterAreas.Areas)
            {
                if (WaterArea.TryCreate(loadContext, standingWaterArea, out var waterArea))
                {
                    _waterAreas.Add(AddDisposable(waterArea));
                }
            }
        }

        if (standingWaveAreas != null)
        {
            foreach (var standingWaveArea in standingWaveAreas.Areas)
            {
                if (WaterArea.TryCreate(loadContext, standingWaveArea, out var waterArea))
                {
                    _waterAreas.Add(AddDisposable(waterArea));
                }
            }
        }
    }

    /// <summary>Water sets and transparency of the loaded map's source: the host's own for a host-resident map, the map's own for an independent one. Empty and null without a map.</summary>
    internal IReadOnlyList<WaterSet> WaterSets { get; }

    /// <summary>Water sets and transparency of the loaded map's source: the host's own for a host-resident map, the map's own for an independent one. Empty and null without a map.</summary>
    internal WaterTransparency WaterTransparency { get; }

    internal IEnumerable<RectangleF> Bounds => _waterAreas.Select(waterArea => waterArea.Bounds);

    internal void BuildRenderList(RenderList renderList)
    {
        foreach (var waterArea in _waterAreas)
        {
            waterArea.BuildRenderList(renderList);
        }
    }
}
