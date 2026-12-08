using WirelessBatteryMonitor.Models;

namespace WirelessBatteryMonitor.Services.Winter;

public readonly record struct DesktopWindowRect(
    long HandleKey,
    double Left,
    double Top,
    double Right,
    double Bottom)
{
    public double Width => Right - Left;
    public double Height => Bottom - Top;
}

public struct SnowflakeParticle
{
    public double X;
    public double Y;
    public double Radius;
    public double SpeedY;
    public double DriftPhase;
    public double DriftAmplitude;
    public double Opacity;
    public byte Layer; // 0 = far, 1 = mid, 2 = near
}

public struct SnowBurstParticle
{
    public bool Active;
    public double X;
    public double Y;
    public double Vx;
    public double Vy;
    public double Radius;
    public double Life;    // 1.0 -> 0.0
    public bool IsSmoke;   // Subtle tractor exhaust / cabin smoke puff
}

/// <summary>
/// A physical snow clump shed when a desktop window is minimized, hidden, closed, or dragged sharply.
/// Falls down with gravity and accumulates directly onto lower open windows or the bottom taskbar snowbank!
/// </summary>
public struct FallingSnowClump
{
    public bool Active;
    public double X;
    public double Y;
    public double Vx;
    public double Vy;
    public double Radius;
    public float SnowAmount;
    public double FlutterPhase;
}

public sealed class SnowdriftSurface
{
    public const double BinWidthPx = 6.0;

    public long HandleKey { get; }
    public bool IsTaskbar { get; }
    public double Left { get; private set; }
    public double Top { get; private set; }
    public double Right { get; private set; }
    public double MaxHeightPx { get; }
    public float[] Heights { get; private set; }
    public bool[] Occluded { get; private set; }
    public double RolledSnowScore { get; set; }
    public long GeometryVersion { get; private set; } = 1;
    public long OcclusionHash { get; private set; }

    public double Width => Right - Left;
    public int BinCount => Heights.Length;

    public void MarkDirty() => GeometryVersion++;

    internal void SetOcclusionHash(long hash)
    {
        if (OcclusionHash != hash)
        {
            OcclusionHash = hash;
            GeometryVersion++;
        }
    }

    public SnowdriftSurface(long handleKey, bool isTaskbar, double left, double top, double right, double maxHeightPx)
    {
        HandleKey = handleKey;
        IsTaskbar = isTaskbar;
        Left = left;
        Top = top;
        Right = right;
        MaxHeightPx = maxHeightPx;

        int bins = Math.Max(4, (int)Math.Ceiling((right - left) / BinWidthPx));
        Heights = new float[bins];
        Occluded = new bool[bins];
    }

    public void UpdateBounds(double left, double top, double right)
    {
        bool moved = Math.Abs(left - Left) > 0.5 || Math.Abs(top - Top) > 0.5 || Math.Abs(right - Right) > 0.5;
        bool resized = Math.Abs((right - left) - (Right - Left)) > BinWidthPx;
        Left = left;
        Top = top;
        Right = right;

        if (resized)
        {
            int newBins = Math.Max(4, (int)Math.Ceiling(Math.Max(24, right - left) / BinWidthPx));
            var next = new float[newBins];
            int copy = Math.Min(Heights.Length, newBins);
            Array.Copy(Heights, next, copy);
            Heights = next;
            Occluded = new bool[newBins];
        }

        if (moved || resized)
            GeometryVersion++;
    }

    public double GetAverageHeight()
    {
        if (Heights.Length == 0) return 0;
        double sum = 0;
        for (int i = 0; i < Heights.Length; i++)
            sum += Heights[i];
        return sum / Heights.Length;
    }

    public void DepositAt(double worldX, float amount)
    {
        int center = WorldXToBin(worldX);
        if (center < 0 || center >= Heights.Length || Occluded[center])
            return;

        // Soft Gaussian pillowy deposit across neighboring bins so snowbanks always look organic & fluffy
        AddBin(center, amount);
        AddBin(center - 1, amount * 0.72f);
        AddBin(center + 1, amount * 0.72f);
        AddBin(center - 2, amount * 0.35f);
        AddBin(center + 2, amount * 0.35f);
    }

    public int WorldXToBin(double worldX)
    {
        if (worldX < Left || worldX > Right) return -1;
        return Math.Clamp((int)((worldX - Left) / BinWidthPx), 0, Heights.Length - 1);
    }

    public double BinToWorldX(int bin) => Left + (bin + 0.5) * BinWidthPx;

    public void Clear()
    {
        Array.Clear(Heights);
        RolledSnowScore = 0;
        GeometryVersion++;
    }

    private void AddBin(int idx, float delta)
    {
        if (idx < 0 || idx >= Heights.Length || Occluded[idx])
            return;

        // Slightly taper snow naturally near window corners (within 2 bins of edges)
        double edgeFactor = 1.0;
        if (!IsTaskbar)
        {
            int distEdge = Math.Min(idx, Heights.Length - 1 - idx);
            if (distEdge == 0) edgeFactor = 0.45;
            else if (distEdge == 1) edgeFactor = 0.75;
        }

        float cap = (float)(MaxHeightPx * edgeFactor);
        float next = Math.Min(cap, Heights[idx] + delta);
        if (Math.Abs(next - Heights[idx]) > 0.01f)
        {
            Heights[idx] = next;
            GeometryVersion++;
        }
    }
}

public sealed class WindowSnowman
{
    public long SurfaceKey { get; set; }
    public double RelativeX { get; set; } // Offset from Surface.Left
    public double Scale { get; set; } = 1.0;
    public double SpawnProgress { get; set; } // 0 -> 1 pop-in animation
    public int ScarfVariant { get; set; }     // 0 = red, 1 = blue, 2 = emerald
}

public sealed class SnowballEntity
{
    public int Id { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
    public double Vx { get; set; }
    public double Vy { get; set; }
    public double Radius { get; set; } = 7.0;
    public double RollAngle { get; set; }
    public bool IsHeld { get; set; }
    public bool IsRollingOnSnow { get; set; }
    public long SurfaceKey { get; set; } // 0 = airborne/held, TaskbarSurfaceKey or window HandleKey = resting
    public double RelativeX { get; set; }
    public int StackCount { get; set; } = 1; // 1 = single ball, 2 = 2-ball stack waiting for 3rd ball (head) -> snowman!
    public double SecondRadius { get; set; }

    public double TopY => StackCount >= 2
        ? Y - Radius - SecondRadius * 1.65
        : Y - Radius;
}

public sealed class SnowplowState
{
    public bool IsActive { get; set; }
    public double X { get; set; }
    public double SpeedPxPerSec { get; set; } = 128.0;
    public double WheelAngle { get; set; }
    public double WaddlePhase { get; set; }
    public double SmokeCooldown { get; set; }
    public double CooldownAfterRunSec { get; set; }
}

/// <summary>
/// Pure, zero-allocation-per-frame Winter Desktop simulation engine:
/// falling parallax snow, real window top-edge Z-order snowdrifts, taskbar snowbanks,
/// passive cursor snow sweeping, interactive snowmen on windows, and autonomous snowplow clearing.
/// 100% unit-testable with no Win32 or WPF runtime dependency.
/// </summary>
public sealed class WinterSnowEngine
{
    public const long TaskbarSurfaceKey = -1001L;
    public const int MaxFlakes = 320;
    public const int MaxBurstParticles = 240;
    public const int MaxFallingClumps = 380;
    public const int MaxSnowmen = 8;
    public const int MaxSnowballs = 16;

    private readonly Random _rng;
    private readonly SnowflakeParticle[] _flakes = new SnowflakeParticle[MaxFlakes];
    private readonly SnowBurstParticle[] _bursts = new SnowBurstParticle[MaxBurstParticles];
    private readonly FallingSnowClump[] _fallingClumps = new FallingSnowClump[MaxFallingClumps];
    private readonly Dictionary<long, SnowdriftSurface> _windowSurfaces = new();
    private readonly List<SnowdriftSurface> _orderedWindowSurfaces = new();
    private readonly List<DesktopWindowRect> _occludingWindows = new();
    private readonly List<WindowSnowman> _snowmen = new();
    private readonly List<SnowballEntity> _snowballs = new();

    private int _activeFlakeCount = 180;
    private int _burstCursor;
    private int _clumpCursor;
    private int _nextSnowballId = 1;
    private double _lastCursorX = double.NaN;
    private double _lastCursorY = double.NaN;
    private double _elapsedTime;
    private double _clearWaveLastX = -1.0;

    public double ScreenWidth { get; private set; }
    public double ScreenHeight { get; private set; }
    public double TaskbarTopY { get; private set; }

