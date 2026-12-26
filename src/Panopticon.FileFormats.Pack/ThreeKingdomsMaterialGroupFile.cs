#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace Panopticon.FileFormats.Pack;

/// <summary>One <c>group</c> of a THREE KINGDOMS matgroup wrapper, kept in file order.</summary>
public sealed record ThreeKingdomsMaterialGroup(
    int Index,
    IReadOnlyList<string> Flags,
    IReadOnlyList<string> Mask,
    string Path);

/// <summary>Outcome of <see cref="ThreeKingdomsMaterialGroupFile.Select"/>.</summary>
public enum ThreeKingdomsMaterialGroupOutcome
{
    /// <summary>Exactly one candidate group, and its target exists.</summary>
    Selected,

    /// <summary>No group passes the flag rule.</summary>
    NoCandidate,

    /// <summary>More than one distinct target passes the flag rule.</summary>
    Ambiguous,

    /// <summary>The single candidate's target is not in the mounted file system.</summary>
    TargetMissing,
}

/// <summary>Result of group selection. <see cref="Path"/> is set only when <see cref="Outcome"/> is Selected.</summary>
public sealed record ThreeKingdomsMaterialGroupChoice(
    ThreeKingdomsMaterialGroupOutcome Outcome,
    string? Path,
    IReadOnlyList<ThreeKingdomsMaterialGroup> Candidates);

/// <summary>
/// Reads a THREE KINGDOMS <c>.xml.matgroup</c> wrapper (root <c>groups</c>). Each group names a flag list, a mask list and
/// a target <c>.xml.material</c> path. The wrapper does not define how a group is chosen; see <see cref="Select"/>.
/// </summary>
public sealed class ThreeKingdomsMaterialGroupFile
{
    /// <summary>Bone-count flag for vertex format 4 meshes (four influences per vertex).</summary>
    public const string FourBonesFlag = "four_bones";

    /// <summary>Bone-count flag for vertex format 3 meshes (two influences per vertex).</summary>
    public const string TwoBonesFlag = "two_bones";

    /// <summary>Death-state flag. Groups carrying it are never selected for a live mesh.</summary>
    public const string DeadFlag = "dead";

    private ThreeKingdomsMaterialGroupFile(IReadOnlyList<ThreeKingdomsMaterialGroup> groups)
    {
        Groups = groups;
    }

    /// <summary>Groups in document order.</summary>
    public IReadOnlyList<ThreeKingdomsMaterialGroup> Groups { get; }

    /// <summary>Reads matgroup XML from a stream. Throws <see cref="InvalidDataException"/> with the path on malformed input.</summary>
    public static ThreeKingdomsMaterialGroupFile Read(Stream stream, string path)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(path);
        XDocument document;
        try
        {
            document = XDocument.Load(stream);
        }
        catch (XmlException exception)
        {
            throw new InvalidDataException($"'{path}' has invalid matgroup XML: {exception.Message}", exception);
        }

        XElement? root = document.Root;
        if (root?.Name.LocalName != "groups")
        {
            throw new InvalidDataException($"'{path}' matgroup root must be groups.");
        }

        var groups = new List<ThreeKingdomsMaterialGroup>();
        var index = 0;
        foreach (XElement group in root.Elements("group"))
        {
            string target = ThreeKingdomsWsModelFile.Normalize(group.Element("path")?.Value ?? string.Empty);
            if (target.Length == 0)
            {
                throw new InvalidDataException($"'{path}' group {index} has no path.");
            }

            groups.Add(new ThreeKingdomsMaterialGroup(
                index,
                Tokens(group.Element("flags")?.Value),
                Tokens(group.Element("mask")?.Value),
                target));
            index++;
        }

        return new ThreeKingdomsMaterialGroupFile(groups);
    }

    /// <summary>
    /// Inferred selection rule, from the flags in the data. The bone-count flag must equal the mesh's influence class
    /// (<see cref="FourBonesFlag"/> for vertex format 4, <see cref="TwoBonesFlag"/> for format 3, none for static meshes),
    /// and the group must not carry <see cref="DeadFlag"/>. Exactly one distinct target must remain; zero is
    /// <see cref="ThreeKingdomsMaterialGroupOutcome.NoCandidate"/> and several are <see cref="ThreeKingdomsMaterialGroupOutcome.Ambiguous"/>.
    /// The rule is inferred from the flag names in the matgroup files, not from the game's selection code, which is not known.
    /// The mask list is not used. <paramref name="targetExists"/> reports whether a target path is mounted.
    /// </summary>
    public ThreeKingdomsMaterialGroupChoice Select(string? boneFlag, Func<string, bool> targetExists)
    {
        ArgumentNullException.ThrowIfNull(targetExists);
        var candidates = Groups
            .Where(group => !group.Flags.Contains(DeadFlag, StringComparer.Ordinal))
            .Where(group => BoneFlagOf(group.Flags) == boneFlag)
            .ToList();
        var distinctTargets = candidates.Select(group => group.Path).Distinct(StringComparer.Ordinal).ToList();

        if (candidates.Count == 0)
        {
            return new ThreeKingdomsMaterialGroupChoice(ThreeKingdomsMaterialGroupOutcome.NoCandidate, null, candidates);
        }

        if (distinctTargets.Count > 1)
        {
            return new ThreeKingdomsMaterialGroupChoice(ThreeKingdomsMaterialGroupOutcome.Ambiguous, null, candidates);
        }

        string target = distinctTargets[0];
        return targetExists(target)
            ? new ThreeKingdomsMaterialGroupChoice(ThreeKingdomsMaterialGroupOutcome.Selected, target, candidates)
            : new ThreeKingdomsMaterialGroupChoice(ThreeKingdomsMaterialGroupOutcome.TargetMissing, target, candidates);
    }

    /// <summary>Maps a vertex-format-derived bone flag: four_bones, two_bones, or null when the group has no bone-count flag.</summary>
    private static string? BoneFlagOf(IReadOnlyList<string> flags)
    {
        if (flags.Contains(FourBonesFlag, StringComparer.Ordinal))
        {
            return FourBonesFlag;
        }

        return flags.Contains(TwoBonesFlag, StringComparer.Ordinal) ? TwoBonesFlag : null;
    }

    private static IReadOnlyList<string> Tokens(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return Array.Empty<string>();
        }

        return value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }
}
