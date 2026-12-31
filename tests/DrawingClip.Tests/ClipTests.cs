using DrawingClip.Geometry;
using Xunit;

public class ClipTests
{
    static readonly ClipBand Band = new(new Pt(0, 0), new Pt(100, 0), 20); // x 0..100, y -10..10

    static readonly ClipRegion Region = new(Band);

    static ClipPath Path(bool closed, params Segment[] s) { var p = new ClipPath { Closed = closed }; p.Segments.AddRange(s); return p; }
    static ClipPath Line(double x0, double y0, double x1, double y1) => Path(false, Segment.Line(new(x0, y0), new(x1, y1)));
    static void Near(double x, double y, Pt p) => Assert.True(p.DistanceXY(new Pt(x, y)) < 1e-6, $"expected ({x},{y}) got ({p.X},{p.Y})");

    [Fact]
    public void LineCrossingIsCutAndKeepsZ()
    {
        var r = Region.Clip(Path(false, Segment.Line(new(20, -50, 0), new(20, 50, 100))));
        var p = Assert.Single(Assert.Single(r.Runs));
        Near(20, -10, p.Start); Near(20, 10, p.End);
        Assert.Equal(40, p.Start.Z, 6); Assert.Equal(60, p.End.Z, 6);
        Assert.False(r.FullyVisible);
    }

    [Fact]
    public void LengthOfBandIsLimitedByEndpoints()
    {
        var p = Region.Clip(Line(-30, 0, 130, 0)).Runs[0][0];
        Near(0, 0, p.Start); Near(100, 0, p.End);
    }

    [Theory]
    [InlineData(5, 5, 50, -5, 1, true)]
    [InlineData(0, 10, 100, 10, 1, true)]     // 與邊界重合
    [InlineData(0, 11, 100, 11, 0, false)]
    [InlineData(20, 10, 20, 50, 0, false)]    // 只碰到邊界
    [InlineData(-20, 0, 10, 40, 0, false)]    // 外框重疊但未進入
    public void LineCases(double x0, double y0, double x1, double y1, int runs, bool full)
    {
        var r = Region.Clip(Line(x0, y0, x1, y1));
        Assert.Equal(runs, r.Runs.Count); Assert.Equal(full, r.FullyVisible);
    }

    [Theory]
    [InlineData(0, Math.PI)]
    [InlineData(Math.PI, -Math.PI)] // 鏡射圓弧
    public void ArcOverTheTop(double start, double sweep)
    {
        var r = Region.Clip(Path(false, Segment.Arc(new(50, -20), 25, start, sweep)));
        var p = Assert.Single(Assert.Single(r.Runs));
        double dx = Math.Sqrt(525), s = sweep > 0 ? 1 : -1;
        Near(50 + s * dx, -10, p.Start); Near(50 - s * dx, -10, p.End);
    }

    [Fact]
    public void ArcLeavingAndReturningGivesTwoRuns()
    {
        var r = Region.Clip(Path(false, Segment.Arc(new(50, 0), 20, 0, Math.PI)));
        Assert.Equal(2, r.Runs.Count);
    }

    [Fact]
    public void CircleDoesNotGetFalseEndpointAtZeroDegrees()
    {
        var r = Region.Clip(Path(true, Segment.Arc(new(50, 0), 20, 0, 2 * Math.PI)));
        Assert.Equal(2, r.Runs.Count);
        foreach (var run in r.Runs)
        {
            var p = Assert.Single(run);
            Assert.Equal(10, Math.Abs(p.Start.Y), 6); Assert.Equal(10, Math.Abs(p.End.Y), 6);
        }
    }

    [Fact]
    public void CircleTangentToBoundaryStaysWhole()
    {
        var r = Region.Clip(Path(true, Segment.Arc(new(50, 0), 10, 0, 2 * Math.PI)));
        Assert.True(r.FullyVisible);
    }

