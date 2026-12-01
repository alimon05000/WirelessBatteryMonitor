using System.Diagnostics;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Native;
using WirelessBatteryMonitor.Views;

namespace WirelessBatteryMonitor.Services.Winter;

/// <summary>
/// Orchestrates the optional Winter Desktop Mode ("Зима на рабочем столе"):
/// - Zero hooks, zero mouse stutter (reads cursor passively via GetCursorPos inside 30 FPS render tick)
/// - Zero background cost when disabled (windows &amp; timers are completely destroyed when off!)
/// - Automatically pauses in fullscreen games &amp; videos (0% game FPS impact)
/// - Runs EnumWindows on a background task every 450 ms so UI thread never blocks
/// </summary>
public sealed class WinterDesktopService : IDisposable
{
    private readonly SettingsService _settingsService;
    private readonly Dispatcher _dispatcher;

    private WinterSnowOverlayWindow? _overlayWindow;
    private WinterWallpaperWindow? _wallpaperWindow;
    private WinterSnowEngine? _engine;
    private DispatcherTimer? _frameTimer;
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

    public WinterDesktopService(SettingsService settingsService, Dispatcher dispatcher)
    {
        _settingsService = settingsService;
        _dispatcher = dispatcher;
    }

    public void ApplyCurrentSettings()
    {
        if (_disposed) return;
        _dispatcher.BeginInvoke(ApplySettingsOnUiThread);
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
        _dispatcher.BeginInvoke(() => _engine?.ClearAllSnow());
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

        // Manage Live Wallpaper window independently of snow overlay
        if (_activeSettings.WallpaperScene != WinterWallpaperScene.None)
        {
            if (_wallpaperWindow is null)
            {
                _wallpaperWindow = new WinterWallpaperWindow();
                _wallpaperWindow.Show();
            }
            _wallpaperWindow.SyncToPrimaryScreen();
            _wallpaperWindow.UpdateFrame(_activeSettings.WallpaperScene, _wallpaperElapsed);
        }
        else if (_wallpaperWindow is not null)
        {
            _wallpaperWindow.ShutdownCleanly();
            _wallpaperWindow = null;
        }

        // Ensure click-through snow overlay is active
        if (_overlayWindow is null)
        {
            _overlayWindow = new WinterSnowOverlayWindow();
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

        if (_frameTimer is null)
        {
            _lastFrameTick = Stopwatch.GetTimestamp();
            _frameTimer = new DispatcherTimer(DispatcherPriority.Render, _dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(33) // Smooth 30 FPS, tiny CPU footprint
            };
            _frameTimer.Tick += OnFrameTick;
            _frameTimer.Start();
        }

        if (_windowScanTimer is null)
        {
            _windowScanTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(450)
            };
            _windowScanTimer.Tick += (_, _) => QueueBackgroundWindowScan();
            _windowScanTimer.Start();
            QueueBackgroundWindowScan();
        }
    }

    private void OnFrameTick(object? sender, EventArgs e)
    {
        if (_disposed || _engine is null || _overlayWindow is null)
            return;

        long now = Stopwatch.GetTimestamp();
        double dt = (double)(now - _lastFrameTick) / Stopwatch.Frequency;
        _lastFrameTick = now;

        if (_pausedForFullscreen)
            return;

        // Passive cursor read (ZERO hooks, NEVER delays or stutters mouse movement!)
        bool hasCursor = false;
        double cx = 0, cy = 0;
        if (_activeSettings.CursorSweepEnabled && WinterDesktopNative.GetCursorPos(out var pt))
        {
            double invScale = _dpiScale > 0.1 ? 1.0 / _dpiScale : 1.0;
            cx = pt.X * invScale;
            cy = pt.Y * invScale;
            hasCursor = true;
        }

        _engine.Step(dt, _activeSettings, cx, cy, hasCursor);
        _overlayWindow.RedrawFrame();

        if (_wallpaperWindow is not null && _activeSettings.WallpaperScene != WinterWallpaperScene.None)
        {
            _wallpaperElapsed += Math.Clamp(dt, 0.001, 0.08);
            _wallpaperWindow.UpdateFrame(_activeSettings.WallpaperScene, _wallpaperElapsed);
        }
    }

    private void QueueBackgroundWindowScan()
    {
        if (_disposed || _overlayWindow is null || _engine is null)
            return;

        if (Interlocked.CompareExchange(ref _scanInFlight, 1, 0) != 0)
            return;

        IntPtr overlayHwnd = _overlayWindow.Hwnd;
        IntPtr wallpaperHwnd = _wallpaperWindow?.Hwnd ?? IntPtr.Zero;
        double scale = _dpiScale;
        double sw = _engine.ScreenWidth;
        double sh = _engine.ScreenHeight;
        bool pauseFullscreen = _activeSettings.PauseInFullscreen;
        bool needWindows = _activeSettings.AccumulateOnWindows || _activeSettings.EnableGarlands;

        Task.Run(() =>
        {
            try
            {
                bool fullscreen = pauseFullscreen && TaskbarNative.IsFullscreenAppActive(overlayHwnd);
                List<DesktopWindowRect>? rects = (!fullscreen && needWindows)
                    ? WinterDesktopNative.EnumerateVisibleWindowRects(scale, sw, sh, overlayHwnd, wallpaperHwnd)
                    : null;

                _dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                {
                    if (_disposed || _overlayWindow is null || _engine is null) return;

                    if (fullscreen != _pausedForFullscreen)
                    {
                        _pausedForFullscreen = fullscreen;
                        if (fullscreen)
                        {
                            if (_overlayWindow.IsVisible) _overlayWindow.Hide();
                            if (_wallpaperWindow is { IsVisible: true }) _wallpaperWindow.Hide();
                        }
                        else
                        {
                            if (!_overlayWindow.IsVisible) _overlayWindow.Show();
                            if (_wallpaperWindow is not null && _activeSettings.WallpaperScene != WinterWallpaperScene.None && !_wallpaperWindow.IsVisible)
                                _wallpaperWindow.Show();
                            _lastFrameTick = Stopwatch.GetTimestamp();
                        }
                    }

                    if (!fullscreen)
                    {
                        _wallpaperWindow?.KeepBehindAppsIfFallback();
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

        if (_frameTimer is not null)
        {
            _frameTimer.Stop();
            _frameTimer.Tick -= OnFrameTick;
            _frameTimer = null;
        }

        if (_windowScanTimer is not null)
        {
            _windowScanTimer.Stop();
            _windowScanTimer = null;
        }

        if (_overlayWindow is not null)
        {
            try { _overlayWindow.Close(); } catch { }
            _overlayWindow = null;
        }

        if (_wallpaperWindow is not null)
        {
            try { _wallpaperWindow.ShutdownCleanly(); } catch { }
            _wallpaperWindow = null;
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
    }
}
