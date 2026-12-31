using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Warscape;
using Panopticon.Content.Loaders;
using Panopticon.Data;
using Panopticon.Graphics;
using Panopticon.Mathematics;
using Panopticon.Settings;
using Clip = Panopticon.Tools.TestHarness.WarscapeAnimatedProof.Clip;

namespace Panopticon.Tools.TestHarness;

/// <summary>
/// Opt-in headless proof that the composed soldiers show their attached equipment (OP #1325). Shared by the EMPIRE and
/// NAPOLEON adapters. Output: <c>artifacts/proofs/c13f/&lt;stamp&gt;-&lt;title&gt;/</c> with <c>c13f-&lt;stamp&gt;-&lt;title&gt;-&lt;subject&gt;</c>
/// stills and GIFs, one <c>items.tsv</c> per run, and <c>hashes.tsv</c>. Each topic runs in a fresh <see cref="Game"/>.
/// </summary>
/// <remarks>
/// The orbit convention is the one <see cref="WarscapeAnimatedProof"/> uses: the camera sits at the orbit angle around the
/// subject, and the soldier faces +X (orbit 0 is the front), so +Y is the soldier's left and -Y its right.
/// </remarks>
internal static class WarscapeEquipmentProof
{
    internal const string FilePrefix = "c13f";
    internal const string OutputRoot = "c13f";
    internal const string ItemsFileName = "items.tsv";

    private const float FieldOfViewRadians = 0.45f;
    private const float FrontOrbit = 0f;
    private const float LeftOrbit = MathF.PI / 2f;
    private const float RightOrbit = -MathF.PI / 2f;
    private const float RearOrbit = MathF.PI;
    private const float RearThreeQuarterOrbit = 3f * MathF.PI / 4f;
    private const float ItemElevation = 0.1f;
    private const float SquadElevation = 0.2f;
    private const float SingleFigureFraction = 0.6f;
    private const int SingleSize = 1024;
    private const int SquadWidth = 2048;
    private const int SquadHeight = 768;
    private const int MinimumSquadPixels = 250;
    private const int SquadSize = 6;
    private const int SquadFiles = 3;
    private const int MinimumSquadDistinctSignatures = 3;
    private const float RankSpacingMetres = 1.6f;
    private const float FileSpacingMetres = 1.2f;
    private const float ItemExpansionMetres = 0.25f;
    private const float SquadMarchTime = 0.5f;
    private const float OriginFeetToleranceMetres = 0.05f;
    private const float PointDegenerate = 1e-12f;

    private static readonly float Scale = WarscapeStaticProofScenario.MetreCalibration;

    /// <summary>One title's inputs: slug and labels, the data and other-title variables, the unit and seed, and the composer.</summary>
    internal sealed record EquipmentProofTitle(
        string Slug,
        string Label,
        string DataVariable,
        string OtherVariable,
        string Unit,
        int Seed,
        Func<WarscapeAnimatedProof.Session, ExternalImportDiagnostics, int, EquipmentFigure> Compose);

    /// <summary>
    /// One composed soldier from a title adapter. <see cref="Weapon"/> is null without a primary weapon. <see cref="Picks"/>
    /// holds every equipment pick of the theme, attached or not, in the composer's order.
    /// </summary>
    internal sealed record EquipmentFigure(
        WarscapeAnimatedProof.ProofFigure Figure,
        EquipmentWeapon? Weapon,
        IReadOnlyList<WarscapeEquipmentPick> Picks);

    /// <summary>The primary weapon: the theme slot, the item name, the sub-object name it is attached under, the record or part, and its bone.</summary>
    internal sealed record EquipmentWeapon(string Slot, string Item, string SubObjectName, string Record, uint Bone);

    /// <summary>
    /// One attached item in the soldier's sub-object order. <see cref="SubObjectIndex"/> indexes the model's sub-objects.
    /// </summary>
    internal sealed record EquipmentItem(string Slot, string Item, string Record, uint Bone, bool Weapon, int SubObjectIndex, string Diffuse);

    /// <summary>A composed soldier after checks: the figure, its materialized runtime model, its items, and its body count.</summary>
    private sealed record Composed(WarscapeAnimatedProof.ProofFigure Figure, Model Runtime, IReadOnlyList<EquipmentItem> Items, int BodyCount);

    /// <summary>Run settings shared by every topic.</summary>
    private sealed record ProofRun(
        GameInstallation Installation,
        TestHarnessConfig Config,
        string DataDirectory,
        string OutputDirectory,
        string Stamp,
        ITestHarnessReporter Reporter,
        EquipmentProofTitle Title,
        List<string> Hashes);

