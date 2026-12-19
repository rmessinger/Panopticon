using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Content.Loaders;
using Panopticon.Graphics.Shaders;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;
using Panopticon.Rendering;
using Panopticon.Utilities.Extensions;
using Veldrid;

namespace Panopticon.Graphics.ParticleSystems;

[DebuggerDisplay("ParticleSystem {Template.Name}")]
public sealed class ParticleSystem : RenderObject, IPersistableObject
{
    public const int KeyframeCount = 8;

    // The original engine caps the per-particle start-size bonus at MAX_SIZE_BONUS = 50 source units.
    private const float MaxSizeBonus = 50f * (float)UnitConversionPolicy.GeneralsFeetToMeters;

    // Placeholder world-space culling radius around a metric world position; used only for frustum culling.
    private const float CullingBoundingRadius = 10f * (float)UnitConversionPolicy.GeneralsFeetToMeters;

    public delegate ref readonly Matrix4x4 GetMatrixReferenceDelegate();

    private readonly GetMatrixReferenceDelegate _getWorldMatrix;

    /// <summary>
    /// Optional presentation-only visual scale (WI-G10-02). When it returns a value other
    /// than 1 the world matrix is scaled by value, keeping engine FX aligned with resized
    /// aircraft without mutating the shared bone transform the delegate exposes.
    /// </summary>
    private readonly Func<float> _getVisualScale;

    private readonly Func<Vector3> _getPresentationAnchor;
    private readonly Matrix4x4 _worldMatrix;

    private readonly float _burstScale = 1f;

    private readonly FXParticleEmissionVelocityBase _velocityType;
    private readonly FXParticleEmissionVolumeBase _volumeType;

    private readonly Material _particleMaterial;

    private int _initialDelay;

    private readonly float _startSizeRate;

    private float _startSize;

    internal readonly ParticleColorKeyframe[] ColorKeyframes = new ParticleColorKeyframe[KeyframeCount];

    private TimeSpan _nextUpdate;

    private int _timer;
    private int _nextBurst;

    private uint _systemId;

    private ObjectId _attachedToDrawableId;
    private ObjectId _attachedToObjectId;

    private bool _localTransformIsIdentity = true;
    private Matrix4x3 _localTransform = Matrix4x3.Identity;

    private bool _worldTransformIsIdentity = true;
    private Matrix4x3 _worldTransform = Matrix4x3.Identity;

    private uint _unknownInt1;
    private uint _unknownInt2;
    private uint _unknownInt3;
    private uint _unknownInt4;
    private uint _unknownInt5;
    private bool _hasInfiniteLifetime;
    private float _unknownFloat1;
    private bool _unknownBool1;
    private Vector3 _position;
    private Vector3 _positionPrevious;
    private bool _unknownBool2;
    private uint _slaveSystemId;
    private uint _masterSystemId;

    private Particle[] _particles;
    private readonly List<int> _deadList;

    private readonly DeviceBuffer _vertexBuffer;
    private readonly ParticleShaderResources.ParticleVertex[] _vertices;

    private readonly DeviceBuffer _indexBuffer;
    private readonly uint _numIndices;

    public FXParticleSystemTemplate Template { get; }

    public ParticleSystemState State { get; private set; }

    public int CurrentParticleCount { get; private set; }

    /// <summary>Per-instance multiplier on emitted particle size, size growth, and emission velocity; the shared template is unchanged.</summary>
    internal float BurstScale => _burstScale;

    /// <summary>Translation of the fixed world matrix (zero for delegate-driven systems).</summary>
    internal Vector3 EmitterPosition => _worldMatrix.Translation;

    /// <summary>
    /// Particle slots including dead ones; empty for systems that never emit (test use only).
    /// </summary>
    internal ReadOnlySpan<Particle> Particles => _particles is null ? ReadOnlySpan<Particle>.Empty : _particles;

    public override string DebugName { get; }

    public override MaterialPass MaterialPass { get; }

    public override AxisAlignedBoundingBox BoundingBox =>
        AxisAlignedBoundingBox.CreateFromSphere(
            new BoundingSphere(
                _worldTransform.Translation,
                CullingBoundingRadius)); // TODO

    internal ParticleSystem(
        FXParticleSystemTemplate template,
        AssetLoadContext loadContext,
        GetMatrixReferenceDelegate getWorldMatrix,
        Func<float> getVisualScale = null,
        Func<Vector3> getPresentationAnchor = null)
        : this(template, loadContext)
    {
        _getWorldMatrix = getWorldMatrix;
        _getVisualScale = getVisualScale;
        _getPresentationAnchor = getPresentationAnchor;
    }

