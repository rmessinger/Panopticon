using System;
using System.Numerics;
using Panopticon.Client;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Data.Ini;
using Panopticon.Mathematics;

namespace Panopticon.Logic.Object;

public sealed class W3dTruckDraw : W3dModelDraw
{
    private readonly W3dTruckDrawModuleData _data;

    private readonly (string name, bool affectedBySteering)[] _boneList;

    private float _tireRollRadians;

    /// <summary>Roll applied to every tire bone, in radians, unwrapped.</summary>
    internal float TireRollRadians => _tireRollRadians;

    internal float TireRotationMultiplier => _data.TireRotationMultiplier;

    internal W3dTruckDraw(W3dTruckDrawModuleData data, Drawable drawable, IGameEngine gameEngine)
        : base(data, drawable, gameEngine)
    {
        _data = data;
        _boneList = new[] {
            (_data.LeftFrontTireBone, true),
            (_data.LeftFrontTireBone2, true),
            (_data.RightFrontTireBone, true),
            (_data.RightFrontTireBone2, true),

            (_data.MidRightFrontTireBone, false),
            (_data.MidLeftFrontTireBone, false),
            (_data.MidRightMidTireBone, false),
            (_data.MidRightMidTireBone2, false),
            (_data.MidLeftMidTireBone, false),
            (_data.MidLeftMidTireBone2, false),
            (_data.MidRightRearTireBone, false),
            (_data.MidLeftRearTireBone, false),

            (_data.LeftRearTireBone, false),
            (_data.LeftRearTireBone2, false),
            (_data.RightRearTireBone, false),
            (_data.RightRearTireBone2, false)
        };
    }

    internal override void Update(in TimeInterval gameTime)
    {
        base.Update(gameTime);

        // The roll derives from the logic-side forward-travel odometer, which accumulates once
        // per authoritative tick where movement is applied; this only reads the total, so render
        // cadence, turning, and reversal cannot change the phase.
        var physics = GameObject?.FindBehavior<PhysicsBehavior>();
        if (physics != null)
        {
            // TireRotationMultiplier is radians per world unit: the original engine adds
            // multiplier x speed (distance per logic frame) straight into the tire bone's
            // Rotate_Y angle, so the product is never converted from degrees.
            _tireRollRadians = _data.TireRotationMultiplier * physics.ForwardTravelDistance;
        }

        foreach (var (boneName, affectedBySteering) in _boneList)
        {
            var yaw = 0.0f;

            if (affectedBySteering)
            {
                yaw = GameObject.SteeringWheelsYaw;
            }

            var boneInstance = FindBoneInstance(boneName);

            if (boneInstance == null)
            {
                continue;
            }

            boneInstance.AnimatedOffset.Rotation = Quaternion.CreateFromYawPitchRoll(0, 0, yaw);
            boneInstance.AnimatedOffset.Rotation *= TireRollQuaternion(_tireRollRadians);
        }
    }

    public override void UpdateConditionState(BitArray<ModelConditionFlag> flags, IRandom random)
    {
        base.UpdateConditionState(flags, random);

        if (flags.BitsChanged)
        {
            for (var i = 0; i < ActiveModelInstance.ModelBoneInstances.Length; i++)
            {
                var bone = ActiveModelInstance.ModelBoneInstances[i];
                if (bone.Name.StartsWith("HEADLIGHT", StringComparison.InvariantCultureIgnoreCase))
                {
                    ActiveModelInstance.BoneVisibilities[i] = flags.Get(ModelConditionFlag.Night);
                }
            }
        }
    }

    internal override void Load(StatePersister reader)
    {
        reader.PersistVersion(1);

        reader.BeginObject("Base");
        base.Load(reader);
        reader.EndObject();
    }

    /// <summary>
    /// Rotation about the model's +Y axle (model space: +X forward, +Z up). A positive angle moves
    /// the top of the tire toward +X, the same axis and sign as the engine's Rotate_Y.
    /// </summary>
    internal static Quaternion TireRollQuaternion(float radians) => Quaternion.CreateFromAxisAngle(Vector3.UnitY, radians);
}

/// <summary>
/// Hardcoded to call for the TreadDebrisRight and TreadDebrisLeft (unless overriden) particle
/// system definitions and allows use of TruckPowerslideSound and TruckLandingSound within the
/// UnitSpecificSounds section of the object.
///
/// This module also includes automatic logic for showing and hiding of HEADLIGHT bones in and
/// out of the NIGHT ModelConditionState.
/// </summary>
public class W3dTruckDrawModuleData : W3dModelDrawModuleData
{
    internal static W3dTruckDrawModuleData Parse(IniParser parser) => parser.ParseBlock(FieldParseTable);

