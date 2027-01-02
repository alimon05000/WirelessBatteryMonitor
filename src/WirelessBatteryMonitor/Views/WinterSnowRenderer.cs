using WirelessBatteryMonitor.Localization;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Services.Winter;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using FlowDirection = System.Windows.FlowDirection;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;

namespace WirelessBatteryMonitor.Views;

/// <summary>
/// Single-pass hardware-accelerated WPF DrawingContext renderer for Winter Desktop Mode:
/// fluffy snowdrifts on open windows &amp; taskbar, festive glowing window garlands, snowmen,
/// all 5 animated snowplow cleaners (including custom background-removed user photo),
/// and parallax snowflakes + brush/plow snow spray. Uses pre-frozen brushes/pens for zero GC churn.
/// </summary>
public sealed class WinterSnowRenderer : FrameworkElement
{
    private static readonly SolidColorBrush SnowFillBrush = FreezeBrush(Color.FromArgb(248, 246, 251, 255));
    private static readonly SolidColorBrush SnowShadowBrush = FreezeBrush(Color.FromArgb(85, 148, 178, 214));
    private static readonly Pen SnowShadowPen = FreezePen(Color.FromArgb(85, 148, 178, 214), 2.2);
    private static readonly Pen SnowEdgePen = FreezePen(Color.FromArgb(145, 200, 222, 248), 1.1);
    private static readonly Pen GarlandWirePen = FreezePen(Color.FromArgb(165, 36, 46, 62), 1.4);

    // Pre-frozen smoke puff brush
    private static readonly RadialGradientBrush SmokePuffBrush = FreezeRadial(
        Color.FromArgb(120, 228, 236, 246), Color.FromArgb(42, 214, 224, 238), Color.FromArgb(0, 210, 220, 235));

    // Garland bulb palette (warm gold, festive red, cyan, emerald, lavender)
    private static readonly Color[] GarlandColors =
    [
        Color.FromRgb(255, 212, 90),
        Color.FromRgb(255, 92, 108),
        Color.FromRgb(84, 218, 255),
        Color.FromRgb(78, 232, 148),
        Color.FromRgb(204, 134, 255)
    ];

    private static readonly SolidColorBrush[] GarlandCoreBrushes = GarlandColors.Select(c => FreezeBrush(c)).ToArray();
    private static readonly RadialGradientBrush[] GarlandGlowBrushes = GarlandColors
        .Select(c => FreezeRadial(Color.FromArgb(150, c.R, c.G, c.B), Color.FromArgb(52, c.R, c.G, c.B), Color.FromArgb(0, c.R, c.G, c.B)))
        .ToArray();
    private static readonly SolidColorBrush WarmBulbCore = FreezeBrush(Color.FromRgb(255, 228, 146));
    private static readonly RadialGradientBrush WarmBulbGlow = FreezeRadial(
        Color.FromArgb(158, 255, 206, 98), Color.FromArgb(54, 255, 188, 76), Color.FromArgb(0, 255, 188, 76));

    // Snowman palette
    private static readonly SolidColorBrush CoalBrush = FreezeBrush(Color.FromRgb(30, 36, 48));
    private static readonly SolidColorBrush CarrotBrush = FreezeBrush(Color.FromRgb(249, 115, 22));
    private static readonly Pen TwigPen = FreezePen(Color.FromRgb(107, 68, 35), 1.6);
    private static readonly SolidColorBrush[] ScarfBrushes =
    [
        FreezeBrush(Color.FromRgb(239, 68, 68)),
        FreezeBrush(Color.FromRgb(56, 189, 248)),
        FreezeBrush(Color.FromRgb(16, 185, 129))
    ];

    // Snowplow shared brushes & pens (100% pre-frozen — zero per-frame allocations!)
    private static readonly SolidColorBrush TractorRed = FreezeBrush(Color.FromRgb(225, 58, 48));
    private static readonly SolidColorBrush TractorDarkRed = FreezeBrush(Color.FromRgb(168, 36, 30));
    private static readonly SolidColorBrush RetroTeal = FreezeBrush(Color.FromRgb(32, 148, 138));
    private static readonly SolidColorBrush RetroAmber = FreezeBrush(Color.FromRgb(234, 158, 44));
    private static readonly SolidColorBrush SnowmobileCyan = FreezeBrush(Color.FromRgb(14, 165, 233));
    private static readonly SolidColorBrush SnowmobileNavy = FreezeBrush(Color.FromRgb(22, 34, 54));
    private static readonly SolidColorBrush SnowmobileStripe = FreezeBrush(Color.FromRgb(244, 63, 94));
    private static readonly SolidColorBrush CabGlass = FreezeBrush(Color.FromArgb(220, 255, 232, 156));
    private static readonly SolidColorBrush TireBlack = FreezeBrush(Color.FromRgb(28, 32, 40));
    private static readonly SolidColorBrush RimYellow = FreezeBrush(Color.FromRgb(245, 196, 62));
    private static readonly SolidColorBrush BladeSteel = FreezeBrush(Color.FromRgb(203, 213, 225));
    private static readonly Pen BladeEdgePen = FreezePen(Color.FromRgb(100, 116, 139), 1.6);
    private static readonly Pen WheelSpokePen = FreezePen(Color.FromRgb(28, 32, 40), 1.8);
    private static readonly Pen SkiMainPen = FreezePen(Color.FromRgb(22, 34, 54), 3.2);
    private static readonly Pen SkiTipPen = FreezePen(Color.FromRgb(22, 34, 54), 2.8);
    private static readonly Pen WindshieldPen = FreezePen(Color.FromArgb(215, 186, 230, 253), 3.2);
    private static readonly Pen FlipperPen = FreezePen(Color.FromRgb(26, 34, 48), 4.2);
    private static readonly LinearGradientBrush HeadlightGlow = FreezeLinear(
        Color.FromArgb(128, 255, 244, 178), Color.FromArgb(0, 255, 240, 160), new Point(0, 0.5), new Point(1, 0.5));
    private static readonly SolidColorBrush PenguinBody = FreezeBrush(Color.FromRgb(26, 34, 48));
    private static readonly SolidColorBrush PenguinBelly = FreezeBrush(Color.FromRgb(244, 248, 255));
    private static readonly SolidColorBrush PenguinBeak = FreezeBrush(Color.FromRgb(251, 146, 60));
    private static readonly SolidColorBrush PenguinHat = FreezeBrush(Color.FromRgb(59, 130, 246));

