using WirelessBatteryMonitor.Localization;
using System.Collections.ObjectModel;
using System.Windows.Media;
using System.Windows.Threading;
using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Services.Tools;

namespace WirelessBatteryMonitor.ViewModels;

public sealed class NoteCardItemViewModel : ObservableObject
{
    private readonly QuickNote _note;
    private string _timerText = string.Empty;
    private bool _hasActiveTimer;
    private bool _isTimerFired;

    public string Id => _note.Id;
    public string Title => _note.GetPreviewTitle();
    public string PreviewBody { get; }
    public string ChecklistSummary { get; }
    public bool HasChecklistSummary => !string.IsNullOrEmpty(ChecklistSummary);
    public bool IsTemporary => _note.IsTemporary;
    public bool IsPinned => _note.IsPinned;
    public bool IsOpenOnDesktop => _note.IsOpenOnDesktop;
    public string TypeBadgeText => _note.IsTemporary ? UiText.Get("Временная") : UiText.Get("Постоянная");
    public string UpdatedText { get; }
    public System.Windows.Media.Brush AccentBrush { get; }

    public string TimerText
    {
        get => _timerText;
        private set => SetProperty(ref _timerText, value);
    }

    public bool HasActiveTimer
    {
        get => _hasActiveTimer;
        private set => SetProperty(ref _hasActiveTimer, value);
    }

    public bool IsTimerFired
    {
        get => _isTimerFired;
        private set => SetProperty(ref _isTimerFired, value);
    }

    public NoteCardItemViewModel(QuickNote note)
    {
        _note = note;

        string content = (note.Content ?? string.Empty).Trim();
        PreviewBody = string.IsNullOrWhiteSpace(content)
            ? (note.ChecklistItems.Count > 0 ? UiText.Get("Список дел") : UiText.Get("Пустая заметка"))
            : (content.Length > 140 ? content[..139] + "…" : content);

        if (note.ChecklistItems.Count > 0)
        {
            int done = note.ChecklistItems.Count(i => i.IsCompleted);
            ChecklistSummary = UiText.Format("Задачи: {0} из {1}", done, note.ChecklistItems.Count);
        }
        else
        {
            ChecklistSummary = string.Empty;
        }

        UpdatedText = note.UpdatedUtc.ToLocalTime().ToString("dd.MM HH:mm");

        string hex = note.Color switch
        {
            NoteColor.Amber => "#F59E0B",
            NoteColor.Emerald => "#10B981",
            NoteColor.Violet => "#A78BFA",
            NoteColor.Rose => "#FB7185",
            _ => "#38BDF8"
        };
        AccentBrush = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex));
        AccentBrush.Freeze();

        RefreshCountdown();
    }

    public void RefreshCountdown()
    {
        if (_note.ReminderTargetUtc.HasValue && !_note.ReminderFired)
        {
            var rem = _note.ReminderTargetUtc.Value - DateTimeOffset.UtcNow;
            if (rem < TimeSpan.Zero) rem = TimeSpan.Zero;
            TimerText = rem.TotalHours >= 1
                ? $"{(int)rem.TotalHours}:{rem.Minutes:D2}:{rem.Seconds:D2}"
                : $"{rem.Minutes:D2}:{rem.Seconds:D2}";
            HasActiveTimer = true;
            IsTimerFired = false;
        }
        else if (_note.ReminderTargetUtc.HasValue && _note.ReminderFired)
        {
            TimerText = UiText.Get("Время вышло!");
            HasActiveTimer = false;
            IsTimerFired = true;
        }
        else
        {
            TimerText = string.Empty;
            HasActiveTimer = false;
            IsTimerFired = false;
        }
    }
}

public sealed class NotesManagerViewModel : ObservableObject, IDisposable
{
    private readonly NotesService _notesService;
    private readonly FloatingNotesManager _notesManager;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _tickTimer;

    private string _filterMode = "all"; // all | temp | checklist | timer
    private string _searchText = string.Empty;

    public ObservableCollection<NoteCardItemViewModel> FilteredNotes { get; } = new();

    public RelayCommand CreateQuickNoteCommand { get; }
    public RelayCommand CreateChecklistNoteCommand { get; }
    public RelayCommand OpenQrToolCommand { get; }
    public RelayCommand ClearTemporaryNotesCommand { get; }
    public RelayCommand OpenNoteCommand { get; }
    public RelayCommand DeleteNoteCommand { get; }
    public RelayCommand QuickTimer30Command { get; }

    public event EventHandler? OpenQrToolRequested;

