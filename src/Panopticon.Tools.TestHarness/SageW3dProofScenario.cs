using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using Panopticon.Content;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Content.Importing.W3d;
using Panopticon.Content.Loaders;
using Panopticon.Data;
using Panopticon.FileFormats.W3d;
using Panopticon.Graphics;
using Panopticon.Graphics.Shaders;
using Panopticon.Graphics.Util;
using Panopticon.IO;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;
using Panopticon.Mods.BuiltIn;
using Veldrid;
using PixelRgba = SixLabors.ImageSharp.PixelFormats.Rgba32;

namespace Panopticon.Tools.TestHarness;

/// <summary>
/// Headless BFME-family proof (OP #566). Imports the proof models from the BFME, BFME2, and
/// Rise of the Witch-king installs, registers their textures through each game's resolver
/// (<see cref="SageTextureInstaller"/>), and captures each model in bind pose with a long lens.
/// Each game adds one scale comparison with the Generals Ranger (AIRNGR_SKN). Additive meshes
/// (effect planes) render as authored; the expected silhouette, heights, and ratios use the
/// non-effect geometry, and the silhouette is measured from a render with those meshes hidden.
/// Every game runs in a fresh <see cref="Game"/>. An unset install variable skips that game; a
/// set variable that does not resolve is an error.
/// </summary>
internal static class SageW3dProofScenario
{
    internal const string Language = "english";
    internal const string OutputDirectoryName = "sage-w3d-proof";
    internal const string ReportFileName = "sage-w3d-proof-report.txt";
    internal const string RangerModelName = "AIRNGR_SKN";
    internal const int CaptureSize = 512;

    /// <summary>W3D source units to engine metres: the factor W3dLengths.ToMeters applies at import.</summary>
    internal static readonly float MetersPerSourceUnit = (float)UnitConversionPolicy.GeneralsFeetToMeters;

    /// <summary>Narrowest vertical field of view of every capture.</summary>
    internal const float LongLensFovRadians = 8f * MathF.PI / 180f;

    /// <summary>Orbit and elevation of the three-quarter view, shared with the animated stage.</summary>
    internal const float ThreeQuarterOrbitRadians = MathF.PI / 4f;
    internal const float ThreeQuarterElevationRadians = 10f * MathF.PI / 180f;

    /// <summary>Shadow pass far distance (docs/screenshots.md); the subject must lie inside it.</summary>
    internal const float ShadowFarDistance = 365.76f;

    /// <summary>Largest camera distance from the subject centre, keeping the subject inside the shadow far distance.</summary>
    private const float CameraDistanceBudget = 340f;

    /// <summary>Camera distance as a multiple of the subject's bounding radius at the 8 degree lens.</summary>
    private const float FrameMargin = 1.15f;

    private const float ScaleGapFraction = 0.25f;
    private const float ToleranceMinimumPixels = 3f;
    private const float ToleranceFraction = 0.03f;
    private const float UnitCheckTolerance = 0.001f;

    internal static readonly Mathematics.ColorRgbaF BackgroundColour = new(0.2f, 0.4f, 0.9f, 1f);

    private static readonly (string Name, float Orbit, float Elevation)[] Views =
    [
        ("front", 0f, 0f),
        ("three-quarter", ThreeQuarterOrbitRadians, ThreeQuarterElevationRadians),
    ];

    /// <summary>
    /// Lit-side view for aucorship and wbcave_d2a: the opposite orbit of the three-quarter view. From this
    /// side the camera faces both materials of wbcave_d2a; the three-quarter view shows only one face-on side.
    /// </summary>
    private const float LitOrbitRadians = -ThreeQuarterOrbitRadians;

    private sealed record GameSpec(string Key, SageGame Game, string EnvironmentVariable, string[] Models, string[] Supplementary);

    /// <summary>
    /// Supplementary models exercise the shader-material paths (NormalMapped, Simple fallback). They are captured
    /// alone, never join the scale comparison, and never share a capture with the Ranger.
    /// </summary>
    private static readonly GameSpec[] Games =
    [
        new("bfme", SageGame.Bfme, "BFME_PATH", ["gumaarms_skn", "mumumakil_skn", "gusiegtreb_skn"], []),
        new("bfme2", SageGame.Bfme2, "BFME2_PATH", ["gumaarms_skn", "aucorship", "aucrshp_s1_skn"], ["gumaarms_sknl", "wbcave_d2a"]),
        new("rotwk", SageGame.Bfme2Rotwk, "BFME2_ROTWK_PATH", ["kuorcrider_skn", "kutsling_skn"], ["kupetrary_skn"]),
    ];

    /// <summary>
    /// A model in the host game. <see cref="SolidPoints"/> exclude additive effect meshes;
    /// <see cref="AllPoints"/> include them. <see cref="MeasureModel"/> is the same model with the
    /// effect meshes hidden, used only for silhouette measurement.
    /// </summary>
    private sealed record ProofSubject(
        string Name,
        Model Model,
        Model MeasureModel,
        ImportedModel? Imported,
        IReadOnlyList<Vector3> SolidPoints,
        IReadOnlyList<Vector3> AllPoints,
        AxisAlignedBoundingBox SolidBounds,
        AxisAlignedBoundingBox AllBounds,
        IReadOnlyList<string> EffectMeshes);

    private sealed record MeshPoints(string Name, bool Effect, List<Vector3> Points);

    internal sealed record LongLens(StandaloneCaptureCamera Camera, float NearPlane);

    internal readonly record struct ScreenExtent(float MinRow, float MaxRow, float MinColumn, float MaxColumn);

    internal sealed record Check(
        string FileName,
        string View,
        ScreenExtent Expected,
        int MeasuredTop,
        int MeasuredBottom,
        float Tolerance)
    {
        public float ExpectedTop => MathF.Floor(Expected.MinRow);

        public float ExpectedBottom => MathF.Floor(Expected.MaxRow);

        public bool Passed => MeasuredTop >= 0
            && MathF.Abs(MeasuredTop - ExpectedTop) <= Tolerance
            && MathF.Abs(MeasuredBottom - ExpectedBottom) <= Tolerance;
    }

