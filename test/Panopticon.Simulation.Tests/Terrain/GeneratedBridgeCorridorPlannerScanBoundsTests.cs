#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Panopticon.Data.Map;
using Panopticon.Terrain;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Terrain;

/// <summary>
/// Synthetic-map characterization of the corridor planner. Membership is checked by brute force over the
/// lattice; golden summaries pin the plan and the applied elevations so that bounded scans must reproduce them.
/// </summary>
public sealed class GeneratedBridgeCorridorPlannerScanBoundsTests(ITestOutputHelper output)
{
    private const int SamplesPerAxis = 200;

    private const double CorridorCentre = 990d;

    private const double HalfWidth = 15d;

    private const double HalfRouteLength = 400d;

    private static readonly string AxisGolden = string.Join('\n', new[]
    {
        "fingerprint=F09A9F469CB0B1FA25AE898BB624BE329CD78DC32AE1150ADC091F09EEBFA04D",
        "targets=1770 Flush=20 Bench=40 Approach=145 UnderDeckCut=385 Shoulder=1180",
        "toeStartS=-180 toeEndS=990 lateral=[-25,25] datum=1079.53125",
        "first=(97,41) Approach 1061.2890625 last=(106,158) Shoulder 1100.3046875",
        "named flush (99,59) (99,59) Flush 1081.50123046875",
        "named under-deck (99,99) (99,99) UnderDeckCut 1078.55125",
        "named bench (99,57) (99,57) Bench 1079.53125",
        "named approach (99,43) (99,43) Approach 1064.0018221574346",
        "named shoulder (104,99) (104,99) Shoulder 1080.592375",
    });

    private static readonly string Rotated30Golden = string.Join('\n', new[]
    {
        "fingerprint=4E0700E61050E5168844B7C976D3492C8670EFF1942E7A2C3803606697F6F925",
        "targets=2238 Flush=20 Bench=40 Approach=368 UnderDeckCut=386 Shoulder=1424",
        "toeStartS=-410 toeEndS=1210 lateral=[-25,25] datum=1079.53125",
        "first=(28,59) Approach 1032.762939453125 last=(172,135) Shoulder 1124.9872454614438",
        "named flush (64,79) (64,79) Flush 1080.801279296875",
        "named under-deck (99,99) (99,99) UnderDeckCut 1078.55125",
        "named bench (63,78) (63,78) Bench 1079.53125",
        "named approach (31,60) (31,60) Approach 1034.632951666679",
        "named shoulder (102,95) (102,95) Shoulder 1078.5078125",
    });

    private static readonly string Rotated73Golden = string.Join('\n', new[]
    {
        "fingerprint=81809BD234D1C7FBAAE1785A355A0715F58325646C00CAD8F6E999F62B831FB1",
        "targets=1899 Flush=18 Bench=40 Approach=235 UnderDeckCut=387 Shoulder=1219",
        "toeStartS=-280 toeEndS=1069.9999389648438 lateral=[-25,25] datum=1079.7265625",
        "first=(77,35) Approach 1050.008728927538 last=(125,161) Shoulder 1110.8777909194168",
        "named flush (87,61) (87,61) Flush 1081.456552734375",
        "named under-deck (99,99) (99,99) UnderDeckCut 1078.7465625",
        "named bench (87,59) (87,59) Bench 1079.7265625",
        "named approach (80,36) (80,36) Approach 1052.1056573345988",
        "named shoulder (104,98) (104,98) Shoulder 1080.811125",
    });

    private static readonly string Rotated73OffsetGolden = string.Join('\n', new[]
    {
        "fingerprint=CB4775CF49A725230728CE7D8B94E85EE3609A6C3368BCB3815EDD13F875A708",
        "targets=1899 Flush=18 Bench=40 Approach=235 UnderDeckCut=387 Shoulder=1219",
        "toeStartS=-280 toeEndS=1069.9999389648438 lateral=[-25,25] datum=1086.875",
        "first=(86,44) Approach 1056.9590198127873 last=(134,170) Shoulder 1117.9416778245381",
        "named flush (96,70) (96,70) Flush 1088.7850439453125",
        "named under-deck (108,108) (108,108) UnderDeckCut 1085.895",
        "named bench (96,68) (96,68) Bench 1086.875",
        "named approach (89,45) (89,45) Approach 1059.1452477264065",
        "named shoulder (113,107) (113,107) Shoulder 1087.88925",
    });

