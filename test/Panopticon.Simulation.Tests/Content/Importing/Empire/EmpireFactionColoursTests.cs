using Panopticon.Content.Importing.Warscape;
using Panopticon.FileFormats.Pack;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>Synthetic checks of the EMPIRE factions table read. No install needed.</summary>
public sealed class EmpireFactionColoursTests
{
    [Fact]
    public void FactionsSchemaHasVersionOneAndTheFortyFiveStoredColumns()
    {
        Assert.Equal("factions_tables", EmpireDbSchema.Factions.TableName);
        Assert.Equal(1, EmpireDbSchema.Factions.Version);
        Assert.Equal(45, EmpireDbSchema.Factions.Columns.Count);
        Assert.Same(EmpireDbSchema.Factions, EmpireDbSchema.Tables["factions_tables"]);
    }

    [Fact]
    public void FindReturnsTheUniformColourOfTheNamedFactionOnly()
    {
        var content = new WarscapeSyntheticContent(WarscapeTitle.Empire);
        content.AddRow(EmpireDbSchema.Factions, ("key", "britain"), ("uniform_colour_r", 192f), ("uniform_colour_g", 22f), ("uniform_colour_b", 16f));
        content.AddRow(EmpireDbSchema.Factions, ("key", "united_states"), ("uniform_colour_r", 0f), ("uniform_colour_g", 32f), ("uniform_colour_b", 83f));
        EmpireFactionColour? britain = null;
        EmpireFactionColour? unknown = null;

        WarscapeTestHelpers.Mount(fileSystem =>
        {
            britain = EmpireFactionColours.Find(fileSystem, "britain");
            unknown = EmpireFactionColours.Find(fileSystem, "nowhere");
        }, content);

        Assert.Equal(new EmpireFactionColour("britain", 192f, 22f, 16f), britain);
        Assert.Null(unknown);
    }

    [Fact]
    public void MissingFactionsTableGivesNoColour()
    {
        var content = new WarscapeSyntheticContent(WarscapeTitle.Empire);
        EmpireFactionColour? colour = new EmpireFactionColour("placeholder", 1f, 1f, 1f);

        WarscapeTestHelpers.Mount(fileSystem => colour = EmpireFactionColours.Find(fileSystem, "britain"), content);

        Assert.Null(colour);
    }
}
