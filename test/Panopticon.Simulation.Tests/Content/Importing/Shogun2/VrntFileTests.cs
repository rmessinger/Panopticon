using System;
using System.IO;
using System.Linq;
using Panopticon.FileFormats.Shogun2;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Shogun2;

/// <summary>Synthetic VRNT parse checks. Install-free: bytes come from <see cref="SyntheticVrntBuilder"/>.</summary>
public sealed class VrntFileTests
{
    private const string Path = "variantmodels/units/synthetic.soldier.unit_variant";

    [Fact]
    public void Version2ParsesSlotsChoicesAndSkipsEmptyCategories()
    {
        var bytes = SyntheticVrntBuilder.Build(2, new[]
        {
            new SyntheticVrntCategory("heads", new[]
            {
                new SyntheticVrntChoice(@"VariantModels/UnitParts/Japan/heads/Ashigaru/mesh", @"VariantModels/UnitParts/Japan/heads/Ashigaru/tex/texture"),
                new SyntheticVrntChoice(@"variantmodels\unitparts\japan\heads\ashigaru_head01\mesh", @"variantmodels\unitparts\japan\heads\ashigaru_head01\tex\texture"),
            }),
            new SyntheticVrntCategory(string.Empty, Array.Empty<SyntheticVrntChoice>()),
            new SyntheticVrntCategory("back", Array.Empty<SyntheticVrntChoice>()),
            new SyntheticVrntCategory("torsos", new[]
            {
                new SyntheticVrntChoice("variantmodels/unitparts/japan/torsos/okegawa_do/mesh", "variantmodels/unitparts/japan/torsos/okegawa_do/tex/texture"),
            }),
        });

        var file = VrntFile.Read(new MemoryStream(bytes), Path);

        Assert.Equal(2, file.Version);
        Assert.Equal(Path, file.Path);
        Assert.Equal(new[] { "heads", "torsos" }, file.Slots.Select(s => s.Name).ToArray());
        Assert.Equal(2, file.Slots[0].Choices.Count);
        Assert.Single(file.Slots[1].Choices);
        Assert.Equal(@"VariantModels/UnitParts/Japan/heads/Ashigaru/mesh", file.Slots[0].Choices[0].MeshPath);
        Assert.Equal(@"VariantModels/UnitParts/Japan/heads/Ashigaru/tex/texture", file.Slots[0].Choices[0].TextureStem);
        Assert.Equal(@"variantmodels\unitparts\japan\heads\ashigaru_head01\mesh", file.Slots[0].Choices[1].MeshPath);
        Assert.Equal(@"variantmodels\unitparts\japan\heads\ashigaru_head01\tex\texture", file.Slots[0].Choices[1].TextureStem);
        Assert.Equal("variantmodels/unitparts/japan/torsos/okegawa_do/tex/texture", file.Slots[1].Choices[0].TextureStem);
    }

    [Fact]
    public void Version0ParsesSlotsChoicesAndSkipsEmptyCategories()
    {
        var bytes = SyntheticVrntBuilder.Build(0, new[]
        {
            new SyntheticVrntCategory("body", new[]
            {
                new SyntheticVrntChoice(@"VariantModels/UnitParts/HORSE/_HorseParts/Body/HorseBody/mesh", @"variantmodels\unitparts\horse\_horseparts\chestnut\texture"),
            }),
            new SyntheticVrntCategory("saddle", Array.Empty<SyntheticVrntChoice>()),
            new SyntheticVrntCategory(string.Empty, Array.Empty<SyntheticVrntChoice>()),
            new SyntheticVrntCategory("hat", new[]
            {
                new SyntheticVrntChoice(@"variantmodels\unitparts\horse\_horseparts\hat\a\mesh", @"variantmodels\unitparts\horse\_horseparts\hat\a\tex\texture"),
                new SyntheticVrntChoice(@"variantmodels\unitparts\horse\_horseparts\hat\b\mesh", @"variantmodels\unitparts\horse\_horseparts\hat\b\tex\texture"),
                new SyntheticVrntChoice(@"variantmodels\unitparts\horse\_horseparts\hat\b\mesh", @"variantmodels\unitparts\horse\_horseparts\hat\b\tex\texture"),
            }),
        });

        var file = VrntFile.Read(new MemoryStream(bytes), Path);

        Assert.Equal(0, file.Version);
        Assert.Equal(new[] { "body", "hat" }, file.Slots.Select(s => s.Name).ToArray());
        Assert.Single(file.Slots[0].Choices);
        Assert.Equal(@"VariantModels/UnitParts/HORSE/_HorseParts/Body/HorseBody/mesh", file.Slots[0].Choices[0].MeshPath);
        Assert.Equal(@"variantmodels\unitparts\horse\_horseparts\chestnut\texture", file.Slots[0].Choices[0].TextureStem);
        Assert.Equal(3, file.Slots[1].Choices.Count);
        Assert.Equal(file.Slots[1].Choices[1], file.Slots[1].Choices[2]);
    }

