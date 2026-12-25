using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using Panopticon.IO;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Data.WarBuilder;

[Trait("Category", "Interactive")]
[Collection("Rise of Legends install")]
public sealed class WarBuilderRiseOfLegendsProofUnitTests
{
    private const string VinciUnitsArchive = "BIGS/vinci_units.big";
    private const string CuotlUnitsArchive = "BIGS/cuotl_units.big";
    private const string MissingAssassinClip = "art/units/vinci/imp_musk_shot_1.bha";

    private static readonly (string Path, int Size)[] AssassinMeshes =
    [
        ("art/units/vinci/assassin_lod_0.bh3", 88644),
        ("art/units/vinci/assassin_lod_1.bh3", 125252),
        ("art/units/vinci/assassin_lod_2.bh3", 160576),
        ("art/units/vinci/assassin_lod_3.bh3", 195715),
    ];

    private static readonly (string Path, int Size)[] ZekeMeshes =
    [
        ("art/units/vinci/zeke_lod_0.bh3", 28221),
        ("art/units/vinci/zeke_lod_1.bh3", 51465),
    ];

    private static readonly (string Path, int Size)[] JaguarKnightMeshes =
    [
        ("art/units/cuotl/jaguarknight_lod_0.bh3", 71606),
        ("art/units/cuotl/jaguarknight_lod_1.bh3", 137037),
        ("art/units/cuotl/jaguarknight_lod_2.bh3", 165432),
        ("art/units/cuotl/jaguarknight_lod_3.bh3", 213110),
    ];

    private static readonly ProofTexture[] AssassinTextures =
    [
        new("assassin_diffuse_512.tga", "diffusemap", "art/units/vinci/assassin_diffuse_512.tga", 262272, 512, 512),
        new("assassin_dot3_512.tga", "normalmap", "art/units/vinci/assassin_dot3_512.tga", 262272, 512, 512),
        new("assassin_TC_512.tga", "teamcolormap", "art/units/vinci/assassin_TC_512.tga", 262272, 512, 512),
    ];

    private static readonly ProofTexture[] ZekeTextures =
    [
        new("zeke_diffuse_256.tga", "diffusemap", "art/units/vinci/zeke_diffuse_256.tga", 65664, 256, 256),
        new("zeke_dot3_256.tga", "normalmap", "art/units/vinci/zeke_dot3_256.tga", 65664, 256, 256),
        new("zeke_team_256.tga", "teamcolormap", "art/units/vinci/zeke_team_256.tga", 65664, 256, 256),
    ];

    private static readonly ProofTexture[] JaguarKnightTextures =
    [
        new(".\\\\cuotl\\\\jaguar_diffuse_256.tga", "diffusemap", "art/units/cuotl/jaguar_diffuse_256.tga", 65664, 256, 256),
        new(".\\\\cuotl\\\\jaguar_dot3_256.tga", "normalmap", "art/units/cuotl/jaguar_dot3_256.tga", 65664, 256, 256),
        new(".\\\\cuotl\\\\jaguar_team_256.tga", "teamcolormap", "art/units/cuotl/jaguar_team_256.tga", 65664, 256, 256),
    ];

    private static readonly StanceExpectations AssassinStanceExpectations = new(
        Stances: 23, References: 41, Distinct: 29, Resolved: 28, TotalBytes: 1569131,
        IdleReferences: 3, WalkReferences: 2, MissingClips: [MissingAssassinClip]);

    private static readonly StanceExpectations ZekeStanceExpectations = new(
        Stances: 16, References: 27, Distinct: 25, Resolved: 25, TotalBytes: 1620866,
        IdleReferences: 4, WalkReferences: 1, MissingClips: []);

    private static readonly StanceExpectations JaguarKnightStanceExpectations = new(
        Stances: 16, References: 34, Distinct: 20, Resolved: 20, TotalBytes: 1664695,
        IdleReferences: 3, WalkReferences: 1, MissingClips: []);

    private readonly ITestOutputHelper _output;

