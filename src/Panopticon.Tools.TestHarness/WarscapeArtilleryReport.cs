using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Warscape;
using Panopticon.Graphics;
using Panopticon.Mathematics;
using Clip = Panopticon.Tools.TestHarness.WarscapeAnimatedProof.Clip;
using Session = Panopticon.Tools.TestHarness.WarscapeAnimatedProof.Session;

namespace Panopticon.Tools.TestHarness;

/// <summary>
/// The text report of one artillery run: source dimensions and wheel diameters from the engine-posed STAND pose (source
/// metres), the resolved chain, the FIRE root travel with its FIRE-to-RETURN seam, and the importer diagnostics. The first
/// line is the only timestamp.
/// </summary>
internal static class WarscapeArtilleryReport
{
    private const int WheelCount = 2;
    private const float SeamLimitMetres = 0.01f;

    /// <summary>Writes <c>c13g-&lt;stamp&gt;-&lt;title&gt;-report.txt</c>. Returns the number of failed checks.</summary>
    internal static int Write(WarscapeArtilleryProof.ArtilleryRun run)
    {
        using var session = new Session(run.Installation, run.Config, run.DataDirectory);
        var failures = 0;
        WarscapeArtilleryProof.Piece? piece = WarscapeArtilleryProof.Compose(session, run, ref failures);
        if (piece is null)
        {
            return failures;
        }

        var path = Path.Combine(run.OutputDirectory, $"{WarscapeArtilleryProof.FilePrefix}-{run.Stamp}-{run.Title.Slug}-report.txt");
        if (File.Exists(path))
        {
            run.Reporter.Error($"{path}: output already exists; refusing to overwrite.");
            return failures + 1;
        }

        var lines = new List<string>
        {
            $"# generated {DateTime.Now.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture)} (excluded from the determinism comparison)",
            $"title {run.Title.Label}; unit {run.Title.Unit}",
            $"engine units per source metre {WarscapeArtilleryProof.EngineUnitsPerMetre.ToString("0.000", CultureInfo.InvariantCulture)} (inferred calibration, proof only)",
            $"reference only: WarscapeStaticProofScenario.MetreCalibration {WarscapeStaticProofScenario.MetreCalibration.ToString("0.0000", CultureInfo.InvariantCulture)}",
            "units: source metres from the STAND t=0 engine pose, no scale applied",
        };

        Matrix4x4 identity = Matrix4x4.Identity;
        var standSubject = new WarscapeAnimatedProof.Subject(
            WarscapeArtilleryProof.PieceName,
            piece.Runtime,
            piece.Model,
            piece.Stand.Runtime,
            identity);
        Vector3[][] posed = WarscapeAnimatedProof.SubObjectPoints(session, standSubject, 0f);
        var all = posed.SelectMany(part => part).ToList();
        AxisAlignedBoundingBox body = AxisAlignedBoundingBox.CreateFromPoints(all);
        Vector3 size = body.Max - body.Min;
        lines.Add("dimensions (source metres):");
        lines.Add($"  length (X) {Fmt(size.X)} m; width (Y) {Fmt(size.Y)} m; height (Z) {Fmt(size.Z)} m; lowest z {Fmt(body.Min.Z)} m");

        var wheelDiameters = new List<float>(WheelCount);
        lines.Add("wheels (across-axle extents; axle is the thinnest extent of each part):");
        foreach (var bone in new[] { WarscapeArtilleryProof.LeftWheelBone, WarscapeArtilleryProof.RightWheelBone })
        {
            var index = Array.FindIndex(piece.Model.Skeleton.Bones.ToArray(), b => string.Equals(b.Name, bone, StringComparison.Ordinal));
            var wheelParts = Enumerable.Range(0, piece.Model.SubObjects.Count)
                .Where(k => piece.Model.SubObjects[k].ParentBoneIndex == index)
                .ToList();
            if (index < 0 || wheelParts.Count != 1)
            {
                run.Reporter.Error($"report: bone '{bone}' carries {wheelParts.Count} part(s), expected one.");
                failures++;
                continue;
            }

            var k = wheelParts[0];
            AxisAlignedBoundingBox wheel = AxisAlignedBoundingBox.CreateFromPoints(posed[k]);
            Vector3 extent = wheel.Max - wheel.Min;
            float[] values = { extent.X, extent.Y, extent.Z };
            var axle = Array.IndexOf(values, values.Min());
            var across = values.Where((_, i) => i != axle).ToArray();
            var diameter = (across[0] + across[1]) / 2f;
            wheelDiameters.Add(diameter);
            lines.Add(
                $"  {bone} part '{piece.Model.SubObjects[k].DisplayName}': extents x {Fmt(extent.X)} y {Fmt(extent.Y)} z {Fmt(extent.Z)} m; " +
                $"axle {"XYZ"[axle]}; across-axle {Fmt(across[0])} and {Fmt(across[1])} m; diameter {Fmt(diameter)} m; lowest z {Fmt(wheel.Min.Z)} m");
        }

        if (wheelDiameters.Count == WheelCount)
        {
            lines.Add($"  wheel diameter (mean of both wheels) {Fmt(wheelDiameters.Average())} m");
        }

        WriteChain(lines, piece);
        WriteRootTravel(lines, piece, run, ref failures);

        lines.Add("importer diagnostics:");
        foreach (ExternalImportDiagnostic entry in piece.Diagnostics.Entries)
        {
            lines.Add($"  {entry.Status} '{entry.Reason}' slot '{entry.Slot ?? "-"}'");
        }

        if (piece.Diagnostics.Entries.Count == 0)
        {
            lines.Add("  none");
        }

        File.WriteAllLines(path, lines);
        run.Hashes.Add($"report\treport.txt\t{WarscapeAnimatedProof.Sha256(path)}");
        run.Reporter.Info($"report: {path}");
        return failures;
    }

