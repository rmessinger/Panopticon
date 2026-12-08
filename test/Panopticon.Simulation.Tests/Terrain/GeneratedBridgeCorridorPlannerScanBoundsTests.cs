#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Data.Map;
using Panopticon.Terrain;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Terrain;

/// <summary>
/// Synthetic-map characterization of the corridor planner. Membership is checked by brute force over the
/// lattice; golden summaries pin the plan and the applied elevations so that bounded scans must reproduce them.
/// Routes use Pythagorean directions and integer arithmetic only, so the goldens do not depend on libm.
/// </summary>
public sealed class GeneratedBridgeCorridorPlannerScanBoundsTests(ITestOutputHelper output)
{
    // Metric cutover scale: runtime lattice coordinates and heights are in meters.
    private const double S = UnitConversionPolicy.GeneralsFeetToMeters;

    private const int SamplesPerAxis = 200;

    private const double CorridorCentre = 990d * S;

    private const double HalfWidth = 15d * S;

    private const double HalfRouteLength = 400d * S;

    private const int SweepLayoutCount = 256;

    private const int SweepMapCount = 4;

    private const uint SweepSeed = 0x2545F491u;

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

    private static readonly string Diagonal34Golden = string.Join('\n', new[]
    {
        "fingerprint=F8F91C05D8F007487D80ACF95A9FDC3E9AB18A2B55E760BE6B6C36630B877BF2",
        "targets=2136 Flush=20 Bench=40 Approach=325 UnderDeckCut=385 Shoulder=1366",
        "toeStartS=-370 toeEndS=1160 lateral=[-25,25] datum=1079.9609375",
        "first=(51,39) Approach 1037.78926128606 last=(150,156) Shoulder 1121.4544637144804",
        "named flush (75,67) (75,67) Flush 1081.4509375",
        "named under-deck (99,99) (99,99) UnderDeckCut 1078.9809375",
        "named bench (74,65) (74,65) Bench 1079.9609375",
        "named approach (54,39) (54,39) Approach 1039.4647684946904",
        "named shoulder (103,96) (103,96) Shoulder 1079.296875",
    });

    private static readonly string Steep512Golden = string.Join('\n', new[]
    {
        "fingerprint=58AEE46333732909A5085E2A49143F8951341A972DF063C98157DBA00B6516D7",
        "targets=1960 Flush=20 Bench=40 Approach=260 UnderDeckCut=385 Shoulder=1255",
        "toeStartS=-300 toeEndS=1099.9999389648438 lateral=[-25,25] datum=1079.53125",
        "first=(70,35) Approach 1046.0997314453125 last=(132,161) Shoulder 1113.8501835949157",
        "named flush (84,62) (84,62) Flush 1081.2013037109375",
        "named under-deck (99,99) (99,99) UnderDeckCut 1078.55125",
        "named bench (83,60) (83,60) Bench 1079.53125",
        "named approach (73,36) (73,36) Approach 1048.065940862492",
        "named shoulder (104,97) (104,97) Shoulder 1080.3814375",
    });

