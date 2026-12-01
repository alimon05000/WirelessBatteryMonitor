using System.Runtime.InteropServices;
using System.Windows.Interop;
using WirelessBatteryMonitor.Models;

namespace WirelessBatteryMonitor.Services.Tools;

public readonly record struct HotkeyRegistrationStatus(
    bool QrOk,
    bool QuickNoteOk,
    bool ToggleNotesOk);

/// <summary>
/// Manages user-customizable system-wide hotkeys via Win32 RegisterHotKey on a dedicated hidden message window.
/// Zero polling overhead, works globally over games (borderless), browsers, and desktop apps.
/// </summary>
public sealed class GlobalHotkeyService : IDisposable
{
    private const int WM_HOTKEY = 0x0312;
    private const int IdQrCode = 9001;
    private const int IdQuickNote = 9002;
    private const int IdToggleAllNotes = 9003;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private readonly SettingsService _settingsService;
    private readonly HwndSource _messageWindow;
    private bool _paused;
    private bool _disposed;

    public HotkeyRegistrationStatus LastStatus { get; private set; } = new(true, true, true);

    public event EventHandler? QrCodeHotkeyPressed;
    public event EventHandler? QuickNoteHotkeyPressed;
    public event EventHandler? ToggleAllNotesHotkeyPressed;

    public GlobalHotkeyService(SettingsService settingsService)
    {
        _settingsService = settingsService;

        var parameters = new HwndSourceParameters("WBM_GlobalHotkeySink")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0,
            ParentWindow = new IntPtr(-3) // HWND_MESSAGE
        };
        _messageWindow = new HwndSource(parameters);
        _messageWindow.AddHook(WndProc);

        ReapplyFromSettings();
    }

    public void Pause()
    {
        if (_disposed || _paused) return;
        _paused = true;
        UnregisterAll();
    }

    public void Resume()
    {
        if (_disposed || !_paused) return;
        _paused = false;
        ReapplyFromSettings();
    }

    public HotkeyRegistrationStatus ReapplyFromSettings()
    {
        if (_disposed) return LastStatus;

        UnregisterAll();
        if (_paused)
            return LastStatus;

        var s = _settingsService.Current;
        bool qrOk = TryRegister(IdQrCode, s.QrCodeHotkey);
        bool noteOk = TryRegister(IdQuickNote, s.QuickNoteHotkey);
        bool toggleOk = TryRegister(IdToggleAllNotes, s.ToggleAllNotesHotkey);

        LastStatus = new HotkeyRegistrationStatus(qrOk, noteOk, toggleOk);
        return LastStatus;
    }

    private bool TryRegister(int id, HotkeyBinding? binding)
    {
        if (binding is null || binding.IsEmpty)
            return true; // Intentionally disabled

        bool ok = RegisterHotKey(_messageWindow.Handle, id, binding.Win32Modifiers, (uint)binding.VirtualKey);
        if (!ok)
        {
            LogService.Warn($"Global hotkey '{binding.DisplayText}' could not be registered (Win32 error {Marshal.GetLastWin32Error()}).");
        }
        return ok;
    }

    private void UnregisterAll()
    {
        IntPtr hwnd = _messageWindow.Handle;
        if (hwnd == IntPtr.Zero) return;
        UnregisterHotKey(hwnd, IdQrCode);
        UnregisterHotKey(hwnd, IdQuickNote);
        UnregisterHotKey(hwnd, IdToggleAllNotes);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY && !_paused)
        {
            int id = wParam.ToInt32();
            switch (id)
            {
                case IdQrCode:
                    handled = true;
                    QrCodeHotkeyPressed?.Invoke(this, EventArgs.Empty);
                    break;
                case IdQuickNote:
                    handled = true;
                    QuickNoteHotkeyPressed?.Invoke(this, EventArgs.Empty);
                    break;
                case IdToggleAllNotes:
                    handled = true;
                    ToggleAllNotesHotkeyPressed?.Invoke(this, EventArgs.Empty);
                    break;
            }
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        UnregisterAll();
        _messageWindow.RemoveHook(WndProc);
        _messageWindow.Dispose();
    }
}
