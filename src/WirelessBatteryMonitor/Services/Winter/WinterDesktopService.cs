using System.Diagnostics;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Native;
using WirelessBatteryMonitor.Views;

namespace WirelessBatteryMonitor.Services.Winter;

/// <summary>
/// Orchestrates the Winter Desktop experience ("Зима на рабочем столе"):
/// - VSync-locked smooth 60+ FPS CompositionTarget.Rendering loop with uniform frame pacing
/// - Falling snow strictly clipped BEHIND open desktop windows while still accumulating on top edges &amp; taskbar
/// - Zero hooks, zero mouse stutter (reads cursor passively via GetCursorPos inside render tick)
/// - Supports Варежка (Mitten), Лопата (Shovel), interactive Снежки (roll &amp; stack snowballs -> snowmen),
///   falling snow avalanches when hiding/minimizing windows, and optional Red Winter Mouse Cursor
/// - Native Win32/WinForms WS_EX_LAYERED Live Winter Wallpaper host (Windows 10 &amp; Windows 11 24H2/25H2)
/// - Zero background cost when disabled or paused in fullscreen games &amp; videos (0% game FPS impact)
/// </summary>
public sealed class WinterDesktopService : IDisposable
{
    // Uniform VSync pacing threshold (11.8 ms):
    // 60 Hz -> 60 FPS (every 1st), 75 Hz -> 75 FPS (1st), 120 Hz -> 60 FPS (2nd), 144 Hz -> 72 FPS (2nd), 240 Hz -> 80 FPS (3rd).
    private const double MinFrameIntervalSec = 0.0118;

    private readonly SettingsService _settingsService;
    private readonly Dispatcher _dispatcher;
    private readonly WinterCursorService _cursorService = new();

    private WinterSnowOverlayWindow? _overlayWindow;
    private WinterWallpaperHost? _wallpaperHost;
    private WinterToolbarWindow? _toolbarWindow;
    private WinterSnowEngine? _engine;
    private bool _renderingHooked;
    private DispatcherTimer? _windowScanTimer;

    private WinterDesktopSettings _activeSettings = new();
    private double _dpiScale = 1.0;
    private long _lastFrameTick;
    private double _wallpaperElapsed;
    private int _scanInFlight;
    private bool _pausedForFullscreen;
    private string? _loadedSpritePath;
    private bool _loadedSpriteBgRemoval;
    private BitmapSource? _customSprite;
    private bool _disposed;

    public event EventHandler? SettingsExternallyChanged;

    public WinterDesktopService(SettingsService settingsService, Dispatcher dispatcher)
    {
        _settingsService = settingsService;
        _dispatcher = dispatcher;

        // Never boot Windows locked into interactive Snowball capture mode; always start click-through!
        if (_settingsService.Current.Winter.CursorTool == WinterCursorTool.Snowball)
        {
            _settingsService.Update(s => s.Winter.CursorTool = WinterCursorTool.Mitten);
        }
    }

    public void ApplyCurrentSettings()
    {
        if (_disposed) return;
        _dispatcher.BeginInvoke(ApplySettingsOnUiThread);
    }

