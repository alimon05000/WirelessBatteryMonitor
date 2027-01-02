using WirelessBatteryMonitor.Localization;
namespace WirelessBatteryMonitor.Models;

public enum NoteColor
{
    Cyan = 0,
    Amber = 1,
    Emerald = 2,
    Violet = 3,
    Rose = 4
}

public sealed class NoteChecklistItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Text { get; set; } = string.Empty;
    public bool IsCompleted { get; set; }
}

/// <summary>
/// Persistent model for floating overlay notes (supports free text, interactive TODO checklists,
/// temporary vs permanent tagging, always-on-top pinning, collapsing, opacity, and countdown reminders).
/// </summary>
public sealed class QuickNote
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Title { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public List<NoteChecklistItem> ChecklistItems { get; set; } = new();
    public NoteColor Color { get; set; } = NoteColor.Cyan;
    public bool IsTemporary { get; set; } = true;
    public bool IsPinned { get; set; } = true;
    public bool IsCollapsed { get; set; } = false;
    public bool IsOpenOnDesktop { get; set; } = true;
    public double Opacity { get; set; } = 0.96;
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double WindowWidth { get; set; } = 330;
    public double WindowHeight { get; set; } = 310;

    // Timer / Reminder
    public DateTimeOffset? ReminderTargetUtc { get; set; }
    public bool ReminderFired { get; set; }

    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedUtc { get; set; } = DateTimeOffset.UtcNow;

    public bool HasActiveReminder => ReminderTargetUtc.HasValue && !ReminderFired;

    public string GetPreviewTitle()
    {
        if (!string.IsNullOrWhiteSpace(Title))
            return Title.Trim();

        if (!string.IsNullOrWhiteSpace(Content))
        {
            var firstLine = Content.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
            if (!string.IsNullOrWhiteSpace(firstLine))
                return firstLine.Length > 42 ? firstLine[..41] + "…" : firstLine;
        }

        var firstTodo = ChecklistItems.FirstOrDefault(i => !string.IsNullOrWhiteSpace(i.Text))?.Text.Trim();
        if (!string.IsNullOrWhiteSpace(firstTodo))
            return firstTodo.Length > 42 ? firstTodo[..41] + "…" : firstTodo;

        return IsTemporary ? UiText.Get("Временная заметка") : UiText.Get("Заметка");
    }
}