    private static readonly string EdgeGolden = string.Join('\n', new[]
    {
        "fingerprint=658A137B52328ADF20CEE25157331D2740B16C3F22C2F9205B1EFF1AC55715FB",
        "targets=650 Flush=20 Bench=40 Approach=80 UnderDeckCut=185 Shoulder=325",
        "toeStartS=-120 toeEndS=520 lateral=[-25,25] datum=1128.1640625",
        "first=(194,67) Approach 1117.8515625 last=(193,131) Shoulder 1136.5859375",
        "named flush (196,79) (196,79) Flush 1132.0741064453125",
        "named under-deck (196,99) (196,99) UnderDeckCut 1127.1840625",
        "named bench (196,77) (196,77) Bench 1128.1640625",
        "named approach (196,69) (196,69) Approach 1120.1337890625",
        "named shoulder (201,99) none",
    });

    private static readonly string EdgeApplyGolden = "apply=(189,67,198,131,558) elevations=8CF421AABAD9F34143F74A556D6CF96EFC6188A51D3F732D1ED6B702FF811FA2";

    private static readonly string TwoApplyGolden = "apply=(26,41,172,158,3442) elevations=028D21E381E810D7EDA1A63D66DDD03D3B26CBD6D1B17C446D8F041C22075A4A";

    private static readonly string ThreeApplyGolden = "apply=(26,41,172,173,4575) elevations=0A1F0DBD88E7A2A960918B22F6A29BB742C8D3C95DB08B3119D975A4E3BD987D";

    [Fact]
    public void AxisAlignedRoute_PlanMatchesTheWholeLatticeOutput()
    {
        var heightMap = CreateMap();
        var route = new BridgeRoute(new Vector2(990f, 590f), new Vector2(990f, 1390f));
        var plan = PlanOrFail(heightMap, route, HalfWidth);

        Report("axis", plan);
        AssertMembership(heightMap, plan);
        Assert.Equal(AxisGolden, Summarize(plan));
    }

    [Fact]
    public void Rotated30Route_PlanMatchesTheWholeLatticeOutput()
    {
        var heightMap = CreateMap();
        var plan = PlanOrFail(heightMap, RotatedRoute(30d), HalfWidth);

        Report("rotated30", plan);
        AssertMembership(heightMap, plan);
        Assert.Equal(Rotated30Golden, Summarize(plan));
    }

    [Fact]
    public void Rotated73Route_PlanMatchesTheWholeLatticeOutput()
    {
        var heightMap = CreateMap();
        var plan = PlanOrFail(heightMap, RotatedRoute(73d), HalfWidth);

        Report("rotated73", plan);
        AssertMembership(heightMap, plan);
        Assert.Equal(Rotated73Golden, Summarize(plan));
    }

    [Fact]
    public void RouteRunningPastTheLatticeEdge_PlanIsClippedAndApplies()
    {
        var heightMap = CreateMap();
        var route = new BridgeRoute(new Vector2(1960f, 790f), new Vector2(1960f, 1190f));
        var plan = PlanOrFail(heightMap, route, HalfWidth);
        var latticeMaxX = (heightMap.Width - 1) * HeightMap.HorizontalScale;

        Assert.True(plan.LateralMax + route.Start.X > latticeMaxX, "the corridor must extend past the lattice border");

        Report("edge", plan);
        AssertMembership(heightMap, plan);
        Assert.Equal(EdgeGolden, Summarize(plan));

        var result = GeneratedBridgeCorridorPlanner.Apply(heightMap, [plan]);
        ReportApply("edge", heightMap, result);
        Assert.Equal(EdgeApplyGolden, SummarizeApply(heightMap, result));
    }