    public SnowdriftSurface TaskbarSurface { get; private set; }
    public SnowplowState Plow { get; } = new();
    public double ElapsedTime => _elapsedTime;

    public ReadOnlySpan<SnowflakeParticle> ActiveFlakes => _flakes.AsSpan(0, _activeFlakeCount);
    public ReadOnlySpan<SnowBurstParticle> BurstParticles => _bursts;
    public ReadOnlySpan<FallingSnowClump> FallingClumps => _fallingClumps;
    public IReadOnlyList<SnowdriftSurface> WindowSurfaces => _orderedWindowSurfaces;
    public IReadOnlyList<DesktopWindowRect> OccludingWindows => _occludingWindows;
    public long OcclusionVersion { get; private set; } = 1;
    public IReadOnlyList<WindowSnowman> Snowmen => _snowmen;
    public IReadOnlyList<SnowballEntity> Snowballs => _snowballs;
    public SnowballEntity? ActiveHeldSnowball { get; private set; }
    public SnowballEntity? SnapTargetSnowball { get; private set; }

    // Animated cursor tool visual (Варежка / Лопата) — fades in smoothly ONLY when near snowdrifts!
    public double CursorVisualX { get; private set; }
    public double CursorVisualY { get; private set; }
    public double CursorVisualAngle { get; private set; }
    public double CursorVisualAlpha { get; private set; }

    // Shimmering full-screen sweep wave ("Убрать всё сразу"): -1 = idle, 0..1 = sweeping left to right
    public double ClearWaveProgress { get; private set; } = -1.0;

    public WinterSnowEngine(double screenWidth, double screenHeight, double taskbarTopY, int? seed = null)
    {
        _rng = seed.HasValue ? new Random(seed.Value) : new Random();
        ScreenWidth = Math.Max(320, screenWidth);
        ScreenHeight = Math.Max(240, screenHeight);
        TaskbarTopY = Math.Clamp(taskbarTopY, 100, ScreenHeight);

        TaskbarSurface = new SnowdriftSurface(TaskbarSurfaceKey, isTaskbar: true, 0, TaskbarTopY, ScreenWidth, maxHeightPx: 34.0);
        InitializeAllFlakes();
    }

    public void Resize(double screenWidth, double screenHeight, double taskbarTopY)
    {
        ScreenWidth = Math.Max(320, screenWidth);
        ScreenHeight = Math.Max(240, screenHeight);
        TaskbarTopY = Math.Clamp(taskbarTopY, 100, ScreenHeight);
        TaskbarSurface.UpdateBounds(0, TaskbarTopY, ScreenWidth);
        OcclusionVersion++;
    }

    /// <summary>
    /// Fast AABB occlusion test: returns true when a snowflake circle lies completely inside any open window
    /// (excluding the 1px top rim so flakes seamlessly reach and land on window top snowdrifts).
    /// </summary>
    public bool IsFlakeFullyOccluded(double x, double y, double radius)
    {
        for (int i = 0; i < _occludingWindows.Count; i++)
        {
            var r = _occludingWindows[i];
            if (x - radius >= r.Left && x + radius <= r.Right &&
                y - radius >= r.Top + 1.0 && y + radius <= r.Bottom)
            {
                return true;
            }
        }
        return false;
    }

    public void ApplyIntensity(SnowIntensity intensity)
    {
        _activeFlakeCount = intensity switch
        {
            SnowIntensity.Light => 95,
            SnowIntensity.Blizzard => 310,
            _ => 185
        };
    }

    /// <summary>
    /// Updates tracked open desktop windows in Z-order (index 0 = topmost foreground window):
    /// 1) Populates OccludingWindows (ALL visible open windows including maximized ones) so falling snow
    ///    is clipped strictly behind every open window and never flies over user apps.
    /// 2) Populates WindowSurfaces (windows with space along their top edge) for snowdrifts &amp; garlands,
    ///    clipping occluded segments of lower windows.
    /// </summary>
    public void SyncDesktopWindows(IReadOnlyList<DesktopWindowRect> visibleWindowsTopToBottom)
    {
        // 1. Update full occluding window rect list (change-tracked so WPF clip geometry rebuilds only when windows move)
        var nextOccluding = new List<DesktopWindowRect>(visibleWindowsTopToBottom.Count);
        for (int i = 0; i < visibleWindowsTopToBottom.Count; i++)
        {
            var rect = visibleWindowsTopToBottom[i];
            if (rect.Width < 100 || rect.Height < 50)
                continue;
            double cl = Math.Max(0, rect.Left);
            double ct = Math.Max(0, rect.Top);
            double cr = Math.Min(ScreenWidth, rect.Right);
            double cb = Math.Min(ScreenHeight, rect.Bottom);
            if (cr - cl >= 80 && cb - ct >= 40)
            {
                nextOccluding.Add(new DesktopWindowRect(rect.HandleKey, cl, ct, cr, cb));
            }
        }

        bool occludingChanged = nextOccluding.Count != _occludingWindows.Count;
        if (!occludingChanged)
        {
            for (int i = 0; i < nextOccluding.Count; i++)
            {
                var a = nextOccluding[i];
                var b = _occludingWindows[i];
                if (a.HandleKey != b.HandleKey ||
                    Math.Abs(a.Left - b.Left) > 0.75 ||
                    Math.Abs(a.Top - b.Top) > 0.75 ||
                    Math.Abs(a.Right - b.Right) > 0.75 ||
                    Math.Abs(a.Bottom - b.Bottom) > 0.75)
                {
                    occludingChanged = true;
                    break;
                }
            }
        }

        if (occludingChanged)
        {
            _occludingWindows.Clear();
            _occludingWindows.AddRange(nextOccluding);
            OcclusionVersion++;
        }

        var seen = new HashSet<long>();
        _orderedWindowSurfaces.Clear();

        for (int i = 0; i < visibleWindowsTopToBottom.Count; i++)
        {
            var rect = visibleWindowsTopToBottom[i];
            if (rect.Width < 120 || rect.Height < 60 || rect.Top < 12 || rect.Top > TaskbarTopY - 24)
                continue;

            double clampedLeft = Math.Max(0, rect.Left);
            double clampedRight = Math.Min(ScreenWidth, rect.Right);
            if (clampedRight - clampedLeft < 100)
                continue;

            seen.Add(rect.HandleKey);

            if (!_windowSurfaces.TryGetValue(rect.HandleKey, out var surface))
            {
                surface = new SnowdriftSurface(rect.HandleKey, isTaskbar: false, clampedLeft, rect.Top, clampedRight, maxHeightPx: 15.0);
                _windowSurfaces[rect.HandleKey] = surface;
            }
            else
            {
                // If user sharply moved a snow-covered window (>28px jump), shed loose snow downward!
                double movedDist = Math.Abs(rect.Top - surface.Top) + Math.Abs(clampedLeft - surface.Left);
                if (movedDist > 28.0)
                {
                    SpawnAvalancheFromSurface(surface, fraction: 0.55f);
                }
                surface.UpdateBounds(clampedLeft, rect.Top, clampedRight);
            }

            // Mark any bin covered by a higher Z-order window as occluded
            long occHash = 17;
            bool anyHeightCleared = false;
            for (int b = 0; b < surface.BinCount; b++)
            {
                double bx = surface.BinToWorldX(b);
                double by = surface.Top;
                bool occluded = false;

                for (int higher = 0; higher < i; higher++)
                {
                    var h = visibleWindowsTopToBottom[higher];
                    if (bx >= h.Left - 2 && bx <= h.Right + 2 && by >= h.Top - 10 && by <= h.Bottom + 4)
                    {
                        occluded = true;
                        break;
                    }
                }

                surface.Occluded[b] = occluded;
                if (occluded && surface.Heights[b] > 0f)
                {
                    surface.Heights[b] = 0;
                    anyHeightCleared = true;
                }
                occHash = unchecked(occHash * 31 + (occluded ? 1 : 0));
            }

            surface.SetOcclusionHash(occHash);
            if (anyHeightCleared)
                surface.MarkDirty();

            _orderedWindowSurfaces.Add(surface);
        }

        // Hidden / minimized / closed windows cascade ALL their snow & snowmen down onto the bottom taskbar snowbank!
        var toRemove = _windowSurfaces.Keys.Where(k => !seen.Contains(k)).ToList();
        foreach (var k in toRemove)
        {
            if (_windowSurfaces.TryGetValue(k, out var hiddenSurface))
            {
                SpawnAvalancheFromSurface(hiddenSurface, fraction: 1.0f);

                for (int m = _snowmen.Count - 1; m >= 0; m--)
                {
                    if (_snowmen[m].SurfaceKey == k)
                    {
                        SpawnAvalancheFromSnowman(_snowmen[m], hiddenSurface);
                        _snowmen.RemoveAt(m);
                    }
                }
            }

            _windowSurfaces.Remove(k);
            for (int i = 0; i < _snowballs.Count; i++)
            {
                if (_snowballs[i].SurfaceKey == k)
                {
                    _snowballs[i].SurfaceKey = 0; // Gently fall to lower window or taskbar
                    _snowballs[i].Vy = 18;
                }
            }
        }
    }