    [Theory]
    [InlineData(1.0)] [InlineData(-1.0)] [InlineData(0.4)] [InlineData(-2.5)]
    public void BulgeArcPassesThroughBothVertices(double b)
    {
        Pt a = new(3, 4), c = new(10, -2);
        var s = Segment.Bulge(a, c, b);
        Near(a.X, a.Y, s.OnCircle(s.AngleAt(0))); Near(c.X, c.Y, s.OnCircle(s.AngleAt(1)));
        // 正 bulge 為逆時針：弧頂在行進方向右側；矢高 = |b| * 半弦
        var m = s.PointAt(.5);
        double cross = (c.X - a.X) * (m.Y - a.Y) - (c.Y - a.Y) * (m.X - a.X), chord = a.DistanceXY(c);
        Assert.Equal(-b * chord / 2, cross / chord, 6);
    }

    [Fact]
    public void PolylineWithArcIsOneContinuousRun()
    {
        var r = Region.Clip(Path(false, Segment.Line(new(85, -40), new(85, 0)),
            Segment.Bulge(new(85, 0), new(95, 0), -1), Segment.Line(new(95, 0), new(95, -40))));
        var run = Assert.Single(r.Runs);
        Assert.Equal(3, run.Count);
        Near(85, -10, run[0].Start); Near(90, 5, run[1].Seg.PointAt(.5)); Near(95, -10, run[2].End);
    }

    [Fact]
    public void ClosedPolylineJoinsAcrossStartVertex()
    {
        Pt a = new(50, 0), b = new(70, 0), c = new(70, 50), d = new(50, 50);
        var r = Region.Clip(Path(true, Segment.Line(a, b), Segment.Line(b, c), Segment.Line(c, d), Segment.Line(d, a)));
        var run = Assert.Single(r.Runs);
        Assert.Equal(new[] { 3, 0, 1 }, run.Select(p => p.Index));
    }

    static void Box(ClipBand b, double x0, double y0, double x1, double y1)
    { var c = b.Corners(); Near(x0, y0, c[0]); Near(x1, y1, c[2]); }

    [Fact]
    public void TwoFramesShowTheirUnion()
    {
        var two = new ClipRegion(Band, new ClipBand(new(0, 40), new(100, 40), 10)); // y -10..10 與 35..45
        var r = two.Clip(Line(20, -50, 20, 50));
        Assert.Equal(2, r.Runs.Count);
        Near(20, 35, r.Runs[1][0].Start); Near(20, 45, r.Runs[1][0].End);
        Assert.False(two.Hides(Line(20, -50, 20, 50), new(20, 40))); Assert.True(two.Hides(Line(20, -50, 20, 50), new(20, 20)));

        // 重疊的框不產生假端點
        var overlap = new ClipRegion(Band, new ClipBand(new(0, 15), new(100, 15), 20)); // -10..10 與 5..25
        var p = Assert.Single(Assert.Single(overlap.Clip(Line(20, -50, 20, 50)).Runs));
        Near(20, -10, p.Start); Near(20, 25, p.End);
        var touching = new ClipRegion(Band, new ClipBand(new(100, 0), new(200, 0), 20));
        Assert.True(touching.Clip(Line(0, 0, 200, 0)).FullyVisible);
    }

    [Theory]
    [InlineData(99, 8.5, 2)]    // 角
    [InlineData(51, -11, 4)]    // 邊的中點
    [InlineData(51, 1, 8)]      // 中心
    [InlineData(94, 8.5, -1)]   // 靠近但不在控制點上
    [InlineData(30, 10, -1)]    // 邊上其他位置
    [InlineData(30, 0, -1)]     // 框內其他位置
    [InlineData(200, 90, -1)]
    public void HandleOnlyUnderTheCursor(double x, double y, int handle) => Assert.Equal(handle, Band.HandleAt(new(x, y), 3));

    [Fact]
    public void FlipMovesToTheOtherSideOfAnEdge()
    {
        // 物件範圍 (-300,-60)-(500,90)；切線不動，延伸到物件盡頭，另一方向不變
        Pt[] all = { new(-300, -60), new(500, 90) };
        Box(Band.Flip(0, all, 0), 0, -60, 100, -10); Box(Band.Flip(1, all, 0), 100, -10, 500, 10);
        Box(Band.Flip(2, all, 0), 0, 10, 100, 90); Box(Band.Flip(3, all, 0), -300, -10, 0, 10);
        Box(Band.Flip(1, all, 0.02), 100, -10, 508, 10); // 邊距只加在盡頭，不越過切線
        Box(Band.Flip(1, all, 0).Flip(3, all, 0), -300, -10, 100, 10); // 對同一條切線翻回
        Assert.Null(Band.Flip(1, new Pt[] { new(-300, 0), new(100, 0) })); Assert.Null(Band.Flip(1, new Pt[0]));
        var d = new ClipBand(new(0, 0), new(100, 100), 20); // 斜框：共用的邊不動
        ClipBand e = d.Flip(2, new Pt[] { new(-200, 200) }, 0);
        Near(d.Corners()[3].X, d.Corners()[3].Y, e.Corners()[0]); Near(d.Corners()[2].X, d.Corners()[2].Y, e.Corners()[1]);
        Assert.Equal(Math.Sqrt(80000) - 10, e.Width, 6);
        Assert.Equal(new[] { 0, 1, 2, 3 }, new Pt[] { new(50, -40), new(130, 0), new(50, 9), new(1, 0) }.Select(Band.NearestEdge));
    }