    internal static new readonly IniParseTable<W3dTruckDrawModuleData> FieldParseTable = W3dModelDrawModuleData.FieldParseTable
        .Concat(new IniParseTable<W3dTruckDrawModuleData>
        {
            { "CabRotationMultiplier", (parser, x) => x.CabRotationMultiplier = parser.ParseFloat() },
            { "TrailerRotationMultiplier", (parser, x) => x.TrailerRotationMultiplier = parser.ParseFloat() },
            { "CabBone", (parser, x) => x.CabBone = parser.ParseBoneName() },
            { "TrailerBone", (parser, x) => x.TrailerBone = parser.ParseBoneName() },
            { "RotationDamping", (parser, x) => x.RotationDamping = parser.ParseFloat() },

            { "PowerslideRotationAddition", (parser, x) => x.PowerslideRotationAddition = parser.ParseFloat() },
            { "TireRotationMultiplier", (parser, x) => x.TireRotationMultiplier = (float)UnitConversionPolicy.ScaleInverseLength(parser.ParseFloat()) },
            { "RightFrontTireBone", (parser, x) => x.RightFrontTireBone = parser.ParseBoneName() },
            { "RightFrontTireBone2", (parser, x) => x.RightFrontTireBone2 = parser.ParseBoneName() },
            { "LeftFrontTireBone", (parser, x) => x.LeftFrontTireBone = parser.ParseBoneName() },
            { "LeftFrontTireBone2", (parser, x) => x.LeftFrontTireBone2 = parser.ParseBoneName() },
            { "MidRightFrontTireBone", (parser, x) => x.MidRightFrontTireBone = parser.ParseBoneName() },
            { "MidLeftFrontTireBone", (parser, x) => x.MidLeftFrontTireBone = parser.ParseBoneName() },
            { "MidRightMidTireBone", (parser, x) => x.MidRightMidTireBone = parser.ParseBoneName() },
            { "MidRightMidTireBone2", (parser, x) => x.MidRightMidTireBone2 = parser.ParseBoneName() },
            { "MidLeftMidTireBone", (parser, x) => x.MidLeftMidTireBone = parser.ParseBoneName() },
            { "MidLeftMidTireBone2", (parser, x) => x.MidLeftMidTireBone2 = parser.ParseBoneName() },
            { "MidRightRearTireBone", (parser, x) => x.MidRightRearTireBone = parser.ParseBoneName() },
            { "MidLeftRearTireBone", (parser, x) => x.MidLeftRearTireBone = parser.ParseBoneName() },
            { "RightRearTireBone", (parser, x) => x.RightRearTireBone = parser.ParseBoneName() },
            { "RightRearTireBone2", (parser, x) => x.RightRearTireBone2 = parser.ParseBoneName() },
            { "LeftRearTireBone", (parser, x) => x.LeftRearTireBone = parser.ParseBoneName() },
            { "LeftRearTireBone2", (parser, x) => x.LeftRearTireBone2 = parser.ParseBoneName() },

            { "Dust", (parser, x) => x.Dust = parser.ParseAssetReference() },
            { "DirtSpray", (parser, x) => x.DirtSpray = parser.ParseAssetReference() },
            { "PowerslideSpray", (parser, x) => x.PowerslideSpray = parser.ParseAssetReference() },
            { "StaticModelLODMode", (parser, x) => x.StaticModelLODMode = parser.ParseBoolean() },
            { "WadingParticleSys", (parser, x) => x.WadingParticleSys = parser.ParseString() },
            { "DependencySharedModelFlags", (parser, x) => x.DependencySharedModelFlags = parser.ParseEnumBitArray<ModelConditionFlag>() },
            { "RandomTexture", (parser, x) => x.RandomTexture = RandomTexture.Parse(parser) }
        });

    // Settings for the attached "cab" model on the vehicle
    public float CabRotationMultiplier { get; private set; }
    public float TrailerRotationMultiplier { get; private set; }
    public string CabBone { get; private set; }
    public string TrailerBone { get; private set; }
    public float RotationDamping { get; private set; }

    // Wheel configuration
    public float PowerslideRotationAddition { get; private set; }
    public float TireRotationMultiplier { get; private set; }
    public string RightFrontTireBone { get; private set; }
    public string RightFrontTireBone2 { get; private set; }
    public string LeftFrontTireBone { get; private set; }
    public string LeftFrontTireBone2 { get; private set; }
    public string MidRightFrontTireBone { get; private set; }
    public string MidLeftFrontTireBone { get; private set; }
    public string MidRightMidTireBone { get; private set; }
    public string MidRightMidTireBone2 { get; private set; }
    public string MidLeftMidTireBone { get; private set; }
    public string MidLeftMidTireBone2 { get; private set; }
    public string MidRightRearTireBone { get; private set; }
    public string MidLeftRearTireBone { get; private set; }
    public string RightRearTireBone { get; private set; }
    public string RightRearTireBone2 { get; private set; }
    public string LeftRearTireBone { get; private set; }
    public string LeftRearTireBone2 { get; private set; }

    // Dust spray configuration
    public string Dust { get; private set; }
    public string DirtSpray { get; private set; }
    public string PowerslideSpray { get; private set; }

    [AddedIn(SageGame.Bfme)]
    public bool StaticModelLODMode { get; private set; }

    [AddedIn(SageGame.Bfme)]
    public string WadingParticleSys { get; private set; }

    [AddedIn(SageGame.Bfme)]
    public BitArray<ModelConditionFlag> DependencySharedModelFlags { get; private set; }

    [AddedIn(SageGame.Bfme2Rotwk)]
    public RandomTexture RandomTexture { get; private set; }

    internal override DrawModule CreateDrawModule(Drawable drawable, IGameEngine gameEngine)
    {
        return new W3dTruckDraw(this, drawable, gameEngine);
    }
}
