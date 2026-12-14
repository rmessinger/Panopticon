using System;
using System.IO;
using System.Linq;
using System.Threading;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Logic.Object;
using Panopticon.Simulation.GeneratedBuildings;
using Panopticon.Tests.Data;
using Panopticon.Tests.Tools.GeoImport;
using Panopticon.Tools.GeoImport;
using Xunit;

namespace Panopticon.Tests.Logic.Object;

// WP1098 AC1 through the real Game.LoadMap path: one object per building of the package layer.
[Collection("SerialGameTests")]
public sealed class GeneratedBuildingPackageLoadTests
{
    [GameFact(SageGame.CncGenerals)]
    public void PackageLoad_CreatesOneObjectPerBuilding_WithLayerIdentities()
    {
        using var fixture = CycleMapFixture.Create();
        var scratch = Path.Combine(Path.GetTempPath(), "opencode", "r3-g11-object-load", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);

        try
        {
            var payload = Path.Combine(scratch, "payload");
            var texturesPath = Path.Combine(scratch, "textures.json");
            File.WriteAllText(texturesPath, "{\"grass\":\"GrassType1\",\"paved\":\"AsphaltType1\"}");
            RunCli(["import", "--manifest", fixture.ManifestPath, "--out", payload]);
            var package = Path.Combine(scratch, "package");
            RunCli(["package", "--payload", payload, "--textures", texturesPath, "--out", package]);

            var layer = new PackageReader(package).Read().Buildings!;
            Assert.NotEmpty(layer.Buildings);

            Directory.CreateDirectory(Path.Combine(scratch, "user"));
            using var game = new Panopticon.Game(
                InstalledFilesTestData.GetInstallation(SageGame.CncGenerals),
                preferredBackend: null,
                new Configuration { NoAudio = true, SkipStartingBuildings = true, UserDataRootPath = Path.Combine(scratch, "user") },
                window: null);

            game.LoadMap(package, [], GameType.SinglePlayer);

            var bodies = game.Scene3D.GameObjects.Objects
                .Where(o => o.BodyModule is GeneratedBuildingBody)
                .Select(o => ((GeneratedBuildingBody)o.BodyModule).SourceId)
                .OrderBy(id => id, StringComparer.Ordinal)
                .ToArray();
            var expected = layer.Buildings
                .Select(GeneratedBuildingObjects.IdentityOf)
                .OrderBy(id => id, StringComparer.Ordinal)
                .ToArray();

            Assert.Equal(expected, bodies);
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
        }
    }

    private static void RunCli(string[] arguments)
    {
        using var standardOut = new StringWriter();
        using var errorOut = new StringWriter();

        var exit = GeoImportCli.Run(arguments, standardOut, errorOut, CancellationToken.None);

        Assert.True(exit == 0, $"GeoImport {arguments[0]} exited {exit}: {errorOut}");
    }
}