    internal ParticleSystem(
        FXParticleSystemTemplate template,
        AssetLoadContext loadContext,
        in Matrix4x4 worldMatrix,
        float burstScale = 1f)
        : this(template, loadContext)
    {
        _worldMatrix = worldMatrix;
        _burstScale = burstScale;
    }

    private ParticleSystem(
        FXParticleSystemTemplate template,
        AssetLoadContext loadContext)
    {
        Template = template;

        var maxParticles = CalculateMaxParticles();

        // If this system never emits any particles, there's no reason to fully initialise it.
        if (maxParticles == 0)
        {
            return;
        }

        // TODO: This might not always be the right thing to do?
        if (template.ParticleTexture?.Value == null)
        {
            return;
        }

        DebugName = $"ParticleSystem_{Template.Name}";

        var particleShaderSet = loadContext.ShaderSetStore.GetParticleShaderSet();

        _particleMaterial = particleShaderSet.GetMaterial(Template);

        MaterialPass = new MaterialPass(_particleMaterial, null);

        _velocityType = Template.EmissionVelocity;
        _volumeType = Template.EmissionVolume;

        _initialDelay = Template.InitialDelay.GetRandomInt();

        _startSizeRate = Template.StartSizeRate.GetRandomFloat();
        _startSize = 0;

        for (var i = 0; i < KeyframeCount; i++)
        {
            ColorKeyframes[i] = new ParticleColorKeyframe(Template.Colors.ColorKeyframes[i]);
        }

        _particles = new Particle[maxParticles];
        for (var i = 0; i < _particles.Length; i++)
        {
            _particles[i] = new Particle(this);
        }

        _deadList = new List<int>();
        _deadList.AddRange(Enumerable.Range(0, maxParticles));

        var numVertices = maxParticles * 4;
        _vertexBuffer = AddDisposable(loadContext.GraphicsDevice.ResourceFactory.CreateBuffer(
            new BufferDescription(
                (uint)(ParticleShaderResources.ParticleVertex.VertexDescriptor.Stride * numVertices),
                BufferUsage.VertexBuffer | BufferUsage.Dynamic)));

        _vertices = new ParticleShaderResources.ParticleVertex[numVertices];

        _indexBuffer = AddDisposable(CreateIndexBuffer(
            loadContext.GraphicsDevice,
            maxParticles,
            out _numIndices));

        State = ParticleSystemState.Active;
    }

    public void Activate()
    {
        if (State == ParticleSystemState.Inactive)
        {
            State = ParticleSystemState.Active;
        }
    }

    public void Deactivate()
    {
        if (State == ParticleSystemState.Active)
        {
            State = ParticleSystemState.Inactive;
        }
    }

    public void Finish()
    {
        State = ParticleSystemState.Finished;
    }

    private static DeviceBuffer CreateIndexBuffer(GraphicsDevice graphicsDevice, int maxParticles, out uint numIndices)
    {
        numIndices = (uint)maxParticles * 2 * 3; // Two triangles per particle.
        var indices = new ushort[numIndices];
        var indexCounter = 0;
        for (ushort i = 0; i < maxParticles * 4; i += 4)
        {
            indices[indexCounter++] = (ushort)(i + 0);
            indices[indexCounter++] = (ushort)(i + 2);
            indices[indexCounter++] = (ushort)(i + 1);

            indices[indexCounter++] = (ushort)(i + 1);
            indices[indexCounter++] = (ushort)(i + 2);
            indices[indexCounter++] = (ushort)(i + 3);
        }

        var result = graphicsDevice.CreateStaticBuffer(
            indices,
            BufferUsage.IndexBuffer);

        return result;
    }

    private int CalculateMaxParticles()
    {
        var maxLifetime = Template.SystemLifetime > 0
            ? Math.Min(Template.Lifetime.High, Template.SystemLifetime)
            : Template.Lifetime.High;
        // Emission delays are truncated to whole ticks, and particles remain alive
        // through their lifetime tick. Reserve complete bursts for that overlap.
        var burstCount = (int)MathF.Ceiling(Template.BurstCount.High);
        var burstInterval = Math.Max((int)Template.BurstDelay.Low + 1, 1);
        return burstCount * (1 + (int)MathF.Ceiling((maxLifetime + 1) / burstInterval));
    }

