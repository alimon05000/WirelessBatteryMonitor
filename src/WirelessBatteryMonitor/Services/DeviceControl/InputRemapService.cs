using System.Runtime.InteropServices;
using System.Windows.Threading;
using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Native;

namespace WirelessBatteryMonitor.Services.DeviceControl;

/// <summary>
/// Real, instant keyboard key remapping &amp; mouse side-button remapping service using Win32
/// WH_KEYBOARD_LL / WH_MOUSE_LL hooks + SendInput.
/// Hooks are ONLY installed when at least one active remap rule exists in the active profile (zero overhead otherwise).
/// </summary>
public sealed class InputRemapService : IDisposable
{
    private readonly Dispatcher _uiDispatcher;
    private readonly InputControlNative.LowLevelHookProc _keyboardProc;
    private readonly InputControlNative.LowLevelHookProc _mouseProc;

    private IntPtr _keyboardHook;
    private IntPtr _mouseHook;

    private volatile Dictionary<int, KeyRemapRule> _activeKeyMap = new();
    private volatile Dictionary<MouseRemapSource, MouseButtonRemap> _activeMouseMap = new();
    private bool _disposed;

    public int ActiveRuleCount => _activeKeyMap.Count + _activeMouseMap.Count;

    public InputRemapService(Dispatcher uiDispatcher)
    {
        _uiDispatcher = uiDispatcher;
        _keyboardProc = KeyboardHookCallback;
        _mouseProc = MouseHookCallback;
    }

    public void ApplyProfileRemaps(UserProfile profile)
    {
        if (_disposed) return;

        var keyMap = new Dictionary<int, KeyRemapRule>();
        var mouseMap = new Dictionary<MouseRemapSource, MouseButtonRemap>();

        foreach (var cfg in profile.DeviceConfigs.Values)
        {
            if (cfg.KeyRemaps is not null)
            {
                foreach (var rule in cfg.KeyRemaps)
                {
                    if (rule.IsEnabled && rule.SourceVirtualKey > 0)
                        keyMap[rule.SourceVirtualKey] = rule.Clone();
                }
            }

            if (cfg.MouseButtonRemaps is not null)
            {
                foreach (var mRule in cfg.MouseButtonRemaps)
                {
                    if (mRule.IsEnabled)
                        mouseMap[mRule.SourceButton] = mRule.Clone();
                }
            }
        }

        _activeKeyMap = keyMap;
        _activeMouseMap = mouseMap;

        // Hooks must be installed and unhooked on the UI message-pump thread!
        _uiDispatcher.BeginInvoke(() =>
        {
            if (_disposed) return;
            SyncHookState(needKeyboard: keyMap.Count > 0, needMouse: mouseMap.Count > 0);
        });
    }

    private void SyncHookState(bool needKeyboard, bool needMouse)
    {
        IntPtr hMod = InputControlNative.GetModuleHandle(null);

        if (needKeyboard && _keyboardHook == IntPtr.Zero)
        {
            _keyboardHook = InputControlNative.SetWindowsHookEx(
                InputControlNative.WH_KEYBOARD_LL,
                _keyboardProc,
                hMod,
                0);
        }
        else if (!needKeyboard && _keyboardHook != IntPtr.Zero)
        {
            InputControlNative.UnhookWindowsHookEx(_keyboardHook);
            _keyboardHook = IntPtr.Zero;
        }

        if (needMouse && _mouseHook == IntPtr.Zero)
        {
            _mouseHook = InputControlNative.SetWindowsHookEx(
                InputControlNative.WH_MOUSE_LL,
                _mouseProc,
                hMod,
                0);
        }
        else if (!needMouse && _mouseHook != IntPtr.Zero)
        {
            InputControlNative.UnhookWindowsHookEx(_mouseHook);
            _mouseHook = IntPtr.Zero;
        }
    }

    private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var data = Marshal.PtrToStructure<InputControlNative.KBDLLHOOKSTRUCT>(lParam);

