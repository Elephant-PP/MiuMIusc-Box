using System.Numerics;

namespace MusicBox.App;

/// <summary>
/// Finds everyone a place above the water. Tier 0 of the orchestra stands in front and 2 at the back.
/// Pure geometry: positions on screen run from -1 to 1 with y up, and depth is the distance from the eye.
/// </summary>
internal static class StagePlaces
{
    internal const float Horizon = -.17f, Focal = 3.5f, EyeHeight = 1.25f;
    // How much of the width of the screen may be used, to either side.
    const float Reach = .92f;
    // A cube seen over its edge is this much wider than its side. A doll leaves some of its picture empty.
    const float CubeWidth = 1.36f, DollWidth = .86f;

    /// <param name="At">Centre of a block, or the point below the feet of a doll.</param>
    /// <param name="Order">Counts from the back row to the front, and from the middle of a row outwards.</param>
    internal readonly record struct Stand(Vector3 At, float Size, int Row, int Order, bool Afloat);

    readonly record struct Line(float Depth, float Height, float Size);

    static readonly Line[][] BlockRows =
    [
        [new(9.4f, -.21f, 1.4f)],
        [new(12.8f, .10f, 1.06f), new(8.8f, -.42f, 1.02f)],
        [new(15.8f, .30f, 1.02f), new(12.2f, -.03f, 1), new(8.9f, -.46f, .98f)]
    ];

    // The first row of dolls stands on the water, whatever its size, so its height does not count.
    static readonly Line[][] DollRows =
    [
        [new(8.4f, 0, 2.3f)],
        [new(13f, .14f, 1.72f), new(8.8f, 0, 1.66f)],
        [new(16f, .35f, 1.6f), new(12.2f, .02f, 1.55f), new(8.8f, 0, 1.5f)]
    ];

    /// <param name="aspect">Width of the picture divided by its height.</param>
    internal static Stand[] Arrange(ReadOnlySpan<int> tier, ReadOnlySpan<double> pan, bool dolls, float aspect)
    {
        int count = tier.Length;
        if (count == 0) return [];
        var (tiers, pans) = (tier.ToArray(), pan.ToArray());
        var (sizes, half) = Rows(count);
        var lines = (dolls ? DollRows : BlockRows)[sizes.Length - 1];
        float across = Focal / aspect, wide = dolls ? DollWidth : CubeWidth;

        // One step of the grid on screen, as wide as the narrowest row allows.
        float step = float.MaxValue;
        for (int r = 0; r < sizes.Length; r++)
        {
            float body = lines[r].Size * wide * across / lines[r].Depth * .5f, last = Spots(sizes[r], half ^ r % 2 == 1)[^1];
            step = Math.Min(step, body * (sizes.Length == 1 ? 2.7f : 3.9f));
            if (last == 0) continue;
            // Where the full size does not fit, everyone gets smaller along with the step.
            float full = (Reach - body) / last;
            step = Math.Min(step, body <= .47f * full ? full : Reach / (last + .47f));
        }

        var everyone = Enumerable.Range(0, count).OrderByDescending(i => tiers[i]).ThenByDescending(i => Math.Abs(pans[i])).ToArray();
        var stands = new Stand[count];
        for (int r = 0, seated = 0, order = 0; r < sizes.Length; seated += sizes[r], r++)
        {
            var row = everyone.AsSpan(seated, sizes[r]).ToArray().OrderBy(i => pans[i]).ToArray();
            var spots = Spots(sizes[r], half ^ r % 2 == 1);
            float size = Math.Min(lines[r].Size, .88f * step * lines[r].Depth / (wide * across));
            bool afloat = !dolls || r < sizes.Length - 1;
            foreach (int j in Enumerable.Range(0, row.Length).OrderBy(j => Math.Abs(spots[j])))
            {
                // Rows bend away from the eye towards both ends.
                float x = spots[j] * step, bow = x * x;
                float depth = lines[r].Depth + bow * 1.1f, height = lines[r].Height + bow * .035f;
                float y = EyeHeight + (height - Horizon) * depth / Focal;
                if (dolls) y = afloat ? y - size * .5f : 0;
                // Nobody dips into the water, however small the window.
                else y = Math.Max(y, size * .58f);
                stands[row[j]] = new Stand(new Vector3(x * depth / across, y, depth), size, r, order++, afloat);
            }
        }
        return stands;
    }

    // Every other row is shifted by half a step, so each looks through the gaps of the one in front.
    // An even number of performers on whole steps leaves the middle open for the moon.
    static float[] Spots(int count, bool half)
    {
        bool open = !half && count % 2 == 0 && count > 0;
        return Enumerable.Range(0, count).Select(i => i - (count - 1) * .5f).Select(x => open ? x + .5f * Math.Sign(x) : x).ToArray();
    }

    /// <summary>How many stand in each row from the back, and whether the back row is the one shifted by half a step.</summary>
    internal static (int[] Rows, bool Half) Rows(int count)
    {
        if (count <= 4) return ([count], count % 2 == 0);
        int rows = count <= 11 ? 2 : 3;
        double[] share = rows == 2 ? [.58, .42] : [.41, .34, .25];
        (int[] Rows, bool Half) best = ([], false);
        double least = double.MaxValue;
        for (int back = count; back > 0; back--)
            for (int middle = Math.Min(back, count - back); middle > 0; middle--)
            {
                int front = count - back - middle;
                if (front > middle || front > 0 != (rows == 3)) continue;
                int[] sizes = rows == 3 ? [back, middle, front] : [back, middle];
                for (int half = 0; half < 2; half++)
                {
                    // Shifted by half a step, an odd number cannot be symmetrical.
                    if (sizes.Where((size, r) => (half + r) % 2 == 1 && size % 2 == 1).Any()) continue;
                    double cost = sizes.Select((size, r) => Math.Pow(size - share[r] * count, 2)).Sum() + (half == 1 ? 0 : .3);
                    if (cost < least) (least, best) = (cost, (sizes, half == 1));
                }
            }
        return best;
    }
}
