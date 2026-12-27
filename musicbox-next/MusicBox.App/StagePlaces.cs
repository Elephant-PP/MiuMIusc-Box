using System.Numerics;

namespace MusicBox.App;

/// <summary>
/// Finds everyone a place above the water: left or right where the sound comes from, in front or at the back by instrument.
/// Tier 0 of the orchestra stands in front and 2 at the back.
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
    /// <param name="X">Place on screen, -1 at the left edge and 1 at the right.</param>
    /// <param name="Half">Half the width on screen.</param>
    /// <param name="Wide">How far a sound moves on screen when it goes from the middle to one side.</param>
    internal readonly record struct Stand(double X, float Half, float Size, int Row, int Order, bool Afloat, bool Doll, Line Line, float Across, double Wide)
    {
        public Vector3 At => Place(X);

        /// <summary>The place in the world for a place in the row.</summary>
        public Vector3 Place(double x)
        {
            // Rows bend away from the eye towards both ends.
            float bow = (float)(x * x), depth = Line.Depth + bow * 1.1f, height = Line.Height + bow * .035f;
            float y = EyeHeight + (height - Horizon) * depth / Focal;
            if (Doll) y = Afloat ? y - Size * .5f : 0;
            // Nobody dips into the water, however small the window.
            else y = Math.Max(y, Size * .58f);
            return new Vector3((float)x * depth / Across, y, depth);
        }
    }

    /// <summary>The closest that two in the same row come to each other while they move.</summary>
    internal static double Gap(in Stand stand) => stand.Half * 2.2;
    internal static double Edge(in Stand stand) => Reach - stand.Half;

    internal readonly record struct Line(float Depth, float Height, float Size);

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
        // Few enough for one row stand where they like. In several rows everyone keeps to a grid at first.
        var (sizes, half) = Rows(count);
        int rows = sizes.Length;
        var lines = (dolls ? DollRows : BlockRows)[rows - 1];
        float across = Focal / aspect, wide = dolls ? DollWidth : CubeWidth;

        // One step of the grid on screen, as wide as the narrowest row allows.
        float step = float.MaxValue;
        for (int r = 0; r < rows; r++)
        {
            float broad = lines[r].Size * wide * across / lines[r].Depth * .5f, last = Spots(sizes[r], half ^ r % 2 == 1)[^1];
            step = Math.Min(step, broad * (rows == 1 ? 2.7f : 3.5f));
            if (last == 0) continue;
            // Where the full size does not fit, everyone gets smaller along with the step.
            float full = (Reach - broad) / last;
            step = Math.Min(step, broad <= .47f * full ? full : Reach / (last + .47f));
        }

        // Half the width of a performer on screen, and the size in the world.
        var body = new float[rows];
        var size = new float[rows];
        for (int r = 0; r < rows; r++)
        {
            size[r] = Math.Min(lines[r].Size, .88f * step * lines[r].Depth / (wide * across));
            body[r] = size[r] * wide * across / lines[r].Depth * .5f;
        }

        // The instrument decides the row, as far as the sound allows it.
        var rowOf = new int[count];
        var deepest = Enumerable.Range(0, count).OrderByDescending(i => tiers[i]).ThenByDescending(i => Math.Abs(pans[i])).ToArray();
        for (int r = 0, k = 0; r < rows; r++)
            for (int j = 0; j < sizes[r]; j++) rowOf[deepest[k++]] = r;

        var spots = new List<(int Row, float X)>();
        for (int r = 0; r < rows; r++)
        {
            bool shifted = half ^ r % 2 == 1;
            for (float k = shifted ? .5f : 0; k == 0 || k * step + body[r] <= Reach + 1e-4f; k++)
            {
                spots.Add((r, k * step));
                if (k > 0) spots.Add((r, -k * step));
            }
        }
        double width = StageField.Width(pans);
        var wanted = Array.ConvertAll(pans, p => (float)(Math.Clamp(p * width, -1, 1) * (Reach - body.Max())));
        var cost = new double[count, spots.Count];
        for (int i = 0; i < count; i++)
            for (int s = 0; s < spots.Count; s++)
            {
                double aside = spots[s].X - wanted[i], away = spots[s].Row - rowOf[i];
                cost[i, s] = aside * aside + .11 * away * away;
            }
        var spotOf = StageField.Assign(cost);
        var x = Array.ConvertAll(spotOf, s => spots[s].X);
        Array.ConvertAll(spotOf, s => spots[s].Row).CopyTo(rowOf, 0);

        // How far apart two performers have to stay. Rows further apart look over each other's heads.
        float Apart(int i, int j) => rowOf[i] == rowOf[j] ? Math.Max(body[rowOf[i]] * 2.2f, step * .8f) : Math.Abs(rowOf[i] - rowOf[j]) == 1 ? step * .47f : 0;
        // From the grid everyone moves on, as close as possible to the sound.
        for (int sweep = 0; sweep < 24; sweep++)
            for (int k = 0; k < count; k++)
            {
                int i = sweep % 2 == 0 ? k : count - 1 - k;
                float right = Reach - body[rowOf[i]], left = -right;
                for (int j = 0; j < count; j++)
                {
                    if (j == i || Apart(i, j) is var apart && apart == 0) continue;
                    if (x[j] < x[i]) left = Math.Max(left, x[j] + apart); else right = Math.Min(right, x[j] - apart);
                }
                x[i] = Math.Clamp(wanted[i], Math.Min(left, x[i]), Math.Max(right, x[i]));
            }

        var stands = new Stand[count];
        int order = 0;
        for (int r = 0; r < rows; r++)
            foreach (int i in Enumerable.Range(0, count).Where(i => rowOf[i] == r).OrderBy(i => Math.Abs(x[i])))
                stands[i] = new Stand(x[i], body[r], size[r], r, order++, !dolls || r < rows - 1, dolls, lines[r], across, width * (Reach - body[r]));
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