    /// <summary>Proof model names for a BFME-family game, in capture order.</summary>
    internal static IReadOnlyList<string> ModelNames(SageGame game)
    {
        return Games.FirstOrDefault(candidate => candidate.Game == game)?.Models
            ?? throw new ArgumentOutOfRangeException(nameof(game), game, "Not a proof game.");
    }

    /// <summary>Supplementary shader-material model names for a BFME-family game; empty for BFME.</summary>
    internal static IReadOnlyList<string> SupplementaryModelNames(SageGame game)
    {
        return Games.FirstOrDefault(candidate => candidate.Game == game)?.Supplementary
            ?? throw new ArgumentOutOfRangeException(nameof(game), game, "Not a proof game.");
    }

    /// <summary>Views captured for a model: the shared views, plus the lit-side view for aucorship.</summary>
    private static IEnumerable<(string Name, float Orbit, float Elevation)> ViewsFor(GameSpec spec, string modelName)
    {
        foreach (var view in Views)
        {
            yield return view;
        }

        if (spec.Game == SageGame.Bfme2 && modelName is "aucorship" or "wbcave_d2a")
        {
            yield return ("three-quarter-lit", LitOrbitRadians, ThreeQuarterElevationRadians);
        }
    }

    /// <summary>BFME uses the flat art/w3d layout; BFME2 and Rise of the Witch-king the two-letter one.</summary>
    internal static IPathResolver ModelResolverFor(SageGame game)
    {
        return game == SageGame.Bfme ? PathResolvers.W3d : PathResolvers.Bfme2W3d;
    }

    /// <summary>Texture names of every texture-name property of a model's materials, in encounter order.</summary>
    internal static IEnumerable<string> TextureNamesOf(ImportedModel model)
    {
        foreach (var mesh in MeshesOf(model))
        {
            foreach (var material in mesh.Materials)
            {
                foreach (var property in material.Properties)
                {
                    if (property.Kind == ImportedMaterialPropertyKind.TextureName)
                    {
                        yield return property.TextureName;
                    }
                }
            }
        }
    }

    /// <summary>
    /// A mesh is an effect plane when it has fixed-function materials only and every material is
    /// additive (source One, destination One), such as FORGED_BLADE and FIREPLANE.
    /// </summary>
    internal static bool IsEffectMesh(ImportedMesh mesh)
    {
        return mesh.Materials.Count > 0 && mesh.Materials.All(material =>
            material.ShaderFamily == ImportedMaterial.FixedFunctionFamily
            && material.SourceBlendFactor == ImportedBlendFactor.One
            && material.DestinationColorBlendFactor == ImportedBlendFactor.One);
    }

    /// <summary>
    /// Bind-pose Z extent of the raw W3D file in source units, computed independently of the
    /// importer: pivot bind transforms (rotation, then translation, then parent), rigid meshes
    /// placed by their HLod sub-object bone, skinned vertices placed by their primary vertex and BoneIndex0 only.
    /// </summary>
    internal static (float Min, float Max) ReadRawSourceZExtent(FileSystem fileSystem, IPathResolver resolver, string name)
    {
        var file = LoadW3d(fileSystem, resolver, name);
        var hierarchy = file.Hierarchy;
        if (hierarchy is null)
        {
            var hierarchyName = file.HLod?.Header.HierarchyName
                ?? throw new InvalidDataException($"W3D '{name}' has no hierarchy and no HLod naming one.");
            hierarchy = LoadW3d(fileSystem, resolver, hierarchyName).Hierarchy
                ?? throw new InvalidDataException($"Hierarchy '{hierarchyName}' for '{name}' has no hierarchy chunk.");
        }

        var pivots = hierarchy.Pivots.Items;
        var world = new Matrix4x4[pivots.Count];
        for (var i = 0; i < pivots.Count; i++)
        {
            var pivot = pivots[i];
            var local = Matrix4x4.CreateFromQuaternion(pivot.Rotation) * Matrix4x4.CreateTranslation(pivot.Translation);
            world[i] = pivot.ParentIdx >= 0 && pivot.ParentIdx < i ? local * world[pivot.ParentIdx] : local;
        }

        var hlodBones = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        // The importer binds rigid meshes from the first LOD array; the other LODs are not rendered.
        foreach (var array in (file.HLod?.Lods ?? []).Take(1))
        {
            foreach (var sub in array.SubObjects)
            {
                hlodBones.TryAdd(sub.Name, (int)sub.BoneIndex);
            }
        }

        var min = float.MaxValue;
        var max = float.MinValue;
        var any = false;
        foreach (var mesh in file.RenderableObjects.OfType<W3dMesh>())
        {
            // Hidden-by-default meshes are not rendered, so they are outside the bind-pose extent.
            if (mesh.Header.Attributes.HasFlag(W3dMeshFlags.Hidden))
            {
                continue;
            }

            var meshName = mesh.Header.MeshName;
            var qualified = mesh.Header.ContainerName + "." + meshName;
            var rigidBone = -1;
            if (!mesh.IsSkinned
                && !hlodBones.TryGetValue(qualified, out rigidBone)
                && !hlodBones.TryGetValue(meshName, out rigidBone))
            {
                throw new InvalidDataException($"Rigid mesh '{qualified}' in '{name}' has no HLod sub-object bone.");
            }

            for (var i = 0; i < mesh.Vertices.Items.Length; i++)
            {
                var vertex = mesh.Vertices.Items[i];
                Vector3 position;
                if (mesh.IsSkinned)
                {
                    var influence = mesh.Influences!.Items[i];
                    position = Vector3.Transform(vertex, world[influence.BoneIndex0]);
                }
                else
                {
                    position = Vector3.Transform(vertex, world[rigidBone]);
                }

                min = MathF.Min(min, position.Z);
                max = MathF.Max(max, position.Z);
                any = true;
            }
        }

        if (!any)
        {
            throw new InvalidDataException($"W3D '{name}' has no mesh vertices.");
        }

        return (min, max);
    }

