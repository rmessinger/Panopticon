#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.FileFormats.Shogun2;
using Panopticon.IO;

namespace Panopticon.Content.Importing.Shogun2;

/// <summary>One picked choice with its resolved mesh path (lowercase, backslashes, extension) and texture stem.</summary>
internal sealed record Shogun2VariantPick(string Slot, int ChoiceIndex, string MeshPath, string TextureStem);

/// <summary>A composed model and the picks it was built from. <see cref="RigidPartCount"/> counts picks that import as rigid parts.</summary>
internal sealed record Shogun2ComposedSoldier(
    ImportedModel Model,
    IReadOnlyList<Shogun2VariantPick> Picks,
    int RigidPartCount)
{
    public string Signature => Shogun2UnitVariantComposer.SignatureOf(Picks);
}

/// <summary>
/// Builds one <see cref="ImportedModel"/> from a <c>.unit_variant</c> file. Each slot contributes one choice, picked
/// uniformly over the slot's choice list with a <see cref="Random"/> seeded by
/// <see cref="Shogun2UnitVariantResolver.SelectionHash"/> of <c>(seed, unitKey, role, soldierIndex)</c>. Slots are
/// visited in file order, so the sequence of draws is fixed. The selection rule is not known from the game data;
/// the uniform pick is a stated choice, not a measured one.
/// </summary>
/// <remarks>
/// Skinned parts (embedded skeleton) share one skeleton, which must match by bone name and parent in every part.
/// Rigid parts are imported as stored (WI-C12c-03) and keep their stored positions. Their placement is not
/// attached to a bone here, so a composition reports them through <see cref="Shogun2ComposedSoldier.RigidPartCount"/>.
/// Sub-object names are <c>{slot}.{choiceIndex}.{part name}</c>.
/// </remarks>
internal static class Shogun2UnitVariantComposer
{
    public static IReadOnlyList<Shogun2VariantPick> PickChoices(
        VrntFile file,
        string unitKey,
        string role,
        int soldierIndex,
        int seed)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(unitKey);
        ArgumentNullException.ThrowIfNull(role);

        var random = new Random(unchecked((int)Shogun2UnitVariantResolver.SelectionHash(seed, unitKey, role, soldierIndex)));
        var picks = new List<Shogun2VariantPick>(file.Slots.Count);
        foreach (var slot in file.Slots)
        {
            if (slot.Choices.Count == 0)
            {
                continue;
            }

            var index = random.Next(slot.Choices.Count);
            var choice = slot.Choices[index];
            picks.Add(new Shogun2VariantPick(slot.Name, index, PartMeshPath(choice), TextureStemOf(choice)));
        }

