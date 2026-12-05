namespace SoD2MapViewer;

public readonly record struct BackgroundAnchor(double X, double Y, double Weight);

public sealed record BackgroundFitInput(
    string RegionKey,
    string AssetName,
    double WidgetMinX, double WidgetMaxX, double WidgetMinY, double WidgetMaxY,
    IReadOnlyList<(float X, float Y)> BuildingVertices,
    IReadOnlyList<(double X, double Y)> Sites,
    double? ExistingSx = null, double? ExistingSy = null,
    double? ExistingOx = null, double? ExistingOy = null,
    IReadOnlyList<BackgroundAnchor>? ExtraAnchors = null);

public sealed record BackgroundFitModeScore(int Mode, string Label, double MeanDistancePx);

public sealed record BackgroundFitResult(
    int OrientationMode, string OrientationLabel,
    double Sx, double Sy, double Ox, double Oy,
    double MeanDistancePx, IReadOnlyList<BackgroundFitModeScore> ModeScores);

/// <summary>
/// WinForms-free planner for fitting the background widget-space building mask to world-space TGC site positions.
/// Searches orientation, scale and offset and returns the best calibration candidate without applying it.
/// </summary>
public static class BackgroundFitPlanner
{
    public const int DefaultMaskWidth = 1200;
    public const double MinScale = 0.5;
    public const double MaxScale = 3.0;
    public const double CoarseScaleRadius = 0.30;
    public const int CoarseScaleSteps = 7;
    public const int CoarseOffsetSteps = 31;
    public const double CoarseOffsetRadiusFraction = 0.15;
    public const int RefineIterations = 3;
    public const double RefineScaleRadius = 0.05;
    public const int RefineScaleSteps = 7;
    public const double RefineOffsetRadiusFraction = 0.05;
    public const int RefineOffsetSteps = 21;
    public const double SiteWeight = 1.0;
    public const double DefaultActorAnchorWeight = 0.3;

    private static readonly string[] ModeLabels = { "identity", "flipX", "flipY", "flipXY(180)" };

