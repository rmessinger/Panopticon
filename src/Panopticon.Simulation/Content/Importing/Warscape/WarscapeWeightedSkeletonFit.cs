#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.FileFormats.Pack;

namespace Panopticon.Content.Importing.Warscape;

/// <summary>
/// Chooses the reference skeleton of a weighted mesh by measured fit. The file stores no joint count, so the joint
/// count is the highest joint index over every influence, zero-weight ones included.
/// </summary>
/// <remarks>
/// Eligibility: human when the highest joint is below its bone count; horse, camel, and elephant only when the highest
/// joint plus one equals their bone count. Fit value: for each vertex with two or more influences above
/// <see cref="EvidenceWeight"/>, the largest distance from the first influence's predicted position to the others, all
/// in source metres. The value is the 99th percentile of those distances over the file. Exactly one eligible
/// candidate must have a value at or below <see cref="ToleranceMetres"/>.
/// </remarks>
internal static class WarscapeWeightedSkeletonFit
{
    /// <summary>
    /// Largest accepted fit value, in metres. Measured 99th-percentile values. Correct fits: Empire human median 0.0043,
    /// max 0.054 (873 files); horse 0.0007 and 0.0009 (137); camel 0.027 and 0.180 (4); elephant 0.078 and 0.105 (4).
    /// Closest rejected eligible candidate: 2.07. Napoleon human 0.004 and 0.054 (142); horse 0.0006 and 0.0009 (119);
    /// camel 0.021 and 0.180 (5); closest rejected 2.25.
    /// </summary>
    internal const float ToleranceMetres = 0.25f;

    /// <summary>Influences at or below this weight take no part in the fit.</summary>
    internal const float EvidenceWeight = 0.01f;

    private const double Percentile = 0.99;

    /// <summary>
    /// The reference for <paramref name="file"/>, or null when no part has a vertex (nothing to fit). Throws
    /// <see cref="InvalidDataException"/> when no candidate is eligible, no vertex qualifies, no candidate fits, or more
    /// than one fits.
    /// </summary>
    public static WarscapeWeightedReference? Choose(
        string path,
        WarscapeWeightedMeshFile file,
        IReadOnlyList<WarscapeWeightedReference> references)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(references);

        if (file.Parts.All(part => part.Vertices.Count == 0))
        {
            return null;
        }

        JointScan scan = ScanJoints(file);
        var eligible = references.Where(reference => IsEligible(reference, scan.MaxJoint)).ToList();
        if (eligible.Count == 0)
        {
            throw new InvalidDataException(
                $"WEIGHTED '{path}': joint count matches no skeleton: part '{scan.PartName}' vertex {scan.VertexIndex} " +
                $"references joint {scan.MaxJoint}, so {scan.MaxJoint + 1} joints are needed; available skeletons are " +
                $"{Describe(references)}.");
        }

        if (!HasEvidence(file))
        {
            throw new InvalidDataException(
                $"WEIGHTED '{path}': no fit evidence (no vertex qualifies: none has two influences above {EvidenceWeight}).");
        }

        var values = eligible.Select(reference => (Reference: reference, Value: FitValue(file, reference))).ToList();
        var within = values.Where(entry => entry.Value <= ToleranceMetres).ToList();
        if (within.Count == 0)
        {
            var best = values.OrderBy(entry => entry.Value).First();
            throw new InvalidDataException(
                $"WEIGHTED '{path}': no skeleton fits: best '{best.Reference.Family}' has a 99th-percentile spread of " +
                $"{best.Value} m, above {ToleranceMetres} m.");
        }

        if (within.Count > 1)
        {
            throw new InvalidDataException(
                $"WEIGHTED '{path}': ambiguous skeleton fit: {Describe(within.Select(entry => entry.Reference))} all fit within {ToleranceMetres} m.");
        }

        return within[0].Reference;
    }

    /// <summary>
    /// The 99th-percentile spread for one candidate. Distances are sorted ascending; the value is the entry at
    /// <c>(int)(n * 0.99)</c>.
    /// </summary>
    internal static float FitValue(WarscapeWeightedMeshFile file, WarscapeWeightedReference reference)
    {
        var spreads = new List<float>();
        foreach (WarscapeWeightedPart part in file.Parts)
        {
            foreach (WarscapeWeightedVertex vertex in part.Vertices)
            {
                WarscapeWeightedInfluence[] qualifying = vertex.Influences.Where(influence => influence.Weight > EvidenceWeight).ToArray();
                if (qualifying.Length < 2)
                {
                    continue;
                }

                Vector3 first = Vector3.Transform(qualifying[0].Position, reference.SourceWorlds[(int)qualifying[0].Joint]);
                float spread = 0;
                for (int index = 1; index < qualifying.Length; index++)
                {
                    Vector3 predicted = Vector3.Transform(qualifying[index].Position, reference.SourceWorlds[(int)qualifying[index].Joint]);
                    spread = MathF.Max(spread, Vector3.Distance(first, predicted));
                }

                spreads.Add(spread);
            }
        }

        spreads.Sort();
        return spreads[(int)(spreads.Count * Percentile)];
    }

    private static bool HasEvidence(WarscapeWeightedMeshFile file)
    {
        return file.Parts.Any(part => part.Vertices.Any(vertex => vertex.Influences.Count(influence => influence.Weight > EvidenceWeight) >= 2));
    }

    private static bool IsEligible(WarscapeWeightedReference reference, uint maxJoint)
    {
        if (reference.Family == "human")
        {
            return maxJoint < reference.BoneCount;
        }

        return maxJoint + 1 == (uint)reference.BoneCount;
    }

    private static JointScan ScanJoints(WarscapeWeightedMeshFile file)
    {
        var scan = new JointScan(0, string.Empty, -1);
        bool found = false;
        foreach (WarscapeWeightedPart part in file.Parts)
        {
            for (int vertexIndex = 0; vertexIndex < part.Vertices.Count; vertexIndex++)
            {
                foreach (WarscapeWeightedInfluence influence in part.Vertices[vertexIndex].Influences)
                {
                    if (!found || influence.Joint > scan.MaxJoint)
                    {
                        scan = new JointScan(influence.Joint, part.Name, vertexIndex);
                        found = true;
                    }
                }
            }
        }

        return scan;
    }

    private static string Describe(IEnumerable<WarscapeWeightedReference> references)
    {
        return string.Join(", ", references.Select(reference => $"{reference.Family} ({reference.BoneCount} bones)"));
    }

    private readonly record struct JointScan(uint MaxJoint, string PartName, int VertexIndex);
}
