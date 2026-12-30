using System.Globalization;
using System.Windows;
using System.Windows.Media;
using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Services.Tools;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;

namespace WirelessBatteryMonitor.Views;

/// <summary>
/// Razor-sharp procedural 2.5D stylized Cat Cursor renderer matching the viral die-cut sticker aesthetic:
/// - Unified white die-cut sticker border + soft elliptical ground shadow
/// - 3 curated cat fur variants (Black with golden eyes, Orange Tabby with stripes, Snow White with sky-blue eyes)
/// - Full 15-state animation set (Walk, Run, Sit, Sleep + Zzz, WakeUp stretch, Left/Right/Both paws,
///   Drag stretch, Scroll Roll, Volume MEOW! speech bubble, Purr + golden hearts, Dizzy flop + stars, Loading halo)
/// - Optional "Show bones" skeletal rig visualization for the interactive Playground.
/// </summary>
public static class CatCursorRenderer
{
    private static readonly SolidColorBrush StickerWhiteBrush = Freeze(Color.FromRgb(0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush ShadowDarkBrush = Freeze(Color.FromArgb(0x38, 0x00, 0x00, 0x00));
    private static readonly SolidColorBrush GoldBrush = Freeze(Color.FromRgb(0xF6, 0xC1, 0x36));
    private static readonly SolidColorBrush SoftGoldGlowBrush = Freeze(Color.FromArgb(0x55, 0xF6, 0xC1, 0x36));
    private static readonly SolidColorBrush PinkMouthBrush = Freeze(Color.FromRgb(0xFF, 0x6B, 0x81));
    private static readonly SolidColorBrush BlackInkBrush = Freeze(Color.FromRgb(0x16, 0x16, 0x1A));
    private static readonly Typeface ComicTypeface = new(new System.Windows.Media.FontFamily("SF Pro Display, Segoe UI Variable Display, Segoe UI"), FontStyles.Normal, FontWeights.Black, FontStretches.Normal);

    // Palette tokens per cat variant
    private sealed record CatPalette(
        SolidColorBrush Fur,
        SolidColorBrush FurShade,
        SolidColorBrush Stripe,
        SolidColorBrush InnerEar,
        SolidColorBrush EyeRing,
        SolidColorBrush Pupil,
        SolidColorBrush StickerOutline);

    private static readonly CatPalette BlackPalette = new(
        Fur: Freeze(Color.FromRgb(0x12, 0x12, 0x16)),
        FurShade: Freeze(Color.FromRgb(0x1E, 0x1E, 0x24)),
        Stripe: Freeze(Color.FromRgb(0x1C, 0x1C, 0x22)),
        InnerEar: Freeze(Color.FromRgb(0x28, 0x24, 0x2E)),
        EyeRing: Freeze(Color.FromRgb(0xF6, 0xC1, 0x36)),
        Pupil: Freeze(Color.FromRgb(0x10, 0x10, 0x14)),
        StickerOutline: Freeze(Color.FromRgb(0xFF, 0xFF, 0xFF)));

    private static readonly CatPalette OrangePalette = new(
        Fur: Freeze(Color.FromRgb(0xE8, 0x8B, 0x38)),
        FurShade: Freeze(Color.FromRgb(0xD4, 0x74, 0x24)),
        Stripe: Freeze(Color.FromRgb(0xB8, 0x56, 0x14)),
        InnerEar: Freeze(Color.FromRgb(0xF9, 0xC6, 0xA8)),
        EyeRing: Freeze(Color.FromRgb(0x2B, 0x1A, 0x10)),
        Pupil: Freeze(Color.FromRgb(0x14, 0x0C, 0x07)),
        StickerOutline: Freeze(Color.FromRgb(0xFF, 0xFF, 0xFF)));

    private static readonly CatPalette WhitePalette = new(
        Fur: Freeze(Color.FromRgb(0xF8, 0xFA, 0xFC)),
        FurShade: Freeze(Color.FromRgb(0xE2, 0xE8, 0xF0)),
        Stripe: Freeze(Color.FromRgb(0xCB, 0xD5, 0xE1)),
        InnerEar: Freeze(Color.FromRgb(0xFC, 0xA5, 0xA5)),
        EyeRing: Freeze(Color.FromRgb(0x38, 0xBD, 0xF8)),
        Pupil: Freeze(Color.FromRgb(0x0F, 0x17, 0x2A)),
        StickerOutline: Freeze(Color.FromRgb(0xD0, 0xDA, 0xE6)));

    private static CatPalette GetPalette(CatCursorVariant variant) => variant switch
    {
        CatCursorVariant.Orange => OrangePalette,
        CatCursorVariant.White => WhitePalette,
        _ => BlackPalette
    };

    /// <summary>
    /// Renders the complete animated Cat Cursor centered at (cx, cy) with logical radius ~22 * scale.
    /// </summary>
    public static void DrawCat(
        DrawingContext dc,
        double cx,
        double cy,
        double scale,
        CatCursorVariant variant,
        CatCursorEngine engine,
        bool showBones = false,
        double dpiScale = 1.0)
    {
        var pal = GetPalette(variant);
        double t = engine.AnimTime;
        double st = engine.StateTime;
        var state = engine.State;

        // Determine facing (-1 left .. +1 right)
        double dirX = Math.Clamp(engine.HeadingX, -1.0, 1.0);
        double flip = dirX < -0.12 ? -1.0 : 1.0;
        double yaw = Math.Clamp(Math.Abs(dirX), 0.15, 1.0);

        // Special full-body curled roll state (mouse wheel scroll!)
        if (state == CatAnimationState.Roll)
        {
            DrawRollingCat(dc, cx, cy, scale, pal, engine.RollAngle, showBones);
            return;
        }

        // Special dizzy flop upside-down state (hard mouse shake!)
        if (state == CatAnimationState.DizzyFlop)
        {
            DrawDizzyFlopCat(dc, cx, cy, scale, pal, st, t, showBones);
            return;
        }

        // Special sleeping curled ball state
        if (state == CatAnimationState.Sleep)
        {
            DrawSleepingCat(dc, cx, cy, scale, pal, t, showBones, dpiScale);
            return;
        }

        // Compute dynamic skeletal pose offsets in cat-local coordinates (facing RIGHT; mirrored by flip!)
        double bodyOffsetY = 0;
        double bodyStretchX = 1.0;
        double bodyStretchY = 1.0;
        double headX = 10.5 * yaw;
        double headY = -10.5;
        double tailAngle = Math.Sin(t * 3.8) * 14.0;
        double pawFLx = 8.0, pawFLy = 10.5;
        double pawFRx = 13.0, pawFRy = 10.5;
        double pawBLx = -11.0, pawBLy = 10.5;
        double pawBRx = -6.0, pawBRy = 10.5;
        bool isSitting = false;
        bool happyEyes = false;
        bool surprisedEyes = false;
        bool openMouth = false;
        double shadowScale = 1.0;

        switch (state)
        {
            case CatAnimationState.Idle:
            {
                double breath = Math.Sin(t * 3.2) * 0.9;
                bodyOffsetY = breath * 0.4;
                headY = -11.0 + breath * 0.55;
                tailAngle = Math.Sin(t * 2.8) * 16.0;
                break;
            }
            case CatAnimationState.Walk:
            {
                double cycle = t * 12.5;
                bodyOffsetY = -Math.Abs(Math.Sin(cycle)) * 2.4;
                pawFLx = 7.5 + Math.Sin(cycle) * 6.5;
                pawFLy = 10.5 - Math.Max(0, Math.Cos(cycle)) * 4.0;
                pawFRx = 12.0 + Math.Sin(cycle + Math.PI) * 6.5;
                pawFRy = 10.5 - Math.Max(0, Math.Cos(cycle + Math.PI)) * 4.0;
                pawBLx = -10.5 + Math.Sin(cycle + Math.PI) * 6.2;
                pawBLy = 10.5 - Math.Max(0, Math.Cos(cycle + Math.PI)) * 3.8;
                pawBRx = -5.5 + Math.Sin(cycle) * 6.2;
                pawBRy = 10.5 - Math.Max(0, Math.Cos(cycle)) * 3.8;
                tailAngle = Math.Sin(cycle * 0.5) * 20.0 - 8.0;
                headY = -11.2 + Math.Sin(cycle * 2) * 0.9;
                break;
            }
            case CatAnimationState.Run:
            {
                double cycle = t * 20.0;
                bodyStretchX = 1.22;
                bodyStretchY = 0.88;
                bodyOffsetY = -Math.Abs(Math.Sin(cycle)) * 5.0 - 1.5;
                shadowScale = 0.82;
                pawFLx = 11.0 + Math.Sin(cycle) * 9.0;
                pawFLy = 9.0 - Math.Max(0, Math.Cos(cycle)) * 6.0;
                pawFRx = 15.0 + Math.Sin(cycle + 0.6) * 9.0;
                pawFRy = 9.0 - Math.Max(0, Math.Cos(cycle + 0.6)) * 6.0;
                pawBLx = -13.0 + Math.Sin(cycle + Math.PI) * 9.0;
                pawBLy = 9.0 - Math.Max(0, Math.Cos(cycle + Math.PI)) * 5.5;
                pawBRx = -8.5 + Math.Sin(cycle + Math.PI + 0.5) * 9.0;
                pawBRy = 9.0 - Math.Max(0, Math.Cos(cycle + Math.PI + 0.5)) * 5.5;
                headX = 14.5 * yaw;
                headY = -8.5;
                tailAngle = -38.0 + Math.Sin(cycle) * 10.0;
                break;
            }
            case CatAnimationState.Sit:
            case CatAnimationState.Loading:
            {
                isSitting = true;
                headX = 1.5;
                headY = -13.5 + Math.Sin(t * 2.4) * 0.5;
                tailAngle = 48.0 + Math.Sin(t * 2.5) * 10.0;
                break;
            }
            case CatAnimationState.WakeUp:
            case CatAnimationState.DragStretch:
            {
                double stretch = state == CatAnimationState.DragStretch
                    ? 1.0
                    : Math.Sin(Math.Clamp(st / 0.52, 0, 1) * Math.PI);
                bodyStretchX = 1.0 + 0.28 * stretch;
                bodyStretchY = 0.85;
                bodyOffsetY = 2.5 * stretch;
                headX = 12.5 * yaw;
                headY = -5.5;
                pawFLx = 16.5 + 3.0 * stretch;
                pawFLy = 11.0;
                pawFRx = 19.5 + 3.0 * stretch;
                pawFRy = 11.0;
                pawBLx = -12.0;
                pawBLy = 9.5;
                pawBRx = -7.5;
                pawBRy = 9.5;
                tailAngle = 14.0 + Math.Sin(t * 6.0) * 12.0;
                happyEyes = state == CatAnimationState.WakeUp;
                break;
            }
            case CatAnimationState.LeftPaw:
            {
                double p = Math.Sin(Math.Clamp(st / 0.36, 0, 1) * Math.PI);
                bodyOffsetY = -p * 2.0;
                pawFLx = 13.0 + p * 11.0;
                pawFLy = 10.0 - p * 8.5;
                headX = 11.0 * yaw + p * 2.0;
                headY = -11.5 - p * 1.0;
                tailAngle = 18.0 * p;
                break;
            }
            case CatAnimationState.RightPaw:
            {
                double p = Math.Sin(Math.Clamp(st / 0.42, 0, 1) * Math.PI);
                bodyOffsetY = -p * 2.2;
                pawFRx = 14.0 + p * 11.5;
                pawFRy = 9.5 - p * 10.5;
                headX = 9.5 * yaw;
                headY = -12.0 - p * 1.5;
                tailAngle = -14.0 * p;
                break;
            }
            case CatAnimationState.BothPaws:
            {
                double p = Math.Sin(Math.Clamp(st / 0.52, 0, 1) * Math.PI);
                bodyOffsetY = -p * 11.5;
                shadowScale = 1.0 - p * 0.36;
                headX = 2.0;
                headY = -13.0;
                pawFLx = -11.5 - p * 5.0;
                pawFLy = -3.0 - p * 7.5;
                pawFRx = 13.5 + p * 5.0;
                pawFRy = -3.0 - p * 7.5;
                pawBLx = -5.5;
                pawBLy = 11.0 + p * 2.0;
                pawBRx = 5.5;
                pawBRy = 11.0 + p * 2.0;
                surprisedEyes = true;
                tailAngle = 26.0;
                break;
            }
            case CatAnimationState.Meow:
            {
                double bounce = Math.Sin(st * 11.0) * 1.2;
                bodyOffsetY = -1.0 + bounce * 0.4;
                headX = 9.5 * yaw;
                headY = -13.2 + bounce * 0.6;
                tailAngle = 26.0 + Math.Sin(st * 14.0) * 14.0;
                happyEyes = true;
                openMouth = true;
                break;
            }
            case CatAnimationState.Purr:
            {
                double sway = Math.Sin(st * 18.0) * 1.6;
                bodyOffsetY = Math.Sin(st * 9.0) * 1.0;
                headX = sway * 2.0;
                headY = -12.2;
                tailAngle = Math.Sin(st * 10.0) * 24.0;
                happyEyes = true;
                break;
            }
        }

        // 0. Soft elliptical ground shadow
        dc.DrawEllipse(
            ShadowDarkBrush,
            null,
            new Point(cx, cy + 14.5 * scale),
            18.0 * scale * shadowScale,
            5.2 * scale * shadowScale);

        // Tap ripple accent on click!
        if (state is CatAnimationState.LeftPaw or CatAnimationState.RightPaw or CatAnimationState.BothPaws)
        {
            double rp = Math.Clamp(st / 0.40, 0, 1);
            byte alpha = (byte)(185 * (1.0 - rp));
            var ripplePen = new Pen(Freeze(Color.FromArgb(alpha, 0xF6, 0xC1, 0x36)), 2.2 * scale);
            double rx = cx + (state == CatAnimationState.BothPaws ? 0 : flip * 16 * scale);
            double ry = cy + 12 * scale;
            dc.DrawEllipse(null, ripplePen, new Point(rx, ry), (6 + rp * 14) * scale, (3 + rp * 5) * scale);
        }

        // Transform into cat-local coordinate frame (origin at cat center, flipped horizontally when moving left)
        dc.PushTransform(new TranslateTransform(cx, cy + bodyOffsetY * scale));
        dc.PushTransform(new ScaleTransform(flip * scale, scale));

        // Build unified silhouette parts and draw in TWO passes:
        // Pass 1 = Pure White Die-Cut Sticker Border; Pass 2 = Velvety Fur Fill!
        var stickerPen = new Pen(pal.StickerOutline, 6.2)
        {
            LineJoin = PenLineJoin.Round,
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };

        var tailGeom = BuildTailGeometry(isSitting ? -5.0 : -12.0, isSitting ? 8.5 : 0.0, tailAngle, isSitting);
        var earLeftGeom = BuildEarGeometry(headX - 6.8, headY - 7.0, tilt: -0.18);
        var earRightGeom = BuildEarGeometry(headX + 4.8, headY - 7.0, tilt: 0.16);

        for (int pass = 0; pass < 2; pass++)
        {
            bool isOutline = pass == 0;
            Brush fill = isOutline ? pal.StickerOutline : pal.Fur;
            Pen? stroke = isOutline ? stickerPen : null;

            // Tail
            var tailPen = new Pen(fill, isOutline ? 9.8 : 4.2)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round
            };
            dc.DrawGeometry(null, tailPen, tailGeom);

            if (isSitting)
            {
                // Tall cute pear-shaped sitting body
                var sitBody = new PathGeometry();
                var f = new PathFigure(new Point(-11.5, 11.5),
                [
                    new BezierSegment(new Point(-12.5, -2.0), new Point(-8.5, -9.5), new Point(0.5, -9.5), true),
                    new BezierSegment(new Point(9.5, -9.5), new Point(12.2, -1.5), new Point(11.0, 11.5), true),
                    new BezierSegment(new Point(6.0, 13.5), new Point(-6.0, 13.5), new Point(-11.5, 11.5), true)
                ], true);
                sitBody.Figures.Add(f);
                dc.DrawGeometry(fill, stroke, sitBody);

                // Neat front sitting paws
                dc.DrawEllipse(fill, stroke, new Point(-3.5, 11.2), 3.8, 3.0);
                dc.DrawEllipse(fill, stroke, new Point(4.2, 11.2), 3.8, 3.0);
            }
            else if (state == CatAnimationState.BothPaws)
            {
                // Upright leaping joyful silhouette
                dc.DrawEllipse(fill, stroke, new Point(0, 1.5), 11.2, 12.2);
                DrawLimbCapsule(dc, -4.5, -1.5, pawFLx, pawFLy, isOutline ? 10.2 : 5.4, fill);
                DrawLimbCapsule(dc, 5.5, -1.5, pawFRx, pawFRy, isOutline ? 10.2 : 5.4, fill);
                DrawLimbCapsule(dc, -4.5, 7.0, pawBLx, pawBLy, isOutline ? 10.2 : 5.4, fill);
                DrawLimbCapsule(dc, 4.5, 7.0, pawBRx, pawBRy, isOutline ? 10.2 : 5.4, fill);
            }
            else
            {
                // 4 paws + rounded chubby torso
                DrawLimbCapsule(dc, -9.5, 3.0, pawBLx, pawBLy, isOutline ? 10.0 : 5.2, fill);
                DrawLimbCapsule(dc, -5.0, 3.5, pawBRx, pawBRy, isOutline ? 10.0 : 5.2, fill);
                dc.DrawEllipse(fill, stroke, new Point(0, 2.0), 14.5 * bodyStretchX, 9.6 * bodyStretchY);
                DrawLimbCapsule(dc, 6.0, 3.0, pawFLx, pawFLy, isOutline ? 10.0 : 5.2, fill);
                DrawLimbCapsule(dc, 9.5, 2.8, pawFRx, pawFRy, isOutline ? 10.0 : 5.2, fill);
            }

            // Head & Pointed Ears
            dc.DrawGeometry(fill, stroke, earLeftGeom);
            dc.DrawGeometry(fill, stroke, earRightGeom);
            dc.DrawEllipse(fill, stroke, new Point(headX, headY), 11.0, 9.6);
        }

        // Optional Orange Tabby stripes & Snow White pink inner ears!
        if (variant == CatCursorVariant.Orange)
        {
            var stripePen = new Pen(pal.Stripe, 2.1) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            dc.DrawLine(stripePen, new Point(headX - 2.0, headY - 8.2), new Point(headX - 2.0, headY - 4.8));
            dc.DrawLine(stripePen, new Point(headX + 1.5, headY - 8.2), new Point(headX + 1.5, headY - 4.8));
            if (!isSitting && state != CatAnimationState.BothPaws)
            {
                dc.DrawLine(stripePen, new Point(-4.5, -5.5), new Point(-3.0, -1.0));
                dc.DrawLine(stripePen, new Point(0.5, -5.8), new Point(1.8, -1.0));
            }
        }
        else if (variant == CatCursorVariant.White)
        {
            dc.DrawEllipse(pal.InnerEar, null, new Point(headX - 6.0, headY - 9.0), 2.0, 3.2);
            dc.DrawEllipse(pal.InnerEar, null, new Point(headX + 5.2, headY - 9.0), 2.0, 3.2);
        }

        // Expressive Eyes & Mouth
        double eyeShiftX = isSitting || state is CatAnimationState.Purr or CatAnimationState.BothPaws ? 0.5 : 3.2;
        double eyeLeftX = headX + eyeShiftX - 4.1;
        double eyeRightX = headX + eyeShiftX + 3.4;
        double eyeY = headY + 0.4;

        if (happyEyes)
        {
            var happyPen = new Pen(variant == CatCursorVariant.Orange ? pal.EyeRing : pal.EyeRing, 2.1)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round
            };
            DrawArc(dc, happyPen, new Point(eyeLeftX - 2.4, eyeY + 0.8), new Point(eyeLeftX + 2.4, eyeY + 0.8), -3.2);
            DrawArc(dc, happyPen, new Point(eyeRightX - 2.4, eyeY + 0.8), new Point(eyeRightX + 2.4, eyeY + 0.8), -3.2);
        }
        else if (engine.BlinkAmount > 0.5)
        {
            var blinkPen = new Pen(pal.EyeRing, 1.8) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            dc.DrawLine(blinkPen, new Point(eyeLeftX - 2.3, eyeY), new Point(eyeLeftX + 2.3, eyeY));
            dc.DrawLine(blinkPen, new Point(eyeRightX - 2.3, eyeY), new Point(eyeRightX + 2.3, eyeY));
        }
        else
        {
            double er = surprisedEyes ? 3.5 : 2.9;
            if (variant == CatCursorVariant.Black || variant == CatCursorVariant.White)
            {
                // Iconic glowing ring eyes (gold on black, sky-blue on white)
                var ringPen = new Pen(pal.EyeRing, 1.65);
                dc.DrawEllipse(pal.Pupil, ringPen, new Point(eyeLeftX, eyeY), er, er * 1.08);
                dc.DrawEllipse(pal.Pupil, ringPen, new Point(eyeRightX, eyeY), er, er * 1.08);
            }
            else
            {
                // Cute glossy dark eyes for Orange Tabby
                dc.DrawEllipse(pal.EyeRing, null, new Point(eyeLeftX, eyeY), er * 0.9, er);
                dc.DrawEllipse(pal.EyeRing, null, new Point(eyeRightX, eyeY), er * 0.9, er);
                dc.DrawEllipse(StickerWhiteBrush, null, new Point(eyeLeftX - 0.8, eyeY - 0.9), 0.9, 0.9);
                dc.DrawEllipse(StickerWhiteBrush, null, new Point(eyeRightX - 0.8, eyeY - 0.9), 0.9, 0.9);
            }
        }

        if (openMouth)
        {
            dc.DrawEllipse(PinkMouthBrush, new Pen(StickerWhiteBrush, 0.8), new Point(headX + eyeShiftX - 0.2, headY + 4.8), 2.5, 3.0);
        }

        // Optional skeletal bone overlay (for Playground "Show bones")
        if (showBones)
        {
            DrawSkeletonOverlay(dc, headX, headY, pawFLx, pawFLy, pawFRx, pawFRy, pawBLx, pawBLy, pawBRx, pawBRy, isSitting);
        }

        dc.Pop(); // ScaleTransform
        dc.Pop(); // TranslateTransform

        // === Un-flipped UI overlays (so text "MEOW!", hearts, loading halo, purr waves are always upright!) ===
        if (state == CatAnimationState.Meow)
        {
            DrawMeowSpeechBubble(dc, cx + flip * 6 * scale, cy - 45 * scale, scale, st, dpiScale);
        }
        else if (state == CatAnimationState.Purr)
        {
            DrawPurrEffects(dc, cx, cy, scale, st);
        }
        else if (state == CatAnimationState.Loading)
        {
            DrawLoadingHalo(dc, cx, cy - 23 * scale, scale, t);
        }
    }

