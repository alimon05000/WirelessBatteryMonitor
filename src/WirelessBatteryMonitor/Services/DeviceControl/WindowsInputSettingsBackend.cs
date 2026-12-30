using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Native;

namespace WirelessBatteryMonitor.Services.DeviceControl;

/// <summary>
/// Reads and applies real universal Windows pointer &amp; keyboard system settings via SystemParametersInfo
/// and SetDoubleClickTime. Works on every mouse and keyboard regardless of manufacturer.
/// </summary>
public static class WindowsInputSettingsBackend
{
    public sealed record CurrentWindowsInputState(
        int PointerSpeed,
        bool EnhancePointerPrecision,
        int ScrollLines,
        int ScrollChars,
        bool ScrollInactiveWindows,
        bool SwapMouseButtons,
        int DoubleClickTimeMs,
        int MouseHoverTimeMs,
        bool SnapToDefaultButton,
        bool MouseSonar,
        bool MouseVanish,
        bool MouseClickLock,
        int MouseTrails,
        int KeyboardSpeed,
        int KeyboardDelay);

    public static CurrentWindowsInputState ReadCurrent()
    {
        int speed = 10;
        InputControlNative.SystemParametersInfo(InputControlNative.SPI_GETMOUSESPEED, 0, ref speed, 0);

        int[] mouseParams = new int[3];
        InputControlNative.SystemParametersInfo(InputControlNative.SPI_GETMOUSE, 0, mouseParams, 0);
        bool accel = mouseParams[2] != 0;

        int scrollLines = 3;
        InputControlNative.SystemParametersInfo(InputControlNative.SPI_GETWHEELSCROLLLINES, 0, ref scrollLines, 0);
        scrollLines = Math.Clamp(scrollLines, 1, 15);

        int scrollChars = 3;
        InputControlNative.SystemParametersInfo(InputControlNative.SPI_GETWHEELSCROLLCHARS, 0, ref scrollChars, 0);
        scrollChars = Math.Clamp(scrollChars, 1, 15);

        int wheelRouting = InputControlNative.MOUSEWHEEL_ROUTING_MOUSE_POS;
        InputControlNative.SystemParametersInfo(InputControlNative.SPI_GETMOUSEWHEELROUTING, 0, ref wheelRouting, 0);
        bool scrollInactive = wheelRouting != InputControlNative.MOUSEWHEEL_ROUTING_FOCUS;

        bool swapped = InputControlNative.GetSystemMetrics(InputControlNative.SM_SWAPBUTTON) != 0;

        int doubleClickMs = Math.Clamp((int)InputControlNative.GetDoubleClickTime(), 200, 900);

        int hoverMs = 400;
        InputControlNative.SystemParametersInfo(InputControlNative.SPI_GETMOUSEHOVERTIME, 0, ref hoverMs, 0);
        hoverMs = Math.Clamp(hoverMs, 50, 800);

        bool snapDef = false;
        InputControlNative.SystemParametersInfo(InputControlNative.SPI_GETSNAPTODEFBUTTON, 0, ref snapDef, 0);

        bool sonar = false;
        InputControlNative.SystemParametersInfo(InputControlNative.SPI_GETMOUSESONAR, 0, ref sonar, 0);

        bool vanish = false;
        InputControlNative.SystemParametersInfo(InputControlNative.SPI_GETMOUSEVANISH, 0, ref vanish, 0);

        bool clickLock = false;
        InputControlNative.SystemParametersInfo(InputControlNative.SPI_GETMOUSECLICKLOCK, 0, ref clickLock, 0);

        int trails = 0;
        InputControlNative.SystemParametersInfo(InputControlNative.SPI_GETMOUSETRAILS, 0, ref trails, 0);
        trails = trails <= 1 ? 0 : Math.Clamp(trails, 2, 7);

        int kbSpeed = 31;
        InputControlNative.SystemParametersInfo(InputControlNative.SPI_GETKEYBOARDSPEED, 0, ref kbSpeed, 0);

        int kbDelay = 1;
        InputControlNative.SystemParametersInfo(InputControlNative.SPI_GETKEYBOARDDELAY, 0, ref kbDelay, 0);

        return new CurrentWindowsInputState(
            Math.Clamp(speed, 1, 20),
            accel,
            scrollLines,
            scrollChars,
            scrollInactive,
            swapped,
            doubleClickMs,
            hoverMs,
            snapDef,
            sonar,
            vanish,
            clickLock,
            trails,
            Math.Clamp(kbSpeed, 0, 31),
            Math.Clamp(kbDelay, 0, 3));
    }