    internal static W3dFile LoadW3d(FileSystem fileSystem, IPathResolver resolver, string name)
    {
        var path = resolver.GetPaths(name, Language).First();
        var entry = fileSystem.GetFile(path)
            ?? throw new FileNotFoundException($"W3D file for '{name}' is missing at '{path}'.", path);
        using var stream = entry.Open();
        return W3dFile.FromStream(stream, entry.FilePath);
    }

    public static int Run(GameInstallation generals, TestHarnessConfig config, ITestHarnessReporter reporter)
    {
        var outputDirectory = Path.Combine("artifacts", "proofs", OutputDirectoryName);
        Directory.CreateDirectory(outputDirectory);
        SageW3dAnimatedProof.ResetOutput(outputDirectory);

        var selected = new List<(GameSpec Spec, GameInstallation Installation)>();
        foreach (var spec in Games)
        {
            var value = Environment.GetEnvironmentVariable(spec.EnvironmentVariable);
            if (string.IsNullOrWhiteSpace(value))
            {
                reporter.Info($"{spec.EnvironmentVariable} is not set; skipping {spec.Key}.");
                continue;
            }

            var found = InstallationLocators.FindAllInstallations(
                GameDefinition.FromGame(spec.Game),
                new IInstallationLocator[] { new EnvironmentInstallationLocator() }).ToList();
            if (found.Count != 1)
            {
                var baseHint = spec.Game == SageGame.Bfme2Rotwk ? " (Rise of the Witch-king also needs BFME2_PATH)" : string.Empty;
                reporter.Error($"{spec.EnvironmentVariable} is set but does not resolve to a {spec.Key} install{baseHint}.");
                return 1;
            }

            reporter.Info($"{spec.Key}: installation from {spec.EnvironmentVariable}.");
            selected.Add((spec, found[0]));
        }

        if (selected.Count == 0)
        {
            reporter.Error("No BFME-family install is configured: set BFME_PATH, BFME2_PATH, or BFME2_ROTWK_PATH.");
            return 1;
        }

        var report = new List<string>
        {
            "# Sage W3D proof (BFME family, bind pose)",
            "units: W3D source units; metres = source * 0.3048 (W3dLengths.ToMeters at import; no root scale)",
            "models: bind pose, no animation, no team colour, no scale change",
            "effect meshes (every material additive): rendered as authored; heights, ratios, and expected silhouettes use the other meshes; silhouettes are measured with effect meshes hidden",
            "long lens: vertical FOV 8 degrees where the camera distance budget allows, else the widest FOV that keeps the subject inside it; front = orbit 0; three-quarter = orbit 45 degrees, elevation 10 degrees",
            "scale: skeleton origin on the ground (Y offset only), camera level on +X, ground line drawn",
        };

        var exitCode = 0;
        foreach (var (spec, installation) in selected)
        {
            int code;
            try
            {
                code = RunGame(spec, installation, generals, config, reporter, outputDirectory, report);
            }
            catch (Exception exception)
            {
                reporter.Error($"{spec.Key}: {exception}");
                report.Add($"game {spec.Key}: aborted with an exception");
                code = 5;
            }

            if (exitCode == 0)
            {
                exitCode = code;
            }

            int animatedCode;
            try
            {
                animatedCode = SageW3dAnimatedProof.RunGame(
                    spec.Key, spec.Game, installation, generals, config, reporter, outputDirectory, report);
            }
            catch (Exception exception)
            {
                reporter.Error($"{spec.Key} animated: {exception.Message}");
                report.Add($"animated {spec.Key}: aborted with an exception");
                animatedCode = 5;
            }

            if (exitCode == 0)
            {
                exitCode = animatedCode;
            }
        }

        var reportPath = Path.Combine(outputDirectory, ReportFileName);
        File.WriteAllText(reportPath, string.Join("\n", report) + "\n", new UTF8Encoding(false));
        reporter.Info($"Report: {Path.GetFullPath(reportPath)}");
        return exitCode;
    }

