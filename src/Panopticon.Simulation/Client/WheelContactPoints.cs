#nullable enable

using System;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Content.Loaders;
using Panopticon.Graphics;

namespace Panopticon.Client;

/// <summary>
/// Four tyre contact points of a drawable's model, in the model instance's space: each tyre's
/// computed rest envelope (a point below the hub at the rest contact depth), never the spinning
/// mesh contact, so the pose lift is invariant to wheel roll. Render only; nothing here reads or
/// writes logic state. Vehicles without exactly four tyres (tracked, motorcycles, six-wheel trucks)
/// get no result and keep the existing pose. The imported tyre meshes are shared by every drawable
/// of a model through <see cref="WheelTyreModel"/>.
/// </summary>
internal sealed class WheelContactPoints
{
    private const float MetersPerLegacyUnit = (float)UnitConversionPolicy.GeneralsFeetToMeters;

    /// <summary>Tyres per vehicle that the four-contact pose fits.</summary>
    internal const int TyreCount = 4;

    /// <summary>Vertices within this height (0.5 legacy units, in meters) of the tyre's lowest instance-space vertex form its contact band.</summary>
    private const float ContactBandHeight = 0.5f * MetersPerLegacyUnit;

    private const int MinimumBandVertices = 3;

    private const float MinimumContactSpacing = 1e-3f * MetersPerLegacyUnit;

    /// <summary>Largest distance (0.01 legacy units, in meters) from the spanning line at which four contacts still count as collinear.</summary>
    private const float CollinearTolerance = 1e-2f * MetersPerLegacyUnit;

    /// <summary>
    /// Falsification toggle for the rest envelope: false resolves contacts from the posed, spinning
    /// vertices exactly as before the envelope existed. Test-only; always true in shipped builds.
    /// </summary>
    internal static bool RestEnvelopeEnabled = true;

    /// <summary>
    /// Writes the four tyre contacts (first four entries of <paramref name="contacts"/>) and returns true,
    /// or returns false and writes nothing when the model has no valid set of exactly four tyres.
    /// </summary>
    public bool TryGetContacts(ModelInstance? modelInstance, AssetLoadContext loadContext, Span<Vector3> contacts)
    {
        ArgumentNullException.ThrowIfNull(loadContext);
        ArgumentOutOfRangeException.ThrowIfLessThan(contacts.Length, TyreCount);

        if (modelInstance == null)
        {
            return false;
        }

        var entry = WheelTyreModel.GetOrImport(modelInstance.Model, loadContext);
        var tyres = entry.Tyres;

        if (tyres.Count != TyreCount)
        {
            return false;
        }

        var points = new Vector3[TyreCount];
        var restContacts = RestEnvelopeEnabled ? entry.RestContacts : null;

        if (restContacts != null)
        {
            restContacts.CopyTo(points, 0);
        }
        else
        {
            for (var index = 0; index < TyreCount; index++)
            {
                if (!TryContact(modelInstance, tyres[index], out points[index]))
                {
                    return false;
                }
            }
        }

        if (!IsValidLayout(points))
        {
            return false;
        }

        points.CopyTo(contacts);
        return true;
    }

    private static bool TryContact(ModelInstance modelInstance, WheelTyreModel.TyreMesh tyre, out Vector3 contact)
    {
        contact = default;

        if (tyre.BoneIndex < 0 || tyre.BoneIndex >= modelInstance.AbsoluteBoneTransforms.Length)
        {
            return false;
        }

        var transform = modelInstance.RelativeBoneTransforms[tyre.BoneIndex];
        var posed = new Vector3[tyre.Vertices.Length];

        for (var index = 0; index < posed.Length; index++)
        {
            posed[index] = Vector3.Transform(tyre.Vertices[index], transform);
        }

        return TryGetLowestBandContact(posed, out contact);
    }

    /// <summary>Mean of the posed vertices within <see cref="ContactBandHeight"/> of the lowest one; false below <see cref="MinimumBandVertices"/>.</summary>
    internal static bool TryGetLowestBandContact(ReadOnlySpan<Vector3> posedVertices, out Vector3 contact)
    {
        contact = default;

        var lowest = float.MaxValue;

        foreach (var vertex in posedVertices)
        {
            lowest = MathF.Min(lowest, vertex.Z);
        }

        var sum = Vector3.Zero;
        var count = 0;

        foreach (var vertex in posedVertices)
        {
            if (vertex.Z <= lowest + ContactBandHeight)
            {
                sum += vertex;
                count++;
            }
        }

        if (count < MinimumBandVertices)
        {
            return false;
        }

        contact = sum / count;
        return true;
    }

    private static bool IsValidLayout(Vector3[] points)
    {
        for (var first = 0; first < points.Length; first++)
        {
            for (var second = first + 1; second < points.Length; second++)
            {
                if (Vector3.Distance(points[first], points[second]) < MinimumContactSpacing)
                {
                    return false;
                }
            }
        }

        // Collinear contacts leave the best-fit plane undefined: find the farthest pair and test the rest against its line.
        var farthestA = 0;
        var farthestB = 1;
        var farthest = -1f;

        for (var first = 0; first < points.Length; first++)
        {
            for (var second = first + 1; second < points.Length; second++)
            {
                var distance = Vector3.Distance(points[first], points[second]);

                if (distance > farthest)
                {
                    farthest = distance;
                    farthestA = first;
                    farthestB = second;
                }
            }
        }

        var direction = Vector3.Normalize(points[farthestB] - points[farthestA]);
        var maxOffset = points.Max(point => Vector3.Cross(point - points[farthestA], direction).Length());
        return maxOffset >= CollinearTolerance;
    }
}