    [Fact]
    public void TwoCrossingCorridors_ApplyWritesFirstPlanWins()
    {
        var heightMap = CreateMap();
        var plans = new[]
        {
            PlanOrFail(heightMap, new BridgeRoute(new Vector2(990f, 590f), new Vector2(990f, 1390f)), HalfWidth),
            PlanOrFail(heightMap, RotatedRoute(30d), HalfWidth),
        };
        var expected = new[] { AxisGolden, Rotated30Golden };

        for (var k = 0; k < plans.Length; k++)
        {
            Report($"two-{k}", plans[k]);
            AssertMembership(heightMap, plans[k]);
            Assert.Equal(expected[k], Summarize(plans[k]));
        }

        var result = GeneratedBridgeCorridorPlanner.Apply(heightMap, plans);
        ReportApply("two", heightMap, result);
        Assert.Equal(TwoApplyGolden, SummarizeApply(heightMap, result));
    }

    [Fact]
    public void ThreeCorridorsAtMixedAngles_ApplyWritesFirstPlanWins()
    {
        var heightMap = CreateMap();
        var plans = new[]
        {
            PlanOrFail(heightMap, new BridgeRoute(new Vector2(990f, 590f), new Vector2(990f, 1390f)), HalfWidth),
            PlanOrFail(heightMap, RotatedRoute(30d), HalfWidth),
            PlanOrFail(heightMap, RotatedRoute(73d, 1080d, 1080d), HalfWidth),
        };
        var expected = new[] { AxisGolden, Rotated30Golden, Rotated73OffsetGolden };

        for (var k = 0; k < plans.Length; k++)
        {
            Report($"three-{k}", plans[k]);
            AssertMembership(heightMap, plans[k]);
            Assert.Equal(expected[k], Summarize(plans[k]));
        }

        var result = GeneratedBridgeCorridorPlanner.Apply(heightMap, plans);
        ReportApply("three", heightMap, result);
        Assert.Equal(ThreeApplyGolden, SummarizeApply(heightMap, result));
    }

    [Fact]
    public void RouteWithoutRoomForAnApproach_IsUnsupported()
    {
        var heightMap = CreateMap();
        var route = new BridgeRoute(new Vector2(20f, 990f), new Vector2(620f, 990f));

        var plan = GeneratedBridgeCorridorPlanner.TryPlan(heightMap, LayoutFor(heightMap, route, HalfWidth), out var reason);

        Assert.Null(plan);
        Assert.NotNull(reason);
        Assert.StartsWith("no-room-for-approach", reason, StringComparison.Ordinal);
    }

    private static HeightMap CreateMap()
    {
        var elevations = new ushort[SamplesPerAxis, SamplesPerAxis];

        for (var i = 0; i < SamplesPerAxis; i++)
        {
            for (var j = 0; j < SamplesPerAxis; j++)
            {
                var x = i * (double)HeightMap.HorizontalScale;
                var y = j * (double)HeightMap.HorizontalScale;
                var rough = ((i * 37) + (j * 91)) % 17;
                var height = 1000d + (0.05d * x) + (0.03d * y) + (0.05d * rough);
                elevations[i, j] = (ushort)Math.Round(height / BridgeLandingBand.ElevationStep, MidpointRounding.AwayFromZero);
            }
        }

        return new HeightMap(HeightMapData.Create16Bit(0, elevations));
    }

    private static BridgeRoute RotatedRoute(double degrees, double centreX = CorridorCentre, double centreY = CorridorCentre)
    {
        var radians = degrees * Math.PI / 180d;
        var dx = Math.Cos(radians) * HalfRouteLength;
        var dy = Math.Sin(radians) * HalfRouteLength;

        return new BridgeRoute(
            new Vector2((float)(centreX - dx), (float)(centreY - dy)),
            new Vector2((float)(centreX + dx), (float)(centreY + dy)));
    }

    private static GeneratedBridgeLayout LayoutFor(HeightMap heightMap, BridgeRoute route, double halfWidth)
    {
        var datum = GeneratedBridgeCorridorPlanner.Datum(heightMap, route.Start, route.End);
        var roadway = new BridgeSurface.BridgeRawFace(
            "deck",
            0,
            0,
            0,
            0,
            new Vector3(-2000f, -2000f, (float)datum - 4f),
            new Vector3(2000f, -2000f, (float)datum + 4f),
            new Vector3(-2000f, 2000f, (float)datum - 4f));

        return new GeneratedBridgeLayout
        {
            Route = route,
            DatumZ = datum,
            Faces = [],
            FaceKinds = [],
            VertexAttributes = [],
            Roadway = [roadway],
            RoadwayStartS = 0d,
            RoadwayEndS = route.Length,
            RoadwayMinN = -halfWidth,
            RoadwayMaxN = halfWidth,
            Trim = new GeneratedBridgeTrimFacts
            {
                LengthLeft = 0d,
                LengthSpan = 0d,
                LengthRight = 0d,
                TrimmedLength = 0d,
                TrimAmount = 0d,
                CapArea = 0d,
                FullSpans = 0,
                TrimmedPieceFaces = 0,
                KeptIntact = 0,
                ClippedFaces = 0,
                ClippedOutputTriangles = 0,
                DroppedFaces = 0,
                CapLoops = 0,
                CapOpenChains = 0,
                CapNonManifoldNodes = 0,
                CapTriangles = 0,
            },
        };
    }

