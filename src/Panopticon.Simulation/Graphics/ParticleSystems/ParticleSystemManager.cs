using System;
using System.Collections.Generic;
using System.Numerics;
using Panopticon.Content.Loaders;
using Panopticon.Rendering;
//using Panopticon.Graphics.Rendering;

namespace Panopticon.Graphics.ParticleSystems;

internal sealed class ParticleSystemManager : DisposableBase, IPersistableObject
{
    private readonly IScene3D _scene;
    private readonly AssetLoadContext _loadContext;
    private readonly int _maxParticleCount;

    private readonly RenderBucket _renderBucket;

    private readonly List<ParticleSystem> _particleSystems;

    private uint _previousParticleSystemId;

    public ParticleSystemManager(IScene3D scene, AssetLoadContext assetLoadContext)
    {
        _scene = scene;
        _loadContext = assetLoadContext;
        _maxParticleCount = assetLoadContext.AssetStore.GameData.Current.MaxParticleCount;

        _particleSystems = new List<ParticleSystem>();

        _renderBucket = scene.RenderScene.CreateRenderBucket("Particles", 15);
    }

    private bool EffectsEnabled => _scene.Game.PresentationEffectsEnabled;

    /// <summary>
    /// Returns null when effects are off. Nothing is kept, since no update or render pass runs.
    /// </summary>
    public ParticleSystem Create(
        FXParticleSystemTemplate template,
        ParticleSystem.GetMatrixReferenceDelegate getWorldMatrix,
        Func<float> getVisualScale = null,
        Func<Vector3> getPresentationAnchor = null)
    {
        if (!EffectsEnabled)
        {
            return null;
        }

        ParticleSystem result;

        _particleSystems.Add(
            AddDisposable(
                result = new ParticleSystem(
                    template,
                    _loadContext,
                    getWorldMatrix,
                    getVisualScale,
                    getPresentationAnchor)));

        _renderBucket.AddObject(result);

        return result;
    }

    /// <summary>
    /// Returns null when effects are off; see the overload above.
    /// </summary>
    public ParticleSystem Create(
        FXParticleSystemTemplate template,
        in Matrix4x4 worldMatrix,
        float burstScale = 1f)
    {
        if (!EffectsEnabled)
        {
            return null;
        }

        ParticleSystem result;

        _particleSystems.Add(
            AddDisposable(
                result = new ParticleSystem(
                    template,
                    _loadContext,
                    worldMatrix,
                    burstScale)));

        _renderBucket.AddObject(result);

        return result;
    }

    /// <summary>Read-only view of the live particle systems, for tests.</summary>
    internal IReadOnlyList<ParticleSystem> Systems => _particleSystems;

    public void Remove(ParticleSystem particleSystem)
    {
        if (_particleSystems.Remove(particleSystem))
        {
            _renderBucket.RemoveObject(particleSystem);
            RemoveAndDispose(ref particleSystem);
        }
    }

    public void Update(in TimeInterval gameTime)
    {
        // TODO: Sort by ParticleSystem.Priority.

        var totalParticles = 0;

        for (var i = 0; i < _particleSystems.Count; i++)
        {
            var particleSystem = _particleSystems[i];

            if (particleSystem.State == ParticleSystemState.Inactive)
            {
                continue;
            }

            particleSystem.Update(gameTime);

            if (particleSystem.State == ParticleSystemState.Dead)
            {
                _renderBucket.RemoveObject(particleSystem);
                particleSystem.Dispose();
                RemoveToDispose(particleSystem);
                _particleSystems.RemoveAt(i);
                i--;
            }

            totalParticles += particleSystem.CurrentParticleCount;

            //if (totalParticles > _maxParticleCount)
            //{
            //    break;
            //}
        }
    }

    public void Persist(StatePersister reader)
    {
        reader.PersistVersion(1);

        reader.PersistUInt32(ref _previousParticleSystemId);

        var count = (uint)_particleSystems.Count;
        reader.PersistUInt32(ref count);

        reader.BeginArray("ParticleSystems");
        if (reader.Mode == StatePersistMode.Read)
        {
            for (var i = 0; i < count; i++)
            {
                reader.BeginObject();

                var templateName = "";
                reader.PersistAsciiString(ref templateName);

                if (templateName != string.Empty)
                {
                    var template = _loadContext.AssetStore.FXParticleSystemTemplates.GetByName(templateName);

                    if (EffectsEnabled)
                    {
                        var particleSystem = Create(
                            template,
                            Matrix4x4.Identity); // TODO

                        reader.PersistObject(particleSystem);
                    }
                    else
                    {
                        // The record must still be consumed to keep the following chunks aligned.
                        // The system is built only to read it, then dropped unregistered.
                        using var detached = new ParticleSystem(template, _loadContext, Matrix4x4.Identity);
                        reader.PersistObject(detached);
                    }
                }

                reader.EndObject();
            }
        }
        else
        {
            foreach (var particleSystem in _particleSystems)
            {
                reader.BeginObject();

                var templateName = particleSystem.Template.Name;
                reader.PersistAsciiString(ref templateName);

                reader.PersistObject(particleSystem);

                reader.EndObject();
            }
        }

        reader.EndArray();
    }
}