    [Fact]
    public void UpdateInfoParsing()
    {
        string hash = new('A', 64);
        var u = DrawingClip.Update.UpdateInfo.Parse($"1.10.0\r\n{hash}\r\n第一行\r\n第二行\r\n");
        Assert.True(u.Version > DrawingClip.Update.UpdateInfo.Normalize(new Version(1, 9, 0, 0)));
        Assert.Equal(DrawingClip.Update.UpdateInfo.Normalize(new Version(1, 10, 0, 0)), u.Version);
        Assert.Equal(new string('a', 64), u.Sha256); Assert.Equal("第一行\n第二行", u.Notes);
        try
        {
            string both = $"1.0.0\n{hash}\n- 中文\n---\n- English\n";
            Assert.Equal("- 中文", DrawingClip.Update.UpdateInfo.Parse(both).Notes);
            DrawingClip.Lang.Use(1033);
            Assert.Equal("- English", DrawingClip.Update.UpdateInfo.Parse(both).Notes);
            DrawingClip.Lang.Use(2052); Assert.True(DrawingClip.Lang.Chinese);
        }
        finally { DrawingClip.Lang.Chinese = true; }
        foreach (var bad in new[] { "", "<html>404</html>", "1.2.3\nxyz", "abc\n" + hash })
            Assert.Throws<InvalidDataException>(() => DrawingClip.Update.UpdateInfo.Parse(bad));
    }

    [Fact]
    public void CuttingABoundingBox()
    {
        var box = ClipBand.Around(new Pt[] { new(0, 0), new(100, 50), new(30, 20) }, 1, 0);
        Box(box, -2, -2, 102, 52);
        Assert.True(box.IsAlongLength(new(10, 10), new(20, 12))); Assert.False(box.IsAlongLength(new(10, 10), new(12, 0)));
        Box(box.Cut(new(40, 10), true, new(0, 45)), -2, 10, 102, 52); Box(box.Cut(new(40, 10), true, new(0, 5)), -2, -2, 102, 10);
        Box(box.Cut(new(40, 10), false, new(90, 5)), 40, -2, 102, 52); Box(box.Cut(new(40, 52), false, new(0, 5)), -2, -2, 40, 52);
        Box(box.Cut(new(40, 10), true, new(0, 45), other: true), -2, -2, 102, 10); Box(box.Cut(new(40, 10), false, new(90, 5), other: true), -2, -2, 40, 52);
        Assert.Null(box.Cut(new(40, 60), true, new(0, 0))); Assert.Null(box.CutLine(new(-5, 10), false));
        Assert.Null(ClipBand.Around(new Pt[0], 1, 0));
        Assert.True(ClipBand.Around(new Pt[] { new(5, 5) }, 1, 0).Contains(new(5, 5)));

        // UCS 旋轉 45 度：框與切線跟著轉
        var tilted = ClipBand.Around(new Pt[] { new(0, 0), new(100, 100) }, 1, 1);
        var half = tilted.Cut(new(50, 50), false, new(100, 100));
        Assert.True(half.Contains(new(100, 100))); Assert.False(half.Contains(new(49, 49))); Assert.True(half.Contains(new(51, 51)));
    }