    public WarBuilderRiseOfLegendsProofUnitTests(ITestOutputHelper output) => _output = output;

    [WarBuilderRiseOfLegendsFact]
    public void AssassinBindingResolvesMeshesSkeletonAndMaterialsFromVinciUnitsArchive()
    {
        AssertUnitBinding("ASSASSIN", "Assassin", VinciUnitsArchive, AssassinMeshes,
            ["assassin.fx", "assassin.fx", "assassin.fx", "assassin_hi.fx"]);
        _output.WriteLine("ASSASSIN binding: 4 meshes, skeleton Assassin, materials assassin.fx (LOD 0-2) and assassin_hi.fx (LOD 3).");
    }

    [WarBuilderRiseOfLegendsFact]
    public void ZekeBindingResolvesMeshesSkeletonAndMaterialsFromVinciUnitsArchive()
    {
        AssertUnitBinding("ZEKE", "Zeke", VinciUnitsArchive, ZekeMeshes,
            ["Zeke.fx", "Zeke.fx", "Zeke.fx", "Zeke.fx"]);
        _output.WriteLine("ZEKE binding: 2 distinct meshes (LOD 2 and 3 reuse lod_1), skeleton Zeke, material Zeke.fx on every LOD.");
    }

    [WarBuilderRiseOfLegendsFact]
    public void JaguarKnightBindingResolvesMeshesSkeletonAndMaterialsFromCuotlUnitsArchive()
    {
        AssertUnitBinding("JAGUARKNIGHT", "JaguarKnight", CuotlUnitsArchive, JaguarKnightMeshes,
            ["jaguarknight.fx", "jaguarknight.fx", "jaguarknight.fx", "jaguarknight.fx"]);
        _output.WriteLine("JAGUARKNIGHT binding: 4 meshes, skeleton JaguarKnight, material jaguarknight.fx on every LOD.");
    }

    [WarBuilderRiseOfLegendsFact]
    public void AssassinMaterialResolvesTeamColorTexturesWithDdsHeaders()
    {
        var root = WarBuilderRiseOfLegendsInstall.GetRoot();
        using var fileSystem = WarBuilderRiseOfLegendsInstall.CreateBigFileSystem();
        var materials = LoadTextCopy(root, "unit_materials.xml");
        var material = GetMaterial(materials, "assassin.fx");
        Assert.Equal("UnitDot3teamcolor.fx", (string?)material.Attribute("base_material_name"), ignoreCase: true);
        AssertTextures(fileSystem, material, AssassinTextures);

        var hiMaterial = GetMaterial(materials, "assassin_hi.fx");
        Assert.Equal("UnitDot3teamcolor.fx", (string?)hiMaterial.Attribute("base_material_name"), ignoreCase: true);
        var hiNames = hiMaterial.Elements("TEXTURE").Select(texture => NormalizeReference((string)texture.Attribute("name")!)).ToArray();
        Assert.Equal(
            ["assassin_diffuse_1024.tga", "assassin_dot3_1024.tga", "assassin_tc_1024.tga"],
            hiNames.Select(name => name.ToLowerInvariant()).ToArray());
        foreach (var name in hiNames)
        {
            Assert.Null(fileSystem.GetFile(name));
            Assert.Null(fileSystem.GetFile($"art/units/vinci/{name}"));
        }

        _output.WriteLine("assassin.fx textures 512x512 DXT5 (262272 bytes each); the Assassin_hi.fx 1024 textures are absent from every archive.");
    }

    [WarBuilderRiseOfLegendsFact]
    public void ZekeMaterialResolvesTexturesWithDdsHeaders()
    {
        var root = WarBuilderRiseOfLegendsInstall.GetRoot();
        using var fileSystem = WarBuilderRiseOfLegendsInstall.CreateBigFileSystem();
        var materials = LoadTextCopy(root, "unit_materials.xml");
        var material = GetMaterial(materials, "Zeke.fx");
        Assert.Equal("clockwork.fx", (string?)material.Attribute("base_material_name"), ignoreCase: true);
        AssertTextures(fileSystem, material, ZekeTextures);
        _output.WriteLine("Zeke.fx textures 256x256 DXT5 (65664 bytes each) under art/units/vinci/.");
    }

