using System;
using System.IO;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Shogun2;
using Panopticon.Content.Importing.Warscape;
using Panopticon.FileFormats.Pack;
using Panopticon.Tests.Content.Importing.Empire;
using Xunit;
using static Panopticon.Tests.Content.Importing.Napoleon.NapoleonSoldierSynthetic;

namespace Panopticon.Tests.Content.Importing.Napoleon;

/// <summary>Tint lookup: uniform row, then faction row, then no tint with a diagnostic. Install-free.</summary>
public sealed class NapoleonUniformColourTests
{
    private static readonly object?[] UniformRow = { UniformName, Faction, 10, 20, 30, 40, 50, 60, 70, 80, 90 };
    private static readonly object?[] FactionRow = { Faction, 1, 2, 3, 4, 5, 6, 7, 8, 9 };

    [Fact]
    public void UniformRowBeatsFactionRow()
    {
        var content = WarscapeSyntheticContent.Standard(WarscapeTitle.Napoleon);
        AddUniformRow(content, UniformRow);
        AddFactionRow(content, FactionRow);

        WarscapeTestHelpers.Mount(fileSystem =>
        {
            var diagnostics = new ExternalImportDiagnostics();
            var colours = NapoleonUniformColours.Find(fileSystem, Faction, UniformName, diagnostics);

            Assert.NotNull(colours);
            Assert.Equal(Faction, colours!.FactionKey);
            Assert.Equal(new Shogun2ColourTriple(10, 20, 30), colours.Colour0);
            Assert.Equal(new Shogun2ColourTriple(40, 50, 60), colours.Colour1);
            Assert.Equal(new Shogun2ColourTriple(70, 80, 90), colours.Colour2);
            Assert.Empty(diagnostics.Entries);
        }, content);
    }

    [Fact]
    public void FactionRowIsUsedWhenNoUniformRowMatches()
    {
        var content = WarscapeSyntheticContent.Standard(WarscapeTitle.Napoleon);
        AddFactionRow(content, FactionRow);

        WarscapeTestHelpers.Mount(fileSystem =>
        {
            var colours = NapoleonUniformColours.Find(fileSystem, Faction, UniformName, diagnostics: null);

            Assert.NotNull(colours);
            Assert.Equal(new Shogun2ColourTriple(1, 2, 3), colours!.Colour0);
            Assert.Equal(new Shogun2ColourTriple(4, 5, 6), colours.Colour1);
            Assert.Equal(new Shogun2ColourTriple(7, 8, 9), colours.Colour2);
        }, content);
    }

    [Fact]
    public void NoRowGivesNoTintAndADiagnostic()
    {
        var content = WarscapeSyntheticContent.Standard(WarscapeTitle.Napoleon);

        WarscapeTestHelpers.Mount(fileSystem =>
        {
            var diagnostics = new ExternalImportDiagnostics();
            Assert.Null(NapoleonUniformColours.Find(fileSystem, Faction, UniformName, diagnostics));
            var entry = Assert.Single(diagnostics.Entries);
            Assert.Equal("faction_colours_missing", entry.Reason);
        }, content);
    }

    [Fact]
    public void ColourOutsideByteRangeThrows()
    {
        var content = WarscapeSyntheticContent.Standard(WarscapeTitle.Napoleon);
        AddFactionRow(content, new object?[] { Faction, 300, 2, 3, 4, 5, 6, 7, 8, 9 });

        WarscapeTestHelpers.Mount(fileSystem =>
        {
            var error = Assert.Throws<InvalidDataException>(() =>
                NapoleonUniformColours.Find(fileSystem, Faction, UniformName, diagnostics: null));
            Assert.Contains("colour 0R is 300", error.Message);
        }, content);
    }

    private static void AddUniformRow(WarscapeSyntheticContent content, object?[] row)
    {
        content.AddRow(NapoleonDbSchema.UniformToFactionColours,
            ("uniform_name", row[0]), ("faction", row[1]),
            ("Colour0R", row[2]), ("Colour0G", row[3]), ("Colour0B", row[4]),
            ("Colour1R", row[5]), ("Colour1G", row[6]), ("Colour1B", row[7]),
            ("Colour2R", row[8]), ("Colour2G", row[9]), ("Colour2B", row[10]));
    }

    private static void AddFactionRow(WarscapeSyntheticContent content, object?[] row)
    {
        content.AddRow(NapoleonDbSchema.FactionUniformColours,
            ("faction", row[0]),
            ("Colour0R", row[1]), ("Colour0G", row[2]), ("Colour0B", row[3]),
            ("Colour1R", row[4]), ("Colour1G", row[5]), ("Colour1B", row[6]),
            ("Colour2R", row[7]), ("Colour2G", row[8]), ("Colour2B", row[9]));
    }
}