    private static void DrawRollingCat(DrawingContext dc, double cx, double cy, double scale, CatPalette pal, double angle, bool showBones)
    {
        dc.DrawEllipse(ShadowDarkBrush, null, new Point(cx, cy + 14 * scale), 14 * scale, 4.5 * scale);

        dc.PushTransform(new TranslateTransform(cx, cy));
        dc.PushTransform(new RotateTransform(angle));
        dc.PushTransform(new ScaleTransform(scale, scale));

        var ear1 = BuildEarGeometry(-5, -10.5, -0.35);
        var ear2 = BuildEarGeometry(5, -10.5, 0.35);
        var stickerPen = new Pen(pal.StickerOutline, 6.0) { LineJoin = PenLineJoin.Round };

        for (int pass = 0; pass < 2; pass++)
        {
            Brush f = pass == 0 ? pal.StickerOutline : pal.Fur;
            Pen? p = pass == 0 ? stickerPen : null;
            dc.DrawGeometry(f, p, ear1);
            dc.DrawGeometry(f, p, ear2);
            dc.DrawEllipse(f, p, new Point(0, 0), 13.5, 13.0);
        }

        // Swirl accent + eyes tucking while rolling
        var swirlPen = new Pen(pal.EyeRing, 1.8) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        dc.DrawEllipse(pal.Pupil, swirlPen, new Point(-3.5, -2.5), 2.3, 2.3);
        dc.DrawEllipse(pal.Pupil, swirlPen, new Point(3.8, -2.5), 2.3, 2.3);

        if (showBones)
        {
            var bonePen = new Pen(Freeze(Color.FromRgb(0x38, 0xBD, 0xF8)), 1.6);
            dc.DrawEllipse(null, bonePen, new Point(0, 0), 7.5, 7.5);
        }

        dc.Pop();
        dc.Pop();
        dc.Pop();
    }