    private static int RunGame(
        GameSpec spec,
        GameInstallation installation,
        GameInstallation generals,
        TestHarnessConfig config,
        ITestHarnessReporter reporter,
        string outputDirectory,
        List<string> report)
    {
        var failures = new List<string>();
        report.Add(string.Empty);
        report.Add($"game {spec.Key}");

        using var game = new Game(generals, config.Renderer, new Configuration { NoAudio = true }, null);
        var host = game.AssetStore.LoadContext;
        var linearHost = game.GraphicsSettings.ColourSpaceMode == ColourSpaceMode.Linear;

        var rangerModel = game.AssetStore.Models.GetByName(RangerModelName);
        if (rangerModel is null)
        {
            reporter.Error($"Generals Ranger model '{RangerModelName}' not found in the asset store.");
            return 3;
        }

        using var sourceFileSystem = installation.CreateFileSystem();
        using var generalsFileSystem = generals.CreateFileSystem();
        var strategy = installation.Game.CreateAssetLoadStrategy();
        var importer = strategy.ModelImporter
            ?? throw new InvalidOperationException($"{spec.Key}: load strategy has no model importer.");
        var importContext = new AssetImportContext(sourceFileSystem, Language);
        var modelResolver = ModelResolverFor(spec.Game);

        var imports = new List<(string Name, ImportedModel Imported)>();
        foreach (var name in spec.Models.Concat(spec.Supplementary))
        {
            var imported = importer.ImportModel(name, importContext)
                ?? throw new InvalidOperationException($"{spec.Key}: import returned null for '{name}'.");
            imports.Add((name, imported));
        }

        var textureNames = imports
            .SelectMany(entry => TextureNamesOf(entry.Imported))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var install = SageTextureInstaller.Install(
            game,
            sourceFileSystem,
            strategy,
            SageTextureInstaller.ResolverFor(spec.Game),
            Language,
            textureNames);
        if (install.Unresolved.Count > 0)
        {
            foreach (var entry in install.Unresolved)
            {
                reporter.Error($"{spec.Key}: unresolved texture {entry}");
            }

            return 5;
        }

        var subjects = new List<ProofSubject>();
        foreach (var (name, imported) in imports)
        {
            var model = ImportedModelMaterializer.MaterializeModel(imported, host);
            subjects.Add(MeasureSubject(game, name, model, imported));
        }

        var ranger = MeasureSubject(game, RangerModelName, rangerModel, null);

        // Texture bindings: every (name, role) a materialized model can request must be the registered asset.
        foreach (var subject in subjects)
        {
            foreach (var name in TextureNamesOf(subject.Imported!).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                foreach (var role in SageTextureInstaller.RequestedRoles)
                {
                    var bound = game.AssetStore.Textures.FindLoaded(name, role);
                    if (!install.Assets.TryGetValue((name, role), out var registered) || !ReferenceEquals(bound, registered))
                    {
                        failures.Add($"{spec.Key} {subject.Name}: texture '{name}' (role '{role}') is not the registered asset.");
                    }
                }
            }
        }

        // Units: the materialized Z extent of every model and the Ranger must agree with the raw W3D file.
        AddUnitCheck(failures, report, RangerModelName, "generals", ReadRawSourceZExtent(generalsFileSystem, PathResolvers.W3d, RangerModelName), ranger);
        foreach (var subject in subjects)
        {
            var raw = ReadRawSourceZExtent(sourceFileSystem, modelResolver, subject.Name);
            AddUnitCheck(failures, report, subject.Name, spec.Key, raw, subject);
        }

        var rangerHeight = ranger.SolidBounds.Max.Z - ranger.SolidBounds.Min.Z;
        report.Add($"reference {RangerModelName} (generals): min-z={Source(ranger.SolidBounds.Min.Z)} max-z={Source(ranger.SolidBounds.Max.Z)} " +
            $"height={Source(rangerHeight)} source units ({Meters(rangerHeight)} m)");

        var captures = new List<Check>();
        foreach (var subject in subjects)
        {
            var height = subject.SolidBounds.Max.Z - subject.SolidBounds.Min.Z;
            var textures = TextureNamesOf(subject.Imported!).Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(name => $"{name} -> {install.SourcePaths[name]}")
                .ToList();
            var families = MeshesOf(subject.Imported!)
                .SelectMany(mesh => mesh.Materials.Select(material => material.ShaderFamily))
                .Distinct(StringComparer.Ordinal)
                .ToList();

            report.Add(string.Empty);
            report.Add($"model {subject.Name} ({spec.Key})");
            report.Add($"  source-units: min-z={Source(subject.SolidBounds.Min.Z)} max-z={Source(subject.SolidBounds.Max.Z)} " +
                $"height={Source(height)} ratio-to-ranger={Ratio(height, rangerHeight)}");
            report.Add($"  metres: min-z={Meters(subject.SolidBounds.Min.Z)} max-z={Meters(subject.SolidBounds.Max.Z)} height={Meters(height)}");
            if (subject.EffectMeshes.Count > 0)
            {
                var allHeight = subject.AllBounds.Max.Z - subject.AllBounds.Min.Z;
                report.Add($"  effect-meshes: {string.Join(", ", subject.EffectMeshes)} (additive, excluded above)");
                report.Add($"  all-geometry: min-z={Source(subject.AllBounds.Min.Z)} max-z={Source(subject.AllBounds.Max.Z)} " +
                    $"height={Source(allHeight)} source units ratio-to-ranger={Ratio(allHeight, rangerHeight)}");
            }

            report.Add($"  families: {string.Join(", ", families)}");
            report.AddRange(DescribeMeshes(sourceFileSystem, modelResolver, subject.Name, subject.Imported!));
            report.Add($"  textures: {(textures.Count == 0 ? "none" : string.Join("; ", textures))}");
            report.Add($"  bound-formats (plain role): {BoundFormats(game, subject, linearHost, failures, spec.Key)}");

            foreach (var (viewName, orbit, elevation) in ViewsFor(spec, subject.Name))
            {
                var fileName = $"{spec.Key}-{subject.Name}-{viewName}.png";
                var path = Path.Combine(outputDirectory, fileName);
                var lens = CreateLongLens(subject.AllBounds, orbit, elevation);
                var options = new StandaloneCaptureOptions(
                    Background: BackgroundColour,
                    Camera: lens.Camera,
                    CameraFitBounds: subject.AllBounds,
                    NearPlaneDistance: lens.NearPlane);

                // First execution of a pipeline variant is unstable: warm up once to a temp file, then capture.
                StandaloneModelCapture.Capture(game, subject.Model, host, WarmupPath(fileName), new Size(CaptureSize, CaptureSize), options: options);
                StandaloneModelCapture.Capture(game, subject.Model, host, path, new Size(CaptureSize, CaptureSize), options: options);

                var measurePath = MeasurePath(fileName);
                StandaloneModelCapture.Capture(game, subject.MeasureModel, host, WarmupPath(fileName), new Size(CaptureSize, CaptureSize), options: options);
                StandaloneModelCapture.Capture(game, subject.MeasureModel, host, measurePath, new Size(CaptureSize, CaptureSize), options: options);

                var viewProjection = ViewProjectionOf(subject.AllBounds.GetCenter(), lens.Camera);
                var extent = ProjectExtent(subject.SolidPoints, viewProjection);
                var (top, bottom) = MeasureSilhouette(measurePath, 0, CaptureSize - 1);
                var tolerance = ToleranceFor(extent);
                var check = new Check(fileName, viewName, extent, top, bottom, tolerance);
                captures.Add(check);
                report.Add(CheckLine(check));
                report.Add($"    lens: fov-deg={Fixed(lens.Camera.FieldOfViewRadians * 180f / MathF.PI)} distance={Meters(lens.Camera.Distance)} m near={Meters(lens.NearPlane)} m");
            }
        }

        // One scale comparison per game: this game's models and the Ranger, lined up on Y with origins on the ground.
        var supplementary = new HashSet<string>(spec.Supplementary, StringComparer.OrdinalIgnoreCase);
        var scaleSubjects = subjects.Where(subject => !supplementary.Contains(subject.Name)).Append(ranger).ToList();
        var gap = ScaleGapFraction * scaleSubjects.Max(subject => subject.AllBounds.Max.Z - subject.AllBounds.Min.Z);
        var placed = LayOutScale(scaleSubjects, gap);
        var union = placed
            .Select(entry => AxisAlignedBoundingBox.Transform(entry.Subject.AllBounds, entry.World))
            .Aggregate((a, b) => AxisAlignedBoundingBox.CreateMerged(a, b));
        var scaleLens = CreateLongLens(union, orbit: 0f, elevation: 0f);
        var scaleFile = $"{spec.Key}-scale-front.png";
        var scalePath = Path.Combine(outputDirectory, scaleFile);
        var scaleOptions = new StandaloneCaptureOptions(
            Background: BackgroundColour,
            Camera: scaleLens.Camera,
            CameraFitBounds: union,
            GroundComparison: true,
            NearPlaneDistance: scaleLens.NearPlane);
        var publishInputs = placed
            .Select(entry => (entry.Subject.Model, entry.World, (Action<ModelInstance>?)null))
            .ToList();
        var measureInputs = placed
            .Select(entry => (entry.Subject.MeasureModel, entry.World, (Action<ModelInstance>?)null))
            .ToList();

        StandaloneModelCapture.Capture(game, publishInputs, host, WarmupPath(scaleFile), new Size(CaptureSize, CaptureSize), scaleOptions);
        StandaloneModelCapture.Capture(game, publishInputs, host, scalePath, new Size(CaptureSize, CaptureSize), scaleOptions);
        var measureScalePath = MeasurePath(scaleFile);
        StandaloneModelCapture.Capture(game, measureInputs, host, WarmupPath(scaleFile), new Size(CaptureSize, CaptureSize), scaleOptions);
        StandaloneModelCapture.Capture(game, measureInputs, host, measureScalePath, new Size(CaptureSize, CaptureSize), scaleOptions);

        var scaleViewProjection = ViewProjectionOf(union.GetCenter(), scaleLens.Camera);
        var groundRowExpected = MathF.Round(ProjectExtent([Vector3.Zero], scaleViewProjection).MinRow);
        var groundRowMeasured = MeasureGroundLineRow(scalePath);
        var groundOk = groundRowMeasured >= 0 && MathF.Abs(groundRowMeasured - groundRowExpected) <= 1f;
        report.Add(string.Empty);
        report.Add($"scale {scaleFile}: ground-line expected-row={Row(groundRowExpected)} measured-row={groundRowMeasured} result={(groundOk ? "pass" : "fail")}");
        if (!groundOk)
        {
            failures.Add($"{spec.Key}: scale ground line at row {groundRowMeasured}, projected origin at {groundRowExpected}.");
        }

        foreach (var entry in placed)
        {
            var points = entry.Subject.SolidPoints.Select(vertex => Vector3.Transform(vertex, entry.World)).ToList();
            var extent = ProjectExtent(points, scaleViewProjection);
            var first = (int)MathF.Floor(extent.MinColumn) - 2;
            var last = (int)MathF.Ceiling(extent.MaxColumn) + 2;
            var (top, bottom) = MeasureSilhouette(measureScalePath, first, last);
            var label = entry.Subject.Name == RangerModelName ? $"{RangerModelName} (reference)" : entry.Subject.Name;
            var check = new Check($"{scaleFile} [{label}]", "scale", extent, top, bottom, ToleranceFor(extent));
            captures.Add(check);
            report.Add($"  {CheckLine(check)}");
        }

        foreach (var check in captures.Where(check => !check.Passed))
        {
            failures.Add($"{spec.Key}: {check.FileName} rows measured {check.MeasuredTop}..{check.MeasuredBottom}, " +
                $"expected {check.ExpectedTop}..{check.ExpectedBottom} (tolerance {check.Tolerance})");
        }

        foreach (var failure in failures)
        {
            reporter.Error(failure);
        }

        reporter.Info($"{spec.Key}: {captures.Count} pixel checks, {captures.Count(check => !check.Passed)} failed; captures in {Path.GetFullPath(outputDirectory)}.");
        return failures.Count > 0 ? 5 : 0;
    }