    [Fact]
    public void FrameFollowsWhenMostObjectsMoveTogether()
    {
        static Pt? Find(params (double x, double y, double dx, double dy)[] m) => CommonShift.Find(
            m.Select(p => new KeyValuePair<Pt, Pt>(new(p.x, p.y), new(p.x + p.dx, p.y + p.dy))).ToList());
        var s = Find((0, 0, 500, 20), (1e6, 5, 500, 20), (7, 7, 0, 0));
        Near(500, 20, s!.Value);
        Assert.Null(Find((0, 0, 500, 0), (1, 1, 0, 0), (2, 2, 0, 0))); // 只移動少數物件
        Assert.Null(Find((0, 0, 0, 0), (1, 1, 0, 0))); Assert.Null(Find());
        Assert.Null(Find((0, 0, 1, 0), (1, 1, 2, 0), (2, 2, 3, 0)));   // 各自移動
        Box(Band.Shift(5, -3), 5, -13, 105, 7);
    }

    [Fact]
    public void VisiblePartOfCroppedObjects()
    {
        var region = new ClipRegion(Band); // x 0..100、y -10..10
        var line = region.VisiblePoints(Line(20, -500, 20, 500));
        Near(20, -10, line[0]); Near(20, 10, line[line.Count - 1]);
        Assert.Empty(region.VisiblePoints(Line(20, 30, 20, 500)));

        void Box(Pt min, Pt max, double x0, double y0, double x1, double y1)
        {
            var p = region.VisiblePoints(min, max);
            Near(x0, y0, new(p.Min(q => q.X), p.Min(q => q.Y))); Near(x1, y1, new(p.Max(q => q.X), p.Max(q => q.Y)));
        }
        Box(new(-900, -900), new(900, 900), 0, -10, 100, 10);  // 物件比框大
        Box(new(40, -900), new(900, 5), 40, -10, 100, 5);
        Box(new(10, -2), new(20, 3), 10, -2, 20, 3);           // 完全在框內
        Assert.Empty(region.VisiblePoints(new Pt(10, 20), new Pt(20, 30)));
    }

    [Fact]
    public void LineShortcutAgreesWithFullClip()
    {
        var random = new Random(11);
        double R() => random.NextDouble() * 160 - 80;
        int inside = 0, outside = 0;
        for (int n = 0; n < 100000; n++)
        {
            var region = new ClipRegion(new ClipBand(new(R(), R()), new(R(), R()), 1 + Math.Abs(R()) / 2), new ClipBand(new(R(), R()), new(R(), R()), 1 + Math.Abs(R()) / 2));
            Pt a = new(R(), R()), b = new(R(), R());
            var clip = region.Clip(Line(a.X, a.Y, b.X, b.Y));
            switch (region.Classify(a, b))
            {
                case Overlap.Inside: inside++; Assert.True(clip.FullyVisible); break;
                case Overlap.Outside: outside++; Assert.Empty(clip.Runs); break;
            }
        }
        Assert.True(inside > 1000 && outside > 1000);
    }

    [Fact]
    public void ClassifyMatchesCornerByCornerCheck()
    {
        var random = new Random(7);
        double R(double a, double b) => a + random.NextDouble() * (b - a);
        var seen = new Dictionary<Overlap, int>();
        for (int n = 0; n < 200000; n++)
        {
            var band = new ClipBand(new(R(-50, 50), R(-50, 50)), new(R(-50, 50), R(-50, 50)), R(1, 60));
            Pt min = new(R(-80, 80), R(-80, 80)), max = new(min.X + R(0, 40), min.Y + R(0, 40));
            Pt[] box = { min, new(max.X, min.Y), max, new(min.X, max.Y) }, c = band.Corners();
            bool Apart(double x, double y)
            {
                var p = box.Select(q => q.X * x + q.Y * y).ToArray(); var q2 = c.Select(q => q.X * x + q.Y * y).ToArray();
                return p.Max() < q2.Min() || p.Min() > q2.Max();
            }
            double dx = c[1].X - c[0].X, dy = c[1].Y - c[0].Y;
            Overlap expected = box.All(band.Contains) ? Overlap.Inside
                : Apart(dx, dy) || Apart(-dy, dx) || Apart(1, 0) || Apart(0, 1) ? Overlap.Outside : Overlap.Crossing;
            Assert.Equal(expected, band.Classify(min, max));
            seen[expected] = seen.GetValueOrDefault(expected) + 1;
        }
        Assert.All(new[] { Overlap.Inside, Overlap.Outside, Overlap.Crossing }, o => Assert.True(seen[o] > 1000));
    }