    internal bool Update(in TimeInterval gameTime)
    {
        if (_particles == null)
        {
            return false;
        }

        if (gameTime.TotalTime < _nextUpdate)
        {
            return false;
        }

        if (_nextUpdate == TimeSpan.Zero)
        {
            _nextUpdate = gameTime.TotalTime;
        }

        _nextUpdate += TimeSpan.FromSeconds(1 / 30.0f);

        if (_initialDelay > 0)
        {
            _initialDelay -= 1;
            return false;
        }

        ref readonly var worldMatrix = ref GetWorldMatrix();

        var visualScale = _getVisualScale?.Invoke() ?? 1f;

        if (visualScale != 1f)
        {
            // WI-G10-03: bone absolutes carry unscaled world placement, so the uniform
            // scale is conjugated about the model's world anchor to match ModelMesh.
            var anchor = _getPresentationAnchor?.Invoke() ?? Vector3.Zero;

            (worldMatrix
                * Matrix4x4.CreateTranslation(-anchor)
                * Matrix4x4.CreateScale(visualScale)
                * Matrix4x4.CreateTranslation(anchor)).ToMatrix4x3(out _worldTransform);
        }
        else
        {
            // TODO: Use _localTransform too.
            worldMatrix.ToMatrix4x3(out _worldTransform);
        }

        if (Template.SystemLifetime != 0 && _timer > Template.SystemLifetime)
        {
            State = ParticleSystemState.Finished;
        }

        for (var i = 0; i < _particles.Length; i++)
        {
            ref var particle = ref _particles[i];

            if (particle.Dead)
            {
                continue;
            }

            if (particle.Timer > particle.Lifetime)
            {
                particle.Dead = true;
                _deadList.Add(i);
            }
        }

        if (State == ParticleSystemState.Active)
        {
            EmitParticles();
        }

        var particleCount = 0;

        for (var i = 0; i < _particles.Length; i++)
        {
            ref var particle = ref _particles[i];

            if (particle.Dead)
            {
                continue;
            }

            UpdateParticle(ref particle);

            particleCount++;
        }

        CurrentParticleCount = particleCount;

        if (particleCount == 0 && State == ParticleSystemState.Finished)
        {
            State = ParticleSystemState.Dead;
        }

        _timer += 1;

        return true;
    }

    private void EmitParticles()
    {
        if (_nextBurst > 0)
        {
            _nextBurst -= 1;
            return;
        }

        _nextBurst = Template.BurstDelay.GetRandomInt();

        var burstCount = Template.BurstCount.GetRandomInt();

        for (var i = 0; i < burstCount; i++)
        {
            var ray = _volumeType.GetRay();

            var velocity = (_velocityType?.GetVelocity(ray.Direction, Template.EmissionVolume) ?? Vector3.Zero) * _burstScale;

            // TODO: Look at Definition.Type == Streak, etc.

            ref var newParticle = ref FindDeadParticleOrCreateNewOne();

            var worldPosition = Vector3Utility.Transform(ray.Position, _worldTransform);

            var worldVelocity = Vector3Utility.TransformNormal(velocity, _worldTransform);

            InitializeParticle(
                ref newParticle,
                worldPosition,
                worldVelocity,
                _startSize);

            // TODO: Is this definitely incremented per particle, not per burst?
            _startSize = Math.Min(_startSize + _startSizeRate, MaxSizeBonus);
        }
    }

    private void InitializeParticle(
        ref Particle particle,
        in Vector3 position,
        in Vector3 velocity,
        float startSize)
    {
        particle.Dead = false;
        particle.Timer = 0;

        particle.Position = position;
        particle.Velocity = velocity;

        var update = (FXParticleUpdateDefault)Template.Update;

        particle.AngleZ = update.AngleZ.GetRandomFloat();
        particle.AngularRateZ = update.AngularRateZ.GetRandomFloat();
        particle.AngularDamping = update.AngularDamping.GetRandomFloat();

        particle.Lifetime = Template.Lifetime.GetRandomInt();

        // The original engine realizes this random range as raw/255 once when building the
        // runtime particle system from its template (see Thyme's ParticleSystem construction),
        // so the value picked per particle here must be divided by 255 too.
        particle.ColorScale = Template.Colors.ColorScale.GetRandomFloat() / 255.0f;

        particle.Size = (startSize + Template.Size.GetRandomFloat()) * _burstScale;
        particle.SizeRate = update.SizeRate.GetRandomFloat() * _burstScale;
        particle.SizeRateDamping = update.SizeRateDamping.GetRandomFloat();

        var physics = (FXParticleDefaultPhysics)Template.Physics;
        particle.VelocityDamping = physics != null ? physics.VelocityDamping.GetRandomFloat() : 0.0f;

        if (Template.Alpha is not null)
        {
            for (var i = 0; i < KeyframeCount; i++)
            {
                particle.AlphaKeyframes[i] = new ParticleAlphaKeyframe(Template.Alpha.AlphaKeyframes[i]);
            }
        }
    }