    [WarBuilderRiseOfLegendsFact]
    public void JaguarKnightMaterialResolvesTexturesWithDdsHeaders()
    {
        var root = WarBuilderRiseOfLegendsInstall.GetRoot();
        using var fileSystem = WarBuilderRiseOfLegendsInstall.CreateBigFileSystem();
        var materials = LoadTextCopy(root, "unit_materials.xml");
        var material = GetMaterial(materials, "jaguarknight.fx");
        Assert.Equal("cuotlpulsereflect.fx", (string?)material.Attribute("base_material_name"), ignoreCase: true);
        AssertTextures(fileSystem, material, JaguarKnightTextures);
        _output.WriteLine("jaguarknight.fx texture names carry a .\\cuotl\\ prefix and resolve to art/units/cuotl/ (256x256 DXT5, 65664 bytes each).");
    }

    [WarBuilderRiseOfLegendsFact]
    public void AssassinStanceClipsResolveWithOneClipMissingFromEveryArchive()
    {
        var census = AssertStances("Assassin", AssassinStanceExpectations);
        var shotReferences = census.References
            .Where(reference => reference.Stance.Equals("Shot", StringComparison.OrdinalIgnoreCase))
            .Select(reference => reference.Reference)
            .ToArray();
        Assert.Equal([MissingAssassinClip], shotReferences, StringComparer.OrdinalIgnoreCase);
        var root = WarBuilderRiseOfLegendsInstall.GetRoot();
        using var fileSystem = WarBuilderRiseOfLegendsInstall.CreateBigFileSystem();
        Assert.Null(fileSystem.GetFile(MissingAssassinClip));
        _output.WriteLine("Assassin stances: 23, 41 refs, 29 distinct, 28 resolve (1569131 bytes); imp_musk_shot_1.bha (Shot) is in no archive.");
    }

    [WarBuilderRiseOfLegendsFact]
    public void ZekeStanceClipsAllResolveFromVinciUnitsArchive()
    {
        AssertStances("Zeke", ZekeStanceExpectations);
        _output.WriteLine("Zeke stances: 16, 27 refs, 25 distinct, all resolve (1620866 bytes).");
    }

    [WarBuilderRiseOfLegendsFact]
    public void JaguarKnightStanceClipsAllResolveFromCuotlUnitsArchive()
    {
        AssertStances("JaguarKnight", JaguarKnightStanceExpectations);
        _output.WriteLine("JaguarKnight stances: 16, 34 refs, 20 distinct, all resolve (1664695 bytes).");
    }