    [Fact]
    public void DashedOutlineFollowsTheFrame()
    {
        foreach (var b in new[] { Band, new ClipBand(new(0, 0), new(3, 4), 5000), new ClipBand(new(0, 0), new(1e6, 0), 1) })
        {
            var d = b.Dashes();
            Assert.InRange(d.Count, 8, 120);
            Assert.All(d, s => { Assert.True(s[0].DistanceXY(s[1]) > 0); Assert.True(b.DistanceToEdge(s[0]) < 1e-6); Assert.True(b.DistanceToEdge(s[1]) < 1e-6); });
            Assert.All(b.Corners(), c => Assert.Contains(d, s => s[0].DistanceXY(c) < 1e-9 || s[1].DistanceXY(c) < 1e-9));
        }
    }

    [Fact]
    public void ScreenToWorld()
    {
        Pt At(double x, double y, double twist = 0)
        {
            Assert.True(ViewMap.TryToWorld(x, y, 2000, 1000, new(10, 20), 400, 200, new(1000, 0), twist, out Pt p));
            return p;
        }
        Near(1010, 20, At(1000, 500)); Near(810, 120, At(0, 0)); Near(1210, -80, At(2000, 1000));
        // 視圖扭轉 90 度：世界 +X 在螢幕上朝上
        Near(1020, -10, At(1000, 500, Math.PI / 2)); Near(1120, -10, At(1000, 0, Math.PI / 2));
        Assert.False(ViewMap.TryToWorld(0, 0, 1000, 1000, new(0, 0), 400, 200, new(0, 0), 0, out _));
    }

    [Fact]
    public void FrameDrag()
    {
        Pt o = default;
        Box(Band.Drag(0, o, new(-5, -20)), -5, -20, 100, 10);
        Box(Band.Drag(1, o, new(120, -20)), 0, -20, 120, 10);
        Box(Band.Drag(2, o, new(120, 30)), 0, -10, 120, 30);
        Box(Band.Drag(3, o, new(-5, 30)), -5, -10, 100, 30);
        Box(Band.Drag(4, o, new(77, -20)), 0, -20, 100, 10);
        Box(Band.Drag(5, o, new(150, 99)), 0, -10, 150, 10);
        Box(Band.Drag(6, o, new(77, 15)), 0, -10, 100, 15);
        Box(Band.Drag(7, o, new(-9, 99)), -9, -10, 100, 10);
        Box(Band.Drag(8, new(50, 0), new(60, 5)), 10, -5, 110, 15);
        Box(Band.Drag(6, o, new(0, -30)), 0, -30, 100, -10); // 拖過對邊
        Assert.Null(Band.Drag(6, o, new(0, -10)));
        // 斜框：拖角後對角不動
        var d = new ClipBand(new(0, 0), new(100, 100), 20);
        var e = d.Drag(2, o, new(150, 160));
        Near(d.Corners()[0].X, d.Corners()[0].Y, e.Corners()[0]); Near(150, 160, e.Corners()[2]);
    }

    [Fact]
    public void BoxClassification()
    {
        var d = new ClipBand(new Pt(0, 0), new Pt(100, 100), 10); // 45 度斜帶
        Assert.Equal(Overlap.Inside, d.Classify(new(49, 49), new(51, 51)));
        Assert.Equal(Overlap.Crossing, d.Classify(new(40, 40), new(60, 60)));
        Assert.Equal(Overlap.Crossing, d.Classify(new(-500, -500), new(500, 500)));
        Assert.Equal(Overlap.Outside, d.Classify(new(60, 10), new(80, 30))); // 在外框內但離開斜帶
        Assert.Equal(Overlap.Outside, d.Classify(new(105, 105), new(120, 120)));
        foreach (var c in d.Corners()) Assert.True(d.Contains(c));
        Assert.Equal(10, d.Corners()[0].DistanceXY(d.Corners()[3]), 6);
        Assert.Equal(100 * Math.Sqrt(2), d.Corners()[0].DistanceXY(d.Corners()[1]), 6);
    }

    static List<Pt> Snap(ClipPath path, SnapKind k, Pt pick, Pt last = default) => VisibleSnap.Find(Region, Region.Clip(path), k, pick, last, 0);

