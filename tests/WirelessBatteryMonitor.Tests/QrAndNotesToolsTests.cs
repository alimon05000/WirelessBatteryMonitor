using System.IO;
using System.Windows.Input;
using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Services.Tools;
using Xunit;

namespace WirelessBatteryMonitor.Tests;

public class QrAndNotesToolsTests
{
    [Theory]
    [InlineData("https://github.com/alimon05000/WirelessBatteryMonitor", true)]
    [InlineData("http://example.ru/test?a=1", true)]
    [InlineData("www.youtube.com/watch?v=dQw4w9WgXcQ", true)]
    [InlineData("ozon.ru/product/123", true)]
    [InlineData("просто заметка для теста", false)]
    [InlineData("", false)]
    public void QrCodeService_DetectsUrlsAccurately(string input, bool expected)
    {
        Assert.Equal(expected, QrCodeService.LooksLikeUrl(input));
    }

    [Fact]
    public void QrCodeService_NormalizesBareDomainAndGeneratesValidPng()
    {
        string normalized = QrCodeService.NormalizePayload("  github.com/alimon05000  ");
        Assert.Equal("https://github.com/alimon05000", normalized);

        string extracted = QrCodeService.ExtractBestQrContent("Посмотри сайт: https://t.me/example прямо сейчас");
        Assert.Equal("https://t.me/example", extracted);

        byte[]? png = QrCodeService.GenerateQrPngBytes(normalized, pixelsPerModule: 8);
        Assert.NotNull(png);
        Assert.True(png!.Length > 200);
        // PNG magic bytes: 89 50 4E 47
        Assert.Equal(0x89, png[0]);
        Assert.Equal(0x50, png[1]);
        Assert.Equal(0x4E, png[2]);
        Assert.Equal(0x47, png[3]);
    }

    [Fact]
    public void HotkeyBinding_FormatsAndValidatesCustomCombinations()
    {
        var ctrlAltQ = HotkeyBinding.TryFromWpfKey(Key.Q, ModifierKeys.Control | ModifierKeys.Alt);
        Assert.NotNull(ctrlAltQ);
        Assert.Equal("Ctrl + Alt + Q", ctrlAltQ!.DisplayText);
        Assert.Equal(HotkeyBinding.MOD_CONTROL | HotkeyBinding.MOD_ALT | HotkeyBinding.MOD_NOREPEAT, ctrlAltQ.Win32Modifiers);

        // Standalone Function key allowed
        var f9 = HotkeyBinding.TryFromWpfKey(Key.F9, ModifierKeys.None);
        Assert.NotNull(f9);
        Assert.Equal("F9", f9!.DisplayText);

        // Standalone regular typing key without modifier rejected
        Assert.Null(HotkeyBinding.TryFromWpfKey(Key.A, ModifierKeys.None));
        // Pure modifier key rejected
        Assert.Null(HotkeyBinding.TryFromWpfKey(Key.LeftCtrl, ModifierKeys.Control));
    }

    [Fact]
    public void NotesService_PersistsNotesChecklistsAndFiresCountdownReminder()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"wbm_notes_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string notesFile = Path.Combine(tempDir, "notes.json");

        try
        {
            string noteId;
            using (var svc = new NotesService(notesFile))
            {
                var n1 = svc.CreateNote(isTemporary: true, withChecklist: true, color: NoteColor.Amber);
                noteId = n1.Id;
                n1.Title = "Позвонить через полчаса";
                n1.Content = "Уточнить доставку";
                n1.ChecklistItems[0].Text = "Проверить трек-номер";
                n1.ChecklistItems[0].IsCompleted = true;
                svc.UpdateNote(n1);

                var n2 = svc.CreateNote(isTemporary: false, withChecklist: false);
                n2.Title = "Постоянный список";
                svc.UpdateNote(n2);
            }

            // Reload from disk and verify persistence + timer trigger
            using (var reloaded = new NotesService(notesFile))
            {
                var loaded = reloaded.GetById(noteId);
                Assert.NotNull(loaded);
                Assert.Equal("Позвонить через полчаса", loaded!.Title);
                Assert.True(loaded.IsTemporary);
                Assert.Single(loaded.ChecklistItems);
                Assert.True(loaded.ChecklistItems[0].IsCompleted);

                QuickNote? firedNote = null;
                reloaded.ReminderTriggered += (_, n) => firedNote = n;

                // Set a short 80ms reminder and wait for trigger
                loaded.IsCollapsed = true;
                reloaded.UpdateNote(loaded);
                reloaded.SetReminder(noteId, TimeSpan.FromMilliseconds(80));
                Thread.Sleep(140);
                reloaded.CheckReminders();

                Assert.NotNull(firedNote);
                Assert.Equal(noteId, firedNote!.Id);
                Assert.True(firedNote.ReminderFired);
                Assert.False(firedNote.IsCollapsed); // Auto-expands on reminder!

                // Clear temporary notes -> leaves only the permanent note
                int cleared = reloaded.ClearTemporaryNotes();
                Assert.Equal(1, cleared);
                Assert.Single(reloaded.GetAllNotes());
                Assert.Equal("Постоянный список", reloaded.GetAllNotes()[0].Title);
            }
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void RightClickQrService_RawInputStructsMatchWin32Layout()
    {
        int expectedHeader = IntPtr.Size == 8 ? 24 : 16;
        Assert.Equal(expectedHeader, System.Runtime.InteropServices.Marshal.SizeOf<RightClickQrService.RAWINPUTHEADER>());
        Assert.Equal(24, System.Runtime.InteropServices.Marshal.SizeOf<RightClickQrService.RAWMOUSE>());
        Assert.Equal(expectedHeader + 24, System.Runtime.InteropServices.Marshal.SizeOf<RightClickQrService.RAWINPUT_MOUSE>());
    }
}
