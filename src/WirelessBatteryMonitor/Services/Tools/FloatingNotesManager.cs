using System.Media;
using System.Windows;
using System.Windows.Threading;
using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Views;

namespace WirelessBatteryMonitor.Services.Tools;

/// <summary>
/// Coordinates all floating StickyNoteWindow overlays on the desktop:
/// restores open notes on startup, spawns new quick notes via hotkey, toggles global overlay visibility,
/// and surfaces reminder alerts when a note's countdown timer expires.
/// </summary>
public sealed class FloatingNotesManager : IDisposable
{
    private readonly NotesService _notesService;
    private readonly NotificationService _notificationService;
    private readonly Dispatcher _dispatcher;
    private readonly Dictionary<string, StickyNoteWindow> _windows = new(StringComparer.OrdinalIgnoreCase);
    private bool _allHiddenByToggle;
    private bool _disposed;

    public event EventHandler<string>? OpenQrFromNoteRequested;

    public FloatingNotesManager(NotesService notesService, NotificationService notificationService, Dispatcher dispatcher)
    {
        _notesService = notesService;
        _notificationService = notificationService;
        _dispatcher = dispatcher;

        _notesService.ReminderTriggered += OnReminderTriggered;
    }

    public void RestoreOpenDesktopNotes()
    {
        foreach (var note in _notesService.GetAllNotes().Where(n => n.IsOpenOnDesktop))
        {
            OpenOrFocusNote(note, focusContent: false);
        }
    }

    public void OpenNewQuickNote(bool isTemporary = true, bool withChecklist = false)
    {
        _allHiddenByToggle = false;
        var note = _notesService.CreateNote(isTemporary: isTemporary, withChecklist: withChecklist);

        // Cascade position cleanly if other notes are already visible
        var wa = SystemParameters.WorkArea;
        int offset = (_windows.Values.Count(w => w.IsVisible) % 6) * 26;
        note.WindowLeft = Math.Max(wa.Left + 24, wa.Right - note.WindowWidth - 28 - offset);
        note.WindowTop = Math.Max(wa.Top + 24, wa.Top + 60 + offset);
        _notesService.UpdateNote(note);

        OpenOrFocusNote(note, focusContent: true);
    }

    public void OpenOrFocusNote(string noteId)
    {
        var note = _notesService.GetById(noteId);
        if (note is not null)
        {
            _allHiddenByToggle = false;
            OpenOrFocusNote(note, focusContent: true);
        }
    }

    public void OpenOrFocusNote(QuickNote note, bool focusContent = true)
    {
        if (_disposed) return;

        if (!_windows.TryGetValue(note.Id, out var win))
        {
            win = new StickyNoteWindow(note, _notesService);
            win.OpenQrRequested += (_, text) => OpenQrFromNoteRequested?.Invoke(this, text);
            _windows[note.Id] = win;
        }
        else
        {
            win.RefreshFromModel(note);
        }

        win.ShowAndFocusNote(focusContent);
    }

    public void CloseAndRemoveNoteWindow(string noteId)
    {
        if (_windows.TryGetValue(noteId, out var win))
        {
            _windows.Remove(noteId);
            try { win.ShutdownCleanly(); } catch { }
        }
    }

    public void ToggleAllDesktopNotesVisibility()
    {
        if (_disposed) return;

        var openNotes = _notesService.GetAllNotes().Where(n => n.IsOpenOnDesktop).ToList();
        if (openNotes.Count == 0)
        {
            OpenNewQuickNote(isTemporary: true);
            return;
        }

        bool anyVisible = _windows.Values.Any(w => w.IsVisible);
        if (anyVisible && !_allHiddenByToggle)
        {
            _allHiddenByToggle = true;
            foreach (var w in _windows.Values)
            {
                if (w.IsVisible) w.Hide();
            }
        }
        else
        {
            _allHiddenByToggle = false;
            foreach (var note in openNotes)
            {
                OpenOrFocusNote(note, focusContent: false);
            }
        }
    }

    private void OnReminderTriggered(object? sender, QuickNote note)
    {
        _dispatcher.BeginInvoke(() =>
        {
            if (_disposed) return;

            _allHiddenByToggle = false;
            _notificationService.NotifyNoteReminder(note);
            try { SystemSounds.Exclamation.Play(); } catch { }

            if (!_windows.TryGetValue(note.Id, out var win))
            {
                win = new StickyNoteWindow(note, _notesService);
                win.OpenQrRequested += (_, text) => OpenQrFromNoteRequested?.Invoke(this, text);
                _windows[note.Id] = win;
            }
            else
            {
                win.RefreshFromModel(note);
            }

            win.ShowReminderAlert();
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _notesService.ReminderTriggered -= OnReminderTriggered;

        foreach (var win in _windows.Values.ToList())
        {
            try { win.ShutdownCleanly(); } catch { }
        }
        _windows.Clear();
    }
}