    private static string WarmupPath(string fileName) => Path.Combine(Path.GetTempPath(), $"sage-w3d-proof-warmup-{fileName}");

    private static string MeasurePath(string fileName) => Path.Combine(Path.GetTempPath(), $"sage-w3d-proof-measure-{fileName}");

    internal static float ToleranceFor(ScreenExtent extent)
    {
        return MathF.Max(ToleranceMinimumPixels, ToleranceFraction * (MathF.Floor(extent.MaxRow) - MathF.Floor(extent.MinRow)));
    }

    private static void AddUnitCheck(
        List<string> failures,
        List<string> report,
        string name,
        string key,
        (float Min, float Max) raw,
        ProofSubject subject)
    {
        var rawMin = raw.Min * MetersPerSourceUnit;
        var rawMax = raw.Max * MetersPerSourceUnit;
        var deltaMin = subject.AllBounds.Min.Z - rawMin;
        var deltaMax = subject.AllBounds.Max.Z - rawMax;
        var ok = MathF.Abs(deltaMin) <= UnitCheckTolerance && MathF.Abs(deltaMax) <= UnitCheckTolerance;
        report.Add($"  units-check {name} ({key}): raw-min-z={Fixed(raw.Min)} raw-max-z={Fixed(raw.Max)} source units " +
            $"materialized-min-z={Meters(subject.AllBounds.Min.Z)} m materialized-max-z={Meters(subject.AllBounds.Max.Z)} m " +
            $"delta-min={Meters(deltaMin)} m delta-max={Meters(deltaMax)} m result={(ok ? "pass" : "fail")}");
        if (!ok)
        {
            failures.Add($"{key} {name}: materialized Z extent differs from the raw W3D bind pose x {MetersPerSourceUnit.ToString("F4", CultureInfo.InvariantCulture)}.");
        }
    }