    public static BackgroundFitResult Fit(
        BackgroundFitInput input,
        int maskWidth = DefaultMaskWidth,
        CancellationToken ct = default)
    {
        if (input == null) throw new ArgumentNullException(nameof(input));
        ct.ThrowIfCancellationRequested();

        var noResult = new BackgroundFitResult(-1, "none", 1.0, 1.0, 0.0, 0.0, double.PositiveInfinity, Array.Empty<BackgroundFitModeScore>());
        var anchors = BuildAnchors(input);
        if (anchors.Count == 0 || input.BuildingVertices == null || input.BuildingVertices.Count == 0)
            return noResult;

        double wMinX = input.WidgetMinX;
        double wMaxX = input.WidgetMaxX;
        double wMinY = input.WidgetMinY;
        double wMaxY = input.WidgetMaxY;
        double spanX = Math.Max(1.0, wMaxX - wMinX);
        double spanY = Math.Max(1.0, wMaxY - wMinY);

        int mw = Math.Max(64, maskWidth);
        int mh = (int)Math.Round(mw * spanY / spanX);
        if (mh < 64) mh = 64;

        var mask = RasterizeBuildingMask(input.BuildingVertices, wMinX, wMaxX, wMinY, wMaxY, mw, mh, ct);
        var dist = BuildDistanceTransform(mask, mw, mh, ct);

        double cwx = 0, cwy = 0, cw = 0;
        for (int i = 0; i < anchors.Count; i++)
        {
            var a = anchors[i];
            cwx += a.X * a.Weight;
            cwy += a.Y * a.Weight;
            cw += a.Weight;
        }
        if (cw > 0) { cwx /= cw; cwy /= cw; }

        double cbx = 0, cby = 0;
        for (int i = 0; i < input.BuildingVertices.Count; i++)
        {
            cbx += input.BuildingVertices[i].X;
            cby += input.BuildingVertices[i].Y;
        }
        cbx /= input.BuildingVertices.Count;
        cby /= input.BuildingVertices.Count;

        var (baseSx, baseSy) = ResolveBaseScale(input, wMinX, wMaxX, wMinY, wMaxY);

        var modeBest = new double[4];
        for (int m = 0; m < 4; m++) modeBest[m] = double.NegativeInfinity;
        var best = (mode: -1, sx: baseSx, sy: baseSy, ox: 0.0, oy: 0.0, score: double.NegativeInfinity);

        for (int mode = 0; mode < 4; mode++)
        {
            ct.ThrowIfCancellationRequested();
            bool mx = (mode & 1) != 0;
            bool my = (mode & 2) != 0;
            double cbmx = mx ? (wMaxX - cbx + wMinX) : cbx;
            double cbmy = my ? (wMaxY - cby + wMinY) : cby;

            foreach (var sx in BuildScaleCandidates(baseSx))
            {
                foreach (var sy in BuildScaleCandidates(baseSy))
                {
                    ct.ThrowIfCancellationRequested();
                    double ox0 = cwx - sx * cbmx;
                    double oy0 = cwy - sy * cbmy;
                    var local = SearchOffset(anchors, dist, mw, mh, wMinX, wMaxX, wMinY, wMaxY, sx, sy, mx, my,
                        ox0, oy0, CoarseOffsetRadiusFraction, CoarseOffsetSteps, ct);
                    if (local.Score > modeBest[mode]) modeBest[mode] = local.Score;
                    if (local.Score > best.score)
                        best = (mode, sx, sy, local.Ox, local.Oy, local.Score);
                }
            }
        }

        if (best.mode >= 0)
        {
            bool mx = (best.mode & 1) != 0;
            bool my = (best.mode & 2) != 0;
            double sx = best.sx;
            double sy = best.sy;
            double ox = best.ox;
            double oy = best.oy;
            double score = best.score;
            for (int iter = 0; iter < RefineIterations; iter++)
            {
                ct.ThrowIfCancellationRequested();
                var scaleRefined = RefineScaleAndOffset(anchors, dist, mw, mh, wMinX, wMaxX, wMinY, wMaxY,
                    mx, my, sx, sy, ox, oy, score, ct);
                sx = scaleRefined.Sx; sy = scaleRefined.Sy; ox = scaleRefined.Ox; oy = scaleRefined.Oy; score = scaleRefined.Score;
            }
            best = (best.mode, sx, sy, ox, oy, score);
            modeBest[best.mode] = Math.Max(modeBest[best.mode], best.score);
        }

        var modeScores = new List<BackgroundFitModeScore>(4);
        for (int m = 0; m < 4; m++)
        {
            var mean = modeBest[m] == double.NegativeInfinity ? double.PositiveInfinity : -modeBest[m];
            modeScores.Add(new BackgroundFitModeScore(m, ModeLabels[m], mean));
        }

        return new BackgroundFitResult(
            best.mode,
            best.mode >= 0 ? ModeLabels[best.mode] : "none",
            best.sx, best.sy, best.ox, best.oy,
            best.mode >= 0 ? -best.score : double.PositiveInfinity,
            modeScores);
    }

