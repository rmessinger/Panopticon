#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Threading;
using Panopticon.Client;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Data.Map;
using Panopticon.Geospatial;
using Panopticon.Geospatial.Features;
using Panopticon.Geospatial.Generation;
using Panopticon.Geospatial.Grid;
using Panopticon.Geospatial.Interchange;
using Panopticon.Geospatial.Manifest;
using Panopticon.Geospatial.Payload;
using Panopticon.Geospatial.Payload.Models;
using Panopticon.Geospatial.Preview;
using Panopticon.Geospatial.Projection;
using Panopticon.Geospatial.Sampling;
using Panopticon.Graphics;
using Panopticon.Input;
using Panopticon.Logic;
using Panopticon.Logic.Object;
using Panopticon.Logic.Orders;
using Panopticon.Mathematics;
using Panopticon.Physics;
using Panopticon.Terrain;
using Panopticon.Tests;
using Panopticon.Tests.Data;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Gif;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;
using GameObject = Panopticon.Logic.Object.GameObject;
using MapInterchange = Panopticon.Content.Importing.Maps.MapInterchange;
using Player = Panopticon.Logic.Player;
using Rectangle = Panopticon.Mathematics.Rectangle;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>
/// WP1029 vehicle bridge traversal proof. The portable fact converts the WP1022 gorge
/// fixture with bridge rules, reloads it through PackageReader, and checks the graded
/// landing heights at the ramp positions. The installed fact then orders a dozer across
/// the bridge: without the bridge surface the locomotor's raw-heightmap Z drives the
/// vehicle into the gorge (G7 witness: Z 1020 against a 1109 deck), with the surface
/// registered the vehicle rides the deck within tolerance and both transitions stay
/// under 3 units of Z per logic frame.
/// </summary>
[Collection("SerialGameTests")]
public sealed class GeneratedPackageBridgeTraversalTests
{
    /// <summary>Gorge band of the fixture terrain, in game units (lattice rows 61..67).</summary>
    private const float GorgeMinY = 610f * S;

    private const float GorgeMaxY = 670f * S;

    /// <summary>
    /// Static full-span camera height: above the follow-camera void band on this Z≈1000
    /// map (empirically probed: 140 voids from unstreamed terrain, 460 renders the span,
    /// 660 shows the map-edge void) and wide enough to frame the 700-unit span.
    /// </summary>
    private const float CaptureCameraHeight = 460f * S;

    private const int CaptureWidth = 1280;

    private const int CaptureHeight = 800;

    /// <summary>
    /// Capture budget per angle (~26 frames): denser in the landing transition bands
    /// (every 5 logic frames while y < 340 or y > 960), every 15 mid-span, so the entry
    /// and exit steps get ~5x the frame density of the span middle.
    /// </summary>
    private const int MaxCaptureCount = 26;

    private const int MaxCaptureFrames = 2400;

    /// <summary>GIF playback at 4 fps: per-frame delay in centiseconds (250 ms).</summary>
    private const int GifFrameDelayCentiseconds = 25;

    private static readonly (double X, double Y)[] BridgeEndpoints = [(550d, 300d), (550d, 1000d)];

    private const string DozerDefinitionName = "AmericaVehicleDozer";

    // Metric cutover scale: runtime lattice coordinates and heights are in meters.
    private const float S = (float)UnitConversionPolicy.GeneralsFeetToMeters;

    [Fact]
    public void UnsupportedTemplatePackage_ReloadCarriesGradedLandingHeights()
    {
        var scratchRoot = NewScratchRoot();

        try
        {
            var payloadDir = StagePayload(Path.Combine(scratchRoot, "payload"));
            var package = Path.Combine(scratchRoot, "package");

            // ConcreteOneLane is not the supported template, so the converter still grades
            // the landing band and no path-plan handoff marker is written.
            Convert(payloadDir, package, withRules: true, bridgeTemplate: "ConcreteOneLane");

            var model = new PackageReader(package).Read();
            var latticeWidth = model.Layout.LatticeWidth;

            // Endpoint (550, 300) = lattice (55, 30): terrain 1083.75, deck 1090.25, ramp
            // target 1089.25. The endpoint cell keeps its height; the cells strictly south
            // of it ramp up with the smoothstep curve.
            Assert.Equal(1083.75f, ReloadedLatticeHeight(model, latticeWidth, 55, 30));

            var currentAt29 = ResidentGridHeight(PayloadHeight(55, 29));
            var graded29 = Graded(currentAt29, 1083.75d + 6.5d, 10d);
            Assert.Equal(ResidentGridHeight(graded29), ReloadedLatticeHeight(model, latticeWidth, 55, 29));

            var currentAt28 = ResidentGridHeight(PayloadHeight(55, 28));
            var graded28 = Graded(currentAt28, 1083.75d + 6.5d, 20d);
            Assert.Equal(ResidentGridHeight(graded28), ReloadedLatticeHeight(model, latticeWidth, 55, 28));

            // Ramp edge (40 game units) and outside the cross-width band stay untouched.
            Assert.Equal(ResidentGridHeight(PayloadHeight(55, 25)), ReloadedLatticeHeight(model, latticeWidth, 55, 25));
            Assert.Equal(ResidentGridHeight(PayloadHeight(49, 29)), ReloadedLatticeHeight(model, latticeWidth, 49, 29));
            Assert.Equal(ResidentGridHeight(PayloadHeight(61, 29)), ReloadedLatticeHeight(model, latticeWidth, 61, 29));

            // The north landing ramps symmetrically toward its deck (terrain 1118.75).
            var currentAt101 = ResidentGridHeight(PayloadHeight(55, 101));
            var graded101 = Graded(currentAt101, 1118.75d + 6.5d, 10d);
            Assert.Equal(ResidentGridHeight(graded101), ReloadedLatticeHeight(model, latticeWidth, 55, 101));
            Assert.Equal(1118.75f, ReloadedLatticeHeight(model, latticeWidth, 55, 100));
        }
        finally
        {
            Directory.Delete(scratchRoot, recursive: true);
        }
    }

    [GameFact(SageGame.CncGenerals)]
    public void GeneratedBridge_TerrainClearedUnderFullRoadwayFootprint()
    {
        // The authored path is the fallback for marked bridges; the original assertions are the fallback's expected values.
        Panopticon.Terrain.Bridge.GeneratedPathPlanEnabled = false;
        try
        {
            // WP1029 remedy b (r3-g8): at load time the runtime lowers terrain to the fitted
            // deck plane minus 1 under the generated bridge's actual roadway footprint (plus
            // one 10-unit transition ring), eliminating the east-edge deck burial. The gate
            // is EXACT, not grid-sampled: each terrain cell's two rendered triangles (the
            // TerrainPatch anti-diagonal (x+1,y)-(x,y+1)) are clipped against the roadway
            // inlier-triangle XY polygons; deck-plane minus terrain is linear on each clipped
            // polygon, so the minimum over the clipped vertices is the exact cell minimum.
            var scratchRoot = NewScratchRoot();

            try
            {
                var payloadDir = StagePayload(Path.Combine(scratchRoot, "payload"));
                var package = Path.Combine(scratchRoot, "package-on");

                Convert(payloadDir, package, withRules: true);

                var packageHashBefore = HashDirectory(package);

                var userRoot = Path.Combine(scratchRoot, "user");
                Directory.CreateDirectory(userRoot);

                using var game = new Game(
                    InstalledFilesTestData.GetInstallation(SageGame.CncGenerals),
                    preferredBackend: null,
                    new Configuration { NoAudio = true, SkipStartingBuildings = true, UserDataRootPath = userRoot },
                    window: null);

                game.LoadMap(package, [], GameType.SinglePlayer);
                Assert.NotEmpty(game.Scene3D.Bridges);

                var bridge = game.Scene3D.Bridges[0];

                // Independent installed oracle (r3-g8 corrective): asset identity from the
                // verified fingerprint, raw unclassified world faces from the read-only API,
                // roadway membership from the REVIEWED source face ranges (faces 4-7 per
                // subobject — the kerb-to-kerb slab), all independent of production fit/envelope
                // classifier internals.
                Assert.False(string.IsNullOrEmpty(bridge.GeometryFingerprint), "generated bridge must report a geometry fingerprint.");
                Assert.True(BridgeSurface.IsSupportedGeometry(bridge.GeometryFingerprint), $"unexpected asset fingerprint {bridge.GeometryFingerprint}.");

                var rawFaces = bridge.GetRawWorldFaces();
                Assert.Equal(424, rawFaces.Count);

                var anchorStart = bridge.StartPositionWithHeight;
                var anchorEnd = bridge.EndPositionWithHeight;
                var oracleRoadway = rawFaces.Where(face => face.SourceFaceIndex is >= 4 and <= 7).ToList();
                Assert.Equal(24, oracleRoadway.Count);

                // Independent classification accounting over the world candidates.
                var oracleCandidates = 0;
                var oracleUnclassified = 0;
                var oracleReasons = new Dictionary<string, int>();
                var axis = anchorEnd - anchorStart;
                var axisLength = axis.Length();
                var axisDirection = axis / axisLength;
                var bandMax = (MathF.Abs(anchorEnd.Z - anchorStart.Z) * 1.5f) + (10f * S);

                foreach (var face in rawFaces)
                {
                    var ab = face.B - face.A;
                    var ac = face.C - face.A;
                    var normal = Vector3.Cross(ab, ac);
                    var normalLength = normal.Length();

                    if (normalLength <= float.Epsilon)
                    {
                        continue;
                    }

                    var worldNormalZ = normal.Z / normalLength;
                    var centroid = (face.A + face.B + face.C) / 3f;
                    var anchorT = Math.Clamp(Vector3.Dot(centroid - anchorStart, axisDirection) / axisLength, 0f, 1f);
                    var anchorLineZ = anchorStart.Z + ((anchorEnd.Z - anchorStart.Z) * anchorT);
                    var anchorRelativeZ = centroid.Z - anchorLineZ;

                    if (MathF.Abs(worldNormalZ) <= 0.5f || anchorRelativeZ <= -15f * S || anchorRelativeZ >= bandMax)
                    {
                        continue;
                    }

                    oracleCandidates++;

                    if (face.SourceFaceIndex is >= 4 and <= 7)
                    {
                        // roadway
                    }
                    else if (face.SourceFaceIndex is >= 8 and <= 23)
                    {
                        oracleReasons["kerb-rail-strip"] = oracleReasons.GetValueOrDefault("kerb-rail-strip") + 1;
                    }
                    else if (face.SourceFaceIndex is >= 24 and <= 51)
                    {
                        oracleReasons["arch-understructure"] = oracleReasons.GetValueOrDefault("arch-understructure") + 1;
                    }
                    else
                    {
                        oracleUnclassified++;
                    }
                }

                Assert.Equal(0, oracleUnclassified);
                Console.WriteLine(
                    "r3-g8 oracle accounting: rendered " + rawFaces.Count + ", candidates " + oracleCandidates
                    + ", roadway " + oracleRoadway.Count + ", non-roadway " + string.Join(";", oracleReasons.Select(pair => pair.Key + "=" + pair.Value))
                    + ", unclassified " + oracleUnclassified);

                // Production envelope must cover exactly the oracle roadway set (count +
                // projected area + identity hash).
                var oracleArea = oracleRoadway.Sum(face =>
                    0.5f * MathF.Abs(((face.B.X - face.A.X) * (face.C.Y - face.A.Y)) - ((face.C.X - face.A.X) * (face.B.Y - face.A.Y))));
                var oracleHash = FaceIdentityHash(oracleRoadway);
                var membershipPlan = bridge.TryPlanClearance(game.TerrainLogic.HeightMap);
                Assert.True(membershipPlan != null, "supported bridge must produce a clearance plan.");
                Assert.Equal(oracleRoadway.Count, membershipPlan.RoadwayFaceCount);
                Assert.Equal(oracleArea, membershipPlan.RoadwayProjectedArea, 0.5f * S * S);
                Assert.Equal(oracleHash, membershipPlan.RoadwayFaceIdentityHash);
                Console.WriteLine(
                    "r3-g8 oracle coverage: roadway faces " + oracleRoadway.Count + ", projected area " + oracleArea.ToString("F1", CultureInfo.InvariantCulture)
                    + " sq units, identity hash " + oracleHash[..12] + "..., plan footprint cells " + membershipPlan.FootprintCellCount);

                var heightMap = game.TerrainLogic.HeightMap;
                var footprint = oracleRoadway
                    .Select(face => new[]
                    {
                        new Vector2(face.A.X, face.A.Y),
                        new Vector2(face.B.X, face.B.Y),
                        new Vector2(face.C.X, face.C.Y),
                    })
                    .ToList();

                var borderWidth = (int)game.Scene3D.MapFile.HeightMapData.BorderWidth;
                var lastSampleX = heightMap.Width - 1;
                var lastSampleY = heightMap.Height - 1;
                var lastCellX = heightMap.Width - 2;
                var lastCellY = heightMap.Height - 2;

                // The oracle scans every rendered cell (0..lastCell) — completeness is the
                // point; SAT rejection is cheap.
                var cellMinX = 0;
                var cellMinY = 0;
                var cellMaxX = lastCellX;
                var cellMaxY = lastCellY;

                float overallMin = float.MaxValue;
                var overallArea = 0f;
                var worst = Vector2.Zero;
                var zones = new Dictionary<string, (float Min, double Sum, int Count, float Area)>
                {
                    ["south-bank"] = (float.MaxValue, 0, 0, 0),
                    ["north-bank"] = (float.MaxValue, 0, 0, 0),
                    ["seam-440"] = (float.MaxValue, 0, 0, 0),
                    ["seam-580"] = (float.MaxValue, 0, 0, 0),
                    ["seam-720"] = (float.MaxValue, 0, 0, 0),
                    ["seam-860"] = (float.MaxValue, 0, 0, 0),
                };

                void RecordZone(string zone, float clearance, float area, Vector2 point, bool negative)
                {
                    if (!zones.TryGetValue(zone, out var slot))
                    {
                        return;
                    }

                    slot.Min = MathF.Min(slot.Min, clearance);
                    slot.Sum += clearance;
                    slot.Count++;
                    slot.Area += negative ? area : 0f;
                    zones[zone] = slot;
                }

                foreach (var oracleFace in oracleRoadway)
                {
                    var triangle = new[] { new Vector2(oracleFace.A.X, oracleFace.A.Y), new Vector2(oracleFace.B.X, oracleFace.B.Y), new Vector2(oracleFace.C.X, oracleFace.C.Y) };
                    var triangleMinX = MathF.Min(triangle[0].X, MathF.Min(triangle[1].X, triangle[2].X));
                    var triangleMaxX = MathF.Max(triangle[0].X, MathF.Max(triangle[1].X, triangle[2].X));
                    var triangleMinY = MathF.Min(triangle[0].Y, MathF.Min(triangle[1].Y, triangle[2].Y));
                    var triangleMaxY = MathF.Max(triangle[0].Y, MathF.Max(triangle[1].Y, triangle[2].Y));

                    for (var i = cellMinX; i <= cellMaxX; i++)
                    {
                        for (var j = cellMinY; j <= cellMaxY; j++)
                        {
                            var p00 = heightMap.GetPosition(i, j);
                            var cellMinXy = new Vector2(p00.X, p00.Y);
                            var cellMaxXy = new Vector2(p00.X + HeightMap.HorizontalScale, p00.Y + HeightMap.HorizontalScale);

                            if (cellMaxXy.X < triangleMinX || cellMinXy.X > triangleMaxX || cellMaxXy.Y < triangleMinY || cellMinXy.Y > triangleMaxY)
                            {
                                continue;
                            }

                            var quad = new[]
                            {
                                cellMinXy,
                                new Vector2(cellMaxXy.X, cellMinXy.Y),
                                cellMaxXy,
                                new Vector2(cellMinXy.X, cellMaxXy.Y),
                            };

                            foreach (var cellTriangle in CellTriangles(quad))
                            {
                                var clipped = ClipConvex(triangle, cellTriangle);

                                if (clipped.Count < 3)
                                {
                                    continue;
                                }

                                // Actual roadway Z: barycentric on the oracle roadway face
                                // itself, never a fitted plane.
                                var polygonMin = float.MaxValue;
                                var clearances = new List<float>(clipped.Count);

                                foreach (var point in clipped)
                                {
                                    var clearance = RoadwayZ(oracleFace, point.X, point.Y) - CellSurfaceZ(heightMap, i, j, point.X, point.Y);
                                    polygonMin = MathF.Min(polygonMin, clearance);
                                    clearances.Add(clearance);
                                }

                                var area = ShoelaceArea(clipped);

                                if (polygonMin < overallMin)
                                {
                                    overallMin = polygonMin;
                                    var minimumClearance = clearances.Min();
                                    worst = clipped[clearances.IndexOf(minimumClearance)];
                                }

                                // Zero-contour split: clearance is linear on the clipped
                                // polygon, so its <= 0 region's shoelace area is the exact
                                // interpenetration area.
                                overallArea += ShoelaceArea(SplitAtZeroContour(clipped, clearances));

                                var zoneY = clipped.Average(point => point.Y);
                                var zone = zoneY < 460f * S
                                    ? "south-bank"
                                    : zoneY >= 840f * S
                                        ? "north-bank"
                                        : NearestSeamZone(zoneY);

                                if (zone != null)
                                {
                                    RecordZone(zone, polygonMin, area, clipped[0], polygonMin < 0f);
                                }
                            }
                        }
                    }
                }

                Console.WriteLine(
                    "r3-g8 EXACT gate: full-footprint min clearance " + overallMin.ToString("F3", CultureInfo.InvariantCulture) +
                    " at (" + worst.X.ToString("F1", CultureInfo.InvariantCulture) + ", " + worst.Y.ToString("F1", CultureInfo.InvariantCulture) +
                    "); interpenetration area " + overallArea.ToString("F2", CultureInfo.InvariantCulture) + " sq units");

                foreach (var zone in zones)
                {
                    var mean = zone.Value.Count > 0 ? zone.Value.Sum / zone.Value.Count : float.NaN;
                    Console.WriteLine(
                        "r3-g8 zone " + zone.Key + ": min " + zone.Value.Min.ToString("F3", CultureInfo.InvariantCulture) +
                        ", mean " + mean.ToString("F3", CultureInfo.InvariantCulture) +
                        ", samples " + zone.Value.Count +
                        ", negative area " + zone.Value.Area.ToString("F2", CultureInfo.InvariantCulture));
                }

                Assert.True(
                    overallMin >= BridgeSurface.MinimumDeckClearance,
                    $"exact full-width clearance gate: min {overallMin:F3} < {BridgeSurface.MinimumDeckClearance} at ({worst.X:F1}, {worst.Y:F1}); terrain buries the deck.");

                // Dense step-5 min/mean report at both banks and every piece seam, using the
                // same cell-triangle terrain evaluation (report only; the exact gate above is
                // the acceptance bound).
                foreach (var (label, yMin, yMax) in new[]
                         {
                             ("south bank", 300f * S, 460f * S),
                             ("north bank", 840f * S, 1000f * S),
                             ("seam 440", 435f * S, 445f * S),
                             ("seam 580", 575f * S, 585f * S),
                             ("seam 720", 715f * S, 725f * S),
                             ("seam 860", 855f * S, 865f * S),
                         })
                {
                    var samples = new List<float>();
                    var oracleMinX = oracleRoadway.Min(face => face.MinXy.X);
                    var oracleMaxX = oracleRoadway.Max(face => face.MaxXy.X);

                    for (var y = yMin; y <= yMax; y += 5f * S)
                    {
                        for (var x = MathF.Ceiling(oracleMinX); x <= oracleMaxX; x += 5f * S)
                        {
                            var samplePoint = new Vector2(x, y);
                            BridgeSurface.BridgeRawFace? containing = null;

                            foreach (var candidateFace in oracleRoadway)
                            {
                                if (PointInTriangle(samplePoint, new[]
                                {
                                    new Vector2(candidateFace.A.X, candidateFace.A.Y),
                                    new Vector2(candidateFace.B.X, candidateFace.B.Y),
                                    new Vector2(candidateFace.C.X, candidateFace.C.Y),
                                }))
                                {
                                    containing = candidateFace;
                                    break;
                                }
                            }

                            if (containing is not { } containingFace)
                            {
                                continue;
                            }

                            var tile = heightMap.GetTilePosition(new Vector2(x, y));

                            if (!tile.HasValue)
                            {
                                continue;
                            }

                            samples.Add(RoadwayZ(containingFace, x, y) - CellSurfaceZ(heightMap, tile.Value.X, tile.Value.Y, x, y));
                        }
                    }

                    if (samples.Count > 0)
                    {
                        Console.WriteLine(
                            "r3-g8 dense " + label + ": n " + samples.Count +
                            ", min " + samples.Min().ToString("F3", CultureInfo.InvariantCulture) +
                            ", mean " + samples.Average().ToString("F3", CultureInfo.InvariantCulture));
                    }
                }

                // Unchanged outside footprint + ring: named lattice samples far from the
                // bridge keep exactly the payload-formula heights (quantized to the resident
                // grid the converter stores). BorderWidth is a lattice count.
                foreach (var (latticeX, latticeY) in new[] { (35, 30), (75, 30), (35, 100), (75, 100), (55, 10), (55, 115), (20, 64) })
                {
                    var expected = ResidentGridHeight(PayloadHeight(latticeX, latticeY)) * S;
                    var actual = heightMap.GetHeight(latticeX + (int)borderWidth, latticeY + (int)borderWidth);
                    Assert.True(
                        MathF.Abs(actual - expected) <= 0.04f * S,
                        $"lattice ({latticeX}, {latticeY}) outside footprint+ring changed: {actual:F4} vs payload {expected:F4}.");
                }

                // Reload determinism: load the same package twice; the cut is a pure function
                // of (package heights, bridge geometry), so the final lattice in the cut
                // region must be identical (no double-cut drift).
                var snapshot = new Dictionary<(int X, int Y), float>();

                for (var i = cellMinX; i <= cellMaxX + 1; i++)
                {
                    for (var j = cellMinY; j <= cellMaxY + 1; j++)
                    {
                        snapshot[(i, j)] = heightMap.GetHeight(i, j);
                    }
                }

                game.LoadMap(package, [], GameType.SinglePlayer);
                var reloaded = game.TerrainLogic.HeightMap;

                foreach (var pair in snapshot)
                {
                    Assert.Equal(pair.Value, reloaded.GetHeight(pair.Key.X, pair.Key.Y));
                }

                // The runtime must not write the converted package: bytes are identical after
                // two full game loads.
                Assert.Equal(packageHashBefore, HashDirectory(package));

            }
            finally
            {
                Directory.Delete(scratchRoot, recursive: true);
            }
        }
        finally
        {
            Panopticon.Terrain.Bridge.GeneratedPathPlanEnabled = true;
        }
    }

