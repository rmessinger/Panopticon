using System;
using System.IO;
using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>
/// Fact that runs only when the pinned Sedan operator root is mounted. The root is host-local data; without it the
/// fact reports an explicit skip instead of failing, so no game installation or operator file is read.
/// </summary>
internal sealed class SedanProofRootFactAttribute : FactAttribute
{
    internal const string ProofRootVariable = "PANOPTICON_GEO_PROOF_DIR";

    private const string PreparedManifestFileName = "sedan-ign-proof.json";

    public SedanProofRootFactAttribute()
    {
        var root = Environment.GetEnvironmentVariable(ProofRootVariable);

        if (string.IsNullOrWhiteSpace(root))
        {
            Skip = $"{ProofRootVariable} is unset: the Sedan package proof runs host-local on the pinned operator root.";
        }
        else if (!Directory.Exists(root))
        {
            Skip = $"{ProofRootVariable} names a directory that does not exist: the Sedan package proof runs host-local on the pinned operator root.";
        }
        else if (!File.Exists(Path.Combine(root, PreparedManifestFileName)))
        {
            Skip = $"{PreparedManifestFileName} is missing under {ProofRootVariable}: the Sedan package proof runs host-local on the pinned operator root.";
        }
    }
}
