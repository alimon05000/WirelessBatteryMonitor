using System.Windows;
using System.Windows.Media;
using WirelessBatteryMonitor.Models;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;

namespace WirelessBatteryMonitor.Views;

/// <summary>
/// Vector hardware-accelerated animated Winter Live Wallpaper renderer ("Домик в зимнем лесу" &amp; "Зимнее крыльцо").
/// Crisp at any DPI / 4K monitor, soft radial light glows, warm glowing windows, twinkling garlands,
/// wispy rising chimney smoke, and starry night sky. Never touches real Windows wallpaper settings.
/// </summary>
public sealed class WinterWallpaperRenderer : FrameworkElement
{
    private static readonly LinearGradientBrush NightSkyBrush = FreezeLinear(
        Color.FromRgb(9, 17, 40), Color.FromRgb(25, 44, 86), new Point(0, 0), new Point(0, 1));
    private static readonly LinearGradientBrush PorchSkyBrush = FreezeLinear(
        Color.FromRgb(11, 20, 46), Color.FromRgb(30, 50, 92), new Point(0, 0), new Point(0, 1));
    private static readonly LinearGradientBrush SnowGroundBrush = FreezeLinear(
        Color.FromRgb(230, 241, 254), Color.FromRgb(198, 218, 242), new Point(0, 0), new Point(0, 1));

    private static readonly SolidColorBrush DistantHillBrush = FreezeBrush(Color.FromRgb(32, 52, 94));
    private static readonly SolidColorBrush MidHillBrush = FreezeBrush(Color.FromRgb(48, 72, 118));
    private static readonly SolidColorBrush MoonCoreBrush = FreezeBrush(Color.FromRgb(255, 250, 224));
    private static readonly RadialGradientBrush MoonHaloBrush = FreezeRadial(
        Color.FromArgb(135, 255, 246, 212), Color.FromArgb(46, 255, 238, 192), Color.FromArgb(0, 255, 238, 192), 0.34, 0.64);
    private static readonly SolidColorBrush StarBrush = FreezeBrush(Color.FromArgb(210, 236, 246, 255));

    private static readonly SolidColorBrush PineDarkBrush = FreezeBrush(Color.FromRgb(17, 36, 54));
    private static readonly SolidColorBrush PineSnowBrush = FreezeBrush(Color.FromArgb(242, 238, 247, 255));
    private static readonly SolidColorBrush CabinWoodBrush = FreezeBrush(Color.FromRgb(112, 74, 46));
    private static readonly SolidColorBrush CabinWoodDark = FreezeBrush(Color.FromRgb(80, 49, 29));
    private static readonly SolidColorBrush CabinDoorBrush = FreezeBrush(Color.FromRgb(66, 39, 23));
    private static readonly SolidColorBrush ChimneyBrush = FreezeBrush(Color.FromRgb(94, 88, 98));
    private static readonly SolidColorBrush RoofSnowBrush = FreezeBrush(Color.FromRgb(245, 250, 255));

    private static readonly LinearGradientBrush WarmWindowGlassBrush = FreezeLinear(
        Color.FromRgb(255, 224, 134), Color.FromRgb(255, 188, 78), new Point(0, 0), new Point(0, 1));
    private static readonly SolidColorBrush WarmWindowBrush = FreezeBrush(Color.FromRgb(255, 212, 112));
    private static readonly RadialGradientBrush WarmWindowGlowBrush = FreezeRadial(
        Color.FromArgb(112, 255, 198, 92), Color.FromArgb(42, 255, 180, 68), Color.FromArgb(0, 255, 180, 68), 0.28, 0.62);
    private static readonly RadialGradientBrush LanternGlowBrush = FreezeRadial(
        Color.FromArgb(148, 255, 210, 104), Color.FromArgb(56, 255, 186, 72), Color.FromArgb(0, 255, 186, 72), 0.22, 0.56);
    private static readonly RadialGradientBrush SnowAmbientGlowBrush = FreezeRadial(
        Color.FromArgb(72, 255, 204, 108), Color.FromArgb(24, 255, 190, 82), Color.FromArgb(0, 255, 190, 82), 0.25, 0.65);

