namespace MusicBox.App;

/// <summary>
/// Turns the place of a sound between the loudspeakers into a place on the stage. Pure geometry.
/// The middle stays the middle and left stays left. Songs that keep close to the middle are drawn a little wider.
/// </summary>
internal static class StageField
{
    /// <summary>How far a sound at the outermost place stands from the middle, as a share of the room on that side.</summary>
    internal static double Width(ReadOnlySpan<double> sides)
    {
        double widest = 0;
        foreach (double side in sides) widest = Math.Max(widest, Math.Abs(side));
        return widest < 1e-3 ? 1 : Math.Clamp(1 / widest, 1, 1.9);
    }

    /// <summary>
    /// Puts everyone as close as possible to where they want to be, at least <paramref name="gap"/> apart.
    /// The order stays. Where there is not enough room, everyone moves closer together.
    /// </summary>
    internal static void Spread(ReadOnlySpan<double> wanted, double gap, double low, double high, Span<double> places)
    {
        int count = wanted.Length;
        if (count == 0) return;
        if (count > 1) gap = Math.Min(gap, (high - low) / (count - 1));
        // Without the gaps this is a rising line through the wishes. Neighbours that would cross share their mean.
        Span<double> mean = count <= 256 ? stackalloc double[count] : new double[count];
        Span<int> size = count <= 256 ? stackalloc int[count] : new int[count];
        int groups = 0;
        for (int i = 0; i < count; i++)
        {
            (mean[groups], size[groups]) = (wanted[i] - i * gap, 1);
            for (groups++; groups > 1 && mean[groups - 2] > mean[groups - 1]; groups--)
            {
                int both = size[groups - 2] + size[groups - 1];
                mean[groups - 2] = (mean[groups - 2] * size[groups - 2] + mean[groups - 1] * size[groups - 1]) / both;
                size[groups - 2] = both;
            }
        }
        double most = Math.Max(low, high - (count - 1) * gap);
        for (int g = 0, i = 0; g < groups; g++)
            for (int k = 0; k < size[g]; k++, i++) places[i] = Math.Clamp(mean[g], low, most) + i * gap;
    }

    /// <summary>
    /// Those whose sound has moved follow it, and the others in their row make room. The order stays.
    /// </summary>
    /// <param name="row">Who stands in the row, from left to right.</param>
    /// <param name="rest">Where everyone stands while nothing moves, and <paramref name="aside"/> how far the sounds are from there.</param>
    /// <returns>False if everyone is where they rest.</returns>
    internal static bool Follow(ReadOnlySpan<int> row, ReadOnlySpan<double> rest, ReadOnlySpan<double> aside, double gap, double low, double high, Span<double> places)
    {
        bool moving = false;
        foreach (int i in row)
        {
            places[i] = rest[i];
            moving |= Math.Abs(aside[i]) > 1e-4 * (high - low);
        }
        if (!moving) return false;
        Span<double> wanted = row.Length <= 256 ? stackalloc double[row.Length] : new double[row.Length];
        for (int k = 0; k < row.Length; k++) wanted[k] = Math.Clamp(rest[row[k]] + aside[row[k]], low, high);
        Spread(wanted, gap, low, high, wanted);
        for (int k = 0; k < row.Length; k++) places[row[k]] = wanted[k];
        return true;
    }

    /// <summary>Gives every row its own column at the least total cost. There are at least as many columns as rows.</summary>
    internal static int[] Assign(double[,] cost)
    {
        int rows = cost.GetLength(0), columns = cost.GetLength(1);
        // The Hungarian method. Row and column 0 are helpers.
        double[] u = new double[rows + 1], v = new double[columns + 1];
        int[] owner = new int[columns + 1], way = new int[columns + 1];
        for (int row = 1; row <= rows; row++)
        {
            owner[0] = row;
            int at = 0;
            var least = new double[columns + 1];
            Array.Fill(least, double.MaxValue);
            var used = new bool[columns + 1];
            do
            {
                used[at] = true;
                int from = owner[at], next = 0;
                double delta = double.MaxValue;
                for (int c = 1; c <= columns; c++)
                {
                    if (used[c]) continue;
                    double here = cost[from - 1, c - 1] - u[from] - v[c];
                    if (here < least[c]) (least[c], way[c]) = (here, at);
                    if (least[c] < delta) (delta, next) = (least[c], c);
                }
                for (int c = 0; c <= columns; c++)
                    if (used[c]) { u[owner[c]] += delta; v[c] -= delta; }
                    else least[c] -= delta;
                at = next;
            } while (owner[at] != 0);
            for (; at != 0; at = way[at]) owner[at] = owner[way[at]];
        }
        var result = new int[rows];
        for (int c = 1; c <= columns; c++) if (owner[c] > 0) result[owner[c] - 1] = c - 1;
        return result;
    }
}