    /// <summary>
    /// Reads the bind-pose geometry of a materialized model and builds its bounds with and
    /// without the effect meshes. The materialized model is also cloned with the effect meshes hidden.
    /// </summary>
    private static ProofSubject MeasureSubject(Game game, string name, Model model, ImportedModel? imported)
    {
        var meshes = ReadBindPoseMeshes(game, model, imported);
        var all = meshes.SelectMany(mesh => mesh.Points).ToList();
        var solid = meshes.Where(mesh => !mesh.Effect).SelectMany(mesh => mesh.Points).ToList();
        if (solid.Count == 0)
        {
            throw new InvalidDataException($"'{name}' has no non-effect geometry.");
        }

        var measureModel = imported is null
            ? model
            : ImportedModelMaterializer.MaterializeModel(WithEffectsHidden(imported), game.AssetStore.LoadContext);
        var reference = StandaloneModelCapture.ComputeGeometryBounds(game, model, out _);
        var allBounds = AxisAlignedBoundingBox.CreateFromPoints(all);
        if ((allBounds.Min - reference.Min).Length() > 0.0001f || (allBounds.Max - reference.Max).Length() > 0.0001f)
        {
            throw new InvalidDataException($"'{name}': vertex readback bounds disagree with StandaloneModelCapture.ComputeGeometryBounds.");
        }

        return new ProofSubject(
            name,
            model,
            measureModel,
            imported,
            solid,
            all,
            AxisAlignedBoundingBox.CreateFromPoints(solid),
            allBounds,
            meshes.Where(mesh => mesh.Effect).Select(mesh => mesh.Name).ToList());
    }

    /// <summary>
    /// Model-space bind-pose vertices of every visible mesh, per sub-object. Mirrors the readback in
    /// StandaloneModelCapture.ComputeGeometryBounds, keeping the points and the effect flag.
    /// </summary>
    private static List<MeshPoints> ReadBindPoseMeshes(Game game, Model model, ImportedModel? imported)
    {
        var result = new List<MeshPoints>();
        var bones = model.BoneHierarchy.Bones;
        var worlds = new Matrix4x4[bones.Length];
        for (var i = 0; i < bones.Length; i++)
        {
            worlds[i] = bones[i].Transform.Matrix * (bones[i].Parent is { } parent ? worlds[parent.Index] : Matrix4x4.Identity);
        }

        for (var s = 0; s < model.SubObjects.Length; s++)
        {
            var subObject = model.SubObjects[s];
            if (subObject.RenderObject.Hidden || subObject.RenderObject is not ModelMesh mesh)
            {
                continue;
            }

            var effect = imported?.SubObjects[s].RenderObject is ImportedMesh importedMesh && IsEffectMesh(importedMesh);
            var device = game.GraphicsDevice;
            using var staging = device.ResourceFactory.CreateBuffer(new BufferDescription(mesh.VertexBuffer.SizeInBytes, BufferUsage.Staging));
            using var commands = device.ResourceFactory.CreateCommandList();
            commands.Begin();
            commands.CopyBuffer(mesh.VertexBuffer, 0, staging, 0, mesh.VertexBuffer.SizeInBytes);
            commands.End();
            device.SubmitCommands(commands);
            device.WaitForIdle();
            var vertices = device.Map<MeshShaderResources.MeshVertex.Basic>(staging, MapMode.Read);
            var points = new List<Vector3>();
            try
            {
                for (uint i = 0; i < vertices.Count; i++)
                {
                    var vertex = vertices[i];
                    points.Add(mesh.Skinned
                        ? Skin(vertex.Position0, vertex.BoneIndex0, vertex.BoneWeight0)
                            + Skin(vertex.Position1, vertex.BoneIndex1, vertex.BoneWeight1)
                            + Skin(vertex.Position0, vertex.BoneIndex2, vertex.BoneWeight2)
                            + Skin(vertex.Position0, vertex.BoneIndex3, vertex.BoneWeight3)
                        : Vector3.Transform(vertex.Position0, worlds[subObject.Bone.Index]));
                }
            }
            finally
            {
                device.Unmap(staging);
            }

            result.Add(new MeshPoints(subObject.Name, effect, points));

            Vector3 Skin(Vector3 position, uint index, float weight)
            {
                return weight == 0f ? Vector3.Zero : Vector3.Transform(position, bones[index].InverseBindMatrix * worlds[index]) * weight;
            }
        }

        if (result.Count == 0)
        {
            throw new InvalidDataException($"Model '{model.Name}' has no visible mesh geometry.");
        }

        return result;
    }

    /// <summary>Clone of an imported model with every additive effect mesh marked hidden (measurement only).</summary>
    internal static ImportedModel WithEffectsHidden(ImportedModel model)
    {
        var subObjects = new List<ImportedSubObject>();
        foreach (var subObject in model.SubObjects)
        {
            if (subObject.RenderObject is not ImportedMesh mesh)
            {
                subObjects.Add(subObject);
                continue;
            }

            var clone = new ImportedMesh(
                mesh.Vertices,
                mesh.Indices,
                mesh.BoundingBox,
                mesh.BoundingSphere,
                mesh.Hidden || IsEffectMesh(mesh),
                mesh.CameraOriented,
                mesh.HasHouseColor,
                mesh.IsSkinned,
                mesh.Materials,
                mesh.MeshParts,
                mesh.PrimitiveId,
                mesh.MorphTargetSets);
            subObjects.Add(new ImportedSubObject(subObject.FullName, subObject.DisplayName, subObject.ParentBoneIndex, clone));
        }

        return new ImportedModel(model.Name, model.Skeleton, subObjects, model.SkeletonOrigin, [.. model.EnabledFeatureGates]);
    }