    private static void WriteChain(List<string> lines, WarscapeArtilleryProof.Piece piece)
    {
        WarscapeArtilleryBinding binding = piece.Binding;
        lines.Add("chain:");
        lines.Add($"  unit {binding.UnitKey}");
        lines.Add($"  gun type {binding.GunType}");
        lines.Add($"  model {binding.Model}");
        lines.Add($"  textures dir {binding.TextureDirectory}");
        lines.Add($"  LOD files (LOD 1 first): {string.Join(", ", binding.Lods.Select(lod => lod.Path))}");
        lines.Add($"  gun animations table {binding.GunAnimationsTable}");
        foreach (var slot in binding.Slots.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            lines.Add($"  clip {slot.Key}: {string.Join(", ", slot.Value.Variants.Select(variant => variant.File.Path))}");
        }

        foreach (var slot in binding.UnboundSlots.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            lines.Add($"  clip {slot.Key}: unbound ({slot.Value})");
        }

        lines.Add($"  destruction key {binding.DestructionKey}");
        lines.Add($"  destruction textures dir {binding.DestructionTextureDirectory}");
        lines.Add($"  destruction animation {binding.DestructionAnimation.Path}");
    }

    /// <summary>
    /// The root bone's displacement over FIRE, and the seam between FIRE's last and RETURN's first frame. Both clips are
    /// bound through the composer to the STAND frame 0, so the seam is a check on the data, and it fails above the limit.
    /// </summary>
    private static void WriteRootTravel(List<string> lines, WarscapeArtilleryProof.Piece piece, WarscapeArtilleryProof.ArtilleryRun run, ref int failures)
    {
        Clip? fire = WarscapeArtilleryProof.Slot(run, piece, WarscapeArtilleryProof.FireSlot, ref failures);
        Clip? ret = WarscapeArtilleryProof.Slot(run, piece, WarscapeArtilleryProof.ReturnSlot, ref failures);
        if (fire is null || ret is null)
        {
            lines.Add("FIRE travel: unavailable.");
            return;
        }

        var root = piece.Model.Skeleton.Bones[0].Name;
        var firstTime = fire.Times[0];
        var lastTime = fire.Times[^1];
        Vector3 start = WarscapeAnimatedProof.BonePositions(fire.Imported, piece.Model.Skeleton, firstTime)[0];
        Vector3 end = WarscapeAnimatedProof.BonePositions(fire.Imported, piece.Model.Skeleton, lastTime)[0];
        Vector3 returned = WarscapeAnimatedProof.BonePositions(ret.Imported, piece.Model.Skeleton, ret.Times[^1])[0];
        Vector3 retStart = WarscapeAnimatedProof.BonePositions(ret.Imported, piece.Model.Skeleton, ret.Times[0])[0];
        lines.Add("FIRE travel (root bone, source metres):");
        lines.Add(
            $"  root '{root}' FIRE {Fmt(start)} to {Fmt(end)}: displacement {Fmt(end - start)} m over {fire.Times.Length} frames ({lastTime:0.00} s)");
        lines.Add($"  RETURN_TO_FIRING_POSITION root {Fmt(retStart)} to {Fmt(returned)}");
        Vector3 seam = retStart - end;
        var seamLength = seam.Length();
        var limit = SeamLimitMetres.ToString("0.00", CultureInfo.InvariantCulture);
        lines.Add($"  seam FIRE last to RETURN first: {Fmt(seam)} m, length {Fmt(seamLength)} m (limit {limit} m)");
        if (seamLength > SeamLimitMetres)
        {
            run.Reporter.Error($"report: FIRE to RETURN seam {Fmt(seamLength)} m exceeds {limit} m.");
            failures++;
        }
    }

    private static string Fmt(float value)
    {
        return value.ToString("0.0000", CultureInfo.InvariantCulture);
    }

    private static string Fmt(Vector3 value)
    {
        return $"({Fmt(value.X)}, {Fmt(value.Y)}, {Fmt(value.Z)})";
    }
}
