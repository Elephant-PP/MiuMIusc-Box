namespace MusicBox.App;

/// <summary>
/// Sets the orchestra as a poster: one flat column of colour for each track, edge to edge, with its instrument on top.
/// The instrument stands where its sound comes from, and its column reaches halfway to the neighbours.
/// Pure geometry in device independent pixels, with y down.
/// </summary>
internal static class StagePoster
{
    // The artwork stands on a board of 112 x 106 units.
    internal const double BoardWidth = 112, BoardHeight = 106;
    const double ToolBar = 74, Dock = 96;
    const int MostRanks = 4;

    /// <param name="X">Where the instrument stands. The column can reach further to one side than to the other.</param>
    /// <param name="Left">Left edge of the column.</param>
    /// <param name="Top">Upper end of the space that belongs to the track. Its notes appear here.</param>
    /// <param name="Rest">Upper edge of the column in silence.</param>
    /// <param name="Highest">Upper edge at full volume, which leaves room for the instrument.</param>
    /// <param name="Name">Where its name begins. All names of a rank hang from the same line.</param>
    /// <param name="Scale">Size of the instrument in dips per unit of its board.</param>
    /// <param name="Order">Counts the columns from the middle outwards.</param>
    /// <param name="Rank">Row of columns, 0 at the back.</param>
    /// <param name="Gap">The closest that two instruments of this rank come to each other.</param>
    /// <param name="Wide">How far a sound moves on the poster when it goes from the middle to one side.</param>
    internal readonly record struct Column(double X, double Left, double Width, double Top, double Rest, double Highest, double Name, double Bottom, double Scale, int Order, int Rank, double Gap, double Wide)
    {
        public double Middle => Left + Width / 2;
    }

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
    /// <param name="pan">Where the sound comes from, -1 for the left and 1 for the right.</param>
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
        int most = (count + ranks - 1) / ranks;
        // Columns of the same width would leave no choice where to stand, so the instruments give up a little of their size.
        if (most > 1) scale = Math.Min(scale, (w / most * .86 - 6) / (BoardWidth + 6));
        scale = Math.Clamp(scale, .08, 3.4);

        var (tiers, pans) = (tier.ToArray(), pan.ToArray());
        int lowest = tiers.Min();
        double band = Band(ranks, h), foot = ranks == 1 ? Dock : Math.Min(14, band * .06);
        letters = Letter(ranks, w / Math.Ceiling((double)count / ranks), band);

        double stretch = StageField.Width(pans), wide = w * .47 * stretch;
        var columns = new Column[count];
        double Snap(double x) => Math.Round(x * snap) / snap;
        // The narrowest column still holds the instrument.
        double narrowest = Math.Min(w / most, Math.Max((BoardWidth + 6) * scale + 6, w / most * .6));
        var orchestra = Ranks(tiers, pans, ranks, w, narrowest, wide);
        for (int r = 0; r < ranks; r++)
        {
            var rank = orchestra[r];
            int size = rank.Length;
            double gap = narrowest;
            var spots = new double[size];
            StageField.Spread(rank.Select(i => w / 2 + Math.Clamp(pans[i] * wide, -w / 2, w / 2)).ToArray(), gap, gap / 2, w - gap / 2, spots);
            // The notes of the first rank come from beyond the edge of the screen.
            double ceiling = ToolBar + band * r, top = r == 0 ? 0 : ceiling, bottom = r == ranks - 1 ? h : ceiling + band;
            double art = BoardHeight * scale, floor = r == ranks - 1 && ranks > 1 ? h - Dock * .86 : bottom - foot;
            for (int k = 0; k < size; k++)
            {
                int i = rank[k];
                double u = spots[k] / w * 2 - 1;
                // The hall climbs towards its walls, and towards the back of the orchestra.
                double lift = band * ((ranks == 1 ? .055 * (tiers[i] - lowest) : 0) + .03 * u * u);
                double rest = floor - letters.Height - (ranks == 1 ? 26 : 8) - lift;
                double highest = Math.Min(rest - 4, Math.Max(ceiling + art * 1.1 + band * .05, rest - band * .36));
                columns[i] = new Column(spots[k], 0, 0, top, rest, highest, Snap(floor - letters.Height), bottom, scale, (int)Math.Round(Math.Abs(k - (size - 1) / 2d) * 2), r, gap, wide);
            }
            Share(columns, rank, w, snap);
        }
        return columns;
    }

    /// <summary>Divides the width of the screen among a rank: every column reaches halfway to its neighbours.</summary>
    /// <param name="rank">From left to right.</param>
    /// <param name="snap">Device pixels per dip. Columns share their edges, so these have to lie between two pixels.</param>
    internal static void Share(Span<Column> columns, ReadOnlySpan<int> rank, double w, double snap)
    {
        double from = 0;
        for (int k = 0; k < rank.Length; k++)
        {
            ref var column = ref columns[rank[k]];
            double to = Math.Round((k == rank.Length - 1 ? w : (column.X + columns[rank[k + 1]].X) / 2) * snap) / snap;
            column = column with { Left = from, Width = to - from };
            from = to;
        }
    }

    /// <summary>
    /// Everyone's rank. The instrument decides, but where one rank is crowded on a side, somebody changes places with another rank.
    /// </summary>
    static int[][] Ranks(int[] tiers, double[] pans, int ranks, double w, double gap, double wide)
    {
        int count = tiers.Length;
        // The back of the orchestra comes first.
        int[] everyone = [.. Enumerable.Range(0, count).OrderByDescending(i => tiers[i]).ThenBy(i => pans[i])], home = new int[count];
        var result = new int[ranks][];
        for (int r = 0, first = 0; r < ranks; r++)
        {
            int size = (count - first + ranks - r - 1) / (ranks - r);
            result[r] = [.. everyone.AsSpan(first, size).ToArray().OrderBy(i => pans[i])];
            foreach (int i in result[r]) home[i] = r;
            first += size;
        }
        if (ranks == 1 || count > 80) return result;

        double[] wanted = new double[count], spots = new double[count];
        // How far a rank has to stand away from its sounds, and from its place in the orchestra.
        double Cost(int[] rank, int r)
        {
            double sum = 0;
            for (int k = 0; k < rank.Length; k++) wanted[k] = w / 2 + Math.Clamp(pans[rank[k]] * wide, -w / 2, w / 2);
            StageField.Spread(wanted.AsSpan(0, rank.Length), gap, gap / 2, w - gap / 2, spots);
            for (int k = 0; k < rank.Length; k++)
            {
                double off = (spots[k] - wanted[k]) / w, away = home[rank[k]] - r;
                sum += off * off + .004 * away * away;
            }
            return sum;
        }
        var costs = result.Select(Cost).ToArray();
        for (int pass = 0; pass < 6; pass++)
        {
            bool better = false;
            for (int a = 0; a < ranks; a++)
                for (int b = a + 1; b < ranks; b++)
                    for (int i = 0; i < result[a].Length; i++)
                        for (int j = 0; j < result[b].Length; j++)
                        {
                            int[] first = [.. result[a]], second = [.. result[b]];
                            (first[i], second[j]) = (second[j], first[i]);
                            Array.Sort(Array.ConvertAll(first, n => pans[n]), first);
                            Array.Sort(Array.ConvertAll(second, n => pans[n]), second);
                            double one = Cost(first, a), two = Cost(second, b);
                            if (one + two > costs[a] + costs[b] - 1e-6) continue;
                            (result[a], result[b], costs[a], costs[b], better) = (first, second, one, two, true);
                        }
            if (!better) break;
        }
        return result;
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