    /// <summary>Long-lens camera: vertical FOV 8 degrees, widened only where the camera distance budget forces it.</summary>
    internal static LongLens CreateLongLens(AxisAlignedBoundingBox bounds, float orbit, float elevation)
    {
        var radius = (bounds.Max - bounds.Min).Length() * 0.5f;
        var distance = MathF.Min(FrameMargin * radius / MathF.Tan(LongLensFovRadians * 0.5f), CameraDistanceBudget - radius);
        var fov = 2f * MathF.Atan(FrameMargin * radius / distance);
        var near = distance - 1.05f * radius;
        if (near <= 0f || near >= ShadowFarDistance || distance + radius >= ShadowFarDistance)
        {
            throw new InvalidOperationException(
                $"Long-lens camera for a {radius.ToString("F2", CultureInfo.InvariantCulture)} unit radius needs near={near.ToString("F2", CultureInfo.InvariantCulture)} " +
                $"and far={(distance + radius).ToString("F2", CultureInfo.InvariantCulture)}; the far limit is {ShadowFarDistance.ToString("F2", CultureInfo.InvariantCulture)}.");
        }

        return new LongLens(new StandaloneCaptureCamera(orbit, elevation, distance, fov), near);
    }

    /// <summary>
    /// Camera view-projection as StandaloneModelCapture sets it: eye on the orbit sphere around the
    /// fitted centre, Z up, square viewport, vertical FOV from the capture camera.
    /// </summary>
    private static Matrix4x4 ViewProjectionOf(Vector3 target, StandaloneCaptureCamera camera)
    {
        var offset = new Vector3(
            MathF.Cos(camera.ElevationRadians) * MathF.Cos(camera.OrbitRadians),
            MathF.Cos(camera.ElevationRadians) * MathF.Sin(camera.OrbitRadians),
            MathF.Sin(camera.ElevationRadians)) * camera.Distance;
        var view = Matrix4x4.CreateLookAt(target + offset, target, Vector3.UnitZ);
        // Near and far do not change the Y row of a projected point, so fixed values are used.
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(camera.FieldOfViewRadians, 1f, 1f, 1000f);
        return view * projection;
    }

    /// <summary>Projects points through the viewport transform (row 0 at the top).</summary>
    internal static ScreenExtent ProjectExtent(IEnumerable<Vector3> points, Matrix4x4 viewProjection)
    {
        var minRow = float.MaxValue;
        var maxRow = float.MinValue;
        var minColumn = float.MaxValue;
        var maxColumn = float.MinValue;
        foreach (var point in points)
        {
            var clip = Vector4.Transform(new Vector4(point, 1f), viewProjection);
            var x = clip.X / clip.W;
            var y = clip.Y / clip.W;
            var column = (x * 0.5f + 0.5f) * CaptureSize;
            var row = (-y * 0.5f + 0.5f) * CaptureSize;
            minRow = MathF.Min(minRow, row);
            maxRow = MathF.Max(maxRow, row);
            minColumn = MathF.Min(minColumn, column);
            maxColumn = MathF.Max(maxColumn, column);
        }

        return new ScreenExtent(minRow, maxRow, minColumn, maxColumn);
    }

    /// <summary>
    /// Top and bottom pixel rows that differ from the clear colour within a column band, excluding
    /// the ground line colour. Returns -1 for both when no subject pixel is found.
    /// </summary>
    internal static (int Top, int Bottom) MeasureSilhouette(string path, int firstColumn, int lastColumn)
    {
        using var image = SixLabors.ImageSharp.Image.Load<PixelRgba>(path);
        var background = image[0, 0];
        var first = Math.Max(0, firstColumn);
        var last = Math.Min(image.Width - 1, lastColumn);
        var top = -1;
        var bottom = -1;
        for (var y = 0; y < image.Height; y++)
        {
            for (var x = first; x <= last; x++)
            {
                var pixel = image[x, y];
                if (IsGroundLine(pixel) || !Differs(pixel, background))
                {
                    continue;
                }

                if (top < 0)
                {
                    top = y;
                }

                bottom = y;
            }
        }

        return (top, bottom);
    }

    private static int MeasureGroundLineRow(string path)
    {
        using var image = SixLabors.ImageSharp.Image.Load<PixelRgba>(path);
        for (var y = 0; y < image.Height; y++)
        {
            if (IsGroundLine(image[0, y]))
            {
                return y;
            }
        }

        return -1;
    }

    private static bool IsGroundLine(PixelRgba pixel) => pixel.R == 230 && pixel.G == 230 && pixel.B == 230;

    private static bool Differs(PixelRgba pixel, PixelRgba background)
    {
        var dr = Math.Abs(pixel.R - background.R);
        var dg = Math.Abs(pixel.G - background.G);
        var db = Math.Abs(pixel.B - background.B);
        return Math.Max(dr, Math.Max(dg, db)) > 2;
    }

    /// <summary>
    /// Places subjects along Y with each model's Y extent separated by <paramref name="gap"/>,
    /// translated in Y only (origin Z stays on the ground), and centred on the origin.
    /// </summary>
    private static List<(ProofSubject Subject, Matrix4x4 World)> LayOutScale(IReadOnlyList<ProofSubject> subjects, float gap)
    {
        var offsets = new float[subjects.Count];
        var cursor = 0f;
        for (var i = 0; i < subjects.Count; i++)
        {
            offsets[i] = cursor - subjects[i].AllBounds.Min.Y;
            cursor += subjects[i].AllBounds.Max.Y - subjects[i].AllBounds.Min.Y + gap;
        }

        var total = cursor - gap;
        var result = new List<(ProofSubject, Matrix4x4)>();
        for (var i = 0; i < subjects.Count; i++)
        {
            result.Add((subjects[i], Matrix4x4.CreateTranslation(0f, offsets[i] - total * 0.5f, 0f)));
        }

        return result;
    }