    [Fact]
    public void TruncatedFilesThrowWithPathAndOffset()
    {
        var bytes = SyntheticVrntBuilder.Build(2, OneSlot());

        // Cut inside the last mesh record: the mesh table is no longer a whole number of records.
        var inMesh = Assert.Throws<InvalidDataException>(() => VrntFile.Read(new MemoryStream(bytes[..^10]), Path));
        Assert.Contains(Path, inMesh.Message);
        Assert.Contains("offset 552", inMesh.Message);

        // Cut inside the header.
        var inHeader = Assert.Throws<InvalidDataException>(() => VrntFile.Read(new MemoryStream(bytes[..10]), Path));
        Assert.Contains(Path, inHeader.Message);
        Assert.Contains("offset 10", inHeader.Message);

        // Cut inside the category table: the mesh table offset then points past the end.
        var inCategories = Assert.Throws<InvalidDataException>(() => VrntFile.Read(new MemoryStream(bytes[..100]), Path));
        Assert.Contains(Path, inCategories.Message);
        Assert.Contains("offset 16", inCategories.Message);
    }

    [Fact]
    public void BadMagicAndUnknownVersionThrowWithPathAndOffset()
    {
        var bytes = SyntheticVrntBuilder.Build(2, OneSlot());

        var magic = (byte[])bytes.Clone();
        magic[0] = (byte)'X';
        var badMagic = Assert.Throws<InvalidDataException>(() => VrntFile.Read(new MemoryStream(magic), Path));
        Assert.Contains(Path, badMagic.Message);
        Assert.Contains("offset 0", badMagic.Message);
        Assert.Contains("bad magic", badMagic.Message);

        var version = (byte[])bytes.Clone();
        version[4] = 7;
        var badVersion = Assert.Throws<InvalidDataException>(() => VrntFile.Read(new MemoryStream(version), Path));
        Assert.Contains(Path, badVersion.Message);
        Assert.Contains("offset 4", badVersion.Message);
        Assert.Contains("version 7", badVersion.Message);
    }

    [Fact]
    public void HeaderFieldMismatchAndBadPaddingThrow()
    {
        var bytes = SyntheticVrntBuilder.Build(2, OneSlot());

        // The category table offset must be 24 in version 2.
        var headerField = (byte[])bytes.Clone();
        headerField[12] = 28;
        var header = Assert.Throws<InvalidDataException>(() => VrntFile.Read(new MemoryStream(headerField), Path));
        Assert.Contains("offset 12", header.Message);

        // Non-zero bytes after the terminator of the slot name (name "heads" occupies bytes 24..33).
        var padding = (byte[])bytes.Clone();
        padding[40] = 1;
        var pad = Assert.Throws<InvalidDataException>(() => VrntFile.Read(new MemoryStream(padding), Path));
        Assert.Contains(Path, pad.Message);
        Assert.Contains("padding", pad.Message);
    }

    private static SyntheticVrntCategory[] OneSlot()
    {
        return new[]
        {
            new SyntheticVrntCategory("heads", new[]
            {
                new SyntheticVrntChoice("variantmodels/a/mesh", "variantmodels/a/tex/texture"),
                new SyntheticVrntChoice("variantmodels/b/mesh", "variantmodels/b/tex/texture"),
            }),
        };
    }
}
