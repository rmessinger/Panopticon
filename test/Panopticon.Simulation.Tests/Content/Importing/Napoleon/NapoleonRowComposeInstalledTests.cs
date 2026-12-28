using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Warscape;
using Panopticon.FileFormats.Pack;
using Panopticon.Tests.Content.Importing.Empire;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Content.Importing.Napoleon;

/// <summary>
/// Composes every uniforms-table row once (soldier 0, seed 0) and counts outcomes. Unit-resolution failures are allowed and
/// reported; any part, joint-fit, attachment, or texture failure fails the test. Interactive: requires NAPOLEON_TOTAL_WAR_PATH.
/// </summary>
[Trait("Category", "Interactive")]
public sealed class NapoleonRowComposeInstalledTests
{
    private const int ComposerRowInterval = 25;
    private const int SoldierIndex = 0;
    private const int Seed = 0;
    private const string UnitResolution = "unit_resolution";
    private const string Texture = "texture";
    private const string PartLevel = "part_level";

    private readonly ITestOutputHelper _output;

    public NapoleonRowComposeInstalledTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [NapoleonFact]
    public void EveryUniformRowComposesOrFailsOnlyAtUnitResolution()
    {
        using var fileSystem = NapoleonInstall.CreateFileSystem();
        var rows = WarscapeTestHelpers.ReadEffectiveTable(fileSystem, NapoleonDbSchema.Uniforms).Rows.ToList();

        var composed = 0;
        var outcomes = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var examples = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var nonResolution = new List<string>();
        NapoleonSoldierComposer? composer = null;
        ExternalImportDiagnostics? diagnostics = null;

        for (var i = 0; i < rows.Count; i++)
        {
            // A new composer every block of rows bounds the tint-cache memory.
            if (i % ComposerRowInterval == 0)
            {
                diagnostics = new ExternalImportDiagnostics();
                composer = new NapoleonSoldierComposer(fileSystem, diagnostics);
            }

            var unit = rows[i].Get<string>("unit");
            var faction = rows[i].Get<string>("faction");
            var before = diagnostics!.Entries.Count;
            string failure;
            try
            {
                var soldier = composer!.Compose(unit, faction, SoldierIndex, Seed);
                var texture = TextureFailure(soldier, diagnostics.Entries.Skip(before));
                if (texture is null)
                {
                    composed++;
                    continue;
                }

                failure = texture;
            }
            catch (Exception exception) when (exception is InvalidDataException or NotSupportedException)
            {
                failure = ReasonClass(exception.Message);
                var line = $"{unit} / {faction}: {exception.GetType().Name}: {exception.Message}";
                if (failure == PartLevel)
                {
                    nonResolution.Add(line);
                }
                else
                {
                    examples.TryAdd(failure, line);
                }
            }

            outcomes[failure] = outcomes.GetValueOrDefault(failure) + 1;
            if (failure == Texture)
            {
                nonResolution.Add($"{unit} / {faction}: {failure}");
            }

            _output.WriteLine($"row {i} {unit} / {faction}: {failure}");
        }

        _output.WriteLine($"rows {rows.Count}, composed {composed}");
        foreach (var (reason, count) in outcomes)
        {
            _output.WriteLine($"failure {reason}: {count}");
        }

        foreach (var (reason, example) in examples)
        {
            _output.WriteLine($"example {reason}: {example}");
        }

        foreach (var line in nonResolution)
        {
            _output.WriteLine($"NON-RESOLUTION: {line}");
        }

        var failed = outcomes.Values.Sum();
        Assert.Equal(rows.Count, composed + failed);
        Assert.Empty(nonResolution);
    }

    /// <summary>Returns a texture failure reason, or null. Checks missing picks' diffuse and unsupported diffuse diagnostics.</summary>
    private static string? TextureFailure(NapoleonComposedSoldier soldier, IEnumerable<ExternalImportDiagnostic> newEntries)
    {
        if (soldier.Picks.Any(pick => string.IsNullOrWhiteSpace(pick.DiffusePath)))
        {
            return Texture;
        }

        return newEntries.Any(entry => entry.Reason.StartsWith("unsupported_dds", StringComparison.Ordinal)) ? Texture : null;
    }

    private static string ReasonClass(string message)
    {
        if (message.Contains("is not bound", StringComparison.Ordinal))
        {
            return UnitResolution;
        }

        if (message.Contains("has no reference pose", StringComparison.Ordinal) || message.Contains("has no uniform variant", StringComparison.Ordinal))
        {
            return UnitResolution;
        }

        return PartLevel;
    }
}