    private static void DrawDizzyFlopCat(DrawingContext dc, double cx, double cy, double scale, CatPalette pal, double st, double t, bool showBones)
    {
        dc.DrawEllipse(ShadowDarkBrush, null, new Point(cx, cy + 12 * scale), 22 * scale, 5.2 * scale);

        dc.PushTransform(new TranslateTransform(cx, cy + 3 * scale));
        dc.PushTransform(new ScaleTransform(scale, scale));

        double wiggle = Math.Sin(st * 16.0) * 2.2;
        var stickerPen = new Pen(pal.StickerOutline, 6.0) { LineJoin = PenLineJoin.Round };
        var tailGeom = BuildTailGeometry(14, 1, 20 + Math.Sin(st * 12) * 14, false);
        var earL = BuildEarGeometry(-18.5, -3.0, -0.45);
        var earR = BuildEarGeometry(-10.5, -3.5, 0.25);

        for (int pass = 0; pass < 2; pass++)
        {
            bool isOut = pass == 0;
            Brush fill = isOut ? pal.StickerOutline : pal.Fur;
            Pen? p = isOut ? stickerPen : null;

            var tPen = new Pen(fill, isOut ? 9.5 : 4.0) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            dc.DrawGeometry(null, tPen, tailGeom);

            // 4 little paws sticking straight UP in the air!
            DrawLimbCapsule(dc, -7, -2, -9 + wiggle * 0.4, -13, isOut ? 9.6 : 4.8, fill);
            DrawLimbCapsule(dc, -2, -2, -2 - wiggle * 0.4, -14, isOut ? 9.6 : 4.8, fill);
            DrawLimbCapsule(dc, 5, -2, 6 + wiggle * 0.4, -13, isOut ? 9.6 : 4.8, fill);
            DrawLimbCapsule(dc, 10, -2, 11 - wiggle * 0.4, -12, isOut ? 9.6 : 4.8, fill);

            // Back-down body + tilted head with cute ears on left
            dc.DrawEllipse(fill, p, new Point(2, 2), 15.5, 8.2);
            dc.DrawGeometry(fill, p, earL);
            dc.DrawGeometry(fill, p, earR);
            dc.DrawEllipse(fill, p, new Point(-13.5, 1.5), 9.5, 8.5);
        }

        // Dizzy spiral/X eyes
        var dizzyPen = new Pen(pal.EyeRing, 1.7) { StartLineCap = PenLineCap.Round };
        dc.DrawEllipse(null, dizzyPen, new Point(-16.0, 0.5), 2.5, 2.5);
        dc.DrawEllipse(null, dizzyPen, new Point(-10.8, 0.5), 2.5, 2.5);

        if (showBones)
        {
            var bPen = new Pen(Freeze(Color.FromRgb(0xF4, 0x72, 0xB6)), 1.6);
            dc.DrawLine(bPen, new Point(-13.5, 1.5), new Point(12, 2));
        }

        dc.Pop();
        dc.Pop();

        // Orbiting golden dizzy stars above head!
        for (int i = 0; i < 3; i++)
        {
            double a = t * 5.2 + i * (Math.PI * 2.0 / 3.0);
            double sx = cx - 10 * scale + Math.Cos(a) * 14 * scale;
            double sy = cy - 16 * scale + Math.Sin(a) * 5.0 * scale;
            DrawStar4(dc, sx, sy, 3.8 * scale, GoldBrush);
        }
    }