    public void TriggerSnowplowNow()
    {
        if (Plow.IsActive) return;
        Plow.IsActive = true;
        Plow.X = -115.0;
        Plow.CooldownAfterRunSec = 0;
    }

    public bool SpawnSnowmanOnBestSurface()
    {
        SnowdriftSurface? target = _orderedWindowSurfaces.FirstOrDefault(s =>
            s.Width >= 180 && !_snowmen.Any(m => m.SurfaceKey == s.HandleKey));

        target ??= TaskbarSurface;

        if (_snowmen.Count >= MaxSnowmen)
            _snowmen.RemoveAt(0);

        double relX = target.IsTaskbar
            ? Math.Clamp(ScreenWidth * (0.22 + _rng.NextDouble() * 0.56), 90, ScreenWidth - 90)
            : Math.Clamp(target.Width * (0.18 + _rng.NextDouble() * 0.64), 36, Math.Max(40, target.Width - 36));

        // Ensure a cozy snow pedestal under the snowman
        double worldX = target.Left + relX;
        for (int dx = -18; dx <= 18; dx += 6)
            target.DepositAt(worldX + dx, 5.5f);

        _snowmen.Add(new WindowSnowman
        {
            SurfaceKey = target.HandleKey,
            RelativeX = relX,
            Scale = target.IsTaskbar ? 1.15 : 0.92,
            SpawnProgress = 0.05,
            ScarfVariant = _rng.Next(3)
        });

        SpawnSnowBurst(worldX, target.Top - 16, count: 14, baseVx: 0, baseVy: -45);
        return true;
    }

    public void ClearAllSnow()
    {
        TaskbarSurface.Clear();
        foreach (var s in _windowSurfaces.Values)
            s.Clear();
        _snowmen.Clear();
        _snowballs.Clear();
        Array.Clear(_fallingClumps);
        ActiveHeldSnowball = null;
        SnapTargetSnowball = null;
        Plow.IsActive = false;
        ClearWaveProgress = -1.0;
        _clearWaveLastX = -1.0;
    }

    /// <summary>
    /// Sweeps away all snowdrifts, loose snowballs, and snowmen across the whole screen
    /// in a crisp, joyful left-to-right sparkling wind wave ("Убрать всё сразу").
    /// </summary>
    public void ClearAllSnowWithWave()
    {
        ActiveHeldSnowball = null;
        SnapTargetSnowball = null;
        ClearWaveProgress = 0.0;
        _clearWaveLastX = -20.0;
    }

    /// <summary>
    /// Interactive Snowball mode ("Снежки и снеговики"): press LMB to either pick up an existing
    /// snowball or start rolling a fresh snowball right on a snowdrift or anywhere on screen!
    /// </summary>
    public SnowballEntity BeginSnowballDrag(double x, double y)
    {
        // First check if clicking near an existing resting snowball to pick it up & carry
        for (int i = _snowballs.Count - 1; i >= 0; i--)
        {
            var sb = _snowballs[i];
            if (sb.IsHeld) continue;

            double centerY = sb.StackCount >= 2 ? (sb.Y + sb.TopY) * 0.5 : sb.Y;
            double hitRadius = Math.Max(sb.Radius, sb.SecondRadius) + 18.0;
            if (Math.Abs(x - sb.X) <= hitRadius && Math.Abs(y - centerY) <= hitRadius + (sb.StackCount >= 2 ? sb.SecondRadius : 0))
            {
                if (sb.StackCount >= 2)
                {
                    // Lift the top ball off a 2-ball stack cleanly!
                    double topR = sb.SecondRadius > 3 ? sb.SecondRadius : 7.5;
                    sb.StackCount = 1;
                    sb.SecondRadius = 0;

                    var lifted = new SnowballEntity
                    {
                        Id = _nextSnowballId++,
                        X = x,
                        Y = y,
                        Radius = topR,
                        IsHeld = true,
                        SurfaceKey = 0
                    };
                    AddSnowballCapped(lifted);
                    ActiveHeldSnowball = lifted;
                    UpdateSnapTarget(lifted);
                    SpawnSnowBurst(x, y, count: 6, baseVx: 0, baseVy: -35);
                    return lifted;
                }

                sb.IsHeld = true;
                sb.IsRollingOnSnow = false;
                sb.SurfaceKey = 0;
                sb.Vx = 0;
                sb.Vy = 0;
                ActiveHeldSnowball = sb;
                UpdateSnapTarget(sb);
                SpawnSnowBurst(sb.X, sb.Y, count: 6, baseVx: 0, baseVy: -30);
                return sb;
            }
        }

        // Otherwise start rolling a fresh snowball!
        var fresh = new SnowballEntity
        {
            Id = _nextSnowballId++,
            X = x,
            Y = y,
            Radius = 6.2,
            IsHeld = true,
            IsRollingOnSnow = FindNearbySnowSurface(x, y, out _) is not null,
            SurfaceKey = 0
        };
        AddSnowballCapped(fresh);
        ActiveHeldSnowball = fresh;
        UpdateSnapTarget(fresh);
        SpawnSnowBurst(x, y, count: 5, baseVx: 0, baseVy: -25);
        return fresh;
    }

    /// <summary>
    /// Moves the currently held snowball with the mouse: rolling along snowdrifts carves a trail
    /// and grows the ball smoothly from 6px up to 15.5px; bringing it near another ball shows snap highlight!
    /// </summary>
    public void UpdateSnowballDrag(double x, double y, double dx, double dy)
    {
        var ball = ActiveHeldSnowball;
        if (ball is null) return;

        double dist = Math.Sqrt(dx * dx + dy * dy);
        ball.X = x;
        ball.Y = y;
        ball.Vx = Math.Clamp(dx * 22.0, -480, 480);
        ball.Vy = Math.Clamp(dy * 22.0, -480, 480);
        ball.RollAngle += dist / Math.Max(4.0, ball.Radius);

        // Rolling near a window or taskbar snowdrift gathers snow & grows the snowball!
        var surf = FindNearbySnowSurface(x, y, out double snowHeight);
        if (surf is not null && dist >= 1.2)
        {
            ball.IsRollingOnSnow = true;
            float carved = CarveForSnowball(surf, x, Math.Max(14.0, ball.Radius * 1.4));
            double growth = (carved > 0.2f ? 0.045 * dist + carved * 0.14 : 0.022 * dist);
            ball.Radius = Math.Min(15.5, ball.Radius + growth);
            if (dist > 3.0 && _rng.NextDouble() < 0.55)
            {
                SpawnSnowBurst(x, surf.Top - 4, count: 2, baseVx: -dx * 2.2, baseVy: -32);
            }
        }
        else
        {
            ball.IsRollingOnSnow = false;
            // Even rolling across open snowy desktop gently packs snow up to medium size
            if (dist >= 2.5 && ball.Radius < 12.0 && snowHeight >= 0)
            {
                ball.Radius = Math.Min(12.0, ball.Radius + dist * 0.008);
            }
        }

        UpdateSnapTarget(ball);
    }

    /// <summary>
    /// Drops or tosses the held snowball:
    /// - If released over another snowball -> stacks cleanly (2 balls -> 3rd ball completes a Snowman!)
    /// - If released on a window edge or taskbar -> settles right there
    /// - If flicked in air -> arcs with gravity and lands/stacks naturally!
    /// </summary>
    public bool ReleaseSnowballDrag(double x, double y)
    {
        var ball = ActiveHeldSnowball;
        if (ball is null) return false;

        ball.X = x;
        ball.Y = y;
        ball.IsHeld = false;
        ball.IsRollingOnSnow = false;

        UpdateSnapTarget(ball);
        var snap = SnapTargetSnowball;

        ActiveHeldSnowball = null;
        SnapTargetSnowball = null;

        if (snap is not null)
        {
            return StackSnowballOnto(ball, snap);
        }

        // Check if placed gently right onto a window edge or taskbar
        double throwSpeed = Math.Sqrt(ball.Vx * ball.Vx + ball.Vy * ball.Vy);
        var surf = FindNearbySnowSurface(x, y, out _);
        if (surf is not null && throwSpeed < 240.0)
        {
            AnchorSnowballToSurface(ball, surf, x);
            ball.Vx *= 0.25;
            ball.Vy = 0;
            SpawnSnowBurst(ball.X, surf.Top - 4, count: 5, baseVx: 0, baseVy: -28);
            return false;
        }

        // Airborne toss with gravity
        ball.SurfaceKey = 0;
        return false;
    }

