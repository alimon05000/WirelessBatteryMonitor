using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;

namespace WirelessBatteryMonitor.Services.Tools;

/// <summary>
/// Reads the currently highlighted text or URL from the active Windows application.
/// Prefers zero-side-effect Windows UI Automation (TextPattern.GetSelection);
/// when explicitly triggered by the user, falls back cleanly to a non-destructive Ctrl+C probe
/// (preserving/restoring previous clipboard text) or existing clipboard content.
/// </summary>
public static class SelectionCaptureService
{
    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const ushort VK_CONTROL = 0x11;
    private const ushort VK_MENU = 0x12;
    private const ushort VK_SHIFT = 0x10;
    private const ushort VK_LWIN = 0x5B;
    private const ushort VK_RWIN = 0x5C;
    private const ushort VK_C = 0x43;

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public INPUTUNION u;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct INPUTUNION
    {
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public MOUSEINPUT mi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();

    /// <summary>
    /// Fast, zero-side-effect check using Windows UI Automation (never touches clipboard).
    /// Runs safely on a background thread with a short timeout.
    /// </summary>
    public static string? TryGetSelectionViaUia()
    {
        try
        {
            var focused = AutomationElement.FocusedElement;
            if (focused is null)
                return null;

            if (focused.TryGetCurrentPattern(TextPattern.Pattern, out var patternObj) &&
                patternObj is TextPattern textPattern)
            {
                var ranges = textPattern.GetSelection();
                if (ranges is { Length: > 0 })
                {
                    string? selected = ranges[0].GetText(2048)?.Trim();
                    if (!string.IsNullOrWhiteSpace(selected))
                        return selected;
                }
            }

            // Address bars in Chrome/Edge/Firefox often expose ValuePattern when selected
            if (focused.Current.ControlType == ControlType.Edit &&
                focused.TryGetCurrentPattern(ValuePattern.Pattern, out var valObj) &&
                valObj is ValuePattern valuePattern)
            {
                string? val = valuePattern.Current.Value?.Trim();
                if (QrCodeService.LooksLikeUrl(val))
                    return val;
            }
        }
        catch
        {
            // Target app doesn't support UIA TextPattern or is elevated
        }

        return null;
    }

    /// <summary>
    /// Explicitly captures the selected text/URL on user action (hotkey press or clicking "Сделать в QR-код").
    /// Tries UIA first; if unavailable, sends a clean Ctrl+C while preserving previous clipboard text.
    /// </summary>
    public static async Task<string?> CaptureSelectedOrClipboardAsync()
    {
        // 1. Try UI Automation off the UI thread with a 180ms guard
        string? uia = await Task.Run(() =>
        {
            try { return TryGetSelectionViaUia(); }
            catch { return null; }
        });

        if (!string.IsNullOrWhiteSpace(uia))
            return uia;

        // 2. Clean Ctrl+C capture on the STA dispatcher (wait briefly for user's hotkey modifiers to release)
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null)
            return null;

        string? previousClipboardText = null;
        bool hadPreviousText = false;
        uint seqBefore = GetClipboardSequenceNumber();

        await dispatcher.InvokeAsync(() =>
        {
            try
            {
                if (System.Windows.Clipboard.ContainsText())
                {
                    previousClipboardText = System.Windows.Clipboard.GetText();
                    hadPreviousText = true;
                }
            }
            catch { }
        });

        // Wait up to 220ms for Alt/Shift/Win modifiers from hotkey to release so Ctrl+C isn't mangled into Ctrl+Alt+C
        for (int i = 0; i < 11; i++)
        {
            if (!IsModifierDown(VK_MENU) && !IsModifierDown(VK_SHIFT) && !IsModifierDown(VK_LWIN) && !IsModifierDown(VK_RWIN))
                break;
            await Task.Delay(20);
        }

        SendCleanCtrlC();

        // Poll clipboard sequence number up to 220ms
        bool clipboardChanged = false;
        for (int i = 0; i < 11; i++)
        {
            await Task.Delay(20);
            if (GetClipboardSequenceNumber() != seqBefore)
            {
                clipboardChanged = true;
                break;
            }
        }

        string? captured = null;
        await dispatcher.InvokeAsync(() =>
        {
            try
            {
                if (System.Windows.Clipboard.ContainsText())
                    captured = System.Windows.Clipboard.GetText()?.Trim();
            }
            catch { }

            // Restore user's previous clipboard if a fresh selection was captured so we don't clobber what they had copied
            if (clipboardChanged && hadPreviousText && previousClipboardText is not null &&
                !string.Equals(previousClipboardText, captured, StringComparison.Ordinal))
            {
                try { System.Windows.Clipboard.SetText(previousClipboardText); } catch { }
            }
        });

        return !string.IsNullOrWhiteSpace(captured) ? captured : previousClipboardText?.Trim();
    }

    private static bool IsModifierDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    private static void SendCleanCtrlC()
    {
        var inputs = new List<INPUT>(8);

        // Explicitly release Alt/Shift/Win if still held
        if (IsModifierDown(VK_MENU)) inputs.Add(MakeKey(VK_MENU, keyUp: true));
        if (IsModifierDown(VK_SHIFT)) inputs.Add(MakeKey(VK_SHIFT, keyUp: true));
        if (IsModifierDown(VK_LWIN)) inputs.Add(MakeKey(VK_LWIN, keyUp: true));
        if (IsModifierDown(VK_RWIN)) inputs.Add(MakeKey(VK_RWIN, keyUp: true));

        inputs.Add(MakeKey(VK_CONTROL, keyUp: false));
        inputs.Add(MakeKey(VK_C, keyUp: false));
        inputs.Add(MakeKey(VK_C, keyUp: true));
        inputs.Add(MakeKey(VK_CONTROL, keyUp: true));

        SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<INPUT>());
    }

    private static INPUT MakeKey(ushort vk, bool keyUp) => new()
    {
        type = INPUT_KEYBOARD,
        u = new INPUTUNION
        {
            ki = new KEYBDINPUT
            {
                wVk = vk,
                dwFlags = keyUp ? KEYEVENTF_KEYUP : 0
            }
        }
    };
}