    private ref Particle FindDeadParticleOrCreateNewOne()
    {
        if (_deadList.Count == 0)
        {
            throw new InvalidOperationException("Ran out of available particles; this should never happen.");
        }

        var first = _deadList[0];

        _deadList.RemoveAt(0);

        return ref _particles[first];
    }

    private void UpdateParticle(ref Particle particle)
    {
        var physics = (FXParticleDefaultPhysics)Template.Physics;

        particle.Velocity *= particle.VelocityDamping;

        if (physics != null)
        {
            particle.Velocity.Z += physics.Gravity;
        }

        var totalVelocity = particle.Velocity;

        if (physics != null)
        {
            totalVelocity += physics.DriftVelocity;
        }

        particle.Position += totalVelocity;

        particle.Size = Math.Max(particle.Size + particle.SizeRate, 0.001f);
        particle.SizeRate *= particle.SizeRateDamping;

        particle.AngleZ += particle.AngularRateZ;
        particle.AngularRateZ *= particle.AngularDamping;

        FindKeyframes(particle.Timer, ColorKeyframes, out var nextC, out var prevC);

        if (!prevC.Equals(nextC))
        {
            var colorInterpoland = (float)(particle.Timer - prevC.Time) / (nextC.Time - prevC.Time);
            particle.Color = Vector3.Lerp(prevC.Color, nextC.Color, colorInterpoland);
        }
        else
        {
            particle.Color = prevC.Color;
        }

        // particle.Color is recomputed from the keyframe table every frame rather than carried
        // over from the previous frame, so ColorScale (a flat per-frame increment in the original
        // engine) must be scaled by elapsed frames here to reproduce the same cumulative total.
        var colorScaleTotal = particle.ColorScale * particle.Timer;
        particle.Color.X += colorScaleTotal;
        particle.Color.Y += colorScaleTotal;
        particle.Color.Z += colorScaleTotal;

        particle.Color = Vector3.Clamp(particle.Color, Vector3.Zero, Vector3.One);

        if (particle.AlphaKeyframes.Length > 1)
        {
            FindKeyframes(particle.Timer, particle.AlphaKeyframes, out var nextA, out var prevA);

            if (!prevA.Equals(nextA))
            {
                var alphaInterpoland = (float)(particle.Timer - prevA.Time) / (nextA.Time - prevA.Time);
                particle.Alpha = MathUtility.Lerp(prevA.Alpha, nextA.Alpha, alphaInterpoland);
            }
            else
            {
                particle.Alpha = prevA.Alpha;
            }
        }
        else
        {
            particle.Alpha = 1;
        }

        particle.Timer += 1;
    }

    private static void FindKeyframes<T>(
        int timer,
        T[] keyFrames,
        out T next, out T prev)
        where T : struct, IParticleKeyframe
    {
        prev = keyFrames[0];
        next = prev;

        for (var i = 1; i < keyFrames.Length; i++)
        {
            var keyFrame = keyFrames[i];

            // A Time of 0 on any keyframe after the first marks an unused slot - either an
            // explicit sentinel in the INI data, or a trailing entry the template never assigned
            // (see Thyme's Particle::Compute_Color_Rate/Compute_Alpha_Rate, which checks
            // "frame != 0" on the target keyframe to decide whether a further transition exists).
            // There is no further real keyframe to move towards, so freeze at the last one
            // reached (`prev`) instead of interpolating. Without this, `next` would fall through
            // to its initial value (keyFrames[0]), which can have a different value than `prev`
            // despite sharing Time == 0, causing a divide-by-zero (and NaN/Infinity color/alpha)
            // in the interpolation below.
            if (keyFrame.Time == 0)
            {
                next = prev;
                break;
            }

            if (keyFrame.Time >= timer)
            {
                next = keyFrame;
                break;
            }

            prev = keyFrame;
            next = keyFrame;
        }
    }