    public void CancelSnowballDrag()
    {
        if (ActiveHeldSnowball is not null)
        {
            ReleaseSnowballDrag(ActiveHeldSnowball.X, ActiveHeldSnowball.Y);
        }
        SnapTargetSnowball = null;
    }

    /// <summary>
    /// Seeds a showcase with snowballs, a 2-ball snowman stack + magnetic snap hint, and cursor visual for QA.
    /// </summary>
    public void SeedSnowballInteractivePreview(WinterCursorTool tool, double cursorX, double cursorY)
    {
        CursorVisualX = cursorX;
        CursorVisualY = cursorY;
        CursorVisualAlpha = 1.0;
        CursorVisualAngle = -0.25;

        if (tool == WinterCursorTool.Snowball)
        {
            var stackBase = new SnowballEntity
            {
                Id = _nextSnowballId++,
                SurfaceKey = TaskbarSurfaceKey,
                RelativeX = ScreenWidth * 0.62,
                X = ScreenWidth * 0.62,
                Y = TaskbarTopY - 13.5,
                Radius = 13.5,
                StackCount = 2,
                SecondRadius = 10.0
            };
            _snowballs.Add(stackBase);

            var looseBall = new SnowballEntity
            {
                Id = _nextSnowballId++,
                SurfaceKey = TaskbarSurfaceKey,
                RelativeX = ScreenWidth * 0.52,
                X = ScreenWidth * 0.52,
                Y = TaskbarTopY - 9.5,
                Radius = 9.5,
                StackCount = 1
            };
            _snowballs.Add(looseBall);

            var heldHead = new SnowballEntity
            {
                Id = _nextSnowballId++,
                X = stackBase.X + 8,
                Y = stackBase.TopY - 12,
                Radius = 7.4,
                IsHeld = true
            };
            _snowballs.Add(heldHead);
            ActiveHeldSnowball = heldHead;
            SnapTargetSnowball = stackBase;
        }
    }

    /// <summary>
    /// Seeds realistic snowdrifts, a snowman, and an active snowplow for instant visual QA screenshots.
    /// </summary>
    public void SeedPreviewScene(bool activateSnowplow = true)
    {
        for (int x = 0; x < ScreenWidth; x += 6)
        {
            float wave = (float)(14.0 + Math.Sin(x * 0.018) * 6.5 + Math.Cos(x * 0.043) * 3.5);
            TaskbarSurface.DepositAt(x, wave);
        }

        foreach (var ws in _orderedWindowSurfaces)
        {
            for (double x = ws.Left + 8; x < ws.Right - 8; x += 6)
            {
                double u = (x - ws.Left) / Math.Max(1.0, ws.Width);
                double edgeTaper = Math.Sin(Math.Clamp(u, 0.04, 0.96) * Math.PI);
                float h = (float)((7.5 + Math.Sin(x * 0.045) * 3.8 + Math.Cos(x * 0.11) * 2.1) * (0.55 + 0.45 * edgeTaper));
                ws.DepositAt(x, h);
            }
        }

        if (_orderedWindowSurfaces.Count > 0)
            SpawnSnowmanOnBestSurface();

        if (activateSnowplow)
        {
            Plow.IsActive = true;
            Plow.X = ScreenWidth * 0.36;
            // Clear snow behind the plow so preview shows real freshly-scraped path!
            for (int b = 0; b < TaskbarSurface.BinCount; b++)
            {
                if (TaskbarSurface.BinToWorldX(b) < Plow.X + 46)
                    TaskbarSurface.Heights[b] = Math.Min(TaskbarSurface.Heights[b], 2.0f);
            }
            TaskbarSurface.MarkDirty();
            SpawnSnowBurst(Plow.X + 52, TaskbarTopY - 12, count: 18, baseVx: 75, baseVy: -55);
        }
    }

    public void Step(double dtSeconds, WinterDesktopSettings settings, double cursorX, double cursorY, bool cursorValid)
    {
        double dt = Math.Clamp(dtSeconds, 0.001, 0.08);
        _elapsedTime += dt;

        ApplyIntensity(settings.Intensity);

        double windSpeed = settings.Intensity switch
        {
            SnowIntensity.Blizzard => 48.0 + Math.Sin(_elapsedTime * 0.7) * 26.0,
            SnowIntensity.Light => 8.0 + Math.Sin(_elapsedTime * 0.35) * 6.0,
            _ => 18.0 + Math.Sin(_elapsedTime * 0.45) * 14.0
        };

        // 1. Update falling snowflakes & deposit onto window edges / taskbar
        for (int i = 0; i < _activeFlakeCount; i++)
        {
            ref var f = ref _flakes[i];
            double prevY = f.Y;
            double flutter = Math.Sin(_elapsedTime * (1.2 + f.Layer * 0.5) + f.DriftPhase) * f.DriftAmplitude;
            double layerScale = 0.55 + f.Layer * 0.25;

            f.X += (windSpeed * layerScale + flutter) * dt;
            f.Y += f.SpeedY * (settings.Intensity == SnowIntensity.Blizzard ? 1.38 : 1.0) * dt;

            // Wrap horizontally cleanly
            if (f.X < -10) f.X += ScreenWidth + 20;
            else if (f.X > ScreenWidth + 10) f.X -= ScreenWidth + 20;

            bool landed = false;

            if (settings.AccumulateOnWindows && f.Layer >= 1)
            {
                // Check visible window top edges in Z-order
                for (int w = 0; w < _orderedWindowSurfaces.Count; w++)
                {
                    var surf = _orderedWindowSurfaces[w];
                    if (f.X < surf.Left || f.X > surf.Right)
                        continue;

                    int bin = surf.WorldXToBin(f.X);
                    if (bin < 0 || surf.Occluded[bin])
                        continue;

                    double snowTop = surf.Top - surf.Heights[bin];
                    if (prevY <= snowTop + 4.0 && f.Y >= snowTop)
                    {
                        surf.DepositAt(f.X, 0.58f + (float)f.Radius * 0.14f);
                        landed = true;
                        break;
                    }
                }
            }

            // Check bottom taskbar surface
            if (!landed)
            {
                int tbBin = TaskbarSurface.WorldXToBin(f.X);
                double tbSnowTop = tbBin >= 0 ? TaskbarSurface.Top - TaskbarSurface.Heights[tbBin] : TaskbarTopY;
                if (f.Y >= tbSnowTop)
                {
                    if (settings.AccumulateOnWindows)
                        TaskbarSurface.DepositAt(f.X, 0.72f + (float)f.Radius * 0.16f);
                    landed = true;
                }
            }

            if (landed || f.Y > ScreenHeight + 8)
            {
                RespawnFlakeAtTop(ref f);
            }
        }

        // 2. Passive cursor snow brushing (Варежка / Лопата) & animated tool visual (ZERO Win32 hooks!)
        if (cursorValid)
        {
            double dx = double.IsNaN(_lastCursorX) ? 0 : cursorX - _lastCursorX;
            double dy = double.IsNaN(_lastCursorY) ? 0 : cursorY - _lastCursorY;
            double speed = Math.Sqrt(dx * dx + dy * dy);
            double speedPerSec = speed / dt;

            UpdateCursorToolVisual(dt, settings, cursorX, cursorY, dx, dy, speedPerSec);

            if (settings.CursorSweepEnabled &&
                settings.CursorTool != WinterCursorTool.Snowball &&
                !double.IsNaN(_lastCursorX) &&
                speedPerSec >= 105.0 && speedPerSec <= 14000.0)
            {
                ProcessCursorSweep(dt, cursorX, cursorY, dx, dy, speed, speedPerSec, settings.CursorTool);
            }

            _lastCursorX = cursorX;
            _lastCursorY = cursorY;
        }
        else
        {
            CursorVisualAlpha = Math.Max(0.0, CursorVisualAlpha - dt * 5.0);
        }

        // 3. Update physical snowballs (gravity, rolling on window edges/taskbar, automatic landing stack!)
        UpdateSnowballs(dt);

        // 3.5. Update falling snow avalanche clumps shed from hidden/minimized windows -> pile up on taskbar!
        UpdateFallingClumps(dt, settings);

        // 4. Animate window snowmen pop-in
        for (int i = 0; i < _snowmen.Count; i++)
        {
            if (_snowmen[i].SpawnProgress < 1.0)
                _snowmen[i].SpawnProgress = Math.Min(1.0, _snowmen[i].SpawnProgress + dt * 3.8);
        }

        // 5. Shimmering full-screen snow clear wave ("Убрать всё сразу")
        UpdateClearWave(dt);

        // 6. Autonomous Snowplow cleaner along bottom taskbar drift
        UpdateSnowplow(dt, settings);

        // 7. Update flying snow burst & smoke particles (frame-rate independent damping for 60/120/144 Hz!)
        double burstDrag = Math.Pow(0.96, dt * 30.0);
        for (int i = 0; i < _bursts.Length; i++)
        {
            ref var p = ref _bursts[i];
            if (!p.Active) continue;

            p.X += p.Vx * dt;
            p.Y += p.Vy * dt;
            if (p.IsSmoke)
            {
                p.Vy -= 14.0 * dt; // Smoke floats gently upward
                p.Vx += windSpeed * 0.15 * dt;
                p.Radius += 3.5 * dt;
                p.Life -= dt * 0.85;
            }
            else
            {
                p.Vy += 260.0 * dt; // Gravity on snow puffs
                p.Vx *= burstDrag;
                p.Life -= dt * 1.65;
            }

            if (p.Life <= 0 || p.Y > ScreenHeight + 16)
                p.Active = false;
        }
    }