    private static readonly string Steep512OffsetGolden = string.Join('\n', new[]
    {
        "fingerprint=65A9926BFC4AABAF4F1D710AFC9431D82AE73E8FC9AA8D4F3B0159D651010FE2",
        "targets=1960 Flush=20 Bench=40 Approach=260 UnderDeckCut=385 Shoulder=1255",
        "toeStartS=-300 toeEndS=1099.9999389648438 lateral=[-25,25] datum=1086.796875",
        "first=(79,44) Approach 1053.252197265625 last=(141,170) Shoulder 1121.6200972472461",
        "named flush (93,71) (93,71) Flush 1088.6468603515625",
        "named under-deck (108,108) (108,108) UnderDeckCut 1085.816875",
        "named bench (92,69) (92,69) Bench 1086.796875",
        "named approach (82,45) (82,45) Approach 1055.3632906239684",
        "named shoulder (113,106) (113,106) Shoulder 1087.483",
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

    private static readonly string TwoApplyGolden = "apply=(48,36,150,161,3265) elevations=6C0FE6C13C9F625EFA9A2843262C358AD49C081A6821E9DD6BD0415706A1B422";

    private static readonly string ThreeApplyGolden = "apply=(48,36,150,173,4211) elevations=3B07FD67BABAB0A5E4DC17DA72A0CB0C6475103E0D93D367630C70F791F09CE6";

    private static readonly string SweepGolden = "C794AF6CB04C08AC58FE4C0B479D7F8DF20D56598F0D5B5A77A0B9182B7613DF";

    private const int SweepSupportedGolden = 145;

    [Fact]
    public void AxisAlignedRoute_PlanMatchesTheWholeLatticeOutput()
    {
        var heightMap = CreateMap();
        var route = new BridgeRoute(new Vector2((float)(990d * S), (float)(590d * S)), new Vector2((float)(990d * S), (float)(1390d * S)));
        var plan = PlanOrFail(heightMap, route, HalfWidth);

        Report("axis", plan);
        AssertMembership(heightMap, plan);
        Assert.Equal(AxisGolden, Summarize(plan));
    }

    [Fact]
    public void Diagonal34Route_PlanMatchesTheWholeLatticeOutput()
    {
        var heightMap = CreateMap();
        var plan = PlanOrFail(heightMap, PythagoreanRoute(3, 4, 5), HalfWidth);

        Report("diagonal34", plan);
        AssertMembership(heightMap, plan);
        Assert.Equal(Diagonal34Golden, Summarize(plan));
    }

    [Fact]
    public void Steep512Route_PlanMatchesTheWholeLatticeOutput()
    {
        var heightMap = CreateMap();
        var plan = PlanOrFail(heightMap, PythagoreanRoute(5, 12, 13), HalfWidth);

        Report("steep512", plan);
        AssertMembership(heightMap, plan);
        Assert.Equal(Steep512Golden, Summarize(plan));
    }

    [Fact]
    public void RouteRunningPastTheLatticeEdge_PlanIsClippedAndApplies()
    {
        var heightMap = CreateMap();
        var route = new BridgeRoute(new Vector2((float)(1960d * S), (float)(790d * S)), new Vector2((float)(1960d * S), (float)(1190d * S)));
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
            PlanOrFail(heightMap, new BridgeRoute(new Vector2((float)(990d * S), (float)(590d * S)), new Vector2((float)(990d * S), (float)(1390d * S))), HalfWidth),
            PlanOrFail(heightMap, PythagoreanRoute(3, 4, 5), HalfWidth),
        };
        var expected = new[] { AxisGolden, Diagonal34Golden };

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
            PlanOrFail(heightMap, new BridgeRoute(new Vector2((float)(990d * S), (float)(590d * S)), new Vector2((float)(990d * S), (float)(1390d * S))), HalfWidth),
            PlanOrFail(heightMap, PythagoreanRoute(3, 4, 5), HalfWidth),
            PlanOrFail(heightMap, PythagoreanRoute(5, 12, 13, 1080d * S, 1080d * S), HalfWidth),
        };
        var expected = new[] { AxisGolden, Diagonal34Golden, Steep512OffsetGolden };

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
    public void SeededSweep_OutcomesAndAppliedElevationsMatchTheGolden()
    {
        var random = new DeterministicRandom(SweepSeed);
        var text = new StringBuilder();
        var supported = 0;
        var layoutsPerMap = SweepLayoutCount / SweepMapCount;

        for (var map = 0; map < SweepMapCount; map++)
        {
            var heightMap = CreateSweepMap(map);
            var plans = new List<GeneratedBridgeCorridorPlan>();

            for (var k = 0; k < layoutsPerMap; k++)
            {
                var route = RandomRoute(random);
                var halfWidth = random.Next(10, 40) * S;
                var plan = GeneratedBridgeCorridorPlanner.TryPlan(heightMap, LayoutFor(heightMap, route, halfWidth), out var reason);

                if (plan == null)
                {
                    text.Append(FormattableString.Invariant($"null {reason}\n"));
                    continue;
                }

                supported++;
                AssertMembership(heightMap, plan);
                text.Append("plan ").Append(Fingerprint(plan)).Append('\n');
                plans.Add(plan);
            }

            var result = GeneratedBridgeCorridorPlanner.Apply(heightMap, plans);
            text.Append(SummarizeApply(heightMap, result)).Append('\n');
        }

        var digest = Hash(text.ToString());
        output.WriteLine(FormattableString.Invariant($"sweep layouts={SweepLayoutCount} supported={supported} golden={digest}"));

        Assert.Equal(SweepSupportedGolden, supported);
        Assert.Equal(SweepGolden, digest);
    }

    [Fact]
    public void RouteWithoutRoomForAnApproach_IsUnsupported()
    {
        var heightMap = CreateMap();
        var route = new BridgeRoute(new Vector2((float)(20d * S), (float)(990d * S)), new Vector2((float)(620d * S), (float)(990d * S)));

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
                // Legacy game units: the elevation integers are unitless golden data.
                var x = i * 10d;
                var y = j * 10d;
                var rough = ((i * 37) + (j * 91)) % 17;
                var height = 1000d + (0.05d * x) + (0.03d * y) + (0.05d * rough);
                elevations[i, j] = (ushort)Math.Round(height / BridgeLandingBand.ElevationStep, MidpointRounding.AwayFromZero);
            }
        }