    // Snowball, Mitten, Shovel, Snap Ring & Clear-All Wave brushes (100% pre-frozen!)
    private static readonly RadialGradientBrush SnowballSphereBrush = FreezeSnowballSphere();
    private static readonly SolidColorBrush SnowballSpeckBrush = FreezeBrush(Color.FromArgb(125, 168, 198, 232));
    private static readonly Pen SnowballRimPen = FreezePen(Color.FromArgb(165, 178, 206, 238), 1.15);
    private static readonly Pen SnapCyanPen = FreezeDashedPen(Color.FromArgb(225, 56, 210, 255), 2.0);
    private static readonly Pen SnapGoldPen = FreezeDashedPen(Color.FromArgb(245, 255, 214, 88), 2.2);
    private static readonly SolidColorBrush SnapCyanFill = FreezeBrush(Color.FromArgb(44, 56, 210, 255));
    private static readonly SolidColorBrush SnapGoldFill = FreezeBrush(Color.FromArgb(56, 255, 214, 88));

    private static readonly SolidColorBrush MittenRedBrush = FreezeBrush(Color.FromRgb(220, 56, 66));
    private static readonly SolidColorBrush MittenDarkRedBrush = FreezeBrush(Color.FromRgb(166, 32, 42));
    private static readonly SolidColorBrush MittenCuffBrush = FreezeBrush(Color.FromRgb(246, 249, 255));
    private static readonly Pen MittenOutlinePen = FreezePen(Color.FromRgb(128, 24, 34), 1.4);
    private static readonly Pen MittenStitchPen = FreezePen(Color.FromArgb(215, 255, 255, 255), 1.2);

    private static readonly SolidColorBrush ShovelWoodBrush = FreezeBrush(Color.FromRgb(162, 108, 62));
    private static readonly Pen ShovelHandlePen = FreezePen(Color.FromRgb(118, 72, 36), 1.4);
    private static readonly LinearGradientBrush ShovelBladeBrush = FreezeLinear(
        Color.FromRgb(124, 198, 248), Color.FromRgb(42, 122, 196), new Point(0, 0), new Point(1, 1));
    private static readonly Pen ShovelBladePen = FreezePen(Color.FromRgb(28, 84, 144), 1.6);
    private static readonly Pen ShovelHighlightPen = FreezePen(Color.FromArgb(210, 236, 248, 255), 1.8);

    private static readonly LinearGradientBrush ClearWaveBrush = FreezeClearWave();
    private static readonly SolidColorBrush SculptBannerBg = FreezeBrush(Color.FromArgb(212, 16, 24, 44));
    private static readonly Pen SculptBannerBorder = FreezePen(Color.FromArgb(165, 96, 186, 255), 1.2);
    private static readonly Typeface UiTypeface = new("Segoe UI");
    private static readonly FormattedText SculptHintText = BuildSculptHintText();

    private sealed record DriftSegmentCache(Point ShadowA, Point ShadowB, StreamGeometry Geom);
    private sealed class SurfaceDriftCache
    {
        public long Version;
        public List<DriftSegmentCache> Segments { get; } = new();
    }

    private sealed class GarlandWireCache
    {
        public double Left;
        public double Top;
        public double Right;
        public long OcclusionHash;
        public StreamGeometry? Wire;
    }

    private WinterSnowEngine? _engine;
    private WinterDesktopSettings _settings = new();
    private BitmapSource? _customPlowSprite;

    // Pre-baked frozen soft snow-orb sprites (textured quads -> silky 60+ FPS on GPU with minimal CPU cost!)
    private BitmapSource? _flakeFarSprite;
    private BitmapSource? _flakeMidSprite;
    private BitmapSource? _flakeNearSprite;

    // Cached frozen desktop clip geometry (FullScreen \ Union(OpenWindows)) — rebuilt ONLY when windows move!
    private Geometry? _cachedDesktopClip;
    private long _cachedClipVersion = -1;

    // Cached frozen StreamGeometry for snowdrifts & garland wires — eliminates ~600 Bezier allocations/sec!
    private readonly Dictionary<long, SurfaceDriftCache> _driftCache = new();
    private readonly Dictionary<long, GarlandWireCache> _garlandCache = new();

    public WinterSnowRenderer()
    {
        IsHitTestVisible = false;
        SnapsToDevicePixels = false;
    }

    public void Attach(WinterSnowEngine engine, WinterDesktopSettings settings, BitmapSource? customPlowSprite)
    {
        _engine = engine;
        _settings = settings;
        _customPlowSprite = customPlowSprite;
        _cachedClipVersion = -1;
        InvalidateVisual();
    }

    public void UpdateCustomSprite(BitmapSource? sprite)
    {
        _customPlowSprite = sprite;
    }

    private void EnsureFlakeSprites()
    {
        if (_flakeFarSprite is not null)
            return;

        _flakeFarSprite = BakeSnowflakeSprite(Color.FromArgb(155, 232, 244, 255), Color.FromArgb(48, 224, 240, 255));
        _flakeMidSprite = BakeSnowflakeSprite(Color.FromArgb(215, 244, 251, 255), Color.FromArgb(75, 235, 247, 255));
        _flakeNearSprite = BakeSnowflakeSprite(Color.FromArgb(248, 255, 255, 255), Color.FromArgb(95, 240, 249, 255));
    }

