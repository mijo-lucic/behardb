using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;

namespace BeharDB.App.Services;

/// <summary>
/// Places the boxes of an ER diagram. A table that others refer to stands left of them, so the lines run
/// from right to left, one column per step of references. Tables with no reference at all go in a grid
/// below, so that they do not stretch the connected part.
/// </summary>
public static class DiagramLayout
{
    public const double ColumnGap = 90;
    public const double RowGap = 28;
    public const double Margin = 24;

    /// <param name="sizes">Each box by its key, in the order they should keep where nothing else decides.</param>
    /// <param name="references">From the box that refers to the box it refers to. References of a box to itself are ignored.</param>
    public static IReadOnlyDictionary<string, Point> Arrange(
        IReadOnlyList<(string Key, Size Size)> sizes, IEnumerable<(string From, string To)> references)
    {
        var size = sizes.ToDictionary(s => s.Key, s => s.Size);
        var order = sizes.Select((s, i) => (s.Key, i)).ToDictionary(x => x.Key, x => x.i);
        var targets = sizes.ToDictionary(s => s.Key, _ => new HashSet<string>());
        var sources = sizes.ToDictionary(s => s.Key, _ => new HashSet<string>());
        foreach (var (from, to) in references)
        {
            if (from != to && size.ContainsKey(from) && size.ContainsKey(to))
            {
                targets[from].Add(to);
                sources[to].Add(from);
            }
        }

        var linked = sizes.Select(s => s.Key).Where(k => targets[k].Count > 0 || sources[k].Count > 0).ToList();
        var alone = sizes.Select(s => s.Key).Where(k => targets[k].Count == 0 && sources[k].Count == 0).ToList();

        var layer = Layers(linked, targets);
        PullTowardsReferrers(linked, layer, sources);
        var columns = linked.GroupBy(k => layer[k]).OrderBy(g => g.Key)
            .Select(g => g.OrderBy(k => order[k]).ToList()).ToList();
        OrderByNeighbours(columns, targets, sources);

        var positions = new Dictionary<string, Point>();
        double totalArea = sizes.Sum(s => (s.Size.Width + ColumnGap) * (s.Size.Height + RowGap));
        // A column taller than this wraps into the next one, so a long list of lookups stays on screen.
        double maxColumnHeight = Math.Max(900, Math.Sqrt(totalArea) * 1.1);
        double x = Margin, bottom = Margin;
        foreach (var column in columns)
        {
            double y = Margin, width = 0;
            foreach (string key in column)
            {
                if (y > Margin && y + size[key].Height > maxColumnHeight)
                {
                    x += width + ColumnGap;
                    y = Margin;
                    width = 0;
                }
                positions[key] = new Point(x, y);
                y += size[key].Height + RowGap;
                width = Math.Max(width, size[key].Width);
                bottom = Math.Max(bottom, y);
            }
            x += width + ColumnGap;
        }

        // The tables without references, in rows as wide as the rest, or as a square of their own.
        double rowWidth = Math.Max(x - ColumnGap, Math.Sqrt(alone.Sum(k => (size[k].Width + ColumnGap) * (size[k].Height + RowGap))) * 1.6);
        double left = Margin, top = linked.Count > 0 ? bottom + RowGap * 2 : Margin, rowHeight = 0;
        foreach (string key in alone)
        {
            if (left > Margin && left + size[key].Width > rowWidth)
            {
                left = Margin;
                top += rowHeight + RowGap;
                rowHeight = 0;
            }
            positions[key] = new Point(left, top);
            left += size[key].Width + ColumnGap / 2;
            rowHeight = Math.Max(rowHeight, size[key].Height);
        }
        return positions;
    }

    /// <summary>
    /// The column of each box: 0 for one that refers to nothing, else one more than the furthest of those it refers to.
    /// A cycle of references is cut where the search meets it again.
    /// </summary>
    private static Dictionary<string, int> Layers(IReadOnlyList<string> keys, Dictionary<string, HashSet<string>> targets)
    {
        var layer = new Dictionary<string, int>();
        var visiting = new HashSet<string>();

        int Visit(string key)
        {
            if (layer.TryGetValue(key, out int known))
            {
                return known;
            }
            if (!visiting.Add(key))
            {
                return -1; // back in a cycle: this reference does not count
            }
            int value = 0;
            foreach (string target in targets[key])
            {
                value = Math.Max(value, Visit(target) + 1);
            }
            visiting.Remove(key);
            layer[key] = value;
            return value;
        }

        foreach (string key in keys)
        {
            Visit(key);
        }
        return layer;
    }

    /// <summary>
    /// Moves a table right, up to the column just before the nearest table that refers to it, so that its lines
    /// do not run under the tables between. The tables it refers to stay left of it.
    /// </summary>
    private static void PullTowardsReferrers(
        IReadOnlyList<string> keys, Dictionary<string, int> layer, Dictionary<string, HashSet<string>> sources)
    {
        foreach (string key in keys.OrderByDescending(k => layer[k]))
        {
            var referrers = sources[key].Where(s => layer[s] > layer[key]).ToList();
            if (referrers.Count > 0 && sources[key].All(s => layer[s] > layer[key]))
            {
                layer[key] = Math.Max(layer[key], referrers.Min(s => layer[s]) - 1);
            }
        }
    }

    /// <summary>
    /// A few sweeps that put each box at the average place of its neighbours in the column before or after it,
    /// which uncrosses most lines.
    /// </summary>
    private static void OrderByNeighbours(
        List<List<string>> columns, Dictionary<string, HashSet<string>> targets, Dictionary<string, HashSet<string>> sources)
    {
        for (int sweep = 0; sweep < 4; sweep++)
        {
            bool rightward = sweep % 2 == 0;
            var range = rightward ? Enumerable.Range(1, columns.Count - 1) : Enumerable.Range(0, columns.Count - 1).Reverse();
            foreach (int i in range)
            {
                var neighbour = columns[rightward ? i - 1 : i + 1];
                var place = neighbour.Select((k, n) => (k, n)).ToDictionary(x => x.k, x => (double)x.n);
                var current = columns[i];
                var keyed = current.Select((k, n) =>
                {
                    var near = (rightward ? targets[k] : sources[k]).Where(place.ContainsKey).Select(o => place[o]).ToList();
                    return (Key: k, Place: near.Count > 0 ? near.Average() : n);
                }).ToList();
                columns[i] = keyed.OrderBy(x => x.Place).Select(x => x.Key).ToList();
            }
        }
    }
}
