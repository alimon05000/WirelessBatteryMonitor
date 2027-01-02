using WirelessBatteryMonitor.Localization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Native;
using WirelessBatteryMonitor.Services.Tools;

namespace WirelessBatteryMonitor.Views;

/// <summary>
/// Frameless translucent Windows 11 floating note overlay with pinning, collapsing,
/// color tags, opacity cycling, interactive TODO checklists, auto-save, and live countdown timers.
/// </summary>
public partial class StickyNoteWindow : Window
{
    private readonly NotesService _notesService;
    private readonly DispatcherTimer _saveDebounceTimer;
    private readonly DispatcherTimer _countdownTimer;
    private readonly QuickNote _note;
    private double _expandedHeight = 320;
    private bool _isLoading;

    public string NoteId => _note.Id;

    public event EventHandler<string>? OpenQrRequested;
    public event EventHandler<string>? HiddenByUser;

    public StickyNoteWindow(QuickNote note, NotesService notesService)
    {
        InitializeComponent();
        _note = note;
        _notesService = notesService;

        _saveDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(320) };
        _saveDebounceTimer.Tick += (_, _) =>
        {
            _saveDebounceTimer.Stop();
            SaveNoteNow();
        };

        _countdownTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _countdownTimer.Tick += (_, _) => UpdateTimerVisuals();
        _countdownTimer.Start();