    private static readonly Pen WindowFramePen = FreezePen(Color.FromRgb(64, 38, 22), 2.4);
    private static readonly Pen PorchWoodPen = FreezePen(Color.FromRgb(58, 34, 20), 2.2);
    private static readonly Pen CabinLogPen = FreezePen(Color.FromArgb(95, 58, 34, 18), 1.6);
    private static readonly Pen PorchLogPen = FreezePen(Color.FromArgb(78, 56, 32, 16), 2.0);
    private static readonly SolidColorBrush LanternMetal = FreezeBrush(Color.FromRgb(32, 36, 46));
    private static readonly Pen LanternChainPen = FreezePen(Color.FromRgb(38, 42, 54), 2.2);
    private static readonly Pen LanternFramePen = FreezePen(Color.FromRgb(32, 36, 46), 2.4);

    // Pre-frozen wispy radial smoke brushes at 8 alpha levels (zero per-frame allocations!)
    private static readonly RadialGradientBrush[] SmokePuffBrushes = Enumerable.Range(0, 8)
        .Select(i =>
        {
            double fade = 1.0 - (i / 7.5);
            byte coreA = (byte)Math.Clamp(fade * 112.0, 12, 115);
            byte midA = (byte)Math.Clamp(fade * 52.0, 4, 58);
            return FreezeRadial(
                Color.FromArgb(coreA, 226, 236, 250),
                Color.FromArgb(midA, 206, 220, 240),
                Color.FromArgb(0, 200, 215, 238),
                0.28, 0.64);
        })
        .ToArray();

    private static readonly Color[] BulbColors =
    [
        Color.FromRgb(255, 214, 96),
        Color.FromRgb(255, 98, 114),
        Color.FromRgb(92, 220, 255),
        Color.FromRgb(88, 234, 156)
    ];

    private static readonly SolidColorBrush[] BulbCoreBrushes = BulbColors.Select(FreezeBrush).ToArray();
    private static readonly RadialGradientBrush[] BulbGlowBrushes = BulbColors
        .Select(c => FreezeRadial(Color.FromArgb(145, c.R, c.G, c.B), Color.FromArgb(52, c.R, c.G, c.B), Color.FromArgb(0, c.R, c.G, c.B), 0.22, 0.56))
        .ToArray();

    private readonly (double Nx, double Ny, double Phase, double R)[] _stars;
    private WinterWallpaperScene _scene = WinterWallpaperScene.CabinInForest;
    private double _time;

    public WinterWallpaperRenderer()
    {
        IsHitTestVisible = false;
        var rng = new Random(202612);
        _stars = new (double, double, double, double)[72];
        for (int i = 0; i < _stars.Length; i++)
        {
            _stars[i] = (
                rng.NextDouble(),
                rng.NextDouble() * 0.56,
                rng.NextDouble() * Math.PI * 2.0,
                0.85 + rng.NextDouble() * 1.35);
        }
    }

    public void UpdateFrame(WinterWallpaperScene scene, double elapsedSeconds)
    {
        _scene = scene;
        _time = elapsedSeconds;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth;
        double h = ActualHeight;
        if (w < 40 || h < 40 || _scene == WinterWallpaperScene.None)
            return;

        if (_scene == WinterWallpaperScene.WinterPorch)
            RenderWinterPorchScene(dc, w, h);
        else
            RenderCabinInForestScene(dc, w, h);
    }