    /// <summary>
    /// Scores a concrete calibration as positive weighted mean distance in mask pixels.
    /// Returns +inf when the input is missing required data or parameters are invalid.
    /// OrientationMode 0 = identity (current BgCalib has no flip storage).
    /// </summary>
    public static double ScoreCalibration(
        BackgroundFitInput input,
        double sx, double sy, double ox, double oy,
        int orientationMode = 0,
        int maskWidth = DefaultMaskWidth,
        CancellationToken ct = default)
    {
        if (input == null) return double.PositiveInfinity;
        if (orientationMode < 0 || orientationMode > 3) return double.PositiveInfinity;
        if (!IsFinitePositive(sx) || !IsFinitePositive(sy) || !double.IsFinite(ox) || !double.IsFinite(oy))
            return double.PositiveInfinity;
        ct.ThrowIfCancellationRequested();

        var anchors = BuildAnchors(input);
        if (anchors.Count == 0 || input.BuildingVertices == null || input.BuildingVertices.Count == 0)
            return double.PositiveInfinity;

        double wMinX = input.WidgetMinX;
        double wMaxX = input.WidgetMaxX;
        double wMinY = input.WidgetMinY;
        double wMaxY = input.WidgetMaxY;
        double spanX = Math.Max(1.0, wMaxX - wMinX);
        double spanY = Math.Max(1.0, wMaxY - wMinY);

        int mw = Math.Max(64, maskWidth);
        int mh = (int)Math.Round(mw * spanY / spanX);
        if (mh < 64) mh = 64;

        var mask = RasterizeBuildingMask(input.BuildingVertices, wMinX, wMaxX, wMinY, wMaxY, mw, mh, ct);
        var dist = BuildDistanceTransform(mask, mw, mh, ct);

        bool mx = (orientationMode & 1) != 0;
        bool my = (orientationMode & 2) != 0;
        double score = Score(anchors, dist, mw, mh, wMinX, wMaxX, wMinY, wMaxY, sx, sy, ox, oy, mx, my);
        return double.IsNegativeInfinity(score) ? double.PositiveInfinity : -score;
    }

    private static List<BackgroundAnchor> BuildAnchors(BackgroundFitInput input)
    {
        int siteCount = input.Sites?.Count ?? 0;
        int extraCount = input.ExtraAnchors?.Count ?? 0;
        var anchors = new List<BackgroundAnchor>(siteCount + extraCount);
        if (input.Sites != null)
        {
            for (int i = 0; i < input.Sites.Count; i++)
            {
                var s = input.Sites[i];
                anchors.Add(new BackgroundAnchor(s.X, s.Y, SiteWeight));
            }
        }
        if (input.ExtraAnchors != null)
        {
            for (int i = 0; i < input.ExtraAnchors.Count; i++)
            {
                var a = input.ExtraAnchors[i];
                if (double.IsFinite(a.X) && double.IsFinite(a.Y) && double.IsFinite(a.Weight) && a.Weight > 0)
                    anchors.Add(a);
            }
        }
        return anchors;
    }

    private static (double Sx, double Sy) ResolveBaseScale(BackgroundFitInput input, double wMinX, double wMaxX, double wMinY, double wMaxY)
    {
        if (input.ExistingSx.HasValue && input.ExistingSy.HasValue
            && IsFinitePositive(input.ExistingSx.Value) && IsFinitePositive(input.ExistingSy.Value))
        {
            return (ClampScale(input.ExistingSx.Value), ClampScale(input.ExistingSy.Value));
        }

        double bMinX = double.PositiveInfinity, bMaxX = double.NegativeInfinity;
        double bMinY = double.PositiveInfinity, bMaxY = double.NegativeInfinity;
        for (int i = 0; i < input.BuildingVertices.Count; i++)
        {
            var v = input.BuildingVertices[i];
            if (v.X < bMinX) bMinX = v.X;
            if (v.X > bMaxX) bMaxX = v.X;
            if (v.Y < bMinY) bMinY = v.Y;
            if (v.Y > bMaxY) bMaxY = v.Y;
        }

        double sMinX = double.PositiveInfinity, sMaxX = double.NegativeInfinity;
        double sMinY = double.PositiveInfinity, sMaxY = double.NegativeInfinity;
        for (int i = 0; i < input.Sites.Count; i++)
        {
            var s = input.Sites[i];
            if (s.X < sMinX) sMinX = s.X;
            if (s.X > sMaxX) sMaxX = s.X;
            if (s.Y < sMinY) sMinY = s.Y;
            if (s.Y > sMaxY) sMaxY = s.Y;
        }

        double bSpanX = Math.Max(1.0, bMaxX - bMinX);
        double bSpanY = Math.Max(1.0, bMaxY - bMinY);
        double sSpanX = Math.Max(1.0, sMaxX - sMinX);
        double sSpanY = Math.Max(1.0, sMaxY - sMinY);

        // Fallback to widget span when building span is degenerate relative to widget (rare).
        if (bSpanX < 1.0) bSpanX = Math.Max(1.0, wMaxX - wMinX);
        if (bSpanY < 1.0) bSpanY = Math.Max(1.0, wMaxY - wMinY);

        return (ClampScale(sSpanX / bSpanX), ClampScale(sSpanY / bSpanY));
    }