    private static BitmapSource BakeSnowflakeSprite(Color coreColor, Color haloColor)
    {
        const int size = 16;
        var brush = new RadialGradientBrush
        {
            GradientOrigin = new Point(0.5, 0.5),
            Center = new Point(0.5, 0.5),
            RadiusX = 0.5,
            RadiusY = 0.5
        };
        brush.GradientStops.Add(new GradientStop(coreColor, 0.0));
        brush.GradientStops.Add(new GradientStop(coreColor, 0.48));
        brush.GradientStops.Add(new GradientStop(haloColor, 0.78));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0, coreColor.R, coreColor.G, coreColor.B), 1.0));
        brush.Freeze();

        var dv = new DrawingVisual();
        using (var ctx = dv.RenderOpen())
        {
            ctx.DrawEllipse(brush, null, new Point(size * 0.5, size * 0.5), size * 0.5, size * 0.5);
        }

        var rtb = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();
        return rtb;
    }

    private Geometry? GetDesktopSnowClip(WinterSnowEngine engine)
    {
        if (engine.OcclusionVersion == _cachedClipVersion)
            return _cachedDesktopClip;

        _cachedClipVersion = engine.OcclusionVersion;
        var windows = engine.OccludingWindows;
        if (windows.Count == 0)
        {
            _cachedDesktopClip = null;
            return null;
        }

        Geometry clip = new RectangleGeometry(new Rect(0, 0, engine.ScreenWidth, engine.ScreenHeight));
        for (int i = 0; i < windows.Count; i++)
        {
            var r = windows[i];
            double x1 = Math.Max(0, r.Left);
            double y1 = Math.Max(0, r.Top + 1.0); // Leave 1px top rim unclipped so flakes seamlessly enter window snowdrifts
            double x2 = Math.Min(engine.ScreenWidth, r.Right);
            double y2 = Math.Min(engine.ScreenHeight, r.Bottom);
            if (x2 > x1 && y2 > y1)
            {
                clip = Geometry.Combine(clip, new RectangleGeometry(new Rect(x1, y1, x2 - x1, y2 - y1)), GeometryCombineMode.Exclude, null);
            }
        }
        clip.Freeze();
        _cachedDesktopClip = clip;
        return _cachedDesktopClip;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var engine = _engine;
        if (engine is null)
            return;

        EnsureFlakeSprites();
        double t = engine.ElapsedTime;

        // 1. ALL falling snowflakes (far, mid, near) & cascading snow avalanches — STRICTLY CLIPPED BEHIND OPEN WINDOWS!
        //    Snow never flies across open user apps, yet smoothly enters window top snowdrifts & taskbar snowbanks.
        var desktopClip = GetDesktopSnowClip(engine);
        if (desktopClip is not null)
            dc.PushClip(desktopClip);

        var flakes = engine.ActiveFlakes;
        for (int i = 0; i < flakes.Length; i++)
        {
            ref readonly var f = ref flakes[i];
            double spriteR = f.Radius * 1.25;
            if (engine.IsFlakeFullyOccluded(f.X, f.Y, spriteR))
                continue;

            var sprite = f.Layer switch
            {
                0 => _flakeFarSprite!,
                1 => _flakeMidSprite!,
                _ => _flakeNearSprite!
            };
            double size = spriteR * 2.0;
            dc.DrawImage(sprite, new Rect(f.X - spriteR, f.Y - spriteR, size, size));
        }

        // Falling snow avalanche clumps shed when hiding/minimizing windows -> fall behind remaining foreground windows onto taskbar!
        var clumps = engine.FallingClumps;
        for (int i = 0; i < clumps.Length; i++)
        {
            ref readonly var c = ref clumps[i];
            if (!c.Active) continue;
            if (engine.IsFlakeFullyOccluded(c.X, c.Y, c.Radius + 1.0)) continue;
            dc.DrawEllipse(SnowFillBrush, SnowEdgePen, new Point(c.X, c.Y), c.Radius, c.Radius * 0.92);
        }

        if (desktopClip is not null)
            dc.Pop();

        // 2. Window top-edge snowdrifts & festive garlands (drawn bottom-to-top Z-order, cached StreamGeometry!)
        var windows = engine.WindowSurfaces;
        if (_driftCache.Count > 28)
            _driftCache.Clear();
        if (_garlandCache.Count > 28)
            _garlandCache.Clear();

        for (int i = windows.Count - 1; i >= 0; i--)
        {
            var surf = windows[i];
            if (_settings.EnableGarlands)
                DrawWindowGarland(dc, surf, _settings.GarlandStyle, t);
            if (_settings.AccumulateOnWindows)
                DrawSnowdriftSurface(dc, surf);
        }

        // 3. Window & taskbar snowmen
        var snowmen = engine.Snowmen;
        for (int i = 0; i < snowmen.Count; i++)
        {
            var sm = snowmen[i];
            var surf = engine.ResolveSurface(sm.SurfaceKey);
            if (surf is not null)
                DrawSnowman(dc, surf, sm);
        }

        // 4. Bottom Taskbar snowbank
        if (_settings.AccumulateOnWindows)
            DrawSnowdriftSurface(dc, engine.TaskbarSurface);

        // 4.5. Physical Snowballs (resting, rolling, 2-ball stacks) & magnetic stacking hint!
        var snowballs = engine.Snowballs;
        for (int i = 0; i < snowballs.Count; i++)
        {
            var sb = snowballs[i];
            if (!sb.IsHeld)
                DrawSnowball(dc, sb);
        }

        if (engine.SnapTargetSnowball is not null && engine.ActiveHeldSnowball is not null)
        {
            DrawSnapTargetHint(dc, engine.SnapTargetSnowball, engine.ActiveHeldSnowball, t);
        }

        if (engine.ActiveHeldSnowball is not null)
        {
            DrawSnowball(dc, engine.ActiveHeldSnowball);
        }

        // 5. Animated Snowplow vehicle clearing bottom snowbank
        if (_settings.EnableSnowplow && engine.Plow.IsActive)
            DrawSnowplow(dc, engine.Plow, engine.TaskbarTopY, _settings.PlowVehicle);

        // 5.5. Sparkling full-screen clear wave ("Убрать всё сразу")
        if (engine.ClearWaveProgress >= 0)
            DrawClearWave(dc, engine.ClearWaveProgress, engine.ScreenWidth, engine.ScreenHeight);

        // 6. Flying brushed snow spray & tractor smoke puffs
        var bursts = engine.BurstParticles;
        for (int i = 0; i < bursts.Length; i++)
        {
            ref readonly var p = ref bursts[i];
            if (!p.Active || p.Life <= 0.02) continue;

            double r = p.Radius * (p.IsSmoke ? 1.0 : Math.Clamp(p.Life + 0.25, 0.3, 1.0));
            if (p.IsSmoke)
                dc.DrawEllipse(SmokePuffBrush, null, new Point(p.X, p.Y), r, r);
            else
                dc.DrawImage(_flakeNearSprite!, new Rect(p.X - r * 1.2, p.Y - r * 1.2, r * 2.4, r * 2.4));
        }

        // 7. Animated Cursor Tool visual (Варежка / Лопата — appears cleanly near snowdrifts!)
        if (engine.CursorVisualAlpha > 0.04)
        {
            DrawCursorToolVisual(dc, engine, _settings.CursorTool);
        }

        // 8. Compact interactive Snowball Sculpting hint pill (only when Snowball tool is active!)
        if (_settings.CursorTool == WinterCursorTool.Snowball)
        {
            DrawSnowballModeBanner(dc, engine.ScreenWidth);
        }
    }

    private void DrawSnowdriftSurface(DrawingContext dc, SnowdriftSurface surf)
    {
        int n = surf.BinCount;
        if (n < 2) return;

        if (!_driftCache.TryGetValue(surf.HandleKey, out var cache) || cache.Version != surf.GeometryVersion)
        {
            cache ??= new SurfaceDriftCache();
            cache.Version = surf.GeometryVersion;
            cache.Segments.Clear();

            int segStart = -1;
            for (int i = 0; i <= n; i++)
            {
                bool hasSnow = i < n && !surf.Occluded[i] && surf.Heights[i] > 0.6f;
                if (hasSnow && segStart < 0)
                {
                    segStart = i;
                }
                else if (!hasSnow && segStart >= 0)
                {
                    cache.Segments.Add(BuildDriftSegment(surf, segStart, i - 1));
                    segStart = -1;
                }
            }

            _driftCache[surf.HandleKey] = cache;
        }

        var segments = cache.Segments;
        for (int i = 0; i < segments.Count; i++)
        {
            var seg = segments[i];
            // Subtle icy underside shadow so white snow pops cleanly on bright light-theme windows too!
            dc.DrawLine(SnowShadowPen, seg.ShadowA, seg.ShadowB);
            dc.DrawGeometry(SnowFillBrush, SnowEdgePen, seg.Geom);
        }
    }

    private static DriftSegmentCache BuildDriftSegment(SnowdriftSurface surf, int startBin, int endBin)
    {
        double baseY = surf.Top + (surf.IsTaskbar ? 2.0 : 1.0);
        double x0 = surf.Left + startBin * SnowdriftSurface.BinWidthPx;
        double xEnd = Math.Min(surf.Right, surf.Left + (endBin + 1) * SnowdriftSurface.BinWidthPx);

        var geom = new StreamGeometry();
        using (var ctx = geom.Open())
        {
            ctx.BeginFigure(new Point(x0, baseY), isFilled: true, isClosed: true);

            double prevX = x0;
            double prevY = baseY - surf.Heights[startBin] * 0.55;
            ctx.LineTo(new Point(prevX, prevY), isStroked: true, isSmoothJoin: true);

            for (int b = startBin; b <= endBin; b++)
            {
                double bx = surf.BinToWorldX(b);
                double by = baseY - surf.Heights[b];
                double midX = (prevX + bx) * 0.5;
                double midY = (prevY + by) * 0.5;
                ctx.QuadraticBezierTo(new Point(prevX, prevY), new Point(midX, midY), isStroked: true, isSmoothJoin: true);
                prevX = bx;
                prevY = by;
            }

            ctx.LineTo(new Point(xEnd, baseY - surf.Heights[endBin] * 0.45), isStroked: true, isSmoothJoin: true);
            ctx.LineTo(new Point(xEnd, baseY), isStroked: false, isSmoothJoin: false);
        }
        geom.Freeze();

        return new DriftSegmentCache(new Point(x0, baseY + 0.5), new Point(xEnd, baseY + 0.5), geom);
    }

    private void DrawWindowGarland(DrawingContext dc, SnowdriftSurface surf, GarlandMode mode, double t)
    {
        if (surf.Width < 160)
            return;

        const double bulbSpacing = 22.0;
        double startX = surf.Left + 14;
        double endX = surf.Right - 14;
        if (endX <= startX + 30)
            return;

        // Cached draped wire geometry (rebuilt ONLY when window bounds or occlusion change!)
        if (!_garlandCache.TryGetValue(surf.HandleKey, out var wireCache) ||
            Math.Abs(wireCache.Left - surf.Left) > 0.5 ||
            Math.Abs(wireCache.Top - surf.Top) > 0.5 ||
            Math.Abs(wireCache.Right - surf.Right) > 0.5 ||
            wireCache.OcclusionHash != surf.OcclusionHash)
        {
            var wireGeom = new StreamGeometry();
            using (var ctx = wireGeom.Open())
            {
                bool started = false;
                double prevX = startX;
                double prevY = surf.Top + 2.5;
                int idx = 0;

                for (double x = startX; x <= endX; x += bulbSpacing, idx++)
                {
                    int bin = surf.WorldXToBin(x);
                    if (bin < 0 || surf.Occluded[bin])
                    {
                        started = false;
                        continue;
                    }

                    double sag = (idx % 2 == 0) ? 2.2 : 5.6;
                    double y = surf.Top + sag;

                    if (!started)
                    {
                        ctx.BeginFigure(new Point(x, y), isFilled: false, isClosed: false);
                        started = true;
                    }
                    else
                    {
                        double midX = (prevX + x) * 0.5;
                        double midY = Math.Max(prevY, y) + 2.2;
                        ctx.QuadraticBezierTo(new Point(midX, midY), new Point(x, y), isStroked: true, isSmoothJoin: true);
                    }
                    prevX = x;
                    prevY = y;
                }
            }
            wireGeom.Freeze();

            wireCache ??= new GarlandWireCache();
            wireCache.Left = surf.Left;
            wireCache.Top = surf.Top;
            wireCache.Right = surf.Right;
            wireCache.OcclusionHash = surf.OcclusionHash;
            wireCache.Wire = wireGeom;
            _garlandCache[surf.HandleKey] = wireCache;
        }

        if (wireCache.Wire is not null)
            dc.DrawGeometry(null, GarlandWirePen, wireCache.Wire);

        // Draw glowing LED bulbs along the wire
        int bulbIdx = 0;
        for (double x = startX; x <= endX; x += bulbSpacing, bulbIdx++)
        {
            int bin = surf.WorldXToBin(x);
            if (bin < 0 || surf.Occluded[bin])
                continue;

            double sag = (bulbIdx % 2 == 0) ? 2.2 : 5.6;
            double y = surf.Top + sag + 2.2;

            double brightness = mode switch
            {
                GarlandMode.Wave => 0.45 + 0.55 * (0.5 + 0.5 * Math.Sin(t * 4.2 - bulbIdx * 0.65)),
                GarlandMode.WarmGlow => 0.78 + 0.22 * Math.Sin(t * 2.1 + bulbIdx * 0.8),
                _ => 0.38 + 0.62 * (0.5 + 0.5 * Math.Sin(t * 3.4 + bulbIdx * 1.93))
            };

            Brush core = mode == GarlandMode.WarmGlow
                ? WarmBulbCore
                : GarlandCoreBrushes[bulbIdx % GarlandCoreBrushes.Length];
            Brush glow = mode == GarlandMode.WarmGlow
                ? WarmBulbGlow
                : GarlandGlowBrushes[bulbIdx % GarlandGlowBrushes.Length];

            double glowR = 8.5 + brightness * 7.5;
            double bulbR = 2.3 + brightness * 0.9;

            dc.DrawEllipse(glow, null, new Point(x, y), glowR, glowR);
            dc.DrawEllipse(core, null, new Point(x, y), bulbR, bulbR);
        }
    }

    private static void DrawSnowman(DrawingContext dc, SnowdriftSurface surf, WindowSnowman sm)
    {
        double x = surf.Left + sm.RelativeX;
        int bin = surf.WorldXToBin(x);
        if (bin >= 0 && surf.Occluded[bin])
            return;

        double driftH = bin >= 0 ? Math.Min(surf.Heights[bin], 8.0) : 0;
        double baseY = surf.Top - driftH * 0.4;
        double s = sm.Scale * Math.Clamp(sm.SpawnProgress, 0.1, 1.0);

        double rBottom = 10.5 * s;
        double rMid = 7.8 * s;
        double rHead = 5.8 * s;

        var pBottom = new Point(x, baseY - rBottom + 2 * s);
        var pMid = new Point(x, pBottom.Y - rBottom - rMid * 0.68);
        var pHead = new Point(x, pMid.Y - rMid - rHead * 0.68);

        // Twig arms
        dc.DrawLine(TwigPen, new Point(pMid.X - rMid * 0.85, pMid.Y - 1 * s), new Point(pMid.X - rMid * 2.0, pMid.Y - 6 * s));
        dc.DrawLine(TwigPen, new Point(pMid.X + rMid * 0.85, pMid.Y - 1 * s), new Point(pMid.X + rMid * 2.0, pMid.Y - 5 * s));

        // 3 snowballs
        dc.DrawEllipse(SnowFillBrush, SnowEdgePen, pBottom, rBottom, rBottom * 0.92);
        dc.DrawEllipse(SnowFillBrush, SnowEdgePen, pMid, rMid, rMid * 0.94);
        dc.DrawEllipse(SnowFillBrush, SnowEdgePen, pHead, rHead, rHead);

        // Scarf
        var scarf = ScarfBrushes[sm.ScarfVariant % ScarfBrushes.Length];
        double neckY = pHead.Y + rHead * 0.78;
        dc.DrawRoundedRectangle(scarf, null, new Rect(x - rHead * 0.95, neckY - 1.4 * s, rHead * 1.9, 3.2 * s), 1.5, 1.5);
        dc.DrawRoundedRectangle(scarf, null, new Rect(x + rHead * 0.35, neckY + 1.0 * s, 3.2 * s, 7.5 * s), 1.4, 1.4);

        // Coal buttons
        dc.DrawEllipse(CoalBrush, null, new Point(x, pMid.Y - 1.5 * s), 1.1 * s, 1.1 * s);
        dc.DrawEllipse(CoalBrush, null, new Point(x, pMid.Y + 2.5 * s), 1.1 * s, 1.1 * s);

        // Eyes & Carrot nose
        dc.DrawEllipse(CoalBrush, null, new Point(x - 2.1 * s, pHead.Y - 1.2 * s), 1.0 * s, 1.0 * s);
        dc.DrawEllipse(CoalBrush, null, new Point(x + 2.1 * s, pHead.Y - 1.2 * s), 1.0 * s, 1.0 * s);

        var carrot = new StreamGeometry();
        using (var c = carrot.Open())
        {
            c.BeginFigure(new Point(x, pHead.Y + 0.2 * s), true, true);
            c.LineTo(new Point(x + 6.5 * s, pHead.Y + 1.3 * s), true, false);
            c.LineTo(new Point(x, pHead.Y + 2.4 * s), true, false);
        }
        carrot.Freeze();
        dc.DrawGeometry(CarrotBrush, null, carrot);

        // Tiny classic dark hat
        dc.DrawRoundedRectangle(CoalBrush, null, new Rect(x - 6.2 * s, pHead.Y - rHead - 1.5 * s, 12.4 * s, 2.2 * s), 1, 1);
        dc.DrawRoundedRectangle(CoalBrush, null, new Rect(x - 4.2 * s, pHead.Y - rHead - 7.8 * s, 8.4 * s, 7.0 * s), 1.5, 1.5);
    }

    private void DrawSnowplow(DrawingContext dc, SnowplowState plow, double groundY, SnowplowVehicle vehicle)
    {
        double x = plow.X;
        double y = groundY;

        switch (vehicle)
        {
            case SnowplowVehicle.RetroTractor:
                DrawTractor(dc, x, y, plow.WheelAngle, bodyBrush: RetroTeal, accentBrush: RetroAmber, isRetro: true);
                break;
            case SnowplowVehicle.Snowmobile:
                DrawSnowmobile(dc, x, y);
                break;
            case SnowplowVehicle.Penguin:
                DrawPenguinCleaner(dc, x, y, plow.WaddlePhase);
                break;
            case SnowplowVehicle.CustomImage:
                DrawCustomPhotoPlow(dc, x, y, plow.WheelAngle);
                break;
            default:
                DrawTractor(dc, x, y, plow.WheelAngle, bodyBrush: TractorRed, accentBrush: TractorDarkRed, isRetro: false);
                break;
        }
    }

    private static void DrawTractor(DrawingContext dc, double x, double groundY, double wheelAngle, Brush bodyBrush, Brush accentBrush, bool isRetro)
    {
        // Headlight warm beam
        var beam = new StreamGeometry();
        using (var c = beam.Open())
        {
            c.BeginFigure(new Point(x + 36, groundY - 22), true, true);
            c.LineTo(new Point(x + 92, groundY - 34), false, false);
            c.LineTo(new Point(x + 92, groundY - 2), false, false);
        }
        beam.Freeze();
        dc.DrawGeometry(HeadlightGlow, null, beam);

        // Smokestack chimney
        double stackH = isRetro ? 22 : 15;
        dc.DrawRoundedRectangle(TireBlack, null, new Rect(x + 17, groundY - 34 - stackH, 4.5, stackH), 1.5, 1.5);
        if (isRetro)
            dc.DrawRoundedRectangle(accentBrush, null, new Rect(x + 15.5, groundY - 36 - stackH, 7.5, 3.5), 1, 1);

        // Cab & roof
        dc.DrawRoundedRectangle(bodyBrush, null, new Rect(x - 16, groundY - 46, 26, 22), 3, 3);
        dc.DrawRoundedRectangle(accentBrush, null, new Rect(x - 18, groundY - 49, 30, 4.5), 2, 2);
        dc.DrawRoundedRectangle(CabGlass, null, new Rect(x - 12, groundY - 43, 18, 13), 2, 2);

        // Engine hood
        dc.DrawRoundedRectangle(bodyBrush, null, new Rect(x + 6, groundY - 32, 30, 16), 3, 3);
        dc.DrawRoundedRectangle(accentBrush, null, new Rect(x + 32, groundY - 31, 4.5, 14), 1.5, 1.5);
        dc.DrawEllipse(WarmBulbCore, null, new Point(x + 36.5, groundY - 23), 2.8, 2.8);

        // Hydraulic arm & curved steel snowplow blade
        dc.DrawLine(BladeEdgePen, new Point(x + 33, groundY - 16), new Point(x + 48, groundY - 12));
        var blade = new StreamGeometry();
        using (var c = blade.Open())
        {
            c.BeginFigure(new Point(x + 44, groundY - 25), true, true);
            c.QuadraticBezierTo(new Point(x + 56, groundY - 13), new Point(x + 50, groundY - 1), true, true);
            c.LineTo(new Point(x + 44, groundY - 1), true, false);
            c.QuadraticBezierTo(new Point(x + 49, groundY - 12), new Point(x + 40, groundY - 23), true, true);
        }
        blade.Freeze();
        dc.DrawGeometry(BladeSteel, BladeEdgePen, blade);

        // Big rear wheel + smaller front wheel with rotating spokes
        DrawWheel(dc, x - 4, groundY - 13, 13.5, wheelAngle);
        DrawWheel(dc, x + 26, groundY - 9, 9.0, wheelAngle * 1.45);
    }

    private static void DrawWheel(DrawingContext dc, double cx, double cy, double r, double angle)
    {
        dc.DrawEllipse(TireBlack, null, new Point(cx, cy), r, r);
        dc.DrawEllipse(RimYellow, null, new Point(cx, cy), r * 0.52, r * 0.52);
        double sx = Math.Cos(angle) * r * 0.48;
        double sy = Math.Sin(angle) * r * 0.48;
        dc.DrawLine(WheelSpokePen, new Point(cx - sx, cy - sy), new Point(cx + sx, cy + sy));
        dc.DrawLine(WheelSpokePen, new Point(cx + sy, cy - sx), new Point(cx - sy, cy + sx));
    }

    private static void DrawSnowmobile(DrawingContext dc, double x, double groundY)
    {
        // Soft fading headlight glow beam
        var beam = new StreamGeometry();
        using (var c = beam.Open())
        {
            c.BeginFigure(new Point(x + 36, groundY - 22), true, true);
            c.LineTo(new Point(x + 98, groundY - 34), false, false);
            c.LineTo(new Point(x + 98, groundY - 2), false, false);
        }
        beam.Freeze();
        dc.DrawGeometry(HeadlightGlow, null, beam);

        // Rear rubber track with rollers
        dc.DrawRoundedRectangle(TireBlack, null, new Rect(x - 19, groundY - 12, 35, 11), 5, 5);
        dc.DrawEllipse(BladeSteel, null, new Point(x - 12, groundY - 6.5), 3, 3);
        dc.DrawEllipse(BladeSteel, null, new Point(x - 1.5, groundY - 6.5), 3, 3);
        dc.DrawEllipse(BladeSteel, null, new Point(x + 9, groundY - 6.5), 3, 3);

        // Front ski runner
        dc.DrawLine(SkiMainPen, new Point(x + 16, groundY - 2.5), new Point(x + 41, groundY - 2.5));
        dc.DrawLine(SkiTipPen, new Point(x + 40, groundY - 2.5), new Point(x + 46, groundY - 8.5));

        // Cozy winter rider leaning forward on the snowmobile
        dc.DrawRoundedRectangle(SnowmobileNavy, null, new Rect(x - 6, groundY - 38, 12, 16), 4, 4);
        dc.DrawRoundedRectangle(SnowmobileStripe, null, new Rect(x - 16, groundY - 36, 13, 3.6), 1.6, 1.6); // fluttering scarf
        dc.DrawEllipse(SnowmobileStripe, null, new Point(x + 2, groundY - 42), 6.2, 5.8); // helmet
        dc.DrawRoundedRectangle(CabGlass, null, new Rect(x + 3.5, groundY - 44.5, 5.2, 4.2), 1.5, 1.5); // visor
        dc.DrawLine(FlipperPen, new Point(x + 4, groundY - 33), new Point(x + 16, groundY - 31)); // arm on handlebars

        // Sleek aerodynamic body + racing stripe + windshield + seat
        var body = new StreamGeometry();
        using (var c = body.Open())
        {
            c.BeginFigure(new Point(x - 17, groundY - 13), true, true);
            c.LineTo(new Point(x - 11, groundY - 25), true, false);
            c.LineTo(new Point(x + 8, groundY - 25), true, false);
            c.LineTo(new Point(x + 19, groundY - 32), true, false);
            c.LineTo(new Point(x + 40, groundY - 19), true, false);
            c.LineTo(new Point(x + 33, groundY - 11), true, false);
        }
        body.Freeze();
        dc.DrawGeometry(SnowmobileCyan, null, body);

        // Racing stripe & seat & tinted windshield
        dc.DrawRoundedRectangle(SnowmobileStripe, null, new Rect(x - 6, groundY - 21, 32, 3.2), 1.5, 1.5);
        dc.DrawRoundedRectangle(SnowmobileNavy, null, new Rect(x - 13, groundY - 27, 19, 6), 2.5, 2.5);
        dc.DrawLine(WindshieldPen, new Point(x + 16, groundY - 31), new Point(x + 24, groundY - 41));
        dc.DrawEllipse(WarmBulbCore, null, new Point(x + 38, groundY - 20), 2.7, 2.7);

        // Front curved plow blade
        dc.DrawRoundedRectangle(BladeSteel, BladeEdgePen, new Rect(x + 45, groundY - 19, 6.5, 18), 2.5, 2.5);
    }

    private static void DrawPenguinCleaner(DrawingContext dc, double x, double groundY, double waddlePhase)
    {
        double bob = Math.Abs(Math.Sin(waddlePhase)) * 3.0;
        double footShift = Math.Sin(waddlePhase) * 4.5;
        double py = groundY - bob;

        // Animated orange webbed feet
        dc.DrawEllipse(PenguinBeak, null, new Point(x + 6 + footShift, groundY - 2.5), 6.5, 2.8);
        dc.DrawEllipse(PenguinBeak, null, new Point(x + 15 - footShift, groundY - 2.5), 6.5, 2.8);

        // Chubby penguin body + white belly
        dc.DrawEllipse(PenguinBody, null, new Point(x + 10, py - 19), 13.5, 16.5);
        dc.DrawEllipse(PenguinBelly, null, new Point(x + 14, py - 17), 8.5, 12.5);

        // Head + eye + beak + cozy knit hat
        dc.DrawEllipse(PenguinBody, null, new Point(x + 12, py - 36), 9.5, 9.0);
        dc.DrawEllipse(Brushes.White, null, new Point(x + 16.5, py - 37.5), 2.3, 2.3);
        dc.DrawEllipse(TireBlack, null, new Point(x + 17.2, py - 37.5), 1.2, 1.2);

        var beak = new StreamGeometry();
        using (var c = beak.Open())
        {
            c.BeginFigure(new Point(x + 20, py - 36), true, true);
            c.LineTo(new Point(x + 27, py - 34), true, false);
            c.LineTo(new Point(x + 20, py - 32), true, false);
        }
        beak.Freeze();
        dc.DrawGeometry(PenguinBeak, null, beak);

        // Blue beanie with pom-pom
        dc.DrawRoundedRectangle(PenguinHat, null, new Rect(x + 3.5, py - 46.5, 17, 7.5), 4, 4);
        dc.DrawEllipse(SnowFillBrush, null, new Point(x + 11, py - 48), 3.4, 3.4);

        // Festive red fluttering scarf
        dc.DrawRoundedRectangle(ScarfBrushes[0], null, new Rect(x + 3.5, py - 29, 17.5, 4.2), 2, 2);
        dc.DrawRoundedRectangle(ScarfBrushes[0], null, new Rect(x - 6, py - 27 + Math.Sin(waddlePhase) * 1.5, 11, 3.8), 1.8, 1.8);

        // Flipper + snow shovel pushing snow!
        dc.DrawLine(FlipperPen, new Point(x + 16, py - 21), new Point(x + 30, py - 15));
        dc.DrawLine(TwigPen, new Point(x + 22, py - 19), new Point(x + 45, groundY - 8));
        dc.DrawRoundedRectangle(ScarfBrushes[0], BladeEdgePen, new Rect(x + 44, groundY - 19, 7.5, 18), 2.5, 2.5);
    }

    private void DrawCustomPhotoPlow(DrawingContext dc, double x, double groundY, double wheelAngle)
    {
        if (_customPlowSprite is null)
        {
            // Fallback cleanly to Tractor if user hasn't picked a custom image yet
            DrawTractor(dc, x, groundY, wheelAngle, TractorRed, TractorDarkRed, isRetro: false);
            return;
        }

        // Compact sled platform + wheels carrying user's photo!
        double aspect = (double)_customPlowSprite.PixelWidth / Math.Max(1, _customPlowSprite.PixelHeight);
        double imgH = 54.0;
        double imgW = Math.Clamp(imgH * aspect, 36.0, 82.0);

        dc.DrawRoundedRectangle(SnowmobileNavy, null, new Rect(x - 16, groundY - 14, imgW + 18, 8), 3, 3);
        DrawWheel(dc, x - 6, groundY - 7, 7.5, wheelAngle * 1.5);
        DrawWheel(dc, x + imgW - 10, groundY - 7, 7.5, wheelAngle * 1.5);

        // Draw user's background-removed photo riding proudly on the plow!
        dc.DrawImage(_customPlowSprite, new Rect(x - 10, groundY - 12 - imgH, imgW, imgH));

        // Curved steel snowplow blade attached to front of sled
        double bx = x + imgW + 2;
        dc.DrawLine(BladeEdgePen, new Point(bx - 4, groundY - 10), new Point(bx + 8, groundY - 9));
        var blade = new StreamGeometry();
        using (var c = blade.Open())
        {
            c.BeginFigure(new Point(bx + 5, groundY - 22), true, true);
            c.QuadraticBezierTo(new Point(bx + 17, groundY - 11), new Point(bx + 11, groundY - 1), true, true);
            c.LineTo(new Point(bx + 5, groundY - 1), true, false);
            c.QuadraticBezierTo(new Point(bx + 10, groundY - 10), new Point(bx + 2, groundY - 20), true, true);
        }
        blade.Freeze();
        dc.DrawGeometry(BladeSteel, BladeEdgePen, blade);
    }

    private static void DrawSnowball(DrawingContext dc, SnowballEntity sb)
    {
        // Soft ground shadow underneath resting snowball
        if (!sb.IsHeld && sb.SurfaceKey != 0)
        {
            dc.DrawEllipse(SnowShadowBrush, null, new Point(sb.X, sb.Y + sb.Radius * 0.85), sb.Radius * 0.95, 2.8);
        }

        DrawSingleBallSphere(dc, sb.X, sb.Y, sb.Radius, sb.RollAngle);

        // If 2 snowballs have been stacked, draw the 2nd sphere seated neatly on top!
        if (sb.StackCount >= 2 && sb.SecondRadius > 2.0)
        {
            double secondY = sb.Y - sb.Radius - sb.SecondRadius * 0.68;
            DrawSingleBallSphere(dc, sb.X, secondY, sb.SecondRadius, sb.RollAngle * 0.5);
        }
    }

    private static void DrawSingleBallSphere(DrawingContext dc, double cx, double cy, double r, double rollAngle)
    {
        dc.DrawEllipse(SnowballSphereBrush, SnowballRimPen, new Point(cx, cy), r, r * 0.95);

        // Two subtle rotating frost speckles so rolling feels tactile and physical!
        double s1x = cx + Math.Cos(rollAngle) * r * 0.44;
        double s1y = cy + Math.Sin(rollAngle) * r * 0.42;
        double s2x = cx + Math.Cos(rollAngle + 2.3) * r * 0.36;
        double s2y = cy + Math.Sin(rollAngle + 2.3) * r * 0.34;
        dc.DrawEllipse(SnowballSpeckBrush, null, new Point(s1x, s1y), Math.Max(1.1, r * 0.14), Math.Max(1.1, r * 0.14));
        dc.DrawEllipse(SnowballSpeckBrush, null, new Point(s2x, s2y), Math.Max(0.9, r * 0.11), Math.Max(0.9, r * 0.11));
    }

    private static void DrawSnapTargetHint(DrawingContext dc, SnowballEntity target, SnowballEntity held, double t)
    {
        bool completesSnowman = target.StackCount >= 2;
        double pulse = 1.0 + Math.Sin(t * 7.5) * 0.08;
        double ringR = Math.Clamp(held.Radius, 6.5, 13.5) * pulse;
        double cy = target.TopY - ringR * 0.72;

        dc.DrawEllipse(
            completesSnowman ? SnapGoldFill : SnapCyanFill,
            completesSnowman ? SnapGoldPen : SnapCyanPen,
            new Point(target.X, cy), ringR, ringR);
    }

    private static void DrawClearWave(DrawingContext dc, double progress, double w, double h)
    {
        double waveCenter = progress * (w + 140.0) - 40.0;
        double bandW = 140.0;
        dc.DrawRectangle(ClearWaveBrush, null, new Rect(waveCenter - bandW * 0.5, 0, bandW, h));
    }

    private static void DrawCursorToolVisual(DrawingContext dc, WinterSnowEngine engine, WinterCursorTool tool)
    {
        double alpha = Math.Clamp(engine.CursorVisualAlpha, 0.0, 1.0);
        if (alpha <= 0.04) return;

        double cx = engine.CursorVisualX;
        double cy = engine.CursorVisualY;

        if (tool == WinterCursorTool.Snowball)
        {
            // Subtle glowing sculpting ring around cursor when not dragging a ball
            if (engine.ActiveHeldSnowball is null)
            {
                dc.PushOpacity(0.75 * alpha);
                dc.DrawEllipse(SnapCyanFill, SnapCyanPen, new Point(cx, cy), 11.0, 11.0);
                dc.Pop();
            }
            return;
        }

        dc.PushOpacity(alpha);
        dc.PushTransform(new RotateTransform(engine.CursorVisualAngle * (180.0 / Math.PI), cx, cy));
        if (tool == WinterCursorTool.Shovel)
            DrawShovelCursor(dc, cx, cy);
        else
            DrawMittenCursor(dc, cx, cy);
        dc.Pop();
        dc.Pop();
    }

    private static void DrawMittenCursor(DrawingContext dc, double x, double y)
    {
        // Cozy knitted crimson winter mitten with fluffy white cuff & snowflake stitch!
        // Thumb
        dc.DrawRoundedRectangle(MittenDarkRedBrush, MittenOutlinePen, new Rect(x - 16, y - 5, 10, 8), 4, 4);
        // Main mitten palm
        dc.DrawRoundedRectangle(MittenRedBrush, MittenOutlinePen, new Rect(x - 9, y - 16, 19, 25), 9, 9);
        // Tiny white knitted snowflake stitch on back of mitten
        dc.DrawLine(MittenStitchPen, new Point(x - 3, y - 6), new Point(x + 4, y - 6));
        dc.DrawLine(MittenStitchPen, new Point(x + 0.5, y - 9.5), new Point(x + 0.5, y - 2.5));
        dc.DrawLine(MittenStitchPen, new Point(x - 2, y - 8.5), new Point(x + 3, y - 3.5));
        dc.DrawLine(MittenStitchPen, new Point(x - 2, y - 3.5), new Point(x + 3, y - 8.5));
        // Fluffy white ribbed cuff
        dc.DrawRoundedRectangle(MittenCuffBrush, SnowEdgePen, new Rect(x - 10.5, y + 6, 22, 8.5), 4, 4);
    }

    private static void DrawShovelCursor(DrawingContext dc, double x, double y)
    {
        // Wooden handle & D-grip
        dc.DrawRoundedRectangle(ShovelWoodBrush, ShovelHandlePen, new Rect(x - 2.6, y - 32, 5.2, 24), 2, 2);
        dc.DrawRoundedRectangle(MittenDarkRedBrush, ShovelHandlePen, new Rect(x - 7.5, y - 37, 15, 6.5), 3, 3);
        // Wide curved snow-scoop blade
        dc.DrawRoundedRectangle(ShovelBladeBrush, ShovelBladePen, new Rect(x - 17, y - 9, 34, 21), 5, 5);
        // Crisp frosty metallic highlight along scooping lip
        dc.DrawLine(ShovelHighlightPen, new Point(x - 13, y + 8.5), new Point(x + 13, y + 8.5));
    }

    private static void DrawSnowballModeBanner(DrawingContext dc, double screenW)
    {
        double padX = 16.0;
        double padY = 7.0;
        double bw = SculptHintText.Width + padX * 2;
        double bh = SculptHintText.Height + padY * 2;
        double bx = (screenW - bw) * 0.5;
        double by = 14.0;

        dc.DrawRoundedRectangle(SculptBannerBg, SculptBannerBorder, new Rect(bx, by, bw, bh), 14, 14);
        dc.DrawText(SculptHintText, new Point(bx + padX, by + padY));
    }

    private static RadialGradientBrush FreezeSnowballSphere()
    {
        var g = new RadialGradientBrush
        {
            GradientOrigin = new Point(0.32, 0.28),
            Center = new Point(0.45, 0.45),
            RadiusX = 0.65,
            RadiusY = 0.65
        };
        g.GradientStops.Add(new GradientStop(Color.FromRgb(255, 255, 255), 0.0));
        g.GradientStops.Add(new GradientStop(Color.FromRgb(236, 245, 255), 0.58));
        g.GradientStops.Add(new GradientStop(Color.FromRgb(198, 220, 246), 1.0));
        g.Freeze();
        return g;
    }

    private static Pen FreezeDashedPen(Color c, double thickness)
    {
        var p = new Pen(FreezeBrush(c), thickness)
        {
            DashStyle = DashStyles.Dash,
            DashCap = PenLineCap.Round
        };
        p.Freeze();
        return p;
    }

    private static LinearGradientBrush FreezeClearWave()
    {
        var g = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
        g.GradientStops.Add(new GradientStop(Color.FromArgb(0, 186, 230, 255), 0.0));
        g.GradientStops.Add(new GradientStop(Color.FromArgb(88, 214, 242, 255), 0.45));
        g.GradientStops.Add(new GradientStop(Color.FromArgb(145, 255, 255, 255), 0.72));
        g.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 1.0));
        g.Freeze();
        return g;
    }

    private static FormattedText BuildSculptHintText() =>
        new(
            UiText.Get("⛄ Режим снежков: катайте шары по сугробам и ставьте друг на друга (3 шара = снеговик)  •  ПКМ или Esc — выход"),
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            UiTypeface,
            12.5,
            Brushes.White,
            1.0);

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

    private static RadialGradientBrush FreezeRadial(Color center, Color mid, Color edge)
    {
        var g = new RadialGradientBrush();
        g.GradientStops.Add(new GradientStop(center, 0.0));
        g.GradientStops.Add(new GradientStop(mid, 0.34));
        g.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(mid.A / 3), edge.R, edge.G, edge.B), 0.68));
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
