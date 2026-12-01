using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using WirelessBatteryMonitor.Models;

namespace WirelessBatteryMonitor.Services.Tools;

/// <summary>
/// Manages atomic persistence and real-time countdown reminder scheduling for Quick Overlay Notes.
/// Stored separately in %APPDATA%\WirelessBatteryMonitor\notes.json so notes never risk settings.json.
/// </summary>
public sealed class NotesService : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _notesPath;
    private readonly object _sync = new();
    private readonly List<QuickNote> _notes = new();
    private readonly System.Threading.Timer _reminderTimer;
    private bool _disposed;

    public event EventHandler? NotesChanged;
    public event EventHandler<QuickNote>? ReminderTriggered;

    public NotesService(string? customPath = null)
    {
        if (!string.IsNullOrWhiteSpace(customPath))
        {
            _notesPath = customPath;
        }
        else
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            _notesPath = Path.Combine(appData, "WirelessBatteryMonitor", "notes.json");
        }

        Load();

        // Check active note timers every 1 second
        _reminderTimer = new System.Threading.Timer(_ => CheckReminders(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
    }

    public IReadOnlyList<QuickNote> GetAllNotes()
    {
        lock (_sync)
        {
            return _notes
                .OrderByDescending(n => n.IsOpenOnDesktop)
                .ThenByDescending(n => n.HasActiveReminder)
                .ThenByDescending(n => n.UpdatedUtc)
                .ToList();
        }
    }

    public QuickNote? GetById(string id)
    {
        lock (_sync)
        {
            return _notes.FirstOrDefault(n => string.Equals(n.Id, id, StringComparison.OrdinalIgnoreCase));
        }
    }

    public QuickNote CreateNote(bool isTemporary = true, bool withChecklist = false, NoteColor color = NoteColor.Cyan)
    {
        var note = new QuickNote
        {
            IsTemporary = isTemporary,
            IsPinned = true,
            IsCollapsed = false,
            IsOpenOnDesktop = true,
            Color = color,
            CreatedUtc = DateTimeOffset.UtcNow,
            UpdatedUtc = DateTimeOffset.UtcNow
        };

        if (withChecklist)
        {
            note.ChecklistItems.Add(new NoteChecklistItem { Text = string.Empty, IsCompleted = false });
        }

        lock (_sync)
        {
            _notes.Insert(0, note);
            SaveLocked();
        }

        NotesChanged?.Invoke(this, EventArgs.Empty);
        return note;
    }

    public void UpdateNote(QuickNote updated, bool raiseChanged = true)
    {
        lock (_sync)
        {
            updated.UpdatedUtc = DateTimeOffset.UtcNow;
            updated.Opacity = Math.Clamp(updated.Opacity, 0.55, 1.0);
            int idx = _notes.FindIndex(n => string.Equals(n.Id, updated.Id, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
                _notes[idx] = updated;
            else
                _notes.Insert(0, updated);

            SaveLocked();
        }

        if (raiseChanged)
            NotesChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetReminder(string noteId, TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero) return;

        QuickNote? target;
        lock (_sync)
        {
            target = _notes.FirstOrDefault(n => string.Equals(n.Id, noteId, StringComparison.OrdinalIgnoreCase));
            if (target is null) return;

            target.ReminderTargetUtc = DateTimeOffset.UtcNow.Add(duration);
            target.ReminderFired = false;
            target.UpdatedUtc = DateTimeOffset.UtcNow;
            SaveLocked();
        }

        NotesChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ClearReminder(string noteId)
    {
        lock (_sync)
        {
            var target = _notes.FirstOrDefault(n => string.Equals(n.Id, noteId, StringComparison.OrdinalIgnoreCase));
            if (target is null) return;

            target.ReminderTargetUtc = null;
            target.ReminderFired = false;
            target.UpdatedUtc = DateTimeOffset.UtcNow;
            SaveLocked();
        }

        NotesChanged?.Invoke(this, EventArgs.Empty);
    }

    public void DeleteNote(string noteId)
    {
        bool removed;
        lock (_sync)
        {
            removed = _notes.RemoveAll(n => string.Equals(n.Id, noteId, StringComparison.OrdinalIgnoreCase)) > 0;
            if (removed) SaveLocked();
        }

        if (removed)
            NotesChanged?.Invoke(this, EventArgs.Empty);
    }

    public int ClearTemporaryNotes()
    {
        int removed;
        lock (_sync)
        {
            removed = _notes.RemoveAll(n => n.IsTemporary);
            if (removed > 0) SaveLocked();
        }

        if (removed > 0)
            NotesChanged?.Invoke(this, EventArgs.Empty);

        return removed;
    }

    public void CheckReminders()
    {
        if (_disposed) return;

        List<QuickNote>? due = null;
        var now = DateTimeOffset.UtcNow;

        lock (_sync)
        {
            foreach (var note in _notes)
            {
                if (note.ReminderTargetUtc.HasValue && !note.ReminderFired && now >= note.ReminderTargetUtc.Value)
                {
                    note.ReminderFired = true;
                    note.IsOpenOnDesktop = true;
                    note.IsCollapsed = false;
                    due ??= new List<QuickNote>();
                    due.Add(note);
                }
            }

            if (due is not null)
                SaveLocked();
        }

        if (due is not null)
        {
            NotesChanged?.Invoke(this, EventArgs.Empty);
            foreach (var note in due)
            {
                ReminderTriggered?.Invoke(this, note);
            }
        }
    }

    private void Load()
    {
        lock (_sync)
        {
            try
            {
                if (!File.Exists(_notesPath)) return;
                string json = File.ReadAllText(_notesPath);
                var loaded = JsonSerializer.Deserialize<List<QuickNote>>(json, JsonOptions);
                if (loaded is not null)
                {
                    _notes.Clear();
                    foreach (var n in loaded)
                    {
                        n.ChecklistItems ??= new List<NoteChecklistItem>();
                        n.Opacity = Math.Clamp(n.Opacity <= 0 ? 0.96 : n.Opacity, 0.55, 1.0);
                        _notes.Add(n);
                    }
                }
            }
            catch (Exception ex)
            {
                LogService.Warn($"Failed to read notes from {_notesPath}: {ex.Message}");
            }
        }
    }

    private void SaveLocked()
    {
        try
        {
            var dir = Path.GetDirectoryName(_notesPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            string json = JsonSerializer.Serialize(_notes, JsonOptions);
            string tmp = _notesPath + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, _notesPath, overwrite: true);
        }
        catch (Exception ex)
        {
            LogService.Error($"Failed to save notes: {ex.Message}");
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _reminderTimer.Dispose();
    }
}