    private static void DrawSleepingCat(DrawingContext dc, double cx, double cy, double scale, CatPalette pal, double t, bool showBones, double dpiScale)
    {
        double breath = Math.Sin(t * 2.2) * 0.8;
        dc.DrawEllipse(ShadowDarkBrush, null, new Point(cx, cy + 12.5 * scale), 19.5 * scale, 4.8 * scale);

        dc.PushTransform(new TranslateTransform(cx, cy + 3.5 * scale));
        dc.PushTransform(new ScaleTransform(scale, scale));

        var earL = BuildEarGeometry(-11.5, -5.0, -0.25);
        var earR = BuildEarGeometry(-3.0, -5.5, 0.22);
        var stickerPen = new Pen(pal.StickerOutline, 6.0) { LineJoin = PenLineJoin.Round };

        for (int pass = 0; pass < 2; pass++)
        {
            Brush f = pass == 0 ? pal.StickerOutline : pal.Fur;
            Pen? p = pass == 0 ? stickerPen : null;

            dc.DrawEllipse(f, p, new Point(2.5, 1.5), 15.0, 9.2 + breath * 0.5);
            dc.DrawGeometry(f, p, earL);
            dc.DrawGeometry(f, p, earR);
            dc.DrawEllipse(f, p, new Point(-7.5, 1.0), 9.6, 8.4);
        }

        // Peaceful closed curved eyelids
        var sleepPen = new Pen(pal.EyeRing, 1.7) { StartLineCap = PenLineCap.Round };
        DrawArc(dc, sleepPen, new Point(-12.2, 1.6), new Point(-8.2, 1.6), 2.4);
        DrawArc(dc, sleepPen, new Point(-6.2, 1.6), new Point(-2.2, 1.6), 2.4);

        if (showBones)
        {
            var bPen = new Pen(Freeze(Color.FromRgb(0x60, 0xA5, 0xFA)), 1.5);
            dc.DrawEllipse(null, bPen, new Point(0, 1.5), 11, 5.5);
        }

        dc.Pop();
        dc.Pop();

        // Floating rising "Z z" bubbles
        for (int i = 0; i < 2; i++)
        {
            double phase = (t * 0.65 + i * 0.5) % 1.0;
            byte alpha = (byte)(220 * Math.Sin(phase * Math.PI));
            double zx = cx + (8 + phase * 10 + i * 5) * scale;
            double zy = cy - (8 + phase * 18) * scale;
            var ft = new FormattedText(
                i == 0 ? "z" : "Z",
                CultureInfo.InvariantCulture,
                System.Windows.FlowDirection.LeftToRight,
                ComicTypeface,
                (9.0 + i * 2.5) * scale,
                Freeze(Color.FromArgb(alpha, 0x7A, 0x86, 0x9A)),
                dpiScale);
            dc.DrawText(ft, new Point(zx, zy));
        }
    }