    /// <summary>
    /// Runs every topic for one title. Returns 0 when every check passes, 1 for a setup error, and 5 when a check fails.
    /// Refuses to overwrite an existing output directory.
    /// </summary>
    internal static int Run(GameInstallation installation, TestHarnessConfig config, ITestHarnessReporter reporter, EquipmentProofTitle title)
    {
        ArgumentNullException.ThrowIfNull(installation);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(reporter);
        ArgumentNullException.ThrowIfNull(title);

        string? root = Environment.GetEnvironmentVariable(title.DataVariable);
        if (string.IsNullOrWhiteSpace(root))
        {
            reporter.Error($"Set {title.DataVariable} to the {title.Label} install root with a data directory.");
            return 1;
        }

        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(title.OtherVariable)))
        {
            reporter.Error($"Unset {title.OtherVariable}; this proof runs {title.Label} only.");
            return 1;
        }

        string dataDirectory = Path.Combine(root, "data");
        if (!Directory.Exists(dataDirectory))
        {
            reporter.Error($"{title.DataVariable}: no data directory at '{dataDirectory}'.");
            return 1;
        }

        string stamp = DateTime.Now.ToString("yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture);
        string outputDirectory = Path.Combine("artifacts", "proofs", OutputRoot, $"{stamp}-{title.Slug}");
        if (Directory.Exists(outputDirectory))
        {
            reporter.Error($"Output directory '{outputDirectory}' already exists; refusing to overwrite.");
            return 1;
        }

        Directory.CreateDirectory(outputDirectory);
        var run = new ProofRun(
            installation,
            config,
            dataDirectory,
            outputDirectory,
            stamp,
            reporter,
            title,
            new List<string> { "topic\tfile\tsha256" });
        reporter.Info($"c13f {title.Label} run {stamp}: unit {title.Unit}, seed {title.Seed}, figure scale {Scale:0.000} (MetreCalibration).");

        var items = new List<EquipmentItem>();
        var failures = 0;
        failures += Guard("items", () => ItemsTable(run, items), reporter);
        failures += Guard("bind-front", () => BindStill(run, "bind-front", FrontOrbit), reporter);
        failures += Guard("bind-left", () => BindStill(run, "bind-left", LeftOrbit), reporter);
        failures += Guard("bind-right", () => BindStill(run, "bind-right", RightOrbit), reporter);
        failures += Guard("bind-back", () => BindStill(run, "bind-back", RearOrbit), reporter);
        for (var ordinal = 0; ordinal < items.Count; ordinal++)
        {
            EquipmentItem item = items[ordinal];
            if (item.Weapon)
            {
                continue;
            }

            var closeUpOrdinal = ordinal;
            failures += Guard($"item {closeUpOrdinal} {item.Item}", () => ItemCloseUp(run, items, closeUpOrdinal), reporter);
        }

        failures += Guard("idle-rear", () => ClipTopic(run, "idle-rear", idle: true, RearThreeQuarterOrbit), reporter);
        failures += Guard("march-rear", () => ClipTopic(run, "march-rear", idle: false, RearThreeQuarterOrbit), reporter);
        failures += Guard("squad-rear", () => SquadRear(run), reporter);

        File.WriteAllLines(Path.Combine(outputDirectory, "hashes.tsv"), run.Hashes);
        reporter.Info($"c13f {title.Label} run {stamp}: {failures} failed check(s); outputs in '{outputDirectory}'.");
        return failures == 0 ? 0 : 5;
    }

    // ---- topics -----------------------------------------------------------------------------------------------------

    /// <summary>Writes the items table for soldier 0 and fills <paramref name="items"/> with its attached items.</summary>
    private static int ItemsTable(ProofRun run, List<EquipmentItem> items)
    {
        using var session = new WarscapeAnimatedProof.Session(run.Installation, run.Config, run.DataDirectory);
        var diagnostics = new ExternalImportDiagnostics();
        var failures = 0;
        Composed? soldier = ComposeChecked(session, run.Title, diagnostics, 0, run.Reporter, ref failures, logLeftOff: true);
        if (soldier is null)
        {
            return failures + 1;
        }

        Clip? idle = LoadBound(session, soldier.Figure, soldier.Figure.IdlePath, selectIdle: true, run.Reporter, ref failures);
        Clip? march = LoadBound(session, soldier.Figure, soldier.Figure.MarchPath, selectIdle: false, run.Reporter, ref failures);
        if (idle is null || march is null)
        {
            return failures + 1;
        }

        Matrix4x4 world = Matrix4x4.CreateScale(Scale);
        var bindSubject = new WarscapeAnimatedProof.Subject("soldier", soldier.Runtime, soldier.Figure.Model, null, world);
        var idleSubject = new WarscapeAnimatedProof.Subject("soldier", soldier.Runtime, soldier.Figure.Model, idle.Runtime, world);
        var marchSubject = new WarscapeAnimatedProof.Subject("soldier", soldier.Runtime, soldier.Figure.Model, march.Runtime, world);
        var bindFrames = new List<Vector3[][]> { WarscapeAnimatedProof.SubObjectPoints(session, bindSubject, 0f) };
        var idleFrames = idle.Times.Select(t => WarscapeAnimatedProof.SubObjectPoints(session, idleSubject, t)).ToList();
        var marchFrames = march.Times.Select(t => WarscapeAnimatedProof.SubObjectPoints(session, marchSubject, t)).ToList();

        var lines = new List<string>
        {
            "name\tslot\tbone\trecord_or_part\tdiffuse\tbind_nearest_src_m\tbind_furthest_src_m\tidle_nearest_src_m\tidle_furthest_src_m\tmarch_nearest_src_m\tmarch_furthest_src_m",
        };
        foreach (EquipmentItem item in soldier.Items)
        {
            var bind = Distances(soldier.Figure.Model, soldier.BodyCount, item.SubObjectIndex, bindFrames);
            var idleDistance = Distances(soldier.Figure.Model, soldier.BodyCount, item.SubObjectIndex, idleFrames);
            var marchDistance = Distances(soldier.Figure.Model, soldier.BodyCount, item.SubObjectIndex, marchFrames);
            lines.Add(string.Join(
                "\t",
                item.Item,
                item.Slot,
                item.Bone.ToString(CultureInfo.InvariantCulture),
                item.Record,
                item.Diffuse,
                Fmt(bind.Nearest),
                Fmt(bind.Furthest),
                Fmt(idleDistance.Nearest),
                Fmt(idleDistance.Furthest),
                Fmt(marchDistance.Nearest),
                Fmt(marchDistance.Furthest)));
            run.Reporter.Info(
                $"items: '{item.Item}' slot '{item.Slot}' bone {item.Bone} record '{item.Record}': bind {Fmt(bind.Nearest)} to {Fmt(bind.Furthest)}, " +
                $"idle {Fmt(idleDistance.Nearest)} to {Fmt(idleDistance.Furthest)}, march {Fmt(marchDistance.Nearest)} to {Fmt(marchDistance.Furthest)} source m.");
        }

        var path = Path.Combine(run.OutputDirectory, ItemsFileName);
        File.WriteAllLines(path, lines);
        run.Hashes.Add($"items\t{ItemsFileName}\t{WarscapeAnimatedProof.Sha256(path)}");
        items.AddRange(soldier.Items);
        return failures;
    }

    /// <summary>A bind-pose still of the whole figure from one orbit.</summary>
    private static int BindStill(ProofRun run, string slug, float orbit)
    {
        using var session = new WarscapeAnimatedProof.Session(run.Installation, run.Config, run.DataDirectory);
        var diagnostics = new ExternalImportDiagnostics();
        var failures = 0;
        Composed? soldier = ComposeChecked(session, run.Title, diagnostics, 0, run.Reporter, ref failures, logLeftOff: false);
        if (soldier is null)
        {
            return failures + 1;
        }

        var subject = new WarscapeAnimatedProof.Subject("soldier", soldier.Runtime, soldier.Figure.Model, null, Matrix4x4.CreateScale(Scale));
        var topic = new WarscapeAnimatedProof.Topic(
            slug,
            false,
            [subject],
            [0f],
            orbit,
            0f,
            FieldOfViewRadians,
            SingleSize,
            SingleSize,
            MinimumFigure(SingleSize),
            GroundComparison: true);
        return failures + WarscapeAnimatedProof.RunTopic(session, topic, run.OutputDirectory, run.Title.Slug, run.Stamp, Scale, run.Reporter, run.Hashes, FilePrefix);
    }

    /// <summary>
    /// A close-up still of one attached non-primary item at idle t=0. The camera sits on the side of the body that the item
    /// posed centroid lies toward, measured from the posed body centre. The frame fits the item's posed bounds plus a margin.
    /// </summary>
    private static int ItemCloseUp(ProofRun run, IReadOnlyList<EquipmentItem> items, int ordinal)
    {
        EquipmentItem item = items[ordinal];
        using var session = new WarscapeAnimatedProof.Session(run.Installation, run.Config, run.DataDirectory);
        var diagnostics = new ExternalImportDiagnostics();
        var failures = 0;
        Composed? soldier = ComposeChecked(session, run.Title, diagnostics, 0, run.Reporter, ref failures, logLeftOff: false);
        if (soldier is null)
        {
            return failures + 1;
        }

        if (soldier.Items.Count <= ordinal || soldier.Items[ordinal].Record != item.Record || soldier.Items[ordinal].SubObjectIndex != item.SubObjectIndex)
        {
            run.Reporter.Error($"{item.Item}: the close-up composition does not match the items table.");
            return failures + 1;
        }

        Clip? idle = LoadBound(session, soldier.Figure, soldier.Figure.IdlePath, selectIdle: true, run.Reporter, ref failures);
        if (idle is null)
        {
            return failures + 1;
        }

        var subject = new WarscapeAnimatedProof.Subject("soldier", soldier.Runtime, soldier.Figure.Model, idle.Runtime, Matrix4x4.CreateScale(Scale));
        Vector3[][] parts = WarscapeAnimatedProof.SubObjectPoints(session, subject, 0f);
        var bodyPoints = parts.Take(soldier.BodyCount).SelectMany(part => part).ToList();
        var itemPoints = parts[item.SubObjectIndex];
        if (bodyPoints.Count == 0 || itemPoints.Length == 0)
        {
            run.Reporter.Error($"{item.Item}: no posed body or item points for the close-up.");
            return failures + 1;
        }

        AxisAlignedBoundingBox bodyBox = AxisAlignedBoundingBox.CreateFromPoints(bodyPoints);
        Vector3 bodyCentre = (bodyBox.Min + bodyBox.Max) / 2f;
        Vector3 itemCentroid = Centroid(itemPoints);
        Vector3 outward = itemCentroid - bodyCentre;
        var orbit = MathF.Atan2(outward.Y, outward.X);
        AxisAlignedBoundingBox itemBox = AxisAlignedBoundingBox.CreateFromPoints(itemPoints);
        Vector3 margin = new Vector3(ItemExpansionMetres * Scale);
        var fit = new AxisAlignedBoundingBox(itemBox.Min - margin, itemBox.Max + margin);
        var sub = soldier.Figure.Model.SubObjects[item.SubObjectIndex];
        run.Reporter.Info(
            $"close-up '{item.Item}': orbit {orbit:0.0000} rad from posed body centre {Fmt(bodyCentre)} toward item centroid {Fmt(itemCentroid)}.");

        var topic = new WarscapeAnimatedProof.Topic(
            $"item-{ordinal:00}-{Slug(item.Item)}",
            false,
            [subject],
            [0f],
            orbit,
            ItemElevation,
            FieldOfViewRadians,
            SingleSize,
            SingleSize,
            0,
            GroundComparison: true,
            CheckFilter: part => ReferenceEquals(part, sub),
            FitBox: fit,
            CutAllowed: true);
        return failures + WarscapeAnimatedProof.RunTopic(session, topic, run.OutputDirectory, run.Title.Slug, run.Stamp, Scale, run.Reporter, run.Hashes, FilePrefix);
    }

    /// <summary>A rear three-quarter GIF of the idle or march clip.</summary>
    private static int ClipTopic(ProofRun run, string slug, bool idle, float orbit)
    {
        using var session = new WarscapeAnimatedProof.Session(run.Installation, run.Config, run.DataDirectory);
        var diagnostics = new ExternalImportDiagnostics();
        var failures = 0;
        Composed? soldier = ComposeChecked(session, run.Title, diagnostics, 0, run.Reporter, ref failures, logLeftOff: false);
        if (soldier is null)
        {
            return failures + 1;
        }

        Clip? clip = LoadBound(session, soldier.Figure, idle ? soldier.Figure.IdlePath : soldier.Figure.MarchPath, idle, run.Reporter, ref failures);
        if (clip is null)
        {
            return failures + 1;
        }

        var subject = new WarscapeAnimatedProof.Subject("soldier", soldier.Runtime, soldier.Figure.Model, clip.Runtime, Matrix4x4.CreateScale(Scale));
        var topic = new WarscapeAnimatedProof.Topic(
            slug,
            true,
            [subject],
            clip.Times,
            orbit,
            0f,
            FieldOfViewRadians,
            SingleSize,
            SingleSize,
            idle ? MinimumFigure(SingleSize) : 0,
            GroundComparison: true);
        return failures + WarscapeAnimatedProof.RunTopic(session, topic, run.OutputDirectory, run.Title.Slug, run.Stamp, Scale, run.Reporter, run.Hashes, FilePrefix);
    }

    /// <summary>Six soldiers in two ranks of three, marching at t=0.5 s, from the rear three-quarter orbit.</summary>
    private static int SquadRear(ProofRun run)
    {
        using var session = new WarscapeAnimatedProof.Session(run.Installation, run.Config, run.DataDirectory);
        var diagnostics = new ExternalImportDiagnostics();
        var failures = 0;
        var soldiers = new List<Composed>(SquadSize);
        for (var index = 0; index < SquadSize; index++)
        {
            Composed? soldier = ComposeChecked(session, run.Title, diagnostics, index, run.Reporter, ref failures, logLeftOff: false);
            if (soldier is null)
            {
                return failures + 1;
            }

            soldiers.Add(soldier);
        }

        var signatures = soldiers.Select(soldier => soldier.Figure.Signature).Distinct(StringComparer.Ordinal).Count();
        run.Reporter.Info($"squad: {signatures} distinct pick signature(s) across soldiers 0 to {SquadSize - 1}.");
        if (signatures < MinimumSquadDistinctSignatures)
        {
            run.Reporter.Error($"squad: fewer than {MinimumSquadDistinctSignatures} distinct pick signatures.");
            failures++;
        }

        Clip? march = LoadBound(session, soldiers[0].Figure, soldiers[0].Figure.MarchPath, selectIdle: false, run.Reporter, ref failures);
        if (march is null)
        {
            return failures + 1;
        }

        var subjects = new List<WarscapeAnimatedProof.Subject>(SquadSize);
        for (var index = 0; index < SquadSize; index++)
        {
            var rank = index / SquadFiles;
            var file = index % SquadFiles;
            var translation = new Vector3(
                rank * RankSpacingMetres * Scale,
                (file - (SquadFiles - 1) / 2f) * FileSpacingMetres * Scale,
                0f);
            Matrix4x4 world = Matrix4x4.CreateScale(Scale) * Matrix4x4.CreateTranslation(translation);
            subjects.Add(new WarscapeAnimatedProof.Subject(
                $"soldier {index}",
                soldiers[index].Runtime,
                soldiers[index].Figure.Model,
                march.Runtime,
                world));
        }

        var topic = new WarscapeAnimatedProof.Topic(
            "squad-rear",
            false,
            subjects,
            [SquadMarchTime],
            RearThreeQuarterOrbit,
            SquadElevation,
            FieldOfViewRadians,
            SquadWidth,
            SquadHeight,
            MinimumSquadPixels,
            GroundComparison: true);
        return failures + WarscapeAnimatedProof.RunTopic(session, topic, run.OutputDirectory, run.Title.Slug, run.Stamp, Scale, run.Reporter, run.Hashes, FilePrefix);
    }

    // ---- composition and checks -------------------------------------------------------------------------------------

    /// <summary>
    /// Composes one soldier through the title adapter (weapon and equipment on), logs its picks, attached items, and left-off
    /// entries, checks textures and feet, derives the items, and materializes it. Returns null after a failure is counted.
    /// </summary>
    private static Composed? ComposeChecked(
        WarscapeAnimatedProof.Session session,
        EquipmentProofTitle title,
        ExternalImportDiagnostics diagnostics,
        int index,
        ITestHarnessReporter reporter,
        ref int failures,
        bool logLeftOff)
    {
        var diagnosticsBefore = diagnostics.Entries.Count;
        EquipmentFigure composed;
        try
        {
            composed = title.Compose(session, diagnostics, index);
        }
        catch (Exception exception) when (exception is InvalidDataException or NotSupportedException)
        {
            reporter.Error($"soldier {index}: composition failed: {exception.Message}");
            failures++;
            return null;
        }

        WarscapeAnimatedProof.ProofFigure figure = composed.Figure;
        foreach (string line in figure.PickLines)
        {
            reporter.Info($"soldier {index}: {line}");
        }

        reporter.Info($"soldier {index}: {figure.WeaponLine}");
        for (var i = diagnosticsBefore; i < diagnostics.Entries.Count; i++)
        {
            ExternalImportDiagnostic entry = diagnostics.Entries[i];
            reporter.Info($"soldier {index}: composer diagnostic {entry.Status} '{entry.Reason}' slot '{entry.Slot ?? "-"}'.");
            if (entry.Reason is "missing_texture" or "unsupported_dds")
            {
                reporter.Error($"soldier {index}: texture diagnostic '{entry.Reason}' at '{entry.Slot ?? "-"}'.");
                failures++;
            }
        }

        failures += WarscapeAnimatedProof.CheckTextures(session, figure, index, reporter);

        IReadOnlyList<EquipmentItem> items;
        int bodyCount;
        try
        {
            (items, bodyCount) = DeriveItems(composed);
        }
        catch (InvalidDataException exception)
        {
            reporter.Error($"soldier {index}: items do not match the model: {exception.Message}");
            failures++;
            return null;
        }

        foreach (EquipmentItem item in items)
        {
            reporter.Info(
                $"soldier {index}: attached {(item.Weapon ? "weapon" : "equipment")} '{item.Item}' slot '{item.Slot}' record '{item.Record}' bone {item.Bone} " +
                $"sub-object {item.SubObjectIndex} diffuse '{item.Diffuse}'.");
        }

        if (logLeftOff)
        {
            foreach (WarscapeEquipmentPick pick in composed.Picks.Where(pick => !pick.Attached))
            {
                reporter.Info(
                    $"left off: slot '{pick.Slot}' item '{pick.Item}' record/part '{pick.Name ?? "none"}' bone {pick.Bone?.ToString(CultureInfo.InvariantCulture) ?? "none"}: {pick.Reason}.");
            }

            foreach (string slot in ThemeSlotsNamingNothing(figure.Binding))
            {
                reporter.Info($"theme slot '{slot}' names no item.");
            }
        }

        var feet = figure.Model.SubObjects
            .Take(bodyCount)
            .Select(sub => sub.RenderObject)
            .OfType<ImportedMesh>()
            .SelectMany(mesh => mesh.Vertices.Select(vertex => vertex.Position))
            .ToList();
        var lowest = AxisAlignedBoundingBox.CreateFromPoints(feet).Min.Z;
        if (MathF.Abs(lowest) > OriginFeetToleranceMetres)
        {
            reporter.Error($"soldier {index}: lowest body vertex {lowest:0.000} from its origin (tolerance {OriginFeetToleranceMetres:0.00}).");
            failures++;
        }

        Model runtime = ImportedModelMaterializer.MaterializeModel(figure.Model, session.Context);
        return new Composed(figure, runtime, items, bodyCount);
    }

    /// <summary>
    /// The attached items and the body count. Sub-objects are the body, then the weapon when attached, then each attached
    /// equipment pick in order. Each attached sub-object must carry the expected name.
    /// </summary>
    private static (IReadOnlyList<EquipmentItem> Items, int BodyCount) DeriveItems(EquipmentFigure composed)
    {
        WarscapeAnimatedProof.ProofFigure figure = composed.Figure;
        List<WarscapeEquipmentPick> attached = composed.Picks.Where(pick => pick.Attached).ToList();
        var expected = attached.Count + (composed.Weapon is null ? 0 : 1);
        var total = figure.Model.SubObjects.Count;
        var bodyCount = total - expected;
        if (bodyCount < 0)
        {
            throw new InvalidDataException($"{total} sub-objects cannot hold {expected} attached items.");
        }

        var items = new List<EquipmentItem>(expected);
        var index = bodyCount;
        if (composed.Weapon is { } weapon)
        {
            items.Add(new EquipmentItem(
                weapon.Slot,
                weapon.Item,
                weapon.Record,
                weapon.Bone,
                true,
                index,
                DiffuseOf(RequireSub(figure, index, weapon.SubObjectName))));
            index++;
        }

        foreach (WarscapeEquipmentPick pick in attached)
        {
            var name = pick.Name ?? throw new InvalidDataException($"attached item '{pick.Item}' has no record.");
            var bone = pick.Bone ?? throw new InvalidDataException($"attached item '{pick.Item}' has no bone.");
            items.Add(new EquipmentItem(
                pick.Slot,
                pick.Item,
                name,
                bone,
                false,
                index,
                DiffuseOf(RequireSub(figure, index, name))));
            index++;
        }

        return (items, bodyCount);
    }

    private static ImportedSubObject RequireSub(WarscapeAnimatedProof.ProofFigure figure, int index, string expectedName)
    {
        ImportedSubObject sub = figure.Model.SubObjects[index];
        if (!string.Equals(sub.DisplayName, expectedName, StringComparison.Ordinal))
        {
            throw new InvalidDataException($"sub-object {index} is '{sub.DisplayName}', expected '{expectedName}'.");
        }

        return sub;
    }

    private static string DiffuseOf(ImportedSubObject sub)
    {
        if (sub.RenderObject is not ImportedMesh mesh)
        {
            return "none";
        }

        return mesh.Materials
            .SelectMany(material => material.Properties)
            .FirstOrDefault(property => property.Name == WarscapeMaterialConverter.DiffusePropertyName
                && property.Kind == ImportedMaterialPropertyKind.TextureName)
            ?.TextureName ?? "none";
    }

    /// <summary>Theme slots with no item names. The primary weapon slot is reported like any other.</summary>
    private static IEnumerable<string> ThemeSlotsNamingNothing(WarscapeUnitBinding binding)
    {
        return binding.Equipment
            .Where(slot => slot.ItemNames.Count == 0)
            .Select(slot => slot.Slot);
    }

    /// <summary>Loads the bound clip after checking that the binding names the expected pack path.</summary>
    private static Clip? LoadBound(
        WarscapeAnimatedProof.Session session,
        WarscapeAnimatedProof.ProofFigure figure,
        string expectedPath,
        bool selectIdle,
        ITestHarnessReporter reporter,
        ref int failures)
    {
        ClipSlotBinding slot = selectIdle ? figure.Binding.Idle : figure.Binding.March;
        if (slot.Variants.Count == 0 || !string.Equals(slot.Variants[0].File.Path, expectedPath, StringComparison.OrdinalIgnoreCase))
        {
            var bound = slot.Variants.Count == 0 ? "none" : slot.Variants[0].File.Path;
            reporter.Error($"bound clip is '{bound}', expected '{expectedPath}'.");
            failures++;
            return null;
        }

        return WarscapeAnimatedProof.LoadClip(session, figure.Model.Skeleton, expectedPath, reporter, ref failures);
    }

    // ---- distances --------------------------------------------------------------------------------------------------

    /// <summary>
    /// Nearest and furthest distance, in source metres, from every vertex of one attached sub-object to the closest point on
    /// any body triangle, over every frame. The body is the sub-objects below <paramref name="bodyCount"/>.
    /// </summary>
    internal static (float Nearest, float Furthest) Distances(
        ImportedModel model,
        int bodyCount,
        int itemIndex,
        IReadOnlyList<Vector3[][]> frames)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(frames);

        var nearest = float.MaxValue;
        var furthest = 0f;
        foreach (Vector3[][] frame in frames)
        {
            var body = TriangleSoup.Build(model, bodyCount, frame);
            foreach (Vector3 vertex in frame[itemIndex])
            {
                var distance = body.Distance(vertex);
                nearest = MathF.Min(nearest, distance);
                furthest = MathF.Max(furthest, distance);
            }
        }

        if (nearest == float.MaxValue)
        {
            throw new InvalidDataException($"attached sub-object {itemIndex} has no vertices in any frame.");
        }

        return (nearest / Scale, furthest / Scale);
    }

    /// <summary>Body triangles of one frame in world space, with per-triangle bounds for pruning.</summary>
    private sealed class TriangleSoup
    {
        private readonly Vector3[] _corners;
        private readonly Vector3[] _mins;
        private readonly Vector3[] _maxs;

        private TriangleSoup(Vector3[] corners, Vector3[] mins, Vector3[] maxs)
        {
            _corners = corners;
            _mins = mins;
            _maxs = maxs;
        }

        public static TriangleSoup Build(ImportedModel model, int bodyCount, Vector3[][] frame)
        {
            var corners = new List<Vector3>();
            for (var k = 0; k < bodyCount; k++)
            {
                if (model.SubObjects[k].RenderObject is not ImportedMesh mesh || frame[k].Length != mesh.Vertices.Count)
                {
                    continue;
                }

                for (var t = 0; t + 2 < mesh.Indices.Count; t += 3)
                {
                    corners.Add(frame[k][mesh.Indices[t]]);
                    corners.Add(frame[k][mesh.Indices[t + 1]]);
                    corners.Add(frame[k][mesh.Indices[t + 2]]);
                }
            }

            if (corners.Count == 0)
            {
                throw new InvalidDataException("the body has no triangles.");
            }

            var triangles = corners.Count / 3;
            var mins = new Vector3[triangles];
            var maxs = new Vector3[triangles];
            for (var t = 0; t < triangles; t++)
            {
                Vector3 a = corners[3 * t];
                Vector3 b = corners[3 * t + 1];
                Vector3 c = corners[3 * t + 2];
                mins[t] = Vector3.Min(a, Vector3.Min(b, c));
                maxs[t] = Vector3.Max(a, Vector3.Max(b, c));
            }

            return new TriangleSoup(corners.ToArray(), mins, maxs);
        }

        /// <summary>Distance from a point to the closest point on any triangle. Exact: bounds only skip triangles that cannot win.</summary>
        public float Distance(Vector3 point)
        {
            var best = float.MaxValue;
            for (var t = 0; t < _mins.Length; t++)
            {
                if (BoxDistanceSquared(point, _mins[t], _maxs[t]) >= best)
                {
                    continue;
                }

                var d = PointTriangleDistanceSquared(point, _corners[3 * t], _corners[3 * t + 1], _corners[3 * t + 2]);
                if (d < best)
                {
                    best = d;
                }
            }

            return MathF.Sqrt(best);
        }

        private static float BoxDistanceSquared(Vector3 p, Vector3 min, Vector3 max)
        {
            var dx = MathF.Max(0f, MathF.Max(min.X - p.X, p.X - max.X));
            var dy = MathF.Max(0f, MathF.Max(min.Y - p.Y, p.Y - max.Y));
            var dz = MathF.Max(0f, MathF.Max(min.Z - p.Z, p.Z - max.Z));
            return dx * dx + dy * dy + dz * dz;
        }

        /// <summary>Closest point on triangle abc to p (Ericson, Real-Time Collision Detection, 5.1.5), squared distance.</summary>
        private static float PointTriangleDistanceSquared(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
        {
            var ab = b - a;
            var ac = c - a;
            var ap = p - a;
            var d1 = Vector3.Dot(ab, ap);
            var d2 = Vector3.Dot(ac, ap);
            if (d1 <= 0f && d2 <= 0f)
            {
                return Vector3.Dot(p - a, p - a);
            }

            var bp = p - b;
            var d3 = Vector3.Dot(ab, bp);
            var d4 = Vector3.Dot(ac, bp);
            if (d3 >= 0f && d4 <= d3)
            {
                return Vector3.Dot(bp, bp);
            }

            var vc = d1 * d4 - d3 * d2;
            if (vc <= 0f && d1 >= 0f && d3 <= 0f && d1 - d3 > PointDegenerate)
            {
                var v = d1 / (d1 - d3);
                return Vector3.Dot(p - (a + v * ab), p - (a + v * ab));
            }

            var cp = p - c;
            var d5 = Vector3.Dot(ab, cp);
            var d6 = Vector3.Dot(ac, cp);
            if (d6 >= 0f && d5 <= d6)
            {
                return Vector3.Dot(cp, cp);
            }

            var vb = d5 * d2 - d1 * d6;
            if (vb <= 0f && d2 >= 0f && d6 <= 0f && d2 - d6 > PointDegenerate)
            {
                var w = d2 / (d2 - d6);
                return Vector3.Dot(p - (a + w * ac), p - (a + w * ac));
            }

            var va = d3 * d6 - d5 * d4;
            if (va <= 0f && d4 - d3 >= 0f && d5 - d6 >= 0f && (d4 - d3) + (d5 - d6) > PointDegenerate)
            {
                var w = (d4 - d3) / ((d4 - d3) + (d5 - d6));
                Vector3 q = b + w * (c - b);
                return Vector3.Dot(p - q, p - q);
            }

            var denominator = va + vb + vc;
            if (denominator <= PointDegenerate)
            {
                return MathF.Min(Vector3.Dot(p - a, p - a), MathF.Min(Vector3.Dot(p - b, p - b), Vector3.Dot(cp, cp)));
            }

            var v2 = vb / denominator;
            var w2 = vc / denominator;
            Vector3 closest = a + ab * v2 + ac * w2;
            return Vector3.Dot(p - closest, p - closest);
        }
    }

    // ---- helpers ----------------------------------------------------------------------------------------------------

    private static Vector3 Centroid(Vector3[] points)
    {
        var sum = Vector3.Zero;
        foreach (Vector3 point in points)
        {
            sum += point;
        }

        return sum / points.Length;
    }

    private static string Fmt(float value)
    {
        return value.ToString("0.0000", CultureInfo.InvariantCulture);
    }

    private static string Fmt(Vector3 v)
    {
        return $"({Fmt(v.X)}, {Fmt(v.Y)}, {Fmt(v.Z)})";
    }

    private static string Slug(string name)
    {
        var lower = name.ToLowerInvariant();
        var slug = Regex.Replace(lower, "[^a-z0-9]+", "-").Trim('-');
        return slug.Length == 0 ? "item" : slug;
    }

    private static int MinimumFigure(int size)
    {
        return (int)MathF.Ceiling(size * SingleFigureFraction);
    }

    private static int Guard(string name, Func<int> topic, ITestHarnessReporter reporter)
    {
        try
        {
            return topic();
        }
        catch (Exception exception) when (exception is InvalidDataException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            reporter.Error($"{name}: {exception.Message}");
            return 1;
        }
    }
}