    private void RenderCabinInForestScene(DrawingContext dc, double w, double h)
    {
        // 1. Deep starry winter sky
        dc.DrawRectangle(NightSkyBrush, null, new Rect(0, 0, w, h));
        DrawStars(dc, w, h);

        // 2. Luminous Full Moon with smooth radial glow
        double moonX = w * 0.78;
        double moonY = h * 0.19;
        double moonR = Math.Clamp(Math.Min(w, h) * 0.042, 18, 44);
        dc.DrawEllipse(MoonHaloBrush, null, new Point(moonX, moonY), moonR * 3.2, moonR * 3.2);
        dc.DrawEllipse(MoonCoreBrush, null, new Point(moonX, moonY), moonR, moonR);

        // 3. Distant layered snowy hills
        DrawHill(dc, w, h, baseY: h * 0.72, amp: h * 0.08, freq: 1.4, phase: 0.4, DistantHillBrush);
        DrawHill(dc, w, h, baseY: h * 0.78, amp: h * 0.055, freq: 2.1, phase: 2.2, MidHillBrush);

        // 4. Snowy foreground clearing
        double groundY = h * 0.80;
        DrawHill(dc, w, h, baseY: groundY, amp: h * 0.024, freq: 1.8, phase: 1.1, SnowGroundBrush);

        // 5. Snow-blanketed evergreen pine forest flanking the cabin
        double scale = Math.Clamp(h / 720.0, 0.55, 1.85);
        double[] pineFractions = [0.06, 0.13, 0.21, 0.29, 0.71, 0.79, 0.87, 0.94];
        double[] pineSizes = [1.05, 0.84, 1.16, 0.76, 0.78, 1.12, 0.88, 1.02];
        for (int i = 0; i < pineFractions.Length; i++)
        {
            double px = w * pineFractions[i];
            double py = groundY + (i % 2 == 0 ? 4 : -8) * scale;
            DrawSnowyPine(dc, px, py, 78 * scale * pineSizes[i]);
        }

        // 6. Cozy Wooden Cabin centered in clearing
        double cx = w * 0.50;
        double cabinW = 196 * scale;
        double cabinH = 110 * scale;
        double cabinLeft = cx - cabinW * 0.5;
        double cabinBottom = groundY + 12 * scale;
        double cabinTop = cabinBottom - cabinH;

        // Rising wispy animated chimney smoke puffs (drawn behind roof ridge)
        double chimX = cx + cabinW * 0.22;
        double chimTopY = cabinTop - 52 * scale;
        DrawChimneySmoke(dc, chimX + 11 * scale, chimTopY, scale);

        // Stone chimney with snow cap
        dc.DrawRoundedRectangle(ChimneyBrush, null, new Rect(chimX, chimTopY, 22 * scale, 48 * scale), 2, 2);
        dc.DrawRoundedRectangle(RoofSnowBrush, null, new Rect(chimX - 2.5 * scale, chimTopY - 3.5 * scale, 27 * scale, 6.5 * scale), 3, 3);

        // Soft warm golden ambient glow reflected onto the snow in front of the cabin
        dc.DrawEllipse(SnowAmbientGlowBrush, null, new Point(cx, cabinBottom + 10 * scale), cabinW * 0.95, 34 * scale);

        // Log cabin body + horizontal timber plank seams
        dc.DrawRoundedRectangle(CabinWoodBrush, null, new Rect(cabinLeft, cabinTop, cabinW, cabinH), 3, 3);
        for (int row = 1; row < 6; row++)
        {
            double ly = cabinTop + row * (cabinH / 6.0);
            dc.DrawLine(CabinLogPen, new Point(cabinLeft + 2, ly), new Point(cabinLeft + cabinW - 2, ly));
        }

        // Warm glowing cabin windows (left & right) + cozy wooden door in center
        double winW = 39 * scale;
        double winH = 35 * scale;
        double winY = cabinTop + 34 * scale;
        DrawWarmCabinWindow(dc, cabinLeft + 24 * scale, winY, winW, winH, scale);
        DrawWarmCabinWindow(dc, cabinLeft + cabinW - 24 * scale - winW, winY, winW, winH, scale);

        double doorW = 33 * scale;
        double doorH = 57 * scale;
        dc.DrawRoundedRectangle(CabinDoorBrush, WindowFramePen, new Rect(cx - doorW * 0.5, cabinBottom - doorH, doorW, doorH), 3, 3);
        dc.DrawEllipse(WarmWindowBrush, null, new Point(cx + doorW * 0.26, cabinBottom - doorH * 0.45), 2.5 * scale, 2.5 * scale);

        // Pitched gable roof + thick fluffy snow blanket
        double roofOverhang = 25 * scale;
        double roofPeakY = cabinTop - 65 * scale;
        var roof = new StreamGeometry();
        using (var c = roof.Open())
        {
            c.BeginFigure(new Point(cabinLeft - roofOverhang, cabinTop + 6 * scale), true, true);
            c.LineTo(new Point(cx, roofPeakY), true, false);
            c.LineTo(new Point(cabinLeft + cabinW + roofOverhang, cabinTop + 6 * scale), true, false);
        }
        roof.Freeze();
        dc.DrawGeometry(CabinWoodDark, null, roof);

        var roofSnow = new StreamGeometry();
        using (var c = roofSnow.Open())
        {
            c.BeginFigure(new Point(cabinLeft - roofOverhang - 4 * scale, cabinTop + 4 * scale), true, true);
            c.LineTo(new Point(cx, roofPeakY - 6 * scale), true, false);
            c.LineTo(new Point(cabinLeft + cabinW + roofOverhang + 4 * scale, cabinTop + 4 * scale), true, false);
            c.LineTo(new Point(cabinLeft + cabinW + roofOverhang - 8 * scale, cabinTop + 12 * scale), true, false);
            c.LineTo(new Point(cx, roofPeakY + 12 * scale), true, false);
            c.LineTo(new Point(cabinLeft - roofOverhang + 8 * scale, cabinTop + 12 * scale), true, false);
        }
        roofSnow.Freeze();
        dc.DrawGeometry(RoofSnowBrush, null, roofSnow);

        // Twinkling festive garland strung right under the cabin eaves!
        DrawGarlandStrip(dc, cabinLeft - 10 * scale, cabinLeft + cabinW + 10 * scale, cabinTop + 10 * scale, 11, scale);
    }