    private void SpawnAvalancheFromSurface(SnowdriftSurface surf, float fraction)
    {
        if (surf.BinCount < 2) return;

        // Keep total clump count lush and readable even on very wide windows
        int step = surf.BinCount > 75 ? 2 : 1;
        int burstSkip = 0;

        for (int b = 0; b < surf.BinCount; b += step)
        {
            if (surf.Occluded[b]) continue;
            float h = surf.Heights[b];
            if (h <= 0.7f) continue;

            float shed = h * Math.Clamp(fraction, 0.1f, 1.0f);
            surf.Heights[b] = Math.Max(0f, h - shed);

            double wx = surf.BinToWorldX(b);
            double wy = surf.Top - h * 0.45;
            int clumpsHere = shed >= 8.5f ? 2 : 1;

            for (int c = 0; c < clumpsHere; c++)
            {
                ref var clump = ref _fallingClumps[_clumpCursor];
                _clumpCursor = (_clumpCursor + 1) % _fallingClumps.Length;
                clump.Active = true;
                clump.X = wx + (_rng.NextDouble() - 0.5) * 14.0;
                clump.Y = wy - c * 7.0 + (_rng.NextDouble() - 0.5) * 14.0;
                clump.Vx = (_rng.NextDouble() - 0.5) * 76.0;
                // Natural organic snow shower: larger heavy clumps drop faster while fine powder trails behind!
                clump.Vy = -22.0 + _rng.NextDouble() * 125.0;
                clump.Radius = Math.Clamp(2.0 + shed * 0.19 + _rng.NextDouble() * 1.5, 2.0, 5.2);
                clump.SnowAmount = Math.Clamp((shed * step) / clumpsHere * 0.72f, 0.8f, 6.5f);
                clump.FlutterPhase = _rng.NextDouble() * Math.PI * 2.0;
            }

            if (++burstSkip % 5 == 0)
            {
                SpawnSnowBurst(wx, wy, count: 2, baseVx: (_rng.NextDouble() - 0.5) * 45, baseVy: -15);
            }
        }
        surf.MarkDirty();
    }

    private void SpawnAvalancheFromSnowman(WindowSnowman sm, SnowdriftSurface surf)
    {
        double wx = surf.Left + sm.RelativeX;
        double wy = surf.Top - 16.0 * sm.Scale;

        for (int i = 0; i < 16; i++)
        {
            ref var clump = ref _fallingClumps[_clumpCursor];
            _clumpCursor = (_clumpCursor + 1) % _fallingClumps.Length;
            clump.Active = true;
            clump.X = wx + (_rng.NextDouble() - 0.5) * 20.0;
            clump.Y = wy + (_rng.NextDouble() - 0.5) * 20.0;
            clump.Vx = (_rng.NextDouble() - 0.5) * 65.0;
            clump.Vy = 12.0 + _rng.NextDouble() * 60.0;
            clump.Radius = 2.6 + _rng.NextDouble() * 2.4;
            clump.SnowAmount = 2.0f;
            clump.FlutterPhase = _rng.NextDouble() * Math.PI * 2.0;
        }

        SpawnSnowBurst(wx, wy, count: 10, baseVx: 0, baseVy: -35);
    }

    private void UpdateFallingClumps(double dt, WinterDesktopSettings settings)
    {
        for (int i = 0; i < _fallingClumps.Length; i++)
        {
            ref var c = ref _fallingClumps[i];
            if (!c.Active) continue;

            double prevY = c.Y;
            // Heavier larger snow clumps accelerate faster; light powdery flakes flutter gently behind!
            double sizeFactor = Math.Clamp(c.Radius / 3.6, 0.52, 1.35);
            c.Vy = Math.Min(430.0 * sizeFactor, c.Vy + (480.0 * sizeFactor) * dt);
            c.X += (c.Vx + Math.Sin(_elapsedTime * 4.5 + c.FlutterPhase) * (24.0 / sizeFactor)) * dt;
            c.Vx *= Math.Pow(0.65, dt);
            c.Y += c.Vy * dt;

            if (c.X < 2) c.X = 2;
            else if (c.X > ScreenWidth - 2) c.X = ScreenWidth - 2;

            bool landed = false;

            // Can catch on a lower visible window edge along the way down
            if (settings.AccumulateOnWindows)
            {
                for (int w = 0; w < _orderedWindowSurfaces.Count; w++)
                {
                    var surf = _orderedWindowSurfaces[w];
                    if (c.X < surf.Left + 3 || c.X > surf.Right - 3) continue;
                    int bin = surf.WorldXToBin(c.X);
                    if (bin < 0 || surf.Occluded[bin]) continue;

                    double snowTop = surf.Top - surf.Heights[bin];
                    if (prevY <= snowTop + 6.0 && c.Y >= snowTop)
                    {
                        surf.DepositAt(c.X, c.SnowAmount * 0.72f);
                        if (_rng.NextDouble() < 0.35)
                            SpawnSnowBurst(c.X, snowTop - 2, count: 2, baseVx: c.Vx * 0.35, baseVy: -36);
                        c.Active = false;
                        landed = true;
                        break;
                    }
                }
            }

            // Land and pile up directly on the bottom taskbar snowbank!
            if (!landed)
            {
                int tbBin = TaskbarSurface.WorldXToBin(c.X);
                double tbSnowTop = tbBin >= 0 ? TaskbarSurface.Top - TaskbarSurface.Heights[tbBin] : TaskbarTopY;
                if (c.Y >= tbSnowTop)
                {
                    if (settings.AccumulateOnWindows)
                    {
                        TaskbarSurface.DepositAt(c.X, c.SnowAmount);
                    }
                    if (_rng.NextDouble() < 0.42)
                    {
                        SpawnSnowBurst(c.X, tbSnowTop - 3, count: 2, baseVx: c.Vx * 0.4 + (_rng.NextDouble() - 0.5) * 45, baseVy: -42 - _rng.NextDouble() * 30);
                    }
                    c.Active = false;
                }
                else if (c.Y > ScreenHeight + 16)
                {
                    c.Active = false;
                }
            }
        }
    }

    private void UpdateCursorToolVisual(double dt, WinterDesktopSettings settings, double cx, double cy, double dx, double dy, double speedPerSec)
    {
        CursorVisualX = cx;
        CursorVisualY = cy;

        if (speedPerSec >= 60.0)
        {
            double targetAngle = Math.Clamp((dx / dt) * 0.00095, -0.58, 0.58);
            CursorVisualAngle += (targetAngle - CursorVisualAngle) * Math.Min(1.0, dt * 14.0);
        }
        else
        {
            CursorVisualAngle *= Math.Max(0.0, 1.0 - dt * 6.0);
        }

        bool showTool = false;
        if (settings.CursorTool == WinterCursorTool.Snowball)
        {
            showTool = true;
        }
        else if (settings.CursorSweepEnabled)
        {
            // Show Варежка or Лопата smoothly ONLY when near a snowdrift so it never clutters regular work!
            var near = FindNearbySnowSurface(cx, cy, out double h, verticalMargin: 44.0);
            showTool = near is not null && (h > 1.0 || settings.CursorTool == WinterCursorTool.Shovel);
        }

        double targetAlpha = showTool ? 1.0 : 0.0;
        double rate = showTool ? 10.0 : 5.5;
        CursorVisualAlpha += (targetAlpha - CursorVisualAlpha) * Math.Min(1.0, dt * rate);
    }

