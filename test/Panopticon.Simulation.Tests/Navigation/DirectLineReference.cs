using System;
using System.Collections.Generic;

namespace Panopticon.Tests.Navigation;

// Independent event-sampling oracle for the WP1175 cell walk: cuts the segment at every
// lattice line it crosses strictly between the endpoints and collects the cells of the cut
// points plus the midpoints between consecutive cuts. A corner cut point lands in exactly
// one cell once coordinates within 1e-9 of an integer are snapped, which encodes the corner
// rule without sharing any code with the implementation under test.
internal static class DirectLineReference
{
    private const double Epsilon = 1e-9;

    public static HashSet<(int X, int Y)> CrossedCells(double startX, double startY, double endX, double endY)
    {
        var cells = new HashSet<(int X, int Y)>();
        var dx = endX - startX;
        var dy = endY - startY;
        if (dx == 0 && dy == 0)
        {
            return cells;
        }

        var cuts = new List<double> { 0d, 1d };
        CollectCutParameters(startX, dx, cuts);
        CollectCutParameters(startY, dy, cuts);
        cuts.Sort();

        // Parameters within Epsilon of the previous one describe the same event (a lattice
        // corner pass); keep the first of each group.
        var events = new List<double>();
        foreach (var cut in cuts)
        {
            if (events.Count == 0 || cut - events[^1] > Epsilon)
            {
                events.Add(cut);
            }
        }

        for (var i = 0; i < events.Count; i++)
        {
            cells.Add(CellAt(startX, startY, endX, endY, events[i]));
            if (i > 0)
            {
                var middle = (events[i - 1] + events[i]) / 2;
                cells.Add(CellAt(startX, startY, endX, endY, middle));
            }
        }

        cells.Remove(CellOf(startX, startY));
        cells.Remove(CellOf(endX, endY));
        return cells;
    }

    private static void CollectCutParameters(double start, double delta, List<double> cuts)
    {
        if (delta == 0)
        {
            return;
        }

        var min = Math.Min(start, start + delta);
        var max = Math.Max(start, start + delta);
        for (var line = Math.Floor(min) + 1; line < max; line += 1)
        {
            cuts.Add((line - start) / delta);
        }
    }

    private static (int X, int Y) CellAt(double startX, double startY, double endX, double endY, double t) =>
        CellOf(startX + (t * (endX - startX)), startY + (t * (endY - startY)));

    private static (int X, int Y) CellOf(double x, double y) => ((int)Math.Floor(Snap(x)), (int)Math.Floor(Snap(y)));

    private static double Snap(double value)
    {
        var nearest = Math.Round(value);
        return Math.Abs(value - nearest) <= Epsilon ? nearest : value;
    }
}
