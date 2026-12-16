using System;
using System.Numerics;
using Panopticon.Graphics.ParticleSystems;
using Panopticon.Terrain;

namespace Panopticon.FX;

/// <summary>
/// Presentation-only subscriber to <see cref="TerrainLogic.CraterApplied"/> that plays the stock
/// MortarDebris and MortarDust bursts at each new crater's centre. It holds no simulation state,
/// draws no random numbers, and never mutates the shared templates (scale is per instance).
/// </summary>
internal sealed class CraterEjectaBurst : DisposableBase
{
    private readonly TerrainLogic _terrainLogic;
    private readonly Func<string, FXParticleSystemTemplate> _templateLookup;
    private readonly Action<FXParticleSystemTemplate, Vector3, float> _createSystem;

    public CraterEjectaBurst(
        TerrainLogic terrainLogic,
        Func<string, FXParticleSystemTemplate> templateLookup,
        Action<FXParticleSystemTemplate, Vector3, float> createSystem)
    {
        _terrainLogic = terrainLogic;
        _templateLookup = templateLookup;
        _createSystem = createSystem;

        terrainLogic.CraterApplied += OnCraterApplied;
        AddDisposeAction(() => terrainLogic.CraterApplied -= OnCraterApplied);
    }

    private void OnCraterApplied(TerrainDeformationStamp stamp)
    {
        var scale = CraterEjectaBurstSettings.ScaleFor(stamp.Radius);

        // Deformed surface height at the crater centre, the same query ParticleSystemFXNugget
        // uses for CreateAtGroundHeight.
        var position = new Vector3(
            stamp.Center.X,
            stamp.Center.Y,
            _terrainLogic.HeightMap.GetHeight(stamp.Center.X, stamp.Center.Y));

        PlaySystem(CraterEjectaBurstSettings.DebrisTemplateName, position, scale);
        PlaySystem(CraterEjectaBurstSettings.DustTemplateName, position, scale);
    }

    private void PlaySystem(string name, Vector3 position, float scale)
    {
        var template = _templateLookup(name);

        if (template is null)
        {
            return;
        }

        _createSystem(template, position, scale);
    }
}
