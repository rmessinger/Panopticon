using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Shogun2;
using Panopticon.Content.Importing.Warscape;
using Panopticon.FileFormats.Pack;
using Panopticon.IO;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>
/// Compares each unit's animation table skeleton type with the fitted family of every LOD file it draws, for the
/// soldier model and the mount model (and its mount variants). Skeleton types are <c>man</c>, <c>horse</c>,
/// <c>camel</c>, and <c>elephant</c>.
/// </summary>
internal static class WarscapeWeightedCrossCheck
{
    private static readonly Dictionary<string, string> FamilyOfSkeleton = new(StringComparer.Ordinal)
    {
        ["man"] = "human",
        ["horse"] = "horse",
        ["camel"] = "camel",
        ["elephant"] = "elephant",
    };

    public static (int Agreed, int NotFitted, int UnknownSkeleton, List<string> Disagreements, List<string> Lines) Run(
        WarscapeTitle title,
        FileSystem fileSystem,
        WarscapeWeightedCensus census)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentNullException.ThrowIfNull(census);

        var tables = WarscapeTables.Load(fileSystem, WarscapeSchemas.For(title));
        var binder = new WarscapeAnimationBinder(fileSystem);
        var families = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in census.FamilyByPath)
        {
            families[Norm(pair.Key)] = pair.Value;
        }

        var lodsByKey = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (DbRow row in tables.WarscapeAnimatedLod.Rows)
        {
            string key = row.Get<string>("animated");
            if (!lodsByKey.TryGetValue(key, out List<string>? files))
            {
                files = new List<string>();
                lodsByKey[key] = files;
            }

            files.Add(Norm(row.Get<string>("filename")));
        }

        var animatedKeys = new HashSet<string>(
            tables.WarscapeAnimated.Rows.Select(row => row.Get<string>("key")),
            StringComparer.OrdinalIgnoreCase);
        var mountVariants = ReadMountVariants(fileSystem);

        var agreed = 0;
        var notFitted = 0;
        var unknown = 0;
        var disagreements = new List<string>();
        var agreeCounts = new SortedDictionary<string, int>(StringComparer.Ordinal);

        foreach (DbRow unit in tables.UnitStatsLand.Rows)
        {
            string unitKey = unit.Get<string>("key");
            foreach ((string modelColumn, string tableColumn, bool isMount) in new[]
            {
                ("soldier_model", "man_animations_table", false),
                ("mount_model", "mount_animations_table", true),
            })
            {
                string? model = unit.Get<string?>(modelColumn);
                string? tableName = unit.Get<string?>(tableColumn);
                if (string.IsNullOrEmpty(model) || string.IsNullOrEmpty(tableName))
                {
                    continue;
                }

                var table = binder.FindTable(tableName);
                if (table is null)
                {
                    unknown++;
                    continue;
                }

                var animatedNames = new List<string>();
                if (animatedKeys.Contains(model))
                {
                    animatedNames.Add(model);
                }

                if (isMount && mountVariants.TryGetValue(model, out List<string>? variants))
                {
                    animatedNames.AddRange(variants);
                }

                foreach (string animated in animatedNames)
                {
                    if (!lodsByKey.TryGetValue(animated, out List<string>? lods))
                    {
                        continue;
                    }

                    foreach (string lod in lods)
                    {
                        if (!families.TryGetValue(lod, out string? family))
                        {
                            notFitted++;
                            continue;
                        }

                        if (!FamilyOfSkeleton.TryGetValue(table.SkeletonType, out string? wanted))
                        {
                            unknown++;
                            disagreements.Add($"{unitKey} {modelColumn} {lod}: skeleton type '{table.SkeletonType}' is not one of the four");
                            continue;
                        }

                        if (wanted == family)
                        {
                            agreed++;
                            string label = $"{modelColumn} {table.SkeletonType} {family}";
                            agreeCounts[label] = agreeCounts.GetValueOrDefault(label) + 1;
                        }
                        else
                        {
                            disagreements.Add($"{unitKey} {modelColumn} {lod}: table '{tableName}' skeleton '{table.SkeletonType}' vs fitted '{family}'");
                        }
                    }
                }
            }
        }

        var lines = new List<string>
        {
            $"[{title}] cross-check agree {agreed}; not fitted {notFitted}; unknown skeleton or table {unknown}; disagreements {disagreements.Count}",
        };
        lines.AddRange(agreeCounts.Select(pair => $"[{title}] agree {pair.Key}: {pair.Value}"));
        lines.AddRange(disagreements.Select(line => $"[{title}] DISAGREE {line}"));
        return (agreed, notFitted, unknown, disagreements, lines);
    }

    /// <summary>
    /// Asserts the basis of every reference pose the title loads. The engine bind world translation of each bone (the
    /// inverse of its inverse bind) equals the converted source world translation within 1e-3. For human and horse,
    /// Left bones have engine Y above 0, Right bones below 0, and each toe is further along engine X than LeftFoot.
    /// </summary>
    public static IReadOnlyList<string> AssertReferencePoses(FileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);

        var lines = new List<string>();
        IReadOnlyList<WarscapeWeightedReference> references = WarscapeWeightedReferences.For(fileSystem);
        Assert.NotEmpty(references);
        foreach (WarscapeWeightedReference reference in references)
        {
            var engine = new Vector3[reference.BoneCount];
            for (int bone = 0; bone < reference.BoneCount; bone++)
            {
                ImportedBone imported = reference.Skeleton.Bones[bone];
                Assert.True(
                    Matrix4x4.Invert(imported.InverseBindMatrix, out Matrix4x4 world),
                    $"{reference.Family} bone {bone} '{imported.Name}' has a singular inverse bind");
                engine[bone] = world.Translation;
                Vector3 expected = Shogun2AxisSystem.ToEnginePosition(reference.SourceWorlds[bone].Translation);
                Assert.True(
                    Vector3.Distance(expected, world.Translation) <= 1e-3f,
                    $"{reference.Family} bone {bone} '{imported.Name}': engine {world.Translation}, expected {expected}");
            }

            lines.Add($"[{reference.Family}] {reference.BoneCount} bones: engine bind translations match the source basis within 1e-3");
            if (reference.Family is "human" or "horse")
            {
                AssertSides(reference, engine, lines);
            }
        }

        return lines;
    }

    private static void AssertSides(WarscapeWeightedReference reference, Vector3[] engine, List<string> lines)
    {
        IReadOnlyList<ImportedBone> bones = reference.Skeleton.Bones;
        string family = reference.Family;
        var left = Enumerable.Range(0, bones.Count).Where(bone => bones[bone].Name.StartsWith("Left", StringComparison.Ordinal)).ToList();
        var right = Enumerable.Range(0, bones.Count).Where(bone => bones[bone].Name.StartsWith("Right", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(left);
        Assert.NotEmpty(right);
        foreach (int bone in left)
        {
            Assert.True(engine[bone].Y > 0, $"{family} '{bones[bone].Name}' has engine Y {engine[bone].Y}, expected above 0");
        }

        foreach (int bone in right)
        {
            Assert.True(engine[bone].Y < 0, $"{family} '{bones[bone].Name}' has engine Y {engine[bone].Y}, expected below 0");
        }

        int foot = Enumerable.Range(0, bones.Count).FirstOrDefault(bone => bones[bone].Name == "LeftFoot", -1);
        Assert.True(foot >= 0, $"{family} has no LeftFoot bone");
        var toes = left.Where(bone => bones[bone].Name.Contains("Toe", StringComparison.OrdinalIgnoreCase)).ToList();
        if (family == "human")
        {
            Assert.NotEmpty(toes);
        }

        foreach (int toe in toes)
        {
            Assert.True(
                engine[toe].X > engine[foot].X,
                $"{family} '{bones[toe].Name}' engine X {engine[toe].X} is not beyond LeftFoot {engine[foot].X}");
        }

        lines.Add($"[{family}] sides: {left.Count} Left above 0, {right.Count} Right below 0; toes {toes.Count} beyond LeftFoot");
    }

    /// <summary>Mount model to variant file names, from <c>mount_variants_tables</c> (string, string, f32 rows).</summary>
    private static Dictionary<string, List<string>> ReadMountVariants(FileSystem fileSystem)
    {
        var result = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var entries = fileSystem.GetFilesInDirectory(@"db\mount_variants_tables").ToList();
        if (entries.Count == 0)
        {
            return result;
        }

        if (entries.Count != 1)
        {
            throw new InvalidDataException($"Expected one mount_variants table file, found {entries.Count}.");
        }

        byte[] data;
        using (Stream stream = entries[0].Open())
        using (var buffer = new MemoryStream())
        {
            stream.CopyTo(buffer);
            data = buffer.ToArray();
        }

        int offset = data.Length >= 4 && data[0] == 0xFC && data[1] == 0xFD && data[2] == 0xFE && data[3] == 0xFF ? 9 : 1;
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));
        offset += 4;
        for (uint index = 0; index < count; index++)
        {
            string mountModel = ReadString(data, ref offset);
            string file = ReadString(data, ref offset);
            offset += 4;
            if (!result.TryGetValue(mountModel, out List<string>? files))
            {
                files = new List<string>();
                result[mountModel] = files;
            }

            files.Add(Norm(file));
        }

        if (offset != data.Length)
        {
            throw new InvalidDataException($"mount_variants table has {data.Length - offset} unread bytes.");
        }

        return result;
    }

    private static string ReadString(byte[] data, ref int offset)
    {
        int length = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset));
        offset += 2;
        string text = Encoding.Unicode.GetString(data, offset, length * 2);
        offset += length * 2;
        return text;
    }

    private static string Norm(string path)
    {
        return path.Replace('\\', '/').Trim().ToLowerInvariant();
    }
}
