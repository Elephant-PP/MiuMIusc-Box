namespace MusicBox.App;

/// <summary>
/// Sets the orchestra as a poster: one flat column of colour for each track, edge to edge, with its instrument on top.
/// Pure geometry in device independent pixels, with y down.
/// </summary>
internal static class StagePoster
{
    // The artwork stands on a board of 112 x 106 units.
    internal const double BoardWidth = 112, BoardHeight = 106;
    const double ToolBar = 74, Dock = 96;
    const int MostRanks = 4;

    /// <param name="X">Middle of the column.</param>
    /// <param name="Top">Upper end of the space that belongs to the track. Its notes appear here.</param>
    /// <param name="Rest">Upper edge of the column in silence.</param>
    /// <param name="Highest">Upper edge at full volume, which leaves room for the instrument.</param>
    /// <param name="Name">Where its name begins. All names of a rank hang from the same line.</param>
    /// <param name="Scale">Size of the instrument in dips per unit of its board.</param>
    /// <param name="Order">Counts the columns from the middle outwards.</param>
    internal readonly record struct Column(double X, double Width, double Top, double Rest, double Highest, double Name, double Bottom, double Scale, int Order);

    /// <summary>Size of the type, and of the space that a name may take up.</summary>
    internal readonly record struct Lettering(double Size, double Width, double Height);

    static double Fit(int count, int ranks, double w, double h)
    {
        int most = (count + ranks - 1) / ranks;
        double column = w / most, band = Band(ranks, h);
        // A few musicians may take up more room than an orchestra. In a low window the names and the bar leave less.
        double tall = ranks > 1 ? band * .38 : Math.Min(band * (count < 4 ? .38 : .30), band * .64 - Dock - 34);
        return Math.Min((column - 6) / (BoardWidth + 6), tall / BoardHeight);
    }

    // The last rank also stands on the floor below the control bar.
    static double Band(int ranks, double h) => (h - ToolBar - (ranks == 1 ? 0 : Dock * .7)) / ranks;

    /// <param name="tier">0 for the front of the orchestra, 2 for the back. The back stands higher.</param>
    /// <param name="pan">Seat from left to right.</param>
    /// <param name="snap">Device pixels per dip. Columns share their edges, so these have to lie between two pixels.</param>
    internal static Column[] Arrange(ReadOnlySpan<int> tier, ReadOnlySpan<double> pan, double w, double h, double snap, out Lettering letters)
    {
        int count = tier.Length;
        letters = default;
        if (count == 0) return [];
        int ranks = 1;
        double scale = Fit(count, 1, w, h);
        for (int more = 2; more <= Math.Min(MostRanks, count); more++)
            if (Fit(count, more, w, h) is var larger && larger > scale * 1.5) (ranks, scale) = (more, larger);
        scale = Math.Clamp(scale, .08, 3.4);

        var (tiers, pans) = (tier.ToArray(), pan.ToArray());
        // With more than one rank the back of the orchestra comes first.
        var everyone = Enumerable.Range(0, count).ToArray();
        if (ranks > 1) everyone = [.. everyone.OrderByDescending(i => tiers[i]).ThenBy(i => pans[i])];
        int lowest = tiers.Min();
        double band = Band(ranks, h), foot = ranks == 1 ? Dock : Math.Min(14, band * .06);
        letters = Letter(ranks, w / Math.Ceiling((double)count / ranks), band);

        var columns = new Column[count];
        double Snap(double x) => Math.Round(x * snap) / snap;
        for (int r = 0, first = 0; r < ranks; r++)
        {
            int size = (count - first + ranks - r - 1) / (ranks - r);
            var rank = everyone.AsSpan(first, size).ToArray().OrderBy(i => pans[i]).ToArray();
            first += size;
            double width = w / size;
            // The notes of the first rank come from beyond the edge of the screen.
            double ceiling = ToolBar + band * r, top = r == 0 ? 0 : ceiling, bottom = r == ranks - 1 ? h : ceiling + band;
            double art = BoardHeight * scale, floor = r == ranks - 1 && ranks > 1 ? h - Dock * .86 : bottom - foot;
            for (int k = 0; k < size; k++)
            {
                int i = rank[k];
                double from = Snap(width * k), to = Snap(width * (k + 1)), u = size == 1 ? 0 : 2d * k / (size - 1) - 1;
                // The hall climbs towards its walls, and towards the back of the orchestra.
                double lift = band * ((ranks == 1 ? .055 * (tiers[i] - lowest) : 0) + .03 * u * u);
                double rest = floor - letters.Height - (ranks == 1 ? 26 : 8) - lift;
                double highest = Math.Min(rest - 4, Math.Max(ceiling + art * 1.1 + band * .05, rest - band * .36));
                columns[i] = new Column((from + to) / 2, to - from, top, rest, highest, Snap(floor - letters.Height), bottom, scale, (int)Math.Round(Math.Abs(k - (size - 1) / 2d) * 2));
            }
        }
        return columns;
    }

    static Lettering Letter(int ranks, double column, double band)
    {
        double size = Math.Clamp(Math.Min(column * .215, band * (ranks == 1 ? .043 : .05)), 10, 42);
        return new Lettering(size, Math.Ceiling(size * 1.5), Math.Round(band * (ranks == 1 ? .22 : .24)));
    }

    /// <summary>One column in motion. It swells with the volume and jumps with every attack.</summary>
    internal struct Riser
    {
        /// <summary>0 in silence, 1 at full volume.</summary>
        public double Level;
        /// <summary>The same, but unhurried. Falling notes steer by it, so they do not jump along.</summary>
        public double Calm;
        /// <summary>Distance above that level, in dips.</summary>
        public double Kick;
        double speed;

        public void Strike(double push) => speed = Math.Max(speed, 0) + push;

        public void Advance(double level, double elapsed)
        {
            Level += (level - Level) * (1 - Math.Exp(-elapsed * (level > Level ? 15 : 1.7)));
            Calm += (Level - Calm) * (1 - Math.Exp(-elapsed * 6));
            for (double left = Math.Min(elapsed, .1); left > 0; left -= .004)
            {
                double step = Math.Min(left, .004);
                speed -= (420 * Kick + 21 * speed) * step;
                Kick += speed * step;
            }
        }

        public void Rest() => this = default;
    }
}