        return picks;
    }

    public static string SignatureOf(IReadOnlyList<Shogun2VariantPick> picks)
    {
        ArgumentNullException.ThrowIfNull(picks);

        return string.Join(",", picks.Select(p => $"{p.Slot}:{p.ChoiceIndex}"));
    }

    /// <summary>Mesh path that <see cref="Rmv2ModelImporter.ImportPart"/> reads: lowercase, backslashes, extension.</summary>
    internal static string PartMeshPath(VrntChoice choice)
    {
        return choice.MeshPath.Replace('/', '\\').ToLowerInvariant() + VmpfPartImporter.Extension;
    }

    /// <summary>Texture stem for <see cref="Rmv2ModelImporter.ImportPart"/>: forward slashes, no suffix.</summary>
    internal static string TextureStemOf(VrntChoice choice)
    {
        return choice.TextureStem.Replace('\\', '/');
    }

    /// <param name="factionColours">Null composes untinted parts (the existing behaviour).</param>
    public static Shogun2ComposedSoldier Compose(
        string variantPath,
        string unitKey,
        string role,
        int soldierIndex,
        int seed,
        AssetImportContext context,
        Shogun2PartCache cache,
        Shogun2FactionColours? factionColours = null)
    {
        ArgumentNullException.ThrowIfNull(variantPath);
        ArgumentNullException.ThrowIfNull(unitKey);
        ArgumentNullException.ThrowIfNull(role);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(cache);

        var file = ReadVariant(variantPath, context);
        RequireUniqueSlotNames(file);

        var picks = PickChoices(file, unitKey, role, soldierIndex, seed);
        if (picks.Count == 0)
        {
            throw new InvalidDataException($"Unit variant '{variantPath}' has no choices to compose.");
        }

        ImportedSkeleton? skinnedSkeleton = null;
        ImportedSkeleton? rigidSkeleton = null;
        var rigidParts = 0;
        var subObjects = new List<ImportedSubObject>();
        foreach (var pick in picks)
        {
            var part = cache.GetOrImport(pick.MeshPath, pick.TextureStem, context, factionColours);
            if (part.SkeletonOrigin == ImportedSkeletonOrigin.Embedded)
            {
                if (skinnedSkeleton is null)
                {
                    skinnedSkeleton = part.Skeleton;
                }
                else
                {
                    RequireSameSkeleton(skinnedSkeleton, part.Skeleton, pick.MeshPath);
                }
            }
            else
            {
                rigidSkeleton ??= part.Skeleton;
            }

            if (part.SubObjects.Any(s => s.RenderObject is ImportedMesh { IsSkinned: false }))
            {
                rigidParts++;
            }

            foreach (var sub in part.SubObjects)
            {
                subObjects.Add(new ImportedSubObject(
                    $"{pick.Slot}.{pick.ChoiceIndex}.{sub.FullName}",
                    sub.DisplayName,
                    sub.ParentBoneIndex,
                    sub.RenderObject));
            }
        }

        var skeleton = skinnedSkeleton ?? rigidSkeleton
            ?? throw new InvalidOperationException("Unreachable: a composition has at least one pick.");
        var origin = skinnedSkeleton is null ? ImportedSkeletonOrigin.Default : ImportedSkeletonOrigin.Embedded;
        var model = new ImportedModel(
            $"{variantPath}#{role}#{soldierIndex}",
            skeleton,
            subObjects,
            origin,
            context.EnabledFeatureGates);

        return new Shogun2ComposedSoldier(model, picks, rigidParts);
    }

    private static VrntFile ReadVariant(string variantPath, AssetImportContext context)
    {
        var entry = context.FileSystem.GetFile(variantPath)
            ?? throw new FileNotFoundException($"Unit variant '{variantPath}' is not in the packs.", variantPath);
        using var stream = entry.Open();
        return VrntFile.Read(stream, variantPath);
    }

    private static void RequireUniqueSlotNames(VrntFile file)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var slot in file.Slots)
        {
            if (!names.Add(slot.Name))
            {
                throw new InvalidDataException(
                    $"Unit variant '{file.Path}' has two slots named '{slot.Name}'; composed part names would collide.");
            }
        }
    }

    private static void RequireSameSkeleton(ImportedSkeleton expected, ImportedSkeleton actual, string partPath)
    {
        if (expected.Bones.Count != actual.Bones.Count)
        {
            throw new InvalidDataException(
                $"VMPF part '{partPath}' has a {actual.Bones.Count}-bone skeleton; the variant's skeleton has {expected.Bones.Count} bones.");
        }

        for (var i = 0; i < expected.Bones.Count; i++)
        {
            var want = expected.Bones[i];
            var got = actual.Bones[i];
            if (!string.Equals(want.Name, got.Name, StringComparison.Ordinal) || want.ParentIndex != got.ParentIndex)
            {
                throw new InvalidDataException(
                    $"VMPF part '{partPath}' bone {i} is '{got.Name}' with parent {got.ParentIndex}; " +
                    $"the variant's skeleton has '{want.Name}' with parent {want.ParentIndex}.");
            }
        }
    }
}