    /// <summary>
    /// Per visible mesh: resolved families, fixed-function vertex material colours read from the W3D file,
    /// and the converter's own W3D200 fallback diagnostics for the file's shader materials.
    /// </summary>
    private static List<string> DescribeMeshes(FileSystem fileSystem, IPathResolver resolver, string name, ImportedModel imported)
    {
        var file = LoadW3d(fileSystem, resolver, name);
        var raw = new Dictionary<string, W3dMesh>(StringComparer.OrdinalIgnoreCase);
        foreach (var mesh in file.RenderableObjects.OfType<W3dMesh>())
        {
            raw.TryAdd(mesh.Header.MeshName, mesh);
        }

        var lines = new List<string>();
        foreach (var subObject in imported.SubObjects)
        {
            if (subObject.RenderObject is not ImportedMesh mesh)
            {
                continue;
            }

            var families = mesh.Materials.Select(material => material.ShaderFamily).Distinct(StringComparer.Ordinal).ToList();
            lines.Add($"  mesh {subObject.DisplayName}: family={string.Join("+", families)} materials={mesh.Materials.Count}");
            if (!raw.TryGetValue(subObject.DisplayName, out var w3dMesh))
            {
                throw new InvalidDataException($"'{name}': imported mesh '{subObject.DisplayName}' has no raw W3D mesh.");
            }

            if (families.Contains(ImportedMaterial.FixedFunctionFamily))
            {
                var ids = w3dMesh.MaterialPasses
                    .SelectMany(pass => pass.VertexMaterialIds?.Items ?? Array.Empty<uint>())
                    .Distinct()
                    .OrderBy(id => id)
                    .ToList();
                foreach (var id in ids)
                {
                    var info = w3dMesh.VertexMaterials!.Items[(int)id].Info;
                    lines.Add($"    vertex-material {id}: ambient={Colour(info.Ambient.ToVector3())} diffuse={Colour(info.Diffuse.ToVector3())}");
                }
            }

            foreach (var diagnostic in W3dMaterialConverter.Convert(w3dMesh).Diagnostics)
            {
                lines.Add($"  {diagnostic}");
            }
        }

        return lines;
    }

    private static string Colour(Vector3 value)
    {
        return $"({Fixed(value.X)},{Fixed(value.Y)},{Fixed(value.Z)})";
    }

    internal static string CheckLine(Check check)
    {
        return $"capture {check.FileName} ({check.View}): expected-rows={Row(check.ExpectedTop)}..{Row(check.ExpectedBottom)} " +
            $"measured-rows={check.MeasuredTop}..{check.MeasuredBottom} tolerance={Fixed(check.Tolerance)} px " +
            $"result={(check.Passed ? "pass" : "fail")}";
    }

    /// <summary>
    /// Format of each texture property's plain-role binding. Under a linear host every texture property
    /// except NormalMap must be an sRGB format: the engine's on-demand loader decodes colour textures as sRGB
    /// there. NormalMap is looked up under the data role and must be bound and non-sRGB.
    /// </summary>
    private static string BoundFormats(
        Game game,
        ProofSubject subject,
        bool linearHost,
        List<string> failures,
        string key)
    {
        var entries = new List<string>();
        var seen = new HashSet<(string Property, string Texture)>();
        foreach (var (property, textureName) in TexturePropertiesOf(subject.Imported!))
        {
            if (!seen.Add((property, textureName)))
            {
                continue;
            }

            var isNormalMap = property == "NormalMap";
            var role = isNormalMap ? OnDemandTextureLoader.DataRole : string.Empty;
            var format = game.AssetStore.Textures.FindLoaded(textureName, role)?.Texture.Format.ToString() ?? "unbound";
            entries.Add(isNormalMap ? $"{property} {textureName}[data]={format}" : $"{property} {textureName}={format}");
            if (isNormalMap)
            {
                if (format == "unbound" || format.EndsWith("_SRgb", StringComparison.Ordinal))
                {
                    failures.Add($"{key} {subject.Name}: normal map '{textureName}' (data role) is {format}; expected a non-sRGB format.");
                }
            }
            else if (linearHost && !format.EndsWith("_SRgb", StringComparison.Ordinal))
            {
                failures.Add($"{key} {subject.Name}: texture '{textureName}' ({property}) is bound as {format} under a linear host; expected an sRGB format.");
            }
        }

        return entries.Count == 0 ? "none" : string.Join("; ", entries);
    }

    private static IEnumerable<(string Property, string Texture)> TexturePropertiesOf(ImportedModel model)
    {
        foreach (var mesh in MeshesOf(model))
        {
            foreach (var material in mesh.Materials)
            {
                foreach (var property in material.Properties)
                {
                    if (property.Kind == ImportedMaterialPropertyKind.TextureName)
                    {
                        yield return (property.Name, property.TextureName);
                    }
                }
            }
        }
    }

    private static IEnumerable<ImportedMesh> MeshesOf(ImportedModel model)
    {
        foreach (var subObject in model.SubObjects)
        {
            if (subObject.RenderObject is ImportedMesh mesh)
            {
                yield return mesh;
            }
        }
    }

    private static string Source(float metres) => (metres / MetersPerSourceUnit).ToString("F4", CultureInfo.InvariantCulture);

    private static string Meters(float metres) => metres.ToString("F4", CultureInfo.InvariantCulture);

    private static string Fixed(float value) => value.ToString("F4", CultureInfo.InvariantCulture);

    private static string Ratio(float height, float rangerHeight) => (height / rangerHeight).ToString("F4", CultureInfo.InvariantCulture);

    private static string Row(float row) => row.ToString("F0", CultureInfo.InvariantCulture);
}