    private void UpdateClearWave(double dt)
    {
        if (ClearWaveProgress < 0) return;

        ClearWaveProgress += dt * 1.75; // Sweeps whole monitor cleanly in ~0.57 seconds
        double waveX = ClearWaveProgress * (ScreenWidth + 140.0) - 40.0;

        ClearSurfaceRangeWithWave(TaskbarSurface, _clearWaveLastX, waveX);
        for (int i = 0; i < _orderedWindowSurfaces.Count; i++)
        {
            ClearSurfaceRangeWithWave(_orderedWindowSurfaces[i], _clearWaveLastX, waveX);
        }

        for (int i = _snowmen.Count - 1; i >= 0; i--)
        {
            var surf = ResolveSurface(_snowmen[i].SurfaceKey);
            double sx = surf is not null ? surf.Left + _snowmen[i].RelativeX : 0;
            if (sx <= waveX)
            {
                SpawnSnowBurst(sx, (surf?.Top ?? TaskbarTopY) - 14, count: 14, baseVx: 145, baseVy: -75);
                _snowmen.RemoveAt(i);
            }
        }

        for (int i = _snowballs.Count - 1; i >= 0; i--)
        {
            if (_snowballs[i].X <= waveX)
            {
                SpawnSnowBurst(_snowballs[i].X, _snowballs[i].Y, count: 10, baseVx: 155, baseVy: -70);
                _snowballs.RemoveAt(i);
            }
        }

        _clearWaveLastX = waveX;
        if (ClearWaveProgress >= 1.08)
        {
            ClearAllSnow();
        }
    }

    private void ClearSurfaceRangeWithWave(SnowdriftSurface surf, double fromX, double toX)
    {
        if (toX < surf.Left || fromX > surf.Right) return;
        int b0 = Math.Max(0, surf.WorldXToBin(Math.Max(surf.Left, fromX)));
        int b1 = Math.Min(surf.BinCount - 1, surf.WorldXToBin(Math.Min(surf.Right, toX)));
        int puffs = 0;
        bool clearedAny = false;
        for (int b = b0; b <= b1; b++)
        {
            if (surf.Heights[b] > 0.8f)
            {
                surf.Heights[b] = 0;
                clearedAny = true;
                if (puffs < 4 && (b % 3 == 0))
                {
                    SpawnSnowBurst(surf.BinToWorldX(b), surf.Top - 5, count: 3, baseVx: 150 + _rng.NextDouble() * 60, baseVy: -55 - _rng.NextDouble() * 45);
                    puffs++;
                }
            }
        }
        if (clearedAny)
            surf.MarkDirty();
    }

    private void UpdateSnowballs(double dt)
    {
        for (int i = _snowballs.Count - 1; i >= 0; i--)
        {
            var sb = _snowballs[i];
            if (sb.IsHeld) continue;

            if (sb.SurfaceKey != 0)
            {
                var surf = ResolveSurface(sb.SurfaceKey);
                if (surf is null)
                {
                    sb.SurfaceKey = 0;
                    continue;
                }

                // Follow moved windows & gently damp horizontal roll
                if (Math.Abs(sb.Vx) > 2.0)
                {
                    sb.RelativeX += sb.Vx * dt;
                    sb.RollAngle += (sb.Vx * dt) / Math.Max(4.0, sb.Radius);
                    sb.Vx *= Math.Pow(0.18, dt);

                    // Roll off window edge -> fall gracefully!
                    if (!surf.IsTaskbar && (sb.RelativeX < 2 || sb.RelativeX > surf.Width - 2))
                    {
                        sb.X = surf.Left + sb.RelativeX;
                        sb.Y = surf.Top - sb.Radius;
                        sb.SurfaceKey = 0;
                        continue;
                    }

                    sb.RelativeX = Math.Clamp(sb.RelativeX, sb.Radius, Math.Max(sb.Radius, surf.Width - sb.Radius));
                }
                else
                {
                    sb.Vx = 0;
                }

                sb.X = surf.Left + sb.RelativeX;
                int bin = surf.WorldXToBin(sb.X);
                double driftH = bin >= 0 ? Math.Min(surf.Heights[bin], 8.0) : 0;
                sb.Y = surf.Top - driftH * 0.35 - sb.Radius + 1.5;

                // Snowplow sweeps taskbar snowballs cleanly into snow spray!
                if (surf.IsTaskbar && Plow.IsActive && Math.Abs(sb.X - (Plow.X + 48.0)) < 18)
                {
                    SpawnSnowBurst(sb.X, sb.Y, count: 14, baseVx: 95, baseVy: -80);
                    _snowballs.RemoveAt(i);
                }
                continue;
            }

            // Airborne physics with smooth winter gravity
            double prevY = sb.Y;
            sb.Vy += 640.0 * dt;
            sb.X += sb.Vx * dt;
            sb.Y += sb.Vy * dt;
            sb.RollAngle += (sb.Vx * dt) / Math.Max(4.0, sb.Radius);

            // Bounce softly off screen side edges
            if (sb.X < sb.Radius)
            {
                sb.X = sb.Radius;
                sb.Vx = Math.Abs(sb.Vx) * 0.45;
            }
            else if (sb.X > ScreenWidth - sb.Radius)
            {
                sb.X = ScreenWidth - sb.Radius;
                sb.Vx = -Math.Abs(sb.Vx) * 0.45;
            }

            // Check if falling directly onto another resting snowball -> automatic stacking!
            if (sb.Vy > 0)
            {
                SnowballEntity? landTarget = null;
                for (int j = 0; j < _snowballs.Count; j++)
                {
                    if (j == i) continue;
                    var other = _snowballs[j];
                    if (other.IsHeld || other.SurfaceKey == 0) continue;

                    double topY = other.TopY;
                    if (Math.Abs(sb.X - other.X) <= other.Radius + sb.Radius * 0.85 &&
                        prevY + sb.Radius <= topY + 12 &&
                        sb.Y + sb.Radius >= topY - 4)
                    {
                        landTarget = other;
                        break;
                    }
                }

                if (landTarget is not null)
                {
                    StackSnowballOnto(sb, landTarget);
                    continue;
                }
            }

            // Check landing on visible window top edges
            bool landed = false;
            if (sb.Vy > 0)
            {
                for (int w = 0; w < _orderedWindowSurfaces.Count; w++)
                {
                    var surf = _orderedWindowSurfaces[w];
                    if (sb.X < surf.Left + 4 || sb.X > surf.Right - 4) continue;
                    int bin = surf.WorldXToBin(sb.X);
                    if (bin < 0 || surf.Occluded[bin]) continue;

                    if (prevY + sb.Radius <= surf.Top + 6 && sb.Y + sb.Radius >= surf.Top - 2)
                    {
                        if (sb.Vy > 360)
                        {
                            // High-speed snowball splats joyfully into a big snow burst + deposits snow!
                            SpawnSnowBurst(sb.X, surf.Top - 6, count: 16, baseVx: sb.Vx * 0.35, baseVy: -85);
                            surf.DepositAt(sb.X, 4.5f);
                            _snowballs.RemoveAt(i);
                        }
                        else
                        {
                            AnchorSnowballToSurface(sb, surf, sb.X);
                            sb.Vx *= 0.45;
                            sb.Vy = 0;
                            SpawnSnowBurst(sb.X, surf.Top - 4, count: 6, baseVx: sb.Vx * 0.2, baseVy: -35);
                        }
                        landed = true;
                        break;
                    }
                }
            }

            // Check landing on taskbar
            if (!landed && sb.Y + sb.Radius >= TaskbarTopY)
            {
                if (sb.Vy > 410)
                {
                    SpawnSnowBurst(sb.X, TaskbarTopY - 8, count: 16, baseVx: sb.Vx * 0.35, baseVy: -85);
                    TaskbarSurface.DepositAt(sb.X, 5.0f);
                    _snowballs.RemoveAt(i);
                }
                else
                {
                    AnchorSnowballToSurface(sb, TaskbarSurface, sb.X);
                    sb.Vx *= 0.45;
                    sb.Vy = 0;
                    SpawnSnowBurst(sb.X, TaskbarTopY - 4, count: 6, baseVx: sb.Vx * 0.2, baseVy: -35);
                }
            }
        }
    }