    private void UpdateVertexBuffer(CommandList commandList)
    {
        var vertexIndex = 0;

        for (var i = 0; i < _particles.Length; i++)
        {
            ref var particle = ref _particles[i];

            var particleVertex = new ParticleShaderResources.ParticleVertex
            {
                Position = particle.Position,
                Size = particle.Dead ? 0 : particle.Size,
                Color = particle.Color,
                Alpha = particle.Alpha,
                AngleZ = particle.AngleZ,
            };

            // Repeat vertices 4 times; in the vertex shader, these will be transformed
            // into the 4 corners of a quad.
            _vertices[vertexIndex++] = particleVertex;
            _vertices[vertexIndex++] = particleVertex;
            _vertices[vertexIndex++] = particleVertex;
            _vertices[vertexIndex++] = particleVertex;
        }

        commandList.UpdateBuffer(_vertexBuffer, 0, _vertices);
    }

    public override void Render(CommandList commandList)
    {
        if (State == ParticleSystemState.Inactive)
        {
            return;
        }

        UpdateVertexBuffer(commandList);

        commandList.SetVertexBuffer(0, _vertexBuffer);

        commandList.SetIndexBuffer(_indexBuffer, IndexFormat.UInt16);

        commandList.DrawIndexed(_numIndices, 1, 0, 0, 0);
    }

    private ref readonly Matrix4x4 GetWorldMatrix()
    {
        if (_getWorldMatrix != null)
        {
            return ref _getWorldMatrix();
        }
        else
        {
            return ref _worldMatrix;
        }
    }

    public void Persist(StatePersister reader)
    {
        reader.PersistVersion(1);

        reader.PersistObject(Template.LegacyTemplate, "TemplateData");

        reader.PersistUInt32(ref _systemId);
        reader.PersistObjectId(ref _attachedToDrawableId);
        reader.PersistObjectId(ref _attachedToObjectId);
        reader.PersistBoolean(ref _localTransformIsIdentity);
        reader.PersistMatrix4x3(ref _localTransform, readVersion: false);
        reader.PersistBoolean(ref _worldTransformIsIdentity);
        reader.PersistMatrix4x3(ref _worldTransform, readVersion: false);
        reader.PersistUInt32(ref _unknownInt1); // Maybe _nextBurst
        reader.PersistUInt32(ref _unknownInt2);
        reader.PersistUInt32(ref _unknownInt3);
        reader.PersistUInt32(ref _unknownInt4);
        reader.PersistUInt32(ref _unknownInt5);
        reader.PersistBoolean(ref _hasInfiniteLifetime);
        reader.PersistSingle(ref _unknownFloat1);
        reader.PersistBoolean(ref _unknownBool1);

        reader.BeginArray("UnknownFloats");
        for (var i = 0; i < 6; i++)
        {
            var unknown25 = 1.0f;
            reader.PersistSingleValue(ref unknown25);
            if (unknown25 != 1.0f)
            {
                throw new InvalidStateException();
            }
        }

        reader.EndArray();

        reader.PersistVector3(ref _position);
        reader.PersistVector3(ref _positionPrevious);
        reader.PersistBoolean(ref _unknownBool2);
        reader.PersistUInt32(ref _slaveSystemId);
        reader.PersistUInt32(ref _masterSystemId);

        var numParticles = (uint)(_particles?.Length ?? 0);
        reader.PersistUInt32(ref numParticles);

        if (reader.Mode == StatePersistMode.Read)
        {
            // TODO: Shouldn't do this.
            _particles = new Particle[Math.Max(_particles.Length, numParticles)];

            for (var i = numParticles; i < _particles.Length; i++)
            {
                _particles[i] = new Particle(this);
            }
        }

        reader.BeginArray("Particles");
        for (var i = 0; i < numParticles; i++)
        {
            if (reader.Mode == StatePersistMode.Read)
            {
                _particles[i] = new Particle(this);
            }

            reader.PersistObjectValue(ref _particles[i]);
        }

        reader.EndArray();
    }
}

public enum ParticleSystemState
{
    Inactive,
    Active,
    Finished,
    Dead
}

internal struct ParticleColorKeyframe : IParticleKeyframe, IPersistableObject
{
    public uint Time;
    public Vector3 Color;

    uint IParticleKeyframe.Time => Time;

    public ParticleColorKeyframe(RgbColorKeyframe keyframe)
    {
        Time = keyframe.Time;
        Color = keyframe.Color.ToVector3();
    }

    public ParticleColorKeyframe(uint time, in Vector3 color)
    {
        Time = time;
        Color = color;
    }

    public void Persist(StatePersister persister)
    {
        persister.PersistVector3(ref Color);
        persister.PersistUInt32(ref Time);
    }
}

internal interface IParticleKeyframe
{
    uint Time { get; }
}