    private static IEnumerable<double> BuildScaleCandidates(double center)
    {
        center = ClampScale(center);
        var list = new double[CoarseScaleSteps];
        for (int i = 0; i < CoarseScaleSteps; i++)
        {
            double t = CoarseScaleSteps == 1 ? 0.0 : -CoarseScaleRadius + (2.0 * CoarseScaleRadius * i / (CoarseScaleSteps - 1));
            list[i] = ClampScale(center * (1.0 + t));
        }
        return list.Distinct().ToArray();
    }

    private static (double Ox, double Oy, double Score) SearchOffset(
        IReadOnlyList<BackgroundAnchor> anchors,
        float[] dist, int mw, int mh,
        double wMinX, double wMaxX, double wMinY, double wMaxY,
        double sx, double sy, bool mx, bool my,
        double ox0, double oy0,
        double radiusFraction, int steps,
        CancellationToken ct)
    {
        double rx = radiusFraction * (wMaxX - wMinX) * Math.Abs(sx);
        double ry = radiusFraction * (wMaxY - wMinY) * Math.Abs(sy);
        double bestScore = double.NegativeInfinity;
        double bestOx = ox0;
        double bestOy = oy0;
        int n = Math.Max(1, steps);
        for (int iy = 0; iy < n; iy++)
        {
            ct.ThrowIfCancellationRequested();
            double ty = n == 1 ? 0.0 : -1.0 + (2.0 * iy / (n - 1));
            double oy = oy0 + ty * ry;
            for (int ix = 0; ix < n; ix++)
            {
                double tx = n == 1 ? 0.0 : -1.0 + (2.0 * ix / (n - 1));
                double ox = ox0 + tx * rx;
                double sc = Score(anchors, dist, mw, mh, wMinX, wMaxX, wMinY, wMaxY, sx, sy, ox, oy, mx, my);
                if (sc > bestScore)
                {
                    bestScore = sc;
                    bestOx = ox;
                    bestOy = oy;
                }
            }
        }
        return (bestOx, bestOy, bestScore);
    }

    private static (double Sx, double Sy, double Ox, double Oy, double Score) RefineScaleAndOffset(
        IReadOnlyList<BackgroundAnchor> anchors,
        float[] dist, int mw, int mh,
        double wMinX, double wMaxX, double wMinY, double wMaxY,
        bool mx, bool my,
        double sx, double sy, double ox, double oy, double currentScore,
        CancellationToken ct)
    {
        double bestScore = currentScore;
        double bSx = sx, bSy = sy, bOx = ox, bOy = oy;

        var sxCandidates = BuildRefineScaleCandidates(sx);
        var syCandidates = BuildRefineScaleCandidates(sy);
        foreach (var nsx in sxCandidates)
        {
            foreach (var nsy in syCandidates)
            {
                ct.ThrowIfCancellationRequested();
                double rx = RefineOffsetRadiusFraction * (wMaxX - wMinX) * Math.Abs(nsx);
                double ry = RefineOffsetRadiusFraction * (wMaxY - wMinY) * Math.Abs(nsy);
                for (int iy = 0; iy < RefineOffsetSteps; iy++)
                {
                    double ty = RefineOffsetSteps == 1 ? 0.0 : -1.0 + (2.0 * iy / (RefineOffsetSteps - 1));
                    double noy = oy + ty * ry;
                    for (int ix = 0; ix < RefineOffsetSteps; ix++)
                    {
                        double tx = RefineOffsetSteps == 1 ? 0.0 : -1.0 + (2.0 * ix / (RefineOffsetSteps - 1));
                        double nox = ox + tx * rx;
                        double sc = Score(anchors, dist, mw, mh, wMinX, wMaxX, wMinY, wMaxY, nsx, nsy, nox, noy, mx, my);
                        if (sc > bestScore)
                        {
                            bestScore = sc;
                            bSx = nsx;
                            bSy = nsy;
                            bOx = nox;
                            bOy = noy;
                        }
                    }
                }
            }
        }
        return (bSx, bSy, bOx, bOy, bestScore);
    }

