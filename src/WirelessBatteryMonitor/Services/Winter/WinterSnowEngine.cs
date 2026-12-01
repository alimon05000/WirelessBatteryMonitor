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

    public double Width => Right - Left;
    public int BinCount => Heights.Length;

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
        Heights[idx] = Math.Min(cap, Heights[idx] + delta);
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
    public const int MaxBurstParticles = 180;
    public const int MaxSnowmen = 4;

    private readonly Random _rng;
    private readonly SnowflakeParticle[] _flakes = new SnowflakeParticle[MaxFlakes];
    private readonly SnowBurstParticle[] _bursts = new SnowBurstParticle[MaxBurstParticles];
    private readonly Dictionary<long, SnowdriftSurface> _windowSurfaces = new();
    private readonly List<SnowdriftSurface> _orderedWindowSurfaces = new();
    private readonly List<WindowSnowman> _snowmen = new();

    private int _activeFlakeCount = 180;
    private int _burstCursor;
    private double _lastCursorX = double.NaN;
    private double _lastCursorY = double.NaN;
    private double _elapsedTime;

    public double ScreenWidth { get; private set; }
    public double ScreenHeight { get; private set; }
    public double TaskbarTopY { get; private set; }

    public SnowdriftSurface TaskbarSurface { get; private set; }
    public SnowplowState Plow { get; } = new();
    public double ElapsedTime => _elapsedTime;

    public ReadOnlySpan<SnowflakeParticle> ActiveFlakes => _flakes.AsSpan(0, _activeFlakeCount);
    public ReadOnlySpan<SnowBurstParticle> BurstParticles => _bursts;
    public IReadOnlyList<SnowdriftSurface> WindowSurfaces => _orderedWindowSurfaces;
    public IReadOnlyList<WindowSnowman> Snowmen => _snowmen;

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
    /// Updates tracked open desktop windows in Z-order (index 0 = topmost foreground window),
    /// clipping occluded segments of lower windows so snow never floats over foreground apps.
    /// </summary>
    public void SyncDesktopWindows(IReadOnlyList<DesktopWindowRect> visibleWindowsTopToBottom)
    {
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
                surface.UpdateBounds(clampedLeft, rect.Top, clampedRight);
            }

            // Mark any bin covered by a higher Z-order window as occluded
            Array.Clear(surface.Occluded);
            for (int b = 0; b < surface.BinCount; b++)
            {
                double bx = surface.BinToWorldX(b);
                double by = surface.Top;

                for (int higher = 0; higher < i; higher++)
                {
                    var h = visibleWindowsTopToBottom[higher];
                    if (bx >= h.Left - 2 && bx <= h.Right + 2 && by >= h.Top - 10 && by <= h.Bottom + 4)
                    {
                        surface.Occluded[b] = true;
                        surface.Heights[b] = 0;
                        break;
                    }
                }
            }

            _orderedWindowSurfaces.Add(surface);
        }

        // Prune closed/minimized windows and any snowmen attached to them
        var toRemove = _windowSurfaces.Keys.Where(k => !seen.Contains(k)).ToList();
        foreach (var k in toRemove)
        {
            _windowSurfaces.Remove(k);
            _snowmen.RemoveAll(s => s.SurfaceKey == k);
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
        Plow.IsActive = false;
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

        // 2. Passive cursor snow brushing + rolling snowmen (ZERO Win32 hooks!)
        if (settings.CursorSweepEnabled && cursorValid && !double.IsNaN(_lastCursorX))
        {
            double dx = cursorX - _lastCursorX;
            double dy = cursorY - _lastCursorY;
            double speed = Math.Sqrt(dx * dx + dy * dy);
            if (speed >= 3.5 && speed <= 420.0)
            {
                ProcessCursorSweep(cursorX, cursorY, dx, dy, speed);
            }
        }

        if (cursorValid)
        {
            _lastCursorX = cursorX;
            _lastCursorY = cursorY;
        }

        // 3. Animate window snowmen pop-in
        for (int i = 0; i < _snowmen.Count; i++)
        {
            if (_snowmen[i].SpawnProgress < 1.0)
                _snowmen[i].SpawnProgress = Math.Min(1.0, _snowmen[i].SpawnProgress + dt * 3.8);
        }

        // 4. Autonomous Snowplow cleaner along bottom taskbar drift
        UpdateSnowplow(dt, settings);

        // 5. Update flying snow burst & smoke particles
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
                p.Vx *= 0.96;
                p.Life -= dt * 1.65;
            }

            if (p.Life <= 0 || p.Y > ScreenHeight + 16)
                p.Active = false;
        }
    }

    private void ProcessCursorSweep(double cx, double cy, double dx, double dy, double speed)
    {
        // Sweep taskbar drift
        SweepSurface(TaskbarSurface, cx, cy, dx, dy, speed);

        // Sweep window drifts
        for (int w = 0; w < _orderedWindowSurfaces.Count; w++)
        {
            SweepSurface(_orderedWindowSurfaces[w], cx, cy, dx, dy, speed);
        }

        // Fast swipe directly across a snowman scatters it back into joyful snow puffs!
        if (speed > 34.0)
        {
            for (int i = _snowmen.Count - 1; i >= 0; i--)
            {
                var sm = _snowmen[i];
                var surf = ResolveSurface(sm.SurfaceKey);
                if (surf is null) continue;

                double sx = surf.Left + sm.RelativeX;
                double sy = surf.Top - 16 * sm.Scale;
                if (Math.Abs(cx - sx) <= 18 && Math.Abs(cy - sy) <= 22)
                {
                    SpawnSnowBurst(sx, sy, count: 16, baseVx: dx * 3.2, baseVy: -75);
                    _snowmen.RemoveAt(i);
                }
            }
        }
    }

    private void SweepSurface(SnowdriftSurface surf, double cx, double cy, double dx, double dy, double speed)
    {
        if (cx < surf.Left - 24 || cx > surf.Right + 24)
            return;
        if (cy < surf.Top - surf.MaxHeightPx - 22 || cy > surf.Top + 18)
            return;

        int centerBin = surf.WorldXToBin(Math.Clamp(cx, surf.Left, surf.Right));
        if (centerBin < 0)
            return;

        float carvedTotal = 0f;
        int radiusBins = 4;
        for (int offset = -radiusBins; offset <= radiusBins; offset++)
        {
            int idx = centerBin + offset;
            if (idx < 0 || idx >= surf.BinCount || surf.Occluded[idx])
                continue;

            float h = surf.Heights[idx];
            if (h <= 0.4f) continue;

            float falloff = 1.0f - (Math.Abs(offset) / (float)(radiusBins + 1));
            float remove = Math.Min(h, (float)(speed * 0.14 * falloff) + 1.2f * falloff);
            surf.Heights[idx] = Math.Max(0f, h - remove);
            carvedTotal += remove;
        }

        if (carvedTotal > 0.6f)
        {
            int count = Math.Clamp((int)(carvedTotal * 0.9), 2, 10);
            SpawnSnowBurst(cx, surf.Top - 6, count, baseVx: Math.Clamp(dx * 3.5, -180, 180), baseVy: Math.Clamp(dy * 1.5 - 55, -160, -20));

            // Gentle rolling sweeps build a surprise mini-snowman on window edges!
            if (!surf.IsTaskbar && speed < 26.0 && surf.Width >= 180 && _snowmen.Count < MaxSnowmen &&
                !_snowmen.Any(m => m.SurfaceKey == surf.HandleKey))
            {
                surf.RolledSnowScore += carvedTotal;
                if (surf.RolledSnowScore >= 46.0)
                {
                    surf.RolledSnowScore = 0;
                    _snowmen.Add(new WindowSnowman
                    {
                        SurfaceKey = surf.HandleKey,
                        RelativeX = Math.Clamp(cx - surf.Left, 32, surf.Width - 32),
                        Scale = 0.92,
                        SpawnProgress = 0.05,
                        ScarfVariant = _rng.Next(3)
                    });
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
