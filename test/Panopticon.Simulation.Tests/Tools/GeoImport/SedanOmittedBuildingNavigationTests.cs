#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Data.Map;
using Panopticon.Graphics;
using Panopticon.Logic.Object;
using Panopticon.Tests;
using Panopticon.Tests.Data;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;
using Xunit.Sdk;
using Rectangle = Panopticon.Mathematics.Rectangle;

namespace Panopticon.Tests.Tools.GeoImport;

[Collection("SerialGameTests")]
public sealed class SedanOmittedBuildingNavigationTests
{
    private const float CameraHeightMeters = 300f * 0.3048f;

    [Trait("Category", "Interactive")]
    [SedanOmittedBuildingNavigationFact(SageGame.CncGenerals)]
    public void OmittedBuildingFootprint_BlocksInstalledUnitPathBeforeAndOpensAfter()
    {
        var beforePackage = RequiredPath("WP1250_NAV_BEFORE_PACKAGE");
        var afterPackage = RequiredPath("WP1250_NAV_AFTER_PACKAGE");
        var receiptPath = RequiredPath("WP1250_NAV_RECEIPT");
        var viewerPrefix = Environment.GetEnvironmentVariable("WP1250_NAV_VIEWER_PREFIX")?.Trim();
        if (string.IsNullOrWhiteSpace(viewerPrefix))
        {
            viewerPrefix = null;
        }

        Assert.False(File.Exists(receiptPath), $"Refusing to overwrite receipt {receiptPath}.");

        var beforeModel = new PackageReader(beforePackage).Read();
        var afterModel = new PackageReader(afterPackage).Read();
        var beforeMasks = ReadMasks(beforePackage);
        var afterMasks = ReadMasks(afterPackage);
        var scratchRoot = Path.Combine("/tmp/opencode", $"wp1250-navigation-{Guid.NewGuid():N}");
        var beforeUserRoot = Path.Combine(scratchRoot, "user-before");
        var afterUserRoot = Path.Combine(scratchRoot, "user-after");
        Directory.CreateDirectory(scratchRoot);
        Exception? failure = null;

        try
        {
            using var beforeGame = NewGame(beforeUserRoot);
            beforeGame.LoadMap(beforePackage, [], GameType.SinglePlayer);
            using var afterGame = NewGame(afterUserRoot);
            afterGame.LoadMap(afterPackage, [], GameType.SinglePlayer);
            beforeGame.EnableFixedLogicTimestep();
            afterGame.EnableFixedLogicTimestep();

            var proof = FindReachablePair(
                beforeGame,
                afterGame,
                beforeModel,
                afterModel,
                beforeMasks,
                afterMasks);
            Assert.False(proof.Before.EndIsPassable, "The before package accepted the released target.");
            Assert.True(proof.After.EndIsPassable, "The after package refused the released target.");
            Assert.NotEmpty(proof.After.Route);
            Assert.Equal(proof.Selection.Target, proof.After.Route[^1]);
            Assert.NotEqual(proof.Selection.Target, proof.Before.Route.LastOrDefault());
            Assert.False(proof.Before.NeighborDestinationEndIsPassable);
            Assert.False(proof.After.NeighborDestinationEndIsPassable);
            Assert.NotEmpty(proof.Before.NeighborDestinationRoute);
            Assert.NotEmpty(proof.After.NeighborDestinationRoute);
            Assert.DoesNotContain(proof.Selection.Neighbor, proof.Before.NeighborDestinationRoute);
            Assert.DoesNotContain(proof.Selection.Neighbor, proof.After.NeighborDestinationRoute);

            var beforeCapture = Capture(
                beforeGame,
                proof.Selection,
                proof.Before,
                "before",
                scratchRoot,
                viewerPrefix);
            var afterCapture = Capture(
                afterGame,
                proof.Selection,
                proof.After,
                "after",
                scratchRoot,
                viewerPrefix);

            PublishIfRequested(beforeCapture.StagedPath, beforeCapture.ViewerPath);
            PublishIfRequested(afterCapture.StagedPath, afterCapture.ViewerPath);
            Directory.CreateDirectory(Path.GetDirectoryName(receiptPath)!);
            using (var receipt = new FileStream(receiptPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(receipt, new
                {
                    beforePackage,
                    afterPackage,
                    target = Cell(proof.Selection.Target),
                    start = Cell(proof.Selection.Start),
                    releasedMaskBefore = proof.Selection.BeforeMask,
                    releasedMaskAfter = proof.Selection.AfterMask,
                    retainedBuilding = new
                    {
                        proof.Selection.NeighborIdentity,
                        cell = Cell(proof.Selection.Neighbor),
                        distanceCells = proof.Selection.NeighborDistanceCells,
                        beforeBlocked = proof.Before.NeighborBlocked,
                        afterBlocked = proof.After.NeighborBlocked,
                        beforeDrawn = proof.Before.NeighborDrawn,
                        afterDrawn = proof.After.NeighborDrawn,
                    },
                    paths = new
                    {
                        before = PathReceipt(proof.Selection, proof.Before),
                        after = PathReceipt(proof.Selection, proof.After),
                    },
                    camera = new
                    {
                        lookAt = new { x = proof.Selection.CameraCentre.X, y = proof.Selection.CameraCentre.Y },
                        heightMeters = CameraHeightMeters,
                        framingOffsetMeters = new { x = 12f, y = 0f },
                        pitch = "default",
                        viewport = "1280x800",
                    },
                    captures = new
                    {
                        before = CaptureReceipt(beforeCapture),
                        after = CaptureReceipt(afterCapture),
                    },
                }, new JsonSerializerOptions { WriteIndented = true });
            }

            Console.WriteLine($"WP1250 navigation receipt: {receiptPath}");
            Console.WriteLine($"WP1250 route: ({proof.Selection.Start.X},{proof.Selection.Start.Y}) -> ({proof.Selection.Target.X},{proof.Selection.Target.Y}); before endIsPassable={proof.Before.EndIsPassable} routeNodes={proof.Before.Route.Length}; after endIsPassable={proof.After.EndIsPassable} routeNodes={proof.After.Route.Length}");
            Console.WriteLine($"WP1250 retained building: {proof.Selection.NeighborIdentity}, cell=({proof.Selection.Neighbor.X},{proof.Selection.Neighbor.Y}), distance={proof.Selection.NeighborDistanceCells:F2} cells");
            Console.WriteLine($"WP1250 retained destination: before endIsPassable={proof.Before.NeighborDestinationEndIsPassable} routeNodes={proof.Before.NeighborDestinationRoute.Length}; after endIsPassable={proof.After.NeighborDestinationEndIsPassable} routeNodes={proof.After.NeighborDestinationRoute.Length}; requested=({proof.Selection.Neighbor.X},{proof.Selection.Neighbor.Y})");
            Console.WriteLine($"WP1250 viewer captures: {beforeCapture.ViewerPath ?? "(not requested)"}; {afterCapture.ViewerPath ?? "(not requested)"}");
        }
        catch (Exception exception)
        {
            failure = exception;
            throw;
        }
        finally
        {
            if (Directory.Exists(scratchRoot))
            {
                try
                {
                    Directory.Delete(scratchRoot, recursive: true);
                    Console.WriteLine($"WP1250 scratch cleanup: removed {scratchRoot}");
                }
                catch when (failure is not null)
                {
                }
            }
        }
    }

    private static PairProof FindReachablePair(
        Game beforeGame,
        Game afterGame,
        MapInterchange beforeModel,
        MapInterchange afterModel,
        IReadOnlyList<byte[]> beforeMasks,
        IReadOnlyList<byte[]> afterMasks)
    {
        var beforeNavigation = beforeGame.Scene3D.Navigation;
        var afterNavigation = afterGame.Scene3D.Navigation;
        var beforeClaims = GetClaims(beforeModel);
        var afterClaims = GetClaims(afterModel);
        var targets = Enumerable.Range(1, Math.Min(beforeNavigation.GridHeight, afterNavigation.GridHeight) - 2)
            .SelectMany(y => Enumerable.Range(1, Math.Min(beforeNavigation.GridWidth, afterNavigation.GridWidth) - 2).Select(x => (X: x, Y: y)))
            .Where(cell => ReadMask(beforeMasks, cell) == 3 && ReadMask(afterMasks, cell) == 0)
            .OrderBy(cell => Math.Abs(cell.Y - 192))
            .ThenBy(cell => Math.Abs(cell.X - 192))
            .ToArray();
        var freedTargets = 0;
        var targetWithRetainedNeighbour = 0;
        var passabilityTransitions = 0;
        var startsChecked = 0;
        var routePairsChecked = 0;

        foreach (var target in targets)
        {
            var beforeTargetPassable = beforeNavigation.Graph.GetNode(target.X, target.Y).IsPassable;
            var afterTargetPassable = afterNavigation.Graph.GetNode(target.X, target.Y).IsPassable;
            if (beforeTargetPassable || !afterTargetPassable)
            {
                continue;
            }

            freedTargets++;
            var neighbor = FindRetainedNeighbour(
                target,
                beforeNavigation,
                afterNavigation,
                beforeClaims,
                afterClaims,
                beforeMasks,
                afterMasks,
                beforeGame,
                afterGame);
            if (neighbor is null)
            {
                continue;
            }

            targetWithRetainedNeighbour++;
            var selection = new Selection(
                target,
                neighbor.Cell,
                neighbor.Identity,
                neighbor.Cells,
                neighbor.Distance,
                ReadMask(beforeMasks, target),
                ReadMask(afterMasks, target),
                Midpoint(NodeWorld(afterNavigation, target), NodeWorld(afterNavigation, neighbor.Cell)));
            var starts = Enumerable.Range(0, beforeNavigation.GridHeight)
                .SelectMany(y => Enumerable.Range(0, beforeNavigation.GridWidth).Select(x => (X: x, Y: y)))
                .Where(start =>
                    Distance(start, target) is >= 20 and <= 80
                    && beforeNavigation.Graph.GetNode(start.X, start.Y).IsPassable
                    && afterNavigation.Graph.GetNode(start.X, start.Y).IsPassable)
                .OrderBy(start => Distance(start, target))
                .ThenBy(start => start.Y)
                .ThenBy(start => start.X)
                .Take(160)
                .ToArray();

            foreach (var start in starts)
            {
                startsChecked++;
                var beforeResult = Plan(beforeNavigation, start, target);
                if (beforeResult.EndIsPassable || beforeResult.Route.Length == 0 || beforeResult.Route[^1] == target)
                {
                    continue;
                }

                routePairsChecked++;
                var afterResult = Plan(afterNavigation, start, target);
                if (!afterResult.EndIsPassable || afterResult.Route.Length == 0 || afterResult.Route[^1] != target)
                {
                    continue;
                }

                passabilityTransitions++;
                var candidateSelection = selection with { Start = start };
                var beforeProof = VerifyNeighbour(beforeGame, beforeNavigation, candidateSelection, beforeResult);
                var afterProof = VerifyNeighbour(afterGame, afterNavigation, candidateSelection, afterResult);
                if (beforeProof.NeighborBlocked
                    && afterProof.NeighborBlocked
                    && beforeProof.NeighborDrawn
                    && afterProof.NeighborDrawn
                    && !beforeProof.NeighborDestinationEndIsPassable
                    && !afterProof.NeighborDestinationEndIsPassable
                    && beforeProof.NeighborDestinationRoute.Length > 0
                    && afterProof.NeighborDestinationRoute.Length > 0
                    && !beforeProof.NeighborDestinationRoute.Contains(neighbor.Cell)
                    && !afterProof.NeighborDestinationRoute.Contains(neighbor.Cell))
                {
                    var startWorld = NodeWorld(afterNavigation, start);
                    var targetWorld = NodeWorld(afterNavigation, target);
                    var neighborWorld = NodeWorld(afterNavigation, neighbor.Cell);
                    var cameraCentre = new Vector2(
                        (startWorld.X + targetWorld.X + neighborWorld.X) / 3f,
                        (startWorld.Y + targetWorld.Y + neighborWorld.Y) / 3f);
                    cameraCentre.X += 12f;
                    return new PairProof(
                        candidateSelection with { CameraCentre = cameraCentre },
                        beforeProof,
                        afterProof);
                }
            }
        }

        throw new InvalidOperationException(
            $"No installed navigation route pair found. mask3to0={targets.Length}, " +
            $"before-blocked/after-passable-targets={freedTargets}, targets-with-retained-drawn-neighbour={targetWithRetainedNeighbour}, " +
            $"passability-transition-routes={passabilityTransitions}, start-cells-checked={startsChecked}, " +
            $"before-routes-checked={routePairsChecked}.");
    }

    private static Neighbour? FindRetainedNeighbour(
        (int X, int Y) target,
        Panopticon.Navigation.Navigation beforeNavigation,
        Panopticon.Navigation.Navigation afterNavigation,
        IReadOnlyDictionary<string, HashSet<(int X, int Y)>> beforeClaims,
        IReadOnlyDictionary<string, HashSet<(int X, int Y)>> afterClaims,
        IReadOnlyList<byte[]> beforeMasks,
        IReadOnlyList<byte[]> afterMasks,
        Game beforeGame,
        Game afterGame)
    {
        return afterClaims
            .Where(pair => beforeClaims.ContainsKey(pair.Key))
            .SelectMany(pair =>
            {
                var commonCells = pair.Value.Where(beforeClaims[pair.Key].Contains).ToArray();
                return commonCells.Select(cell => new Neighbour(pair.Key, cell, commonCells, Distance(cell, target)));
            })
            .Where(item =>
                item.Distance is >= 1 and <= 12
                && ReadMask(beforeMasks, item.Cell) == 3
                && ReadMask(afterMasks, item.Cell) == 3
                && !beforeNavigation.Graph.GetNode(item.Cell.X, item.Cell.Y).IsPassable
                && !afterNavigation.Graph.GetNode(item.Cell.X, item.Cell.Y).IsPassable
                && HasDrawnBuilding(beforeGame, item.Identity)
                && HasDrawnBuilding(afterGame, item.Identity))
            .OrderBy(item => item.Distance)
            .FirstOrDefault();
    }

    private static PathProof VerifyNeighbour(
        Game game,
        Panopticon.Navigation.Navigation navigation,
        Selection selection,
        PathProof route)
    {
        var blocked = !navigation.Graph.GetNode(selection.Neighbor.X, selection.Neighbor.Y).IsPassable;
        var destinationPath = Plan(navigation, selection.Start, selection.Neighbor);
        return route with
        {
            NeighborBlocked = blocked,
            NeighborDrawn = HasDrawnBuilding(game, selection.NeighborIdentity),
            NeighborDestinationEndIsPassable = destinationPath.EndIsPassable,
            NeighborDestinationRoute = destinationPath.Route,
        };
    }

    private static PathProof Plan(
        Panopticon.Navigation.Navigation navigation,
        (int X, int Y) start,
        (int X, int Y) target)
    {
        var (path, endIsPassable) = CalculateUnitPath(navigation, NodeWorld(navigation, start), NodeWorld(navigation, target));
        var route = path
            .Select(navigation.GetNodeAt)
            .Where(node => node is not null)
            .Select(node => (node!.X, node.Y))
            .ToArray();
        return new PathProof(endIsPassable, route, false, false, false, []);
    }

    private static CaptureResult Capture(
        Game game,
        Selection selection,
        PathProof path,
        string stage,
        string scratchRoot,
        string? viewerPrefix)
    {
        var view = game.Scene3D.TacticalView;
        view.InitHeightForMap();
        view.SetAngleAndPitchToDefault();
        view.SnapHeightAboveGround(CameraHeightMeters);
        view.LookAt(new Vector3(selection.CameraCentre.X, selection.CameraCentre.Y, 0f));
        game.Panel.EnsureFrame(new Rectangle(0, 0, 1280, 800));
        for (var i = 0; i < 3; i++)
        {
            game.Render();
        }

        var rawPath = Path.Combine(scratchRoot, $"{stage}-raw.png");
        var annotatedPath = Path.Combine(scratchRoot, $"{stage}-annotated.png");
        var pixels = FrameCapturer.Capture(game.GraphicsDevice, game.Panel.Framebuffer.ColorTargets[0].Target);
        GeoImportCaptureEvidence.RequireTexturedFrame(pixels.PixelData, $"WP1250 {stage}");
        FrameCapturer.CaptureToPng(game.GraphicsDevice, game.Panel.Framebuffer.ColorTargets[0].Target, rawPath);
        using (var image = Image.Load<Rgba32>(rawPath))
        {
            Brighten(image);
            var navigation = game.Scene3D.Navigation;
            var startScreen = ProjectGround(game, NodeWorld(navigation, selection.Start));
            var routeScreens = path.Route.Select(cell => ProjectGround(game, NodeWorld(navigation, cell))).ToArray();
            var targetScreen = ProjectGround(game, NodeWorld(navigation, selection.Target));
            var neighborScreen = ProjectGround(game, NodeWorld(navigation, selection.Neighbor));
            var footprint = ProjectFootprint(game, navigation, selection.NeighborCells);
            RequireVisible(startScreen, image, $"{stage} start");
            RequireVisible(targetScreen, image, $"{stage} target");
            Assert.NotEmpty(routeScreens);
            foreach (var point in routeScreens)
            {
                RequireVisible(point, image, $"{stage} route node");
            }

            Assert.True(footprint.Count >= 4, $"{stage} retained building footprint has too few projected boundary points.");
            Assert.All(footprint, point => RequireVisible(point, image, $"{stage} retained-building footprint"));
            DrawRoute(image, startScreen, routeScreens, path.EndIsPassable, targetScreen);
            DrawFootprint(image, footprint, neighborScreen);
            DrawLabel(image, 20, 18, $"{stage.ToUpperInvariant()}: {(path.EndIsPassable ? "OPEN TARGET" : "BLOCKED TARGET")}", new Rgba32(12, 32, 52, 250), 3);
            DrawLabel(image, 20, 50, "CYAN ROUTE YELLOW START RED BLOCKED GOLD OPEN", new Rgba32(12, 32, 52, 250), 3);
            DrawLabel(image, 20, image.Height - 36, "RED OUTLINE: RETAINED BUILDING CLAIM CELLS", new Rgba32(62, 18, 20, 250), 3);
            ValidateEvidencePixels(image, routeScreens, footprint, startScreen, targetScreen, path.EndIsPassable, $"{stage}");
            image.SaveAsPng(annotatedPath);

            return new CaptureResult(
                annotatedPath,
                viewerPrefix is null ? null : Path.GetFullPath($"{viewerPrefix}-{stage}-v5.png"),
                startScreen,
                targetScreen,
                neighborScreen,
                routeScreens,
                footprint,
                CameraHeightMeters);
        }
    }

    private static void Brighten(Image<Rgba32> image)
    {
        for (var y = 0; y < image.Height; y++)
        {
            for (var x = 0; x < image.Width; x++)
            {
                var pixel = image[x, y];
                image[x, y] = new Rgba32(
                    (byte)Math.Min(255, (pixel.R * 1.65f) + 8f),
                    (byte)Math.Min(255, (pixel.G * 1.65f) + 8f),
                    (byte)Math.Min(255, (pixel.B * 1.65f) + 8f),
                    pixel.A);
            }
        }
    }

    private static Vector3 ProjectGround(Game game, Vector3 point)
    {
        var z = game.TerrainLogic.GetGroundHeight(point.X, point.Y);
        return game.Scene3D.Camera.WorldToScreenPoint(new Vector3(point.X, point.Y, z));
    }

    private static List<Vector3> ProjectFootprint(
        Game game,
        Panopticon.Navigation.Navigation navigation,
        IReadOnlyCollection<(int X, int Y)> cells)
    {
        var claimed = cells.ToHashSet();
        var boundary = new List<Vector3>();
        var horizontalStep = NodeWorld(navigation, (1, 0)) - NodeWorld(navigation, (0, 0));
        var verticalStep = NodeWorld(navigation, (0, 1)) - NodeWorld(navigation, (0, 0));
        foreach (var cell in claimed.OrderBy(cell => cell.Y).ThenBy(cell => cell.X))
        {
            var centre = NodeWorld(navigation, cell);
            var topLeft = centre - (horizontalStep + verticalStep) * 0.5f;
            var topRight = topLeft + horizontalStep;
            var bottomRight = topRight + verticalStep;
            var bottomLeft = topLeft + verticalStep;
            if (!claimed.Contains((cell.X, cell.Y - 1)))
            {
                boundary.Add(ProjectGround(game, topLeft));
                boundary.Add(ProjectGround(game, topRight));
            }

            if (!claimed.Contains((cell.X + 1, cell.Y)))
            {
                boundary.Add(ProjectGround(game, topRight));
                boundary.Add(ProjectGround(game, bottomRight));
            }

            if (!claimed.Contains((cell.X, cell.Y + 1)))
            {
                boundary.Add(ProjectGround(game, bottomRight));
                boundary.Add(ProjectGround(game, bottomLeft));
            }

            if (!claimed.Contains((cell.X - 1, cell.Y)))
            {
                boundary.Add(ProjectGround(game, bottomLeft));
                boundary.Add(ProjectGround(game, topLeft));
            }
        }

        return boundary;
    }

    private static void DrawRoute(
        Image<Rgba32> image,
        Vector3 start,
        IReadOnlyList<Vector3> route,
        bool reachedTarget,
        Vector3 target)
    {
        var points = new List<Vector3> { start };
        points.AddRange(route);
        for (var i = 1; i < points.Count; i++)
        {
            DrawLine(image, points[i - 1], points[i], new Rgba32(10, 245, 255, 255), 6);
        }

        foreach (var point in points)
        {
            DrawMarker(image, point, new Rgba32(10, 245, 255, 255), 6);
        }

        DrawMarker(image, start, new Rgba32(255, 235, 20, 255), 11);
        DrawMarker(image, target, reachedTarget ? new Rgba32(255, 190, 20, 255) : new Rgba32(255, 55, 45, 255), 12);
    }

    private static void DrawFootprint(Image<Rgba32> image, IReadOnlyList<Vector3> boundary, Vector3 leaderEnd)
    {
        var colour = new Rgba32(255, 42, 35, 255);
        for (var i = 0; i + 1 < boundary.Count; i += 2)
        {
            DrawLine(image, boundary[i], boundary[i + 1], colour, 5);
        }

        var first = boundary[0];
        DrawLine(image, first, leaderEnd, colour, 3);
        DrawMarker(image, leaderEnd, colour, 9);
    }

    private static void DrawMarker(Image<Rgba32> image, Vector3 screen, Rgba32 colour, int radius)
    {
        var centreX = (int)MathF.Round(screen.X);
        var centreY = (int)MathF.Round(screen.Y);
        for (var y = -radius; y <= radius; y++)
        {
            for (var x = -radius; x <= radius; x++)
            {
                if ((x * x) + (y * y) <= radius * radius
                    && centreX + x >= 0 && centreY + y >= 0
                    && centreX + x < image.Width && centreY + y < image.Height)
                {
                    image[centreX + x, centreY + y] = colour;
                }
            }
        }
    }

    private static void DrawLine(Image<Rgba32> image, Vector3 from, Vector3 to, Rgba32 colour, int thickness)
    {
        var x0 = (int)MathF.Round(from.X);
        var y0 = (int)MathF.Round(from.Y);
        var x1 = (int)MathF.Round(to.X);
        var y1 = (int)MathF.Round(to.Y);
        var dx = Math.Abs(x1 - x0);
        var sx = x0 < x1 ? 1 : -1;
        var dy = -Math.Abs(y1 - y0);
        var sy = y0 < y1 ? 1 : -1;
        var error = dx + dy;
        while (true)
        {
            for (var oy = -thickness / 2; oy <= thickness / 2; oy++)
            {
                for (var ox = -thickness / 2; ox <= thickness / 2; ox++)
                {
                    var px = x0 + ox;
                    var py = y0 + oy;
                    if (px >= 0 && py >= 0 && px < image.Width && py < image.Height)
                    {
                        image[px, py] = colour;
                    }
                }
            }

            if (x0 == x1 && y0 == y1)
            {
                break;
            }

            var twiceError = 2 * error;
            if (twiceError >= dy)
            {
                error += dy;
                x0 += sx;
            }

            if (twiceError <= dx)
            {
                error += dx;
                y0 += sy;
            }
        }
    }

    private static void RequireVisible(Vector3 point, Image<Rgba32> image, string description)
    {
        Assert.True(
            point.X >= 0f && point.Y >= 0f && point.X < image.Width && point.Y < image.Height && point.Z > 0f,
            $"{description} projects outside the visible viewport: ({point.X:F1},{point.Y:F1},{point.Z:F3}).");
    }

    private static void ValidateEvidencePixels(
        Image<Rgba32> image,
        IReadOnlyList<Vector3> route,
        IReadOnlyList<Vector3> footprint,
        Vector3 start,
        Vector3 target,
        bool targetReached,
        string stage)
    {
        var routePixels = CountNear(image, route[0], new Rgba32(10, 245, 255, 255), 4);
        var footprintPixels = footprint.Sum(point => CountNear(image, point, new Rgba32(255, 42, 35, 255), 4));
        var startPixels = CountNear(image, start, new Rgba32(255, 235, 20, 255), 5);
        var targetColour = targetReached ? new Rgba32(255, 190, 20, 255) : new Rgba32(255, 55, 45, 255);
        var targetPixels = CountNear(image, target, targetColour, 5);
        var texturedPixels = 0;
        for (var y = 80; y < image.Height - 60; y += 3)
        {
            for (var x = 0; x < image.Width; x += 3)
            {
                var p = image[x, y];
                if (Math.Max(p.R, Math.Max(p.G, p.B)) - Math.Min(p.R, Math.Min(p.G, p.B)) > 18)
                {
                    texturedPixels++;
                }
            }
        }

        Assert.True(routePixels > 20, $"{stage} calculated route overlay was not measurable in the image.");
        Assert.True(footprintPixels > 20, $"{stage} claimed-cell building outline was not measurable in the image.");
        Assert.True(startPixels > 20 && targetPixels > 20, $"{stage} start or target marker was not measurable in the image.");
        Assert.True(texturedPixels > 1000, $"{stage} capture has insufficient non-gray terrain pixels: {texturedPixels}.");
    }

    private static int CountNear(Image<Rgba32> image, Vector3 point, Rgba32 colour, int radius)
    {
        var centreX = (int)MathF.Round(point.X);
        var centreY = (int)MathF.Round(point.Y);
        var count = 0;
        for (var y = Math.Max(0, centreY - radius); y <= Math.Min(image.Height - 1, centreY + radius); y++)
        {
            for (var x = Math.Max(0, centreX - radius); x <= Math.Min(image.Width - 1, centreX + radius); x++)
            {
                var pixel = image[x, y];
                if (Math.Abs(pixel.R - colour.R) < 8 && Math.Abs(pixel.G - colour.G) < 8 && Math.Abs(pixel.B - colour.B) < 8)
                {
                    count++;
                }
            }
        }

        return count;
    }

    private static void DrawLabel(Image<Rgba32> image, int x, int y, string text, Rgba32 background, int scale)
    {
        var width = (text.Length * 4 * scale) + 12;
        for (var py = y - 7; py < y + (7 * scale) + 7; py++)
        {
            for (var px = x - 7; px < x + width; px++)
            {
                if (px >= 0 && py >= 0 && px < image.Width && py < image.Height)
                {
                    image[px, py] = background;
                }
            }
        }

        var cursor = x;
        foreach (var character in text)
        {
            DrawGlyph(image, cursor, y, character, scale);
            cursor += 4 * scale;
        }
    }

    private static void DrawGlyph(Image<Rgba32> image, int x, int y, char character, int scale)
    {
        var rows = Glyph(character);
        for (var row = 0; row < rows.Length; row++)
        {
            for (var column = 0; column < rows[row].Length; column++)
            {
                if (rows[row][column] == '1')
                {
                    for (var sy = 0; sy < scale; sy++)
                    {
                        for (var sx = 0; sx < scale; sx++)
                        {
                            image[x + (column * scale) + sx, y + (row * scale) + sy] = new Rgba32(255, 255, 255, 255);
                        }
                    }
                }
            }
        }
    }

    private static string[] Glyph(char character) => character switch
    {
        'A' => ["010", "101", "111", "101", "101"],
        'B' => ["110", "101", "110", "101", "110"],
        'C' => ["011", "100", "100", "100", "011"],
        'D' => ["110", "101", "101", "101", "110"],
        'E' => ["111", "100", "110", "100", "111"],
        'F' => ["111", "100", "110", "100", "100"],
        'G' => ["011", "100", "101", "101", "011"],
        'H' => ["101", "101", "111", "101", "101"],
        'I' => ["111", "010", "010", "010", "111"],
        'K' => ["101", "101", "110", "101", "101"],
        'L' => ["100", "100", "100", "100", "111"],
        'M' => ["101", "111", "111", "101", "101"],
        'N' => ["101", "111", "111", "111", "101"],
        'O' => ["010", "101", "101", "101", "010"],
        'P' => ["110", "101", "110", "100", "100"],
        'R' => ["110", "101", "110", "101", "101"],
        'S' => ["011", "100", "010", "001", "110"],
        'T' => ["111", "010", "010", "010", "010"],
        'U' => ["101", "101", "101", "101", "111"],
        'V' => ["101", "101", "101", "101", "010"],
        'W' => ["101", "101", "111", "111", "101"],
        'Y' => ["101", "101", "010", "010", "010"],
        '0' => ["111", "101", "101", "101", "111"],
        '1' => ["010", "110", "010", "010", "111"],
        '2' => ["110", "001", "010", "100", "111"],
        '3' => ["110", "001", "010", "001", "110"],
        '4' => ["101", "101", "111", "001", "001"],
        '5' => ["111", "100", "110", "001", "110"],
        '6' => ["011", "100", "110", "101", "010"],
        '7' => ["111", "001", "010", "010", "010"],
        '8' => ["010", "101", "010", "101", "010"],
        '9' => ["010", "101", "011", "001", "110"],
        '(' => ["001", "010", "010", "010", "001"],
        ')' => ["100", "010", "010", "010", "100"],
        ',' => ["000", "000", "000", "010", "100"],
        ':' => ["000", "010", "000", "010", "000"],
        ' ' => ["000", "000", "000", "000", "000"],
        _ => ["111", "001", "010", "000", "010"],
    };

    private static bool HasDrawnBuilding(Game game, string identity) =>
        game.Scene3D.GameObjects.Objects.Any(gameObject => gameObject.BodyModule is GeneratedBuildingBody body && body.SourceId == identity);

    private static Game NewGame(string userRoot)
    {
        Directory.CreateDirectory(userRoot);
        return new Game(
            InstalledFilesTestData.GetInstallation(SageGame.CncGenerals),
            preferredBackend: null,
            new Configuration { NoAudio = true, SkipStartingBuildings = true, UserDataRootPath = userRoot },
            window: null);
    }

    private static (IList<Vector3> Path, bool EndIsPassable) CalculateUnitPath(
        Panopticon.Navigation.Navigation navigation,
        Vector3 start,
        Vector3 target)
    {
        var path = navigation.CalculatePath(start, target, out var endIsPassable, Panopticon.Navigation.PathRequestOrigin.Unit);
        return (path, endIsPassable);
    }

    private static Dictionary<string, HashSet<(int X, int Y)>> GetClaims(MapInterchange model) =>
        model.Buildings!.Buildings.ToDictionary(
            building => $"{building.SourceId}/{building.FeatureId}",
            building => building.ClaimedCells!.Select(cell => (cell.X, cell.Y)).ToHashSet(),
            StringComparer.Ordinal);

    private static byte[][] ReadMasks(string package)
    {
        var result = new byte[9][];
        for (var cy = 0; cy < 3; cy++)
        {
            for (var cx = 0; cx < 3; cx++)
            {
                result[(cy * 3) + cx] = File.ReadAllBytes(Path.Combine(package, "layers", $"masks_{cx}_{cy}.bin"));
                Assert.Equal(129 * 129, result[(cy * 3) + cx].Length);
            }
        }

        return result;
    }

    private static byte ReadMask(IReadOnlyList<byte[]> masks, (int X, int Y) cell)
    {
        var cx = Math.Min(cell.X / 128, 2);
        var cy = Math.Min(cell.Y / 128, 2);
        var localX = cell.X - (cx * 128);
        var localY = cell.Y - (cy * 128);
        return masks[(cy * 3) + cx][(localY * 129) + localX];
    }

    private static Vector3 NodeWorld(Panopticon.Navigation.Navigation navigation, (int X, int Y) cell)
    {
        var position = navigation.GetNodePosition(navigation.Graph.GetNode(cell.X, cell.Y));
        return new Vector3(position.X, position.Y, 0f);
    }

    private static Vector2 Midpoint(Vector3 left, Vector3 right) => new((left.X + right.X) * 0.5f, (left.Y + right.Y) * 0.5f);

    private static double Distance((int X, int Y) left, (int X, int Y) right)
    {
        var dx = left.X - right.X;
        var dy = left.Y - right.Y;
        return Math.Sqrt((dx * dx) + (dy * dy));
    }

    private static void PublishIfRequested(string stagedPath, string? viewerPath)
    {
        if (viewerPath is null)
        {
            return;
        }

        var directory = Path.GetDirectoryName(viewerPath)!;
        Directory.CreateDirectory(directory);
        var temporaryPath = Path.Combine(directory, $".{Path.GetFileName(viewerPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var source = File.OpenRead(stagedPath))
            using (var output = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                source.CopyTo(output);
                output.Flush(flushToDisk: true);
            }

            File.Move(temporaryPath, viewerPath, overwrite: false);
            Assert.True(new FileInfo(viewerPath).Length > 0, $"Published capture is empty: {viewerPath}");
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private static object Cell((int X, int Y) cell) => new { x = cell.X, y = cell.Y };

    private static object PathReceipt(Selection selection, PathProof proof) => new
    {
        start = Cell(selection.Start),
        target = Cell(selection.Target),
        endIsPassable = proof.EndIsPassable,
        route = proof.Route.Select(Cell).ToArray(),
        neighborBlocked = proof.NeighborBlocked,
        neighborDrawn = proof.NeighborDrawn,
        retainedBuildingDestination = new
        {
            requestedTarget = Cell(selection.Neighbor),
            endIsPassable = proof.NeighborDestinationEndIsPassable,
            route = proof.NeighborDestinationRoute.Select(Cell).ToArray(),
            targetReached = proof.NeighborDestinationRoute.Contains(selection.Neighbor),
        },
    };

    private static object CaptureReceipt(CaptureResult capture) => new
    {
        viewerPath = capture.ViewerPath,
        startScreen = ScreenPoint(capture.StartScreen),
        targetScreen = ScreenPoint(capture.TargetScreen),
        neighborScreen = ScreenPoint(capture.NeighborScreen),
        routeScreen = capture.RouteScreens.Select(ScreenPoint).ToArray(),
        footprintScreen = capture.FootprintScreens.Select(ScreenPoint).ToArray(),
        cameraHeightMeters = capture.CameraHeightMeters,
    };

    private static object ScreenPoint(Vector3 point) => new
    {
        x = point.X,
        y = point.Y,
        depth = point.Z,
        visible = point.X >= 0f && point.Y >= 0f && point.X < 1280f && point.Y < 800f,
    };

    private static string RequiredPath(string name)
    {
        var value = Environment.GetEnvironmentVariable(name)?.Trim();
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidOperationException($"Set {name} to an explicit path to run this installed-game proof.");
        }

        return Path.GetFullPath(value);
    }

    private sealed record Selection(
        (int X, int Y) Target,
        (int X, int Y) Neighbor,
        string NeighborIdentity,
        IReadOnlyCollection<(int X, int Y)> NeighborCells,
        double NeighborDistanceCells,
        byte BeforeMask,
        byte AfterMask,
        Vector2 CameraCentre)
    {
        public (int X, int Y) Start { get; init; }
    }

    private sealed record Neighbour(
        string Identity,
        (int X, int Y) Cell,
        IReadOnlyCollection<(int X, int Y)> Cells,
        double Distance);

    private sealed record PathProof(
        bool EndIsPassable,
        (int X, int Y)[] Route,
        bool NeighborBlocked,
        bool NeighborDrawn,
        bool NeighborDestinationEndIsPassable,
        (int X, int Y)[] NeighborDestinationRoute);

    private sealed record PairProof(Selection Selection, PathProof Before, PathProof After);

    private sealed record CaptureResult(
        string StagedPath,
        string? ViewerPath,
        Vector3 StartScreen,
        Vector3 TargetScreen,
        Vector3 NeighborScreen,
        Vector3[] RouteScreens,
        List<Vector3> FootprintScreens,
        float CameraHeightMeters);
}

[XunitTestCaseDiscoverer("Panopticon.Tests.GameTestDiscoverer", "Panopticon.Simulation.Tests")]
[AttributeUsage(AttributeTargets.Method)]
internal sealed class SedanOmittedBuildingNavigationFactAttribute : FactAttribute
{
    public readonly SageGame[] Games;

    public SedanOmittedBuildingNavigationFactAttribute(SageGame game, params SageGame[] otherGames)
    {
        Games = [game, .. otherGames];
        var requiredVariables = new[]
        {
            "WP1250_NAV_BEFORE_PACKAGE",
            "WP1250_NAV_AFTER_PACKAGE",
            "WP1250_NAV_RECEIPT",
        };
        var missing = requiredVariables.Where(name => string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(name))).ToArray();
        if (missing.Length > 0)
        {
            Skip = $"Opt-in installed navigation proof: set {string.Join(", ", missing)}.";
        }
    }
}