    private static IEnumerable<double> BuildRefineScaleCandidates(double center)
    {
        center = ClampScale(center);
        var list = new double[RefineScaleSteps];
        for (int i = 0; i < RefineScaleSteps; i++)
        {
            double t = RefineScaleSteps == 1 ? 0.0 : -RefineScaleRadius + (2.0 * RefineScaleRadius * i / (RefineScaleSteps - 1));
            list[i] = ClampScale(center * (1.0 + t));
        }
        return list.Distinct().ToArray();
    }

    private static double Score(
        IReadOnlyList<BackgroundAnchor> anchors,
        float[] dist, int mw, int mh,
        double wMinX, double wMaxX, double wMinY, double wMaxY,
        double sx, double sy, double ox, double oy,
        bool mx, bool my)
    {
        if (anchors.Count == 0) return double.NegativeInfinity;
        double dsum = 0;
        double totalWeight = 0;
        double spanX = Math.Max(1.0, wMaxX - wMinX);
        double spanY = Math.Max(1.0, wMaxY - wMinY);
        for (int i = 0; i < anchors.Count; i++)
        {
            var a = anchors[i];
            double weight = a.Weight;
            if (!double.IsFinite(weight) || weight <= 0) continue;
            totalWeight += weight;
            double wx = (a.X - ox) / sx;
            double wy = (a.Y - oy) / sy;
            if (mx) wx = wMaxX - wx + wMinX;
            if (my) wy = wMaxY - wy + wMinY;
            int px = (int)Math.Round((wx - wMinX) / spanX * (mw - 1));
            int py = (int)Math.Round((wy - wMinY) / spanY * (mh - 1));
            if (px < 0 || px >= mw || py < 0 || py >= mh)
            {
                dsum += 50 * weight;
                continue;
            }
            dsum += dist[py * mw + px] * weight;
        }
        if (totalWeight <= 0) return double.NegativeInfinity;
        return -dsum / totalWeight;
    }

    private static bool[] RasterizeBuildingMask(
        IReadOnlyList<(float X, float Y)> vertices,
        double wMinX, double wMaxX, double wMinY, double wMaxY,
        int mw, int mh,
        CancellationToken ct)
    {
        var mask = new bool[mw * mh];
        if (vertices.Count < 3) return mask;

        double spanX = Math.Max(1.0, wMaxX - wMinX);
        double spanY = Math.Max(1.0, wMaxY - wMinY);
        const float gapThreshold = 5000f;

        var seg = new List<(float X, float Y)>(vertices.Count);
        for (int i = 0; i < vertices.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (seg.Count > 0)
            {
                float dx = vertices[i].X - vertices[i - 1].X;
                float dy = vertices[i].Y - vertices[i - 1].Y;
                if (MathF.Sqrt(dx * dx + dy * dy) > gapThreshold)
                {
                    RasterizeSegment(mask, mw, mh, seg, wMinX, wMinY, spanX, spanY);
                    seg.Clear();
                }
            }
            seg.Add(vertices[i]);
        }
        RasterizeSegment(mask, mw, mh, seg, wMinX, wMinY, spanX, spanY);
        return mask;
    }

