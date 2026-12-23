using System.Linq;
using Panopticon.Content.Importing.Shogun2;
using Panopticon.FileFormats.Pack;
using Panopticon.FileFormats.Shogun2;
using Panopticon.IO;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Shogun2;

/// <summary>
/// Reads the installed faction colour tables with the schemas in <see cref="Shogun2DbSchema"/>. Interactive: requires
/// SHOGUN2_PATH. Row counts and the Takeda row are the values measured on the Complete Edition install.
/// </summary>
public sealed class Shogun2FactionColourInstallTests
{
    private const string FactionDirectory = @"db\faction_uniform_colours_tables";
    private const string UniformDirectory = @"db\uniform_to_faction_colours_tables";
    private const string ProofUniform = "Default_Yari_Ashigaru";

    [Shogun2Fact]
    public void InstalledFactionTablesParseToTheirEndsWithMeasuredCounts()
    {
        using var fileSystem = Shogun2Install.CreateFileSystem();

        var faction = ReadTable(fileSystem, FactionDirectory, Shogun2DbSchema.FactionUniformColours);
        var uniform = ReadTable(fileSystem, UniformDirectory, Shogun2DbSchema.UniformToFactionColours);

        Assert.Equal(0, faction.Version);
        Assert.Equal(218, faction.RowCount);
        Assert.Equal(2, uniform.Version);
        Assert.Equal(67, uniform.RowCount);
        Assert.DoesNotContain(uniform.Rows, row => row.Get<string>("uniform_name") == ProofUniform);
    }

    [Shogun2Fact]
    public void TakedaSoldiersResolveToTheMeasuredFactionTriples()
    {
        using var fileSystem = Shogun2Install.CreateFileSystem();

        var colours = Shogun2FactionColours.Resolve(fileSystem, "takeda", ProofUniform, "soldier");

        Assert.NotNull(colours);
        Assert.Equal(new Shogun2ColourTriple(195, 0, 0), colours!.Colour0);
        Assert.Equal(new Shogun2ColourTriple(120, 0, 0), colours.Colour1);
        Assert.Equal(new Shogun2ColourTriple(25, 25, 25), colours.Colour2);
    }

    private static DbTable ReadTable(PackFileSystem fileSystem, string directory, DbSchema schema)
    {
        var entry = fileSystem.GetFilesInDirectory(directory).Single();
        using var stream = entry.Open();
        return DbTable.Read(stream, entry.FilePath, schema);
    }
}