    public void SetCursorTool(WinterCursorTool tool)
    {
        if (_disposed) return;
        _dispatcher.BeginInvoke(() =>
        {
            if (_disposed) return;
            _settingsService.Update(s =>
            {
                s.Winter.CursorTool = tool;
                if (!s.Winter.Enabled)
                    s.Winter.Enabled = true;
            });
            ApplySettingsOnUiThread();
            SettingsExternallyChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    public void ToggleRedWinterCursor(bool enabled)
    {
        if (_disposed) return;
        _dispatcher.BeginInvoke(() =>
        {
            if (_disposed) return;
            _settingsService.Update(s => s.Winter.RedWinterCursor = enabled);
            ApplySettingsOnUiThread();
            SettingsExternallyChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    public void TriggerSnowplowNow()
    {
        if (_disposed) return;
        _dispatcher.BeginInvoke(() =>
        {
            if (!_activeSettings.Enabled) return;
            _engine?.TriggerSnowplowNow();
        });
    }

    public void SpawnSnowmanNow()
    {
        if (_disposed) return;
        _dispatcher.BeginInvoke(() =>
        {
            if (!_activeSettings.Enabled) return;
            _engine?.SpawnSnowmanOnBestSurface();
        });
    }

    public void ClearAllSnow()
    {
        if (_disposed) return;
        _dispatcher.BeginInvoke(() => _engine?.ClearAllSnowWithWave());
    }

    private void ApplySettingsOnUiThread()
    {
        if (_disposed) return;
        _activeSettings = _settingsService.Current.Winter.Clone();

        // Reload custom snowplow photo only when path or background-removal flag actually changed
        if (_activeSettings.PlowVehicle == SnowplowVehicle.CustomImage &&
            (!string.Equals(_loadedSpritePath, _activeSettings.CustomPlowImagePath, StringComparison.OrdinalIgnoreCase) ||
             _loadedSpriteBgRemoval != _activeSettings.RemoveCustomImageBackground))
        {
            _loadedSpritePath = _activeSettings.CustomPlowImagePath;
            _loadedSpriteBgRemoval = _activeSettings.RemoveCustomImageBackground;
            string? pathToLoad = _loadedSpritePath;
            bool removeBg = _loadedSpriteBgRemoval;

            _ = Task.Run(() =>
            {
                var processed = CustomSpriteProcessor.LoadAndProcess(pathToLoad, removeBg);
                _dispatcher.BeginInvoke(() =>
                {
                    if (_disposed) return;
                    _customSprite = processed;
                    _overlayWindow?.UpdateCustomSprite(processed);
                });
            });
        }

        if (!_activeSettings.Enabled)
        {
            StopEverythingOnUiThread();
            return;
        }

        // Apply or restore optional Red Winter Mouse Cursor (always paused during fullscreen games)
        _cursorService.SetEnabled(_activeSettings.RedWinterCursor && !_pausedForFullscreen);

        // 1. Manage Native Win32/WinForms Live Wallpaper Host (Auto-detects Wallpaper Engine / Win11 24H2/25H2!)
        if (_activeSettings.WallpaperScene != WinterWallpaperScene.None)
        {
            // Recreate host cleanly if user switched WallpaperLayerMode (e.g. BehindAllWindows <-> BehindDesktopIcons)
            if (_wallpaperHost is not null && !_wallpaperHost.IsDisposed &&
                _wallpaperHost.AppliedLayerMode != _activeSettings.WallpaperLayerMode)
            {
                _wallpaperHost.ShutdownCleanly();
                _wallpaperHost = null;
            }

            if (_wallpaperHost is null || _wallpaperHost.IsDisposed)
            {
                _wallpaperHost = new WinterWallpaperHost();
                _wallpaperHost.ShowAndAttach(_activeSettings.WallpaperScene, _wallpaperElapsed, _activeSettings.WallpaperLayerMode);
            }
            else
            {
                _wallpaperHost.SyncToPrimaryScreen();
                _wallpaperHost.UpdateFrame(_activeSettings.WallpaperScene, _wallpaperElapsed, force: true);
            }
        }
        else if (_wallpaperHost is not null)
        {
            _wallpaperHost.ShutdownCleanly();
            _wallpaperHost = null;
        }

        // 2. Ensure snow overlay is active
        if (_overlayWindow is null)
        {
            _overlayWindow = new WinterSnowOverlayWindow();
            _overlayWindow.ExitSnowballModeRequested += OnExitSnowballModeRequested;
            _overlayWindow.Show();
        }

        var (w, h, taskbarTop, dpiScale) = _overlayWindow.SyncToPrimaryScreen();
        _dpiScale = dpiScale;

        if (_engine is null)
        {
            _engine = new WinterSnowEngine(w, h, taskbarTop);
        }
        else
        {
            _engine.Resize(w, h, taskbarTop);
        }

        _engine.ApplyIntensity(_activeSettings.Intensity);
        _overlayWindow.AttachRenderer(_engine, _activeSettings, _customSprite);
        _overlayWindow.SetInteractiveSnowballMode(!_pausedForFullscreen && _activeSettings.CursorTool == WinterCursorTool.Snowball);

        // 3. Manage optional compact floating Winter Mini-Toolbar (Варежка / Снежки / Лопата / Убрать всё)
        if (_activeSettings.ShowWinterToolbar)
        {
            if (_toolbarWindow is null)
            {
                _toolbarWindow = new WinterToolbarWindow();
                _toolbarWindow.ToolSelected += (_, tool) => SetCursorTool(tool);
                _toolbarWindow.ClearAllRequested += (_, _) => ClearAllSnow();
                _toolbarWindow.SnowplowRequested += (_, _) => TriggerSnowplowNow();
                _toolbarWindow.HideToolbarRequested += (_, _) =>
                {
                    _settingsService.Update(s => s.Winter.ShowWinterToolbar = false);
                    ApplySettingsOnUiThread();
                    SettingsExternallyChanged?.Invoke(this, EventArgs.Empty);
                };
                _toolbarWindow.Show();
            }
            _toolbarWindow.UpdateActiveTool(_activeSettings.CursorTool);

            // Keep mini-toolbar clickable ABOVE the snow overlay even during interactive Snowball mode!
            if (_activeSettings.CursorTool == WinterCursorTool.Snowball && !_pausedForFullscreen)
            {
                _toolbarWindow.Topmost = false;
                _toolbarWindow.Topmost = true;
            }
        }
        else if (_toolbarWindow is not null)
        {
            try { _toolbarWindow.Close(); } catch { }
            _toolbarWindow = null;
        }

        // 4. Start VSync-locked 60+ FPS CompositionTarget.Rendering loop & snappy 160 ms background EnumWindows scanner
        if (!_renderingHooked && !_pausedForFullscreen)
        {
            _lastFrameTick = Stopwatch.GetTimestamp();
            CompositionTarget.Rendering += OnCompositionRendering;
            _renderingHooked = true;
        }

        if (_windowScanTimer is null)
        {
            _windowScanTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(160) // Fast occlusion & avalanche response when moving/hiding windows!
            };
            _windowScanTimer.Tick += (_, _) => QueueBackgroundWindowScan();
            _windowScanTimer.Start();
            QueueBackgroundWindowScan();
        }
    }

    private void OnExitSnowballModeRequested(object? sender, EventArgs e)
    {
        if (_disposed) return;
        if (_settingsService.Current.Winter.CursorTool == WinterCursorTool.Snowball)
        {
            SetCursorTool(WinterCursorTool.Mitten);
        }
    }

    private void OnCompositionRendering(object? sender, EventArgs e)
    {
        if (_disposed || _engine is null || _overlayWindow is null || _pausedForFullscreen)
            return;

        long now = Stopwatch.GetTimestamp();
        double dt = (double)(now - _lastFrameTick) / Stopwatch.Frequency;
        if (dt < MinFrameIntervalSec)
            return;

        _lastFrameTick = now;

        // Passive cursor read (ZERO hooks, NEVER delays or stutters mouse movement!)
        bool hasCursor = false;
        double cx = 0, cy = 0;
        if ((_activeSettings.CursorSweepEnabled || _activeSettings.CursorTool == WinterCursorTool.Snowball) &&
            WinterDesktopNative.GetCursorPos(out var pt))
        {
            double invScale = _dpiScale > 0.1 ? 1.0 / _dpiScale : 1.0;
            cx = pt.X * invScale;
            cy = pt.Y * invScale;
            hasCursor = true;
        }

        _engine.Step(dt, _activeSettings, cx, cy, hasCursor);
        _overlayWindow.RedrawFrame();

        if (_wallpaperHost is { IsDisposed: false } && _activeSettings.WallpaperScene != WinterWallpaperScene.None)
        {
            _wallpaperElapsed += Math.Clamp(dt, 0.001, 0.08);
            _wallpaperHost.UpdateFrame(_activeSettings.WallpaperScene, _wallpaperElapsed);
        }
    }

    private void QueueBackgroundWindowScan()
    {
        if (_disposed || _overlayWindow is null || _engine is null)
            return;

        if (Interlocked.CompareExchange(ref _scanInFlight, 1, 0) != 0)
            return;

        IntPtr overlayHwnd = _overlayWindow.Hwnd;
        IntPtr wallpaperHwnd = _wallpaperHost is { IsDisposed: false } ? _wallpaperHost.Hwnd : IntPtr.Zero;
        IntPtr toolbarHwnd = _toolbarWindow?.Hwnd ?? IntPtr.Zero;
        double scale = _dpiScale;
        double sw = _engine.ScreenWidth;
        double sh = _engine.ScreenHeight;
        bool pauseFullscreen = _activeSettings.PauseInFullscreen;

        Task.Run(() =>
        {
            try
            {
                bool fullscreen = pauseFullscreen && TaskbarNative.IsFullscreenAppActive(overlayHwnd);
                // Always scan open desktop windows when not fullscreen so falling snow stays strictly behind open apps!
                List<DesktopWindowRect>? rects = !fullscreen
                    ? WinterDesktopNative.EnumerateVisibleWindowRects(scale, sw, sh, overlayHwnd, wallpaperHwnd, toolbarHwnd)
                    : null;

                _dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                {
                    if (_disposed || _overlayWindow is null || _engine is null) return;

                    if (fullscreen != _pausedForFullscreen)
                    {
                        _pausedForFullscreen = fullscreen;
                        if (fullscreen)
                        {
                            // Unhook CompositionTarget.Rendering completely during fullscreen games -> 0% CPU wakeups!
                            if (_renderingHooked)
                            {
                                CompositionTarget.Rendering -= OnCompositionRendering;
                                _renderingHooked = false;
                            }

                            // Auto-exit Snowball capture mode & temporarily restore standard cursor in games!
                            _cursorService.SetEnabled(false);

                            if (_activeSettings.CursorTool == WinterCursorTool.Snowball)
                            {
                                _activeSettings.CursorTool = WinterCursorTool.Mitten;
                                _settingsService.Update(s => s.Winter.CursorTool = WinterCursorTool.Mitten);
                                _overlayWindow.SetInteractiveSnowballMode(false);
                                _toolbarWindow?.UpdateActiveTool(WinterCursorTool.Mitten);
                                SettingsExternallyChanged?.Invoke(this, EventArgs.Empty);
                            }

                            if (_overlayWindow.IsVisible) _overlayWindow.Hide();
                            if (_wallpaperHost is { IsDisposed: false, Visible: true }) _wallpaperHost.Hide();
                            if (_toolbarWindow is { IsVisible: true }) _toolbarWindow.Hide();
                        }
                        else
                        {
                            _cursorService.SetEnabled(_activeSettings.RedWinterCursor);

                            if (!_overlayWindow.IsVisible) _overlayWindow.Show();
                            if (_wallpaperHost is { IsDisposed: false } && _activeSettings.WallpaperScene != WinterWallpaperScene.None && !_wallpaperHost.Visible)
                                _wallpaperHost.Show();
                            if (_toolbarWindow is not null && _activeSettings.ShowWinterToolbar && !_toolbarWindow.IsVisible)
                                _toolbarWindow.Show();
                            _lastFrameTick = Stopwatch.GetTimestamp();
                            if (!_renderingHooked)
                            {
                                CompositionTarget.Rendering += OnCompositionRendering;
                                _renderingHooked = true;
                            }
                        }
                    }

                    if (!fullscreen)
                    {
                        _wallpaperHost?.MaintainLayering();
                        if (rects is not null)
                            _engine.SyncDesktopWindows(rects);
                    }
                });
            }
            catch { }
            finally
            {
                Interlocked.Exchange(ref _scanInFlight, 0);
            }
        });
    }

    private void StopEverythingOnUiThread()
    {
        _pausedForFullscreen = false;
        _cursorService.SetEnabled(false);

        if (_renderingHooked)
        {
            CompositionTarget.Rendering -= OnCompositionRendering;
            _renderingHooked = false;
        }

        if (_windowScanTimer is not null)
        {
            _windowScanTimer.Stop();
            _windowScanTimer = null;
        }

        if (_toolbarWindow is not null)
        {
            try { _toolbarWindow.Close(); } catch { }
            _toolbarWindow = null;
        }

        if (_overlayWindow is not null)
        {
            try
            {
                _overlayWindow.ExitSnowballModeRequested -= OnExitSnowballModeRequested;
                _overlayWindow.SetInteractiveSnowballMode(false);
                _overlayWindow.Close();
            }
            catch { }
            _overlayWindow = null;
        }

        if (_wallpaperHost is not null)
        {
            try { _wallpaperHost.ShutdownCleanly(); } catch { }
            _wallpaperHost = null;
        }

        _engine = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try
        {
            if (_dispatcher.CheckAccess())
                StopEverythingOnUiThread();
            else
                _dispatcher.Invoke(StopEverythingOnUiThread);
        }
        catch { }

        _cursorService.Dispose();
    }
}