    public bool IsFilterAll { get => _filterMode == "all"; set { if (value) SetFilter("all"); } }
    public bool IsFilterTemp { get => _filterMode == "temp"; set { if (value) SetFilter("temp"); } }
    public bool IsFilterChecklist { get => _filterMode == "checklist"; set { if (value) SetFilter("checklist"); } }
    public bool IsFilterTimer { get => _filterMode == "timer"; set { if (value) SetFilter("timer"); } }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
                RebuildList();
        }
    }

    public bool HasNotes => FilteredNotes.Count > 0;
    public bool HasNoNotes => FilteredNotes.Count == 0;
    public int TotalNotesCount => _notesService.GetAllNotes().Count;
    public int ActiveTimersCount => _notesService.GetAllNotes().Count(n => n.HasActiveReminder);

    public string SubtitleText => TotalNotesCount switch
    {
        0 => UiText.Get("Заметки поверх игр, браузера и любых окон с таймерами-напоминаниями"),
        1 => ActiveTimersCount > 0 ? UiText.Format("1 заметка • активных таймеров: {0}", ActiveTimersCount) : UiText.Get("1 сохранённая заметка"),
        >= 2 and <= 4 => ActiveTimersCount > 0 ? UiText.Format("{0} заметки • активных таймеров: {1}", TotalNotesCount, ActiveTimersCount) : UiText.Format("{0} сохранённые заметки", TotalNotesCount),
        _ => ActiveTimersCount > 0 ? UiText.Format("{0} заметок • активных таймеров: {1}", TotalNotesCount, ActiveTimersCount) : UiText.Format("{0} сохранённых заметок", TotalNotesCount)
    };

    public NotesManagerViewModel(NotesService notesService, FloatingNotesManager notesManager, Dispatcher dispatcher)
    {
        _notesService = notesService;
        _notesManager = notesManager;
        _dispatcher = dispatcher;

        CreateQuickNoteCommand = new RelayCommand(() => _notesManager.OpenNewQuickNote(isTemporary: true, withChecklist: false));
        CreateChecklistNoteCommand = new RelayCommand(() => _notesManager.OpenNewQuickNote(isTemporary: false, withChecklist: true));
        OpenQrToolCommand = new RelayCommand(() => OpenQrToolRequested?.Invoke(this, EventArgs.Empty));
        ClearTemporaryNotesCommand = new RelayCommand(() =>
        {
            var temps = _notesService.GetAllNotes().Where(n => n.IsTemporary).Select(n => n.Id).ToList();
            foreach (var id in temps)
                _notesManager.CloseAndRemoveNoteWindow(id);
            _notesService.ClearTemporaryNotes();
        });
        OpenNoteCommand = new RelayCommand(param =>
        {
            if (param is string id)
                _notesManager.OpenOrFocusNote(id);
        });
        DeleteNoteCommand = new RelayCommand(param =>
        {
            if (param is string id)
            {
                _notesManager.CloseAndRemoveNoteWindow(id);
                _notesService.DeleteNote(id);
            }
        });
        QuickTimer30Command = new RelayCommand(param =>
        {
            if (param is string id)
            {
                _notesService.SetReminder(id, TimeSpan.FromMinutes(30));
                _notesManager.OpenOrFocusNote(id);
            }
        });

        _notesService.NotesChanged += OnNotesChanged;

        _tickTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _tickTimer.Tick += (_, _) =>
        {
            foreach (var card in FilteredNotes)
                card.RefreshCountdown();
        };
        _tickTimer.Start();

        RebuildList();
    }

    private void SetFilter(string mode)
    {
        if (_filterMode == mode) return;
        _filterMode = mode;
        OnPropertyChanged(nameof(IsFilterAll));
        OnPropertyChanged(nameof(IsFilterTemp));
        OnPropertyChanged(nameof(IsFilterChecklist));
        OnPropertyChanged(nameof(IsFilterTimer));
        RebuildList();
    }

    private void OnNotesChanged(object? sender, EventArgs e)
    {
        _dispatcher.BeginInvoke(RebuildList);
    }

    public void RebuildList()
    {
        var all = _notesService.GetAllNotes();
        IEnumerable<QuickNote> query = all;

        query = _filterMode switch
        {
            "temp" => query.Where(n => n.IsTemporary),
            "checklist" => query.Where(n => n.ChecklistItems.Count > 0),
            "timer" => query.Where(n => n.ReminderTargetUtc.HasValue),
            _ => query
        };

        if (!string.IsNullOrWhiteSpace(_searchText))
        {
            string q = _searchText.Trim();
            query = query.Where(n =>
                (n.Title?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (n.Content?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false) ||
                n.ChecklistItems.Any(i => i.Text.Contains(q, StringComparison.OrdinalIgnoreCase)));
        }

        FilteredNotes.Clear();
        foreach (var n in query)
            FilteredNotes.Add(new NoteCardItemViewModel(n));

        OnPropertyChanged(nameof(HasNotes));
        OnPropertyChanged(nameof(HasNoNotes));
        OnPropertyChanged(nameof(TotalNotesCount));
        OnPropertyChanged(nameof(ActiveTimersCount));
        OnPropertyChanged(nameof(SubtitleText));
    }

    public void Dispose()
    {
        _tickTimer.Stop();
        _notesService.NotesChanged -= OnNotesChanged;
    }
}