    private static void DrawMeowSpeechBubble(DrawingContext dc, double bx, double by, double scale, double st, double dpiScale)
    {
        double pop = Math.Min(1.0, st / 0.14);
        double fade = st > 1.15 ? Math.Clamp(1.0 - (st - 1.15) / 0.30, 0, 1) : 1.0;
        double s = scale * (0.65 + 0.35 * pop);

        dc.PushOpacity(fade);
        dc.PushTransform(new TranslateTransform(bx, by));
        dc.PushTransform(new ScaleTransform(s, s));

        // White comic cloud pill with crisp black border (EXACTLY like the video!)
        var pen = new Pen(BlackInkBrush, 1.7);
        dc.DrawRoundedRectangle(StickerWhiteBrush, pen, new Rect(-24, -12, 48, 20), 10, 10);
        // Little thought dots below pill
        dc.DrawEllipse(StickerWhiteBrush, pen, new Point(-3, 11.5), 2.8, 2.0);
        dc.DrawEllipse(StickerWhiteBrush, pen, new Point(-6, 16.0), 1.7, 1.3);

        var ft = new FormattedText(
            "MEOW!",
            CultureInfo.InvariantCulture,
            System.Windows.FlowDirection.LeftToRight,
            ComicTypeface,
            10.5,
            BlackInkBrush,
            dpiScale);
        dc.DrawText(ft, new Point(-ft.Width / 2.0, -2.0 - ft.Height / 2.0));

        dc.Pop();
        dc.Pop();
        dc.Pop();
    }

