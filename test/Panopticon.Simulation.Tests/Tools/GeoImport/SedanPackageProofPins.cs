using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>One operator source file pinned by SHA-256, relative to the proof root.</summary>
public sealed record SedanPackageProofPin(string RelativePath, string ExpectedSha256);

/// <summary>Outcome of comparing one pinned file with its expected hash.</summary>
public enum SedanPackageProofPinStatus
{
    /// <summary>The file exists and its SHA-256 equals the pin.</summary>
    Matched,

    /// <summary>The file exists and its SHA-256 differs from the pin.</summary>
    Mismatched,

    /// <summary>The file is absent under the proof root.</summary>
    Missing,
}

/// <summary>Result of one pin check; <see cref="SedanPackageProofPinCheck.ActualSha256"/> is null when the file is missing.</summary>
public sealed record SedanPackageProofPinCheck(string RelativePath, string ExpectedSha256, string? ActualSha256, SedanPackageProofPinStatus Status);

/// <summary>
/// Operator source pins and the frozen selection identity for the Sedan package proof. Verification reads each
/// pinned file only; it does not regenerate the selection tables, and it claims nothing about the file contents
/// beyond their SHA-256.
/// </summary>
public static class SedanPackageProofPins
{
    /// <summary>Canonical digest of the completed freeze; <see cref="SedanProofArtifacts.Load"/> requires this exact value.</summary>
    public const string FrozenSelectionDigest = "ea3e5f2e806b836c144dc33ffe6804dafcbad036abf240ffe7967aed589ea2f1";

    /// <summary>Method by which <see cref="FrozenSelectionDigest"/> is derived.</summary>
    public const string DigestMethod = "SedanProofArtifacts.CanonicalDigest over the frozen manifest: SHA-256 of the canonical JSON serialization with ordinal-sorted properties and the top-level generated_at excluded; the frozen selection tables are read and hash-checked, never regenerated";

    /// <summary>Caller-pinned freeze identity: the digest, five primary site IDs, and two alternate site IDs.</summary>
    public static SedanProofExpectedFreeze ExpectedFreeze { get; } = new(FrozenSelectionDigest, new[] { "r29c117", "r291c342", "r32c280", "r8c320", "r266c285" }, new[] { "r122c275", "r69c19" });

    /// <summary>The six operator source files, in verification order, with their SHA-256 pins.</summary>
    public static IReadOnlyList<SedanPackageProofPin> Six { get; } =
    [
        new SedanPackageProofPin("prepared/sedan-dem-32631.tif", "93c97b48ce1e9f924abe31f24bb94c229dce495235f452b332ae988ec6b0b35e"),
        new SedanPackageProofPin("prepared/sedan-ortho-32631.tif", "c544e38f33a36a0f5a4a7a1c0e1f0fa0b7f36ef5020ef36371cbd9cb3a074288"),
        new SedanPackageProofPin("prepared/sedan-extent.kml", "cfa7beaec9bbf89339093cf6ce2933f8306dcc8a723cf0e6854cf1f568418102"),
        new SedanPackageProofPin("sedan-ign-proof.json", "e79fe10a256ed4f10ea00a099853197f5dc29c778784949091f461697fa12aec"),
        new SedanPackageProofPin("preview-textures.json", "6633a0ffb07ce7ed5aea2c3d491c795ea891f4657f97a2160914aa49965f930e"),
        new SedanPackageProofPin("preparation/receipt.json", "ff8f34aae0b1399ecc60ba599e43bb1a388313ad29c114af0e41e9a66874343d"),
    ];

    /// <summary>Hashes each pinned file under <paramref name="proofRoot"/> read-only and reports the comparison; a mismatch is a result, not an exception.</summary>
    public static IReadOnlyList<SedanPackageProofPinCheck> Verify(string proofRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(proofRoot);

        var checks = new List<SedanPackageProofPinCheck>(Six.Count);

        foreach (var pin in Six)
        {
            var path = Path.Combine(proofRoot, pin.RelativePath);

            if (!File.Exists(path))
            {
                checks.Add(new SedanPackageProofPinCheck(pin.RelativePath, pin.ExpectedSha256, null, SedanPackageProofPinStatus.Missing));
                continue;
            }

            var actual = SedanProofHashing.Sha256FileHex(path);
            var status = string.Equals(actual, pin.ExpectedSha256, StringComparison.OrdinalIgnoreCase)
                ? SedanPackageProofPinStatus.Matched
                : SedanPackageProofPinStatus.Mismatched;
            checks.Add(new SedanPackageProofPinCheck(pin.RelativePath, pin.ExpectedSha256, actual, status));
        }

        return checks;
    }

    /// <summary>True only when <paramref name="checks"/> is non-empty and every check is <see cref="SedanPackageProofPinStatus.Matched"/>.</summary>
    public static bool AllMatched(IReadOnlyList<SedanPackageProofPinCheck> checks)
    {
        ArgumentNullException.ThrowIfNull(checks);

        return checks.Count > 0 && checks.All(check => check.Status == SedanPackageProofPinStatus.Matched);
    }
}
