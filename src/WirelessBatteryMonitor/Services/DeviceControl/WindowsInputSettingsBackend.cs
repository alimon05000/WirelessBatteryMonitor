using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Native;

namespace WirelessBatteryMonitor.Services.DeviceControl;

/// <summary>
/// Reads and applies real universal Windows pointer &amp; keyboard system settings via SystemParametersInfo.
/// Works on every mouse and keyboard regardless of manufacturer.
/// </summary>
public static class WindowsInputSettingsBackend
{
    public sealed record CurrentWindowsInputState(
        int PointerSpeed,
        bool EnhancePointerPrecision,
        int ScrollLines,
        bool SwapMouseButtons,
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

        bool swapped = InputControlNative.GetSystemMetrics(InputControlNative.SM_SWAPBUTTON) != 0;

        int kbSpeed = 31;
        InputControlNative.SystemParametersInfo(InputControlNative.SPI_GETKEYBOARDSPEED, 0, ref kbSpeed, 0);

        int kbDelay = 1;
        InputControlNative.SystemParametersInfo(InputControlNative.SPI_GETKEYBOARDDELAY, 0, ref kbDelay, 0);

        return new CurrentWindowsInputState(
            Math.Clamp(speed, 1, 20),
            accel,
            scrollLines,
            swapped,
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

        if (config.SwapMouseButtons.HasValue)
        {
            uint swap = config.SwapMouseButtons.Value ? 1u : 0u;
            if (InputControlNative.SystemParametersInfo(InputControlNative.SPI_SETMOUSEBUTTONSWAP, swap, IntPtr.Zero, flags))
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
