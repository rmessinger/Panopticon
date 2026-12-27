using System;
using System.IO;
using System.Linq;
using Panopticon.Content;
using Panopticon.Data;
using Panopticon.Mods.Generals;
using Xunit;

namespace Panopticon.Tests.Content;

// Game boots run serially with all other game-booting classes (headless device and
// content parsing are process-wide state).
[Collection("SerialGameTests")]
public sealed class RequiredIniFileMissingTests
{
    private const string WeaponIni = @"Data\INI\Weapon.ini";
    private const string InitFilePrefix = "InitFile =";

    private static string[] LegendInitFiles()
    {
        return GeneralsDefinition.Instance.SubsystemLegend.BuiltInText!
            .Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.StartsWith(InitFilePrefix, StringComparison.Ordinal))
            .Select(line => line.Substring(InitFilePrefix.Length).Trim())
            .ToArray();
    }

    private static void CreateSyntheticInstall(string root, bool includeWeaponIni)
    {
        foreach (var relativePath in LegendInitFiles())
        {
            if (!includeWeaponIni && relativePath == WeaponIni)
            {
                continue;
            }

            var path = Path.Combine(root, relativePath.Replace('\\', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, Array.Empty<byte>());
        }
    }

    private static Configuration CreateConfiguration(string userRoot)
    {
        return new Configuration { NoAudio = true, UserDataRootPath = userRoot };
    }

    [GraphicsFact]
    public void Game_WithRequiredIniMissing_ThrowsNamingFileProviderAndInstallation()
    {
        var runRoot = Path.Combine(Path.GetTempPath(), "opencode", "required-ini-tests", Guid.NewGuid().ToString("N"));
        var root = Path.Combine(runRoot, "install");
        var userRoot = Path.Combine(runRoot, "user");
        try
        {
            CreateSyntheticInstall(root, includeWeaponIni: false);
            Directory.CreateDirectory(userRoot);

            var installation = new GameInstallation(GeneralsDefinition.Instance, root);

            var exception = Assert.Throws<RequiredIniFileMissingException>(() =>
            {
                _ = new Game(installation, preferredBackend: null, CreateConfiguration(userRoot), window: null);
            });

            Assert.Equal(WeaponIni, exception.FilePath);
            Assert.Equal("cnc_generals", exception.ProviderId);
            Assert.Equal(root, exception.InstallationPath);
            Assert.Contains(WeaponIni, exception.Message, StringComparison.Ordinal);
            Assert.Contains("cnc_generals", exception.Message, StringComparison.Ordinal);
            Assert.Contains(root, exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(runRoot, recursive: true);
        }
    }

    [GraphicsFact]
    public void Game_WithAllRequiredIniPresent_ConstructsAndReportsInstallationPath()
    {
        var runRoot = Path.Combine(Path.GetTempPath(), "opencode", "required-ini-tests", Guid.NewGuid().ToString("N"));
        var root = Path.Combine(runRoot, "install");
        var userRoot = Path.Combine(runRoot, "user");
        try
        {
            CreateSyntheticInstall(root, includeWeaponIni: true);
            Directory.CreateDirectory(userRoot);

            var installation = new GameInstallation(GeneralsDefinition.Instance, root);

            using var game = new Game(installation, preferredBackend: null, CreateConfiguration(userRoot), window: null);

            Assert.Same(GeneralsDefinition.Instance, game.Definition);
            Assert.Equal(root, game.ContentManager.InstallationPath);
        }
        finally
        {
            Directory.Delete(runRoot, recursive: true);
        }
    }
}