            // Never intercept our own injected events (prevents recursion)
            if (data.dwExtraInfo != InputControlNative.InjectedMagic &&
                (data.flags & InputControlNative.LLKHF_INJECTED) == 0)
            {
                var map = _activeKeyMap;
                if (map.TryGetValue((int)data.vkCode, out var rule))
                {
                    int msg = wParam.ToInt32();
                    bool isDown = msg is InputControlNative.WM_KEYDOWN or InputControlNative.WM_SYSKEYDOWN;
                    bool isUp = msg is InputControlNative.WM_KEYUP or InputControlNative.WM_SYSKEYUP;

                    if (isDown || isUp)
                    {
                        ExecuteRemapAction(rule.ActionKind, rule.TargetVirtualKey, isDown, isUp);
                        return new IntPtr(1); // Swallow original key
                    }
                }
            }
        }

        return InputControlNative.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
    }

    private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            // Fast-path skip WM_MOUSEMOVE / LButton / RButton / Wheel BEFORE any struct marshaling!
            int msg = wParam.ToInt32();
            if (msg is InputControlNative.WM_MBUTTONDOWN or InputControlNative.WM_MBUTTONUP
                or InputControlNative.WM_XBUTTONDOWN or InputControlNative.WM_XBUTTONUP)
            {
                var data = Marshal.PtrToStructure<InputControlNative.MSLLHOOKSTRUCT>(lParam);
                if (data.dwExtraInfo != InputControlNative.InjectedMagic &&
                    (data.flags & InputControlNative.LLMHF_INJECTED) == 0)
                {
                    MouseRemapSource? source = null;
                    bool isDown = false;
                    bool isUp = false;

                    if (msg is InputControlNative.WM_MBUTTONDOWN or InputControlNative.WM_MBUTTONUP)
                    {
                        source = MouseRemapSource.MiddleButton;
                        isDown = msg == InputControlNative.WM_MBUTTONDOWN;
                        isUp = msg == InputControlNative.WM_MBUTTONUP;
                    }
                    else
                    {
                        int xButton = (int)((data.mouseData >> 16) & 0xFFFF);
                        if (xButton == 1) source = MouseRemapSource.XButton1;
                        else if (xButton == 2) source = MouseRemapSource.XButton2;
                        isDown = msg == InputControlNative.WM_XBUTTONDOWN;
                        isUp = msg == InputControlNative.WM_XBUTTONUP;
                    }

                    if (source.HasValue && _activeMouseMap.TryGetValue(source.Value, out var rule))
                    {
                        ExecuteRemapAction(rule.ActionKind, rule.TargetVirtualKey, isDown, isUp);
                        return new IntPtr(1); // Swallow original mouse button
                    }
                }
            }
        }

        return InputControlNative.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    private static void ExecuteRemapAction(RemapActionKind kind, int targetVk, bool isDown, bool isUp)
    {
        switch (kind)
        {
            case RemapActionKind.Disable:
                return;

            case RemapActionKind.Key when targetVk > 0:
                if (isDown) InputControlNative.SendKeyEvent((ushort)targetVk, keyUp: false);
                else if (isUp) InputControlNative.SendKeyEvent((ushort)targetVk, keyUp: true);
                break;

            case RemapActionKind.VolumeUp when isDown:
                InputControlNative.SendKeyTap(0xAF);
                break;

            case RemapActionKind.VolumeDown when isDown:
                InputControlNative.SendKeyTap(0xAE);
                break;

            case RemapActionKind.VolumeMute when isDown:
                InputControlNative.SendKeyTap(0xAD);
                break;

            case RemapActionKind.PlayPause when isDown:
                InputControlNative.SendKeyTap(0xB3);
                break;

            case RemapActionKind.NextTrack when isDown:
                InputControlNative.SendKeyTap(0xB0);
                break;

            case RemapActionKind.PrevTrack when isDown:
                InputControlNative.SendKeyTap(0xB1);
                break;

            case RemapActionKind.Copy when isDown:
                InputControlNative.SendCtrlCombo((ushort)'C');
                break;

            case RemapActionKind.Paste when isDown:
                InputControlNative.SendCtrlCombo((ushort)'V');
                break;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _activeKeyMap = new Dictionary<int, KeyRemapRule>();
        _activeMouseMap = new Dictionary<MouseRemapSource, MouseButtonRemap>();

        try
        {
            if (_uiDispatcher.CheckAccess())
            {
                SyncHookState(false, false);
            }
            else
            {
                _uiDispatcher.Invoke(() => SyncHookState(false, false));
            }
        }
        catch { }
    }
}
