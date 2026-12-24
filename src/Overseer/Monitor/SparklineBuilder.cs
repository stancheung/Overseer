namespace Overseer.Monitor;

internal static class SparklineBuilder
{
    public const int SparkLimit = 80;
    public const int LiveTailPoints = 30;

    public static Sparkline BuildPct(IReadOnlyList<HistoryPoint> series, Func<HistoryPoint, double?> value) =>
        Layout(ToPoints(series, value), fixedScale: true, min: 0, max: 100, floor: false);

    public static Sparkline BuildTemp(IReadOnlyList<HistoryPoint> series, Func<HistoryPoint, double?> value) =>
        Layout(ToPoints(series, value), fixedScale: true, min: 0, max: 130, floor: false);

    public static Sparkline BuildRate(IReadOnlyList<HistoryPoint> series, Func<HistoryPoint, double?> value) =>
        Layout(ToPoints(series, value), fixedScale: false, min: 0, max: 0, floor: true);

    public static Sparkline BuildCommit(IReadOnlyList<HistoryPoint> series) =>
        Layout(series.Select(p => new SparkPoint { T = p.T, V = p.CommitPct }).ToList(), true, 0, 100, false);

    private static List<SparkPoint> ToPoints(IReadOnlyList<HistoryPoint> series, Func<HistoryPoint, double?> value)
    {
        var pts = new List<SparkPoint>();
        foreach (var p in series)
        {
            if (value(p) is { } v)
            {
                pts.Add(new SparkPoint { T = p.T, V = v });
            }
        }

        return pts;
    }

    private static Sparkline Layout(List<SparkPoint> pts, bool fixedScale, double min, double max, bool floor)
    {
        var spark = new Sparkline { N = pts.Count, Points = pts };
        if (pts.Count == 0)
        {
            return spark;
        }

        spark.Last = pts[^1].V;
        spark.Min = pts[0].V;
        spark.Max = pts[0].V;
        var sum = 0.0;
        foreach (var p in pts)
        {
            sum += p.V;
            if (p.V < spark.Min)
            {
                spark.Min = p.V;
            }

            if (p.V > spark.Max)
            {
                spark.Max = p.V;
            }
        }

        spark.Avg = sum / pts.Count;
        if (pts.Count < 2)
        {
            return spark;
        }

        const double w = 260;
        const double h = 44;
        const double inset = 2;
        var inner = h - inset * 2;
        var lo = spark.Min;
        var hi = spark.Max;
        if (fixedScale && max > min)
        {
            lo = min;
            hi = max;
        }
        else if (floor && lo > 0)
        {
            lo = 0;
        }

        var span = hi - lo;
        double YOf(double v)
        {
            if (span == 0)
            {
                if (fixedScale && max > min)
                {
                    return inset + inner * (1 - Clamp01((v - lo) / (max - min)));
                }

                return floor ? h - inset : inset + inner / 2;
            }

            return inset + inner * (1 - Clamp01((v - lo) / span));
        }

        var holes = Holes(pts);
        spark.Holes = holes;
        var xs = Xs(pts, w, inset, holes);
        for (var i = 0; i < pts.Count; i++)
        {
            pts[i].X = xs[i];
            pts[i].Y = YOf(pts[i].V);
            spark.Gap = spark.Gap || holes[i];
        }

        return spark;
    }

    private static List<bool> Holes(List<SparkPoint> pts)
    {
        var hole = Enumerable.Repeat(false, pts.Count).ToList();
        if (pts.Count < 3)
        {
            return hole;
        }

        var t0 = pts[0].T;
        var t1 = pts[^1].T;
        if (t0 == default || t1 <= t0)
        {
            return hole;
        }

        var span = t1 - t0;
        for (var i = 1; i < pts.Count; i++)
        {
            if (pts[i].T == default || pts[i - 1].T == default)
            {
                continue;
            }

            var d = pts[i].T - pts[i - 1].T;
            if (d > TimeSpan.FromHours(1) && d * 2 >= span)
            {
                hole[i] = true;
            }
        }

        return hole;
    }

    private static double[] Xs(List<SparkPoint> pts, double w, double inset, List<bool> holes)
    {
        var n = pts.Count;
        var xs = new double[n];
        var t0 = pts[0].T;
        var t1 = pts[^1].T;
        var byTime = t0 != default && t1 > t0;
        var nHoles = holes.Count(h => h);
        if (!byTime || nHoles == 0)
        {
            var dur = t1 - t0;
            for (var i = 0; i < n; i++)
            {
                var frac = n == 1 ? 0 : (double)i / (n - 1);
                if (byTime && dur > TimeSpan.Zero)
                {
                    frac = Clamp01((pts[i].T - t0) / dur);
                }

                xs[i] = inset + (w - inset * 2) * frac;
            }

            return xs;
        }

        const double breakPx = 8;
        var usable = (w - inset * 2) - nHoles * breakPx;
        if (usable < 1)
        {
            usable = 1;
        }

        var drawn = TimeSpan.Zero;
        for (var i = 1; i < n; i++)
        {
            if (holes[i])
            {
                continue;
            }

            var d = pts[i].T - pts[i - 1].T;
            if (d > TimeSpan.Zero)
            {
                drawn += d;
            }
        }

        xs[0] = inset;
        var x = inset;
        for (var i = 1; i < n; i++)
        {
            if (holes[i])
            {
                x += breakPx;
            }
            else if (drawn > TimeSpan.Zero)
            {
                var d = pts[i].T - pts[i - 1].T;
                if (d < TimeSpan.Zero)
                {
                    d = TimeSpan.Zero;
                }

                x += usable * (d / drawn);
            }
            else
            {
                x += usable / (n - 1);
            }

            xs[i] = x;
        }

        return xs;
    }

    private static double Clamp01(double v) => v < 0 ? 0 : v > 1 ? 1 : v;
}
