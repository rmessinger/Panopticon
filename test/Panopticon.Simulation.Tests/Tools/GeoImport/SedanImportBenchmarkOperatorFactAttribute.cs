using System;
using System.IO;
using System.Linq;
using Panopticon.Content;
using Panopticon.Data;
using Panopticon.Mods.BuiltIn;
using Panopticon.Tests;
using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>Fact that runs only when the pinned Sedan operator root is mounted and the Generals installation is found; otherwise it reports an explicit skip instead of failing.</summary>
internal sealed class SedanImportBenchmarkOperatorFactAttribute : FactAttribute
{
    public SedanImportBenchmarkOperatorFactAttribute()
    {
        var root = Environment.GetEnvironmentVariable(SedanProofRootFactAttribute.ProofRootVariable);

        if (string.IsNullOrWhiteSpace(root))
        {
            Skip = $"{SedanProofRootFactAttribute.ProofRootVariable} is unset: the Sedan import benchmark runs host-local on the pinned operator root.";
        }
        else if (!Directory.Exists(root))
        {
            Skip = $"{SedanProofRootFactAttribute.ProofRootVariable} names a directory that does not exist: the Sedan import benchmark runs host-local on the pinned operator root.";
        }
        else if (!File.Exists(Path.Combine(root, SedanProofArtifacts.PreparedManifestRelativePath)))
        {
            Skip = $"{SedanProofArtifacts.PreparedManifestRelativePath} is missing under {SedanProofRootFactAttribute.ProofRootVariable}: the Sedan import benchmark runs host-local on the pinned operator root.";
        }
        else if (!InstallationLocators.FindAllInstallations(GameDefinition.FromGame(SageGame.CncGenerals)).Any())
        {
            Skip = "the Generals installation was not found: the Sedan import benchmark needs the installed game for the texture map.";
        }
    }
}