    private bool StackSnowballOnto(SnowballEntity dropped, SnowballEntity target)
    {
        var surf = ResolveSurface(target.SurfaceKey) ?? TaskbarSurface;
        double wx = surf.Left + target.RelativeX;

        if (target.StackCount == 1)
        {
            // Order sizes naturally: bigger ball on bottom, smaller ball on top!
            double rBottom = Math.Max(target.Radius, dropped.Radius);
            double rMid = Math.Min(target.Radius, dropped.Radius);
            if (rMid > rBottom * 0.92) rMid = Math.Max(6.5, rBottom * 0.78);

            target.Radius = rBottom;
            target.SecondRadius = rMid;
            target.StackCount = 2;
            _snowballs.Remove(dropped);

            SpawnSnowBurst(wx, target.TopY, count: 12, baseVx: 0, baseVy: -55);
            return false;
        }

        // 3rd ball placed onto a 2-ball stack -> POOF! Transforms into a complete Snowman!
        double scale = Math.Clamp(target.Radius / 10.5, 0.85, 1.38);
        _snowballs.Remove(dropped);
        _snowballs.Remove(target);

        if (_snowmen.Count >= MaxSnowmen)
            _snowmen.RemoveAt(0);

        for (int dx = -16; dx <= 16; dx += 6)
            surf.DepositAt(wx + dx, 4.5f);

        _snowmen.Add(new WindowSnowman
        {
            SurfaceKey = surf.HandleKey,
            RelativeX = Math.Clamp(target.RelativeX, 24, Math.Max(26, surf.Width - 24)),
            Scale = scale,
            SpawnProgress = 0.08,
            ScarfVariant = _rng.Next(3)
        });

        SpawnSnowBurst(wx, surf.Top - 22 * scale, count: 28, baseVx: 0, baseVy: -85);
        return true;
    }

    private void UpdateSnapTarget(SnowballEntity held)
    {
        SnowballEntity? best = null;
        double bestDist = double.MaxValue;

        for (int i = 0; i < _snowballs.Count; i++)
        {
            var other = _snowballs[i];
            if (ReferenceEquals(other, held) || other.IsHeld || other.SurfaceKey == 0)
                continue;

            double dx = held.X - other.X;
            double dy = held.Y - (other.TopY - held.Radius * 0.7);
            double dist = Math.Sqrt(dx * dx + dy * dy);
            double snapRange = other.Radius + held.Radius + 28.0;

            if (dist <= snapRange && dist < bestDist)
            {
                bestDist = dist;
                best = other;
            }
        }

        SnapTargetSnowball = best;
    }

    private SnowdriftSurface? FindNearbySnowSurface(double x, double y, out double heightAtX, double verticalMargin = 30.0)
    {
        heightAtX = 0;

        for (int w = 0; w < _orderedWindowSurfaces.Count; w++)
        {
            var surf = _orderedWindowSurfaces[w];
            if (x < surf.Left - 14 || x > surf.Right + 14) continue;
            if (y < surf.Top - surf.MaxHeightPx - verticalMargin || y > surf.Top + verticalMargin * 0.75) continue;

            int bin = surf.WorldXToBin(Math.Clamp(x, surf.Left, surf.Right));
            if (bin >= 0 && !surf.Occluded[bin])
            {
                heightAtX = surf.Heights[bin];
                return surf;
            }
        }

        if (y >= TaskbarTopY - TaskbarSurface.MaxHeightPx - verticalMargin && y <= TaskbarTopY + verticalMargin)
        {
            int tb = TaskbarSurface.WorldXToBin(Math.Clamp(x, 0, ScreenWidth));
            heightAtX = tb >= 0 ? TaskbarSurface.Heights[tb] : 0;
            return TaskbarSurface;
        }

        return null;
    }

    private static float CarveForSnowball(SnowdriftSurface surf, double x, double radiusPx)
    {
        int centerBin = surf.WorldXToBin(Math.Clamp(x, surf.Left, surf.Right));
        if (centerBin < 0) return 0;

        int bins = Math.Max(2, (int)(radiusPx / SnowdriftSurface.BinWidthPx));
        float carved = 0;
        for (int o = -bins; o <= bins; o++)
        {
            int idx = centerBin + o;
            if (idx < 0 || idx >= surf.BinCount || surf.Occluded[idx]) continue;
            float h = surf.Heights[idx];
            if (h <= 0.4f) continue;
            float take = Math.Min(h, 1.4f * (1f - Math.Abs(o) / (float)(bins + 1)));
            surf.Heights[idx] = Math.Max(0, h - take);
            carved += take;
        }
        if (carved > 0f)
            surf.MarkDirty();
        return carved;
    }

    private static void AnchorSnowballToSurface(SnowballEntity ball, SnowdriftSurface surf, double worldX)
    {
        ball.SurfaceKey = surf.HandleKey;
        ball.RelativeX = Math.Clamp(worldX - surf.Left, ball.Radius, Math.Max(ball.Radius, surf.Width - ball.Radius));
        ball.X = surf.Left + ball.RelativeX;
        int bin = surf.WorldXToBin(ball.X);
        double driftH = bin >= 0 ? Math.Min(surf.Heights[bin], 8.0) : 0;
        ball.Y = surf.Top - driftH * 0.35 - ball.Radius + 1.5;
    }

    private void AddSnowballCapped(SnowballEntity ball)
    {
        if (_snowballs.Count >= MaxSnowballs)
        {
            int idx = _snowballs.FindIndex(s => !s.IsHeld);
            if (idx >= 0) _snowballs.RemoveAt(idx);
        }
        _snowballs.Add(ball);
    }

    private void ProcessCursorSweep(double dt, double cx, double cy, double dx, double dy, double speed, double speedPerSec, WinterCursorTool tool)
    {
        bool isShovel = tool == WinterCursorTool.Shovel;

        // Sweep taskbar drift
        SweepSurface(dt, TaskbarSurface, cx, cy, dx, dy, speed, speedPerSec, isShovel);

        // Sweep window drifts
        for (int w = 0; w < _orderedWindowSurfaces.Count; w++)
        {
            SweepSurface(dt, _orderedWindowSurfaces[w], cx, cy, dx, dy, speed, speedPerSec, isShovel);
        }

        // Fast swipe (or any shovel sweep!) scatters snowmen & nudges loose snowballs
        double scatterSpeedPerSec = isShovel ? 360.0 : 1020.0;
        double hitPad = isShovel ? 36.0 : 18.0;
        double vx = dx / dt;
        if (speedPerSec > scatterSpeedPerSec)
        {
            for (int i = _snowmen.Count - 1; i >= 0; i--)
            {
                var sm = _snowmen[i];
                var surf = ResolveSurface(sm.SurfaceKey);
                if (surf is null) continue;

                double sx = surf.Left + sm.RelativeX;
                double sy = surf.Top - 16 * sm.Scale;
                if (Math.Abs(cx - sx) <= hitPad && Math.Abs(cy - sy) <= 28)
                {
                    SpawnSnowBurst(sx, sy, count: 16, baseVx: Math.Clamp(vx * 0.11, -260, 260), baseVy: -75);
                    _snowmen.RemoveAt(i);
                }
            }

            if (isShovel)
            {
                for (int i = _snowballs.Count - 1; i >= 0; i--)
                {
                    var sb = _snowballs[i];
                    if (sb.IsHeld) continue;
                    if (Math.Abs(cx - sb.X) <= hitPad && Math.Abs(cy - sb.Y) <= 28)
                    {
                        SpawnSnowBurst(sb.X, sb.Y, count: 12, baseVx: Math.Clamp(vx * 0.13, -280, 280), baseVy: -85);
                        _snowballs.RemoveAt(i);
                    }
                }
            }
        }
    }