    public static bool ApplyMouseSettings(DeviceConfigSettings config)
    {
        bool anyApplied = false;
        const uint flags = InputControlNative.SPIF_UPDATEINIFILE | InputControlNative.SPIF_SENDCHANGE;

        if (config.WindowsPointerSpeed.HasValue)
        {
            int speed = Math.Clamp(config.WindowsPointerSpeed.Value, 1, 20);
            if (InputControlNative.SystemParametersInfo(InputControlNative.SPI_SETMOUSESPEED, 0, new IntPtr(speed), flags))
                anyApplied = true;
        }

        if (config.EnhancePointerPrecision.HasValue)
        {
            int[] p = config.EnhancePointerPrecision.Value ? [6, 10, 1] : [0, 0, 0];
            if (InputControlNative.SystemParametersInfo(InputControlNative.SPI_SETMOUSE, 0, p, flags))
                anyApplied = true;
        }

        if (config.ScrollLines.HasValue)
        {
            uint lines = (uint)Math.Clamp(config.ScrollLines.Value, 1, 15);
            if (InputControlNative.SystemParametersInfo(InputControlNative.SPI_SETWHEELSCROLLLINES, lines, IntPtr.Zero, flags))
                anyApplied = true;
        }

        if (config.ScrollChars.HasValue)
        {
            uint chars = (uint)Math.Clamp(config.ScrollChars.Value, 1, 15);
            if (InputControlNative.SystemParametersInfo(InputControlNative.SPI_SETWHEELSCROLLCHARS, chars, IntPtr.Zero, flags))
                anyApplied = true;
        }

        if (config.ScrollInactiveWindows.HasValue)
        {
            int routing = config.ScrollInactiveWindows.Value
                ? InputControlNative.MOUSEWHEEL_ROUTING_MOUSE_POS
                : InputControlNative.MOUSEWHEEL_ROUTING_FOCUS;
            if (InputControlNative.SystemParametersInfo(InputControlNative.SPI_SETMOUSEWHEELROUTING, 0, new IntPtr(routing), flags))
                anyApplied = true;
        }

        if (config.SwapMouseButtons.HasValue)
        {
            uint swap = config.SwapMouseButtons.Value ? 1u : 0u;
            if (InputControlNative.SystemParametersInfo(InputControlNative.SPI_SETMOUSEBUTTONSWAP, swap, IntPtr.Zero, flags))
                anyApplied = true;
        }

        if (config.DoubleClickTimeMs.HasValue)
        {
            uint ms = (uint)Math.Clamp(config.DoubleClickTimeMs.Value, 200, 900);
            if (InputControlNative.SetDoubleClickTime(ms))
                anyApplied = true;
        }

        if (config.MouseHoverTimeMs.HasValue)
        {
            uint ms = (uint)Math.Clamp(config.MouseHoverTimeMs.Value, 50, 800);
            if (InputControlNative.SystemParametersInfo(InputControlNative.SPI_SETMOUSEHOVERTIME, ms, IntPtr.Zero, flags))
                anyApplied = true;
        }

        if (config.SnapToDefaultButton.HasValue)
        {
            uint on = config.SnapToDefaultButton.Value ? 1u : 0u;
            if (InputControlNative.SystemParametersInfo(InputControlNative.SPI_SETSNAPTODEFBUTTON, on, IntPtr.Zero, flags))
                anyApplied = true;
        }

        if (config.MouseSonar.HasValue)
        {
            IntPtr on = config.MouseSonar.Value ? new IntPtr(1) : IntPtr.Zero;
            if (InputControlNative.SystemParametersInfo(InputControlNative.SPI_SETMOUSESONAR, 0, on, flags))
                anyApplied = true;
        }

        if (config.MouseVanish.HasValue)
        {
            IntPtr on = config.MouseVanish.Value ? new IntPtr(1) : IntPtr.Zero;
            if (InputControlNative.SystemParametersInfo(InputControlNative.SPI_SETMOUSEVANISH, 0, on, flags))
                anyApplied = true;
        }

        if (config.MouseClickLock.HasValue)
        {
            IntPtr on = config.MouseClickLock.Value ? new IntPtr(1) : IntPtr.Zero;
            if (InputControlNative.SystemParametersInfo(InputControlNative.SPI_SETMOUSECLICKLOCK, 0, on, flags))
                anyApplied = true;
        }

        if (config.MouseTrails.HasValue)
        {
            int raw = config.MouseTrails.Value;
            uint trails = raw <= 1 ? 0u : (uint)Math.Clamp(raw, 2, 7);
            if (InputControlNative.SystemParametersInfo(InputControlNative.SPI_SETMOUSETRAILS, trails, IntPtr.Zero, flags))
                anyApplied = true;
        }

        return anyApplied;
    }

    public static bool ApplyKeyboardSettings(DeviceConfigSettings config)
    {
        bool anyApplied = false;
        const uint flags = InputControlNative.SPIF_UPDATEINIFILE | InputControlNative.SPIF_SENDCHANGE;

        if (config.KeyRepeatSpeed.HasValue)
        {
            uint speed = (uint)Math.Clamp(config.KeyRepeatSpeed.Value, 0, 31);
            if (InputControlNative.SystemParametersInfo(InputControlNative.SPI_SETKEYBOARDSPEED, speed, IntPtr.Zero, flags))
                anyApplied = true;
        }

        if (config.KeyRepeatDelay.HasValue)
        {
            uint delay = (uint)Math.Clamp(config.KeyRepeatDelay.Value, 0, 3);
            if (InputControlNative.SystemParametersInfo(InputControlNative.SPI_SETKEYBOARDDELAY, delay, IntPtr.Zero, flags))
                anyApplied = true;
        }

        return anyApplied;
    }
}