    private void RenderWinterPorchScene(DrawingContext dc, double w, double h)
    {
        double scale = Math.Clamp(h / 720.0, 0.55, 1.85);

        // 1. Starry night sky
        dc.DrawRectangle(PorchSkyBrush, null, new Rect(0, 0, w, h));
        DrawStars(dc, w, h);

        // 2. Moon with soft radial halo + distant snowy yard pines
        double moonX = w * 0.72;
        double moonY = h * 0.24;
        double moonR = Math.Clamp(Math.Min(w, h) * 0.04, 16, 40);
        dc.DrawEllipse(MoonHaloBrush, null, new Point(moonX, moonY), moonR * 3.1, moonR * 3.1);
        dc.DrawEllipse(MoonCoreBrush, null, new Point(moonX, moonY), moonR, moonR);

        double yardY = h * 0.74;
        DrawHill(dc, w, h, yardY, h * 0.04, 1.9, 0.7, SnowGroundBrush);
        DrawSnowyPine(dc, w * 0.55, yardY + 4 * scale, 102 * scale);
        DrawSnowyPine(dc, w * 0.67, yardY - 6 * scale, 80 * scale);
        DrawSnowyPine(dc, w * 0.82, yardY + 8 * scale, 114 * scale);

        // 3. Left cabin timber wall with log seams + big cozy glowing window
        double wallW = w * 0.30;
        dc.DrawRectangle(CabinWoodBrush, null, new Rect(0, 0, wallW, h));
        for (double wy = 56 * scale; wy < h; wy += 36 * scale)
        {
            dc.DrawLine(PorchLogPen, new Point(0, wy), new Point(wallW, wy));
        }

        double winW = Math.Min(wallW * 0.64, 180 * scale);
        double winH = 148 * scale;
        DrawWarmCabinWindow(dc, wallW * 0.18, h * 0.34, winW, winH, scale * 1.25);

        // 4. Right wooden porch post + top porch eaves beam with thick snow
        double postW = 28 * scale;
        double postX = w * 0.89;
        dc.DrawRectangle(CabinWoodDark, PorchWoodPen, new Rect(postX, 0, postW, h));

        double eaveH = 52 * scale;
        dc.DrawRectangle(CabinWoodDark, null, new Rect(0, 0, w, eaveH));
        dc.DrawRoundedRectangle(RoofSnowBrush, null, new Rect(-8, eaveH - 12 * scale, w + 16, 16 * scale), 6, 6);

        // 5. Festive garland draped across the porch eaves!
        DrawGarlandStrip(dc, wallW - 10, postX + 10, eaveH + 7 * scale, 16, scale * 1.15);

        // 6. Gently swaying hanging brass porch lantern with smooth radial amber glow!
        double sway = Math.Sin(_time * 1.45) * 6.0 * scale;
        double lx = w * 0.48;
        double chainTop = eaveH + 2 * scale;
        double ly = chainTop + 56 * scale;
        dc.DrawLine(LanternChainPen, new Point(lx, chainTop), new Point(lx + sway, ly));
        dc.DrawEllipse(LanternGlowBrush, null, new Point(lx + sway, ly + 17 * scale), 120 * scale, 120 * scale);
        dc.DrawRoundedRectangle(LanternMetal, null, new Rect(lx + sway - 14 * scale, ly, 28 * scale, 6 * scale), 2, 2);
        dc.DrawRoundedRectangle(WarmWindowGlassBrush, LanternFramePen, new Rect(lx + sway - 11 * scale, ly + 5 * scale, 22 * scale, 24 * scale), 3, 3);
        dc.DrawRoundedRectangle(LanternMetal, null, new Rect(lx + sway - 13 * scale, ly + 28 * scale, 26 * scale, 5 * scale), 2, 2);

        // 7. Foreground snowy wooden porch railing
        double railTop = h * 0.78;
        dc.DrawRectangle(CabinWoodDark, null, new Rect(wallW - 4, railTop, w - wallW + 4, 14 * scale));
        dc.DrawRoundedRectangle(RoofSnowBrush, null, new Rect(wallW - 4, railTop - 7 * scale, w - wallW + 4, 10 * scale), 4, 4);
        for (double bx = wallW + 24 * scale; bx < postX; bx += 42 * scale)
        {
            dc.DrawRectangle(CabinWoodBrush, null, new Rect(bx, railTop + 12 * scale, 12 * scale, h - railTop));
        }
    }

