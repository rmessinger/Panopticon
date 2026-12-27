using System;
using System.IO;
using System.Linq;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Units;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Content.Importing.Units.Packages;
using Panopticon.Content.Providers;
using Panopticon.Tools.ReplaySketch.Model.Capture;

namespace Panopticon.Tools.TestHarness;

/// <summary>
/// Card WI-H2a-17 (extended by WI-M2-03, WI-H6-03): publishes a capture profile's content imports into a
/// running game through the shared H2a/H4 layer (adapter, resolution, validation, materialization,
/// scoped publication), so imported units spawn beside native ones. Every diagnostic is reported;
/// any error leaves the game without partial content and fails the run.
/// </summary>
public static class UnitContentImportRunner
{
    public const string Ee2PathVariable = "EMPIRE_EARTH_II_PATH";

    public static bool Import(Game game, CaptureContentImport import, ITestHarnessReporter reporter)
    {
        return Import(game, import, reporter, null);
    }

    public static bool Import(
        Game game,
        CaptureContentImport import,
        ITestHarnessReporter reporter,
        HarnessPackageImportDescriptor? packageDescriptor)
    {
        if (packageDescriptor is not null)
        {
            return ImportPackage(game, packageDescriptor, reporter);
        }

        if (TryExtractPackageDescriptor(import, out var extracted) && extracted is not null)
        {
            return ImportPackage(game, extracted, reporter);
        }

        var root = Environment.GetEnvironmentVariable(Ee2PathVariable);
        if (string.IsNullOrEmpty(root))
        {
            reporter.Error($"Unmet prerequisite: {Ee2PathVariable} must point at an Empire Earth II install for content import '{import.Source}'.");
            return false;
        }

        Ee2ModelProvider provider;
        try
        {
            provider = Ee2ModelProvider.Open(game, root);
        }
        catch (InvalidOperationException exception)
        {
            reporter.Error(exception.Message);
            return false;
        }

        using (provider)
        {
            var result = provider.Publish(ToRequest(import));
            Report(result.Diagnostics, reporter);
            if (!result.Succeeded)
            {
                return false;
            }

            foreach (var conversion in result.Conversions)
            {
                reporter.Info($"Conversion {conversion.Subject.Name}.{conversion.Field}: {conversion.Source} -> {conversion.Runtime:0.####} {conversion.RuntimeUnit}");
            }

            reporter.Info($"Published {result.Published!.Ids.Count} {import.Source} assets: {string.Join(", ", result.Published.Ids.Where(id => id.Kind == ContentKind.Unit).Select(id => id.Name))}");
            return true;
        }
    }

    private static Ee2PublishRequest ToRequest(CaptureContentImport import)
    {
        return new Ee2PublishRequest(
            import.UnitTypes,
            import.RowKeys,
            import.DdfPaths,
            import.Epoch,
            import.Region,
            import.ExcludedMechanics,
            import.RpsDamageTypes,
            import.DamageEffects,
            import.ImpactEffectDamageTypes,
            import.GameUnitsPerSourceDistance,
            import.GameUnitsPerSourceModelUnit);
    }

    public static bool TryExtractPackageDescriptor(CaptureContentImport import, out HarnessPackageImportDescriptor? descriptor)
    {
        descriptor = null;

        if (import.DdfPaths.Count > 0)
        {
            var first = import.DdfPaths[0];
            if (File.Exists(Path.Combine(first, UnitPackageFormat.ManifestFileName)) || Directory.Exists(first))
            {
                descriptor = new HarnessPackageImportDescriptor(
                    first,
                    "H4UnitPackage",
                    import.UnitTypes.Count > 0 ? import.UnitTypes : (import.RowKeys.Count > 0 ? import.RowKeys : null));
                return true;
            }
        }

        if (string.Equals(import.Source, "h4", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(import.Source, "package", StringComparison.OrdinalIgnoreCase))
        {
            var path = import.DdfPaths.FirstOrDefault() ?? import.RowKeys.FirstOrDefault() ?? string.Empty;
            descriptor = new HarnessPackageImportDescriptor(path, "H4UnitPackage", import.UnitTypes);
            return true;
        }

        return false;
    }

    public static bool ImportPackage(
        Game game,
        HarnessPackageImportDescriptor descriptor,
        ITestHarnessReporter reporter)
    {
        var packagePath = descriptor.PackagePath;
        if (!Directory.Exists(packagePath))
        {
            reporter.Error($"Package directory '{packagePath}' does not exist.");
            return false;
        }

        var manifestPath = Path.Combine(packagePath, UnitPackageFormat.ManifestFileName);
        if (!File.Exists(manifestPath))
        {
            reporter.Error($"Package manifest '{manifestPath}' does not exist.");
            return false;
        }

        if (!string.Equals(descriptor.Adapter, "H4UnitPackage", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(descriptor.Adapter, "H4Package", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(descriptor.Adapter, "Package", StringComparison.OrdinalIgnoreCase))
        {
            reporter.Error($"Unsupported package adapter '{descriptor.Adapter}'; expected 'H4UnitPackage'.");
            return false;
        }

        var reader = new H4UnitPackageReader(packagePath);
        var roots = descriptor.Roots ?? [];
        var set = reader.Read(roots);
        Report(set.Diagnostics, reporter);
        if (set.Diagnostics.Any(d => d.IsError))
        {
            return false;
        }

        var resolution = UnitImportResolution.Resolve(set, UnitPackageImportPolicy.Registry(set.Source));
        Report(resolution.Diagnostics, reporter);
        if (!resolution.Succeeded)
        {
            return false;
        }

        var publisher = new UnitContentPublisher(game.AssetStore);
        var context = new UnitMaterializationContext(
            new UnitConversionPolicy(UnitPackageImportPolicy.Dialect(set.Source, game.SageGame)),
            publisher.Lookup,
            reader.Natives,
            game.AssetStore);

        var materialized = UnitRuntimeMaterializer.Materialize(resolution, context);
        Report(materialized.Diagnostics, reporter);
        if (!materialized.Succeeded)
        {
            return false;
        }

        var overrides = materialized.Assets.Keys.ToList();
        var publication = publisher.Publish(materialized, null, overrides);
        Report(publication.Diagnostics, reporter);
        if (!publication.Succeeded)
        {
            return false;
        }

        reporter.Info($"Published {publication.Published!.Ids.Count} {set.Source.Id} assets from H4 package '{packagePath}': {string.Join(", ", publication.Published.Ids.Where(id => id.Kind == ContentKind.Unit).Select(id => id.Name))}");
        return true;
    }

    private static void Report(System.Collections.Generic.IEnumerable<ImportDiagnostic> diagnostics, ITestHarnessReporter reporter)
    {
        foreach (var diagnostic in diagnostics.Where(d => d.Severity != ImportDiagnosticSeverity.Info))
        {
            if (diagnostic.IsError)
            {
                reporter.Error(diagnostic.ToString());
            }
            else
            {
                reporter.Info(diagnostic.ToString());
            }
        }
    }
}