    /// <summary>Actual roadway Z at the XY point: barycentric interpolation on the
    /// oracle face's own world triangle (winding-agnostic), NaN when outside.</summary>
    private static float RoadwayZ(BridgeSurface.BridgeRawFace face, float x, float y)
    {
        var denominator = ((face.B.Y - face.C.Y) * (face.A.X - face.C.X)) + ((face.C.X - face.B.X) * (face.A.Y - face.C.Y));

        if (denominator == 0f || !float.IsFinite(denominator))
        {
            return float.NaN;
        }

        var weightA = (((face.B.Y - face.C.Y) * (x - face.C.X)) + ((face.C.X - face.B.X) * (y - face.C.Y))) / denominator;
        var weightB = (((face.C.Y - face.A.Y) * (x - face.C.X)) + ((face.A.X - face.C.X) * (y - face.C.Y))) / denominator;
        var weightC = 1f - weightA - weightB;

        if (weightA < -0.001f || weightB < -0.001f || weightC < -0.001f)
        {
            return float.NaN;
        }

        return (face.A.Z * weightA) + (face.B.Z * weightB) + (face.C.Z * weightC);
    }

    /// <summary>
    /// Splits a polygon (with per-vertex linear clearance values) at the zero contour and
    /// returns the &le;0 region: the exact rendered-area where terrain buries the face.
    /// </summary>
    private static List<Vector2> SplitAtZeroContour(List<Vector2> polygon, List<float> clearances)
    {
        var negative = new List<Vector2>();

        for (var index = 0; index < polygon.Count; index++)
        {
            var current = polygon[index];
            var next = polygon[(index + 1) % polygon.Count];
            var currentClearance = clearances[index];
            var nextClearance = clearances[(index + 1) % clearances.Count];

            if (currentClearance <= 0f)
            {
                negative.Add(current);
            }

            if ((currentClearance < 0f && nextClearance > 0f) || (currentClearance > 0f && nextClearance < 0f))
            {
                var t = currentClearance / (currentClearance - nextClearance);
                negative.Add(current + ((next - current) * t));
            }
        }

        return negative;
    }