        return new HeightMap(HeightMapData.Create16Bit(0, elevations));
    }

    private static HeightMap CreateSweepMap(int kind)
    {
        var elevations = new ushort[SamplesPerAxis, SamplesPerAxis];

        for (var i = 0; i < SamplesPerAxis; i++)
        {
            for (var j = 0; j < SamplesPerAxis; j++)
            {
                var height = kind switch
                {
                    0 => 1000d + (4d * (i / 20)) + (2d * (j / 25)),
                    1 => 1000d + (0.5d * i) + (0.3d * j) + (0.05d * (((i * 37) + (j * 91)) % 17)),
                    2 => 1000d + (0.4d * Math.Abs((i % 40) - 20)),
                    _ => 1000d + (0.2d * ((i + j) % 30)),
                };
                elevations[i, j] = (ushort)Math.Round(height / BridgeLandingBand.ElevationStep, MidpointRounding.AwayFromZero);
            }
        }

        return new HeightMap(HeightMapData.Create16Bit(0, elevations));
    }

    private static BridgeRoute RandomRoute(DeterministicRandom random)
    {
        int dx;
        int dy;

        do
        {
            dx = random.Next(-29, 29);
            dy = random.Next(-29, 29);
        }
        while (dx == 0 && dy == 0);

        var length = Math.Sqrt((dx * dx) + (dy * dy));
        var deckLength = random.Next(200, 900);
        var startX = random.Next(0, 1990);
        var startY = random.Next(0, 1990);
        var scale = deckLength / length;

        return new BridgeRoute(
            new Vector2((float)(startX * S), (float)(startY * S)),
            new Vector2((float)((startX + (dx * scale)) * S), (float)((startY + (dy * scale)) * S)));
    }

    private static BridgeRoute PythagoreanRoute(int dx, int dy, int hypotenuse, double centreX = CorridorCentre, double centreY = CorridorCentre)
    {
        var scale = HalfRouteLength / hypotenuse;
        var offsetX = dx * scale;
        var offsetY = dy * scale;

        return new BridgeRoute(
            new Vector2((float)(centreX - offsetX), (float)(centreY - offsetY)),
            new Vector2((float)(centreX + offsetX), (float)(centreY + offsetY)));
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
            new Vector3(-2000f * (float)S, -2000f * (float)S, (float)datum - (4f * (float)S)),
            new Vector3(2000f * (float)S, -2000f * (float)S, (float)datum + (4f * (float)S)),
            new Vector3(-2000f * (float)S, 2000f * (float)S, (float)datum - (4f * (float)S)));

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
            ("bench", -20d * S, 0d),
            ("approach", plan.ApproachStart.ToeS + (20d * S), 0d),
            ("shoulder", plan.Route.Length / 2d, plan.LateralMax + (25d * S)),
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

    /// <summary>
    /// xorshift32 with integer arithmetic only, so the sweep layouts are identical on every platform.
    /// </summary>
    private sealed class DeterministicRandom(uint seed)
    {
        private uint _state = seed;

        public int Next(int minInclusive, int maxInclusive)
        {
            _state ^= _state << 13;
            _state ^= _state >> 17;
            _state ^= _state << 5;

            var span = (uint)(maxInclusive - minInclusive + 1);

            return minInclusive + (int)(_state % span);
        }
    }
}