    private void DrawStars(DrawingContext dc, double w, double h)
    {
        for (int i = 0; i < _stars.Length; i++)
        {
            var (nx, ny, phase, r) = _stars[i];
            double pulse = 0.55 + 0.45 * Math.Sin(_time * 1.9 + phase);
            double rad = r * (0.7 + pulse * 0.45);
            dc.DrawEllipse(StarBrush, null, new Point(nx * w, ny * h), rad, rad);
        }
    }

    private static void DrawHill(DrawingContext dc, double w, double h, double baseY, double amp, double freq, double phase, Brush brush)
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(new Point(0, h), true, true);
            for (int i = 0; i <= 32; i++)
            {
                double x = (i / 32.0) * w;
                double y = baseY - Math.Sin((i / 32.0) * Math.PI * freq + phase) * amp;
                c.LineTo(new Point(x, y), false, true);
            }
            c.LineTo(new Point(w, h), false, false);
        }
        g.Freeze();
        dc.DrawGeometry(brush, null, g);
    }

    private static void DrawSnowyPine(DrawingContext dc, double cx, double baseY, double height)
    {
        double trunkW = height * 0.14;
        dc.DrawRectangle(CabinWoodDark, null, new Rect(cx - trunkW * 0.5, baseY - height * 0.16, trunkW, height * 0.18));

        for (int tier = 0; tier < 3; tier++)
        {
            double tierBottom = baseY - height * (0.14 + tier * 0.25);
            double tierTop = tierBottom - height * (0.40 - tier * 0.045);
            double halfW = height * (0.37 - tier * 0.075);

            var tri = new StreamGeometry();
            using (var c = tri.Open())
            {
                c.BeginFigure(new Point(cx, tierTop), true, true);
                c.LineTo(new Point(cx + halfW, tierBottom), false, false);
                c.LineTo(new Point(cx - halfW, tierBottom), false, false);
            }
            tri.Freeze();
            dc.DrawGeometry(PineDarkBrush, null, tri);

            // Lush fluffy snow mantle draped on each pine tier (visible even under upper tiers!)
            var snowCap = new StreamGeometry();
            using (var c = snowCap.Open())
            {
                double snowFrac = tier == 2 ? 0.52 : 0.44;
                double snowDrop = (tierBottom - tierTop) * snowFrac;
                double snowHalfW = halfW * snowFrac;
                c.BeginFigure(new Point(cx, tierTop), true, true);
                c.LineTo(new Point(cx + snowHalfW, tierTop + snowDrop), false, false);
                c.LineTo(new Point(cx + snowHalfW * 0.42, tierTop + snowDrop * 0.78), false, false);
                c.LineTo(new Point(cx, tierTop + snowDrop * 0.96), false, false);
                c.LineTo(new Point(cx - snowHalfW * 0.42, tierTop + snowDrop * 0.78), false, false);
                c.LineTo(new Point(cx - snowHalfW, tierTop + snowDrop), false, false);
            }
            snowCap.Freeze();
            dc.DrawGeometry(PineSnowBrush, null, snowCap);

            // Subtle bright snow dusting along outer branch tips
            double edgeY = tierBottom - (tierBottom - tierTop) * 0.12;
            dc.DrawEllipse(PineSnowBrush, null, new Point(cx - halfW * 0.72, edgeY), halfW * 0.24, Math.Max(2.0, height * 0.032));
            dc.DrawEllipse(PineSnowBrush, null, new Point(cx + halfW * 0.72, edgeY), halfW * 0.24, Math.Max(2.0, height * 0.032));
        }
    }

    private static void DrawWarmCabinWindow(DrawingContext dc, double x, double y, double w, double h, double scale)
    {
        double cx = x + w * 0.5;
        double cy = y + h * 0.5;
        // Single seamless radial light halo — zero hard concentric rings!
        dc.DrawEllipse(WarmWindowGlowBrush, null, new Point(cx, cy), w * 1.45, h * 1.45);
        dc.DrawRoundedRectangle(WarmWindowGlassBrush, WindowFramePen, new Rect(x, y, w, h), 2.5, 2.5);
        dc.DrawLine(WindowFramePen, new Point(cx, y), new Point(cx, y + h));
        dc.DrawLine(WindowFramePen, new Point(x, cy), new Point(x + w, cy));
        dc.DrawRoundedRectangle(RoofSnowBrush, null, new Rect(x - 3 * scale, y + h - 1 * scale, w + 6 * scale, 5 * scale), 2, 2);
    }

    private void DrawChimneySmoke(DrawingContext dc, double startX, double startY, double scale)
    {
        for (int i = 0; i < 8; i++)
        {
            double phase = ((_time * 0.34) + i / 8.0) % 1.0;
            double sx = startX + phase * 62 * scale + Math.Sin(phase * 5.5 + i * 1.1) * 8 * scale;
            double sy = startY - phase * 102 * scale;
            double rx = (8.0 + phase * 26.0) * scale;
            double ry = (6.5 + phase * 18.0) * scale;
            int brushIdx = Math.Clamp((int)(phase * (SmokePuffBrushes.Length - 1)), 0, SmokePuffBrushes.Length - 1);
            dc.DrawEllipse(SmokePuffBrushes[brushIdx], null, new Point(sx, sy), rx, ry);
        }
    }

    private void DrawGarlandStrip(DrawingContext dc, double startX, double endX, double y, int count, double scale)
    {
        if (count < 2 || endX <= startX) return;
        for (int i = 0; i < count; i++)
        {
            double u = (double)i / (count - 1);
            double x = startX + u * (endX - startX);
            double sag = Math.Sin(u * Math.PI * 3.0) * 3.5 * scale;
            double pulse = 0.45 + 0.55 * (0.5 + 0.5 * Math.Sin(_time * 3.2 + i * 1.4));
            double glowR = (8.0 + pulse * 6.5) * scale;
            double coreR = (2.1 + pulse * 0.8) * scale;

            dc.DrawEllipse(BulbGlowBrushes[i % BulbGlowBrushes.Length], null, new Point(x, y + sag), glowR, glowR);
            dc.DrawEllipse(BulbCoreBrushes[i % BulbCoreBrushes.Length], null, new Point(x, y + sag), coreR, coreR);
        }
    }

    private static SolidColorBrush FreezeBrush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static LinearGradientBrush FreezeLinear(Color c1, Color c2, Point p1, Point p2)
    {
        var b = new LinearGradientBrush(c1, c2, p1, p2);
        b.Freeze();
        return b;
    }

    private static RadialGradientBrush FreezeRadial(Color center, Color mid, Color edge, double midOffset, double fadeOffset)
    {
        var g = new RadialGradientBrush();
        g.GradientStops.Add(new GradientStop(center, 0.0));
        g.GradientStops.Add(new GradientStop(mid, midOffset));
        g.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(mid.A / 3), edge.R, edge.G, edge.B), fadeOffset));
        g.GradientStops.Add(new GradientStop(edge, 1.0));
        g.Freeze();
        return g;
    }

    private static Pen FreezePen(Color c, double thickness)
    {
        var p = new Pen(FreezeBrush(c), thickness);
        p.Freeze();
        return p;
    }
}
