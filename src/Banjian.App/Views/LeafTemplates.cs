using System;
using System.Collections.Generic;

namespace Banjian.Views;

internal sealed record LeafTemplate(string Id, int[] RowSizes, double PreferredFirstRow = 0);

internal static class LeafTemplates
{
    private const double TwoColMinWidth = 680;
    private const double ThreeColMinWidth = 1080;

    internal static IEnumerable<LeafTemplate> Get(int count, double width, int longestIndex)
    {
        if (count <= 0) yield break;
        if (count == 1) { yield return new("single", new[] { 1 }); yield break; }

        int maxCols = width >= ThreeColMinWidth ? 3 : width >= TwoColMinWidth ? 2 : 1;
        if (maxCols == 1) { yield return new("stack", Pack(count, 1)); yield break; }

        var list = new List<LeafTemplate>(3);
        int primaryCols = Math.Min(maxCols, count);
        AddUnique(list, $"grid-{primaryCols}c", Pack(count, primaryCols));

        if (primaryCols == 3)
            AddUnique(list, "grid-2c", Pack(count, 2));

        if (longestIndex == 0)
        {
            int[] rest = Pack(count - 1, Math.Min(maxCols, count - 1));
            int[] lead = new int[rest.Length + 1];
            lead[0] = 1;
            Array.Copy(rest, 0, lead, 1, rest.Length);
            double pref = Math.Min(0.55, 1.0 / lead.Length + 0.10);
            AddUnique(list, "lead-full", lead, pref);
        }
        else if (count <= 3 || width < 840)
        {
            AddUnique(list, "stack", Pack(count, 1));
        }

        foreach (var item in list)
            yield return item;
    }

    internal static LeafTemplate WidenMiddleRow(int count, int columns, int index) =>
        new($"wide-middle-{index}", [..Pack(index, columns), 1, ..Pack(count - index - 1, columns)]);

    private static int[] Pack(int total, int cols)
    {
        int rows = (total + cols - 1) / cols;
        int baseSize = total / rows;
        int extra = total % rows;
        int[] sizes = new int[rows];
        for (int i = 0; i < rows; i++)
            sizes[i] = i < extra ? baseSize + 1 : baseSize;
        return sizes;
    }

    private static void AddUnique(List<LeafTemplate> list, string id, int[] rows, double pref = 0)
    {
        if (list.Count >= 3) return;
        foreach (var existing in list)
            if (existing.RowSizes.AsSpan().SequenceEqual(rows))
                return;
        list.Add(new LeafTemplate(id, rows, pref));
    }
}