    private static GeneratedBridgeCorridorPlan PlanOrFail(HeightMap heightMap, BridgeRoute route, double halfWidth)
    {
        var plan = GeneratedBridgeCorridorPlanner.TryPlan(heightMap, LayoutFor(heightMap, route, halfWidth), out var reason);

        Assert.Null(reason);
        Assert.NotNull(plan);

        return plan!;
    }

    private static void AssertMembership(HeightMap heightMap, GeneratedBridgeCorridorPlan plan)
    {
        const double tolerance = 1e-9;
        var half = HeightMap.HorizontalScale / 2d;
        var shoulderReach = (GeneratedBridgeCorridorPlanner.ShoulderColumns * HeightMap.HorizontalScale) + half;
        var bandStart = plan.ToeStartS - half;
        var bandEnd = plan.ToeEndS + half;
        var targets = new Dictionary<(int X, int Y), GeneratedBridgeCorridorTarget>();

        foreach (var target in plan.Targets)
        {
            Assert.True(targets.TryAdd((target.X, target.Y), target), $"duplicate target ({target.X},{target.Y})");

            var position = heightMap.GetPosition(target.X, target.Y);
            var (s, n) = plan.Route.Project(position.X, position.Y);

            Assert.InRange(s, bandStart - tolerance, bandEnd + tolerance);

            if (target.Region == GeneratedBridgeCorridorRegion.Shoulder)
            {
                Assert.False(n >= plan.LateralMin && n <= plan.LateralMax, $"shoulder target ({target.X},{target.Y}) lies inside the band at n={n}");
                Assert.InRange(n, plan.LateralMin - shoulderReach - tolerance, plan.LateralMax + shoulderReach + tolerance);
            }
            else
            {
                Assert.InRange(n, plan.LateralMin - tolerance, plan.LateralMax + tolerance);
            }
        }

        for (var i = 0; i < heightMap.Width; i++)
        {
            for (var j = 0; j < heightMap.Height; j++)
            {
                var position = heightMap.GetPosition(i, j);
                var (s, n) = plan.Route.Project(position.X, position.Y);

                if (n < plan.LateralMin || n > plan.LateralMax || s < bandStart || s > bandEnd)
                {
                    continue;
                }

                Assert.True(targets.TryGetValue((i, j), out var target), $"band lattice point ({i},{j}) at s={s} n={n} is not a target");
                Assert.NotEqual(GeneratedBridgeCorridorRegion.Shoulder, target.Region);
            }
        }
    }

    private static IReadOnlyList<(string Name, double S, double N)> NamedPoints(GeneratedBridgeCorridorPlan plan)
    {
        return
        [
            ("flush", 0d, 0d),
            ("under-deck", plan.Route.Length / 2d, 0d),
            ("bench", -20d, 0d),
            ("approach", plan.ApproachStart.ToeS + 20d, 0d),
            ("shoulder", plan.Route.Length / 2d, plan.LateralMax + 25d),
        ];
    }

    private static (int X, int Y) LatticeOf(BridgeRoute route, double s, double n)
    {
        var world = route.ToWorld(s, n, 0d);

        return ((int)Math.Round(world.X / (double)HeightMap.HorizontalScale), (int)Math.Round(world.Y / (double)HeightMap.HorizontalScale));
    }

    private static string Describe(GeneratedBridgeCorridorTarget target)
    {
        return FormattableString.Invariant($"({target.X},{target.Y}) {target.Region} {target.Height:R}");
    }