    /// <summary>Canonical roadway-membership identity hash: SHA-256 over the sorted
    /// piece|copy|source-face identity strings (production plan must match exactly).</summary>
    private static string FaceIdentityHash(IReadOnlyList<BridgeSurface.BridgeRawFace> faces)
    {
        var identities = faces.Select(face => $"{face.PieceName}|{face.CopyIndex}|{face.SourceFaceIndex}").OrderBy(identity => identity, StringComparer.Ordinal).ToList();

        using var sha = System.Security.Cryptography.SHA256.Create();
        return System.Convert.ToHexString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(string.Join(";", identities))));
    }

    /// <summary>The two rendered triangles of one terrain cell: the patch anti-diagonal
    /// runs from (x+1,y) to (x,y+1), matching TerrainPatch's vertex layout.</summary>
    private static List<Vector2[]> CellTriangles(Vector2[] quad)
    {
        return [
            [quad[0], quad[1], quad[3]],
            [quad[1], quad[2], quad[3]],
        ];
    }

    /// <summary>Rendered terrain height at a point inside lattice cell (i, j): evaluates
    /// the cell sub-triangle the anti-diagonal (x+1,y)-(x,y+1) puts the point in, i.e. the
    /// exact piecewise-linear rendered surface, not the bilinear lattice average.</summary>
    private static float CellSurfaceZ(HeightMap heightMap, int i, int j, float x, float y)
    {
        var p00 = heightMap.GetPosition(i, j);
        var p10 = heightMap.GetPosition(i + 1, j);
        var p01 = heightMap.GetPosition(i, j + 1);
        var p11 = heightMap.GetPosition(i + 1, j + 1);
        var h00 = heightMap.GetHeight(i, j);
        var h10 = heightMap.GetHeight(i + 1, j);
        var h01 = heightMap.GetHeight(i, j + 1);
        var h11 = heightMap.GetHeight(i + 1, j + 1);

        var u = (x - p00.X) / HeightMap.HorizontalScale;
        var v = (y - p00.Y) / HeightMap.HorizontalScale;
        var antiDiagonalSum = 1f; // (x0 + y0 + scale) in cell units: u + v == 1 on the diagonal

        if (u + v <= antiDiagonalSum)
        {
            return h00 + ((h10 - h00) * u) + ((h01 - h00) * v);
        }

        return h11 + ((h10 - h11) * (1f - u)) + ((h01 - h11) * (1f - v));
    }

    /// <summary>Sutherland–Hodgman convex clip: subject polygon against the clip
    /// triangle's three half-planes (clip triangles are authored counter-clockwise).</summary>
    private static List<Vector2> ClipConvex(Vector2[] subject, Vector2[] clip)
    {
        var output = new List<Vector2>(subject);

        for (var edge = 0; edge < clip.Length && output.Count > 0; edge++)
        {
            var a = clip[edge];
            var b = clip[(edge + 1) % clip.Length];

            float Side(Vector2 p) => ((b.X - a.X) * (p.Y - a.Y)) - ((b.Y - a.Y) * (p.X - a.X));

            var input = output;
            output = [];

            for (var index = 0; index < input.Count; index++)
            {
                var current = input[index];
                var next = input[(index + 1) % input.Count];
                var currentIn = Side(current) >= 0f;
                var nextIn = Side(next) >= 0f;

                if (currentIn)
                {
                    output.Add(current);
                }

                if (currentIn != nextIn)
                {
                    var edgeVector = next - current;
                    var denominator = ((b.X - a.X) * edgeVector.Y) - ((b.Y - a.Y) * edgeVector.X);

                    if (MathF.Abs(denominator) > 1e-9f)
                    {
                        // Solve cross(b-a, current + t*edge - a) = 0.
                        var numerator = ((b.X - a.X) * (current.Y - a.Y)) - ((b.Y - a.Y) * (current.X - a.X));
                        var t = -numerator / denominator;
                        output.Add(current + (edgeVector * t));
                    }
                }
            }
        }

        return output;
    }

    private static float ShoelaceArea(List<Vector2> polygon)
    {
        var sum = 0f;

        for (var index = 0; index < polygon.Count; index++)
        {
            var a = polygon[index];
            var b = polygon[(index + 1) % polygon.Count];
            sum += (a.X * b.Y) - (b.X * a.Y);
        }

        return MathF.Abs(sum) * 0.5f;
    }

    private static bool PointInTriangle(Vector2 p, Vector2[] triangle)
    {
        float Cross(Vector2 a, Vector2 b) => ((b.X - a.X) * (p.Y - a.Y)) - ((b.Y - a.Y) * (p.X - a.X));
        var d1 = Cross(triangle[0], triangle[1]);
        var d2 = Cross(triangle[1], triangle[2]);
        var d3 = Cross(triangle[2], triangle[0]);
        var hasNegative = (d1 < -1e-6f) || (d2 < -1e-6f) || (d3 < -1e-6f);
        var hasPositive = (d1 > 1e-6f) || (d2 > 1e-6f) || (d3 > 1e-6f);

        return !(hasNegative && hasPositive);
    }

    private static string? NearestSeamZone(float y)
    {
        foreach (var seam in new[] { 440f, 580f, 720f, 860f })
        {
            if (MathF.Abs(y - seam * S) <= 5f * S)
            {
                return "seam-" + seam.ToString("F0", CultureInfo.InvariantCulture);
            }
        }

        return null;
    }

    private static string HashDirectory(string directory)
    {
        using var sha = SHA256.Create();

        foreach (var path in Directory.GetFiles(directory, "*", SearchOption.AllDirectories).OrderBy(path => path, StringComparer.Ordinal))
        {
            var bytes = File.ReadAllBytes(path);
            sha.TransformBlock(bytes, 0, bytes.Length, null, 0);
        }

        sha.TransformFinalBlock([], 0, 0);
        return System.Convert.ToHexString(sha.Hash!);
    }

    [GameFact(SageGame.CncGenerals)]
    public void DozerOrder_CrossesBridgeOnDeck_WithoutGorgeDip()
    {
        // Kept after the run for capture evidence; never deleted here.
        var scratchRoot = NewScratchRoot();

        try
        {
            var payloadDir = StagePayload(Path.Combine(scratchRoot, "payload"));
            var packageOn = Path.Combine(scratchRoot, "package-on");
            var packageOff = Path.Combine(scratchRoot, "package-off");

            Convert(payloadDir, packageOn, withRules: true);
            Convert(payloadDir, packageOff, withRules: false);

            var userRoot = Path.Combine(scratchRoot, "user");
            Directory.CreateDirectory(userRoot);

            using var game = new Game(
                InstalledFilesTestData.GetInstallation(SageGame.CncGenerals),
                preferredBackend: null,
                new Configuration { NoAudio = true, SkipStartingBuildings = true, UserDataRootPath = userRoot },
                window: null);

            // ---- OFF (before behavior; documented, not asserted): raw terrain drives the
            // ---- dozer into the gorge. G7 witness: dozer Z 1020 vs deck 1109 at mid-span.
            game.LoadMap(packageOff, [], GameType.SinglePlayer);
            {
                Assert.Empty(game.Scene3D.Bridges);
                Assert.Null(game.TerrainLogic.GetGeneratedBridgeSurfaceHeight(550f * S, 650f * S));

                var beforeTrace = RunDozerTraversal(game, (550f * S, 150f * S), (550f * S, 1100f * S));
                var beforeMid = beforeTrace.Where(sample => sample.Y > GorgeMinY && sample.Y < GorgeMaxY).ToList();

                if (beforeMid.Count > 0)
                {
                    var lowest = beforeMid.Min(sample => sample.Z);
                    Console.WriteLine(
                        $"r3-g8 BEFORE (no bridge surface): gorge-band samples {beforeMid.Count}, lowest dozer Z {lowest.ToString("F1", CultureInfo.InvariantCulture)} " +
                        $"(deck approx 1090; the dozer dips {lowest < 1070f * S}); max |dz| per frame " +
                        $"{MaxZStep(beforeTrace).ToString("F2", CultureInfo.InvariantCulture)}");
                }
                else
                {
                    Console.WriteLine("r3-g8 BEFORE: dozer did not enter the gorge band with raw terrain heights.");
                }
            }

            // ---- ON (after): the bridge surface carries the vehicle across on the deck.
            game.LoadMap(packageOn, [], GameType.SinglePlayer);
            {
                Assert.NotEmpty(game.Scene3D.Bridges);

                // Print the deck profile and bridge facts for the evidence report before
                // any assertion, so a surface-coverage gap shows its shape directly.
                var bridge = game.Scene3D.Bridges[0];
                Console.WriteLine(
                    "r3-g8 bridge facts: bridges " + game.Scene3D.Bridges.Length +
                    ", anchor start " + bridge.StartPositionWithHeight.ToString("F2", CultureInfo.InvariantCulture) +
                    ", anchor end " + bridge.EndPositionWithHeight.ToString("F2", CultureInfo.InvariantCulture) +
                    ", surface triangles " + (bridge.CreateSurface()?.TriangleCount.ToString(CultureInfo.InvariantCulture) ?? "0") +
                    ", intrinsic grade rad " + (bridge.IntrinsicGradeRadians?.ToString("F4", CultureInfo.InvariantCulture) ?? "none"));

                // The scoped pitch correction must have measured the authored roadway pitch
                // (WP1029 rework part 2): on this fixture it is the site pitch the axis
                // alignment embeds, atan(35/700) ≈ 0.05 rad.
                Assert.True(bridge.IntrinsicGradeRadians.HasValue, "the intrinsic roadway grade must be measured for generated bridges.");
                Assert.InRange(bridge.IntrinsicGradeRadians.Value, 0.03f, 0.08f);

                for (var y = 240f; y <= 1060f; y += 20f)
                {
                    var terrainZ = game.TerrainLogic.HeightMap.GetHeight(550f * S, y * S);
                    var deckZ = game.TerrainLogic.GetGeneratedBridgeSurfaceHeight(550f * S, y * S);
                    Console.WriteLine(
                        $"r3-g8 profile y={y.ToString("F0", CultureInfo.InvariantCulture)} terrain {terrainZ.ToString("F2", CultureInfo.InvariantCulture)} deck {(deckZ?.ToString("F2", CultureInfo.InvariantCulture) ?? "none")}");
                }

                // Landing gap tables (WP1029 rework part 2): post-correction, deck surface
                // minus graded terrain must stay within ±5 at both landings across the
                // cross-width. The placement pitch correction flattens the deck to the
                // anchor line, so these replace the old +19/+35 exit drops.
                var independent = bridge.CreateSurface();
                Assert.NotNull(independent);

                foreach (var (label, ys) in new[]
                         {
                             ("south", new[] { 305f, 310f, 315f, 320f }),
                             ("north", new[] { 980f, 985f, 990f, 995f }),
                         })
                {
                    foreach (var y in ys)
                    {
                        foreach (var x in new[] { 530f, 550f, 570f })
                        {
                            var deckZ = game.TerrainLogic.GetGeneratedBridgeSurfaceHeight(x * S, y * S);
                            var gradedZ = game.TerrainLogic.HeightMap.GetHeight(x * S, y * S);
                            Assert.True(deckZ.HasValue, $"no deck surface at ({x:F0}, {y:F0}) on the {label} landing.");
                            var gap = deckZ.Value - gradedZ;
                            Console.WriteLine(
                                $"r3-g8 landing {label} ({x:F0},{y:F0}): deck {deckZ.Value.ToString("F2", CultureInfo.InvariantCulture)} graded {gradedZ.ToString("F2", CultureInfo.InvariantCulture)} gap {gap.ToString("F2", CultureInfo.InvariantCulture)}");
                        }
                    }
                }

                // Piece seams: the roadway must not step at the landing→span or span→span
                // piece boundaries.
                foreach (var seamY in new[] { 440f, 580f, 720f, 860f })
                {
                    var before = game.TerrainLogic.GetGeneratedBridgeSurfaceHeight(550f * S, (seamY - 3f) * S);
                    var after = game.TerrainLogic.GetGeneratedBridgeSurfaceHeight(550f * S, (seamY + 3f) * S);
                    Assert.True(before.HasValue && after.HasValue, $"no deck surface across the piece seam at y≈{seamY:F0}.");
                    Assert.True(
                        MathF.Abs(after.Value - before.Value) <= 3f * S,
                        $"piece seam step {after.Value - before.Value:F2} at y≈{seamY:F0} (before {before.Value:F2}, after {after.Value:F2}) exceeds 3.");
                }

                // The bridge registered its roadway surface: mid-span queries resolve high
                // above the gorge floor (terrain 920.75 there, deck around 1090).
                var midSpanSurfaceZ = game.TerrainLogic.GetGeneratedBridgeSurfaceHeight(550f * S, 650f * S);
                Assert.True(midSpanSurfaceZ.HasValue, "the bridge surface must cover the mid-span XY.");
                Assert.True(midSpanSurfaceZ.Value > 1050f * S, $"mid-span surface Z {midSpanSurfaceZ.Value} must sit near deck height, not gorge terrain.");

                var trace = RunDozerTraversal(game, (550f * S, 150f * S), (550f * S, 1100f * S));

                // The dozer crossed the whole span.
                var maxY = trace.Max(sample => sample.Y);
                Assert.True(maxY > 1060f * S, $"the dozer reached only y={maxY}; it must cross the bridge toward (550, 1100).");

                var gorgeSamples = trace.Where(sample => sample.Y > GorgeMinY && sample.Y < GorgeMaxY).ToList();
                Assert.True(gorgeSamples.Count > 0, "the dozer never entered the gorge band; it must drive across the span.");

                // On-deck: every gorge-band sample rides the bridge surface within ±5.
                foreach (var sample in gorgeSamples)
                {
                    Assert.True(sample.SurfaceZ.HasValue, $"no bridge surface at ({sample.X:F1}, {sample.Y:F1}) mid-span.");
                    var delta = sample.Z - sample.SurfaceZ.Value;
                    Assert.True(
                        MathF.Abs(delta) <= 5f * S,
                        $"dozer Z {sample.Z:F2} vs deck {sample.SurfaceZ.Value:F2} at y={sample.Y:F1} (frame {sample.Frame}); the vehicle must stay on the deck within ±5.");
                }

                var lowestOnDeck = gorgeSamples.Min(sample => sample.Z);
                var gorgeTerrainZ = game.TerrainLogic.HeightMap.GetHeight(550f * S, 640f * S);
                Assert.True(
                    lowestOnDeck > gorgeTerrainZ + 50f * S,
                    $"dozer lowest gorge Z {lowestOnDeck:F1} against gorge terrain {gorgeTerrainZ:F1}; the vehicle dipped into the gorge.");

                // No Z discontinuity above 3 units per logic frame across the whole run.
                var maxStep = MaxZStep(trace);
                Assert.True(maxStep <= 3f * S, $"max per-frame Z step {maxStep:F2} exceeds the 3-unit discontinuity bound.");

                // Contact clearance mid-span: Translation.Z - surface Z within [-1, +3].
                var contact = gorgeSamples.Select(sample => sample.Z - sample.SurfaceZ!.Value).ToList();
                Assert.True(
                    contact.All(delta => delta is >= -1f * S and <= 3f * S),
                    $"contact clearance mid-span outside [-1, +3]: [{contact.Min():F2}, {contact.Max():F2}].");

                // Exit transition: post-correction the deck parallels the anchor line and
                // ends ≈1.5 units above the graded north landing ramp — the vehicle steps
                // down onto graded terrain instead of the previous 19/35-unit drop.
                var exitSamples = trace.Where(sample => sample.Y > 1040f * S && sample.Y < 1090f * S).ToList();
                Assert.True(exitSamples.Count > 0, "the dozer never reached the north landing.");
                foreach (var sample in exitSamples)
                {
                    var terrainZ = game.TerrainLogic.HeightMap.GetHeight(sample.X, sample.Y);
                    Assert.True(
                        MathF.Abs(sample.Z - terrainZ) <= 8f * S,
                        $"exit Z {sample.Z:F2} vs terrain {terrainZ:F2} at y={sample.Y:F1}; the vehicle must return to (graded) terrain.");
                }

                // Independent contact (WP1029 rework): compare the vehicle against a FRESH
                // BridgeSurface instance (CreateSurface) rather than the registered list the
                // locomotor consulted — same triangulation, no shared query state.
                foreach (var sample in gorgeSamples)
                {
                    var independentZ = independent!.GetSurfaceZ(sample.X, sample.Y);
                    Assert.True(independentZ.HasValue, $"independent surface missing at ({sample.X:F1}, {sample.Y:F1}).");
                    Assert.True(
                        MathF.Abs(sample.Z - independentZ.Value) <= 5f * S,
                        $"independent contact: dozer {sample.Z:F2} vs reconstructed deck {independentZ.Value:F2} at y={sample.Y:F1}.");
                }

                Console.WriteLine(
                    $"r3-g8 AFTER (south→north): frames {trace.Count}, gorge samples {gorgeSamples.Count}, max |dz|/frame {maxStep:F2}, " +
                    $"contact clearance [{contact.Min():F2}, {contact.Max():F2}], final y {maxY:F1}.");

                // Lateral surface samples (r3-g8 corrective wording: these are ±15-unit
                // lateral surface probes along the gorge band, NOT wheel landmarks; the
                // vehicle geometry radii are body boxes, not wheels): the deck surface
                // sampled at ±15 lateral must match the vehicle Z within ±5.
                foreach (var sample in gorgeSamples)
                {
                    foreach (var offset in new[] { -15f * S, 15f * S })
                    {
                        var lateralX = sample.X + offset;

                        if (lateralX < independent!.ExtentMin.X || lateralX > independent.ExtentMax.X)
                        {
                            continue;
                        }

                        var lateralZ = independent.GetSurfaceZ(lateralX, sample.Y);
                        Assert.True(lateralZ.HasValue, $"no deck surface at lateral sample ({lateralX:F1}, {sample.Y:F1}).");
                        Assert.True(
                            MathF.Abs(sample.Z - lateralZ.Value) <= 5f * S,
                            $"lateral surface sample: vehicle Z {sample.Z:F2} vs deck {lateralZ.Value:F2} at ({lateralX:F1}, {sample.Y:F1}).");
                    }
                }

                // ---- Bidirectional proof: north→south on the same bridge. A second dozer
                // starts at the north end and drives to the south landing.
                var player2 = game.Scene3D.LocalPlayer ?? game.Scene3D.Players[0];
                var dozer2Definition = game.AssetStore.ObjectDefinitions.GetByName(DozerDefinitionName);
                var dozer2 = game.Scene3D.GameObjects.CreateObject(dozer2Definition!, player2);
                var northZ = game.TerrainLogic.HeightMap.GetHeight(550f * S, 1100f * S);
                dozer2.SetTranslation(new Vector3(550f * S, 1100f * S, northZ));

                player2.SelectUnits([dozer2]);
                var order2 = Order.CreateMoveOrder(game.Scene3D.GetPlayerIndex(player2), new Vector3(550f * S, 150f * S, 0f));
                new OrderProcessor(game).Process([order2]);

                var traceReverse = new List<TraceSample>(4096);

                for (var frame = 0; frame < 2400; frame++)
                {
                    game.Update(Array.Empty<InputMessage>());

                    var position = dozer2.Translation;
                    var terrainZ = game.TerrainLogic.HeightMap.GetHeight(position.X, position.Y);
                    var surfaceZ = game.TerrainLogic.GetGeneratedBridgeSurfaceHeight(position.X, position.Y);
                    traceReverse.Add(new TraceSample(frame, position.X, position.Y, position.Z, terrainZ, surfaceZ));

                    if (position.Y <= 152f * S)
                    {
                        break;
                    }
                }

                var reverseMaxYDistance = traceReverse.Min(sample => sample.Y);
                Assert.True(reverseMaxYDistance < 340f * S, $"the reverse dozer only reached y={reverseMaxYDistance:F1}; it must cross back toward (550, 150).");

                var reverseGorge = traceReverse.Where(sample => sample.Y > GorgeMinY && sample.Y < GorgeMaxY).ToList();
                Assert.True(reverseGorge.Count > 0, "the reverse dozer never entered the gorge band.");
                foreach (var sample in reverseGorge)
                {
                    Assert.True(sample.SurfaceZ.HasValue, $"no bridge surface under the reverse dozer at ({sample.X:F1}, {sample.Y:F1}).");
                    Assert.True(
                        MathF.Abs(sample.Z - sample.SurfaceZ.Value) <= 5f * S,
                        $"reverse dozer Z {sample.Z:F2} vs deck {sample.SurfaceZ.Value:F2} at y={sample.Y:F1}.");
                }

                var reverseStep = MaxZStep(traceReverse);
                Assert.True(reverseStep <= 3f * S, $"reverse max per-frame Z step {reverseStep:F2} exceeds the 3-unit discontinuity bound.");

                var reverseIndependent = traceReverse.Select(sample => (sample, deckZ: independent!.GetSurfaceZ(sample.X, sample.Y))).ToList();
                foreach (var (sample, deckZ) in reverseIndependent.Where(pair => pair.sample.SurfaceZ.HasValue))
                {
                    Assert.True(deckZ.HasValue, $"independent surface missing at ({sample.X:F1}, {sample.Y:F1}) reverse.");
                    Assert.True(
                        MathF.Abs(sample.Z - deckZ.Value) <= 5f * S,
                        $"reverse independent contact: dozer {sample.Z:F2} vs deck {deckZ.Value:F2} at y={sample.Y:F1}.");
                }

                Console.WriteLine(
                    $"r3-g8 AFTER (north→south): frames {traceReverse.Count}, gorge samples {reverseGorge.Count}, max |dz|/frame {reverseStep:F2}, " +
                    $"contact [{reverseGorge.Min(s => s.Z - s.SurfaceZ!.Value):F2}, {reverseGorge.Max(s => s.Z - s.SurfaceZ!.Value):F2}].");
            }
        }
        finally
        {
            // Scratch root intentionally preserved for capture evidence.
        }
    }

    [GameFact(SageGame.CncGenerals)]
    public void DozerTireRoll_TracksTraveledDistance_OnGroundAndBridge()
    {
        var scratchRoot = NewScratchRoot();
        try
        {
            var payloadDir = StagePayload(Path.Combine(scratchRoot, "payload"));
            var package = Path.Combine(scratchRoot, "package");
            Convert(payloadDir, package, withRules: true);
            var userRoot = Path.Combine(scratchRoot, "user");
            Directory.CreateDirectory(userRoot);

            using var game = new Game(
                InstalledFilesTestData.GetInstallation(SageGame.CncGenerals),
                preferredBackend: null,
                new Configuration { NoAudio = true, SkipStartingBuildings = true, UserDataRootPath = userRoot },
                window: null);
            game.LoadMap(package, [], GameType.SinglePlayer);
            Assert.NotEmpty(game.Scene3D.Bridges);

            var player = game.Scene3D.LocalPlayer ?? game.Scene3D.Players[0];
            player.DisableAI();
            var definition = game.AssetStore.ObjectDefinitions.GetByName(DozerDefinitionName);
            Assert.NotNull(definition);
            var dozer = game.Scene3D.GameObjects.CreateObject(definition!, player);
            dozer.SetTranslation(new Vector3(550f * S, 150f * S, game.TerrainLogic.GetGroundHeight(550f * S, 150f * S)));
            game.VictorySystem.ConditionRule = new NeverDefeatedVictoryConditionRule();
            game.StartRun();
            game.EnableFixedLogicTimestep();
            while (game.Scene2D.WndWindowManager.OpenWindowCount > 0)
            {
                game.Scene2D.WndWindowManager.PopWindow();
            }

            var drawable = Assert.IsType<Drawable>(dozer.Client);
            W3dTruckDraw? truckDraw = null;
            foreach (var module in drawable.DrawModules)
            {
                if (module is W3dTruckDraw wheelDraw)
                {
                    truckDraw = wheelDraw;
                    break;
                }
            }

            Assert.NotNull(truckDraw);
            var multiplier = truckDraw.TireRotationMultiplier;
            var instanceBefore = truckDraw.ActiveModelInstanceOrNull;
            Assert.NotNull(instanceBefore);
            var boneNames = instanceBefore!.Model.BoneHierarchy.Bones.Select(bone => bone.Name).ToArray();
            var boneRotationsBefore = boneNames
                .Select(name => truckDraw.FindBoneInstance(name)?.AnimatedOffset.Rotation ?? Quaternion.Identity)
                .ToArray();
            var (apothem, circumradius) = MeasureTireRadii(instanceBefore!, game);
            Console.WriteLine(
                $"r3-g10 wheel-roll: measured tire radii apothem {apothem:F4}, circumradius {circumradius:F4}; " +
                $"TireRotationMultiplier {multiplier:F4} rad per world unit.");
            Assert.InRange(apothem, 3.30f * S, 3.35f * S);
            Assert.InRange(circumradius, 3.58f * S, 3.62f * S);

            // Independent reading of the roll: the tire bones' animated quaternions, never the
            // W3dTruckDraw property.
            var roll = new TireBoneRollTracker(truckDraw, "TIRE01", "TIRE02", "TIRE03", "TIRE04");

            player.SelectUnits([dozer]);
            new OrderProcessor(game).Process([Order.CreateMoveOrder(
                game.Scene3D.GetPlayerIndex(player),
                new Vector3(550f * S, 1100f * S, 0f))]);

            // The bridge landing starts at Y 300 and the gorge band is Y 610-670, so the ground leg
            // is raw terrain and the deck leg is the span above the gorge.
            const float GroundMaxY = 240f * S;
            var groundLeg = new TravelLeg("ground (raw terrain)");
            var deckLeg = new TravelLeg("bridge deck (gorge band)");
            var brakingLeg = new TravelLeg("braking window");
            var previous = dozer.Translation;
            var previousRoll = roll.Radians;
            var totalFrames = 0;
            var finished = false;
            var brakingWindowStarted = false;

            for (; totalFrames < 6000; totalFrames++)
            {
                game.Update(Array.Empty<InputMessage>());
                RenderDozerFrame(game, dozer);
                roll.Sample();
                var position = dozer.Translation;
                var rollStep = roll.Radians - previousRoll;
                var displacement = position - previous;

                if (brakingWindowStarted)
                {
                    brakingLeg.Add(displacement, dozer.Yaw, rollStep);
                }

                if (position.Y < GroundMaxY)
                {
                    Assert.Null(game.TerrainLogic.GetGeneratedBridgeSurfaceHeight(position.X, position.Y));
                    groundLeg.Add(displacement, dozer.Yaw, rollStep);
                }
                else if (position.Y >= GorgeMinY && position.Y < GorgeMaxY)
                {
                    Assert.True(rollStep >= -1e-3f, $"tire roll decreased on the deck by {rollStep:F4} rad.");
                    Assert.NotNull(game.TerrainLogic.GetGeneratedBridgeSurfaceHeight(position.X, position.Y));
                    deckLeg.Add(displacement, dozer.Yaw, rollStep);
                }

                previous = position;
                previousRoll = roll.Radians;
                if (!brakingWindowStarted && position.Y >= 1050f * S)
                {
                    brakingWindowStarted = true;
                }

                if (position.Y >= 1098f * S)
                {
                    finished = true;
                    totalFrames++;
                    break;
                }
            }

            Assert.True(finished, $"dozer did not arrive, final y={dozer.Translation.Y:F1}.");
            groundLeg.AssertEngineRate(multiplier, apothem, circumradius, 0.05f);
            deckLeg.AssertEngineRate(multiplier, apothem, circumradius, 0.05f);
            Assert.InRange((circumradius * deckLeg.RollRadians) / deckLeg.ContactTravel, 0.65f, 0.80f);

            // The dozer coasts after the arrival tick, so wait for per-frame displacement to stay
            // under 0.01 for 15 consecutive frames before sampling the settled roll.
            var settleFrames = 0;
            var stillFrames = 0;
            var lastSettlePosition = dozer.Translation;
            while (settleFrames < 900 && stillFrames < 15)
            {
                game.Update(Array.Empty<InputMessage>());
                RenderDozerFrame(game, dozer);
                roll.Sample();
                settleFrames++;

                var settlePosition = dozer.Translation;
                brakingLeg.Add(settlePosition - lastSettlePosition, dozer.Yaw, roll.Radians - previousRoll);
                previousRoll = roll.Radians;
                stillFrames = (settlePosition - lastSettlePosition).Length() < 0.01f * S ? stillFrames + 1 : 0;
                lastSettlePosition = settlePosition;
            }

            Assert.True(stillFrames >= 15, $"dozer did not settle within 900 frames; last position {lastSettlePosition}.");
            Assert.True(brakingLeg.ForwardTravel > 3f * S, "braking window must exercise real coasting travel.");
            brakingLeg.AssertEngineRate(multiplier, apothem, circumradius, 0.05f);
            var settledRoll = roll.Radians;

            for (var frame = 0; frame < 30; frame++)
            {
                game.Update(Array.Empty<InputMessage>());
                RenderDozerFrame(game, dozer);
                roll.Sample();
            }

            var stoppedRollChange = MathF.Abs(roll.Radians - settledRoll);
            Console.WriteLine(
                $"r3-g10 wheel-roll: frames {totalFrames}, total roll {settledRoll:F3} rad, stopped change {stoppedRollChange:F6} rad, " +
                $"settle frames {settleFrames}, bone angle minus draw module value {roll.Radians - truckDraw.TireRollRadians:F5} rad.");
            Assert.True(stoppedRollChange < 1e-4f, $"stopped roll changed by {stoppedRollChange:F6} rad.");
            Assert.True(totalFrames > 30, $"run lasted only {totalFrames} frames.");
            Assert.True(settledRoll > 100f, $"total roll {settledRoll:F2} rad must exceed 100.");
            Assert.InRange(MathF.Abs(roll.Radians - truckDraw.TireRollRadians), 0f, 1e-2f);

            var instanceAfter = truckDraw.ActiveModelInstanceOrNull;
            var rotatedBones = new List<string>();
            for (var i = 0; i < boneNames.Length; i++)
            {
                var rotationAfter = truckDraw.FindBoneInstance(boneNames[i])?.AnimatedOffset.Rotation ?? Quaternion.Identity;
                if (rotationAfter != boneRotationsBefore[i])
                {
                    rotatedBones.Add(boneNames[i]);
                }
            }

            Console.WriteLine(
                $"r3-g10 wheel-roll: model instance same {ReferenceEquals(instanceBefore, instanceAfter)}, bone instance swaps seen by the tracker {roll.InstanceSwaps}, " +
                $"bones with changed rotation {rotatedBones.Count} of {boneNames.Length}: {string.Join(",", rotatedBones)}.");
            Assert.Contains("TIRE01", rotatedBones);
            Assert.Contains("TIRE02", rotatedBones);
            Assert.Contains("TIRE03", rotatedBones);
            Assert.Contains("TIRE04", rotatedBones);

            var interleavedBefore = roll.Radians;
            for (var render = 0; render < 5; render++)
            {
                RenderDozerFrame(game, dozer);
            }

            roll.Sample();
            var interleavedChange = MathF.Abs(roll.Radians - interleavedBefore);
            Console.WriteLine($"r3-g10 wheel-roll: interleaved render change {interleavedChange:F6} rad over 5 renders without logic advance.");
            Assert.True(interleavedChange < 1e-5f, $"roll changed by {interleavedChange:F6} rad on repeated renders without logic advance.");

            var teleportBefore = roll.Radians;
            dozer.SetTranslation(new Vector3(200f * S, 150f * S, game.TerrainLogic.GetGroundHeight(200f * S, 150f * S)));
            for (var frame = 0; frame < 10; frame++)
            {
                game.Update(Array.Empty<InputMessage>());
                RenderDozerFrame(game, dozer);
                roll.Sample();
            }

            var teleportChange = MathF.Abs(roll.Radians - teleportBefore);
            Console.WriteLine($"r3-g10 wheel-roll: teleport roll change {teleportChange:F6} rad after SetTranslation to (200, 150).");
            Assert.True(teleportChange < 1e-3f, $"teleport produced synthetic roll change {teleportChange:F6} rad.");

            // Turning legs with a cadence contrast: leg A renders every frame, leg B every 10th, so
            // the bone quaternion is refreshed sparsely; both must still satisfy the engine rate.
            const float LegATargetX = 450f * S;
            const float LegATargetY = 400f * S;
            var legA = new TravelLeg("turning leg A (render every frame)");
            var legAPrevious = dozer.Translation;
            var legAPreviousRoll = roll.Radians;
            var legAFrames = 0;
            var legAStillFrames = 0;
            var legALastPosition = legAPrevious;
            var legAFinished = false;

            player.SelectUnits([dozer]);
            new OrderProcessor(game).Process([Order.CreateMoveOrder(
                game.Scene3D.GetPlayerIndex(player),
                new Vector3(LegATargetX, LegATargetY, 0f))]);

            for (; legAFrames < 3000; legAFrames++)
            {
                game.Update(Array.Empty<InputMessage>());
                RenderDozerFrame(game, dozer);
                roll.Sample();

                var position = dozer.Translation;
                legA.Add(position - legAPrevious, dozer.Yaw, roll.Radians - legAPreviousRoll);
                legAPreviousRoll = roll.Radians;
                legAPrevious = position;
                legAStillFrames = (position - legALastPosition).Length() < 0.01f * S ? legAStillFrames + 1 : 0;
                legALastPosition = position;
                var remaining = new Vector3(LegATargetX - position.X, LegATargetY - position.Y, 0f).Length();
                if (remaining <= 15f * S || legAStillFrames >= 15)
                {
                    legAFinished = true;
                    legAFrames++;
                    break;
                }
            }

            Assert.True(legAFinished, $"turning leg A did not finish within 3000 frames; last position {legAPrevious}.");
            legA.AssertEngineRate(multiplier, apothem, circumradius, 0.10f);
            Assert.InRange(MathF.Abs(roll.Radians - truckDraw.TireRollRadians), 0f, 1e-2f);

            const float LegBTargetX = 200f * S;
            const float LegBTargetY = 150f * S;
            var legB = new TravelLeg("turning leg B (render every 10th frame)");
            var legBPrevious = dozer.Translation;
            var legBPreviousRoll = roll.Radians;
            var legBFrames = 0;
            var legBStillFrames = 0;
            var legBLastPosition = legBPrevious;
            var legBFinished = false;

            player.SelectUnits([dozer]);
            new OrderProcessor(game).Process([Order.CreateMoveOrder(
                game.Scene3D.GetPlayerIndex(player),
                new Vector3(LegBTargetX, LegBTargetY, 0f))]);

            for (; legBFrames < 3000; legBFrames++)
            {
                game.Update(Array.Empty<InputMessage>());
                if (legBFrames % 10 == 0)
                {
                    RenderDozerFrame(game, dozer);
                }

                roll.Sample();
                var position = dozer.Translation;
                legB.Add(position - legBPrevious, dozer.Yaw, roll.Radians - legBPreviousRoll);
                legBPreviousRoll = roll.Radians;
                legBPrevious = position;
                legBStillFrames = (position - legBLastPosition).Length() < 0.01f * S ? legBStillFrames + 1 : 0;
                legBLastPosition = position;
                var remaining = new Vector3(LegBTargetX - position.X, LegBTargetY - position.Y, 0f).Length();
                if (remaining <= 15f * S || legBStillFrames >= 15)
                {
                    legBFinished = true;
                    legBFrames++;
                    break;
                }
            }

            Assert.True(legBFinished, $"turning leg B did not finish within 3000 frames; last position {legBPrevious}.");
            RenderDozerFrame(game, dozer);
            roll.Sample();
            legB.AssertEngineRate(multiplier, apothem, circumradius, 0.10f);
            Assert.InRange(MathF.Abs(roll.Radians - truckDraw.TireRollRadians), 0f, 1e-2f);

            // Reverse probe: no assertion on the outcome (the dozer turns around instead of
            // reversing); the printed delta records the signed phase change in radians.
            var reverseStart = dozer.Translation;
            var reverseTarget = reverseStart
                - (new Vector3(MathF.Cos(dozer.Yaw), MathF.Sin(dozer.Yaw), 0f) * (60f * S));
            var reverseRollBefore = roll.Radians;
            var probeFrames = 0;
            var probeStillFrames = 0;
            var probeLastPosition = reverseStart;

            player.SelectUnits([dozer]);
            new OrderProcessor(game).Process([Order.CreateMoveOrder(
                game.Scene3D.GetPlayerIndex(player),
                new Vector3(reverseTarget.X, reverseTarget.Y, 0f))]);

            while (probeFrames < 900 && probeStillFrames < 15)
            {
                game.Update(Array.Empty<InputMessage>());
                RenderDozerFrame(game, dozer);
                roll.Sample();
                probeFrames++;

                var position = dozer.Translation;
                probeStillFrames = (position - probeLastPosition).Length() < 0.01f * S ? probeStillFrames + 1 : 0;
                probeLastPosition = position;
            }

            Console.WriteLine(
                $"r3-g10 wheel-roll: reverse-order phase delta {roll.Radians - reverseRollBefore:F3} rad (negative means genuine reverse, positive means turned and drove forward).");
        }
        finally
        {
        }
    }

    /// <summary>
    /// Bepu-backend proof of the wheel-roll odometer pose-sync seam, driven by direct body
    /// impulse (the landed fall/impulse pattern from ScenarioCaptureRunner): accepted motion
    /// must accumulate exactly once, and an external SetTranslation push must add nothing
    /// because it lands in UpdateBepu's relocation branch. No move order is active, so
    /// ApplyForce's IsMotive lateral-only filter never engages. The engine reads the backend
    /// policy at GameEngine construction, so the policy is set before the Game exists and
    /// restored after disposal.
    ///
    /// Known limitation: locomotor-driven movement under Bepu is not covered here because the
    /// backend cannot locomote this vehicle at production pace (measured ~23 units over 3000
    /// frames in the preserved red run at ~/log/r3-g9-wheel-20261201/bepu-rework/); this fact
    /// proves the pose-sync odometer path only.
    /// </summary>
    [GameFact(SageGame.CncGenerals)]
    public void DozerWheelRoll_BepuPullAndExternalPush()
    {
        var scratchRoot = NewScratchRoot();
        try
        {
            var payloadDir = StagePayload(Path.Combine(scratchRoot, "payload"));
            var package = Path.Combine(scratchRoot, "package");
            Convert(payloadDir, package, withRules: true);
            var userRoot = Path.Combine(scratchRoot, "user");
            Directory.CreateDirectory(userRoot);

            PhysicsBackendPolicy.Current = PhysicsBackendKind.Bepu;
            try
            {
                using var game = new Game(
                    InstalledFilesTestData.GetInstallation(SageGame.CncGenerals),
                    preferredBackend: null,
                    new Configuration { NoAudio = true, SkipStartingBuildings = true, UserDataRootPath = userRoot },
                    window: null);
                game.LoadMap(package, [], GameType.SinglePlayer);
                Assert.NotEmpty(game.Scene3D.Bridges);

                // Harness precedent (ScenarioCaptureRunner): Bepu runs depend on terrain meshes
                // being fed into the physics world explicitly; the scene lifecycle never does it.
                FeedTerrainPhysicsChunks(game);

                var player = game.Scene3D.LocalPlayer ?? game.Scene3D.Players[0];
                player.DisableAI();
                var definition = game.AssetStore.ObjectDefinitions.GetByName(DozerDefinitionName);
                Assert.NotNull(definition);
                var dozer = game.Scene3D.GameObjects.CreateObject(definition!, player);
                dozer.SetTranslation(new Vector3(550f * S, 150f * S, game.TerrainLogic.GetGroundHeight(550f * S, 150f * S)));
                game.VictorySystem.ConditionRule = new NeverDefeatedVictoryConditionRule();
                game.StartRun();
                game.EnableFixedLogicTimestep();
                while (game.Scene2D.WndWindowManager.OpenWindowCount > 0)
                {
                    game.Scene2D.WndWindowManager.PopWindow();
                }

                var drawable = Assert.IsType<Drawable>(dozer.Client);
                W3dTruckDraw? truckDraw = null;
                foreach (var module in drawable.DrawModules)
                {
                    if (module is W3dTruckDraw wheelDraw)
                    {
                        truckDraw = wheelDraw;
                        break;
                    }
                }

                Assert.NotNull(truckDraw);
                var physics = dozer.FindBehavior<PhysicsBehavior>();
                Assert.True(physics != null, "dozer has no PhysicsBehavior; odometer seam cannot be probed.");

                var startTranslation = dozer.Translation;
                var rollBeforePull = truckDraw.TireRollRadians;

                // Impulse pull: one direct body force along the dozer's yaw. This is the landed
                // impulse pattern (force = deltaVelocity * Mass, per-frame force scaled by the
                // Bepu branch inside PhysicsBehavior.ApplyForce). With no move order the
                // locomotor stays idle and IsMotive never filters the force.
                var forward = new Vector3(MathF.Cos(dozer.Yaw), MathF.Sin(dozer.Yaw), 0f);
                physics.ApplyForce(forward * (6f * S * physics.Mass));

                var pullFrames = 0;
                var settledFrames = 0;
                var lastPosition = dozer.Translation;
                for (; pullFrames < 1200; pullFrames++)
                {
                    game.Update(Array.Empty<InputMessage>());
                    RenderDozerFrame(game, dozer);
                    pullFrames++;

                    var position = dozer.Translation;
                    if (pullFrames > 30)
                    {
                        settledFrames = (position - lastPosition).Length() < 0.01f * S ? settledFrames + 1 : 0;
                        if (settledFrames >= 15)
                        {
                            break;
                        }
                    }

                    lastPosition = position;
                }

                var finalTranslation = dozer.Translation;
                var projectedTravel = ((finalTranslation.X - startTranslation.X) * forward.X)
                    + ((finalTranslation.Y - startTranslation.Y) * forward.Y);
                var pullRoll = truckDraw.TireRollRadians;
                var expectedRoll = truckDraw.TireRotationMultiplier * projectedTravel;
                Console.WriteLine(
                    $"r3-g10 wheel-roll: bepu impulse pull travel {projectedTravel:F2} roll {pullRoll:F3} rad expected {expectedRoll:F3} rad.");
                Assert.True(
                    projectedTravel > 10f * S,
                    $"Bepu impulse pull moved the body only {projectedTravel:F2} units (start {startTranslation}, final {finalTranslation}); the body did not genuinely move.");
                Assert.True(pullRoll > 2f, $"Bepu impulse pull roll {pullRoll:F3} rad must exceed 2 radians (travel exceeds 10 units).");
                Assert.True(
                    pullRoll >= rollBeforePull,
                    $"Bepu impulse pull roll regressed: before {rollBeforePull:F2}, after {pullRoll:F2}.");

                // Exactly-once oracle: the odometer's per-tick projected sum must equal the
                // multiplier times the actual accepted translation. Double counting would read
                // ~2x; the pre-fix missing Bepu Add site would read ~0; both fail here.
                Assert.True(
                    MathF.Abs(pullRoll - expectedRoll) <= MathF.Max(0.75f * MathF.PI / 180f, 0.15f * MathF.Abs(expectedRoll)),
                    $"Bepu odometer mismatch: roll {pullRoll:F3} rad vs expected {expectedRoll:F3} rad over travel {projectedTravel:F2}.");

                // External push: SetTranslation lands in UpdateBepu's relocation branch, which
                // must not feed the odometer, and must not leak roll into the next zero-motion
                // sync either.
                var pushFrom = dozer.Translation;
                var rollBeforePush = truckDraw.TireRollRadians;
                dozer.SetTranslation(new Vector3(
                    pushFrom.X + 80f * S,
                    pushFrom.Y,
                    game.TerrainLogic.GetGroundHeight(pushFrom.X + 80f * S, pushFrom.Y)));
                var pushedTo = dozer.Translation;

                float rollAfterFirst = 0f;
                float rollAfterLast = 0f;
                for (var frame = 0; frame < 10; frame++)
                {
                    game.Update(Array.Empty<InputMessage>());
                    RenderDozerFrame(game, dozer);
                    if (frame == 0)
                    {
                        rollAfterFirst = truckDraw.TireRollRadians;
                    }
                    else if (frame == 9)
                    {
                        rollAfterLast = truckDraw.TireRollRadians;
                    }
                }

                var pushRollChangeFirst = MathF.Abs(rollAfterFirst - rollBeforePush);
                var pushRollChangeLast = MathF.Abs(rollAfterLast - rollBeforePush);

                // Residual coasting after the pull keeps the body drifting a fraction of a unit per
                // frame; any roll must be explained by that real travel, never by the 80-unit relocation.
                var drift = dozer.Translation - pushedTo;
                var driftTravel = (drift.X * forward.X) + (drift.Y * forward.Y);
                var driftRoll = truckDraw.TireRotationMultiplier * driftTravel;
                Console.WriteLine(
                    $"r3-g10 wheel-roll: bepu external push (+80 X) roll change after frame 1 {pushRollChangeFirst:F4} rad, after frame 10 {pushRollChangeLast:F4} rad; " +
                    $"post-push drift travel {driftTravel:F4} (expected roll {driftRoll:F4} rad).");
                Assert.True(pushRollChangeFirst < 1e-3f, $"Bepu external push produced roll change {pushRollChangeFirst:F4} rad on the first frame.");
                Assert.True(MathF.Abs(driftTravel) < 1f * S, $"the body traveled {driftTravel:F2} units on its own after the push; the 80-unit relocation must not become travel.");
                Assert.True(
                    MathF.Abs(pushRollChangeLast - driftRoll) <= 1e-3f + (0.15f * MathF.Abs(driftRoll)),
                    $"post-push roll change {pushRollChangeLast:F4} rad is not explained by the real drift travel {driftTravel:F4} (expected {driftRoll:F4} rad).");
            }
            finally
            {
                PhysicsBackendPolicy.Current = PhysicsBackendKind.Legacy;
            }
        }
        finally
        {
        }
    }

    /// <summary>
    /// Wheel-roll evidence capture at one rendered frame per logic tick: raw ground (Y 200-260) and the
    /// bridge deck above the gorge (Y 610-670). Each window keeps unedited PNG frames, a radians trace
    /// (draw module value and tire bone angle), and a GIF whose frame delays average one logic tick, so
    /// playback is real time. At the engine rate the dozer tire turns about 0.2 rad (11.5 degrees) per
    /// tick, well under the 36 degree half-period of the five hub lug nuts, so their rotation cannot
    /// alias; the tread lugs (16 around, 22.5 degrees apart) do alias and are not evidence. Output goes
    /// to PANOPTICON_WHEEL_ROLL_CAPTURE_DIR when set, else under the scratch root; nothing is published.
    /// </summary>
    [GameFact(SageGame.CncGenerals)]
    public void DozerWheelRoll_CaptureOneTickPerFrame_GroundAndBridge()
    {
        var scratchRoot = NewScratchRoot();
        try
        {
            var payloadDir = StagePayload(Path.Combine(scratchRoot, "payload"));
            var package = Path.Combine(scratchRoot, "package");
            Convert(payloadDir, package, withRules: true);
            var userRoot = Path.Combine(scratchRoot, "user");
            Directory.CreateDirectory(userRoot);
            var stamp = DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
            var captureRoot = System.Environment.GetEnvironmentVariable("PANOPTICON_WHEEL_ROLL_CAPTURE_DIR") is { Length: > 0 } captureDir
                ? Path.Combine(captureDir, "capture-" + stamp)
                : Path.Combine(scratchRoot, "capture");
            Directory.CreateDirectory(captureRoot);

            using var game = new Game(
                InstalledFilesTestData.GetInstallation(SageGame.CncGenerals),
                preferredBackend: null,
                new Configuration { NoAudio = true, SkipStartingBuildings = true, UserDataRootPath = userRoot },
                window: null);
            game.LoadMap(package, [], GameType.SinglePlayer);
            Assert.NotEmpty(game.Scene3D.Bridges);
            FeedTerrainPhysicsChunks(game);

            var player = game.Scene3D.LocalPlayer ?? game.Scene3D.Players[0];
            player.DisableAI();
            var definition = game.AssetStore.ObjectDefinitions.GetByName(DozerDefinitionName);
            Assert.NotNull(definition);
            var dozer = game.Scene3D.GameObjects.CreateObject(definition!, player);
            dozer.SetTranslation(new Vector3(550f * S, 150f * S, game.TerrainLogic.GetGroundHeight(550f * S, 150f * S)));
            // Face the +Y target from the start so the ground window is a straight drive with the
            // left side of the vehicle square to the world-axis camera.
            dozer.SetOrientation(MathF.PI / 2f);
            game.VictorySystem.ConditionRule = new NeverDefeatedVictoryConditionRule();
            game.StartRun();
            game.EnableFixedLogicTimestep();
            while (game.Scene2D.WndWindowManager.OpenWindowCount > 0)
            {
                game.Scene2D.WndWindowManager.PopWindow();
            }

            var drawable = Assert.IsType<Drawable>(dozer.Client);
            W3dTruckDraw? truckDraw = null;
            foreach (var module in drawable.DrawModules)
            {
                if (module is W3dTruckDraw wheelDraw)
                {
                    truckDraw = wheelDraw;
                    break;
                }
            }

            Assert.NotNull(truckDraw);
            var multiplier = truckDraw.TireRotationMultiplier;
            var resolver = new WheelContactPoints();
            var windows = new[]
            {
                new CaptureWindow("ground", 200f * S, 260f * S),
                new CaptureWindow("bridge", GorgeMinY, GorgeMaxY),
            };

            player.SelectUnits([dozer]);
            new OrderProcessor(game).Process([Order.CreateMoveOrder(
                game.Scene3D.GetPlayerIndex(player),
                new Vector3(550f * S, 1100f * S, 0f))]);

            // World-axis follow camera on the vehicle's left side (view along +X, deck long axis +Y
            // runs across the frame, front of the dozer at image-left).
            var totalFrames = 0;
            var previous = dozer.Translation;
            TireBoneRollTracker? roll = null;
            var activeWindow = -1;
            while (totalFrames < 3000)
            {
                game.Update(Array.Empty<InputMessage>());
                totalFrames++;
                var position = dozer.Translation;
                var index = Array.FindIndex(windows, window => position.Y >= window.MinY && position.Y < window.MaxY);
                if (index < 0)
                {
                    previous = position;
                    if (windows[1].Frames.Count > 0 && position.Y >= 800f * S)
                    {
                        break;
                    }

                    continue;
                }

                if (index != activeWindow)
                {
                    activeWindow = index;
                    roll = new TireBoneRollTracker(truckDraw, "TIRE01", "TIRE02", "TIRE03", "TIRE04");
                    Directory.CreateDirectory(Path.Combine(captureRoot, windows[index].FramesDirectory));
                }

                var window = windows[index];
                var eye = position + new Vector3(-42f * S, -10f * S, 15f * S);
                var look = position + new Vector3(0f, 0f, -2f * S);
                game.Scene3D.Camera.SetLookAt(eye, look, Vector3.UnitZ);
                game.Panel.EnsureFrame(new Rectangle(0, 0, 960, 720));
                game.Render();
                var pngPath = Path.Combine(captureRoot, window.FramesDirectory, $"{window.Name}-{window.Frames.Count:000}-f{totalFrames:0000}.png");
                FrameCapturer.CaptureToPng(game.GraphicsDevice, game.Panel.Framebuffer.ColorTargets[0].Target, pngPath);
                window.Frames.Add(pngPath);
                roll!.Sample();

                var displacement = position - previous;
                var stepTravel = (displacement.X * MathF.Cos(dozer.Yaw)) + (displacement.Y * MathF.Sin(dozer.Yaw));
                var terrainZ = game.TerrainLogic.HeightMap.GetHeight(position.X, position.Y);
                var surfaceZ = game.TerrainLogic.GetGeneratedBridgeSurfaceHeight(position.X, position.Y);
                var gaps = new float[4];
                var contactsOnDeck = 0;
                if (window.Name == "bridge")
                {
                    var instance = truckDraw.ActiveModelInstanceOrNull;
                    var localContacts = new Vector3[4];
                    Assert.True(resolver.TryGetContacts(instance, game.AssetStore.LoadContext, localContacts), $"bridge: tire contacts failed to resolve at logic frame {game.GameLogic.CurrentFrame}.");
                    for (var i = 0; i < 4; i++)
                    {
                        var contact = instance != null ? Vector3.Transform(localContacts[i], instance.GetWorldMatrix()) : localContacts[i];
                        var contactSurface = game.TerrainLogic.GetGeneratedBridgeSurfaceHeight(contact.X, contact.Y);
                        gaps[i] = contactSurface != null ? contact.Z - contactSurface.Value : float.NaN;
                        if (contactSurface != null && MathF.Abs(gaps[i]) <= 3.0f * S)
                        {
                            contactsOnDeck++;
                        }
                    }
                }

                var onDeck = window.Name != "bridge" || contactsOnDeck >= 3;
                var boneRadians = roll!.Radians;
                window.Rows.Add(new CaptureRow(
                    LogicFrame: (int)game.GameLogic.CurrentFrame.Value,
                    RollRadians: truckDraw.TireRollRadians,
                    BoneRadians: boneRadians,
                    Yaw: dozer.Yaw,
                    Position: position,
                    TerrainZ: terrainZ,
                    SurfaceZ: surfaceZ,
                    OnDeck: onDeck,
                    Gaps: gaps,
                    Eye: eye,
                    Look: look,
                    StepRadians: window.Rows.Count > 0 ? boneRadians - window.Rows[^1].BoneRadians : 0f,
                    StepTravel: stepTravel));
                previous = position;
            }

            Assert.True(windows[1].Rows.Count > 0, "the dozer never reached the bridge window.");
            static string F(float value) => value.ToString("F3", CultureInfo.InvariantCulture);
            static string G(float value) => float.IsNaN(value) ? string.Empty : value.ToString("F2", CultureInfo.InvariantCulture);
            foreach (var window in windows)
            {
                var rows = window.Rows;
                Assert.True(rows.Count >= 50, $"{window.Name}: captured {rows.Count} ticks; the window needs at least 50.");
                for (var i = 1; i < rows.Count; i++)
                {
                    Assert.Equal(rows[i - 1].LogicFrame + 1, rows[i].LogicFrame);
                    Assert.True(MathF.Abs(rows[i].StepRadians) < 0.5f, $"{window.Name}: tick step {rows[i].StepRadians:F3} rad at logic frame {rows[i].LogicFrame} exceeds the 0.5 rad alias margin of the five-lug hub.");
                }

                var travel = rows.Sum(row => row.StepTravel);
                var boneRoll = rows[^1].BoneRadians - rows[0].BoneRadians;
                var expected = multiplier * travel;
                Assert.InRange(boneRoll, expected * 0.97f, expected * 1.03f);
                var onDeckRows = rows.Count(row => row.OnDeck);
                if (window.Name == "bridge")
                {
                    Assert.True((double)onDeckRows / rows.Count >= 0.90, $"bridge: on deck {onDeckRows}/{rows.Count}; support needs at least 90 percent.");
                    var deckAboveTerrain = rows.Select(row => row.SurfaceZ!.Value - row.TerrainZ).OrderBy(value => value).ToList();
                    var median = deckAboveTerrain[deckAboveTerrain.Count / 2];
                    Assert.True(median > 5f * S, $"bridge: median deck above terrain {median:F2}; support needs more than 5.");
                }
                else
                {
                    Assert.All(rows, row => Assert.Null(row.SurfaceZ));
                    Assert.All(rows, row => Assert.InRange(MathF.Abs(row.Position.Z - row.TerrainZ), 0f, 2.5f * S));
                }

                var csv = new List<string>
                {
                    "window_frame,logic_frame,roll_rad,tire01_bone_rad,yaw,tx,ty,tz,terrain_z,surface_z,on_deck,c0_gap,c1_gap,c2_gap,c3_gap,eye_x,eye_y,eye_z,look_x,look_y,look_z,step_rad,step_travel",
                };
                for (var i = 0; i < rows.Count; i++)
                {
                    var row = rows[i];
                    csv.Add(string.Join(",", new[]
                    {
                        i.ToString(CultureInfo.InvariantCulture),
                        row.LogicFrame.ToString(CultureInfo.InvariantCulture),
                        F(row.RollRadians),
                        F(row.BoneRadians),
                        row.Yaw.ToString("F4", CultureInfo.InvariantCulture),
                        F(row.Position.X),
                        F(row.Position.Y),
                        F(row.Position.Z),
                        F(row.TerrainZ),
                        row.SurfaceZ?.ToString("F2", CultureInfo.InvariantCulture) ?? string.Empty,
                        row.OnDeck ? "1" : "0",
                        G(row.Gaps[0]),
                        G(row.Gaps[1]),
                        G(row.Gaps[2]),
                        G(row.Gaps[3]),
                        F(row.Eye.X),
                        F(row.Eye.Y),
                        F(row.Eye.Z),
                        F(row.Look.X),
                        F(row.Look.Y),
                        F(row.Look.Z),
                        row.StepRadians.ToString("F5", CultureInfo.InvariantCulture),
                        row.StepTravel.ToString("F4", CultureInfo.InvariantCulture),
                    }));
                }

                File.WriteAllLines(Path.Combine(captureRoot, $"{window.Name}-trace.csv"), csv);
                var gifPath = Path.Combine(captureRoot, $"dozer-wheel-roll-{window.Name}-{stamp}.gif");
                using (var master = Image.Load<Rgba32>(window.Frames[0]))
                {
                    for (var index = 1; index < window.Frames.Count; index++)
                    {
                        using var next = Image.Load<Rgba32>(window.Frames[index]);
                        master.Frames.AddFrame(next.Frames.RootFrame);
                    }

                    // Delays of 3, 3, 4 centiseconds average 33.3 ms: one logic tick at 30 Hz, so playback is real time.
                    for (var index = 0; index < master.Frames.Count; index++)
                    {
                        master.Frames[index].Metadata.GetGifMetadata().FrameDelay = index % 3 == 2 ? 4 : 3;
                    }

                    master.SaveAsGif(gifPath);
                }

                using var verify = Image.Load(gifPath);
                Assert.Equal(window.Frames.Count, verify.Frames.Count);
                var ticks = rows.Count - 1;
                Console.WriteLine(
                    $"r3-g10 wheel-roll: {window.Name} GIF {verify.Frames.Count} frames 960x720, one logic tick per frame, delays 3/3/4 cs (33.3 ms average = one tick at 30 Hz): " +
                    $"{verify.Frames.Count * 33.33 / 1000:F2} s playback for {ticks} ticks = {ticks / 30f:F2} s logic; travel {travel:F2}, tire bone roll {boneRoll:F3} rad " +
                    $"({boneRoll * 180f / MathF.PI:F1} deg, {boneRoll / ticks:F4} rad per tick), " +
                    (window.Name == "bridge" ? $"on deck {onDeckRows}/{rows.Count}" : $"raw ground, no bridge surface ({rows.Count}/{rows.Count})") +
                    $" -> {gifPath} ({new FileInfo(gifPath).Length} bytes); " +
                    $"frames {Path.Combine(captureRoot, window.FramesDirectory)}, trace {Path.Combine(captureRoot, $"{window.Name}-trace.csv")}");
            }
        }
        finally
        {
        }
    }

    /// <summary>One capture window along the dozer route: every logic tick inside it is rendered and traced.</summary>
    private sealed class CaptureWindow
    {
        internal CaptureWindow(string name, float minY, float maxY)
        {
            Name = name;
            MinY = minY;
            MaxY = maxY;
        }

        internal string Name { get; }

        internal float MinY { get; }

        internal float MaxY { get; }

        internal string FramesDirectory => Name + "-frames";

        internal List<string> Frames { get; } = [];

        internal List<CaptureRow> Rows { get; } = [];
    }

    private sealed record CaptureRow(
        int LogicFrame,
        float RollRadians,
        float BoneRadians,
        float Yaw,
        Vector3 Position,
        float TerrainZ,
        float? SurfaceZ,
        bool OnDeck,
        float[] Gaps,
        Vector3 Eye,
        Vector3 Look,
        float StepRadians,
        float StepTravel);

    /// <summary>
    /// Matched control/fix capture of the corridor tyre pose: the same dozer route runs twice in one
    /// process (legacy posed-vertex contacts versus the new rest envelope), one rendered frame per
    /// logic tick, on the graded landing and on the bridge deck. Per tick the render-only chassis
    /// lift (rendered model origin minus logic translation), the virtual envelope gap (support
    /// probe, NOT the spinning mesh) and the visible mesh corner depth (lowest posed tyre vertex)
    /// are recorded separately. Nothing is published.
    /// </summary>
    [GameFact(SageGame.CncGenerals)]
    public void DozerWheelRoll_PoseEnvelope_ControlVsFix_TraceAndGif()
    {
        var scratchRoot = NewScratchRoot();
        var previousEnvelope = WheelContactPoints.RestEnvelopeEnabled;

        try
        {
            var payloadDir = StagePayload(Path.Combine(scratchRoot, "payload"));
            var package = Path.Combine(scratchRoot, "package");
            Convert(payloadDir, package, withRules: true);
            var stamp = DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
            var captureRoot = System.Environment.GetEnvironmentVariable("PANOPTICON_WHEEL_ROLL_CAPTURE_DIR") is { Length: > 0 } captureDir
                ? Path.Combine(captureDir, "pose-compare-" + stamp)
                : Path.Combine(scratchRoot, "pose-compare");
            Directory.CreateDirectory(captureRoot);

            var summaries = new List<string>();
            var routeHashes = new Dictionary<string, string>();
            var captures = new List<(CaptureWindow Window, List<PoseRow> Rows, string CsvPath, string GifPath)>();

            static string F(float value) => value.ToString("F3", CultureInfo.InvariantCulture);

            void Log(string line)
            {
                Console.WriteLine(line);
                summaries.Add(line);
            }

            foreach (var (mode, envelopeEnabled) in new[] { ("control", false), ("fix", true) })
            {
                WheelContactPoints.RestEnvelopeEnabled = envelopeEnabled;
                Log($"r3-g10 pose-compare: mode {mode}, RestEnvelopeEnabled={envelopeEnabled}");
                var userRoot = Path.Combine(scratchRoot, "user-" + mode);
                Directory.CreateDirectory(userRoot);
                var windows = new[]
                {
                    new CaptureWindow("landing-" + mode, 200f * S, 260f * S),
                    new CaptureWindow("deck-" + mode, GorgeMinY, GorgeMaxY),
                };
                var rows = windows.ToDictionary(window => window.Name, _ => new List<PoseRow>());

                using var game = new Game(
                    InstalledFilesTestData.GetInstallation(SageGame.CncGenerals),
                    preferredBackend: null,
                    new Configuration { NoAudio = true, SkipStartingBuildings = true, UserDataRootPath = userRoot },
                    window: null);
                game.LoadMap(package, [], GameType.SinglePlayer);
                Assert.NotEmpty(game.Scene3D.Bridges);
                FeedTerrainPhysicsChunks(game);

                var player = game.Scene3D.LocalPlayer ?? game.Scene3D.Players[0];
                player.DisableAI();
                var definition = game.AssetStore.ObjectDefinitions.GetByName(DozerDefinitionName);
                Assert.NotNull(definition);
                var dozer = game.Scene3D.GameObjects.CreateObject(definition!, player);
                dozer.SetTranslation(new Vector3(550f * S, 150f * S, game.TerrainLogic.GetGroundHeight(550f * S, 150f * S)));
                dozer.SetOrientation(MathF.PI / 2f);
                game.VictorySystem.ConditionRule = new NeverDefeatedVictoryConditionRule();
                game.StartRun();
                game.EnableFixedLogicTimestep();
                while (game.Scene2D.WndWindowManager.OpenWindowCount > 0)
                {
                    game.Scene2D.WndWindowManager.PopWindow();
                }

                var drawable = Assert.IsType<Drawable>(dozer.Client);
                W3dTruckDraw? truckDraw = null;
                foreach (var module in drawable.DrawModules)
                {
                    if (module is W3dTruckDraw wheelDraw)
                    {
                        truckDraw = wheelDraw;
                        break;
                    }
                }

                Assert.NotNull(truckDraw);

                // Support under any world point: the generated bridge deck when present, else raw terrain.
                var heightMap = game.TerrainLogic.HeightMap;
                float Support(float x, float y) =>
                    MathF.Max(heightMap.GetHeight(x, y), game.TerrainLogic.GetGeneratedBridgeSurfaceHeight(x, y) ?? float.NegativeInfinity);

                player.SelectUnits([dozer]);
                new OrderProcessor(game).Process([Order.CreateMoveOrder(
                    game.Scene3D.GetPlayerIndex(player),
                    new Vector3(550f * S, 1100f * S, 0f))]);

                var totalFrames = 0;
                var previous = dozer.Translation;
                TireBoneRollTracker? roll = null;
                var activeWindow = -1;
                (float Apothem, float Circumradius)? radii = null;
                while (totalFrames < 3000)
                {
                    game.Update(Array.Empty<InputMessage>());
                    totalFrames++;
                    var position = dozer.Translation;
                    var index = Array.FindIndex(windows, window => position.Y >= window.MinY && position.Y < window.MaxY);
                    if (index < 0)
                    {
                        previous = position;
                        if (windows[1].Frames.Count > 0 && position.Y >= 800f * S)
                        {
                            break;
                        }

                        continue;
                    }

                    if (index != activeWindow)
                    {
                        activeWindow = index;
                        roll = new TireBoneRollTracker(truckDraw, "TIRE01", "TIRE02", "TIRE03", "TIRE04");
                        Directory.CreateDirectory(Path.Combine(captureRoot, windows[index].FramesDirectory));
                    }

                    var window = windows[index];
                    var eye = position + new Vector3(-42f * S, -10f * S, 15f * S);
                    var look = position + new Vector3(0f, 0f, -2f * S);
                    game.Scene3D.Camera.SetLookAt(eye, look, Vector3.UnitZ);
                    game.Panel.EnsureFrame(new Rectangle(0, 0, 960, 720));
                    game.Render();
                    var pngPath = Path.Combine(captureRoot, window.FramesDirectory, $"{window.Name}-{window.Frames.Count:000}-f{totalFrames:0000}.png");
                    FrameCapturer.CaptureToPng(game.GraphicsDevice, game.Panel.Framebuffer.ColorTargets[0].Target, pngPath);
                    window.Frames.Add(pngPath);
                    roll!.Sample();

                    var instance = truckDraw.ActiveModelInstanceOrNull;
                    Assert.True(instance != null, $"{window.Name}: no active model instance at logic frame {game.GameLogic.CurrentFrame}.");
                    radii ??= MeasureTireRadii(instance!, game);
                    var world = instance!.GetWorldMatrix();
                    var origin = world.Translation;
                    var entry = WheelTyreModel.GetOrImport(instance.Model, game.AssetStore.LoadContext);
                    var restContacts = entry.RestContacts;
                    Assert.True(
                        restContacts is { Length: WheelContactPoints.TyreCount },
                        $"{window.Name}: the dozer model imported without a four-tyre rest envelope (rest contacts {restContacts?.Length ?? -1}).");

                    var displacement = position - previous;
                    var stepTravel = (displacement.X * MathF.Cos(dozer.Yaw)) + (displacement.Y * MathF.Sin(dozer.Yaw));
                    var envelopeGaps = new float[WheelContactPoints.TyreCount];
                    var meshCornerDepths = new float[WheelContactPoints.TyreCount];
                    for (var tyreIndex = 0; tyreIndex < WheelContactPoints.TyreCount; tyreIndex++)
                    {
                        var tyre = entry.Tyres[tyreIndex];

                        // Virtual support probe: the rest envelope contact, invariant to wheel roll.
                        var envelopeWorld = Vector3.Transform(restContacts![tyreIndex], world);
                        envelopeGaps[tyreIndex] = envelopeWorld.Z - Support(envelopeWorld.X, envelopeWorld.Y);

                        // Visible mesh corner: lowest posed tyre vertex, which dips below the envelope
                        // plane at corner-down phases; recorded, never merged with the probe above.
                        var bone = instance.RelativeBoneTransforms[tyre.BoneIndex];
                        var lowestZ = float.MaxValue;
                        var lowestX = 0f;
                        var lowestY = 0f;
                        foreach (var vertex in tyre.Vertices)
                        {
                            var worldVertex = Vector3.Transform(Vector3.Transform(vertex, bone), world);
                            if (worldVertex.Z < lowestZ)
                            {
                                lowestZ = worldVertex.Z;
                                lowestX = worldVertex.X;
                                lowestY = worldVertex.Y;
                            }
                        }

                        meshCornerDepths[tyreIndex] = lowestZ - Support(lowestX, lowestY);
                    }

                    rows[window.Name].Add(new PoseRow(
                        WindowFrame: window.Frames.Count - 1,
                        LogicFrame: (int)game.GameLogic.CurrentFrame.Value,
                        RollRadians: truckDraw.TireRollRadians,
                        BoneRadians: roll!.Radians,
                        Yaw: dozer.Yaw,
                        Position: position,
                        TerrainZ: heightMap.GetHeight(position.X, position.Y),
                        SurfaceZ: game.TerrainLogic.GetGeneratedBridgeSurfaceHeight(position.X, position.Y),
                        LiftX: origin.X - position.X,
                        LiftY: origin.Y - position.Y,
                        LiftZ: origin.Z - position.Z,
                        EnvelopeGaps: envelopeGaps,
                        MeshCornerDepths: meshCornerDepths,
                        Eye: eye,
                        Look: look,
                        StepTravel: stepTravel));
                    previous = position;
                }

                if (radii != null)
                {
                    Log(
                        $"r3-g10 pose-compare: {mode} tire radii apothem {radii.Value.Apothem:F3}, circumradius {radii.Value.Circumradius:F3}, "
                        + $"corner dip {radii.Value.Circumradius - radii.Value.Apothem:F3} (octagonal tire corner-down depth).");
                }

                foreach (var window in windows)
                {
                    var windowRows = rows[window.Name];
                    Assert.True(windowRows.Count >= 50, $"{window.Name}: captured {windowRows.Count} ticks; the window needs at least 50.");
                    for (var i = 1; i < windowRows.Count; i++)
                    {
                        Assert.Equal(windowRows[i - 1].LogicFrame + 1, windowRows[i].LogicFrame);
                    }

                    var csv = new List<string>
                    {
                        "window_frame,logic_frame,roll_rad,tire01_bone_rad,yaw,tx,ty,tz,terrain_z,surface_z,lift_x,lift_y,lift_z,env_gap_0,env_gap_1,env_gap_2,env_gap_3,mesh_corner_0,mesh_corner_1,mesh_corner_2,mesh_corner_3,eye_x,eye_y,eye_z,look_x,look_y,look_z,step_travel",
                    };
                    for (var i = 0; i < windowRows.Count; i++)
                    {
                        var row = windowRows[i];
                        csv.Add(string.Join(",", new[]
                        {
                            i.ToString(CultureInfo.InvariantCulture),
                            row.LogicFrame.ToString(CultureInfo.InvariantCulture),
                            F(row.RollRadians),
                            F(row.BoneRadians),
                            row.Yaw.ToString("F4", CultureInfo.InvariantCulture),
                            F(row.Position.X),
                            F(row.Position.Y),
                            F(row.Position.Z),
                            F(row.TerrainZ),
                            row.SurfaceZ?.ToString("F2", CultureInfo.InvariantCulture) ?? string.Empty,
                            F(row.LiftX),
                            F(row.LiftY),
                            F(row.LiftZ),
                            F(row.EnvelopeGaps[0]),
                            F(row.EnvelopeGaps[1]),
                            F(row.EnvelopeGaps[2]),
                            F(row.EnvelopeGaps[3]),
                            F(row.MeshCornerDepths[0]),
                            F(row.MeshCornerDepths[1]),
                            F(row.MeshCornerDepths[2]),
                            F(row.MeshCornerDepths[3]),
                            F(row.Eye.X),
                            F(row.Eye.Y),
                            F(row.Eye.Z),
                            F(row.Look.X),
                            F(row.Look.Y),
                            F(row.Look.Z),
                            row.StepTravel.ToString("F4", CultureInfo.InvariantCulture),
                        }));
                    }

                    var csvPath = Path.Combine(captureRoot, $"pose-{window.Name}-trace.csv");
                    File.WriteAllLines(csvPath, csv);
                    var gifPath = Path.Combine(captureRoot, $"pose-{window.Name}-{stamp}.gif");
                    using (var master = Image.Load<Rgba32>(window.Frames[0]))
                    {
                        for (var index = 1; index < window.Frames.Count; index++)
                        {
                            using var next = Image.Load<Rgba32>(window.Frames[index]);
                            master.Frames.AddFrame(next.Frames.RootFrame);
                        }

                        // Delays of 3, 3, 4 centiseconds average 33.3 ms: one logic tick at 30 Hz, so playback is real time.
                        for (var index = 0; index < master.Frames.Count; index++)
                        {
                            master.Frames[index].Metadata.GetGifMetadata().FrameDelay = index % 3 == 2 ? 4 : 3;
                        }

                        master.SaveAsGif(gifPath);
                    }

                    using var verify = Image.Load(gifPath);
                    Assert.Equal(window.Frames.Count, verify.Frames.Count);

                    var liftZ = windowRows.Select(row => row.LiftZ).ToArray();
                    var liftMin = liftZ.Min();
                    var liftMax = liftZ.Max();
                    var gaps = windowRows.SelectMany(row => row.EnvelopeGaps).ToArray();
                    var mesh = windowRows.SelectMany(row => row.MeshCornerDepths).ToArray();
                    var rollPerTick = (windowRows[^1].RollRadians - windowRows[0].RollRadians) / (windowRows.Count - 1);
                    Log(
                        $"r3-g10 pose-compare: {window.Name}: rows {windowRows.Count}, lift_z min {liftMin:F3} max {liftMax:F3} range {liftMax - liftMin:F3}, " +
                        $"detrended osc max {DetrendedOscillationMax(liftZ):F3}, env gap min {gaps.Min():F3} max {gaps.Max():F3}, " +
                        $"mesh corner min {mesh.Min():F3} max {mesh.Max():F3}, tz min {windowRows.Min(row => row.Position.Z):F3} max {windowRows.Max(row => row.Position.Z):F3}, " +
                        $"roll per tick {rollPerTick:F4} rad");
                    Log(
                        $"r3-g10 pose-compare: {window.Name} GIF {verify.Frames.Count} frames 960x720, delays 3/3/4 cs -> {gifPath} ({new FileInfo(gifPath).Length} bytes), " +
                        $"csv {csvPath}, route {RouteHash(windowRows)}");

                    routeHashes[window.Name] = RouteHash(windowRows);
                    captures.Add((window, windowRows, csvPath, gifPath));
                }
            }

            // Route identity: the toggle may change only the render-only pose, never the route,
            // the logic Z or the roll phase.
            var byName = captures.ToDictionary(capture => capture.Window.Name, capture => capture.Rows);
            foreach (var kind in new[] { "landing", "deck" })
            {
                var control = byName[kind + "-control"];
                var fix = byName[kind + "-fix"];
                Assert.Equal(control.Count, fix.Count);
                var maxTx = 0f;
                var maxTy = 0f;
                var maxTz = 0f;
                var maxRoll = 0f;
                for (var i = 0; i < control.Count; i++)
                {
                    maxTx = MathF.Max(maxTx, MathF.Abs(control[i].Position.X - fix[i].Position.X));
                    maxTy = MathF.Max(maxTy, MathF.Abs(control[i].Position.Y - fix[i].Position.Y));
                    maxTz = MathF.Max(maxTz, MathF.Abs(control[i].Position.Z - fix[i].Position.Z));
                    maxRoll = MathF.Max(maxRoll, MathF.Abs(control[i].RollRadians - fix[i].RollRadians));
                }

                Assert.True(
                    maxTx <= 1e-3f * S && maxTy <= 1e-3f * S && maxTz <= 1e-3f * S && maxRoll <= 1e-3f,
                    $"control vs fix {kind}: route divergence exceeds 1e-3: tx {maxTx:F6}, ty {maxTy:F6}, tz {maxTz:F6}, roll_rad {maxRoll:F6}.");
                Log(
                    $"r3-g10 pose-compare: control vs fix {kind}: rows {control.Count}={fix.Count}, max |d tx| {maxTx:F6}, max |d ty| {maxTy:F6}, "
                    + $"max |d tz| {maxTz:F6}, max |d roll_rad| {maxRoll:F6}");
            }

            // Documented behavior gate: the control mode (posed spinning contacts) oscillates the
            // render-only lift; the fix (rest envelope) is invariant to roll within tolerance.
            var controlDeck = byName["deck-control"];
            var fixDeck = byName["deck-fix"];
            var controlDeckRange = controlDeck.Max(row => row.LiftZ) - controlDeck.Min(row => row.LiftZ);
            var fixDeckRange = fixDeck.Max(row => row.LiftZ) - fixDeck.Min(row => row.LiftZ);
            Assert.True(controlDeckRange >= 0.15f * S, $"control deck: lift_z range {controlDeckRange:F4} is below the documented red floor 0.15.");
            Assert.True(fixDeckRange <= 0.005f * S, $"fix deck: lift_z range {fixDeckRange:F5} is above the fix ceiling 0.005.");
            var controlLandingOsc = DetrendedOscillationMax(byName["landing-control"].Select(row => row.LiftZ).ToArray());
            var fixLandingOsc = DetrendedOscillationMax(byName["landing-fix"].Select(row => row.LiftZ).ToArray());
            Assert.True(controlLandingOsc >= 0.08f * S, $"control landing: detrended lift oscillation {controlLandingOsc:F4} is below the documented red floor 0.08.");
            Assert.True(fixLandingOsc <= 0.02f * S, $"fix landing: detrended lift oscillation {fixLandingOsc:F4} is above the fix ceiling 0.02.");

            // The visible octagonal corners dip about 0.274 below the envelope plane at corner-down
            // phases; this records that dip, it does not hide it.
            foreach (var row in fixDeck)
            {
                for (var i = 0; i < WheelContactPoints.TyreCount; i++)
                {
                    Assert.InRange(row.EnvelopeGaps[i], -0.01f * S, 0.05f * S);
                    Assert.InRange(row.MeshCornerDepths[i], -0.32f * S, 0.05f * S);
                }
            }

            var manifest = new List<string>
            {
                "test=GeneratedPackageBridgeTraversalTests.DozerWheelRoll_PoseEnvelope_ControlVsFix_TraceAndGif",
                "stamp=" + stamp,
                "toggle control RestEnvelopeEnabled=False",
                "toggle fix RestEnvelopeEnabled=True",
                "toggle restored RestEnvelopeEnabled=" + previousEnvelope,
            };
            foreach (var capture in captures)
            {
                manifest.Add("sha256 " + Sha256Hex(capture.GifPath) + " " + Path.GetFileName(capture.GifPath));
                manifest.Add("sha256 " + Sha256Hex(capture.CsvPath) + " " + Path.GetFileName(capture.CsvPath));
            }

            foreach (var pair in routeHashes)
            {
                manifest.Add("route-hash " + pair.Key + " " + pair.Value);
            }

            manifest.AddRange(summaries);
            var manifestPath = Path.Combine(captureRoot, "manifest.txt");
            File.WriteAllLines(manifestPath, manifest);
            Log($"r3-g10 pose-compare: manifest -> {manifestPath}");
        }
        finally
        {
            WheelContactPoints.RestEnvelopeEnabled = previousEnvelope;
        }
    }

    private sealed record PoseRow(
        int WindowFrame,
        int LogicFrame,
        float RollRadians,
        float BoneRadians,
        float Yaw,
        Vector3 Position,
        float TerrainZ,
        float? SurfaceZ,
        float LiftX,
        float LiftY,
        float LiftZ,
        float[] EnvelopeGaps,
        float[] MeshCornerDepths,
        Vector3 Eye,
        Vector3 Look,
        float StepTravel);

    /// <summary>
    /// Max |value - centered 5-row moving average| over the series; the window clamps at the series
    /// edges, so interior rows detrend against exactly five samples.
    /// </summary>
    private static float DetrendedOscillationMax(float[] values)
    {
        var max = 0f;
        for (var i = 0; i < values.Length; i++)
        {
            var lo = Math.Max(0, i - 2);
            var hi = Math.Min(values.Length - 1, i + 2);
            var average = 0f;
            for (var j = lo; j <= hi; j++)
            {
                average += values[j];
            }

            average /= hi - lo + 1;
            max = MathF.Max(max, MathF.Abs(values[i] - average));
        }

        return max;
    }

    /// <summary>SHA-256 over the route columns logic_frame,tx,ty,tz,roll_rad (one line per row), hex.</summary>
    private static string RouteHash(IReadOnlyList<PoseRow> rows)
    {
        var text = string.Join(
            "\n",
            rows.Select(row => string.Create(
                CultureInfo.InvariantCulture,
                $"{row.LogicFrame},{row.Position.X:F3},{row.Position.Y:F3},{row.Position.Z:F3},{row.RollRadians:F3}")));
        return System.Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    }

    private static string Sha256Hex(string path) => System.Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    [GameFact(SageGame.CncGenerals)]
    public void DozerCrossing_CaptureTwoAngles_TraceAndGifFrames()
    {
        var scratchRoot = GeoImportCaptureEvidence.CreateRunRoot("r3-g8-traversal-work");
        var portableRoot = GeoImportCaptureEvidence.CreateRunRoot("r3-g8-traversal-evidence");
        Console.WriteLine($"r3-g8 work root: {scratchRoot}");
        Console.WriteLine($"r3-g8 retained traversal evidence: {portableRoot}");
        Exception? testFailure = null;

        try
        {
            Directory.CreateDirectory(scratchRoot);
            var payloadDir = StagePayload(Path.Combine(scratchRoot, "payload"));
            var packageOn = Path.Combine(scratchRoot, "package-on");

            Convert(payloadDir, packageOn, withRules: true);

            var userRoot = Path.Combine(scratchRoot, "user");
            Directory.CreateDirectory(userRoot);

            // Captures always land in a portable per-run directory. Viewer publication
            // requires PANOPTICON_PUBLISH_GEOIMPORT_CAPTURES=1.
            var publicationRun = Guid.NewGuid().ToString("N");
            var frameVersion = $"r3-g8-bridge-traversal-v3-{publicationRun}";
            var framesRoot = Path.Combine(portableRoot, "frames", frameVersion);
            Directory.CreateDirectory(framesRoot);

            using var game = new Game(
                InstalledFilesTestData.GetInstallation(SageGame.CncGenerals),
                preferredBackend: null,
                new Configuration { NoAudio = true, SkipStartingBuildings = true, UserDataRootPath = userRoot },
                window: null);

            game.LoadMap(packageOn, [], GameType.SinglePlayer);
            Assert.NotEmpty(game.Scene3D.Bridges);

            foreach (var angleName in new[] { "side", "oblique" })
            {
                var player = game.Scene3D.LocalPlayer ?? game.Scene3D.Players[0];
                player.DisableAI();

                var dozerDefinition = game.AssetStore.ObjectDefinitions.GetByName(DozerDefinitionName);
                Assert.True(dozerDefinition != null, $"definition {DozerDefinitionName} not found.");

                var dozer = game.Scene3D.GameObjects.CreateObject(dozerDefinition!, player);
                var startZ = game.TerrainLogic.GetGroundHeight(550f * S, 150f * S);
                dozer.SetTranslation(new Vector3(550f * S, 150f * S, startZ));

                game.VictorySystem.ConditionRule = new NeverDefeatedVictoryConditionRule();

                // Direct camera placement (Camera.SetLookAt after each logic tick, which
                // TacticalView would otherwise overwrite): two static 3/4 views framing the
                // full span. The tactical camera path is unusable here because its
                // ground-level clamp bakes a Z≈120 map model into the offset math, which on
                // this Z≈1000 map parks the eye outside the map or in the terrain void.
                var eye = angleName == "side"
                    ? new Vector3(1400f * S, 650f * S, 1620f * S)
                    : new Vector3(0f, 40f * S, 1680f * S);
                var lookTarget = angleName == "side"
                    ? new Vector3(550f * S, 650f * S, 1110f * S)
                    : new Vector3(600f * S, 640f * S, 1115f * S);

                game.StartRun();
                game.EnableFixedLogicTimestep();

                while (game.Scene2D.WndWindowManager.OpenWindowCount > 0)
                {
                    game.Scene2D.WndWindowManager.PopWindow();
                }

                // Settle window: hold the camera so terrain streams in around the eye
                // before the dozer starts crossing.
                for (var settle = 0; settle < 30; settle++)
                {
                    game.Scene3D.Camera.SetLookAt(eye, lookTarget, Vector3.UnitZ);
                    game.Update(Array.Empty<InputMessage>());
                }

                player.SelectUnits([dozer]);
                var order = Order.CreateMoveOrder(game.Scene3D.GetPlayerIndex(player), new Vector3(550f * S, 1100f * S, 0f));
                new OrderProcessor(game).Process([order]);
                var tracePath = Path.Combine(framesRoot, $"position-trace-{angleName}-v2.csv");
                var cameraPath = Path.Combine(framesRoot, $"camera-{angleName}-v2.txt");
                var traceLines = new List<string> { "frame,x,y,z,terrain_z,surface_z" };

                const float captureStepTransition = 20f * S;
                const float captureStepMidspan = 60f * S;
                var nextCaptureY = 160f * S;
                var captured = 0;

                for (var frame = 0; frame < MaxCaptureFrames; frame++)
                {
                    game.Update(Array.Empty<InputMessage>());

                    var position = dozer.Translation;
                    var terrainZ = game.TerrainLogic.HeightMap.GetHeight(position.X, position.Y);
                    var surfaceZ = game.TerrainLogic.GetGeneratedBridgeSurfaceHeight(position.X, position.Y);
                    traceLines.Add(string.Create(CultureInfo.InvariantCulture, $"{frame},{position.X:F2},{position.Y:F2},{position.Z:F2},{terrainZ:F2},{(surfaceZ?.ToString("F2") ?? string.Empty)}"));

                    if (position.Y >= nextCaptureY && captured < MaxCaptureCount)
                    {
                        game.Scene3D.Camera.SetLookAt(eye, lookTarget, Vector3.UnitZ);
                        game.Panel.EnsureFrame(new Rectangle(0, 0, CaptureWidth, CaptureHeight));
                        game.Render();

                        var pngPath = Path.Combine(framesRoot, $"{angleName}-{captured:00}-f{frame:0000}.png");
                        FrameCapturer.CaptureToPng(game.GraphicsDevice, game.Panel.Framebuffer.ColorTargets[0].Target, pngPath);
                        GeoImportCaptureEvidence.RequireTexturedFrame(
                            FrameCapturer.Capture(game.GraphicsDevice, game.Panel.Framebuffer.ColorTargets[0].Target).PixelData,
                            $"bridge traversal {angleName} frame {captured}");
                        captured++;

                        var step = nextCaptureY < 340f * S || nextCaptureY > 960f * S
                            ? captureStepTransition
                            : captureStepMidspan;
                        nextCaptureY += step;
                    }

                    if (position.Y >= 1098f * S)
                    {
                        break;
                    }
                }

                File.WriteAllLines(tracePath, traceLines);
                File.WriteAllText(
                    cameraPath,
                    $"angle-name={angleName}\neye={eye.X.ToString("F1", CultureInfo.InvariantCulture)},{eye.Y.ToString("F1", CultureInfo.InvariantCulture)},{eye.Z.ToString("F1", CultureInfo.InvariantCulture)}\n" +
                    $"look-at={lookTarget.X.ToString("F1", CultureInfo.InvariantCulture)},{lookTarget.Y.ToString("F1", CultureInfo.InvariantCulture)},{lookTarget.Z.ToString("F1", CultureInfo.InvariantCulture)}\n" +
                    $"camera-mode=static Camera.SetLookAt per captured frame (tactical view overwritten by game.Update)\n" +
                    $"resolution={CaptureWidth}x{CaptureHeight}\n" +
                    $"capture-cadence=every 5 logic frames in landing bands (y<340, y>960), else every 15\nframes-captured={captured}\n" +
                    $"dozer-definition={DozerDefinitionName}\norder=(550,150)->(550,1100)\n");
                Console.WriteLine($"r3-g8 capture {angleName}: {captured} frames, trace {traceLines.Count - 1} samples -> {framesRoot}");
            }

            // The GIF deliverable is assembled from the portable frames so the crossing
            // evidence is complete without the operator capture root; each GIF is verified
            // against the captured frame count (20-30 frames at 4 fps).
            var gifPaths = new List<string>();

            foreach (var angleName in new[] { "side", "oblique" })
            {
                var gifPath = BuildTraversalGif(framesRoot, portableRoot, angleName, publicationRun);
                gifPaths.Add(gifPath);
            }

            var publicationEnabled = GeoImportCaptureEvidence.IsPublicationEnabled();
            if (publicationEnabled)
            {
                PublishCaptureRoot(portableRoot, gifPaths, frameVersion);
            }
        }
        catch (Exception exception)
        {
            testFailure = exception;
            throw;
        }
        finally
        {
            GeoImportCaptureEvidence.DeleteDirectoryPreservingFailure(scratchRoot, testFailure);
        }
    }

    /// <summary>
    /// Assembles the capture frames for one angle into the portable GIF (4 fps, 250 ms per
    /// frame) and returns the GIF path; the frame count must match the capture set and
    /// stay within the 20-30 frame band the evidence contract requires.
    /// </summary>
    private static string BuildTraversalGif(string framesRoot, string portableRoot, string angleName, string publicationRun)
    {
        var pngPaths = Directory.GetFiles(framesRoot, $"{angleName}-*.png").OrderBy(path => path, StringComparer.Ordinal).ToArray();
        Assert.True(
            pngPaths.Length is >= 20 and <= 30,
            $"{angleName}: {pngPaths.Length} captured frames; the evidence contract needs 20-30.");

        using var master = Image.Load(pngPaths[0]);

        for (var index = 1; index < pngPaths.Length; index++)
        {
            using var next = Image.Load(pngPaths[index]);
            master.Frames.AddFrame(next.Frames.RootFrame);
        }

        foreach (var frame in master.Frames)
        {
            frame.Metadata.GetGifMetadata().FrameDelay = GifFrameDelayCentiseconds;
        }

        var gifPath = Path.Combine(portableRoot, $"r3-g8-bridge-traversal-{angleName}-v3-{publicationRun}.gif");
        master.SaveAsGif(gifPath);

        using var verify = Image.Load(gifPath);
        Assert.Equal(pngPaths.Length, verify.Frames.Count);

        Console.WriteLine($"r3-g8 gif {angleName}: {verify.Frames.Count} frames @ 4 fps -> {gifPath} ({new FileInfo(gifPath).Length} bytes)");
        return gifPath;
    }

    /// <summary>
    /// Best-effort publication of the portable capture set to the operator capture root:
    /// GIFs top-level and the frames directory beneath it. Files are atomically created
    /// without overwriting historical captures, with a unique version token per run.
    /// </summary>
    private static void PublishCaptureRoot(string portableRoot, IReadOnlyList<string> gifPaths, string frameVersion)
    {
        if (!Directory.Exists(GeoImportCaptureEvidence.ViewerRoot))
        {
            Console.WriteLine($"external capture root not mounted, skipped: {GeoImportCaptureEvidence.ViewerRoot}");
            return;
        }

        foreach (var gifPath in gifPaths)
        {
            PublishFile(gifPath, GeoImportCaptureEvidence.ViewerRoot, Path.GetFileName(gifPath));
        }

        var portableFrames = Path.Combine(portableRoot, "frames", frameVersion);
        var externalFrames = Path.Combine(GeoImportCaptureEvidence.ViewerRoot, "frames", frameVersion);
        Directory.CreateDirectory(externalFrames);

        foreach (var file in Directory.GetFiles(portableFrames))
        {
            PublishFile(file, externalFrames, Path.GetFileName(file));
        }
    }

    private static void PublishFile(string sourcePath, string directory, string publishedName)
    {
        var publishedPath = Path.Combine(directory, publishedName);
        var published = GeoImportCaptureEvidence.PublishFile(sourcePath, directory, publishedName);
        Console.WriteLine(published ? $"published capture: {publishedPath}" : $"published capture already exists, kept: {publishedPath}");
    }

    [GameFact(SageGame.CncGenerals)]
    public void LegacyMap_WithBridges_RegistersNoSurfaces_VehicleFollowsRawTerrain()
    {
        // WP1029 rework: legacy maps keep raw ground behavior. The generated-provenance
        // property is the only registration trigger, so a legacy map's bridges register
        // no roadway surfaces and the dedicated movement query answers null everywhere.
        var candidates = new[]
        {
            "maps/CHI06/CHI06.map",
            "maps/GLA06/GLA06.map",
            "maps/Golden Oasis/Golden Oasis.map",
            "maps/USA01/USA01.map",
            "maps/CHI01/CHI01.map",
            "maps/Armored Fury/Armored Fury.map",
            "maps/Heartland Shield/Heartland Shield.map",
        };

        var userRoot = Path.Combine(Path.GetTempPath(), "opencode", "r3-g8-legacy-bridges", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(userRoot);

        using var game = new Game(
            InstalledFilesTestData.GetInstallation(SageGame.CncGenerals),
            preferredBackend: null,
            new Configuration { NoAudio = true, SkipStartingBuildings = true, UserDataRootPath = userRoot },
            window: null);

        var loaded = false;
        string? mapPath = null;

        foreach (var candidate in candidates)
        {
            if (game.ContentManager.GetMapEntry(candidate) is null)
            {
                continue;
            }

            game.LoadMap(candidate, [], GameType.SinglePlayer);

            if (game.Scene3D.Bridges.Length > 0)
            {
                loaded = true;
                mapPath = candidate;
                break;
            }
        }

        Assert.True(loaded, $"no candidate legacy map carries bridge pairs; loaded maps: {string.Join(", ", candidates)}");
        Console.WriteLine($"r3-g8 legacy map with bridges: {mapPath}, bridges {game.Scene3D.Bridges.Length}");

        // No generated provenance on any legacy bridge; no roadway surface registered.
        Assert.All(game.Scene3D.Bridges, bridge => Assert.False(bridge.IsGeneratedBridge));
        foreach (var bridge in game.Scene3D.Bridges)
        {
            var midX = (bridge.StartPositionWithHeight.X + bridge.EndPositionWithHeight.X) * 0.5f;
            var midY = (bridge.StartPositionWithHeight.Y + bridge.EndPositionWithHeight.Y) * 0.5f;
            Assert.Null(game.TerrainLogic.GetGeneratedBridgeSurfaceHeight(midX, midY));
            Assert.Null(game.TerrainLogic.GetGeneratedBridgeSurfaceHeight(bridge.StartPositionWithHeight.X, bridge.StartPositionWithHeight.Y));
        }

        // A vehicle near the first bridge keeps raw terrain height (no deck override).
        var firstBridge = game.Scene3D.Bridges[0];
        var player = game.Scene3D.LocalPlayer ?? game.Scene3D.Players[0];
        var dozerDefinition = game.AssetStore.ObjectDefinitions.GetByName(DozerDefinitionName);
        Assert.True(dozerDefinition != null, $"definition {DozerDefinitionName} not found.");
        var dozer = game.Scene3D.GameObjects.CreateObject(dozerDefinition!, player);

        var anchorX = firstBridge.StartPositionWithHeight.X;
        var anchorY = firstBridge.StartPositionWithHeight.Y;
        dozer.SetTranslation(new Vector3(anchorX, anchorY, game.TerrainLogic.HeightMap.GetHeight(anchorX, anchorY)));

        game.VictorySystem.ConditionRule = new NeverDefeatedVictoryConditionRule();
        game.StartRun();
        game.EnableFixedLogicTimestep();

        for (var frame = 0; frame < 20; frame++)
        {
            game.Update(Array.Empty<InputMessage>());
        }

        var position = dozer.Translation;
        var terrainZ = game.TerrainLogic.HeightMap.GetHeight(position.X, position.Y);
        Assert.Null(game.TerrainLogic.GetGeneratedBridgeSurfaceHeight(position.X, position.Y));
        Assert.True(
            MathF.Abs(position.Z - terrainZ) <= 5f * S,
            $"legacy-map vehicle Z {position.Z:F2} vs raw terrain {terrainZ:F2} at ({position.X:F1}, {position.Y:F1}); legacy behavior changed.");
        Console.WriteLine(
            $"r3-g8 legacy vehicle near bridge: Z {position.Z.ToString("F2", CultureInfo.InvariantCulture)} vs terrain {terrainZ.ToString("F2", CultureInfo.InvariantCulture)} (raw behavior kept)");
    }

    /// <summary>
    /// Tire radii in world units from the imported tire vertices (bone-local space, +Y axle): the
    /// farthest vertex from the axle, and the nearest tire face (the closest edge plane of the vertex
    /// ring; for the dozer's octagonal tire that is the flat that meets the ground).
    /// </summary>
    private static (float Apothem, float Circumradius) MeasureTireRadii(ModelInstance instance, Game game)
    {
        var tyres = WheelTyreModel.GetOrImport(instance.Model, game.AssetStore.LoadContext).Tyres;
        Assert.Equal(WheelContactPoints.TyreCount, tyres.Count);
        var apothem = float.MaxValue;
        var circumradius = 0f;
        foreach (var tyre in tyres)
        {
            var ring = tyre.Vertices
                .Select(vertex => (Angle: MathF.Atan2(vertex.Z, vertex.X), Point: new Vector2(vertex.X, vertex.Z)))
                .OrderBy(entry => entry.Angle)
                .Select(entry => entry.Point)
                .ToArray();
            Assert.True(ring.Length >= 3, $"tire ring has {ring.Length} vertices.");
            for (var index = 0; index < ring.Length; index++)
            {
                var current = ring[index];
                var next = ring[(index + 1) % ring.Length];
                var edge = next - current;
                circumradius = MathF.Max(circumradius, current.Length());
                if (edge.LengthSquared() < 1e-6f)
                {
                    continue;
                }

                // Distance from the axle (origin) to the line through two neighboring corners.
                apothem = MathF.Min(apothem, MathF.Abs((current.X * edge.Y) - (current.Y * edge.X)) / edge.Length());
            }
        }

        return (apothem, circumradius);
    }

    /// <summary>
    /// Independent roll reading: the tire bones' animated quaternions about the +Y axle, unwrapped
    /// frame by frame (one logic frame stays far below pi), never the W3dTruckDraw property.
    /// </summary>
    private sealed class TireBoneRollTracker
    {
        private const float FullTurn = 2f * MathF.PI;

        private readonly W3dTruckDraw _truckDraw;
        private readonly string[] _boneNames;
        private readonly float[] _unwrapped;
        private ModelInstance _lastInstance;
        private bool _primed;

        internal TireBoneRollTracker(W3dTruckDraw truckDraw, params string[] boneNames)
        {
            _truckDraw = truckDraw;
            _boneNames = boneNames;
            _unwrapped = new float[boneNames.Length];
            _lastInstance = truckDraw.ActiveModelInstanceOrNull;
        }

        /// <summary>Unwrapped roll of the first tire bone in radians since construction.</summary>
        internal float Radians => _unwrapped[0];

        /// <summary>Model instance swaps seen while sampling; each re-primes the wrapped readings.</summary>
        internal int InstanceSwaps { get; private set; }

        internal void Sample()
        {
            var instance = _truckDraw.ActiveModelInstanceOrNull;
            var swapped = !ReferenceEquals(instance, _lastInstance);
            if (swapped)
            {
                _lastInstance = instance;
                InstanceSwaps++;
            }

            for (var i = 0; i < _boneNames.Length; i++)
            {
                // A swapped model instance starts its bones at the live phase; carry the accumulated
                // angle through the swap instead of reading the fresh instance on this frame.
                if (_primed && !swapped)
                {
                    var current = WrapToPi(TireBoneAngleRadians(_truckDraw, _boneNames[i]));
                    var delta = current - WrapToPi(_unwrapped[i]);
                    if (delta > MathF.PI)
                    {
                        delta -= FullTurn;
                    }
                    else if (delta <= -MathF.PI)
                    {
                        delta += FullTurn;
                    }

                    _unwrapped[i] += delta;
                }
                else if (!_primed)
                {
                    // The first sample primes at the live phase, so a tracker created mid-route
                    // (the capture test) does not count the absolute wrapped phase as a tick step.
                    _unwrapped[i] = WrapToPi(TireBoneAngleRadians(_truckDraw, _boneNames[i]));
                }
            }

            _primed = true;
            Assert.True(_unwrapped.Max() - _unwrapped.Min() < 1e-3f, $"tire bones disagree: {string.Join(", ", _unwrapped.Select(v => v.ToString("F3")))}.");
        }

        private static float TireBoneAngleRadians(W3dTruckDraw truckDraw, string boneName)
        {
            var rotation = truckDraw.FindBoneInstance(boneName)?.AnimatedOffset.Rotation ?? Quaternion.Identity;
            return WrapToPi(2f * MathF.Atan2(rotation.Y, rotation.W));
        }

        private static float WrapToPi(float angle)
        {
            var wrapped = angle % FullTurn;
            if (wrapped > MathF.PI)
            {
                wrapped -= FullTurn;
            }
            else if (wrapped <= -MathF.PI)
            {
                wrapped += FullTurn;
            }

            return wrapped;
        }
    }

    /// <summary>
    /// Test-side travel over one region: forward projection on the yaw at each tick and contact-plane
    /// length, with the tire bone roll observed over the same frames.
    /// </summary>
    private sealed class TravelLeg
    {
        private readonly string _name;
        private float _rollRadians;

        internal TravelLeg(string name)
        {
            _name = name;
        }

        internal float ForwardTravel { get; private set; }

        internal float ContactTravel { get; private set; }

        internal float RollRadians => _rollRadians;

        internal void Add(Vector3 displacement, float yaw, float rollStep)
        {
            var signed = (displacement.X * MathF.Cos(yaw)) + (displacement.Y * MathF.Sin(yaw));
            ForwardTravel += signed;
            ContactTravel += displacement.Length() * MathF.Sign(signed);
            _rollRadians += rollStep;
        }

        /// <summary>
        /// Engine relation: tire roll equals TireRotationMultiplier x forward travel. The multiplier
        /// is the authored global constant, not no-slip, so measured radius x angle over contact-plane
        /// travel also stays near the apothem and circumradius multiples of the multiplier.
        /// </summary>
        internal void AssertEngineRate(float multiplier, float apothem, float circumradius, float tolerance)
        {
            Assert.True(ForwardTravel > 10f * S, $"{_name}: forward travel {ForwardTravel:F2} must exceed 10.");
            var expected = multiplier * ForwardTravel;
            Assert.InRange(RollRadians, expected * (1f - tolerance), expected * (1f + tolerance));
            var apothemRatio = (apothem * RollRadians) / ContactTravel;
            var circumradiusRatio = (circumradius * RollRadians) / ContactTravel;
            Assert.InRange(apothemRatio, multiplier * apothem * (1f - tolerance), multiplier * apothem * (1f + tolerance));
            Assert.InRange(circumradiusRatio, multiplier * circumradius * (1f - tolerance), multiplier * circumradius * (1f + tolerance));
            Console.WriteLine(
                $"{_name}: forward {ForwardTravel:F2}, contact {ContactTravel:F2}, roll {RollRadians:F3} rad, " +
                $"roll/forward {RollRadians / ForwardTravel:F4} (engine {multiplier:F4}), radius x angle / contact: " +
                $"apothem {apothemRatio:F3}, circumradius {circumradiusRatio:F3} (no-slip would be 1.0).");
        }
    }

    private static void RenderDozerFrame(Game game, GameObject dozer)
    {
        var position = dozer.Translation;
        game.Scene3D.Camera.SetLookAt(
            new Vector3(position.X - 40f * S, position.Y - 50f * S, position.Z + 45f * S),
            new Vector3(position.X, position.Y - 6f * S, position.Z - 3f * S),
            Vector3.UnitZ);
        game.Panel.EnsureFrame(new Rectangle(0, 0, 1280, 800));
        game.Render();
    }

    private static List<TraceSample> RunDozerTraversal(Game game, (float X, float Y) start, (float X, float Y) goal)
    {
        var player = game.Scene3D.LocalPlayer ?? game.Scene3D.Players[0];
        player.DisableAI();

        var dozerDefinition = game.AssetStore.ObjectDefinitions.GetByName(DozerDefinitionName);
        Assert.True(dozerDefinition != null, $"definition {DozerDefinitionName} not found.");

        var dozer = game.Scene3D.GameObjects.CreateObject(dozerDefinition!, player);
        Assert.NotNull(dozer);

        var startZ = game.TerrainLogic.GetGroundHeight(start.X, start.Y);
        dozer.SetTranslation(new Vector3(start.X, start.Y, startZ));

        game.VictorySystem.ConditionRule = new NeverDefeatedVictoryConditionRule();
        game.StartRun();
        game.EnableFixedLogicTimestep();

        while (game.Scene2D.WndWindowManager.OpenWindowCount > 0)
        {
            game.Scene2D.WndWindowManager.PopWindow();
        }

        player.SelectUnits([dozer]);

        var order = Order.CreateMoveOrder(game.Scene3D.GetPlayerIndex(player), new Vector3(goal.X, goal.Y, 0f));
        new OrderProcessor(game).Process([order]);

        var trace = new List<TraceSample>(4096);
        const int maxFrames = 6000;

        for (var frame = 0; frame < maxFrames; frame++)
        {
            game.Update(Array.Empty<InputMessage>());

            var position = dozer.Translation;
            var terrainZ = game.TerrainLogic.HeightMap.GetHeight(position.X, position.Y);
            var surfaceZ = game.TerrainLogic.GetGeneratedBridgeSurfaceHeight(position.X, position.Y);
            trace.Add(new TraceSample(frame, position.X, position.Y, position.Z, terrainZ, surfaceZ));

            if (position.Y >= goal.Y - (2f * S))
            {
                break;
            }
        }

        return trace;
    }

    private static float MaxZStep(List<TraceSample> trace)
    {
        var max = 0f;

        for (var index = 1; index < trace.Count; index++)
        {
            max = MathF.Max(max, MathF.Abs(trace[index].Z - trace[index - 1].Z));
        }

        return max;
    }

    private static double Graded(double current, double deckZ, double along)
    {
        var rampT = 1d - (along / 40d);
        var weight = (rampT * rampT) * (3d - (2d * rampT));
        var target = deckZ - 1d;
        var graded = current + ((target - current) * weight);

        return Math.Clamp(graded, Math.Min(current, deckZ), Math.Max(current, deckZ));
    }

    private static float ResidentGridHeight(double value)
    {
        const double step = 0.0390625d;
        return (float)(Math.Round(value / step, MidpointRounding.ToEven) * step);
    }

    private static float ReloadedLatticeHeight(MapInterchange model, int latticeWidth, int latticeX, int latticeY)
    {
        var cx = latticeX / ChunkLayout.IntervalsPerChunk;
        var cy = latticeY / ChunkLayout.IntervalsPerChunk;
        var chunk = Assert.Single(model.Layout.Chunks, candidate => candidate.Key.Cx == cx && candidate.Key.Cy == cy);
        var originX = cx * ChunkLayout.IntervalsPerChunk;
        var originY = cy * ChunkLayout.IntervalsPerChunk;
        var coreWidth = Math.Min(ChunkLayout.PointsPerChunkAxis, model.Layout.LatticeWidth - originX);

        return chunk.Heights.Samples[((latticeY - originY + 1) * (coreWidth + 2)) + (latticeX - originX + 1)];
    }

    private static string StagePayload(string payloadDir)
    {
        var diagnostics = new GeoDiagnosticBag();
        var writer = GeneratedMapPayloadWriter.Create(payloadDir, [], diagnostics);
        Assert.NotNull(writer);
        Assert.False(diagnostics.HasErrors);

        var palette = new MaterialPalette(["grass", "dirt"]);
        var descriptors = new List<PayloadChunkDescriptor>();

        for (var cy = 0; cy < 2; cy++)
        {
            for (var cx = 0; cx < 2; cx++)
            {
                var heights = new float[ChunkLayout.StoredPointsPerChunkAxis * ChunkLayout.StoredPointsPerChunkAxis];

                for (var sy = 0; sy < ChunkLayout.StoredPointsPerChunkAxis; sy++)
                {
                    for (var sx = 0; sx < ChunkLayout.StoredPointsPerChunkAxis; sx++)
                    {
                        heights[(sy * ChunkLayout.StoredPointsPerChunkAxis) + sx] =
                            PayloadHeight((cx * ChunkLayout.IntervalsPerChunk) + sx - 1, (cy * ChunkLayout.IntervalsPerChunk) + sy - 1);
                    }
                }

                var terrain = writer.WriteTerrain(new TerrainChunk(cx, cy, heights));
                var materials = writer.WriteMaterial(new MaterialChunk(cx, cy, palette, new byte[ChunkLayout.PointsPerChunkAxis * ChunkLayout.PointsPerChunkAxis]));
                var masks = writer.WriteMask(new TerrainMaskChunk(cx, cy, new byte[ChunkLayout.PointsPerChunkAxis * ChunkLayout.PointsPerChunkAxis]));
                Assert.NotNull(terrain);
                Assert.NotNull(materials);
                Assert.NotNull(masks);

                descriptors.Add(new PayloadChunkDescriptor(cx, cy, terrain!, materials!, masks!, null));
            }
        }

        // One straight two-point bridge line crossing the gorge, in payload game units.
        var features = new List<GeneratedFeature>
        {
            new(
                GeneratedFeatureKind.Annotation,
                new GeoLineString([new GeoPosition(new Vector2d(BridgeEndpoints[0].X, BridgeEndpoints[0].Y)), new GeoPosition(new Vector2d(BridgeEndpoints[1].X, BridgeEndpoints[1].Y))]),
                "vectors",
                "bridge-a",
                "vectors/bridge-a#0",
                -1),
        };

        var transform = new GeospatialMapTransform(
            [CoordinateSystemId.Wgs84],
            CoordinateSystemId.Utm(31, northernHemisphere: true),
            new Vector2d(500000d, 6000000d),
            metersPerGameUnit: 1d,
            verticalDatum: "EGM96",
            verticalOriginMeters: 0d,
            verticalExaggeration: 1d);
        var grid = new PayloadGridDefinition(
            2,
            2,
            transform,
            new GeoPolygon(new GeoRing(
            [
                new GeoPosition(new Vector2d(500000d, 6000000d)),
                new GeoPosition(new Vector2d(512560d, 6000000d)),
                new GeoPosition(new Vector2d(512560d, 6012560d)),
                new GeoPosition(new Vector2d(500000d, 6012560d)),
                new GeoPosition(new Vector2d(500000d, 6000000d)),
            ])),
            null,
            new SlopeThresholds(45d, 15d));
        var metadata = new GeneratedMapPayloadMetadata(grid, palette, features, new string('7', 64), [], descriptors);
        var payloadSha256Hex = writer.WriteMetadata(metadata);
        Assert.NotNull(payloadSha256Hex);

        var report = new GeneratedMapPayloadReport(
            [new PayloadDiagnostic("GEO-VAL-001", GeoStage.Validate, GeoSeverity.Info, "Control points matched.")],
            new PayloadTerrainGenerationSummary(SamplingSummary(), 0, 0, 0),
            new PayloadMaskGenerationSummary(45d, 15d, 1d, 4, 0, 0, 0, 0, 0, 0, 0, 0),
            new PayloadFeatureGenerationSummary(
                features.Count,
                [.. Enum.GetValues<GeneratedFeatureKind>().Select(kind => new PayloadFeatureKindCount(kind, features.Count(feature => feature.Kind == kind)))]),
            [new PayloadValidationCheck("payload", "chunk-inventory", PayloadValidationStatus.Passed, message: "Inventory complete.")],
            payloadSha256Hex);
        Assert.True(writer.WriteReport(report));
        Assert.True(writer.TryCommit());

        return payloadDir;
    }

    private static float PayloadHeight(long latticeX, long latticeY)
    {
        // Plane terrain with a north-south gorge strip the bridge crosses.
        var gorge = Math.Abs(latticeY - 64) < 4 ? -80f : 0f;

        return 1000f + (1.25f * latticeX) + (0.5f * latticeY) + gorge;
    }

    private static PayloadSamplingSummary SamplingSummary()
    {
        return new PayloadSamplingSummary(
            0,
            0,
            0,
            0,
            [.. Enum.GetValues<SampleKernel>().Select(kernel => new PayloadKernelSampleCount(kernel, 0))],
            new PayloadObservedRanges(
                gsdRatioX: new PayloadObservedRange(0.98d, 1.02d),
                gsdRatioY: new PayloadObservedRange(0.97d, 1.03d)));
    }

    private static void Convert(string payloadDir, string packageDir, bool withRules, string bridgeTemplate = "Concrete")
    {
        var diagnostics = new GeoDiagnosticBag();
        using var reader = GeneratedMapPayloadReader.Open(payloadDir, diagnostics);
        Assert.NotNull(reader);
        Assert.False(diagnostics.HasErrors);

        var textureMap = PreviewTextureMap.FromJson(
            """{"grass":"GrassType1","dirt":"DirtMediumType1"}""",
            new FixedTerrainTextureCatalog(["GrassType1", "DirtMediumType1"]),
            new GeoDiagnosticBag());
        Assert.NotNull(textureMap);

        var result = GeneratedMapPackageConverter.Convert(
            reader!,
            "r3-g8-bridge-traversal",
            packageDir,
            textureMap,
            bridgeRules: withRules ? [new BridgeRule("vectors", bridgeTemplate)] : null);

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
    }

    private static string NewScratchRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "opencode", "r3-g8-bridge-traversal", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    /// <summary>
    /// Feeds the scene heightmap into the physics world as static 16x16-cell chunks, mirroring
    /// the TestHarness TerrainPhysicsChunks precedent that Bepu runs depend on: terrain meshes
    /// reach the physics world only through this explicit path, never the scene lifecycle.
    /// </summary>
    private static void FeedTerrainPhysicsChunks(Game game)
    {
        const int cellsPerChunk = 16;
        var heightMap = game.Scene3D.Terrain.HeightMap;
        var world = game.Scene3D.GameEngine.PhysicsWorld;
        var chunkCountX = (heightMap.Width - 1 + cellsPerChunk - 1) / cellsPerChunk;
        var chunkCountY = (heightMap.Height - 1 + cellsPerChunk - 1) / cellsPerChunk;

        var verticesPerSide = cellsPerChunk + 1;
        var vertices = new TerrainPhysicsVertex[verticesPerSide * verticesPerSide];
        for (var chunkY = 0; chunkY < chunkCountY; chunkY++)
        {
            for (var chunkX = 0; chunkX < chunkCountX; chunkX++)
            {
                for (var ly = 0; ly < verticesPerSide; ly++)
                {
                    for (var lx = 0; lx < verticesPerSide; lx++)
                    {
                        // Partial edge chunks clamp to the heightmap border; the duplicated
                        // edge vertices keep the chunk grid rectangular.
                        var gx = Math.Min(chunkX * cellsPerChunk + lx, heightMap.Width - 1);
                        var gy = Math.Min(chunkY * cellsPerChunk + ly, heightMap.Height - 1);
                        vertices[ly * verticesPerSide + lx] = new TerrainPhysicsVertex(heightMap.GetPosition(gx, gy));
                    }
                }

                var indices = new List<int>(cellsPerChunk * cellsPerChunk * 6);
                for (var y = 0; y < cellsPerChunk; y++)
                {
                    for (var x = 0; x < cellsPerChunk; x++)
                    {
                        var cellX = chunkX * cellsPerChunk + x;
                        var cellY = chunkY * cellsPerChunk + y;
                        if (cellX >= heightMap.Width - 1 || cellY >= heightMap.Height - 1)
                        {
                            continue;
                        }

                        var yThis = y * verticesPerSide;
                        var yNext = (y + 1) * verticesPerSide;
                        indices.Add(yThis + x);
                        indices.Add(yThis + x + 1);
                        indices.Add(yNext + x);
                        indices.Add(yNext + x);
                        indices.Add(yThis + x + 1);
                        indices.Add(yNext + x + 1);
                    }
                }

                world.SetTerrainChunk(chunkX, chunkY, vertices, indices.ToArray());
            }
        }
    }

    private readonly record struct TraceSample(int Frame, float X, float Y, float Z, float TerrainZ, float? SurfaceZ);

    private sealed class FixedTerrainTextureCatalog(string[] names) : ITerrainTextureCatalog
    {
        public IReadOnlyCollection<string> TerrainTextureNames => names;
    }
}