    private static void DrawPurrEffects(DrawingContext dc, double cx, double cy, double scale, double st)
    {
        // Vibrating purr waves on both sides
        double pulse = Math.Sin(st * 22.0) * 1.5;
        var wavePen = new Pen(Freeze(Color.FromArgb(0xB8, 0x8E, 0x8E, 0x93)), 1.6 * scale)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };
        DrawArc(dc, wavePen, new Point(cx - (22 + pulse) * scale, cy - 8 * scale), new Point(cx - (22 + pulse) * scale, cy + 6 * scale), -4.5 * scale, vertical: true);
        DrawArc(dc, wavePen, new Point(cx + (22 + pulse) * scale, cy - 8 * scale), new Point(cx + (22 + pulse) * scale, cy + 6 * scale), 4.5 * scale, vertical: true);

        // Rising golden hearts!
        for (int i = 0; i < 2; i++)
        {
            double phase = (st * 1.05 + i * 0.45) % 1.0;
            byte a = (byte)(240 * Math.Sin(phase * Math.PI));
            double hx = cx + (i == 0 ? 14 : -13) * scale + Math.Sin(phase * 5) * 3 * scale;
            double hy = cy - (18 + phase * 20) * scale;
            DrawHeart(dc, hx, hy, (5.2 - i * 0.8) * scale, Freeze(Color.FromArgb(a, 0xF6, 0xC1, 0x36)));
        }
    }

    private static void DrawLoadingHalo(DrawingContext dc, double cx, double cy, double scale, double t)
    {
        for (int i = 0; i < 6; i++)
        {
            double a = t * 5.0 + i * (Math.PI / 3.0);
            double px = cx + Math.Cos(a) * 6.5 * scale;
            double py = cy + Math.Sin(a) * 3.0 * scale;
            byte alpha = (byte)(95 + 160 * ((i + 1) / 6.0));
            dc.DrawEllipse(Freeze(Color.FromArgb(alpha, 0xF6, 0xC1, 0x36)), null, new Point(px, py), 1.8 * scale, 1.8 * scale);
        }
    }

    private static void DrawSkeletonOverlay(
        DrawingContext dc,
        double headX, double headY,
        double flX, double flY, double frX, double frY,
        double blX, double blY, double brX, double brY,
        bool isSitting)
    {
        var spinePen = new Pen(Freeze(Color.FromRgb(0xF5, 0x9E, 0x0B)), 1.5);
        var legPen = new Pen(Freeze(Color.FromRgb(0x38, 0xBD, 0xF8)), 1.4);
        var headPen = new Pen(Freeze(Color.FromRgb(0x4A, 0xDE, 0x80)), 1.4);
        var tailPen = new Pen(Freeze(Color.FromRgb(0xC0, 0x84, 0xFC)), 1.4);
        var jointBrush = StickerWhiteBrush;

        Point neck = new(headX * 0.6, headY + 6);
        Point hip = new(isSitting ? -2 : -10, isSitting ? 6 : 2);
        Point head = new(headX, headY);

        dc.DrawLine(spinePen, hip, neck);
        dc.DrawLine(headPen, neck, head);
        dc.DrawLine(headPen, head, new Point(headX - 6, headY - 12));
        dc.DrawLine(headPen, head, new Point(headX + 5, headY - 12));
        dc.DrawLine(tailPen, hip, new Point(hip.X - 6, hip.Y - 14));

        if (!isSitting)
        {
            dc.DrawLine(legPen, neck, new Point(flX, flY));
            dc.DrawLine(legPen, neck, new Point(frX, frY));
            dc.DrawLine(legPen, hip, new Point(blX, blY));
            dc.DrawLine(legPen, hip, new Point(brX, brY));
        }

        foreach (var pt in new[] { head, neck, hip })
            dc.DrawEllipse(jointBrush, null, pt, 1.8, 1.8);
    }

    private static void DrawLimbCapsule(DrawingContext dc, double x1, double y1, double x2, double y2, double thickness, Brush brush)
    {
        var pen = new Pen(brush, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        dc.DrawLine(pen, new Point(x1, y1), new Point(x2, y2));
    }

    private static PathGeometry BuildEarGeometry(double x, double y, double tilt)
    {
        var g = new PathGeometry();
        double tipX = x + tilt * 10.0;
        double tipY = y - 8.2;
        var f = new PathFigure(new Point(x - 4.0, y + 2.5),
        [
            new QuadraticBezierSegment(new Point(x - 2.0, tipY + 1.0), new Point(tipX, tipY), true),
            new QuadraticBezierSegment(new Point(x + 3.2, tipY + 1.5), new Point(x + 4.4, y + 2.5), true)
        ], true);
        g.Figures.Add(f);
        return g;
    }

    private static PathGeometry BuildTailGeometry(double sx, double sy, double angleDeg, bool sitting)
    {
        double rad = angleDeg * Math.PI / 180.0;
        var g = new PathGeometry();
        Point p0 = new(sx, sy);
        Point p1, p2;
        if (sitting)
        {
            p1 = new Point(sx - 10 + Math.Sin(rad) * 4, sy + 2);
            p2 = new Point(sx - 17 + Math.Sin(rad) * 5, sy - 4);
        }
        else
        {
            p1 = new Point(sx - 5.0 - Math.Sin(rad) * 6.0, sy - 9.0);
            p2 = new Point(sx - 3.0 + Math.Sin(rad) * 11.0, sy - 20.5);
        }

        var f = new PathFigure(p0, [new QuadraticBezierSegment(p1, p2, true)], false);
        g.Figures.Add(f);
        return g;
    }

    private static void DrawArc(DrawingContext dc, Pen pen, Point p1, Point p2, double curveOffset, bool vertical = false)
    {
        Point ctrl = vertical
            ? new Point((p1.X + p2.X) / 2.0 + curveOffset, (p1.Y + p2.Y) / 2.0)
            : new Point((p1.X + p2.X) / 2.0, (p1.Y + p2.Y) / 2.0 + curveOffset);
        var g = new PathGeometry();
        g.Figures.Add(new PathFigure(p1, [new QuadraticBezierSegment(ctrl, p2, true)], false));
        dc.DrawGeometry(null, pen, g);
    }

    private static void DrawHeart(DrawingContext dc, double x, double y, double size, Brush brush)
    {
        var g = new PathGeometry();
        var f = new PathFigure(new Point(x, y + size * 0.65),
        [
            new BezierSegment(new Point(x - size * 1.1, y - size * 0.05), new Point(x - size * 0.85, y - size * 0.95), new Point(x, y - size * 0.35), true),
            new BezierSegment(new Point(x + size * 0.85, y - size * 0.95), new Point(x + size * 1.1, y - size * 0.05), new Point(x, y + size * 0.65), true)
        ], true);
        g.Figures.Add(f);
        dc.DrawGeometry(brush, null, g);
    }

    private static void DrawStar4(DrawingContext dc, double x, double y, double r, Brush brush)
    {
        double inner = r * 0.35;
        var g = new PathGeometry();
        var f = new PathFigure(new Point(x, y - r),
        [
            new LineSegment(new Point(x + inner, y - inner), true),
            new LineSegment(new Point(x + r, y), true),
            new LineSegment(new Point(x + inner, y + inner), true),
            new LineSegment(new Point(x, y + r), true),
            new LineSegment(new Point(x - inner, y + inner), true),
            new LineSegment(new Point(x - r, y), true),
            new LineSegment(new Point(x - inner, y - inner), true)
        ], true);
        g.Figures.Add(f);
        dc.DrawGeometry(brush, null, g);
    }

    private static SolidColorBrush Freeze(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