    private static string Counts(GeneratedBridgeCorridorPlan plan)
    {
        var regions = new[]
        {
            GeneratedBridgeCorridorRegion.Flush,
            GeneratedBridgeCorridorRegion.Bench,
            GeneratedBridgeCorridorRegion.Approach,
            GeneratedBridgeCorridorRegion.UnderDeckCut,
            GeneratedBridgeCorridorRegion.Shoulder,
        };

        return string.Join(' ', regions.Select(region => $"{region}={plan.Targets.Count(target => target.Region == region)}"));
    }

    private static string Summarize(GeneratedBridgeCorridorPlan plan)
    {
        var lines = new List<string>
        {
            FormattableString.Invariant($"fingerprint={Fingerprint(plan)}"),
            FormattableString.Invariant($"targets={plan.Targets.Count} {Counts(plan)}"),
            FormattableString.Invariant($"toeStartS={plan.ToeStartS:R} toeEndS={plan.ToeEndS:R} lateral=[{plan.LateralMin:R},{plan.LateralMax:R}] datum={plan.DatumZ:R}"),
            FormattableString.Invariant($"first={Describe(plan.Targets[0])} last={Describe(plan.Targets[^1])}"),
        };

        foreach (var (name, s, n) in NamedPoints(plan))
        {
            var (x, y) = LatticeOf(plan.Route, s, n);
            var matches = plan.Targets.Where(target => target.X == x && target.Y == y).ToList();
            var text = matches.Count == 0 ? "none" : Describe(matches[0]);
            lines.Add(FormattableString.Invariant($"named {name} ({x},{y}) {text}"));
        }

        return string.Join('\n', lines);
    }

    private void Report(string label, GeneratedBridgeCorridorPlan plan)
    {
        foreach (var line in Summarize(plan).Split('\n'))
        {
            output.WriteLine($"{label} {line}");
        }
    }

    private static string SummarizeApply(HeightMap heightMap, (int MinX, int MinY, int MaxX, int MaxY, int Changed) result)
    {
        return FormattableString.Invariant($"apply=({result.MinX},{result.MinY},{result.MaxX},{result.MaxY},{result.Changed}) elevations={ElevationFingerprint(heightMap)}");
    }

    private void ReportApply(string label, HeightMap heightMap, (int MinX, int MinY, int MaxX, int MaxY, int Changed) result)
    {
        output.WriteLine($"{label} {SummarizeApply(heightMap, result)}");
    }

    private static string Fingerprint(GeneratedBridgeCorridorPlan plan)
    {
        var text = new StringBuilder();
        AppendBits(text, plan.Route.Start.X, plan.Route.Start.Y, plan.Route.End.X, plan.Route.End.Y, plan.DatumZ, plan.LateralMin, plan.LateralMax, plan.PoseLateralMin, plan.PoseLateralMax, plan.ToeStartS, plan.ToeEndS);
        AppendProfile(text, plan.ApproachStart);
        AppendProfile(text, plan.ApproachEnd);

        foreach (var target in plan.Targets)
        {
            text.Append(FormattableString.Invariant($"{target.X},{target.Y},{Bits(target.Height)},{target.Region}\n"));
        }

        return Hash(text.ToString());
    }

    private static void AppendProfile(StringBuilder text, GeneratedBridgeApproachProfile profile)
    {
        AppendBits(text, profile.BenchStartS, profile.ToeS, profile.Length, profile.BenchHeight, profile.ToeHeight, profile.ToeSlope, profile.DesignMaxGrade, profile.OutwardIsNegativeS ? 1d : 0d);
    }

    private static void AppendBits(StringBuilder text, params double[] values)
    {
        foreach (var value in values)
        {
            text.Append(Bits(value)).Append(';');
        }

        text.Append('\n');
    }

    private static string ElevationFingerprint(HeightMap heightMap)
    {
        var text = new StringBuilder();

        for (var i = 0; i < heightMap.Width; i++)
        {
            for (var j = 0; j < heightMap.Height; j++)
            {
                text.Append(Bits(heightMap.GetHeight(i, j))).Append('\n');
            }
        }

        return Hash(text.ToString());
    }

    private static string Bits(double value) => BitConverter.DoubleToInt64Bits(value).ToString("x16", CultureInfo.InvariantCulture);

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