    [Fact]
    public void EndSnapsOnlyAtVisibleEnds()
    {
        var pts = Snap(Line(20, -50, 20, 0), SnapKind.End, new(20, -5));
        Assert.Equal(2, pts.Count);
        Near(20, -10, pts[0]); Near(20, 0, pts[1]);
    }

    [Fact]
    public void HiddenMidpointAndCenterAreRejected()
    {
        Assert.Empty(Snap(Line(20, 0, 20, 100), SnapKind.Mid, new(20, 5)));
        Assert.Single(Snap(Line(20, -50, 20, 50), SnapKind.Mid, new(20, 5)));
        var arc = Path(false, Segment.Arc(new(50, -20), 25, 0, Math.PI));
        Assert.Empty(Snap(arc, SnapKind.Center, new(50, 5)));
        Near(50, 5, Assert.Single(Snap(arc, SnapKind.Quad, new(50, 5))));
    }

    [Fact]
    public void PerpendicularAndTangentMustBeVisible()
    {
        Near(20, 3, Assert.Single(Snap(Line(20, -50, 20, 50), SnapKind.Perpendicular, new(20, 0), new(60, 3))));
        Assert.Empty(Snap(Line(20, -50, 20, 50), SnapKind.Perpendicular, new(20, 0), new(60, 30)));
        var c = Path(true, Segment.Arc(new(50, 0), 5, 0, 2 * Math.PI));
        foreach (var p in Snap(c, SnapKind.Tangent, new(50, 5), new(80, 0)))
            Assert.Equal(0, (p.X - 50) * (p.X - 80) + p.Y * p.Y, 6);
    }

    [Fact]
    public void HidesOnlyPointsOnTheHiddenPart()
    {
        var l = Line(20, -50, 20, 50);
        Assert.True(Region.Hides(l, new(20, 30)));
        Assert.True(Region.Hides(l, new(20, 10.4)));
        Assert.False(Region.Hides(l, new(20, 5)));
        Assert.False(Region.Hides(l, new(40, 30)));  // 不在該物件上
        Assert.False(Region.Hides(l, new(20, 80)));  // 延伸線上
    }

    /// <summary>隨機窄帶與圖形 (含大座標)：逐點取樣，和「點是否在矩形內」的直接判斷比對。</summary>
    [Fact]
    public void RandomPathsAgreeWithPointSampling()
    {
        var rnd = new Random(7);
        double R(double a) => (rnd.NextDouble() * 2 - 1) * a;
        for (int n = 0; n < 4000; n++)
        {
            double ox = n % 2 == 0 ? 0 : 2.5e6, oy = n % 2 == 0 ? 0 : -7e5;
            Pt P() => new(ox + R(100), oy + R(100));
            Pt a = P(), b = P();
            double w = 1 + rnd.NextDouble() * 80;
            var band = new ClipBand(a, b, w);
            Segment s = (n % 4) switch
            {
                0 or 1 => Segment.Line(P(), P()),
                2 => Segment.Arc(P(), 1 + rnd.NextDouble() * 80, R(7), rnd.Next(3) == 0 ? 2 * Math.PI : R(6)),
                _ => Segment.Bulge(P(), P(), R(3)),
            };
            bool full = Math.Abs(s.Sweep) == 2 * Math.PI;
            var clip = new ClipRegion(band).Clip(Path(full, s));
            double len = a.DistanceXY(b), ux = (b.X - a.X) / len, uy = (b.Y - a.Y) / len;
            for (int i = 0; i <= 100; i++)
            {
                double t = i / 100.0; var p = s.PointAt(t);
                double u = (p.X - a.X) * ux + (p.Y - a.Y) * uy, v = (p.Y - a.Y) * ux - (p.X - a.X) * uy;
                double margin = Math.Min(Math.Min(u, len - u), w / 2 - Math.Abs(v));
                if (Math.Abs(margin) < 1e-4) continue;
                bool shown = clip.Runs.SelectMany(q => q).Any(q => (t >= q.T0 && t <= q.T1) || (full && t + 1 >= q.T0 && t + 1 <= q.T1));
                Assert.True(shown == margin > 0, $"case {n}, t={t}, margin={margin}");
            }
            foreach (var q in clip.Runs.SelectMany(q => q))
            { Assert.True(band.Contains(q.Start)); Assert.True(band.Contains(q.End)); }
        }
    }
}
