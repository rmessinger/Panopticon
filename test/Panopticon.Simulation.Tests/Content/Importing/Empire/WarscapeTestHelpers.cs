using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Panopticon.Content.Importing.Warscape;
using Panopticon.FileFormats.Pack;
using Panopticon.IO;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>Mounts synthetic packs in a temp directory for the Warscape binder tests.</summary>
internal static class WarscapeTestHelpers
{
    internal const uint ReleaseType = 0x01;
    internal const uint PatchType = 0x02;

    /// <summary>Writes <paramref name="release"/> as a release pack and an optional <paramref name="patch"/>, mounts them, and runs <paramref name="action"/>.</summary>
    public static void Mount(Action<PackFileSystem> action, WarscapeSyntheticContent release, WarscapeSyntheticContent? patch = null)
    {
        var directory = Pfh0PackBuilder.CreateTempDirectory();
        try
        {
            File.WriteAllBytes(Path.Combine(directory, "data.pack"), release.ToPack(ReleaseType));
            if (patch is not null)
            {
                File.WriteAllBytes(Path.Combine(directory, "patch.pack"), patch.ToPack(PatchType));
            }

            using var fileSystem = new PackFileSystem(directory);
            action(fileSystem);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>Structural text of a value, for comparing records that hold lists.</summary>
    public static string Describe<T>(T value)
    {
        return JsonSerializer.Serialize(value);
    }

    public static void AssertFile(string expectedPath, WarscapeBindingSource expectedSource, BoundFile actual)
    {
        Assert.Equal(expectedPath, actual.Path, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(expectedSource, actual.Source);
    }

    /// <summary>Decodes the single file under <c>db\&lt;tableName&gt;\</c>. Throws when the table is absent, duplicated, or not exactly its schema.</summary>
    public static DbTable ReadEffectiveTable(FileSystem fileSystem, DbSchema schema)
    {
        var entries = fileSystem.GetFilesInDirectory(@"db\" + schema.TableName).ToList();
        Assert.Single(entries);
        using var stream = entries[0].Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        buffer.Position = 0;
        return DbTable.Read(buffer, entries[0].FilePath, schema);
    }
}