        LoadNoteToUi();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        TaskbarNative.MakeToolWindow(hwnd);
    }

    public void ShowAndFocusNote(bool focusContent = true)
    {
        _note.IsOpenOnDesktop = true;
        if (!IsVisible)
            Show();

        Topmost = _note.IsPinned;
        Activate();
        if (focusContent && !_note.IsCollapsed)
            ContentBox.Focus();
    }

    public void ShowReminderAlert()
    {
        _note.IsOpenOnDesktop = true;
        _note.IsCollapsed = false;
        ApplyCollapsedState();
        ReminderFiredBanner.Visibility = Visibility.Visible;
        HeaderTimerBadge.Visibility = Visibility.Collapsed;

        if (!IsVisible)
            Show();

        Topmost = true;
        Activate();
    }

    public void RefreshFromModel(QuickNote updated)
    {
        _note.Title = updated.Title;
        _note.Content = updated.Content;
        _note.Color = updated.Color;
        _note.IsTemporary = updated.IsTemporary;
        _note.IsPinned = updated.IsPinned;
        _note.IsCollapsed = updated.IsCollapsed;
        _note.ReminderTargetUtc = updated.ReminderTargetUtc;
        _note.ReminderFired = updated.ReminderFired;
        _note.ChecklistItems = updated.ChecklistItems;
        LoadNoteToUi();
    }

    private void LoadNoteToUi()
    {
        _isLoading = true;
        try
        {
            Width = Math.Clamp(_note.WindowWidth, 260, 680);
            _expandedHeight = Math.Clamp(_note.WindowHeight, 220, 760);

            if (_note.WindowLeft.HasValue && _note.WindowTop.HasValue)
            {
                var wa = SystemParameters.WorkArea;
                Left = Math.Clamp(_note.WindowLeft.Value, wa.Left + 4, Math.Max(wa.Left + 4, wa.Right - Width - 4));
                Top = Math.Clamp(_note.WindowTop.Value, wa.Top + 4, Math.Max(wa.Top + 4, wa.Bottom - 60));
            }
            else
            {
                var wa = SystemParameters.WorkArea;
                Left = Math.Max(wa.Left + 24, wa.Right - Width - 28);
                Top = Math.Max(wa.Top + 24, wa.Top + 60);
            }

            Opacity = Math.Clamp(_note.Opacity, 0.60, 1.0);
            Topmost = _note.IsPinned;

            TitleBox.Text = _note.Title;
            ContentBox.Text = _note.Content;
            UpdatePlaceholders();
            ApplyColorAccent();
            ApplyPinVisual();
            ApplyTemporaryVisual();
            RebuildChecklistUi();
            ApplyCollapsedState();
            UpdateTimerVisuals();
        }
        finally
        {
            _isLoading = false;
        }
    }

    private void ApplyColorAccent()
    {
        string hex = _note.Color switch
        {
            NoteColor.Amber => "#F59E0B",
            NoteColor.Emerald => "#10B981",
            NoteColor.Violet => "#A78BFA",
            NoteColor.Rose => "#FB7185",
            _ => "#38BDF8"
        };
        AccentStrip.Background = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex));
    }

    private void ApplyPinVisual()
    {
        Topmost = _note.IsPinned;
        PinBtn.Foreground = _note.IsPinned
            ? AccentStrip.Background
            : (System.Windows.Media.Brush)FindResource("TextTertiaryBrush");
        PinBtn.ToolTip = _note.IsPinned ? UiText.Get("Закреплено поверх окон (нажмите, чтобы открепить)") : UiText.Get("Не закреплено (нажмите, чтобы закрепить поверх окон)");
    }

    private void ApplyTemporaryVisual()
    {
        TempBadgeBtn.Content = _note.IsTemporary ? UiText.Get("Временная") : UiText.Get("Постоянная");
        TempBadgeBtn.Opacity = _note.IsTemporary ? 1.0 : 0.78;
    }

    private void ApplyCollapsedState()
    {
        var vis = _note.IsCollapsed ? Visibility.Collapsed : Visibility.Visible;
        ToolbarPanel.Visibility = vis;
        BodyScroller.Visibility = vis;
        FooterRow.Visibility = vis;
        if (_note.IsCollapsed)
            TimerSetupBar.Visibility = Visibility.Collapsed;

        CollapseBtn.Content = _note.IsCollapsed ? "\uE70D" : "\uE70E";
        CollapseBtn.ToolTip = _note.IsCollapsed ? UiText.Get("Развернуть заметку") : UiText.Get("Свернуть в полоску");

        if (_note.IsCollapsed)
        {
            Height = 58;
            MinHeight = 56;
        }
        else
        {
            MinHeight = 200;
            Height = Math.Clamp(_expandedHeight, 220, 760);
        }
    }

    private void UpdatePlaceholders()
    {
        TitlePlaceholder.Visibility = string.IsNullOrEmpty(TitleBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        ContentPlaceholder.Visibility = string.IsNullOrEmpty(ContentBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        HeaderTitleText.Text = _note.GetPreviewTitle();
    }

    private void UpdateTimerVisuals()
    {
        if (_note.ReminderTargetUtc.HasValue && !_note.ReminderFired)
        {
            var rem = _note.ReminderTargetUtc.Value - DateTimeOffset.UtcNow;
            if (rem < TimeSpan.Zero) rem = TimeSpan.Zero;

            HeaderTimerText.Text = rem.TotalHours >= 1
                ? $"{(int)rem.TotalHours}:{rem.Minutes:D2}:{rem.Seconds:D2}"
                : $"{rem.Minutes:D2}:{rem.Seconds:D2}";
            HeaderTimerBadge.Visibility = Visibility.Visible;
            ReminderFiredBanner.Visibility = Visibility.Collapsed;
        }
        else if (_note.ReminderTargetUtc.HasValue && _note.ReminderFired)
        {
            HeaderTimerBadge.Visibility = Visibility.Collapsed;
            ReminderFiredBanner.Visibility = Visibility.Visible;
        }
        else
        {
            HeaderTimerBadge.Visibility = Visibility.Collapsed;
            ReminderFiredBanner.Visibility = Visibility.Collapsed;
        }
    }

    private void RebuildChecklistUi()
    {
        ChecklistPanel.Children.Clear();

        foreach (var item in _note.ChecklistItems)
        {
            var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var cb = new System.Windows.Controls.CheckBox
            {
                IsChecked = item.IsCompleted,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 7, 0),
                Cursor = System.Windows.Input.Cursors.Hand
            };

            var tb = new System.Windows.Controls.TextBox
            {
                Text = item.Text,
                Background = System.Windows.Media.Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = (System.Windows.Media.Brush)FindResource(item.IsCompleted ? "TextTertiaryBrush" : "TextPrimaryBrush"),
                CaretBrush = (System.Windows.Media.Brush)FindResource("TextPrimaryBrush"),
                FontSize = 12.5,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
                TextDecorations = item.IsCompleted ? TextDecorations.Strikethrough : null
            };

            cb.Checked += (_, _) =>
            {
                item.IsCompleted = true;
                tb.TextDecorations = TextDecorations.Strikethrough;
                tb.Foreground = (System.Windows.Media.Brush)FindResource("TextTertiaryBrush");
                SaveNoteNow();
            };
            cb.Unchecked += (_, _) =>
            {
                item.IsCompleted = false;
                tb.TextDecorations = null;
                tb.Foreground = (System.Windows.Media.Brush)FindResource("TextPrimaryBrush");
                SaveNoteNow();
            };

            tb.TextChanged += (_, _) =>
            {
                item.Text = tb.Text;
                HeaderTitleText.Text = _note.GetPreviewTitle();
                ScheduleSave();
            };
            tb.KeyDown += (_, args) =>
            {
                if (args.Key == Key.Enter)
                {
                    args.Handled = true;
                    AddNewChecklistItem(focusNew: true);
                }
            };

            var delBtn = new System.Windows.Controls.Button
            {
                Style = (Style)FindResource("IconButtonStyle"),
                Width = 22,
                Height = 22,
                FontSize = 9.5,
                Content = "\uE8BB",
                ToolTip = UiText.Get("Удалить задачу")
            };
            delBtn.Click += (_, _) =>
            {
                _note.ChecklistItems.Remove(item);
                RebuildChecklistUi();
                SaveNoteNow();
            };

            Grid.SetColumn(cb, 0);
            Grid.SetColumn(tb, 1);
            Grid.SetColumn(delBtn, 2);
            row.Children.Add(cb);
            row.Children.Add(tb);
            row.Children.Add(delBtn);

            ChecklistPanel.Children.Add(row);
        }
    }

    private void AddNewChecklistItem(bool focusNew)
    {
        var item = new NoteChecklistItem();
        _note.ChecklistItems.Add(item);
        RebuildChecklistUi();
        SaveNoteNow();

        if (focusNew && ChecklistPanel.Children.Count > 0 &&
            ChecklistPanel.Children[^1] is Grid lastRow &&
            lastRow.Children.Count > 1 &&
            lastRow.Children[1] is System.Windows.Controls.TextBox tb)
        {
            tb.Focus();
        }
    }

    private void ScheduleSave()
    {
        if (_isLoading) return;
        SaveStatusText.Text = UiText.Get("Сохранение...");
        _saveDebounceTimer.Stop();
        _saveDebounceTimer.Start();
    }

    private void SaveNoteNow()
    {
        if (_isLoading) return;
        _note.Title = TitleBox.Text;
        _note.Content = ContentBox.Text;
        _note.WindowLeft = Left;
        _note.WindowTop = Top;
        _note.WindowWidth = Width;
        if (!_note.IsCollapsed)
            _note.WindowHeight = Height;

        _notesService.UpdateNote(_note);
        SaveStatusText.Text = UiText.Get("Автосохранено");
    }

    private void OnTextEdited(object sender, TextChangedEventArgs e)
    {
        if (_isLoading) return;
        _note.Title = TitleBox.Text;
        _note.Content = ContentBox.Text;
        UpdatePlaceholders();
        ScheduleSave();
    }

    private void OnHeaderMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            OnToggleCollapseClick(sender, e);
            return;
        }

        if (e.LeftButton == MouseButtonState.Pressed)
        {
            try
            {
                DragMove();
                SaveNoteNow();
            }
            catch { }
        }
    }

    private void OnCycleColorClick(object sender, RoutedEventArgs e)
    {
        _note.Color = (NoteColor)(((int)_note.Color + 1) % 5);
        ApplyColorAccent();
        ApplyPinVisual();
        SaveNoteNow();
    }

    private void OnTogglePinClick(object sender, RoutedEventArgs e)
    {
        _note.IsPinned = !_note.IsPinned;
        ApplyPinVisual();
        SaveNoteNow();
    }

    private void OnCycleOpacityClick(object sender, RoutedEventArgs e)
    {
        _note.Opacity = _note.Opacity > 0.90 ? 0.84 : _note.Opacity > 0.78 ? 0.70 : 0.98;
        Opacity = _note.Opacity;
        SaveNoteNow();
    }

    private void OnToggleCollapseClick(object sender, RoutedEventArgs e)
    {
        if (!_note.IsCollapsed)
            _expandedHeight = Height;
        _note.IsCollapsed = !_note.IsCollapsed;
        ApplyCollapsedState();
        SaveNoteNow();
    }

    private void OnHideNoteClick(object sender, RoutedEventArgs e)
    {
        _note.IsOpenOnDesktop = false;
        SaveNoteNow();
        Hide();
        HiddenByUser?.Invoke(this, _note.Id);
    }

    private void OnToggleTemporaryClick(object sender, RoutedEventArgs e)
    {
        _note.IsTemporary = !_note.IsTemporary;
        ApplyTemporaryVisual();
        HeaderTitleText.Text = _note.GetPreviewTitle();
        SaveNoteNow();
    }

    private void OnAddChecklistItemClick(object sender, RoutedEventArgs e)
    {
        AddNewChecklistItem(focusNew: true);
    }

    private void OnToggleTimerBarClick(object sender, RoutedEventArgs e)
    {
        TimerSetupBar.Visibility = TimerSetupBar.Visibility == Visibility.Visible
            ? Visibility.Collapsed
            : Visibility.Visible;
        if (TimerSetupBar.Visibility == Visibility.Visible)
            CustomMinutesBox.Focus();
    }

    private void OnPresetTimerClick(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && int.TryParse(btn.Tag?.ToString(), out int mins) && mins > 0)
        {
            _notesService.SetReminder(_note.Id, TimeSpan.FromMinutes(mins));
            TimerSetupBar.Visibility = Visibility.Collapsed;
            UpdateTimerVisuals();
        }
    }

    private void OnSetCustomTimerClick(object sender, RoutedEventArgs e)
    {
        ApplyCustomTimerMinutes();
    }

    private void OnCustomMinutesKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            ApplyCustomTimerMinutes();
        }
    }

    private void ApplyCustomTimerMinutes()
    {
        string raw = CustomMinutesBox.Text.Trim().Replace(',', '.');
        if (double.TryParse(raw, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out double mins) && mins > 0 && mins <= 10080)
        {
            _notesService.SetReminder(_note.Id, TimeSpan.FromMinutes(mins));
            CustomMinutesBox.Text = string.Empty;
            TimerSetupBar.Visibility = Visibility.Collapsed;
            UpdateTimerVisuals();
        }
    }

    private void OnClearTimerClick(object sender, RoutedEventArgs e)
    {
        _notesService.ClearReminder(_note.Id);
        TimerSetupBar.Visibility = Visibility.Collapsed;
        UpdateTimerVisuals();
    }

    private void OnSnooze5MinClick(object sender, RoutedEventArgs e)
    {
        _notesService.SetReminder(_note.Id, TimeSpan.FromMinutes(5));
        UpdateTimerVisuals();
    }

    private void OnDismissReminderClick(object sender, RoutedEventArgs e)
    {
        _notesService.ClearReminder(_note.Id);
        UpdateTimerVisuals();
    }

    private void OnNoteToQrClick(object sender, RoutedEventArgs e)
    {
        string payload = !string.IsNullOrWhiteSpace(ContentBox.Text) ? ContentBox.Text : TitleBox.Text;
        OpenQrRequested?.Invoke(this, payload);
    }

    private void OnResizeDragDelta(object sender, DragDeltaEventArgs e)
    {
        if (_note.IsCollapsed) return;
        Width = Math.Clamp(Width + e.HorizontalChange, 260, 680);
        Height = Math.Clamp(Height + e.VerticalChange, 220, 760);
        _expandedHeight = Height;
        ScheduleSave();
    }

    private void OnWindowKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape && TimerSetupBar.Visibility == Visibility.Visible)
        {
            TimerSetupBar.Visibility = Visibility.Collapsed;
            e.Handled = true;
        }
    }

    public void ShutdownCleanly()
    {
        _saveDebounceTimer.Stop();
        _countdownTimer.Stop();
        Close();
    }
}
