using System;
using System.IO;
using Panopticon.Data.Map;
using Panopticon.Tools.WorldBuilder.Core;
using Xunit;

namespace Panopticon.Tests.Tools.WorldBuilder.Core;

/// <summary>
/// Editing without a Generals installation: a new map is created, saved as a package, reopened and saved, and saved
/// and reopened as a legacy .map. Nothing in this path references <see cref="Panopticon.Data.GameInstallation"/>, so
/// the test does not depend on whether an install resolves on the host.
/// </summary>
public sealed class WorldBuilderNoInstallationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "WbNoInstall_" + Guid.NewGuid());

    public WorldBuilderNoInstallationTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void NewMap_PackageSaveReopenSave_AndLegacySaveReopen_WorkWithoutInstallation()
    {
        var map = NewMapFactory.Create(new NewMapParameters
        {
            PlayableWidth = 100,
            PlayableHeight = 100,
            InitialHeight = 50,
            BorderWidth = 6,
        });

        var packageDirectory = Path.Combine(_root, "package");
        map.SaveAsPackage(packageDirectory);
        Assert.False(map.IsDirty);

        var reopened = EditorMap.OpenPackage(packageDirectory);
        reopened.Save();
        Assert.False(reopened.IsDirty);

        var legacyPath = Path.Combine(_root, "legacy.map");
        map.SaveAs(legacyPath);
        Assert.True(File.Exists(legacyPath));

        using var stream = File.OpenRead(legacyPath);
        var legacy = EditorMap.Open(MapFile.FromStream(stream), legacyPath);
        Assert.NotNull(legacy.MapFile.HeightMapData);
    }
}