    private void SweepSurface(double dt, SnowdriftSurface surf, double cx, double cy, double dx, double dy, double speed, double speedPerSec, bool isShovel)
    {
        double marginX = isShovel ? 46 : 24;
        if (cx < surf.Left - marginX || cx > surf.Right + marginX)
            return;
        if (cy < surf.Top - surf.MaxHeightPx - 26 || cy > surf.Top + 22)
            return;

        int centerBin = surf.WorldXToBin(Math.Clamp(cx, surf.Left, surf.Right));
        if (centerBin < 0)
            return;

        float carvedTotal = 0f;
        int radiusBins = isShovel ? 12 : 4; // Shovel scoops a massive 72px swath in one pass!
        float powerMul = isShovel ? 2.1f : 1.0f;
        float dtScale30 = (float)Math.Clamp(dt * 30.0, 0.25, 1.5);

        for (int offset = -radiusBins; offset <= radiusBins; offset++)
        {
            int idx = centerBin + offset;
            if (idx < 0 || idx >= surf.BinCount || surf.Occluded[idx])
                continue;

            float h = surf.Heights[idx];
            if (h <= 0.4f) continue;

            float falloff = isShovel
                ? Math.Clamp(1.18f - (Math.Abs(offset) / (float)(radiusBins + 1)) * 0.75f, 0.25f, 1.0f)
                : 1.0f - (Math.Abs(offset) / (float)(radiusBins + 1));

            float remove = Math.Min(h, (float)(speed * 0.15 * powerMul * falloff) + 1.4f * dtScale30 * powerMul * falloff);
            surf.Heights[idx] = Math.Max(0f, h - remove);
            carvedTotal += remove;
        }

        if (carvedTotal > 0.01f)
            surf.MarkDirty();

        if (carvedTotal > 0.6f)
        {
            double vx = dx / dt;
            double vy = dy / dt;
            int count = Math.Clamp((int)(carvedTotal * (isShovel ? 1.15 : 0.9)), 2, isShovel ? 18 : 10);
            SpawnSnowBurst(cx, surf.Top - 6, count,
                baseVx: Math.Clamp(vx * (isShovel ? 0.15 : 0.115), -240, 240),
                baseVy: Math.Clamp(vy * 0.05 - (isShovel ? 85 : 55), -190, -24));

            // In Mitten mode, gentle sweeps along deep window snow roll a real physical snowball!
            if (!isShovel && speedPerSec < 780.0 && surf.Width >= 180)
            {
                surf.RolledSnowScore += carvedTotal;
                if (surf.RolledSnowScore >= 44.0)
                {
                    surf.RolledSnowScore = 0;
                    double spawnX = Math.Clamp(cx, surf.Left + 26, surf.Right - 26);

                    // If another ball is right next to it, stack onto it automatically!
                    var nearby = _snowballs.FirstOrDefault(s =>
                        !s.IsHeld && s.SurfaceKey == surf.HandleKey && Math.Abs(s.X - spawnX) <= 32);

                    var rolled = new SnowballEntity
                    {
                        Id = _nextSnowballId++,
                        Radius = 8.2 + _rng.NextDouble() * 3.0,
                        Vx = Math.Clamp(vx * 0.1, -55, 55)
                    };
                    AnchorSnowballToSurface(rolled, surf, spawnX);
                    AddSnowballCapped(rolled);

                    if (nearby is not null)
                    {
                        StackSnowballOnto(rolled, nearby);
                    }
                    else
                    {
                        SpawnSnowBurst(rolled.X, rolled.Y, count: 8, baseVx: 0, baseVy: -42);
                    }
                }
            }
        }
    }

    private void UpdateSnowplow(double dt, WinterDesktopSettings settings)
    {
        if (!settings.EnableSnowplow)
        {
            Plow.IsActive = false;
            return;
        }

        if (!Plow.IsActive)
        {
            if (Plow.CooldownAfterRunSec > 0)
            {
                Plow.CooldownAfterRunSec = Math.Max(0, Plow.CooldownAfterRunSec - dt);
                return;
            }

            if (TaskbarSurface.GetAverageHeight() >= 15.5)
            {
                TriggerSnowplowNow();
            }
            return;
        }

        Plow.X += Plow.SpeedPxPerSec * dt;
        Plow.WheelAngle += dt * 7.5;
        Plow.WaddlePhase += dt * 11.0;

        // Blade clears snow right in front of the vehicle & kicks up a lively spray!
        double bladeX = Plow.X + 48.0;
        int bladeBin = TaskbarSurface.WorldXToBin(Math.Clamp(bladeX, 0, ScreenWidth));
        if (bladeBin >= 0)
        {
            float scraped = 0;
            for (int b = Math.Max(0, bladeBin - 4); b <= Math.Min(TaskbarSurface.BinCount - 1, bladeBin + 2); b++)
            {
                if (TaskbarSurface.Heights[b] > 1.8f)
                {
                    scraped += TaskbarSurface.Heights[b] - 1.8f;
                    TaskbarSurface.Heights[b] = 1.8f;
                }
            }

            if (scraped > 0.01f)
                TaskbarSurface.MarkDirty();

            if (scraped > 1.5f)
            {
                SpawnSnowBurst(bladeX + 4, TaskbarTopY - 10, count: 4, baseVx: 72 + _rng.NextDouble() * 48, baseVy: -55 - _rng.NextDouble() * 55);
            }
        }

        // Remove any taskbar snowmen in the plow's path into snow spray
        for (int i = _snowmen.Count - 1; i >= 0; i--)
        {
            if (_snowmen[i].SurfaceKey == TaskbarSurfaceKey && Math.Abs(_snowmen[i].RelativeX - bladeX) < 18)
            {
                SpawnSnowBurst(bladeX, TaskbarTopY - 16, count: 16, baseVx: 90, baseVy: -85);
                _snowmen.RemoveAt(i);
            }
        }

        // Tractor/RetroTractor chimney smoke puffs
        if (settings.PlowVehicle is SnowplowVehicle.Tractor or SnowplowVehicle.RetroTractor)
        {
            Plow.SmokeCooldown -= dt;
            if (Plow.SmokeCooldown <= 0)
            {
                Plow.SmokeCooldown = 0.24;
                SpawnSmokePuff(Plow.X + 18, TaskbarTopY - 46);
            }
        }

        if (Plow.X > ScreenWidth + 130)
        {
            Plow.IsActive = false;
            Plow.CooldownAfterRunSec = 18.0;
        }
    }

    public SnowdriftSurface? ResolveSurface(long surfaceKey)
    {
        if (surfaceKey == TaskbarSurfaceKey)
            return TaskbarSurface;
        return _windowSurfaces.TryGetValue(surfaceKey, out var s) ? s : null;
    }

    private void SpawnSnowBurst(double x, double y, int count, double baseVx, double baseVy)
    {
        for (int i = 0; i < count; i++)
        {
            ref var p = ref _bursts[_burstCursor];
            _burstCursor = (_burstCursor + 1) % _bursts.Length;
            p.Active = true;
            p.IsSmoke = false;
            p.X = x + (_rng.NextDouble() - 0.5) * 14.0;
            p.Y = y + (_rng.NextDouble() - 0.5) * 8.0;
            p.Vx = baseVx + (_rng.NextDouble() - 0.5) * 95.0;
            p.Vy = baseVy + (_rng.NextDouble() - 0.5) * 65.0;
            p.Radius = 1.6 + _rng.NextDouble() * 2.2;
            p.Life = 0.75 + _rng.NextDouble() * 0.35;
        }
    }

    private void SpawnSmokePuff(double x, double y)
    {
        ref var p = ref _bursts[_burstCursor];
        _burstCursor = (_burstCursor + 1) % _bursts.Length;
        p.Active = true;
        p.IsSmoke = true;
        p.X = x;
        p.Y = y;
        p.Vx = -18.0 + (_rng.NextDouble() - 0.5) * 10.0;
        p.Vy = -26.0 - _rng.NextDouble() * 14.0;
        p.Radius = 3.2;
        p.Life = 0.9;
    }

    private void InitializeAllFlakes()
    {
        for (int i = 0; i < _flakes.Length; i++)
        {
            RespawnFlakeAtTop(ref _flakes[i]);
            _flakes[i].Y = _rng.NextDouble() * ScreenHeight;
        }
    }

    private void RespawnFlakeAtTop(ref SnowflakeParticle f)
    {
        byte layer = (byte)(_rng.NextDouble() switch
        {
            < 0.35 => 0,
            < 0.75 => 1,
            _ => 2
        });

        f.Layer = layer;
        f.X = _rng.NextDouble() * ScreenWidth;
        f.Y = -4.0 - _rng.NextDouble() * 28.0;
        f.Radius = layer switch
        {
            0 => 1.2 + _rng.NextDouble() * 0.9,
            1 => 2.0 + _rng.NextDouble() * 1.2,
            _ => 3.0 + _rng.NextDouble() * 1.6
        };
        f.SpeedY = layer switch
        {
            0 => 28.0 + _rng.NextDouble() * 18.0,
            1 => 46.0 + _rng.NextDouble() * 24.0,
            _ => 68.0 + _rng.NextDouble() * 32.0
        };
        f.DriftPhase = _rng.NextDouble() * Math.PI * 2.0;
        f.DriftAmplitude = 8.0 + _rng.NextDouble() * 16.0;
        f.Opacity = layer switch
        {
            0 => 0.45 + _rng.NextDouble() * 0.25,
            1 => 0.68 + _rng.NextDouble() * 0.22,
            _ => 0.85 + _rng.NextDouble() * 0.15
        };
    }
}
