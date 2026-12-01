using System;
using System.Collections.Generic;
using System.Numerics;

namespace Banjian.Views;

internal readonly record struct OnePageMeasure(double Full, double Preview);

internal static class OnePagePacking
{
    internal static bool[]? Choose(IReadOnlyList<OnePageMeasure[]> rows, double height)
    {
        if (double.IsNaN(height) || height < 0) return null;

        int total = 0;
        for (int r = 0; r < rows.Count; r++)
        {
            if (rows[r].Length > 3)
                throw new ArgumentOutOfRangeException(nameof(rows), "Each row allows at most 3 subjects.");
            total += rows[r].Length;
        }

        var dp = new[] { 0.0 };
        var choices = new byte[rows.Count][];
        int seen = 0;

        for (int r = 0; r < rows.Count; r++)
        {
            var row = rows[r];
            int cols = row.Length;
            var next = new double[seen + cols + 1];
            Array.Fill(next, double.PositiveInfinity);
            var rowChoice = new byte[next.Length];

            for (int mask = 0; mask < (1 << cols); mask++)
            {
                double rowHeight = 0.0;
                for (int c = 0; c < cols; c++)
                {
                    double slot = (mask & (1 << c)) != 0 ? row[c].Preview : row[c].Full;
                    if (!double.IsFinite(slot) || slot < 0) { rowHeight = double.PositiveInfinity; break; }
                    if (slot > rowHeight) rowHeight = slot;
                }
                if (!double.IsFinite(rowHeight)) continue;

                int added = BitOperations.PopCount((uint)mask);
                for (int prev = 0; prev <= seen; prev++)
                {
                    double candidate = dp[prev] + rowHeight;
                    if (double.IsFinite(dp[prev]) && candidate <= height && candidate < next[prev + added])
                    {
                        next[prev + added] = candidate;
                        rowChoice[prev + added] = (byte)mask;
                    }
                }
            }

            dp = next;
            choices[r] = rowChoice;
            seen += cols;
        }

        int best = Array.FindIndex(dp, double.IsFinite);
        if (best < 0) return null;

        var result = new bool[total];
        for (int r = rows.Count - 1, offset = total, cur = best; r >= 0; r--)
        {
            int cols = rows[r].Length;
            offset -= cols;
            byte mask = choices[r][cur];
            for (int c = 0; c < cols; c++)
                result[offset + c] = (mask & (1 << c)) != 0;
            cur -= BitOperations.PopCount(mask);
        }

        return result;
    }
}