    [WarBuilderRiseOfLegendsFact]
    public void XmlBindingFilesResolveBinaryCopiesWhileTextCopiesRemainInMultiplayerDataArchive()
    {
        var root = WarBuilderRiseOfLegendsInstall.GetRoot();
        using var fileSystem = WarBuilderRiseOfLegendsInstall.CreateBigFileSystem();
        AssertFileLength(fileSystem, "data/unit_graphics.xml", 504516);
        AssertFileLength(fileSystem, "data/unit_skeletons.xml", 1676348);
        AssertFileLength(fileSystem, "data/unit_materials.xml", 155072);
        AssertFileLength(fileSystem, "data/unitrules.xml", 589284);

        var data = new WarBuilderArchive(Path.Combine(root, "BIGS", "data.big"));
        Assert.Equal(WarBuilderArchiveStatus.Readable, data.Result.Status);
        var graphicsEntry = GetEntry(data, "data/unit_graphics.xml");
        var skeletonsEntry = GetEntry(data, "data/unit_skeletons.xml");
        var materialsEntry = GetEntry(data, "data/unit_materials.xml");
        Assert.Equal(504516, (int)graphicsEntry.Length);
        Assert.Equal(1676348, (int)skeletonsEntry.Length);
        Assert.Equal(155072, (int)materialsEntry.Length);
        Assert.Equal("bxml", graphicsEntry.Tag);
        Assert.Equal("bxml", skeletonsEntry.Tag);
        Assert.Equal("bxml", materialsEntry.Tag);

        var graphics = LoadTextCopy(root, "unit_graphics.xml");
        var skeletons = LoadTextCopy(root, "unit_skeletons.xml");
        LoadTextCopy(root, "unit_materials.xml");
        Assert.Equal(355, graphics.Descendants("UNIT").Count());
        Assert.Equal(436, skeletons.Descendants("SKELETON").Count());
        GetGraphicsUnit(graphics, "ASSASSIN");
        GetGraphicsUnit(graphics, "ZEKE");
        GetGraphicsUnit(graphics, "JAGUARKNIGHT");

        var modData = new WarBuilderArchive(Path.Combine(root, "BIGS", "mod_data.big"));
        var patch8 = new WarBuilderArchive(Path.Combine(root, "BIGS", "patch8", "mod_data.big"));
        Assert.Equal(WarBuilderArchiveStatus.Readable, modData.Result.Status);
        Assert.Equal(WarBuilderArchiveStatus.Readable, patch8.Result.Status);
        var baseEntry = GetEntry(modData, "data/unitrules.xml");
        var patchEntry = GetEntry(patch8, "data/unitrules.xml");
        Assert.Equal(589284, (int)baseEntry.Length);
        Assert.Equal(589283, (int)patchEntry.Length);

        var resolved = fileSystem.GetFile("data/unitrules.xml");
        Assert.NotNull(resolved);
        var resolvedPayload = ReadPayload(resolved.Open());
        Assert.Equal(589284, resolvedPayload.Length);
        Assert.Equal(ReadPayload(modData.Open(baseEntry)), resolvedPayload);
        Assert.NotEqual(ReadPayload(patch8.Open(patchEntry)), resolvedPayload);

        using var rulesStream = resolved.Open();
        var unitRules = XDocument.Load(rulesStream);
        var graphValues = unitRules.Descendants("GRAPH")
            .Select(graph => graph.Value.Trim()).ToArray();
        Assert.Contains(graphValues, value => value.Equals("ZEKE", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(graphValues, value => value.Equals("JAGUARKNIGHT", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(graphValues, value => value.Equals("ASSASSIN", StringComparison.OrdinalIgnoreCase));
        _output.WriteLine("XML precedence: the file system serves the data.big bxml copies; unitrules resolves to base mod_data.big (589284), not the patch8 copy (589283).");
    }

    [WarBuilderRiseOfLegendsFact]
    public void BigManifestVersionsMatchInstalledPatchHistoryAndBinaryAddsPatch7Through9()
    {
        var root = WarBuilderRiseOfLegendsInstall.GetRoot();
        var manifestPath = Path.Combine(root, "bigmanifest.xml");
        Assert.Equal(23141, new FileInfo(manifestPath).Length);
        var manifest = XDocument.Load(manifestPath);
        var patches = manifest.Descendants("BIG_PATCH").ToArray();
        var expected = new (string Name, string Version, string Build, string Rules, string Assets)[]
        {
            ("RC7", "0.6.4.20", "1", "0", "0"),
            ("PATCH1", "0.6.4.20", "1", "1", "0"),
            ("PATCH2", "0.6.5.17", "1", "0", "0"),
            ("PATCH3", "0.6.5.17", "1", "0", "0"),
            ("PATCH4", "0.6.6.14", "1", "0", "0"),
            ("PATCH5", "0.6.6.14", "1", "0", "1"),
            ("PATCH6", "0.6.6.14", "1", "0", "2"),
        };
        Assert.Equal(expected.Length, patches.Length);
        for (var index = 0; index < expected.Length; index++)
        {
            var patch = patches[index];
            var version = Assert.IsType<XElement>(patch.Element("VERSION"));
            Assert.Equal($".\\PATCHES\\{expected[index].Name}\\", (string?)patch.Attribute("output_directory"));
            Assert.Equal(expected[index].Version, VersionString(version), ignoreCase: true);
            Assert.Equal(expected[index].Build, (string?)version.Attribute("build"));
            Assert.Equal(expected[index].Rules, (string?)version.Attribute("rules"));
            Assert.Equal(expected[index].Assets, (string?)version.Attribute("assets"));
            Assert.Equal("13", (string?)version.Attribute("milestone"));
        }

        var manifestText = File.ReadAllText(manifestPath);
        Assert.DoesNotContain("PATCH7", manifestText, StringComparison.Ordinal);
        Assert.DoesNotContain("PATCH8", manifestText, StringComparison.Ordinal);
        Assert.DoesNotContain("PATCH9", manifestText, StringComparison.Ordinal);

        var bxmlPath = Path.Combine(root, "bigmanifest.bxml");
        Assert.Equal(29532, new FileInfo(bxmlPath).Length);
        var binary = Encoding.Unicode.GetString(File.ReadAllBytes(bxmlPath));
        Assert.Contains(".\\PATCHES\\PATCH7\\", binary, StringComparison.Ordinal);
        Assert.Contains("PATCH8\\", binary, StringComparison.Ordinal);
        Assert.Contains("PATCH9\\", binary, StringComparison.Ordinal);
        _output.WriteLine("bigmanifest.xml lists RC7 and PATCH1..PATCH6 (milestone 13); the bxml additionally carries PATCH7..PATCH9 strings.");
    }

    private void AssertUnitBinding(
        string unitName,
        string skeletonName,
        string owningArchive,
        (string Path, int Size)[] meshes,
        string[] lodMaterials)
    {
        var root = WarBuilderRiseOfLegendsInstall.GetRoot();
        using var fileSystem = WarBuilderRiseOfLegendsInstall.CreateBigFileSystem();
        var graphics = LoadTextCopy(root, "unit_graphics.xml");
        var skeletons = LoadTextCopy(root, "unit_skeletons.xml");
        var unit = GetGraphicsUnit(graphics, unitName);

        Assert.Equal(meshes.Select(mesh => mesh.Path).ToArray(), ModelReferences(unit), StringComparer.OrdinalIgnoreCase);
        var skeletonNames = SkeletonNames(unit);
        Assert.Single(skeletonNames, name => name.Equals(skeletonName, StringComparison.OrdinalIgnoreCase));
        var skeleton = Assert.Single(skeletons.Descendants("SKELETON"),
            element => string.Equals((string?)element.Attribute("name"), skeletonName, StringComparison.OrdinalIgnoreCase));
        Assert.Equal("Unit", (string?)skeleton.Attribute("type"));
        for (var level = 0; level < lodMaterials.Length; level++)
        {
            Assert.Equal(lodMaterials[level], MaterialForLod(unit, level), ignoreCase: true);
        }

        var archive = new WarBuilderArchive(Path.Combine(root, owningArchive.Replace('/', Path.DirectorySeparatorChar)));
        Assert.Equal(WarBuilderArchiveStatus.Readable, archive.Result.Status);
        foreach (var mesh in meshes)
        {
            AssertResolvedFromArchive(fileSystem, archive, mesh.Path, mesh.Size);
            AssertNotLoose(root, mesh.Path);
        }
    }

    private StanceCensus AssertStances(string skeletonName, StanceExpectations expected)
    {
        var root = WarBuilderRiseOfLegendsInstall.GetRoot();
        using var fileSystem = WarBuilderRiseOfLegendsInstall.CreateBigFileSystem();
        var skeletons = LoadTextCopy(root, "unit_skeletons.xml");
        var census = ReadStanceCensus(skeletons, skeletonName);
        Assert.Equal(expected.Stances, census.Stances);
        Assert.Contains(census.StanceNames, name => name.Equals("Idle", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(census.StanceNames, name => name.Equals("Walk", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(expected.References, census.References.Length);
        Assert.Equal(expected.IdleReferences, census.References.Count(reference => reference.Stance.Equals("Idle", StringComparison.OrdinalIgnoreCase)));
        Assert.Equal(expected.WalkReferences, census.References.Count(reference => reference.Stance.Equals("Walk", StringComparison.OrdinalIgnoreCase)));

        var distinct = census.References.Select(reference => reference.Reference)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        Assert.Equal(expected.Distinct, distinct.Length);
        var resolvedBytes = 0;
        var missing = new List<string>();
        foreach (var reference in distinct)
        {
            var resolved = fileSystem.GetFile(reference);
            if (resolved is null)
            {
                missing.Add(reference);
                continue;
            }

            var payload = ReadPayload(resolved.Open());
            Assert.Equal((int)resolved.Length, payload.Length);
            AssertPayloadRootSize(payload);
            resolvedBytes += payload.Length;
        }

        Assert.Equal(expected.MissingClips.OrderBy(path => path, StringComparer.Ordinal).ToArray(),
            missing.OrderBy(path => path, StringComparer.Ordinal).ToArray(), StringComparer.OrdinalIgnoreCase);
        Assert.Equal(expected.Resolved, distinct.Length - missing.Count);
        Assert.Equal(expected.TotalBytes, resolvedBytes);
        return census;
    }

    private static XElement GetGraphicsUnit(XDocument graphics, string unitName)
    {
        return Assert.Single(graphics.Descendants("UNIT"),
            unit => string.Equals((string?)unit.Attribute("type"), unitName, StringComparison.OrdinalIgnoreCase));
    }

    private static XDocument LoadTextCopy(string root, string fileName)
    {
        var archive = new WarBuilderArchive(Path.Combine(root, "BIGS", "multiplayer_data.big"));
        Assert.Equal(WarBuilderArchiveStatus.Readable, archive.Result.Status);
        var entry = GetEntry(archive, $"data/{fileName}");
        using var stream = archive.Open(entry);
        return XDocument.Load(stream);
    }

    private static string[] ModelReferences(XElement unit)
    {
        return unit.Descendants("MODEL")
            .Select(model => NormalizeReference((string)model.Attribute("file")!))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static string[] SkeletonNames(XElement unit)
    {
        return unit.Descendants("SKELETON")
            .Select(element => (string)element.Attribute("name")!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static string MaterialForLod(XElement unit, int level)
    {
        var path = level == 0
            ? unit.Elements("PATH").Single()
            : Assert.Single(unit.Elements("LOD"),
                lod => ((string?)lod.Attribute("level")) == level.ToString()).Element("PATH")!;
        return (string)path.Element("MATERIAL")!.Attribute("name")!;
    }

    private static XElement GetMaterial(XDocument materials, string materialName)
    {
        return Assert.Single(materials.Descendants("MATERIAL"),
            element => string.Equals((string?)element.Attribute("material_name"), materialName, StringComparison.OrdinalIgnoreCase));
    }

    private static void AssertTextures(WarBuilderBigFileSystem fileSystem, XElement material, ProofTexture[] expectedTextures)
    {
        var textureElements = material.Elements("TEXTURE").ToArray();
        Assert.Equal(expectedTextures.Length, textureElements.Length);
        foreach (var expected in expectedTextures)
        {
            var texture = Assert.Single(textureElements,
                element => string.Equals((string?)element.Attribute("role"), expected.Role, StringComparison.OrdinalIgnoreCase));
            Assert.Equal(expected.XmlName, (string?)texture.Attribute("name"), ignoreCase: true);
            var resolved = fileSystem.GetFile(expected.ResolvedPath);
            Assert.NotNull(resolved);
            Assert.Equal(expected.Size, (int)resolved.Length);
            var payload = ReadPayload(resolved.Open());
            Assert.Equal(expected.Size, payload.Length);
            AssertDds(payload, expected.Width, expected.Height);
        }
    }

    private static StanceCensus ReadStanceCensus(XDocument skeletons, string skeletonName)
    {
        var skeleton = Assert.Single(skeletons.Descendants("SKELETON"),
            element => string.Equals((string?)element.Attribute("name"), skeletonName, StringComparison.OrdinalIgnoreCase));
        var stances = skeleton.Elements("STANCEANIM").ToArray();
        var references = stances
            .SelectMany(stance => stance.Elements("ANIM")
                .Select(anim => (Stance: (string)stance.Attribute("anim")!, Reference: (string?)anim.Attribute("file"))))
            .Where(reference => reference.Reference is not null)
            .Select(reference => (reference.Stance, Reference: NormalizeReference(reference.Reference!)))
            .ToArray();
        return new StanceCensus(
            stances.Length,
            stances.Select(stance => (string)stance.Attribute("anim")!).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            references);
    }

    private static void AssertResolvedFromArchive(
        WarBuilderBigFileSystem fileSystem,
        WarBuilderArchive archive,
        string path,
        int expectedSize)
    {
        var entry = GetEntry(archive, path);
        Assert.Equal(expectedSize, (int)entry.Length);
        var resolved = fileSystem.GetFile(path);
        Assert.NotNull(resolved);
        Assert.Equal(expectedSize, (int)resolved.Length);
        var resolvedPayload = ReadPayload(resolved.Open());
        Assert.Equal(ReadPayload(archive.Open(entry)), resolvedPayload);
        AssertPayloadRootSize(resolvedPayload);
    }

    private static void AssertNotLoose(string root, string relativePath)
    {
        var artDirectory = Path.Combine(root, "art");
        var leaf = Path.GetFileName(relativePath);
        Assert.False(Directory.Exists(artDirectory) && Directory
            .EnumerateFiles(artDirectory, "*", SearchOption.AllDirectories)
            .Any(path => path.EndsWith(leaf, StringComparison.OrdinalIgnoreCase)),
            $"Expected no loose copy of {relativePath} under art/.");
    }

    private static void AssertFileLength(WarBuilderBigFileSystem fileSystem, string path, int expectedSize)
    {
        var resolved = fileSystem.GetFile(path);
        Assert.NotNull(resolved);
        Assert.Equal(expectedSize, (int)resolved.Length);
    }

    private static WarBuilderArchiveEntry GetEntry(WarBuilderArchive archive, string path)
    {
        return Assert.Single(archive.Entries,
            entry => entry.FullName.Equals(path, StringComparison.OrdinalIgnoreCase));
    }

    private static byte[] ReadPayload(Stream stream)
    {
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    private static void AssertPayloadRootSize(byte[] payload)
    {
        Assert.True(payload.Length >= sizeof(uint), "Payload is shorter than its root size field.");
        Assert.Equal((uint)payload.Length, BinaryPrimitives.ReadUInt32LittleEndian(payload));
    }

    private static void AssertDds(byte[] payload, int width, int height)
    {
        Assert.True(payload.Length >= 88, "Payload is shorter than a DDS header.");
        Assert.Equal("DDS ", Encoding.ASCII.GetString(payload, 0, 4));
        Assert.Equal(height, (int)BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(12, 4)));
        Assert.Equal(width, (int)BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(16, 4)));
        Assert.Equal("DXT5", Encoding.ASCII.GetString(payload, 84, 4));
    }

    private static string VersionString(XElement version) =>
        $"{version.Attribute("major_version")?.Value}.{version.Attribute("year")?.Value}." +
        $"{version.Attribute("month")?.Value}.{version.Attribute("day")?.Value}";

    private static string NormalizeReference(string reference)
    {
        var path = reference.Replace('\\', '/');
        while (path.Contains("//", StringComparison.Ordinal))
        {
            path = path.Replace("//", "/", StringComparison.Ordinal);
        }

        return path.StartsWith("./", StringComparison.Ordinal) ? path[2..] : path;
    }

    private sealed record ProofTexture(string XmlName, string Role, string ResolvedPath, int Size, int Width, int Height);

    private sealed record StanceExpectations(
        int Stances,
        int References,
        int Distinct,
        int Resolved,
        int TotalBytes,
        int IdleReferences,
        int WalkReferences,
        string[] MissingClips);

    private sealed record StanceCensus(int Stances, string[] StanceNames, (string Stance, string Reference)[] References);
}
