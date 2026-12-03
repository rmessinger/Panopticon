using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Geospatial;
using Panopticon.Geospatial.Payload;
using Panopticon.Geospatial.Pipeline;
using Panopticon.Geospatial.Preview;
using Panopticon.Tools.WorldBuilder.Core;
using Panopticon.Tools.WorldBuilder.GeospatialImport;

namespace Panopticon.Tests.Tools.WorldBuilder.GeospatialImport;

/// <summary>
/// Shared helpers for the import round-trip proofs: the converter-output reference package,
/// the WorldBuilder import of the same payload, and the package parity assertions
/// (generated-only members, retained sections, mapped waypoints).
/// </summary>
internal static class GeneratedPackageParity
{
    /// <summary>Builds the reference package from the fixture payload through the converter, as the retention tests always did.</summary>
    public static string ReferencePackage(GeneratedImportProjectFixture fixture, string scratchRoot)
    {
        var payloadDirectory = Path.Combine(scratchRoot, "payload");
        var import = GeospatialImporter.Run(fixture.ManifestPath, payloadDirectory);
        Assert.True(
            import.Success,
            string.Join(Environment.NewLine, import.Diagnostics.Select(diagnostic => $"{diagnostic.Code}: {diagnostic.Message}")));

        var openBag = new GeoDiagnosticBag();
        using var reader = GeneratedMapPayloadReader.Open(payloadDirectory, openBag);
        Assert.NotNull(reader);

        var conversion = GeneratedMapPackageConverter.Convert(
            reader,
            "WbImport",
            Path.Combine(scratchRoot, "reference-package"),
            TestTextureMap.Default,
            null);
        Assert.True(conversion.Success, string.Join(Environment.NewLine, conversion.Diagnostics));

        return conversion.PackageRoot!;
    }

    /// <summary>Runs the WorldBuilder import bridge on the fixture and opens the temporary package as an unsaved document.</summary>
    public static WorldBuilderGeospatialImportResult ImportDocument(GeneratedImportProjectFixture fixture, string tempRoot)
    {
        var result = WorldBuilderGeospatialImporter.Run(
            new(fixture.ManifestPath, "WbImport", TestTextureMap.Default),
            tempRoot,
            EditorMap.OpenPackageAsUnsaved);

        Assert.True(
            result.Success,
            string.Join(Environment.NewLine, result.Diagnostics.Select(diagnostic => diagnostic.ToString())));

        return result;
    }

    public static void AssertGeneratedMembersIdentical(string referencePackage, string savedPackage)
    {
        var referenceHashes = PackageAssetHashes.Compute(referencePackage);
        var savedHashes = PackageAssetHashes.Compute(savedPackage);
        var referenceKeys = PackageAssetHashes.KeysWithPrefix(referenceHashes, PackageAssetHashes.GeneratedOnlyPrefixes);
        Assert.Equal(referenceKeys, PackageAssetHashes.KeysWithPrefix(savedHashes, PackageAssetHashes.GeneratedOnlyPrefixes));
        AssertSameHashes(referenceHashes, savedHashes, referenceKeys, "generated-only");
    }

    /// <summary>Same key set under the generated-only prefixes and identical hashes between two arbitrary packages.</summary>
    public static void AssertGeneratedOnlyMembersIdentical(string packageA, string packageB, string label)
    {
        var hashesA = PackageAssetHashes.Compute(packageA);
        var hashesB = PackageAssetHashes.Compute(packageB);
        var keysA = PackageAssetHashes.KeysWithPrefix(hashesA, PackageAssetHashes.GeneratedOnlyPrefixes);
        Assert.Equal(keysA, PackageAssetHashes.KeysWithPrefix(hashesB, PackageAssetHashes.GeneratedOnlyPrefixes));
        AssertSameHashes(hashesA, hashesB, keysA, label);
    }

    // Pins pre-existing H6 behavior, not retention: MapFile.FromInterchange materializes the
    // default SidesList when a package carries none (src/Panopticon.Simulation/Data/Map/MapFile.cs,
    // SidesList.CreateSkirmish([])) and LegacyMapPackageImporter.ResolveRetainedSections serializes
    // a typed component that has no same-name retained section
    // (src/Panopticon.Simulation/Content/Importing/MapSources/Package/LegacyMapPackageImporter.cs),
    // so every package save re-emits retained/SidesList.bin on top of the reference set.
    public static void AssertRetainedMembers(
        IReadOnlyDictionary<string, string> referenceHashes,
        IReadOnlyDictionary<string, string> savedHashes,
        string label)
    {
        var referenceRetainedKeys = PackageAssetHashes.KeysWithPrefix(referenceHashes, PackageAssetHashes.LegacyRetainedPrefix);
        var savedRetainedKeys = PackageAssetHashes.KeysWithPrefix(savedHashes, PackageAssetHashes.LegacyRetainedPrefix);

        AssertSameHashes(referenceHashes, savedHashes, referenceRetainedKeys, label);
        Assert.Equal(
            referenceRetainedKeys.Append(PackageAssetHashes.SidesListRetainedKey).OrderBy(key => key, StringComparer.Ordinal),
            savedRetainedKeys);
    }

    public static void AssertSameHashes(
        IReadOnlyDictionary<string, string> referenceHashes,
        IReadOnlyDictionary<string, string> savedHashes,
        IReadOnlyList<string> keys,
        string label)
    {
        Assert.True(keys.Count > 0, $"No '{label}' package members were found.");

        foreach (var key in keys)
        {
            Assert.True(
                savedHashes.TryGetValue(key, out var savedHash) && savedHash == referenceHashes[key],
                $"'{label}' member '{key}' differs: reference {referenceHashes[key]}, saved {savedHashes.GetValueOrDefault(key, "<missing>")}.");
        }
    }

    /// <summary>
    /// Mapped-waypoint identity between two packages: the expected package must carry a
    /// non-empty waypoint set, and both sets match one to one by stable ID on name, X, and Y
    /// regardless of order.
    /// </summary>
    public static void AssertMappedWaypointsIdentical(string expectedPackage, string actualPackage, string label)
    {
        var expected = new PackageReader(expectedPackage).Read().Waypoints;
        Assert.NotNull(expected);
        Assert.True(expected.Waypoints.Count > 0, $"The '{label}' expected package carries no mapped waypoints.");

        var actual = new PackageReader(actualPackage).Read().Waypoints;
        Assert.NotNull(actual);
        Assert.Equal(expected.Waypoints.Count, actual.Waypoints.Count);

        var actualById = actual.Waypoints.ToDictionary(waypoint => waypoint.StableId);
        Assert.True(actualById.Count == actual.Waypoints.Count, $"The '{label}' actual package carries duplicate waypoint stable IDs.");

        foreach (var expectedWaypoint in expected.Waypoints)
        {
            Assert.True(
                actualById.TryGetValue(expectedWaypoint.StableId, out var actualWaypoint),
                $"The '{label}' actual package is missing waypoint '{expectedWaypoint.StableId}'.");

            Assert.Equal(expectedWaypoint.Name, actualWaypoint.Name);
            Assert.Equal(expectedWaypoint.X, actualWaypoint.X);
            Assert.Equal(expectedWaypoint.Y, actualWaypoint.Y);
        }
    }
}