    private static void RasterizeSegment(bool[] mask, int mw, int mh, List<(float X, float Y)> seg,
        double wMinX, double wMinY, double spanX, double spanY)
    {
        if (seg.Count < 3) return;
        for (int i = 0; i < seg.Count - 2; i++)
        {
            double ax = (seg[i].X - wMinX) / spanX * (mw - 1);
            double ay = (seg[i].Y - wMinY) / spanY * (mh - 1);
            double bx = (seg[i + 1].X - wMinX) / spanX * (mw - 1);
            double by = (seg[i + 1].Y - wMinY) / spanY * (mh - 1);
            double cx = (seg[i + 2].X - wMinX) / spanX * (mw - 1);
            double cy = (seg[i + 2].Y - wMinY) / spanY * (mh - 1);
            FillTriangle(mask, mw, mh, ax, ay, bx, by, cx, cy);
        }
    }

    private static void FillTriangle(bool[] mask, int mw, int mh,
        double ax, double ay, double bx, double by, double cx, double cy)
    {
        int minX = (int)Math.Floor(Math.Min(ax, Math.Min(bx, cx)));
        int maxX = (int)Math.Ceiling(Math.Max(ax, Math.Max(bx, cx)));
        int minY = (int)Math.Floor(Math.Min(ay, Math.Min(by, cy)));
        int maxY = (int)Math.Ceiling(Math.Max(ay, Math.Max(by, cy)));
        if (maxX < 0 || maxY < 0 || minX >= mw || minY >= mh) return;
        if (minX < 0) minX = 0;
        if (minY < 0) minY = 0;
        if (maxX >= mw) maxX = mw - 1;
        if (maxY >= mh) maxY = mh - 1;

        double area = (bx - ax) * (cy - ay) - (by - ay) * (cx - ax);
        if (Math.Abs(area) < 1e-9) return;

        for (int py = minY; py <= maxY; py++)
        {
            for (int px = minX; px <= maxX; px++)
            {
                // test pixel center
                double x = px + 0.5;
                double y = py + 0.5;
                double w0 = (bx - ax) * (y - ay) - (by - ay) * (x - ax);
                double w1 = (cx - bx) * (y - by) - (cy - by) * (x - bx);
                double w2 = (ax - cx) * (y - cy) - (ay - cy) * (x - cx);
                bool hasNeg = (w0 < 0) || (w1 < 0) || (w2 < 0);
                bool hasPos = (w0 > 0) || (w1 > 0) || (w2 > 0);
                if (!(hasNeg && hasPos))
                    mask[py * mw + px] = true;
            }
        }
    }

    private static float[] BuildDistanceTransform(bool[] mask, int mw, int mh, CancellationToken ct)
    {
        var dist = new float[mw * mh];
        const float INF = 1e6f;
        for (int i = 0; i < dist.Length; i++)
            dist[i] = mask[i] ? 0f : INF;

        // 2-pass Manhattan distance transform (same as FitCli)
        for (int y = 0; y < mh; y++)
        {
            ct.ThrowIfCancellationRequested();
            int row = y * mw;
            for (int x = 0; x < mw; x++)
            {
                float v = dist[row + x];
                if (x > 0)
                {
                    float left = dist[row + (x - 1)] + 1;
                    if (left < v) v = left;
                }
                if (y > 0)
                {
                    float up = dist[(y - 1) * mw + x] + 1;
                    if (up < v) v = up;
                }
                dist[row + x] = v;
            }
        }
        for (int y = mh - 1; y >= 0; y--)
        {
            ct.ThrowIfCancellationRequested();
            int row = y * mw;
            for (int x = mw - 1; x >= 0; x--)
            {
                float v = dist[row + x];
                if (x < mw - 1)
                {
                    float right = dist[row + (x + 1)] + 1;
                    if (right < v) v = right;
                }
                if (y < mh - 1)
                {
                    float down = dist[(y + 1) * mw + x] + 1;
                    if (down < v) v = down;
                }
                dist[row + x] = v;
            }
        }

        return dist;
    }

    private static bool IsFinitePositive(double value) => double.IsFinite(value) && value > 0;
    private static double ClampScale(double value) => Math.Clamp(value, MinScale, MaxScale);
}
